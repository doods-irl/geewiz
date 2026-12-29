using System.Numerics;
using Geewiz.Editor.Builtins;

namespace Geewiz.Editor.Tests;

/// <summary>Trees far away as cards that show the tree itself, and the other kinds of ground cover (clover, mushrooms, pebbles, fallen branches).</summary>
public class BillboardAndKindsTests
{
    static Entity Add(Scene scene, string name, Vector3 position, params Component[] components)
    {
        var entity = new Entity { Name = name };
        entity.Transform.Position = position;
        foreach (var c in components) entity.Add(c);
        scene.Attach(entity, null);
        return entity;
    }

    // ---------------------------------------------------------------- billboards

    [Fact]
    public void ATreeBillboard_CastsTheTreesOwnShape_FromThreeCrossedCards()
    {
        var oak = Trees.BuiltIn("Oak")!;
        var tree = TreeGenerator.Generate(oak, 4);
        var billboard = tree.Billboard!;
        Assert.NotNull(billboard);
        Assert.Same(billboard, tree.Billboard);                                            // drawn once
        var picture = Textures.Load(billboard.TextureKey)!;
        Assert.Equal((TreeBillboard.Size * TreeBillboard.Views, TreeBillboard.Size), (picture.Width, picture.Height));
        Assert.True(picture.HasAlpha);
        int Alpha(int x, int y) => picture.Pixels[(y * picture.Width + x) * 4 + 3];
        for (var view = 0; view < TreeBillboard.Views; view++)
        {
            var left = view * TreeBillboard.Size;
            Assert.Equal(0, Alpha(left + 3, 3));                                           // sky in the corners
            Assert.Equal(255, Alpha(left + TreeBillboard.Size / 2, TreeBillboard.Size - 6));   // the trunk at the foot of each side
            var covered = Enumerable.Range(0, TreeBillboard.Size * TreeBillboard.Size).Count(i => Alpha(left + i % TreeBillboard.Size, i / TreeBillboard.Size) > 127);
            Assert.InRange(covered / (float)(TreeBillboard.Size * TreeBillboard.Size), 0.12f, 0.8f);
        }
        // The crown is green (the leaves' colour times the leaf picture), the trunk brown.
        var crown = Enumerable.Range(0, 60).Select(i => (X: 20 + i * 3, Y: 40 + i % 20)).Where(p => Alpha(p.X, p.Y) > 127).Select(p => (picture.Pixels[(p.Y * picture.Width + p.X) * 4], picture.Pixels[(p.Y * picture.Width + p.X) * 4 + 1])).ToList();
        Assert.NotEmpty(crown);
        Assert.True(crown.Average(c => c.Item2) > crown.Average(c => c.Item1), "the crown is greener than red");

        Assert.All(Enumerable.Range(0, 12), i => Assert.True(billboard.Mesh.UVs![i].X <= 1));   // three quads first, for the shadow; then the card that is seen
        Assert.All(Enumerable.Range(12, billboard.Mesh.Positions.Count - 12), i => Assert.True(billboard.Mesh.UVs![i].X >= 10));
        Assert.InRange(billboard.Mesh.Bounds.Max.Y, tree.Lods[0].Bark.Bounds.Max.Y, tree.Lods[0].Bark.Bounds.Max.Y + 6);
        Assert.Equal("Impostor", billboard.Material.Shader);
        Assert.Equal(billboard.TextureKey, billboard.Material.Textures["Cutout"]);
        Assert.Equal(billboard.Extent.Y, billboard.Material.Properties["Height"][0]);

        Textures.Clear();
        Assert.Null(Textures.Load(billboard.TextureKey));
        billboard.Ensure();
        Assert.NotNull(Textures.Load(billboard.TextureKey));
    }

    [Fact]
    public void BillboardsCanBeSwitchedOff_AndTheOldShaderIsGone()
    {
        Assert.Equal(320f, new TreeDefinition().BillboardDistance);
        var none = Trees.BuiltIn("Pine")!;
        none.BillboardDistance = 0;
        Assert.Null(TreeGenerator.Generate(none, 1).Billboard);
        Assert.Null(Shaders.Find("Billboard"));
        var shader = Shaders.Find("Impostor")!;
        Assert.Null(shader.Error);
        Assert.Equal(ShaderCull.Off, shader.Cull);
        foreach (var property in new[] { "Cutout", "Views", "Shape", "Brightness", "Sway", "Height" }) Assert.NotNull(shader.Find(property));
        Assert.Contains("discard", shader.Surface);
        Assert.Equal(1, TreeBillboard.Nothing.TriangleCount);
        Assert.Equal(0f, TreeBillboard.Nothing.Bounds.Size.Length());                       // and it covers no area
    }

