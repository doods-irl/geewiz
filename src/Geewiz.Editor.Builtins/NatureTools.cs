using System.Diagnostics;
using System.Numerics;

namespace Geewiz.Editor.Builtins;

/// <summary>What the nature painter's brush does when you drag in the Scene view.</summary>
public enum NatureTool { Off, Paint, Erase }

/// <summary>
/// The nature painter in the Scene view: with a <see cref="PaintedInstances"/> selected and a tool on, dragging paints things from its palette onto the ground
/// (a terrain, or a flat surface at the height you click) or erases them. Right-drag still orbits, Shift pans. A whole stroke is one undo step, and the things
/// are written to the layer's <c>.scatter</c> file when it ends.
/// </summary>
public static class NatureTools
{
    // Per thread: the editor draws on one thread, and tests on many at once.
    [ThreadStatic] static NatureTool _tool;
    [ThreadStatic] static float? _size, _density;
    [ThreadStatic] static int _brush;
    [ThreadStatic] static bool _whole, _onlySelected, _wasDown;
    [ThreadStatic] static Stroke? _stroke;
    [ThreadStatic] static long _last;
    [ThreadStatic] static int _seed;

    public static NatureTool Tool { get => _tool; set => _tool = value; }

    /// <summary>How wide the brush is, in metres.</summary>
    public static float Size { get => _size ?? 6f; set => _size = Math.Clamp(value, 0.25f, 200); }

    /// <summary>How many places each square metre of the brush tries each time it paints: more fills faster (spacing still keeps things apart).</summary>
    public static float Density { get => _density ?? 0.3f; set => _density = Math.Clamp(value, 0.01f, 10); }

    /// <summary>The palette brush being painted.</summary>
    public static int Brush { get => _brush; set => _brush = Math.Max(0, value); }

    /// <summary>Paint with any brush of the palette (by weight and what suits the ground) instead of the chosen one.</summary>
    public static bool WholePalette { get => _whole; set => _whole = value; }

    /// <summary>Erase only the chosen brush's things.</summary>
    public static bool OnlySelected { get => _onlySelected; set => _onlySelected = value; }

    /// <summary>Where the brush is on the ground as of the last frame (for the Inspector, and tests).</summary>
    public static Vector3? Hovered { get; private set; }

    /// <summary>How often a held brush paints, in seconds.</summary>
    public const float Interval = 0.05f;

    static readonly Vector4 PaintTint = new(0.45f, 0.95f, 0.5f, 1), EraseTint = new(1f, 0.4f, 0.35f, 1);

    sealed class Stroke(PaintedInstances layer, NatureTool tool)
    {
        public readonly PaintedInstances Layer = layer;
        public readonly NatureTool Tool = tool;
        public readonly List<ScatterInstance> Added = [], Removed = [];
        public readonly RandomStream Random = new((ulong)(uint)Interlocked.Increment(ref _seed) * 2654435761UL + (ulong)Environment.TickCount);
        public float Elapsed = Interval; // paints at once, then every Interval
    }

    /// <summary>
    /// Every frame: shows the brush on the ground under the mouse and works it. Returns true while the brush has the mouse (so the view doesn't also orbit or pick).
    /// </summary>
    public static bool Update(Gui gui, IEditorContext editor, IEnumerable<Entity> selected, ViewportInput input, Vector2 size, Matrix4x4 viewProjection, float? deltaSeconds = null)
    {
        var layer = selected.Select(e => e.Get<PaintedInstances>()).FirstOrDefault(p => p is { Enabled: true });
        if (layer is null || _tool == NatureTool.Off || editor.PlayMode.State != PlayState.Editing || layer.Entity?.Scene is not { } scene)
        {
            Cancel(editor);
            Hovered = null;
            return false;
        }

        var now = Stopwatch.GetTimestamp();
        var dt = deltaSeconds ?? (_last == 0 ? 0.016f : Math.Min((float)Stopwatch.GetElapsedTime(_last, now).TotalSeconds, 0.1f));
        _last = now;

        var shift = input.Modifiers.HasFlag(KeyModifiers.Shift);
        var hit = input.Hovered && !shift ? Ground(scene, layer, SceneRenderer.ScreenRay(input.MousePosition, size, viewProjection)) : null;
        Hovered = hit;
        var pressed = input.LeftDown && !_wasDown;
        _wasDown = input.LeftDown;

        var used = _stroke is not null;
        if (pressed && hit is not null && _stroke is null)
        {
            _stroke = new Stroke(layer, _tool);
            used = true;
        }
        if (_stroke is { } stroke)
        {
            if (input.LeftDown)
            {
                used = true;
                stroke.Elapsed += dt;
                if (hit is { } at && stroke.Elapsed >= Interval)
                {
                    stroke.Elapsed = 0;
                    Work(stroke, at);
                }
            }
            else Finish(editor);
        }

        if (hit is { } point) DrawBrush(gui, layer, point, size, viewProjection);
        return used;
    }

    /// <summary>One dab of the held brush at a point of ground.</summary>
    static void Work(Stroke stroke, Vector3 at)
    {
        var layer = stroke.Layer;
        if (stroke.Tool == NatureTool.Erase)
        {
            stroke.Removed.AddRange(layer.Erase(at, Size, _onlySelected && !_whole ? Math.Min(_brush, layer.Palette.Count - 1) : null));
            return;
        }
        if (layer.Palette.Count == 0) return;
        var attempts = Math.Clamp((int)MathF.Round(Density * MathF.PI * Size * Size), 1, 400);
        stroke.Added.AddRange(layer.Paint(at, Size, attempts, _whole ? -1 : Math.Min(_brush, layer.Palette.Count - 1), stroke.Random));
    }

