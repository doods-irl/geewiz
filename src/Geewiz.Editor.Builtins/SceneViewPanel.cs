using System.Numerics;

namespace Geewiz.Editor.Builtins;

/// <summary>
/// An orbit camera around a target point. Immutable; <see cref="Apply"/> returns the moved camera.
/// Angles are in degrees; Y is up.
/// </summary>
public readonly record struct OrbitCamera(Vector3 Target, float Yaw, float Pitch, float Distance)
{
    public const float FieldOfViewDegrees = 60f;
    const float MinDistance = 0.5f, MaxDistance = 60000f, MaxPitch = 89f;   // far enough to see the whole of a very large terrain

    /// <summary>The shortest step one notch of the wheel takes, in metres: it is never so little that the camera stops getting anywhere.</summary>
    public const float LeastStep = 0.25f;

    /// <summary>How far the camera is above the ground (0: there is none to be above). With the land right below it, what is near has to be drawn however far off it is looking.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public float Clearance { get; init; }

    /// <summary>How far away the furthest land in the scene is (0: there is none), so that it is drawn however near the camera is looking.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public float Reach { get; init; }

    /// <summary>Looking straight at a flat level, from the front and without perspective: it only moves sideways, up and down, and nearer. <see cref="Distance"/> is how far back a view
    /// with perspective would be to show as much.</summary>
    public bool Flat { get; init; }

    float HalfHeight => Distance * MathF.Tan(float.DegreesToRadians(FieldOfViewDegrees) / 2);

    /// <summary>The same picture, but turning round and panning by a point this far ahead: the camera doesn't move.</summary>
    public OrbitCamera LookingAt(float distance)
    {
        var moved = this with { Distance = Math.Clamp(distance, MinDistance, MaxDistance) };
        return moved with { Target = Position - moved.Offset };
    }

    public static OrbitCamera Default => new(Vector3.Zero, Yaw: 45f, Pitch: 30f, Distance: 14f);

    /// <summary>
    /// The view "Reset View" goes to for a scene. A scene floating beside a body in the Universe has that body straight ahead of a camera looking along −Z, so the
    /// reset looks that way (from +Z, level) and the planet, its rings and their shadows are in the middle of the view; every other scene uses <see cref="Default"/>.
    /// </summary>
    public static OrbitCamera DefaultFor(Scene? scene) =>
        scene is { Universe: { UseUniverse: true, Mode: UniverseAnchorMode.Space, Focus.Length: > 0 } } ? Default with { Yaw = 0, Pitch = 0 }
        : FlatEye(scene) is { } eye ? new OrbitCamera(eye.Entity!.Transform.WorldPosition() with { Z = 0 }, 0, 0, eye.OrthographicSize / MathF.Tan(float.DegreesToRadians(FieldOfViewDegrees) / 2)) { Flat = true } : Default;

    /// <summary>The camera of a flat game: the scene's own, when it looks straight ahead without perspective.</summary>
    public static Camera? FlatEye(Scene? scene) => Camera.MainIn(scene) is { Orthographic: true, Entity: { } entity } camera
        && Vector3.TransformNormal(Vector3.UnitZ, entity.Transform.WorldMatrix()) is var back && back.Z > .999f * back.Length() ? camera : null;

    /// <summary>From the target to the camera.</summary>
    Vector3 Offset
    {
        get
        {
            if (Flat) return new(0, 0, 10 + FlatLens.Behind(HalfHeight));
            float yaw = float.DegreesToRadians(Yaw), pitch = float.DegreesToRadians(Pitch);
            return new Vector3(MathF.Cos(pitch) * MathF.Sin(yaw), MathF.Sin(pitch), MathF.Cos(pitch) * MathF.Cos(yaw)) * Distance;
        }
    }

    public Vector3 Position => Target + Offset;

    public Matrix4x4 View => Matrix4x4.CreateLookAt(Position, Target, Vector3.UnitY);

    /// <summary>The view with the camera itself at the origin, exact however far the target is from the world's centre (see <see cref="SceneView.From"/>).</summary>
    public Matrix4x4 EyeView => Matrix4x4.CreateLookAt(Vector3.Zero, -Offset, Vector3.UnitY);

    /// <summary>What the Scene view shows from this camera.</summary>
    public SceneView ViewOf(float aspect, Vector4 background, bool effects, Antialiasing antialiasing = Antialiasing.None) =>
        SceneView.From(Position, EyeView, Projection(aspect), background, sky: effects && !Flat, fog: effects && !Flat, postProcessing: effects, antialiasing: antialiasing);

    public Matrix4x4 Projection(float aspect) => Flat ? FlatLens.Projection(HalfHeight, aspect, -9, 1000) :
        Matrix4x4.CreatePerspectiveFieldOfView(float.DegreesToRadians(FieldOfViewDegrees), MathF.Max(aspect, 0.01f),
            MathF.Max(0.05f, MathF.Min(Distance * 0.001f, Clearance > 0 ? Clearance * 0.05f : float.MaxValue)),
            MathF.Max(MathF.Max(2000f, Distance * 4f), Reach));   // framing a kilometre of terrain still shows all of it

    public Matrix4x4 ViewProjection(float aspect) => View * Projection(aspect);

    /// <summary>
    /// Flies the camera: <paramref name="move"/> is x right, y up, z forward (the way it looks, so looking down and going forward dives).
    /// <paramref name="fast"/> is four times the <paramref name="speed"/> (metres a second; see <see cref="FlySpeed"/>).
    /// </summary>
    public OrbitCamera Fly(Vector3 move, float seconds, bool fast, float? speed = null)
    {
        if (move == Vector3.Zero || seconds <= 0) return this;
        if (Flat) return this with { Target = Target + new Vector3(move.X, Math.Clamp(move.Y + move.Z, -1, 1), 0) * (Math.Clamp(Distance, 4, 400) * (fast ? 3 : 1) * seconds) };
        var forward = Vector3.Normalize(Target - Position);
        var right = Vector3.Normalize(Vector3.Cross(forward, Vector3.UnitY));
        var way = right * move.X + Vector3.UnitY * move.Y + forward * move.Z;
        if (way.LengthSquared() > 1) way = Vector3.Normalize(way);           // going two ways at once is no faster
        return this with { Target = Target + way * ((speed ?? FlySpeed) * (fast ? 4 : 1) * seconds) };
    }

    /// <summary>
    /// How fast flying goes by itself, in metres a second. Over land it goes by the height above it: a brisk run at eye level, and across a valley in seconds from high up. What the
    /// camera happens to be turning round has no say in it there; with no land under it, being far out from something large makes it faster, and being close to something never slow.
    /// </summary>
    public float FlySpeed => Math.Clamp((Clearance > 0 ? Clearance : Distance) * 0.7f, 8f, 600f);

    /// <summary>
    /// Left-drag orbits, right-drag looks around from where the camera is, Shift+drag (either button) or middle-drag pans, scroll moves nearer and further
    /// (with the right button down it is the flying speed instead, which is the panel's). <paramref name="viewportHeight"/> (logical pixels) makes panning track the cursor.
    /// </summary>
    public OrbitCamera Apply(ViewportInput input, float viewportHeight)
    {
        var camera = this;
        var delta = input.MouseDelta;
        var panning = Flat && (input.LeftDown || input.RightDown) || input.MiddleDown || ((input.LeftDown || input.RightDown) && input.Modifiers.HasFlag(KeyModifiers.Shift));
        var looking = !panning && input.RightDown;
        var orbiting = !panning && !looking && input.LeftDown;

        if (looking && delta != Vector2.Zero)
        {
            // Turn the head: the camera stays put and what it looks at swings round it.
            var turned = camera with
            {
                Yaw = (camera.Yaw - delta.X * 0.25f) % 360f,
                Pitch = Math.Clamp(camera.Pitch + delta.Y * 0.25f, -MaxPitch, MaxPitch),
            };
            camera = turned with { Target = camera.Position - turned.Offset };
        }
        else if (orbiting && delta != Vector2.Zero)
        {
            camera = camera with
            {
                Yaw = (camera.Yaw - delta.X * 0.3f) % 360f,
                Pitch = Math.Clamp(camera.Pitch + delta.Y * 0.3f, -MaxPitch, MaxPitch),
            };
        }
        else if (panning && delta != Vector2.Zero)
        {
            // World units per pixel at the target's depth.
            var unitsPerPixel = 2f * camera.Distance * MathF.Tan(float.DegreesToRadians(FieldOfViewDegrees) / 2f) / MathF.Max(viewportHeight, 1f);
            var forward = Vector3.Normalize(camera.Target - camera.Position);
            var right = Vector3.Normalize(Vector3.Cross(forward, Vector3.UnitY));
            var up = Vector3.Cross(right, forward);
            camera = camera with { Target = camera.Target + (-right * delta.X + up * delta.Y) * unitsPerPixel };
        }

        return input.Scroll != 0 && !input.RightDown ? camera.Zoom(input.Scroll) : camera;
    }

    /// <summary>
    /// Nearer to what it looks at (or further from it), an eighth of the way for each notch and at least <see cref="LeastStep"/>. Having got there it goes on past, taking the point it
    /// turns round along with it, so that zooming never runs into a wall that isn't there.
    /// </summary>
    public OrbitCamera Zoom(float notches)
    {
        if (Flat) return this with { Distance = Math.Clamp(Distance * MathF.Pow(.88f, notches), .2f, 2000) };
        var step = notches > 0
            ? MathF.Max(Distance * (1 - MathF.Pow(0.88f, notches)), LeastStep * notches)
            : MathF.Min(Distance * (1 - MathF.Pow(0.88f, notches)), LeastStep * notches);
        var left = Distance - step;
        if (left >= MinDistance) return this with { Distance = MathF.Min(left, MaxDistance) };
        var forward = Vector3.Normalize(Target - Position);
        return this with { Target = Target + forward * (MinDistance - left), Distance = MinDistance };
    }
}

