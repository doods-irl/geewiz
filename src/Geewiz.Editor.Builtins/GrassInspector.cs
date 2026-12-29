namespace Geewiz.Editor.Builtins;

/// <summary>The Inspector for <see cref="Grass"/>: how dense and tall it is, where it may grow (the terrain's paint, slope, height and patches), its material, and what it costs.</summary>
public static class GrassInspector
{
    [ComponentInspector(typeof(Grass))]
    public static void Draw(Gui gui, IEditorContext editor, Grass grass, MemberEditor members)
    {
        var all = ReflectionInspector.Members(typeof(Grass)).ToDictionary(m => m.Name);
        void Field(string name, string tip, float? min = null, float? max = null)
        {
            members.Draw(gui, editor, grass, all[name], min: min, max: max);
            gui.Tooltip(tip);
        }

        if (grass.Regional || grass.Entity?.Get<Terrain>()?.Landscape != null)
            Field(nameof(Grass.Regional), "Use this object's baked terrain, habitat, rock and tree cover");
        if (!grass.Regional) Field(nameof(Grass.Area), "Width and depth of the area, centred on this object, that grass may grow in, in metres", 1, 10_000);
        Field(nameof(Grass.Distance), "How far from the camera grass is drawn: it thins and shrinks to nothing towards this", 5, 500);
        Field(nameof(Grass.Density), "Clumps on each square metre, before the rules and patches thin them", 0.1f, 20);
        Field(nameof(Grass.Blades), "Blades in a clump (up close)", 2, 16);
        Field(nameof(Grass.Height), "How tall the blades are, in metres", 0.05f, 3);
        Field(nameof(Grass.HeightVariation), "How much taller or shorter a clump may be (0.3: a third)", 0, 0.9f);
        Field(nameof(Grass.Width), "How wide a blade is at its foot, in metres", 0.005f, 0.3f);
        Field(nameof(Grass.ClumpRadius), "How far a clump's blades spread from its middle", 0, 0.6f);

        if (gui.Section("Where it grows"))
        {
            using var indent = gui.Indent();
            Field(nameof(Grass.AvoidRoads), "Leave road surfaces and shoulders clear of grass and flowers");
            if (!grass.Regional) Field(nameof(Grass.OnTerrain), "Grow on the terrain under each place (its height, slope and paint); off, on flat ground at this object's height");
            if (grass.Regional || grass.OnTerrain)
            {
                var layers = TerrainLayerNames(grass);
                if (layers.Count > 0)
                {
                    var options = new List<string> { "Anywhere" };
                    options.AddRange(layers);
                    var chosen = Math.Clamp(grass.Layer + 1, 0, options.Count - 1);
                    if (gui.Dropdown("Paint Layer", ref chosen, options))
                    {
                        var (old, next) = (grass.Layer, chosen - 1);
                        editor.Undo.Execute("Change Grass Layer", () => { grass.Layer = next; editor.Scenes.MarkDirty(); }, () => { grass.Layer = old; editor.Scenes.MarkDirty(); });
                    }
                    gui.Tooltip("Grow only where this paint layer of the terrain is: paint grass onto the ground and it grows there, thinning at the edges of the paint");
                }
            }
            members.DrawRange(gui, editor, grass, all[nameof(Grass.MinSlope)], all[nameof(Grass.MaxSlope)], "Slope", 0, 90);
            gui.Tooltip("The flattest and the steepest ground it grows on, in degrees");
            Field(nameof(Grass.MinHeight), "The lowest it grows (world Y)", -1000, 5000);
            Field(nameof(Grass.MaxHeight), "The highest it grows (world Y)", -1000, 10000);
            Field(nameof(Grass.PatchScale), "How big the bare and lush patches are, in metres", 1, 200);
            Field(nameof(Grass.PatchStrength), "How much the patches matter: 0 even grass, 1 bare ground between lush clumps", 0, 1);
            Field(nameof(Grass.Seed), "The same seed and settings always grow the same grass");
        }
        if (gui.Section("Flowers", defaultOpen: grass.FlowerDensity > 0))
        {
            using var indent = gui.Indent();
            Field(nameof(Grass.FlowerDensity), "Flowers on each square metre before their patches thin them (0: none). They grow in patches, by the same rules as the grass", 0, 20);
            if (grass.FlowerDensity > 0)
            {
                Field(nameof(Grass.FlowerHeight), "How tall a flower's stem is, in metres", 0.05f, 2);
                Field(nameof(Grass.FlowerSize), "The radius of a flower's head, in metres", 0.01f, 0.4f);
                Field(nameof(Grass.FlowerDistance), "How far from the camera flowers are drawn: they thin and sink to nothing towards this", 5, 300);
                Field(nameof(Grass.FlowerPatchScale), "How big the patches are, in metres", 1, 100);
                Field(nameof(Grass.FlowerPatchStrength), "How much patches matter: 0 flowers spread evenly, 1 only in the middle of patches", 0, 1);
                Field(nameof(Grass.FlowerColors), "The petal colours: a patch is mostly one of them, with a few of the others among it");
                if (gui.Section("Flower Material", defaultOpen: false))
                {
                    using var inner = gui.Indent();
                    MeshRendererInspector.DrawSettings(gui, editor, grass.FlowerMaterial, members, null);
                }
            }
        }
        if (gui.Section("Detail", defaultOpen: false))
        {
            using var indent = gui.Indent();
            Field(nameof(Grass.NearDistance), "Clumps nearer than this have all their blades", 2, 200);
            Field(nameof(Grass.MidDistance), "From here clumps are the simplest (two crossed blades)", 4, 400);
            Field(nameof(Grass.ReceiveShadows), "Shows shadows cast onto the grass (it casts none itself)");
        }
        if (gui.Section("Material", defaultOpen: false))
        {
            using var indent = gui.Indent();
            MeshRendererInspector.DrawSettings(gui, editor, grass.Material, members, null);
        }

        gui.Text($"{grass.ClumpsLoaded:N0} clumps grown in {grass.ChunksLoaded:N0} chunks" + (grass.DrawnLast > 0 ? $" · {grass.DrawnLast:N0} drawn · {grass.TrianglesLast:N0} triangles" : "")
            + (grass.FlowerDensity > 0 ? $" · {grass.FlowersLoaded:N0} flowers ({grass.FlowersDrawn:N0} drawn)" : ""), TextTone.Muted);
        if (gui.Button("Grow Again##grass")) { grass.Rebuild(); editor.Scenes.MarkDirty(); }
        gui.Tooltip("Grows all the grass again (after sculpting or painting the terrain under it)");
        gui.Paragraph("Grass is made as you come near, not stored: only these settings are saved. On a terrain each blade takes the colour and light of the ground under it. Flowers grow in patches of one colour among it. It rolls in gusts of the scene's wind (Window > Environment > Wind), glows when the sun is behind it, leans away from objects with a Grass Bender, shrinks away with distance, and casts no shadows.", TextTone.Muted);
    }

    /// <summary>The paint layers' names of the first terrain in the scene.</summary>
    static List<string> TerrainLayerNames(Grass grass) =>
        (grass.Regional ? grass.Entity?.Get<Terrain>() : grass.Entity?.Scene?.All().Select(e => e.Get<Terrain>()).OfType<Terrain>().FirstOrDefault(t => t.Enabled)) is { } terrain
            ? [.. terrain.Layers.Select((l, i) => string.IsNullOrWhiteSpace(l.Name) ? $"Layer {i + 1}" : l.Name)]
            : [];
}
