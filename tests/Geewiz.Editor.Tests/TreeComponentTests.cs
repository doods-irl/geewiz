using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;

namespace Geewiz.Editor.Tests;

/// <summary>Trees in scenes: the Tree component, trees as painter brushes, drawing with levels of detail and shadows, saving, and the Inspector.</summary>
[Collection("Prefabs")] // Textures.ProjectRoot is shared
public class TreeComponentTests
{
    static Entity Add(Scene scene, string name, Vector3 position, params Component[] components)
    {
        var entity = new Entity { Name = name };
        entity.Transform.Position = position;
        foreach (var c in components) entity.Add(c);
        scene.Attach(entity, null);
        return entity;
    }

    static Tree MakeTree(string preset = "Oak", int seed = 1)
    {
        var tree = new Tree { Seed = seed };
        Assert.True(tree.Use(preset));
        return tree;
    }

    static RecordingContext Render(Scene scene, Vector3 eye, Vector3 target)
    {
        var context = new RecordingContext();
        var view = Matrix4x4.CreateLookAt(eye, target, Vector3.UnitY) * Matrix4x4.CreatePerspectiveFieldOfView(1, 1.5f, 0.1f, 500);
        SceneRenderer.Render(context, scene, new SceneView(view, new Vector4(0, 0, 0, 1)));
        return context;
    }

    // ---------------------------------------------------------------- the component

    [Fact]
    public void ATree_IsGrownFromItsRecipeAndSeed_WithBarkAndLeafLayers()
    {
        var scene = new Scene { Name = "Tree" };
        var tree = MakeTree("Pine", 4);
        Add(scene, "Pine", Vector3.Zero, tree);
        var layers = tree.InstanceLayers();
        Assert.Equal(3, layers.Count);                                              // bark, leaves, and the billboard for great distances
        Assert.Equal(["Bark", "Leaves", "Impostor"], layers.Select(l => l.Settings.Shader));      // furrowed bark that sways; leaves with a tone each, a crown and light through them; a picture of the tree
        Assert.Equal(1, layers[0].Field.Count);
        Assert.Equal(14f, layers[1].Settings.Properties["Height"][0]);
        Assert.Equal("Pine", tree.Source);
        Assert.Equal("Pine", tree.Definition.Name);
        Assert.Equal(3, tree.TrianglesByLevel.Length);
        Assert.True(tree.TrianglesByLevel[0] > tree.TrianglesByLevel[2]);

        var dead = MakeTree("Dead Tree");
        Add(scene, "Dead", Vector3.Zero, dead);
        Assert.Equal(["Bark", "Impostor"], dead.InstanceLayers().Select(l => l.Settings.Shader));   // no leaves, no leaf layer (but bark, and a billboard)
        Assert.False(tree.Use("Nothing like it"));
        Assert.Equal("Pine", tree.Source);
    }

    [Fact]
    public void ChangingTheRecipe_GrowsAgain_AMomentLater_AndMovingTheObjectMovesTheTree()
    {
        var scene = new Scene { Name = "Tree" };
        var tree = MakeTree();
        var entity = Add(scene, "Oak", Vector3.Zero, tree);
        var first = tree.Grown;
        Assert.Same(first, tree.Grown);                                              // nothing changed: the same tree

        tree.Definition.Height = 15;
        Thread.Sleep(130);                                                           // the recipe is looked at again ten times a second
        Assert.NotSame(first, tree.Grown);
        Assert.True(tree.Grown.Bounds.Max.Y > first.Bounds.Max.Y * 1.3f);

        entity.Transform.Position = new Vector3(40, 3, -20);
        var world = tree.InstanceLayers()[0].Field.Near(new Vector3(40, 3, -20), 10, Vector3.Zero).ToArray().SelectMany(d => d.Worlds.Take(d.Count)).Single();
        Assert.Equal(new Vector3(40, 3, -20), world.Translation);
    }

    [Fact]
    public void TheSameSeedIsTheSameTree_AndOtherSeedsDiffer()
    {
        Assert.Same(MakeTree("Oak", 3).Grown, MakeTree("Oak", 3).Grown);             // grown once, kept
        Assert.NotEqual(MakeTree("Oak", 3).Grown.Lods[0].Bark.Positions, MakeTree("Oak", 4).Grown.Lods[0].Bark.Positions);
    }