/// <summary>Line geometry for the scene grid and axis gizmo.</summary>
public static class SceneGrid
{
    public const int HalfExtent = 40;

    static readonly Vector4 Minor = new(0.55f, 0.55f, 0.6f, 0.22f);
    static readonly Vector4 Major = new(0.65f, 0.65f, 0.7f, 0.45f);
    static readonly Vector4 XAxis = new(0.9f, 0.3f, 0.3f, 0.9f);
    static readonly Vector4 YAxis = new(0.35f, 0.85f, 0.35f, 0.9f);
    static readonly Vector4 ZAxis = new(0.3f, 0.5f, 0.95f, 0.9f);

    /// <summary>
    /// Lines on the XZ plane, one unit apart (brighter every 10), split into short segments so they fade out
    /// towards the edge. With <paramref name="coloredAxes"/>, the X and Z axes are drawn red and blue.
    /// </summary>
    public static ColoredVertex[] Build(bool coloredAxes)
    {
        var vertices = new List<ColoredVertex>();
        for (var i = -HalfExtent; i <= HalfExtent; i++)
        {
            var color = i % 10 == 0 ? Major : Minor;
            AddFadedLine(vertices, i, alongX: true, coloredAxes && i == 0 ? XAxis : color);   // z = i, along X
            AddFadedLine(vertices, i, alongX: false, coloredAxes && i == 0 ? ZAxis : color);  // x = i, along Z
        }
        return [.. vertices];
    }

