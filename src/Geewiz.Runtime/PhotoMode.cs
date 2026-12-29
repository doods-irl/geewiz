using System.Numerics;
using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>
/// Lets players stop the game and take pictures of it: a camera that flies freely round where they are, with zoom, tilt, focus, light and colour, and a button that saves the picture. Put it on
/// any object in the scene. Everything is held still meanwhile and put back afterwards.
/// </summary>
public sealed class PhotoMode : Component
{
    /// <summary>The key that opens and closes it.</summary>
    public Key OpenKey { get; set; } = Key.P;

    /// <summary>An action that does as well ("Photo"), for a gamepad button or a key players can change.</summary>
    public string Action { get; set; } = "";

    /// <summary>How far the camera can go from where it was, in metres.</summary>
    [Range(0, 500)] public float Reach { get; set; } = 15;

    /// <summary>Metres a second.</summary>
    [Range(0.1f, 50)] public float Speed { get; set; } = 4;

    /// <summary>The camera stops at walls.</summary>
    public bool StopAtWalls { get; set; } = true;

    /// <summary>Lets players change the time of day (where the scene's sun follows it).</summary>
    public bool TimeOfDay { get; set; } = true;

    /// <summary>The colour of the panel's sliders and button.</summary>
    public Vector4 Accent { get; set; } = new(.95f, .65f, .25f, 1);

    [JsonIgnore, Hide] public bool IsOpen => _shoot is not null;
    Shoot? _shoot;

    /// <summary>Opens it from a script (a pause menu's button).</summary>
    public void Open() => _asked = true;

    /// <summary>Closes it, and the game carries on.</summary>
    public void Close() => _asked = false;
    bool? _asked;

    /// <summary>Once a frame, before the game: true while the game is to be held.</summary>
    internal static bool UpdateAll(GameSession session, float seconds)
    {
        foreach (var mode in session.Scene.Active<PhotoMode>())
        {
            if (!mode.Enabled && !mode.IsOpen) continue;
            var pressed = Input.Pressed(mode.OpenKey) || mode.Action.Length > 0 && Input.HasAction(mode.Action) && Input.Pressed(mode.Action);
            var open = mode._asked ?? (pressed ? !mode.IsOpen : mode.IsOpen);
            mode._asked = null;
            if (open && !mode.IsOpen)
            {
                if (Network.IsActive) { Core.Log.Warning("Photo Mode holds the game still, which a game with other players can't do."); return false; }
                if (session.Scene.Kind != SceneKind.World || session.IsLoading || Camera.MainIn(session.Scene) is not { } camera) return false;
                mode._shoot = new Shoot(mode, session.Scene, camera);
            }
            else if (!open && mode.IsOpen) mode.End();
            else if (mode._shoot is { } shoot && !shoot.Update(seconds)) mode.End();
            if (mode.IsOpen) return true;
        }
        return false;
    }

    void End() { _shoot?.Dispose(); _shoot = null; }

    /// <summary>One visit: what it added to the scene, and what it has to put back.</summary>
    sealed class Shoot : IDisposable
    {
        sealed record Line(string Name, float Start, float Min, float Max, Action<float> Set, UISlider Slider, UIText Label);
        static readonly (string Name, float Saturation, float Contrast, float Warmth, Vector4 Tint)[] Looks =
        [
            ("Natural", 0, 0, 0, Vector4.One), ("Black And White", -100, 18, 0, Vector4.One), ("Warm Film", 8, 8, 35, new(1, .97f, .92f, 1)), ("Cold", -12, 10, -40, Vector4.One),
            ("Faded", -35, -22, 8, new(1, .98f, .95f, 1)), ("Vivid", 45, 14, 4, Vector4.One), ("Sepia", -100, 6, 30, new(1.1f, .93f, .72f, 1)),
        ];

        readonly PhotoMode _mode;
        readonly Scene _scene;
        readonly Entity _eye, _screen;
        readonly Camera _camera;
        readonly Volume _volume;
        readonly List<Canvas> _hidden = [];
        readonly List<Line> _lines = [];
        readonly UIButton _take, _look, _reset, _back;
        readonly UIText _said;
        readonly (bool Visible, bool Locked) _cursor;
        readonly Vector3 _from;
        readonly float _hour;
        float _yaw, _pitch, _roll, _saidFor, _warmth, _saturation, _contrast;
        int _looked, _row, _hold;
        Picture? _picture;

