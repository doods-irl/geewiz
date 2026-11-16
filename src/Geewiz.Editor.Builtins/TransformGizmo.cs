using System.Numerics;

namespace Geewiz.Editor.Builtins;

public enum TransformTool { Move, Rotate, Scale }

/// <summary>Whether move and rotate handles follow the world axes or the selected object's own axes.</summary>
public enum TransformSpace { Global, Local }

/// <summary>Projection and intersection helpers for the gizmo (pure math, so it can be tested).</summary>
public static class GizmoMath
{
    /// <summary>World point to viewport pixels (top-left origin). False when the point is behind the camera.</summary>
    public static bool TryProject(Vector3 world, Matrix4x4 viewProjection, Vector2 viewport, out Vector2 screen)
    {
        var clip = Vector4.Transform(new Vector4(world, 1), viewProjection);
        if (clip.W <= 1e-4f)
        {
            screen = default;
            return false;
        }
        var ndc = new Vector2(clip.X, clip.Y) / clip.W;
        screen = new Vector2((ndc.X + 1) * 0.5f * viewport.X, (1 - ndc.Y) * 0.5f * viewport.Y);
        return true;
    }

    public static float DistanceToSegment(Vector2 point, Vector2 a, Vector2 b)
    {
        var ab = b - a;
        var lengthSquared = ab.LengthSquared();
        if (lengthSquared < 1e-6f) return Vector2.Distance(point, a);
        var t = Math.Clamp(Vector2.Dot(point - a, ab) / lengthSquared, 0, 1);
        return Vector2.Distance(point, a + ab * t);
    }

    /// <summary>True when <paramref name="point"/> is inside the convex polygon (corners in order, either winding).</summary>
    public static bool InsideConvex(Vector2 point, ReadOnlySpan<Vector2> corners)
    {
        var sign = 0;
        for (var i = 0; i < corners.Length; i++)
        {
            var a = corners[i];
            var b = corners[(i + 1) % corners.Length];
            var cross = (b.X - a.X) * (point.Y - a.Y) - (b.Y - a.Y) * (point.X - a.X);
            var s = Math.Sign(cross);
            if (s == 0) continue;
            if (sign == 0) sign = s;
            else if (s != sign) return false;
        }
        return true;
    }

    /// <summary>
    /// The parameter along a line (point + t·direction, direction normalized) closest to a ray, or NaN when
    /// they're nearly parallel (dragging along an axis that points at the camera).
    /// </summary>
    public static float ClosestOnLine(Ray ray, Vector3 linePoint, Vector3 lineDirection)
    {
        var d = Vector3.Normalize(ray.Direction);
        var w0 = ray.Origin - linePoint;
        var b = Vector3.Dot(d, lineDirection);
        var denominator = 1 - b * b;
        if (denominator < 1e-4f) return float.NaN;
        return (Vector3.Dot(lineDirection, w0) - b * Vector3.Dot(d, w0)) / denominator;
    }

    public static bool IntersectPlane(Ray ray, Vector3 planePoint, Vector3 normal, out Vector3 hit)
    {
        hit = default;
        var denominator = Vector3.Dot(ray.Direction, normal);
        if (MathF.Abs(denominator) < 1e-6f) return false;
        var t = Vector3.Dot(planePoint - ray.Origin, normal) / denominator;
        if (t < 0) return false;
        hit = ray.At(t);
        return true;
    }

    /// <summary>Angle from <paramref name="from"/> to <paramref name="to"/> around <paramref name="axis"/>, in radians (right-handed).</summary>
    public static float SignedAngle(Vector3 from, Vector3 to, Vector3 axis) =>
        MathF.Atan2(Vector3.Dot(Vector3.Cross(from, to), axis), Vector3.Dot(from, to));

    public static float Snap(float value, float step) => MathF.Round(value / step) * step;

    /// <summary>Two unit vectors perpendicular to <paramref name="axis"/> and to each other.</summary>
    public static (Vector3 U, Vector3 V) Perpendiculars(Vector3 axis)
    {
        var helper = MathF.Abs(axis.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX;
        var u = Vector3.Normalize(Vector3.Cross(helper, axis));
        return (u, Vector3.Cross(axis, u));
    }
}

/// <summary>
/// Move / rotate / scale handles for the selected entities, drawn as a 2D overlay on the Scene view.
/// One instance per Scene view; it remembers the drag in progress. Each drag is one undo step.
/// Holding Cmd/Ctrl snaps: 1 unit, 15°, or 0.1 scale.
/// </summary>
public sealed class TransformGizmo
{
    public const float HandleLength = 95f; // logical pixels, whatever the zoom
    public const float PickRadius = 9f;
    public const float MoveSnap = 1f, RotateSnapDegrees = 15f, ScaleSnap = 0.1f;

