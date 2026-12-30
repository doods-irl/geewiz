namespace Geewiz.Editor.Builtins;

/// <summary>The Inspector for <see cref="GroundCover"/>: its layers (add ferns or fallen leaves, or edit the list), where it grows, the chosen layer's material, and what it costs.</summary>
public static class GroundCoverInspector
{
    [ThreadStatic] static int _layer;

    [ComponentInspector(typeof(GroundCover))]
    public static void Draw(Gui gui, IEditorContext editor, GroundCover cover, MemberEditor members)
    {
        var all = ReflectionInspector.Members(typeof(GroundCover)).ToDictionary(m => m.Name);
        void Field(string name, string tip, float? min = null, float? max = null)
        {
            members.Draw(gui, editor, cover, all[name], min: min, max: max);
            gui.Tooltip(tip);
        }

        if (cover.Regional || cover.Entity?.Get<Terrain>()?.Landscape != null)
            Field(nameof(GroundCover.Regional), "Use this object's baked terrain, habitat, rock and tree cover");
        if (!cover.Regional) Field(nameof(GroundCover.Area), "Width and depth of the area, centred on this object, that cover may grow in, in metres", 1, 10_000);

        gui.Text("Plants for:", TextTone.Muted);
        gui.SameLine();
        if (gui.Button("Forest Floor##coverset")) Become(editor, cover, "Forest Floor", TerrainUnderstory.FloorLayers(), 0);
        gui.Tooltip("Replaces the layers with ferns, stones, litter, clover and branches");
        gui.SameLine();
        if (gui.Button("Marsh##coverset")) Become(editor, cover, "Marsh Plants", CoverLayer.Marsh(), 1.2f);
        gui.Tooltip("Replaces the layers with cattails, rushes, sedge, ferns and water lilies, on the wet ground beside rivers and lakes only");
        Field(nameof(GroundCover.NearWater), "Grow only on ground less than this many metres above a river or lake near by, which makes this a marsh. 0 grows anywhere", 0, 6);

        gui.Text("Add:", TextTone.Muted);
        foreach (var (kind, label, tip) in new[]
        {
            (CoverKind.Tussocks, "Tussocks", "Upright grass fans with a cutout texture"),
            (CoverKind.Ferns, "Ferns", "Ferns: fronds arching out from one place, mostly under trees and in patches"),
            (CoverKind.Litter, "Fallen Leaves", "Fallen leaves lying flat on the ground, thickest under trees"),
            (CoverKind.Clover, "Clover", "Low weeds: flat patches of three-lobed leaves, mostly in the open"),
            (CoverKind.Mushrooms, "Mushrooms", "Little groups of mushrooms, in patches under trees"),
            (CoverKind.Pebbles, "Pebbles", "Stones, half buried, in patches"),
            (CoverKind.Branches, "Branches", "Fallen branches with twigs, mostly under trees"),
            (CoverKind.Cattails, "Cattails", "Tall sheaves of blades with brown heads, in shallow water and beside it"),
            (CoverKind.Rushes, "Rushes", "Dense tufts of thin upright stems, for wet ground"),
            (CoverKind.WaterLilies, "Water Lilies", "Leaves and flowers on slow fresh water up to a couple of metres deep"),
        })
        {
            if (gui.Button($"{label}##addcover{kind}")) Add(editor, cover, CoverLayer.Preset(kind));
            gui.Tooltip(tip);
        }
        if (cover.Layers.Count == 0) gui.Callout("No layers yet: add one with the buttons above.", TextTone.Warning);

        // The list: reorder, remove, and every setting of each layer (how many, how big, how far, patches, how much it keeps under trees).
        members.Draw(gui, editor, cover, all[nameof(GroundCover.Layers)]);

        if (cover.Layers.Count > 0)
        {
            _layer = Math.Clamp(_layer, 0, cover.Layers.Count - 1);
            var names = cover.Layers.Select((l, i) => $"{l.Kind} {i + 1}").ToList();
            if (cover.Layers.Count > 1)
            {
                var chosen = _layer;
                if (gui.Dropdown("Material of##cover", ref chosen, names)) _layer = chosen;
            }
            if (gui.Section($"{names[_layer]}: material", defaultOpen: false))
            {
                using var indent = gui.Indent();
                MeshRendererInspector.DrawSettings(gui, editor, cover.Layers[_layer].Material, members, null);
            }
        }

        if (gui.Section("Where it grows", defaultOpen: false))
        {
            using var indent = gui.Indent();
            if (!cover.Regional) Field(nameof(GroundCover.OnTerrain), "Grow on the terrain under each place (its height, slope and paint); off, on flat ground at this object's height");
            if (cover.Regional || cover.OnTerrain)
            {
                var layers = TerrainLayerNames(cover);
                if (layers.Count > 0)
                {
                    var options = new List<string> { "Anywhere" };
                    options.AddRange(layers);
                    var chosen = Math.Clamp(cover.Layer + 1, 0, options.Count - 1);
                    if (gui.Dropdown("Paint Layer", ref chosen, options))
                    {
                        var (old, next) = (cover.Layer, chosen - 1);
                        editor.Undo.Execute("Change Ground Cover Layer", () => { cover.Layer = next; editor.Scenes.MarkDirty(); }, () => { cover.Layer = old; editor.Scenes.MarkDirty(); });
                    }
                    gui.Tooltip("Grow only where this paint layer of the terrain is");
                }
            }
            members.DrawRange(gui, editor, cover, all[nameof(GroundCover.MinSlope)], all[nameof(GroundCover.MaxSlope)], "Slope", 0, 90);
            gui.Tooltip("The flattest and the steepest ground it grows on, in degrees");
            Field(nameof(GroundCover.MinHeight), "The lowest it grows (world Y)", -1000, 5000);
            Field(nameof(GroundCover.MaxHeight), "The highest it grows (world Y)", -1000, 10000);
            Field(nameof(GroundCover.Seed), "The same seed and settings always grow the same cover");
            Field(nameof(GroundCover.ReceiveShadows), "Shows shadows cast onto it (it casts none itself)");
        }

        var counts = Enumerable.Range(0, cover.Layers.Count).Select(i => $"{cover.Layers[i].Kind} {cover.LoadedOf(i):N0}");
        gui.Text(cover.Loaded == 0 ? "Nothing grown yet" : $"{cover.Loaded:N0} grown · " + string.Join(" · ", counts) + (cover.DrawnLast > 0 ? $" · {cover.DrawnLast:N0} drawn · {cover.TrianglesLast:N0} triangles" : ""), TextTone.Muted);
        if (gui.Button("Grow Again##cover")) { cover.Rebuild(); editor.Scenes.MarkDirty(); }
        gui.Tooltip("Grows all of it again (after sculpting the terrain or moving trees)");
        gui.Paragraph("Ground cover is made as you come near, not stored. Each layer says how much it keeps to the ground under trees (the scene's Tree objects and the trees of a nature painter are found, and moving them regrows it). It takes the colour and slope of the terrain under it, sways in the wind, and casts no shadows.", TextTone.Muted);
    }

