using System.Numerics;

namespace Geewiz.Editor.Builtins;

/// <summary>
/// Editing a spline's points in the Scene view. With Edit Spline on (in the spline's Inspector), click a point to select it and
/// drag it (in the plane facing you), or drag one of its three arrows to move it along an axis. Cmd/Ctrl+click on the curve adds
/// a point there; Cmd/Ctrl+click anywhere else adds one on the end, on the ground under the mouse. Delete removes the selected
/// point. A whole drag is one undo step.
/// </summary>
public static class SplineTools
{
    // Per thread: the editor draws on one thread, and tests on many at once.
    [ThreadStatic] static bool _active;
    [ThreadStatic] static Spline? _editing;
    [ThreadStatic] static int _selected;
    [ThreadStatic] static Drag? _drag;
    [ThreadStatic] static bool _wasDown;

    /// <summary>Edit Spline is on: points can be picked and dragged in the Scene view.</summary>
    public static bool Active { get => _active; set => _active = value; }

    /// <summary>The selected point of the spline being edited, or -1.</summary>
    public static int SelectedPoint { get => _editing is null || _selected >= _editing.Points.Count ? -1 : _selected; set => _selected = value; }

    /// <summary>Whether the spline's points are being edited (so the Inspector can say which).</summary>
    public static bool IsEditing(Spline spline) => _editing == spline;

    /// <summary>Starts or stops editing this spline, from its Inspector.</summary>
    public static void Edit(Spline? spline)
    {
        if (_editing != spline) _selected = -1;
        _editing = spline;
        _drag = null;
    }

    static readonly Vector4 CurveColor = new(1f, 0.72f, 0.25f, 1), PointColor = new(1, 1, 1, 1), SelectedColor = new(1f, 0.55f, 0.1f, 1);
    static readonly Vector4[] AxisColors = [new(0.95f, 0.3f, 0.3f, 1), new(0.4f, 0.85f, 0.35f, 1), new(0.35f, 0.55f, 1f, 1)];
    static readonly Vector3[] Axes = [Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ];

    const float PointPick = 10f, ArrowPick = 8f, CurvePick = 14f;

    /// <summary>What a drag has hold of.</summary>
    sealed record Drag(int Point, int Axis, Vector3 Start, float StartAlong, Vector3 GrabOffset, Vector3 PlaneNormal, List<Vector3> Before);

    /// <summary>The curve in world space, as points to draw, for the selected splines (also drawn when not editing).</summary>
    public static IEnumerable<Vector3> CurvePoints(Spline spline, int perSpan = 12)
    {
        var spans = spline.Spans;
        if (spans == 0) yield break;
        var count = spans * perSpan;
        for (var i = 0; i <= count; i++) yield return spline.Evaluate(i / (float)count);
    }

