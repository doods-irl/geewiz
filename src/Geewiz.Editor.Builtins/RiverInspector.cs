using System.Numerics;

namespace Geewiz.Editor.Builtins;

/// <summary>The Inspector for <see cref="River"/>: its shape and flow, its look, and the buttons that fit it to the land (lay the path on the terrain, cut the channel).</summary>
public static class RiverInspector
{
    static float _offset;
    static float _bankWidth = 4;
    static float _bankSlope = 0.5f;

    [ComponentInspector(typeof(River))]
    public static void Draw(Gui gui, IEditorContext editor, River river, MemberEditor members) => Draw(gui, editor, river, members, default);

    public static void Draw(Gui gui, IEditorContext editor, River river, MemberEditor members, InspectorPage page)
    {
        RiverBakeControls.Draw(gui, editor, river, page);
        var all = ReflectionInspector.Members(typeof(River)).ToDictionary(m => m.Name);
        void Field(string name, string tip, float? min = null, float? max = null)
        {
            members.Draw(gui, editor, river, all[name], min: min, max: max);
            gui.Tooltip(tip);
        }

        if (page.ShowsTop)
        {
            Field(nameof(River.TraceFromSpring), "Use this object as a source. When baking, follow the Watershed drainage grid to the outlet.");
            if (river.TraceFromSpring)
                gui.Paragraph("Place this object above a Terrain with a Watershed. The bake generates the path. Keep the source upright and at unit scale.", TextTone.Muted);
            else if (river.Entity?.Get<Spline>() is null)
            {
                gui.Paragraph("A river follows the Spline on this object: add one (Add Component > Spline) and edit its points in the Scene view.", TextTone.Warning);
                if (gui.Button("Add Spline##river"))
                {
                    var entity = river.Entity!;
                    editor.Undo.Execute("Add Spline", () => { entity.Add(new Spline()); editor.Scenes.MarkDirty(); }, () => { if (entity.Get<Spline>() is { } s) entity.Remove(s); editor.Scenes.MarkDirty(); });
                }
            }

            Field(nameof(River.Width), "How wide the river is, in metres (scaled along its length by the width curve)", 0.2f, 500);
            members.Draw(gui, editor, river, all[nameof(River.WidthProfile)]);
            gui.Tooltip("Scales the width from the start (0) to the end (1): a spring that widens into a river");
            Field(nameof(River.Depth), "How deep the water is in the middle, in metres: the channel is a smooth bowl, shallower towards the banks", 0.05f, 30);
            members.Draw(gui, editor, river, all[nameof(River.DepthProfile)]);
            gui.Tooltip("Scales the depth from the start (0) to the end (1): pools, riffles and shallow braided reaches");
            Field(nameof(River.Speed), "How fast the water runs along the path, in metres a second (slower near the banks). Floating bodies drift at about this speed", 0, 20);
            if (river.RunoffDischarge > 0)
                gui.Text($"Flow {river.Discharge:0.00} m³/s · Runoff {river.RunoffDischarge:0.00} m³/s · Current {river.CurrentSpeed:0.00} m/s · Silt {river.SedimentFraction:P2}", TextTone.Muted);
        }
        if (page.Section(gui, "Channel and floodplain"))
        {
            Field(nameof(River.FollowValley), "Shift the channel towards lower ground inside the spline corridor.");
            Field(nameof(River.FitToBanks), "End the water where the ground rises above it, inside the width curve. The water then takes the shape of its channel.");
            Field(nameof(River.DeflectAroundRocks), "Split flow around solid painted objects and static colliders.");
            Field(nameof(River.BankHeight), "Water rise in metres before the river spills over its banks.", 0, 3);
            Field(nameof(River.FloodplainReach), "Maximum connected overbank spread on each side in metres.", 0, 48);
            gui.Text($"Rise {river.Rise:0.00} m · Depth {river.WettedDepth:0.00} m · Nominal width {river.WettedWidth:0.00} m");
        }
        if (page.ShowsTop) Field(nameof(River.Detail), "Metres between rows of the surface along the river: smaller shows finer ripples and costs more", 0.1f, 5);

        if (page.Section(gui, "Look"))
        {
            using var indent = gui.Indent();
            Field(nameof(River.ShallowColor), "Thin water over a bright bed");
            Field(nameof(River.DeepColor), "The deepest part");
            Field(nameof(River.FoamColor), "Foam at the banks and in rapids");
            Field(nameof(River.Clarity), "How deep you can see, in metres", 0.05f, 50);
            Field(nameof(River.Opacity), "How solid the deepest part looks", 0, 1);
            Field(nameof(River.ShoreFade), "Depth, in metres, over which the water fades clear at the banks", 0, 2);
            Field(nameof(River.Ripple), "How high the ripples are, in metres", 0, 0.5f);
            Field(nameof(River.RippleLength), "How far apart the larger ripples are, in metres", 0.2f, 20);
            Field(nameof(River.FoamAmount), "How much foam there is, at the banks and in rapids. 0 is quiet water with none", 0, 2);
            Field(nameof(River.FloatingLeaves), "Fallen leaves drifting on the water, thickest near the banks", 0, 1);
            Field(nameof(River.Shelter), "How much the banks and trees hide the sky from the water: 0 for open country, 1 for a wooded valley", 0, 1);
            Field(nameof(River.FoamBankWidth), "How deep, in metres, the bank foam reaches", 0, 3);
            Field(nameof(River.RapidsAmount), "How much whitewater where the path falls steeply (0 none, 1 usual)", 0, 3);
            Field(nameof(River.Reflection), "How much of the sky shows at a low angle", 0, 1);
            Field(nameof(River.Glitter), "How strongly the sun glitters", 0, 2);
            Field(nameof(River.Smoothness), "How tight the highlights are", 0, 1);
            Field(nameof(River.Caustics), "Under water: how strongly the sun's wandering lines of light show on the bed (0 none)", 0, 3);
        }

        if (!river.TraceFromSpring && page.Section(gui, "Fit to the land", defaultOpen: true))
        {
            using var indent = gui.Indent();
            gui.Slider("Height above ground (m)##riverOffset", ref _offset, -5, 5);
            gui.Tooltip("Settle on Terrain puts the path this far above the ground under it");
            if (gui.Button("Settle on Terrain##river")) Settle(editor, river);
            gui.Tooltip("Moves each point of the path onto the ground under it, and never lets the river run uphill (one undo step)");
            gui.Slider("Bank width (m)##riverBank", ref _bankWidth, 0.5f, 30);
            gui.Tooltip("How far beyond the water's edge the ground is blended onto the bank");
            gui.Slider("Bank slope##riverSlope", ref _bankSlope, 0.05f, 2);
            gui.Tooltip("How steeply the bank rises away from the water: metres up for every metre out");
            if (gui.Button("Carve Channel##river")) Carve(editor, river);
            gui.Tooltip("Cuts the river's bed into the terrain: the ground under the water drops to the channel and meets the bank smoothly (one undo step)");
        }

        if (!page.ShowsTop) return;
        var rapids = river.Length > 1 ? river.Drop / river.Length : 0;
        gui.Text($"{river.Length:0.#} m long · falls {river.Drop:0.##} m ({rapids * 100:0.#}%) · {river.Triangles:N0} triangles in {river.ChunkCount} pieces" + (river.DrawnChunks > 0 ? $" · {river.DrawnChunks} drawn" : ""), TextTone.Muted);
        gui.Paragraph("The river follows the Spline on this object: drag its points in the Scene view. The water flows from the first point to the last, ripples and foam run with it, and a body with Buoyant drifts downstream. It is see-through and casts no shadows.", TextTone.Muted);
    }

