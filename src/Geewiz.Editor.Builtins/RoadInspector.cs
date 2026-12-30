using System.Numerics;

namespace Geewiz.Editor.Builtins;

/// <summary>The Inspector for <see cref="Road"/>: its shape, surface and markings, and the buttons that fit it to the land (lay the path on the ground, ease its gradient, cut and fill the terrain to it).</summary>
public static class RoadInspector
{
    sealed class Cut { public float Distance; public int Preset; public int BranchPreset; }
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Road, Cut> Cuts = new();
    [ComponentInspector(typeof(Road))]
    public static void Draw(Gui gui, IEditorContext editor, Road road, MemberEditor members)
    {
        var all = ReflectionInspector.Members(typeof(Road)).ToDictionary(m => m.Name);
        void Field(string name, string tip, float? min = null, float? max = null)
        {
            members.Draw(gui, editor, road, all[name], min: min, max: max);
            gui.Tooltip(tip);
        }

        if (road.Entity?.Get<Spline>() is null)
        {
            gui.Paragraph("A road follows the Spline on this object: add one (Add Component > Spline) and edit its points in the Scene view.", TextTone.Warning);
            if (gui.Button("Add Spline##road"))
            {
                var entity = road.Entity!;
                editor.Undo.Execute("Add Spline", () => { entity.Add(new Spline()); editor.Scenes.MarkDirty(); }, () => { if (entity.Get<Spline>() is { } s) entity.Remove(s); editor.Scenes.MarkDirty(); });
            }
        }

        int preset = 0;
        if (gui.Dropdown("Quick setup##road", ref preset, RoadPresets.Actions) && preset > 0)
            RoadPresets.Change(editor, road, preset - 1);
        gui.Tooltip("Set the surface, lanes, width, shoulders and paint in one undo step. The path and terrain stay unchanged.");
        if (road.Entity?.Get<Spline>() is { Closed: false, Points.Count: >= 2 })
        {
            if (gui.Button("Connect to Other Roads##road")) RoadConnect.Apply(editor, [road.Entity]);
            gui.Tooltip("Join nearby ends and create intersections at crossings. Connected roads and terrain grading can change together in one undo step.");
        }
        Field(nameof(Road.Width), "The carriageway: the width, in metres, between the edge lines", 1, 60);
        Field(nameof(Road.Shoulder), "The shoulder on each side, in metres", 0, 20);
        Field(nameof(Road.Lanes), "How many lanes the carriageway is marked in (1 has only the edge lines)", 1, 8);
        Field(nameof(Road.Height), "Ground: draped on the terrain, following it. Spline: follows the path's own heights, for a level road the terrain is graded to");
        Field(nameof(Road.Crown), "How much higher the middle is than the edges, in metres, so water runs off", 0, 0.5f);
        Field(nameof(Road.Banking), "How much the road leans into bends (0 none, 1 usual); the inside is lower", 0, 3);

        if (gui.Section("Surface"))
        {
            using var indent = gui.Indent();
            Field(nameof(Road.Surface), "Asphalt, dirt track, cobbles or concrete");
            Field(nameof(Road.SurfaceFade), "Metres to blend the surface at each connected end. Zero makes a hard seam.", 0, 40);
            Field(nameof(Road.JunctionPriority), "Higher priority supplies the junction surface. Ties favour the wider road, then the straighter approach.", 0, 10);
            Field(nameof(Road.Tint), "Tints the surface (white leaves the preset's colour)");
            bool paved = road.Surface is RoadSurface.Asphalt or RoadSurface.Concrete;
            if (paved) Field(nameof(Road.Markings), "Edge, lane and centre lines");
            if (paved && road.Markings)
            {
                Field(nameof(Road.CentreLine), "How the line between the two halves is painted (an even number of lanes)");
                Field(nameof(Road.LineColor), "The edge lines and lane lines");
                Field(nameof(Road.CentreColor), "The centre line");
            }
            if (paved && road.Markings) Field(nameof(Road.StopLines), "Stop lines on approaches that the junction stops");
            Field(nameof(Road.Dryness), "Blend the shoulders and worn edges into dry earth", 0, 1);
            Field(nameof(Road.Wear), "How worn and dirty it is: 0 new, 1 old, patchy and faded", 0, 1);
            Field(nameof(Road.Smoothness), "How tight the highlight is", 0, 1);
        }

        if (gui.Section("Fit to the land"))
        {
            using var indent = gui.Indent();
            Field(nameof(Road.MaxGrade), "The steepest the road may climb, as rise over run (0.1 is 10%)", 0.01f, 0.5f);
            if (gui.Button("Settle on Terrain##road")) Settle(editor, road);
            gui.Tooltip("Moves each point of the path onto the ground under it (one undo step)");
            if (gui.Button("Smooth Path##road")) Smooth(editor, road);
            gui.Tooltip("Eases the path's heights: bumps are averaged out and no stretch is steeper than the maximum grade (one undo step)");
            Field(nameof(Road.GradeMargin), "How far beyond the shoulder, in metres, the grading may cut or fill to reach the natural ground", 1, 60);
            Field(nameof(Road.BankSlope), "How steeply the banks of a cutting or embankment slope away: metres of height for each metre out", 0.1f, 3);
            var layers = TerrainLayerNames(road);
            if (layers.Count > 0)
            {
                var options = new List<string> { "Leave the paint" };
                options.AddRange(layers);
                var chosen = Math.Clamp(road.PaintLayer + 1, 0, options.Count - 1);
                if (gui.Dropdown("Paint Layer##road", ref chosen, options))
                {
                    var (old, next) = (road.PaintLayer, chosen - 1);
                    editor.Undo.Execute("Change Road Paint Layer", () => { road.PaintLayer = next; editor.Scenes.MarkDirty(); }, () => { road.PaintLayer = old; editor.Scenes.MarkDirty(); });
                }
                gui.Tooltip("The terrain's paint layer laid under the road when it is graded");
            }
            if (gui.Button("Grade Terrain##road")) Grade(editor, road);
            gui.Tooltip("Cuts and fills the terrain to meet the road, with banks that slope away, paints the layer under it, and makes the road follow the spline's heights (one undo step)");
        }

        if (gui.Section("Bridges", defaultOpen: false))
        {
            using var indent = gui.Indent();
            Field(nameof(Road.Bridges), "Carry the road on a bridge over water and deep gaps instead of floating or filling (a road at its Spline's heights)");
            if (road.Bridges)
            {
                Field(nameof(Road.BridgeAbove), "How far above the ground the road may be banked up to before it is bridged instead, in metres", 1, 30);
                Field(nameof(Road.PierSpacing), "About how far apart the piers stand, in metres", 6, 80);
                Field(nameof(Road.DeckDepth), "How deep the deck is, in metres", 0.3f, 4);
                Field(nameof(Road.ParapetHeight), "The walls along the sides, in metres (0: none)", 0, 3);
                Field(nameof(Road.BridgeColor), "The structure's colour");
                var spans = road.BridgeSpans;
                gui.Text(spans.Count == 0 ? "No bridges needed here." : string.Join(" · ", spans.Select(s => $"{s.Length:0} m {(s.OverWater ? "over water" : "over a gap")}")), TextTone.Muted);
            }
        }

        if (road.Entity?.Get<RoadProps>() is null)
        {
            if (gui.Button("Add Props##road"))
            {
                var entity = road.Entity!;
                editor.Undo.Execute("Add Road Props", () => { entity.Add(new RoadProps()); editor.Scenes.MarkDirty(); }, () => { if (entity.Get<RoadProps>() is { } p) entity.Remove(p); editor.Scenes.MarkDirty(); });
            }
            gui.Tooltip("Lamp posts, guard rails, signs and bollards along the road (adds a Road Props component)");
        }

        if (road.Length > 4 && road.Entity?.Get<Spline>() is { Closed: false } && gui.Section("Split", defaultOpen: false))
        {
            using var indent = gui.Indent();
            var cut = Cuts.GetValue(road, static _ => new Cut());
            if (cut.Distance < 1.5f || cut.Distance > road.Length - 1.5f) cut.Distance = road.Length / 2;
            gui.Slider("Cut at (m)##roadSplit", ref cut.Distance, 1.5f, road.Length - 1.5f);
            gui.Dropdown("After split##road", ref cut.Preset, ["Keep surface", "Asphalt", "Dirt", "Cobble", "Concrete"]);
            gui.Tooltip("Switch material after the cut. The new section keeps the width and blends over Surface Fade.");
            if (gui.Button("Split Road##road")) { Split(editor, road, cut.Distance, cut.Preset); return; }

            gui.Separator();
            gui.Dropdown("Side road##road", ref cut.BranchPreset, RoadPresets.Names);
            var clearance = MathF.Max(road.Width, RoadPresets.DefaultWidth(cut.BranchPreset)) * .5f + 8;
            if (MathF.Min(cut.Distance, road.Length - cut.Distance) < clearance || road.BridgeSpans.Any(b => b.Covers(cut.Distance)))
                gui.Text($"Choose a cut off bridges and at least {clearance:0.#} m from either end to add a junction.", TextTone.Muted);
            else
            {
                gui.Text("Add a T-junction here, looking along the path from its start.", TextTone.Muted);
                if (gui.Button("Branch left##road")) Branch(editor, road, cut.Distance, cut.BranchPreset, -1);
                else if (gui.Button("Branch right##road")) Branch(editor, road, cut.Distance, cut.BranchPreset, 1);
            }
        }

        gui.Text($"{road.Length:0.#} m long · steepest {road.MaxGradient * 100:0.#}% · {road.Triangles:N0} triangles in {road.ChunkCount} pieces" + (road.DrawnChunks > 0 ? $" · {road.DrawnChunks} drawn" : ""), TextTone.Muted);
        gui.Paragraph("The road follows the Spline on this object: drag its points in the Scene view. Grade Terrain cuts into hills and embanks across dips so the road is level with the ground beside it; scripts can ask where on the road a point is (Locate) and where a distance along it is (PointAt).", TextTone.Muted);
    }