    public enum Handle { None, X, Y, Z, XY, YZ, XZ, Uniform }

    static readonly Vector4[] AxisColors = [new(0.93f, 0.3f, 0.3f, 1f), new(0.45f, 0.85f, 0.35f, 1f), new(0.35f, 0.55f, 1f, 1f)];
    static readonly Vector4 HighlightColor = new(1f, 0.85f, 0.25f, 1f);
    static readonly Vector4 CenterColor = new(0.9f, 0.9f, 0.92f, 1f);

    sealed record Snapshot(Entity Entity, Vector3 Position, Vector3 Rotation, Vector3 Scale, Vector3 WorldPosition, Quaternion WorldRotation);

    Handle _active;
    TransformTool _activeTool;
    bool _wasLeftDown;
    List<Snapshot> _start = [];
    Vector3 _pivot;
    Vector3[] _axes = [Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ];
    float _startParameter;
    Vector3 _startHit;
    bool _hasStartHit;
    Vector2 _startMouse;
    string _feedback = "";

    public Handle Hovered { get; private set; }
    public bool IsDragging => _active != Handle.None;

    /// <summary>
    /// Draws the handles and handles dragging them. Returns true when the gizmo owns the left mouse button
    /// this frame (over a handle, or dragging one), so the view shouldn't also orbit or pick.
    /// </summary>
    public bool Update(Gui gui, IEditorContext editor, ViewportInput input, Vector2 viewport, Vector3 cameraPosition,
        Matrix4x4 viewProjection, TransformTool tool, TransformSpace space)
    {
        var wasDragging = IsDragging;
        var pressed = input.LeftDown && !_wasLeftDown;
        _wasLeftDown = input.LeftDown;

        var targets = TopMost(editor.Selection.Objects.OfType<Entity>().Where(e => e.Scene == editor.Scenes.Active)).ToList();
        if (targets.Count == 0)
        {
            Cancel();
            return wasDragging;
        }

        if (!IsDragging)
        {
            _pivot = targets.Aggregate(Vector3.Zero, (sum, e) => sum + e.Transform.WorldPosition()) / targets.Count;
            var basis = space == TransformSpace.Local || tool == TransformTool.Scale ? targets[^1].Transform.WorldRotation() : Quaternion.Identity;
            _axes = [Vector3.Transform(Vector3.UnitX, basis), Vector3.Transform(Vector3.UnitY, basis), Vector3.Transform(Vector3.UnitZ, basis)];
        }

        if (!GizmoMath.TryProject(_pivot, viewProjection, viewport, out var pivotScreen)) return wasDragging;
        var length = HandleWorldLength(_pivot, cameraPosition, viewProjection, viewport);
        var ray = SceneRenderer.ScreenRay(input.MousePosition, viewport, viewProjection);
        var currentTool = IsDragging ? _activeTool : tool;

        Hovered = IsDragging || !input.Hovered ? Handle.None : HitTest(currentTool, input.MousePosition, pivotScreen, length, viewProjection, viewport);

        if (!IsDragging && pressed && Hovered != Handle.None) Begin(targets, Hovered, currentTool, ray, input.MousePosition);
        if (IsDragging)
        {
            if (input.LeftDown) Drag(ray, input.MousePosition, pivotScreen, length, viewProjection, viewport, input.Modifiers.HasFlag(KeyModifiers.Primary));
            else End(editor);
        }

        Draw(gui, currentTool, pivotScreen, length, viewProjection, viewport);
        if (IsDragging && _feedback.Length > 0) gui.OverlayText(input.MousePosition + new Vector2(16, 12), _feedback, HighlightColor);

        return wasDragging || IsDragging || (Hovered != Handle.None && !input.LeftDown);
    }

    /// <summary>How long the handles are in world units at <paramref name="pivot"/>, so they're <see cref="HandleLength"/> pixels on screen.</summary>
    public static float HandleWorldLength(Vector3 pivot, Vector3 cameraPosition, Matrix4x4 viewProjection, Vector2 viewport) =>
        HandleLength * WorldPerPixel(pivot, cameraPosition, viewProjection, viewport);

    static float WorldPerPixel(Vector3 point, Vector3 cameraPosition, Matrix4x4 viewProjection, Vector2 viewport)
    {
        // Measure how far one pixel is at the pivot's depth by projecting a point one unit to the side.
        var right = Vector3.Cross(point - cameraPosition, Vector3.UnitY);
        right = right.LengthSquared() > 1e-8f ? Vector3.Normalize(right) : Vector3.UnitX;
        if (!GizmoMath.TryProject(point, viewProjection, viewport, out var a) || !GizmoMath.TryProject(point + right, viewProjection, viewport, out var b))
            return 0.01f;
        return 1f / MathF.Max(Vector2.Distance(a, b), 1e-3f);
    }