    /// <summary>A small XYZ gizmo at the origin; the Y line is the one the grid can't show.</summary>
    public static ColoredVertex[] Axes(float length = 1.5f) =>
    [
        new(Vector3.Zero, XAxis), new(Vector3.UnitX * length, XAxis),
        new(Vector3.Zero, YAxis), new(Vector3.UnitY * length, YAxis),
        new(Vector3.Zero, ZAxis), new(Vector3.UnitZ * length, ZAxis),
    ];

    static void AddFadedLine(List<ColoredVertex> into, int offset, bool alongX, Vector4 color)
    {
        const int step = 2;
        for (var t = -HalfExtent; t < HalfExtent; t += step)
        {
            into.Add(Vertex(t, offset, alongX, color));
            into.Add(Vertex(t + step, offset, alongX, color));
        }
    }

    static ColoredVertex Vertex(int along, int offset, bool alongX, Vector4 color)
    {
        var position = alongX ? new Vector3(along, 0, offset) : new Vector3(offset, 0, along);
        var distance = new Vector2(position.X, position.Z).Length() / HalfExtent;
        var fade = Math.Clamp(1f - distance * distance, 0f, 1f);
        return new ColoredVertex(position, color with { W = color.W * fade });
    }
}

/// <summary>The scene being edited, seen through an orbit camera. Click an object to select it.</summary>
[Panel("Scene", Id = "geewiz.scene", Zone = DockZone.Center, OpenByDefault = true, MenuOrder = 10)]
public sealed class SceneViewPanel : EditorPanel
{
    const float ClickTolerance = 4f; // pixels the mouse may move between press and release and still count as a click

    static readonly Vector4 Background = new(0.16f, 0.165f, 0.18f, 1f);
    static readonly ColoredVertex[] GridWithAxes = SceneGrid.Build(coloredAxes: true);
    static readonly ColoredVertex[] PlainGrid = SceneGrid.Build(coloredAxes: false);
    static readonly ColoredVertex[] AxisGizmo = SceneGrid.Axes();

    /// <summary>Where the most recently drawn Scene view is looking: new objects are created here.</summary>
    public static Vector3 Pivot { get; private set; }