    static List<string> TerrainLayerNames(Road road) =>
        road.Entity?.Scene?.All().Select(e => e.Get<Terrain>()).OfType<Terrain>().FirstOrDefault(t => t.Enabled) is { } terrain
            ? [.. terrain.Layers.Select((l, i) => string.IsNullOrWhiteSpace(l.Name) ? $"Layer {i + 1}" : l.Name)]
            : [];

    static List<Terrain> Terrains(Road road) =>
        road.Entity?.Scene?.Active<Terrain>().Where(t => t.Enabled).ToList() ?? [];

    static void PathEdit(IEditorContext editor, Road road, string name, Func<Road, int> edit)
    {
        if (road.Entity?.Get<Spline>() is not { } spline) return;
        var before = spline.Points.ToList();
        if (edit(road) == 0) return;
        var after = spline.Points.ToList();
        void Set(List<Vector3> points) { spline.Points = [.. points]; road.Rebuild(); editor.Scenes.MarkDirty(); }
        editor.Undo.Record(new UndoableAction(name, () => Set(after), () => Set(before)));
        editor.Scenes.MarkDirty();
    }

    static void Settle(IEditorContext editor, Road road) => PathEdit(editor, road, "Settle Road on Terrain", r => r.SettleOnTerrain());

    static void Smooth(IEditorContext editor, Road road) => PathEdit(editor, road, "Smooth Road Path", r => r.SmoothPath());