    [Fact]
    public void ATreeComponent_SwitchesToItsBillboard_FarAway_ThroughALevelThatDrawsNothing()
    {
        var scene = new Scene { Name = "Far" };
        var tree = new Tree { Seed = 2 };
        tree.Use("Oak");
        (tree.Definition.LodDistance2, tree.Definition.BillboardDistance) = (130, 200);
        Add(scene, "Oak", Vector3.Zero, tree);
        var layers = tree.InstanceLayers();
        Assert.Equal(["Bark", "Leaves", "Impostor"], layers.Select(l => l.Settings.Shader));
        Assert.True(layers[0].CastShadows && layers[1].CastShadows);
        Assert.True(layers[2].CastShadows);                                                 // the cards cast too: the shadow pass switches to them at half the distance
        var far = Math.Max(200f, tree.Definition.LodDistance2 + 10);
        Assert.Equal(4, layers[0].Field.LevelMeshes.Count);
        Assert.Same(TreeBillboard.Nothing, layers[0].Field.LevelMeshes[3]);                 // the bark and leaves are nothing past it
        Assert.Same(TreeBillboard.Nothing, layers[1].Field.LevelMeshes[3]);
        Assert.Same(TreeBillboard.Nothing, layers[2].Field.LevelMeshes[0]);                 // and the cards nothing before it
        Assert.Same(tree.Grown.Billboard!.Mesh, layers[2].Field.LevelMeshes[1]);
        Assert.Equal(200f, far);

        tree.Definition.BillboardDistance = 0;
        Thread.Sleep(130);
        Assert.Equal(2, tree.InstanceLayers().Count);
        Assert.Equal(3, tree.InstanceLayers()[0].Field.LevelMeshes.Count);
    }

    [Fact]
    public void TheRenderer_DrawsTheBillboard_BeyondItsDistance_AndTheMeshesNearer()
    {
        static Matrix4x4 View(float z) => Matrix4x4.CreateLookAt(new Vector3(0, 3, z), new Vector3(0, 3, 0), Vector3.UnitY) * Matrix4x4.CreatePerspectiveFieldOfView(1, 1.6f, 0.1f, 800);
        var scene = new Scene { Name = "Distance" };
        Add(scene, "Sun", Vector3.Zero, new Light());
        var tree = new Tree { Seed = 2 };
        tree.Use("Oak");
        Add(scene, "Oak", Vector3.Zero, tree);
        var cards = tree.Grown.Billboard!.Mesh;

        var near = new RecordingContext();
        SceneRenderer.Render(near, scene, new SceneView(View(30), Vector4.One));
        Assert.DoesNotContain(near.Instanced, d => ReferenceEquals(d.Mesh, cards));
        Assert.Contains(near.Instanced, d => ReferenceEquals(d.Mesh, tree.Grown.Lods[0].Bark));

        var far = new RecordingContext();
        SceneRenderer.Render(far, scene, new SceneView(View(400), Vector4.One));
        Assert.Contains(far.Instanced, d => ReferenceEquals(d.Mesh, cards) && d.Count == 1);
        Assert.DoesNotContain(far.Instanced, d => ReferenceEquals(d.Mesh, tree.Grown.Lods[0].Bark) || ReferenceEquals(d.Mesh, tree.Grown.Lods[2].Bark));
    }

    [Fact]
    public void PaintedTrees_HaveBillboardsToo_AndTheyCastShadows()
    {
        var scene = new Scene { Name = "Painted" };
        var painted = new PaintedInstances { Palette = [new ScatterBrush { Name = "Pines", Tree = "Pine", TreeVariants = 2, CastShadows = true }] };
        painted.Items.Add(new ScatterInstance(0, new Vector3(5, 0, 5), Quaternion.Identity, 1));
        Add(scene, "Forest", Vector3.Zero, painted);
        var layers = painted.InstanceLayers();
        Assert.Contains(layers, l => l.Settings.Shader == "Impostor");
        Assert.All(layers, l => Assert.True(l.CastShadows));
    }