    [Persist] string? _viewed;
    [Persist] bool _inPrefab;
    [Persist] OrbitCamera _sceneCamera = OrbitCamera.Default;  // where to go back to after editing a prefab by itself
    string? _shownPrefab;
    Entity? _daylight;

    long _flownAt;
    [Persist] float _exposure;
    [Persist] OrbitCamera _camera = OrbitCamera.Default;
    [Persist] float _flySpeed = 1;
    long _speedShownUntil;
    bool _wandered;        // moved about since something was framed: what it turns round next is what it is looking at then
    [Persist] bool _showGrid = true;
    [Persist] bool _showDebug = true;
    [Persist] bool _showAxes = true;
    [Persist] bool _showEffects = true;
    [Persist] int _debugView;
    [Persist] bool _smoothEdges = true;
    [Persist] bool _showIcons = true;
    [Persist] bool _showCameraPreview = true;
    [Persist] TransformTool _tool = TransformTool.Move;
    [Persist] TransformSpace _space = TransformSpace.Global;

    readonly TransformGizmo _gizmo = new();
    RenderTexture? _target, _cameraTarget;
    bool _leftWasDown;
    float _dragDistance;

    protected override void OnOpen() => (_target, _cameraTarget) = (Editor.Graphics.CreateRenderTexture(), Editor.Graphics.CreateRenderTexture());

    protected override void OnClose()
    {
        _target?.Dispose();
        _cameraTarget?.Dispose();
    }

    public TransformTool Tool { get => _tool; set => _tool = value; }
    public TransformSpace Space { get => _space; set => _space = value; }

    /// <summary>Moves the camera to look at the selected entities.</summary>
    public void FrameSelected()
    {
        Frame(Editor.Selection.Objects.OfType<Entity>().ToList());
    }

    /// <summary>Looks at a flat level straight on, or goes back to turning round things.</summary>
    public void LookFlat(bool flat) => _camera = flat ? _camera with { Flat = true, Target = _camera.Target with { Z = 0 }, Yaw = 0, Pitch = 0 } : _camera with { Flat = false };

    void Frame(List<Entity> selected)
    {
        if (selected.Count == 0) return;
        var bounds = BoundingBox.FromPoints(selected.SelectMany(e => SceneRenderer.WorldBounds(e).Corners()));
        var radius = MathF.Max(bounds.Size.Length() * 0.5f, 0.25f);
        _camera = _camera with { Target = bounds.Center, Distance = radius / MathF.Sin(float.DegreesToRadians(OrbitCamera.FieldOfViewDegrees) / 2) * 1.1f };
        _wandered = false;
    }

    /// <summary>A place to look from, by name.</summary>
    public sealed record SavedView(string Name, Vector3 Target, float Yaw, float Pitch, float Distance);

    string ViewsKey => $"sceneViews:{Editor.Project.Root}:{Editor.Scenes.Path}";

    /// <summary>The places kept for this scene, on this computer.</summary>
    public IReadOnlyList<SavedView> SavedViews
    {
        get => Editor.Preferences.Get<List<SavedView>>(ViewsKey, []);
        private set => Editor.Preferences.Set(ViewsKey, value.ToList());
    }

    public void Show(SavedView view) => (_camera, _wandered) = (new OrbitCamera(view.Target, view.Yaw, view.Pitch, view.Distance), false);

    void DrawSavedViews(Gui gui)
    {
        var views = SavedViews;
        using (gui.Disabled(Editor.Scenes.Path is null))
        {
            var number = Enumerable.Range(1, views.Count + 1).First(n => views.All(v => v.Name != $"View {n}"));
            // After an object, when one is selected: "Vault Door" says more than "View 3".
            var name = Editor.Selection.Active is Entity entity && views.All(v => v.Name != entity.Name) ? entity.Name : $"View {number}";
            if (gui.MenuItem("Save This View")) SavedViews = [.. views, new SavedView(name, _camera.Target, _camera.Yaw, _camera.Pitch, _camera.Distance)];
        }
        if (Editor.Scenes.Path is null) { gui.Text("Save the scene first", TextTone.Muted); return; }
        foreach (var view in views) if (gui.MenuItem($"{view.Name}##go")) Show(view);
        if (views.Count == 0 || !gui.Menu("Forget")) return;
        foreach (var view in views) if (gui.MenuItem($"{view.Name}##forget")) SavedViews = [.. views.Where(v => v != view)];
        gui.EndMenu();
    }