    static void Finish(IEditorContext editor)
    {
        if (_stroke is not { } stroke) return;
        _stroke = null;
        if (stroke.Added.Count == 0 && stroke.Removed.Count == 0) return;
        var (layer, added, removed) = (stroke.Layer, stroke.Added, stroke.Removed);
        EnsureFile(editor, layer);
        layer.Save();
        editor.Undo.Record(new UndoableAction(stroke.Tool == NatureTool.Erase ? "Erase Things" : "Paint Things",
            () => { layer.Apply(added, removed); layer.Save(); editor.Scenes.MarkDirty(); },
            () => { layer.Apply(removed, added); layer.Save(); editor.Scenes.MarkDirty(); }));
        editor.Scenes.MarkDirty();
    }

    /// <summary>Gives a layer a file to live in (<c>Assets/Scatter/&lt;name&gt;.scatter</c>) when it has none and the project is known.</summary>
    public static void EnsureFile(IEditorContext editor, PaintedInstances layer)
    {
        if (!string.IsNullOrEmpty(layer.Data) || (editor.Project.Root ?? Textures.ProjectRoot) is not { } root) return;
        var name = string.Concat((layer.Entity?.Name ?? "Painted").Where(c => !Path.GetInvalidFileNameChars().Contains(c))).Trim();
        if (name.Length == 0) name = "Painted";
        var relative = $"Assets/Scatter/{name}{ScatterData.Extension}";
        for (var n = 2; File.Exists(Path.Combine(root, relative)); n++) relative = $"Assets/Scatter/{name} {n}{ScatterData.Extension}";
        layer.Data = relative;
    }

    /// <summary>Lets go of a stroke in progress (the layer was deselected, or the tool turned off).</summary>
    public static void Cancel(IEditorContext editor)
    {
        Finish(editor);
        _wasDown = false;
    }

    // ---------------------------------------------------------------- the ground

    /// <summary>
    /// Where a ray meets the ground a brush can paint on: the nearest of the terrains and the scene's meshes (not the painted things), else the flat plane at the
    /// layer's own height.
    /// </summary>
    public static Vector3? Ground(Scene scene, PaintedInstances layer, Ray ray)
    {
        if (Surface(scene, ray, layer.Entity) is { } point) return point;
        // Nothing solid under the mouse: the flat plane at the layer's height.
        var plane = layer.Entity?.Transform.WorldPosition().Y ?? 0;
        if (MathF.Abs(ray.Direction.Y) < 1e-6f) return null;
        var along = (plane - ray.Origin.Y) / ray.Direction.Y;
        return along > 0 && along < 5000 ? ray.Origin + ray.Direction * along : null;
    }

    /// <summary>Where a ray first meets one of the scene's terrains or meshes (as drawn: it needs no colliders), leaving out <paramref name="except"/>; null if it meets none.</summary>
    public static Vector3? Surface(Scene scene, Ray ray, Entity? except = null)
    {
        var best = float.MaxValue;
        Vector3? point = null;
        foreach (var entity in scene.All())
        {
            if (!entity.IsActiveInHierarchy()) continue;
            if (entity.Get<Terrain>() is { Enabled: true } terrain && terrain.Raycast(ray.Origin, ray.Direction, 5000, out var onTerrain, out var distance) && distance < best)
                (best, point) = (distance, onTerrain);
            if (entity.Get<MeshRenderer>() is not { Enabled: true } renderer || entity.Get<MeshInstances>() is { Enabled: true } || entity == except) continue;
            var world = renderer.DrawMatrix();
            if (!Matrix4x4.Invert(world, out var inverse)) continue;
            var local = ray.Transform(inverse);
            if (renderer.Mesh().Raycast(local, out var t) && Vector3.Distance(ray.Origin, Vector3.Transform(local.At(t), world)) is var d && d < best)
                (best, point) = (d, Vector3.Transform(local.At(t), world));
        }
        return point;
    }

    // ---------------------------------------------------------------- drawing

    static void DrawBrush(Gui gui, PaintedInstances layer, Vector3 centre, Vector2 size, Matrix4x4 viewProjection)
    {
        var tint = _tool == NatureTool.Erase ? EraseTint : PaintTint;
        var ground = layer.TerrainGround();
        var ring = new Vector2[48];
        for (var i = 0; i < ring.Length; i++)
        {
            var angle = i * MathF.Tau / ring.Length;
            var p = centre + new Vector3(MathF.Cos(angle), 0, MathF.Sin(angle)) * Size;
            p.Y = (ground(p.X, p.Z, centre.Y) ?? (centre.Y, Vector3.UnitY)).Height + 0.08f;
            var clip = Vector4.Transform(new Vector4(p, 1), viewProjection);
            if (clip.W <= 0.01f) return;
            ring[i] = new Vector2((clip.X / clip.W + 1) / 2 * size.X, (1 - clip.Y / clip.W) / 2 * size.Y);
        }
        gui.OverlayPolyline(ring, tint, closed: true, thickness: 2f);
    }
}