    [Fact]
    public void TheBillboardDistance_IsSavedWithTheRecipe()
    {
        var definition = Trees.BuiltIn("Birch")!;
        definition.BillboardDistance = 333;
        Assert.Equal(333f, TreeDefinition.FromJson(definition.ToJson(), out _)!.BillboardDistance);
        Assert.NotEqual(definition.Signature(), Trees.BuiltIn("Birch")!.Signature());
    }

    // ---------------------------------------------------------------- the hand-over

    [Fact]
    public void TheHandOver_IsCentredOnTheBillboardDistance_AndNeverReachesBackPastTheLastMeshLevel()
    {
        var oak = Trees.BuiltIn("Oak")!;                                                   // billboard at 320, fade 100, last mesh level from 270
        var tree = TreeGenerator.Generate(oak, 1);
        Assert.Equal((270f, 370f), (tree.BillboardFrom, tree.BillboardTo));

        oak.BillboardFade = 0;
        var hard = TreeGenerator.Generate(oak, 1);
        Assert.Equal((320f, 320f), (hard.BillboardFrom, hard.BillboardTo));
        Assert.False(hard.BarkMaterial.Properties.ContainsKey("FadeFrom"));                // nothing to fade

        oak.BillboardFade = 5000;
        var wide = TreeGenerator.Generate(oak, 1);
        Assert.Equal((270f, 370f), (wide.BillboardFrom, wide.BillboardTo));               // as wide as it can be: from the last level to as far past as before it

        oak.BillboardDistance = 0;
        var none = TreeGenerator.Generate(oak, 1);
        Assert.Equal((0f, 0f), (none.BillboardFrom, none.BillboardTo));
        Assert.False(none.LeafMaterial.Properties.ContainsKey("FadeTo"));
    }

    [Fact]
    public void TheMeshesAndTheCards_FadeAcrossTheSameBand_WithOppositeTests()
    {
        var tree = TreeGenerator.Generate(Trees.BuiltIn("Oak")!, 1);
        foreach (var material in new[] { tree.BarkMaterial, tree.LeafMaterial, tree.Billboard!.Material })
        {
            Assert.Equal(270f, material.Properties["FadeFrom"][0]);
            Assert.Equal(370f, material.Properties["FadeTo"][0]);
        }
        Assert.Contains("Dither() < smoothstep((FadeFrom + FadeTo) * 0.5, FadeTo", Shaders.Find("Leaves")!.Surface);          // the meshes drop pixels more and more with distance
        Assert.Contains("Dither() < smoothstep((FadeFrom + FadeTo) * 0.5, FadeTo", Shaders.Find("Bark")!.Surface);
        Assert.Contains("Dither() >= smoothstep(FadeFrom, (FadeFrom + FadeTo) * 0.5", Shaders.Find("Impostor")!.Surface);       // and the cards keep just the pixels they drop
        Assert.True(Shaders.Find("Bark")!.Surface.IndexOf("BumpNormal(", StringComparison.Ordinal) < Shaders.Find("Bark")!.Surface.IndexOf("Dither()", StringComparison.Ordinal));   // after the relief, which needs derivatives
        foreach (var name in new[] { "Leaves", "Bark", "Impostor" })
        {
            Assert.NotNull(Shaders.Find(name)!.Find("FadeFrom"));
            Assert.NotNull(Shaders.Find(name)!.Find("FadeTo"));
        }
        Assert.Contains("float Dither()", Shaders.FragmentSource(Shaders.Find("Leaves")!));

        // A recipe with another shader for its leaves is not given settings it doesn't have (it just swaps at the far end of the band).
        var custom = Trees.BuiltIn("Oak")!;
        custom.Leaf = new ShaderLayer { Shader = "Foliage", Properties = new() { ["Color"] = [0.3f, 0.5f, 0.2f, 1f] } };
        Assert.False(TreeGenerator.Generate(custom, 1).LeafMaterial.Properties.ContainsKey("FadeFrom"));
    }