    /// <summary>Opening a prefab by itself frames it; going back puts the view where it was in the scene.</summary>
    void FollowPrefab()
    {
        var prefab = Editor.Scenes.EditingPrefab;
        if (prefab == _shownPrefab && _inPrefab == prefab is not null) return;
        _shownPrefab = prefab;
        if (prefab is null) (_camera, _inPrefab, _wandered) = (_sceneCamera, false, true);
        else
        {
            if (!_inPrefab) (_sceneCamera, _inPrefab) = (_camera, true);
            Frame([.. Editor.Scenes.Active.Roots.SelectMany(r => r.SelfAndDescendants())]);
        }
    }

    /// <summary>A prefab open by itself is lit as on a clear day, unless it brings a sun of its own. The light is only there while the picture is drawn.</summary>
    IDisposable? Daylight(Scene scene)
    {
        if (Editor.Scenes.EditingPrefab is null || scene.Active<Light>().Any(l => l.Enabled && l.Kind == LightType.Directional)) return null;
        if (_daylight is null)
        {
            _daylight = new Entity { Name = "Daylight" };
            _daylight.Transform.Rotation = new Vector3(-50, -30, 0);
            var sun = new Light();
            NaturalLook.Sun(sun);
            _daylight.Add(sun);
        }
        if (_daylight.Scene is not null) return null;
        scene.Attach(_daylight, null);
        return new Taken(() => scene.Detach(_daylight));
    }

    sealed class Taken(Action away) : IDisposable
    {
        public void Dispose() => away();
    }

    /// <summary>What the camera has around it: how high above the ground it is and how far the land goes on.</summary>
    public static OrbitCamera Surveyed(OrbitCamera camera, Scene scene)
    {
        var (clearance, reach, eye) = (0f, 0f, camera.Position);
        foreach (var (entity, terrain) in TerrainRenderer.In(scene))
        {
            reach = MathF.Max(reach, Vector3.Distance(eye, entity.Transform.WorldPosition()) + terrain.Size.Length());
            if (terrain.Contains(eye)) clearance = MathF.Max(MathF.Abs(eye.Y - terrain.HeightAt(eye)), 0.1f);
        }
        return camera with { Clearance = clearance, Reach = reach };
    }

    /// <summary>
    /// Turns round, pans and zooms by what is in the middle of the picture rather than by a point left in the air somewhere. Looking at nothing (the sky) it goes by the height above the
    /// ground, so that zooming there still gets somewhere.
    /// </summary>
    public static OrbitCamera Aimed(OrbitCamera camera, Scene scene)
    {
        var eye = camera.Position;
        if (camera.Flat) return camera;
        if (SceneRenderer.PickDistance(scene, new Ray(eye, Vector3.Normalize(camera.Target - eye))) is { } ahead) return camera.LookingAt(ahead);
        return camera.Clearance > 0 ? camera.LookingAt(MathF.Max(camera.Clearance, 8)) : camera;
    }

    /// <summary>Zooming that would go into the ground goes along it instead, a little above. (Flying may still go under it, and comes back up freely.)</summary>
    public static OrbitCamera AboveGround(OrbitCamera before, OrbitCamera after, Scene scene)
    {
        const float Above = .5f;
        var (from, to) = (before.Position, after.Position);
        foreach (var (_, terrain) in TerrainRenderer.In(scene))
        {
            if (!terrain.Contains(from) || !terrain.Contains(to) || from.Y < terrain.HeightAt(from)) continue;
            var lift = terrain.HeightAt(to) + Above - to.Y;
            if (lift > 0) after = after with { Target = after.Target + Vector3.UnitY * lift };
        }
        return after;
    }