    /// <summary>Changes what grows to a set of plants that belong together. One undo step.</summary>
    static void Become(IEditorContext editor, GroundCover cover, string name, List<CoverLayer> layers, float nearWater)
    {
        var (before, near) = (cover.Layers, cover.NearWater);
        void Set(List<CoverLayer> to, float wet) { (cover.Layers, cover.NearWater) = (to, wet); cover.Rebuild(); editor.Scenes.MarkDirty(); }
        editor.Undo.Execute(name, () => Set(layers, nearWater), () => Set(before, near));
    }

    static void Add(IEditorContext editor, GroundCover cover, CoverLayer layer)
    {
        editor.Undo.Execute($"Add {layer.Kind}", () => { cover.Layers.Add(layer); cover.Rebuild(); editor.Scenes.MarkDirty(); }, () => { cover.Layers.Remove(layer); cover.Rebuild(); editor.Scenes.MarkDirty(); });
    }

    static List<string> TerrainLayerNames(GroundCover cover) =>
        (cover.Regional ? cover.Entity?.Get<Terrain>() : cover.Entity?.Scene?.All().Select(e => e.Get<Terrain>()).OfType<Terrain>().FirstOrDefault(t => t.Enabled)) is { } terrain
            ? [.. terrain.Layers.Select((l, i) => string.IsNullOrWhiteSpace(l.Name) ? $"Layer {i + 1}" : l.Name)]
            : [];
}