    [Fact]
    public void InTheBand_BothTheMeshesAndTheCardsAreDrawn_OutsideItOnlyOne()
    {
        static Matrix4x4 View(float z) => Matrix4x4.CreateLookAt(new Vector3(0, 3, z), new Vector3(0, 3, 0), Vector3.UnitY) * Matrix4x4.CreatePerspectiveFieldOfView(1, 1.6f, 0.1f, 800);
        var scene = new Scene { Name = "Band" };
        Add(scene, "Sun", Vector3.Zero, new Light());
        var tree = new Tree { Seed = 2 };
        tree.Use("Oak");
        Add(scene, "Oak", Vector3.Zero, tree);
        var cards = tree.Grown.Billboard!.Mesh;
        var meshes = new[] { tree.Grown.Lods[0].Bark, tree.Grown.Lods[1].Bark, tree.Grown.Lods[2].Bark };
        (bool Meshes, bool Cards) Drawn(float distance)
        {
            var context = new RecordingContext();
            SceneRenderer.Render(context, scene, new SceneView(View(distance), Vector4.One));
            return (context.Instanced.Any(d => meshes.Any(m => ReferenceEquals(m, d.Mesh))), context.Instanced.Any(d => ReferenceEquals(d.Mesh, cards)));
        }
        Assert.Equal((true, false), Drawn(240));                                           // before the band: the (simpler) meshes
        Assert.Equal((true, true), Drawn(275));                                            // in it: both, each fading as the other comes in
        Assert.Equal((true, true), Drawn(365));
        Assert.Equal((false, true), Drawn(390));                                           // after it: the cards
    }

    [Fact]
    public void WithoutAFade_TheyHandOverAtOnce_AndTheFadeIsSaved()
    {
        static Matrix4x4 View(float z) => Matrix4x4.CreateLookAt(new Vector3(0, 3, z), new Vector3(0, 3, 0), Vector3.UnitY) * Matrix4x4.CreatePerspectiveFieldOfView(1, 1.6f, 0.1f, 800);
        var scene = new Scene { Name = "Hard" };
        Add(scene, "Sun", Vector3.Zero, new Light());
        var tree = new Tree { Seed = 2 };
        tree.Use("Oak");
        tree.Definition.BillboardFade = 0;
        Add(scene, "Oak", Vector3.Zero, tree);
        var cards = tree.Grown.Billboard!.Mesh;
        bool Cards(float distance)
        {
            var context = new RecordingContext();
            SceneRenderer.Render(context, scene, new SceneView(View(distance), Vector4.One));
            return context.Instanced.Any(d => ReferenceEquals(d.Mesh, cards));
        }
        Assert.False(Cards(315));
        Assert.True(Cards(325));
        Assert.Equal(0f, TreeDefinition.FromJson(tree.Definition.ToJson(), out _)!.BillboardFade);
        Assert.Equal(100f, new TreeDefinition().BillboardFade);
    }

    // ---------------------------------------------------------------- the other kinds of cover

    [Fact]
    public void Mushrooms_AreAGroupOfThree_WithStemCapAndGills_InThreeLevelsOfDetail()
    {
        var meshes = CoverMesh.Mushrooms(1);
        Assert.Equal(CoverMesh.Mushrooms(1)[0].TriangleCount, meshes[0].TriangleCount);
        Assert.True(meshes[0].TriangleCount > meshes[1].TriangleCount && meshes[1].TriangleCount > meshes[2].TriangleCount, string.Join(", ", meshes.Select(m => m.TriangleCount)));
        var parts = meshes[0].UVs!.Select(uv => GrassMesh.Blade(uv.Y)).Distinct().Order().ToList();
        Assert.Equal([0, 1, 2], parts);                                                    // stem, cap, gills
        Assert.InRange(meshes[0].Bounds.Max.Y, 0.08f, 0.14f);                             // about ten centimetres
        Assert.InRange(meshes[0].Bounds.Min.Y, -0.001f, 0.001f);
        Assert.True(meshes[0].Bounds.Size.X < 0.4f);
        Assert.All(meshes[0].Normals, n => Assert.InRange(n.Length(), 0.99f, 1.01f));
    }

