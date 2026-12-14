using System.Numerics;

namespace Geewiz.Editor.Builtins;

/// <summary>The Inspector for <see cref="RoadJunction"/>: what it finds (the roads that end at it), its kerb radius, and the buttons that tidy it (pull the roads' ends onto it, grade the terrain under it).</summary>
public static class RoadJunctionInspector
{
    [ComponentInspector(typeof(RoadJunction))]
    public static void Draw(Gui gui, IEditorContext editor, RoadJunction junction, MemberEditor members)
    {
        var all = ReflectionInspector.Members(typeof(RoadJunction)).ToDictionary(m => m.Name);
        void Field(string name, string tip, float? min = null, float? max = null)
        {
            members.Draw(gui, editor, junction, all[name], min: min, max: max);
            gui.Tooltip(tip);
        }

        Field(nameof(RoadJunction.Style), "A junction: the roads meet in a rounded patch (three or more). A roundabout: a ring round a kerbed island (two or more)");
        Field(nameof(RoadJunction.Reach), "How near, in metres, the end of a road must be to this object to be one of its arms", 1, 60);
        var roundabout = junction.Style == RoadJunctionStyle.Roundabout;
        if (roundabout)
        {
            Field(nameof(RoadJunction.IslandRadius), "The radius of the central island, in metres, to its kerb: the ring starts there", 1, 60);
            Field(nameof(RoadJunction.RingWidth), "How wide the roadway round the island is, in metres", 2, 30);
            Field(nameof(RoadJunction.FlareRadius), "How big the flare is where each road meets the ring (the corner is rounded off), in metres", 0, 30);
            Field(nameof(RoadJunction.KerbHeight), "How high the island's kerb stands above the road, in metres", 0, 1);
        }
        else Field(nameof(RoadJunction.Radius), "The radius of the kerb round each corner, in metres", 0.5f, 40);

        if (!roundabout)
        {
            Field(nameof(RoadJunction.ThroughTraffic), "Omit stop lines on the main road and its continuation when they are within 30 degrees of straight. This controls paint only.");
        }
        var arms = junction.Arms;
        if (junction.MainRoad is { } main && arms.Count >= (roundabout ? 2 : 3))
        {
            gui.Text($"{main.Surface} from {main.Entity?.Name}", TextTone.Accent);
            gui.Tooltip("Set Junction Priority in a road’s Surface section to choose which approach carries across.");
        }
        var needed = roundabout ? 2 : 3;
        if (arms.Count < needed)
            gui.Paragraph($"A {(roundabout ? "roundabout" : "junction")} needs {(roundabout ? "two" : "three")} or more roads ending within Reach of it ({arms.Count} now). Draw the roads so their ends meet here (at the middle), or press Snap Roads once they are close.", TextTone.Warning);
        else
            gui.Text($"{arms.Count} roads meet here · {junction.Triangles:N0} triangles" + (roundabout ? $" · ring {junction.RingRadius:0.#} m" : "") + (junction.WasDrawn ? " · drawn" : ""), TextTone.Muted);
        foreach (var arm in arms)
            gui.Text($"  {arm.Road.Entity?.Name ?? "Road"} ({(arm.AtStart ? "start" : "end")}, {arm.Road.Width:0.#} m wide)", TextTone.Muted);

        if (gui.Button("Snap Roads##junction")) Snap(editor, junction);
        gui.Tooltip("Moves the end of each road that meets here onto this object, so they meet exactly (one undo step)");

        if (gui.Section("Fit to the land"))
        {
            using var indent = gui.Indent();
            Field(nameof(RoadJunction.GradeMargin), "How far beyond the junction's edge, in metres, grading may cut or fill to reach the natural ground", 1, 60);
            Field(nameof(RoadJunction.BankSlope), "How steeply the banks slope away: metres of height for each metre out", 0.1f, 3);
            var layers = TerrainLayerNames(junction);
            if (layers.Count > 0)
            {
                var options = new List<string> { "Leave the paint" };
                options.AddRange(layers);
                var chosen = Math.Clamp(junction.PaintLayer + 1, 0, options.Count - 1);
                if (gui.Dropdown("Paint Layer##junction", ref chosen, options))
                {
                    var (old, next) = (junction.PaintLayer, chosen - 1);
                    editor.Undo.Execute("Change Junction Paint Layer", () => { junction.PaintLayer = next; editor.Scenes.MarkDirty(); }, () => { junction.PaintLayer = old; editor.Scenes.MarkDirty(); });
                }
                gui.Tooltip("The terrain's paint layer laid under the junction when it is graded");
            }
            if (gui.Button("Grade Terrain##junction")) Grade(editor, junction);
            gui.Tooltip("Cuts and fills the terrain to meet the junction (grade the roads first); one undo step");
        }
        gui.Paragraph(roundabout ? "Each road that ends here stops where the ring begins and paints a stop line. Traffic goes round counter-clockwise (seen from above), keeping to the right. Roads should run straight in towards the middle. Put props on the island with a Road Props or any objects." : "Each road that ends here stops where the junction begins and paints a stop line. Roads should run straight for a few metres into the junction. To make a T, cut the through road in two (Split Road on the road) and end the side road at the same place.", TextTone.Muted);
    }

    static List<string> TerrainLayerNames(RoadJunction junction) =>
        junction.Entity?.Scene?.All().Select(e => e.Get<Terrain>()).OfType<Terrain>().FirstOrDefault(t => t.Enabled) is { } terrain
            ? [.. terrain.Layers.Select((l, i) => string.IsNullOrWhiteSpace(l.Name) ? $"Layer {i + 1}" : l.Name)]
            : [];

    static void Snap(IEditorContext editor, RoadJunction junction)
    {
        var splines = junction.Arms.Select(a => a.Road.Entity?.Get<Spline>()).OfType<Spline>().Distinct().ToList();
        var before = splines.Select(s => s.Points.ToList()).ToList();
        if (junction.SnapRoads() == 0) return;
        var after = splines.Select(s => s.Points.ToList()).ToList();
        void Set(List<List<Vector3>> points) { for (var i = 0; i < splines.Count; i++) splines[i].Points = [.. points[i]]; junction.Rebuild(); editor.Scenes.MarkDirty(); }
        editor.Undo.Record(new UndoableAction("Snap Roads to Junction", () => Set(after), () => Set(before)));
        editor.Scenes.MarkDirty();
    }

    static void Grade(IEditorContext editor, RoadJunction junction)
    {
        var terrains = junction.Entity?.Scene?.Active<Terrain>().Where(t => t.Enabled).ToList() ?? [];
        var before = terrains.Select(t => t.Capture()).ToList();
        var changed = new List<int>();
        for (var i = 0; i < terrains.Count; i++)
            if (junction.Grade(terrains[i]) > 0) changed.Add(i);
        if (changed.Count == 0) return;
        var after = terrains.Select(t => t.Capture()).ToList();
        void Apply(List<TerrainState> states) { foreach (var i in changed) terrains[i].Restore(states[i]); junction.Rebuild(); editor.Scenes.MarkDirty(); }
        editor.Undo.Record(new UndoableAction("Grade Terrain to Junction", () => Apply(after), () => Apply(before)));
        editor.Scenes.MarkDirty();
    }
}
