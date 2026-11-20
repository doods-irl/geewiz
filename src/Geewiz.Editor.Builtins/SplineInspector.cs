using System.Numerics;

namespace Geewiz.Editor.Builtins;

/// <summary>
/// The Spline's Inspector: Edit Spline (move, add and remove its points in the Scene view), whether it loops, how long it is, its points
/// as numbers, and a prompt to draw it as a tube.
/// </summary>
public static class SplineInspector
{
    [ComponentInspector(typeof(Spline))]
    public static void Draw(Gui gui, IEditorContext editor, Spline spline, MemberEditor members)
    {
        var all = ReflectionInspector.Members(typeof(Spline)).ToDictionary(m => m.Name);

        var editing = SplineTools.Active && SplineTools.IsEditing(spline);
        if (gui.Toggle("Edit Spline", ref editing))
        {
            SplineTools.Active = editing;
            SplineTools.Edit(editing ? spline : null);
        }
        gui.Tooltip("Shows handles on the points in the Scene view");
        if (editing)
            gui.Paragraph("Click a point to move it, or drag one of its arrows (Shift snaps). Cmd/Ctrl+click on the curve adds a point there, " +
                "and elsewhere adds one on the end, on the ground. Delete removes the selected point.", TextTone.Muted);

        members.Draw(gui, editor, spline, all[nameof(Spline.Closed)]);
        DrawPoints(gui, editor, spline);

        gui.Separator();
        if (gui.Button("Reverse##spline")) Change(editor, spline, "Reverse Spline", s => s.Reverse());
        gui.Tooltip("Makes the last point the first, so things run the other way");
        gui.SameLine();
        if (gui.Button("Add Point##spline")) Change(editor, spline, "Add Spline Point", s => s.Points.Add(s.Points.Count > 0 ? s.Points[^1] + EndStep(s) : Vector3.Zero));
        gui.Tooltip("Adds a point past the end, further along the way it was going");

        gui.Text($"{spline.Points.Count} points · {spline.Length():0.##} m long" + (spline.Closed ? " · a loop" : ""), TextTone.Muted);
        if (spline.Points.Count < 2) gui.Callout("A spline needs at least two points.", TextTone.Warning);

        if (spline.Entity?.Get<SplineMesh>() is null)
        {
            if (gui.Button("Draw as Tube##spline")) AddTube(editor, spline);
            gui.Tooltip("Adds a Spline Mesh and a Mesh Renderer: a tube along the spline, drawn with any shader");
        }
    }

    /// <summary>A step on from the end, the way the last two points were heading.</summary>
    static Vector3 EndStep(Spline spline) => spline.Points.Count >= 2 ? spline.Points[^1] - spline.Points[^2] : Vector3.UnitZ * -2;

    static void DrawPoints(Gui gui, IEditorContext editor, Spline spline)
    {
        if (!gui.Section($"Points ({spline.Points.Count})", defaultOpen: spline.Points.Count <= 8)) return;
        for (var i = 0; i < spline.Points.Count; i++)
        {
            using var id = gui.Id(i);
            var point = spline.Points[i];
            var marker = SplineTools.IsEditing(spline) && SplineTools.SelectedPoint == i ? "▸ " : "";
            if (gui.Vector3Field($"{marker}Point {i}", ref point))
            {
                var before = new List<Vector3>(spline.Points);
                spline.Points[i] = point;
                SplineTools.Record(editor, spline, "Move Spline Point", before, [.. spline.Points], merge: true);
            }
            if (gui.ItemClicked) SplineTools.SelectedPoint = i;
        }
        if (SplineTools.IsEditing(spline) && SplineTools.SelectedPoint >= 0 && spline.Points.Count > 2 && gui.Button("Delete Selected Point##spline"))
            SplineTools.Remove(editor, spline, SplineTools.SelectedPoint);
    }

    static void Change(IEditorContext editor, Spline spline, string name, Action<Spline> change)
    {
        var before = new List<Vector3>(spline.Points);
        change(spline);
        SplineTools.Record(editor, spline, name, before, [.. spline.Points]);
    }

    /// <summary>Adds the Spline Mesh and, if there isn't one, a Mesh Renderer to draw it.</summary>
    public static void AddTube(IEditorContext editor, Spline spline)
    {
        var entity = spline.Entity!;
        if (entity.Get<MeshRenderer>() is null) editor.Scenes.AddComponent(entity, new MeshRenderer());
        editor.Scenes.AddComponent(entity, new SplineMesh());
    }
}