    /// <summary>
    /// A short row that fits a narrow view: the tool, the axes it works along, what the view shows (a menu) and Frame. Everything else about the view is a key or a gesture,
    /// listed on Frame's tooltip.
    /// </summary>
    void DrawToolbar(Gui gui)
    {
        if (gui.Button(_tool + "##tool")) gui.OpenPopup("sceneTool");
        gui.Tooltip("The handles on what's selected: move (1), rotate (2) or scale (3). Hold Cmd/Ctrl while dragging to snap. Drag the white dot to rest it on what is under the pointer (Alt tilts it to the slope); hold V and drag to put one corner on another");
        if (gui.Popup("sceneTool"))
        {
            if (gui.MenuItem("Move", shortcut: "1")) _tool = TransformTool.Move;
            if (gui.MenuItem("Rotate", shortcut: "2")) _tool = TransformTool.Rotate;
            if (gui.MenuItem("Scale", shortcut: "3")) _tool = TransformTool.Scale;
            gui.EndContextMenu();
        }
        gui.SameLine();
        if (gui.Button(_space + "##space")) _space = _space == TransformSpace.Global ? TransformSpace.Local : TransformSpace.Global;
        gui.Tooltip("Move and rotate along the world's axes or the selected object's own (X)");
        gui.SameLine();
        if (gui.Button(_camera.Flat ? "2D##flat" : "3D##flat")) LookFlat(!_camera.Flat);
        gui.Tooltip("3D: turn round things · 2D: look straight at a flat level, without perspective; drag to move along it");
        gui.SameLine();
        if (gui.Button("View##show")) gui.OpenPopup("sceneShow");
        gui.Tooltip("What this view shows");
        if (gui.Popup("sceneShow"))
        {
            void Item(string label, ref bool on)
            {
                if (gui.MenuItem(label, shortcut: on ? "on" : "")) on = !on;
            }
            Item("Grid", ref _showGrid);
            Item("Axes", ref _showAxes);
            Item("Effects", ref _showEffects);
            Item("Smooth edges", ref _smoothEdges);
            gui.Tooltip("Smooths edges and leaves over several frames, in scenes with camera effects (a Volume)");
            Item("Icons", ref _showIcons);
            Item("Debug", ref _showDebug);
            Item("Camera preview", ref _showCameraPreview);
            gui.NextItemWidth(140);
            gui.Dropdown("Show", ref _debugView, DebugViews.Names);
            gui.Tooltip("What this view shows: the finished picture, or one part of it (each surface's colour, normals, the light alone, shadows, overdraw...) to see why something looks as it does");
            gui.NextItemWidth(140);
            gui.Slider("Exposure", ref _exposure, -4, 4);
            gui.Tooltip("Brighter or darker than this view meters for itself (stops). The game's camera is not changed");
            gui.NextItemWidth(140);
            gui.Slider("Fly speed", ref _flySpeed, 0.1f, 10);
            gui.Tooltip("How fast WASD goes: 1 is by the height above the ground. Scrolling while holding the right button changes it too");
            if (gui.Menu("Saved Views")) { DrawSavedViews(gui); gui.EndMenu(); }
            if (gui.MenuItem("Reset View")) (_camera, _flySpeed) = (OrbitCamera.DefaultFor(Editor.Scenes.Active), 1);
            gui.EndContextMenu();
        }
        gui.SameLine();
        if (gui.Button("Frame")) FrameSelected();
        gui.Tooltip("Frame the selection (F). Click: select · Drag: orbit · Right-drag: look · WASD: fly (Q down, E up, Shift faster) · Shift+drag: pan · Scroll: zoom · Right button + scroll: flying speed");
    }