    static List<Terrain> Terrains(River river) =>
        river.Entity?.Scene?.Active<Terrain>().Where(t => t.Enabled).ToList() ?? [];

    static void Settle(IEditorContext editor, River river)
    {
        if (river.Entity?.Get<Spline>() is not { } spline) return;
        var before = spline.Points.ToList();
        if (river.SettleOnTerrain(_offset) == 0) return;
        var after = spline.Points.ToList();
        void Set(List<Vector3> points) { spline.Points = [.. points]; river.Rebuild(); editor.Scenes.MarkDirty(); }
        editor.Undo.Record(new UndoableAction("Settle River on Terrain", () => Set(after), () => Set(before)));
        editor.Scenes.MarkDirty();
    }

    static void Carve(IEditorContext editor, River river)
    {
        var terrains = Terrains(river);
        var before = terrains.Select(t => t.Capture()).ToList();
        var changed = new List<int>();
        for (var i = 0; i < terrains.Count; i++)
            if (river.Carve(terrains[i], _bankWidth, _bankSlope) > 0) changed.Add(i);
        if (changed.Count == 0) return;
        var after = terrains.Select(t => t.Capture()).ToList();
        void Apply(List<TerrainState> states) { foreach (var i in changed) terrains[i].Restore(states[i]); editor.Scenes.MarkDirty(); }
        editor.Undo.Record(new UndoableAction("Carve River Channel", () => Apply(after), () => Apply(before)));
        editor.Scenes.MarkDirty();
    }
}