        public Shoot(PhotoMode mode, Scene scene, Camera main)
        {
            (_mode, _scene, _cursor, _hour) = (mode, scene, (Cursor.Visible, Cursor.Locked), scene.Environment.TimeOfDay);
            foreach (var canvas in scene.Active<Canvas>()) if (canvas.Enabled) { canvas.Enabled = false; _hidden.Add(canvas); }
            (Cursor.Visible, Cursor.Locked) = (true, false);

            // A camera like the game's own, where it is, that comes before it.
            var world = main.Entity!.Transform.WorldMatrix();
            _camera = (Camera)SceneFile.CopyComponent(main, scene);
            (_camera.Priority, _camera.BlendIn, _camera.FieldOfView, _camera.PhysicalLens) = (int.MaxValue, 0, main.FieldOfView, false);
            _eye = new Entity { Name = "Photo Camera" };
            _eye.Add(_camera);
            _volume = (Volume)_eye.Add(new Volume { Priority = float.MaxValue });
            _from = _eye.Transform.Position = world.Translation;
            var ahead = Vector3.Normalize(Vector3.TransformNormal(-Vector3.UnitZ, world));
            _pitch = MathF.Asin(Math.Clamp(ahead.Y, -1, 1)) * 180 / MathF.PI;
            _yaw = MathF.Atan2(-ahead.X, -ahead.Z) * 180 / MathF.PI;
            scene.Attach(_eye, null);

            _screen = new Entity { Name = "Photo Mode" };
            _screen.Add(new Canvas { Order = int.MaxValue });
            var panel = Child(_screen, "Panel", new UIPanel { Anchor = UIAnchor.Right, Size = new(400, 840), Offset = new(-28, 0), Color = new(.06f, .065f, .08f, .82f), CornerRadius = 14 });
            Child(panel, "Title", new UIText { Text = "Photo Mode", Anchor = UIAnchor.TopLeft, Offset = new(24, 18), Size = new(300, 40), FontSize = 30, Align = TextAlign.Left });
            var y = 72f;
            void Slider(string name, float start, float min, float max, Action<float> set)
            {
                var label = (UIText)Child(panel, name, new UIText { Text = name, Anchor = UIAnchor.TopLeft, Offset = new(24, y), Size = new(150, 34), FontSize = 20, Align = TextAlign.Left }).Get<UIText>()!;
                var slider = (UISlider)Child(panel, name + " Slider", new UISlider { Anchor = UIAnchor.TopLeft, Offset = new(170, y + 9), Size = new(206, 16), Min = min, Max = max, Value = start, FillColor = mode.Accent }).Get<UISlider>()!;
                _lines.Add(new Line(name, start, min, max, set, slider, label));
                y += 42;
            }
            var hit = Physics.Raycast(_from, ahead, out var aimed, 60);
            var (focus, colour) = (_volume.DepthOfField, _volume.ColorAdjustments);
            focus.FocusDistance = hit ? MathF.Max(aimed.Distance, .3f) : 8;
            // What the scene has already is what the sliders begin from: nothing changes until one is moved.
            Slider("Zoom", -_camera.FieldOfView, -100, -8, v => _camera.FieldOfView = -v);
            Slider("Tilt", 0, -90, 90, v => _roll = v);
            Slider("Light", 0, -3, 3, v => { (colour.Active, colour.PostExposure) = (true, v); });
            Slider("Blur", 0, 0, .06f, v => (focus.Active, focus.BlurSize) = (v > .0005f, v));
            // Even steps for the eye: near distances take as much of the slider as far ones.
            Slider("Focus", MathF.Log2(focus.FocusDistance), -2, 7, v => (focus.FocusDistance, focus.FocusRange) = (MathF.Pow(2, v), MathF.Pow(2, v) * .12f));
            Slider("Contrast", 0, -50, 50, v => { _contrast = v; Grade(); });
            Slider("Colour", 0, -100, 100, v => { _saturation = v; Grade(); });
            Slider("Warmth", 0, -80, 80, v => { _warmth = v; Grade(); });
            Slider("Vignette", 0, 0, .7f, v => (_volume.Vignette.Active, _volume.Vignette.Intensity) = (v > .005f, v));
            Slider("Grain", 0, 0, .8f, v => (_volume.FilmGrain.Active, _volume.FilmGrain.Intensity) = (v > .005f, v));
            if (mode.TimeOfDay && scene.Environment.SunFromTimeOfDay) Slider("Time", _hour, 0, 24, v => scene.Environment.TimeOfDay = v % 24);

            UIButton Button(string text, float x, float at, float width, Vector4? of = null)
            {
                var button = new UIButton { Text = text, Anchor = UIAnchor.TopLeft, Offset = new(x, at), Size = new(width, 48), FontSize = 21, Color = of ?? new(.2f, .22f, .27f, 1), HoverColor = (of ?? new(.28f, .3f, .36f, 1)) * 1.1f, CornerRadius = 8 };
                if (of is not null) button.TextColor = new(.08f, .07f, .05f, 1);
                Child(panel, text, button);
                return button;
            }
            y += 8;
            _look = Button("Look: Natural", 24, y, 352);
            _take = Button("Take Picture", 24, y + 58, 352, mode.Accent);
            _reset = Button("Reset", 24, y + 116, 170);
            _back = Button("Back", 206, y + 116, 170);
            var size = panel.Get<UIPanel>()!;
            size.Size = size.Size with { Y = y + 184 };
            Child(_screen, "Keys", new UIText { Text = "Right mouse: look    W A S D, Q E: move    Shift: faster    H: hide this    Enter: take", Anchor = UIAnchor.BottomLeft, Offset = new(32, -24), Size = new(1100, 30), FontSize = 20, Align = TextAlign.Left, Color = new(1, 1, 1, .75f) });
            _said = Child(_screen, "Said", new UIText { Text = "", Anchor = UIAnchor.Top, Offset = new(0, 32), Size = new(1300, 40), FontSize = 24 }).Get<UIText>()!;
            scene.Attach(_screen, null);
            Turn();
        }