    /// <summary>
    /// Draws the points (and arrows on the selected one) over the Scene view, and works them with the mouse while Edit Spline
    /// is on. Returns true while the mouse is in use for this, so the view doesn't also orbit or pick.
    /// </summary>
    public static bool Update(Gui gui, IEditorContext editor, IEnumerable<Entity> selected, ViewportInput input, Vector2 size, Vector3 cameraPosition, Matrix4x4 viewProjection)
    {
        var spline = selected.Select(e => e.Get<Spline>()).FirstOrDefault(s => s is { Enabled: true });
        if (spline is null)
        {
            Cancel(editor);
            if (_editing is not null) Edit(null);
            return false;
        }
        if (_editing is not null && _editing != spline) Edit(null);

        var screen = new Vector2?[spline.Points.Count];
        for (var i = 0; i < screen.Length; i++)
            screen[i] = GizmoMath.TryProject(spline.WorldPoint(i), viewProjection, size, out var p) ? p : null;

        var editing = _active && _editing == spline;
        var mouse = input.MousePosition;
        var ray = SceneRenderer.ScreenRay(mouse, size, viewProjection);
        var pressed = input.LeftDown && !_wasDown;
        _wasDown = input.LeftDown;

        // Where the arrows of the selected point point, on screen.
        var arrows = new (Vector2 From, Vector2 To)?[3];
        var selectedPoint = editing ? SelectedPoint : -1;
        if (selectedPoint >= 0 && screen[selectedPoint] is { } origin)
        {
            var world = spline.WorldPoint(selectedPoint);
            var length = TransformGizmo.HandleWorldLength(world, cameraPosition, viewProjection, size) * 0.7f;
            for (var a = 0; a < 3; a++)
                if (GizmoMath.TryProject(world + Axes[a] * length, viewProjection, size, out var tip)) arrows[a] = (origin, tip);
        }

        var hoverArrow = -1;
        var hoverPoint = -1;
        if (editing && input.Hovered && _drag is null)
        {
            var best = ArrowPick;
            for (var a = 0; a < 3; a++)
                if (arrows[a] is { } arrow && GizmoMath.DistanceToSegment(mouse, arrow.From, arrow.To) is var d && d < best) (best, hoverArrow) = (d, a);
            if (hoverArrow < 0)
            {
                best = PointPick;
                for (var i = 0; i < screen.Length; i++)
                    if (screen[i] is { } p && Vector2.Distance(mouse, p) is var d && d < best) (best, hoverPoint) = (d, i);
            }
        }

        var used = _drag is not null;
        if (editing)
        {
            if (pressed && input.Hovered && _drag is null)
            {
                if (input.Modifiers.HasFlag(KeyModifiers.Primary)) used = AddPoint(editor, spline, ray, mouse, screen, viewProjection, size);
                else if (hoverArrow >= 0) used = Begin(spline, selectedPoint, hoverArrow, ray);
                else if (hoverPoint >= 0)
                {
                    _selected = hoverPoint;
                    used = Begin(spline, hoverPoint, -1, ray);
                }
            }
            if (_drag is { } drag)
            {
                if (input.LeftDown) Move(spline, drag, ray, input.Modifiers.HasFlag(KeyModifiers.Shift));
                else Finish(editor, spline);
            }
            if (input.Hovered && gui.KeyPressed("Delete") && SelectedPoint >= 0) { Remove(editor, spline, SelectedPoint); used = true; }
        }

        // Drawn last, so over everything.
        for (var i = 0; i < screen.Length; i++)
        {
            if (screen[i] is not { } p) continue;
            var isSelected = editing && i == SelectedPoint;
            var radius = isSelected ? 6f : i == hoverPoint ? 5.5f : editing ? 4.5f : 3f;
            gui.OverlayRect(p - new Vector2(radius), p + new Vector2(radius), isSelected ? SelectedColor : PointColor, 1.5f);
            gui.OverlayRect(p - new Vector2(radius + 1), p + new Vector2(radius + 1), new Vector4(0, 0, 0, 0.6f), 2, thickness: 1);
        }
        for (var a = 0; a < 3; a++)
            if (arrows[a] is { } arrow)
            {
                var tint = a == hoverArrow || _drag?.Axis == a ? Vector4.One : AxisColors[a];
                gui.OverlayLine(arrow.From, arrow.To, tint, 2.5f);
                var direction = Vector2.Normalize(arrow.To - arrow.From);
                var side = new Vector2(-direction.Y, direction.X) * 4;
                gui.OverlayTriangle(arrow.To + direction * 8, arrow.To + side, arrow.To - side, tint);
            }
        return used;
    }

    // ---------------------------------------------------------------- dragging

    static bool Begin(Spline spline, int point, int axis, Ray ray)
    {
        if (point < 0) return false;
        var start = spline.WorldPoint(point);
        var normal = ray.Direction;
        float along = 0;
        var grab = Vector3.Zero;
        if (axis >= 0) along = GizmoMath.ClosestOnLine(ray, start, Axes[axis]);
        else if (GizmoMath.IntersectPlane(ray, start, normal, out var hit)) grab = start - hit;
        _drag = new Drag(point, axis, start, along, grab, normal, [.. spline.Points]);
        return true;
    }

    static void Move(Spline spline, Drag drag, Ray ray, bool snap)
    {
        Vector3? target = null;
        if (drag.Axis >= 0)
        {
            var along = GizmoMath.ClosestOnLine(ray, drag.Start, Axes[drag.Axis]);
            var distance = along - drag.StartAlong;
            if (snap) distance = GizmoMath.Snap(distance, 0.25f);
            target = drag.Start + Axes[drag.Axis] * distance;
        }
        else if (GizmoMath.IntersectPlane(ray, drag.Start, drag.PlaneNormal, out var hit))
        {
            target = hit + drag.GrabOffset;
            if (snap) target = new Vector3(GizmoMath.Snap(target.Value.X, 0.25f), GizmoMath.Snap(target.Value.Y, 0.25f), GizmoMath.Snap(target.Value.Z, 0.25f));
        }
        if (target is { } t) spline.SetWorldPoint(drag.Point, t);
    }