    protected override void OnGui(Gui gui)
    {
        DrawToolbar(gui);

        var size = gui.AvailableSize;
        if (size.X < 2 || size.Y < 2 || _target is null) return;

        FollowPrefab();
        var scene = Editor.Scenes.Active;
        if (Editor.Scenes.EditingPrefab is null && _viewed != (Editor.Scenes.Path ?? ""))
        {
            // Another scene: a flat one is looked at straight on, and others are not.
            _viewed = Editor.Scenes.Path ?? "";
            var flat = OrbitCamera.FlatEye(scene) is not null;
            if (flat) _camera = OrbitCamera.DefaultFor(scene);
            else if (_camera.Flat) _camera = OrbitCamera.Default;
        }
        var selected = Editor.Selection.Objects.OfType<Entity>().Where(e => e.Scene == scene).ToList();
        var density = Editor.Graphics.PixelDensity;
        _camera = Surveyed(_camera, scene);
        var viewProjection = _camera.ViewProjection(size.X / size.Y);
        FeedbackPreview.Tick(scene, Editor.PlayMode.IsPlaying);
        ClothPreview.Tick(selected, Editor.PlayMode.IsPlaying);
        TrailPreview.Tick(selected, Editor.PlayMode.IsPlaying);
        ParticlePreview.Tick(selected, Editor.PlayMode.IsPlaying); // what's selected plays, so you see what you're editing
        // (only where a volume has the picture finished as light anyway: smoothing alone would put a plain scene through that, and change its colours)
        var smooth = _smoothEdges && _showEffects && scene.Active<Volume>().Any(v => v.Enabled) ? Antialiasing.TAA : Antialiasing.None;
        _target.Render((int)(size.X * density), (int)(size.Y * density), context =>
        {
            using (FeedbackPreview.Showing(scene))      // on for this picture only
            using (Daylight(scene))
            using (DebugViews.Use((DebugView)Math.Clamp(_debugView, 0, DebugViews.Names.Length - 1)))
                SceneRenderer.Render(context, scene, _camera.ViewOf(size.X / size.Y, Background, _showEffects, smooth) with { EditingExposure = _exposure });
            // (Looking straight on, the grid stands up.)
            if (_showGrid) context.DrawLines(_showAxes && !_camera.Flat ? GridWithAxes : PlainGrid, _camera.Flat ? Matrix4x4.CreateRotationX(MathF.PI / 2) * viewProjection : viewProjection);
            if (_showAxes) context.DrawLines(AxisGizmo, viewProjection);
            SceneRenderer.DrawGizmos(context, scene, selected, viewProjection);
            if (_showDebug) DebugDrawing.DrawLines(context, viewProjection);
        });

        var input = gui.Viewport("##scene", _target, size);
        if (PrefabCommands.DroppedPrefab(gui) is { } prefab)
        {
            // Placed on what the mouse points at, or on the level ground (or in front of the camera, looking at the sky).
            var ray = SceneRenderer.ScreenRay(input.MousePosition, size, viewProjection);
            var onGround = MathF.Abs(ray.Direction.Y) > 1e-4f && -ray.Origin.Y / ray.Direction.Y is > 0 and < 500 and var t ? ray.At(t) : _camera.Target;
            PrefabCommands.Place(Editor, prefab, position: SceneRenderer.Surface(scene, ray) is { } on ? on.Point : onGround);
        }
        // Cameras and lights get clickable icons (under the move/rotate/scale handles); a click on one beats the meshes behind it.
        var icons = _showIcons ? SceneIcons.Place(scene, viewProjection, size) : [];
        SceneIcons.Draw(gui, icons, selected, input.Hovered && !input.LeftDown ? input.MousePosition : null);
        if (_showDebug)
        {
            DebugDrawing.DrawLabels(gui, viewProjection, size, Vector2.One);
            if (!Editor.PlayMode.IsPlaying) Debug.Advance(); // a game's frames take away what was drawn for one frame; editing has none
        }
        var building = LevelTools.Update(gui, Editor, selected, input, size, _camera.Position, viewProjection, _tool, _space);
        if (building) input = input with { LeftDown = false }; // a corner of a block, or a new block being drawn, has the mouse
        if (AnimationTools.Update(gui, Editor, input, size, _camera.Position, viewProjection, _tool, _space)) input = input with { LeftDown = false, Clicked = false }; // a bone has the mouse
        if (LevelTools.Busy || AnimationTools.Busy) _gizmo.Cancel();                  // (its own handles are out instead)
        else if (_gizmo.Update(gui, Editor, input, size, _camera.Position, viewProjection, _tool, _space))
            input = input with { LeftDown = false }; // the handle has the mouse: don't also orbit or pick
        if (SplineTools.Update(gui, Editor, selected, input, size, _camera.Position, viewProjection))
            input = input with { LeftDown = false }; // a spline point has the mouse: don't also orbit or pick
        if (GridTools.Update(gui, Editor, selected, input, size, viewProjection))
            input = input with { LeftDown = false }; // the grid brush has the mouse: don't also orbit or pick
        if (TilemapTools.Update(gui, Editor, selected, input, size, viewProjection))
            input = input with { LeftDown = false }; // the tile brush has the mouse
        if (NatureTools.Update(gui, Editor, selected, input, size, viewProjection))
            input = input with { LeftDown = false }; // the nature painter's brush has the mouse: don't also orbit or pick
        var brush = TerrainTools.Hover(gui, selected, input.MousePosition, size, viewProjection);
        if (selected.All(e => e.Get<Terrain>() is null)) TerrainTools.Cancel(Editor);
        if (TerrainTools.Stroke(Editor, input.Hovered ? brush : null, input.LeftDown, input.Modifiers.HasFlag(KeyModifiers.Shift)))
            input = input with { LeftDown = false }; // the brush has the mouse: don't also orbit or pick
        if (DetectClick(input) && !LevelTools.Busy && !AnimationTools.Holds)
            Select(SceneIcons.Pick(icons, input.MousePosition) ?? SceneRenderer.Pick(scene, SceneRenderer.ScreenRay(input.MousePosition, size, viewProjection)), input.Modifiers);
        if (_showCameraPreview) DrawCameraPreview(gui, scene, selected, size, density);
        var dragging = input.MouseDelta != Vector2.Zero && (input.LeftDown || input.MiddleDown || input.RightDown);
        var zooming = input.Scroll != 0 && !input.RightDown;
        if (!_camera.Flat && (zooming || _wandered && dragging))
        {
            _camera = Aimed(_camera, scene);
            _wandered = false;
        }
        var moved = _camera.Apply(input, size.Y);
        _camera = zooming && !_camera.Flat ? AboveGround(_camera, moved, scene) : moved;
        if (input.Scroll != 0 && input.RightDown)
        {
            _flySpeed = Math.Clamp(_flySpeed * MathF.Pow(1.15f, input.Scroll), 0.1f, 10);
            _speedShownUntil = Environment.TickCount64 + 1200;
        }
        if (Environment.TickCount64 < _speedShownUntil) gui.OverlayText(new Vector2(12, size.Y - 26), $"Flying speed ×{_flySpeed:0.0#}", new Vector4(1, 1, 1, 0.9f));
        // WASD flies while the pointer is over the view (or a drag started in it); 1, 2 and 3 pick the tools there, where W and E are for moving.
        var over = input.Hovered || input.Active;
        var now = System.Diagnostics.Stopwatch.GetTimestamp();
        var seconds = _flownAt == 0 ? 0.016f : Math.Min((float)System.Diagnostics.Stopwatch.GetElapsedTime(_flownAt, now).TotalSeconds, 0.1f);
        _flownAt = now;
        var flying = gui.FlyKeys(over, out var fast);
        _camera = _camera.Fly(flying, seconds, fast, _camera.FlySpeed * _flySpeed);
        if (flying != Vector3.Zero || dragging && input.RightDown) _wandered = true;   // (not a drag to pan or orbit: those keep hold of what they have)
        if (over)
        {
            if (gui.KeyPressed("_1")) _tool = TransformTool.Move;
            if (gui.KeyPressed("_2")) _tool = TransformTool.Rotate;
            if (gui.KeyPressed("_3")) _tool = TransformTool.Scale;
        }
        Pivot = _camera.Target;
    }

