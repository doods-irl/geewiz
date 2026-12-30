using System.Numerics;

namespace Geewiz.Editor.Builtins;

/// <summary>A target resolution or aspect for the Game view.</summary>
/// <param name="Aspect">Width/height to keep; null fills the panel.</param>
/// <param name="Resolution">Exact pixel size to render at (scaled to fit); null uses the panel's size.</param>
public sealed record GameViewPreset(string Name, float? Aspect, Vector2? Resolution = null)
{
    public static readonly GameViewPreset[] All =
    [
        new("Free Aspect", null),
        new("16:9", 16f / 9f),
        new("16:10", 16f / 10f),
        new("4:3", 4f / 3f),
        new("1920×1080", 16f / 9f, new Vector2(1920, 1080)),
        new("1280×720", 16f / 9f, new Vector2(1280, 720)),
        new("1080×1920 (portrait)", 9f / 16f, new Vector2(1080, 1920)),
    ];

    static readonly string[] Names = [.. All.Select(p => p.Name)];
    public static IReadOnlyList<string> DisplayNames => Names;
}

/// <summary>The scene through its first active Camera, at a chosen resolution or aspect.</summary>
[Panel("Game", Id = "geewiz.game", Zone = DockZone.Center, OpenByDefault = true, MenuOrder = 11)]
public sealed class GameViewPanel : EditorPanel
{
    static readonly Vector4 NoCameraBackground = new(0.08f, 0.08f, 0.09f, 1f);

    [Persist] int _preset;
    [Persist] int _debugView;

    /// <summary>A debug view for a run of the game from the command line (<c>GEEWIZ_DEBUG_VIEW=Normals</c>): for comparing pictures without the editor.</summary>
    static readonly DebugView PlayerDebugView = Enum.TryParse<DebugView>(Environment.GetEnvironmentVariable("GEEWIZ_DEBUG_VIEW"), true, out var view) ? view : DebugView.Lit;

    RenderTexture? _target;
    static readonly string? Benchmark = Environment.GetEnvironmentVariable("GEEWIZ_CAMERA_BENCHMARK");
    int _benchmarkFrame;

    // A fixed frame path, independent of the speed of the GPU. Only overrides
    // the rendered player pose, never the camera component or simulation.
    internal static (float Yaw, float Offset) BenchmarkPose(int frame)
    {
        int i = (frame - 60) % 180;
        if (i < 0 || i >= 150) return default;
        float t = i / 150f;
        return (Pan * 0.21f * MathF.Sin(2 * MathF.PI * t) + (i >= 120 ? .58f : 0), 2 * MathF.Sin(MathF.PI * t));
    }