        static Entity Child(Entity parent, string name, UIElement element)
        {
            var entity = new Entity { Name = name };
            entity.Add(element);
            entity.Parent = parent;
            parent.Children.Add(entity);
            return entity;
        }

        void Grade()
        {
            var (_, saturation, contrast, warmth, tint) = Looks[_looked];
            var (colour, balance) = (_volume.ColorAdjustments, _volume.WhiteBalance);
            (colour.Active, colour.Saturation, colour.Contrast, colour.ColorFilter) = (true, Math.Clamp(saturation + _saturation, -100, 100), Math.Clamp(contrast + _contrast, -100, 100), tint);
            (balance.Active, balance.Temperature) = (true, Math.Clamp(warmth + _warmth, -100, 100));
        }

        void Turn() => _eye.Transform.Rotation = new Vector3(_pitch, _yaw, _roll);

        /// <summary>A frame of it; false when the player is done.</summary>
        public bool Update(float seconds)
        {
            if (_picture is { } picture)
            {
                // The panel is out of the picture until it has been taken.
                if (_hold > 0 && --_hold == 0) _screen.Active = true;
                if (picture.IsDone)
                {
                    Say(picture.Error is { } wrong ? $"The picture couldn't be saved: {wrong}" : $"Saved in {Path.GetDirectoryName(picture.Path)}");
                    (_picture, _screen.Active) = (null, true);
                }
            }
            if (Input.Pressed(Key.Escape) || _back.Clicked || Pad("Gamepad B")) return false;
            Move(seconds);

            foreach (var line in _lines) if (line.Slider.Changed) line.Set(line.Slider.Value);
            // A gamepad goes through the lines with the D-pad.
            var step = (Pad("Gamepad DPad Down") ? 1 : 0) - (Pad("Gamepad DPad Up") ? 1 : 0);
            if (step != 0) _row = (_row + step + _lines.Count) % _lines.Count;
            var push = (Input.IsHeld("Gamepad DPad Right") ? 1 : 0) - (Input.IsHeld("Gamepad DPad Left") ? 1 : 0);
            if (push != 0)
            {
                var line = _lines[_row];
                line.Slider.Value = Math.Clamp(line.Slider.Value + push * (line.Max - line.Min) * seconds * .4f, line.Min, line.Max);
                line.Set(line.Slider.Value);
            }
            if (step != 0 || push != 0) for (var i = 0; i < _lines.Count; i++) _lines[i].Label.Color = i == _row ? _mode.Accent : Vector4.One;

            if (_look.Clicked || Pad("Gamepad Y"))
            {
                _looked = (_looked + 1) % Looks.Length;
                _look.Text = $"Look: {Looks[_looked].Name}";
                Grade();
            }
            if (_reset.Clicked)
            {
                foreach (var line in _lines) { line.Slider.Value = line.Start; line.Set(line.Start); }
                (_looked, _look.Text) = (0, "Look: Natural");
                (_volume.ColorAdjustments.Active, _volume.WhiteBalance.Active) = (false, false);
                _eye.Transform.Position = _from;
            }
            if (Input.Pressed(Key.H) && _picture is null) _screen.Active = !_screen.Active;
            if ((_take.Clicked || Input.Pressed(Key.Enter) || Pad("Gamepad A")) && _picture is null)
            {
                _picture = Pictures.Take();
                (_screen.Active, _hold) = (false, 3);
            }
            if (_saidFor > 0 && (_saidFor -= seconds) <= 0) _said.Text = "";
            Turn();
            return true;
        }