    static void Grade(IEditorContext editor, Road road)
    {
        var terrains = Terrains(road);
        var before = terrains.Select(t => t.Capture()).ToList();
        var oldHeight = road.Height;
        var changed = new List<int>();
        for (var i = 0; i < terrains.Count; i++)
            if (road.Grade(terrains[i]) > 0) changed.Add(i);
        if (changed.Count == 0) return;
        road.Height = RoadHeight.Spline;
        var after = terrains.Select(t => t.Capture()).ToList();
        void Apply(List<TerrainState> states, RoadHeight height) { foreach (var i in changed) terrains[i].Restore(states[i]); road.Height = height; road.Rebuild(); editor.Scenes.MarkDirty(); }
        editor.Undo.Record(new UndoableAction("Grade Terrain to Road", () => Apply(after, RoadHeight.Spline), () => Apply(before, oldHeight)));
        editor.Scenes.MarkDirty();
    }

    static void Branch(IEditorContext editor, Road road, float distance, int preset, int side)
    {
        if (road.Entity?.Get<Spline>() is not { } path || road.SplitPoints(distance) is null) return;
        var direction = Vector3.Cross(road.PointAt(distance).Direction, Vector3.UnitY) * side;
        if (!float.IsFinite(direction.X) || direction.LengthSquared() < .5f) return;
        using var group = editor.Undo.BeginGroup("Add Road Branch");
        Split(editor, road, distance, 0);
        var centre = path.WorldPoint(path.Points.Count - 1);
        var length = MathF.Max(30, road.Width + 16);
        var branch = Beside("Side Road", e =>
        {
            e.Transform.Position = centre;
            e.Add(new Spline { Points = [Vector3.Zero, direction * (length / 2), direction * length] });
            var arm = RoadPresets.Create(preset, RoadPresets.DefaultWidth(preset));
            (arm.Height, arm.Lift, arm.SurfaceFade) = (road.Height, road.Lift, road.SurfaceFade);
            e.Add(arm);
        });
        Beside("T Junction", e =>
        {
            e.Transform.Position = centre;
            e.Add(new RoadJunction { Reach = 2, Radius = 4, ThroughTraffic = true });
        });
        road.Rebuild();
        editor.Selection.Select((object)branch);

        // Next to the road it leaves, wherever that is kept.
        Entity Beside(string name, Action<Entity> setup) => editor.Scenes.CreateEntity(name, road.Entity!.Parent, e =>
        {
            setup(e);
            if (road.Entity!.Parent is { } parent) TerrainLayout.ToLocal(e, parent);
        });
    }

    static void Split(IEditorContext editor, Road road, float distance, int surface)
    {
        if (road.SplitPoints(distance) is not var (first, second) || road.Entity?.Get<Spline>() is not { } spline) return;
        var before = spline.Points.ToList();
        using var group = editor.Undo.BeginGroup("Split Road");
        var original = road.Entity!;
        editor.Scenes.CreateEntity(original.Name + " 2", original.Parent, e =>
        {
            e.Transform.Position = original.Transform.Position;
            e.Transform.Rotation = original.Transform.Rotation;
            e.Transform.Scale = original.Transform.Scale;
            e.Add(new Spline { Points = second });
            var other = new Road();
            road.CopySettingsTo(other);
            if (surface > 0) other.Surface = (RoadSurface)(surface - 1);
            e.Add(other);
        });
        void Set(List<Vector3> points) { spline.Points = [.. points]; road.Rebuild(); editor.Scenes.MarkDirty(); }
        editor.Undo.Record(new UndoableAction("Cut Road Path", () => Set(first), () => Set(before)));
        Set(first);
    }
}