    /// <summary>GEEWIZ_CAMERA_BENCHMARK_PAN=6: the swing that many times wider in the same frames, for a fast pan (TAA under quick turns).</summary>
    static readonly float Pan = float.TryParse(Environment.GetEnvironmentVariable("GEEWIZ_CAMERA_BENCHMARK_PAN"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var pan) && pan > 0 ? pan : 1;

    // A lighting comparison needs constant sampling and continuous temporal history.
    static readonly bool LandscapePreview = Environment.GetEnvironmentVariable("GEEWIZ_LANDSCAPE_PREVIEW") == "1";
    static readonly bool LogScale = Environment.GetEnvironmentVariable("GEEWIZ_LOG_FPS") is { Length: > 0 };
    float _loggedScale = 1;
    ResolutionScaler? _scaler;
    long _lastFrame, _warmFrom;

    /// <summary>
    /// How much of the window's pixels the game is drawn at: the project's Render Scale; and in a built game, less than that while it can't keep
    /// up (adaptive resolution), so a heavy scene still runs smoothly.
    /// </summary>
    float RenderScaleNow()
    {
        var settings = GraphicsSettings.Current;
        var scale = Math.Clamp(settings.RenderScale, 0.25f, 1f);
        if (!Editor.IsPlayer || !settings.AdaptiveResolution || Benchmark != null || LandscapePreview) return scale;
        var now = System.Diagnostics.Stopwatch.GetTimestamp();
        if (_scaler is null || MathF.Abs(_scaler.Maximum - scale) > 1e-4f) _scaler = new ResolutionScaler(MathF.Min(ResolutionScaler.DefaultMinimum, scale), scale);
        // The first seconds are loading and building shaders, not what the picture costs. Counted, they drop the resolution at the start, and it then climbs back a
        // step every couple of seconds, the whole picture jumping at each.
        if (_warmFrom == 0) _warmFrom = now;
        if (_lastFrame != 0 && System.Diagnostics.Stopwatch.GetElapsedTime(_warmFrom, now).TotalSeconds > 10) _scaler.Frame((float)System.Diagnostics.Stopwatch.GetElapsedTime(_lastFrame, now).TotalSeconds);
        _lastFrame = now;
        if (LogScale && MathF.Abs(_scaler.Scale - _loggedScale) >= 0.02f)
        {
            _loggedScale = _scaler.Scale;
            Geewiz.Core.Log.Info($"Adaptive resolution: drawing at {_scaler.Scale * 100:0}% of the window's pixels.");
        }
        return _scaler.Scale;
    }

    [Persist] bool _showDebug = true;
    [Persist] bool _showNavigation;

    /// <summary>
    /// The size to draw a picture <paramref name="height"/> pixels tall at, for a view of <paramref name="display"/> device pixels: smooth, exactly that tall and as wide as the
    /// view's shape; sharp, the nearest height that goes into the view a whole number of times (each pixel then that many screen pixels square), and the size to show it at
    /// (in logical pixels). A view smaller than the height asked for is drawn at its own size.
    /// </summary>
    public static (Vector2? Pixels, Vector2? Shown) LowResolution(Vector2 display, int height, CameraUpscale upscale, float density)
    {
        height = Math.Max(height, 16);
        if (display.Y <= height) return (null, null);
        if (upscale == CameraUpscale.Smooth)
            return (new Vector2(MathF.Max(1, MathF.Round(display.X * height / display.Y)), height), null);
        var scale = MathF.Max(1, MathF.Round(display.Y / height));
        if (display.Y / scale < height * 0.75f || display.X / scale < 1) scale = MathF.Max(1, MathF.Floor(display.Y / height));
        var pixels = Vector2.Max(new Vector2(MathF.Floor(display.X / scale), MathF.Floor(display.Y / scale)), Vector2.One);
        return (pixels, pixels * scale / MathF.Max(density, 0.01f));
    }

    protected override void OnOpen()
    {
        _target = Editor.Graphics.CreateGameTexture();
        _pictures = new UIPictures(Editor.Graphics.CreateRenderTexture);
    }

    protected override void OnClose()
    {
        _target?.Dispose();
        _pictures?.Dispose();
    }

    UIPictures? _pictures;

    protected override void OnGui(Gui gui)
    {
        if (Editor.IsPlayer) _preset = 0; // a built game fills its window
        _preset = Math.Clamp(_preset, 0, GameViewPreset.All.Length - 1);
        var preset = GameViewPreset.All[_preset];
        var scene = Editor.Scenes.Active;
        var camera = Camera.MainIn(scene);

        var play = Editor.PlayMode;
        if (!Editor.IsPlayer) // a built game has no header: just the picture
        {
            gui.NextItemWidth(190);
            gui.Dropdown("##resolution", ref _preset, GameViewPreset.DisplayNames);
            gui.SameLine();
            gui.Toggle("Debug", ref _showDebug);
            gui.SameLine();
            gui.Toggle("Navigation", ref _showNavigation);
            gui.Tooltip("How a gamepad moves round the menus showing: an arrow for each direction from each control, the first highlighted control ringed, red stubs where a direction leads nowhere, and controls a gamepad can't reach outlined in red");
            gui.SameLine();
            gui.NextItemWidth(130);
            gui.Dropdown("##show", ref _debugView, DebugViews.Names);
            gui.Tooltip("What the Game view shows: the finished picture, or one part of it (each surface's colour, normals, the light alone, shadows, overdraw...). A built game always shows the finished picture");
            gui.Tooltip("Show what scripts draw with Debug.DrawLine, DrawSphere, DrawText and the rest (the editor only: a built game doesn't)");
            gui.SameLine();
            if (camera is null) gui.Text("No camera in the scene: add one with GameObject > Camera.", TextTone.Warning);
            else if (play.State == PlayState.Editing) gui.Text($"Showing {camera.Entity!.Name}. Not playing.", TextTone.Muted);
            else gui.Text($"{(play.State == PlayState.Paused ? "Paused" : "Playing")}  ·  frame {play.Frame}  ·  {play.Time:F2} s", TextTone.Success);
        }

        var area = gui.AvailableSize;
        if (area.X < 2 || area.Y < 2 || _target is null) return;

        var shown = preset.Aspect is { } aspect ? Viewports.Fit(area, aspect) : area;
        var benchmark = Editor.IsPlayer && Benchmarking.Active;
        var pixels = benchmark ? Benchmarking.Size : preset.Resolution ?? Vector2.Max(shown * Editor.Graphics.PixelDensity * RenderScaleNow(), new Vector2(2));
        // A camera that draws at a pixel height of its own: that many lines, scaled up to the view (sharp: by a whole number, so every pixel is the same size).
        var (lowPixels, exact) = benchmark || camera is not { PixelHeight: > 0 } low ? (null, null) : LowResolution(shown * Editor.Graphics.PixelDensity, low.PixelHeight, low.Upscale, Editor.Graphics.PixelDensity);
        var uiPixels = pixels;
        if (lowPixels is { } drawn)
        {
            uiPixels = shown * Editor.Graphics.PixelDensity;
            pixels = drawn;
            if (exact is { } image) { shown = image; uiPixels = image * Editor.Graphics.PixelDensity; }
        }
        // A lens that bends the picture squeezes the middle of a wider one into it: drawn larger, so the middle stays sharp.
        else if (!benchmark && camera?.Bend is { } bent) pixels *= Math.Clamp(bent.Stretch(pixels.X / pixels.Y), 1, 1.6f);
        _target.Sharp = lowPixels is not null && camera!.Upscale == CameraUpscale.Sharp;
        var showDebug = _showDebug && !Editor.IsPlayer && camera is not null;
        var cameraMatrix = camera is null ? Matrix4x4.Identity : camera.View() * camera.Projection(pixels.X / pixels.Y);
        _pictures?.Render(scene, RenderScaleNow());
        _target.Render((int)pixels.X, (int)pixels.Y, context =>
        {
            if (camera is null)
            {
                context.Clear(NoCameraBackground);
                return;
            }
            var viewProjection = camera.View() * camera.Projection(pixels.X / pixels.Y);
            var (eyeView, eye) = camera.EyeView();
            var aa = camera.Antialiasing;
            if (Editor.IsPlayer && Benchmarking.Active && play.State == PlayState.Playing)
            {
                // The benchmark's camera path, from wherever the scene's camera is (only the picture moves: the camera component and the game are left alone).
                var (yaw, pitch, offset) = Benchmarking.Pose(Benchmarking.Frame);
                Matrix4x4.Invert(eyeView, out var cameraToWorld);
                eye += Vector3.TransformNormal(offset, cameraToWorld);
                eyeView *= Matrix4x4.CreateRotationY(float.DegreesToRadians(-yaw)) * Matrix4x4.CreateRotationX(float.DegreesToRadians(pitch));
                Benchmarking.Drawn();
            }
            else if (Editor.IsPlayer && Benchmark != null && Enum.TryParse<Antialiasing>(Benchmark, true, out var mode) && Enum.IsDefined(mode))
            {
                aa = mode;
                var pose = BenchmarkPose(_benchmarkFrame++);
                eye += Vector3.TransformNormal(Vector3.UnitX, Matrix4x4.Transpose(eyeView)) * pose.Offset;
                eyeView *= Matrix4x4.CreateRotationY(pose.Yaw);
            }
            using (DebugViews.Use(Editor.IsPlayer ? PlayerDebugView : (DebugView)Math.Clamp(_debugView, 0, DebugViews.Names.Length - 1)))
                SceneRenderer.Render(context, scene, SceneView.From(eye, eyeView, camera.Projection(pixels.X / pixels.Y), camera.Background, sky: camera.Clear == CameraClear.Sky, fog: !camera.Orthographic, antialiasing: aa) with { CameraId = camera.Entity!.Id });
            if (showDebug) DebugDrawing.DrawLines(context, viewProjection, camera);
        });
        var input = exact is { } exactSize ? gui.Viewport("##game", _target, area, exactSize) : gui.Viewport("##game", _target, area, preset.Aspect);
        // (Mouse positions and the UI are in the view's own pixels, however few the picture is drawn with: menus stay crisp on a pixelated game.)
        Screen.SetGameView(input.Origin, shown, uiPixels); // for Input.MousePosition, Camera.ScreenPointToRay, ...
        DrawUI(gui, scene, input, shown, uiPixels);
        if (showDebug) DebugDrawing.DrawLabels(gui, cameraMatrix, pixels, shown / pixels, camera);
    }

    /// <summary>
    /// The scene's UI over the game: laid out in game pixels and drawn scaled to the panel. While playing, the
    /// mouse works it (hover, press, click, drag). Selected UI elements get an outline.
    /// </summary>
    void DrawUI(Gui gui, Scene scene, ViewportInput input, Vector2 shown, Vector2 pixels)
    {
        if (pixels.X < 1 || pixels.Y < 1) return;
        var toScreen = shown / pixels; // game pixels → panel pixels
        if (Editor.PlayMode.State == PlayState.Playing)
        {
            Vector2? pointer = input.Hovered || input.LeftDown ? input.MousePosition / toScreen : null;
            UISystem.HandlePointer(scene, pixels, pointer, input.LeftDown,input.Scroll,input.ScrollH);
            UINavigation.Update(scene, pixels); // gamepad and keyboard in menus
        }
        TextSetter.BeginFrame();
        var painter = new OverlayPainter(gui, toScreen, MathF.Max(0.5f, Editor.Graphics.PixelDensity), _pictures);
        UISystem.Draw(scene, pixels, painter);
        painter.Flush();
        if (Editor.PlayMode.State != PlayState.Editing)
        {
            // Loading: a thin progress bar (if the loading scene wants one), and the fade between scenes.
            if (Game.IsLoading && scene.Kind == SceneKind.Loading && scene.Loading.ShowProgressBar)
            {
                var (y, height) = (shown.Y - 10, 4f);
                gui.OverlayRect(new System.Numerics.Vector2(20, y), new System.Numerics.Vector2(shown.X - 20, y + height), new System.Numerics.Vector4(1, 1, 1, 0.15f), 2);
                gui.OverlayRect(new System.Numerics.Vector2(20, y), new System.Numerics.Vector2(20 + (shown.X - 40) * Game.LoadProgress, y + height), new System.Numerics.Vector4(1, 1, 1, 0.85f), 2);
            }
            if (Game.Fade > 0) gui.OverlayRect(System.Numerics.Vector2.Zero, shown, new System.Numerics.Vector4(0, 0, 0, Game.Fade));
        }
        if (_showNavigation && !Editor.IsPlayer) DrawNavigation(gui, scene, pixels, toScreen);
        foreach (var element in Editor.Selection.Objects.OfType<Entity>().SelectMany(e => e.Components.OfType<UIElement>()))
            if (element.Entity?.Scene == scene)
                gui.OverlayRect(element.ScreenPosition * toScreen, (element.ScreenPosition + element.ScreenSize) * toScreen, SelectionOutline, 0, 1.5f);
    }

    static readonly Vector4 SelectionOutline = new(1f, 0.62f, 0.15f, 1f);

    /// <summary>The menus' controller navigation over the picture (<see cref="UINavigation.Map"/>).</summary>
    static void DrawNavigation(Gui gui, Scene scene, Vector2 pixels, Vector2 toScreen)
    {
        var map = UINavigation.Map(scene, pixels);
        if (map.Links.Count == 0) return;
        var arrow = new Vector4(0.35f, 0.8f, 1f, 0.9f);
        var deadEnd = new Vector4(1f, 0.3f, 0.25f, 0.9f);
        Vector2 Centre(UIElement e) => (e.ScreenPosition + e.ScreenSize / 2) * toScreen;
        Vector2 Edge(UIElement e, NavigationDirection d)
        {
            var (min, max) = (e.ScreenPosition * toScreen, (e.ScreenPosition + e.ScreenSize) * toScreen);
            var c = (min + max) / 2;
            return d switch { NavigationDirection.Up => new(c.X, min.Y), NavigationDirection.Down => new(c.X, max.Y), NavigationDirection.Left => new(min.X, c.Y), _ => new(max.X, c.Y) };
        }
        foreach (var link in map.Links)
        {
            if (link.Nudges) continue;
            var start = Edge(link.From, link.Direction);
            if (link.To is not { } to)
            {
                var stub = link.Direction switch { NavigationDirection.Up => new Vector2(0, -8), NavigationDirection.Down => new Vector2(0, 8), NavigationDirection.Left => new Vector2(-8, 0), _ => new Vector2(8, 0) };
                gui.OverlayLine(start, start + stub, deadEnd, 2);
                continue;
            }
            // Offset each way's arrow a little to its own side, so an up and a down between the same two controls don't sit on top of each other.
            var end = Centre(to);
            var side = Vector2.Normalize(new Vector2(-(end - start).Y, (end - start).X) + new Vector2(1e-4f)) * 3;
            var (a, b) = (start + side, end + side);
            gui.OverlayLine(a, b, arrow, 1.5f);
            var dir = Vector2.Normalize(b - a + new Vector2(1e-4f));
            var normal = new Vector2(-dir.Y, dir.X);
            gui.OverlayTriangle(b, b - dir * 9 + normal * 4, b - dir * 9 - normal * 4, arrow);
        }
        if (map.First is { } first) gui.OverlayCircle(Centre(first), MathF.Max(first.ScreenSize.X, first.ScreenSize.Y) * toScreen.Y * 0.6f, new Vector4(0.4f, 1f, 0.5f, 0.9f), false, 2);
        foreach (var lost in map.Unreachable)
            gui.OverlayRect(lost.ScreenPosition * toScreen, (lost.ScreenPosition + lost.ScreenSize) * toScreen, deadEnd, 0, 2);
    }

    /// <summary>
    /// Draws game UI with the Gui's overlay, scaling game pixels to the panel. It is all noted first and drawn by <see cref="Flush"/>: by then every letter the
    /// frame needs is in the letter textures, which are sent to the graphics card once.
    /// </summary>
    sealed class OverlayPainter(Gui gui, Vector2 scale, float density, UIPictures? pictures) : IUIPainter
    {
        enum Kind { Rect, Outline, Triangle, Shape, Glyphs, Clip, EndClip }
        readonly record struct Step(Kind Kind, Vector2 A, Vector2 B, Vector2 C, Vector4 Color, float Rounding, float Thickness, int From, int To);

        [ThreadStatic] static List<Step>? _steps;
        [ThreadStatic] static List<GlyphQuad>? _glyphs;
        [ThreadStatic] static List<UIVertex>? _corners;
        [ThreadStatic] static List<(Texture? Image, RenderTexture? Rendered)>? _sources;
        readonly List<UIVertex> _shapes = Start(_corners ??= []);
        readonly List<(Texture? Image, RenderTexture? Rendered)> _filled = Start(_sources ??= []);
        readonly List<Step> _list = Start(_steps ??= []);
        readonly List<GlyphQuad> _letters = Start(_glyphs ??= []);
        readonly bool _sets = gui.DrawsGlyphs;

        static List<T> Start<T>(List<T> list) { list.Clear(); return list; }
        void Add(Kind kind, Vector2 a = default, Vector2 b = default, Vector2 c = default, Vector4 color = default, float rounding = 0, float thickness = 0) =>
            _list.Add(new Step(kind, a * scale, b * scale, c * scale, color, rounding * scale.Y, thickness * scale.Y, 0, 0));

        public bool Kerns => _sets;
        public void PushClip(Vector2 min, Vector2 max) => Add(Kind.Clip, min, max);
        public void PopClip() => Add(Kind.EndClip);
        public void Rect(Vector2 min, Vector2 max, Vector4 color, float cornerRadius) => Add(Kind.Rect, min, max, color: color, rounding: cornerRadius);
        public void RectOutline(Vector2 min, Vector2 max, Vector4 color, float cornerRadius, float thickness) => Add(Kind.Outline, min, max, color: color, rounding: cornerRadius, thickness: thickness);
        public void Triangle(Vector2 a, Vector2 b, Vector2 c, Vector4 color) => Add(Kind.Triangle, a, b, c, color);
        public void Shape(in UISource source, List<UIVertex> triangles)
        {
            var rendered = source.Texture is null ? pictures?.For(source) : null;
            if (triangles.Count == 0 || rendered is null && (source.Camera is not null || source.Map is not null)) return; // not drawn yet
            var from = _shapes.Count;
            foreach (var v in triangles) _shapes.Add(v with { Position = v.Position * scale });
            _filled.Add((source.Texture, rendered));
            _list.Add(new Step(Kind.Shape, default, default, default, default, _filled.Count - 1, 0, from, _shapes.Count));
        }

        public void Text(Vector2 position, string text, float size, Vector4 color) => Text(position, text, size, color, default);
        public Vector2 Measure(string text, float size) => Measure(text, size, default);

        public void Text(Vector2 position, string text, float size, Vector4 color, in TextLook look)
        {
            var from = _letters.Count;
            if (_sets) TextSetter.Set(position * scale * density, text, size * scale.Y * density, color, look.Scaled(scale.Y * density), _letters);
            else { Flush(); gui.OverlayText(position * scale, text, color, size * scale.Y); return; }
            if (_letters.Count > from) _list.Add(new Step(Kind.Glyphs, default, default, default, default, 0, 0, from, _letters.Count));
        }

        public Vector2 Measure(string text, float size, in TextLook look) =>
            _sets ? TextSetter.Measure(text, size * scale.Y * density, look.Scaled(scale.Y * density)) / (scale * density) : gui.MeasureText(text, size * scale.Y) / scale;

        public void Flush()
        {
            TextSetter.EndFrame();
            var letters = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_letters);
            var corners = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_shapes);
            foreach (var s in _list)
                switch (s.Kind)
                {
                    case Kind.Rect: gui.OverlayRect(s.A, s.B, s.Color, s.Rounding); break;
                    case Kind.Outline: gui.OverlayRect(s.A, s.B, s.Color, s.Rounding, MathF.Max(1, s.Thickness)); break;
                    case Kind.Triangle: gui.OverlayTriangle(s.A, s.B, s.C, s.Color); break;
                    case Kind.Shape: gui.OverlayShape(corners[s.From..s.To], _filled[(int)s.Rounding].Image, _filled[(int)s.Rounding].Rendered); break;
                    case Kind.Glyphs: gui.OverlayGlyphs(letters[s.From..s.To], density); break;
                    case Kind.Clip: gui.PushOverlayClip(s.A, s.B); break;
                    case Kind.EndClip: gui.PopOverlayClip(); break;
                }
            _list.Clear();
            _letters.Clear();
            _shapes.Clear();
            _filled.Clear();
        }
    }
}