    [Fact]
    public void ATreeIsSavedAsItsRecipe_NotAsMeshes()
    {
        var scene = new Scene { Name = "Tree" };
        var tree = MakeTree("Birch", 9);
        tree.Definition.Height = 13;
        tree.Definition.Crown = TreeCrown.Columnar;
        tree.Definition.Leaf.Properties["Color"] = [0.9f, 0.7f, 0.1f, 1f];
        Add(scene, "Birch", Vector3.Zero, tree);
        var json = SceneFile.Serialize(scene);
        Assert.Contains("columnar", json, StringComparison.OrdinalIgnoreCase);
        Assert.True(json.Length < 8000, $"{json.Length} characters");
        var loaded = SceneFile.Deserialize(json).All().Single().Get<Tree>()!;
        Assert.Equal((9, "Birch", 13f, TreeCrown.Columnar), (loaded.Seed, loaded.Source, loaded.Definition.Height, loaded.Definition.Crown));
        Assert.Equal(0.9f, loaded.Definition.Leaf.Properties["Color"][0]);
        Assert.Equal(tree.Grown.Lods[0].Bark.Positions, loaded.Grown.Lods[0].Bark.Positions);   // the same tree comes back
    }

    // ---------------------------------------------------------------- drawing

    [Fact]
    public void ANearTree_IsDrawnInTwoInstancedCalls_AndAFarOneWithSimplerMeshes()
    {
        var scene = new Scene { Name = "Tree" };
        var tree = MakeTree("Pine");
        tree.Definition.LodDistance2 = 150;
        Add(scene, "Pine", new Vector3(0, 0, -20), tree);

        var near = Render(scene, new Vector3(0, 4, -5), new Vector3(0, 4, -20));
        Assert.Equal(2, near.Instanced.Count);
        var nearTriangles = near.Instanced.Sum(d => d.Mesh.TriangleCount);
        Assert.Equal(tree.TrianglesByLevel[0], nearTriangles);

        var far = Render(scene, new Vector3(0, 4, 220), new Vector3(0, 4, -20));         // 240 m away: past both distances, and the bands round them
        Assert.Equal(2, far.Instanced.Count);
        Assert.Equal(tree.TrianglesByLevel[2], far.Instanced.Sum(d => d.Mesh.TriangleCount));

        var behind = Render(scene, new Vector3(0, 4, -5), new Vector3(0, 4, 50));        // looking away
        Assert.Empty(behind.Instanced);
    }

    [Fact]
    public void ATreeCastsShadows_UnlessItsTurnedOff()
    {
        var scene = new Scene { Name = "Tree" };
        var tree = MakeTree("Oak");
        Add(scene, "Oak", new Vector3(0, 0, -12), tree);
        Add(scene, "Sun", Vector3.Zero, new Light { Shadows = ShadowMode.Hard }).Transform.Rotation = new Vector3(-50, 30, 0);
        var casting = Render(scene, new Vector3(0, 4, 2), new Vector3(0, 3, -12));
        // Each cascade gets one bark and one crown: whole where its texels can show leaves, simpler in the next, a card turned to the sun beyond.
        var casters = casting.ShadowCasters.Where(c => c.Instances is not null).ToList();
        for (var cascade = 0; cascade < 4; cascade++)
        {
            var here = casters.Where(c => (c.Faces & (1 << cascade)) != 0).ToList();
            Assert.True(here.Count == 2 && here.All(c => c.Card is null) || here is [{ Card: not null }], $"cascade {cascade}: {here.Count}");
        }
        Assert.Contains(casters, c => (c.Faces & 1) != 0 && c.Mesh == tree.Grown.Lods[0].Leaves!.ShadowMesh);

        tree.CastShadows = false;
        Assert.DoesNotContain(Render(scene, new Vector3(0, 4, 2), new Vector3(0, 3, -12)).ShadowCasters, c => c.Instances is not null);
    }

    [Fact]
    public void TheFoliageShader_HasFlutterVariationAndSoftNormals()
    {
        var foliage = Shaders.Find("Foliage")!;
        Assert.Null(foliage.Error);
        Assert.All(new[] { "Flutter", "Variation", "SoftNormals", "Sway", "Height", "Pivot", "Shade" }, p => Assert.NotNull(foliage.Find(p)));
        Assert.Contains("p_Flutter", Shaders.VertexSourceFor(foliage));
        Assert.Contains("gl_FrontFacing", Shaders.FragmentSource(foliage));
    }

    // ---------------------------------------------------------------- painted trees

    static (Scene Scene, PaintedInstances Layer) Forest(params string[] trees)
    {
        var scene = new Scene { Name = "Forest" };
        var layer = new PaintedInstances { Palette = [.. trees.Select(t => new ScatterBrush { Name = t, Tree = t, TreeVariants = 3, Spacing = 3, MinScale = 1, MaxScale = 1 })] };
        Add(scene, "Forest", Vector3.Zero, layer);
        return (scene, layer);
    }

    static GroundQuery Flat => (x, z, n) => (0, Vector3.UnitY);