    // ---------------------------------------------------------------- hit testing

    Handle HitTest(TransformTool tool, Vector2 mouse, Vector2 pivot, float length, Matrix4x4 vp, Vector2 viewport)
    {
        if (tool == TransformTool.Scale && Vector2.Distance(mouse, pivot) <= PickRadius + 2) return Handle.Uniform;

        if (tool == TransformTool.Move)
        {
            foreach (var (handle, u, v) in Planes())
            {
                var corners = PlaneCorners(u, v, length, vp, viewport);
                if (corners is not null && GizmoMath.InsideConvex(mouse, corners)) return handle;
            }
        }

        var best = Handle.None;
        var bestDistance = PickRadius;
        for (var i = 0; i < 3; i++)
        {
            float distance;
            if (tool == TransformTool.Rotate)
            {
                distance = RingDistance(mouse, _axes[i], length, vp, viewport);
            }
            else
            {
                if (!GizmoMath.TryProject(_pivot + _axes[i] * length, vp, viewport, out var end) || Vector2.Distance(pivot, end) < 10) continue;
                distance = GizmoMath.DistanceToSegment(mouse, pivot, end);
            }
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = Handle.X + i;
            }
        }
        return best;
    }

    IEnumerable<(Handle Handle, int U, int V)> Planes() => [(Handle.XY, 0, 1), (Handle.YZ, 1, 2), (Handle.XZ, 0, 2)];

    Vector2[]? PlaneCorners(int u, int v, float length, Matrix4x4 vp, Vector2 viewport)
    {
        float a = length * 0.18f, b = length * 0.42f;
        Vector3[] world =
        [
            _pivot + _axes[u] * a + _axes[v] * a, _pivot + _axes[u] * b + _axes[v] * a,
            _pivot + _axes[u] * b + _axes[v] * b, _pivot + _axes[u] * a + _axes[v] * b,
        ];
        var screen = new Vector2[4];
        for (var i = 0; i < 4; i++)
            if (!GizmoMath.TryProject(world[i], vp, viewport, out screen[i])) return null;
        return screen;
    }

    Vector2[] RingPoints(Vector3 axis, float radius, Matrix4x4 vp, Vector2 viewport)
    {
        const int segments = 64;
        var (u, v) = GizmoMath.Perpendiculars(axis);
        var points = new List<Vector2>(segments);
        for (var i = 0; i < segments; i++)
        {
            var angle = MathF.Tau * i / segments;
            if (GizmoMath.TryProject(_pivot + (u * MathF.Cos(angle) + v * MathF.Sin(angle)) * radius, vp, viewport, out var p)) points.Add(p);
        }
        return [.. points];
    }

    float RingDistance(Vector2 mouse, Vector3 axis, float radius, Matrix4x4 vp, Vector2 viewport)
    {
        var points = RingPoints(axis, radius, vp, viewport);
        var best = float.MaxValue;
        for (var i = 0; i < points.Length; i++)
            best = MathF.Min(best, GizmoMath.DistanceToSegment(mouse, points[i], points[(i + 1) % points.Length]));
        return best;
    }

    // ---------------------------------------------------------------- dragging

    void Begin(List<Entity> targets, Handle handle, TransformTool tool, Ray ray, Vector2 mouse)
    {
        _active = handle;
        _activeTool = tool;
        _startMouse = mouse;
        _feedback = "";
        _hasStartHit = false;
        _start = [.. targets.Select(e => new Snapshot(e, e.Transform.Position, e.Transform.Rotation, e.Transform.Scale,
            e.Transform.WorldPosition(), e.Transform.WorldRotation()))];

        if (handle is >= Handle.X and <= Handle.Z)
        {
            var axis = _axes[handle - Handle.X];
            _startParameter = GizmoMath.ClosestOnLine(ray, _pivot, axis);
            if (tool == TransformTool.Rotate) _hasStartHit = GizmoMath.IntersectPlane(ray, _pivot, axis, out _startHit);
        }
        else if (handle is Handle.XY or Handle.YZ or Handle.XZ)
        {
            _hasStartHit = GizmoMath.IntersectPlane(ray, _pivot, PlaneNormal(handle), out _startHit);
        }
    }

    Vector3 PlaneNormal(Handle plane) => plane switch
    {
        Handle.XY => _axes[2],
        Handle.YZ => _axes[0],
        _ => _axes[1],
    };