    /// <summary>The widest a camera preview gets, in pixels.</summary>
    public const float PreviewWidth = 300;

    /// <summary>What the selected camera sees, in the bottom-right corner (like Unity's camera preview).</summary>
    void DrawCameraPreview(Gui gui, Scene scene, List<Entity> selected, Vector2 size, float density)
    {
        var camera = selected.Where(e => e.IsActiveInHierarchy()).Select(e => e.Get<Camera>()).FirstOrDefault(c => c is { Enabled: true });
        if (camera is null || _cameraTarget is null) return;
        const float aspect = 16f / 9f, margin = 12;
        var width = MathF.Min(PreviewWidth, size.X * 0.4f);
        var height = width / aspect;
        if (width < 60 || height + 2 * margin > size.Y) return;
        _cameraTarget.Render((int)(width * density), (int)(height * density), context =>
        {
            var (eyeView, eye) = camera.EyeView();
            SceneRenderer.Render(context, scene, SceneView.From(eye, eyeView, camera.Projection(aspect), camera.Background, sky: camera.Clear == CameraClear.Sky, fog: !camera.Orthographic, antialiasing: camera.Antialiasing) with { CameraId = camera.Entity!.Id });
        });
        var min = new Vector2(size.X - width - margin, size.Y - height - margin);
        var max = min + new Vector2(width, height);
        gui.OverlayRect(min - new Vector2(2), max + new Vector2(2), new Vector4(0.05f, 0.05f, 0.06f, 0.9f), 3);
        gui.OverlayImage(_cameraTarget, min, max);
        gui.OverlayRect(min, max, new Vector4(0.75f, 0.78f, 0.85f, 1), thickness: 1);
        gui.OverlayText(min + new Vector2(6, 4), camera.Entity!.Name, new Vector4(1, 1, 1, 0.9f));
    }

    /// <summary>A left press and release on the viewport without dragging (drags orbit instead).</summary>
    bool DetectClick(ViewportInput input)
    {
        if (input.LeftDown)
        {
            if (!_leftWasDown) _dragDistance = 0;
            _dragDistance += input.MouseDelta.Length();
        }
        var released = _leftWasDown && !input.LeftDown;
        _leftWasDown = input.LeftDown;
        return released && _dragDistance <= ClickTolerance && input.Hovered;
    }

    void Select(Entity? hit, KeyModifiers modifiers)
    {
        var additive = modifiers.HasFlag(KeyModifiers.Primary) || modifiers.HasFlag(KeyModifiers.Shift);
        if (hit is null)
        {
            if (!additive) Editor.Selection.Clear();
        }
        else if (additive) Editor.Selection.Toggle(hit);
        else Editor.Selection.Select(hit);
    }
}
