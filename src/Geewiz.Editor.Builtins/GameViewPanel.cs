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

    RenderTexture? _target;

    static readonly bool LogScale = Environment.GetEnvironmentVariable("GEEWIZ_LOG_FPS") is { Length: > 0 };
    float _loggedScale = 1;
    ResolutionScaler? _scaler;
    long _lastFrame;

    /// <summary>
    /// How much of the window's pixels the game is drawn at: the project's Render Scale; and in a built game, less than that while it can't keep
    /// up (adaptive resolution), so a heavy scene still runs smoothly.
    /// </summary>
    float RenderScaleNow()
    {
        var settings = GraphicsSettings.Current;
        var scale = Math.Clamp(settings.RenderScale, 0.25f, 1f);
        if (!Editor.IsPlayer || !settings.AdaptiveResolution) return scale;
        var now = System.Diagnostics.Stopwatch.GetTimestamp();
        if (_scaler is null || MathF.Abs(_scaler.Maximum - scale) > 1e-4f) _scaler = new ResolutionScaler(MathF.Min(ResolutionScaler.DefaultMinimum, scale), scale);
        else if (_lastFrame != 0) _scaler.Frame((float)System.Diagnostics.Stopwatch.GetElapsedTime(_lastFrame, now).TotalSeconds);
        _lastFrame = now;
        if (LogScale && MathF.Abs(_scaler.Scale - _loggedScale) >= 0.02f)
        {
            _loggedScale = _scaler.Scale;
            Geewiz.Core.Log.Info($"Adaptive resolution: drawing at {_scaler.Scale * 100:0}% of the window's pixels.");
        }
        return _scaler.Scale;
    }

    [Persist] bool _showDebug = true;

    protected override void OnOpen() => _target = Editor.Graphics.CreateRenderTexture();

    protected override void OnClose() => _target?.Dispose();

    protected override void OnGui(Gui gui)
    {
        if (Editor.IsPlayer) _preset = 0; // a built game fills its window
        _preset = Math.Clamp(_preset, 0, GameViewPreset.All.Length - 1);
        var preset = GameViewPreset.All[_preset];
        var scene = Editor.Scenes.Active;
        var camera = scene.All().Where(e => e.IsActiveInHierarchy()).SelectMany(e => e.Components.OfType<Camera>()).FirstOrDefault(c => c.Enabled);

        var play = Editor.PlayMode;
        if (!Editor.IsPlayer) // a built game has no header: just the picture
        {
            gui.NextItemWidth(190);
            gui.Dropdown("##resolution", ref _preset, GameViewPreset.DisplayNames);
            gui.SameLine();
            gui.Toggle("Debug", ref _showDebug);
            gui.Tooltip("Show what scripts draw with Debug.DrawLine, DrawSphere, DrawText and the rest (the editor only: a built game doesn't)");
            gui.SameLine();
            if (camera is null) gui.Text("No camera in the scene: add one with GameObject > Camera.", TextTone.Warning);
            else if (play.State == PlayState.Editing) gui.Text($"Showing {camera.Entity!.Name}. Not playing.", TextTone.Muted);
            else gui.Text($"{(play.State == PlayState.Paused ? "Paused" : "Playing")}  ·  frame {play.Frame}  ·  {play.Time:F2} s", TextTone.Success);
        }

        var area = gui.AvailableSize;
        if (area.X < 2 || area.Y < 2 || _target is null) return;

        var shown = preset.Aspect is { } aspect ? Viewports.Fit(area, aspect) : area;
        var pixels = preset.Resolution ?? Vector2.Max(shown * Editor.Graphics.PixelDensity * RenderScaleNow(), new Vector2(2));
        var showDebug = _showDebug && !Editor.IsPlayer && camera is not null;
        var cameraMatrix = camera is null ? Matrix4x4.Identity : camera.View() * camera.Projection(pixels.X / pixels.Y);
        _target.Render((int)pixels.X, (int)pixels.Y, context =>
        {
            if (camera is null)
            {
                context.Clear(NoCameraBackground);
                return;
            }
            var viewProjection = camera.View() * camera.Projection(pixels.X / pixels.Y);
            var (eyeView, eye) = camera.EyeView();
            SceneRenderer.Render(context, scene, SceneView.From(eye, eyeView, camera.Projection(pixels.X / pixels.Y), camera.Background, sky: camera.Clear == CameraClear.Sky, antialiasing: camera.Antialiasing));
            if (showDebug) DebugDrawing.DrawLines(context, viewProjection);
        });
        var input = gui.Viewport("##game", _target, area, preset.Aspect);
        Screen.SetGameView(input.Origin, shown, pixels); // for Input.MousePosition, Camera.ScreenPointToRay, ...
        DrawUI(gui, scene, input, shown, pixels);
        if (showDebug) DebugDrawing.DrawLabels(gui, cameraMatrix, pixels, shown / pixels);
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
            UISystem.HandlePointer(scene, pixels, pointer, input.LeftDown);
            UINavigation.Update(scene, pixels); // gamepad and keyboard in menus
        }
        var painter = new OverlayPainter(gui, toScreen);
        UISystem.Draw(scene, pixels, painter);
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
        foreach (var element in Editor.Selection.Objects.OfType<Entity>().SelectMany(e => e.Components.OfType<UIElement>()))
            if (element.Entity?.Scene == scene)
                gui.OverlayRect(element.ScreenPosition * toScreen, (element.ScreenPosition + element.ScreenSize) * toScreen, SelectionOutline, 0, 1.5f);
    }

    static readonly Vector4 SelectionOutline = new(1f, 0.62f, 0.15f, 1f);

    /// <summary>Draws game UI with the Gui's overlay, scaling game pixels to the panel.</summary>
    sealed class OverlayPainter(Gui gui, Vector2 scale) : IUIPainter
    {
        public void Rect(Vector2 min, Vector2 max, Vector4 color, float cornerRadius) => gui.OverlayRect(min * scale, max * scale, color, cornerRadius * scale.Y);
        public void RectOutline(Vector2 min, Vector2 max, Vector4 color, float cornerRadius, float thickness) =>
            gui.OverlayRect(min * scale, max * scale, color, cornerRadius * scale.Y, MathF.Max(1, thickness * scale.Y));
        public void Text(Vector2 position, string text, float size, Vector4 color) => gui.OverlayText(position * scale, text, color, size * scale.Y);
        public Vector2 Measure(string text, float size) => gui.MeasureText(text, size * scale.Y) / scale;
    }
}