    [Fact]
    public void Pebbles_AreRoughStones_AndABranchIsABentTubeWithTwigs()
    {
        var pebbles = CoverMesh.Pebbles(1);
        Assert.True(pebbles[0].TriangleCount > pebbles[1].TriangleCount && pebbles[1].TriangleCount > pebbles[2].TriangleCount);
        Assert.InRange(pebbles[0].Bounds.Max.Y, 0.02f, 0.1f);
        Assert.InRange(pebbles[0].Bounds.Size.X, 0.05f, 0.4f);
        Assert.NotEqual(pebbles[0].Positions, CoverMesh.Pebbles(1, 2)[0].Positions);       // another seed, other stones

        var branches = CoverMesh.Branches(1);
        Assert.True(branches[0].TriangleCount > branches[1].TriangleCount && branches[1].TriangleCount > branches[2].TriangleCount);
        var size = branches[0].Bounds.Size;
        Assert.InRange(MathF.Max(size.X, size.Z), 0.4f, 1.3f);                              // about a metre long
        Assert.InRange(size.Y, 0.01f, 0.25f);                                               // and lying on the ground
        Assert.InRange(CoverMesh.Branches(2)[0].Bounds.Size.X + CoverMesh.Branches(2)[0].Bounds.Size.Z, (size.X + size.Z) * 1.5f, (size.X + size.Z) * 2.5f);

        var clover = CoverMesh.Clover(0.5f);
        Assert.Equal([4, 2, 2], clover.Select(m => m.TriangleCount));
    }

    [Fact]
    public void TheCloverPicture_IsGreyLeavesOnTransparency_AndTheDetailShaderIsBuiltIn()
    {
        var clover = Textures.Load(LeafTextures.EnsureClover())!;
        var covered = Enumerable.Range(0, clover.Width * clover.Height).Count(i => clover.Pixels[i * 4 + 3] > 127) / (float)(clover.Width * clover.Height);
        Assert.InRange(covered, 0.12f, 0.8f);
        Assert.All(Enumerable.Range(0, clover.Width * clover.Height).Where(i => clover.Pixels[i * 4 + 3] > 127), i => Assert.Equal(clover.Pixels[i * 4], clover.Pixels[i * 4 + 1]));

        var shader = Shaders.Find("Detail")!;
        Assert.Null(shader.Error);
        foreach (var property in new[] { "Color", "Color2", "Stem", "Variation", "Roughness", "Moss", "MossColor", "Dark", "GroundBlend", "FarBlend", "Height", "FadeStart", "FadeEnd" }) Assert.NotNull(shader.Find(property));
        Assert.Contains("BumpNormal(", shader.Surface);
        Assert.DoesNotContain("discard", shader.Surface);                                   // solid things
    }

    [Fact]
    public void FoliageUsesCanopyNormalsAndKeepsTheArtistCutout()
    {
        foreach(var shader in new[]{"Grass","Cover","Flower","Leaves"})
            Assert.True(Shaders.Find(shader)!.FixedNormals);
        var bush=Trees.BuiltIn("Bush")!;
        bush.Leaf.Textures["Cutout"]="Assets/Scrub.tga";
        bush.BillboardDistance=0;
        Assert.Equal("Assets/Scrub.tga",Trees.Grow(bush,22).LeafMaterial.Textures["Cutout"]);
    }

    [Fact]
    public void EveryKindsPreset_UsesAShaderThatHasItsSettings_AndOnlyPicturedKindsGetAPicture()
    {
        var scene = new Scene { Name = "Kinds" };
        var cover = new GroundCover { Area = new Vector2(40, 40), Layers = [.. Enum.GetValues<CoverKind>().Select(CoverLayer.Preset)] };
        Add(scene, "Cover", Vector3.Zero, cover);
        Assert.Equal(10, cover.Layers.Count);
        foreach (var layer in cover.Layers)
        {
            var shader = Shaders.Find(layer.Material.Shader)!;
            Assert.Null(shader.Error);
            Assert.All(layer.Material.Properties.Keys, key => Assert.NotNull(shader.Find(key)));
            Assert.Equal(layer.Kind is CoverKind.Ferns or CoverKind.Litter or CoverKind.Clover or CoverKind.Tussocks, layer.IsCutOut);
            Assert.Equal(layer.Kind is CoverKind.Litter or CoverKind.Clover or CoverKind.Pebbles or CoverKind.Branches, layer.LiesFlat);
        }
        Assert.Equal(["Cover", "Cover", "Cover", "Detail", "Detail", "Detail", "Cover", "Detail", "Detail", "Detail"], cover.Layers.Select(l => l.Material.Shader));
        Assert.Equal(1f, cover.Layers[3].Material.Properties["Stem"][0]);                   // a mushroom's stem has its own colour
        var layers = cover.InstanceLayers();
        Assert.Equal(10, layers.Count);
        Assert.Equal(LeafTextures.CloverKey, layers[2].Settings.Textures["Cutout"]);
        Assert.All(layers.Skip(3).Take(3), l => Assert.False(l.Settings.Textures.ContainsKey("Cutout")));
        Assert.Equal(LeafTextures.EnsureGrass(), layers[6].Settings.Textures["Cutout"]);
        Assert.Equal([12,4,2],cover.MeshesOf(6).Select(m=>m.TriangleCount));
        cover.Layers[6].Material.Textures["Cutout"]="Assets/Fan.tga";
        Assert.Equal("Assets/Fan.tga",cover.InstanceLayers()[6].Settings.Textures["Cutout"]);
        Assert.All(layers, l => Assert.True(l.Settings.Properties["Height"][0] > 0));
    }

