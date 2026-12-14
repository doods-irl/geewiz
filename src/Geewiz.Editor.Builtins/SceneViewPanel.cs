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

    public static OrbitCamera Default => new(Vector3.Zero, Yaw: 45f, Pitch: 30f, Distance: 14f);

    /// <summary>
    /// The view "Reset View" goes to for a scene. A scene floating beside a body in the Universe has that body straight ahead of a camera looking along −Z, so the
    /// reset looks that way (from +Z, level) and the planet, its rings and their shadows are in the middle of the view; every other scene uses <see cref="Default"/>.
    /// </summary>
    public static OrbitCamera DefaultFor(Scene? scene) =>
        scene is { Universe: { UseUniverse: true, Mode: UniverseAnchorMode.Space, Focus.Length: > 0 } } ? Default with { Yaw = 0, Pitch = 0 } : Default;

    /// <summary>From the target to the camera.</summary>
    Vector3 Offset
    {
        get
        {
            float yaw = float.DegreesToRadians(Yaw), pitch = float.DegreesToRadians(Pitch);
            return new Vector3(MathF.Cos(pitch) * MathF.Sin(yaw), MathF.Sin(pitch), MathF.Cos(pitch) * MathF.Cos(yaw)) * Distance;
        }
    }

    public Vector3 Position => Target + Offset;

    public Matrix4x4 View => Matrix4x4.CreateLookAt(Position, Target, Vector3.UnitY);

    /// <summary>The view with the camera itself at the origin, exact however far the target is from the world's centre (see <see cref="SceneView.From"/>).</summary>
    public Matrix4x4 EyeView => Matrix4x4.CreateLookAt(Vector3.Zero, -Offset, Vector3.UnitY);

    /// <summary>What the Scene view shows from this camera.</summary>
    public SceneView ViewOf(float aspect, Vector4 background, bool effects) =>
        SceneView.From(Position, EyeView, Projection(aspect), background, sky: effects, fog: effects, postProcessing: effects);

    public Matrix4x4 Projection(float aspect) =>
        Matrix4x4.CreatePerspectiveFieldOfView(float.DegreesToRadians(FieldOfViewDegrees), MathF.Max(aspect, 0.01f),
            MathF.Max(0.05f, Distance * 0.001f), MathF.Max(2000f, Distance * 4f));   // framing a kilometre of terrain still shows all of it

    public Matrix4x4 ViewProjection(float aspect) => View * Projection(aspect);

    /// <summary>
    /// Flies the camera: <paramref name="move"/> is x right, y up, z forward (the way it looks, so looking down and going forward dives). The faster the further out it is
    /// looking, so a pebble and a mountain range can both be got round; <paramref name="fast"/> is four times that.
    /// </summary>
    public OrbitCamera Fly(Vector3 move, float seconds, bool fast)
    {
        if (move == Vector3.Zero || seconds <= 0) return this;
        var forward = Vector3.Normalize(Target - Position);
        var right = Vector3.Normalize(Vector3.Cross(forward, Vector3.UnitY));
        var way = right * move.X + Vector3.UnitY * move.Y + forward * move.Z;
        if (way.LengthSquared() > 1) way = Vector3.Normalize(way);           // going two ways at once is no faster
        var speed = Math.Clamp(Distance * 0.7f, 4f, 600f) * (fast ? 4 : 1);
        return this with { Target = Target + way * speed * seconds };
    }

    /// <summary>
    /// Left-drag orbits, right-drag looks around from where the camera is, Shift+drag (either button) or middle-drag pans, scroll zooms.
    /// <paramref name="viewportHeight"/> (logical pixels) makes panning track the cursor.
    /// </summary>
    public OrbitCamera Apply(ViewportInput input, float viewportHeight)
    {
        var camera = this;
        var delta = input.MouseDelta;
        var panning = input.MiddleDown || ((input.LeftDown || input.RightDown) && input.Modifiers.HasFlag(KeyModifiers.Shift));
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

        if (input.Scroll != 0)
            camera = camera with { Distance = Math.Clamp(camera.Distance * MathF.Pow(0.88f, input.Scroll), MinDistance, MaxDistance) };

        return camera;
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

    long _flownAt;
    [Persist] float _exposure;
    [Persist] OrbitCamera _camera = OrbitCamera.Default;
    [Persist] bool _showGrid = true;
    [Persist] bool _showDebug = true;
    [Persist] bool _showAxes = true;
    [Persist] bool _showEffects = true;
    [Persist] int _debugView;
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
        var selected = Editor.Selection.Objects.OfType<Entity>().ToList();
        if (selected.Count == 0) return;
        var bounds = BoundingBox.FromPoints(selected.SelectMany(e => SceneRenderer.WorldBounds(e).Corners()));
        var radius = MathF.Max(bounds.Size.Length() * 0.5f, 0.25f);
        _camera = _camera with { Target = bounds.Center, Distance = radius / MathF.Sin(float.DegreesToRadians(OrbitCamera.FieldOfViewDegrees) / 2) * 1.1f };
    }

    /// <summary>
    /// A short row that fits a narrow view: the tool, the axes it works along, what the view shows (a menu) and Frame. Everything else about the view is a key or a gesture,
    /// listed on Frame's tooltip.
    /// </summary>
    void DrawToolbar(Gui gui)
    {
        if (gui.Button(_tool + "##tool")) gui.OpenPopup("sceneTool");
        gui.Tooltip("The handles on what's selected: move (1), rotate (2) or scale (3). Hold Cmd/Ctrl while dragging to snap");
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
            Item("Icons", ref _showIcons);
            Item("Debug", ref _showDebug);
            Item("Camera preview", ref _showCameraPreview);
            gui.NextItemWidth(140);
            gui.Dropdown("Show", ref _debugView, DebugViews.Names);
            gui.Tooltip("What this view shows: the finished picture, or one part of it (each surface's colour, normals, the light alone, shadows, overdraw...) to see why something looks as it does");
            gui.NextItemWidth(140);
            gui.Slider("Exposure", ref _exposure, -4, 4);
            gui.Tooltip("Brighter or darker than this view meters for itself (stops). The game's camera is not changed");
            if (gui.MenuItem("Reset View")) _camera = OrbitCamera.DefaultFor(Editor.Scenes.Active);
            gui.EndContextMenu();
        }
        gui.SameLine();
        if (gui.Button("Frame")) FrameSelected();
        gui.Tooltip("Frame the selection (F). Click: select · Drag: orbit · Right-drag: look · WASD: fly (Q down, E up, Shift faster) · Shift+drag: pan · Scroll: zoom");
    }

    protected override void OnGui(Gui gui)
    {
        DrawToolbar(gui);

        var size = gui.AvailableSize;
        if (size.X < 2 || size.Y < 2 || _target is null) return;

        var scene = Editor.Scenes.Active;
        var selected = Editor.Selection.Objects.OfType<Entity>().Where(e => e.Scene == scene).ToList();
        var density = Editor.Graphics.PixelDensity;
        var viewProjection = _camera.ViewProjection(size.X / size.Y);
        ParticlePreview.Tick(selected, Editor.PlayMode.IsPlaying); // what's selected plays, so you see what you're editing
        _target.Render((int)(size.X * density), (int)(size.Y * density), context =>
        {
            using (DebugViews.Use((DebugView)Math.Clamp(_debugView, 0, DebugViews.Names.Length - 1)))
                SceneRenderer.Render(context, scene, _camera.ViewOf(size.X / size.Y, Background, _showEffects) with { EditingExposure = _exposure });
            if (_showGrid) context.DrawLines(_showAxes ? GridWithAxes : PlainGrid, viewProjection);
            if (_showAxes) context.DrawLines(AxisGizmo, viewProjection);
            SceneRenderer.DrawGizmos(context, scene, selected, viewProjection);
            if (_showDebug) DebugDrawing.DrawLines(context, viewProjection);
        });

        var input = gui.Viewport("##scene", _target, size);
        if (PrefabCommands.DroppedPrefab(gui) is { } prefab)
        {
            // Placed where the mouse points on the ground (or in front of the camera, looking at the sky).
            var ray = SceneRenderer.ScreenRay(input.MousePosition, size, viewProjection);
            var onGround = MathF.Abs(ray.Direction.Y) > 1e-4f && -ray.Origin.Y / ray.Direction.Y is > 0 and < 500 and var t ? ray.At(t) : _camera.Target;
            PrefabCommands.Place(Editor, prefab, position: onGround);
        }
        // Cameras and lights get clickable icons (under the move/rotate/scale handles); a click on one beats the meshes behind it.
        var icons = _showIcons ? SceneIcons.Place(scene, viewProjection, size) : [];
        SceneIcons.Draw(gui, icons, selected, input.Hovered && !input.LeftDown ? input.MousePosition : null);
        if (_showDebug)
        {
            DebugDrawing.DrawLabels(gui, viewProjection, size, Vector2.One);
            if (!Editor.PlayMode.IsPlaying) Debug.Advance(); // a game's frames take away what was drawn for one frame; editing has none
        }
        if (_gizmo.Update(gui, Editor, input, size, _camera.Position, viewProjection, _tool, _space))
            input = input with { LeftDown = false }; // the handle has the mouse: don't also orbit or pick
        if (SplineTools.Update(gui, Editor, selected, input, size, _camera.Position, viewProjection))
            input = input with { LeftDown = false }; // a spline point has the mouse: don't also orbit or pick
        if (GridTools.Update(gui, Editor, selected, input, size, viewProjection))
            input = input with { LeftDown = false }; // the grid brush has the mouse: don't also orbit or pick
        if (NatureTools.Update(gui, Editor, selected, input, size, viewProjection))
            input = input with { LeftDown = false }; // the nature painter's brush has the mouse: don't also orbit or pick
        var brush = TerrainTools.Hover(gui, selected, input.MousePosition, size, viewProjection);
        if (selected.All(e => e.Get<Terrain>() is null)) TerrainTools.Cancel(Editor);
        if (TerrainTools.Stroke(Editor, input.Hovered ? brush : null, input.LeftDown, input.Modifiers.HasFlag(KeyModifiers.Shift)))
            input = input with { LeftDown = false }; // the brush has the mouse: don't also orbit or pick
        if (DetectClick(input))
            Select(SceneIcons.Pick(icons, input.MousePosition) ?? SceneRenderer.Pick(scene, SceneRenderer.ScreenRay(input.MousePosition, size, viewProjection)), input.Modifiers);
        if (_showCameraPreview) DrawCameraPreview(gui, scene, selected, size, density);
        _camera = _camera.Apply(input, size.Y);
        // WASD flies while the pointer is over the view (or a drag started in it); 1, 2 and 3 pick the tools there, where W and E are for moving.
        var over = input.Hovered || input.Active;
        var now = System.Diagnostics.Stopwatch.GetTimestamp();
        var seconds = _flownAt == 0 ? 0.016f : Math.Min((float)System.Diagnostics.Stopwatch.GetElapsedTime(_flownAt, now).TotalSeconds, 0.1f);
        _flownAt = now;
        _camera = _camera.Fly(gui.FlyKeys(over, out var fast), seconds, fast);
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
            SceneRenderer.Render(context, scene, SceneView.From(eye, eyeView, camera.Projection(aspect), camera.Background, sky: camera.Clear == CameraClear.Sky, antialiasing: camera.Antialiasing) with { CameraId = camera.Entity!.Id });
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