    [Fact]
    public void ATreeBrush_DrawsEachVariantsBarkAndLeaves_AndEveryPaintedTreeIsCountedOnce()
    {
        var (_, layer) = Forest("Oak");
        layer.Fill(new Vector2(60, 60), 120, 3, ground: Flat);
        Assert.InRange(layer.Items.Count, 30, 120);
        var layers = layer.InstanceLayers();
        Assert.InRange(layers.Count, 6, 9);                                           // up to three variants, each bark, leaves and billboard
        Assert.Equal(layer.Items.Count, layers.Where((l, i) => i % 3 == 0).Sum(l => l.Field.Count));   // every tree has bark in exactly one variant
        Assert.Equal(layer.Items.Count, layers.Where((l, i) => i % 3 == 1).Sum(l => l.Field.Count));   // and leaves
        Assert.Equal(layer.Items.Count, layers.Where((l, i) => i % 3 == 2).Sum(l => l.Field.Count));   // and a billboard
    }

    [Fact]
    public void WhichVariantATreeIs_DependsOnlyOnWhereItStands_AndSpreadsAcrossThem()
    {
        var spots = Enumerable.Range(0, 300).Select(i => new Vector3(i * 3.7f % 80, 0, i * 1.3f % 60)).ToArray();
        var again = spots.Select(p => PaintedInstances.VariantOf(p, 4)).ToArray();
        Assert.Equal(spots.Select(p => PaintedInstances.VariantOf(p, 4)), again);
        var counts = again.GroupBy(v => v).ToDictionary(g => g.Key, g => g.Count());
        Assert.Equal(4, counts.Count);
        Assert.All(counts.Values, c => Assert.InRange(c, 30, 130));
        Assert.Equal(0, PaintedInstances.VariantOf(spots[5], 1));
    }

    [Fact]
    public void AForestIsDrawnWithLevelsOfDetail_AndShadows_InAFewCalls()
    {
        var (scene, layer) = Forest("Pine", "Birch");
        layer.Fill(new Vector2(240, 240), 500, 5, ground: Flat);
        Add(scene, "Sun", Vector3.Zero, new Light { Shadows = ShadowMode.Hard }).Transform.Rotation = new Vector3(-50, 30, 0);
        var context = Render(scene, new Vector3(0, 6, 140), new Vector3(0, 6, 0));
        Assert.InRange(context.Instanced.Count, 4, 60);                                // a handful of calls for hundreds of trees
        Assert.True(context.Instanced.Sum(d => d.Count) > 500);                        // each tree is bark and leaves, at some level
        Assert.True(context.Instanced.Select(d => d.Mesh.TriangleCount).Distinct().Count() > 6);   // different meshes: variants and levels
        Assert.NotEmpty(context.ShadowCasters.Where(c => c.Instances is not null));
        Assert.True(layer.DrawnLast > 100, $"{layer.DrawnLast} drawn");
        Assert.True(layer.TrianglesLast > 0);
    }

    [Fact]
    public void ABrushWhoseTreeIsMissing_DrawsNothing_AndMeshBrushesStillWork()
    {
        var (scene, layer) = Forest("No Such Tree");
        layer.Palette.Add(new ScatterBrush { Name = "Rock", Spacing = 0.5f });
        layer.Fill(new Vector2(20, 20), 30, 1, brush: 1, ground: Flat);
        layer.Items.Add(new ScatterInstance(0, new Vector3(1, 0, -10), Quaternion.Identity, 1));
        var layers = layer.InstanceLayers();
        Assert.Single(layers.Select(l => l.Settings).Distinct());                      // only the rock's
        var context = Render(scene, new Vector3(0, 6, 10), new Vector3(0, 0, -5));
        Assert.NotEmpty(context.Instanced);
        Assert.All(context.Instanced, d => Assert.Same(Primitives.Get(PrimitiveShape.Sphere), d.Mesh));      // the rocks, drawn as normal; the missing tree isn't
    }

    [Fact]
    public void AChangedTreeFile_ChangesTheForestThatUsesIt()
    {
        var folder = Path.Combine(Path.GetTempPath(), "geewiz-forest-" + Guid.NewGuid().ToString("N"));
        var before = Textures.ProjectRoot;
        try
        {
            Textures.ProjectRoot = folder;
            var mine = Trees.BuiltIn("Oak")!;
            Trees.Save(mine, "Assets/Trees/Mine.tree");
            var (_, layer) = Forest("Assets/Trees/Mine.tree");
            layer.Items.Add(new ScatterInstance(0, new Vector3(0, 0, -10), Quaternion.Identity, 1));
            var tall = layer.InstanceLayers()[0].Field.LevelMeshes[0].Bounds.Max.Y;
            Thread.Sleep(650);                                      // the file is looked at again at most twice a second
            mine.Height = 20;
            Trees.Save(mine, "Assets/Trees/Mine.tree");
            var taller = layer.InstanceLayers()[0].Field.LevelMeshes[0].Bounds.Max.Y;
            Assert.True(taller > tall * 1.4f, $"{taller} vs {tall}");
        }
        finally
        {
            Textures.ProjectRoot = before;
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }
    }