    [Fact]
    public void EveryKind_Grows_AndTheFlatOnesLieOnTheSlope()
    {
        var scene = new Scene { Name = "Hill" };
        var terrain = new Terrain { Size = new Vector3(64, 20, 64) };
        Add(scene, "Terrain", Vector3.Zero, terrain);
        for (var x = 0; x < terrain.Resolution; x++)
            for (var z = 0; z < terrain.Resolution; z++)
                terrain.Data.SetHeight(x, z, (ushort)(x / (float)(terrain.Resolution - 1) * 0.8f * 65535));
        var cover = new GroundCover { Area = new Vector2(48, 48), MaxSlope = 89, Layers = [.. Enum.GetValues<CoverKind>().Select(CoverLayer.Preset)] };
        foreach (var layer in cover.Layers) { layer.PatchStrength = 0; layer.UnderTrees = 0; layer.Density = Math.Max(layer.Density, 1); }
        Add(scene, "Cover", new Vector3(32, 0, 32), cover);
        for (var i = 0; i < cover.Layers.Count; i++)
        {
            var items = cover.MakeChunk(i, 1, 1).Items;
            if (cover.Layers[i].Kind == CoverKind.WaterLilies) { Assert.Empty(items); continue; }        // (no water here)
            Assert.NotEmpty(items);
            var tilt = items.Average(m => m.M22 / new Vector3(m.M21, m.M22, m.M23).Length());
            if (cover.Layers[i].LiesFlat) Assert.True(tilt < 0.99f, $"{cover.Layers[i].Kind} lies at {tilt:0.000}");
            else Assert.True(tilt > 0.999f, $"{cover.Layers[i].Kind} stands at {tilt:0.000}");
        }
    }

    [Fact]
    public void AllTheKinds_ReachTheRenderer()
    {
        var scene = new Scene { Name = "Draw" };
        Add(scene, "Sun", Vector3.Zero, new Light());
        var cover = new GroundCover { Area = new Vector2(48, 48), Layers = [.. Enum.GetValues<CoverKind>().Select(CoverLayer.Preset)] };
        foreach (var layer in cover.Layers) { layer.PatchStrength = 0; layer.UnderTrees = 0; layer.Density *= 4; }
        Add(scene, "Cover", new Vector3(24, 0, 24), cover);
        var eye = new Vector3(24, 1.7f, 24);
        cover.Warm(eye);
        var context = new RecordingContext();
        var view = Matrix4x4.CreateLookAt(eye, eye + new Vector3(5, -4, 5), Vector3.UnitY) * Matrix4x4.CreatePerspectiveFieldOfView(1.2f, 1.6f, 0.1f, 300);
        SceneRenderer.Render(context, scene, new SceneView(view, Vector4.One));
        for (var i = 0; i < cover.Layers.Count; i++)
        {
            if (cover.Layers[i].Kind == CoverKind.WaterLilies) continue;
            var sizes = cover.MeshesOf(i).Select(m => m.TriangleCount).ToHashSet();
            Assert.Contains(context.Instanced, d => d.Count > 0 && sizes.Contains(d.Mesh.TriangleCount) && cover.MeshesOf(i).Any(m => ReferenceEquals(m, d.Mesh)));
        }
        Assert.True(cover.DrawnLast > 0);
    }
}