    void Drag(Ray ray, Vector2 mouse, Vector2 pivotScreen, float length, Matrix4x4 vp, Vector2 viewport, bool snap)
    {
        switch (_activeTool)
        {
            case TransformTool.Move: DragMove(ray, snap); break;
            case TransformTool.Rotate: DragRotate(ray, mouse, snap); break;
            case TransformTool.Scale: DragScale(mouse, pivotScreen, length, vp, viewport, snap); break;
        }
    }

    void DragMove(Ray ray, bool snap)
    {
        Vector3 delta;
        if (_active is >= Handle.X and <= Handle.Z)
        {
            var axis = _axes[_active - Handle.X];
            var t = GizmoMath.ClosestOnLine(ray, _pivot, axis);
            if (float.IsNaN(t) || float.IsNaN(_startParameter)) return;
            var amount = t - _startParameter;
            if (snap) amount = GizmoMath.Snap(amount, MoveSnap);
            delta = axis * amount;
        }
        else
        {
            if (!_hasStartHit || !GizmoMath.IntersectPlane(ray, _pivot, PlaneNormal(_active), out var hit)) return;
            delta = hit - _startHit;
            if (snap)
            {
                var (u, v) = _active switch { Handle.XY => (0, 1), Handle.YZ => (1, 2), _ => (0, 2) };
                delta = _axes[u] * GizmoMath.Snap(Vector3.Dot(delta, _axes[u]), MoveSnap) + _axes[v] * GizmoMath.Snap(Vector3.Dot(delta, _axes[v]), MoveSnap);
            }
        }

        foreach (var s in _start) s.Entity.Transform.SetWorldPosition(s.WorldPosition + delta);
        _feedback = $"{delta.X:0.##}, {delta.Y:0.##}, {delta.Z:0.##}";
    }

    void DragRotate(Ray ray, Vector2 mouse, bool snap)
    {
        var axis = _axes[_active - Handle.X];
        float angle;
        if (MathF.Abs(Vector3.Dot(Vector3.Normalize(ray.Direction), axis)) > 0.12f && _hasStartHit && GizmoMath.IntersectPlane(ray, _pivot, axis, out var hit))
            angle = GizmoMath.SignedAngle(_startHit - _pivot, hit - _pivot, axis);
        else
            angle = float.DegreesToRadians((mouse.X - _startMouse.X) * 0.5f); // ring seen edge-on: drag sideways instead

        if (snap) angle = float.DegreesToRadians(GizmoMath.Snap(float.RadiansToDegrees(angle), RotateSnapDegrees));
        var turn = Quaternion.CreateFromAxisAngle(axis, angle);

        foreach (var s in _start)
        {
            s.Entity.Transform.SetWorldRotation(Quaternion.Normalize(turn * s.WorldRotation));
            if (_start.Count > 1) s.Entity.Transform.SetWorldPosition(_pivot + Vector3.Transform(s.WorldPosition - _pivot, turn));
        }
        _feedback = $"{float.RadiansToDegrees(angle):0.#}°";
    }

    void DragScale(Vector2 mouse, Vector2 pivotScreen, float length, Matrix4x4 vp, Vector2 viewport, bool snap)
    {
        var drag = mouse - _startMouse;
        float amount;
        int? component = null;
        if (_active == Handle.Uniform)
        {
            amount = (drag.X - drag.Y) / HandleLength;
        }
        else
        {
            component = _active - Handle.X;
            if (!GizmoMath.TryProject(_pivot + _axes[component.Value] * length, vp, viewport, out var end)) return;
            var direction = Vector2.Normalize(end - pivotScreen);
            amount = Vector2.Dot(drag, direction) / HandleLength;
        }
        var factor = MathF.Max(0.01f, 1 + amount);

        foreach (var s in _start)
        {
            var scale = s.Scale;
            scale = component switch
            {
                0 => scale with { X = scale.X * factor },
                1 => scale with { Y = scale.Y * factor },
                2 => scale with { Z = scale.Z * factor },
                _ => scale * factor,
            };
            if (snap) scale = new Vector3(GizmoMath.Snap(scale.X, ScaleSnap), GizmoMath.Snap(scale.Y, ScaleSnap), GizmoMath.Snap(scale.Z, ScaleSnap));
            s.Entity.Transform.Scale = scale;
        }
        _feedback = $"×{factor:0.##}";
    }