        static bool Pad(string control) => Input.WentDown(control);

        void Say(string text) => (_said.Text, _saidFor) = (text, 4);

        void Move(float seconds)
        {
            var closer = Math.Clamp(_camera.FieldOfView / 60, .15f, 1.5f);         // zoomed in, everything turns more slowly
            if (Input.MouseDown(1)) (_yaw, _pitch) = (_yaw - Input.MouseDelta.X * .15f * closer, _pitch + Input.MouseDelta.Y * .15f * closer);
            var (stick, look) = (Input.Stick("Gamepad Left Stick"), Input.Stick("Gamepad Right Stick"));
            _yaw -= look.X * 90 * seconds * closer;
            _pitch = Math.Clamp(_pitch + look.Y * 90 * seconds * closer, -89, 89);
            float Way(Key more, Key less) => (Input.Down(more) ? 1 : 0) - (Input.Down(less) ? 1 : 0);
            var move = new Vector3(Way(Key.D, Key.A) + stick.X, Way(Key.E, Key.Q) + Input.Amount("Gamepad Right Trigger") - Input.Amount("Gamepad Left Trigger"), -(Way(Key.W, Key.S) + stick.Y));
            if (move == Vector3.Zero) return;
            if (move.Length() > 1) move = Vector3.Normalize(move);
            var turned = Matrix4x4.CreateRotationX(_pitch * MathF.PI / 180) * Matrix4x4.CreateRotationY(_yaw * MathF.PI / 180);
            var by = (Vector3.TransformNormal(move with { Y = 0 }, turned) + new Vector3(0, move.Y, 0)) * (_mode.Speed * (Input.Down(Key.Shift) ? 3 : 1) * seconds);
            var at = _eye.Transform.Position;
            if (_mode.StopAtWalls && by.Length() is > 1e-6f and var far && Physics.SphereCast(at, .2f, by / far, out var wall, far + .05f)) by *= Math.Clamp((wall.Distance - .05f) / far, 0, 1);
            var to = at + by - _from;
            _eye.Transform.Position = _from + (to.Length() > _mode.Reach ? Vector3.Normalize(to) * _mode.Reach : to);
        }

        public void Dispose()
        {
            if (_eye.Scene is not null) _scene.Detach(_eye);
            if (_screen.Scene is not null) _scene.Detach(_screen);
            foreach (var canvas in _hidden) canvas.Enabled = true;
            _scene.Environment.TimeOfDay = _hour;
            (Cursor.Visible, Cursor.Locked) = _cursor;
            CameraBlend.Reset();
        }
    }
}