    static void Finish(IEditorContext editor, Spline spline)
    {
        if (_drag is not { } drag) return;
        _drag = null;
        var before = drag.Before;
        var after = new List<Vector3>(spline.Points);
        if (before.SequenceEqual(after)) return;
        Record(editor, spline, "Move Spline Point", before, after);
    }

    /// <summary>Lets go of a drag (the spline was deselected).</summary>
    public static void Cancel(IEditorContext editor)
    {
        if (_drag is not null && _editing is { } spline) Finish(editor, spline);
        _drag = null;
    }

    // ---------------------------------------------------------------- adding and removing

    static bool AddPoint(IEditorContext editor, Spline spline, Ray ray, Vector2 mouse, Vector2?[] screen, Matrix4x4 viewProjection, Vector2 size)
    {
        var before = new List<Vector3>(spline.Points);
        var nearest = NearestOnCurve(spline, mouse, viewProjection, size);
        if (nearest is { Distance: < CurvePick } near) _selected = spline.InsertAt(near.T);
        else
        {
            // On the end, on the horizontal plane through the last point (or the origin's, for the first).
            var level = spline.Points.Count > 0 ? spline.WorldPoint(spline.Points.Count - 1).Y : spline.Entity?.Transform.WorldPosition().Y ?? 0;
            if (!GizmoMath.IntersectPlane(ray, new Vector3(0, level, 0), Vector3.UnitY, out var hit)) return false;
            spline.Points.Add(Vector3.Zero);
            spline.SetWorldPoint(spline.Points.Count - 1, hit);
            _selected = spline.Points.Count - 1;
        }
        Record(editor, spline, "Add Spline Point", before, [.. spline.Points]);
        return true;
    }

    /// <summary>The place on the curve nearest the mouse on screen: its 0..1 position and its distance in pixels.</summary>
    public static (float T, float Distance)? NearestOnCurve(Spline spline, Vector2 mouse, Matrix4x4 viewProjection, Vector2 size, int perSpan = 16)
    {
        var spans = spline.Spans;
        if (spans == 0) return null;
        var count = spans * perSpan;
        (float T, float Distance)? best = null;
        Vector2? previous = null;
        for (var i = 0; i <= count; i++)
        {
            var t = i / (float)count;
            if (!GizmoMath.TryProject(spline.Evaluate(t), viewProjection, size, out var p)) { previous = null; continue; }
            if (previous is { } before)
            {
                var d = GizmoMath.DistanceToSegment(mouse, before, p);
                if (best is null || d < best.Value.Distance)
                {
                    // Where along this little piece the mouse is nearest.
                    var along = Vector2.Dot(mouse - before, p - before) / MathF.Max(1e-4f, Vector2.DistanceSquared(before, p));
                    best = ((i - 1 + Math.Clamp(along, 0, 1)) / count, d);
                }
            }
            previous = p;
        }
        return best;
    }

    /// <summary>Removes a point (undoable). A spline keeps at least two.</summary>
    public static void Remove(IEditorContext editor, Spline spline, int index)
    {
        if (spline.Points.Count <= 2 || index < 0 || index >= spline.Points.Count) return;
        var before = new List<Vector3>(spline.Points);
        spline.Points.RemoveAt(index);
        _selected = Math.Min(index, spline.Points.Count - 1);
        Record(editor, spline, "Delete Spline Point", before, [.. spline.Points]);
    }

    /// <summary>Records a change of the points as one undo step.</summary>
    public static void Record(IEditorContext editor, Spline spline, string name, List<Vector3> before, List<Vector3> after, bool merge = false)
    {
        editor.Undo.Record(new UndoableAction(name,
            () => { spline.Points = [.. after]; editor.Scenes.MarkDirty(); },
            () => { spline.Points = [.. before]; editor.Scenes.MarkDirty(); }));
        if (!merge) editor.Undo.BreakMerge();
        editor.Scenes.MarkDirty();
    }
}