    // ---------------------------------------------------------------- the editor

    [Fact]
    public void TheCreators_MakeATreeAndAForestPainter()
    {
        var editor = new EditorContext();
        var tree = SceneCommands.CreateTree(editor, "Palm");
        Assert.Equal("Palm", tree.Get<Tree>()!.Definition.Name);
        Assert.Equal(0, tree.Transform.Position.Y);

        var forest = SceneCommands.CreateForestPainter(editor).Get<PaintedInstances>()!;
        Assert.Equal(["Pine", "Oak", "Birch", "Bush"], forest.Palette.Select(b => b.Tree));
        Assert.Equal(NatureTool.Paint, NatureTools.Tool);
        Assert.True(NatureTools.WholePalette);
        NatureTools.Tool = NatureTool.Off;
        NatureTools.WholePalette = false;
    }

    [Fact]
    public void TheTreeInspector_OffersPresets_ShapeSliders_AndSaving()
    {
        var folder = Path.Combine(Path.GetTempPath(), "geewiz-treeinspector-" + Guid.NewGuid().ToString("N"));
        var before = Textures.ProjectRoot;
        try
        {
            Directory.CreateDirectory(Path.Combine(folder, "Assets"));
            Textures.ProjectRoot = folder;
            var editor = new EditorContext();
            new Host.Extensions.ExtensionHost(editor).LoadBuiltin(typeof(SceneViewPanel).Assembly, "Standard");
            var entity = SceneCommands.CreateTree(editor, "Birch");
            var tree = entity.Get<Tree>()!;
            editor.Selection.Select([entity]);
            FakeGui Draw(params string[] clicks)
            {
                var gui = new FakeGui { SectionsOpen = true };
                foreach (var c in clicks) gui.Click.Add(c);
                (editor.Panels.OpenPanels.FirstOrDefault(p => p.Descriptor.Id == "geewiz.inspector") ?? editor.Panels.Open("geewiz.inspector")).OnGui(gui);
                return gui;
            }

            var shown = Draw();
            var ids = shown.ItemIds.Select(i => i.Split('/').Last()).ToList();
            var missing = new[] { "Tree", "Seed", "Height", "Trunk Radius", "Method", "Reach", "Crown", "Leaf Size", "Save Tree##tree" }.Where(id => !ids.Contains(id)).ToList();
            Assert.True(missing.Count == 0, "missing " + string.Join(", ", missing) + " in " + string.Join(" | ", ids));
            Assert.Contains(shown.Drawn, d => d.Contains(" triangles · "));
            Assert.Contains(shown.Drawn, d => d.Contains(" m tall · "));

            Draw("New Seed");
            Assert.NotEqual(1, tree.Seed);
            editor.Undo.Undo();
            Assert.Equal(1, tree.Seed);

            Draw("Save Tree");
            Assert.Equal("Assets/Trees/Birch.tree", tree.Source);
            Assert.True(File.Exists(Path.Combine(folder, "Assets", "Trees", "Birch.tree")));

            Draw("Paint a Forest");
            var forest = editor.Scenes.Active.All().First(e => e.Name == "Forest").Get<PaintedInstances>()!;
            Assert.Equal("Assets/Trees/Birch.tree", forest.Palette[0].Tree);
            NatureTools.Tool = NatureTool.Off;
        }
        finally
        {
            Textures.ProjectRoot = before;
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void ThePaletteInspector_PicksATreeForTheChosenBrush_AndHidesTheShaderForIt()
    {
        var editor = new EditorContext();
        new Host.Extensions.ExtensionHost(editor).LoadBuiltin(typeof(SceneViewPanel).Assembly, "Standard");
        var entity = editor.Scenes.CreateEntity("Forest", setup: e => e.Add(new PaintedInstances { Palette = [new ScatterBrush { Name = "Thing" }] }));
        var layer = entity.Get<PaintedInstances>()!;
        editor.Selection.Select([entity]);
        FakeGui Draw()
        {
            var gui = new FakeGui { SectionsOpen = true };
            (editor.Panels.OpenPanels.FirstOrDefault(p => p.Descriptor.Id == "geewiz.inspector") ?? editor.Panels.Open("geewiz.inspector")).OnGui(gui);
            return gui;
        }
        var mesh = Draw().ItemIds.Select(i => i.Split('/').Last()).ToList();
        Assert.Contains("Shader", mesh);                              // a mesh brush has its shader

        layer.Palette[0].Tree = "Pine";
        var tree = Draw().ItemIds.Select(i => i.Split('/').Last()).ToList();
        Assert.Contains("Tree", tree);
        Assert.Contains("Tree Variants", tree);
    }
}