    void End(IEditorContext editor)
    {
        var tool = _activeTool;
        var before = _start;
        var after = before.Select(s => s with { Position = s.Entity.Transform.Position, Rotation = s.Entity.Transform.Rotation, Scale = s.Entity.Transform.Scale }).ToList();
        _active = Handle.None;
        _start = [];

        if (before.Zip(after).All(p => p.First.Position == p.Second.Position && p.First.Rotation == p.Second.Rotation && p.First.Scale == p.Second.Scale))
            return; // a click on a handle without moving

        var what = tool switch { TransformTool.Move => "Move", TransformTool.Rotate => "Rotate", _ => "Scale" };
        var name = before.Count == 1 ? $"{what} {before[0].Entity.Name}" : $"{what} {before.Count} Objects";
        // Already applied while dragging, so record rather than execute.
        editor.Undo.Record(new UndoableAction(name, () => Apply(after), () => Apply(before)));
    }

    static void Apply(IEnumerable<Snapshot> snapshots)
    {
        foreach (var s in snapshots)
        {
            s.Entity.Transform.Position = s.Position;
            s.Entity.Transform.Rotation = s.Rotation;
            s.Entity.Transform.Scale = s.Scale;
        }
    }

    /// <summary>Abandons a drag (e.g. the selection vanished), putting things back as they were.</summary>
    public void Cancel()
    {
        if (IsDragging) Apply(_start);
        _active = Handle.None;
        _start = [];
        Hovered = Handle.None;
    }

    static IEnumerable<Entity> TopMost(IEnumerable<Entity> entities)
    {
        var set = entities.ToHashSet();
        return set.Where(e =>
        {
            for (var p = e.Parent; p is not null; p = p.Parent)
                if (set.Contains(p)) return false;
            return true;
        });
    }

    // ---------------------------------------------------------------- drawing

    Vector4 ColorFor(Handle handle, int axis) =>
        handle == _active || (_active == Handle.None && handle == Hovered) ? HighlightColor : AxisColors[axis];

    void Draw(Gui gui, TransformTool tool, Vector2 pivot, float length, Matrix4x4 vp, Vector2 viewport)
    {
        switch (tool)
        {
            case TransformTool.Move:
                foreach (var (handle, u, v) in Planes())
                {
                    if (PlaneCorners(u, v, length, vp, viewport) is not { } c) continue;
                    var normalAxis = 3 - u - v;
                    var color = ColorFor(handle, normalAxis);
                    gui.OverlayQuad(c[0], c[1], c[2], c[3], color with { W = handle == Hovered || handle == _active ? 0.6f : 0.3f });
                    gui.OverlayPolyline(c, color, closed: true, thickness: 1f);
                }
                for (var i = 0; i < 3; i++) DrawAxis(gui, i, pivot, length, vp, viewport, arrow: true);
                break;

            case TransformTool.Rotate:
                for (var i = 0; i < 3; i++)
                {
                    var handle = Handle.X + i;
                    var points = RingPoints(_axes[i], length, vp, viewport);
                    gui.OverlayPolyline(points, ColorFor(handle, i), closed: true, thickness: handle == Hovered || handle == _active ? 3f : 2f);
                }
                gui.OverlayCircle(pivot, 3, CenterColor, filled: true);
                break;

            case TransformTool.Scale:
                for (var i = 0; i < 3; i++) DrawAxis(gui, i, pivot, length, vp, viewport, arrow: false);
                var uniform = Handle.Uniform == Hovered || Handle.Uniform == _active ? HighlightColor : CenterColor;
                gui.OverlayQuad(pivot + new Vector2(-6, -6), pivot + new Vector2(6, -6), pivot + new Vector2(6, 6), pivot + new Vector2(-6, 6), uniform);
                break;
        }
    }

    void DrawAxis(Gui gui, int axis, Vector2 pivot, float length, Matrix4x4 vp, Vector2 viewport, bool arrow)
    {
        if (!GizmoMath.TryProject(_pivot + _axes[axis] * length, vp, viewport, out var end) || Vector2.Distance(pivot, end) < 10) return;
        var handle = Handle.X + axis;
        var color = ColorFor(handle, axis);
        var thickness = handle == Hovered || handle == _active ? 3.5f : 2.5f;
        gui.OverlayLine(pivot, end, color, thickness);

        var direction = Vector2.Normalize(end - pivot);
        var side = new Vector2(-direction.Y, direction.X);
        if (arrow)
        {
            gui.OverlayTriangle(end + direction * 14, end + side * 5.5f, end - side * 5.5f, color);
        }
        else
        {
            var c = end + direction * 5;
            gui.OverlayQuad(c - side * 5 - direction * 5, c + side * 5 - direction * 5, c + side * 5 + direction * 5, c - side * 5 + direction * 5, color);
        }
    }
}
