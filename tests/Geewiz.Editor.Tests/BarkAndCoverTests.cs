using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;

namespace Geewiz.Editor.Tests;

/// <summary>Bark that looks like bark, and the ground cover (ferns, fallen leaves) that grows under the trees.</summary>
public class BarkAndCoverTests
{
    static Entity Add(Scene scene, string name, Vector3 position, params Component[] components)
    {
        var entity = new Entity { Name = name };
        entity.Transform.Position = position;
        foreach (var c in components) entity.Add(c);
        scene.Attach(entity, null);
        return entity;
    }

    // ---------------------------------------------------------------- bark

    [Fact]
    public void TheBarkShader_HasFurrowsReliefMossMarksAndRings()
    {
        var shader = Shaders.Find("Bark")!;
        Assert.Null(shader.Error);
        Assert.Equal(ShaderCull.Off, shader.Cull);
        foreach (var property in new[] { "Color", "Furrow", "Ridges", "Bump", "Variation", "Moss", "MossColor", "Marks", "Rings", "Shade", "Sway", "Height", "Pivot" })
            Assert.NotNull(shader.Find(property));
        Assert.Contains("Wind(", shader.Vertex);
        Assert.Contains("BumpNormal(", shader.Surface);
        Assert.Contains("Noise2P(", shader.Surface);
        var glsl = Shaders.FragmentSource(shader);
        Assert.Contains("float Noise2P(vec2 p, float period)", glsl);
        Assert.Contains("void BumpNormal(float h, float strength)", glsl);
        Assert.Contains("mod(cell.x, period)", glsl);                                   // repeats every whole number of units: no seam round a trunk
    }

    [Fact]
    public void EveryPresetsBark_UsesTheBarkShader_WithSettingsThatKindOfTreeNeeds()
    {
        foreach (var name in Trees.BuiltInNames)
        {
            var bark = Trees.BuiltIn(name)!.Bark;
            Assert.Equal("Bark", bark.Shader);
            Assert.All(bark.Properties.Keys, key => Assert.NotNull(Shaders.Find("Bark")!.Find(key)));
        }
        Assert.True(Trees.BuiltIn("Birch")!.Bark.Properties["Marks"][0] > 0.5f);        // a birch's dark marks
        Assert.Equal(0f, Trees.BuiltIn("Birch")!.Bark.Properties["Moss"][0]);
        Assert.True(Trees.BuiltIn("Birch")!.Bark.Properties["Furrow"][0] < 0.3f);       // and smooth
        Assert.True(Trees.BuiltIn("Palm")!.Bark.Properties["Rings"][0] > 0.5f);
        Assert.True(Trees.BuiltIn("Pine")!.Bark.Properties["Furrow"][0] > Trees.BuiltIn("Birch")!.Bark.Properties["Furrow"][0]);
        Assert.Equal("Bark", new TreeDefinition().Bark.Shader);
        var grown = TreeGenerator.Generate(Trees.BuiltIn("Oak")!, 2);
        Assert.Equal("Bark", grown.BarkMaterial.Shader);
        Assert.Equal(9f, grown.BarkMaterial.Properties["Height"][0]);
    }

    // ---------------------------------------------------------------- the pictures and meshes

    [Fact]
    public void TheFernPicture_IsGrey_AndTheLitterPictureIsColoured_BothCutOutOfTransparency()
    {
        var fern = Textures.Load(LeafTextures.EnsureFern())!;
        var litter = Textures.Load(LeafTextures.EnsureLitter())!;
        foreach (var texture in new[] { fern, litter })
        {
            Assert.True(texture.HasAlpha);
            var covered = Enumerable.Range(0, texture.Width * texture.Height).Count(i => texture.Pixels[i * 4 + 3] > 127) / (float)(texture.Width * texture.Height);
            Assert.InRange(covered, 0.1f, 0.75f);
        }
        bool Grey(Texture t, int i) => t.Pixels[i * 4] == t.Pixels[i * 4 + 1] && t.Pixels[i * 4 + 1] == t.Pixels[i * 4 + 2];
        Assert.All(Enumerable.Range(0, fern.Width * fern.Height).Where(i => fern.Pixels[i * 4 + 3] > 127), i => Assert.True(Grey(fern, i)));
        Assert.Contains(Enumerable.Range(0, litter.Width * litter.Height).Where(i => litter.Pixels[i * 4 + 3] > 127), i => litter.Pixels[i * 4] > litter.Pixels[i * 4 + 2] + 30);   // warm colours
        Assert.Equal(255, fern.Pixels[((10 * fern.Width) + fern.Width / 2) * 4 + 3]);   // the frond's rib leaves the top edge
    }

    [Fact]
    public void FernsAndLitter_HaveThreeLevelsOfDetail_WithTheCardsNumberInV()
    {
        var ferns = CoverMesh.Ferns(0.9f);
        Assert.Equal([28, 10, 6], ferns.Select(m => m.TriangleCount));
        Assert.Equal([CoverMesh.FernTriangles(7, 2), CoverMesh.FernTriangles(5, 1), CoverMesh.FernTriangles(3, 1)], ferns.Select(m => m.TriangleCount));
        Assert.Equal(7, ferns[0].UVs!.Select(uv => GrassMesh.Blade(uv.Y)).Distinct().Count());
        Assert.All(ferns[0].UVs!, uv => { Assert.InRange(uv.X, 0, 1); Assert.InRange(GrassMesh.Along(uv.Y), 0, 1); });
        Assert.InRange(ferns[0].Bounds.Max.Y, 0.1f, 0.9f);                                 // a fern is knee high at most
        Assert.InRange(ferns[0].Bounds.Min.Y, -0.01f, 0.05f);                              // and stands on the ground

        var litter = CoverMesh.Litter(1.2f);
        Assert.Equal([4, 2, 2], litter.Select(m => m.TriangleCount));
        Assert.All(litter, m => Assert.InRange(m.Bounds.Max.Y, 0, 0.05f));                // lying flat
        Assert.All(litter[0].Normals, n => Assert.Equal(1f, n.Y, 3));
    }

    [Fact]
    public void TheCoverShader_IsBuiltIn_AndCutsOutItsPicture()
    {
        var shader = Shaders.Find("Cover")!;
        Assert.Null(shader.Error);
        Assert.Equal(ShaderCull.Off, shader.Cull);
        foreach (var property in new[] { "Color", "Cutout", "Variation", "Dark", "Softness", "Translucency", "GroundLight", "FarBlend", "Sway", "Height", "FadeStart", "FadeEnd" })
            Assert.NotNull(shader.Find(property));
        Assert.Contains("discard", shader.Surface);
        Assert.Contains("Trample(", shader.Vertex);
        Assert.Contains("UnpackColour(InstanceData.x)", shader.Surface);
    }

    // ---------------------------------------------------------------- the component

    [Fact]
    public void GroundCover_StartsWithFernsAndFallenLeaves_AndDrawsEachAsItsOwnLayer()
    {
        var scene = new Scene { Name = "Cover" };
        var cover = new GroundCover { Area = new Vector2(40, 40) };
        Add(scene, "Cover", Vector3.Zero, cover);
        Assert.Equal([CoverKind.Ferns, CoverKind.Litter], cover.Layers.Select(l => l.Kind));
        var layers = cover.InstanceLayers();
        Assert.Equal(2, layers.Count);
        Assert.All(layers, l => Assert.Equal("Cover", l.Settings.Shader));
        Assert.Equal(LeafTextures.FernKey, layers[0].Settings.Textures["Cutout"]);
        Assert.Equal(LeafTextures.LitterKey, layers[1].Settings.Textures["Cutout"]);
        Assert.Equal(cover.Layers[0].Distance, layers[0].DrawDistance);
        Assert.Equal(cover.Layers[1].Distance * 0.72f, layers[1].Settings.Properties["FadeStart"][0], 3);
        Assert.Equal([28, 10, 6], cover.MeshesOf(0).Select(m => m.TriangleCount));
        cover.Layers[1].Density = 0;
        Assert.Single(cover.InstanceLayers());                                              // nothing of it to draw
    }

    [Fact]
    public void Cover_GrowsAboutItsDensity_AndKeepsToTheGroundUnderTrees()
    {
        var scene = new Scene { Name = "Wood" };
        var tree = new Tree(); tree.Use("Oak");
        Add(scene, "Oak", new Vector3(24, 0, 24), tree);                                    // the middle of chunk (1, 1)
        var cover = new GroundCover { Area = new Vector2(64, 64) };
        cover.Layers = [CoverLayer.Preset(CoverKind.Litter)];
        cover.Layers[0].PatchStrength = 0;
        Add(scene, "Cover", new Vector3(32, 0, 32), cover);
        var radius = GroundCover.CrownRadius(9);

        cover.Layers[0].UnderTrees = 0;
        var even = cover.MakeChunk(0, 1, 1).Items;
        Assert.InRange(even.Length, 1.8f * 256 * 0.85f, 1.8f * 256 * 1.2f);                  // the density, everywhere alike
        cover.Layers[0].UnderTrees = 1;
        var under = cover.MakeChunk(0, 1, 1).Items;
        Assert.True(under.Length < even.Length * 0.5f, $"{under.Length} vs {even.Length}");  // only what is under the one tree
        Assert.True(under.Length > 20);
        double Distance(Matrix4x4 m) => Math.Sqrt((m.M41 - 24) * (m.M41 - 24) + (m.M43 - 24) * (m.M43 - 24));
        Assert.InRange(under.Average(Distance), 0, radius * 1.3);
        Assert.All(under, m => Assert.True(Distance(m) < radius * 1.65f + 0.5f, $"{Distance(m):0.0} from the trunk"));
        Assert.True(even.Average(Distance) > radius * 1.4, $"{even.Average(Distance):0.0} m on average");
    }

    [Fact]
    public void PaintedTrees_AreFoundToo_AndMovingATreeGrowsTheCoverAgain()
    {
        var scene = new Scene { Name = "Forest" };
        var painted = new PaintedInstances { Palette = [new ScatterBrush { Name = "Oaks", Tree = "Oak" }, new ScatterBrush { Name = "Rocks" }] };
        painted.Items.Add(new ScatterInstance(0, new Vector3(20, 0, 20), Quaternion.Identity, 1));
        painted.Items.Add(new ScatterInstance(1, new Vector3(22, 0, 22), Quaternion.Identity, 1));   // a rock is not a tree
        Add(scene, "Forest", Vector3.Zero, painted);
        var cover = new GroundCover { Area = new Vector2(64, 64) };
        Add(scene, "Cover", new Vector3(32, 0, 32), cover);
        var near = cover.TreesNear(1, 1);
        Assert.Single(near);
        Assert.Equal(new Vector3(20, 0, 20), near[0].Position);
        Assert.Equal(GroundCover.CrownRadius(9), near[0].Radius, 3);
        Assert.Equal(1f, GroundCover.UnderCrowns(near, 20, 20), 3);
        Assert.Equal(0f, GroundCover.UnderCrowns(near, 40, 40), 3);

        var tree = new Tree(); tree.Use("Pine");
        var pine = Add(scene, "Pine", new Vector3(5, 0, 5), tree);
        cover.Warm(new Vector3(24, 0, 24), 2);
        Assert.True(cover.Loaded > 0);
        Thread.Sleep(130);
        cover.InstanceLayers();                                                              // nothing changed: nothing is grown again
        Assert.True(cover.Loaded > 0);
        pine.Transform.Position = new Vector3(8, 0, 8);
        Thread.Sleep(130);
        cover.InstanceLayers();
        Assert.Equal(0, cover.Loaded);                                                       // a tree moved: it grows again as the camera needs it
    }

    [Fact]
    public void Cover_FollowsTheTerrain_CarriesItsColourAndSlope_AndFallenLeavesLieOnIt()
    {
        var scene = new Scene { Name = "Hill" };
        var terrain = new Terrain { Size = new Vector3(64, 20, 64) };
        terrain.Layers[0].Color = new Vector4(0.2f, 0.6f, 0.1f, 1);
        Add(scene, "Terrain", Vector3.Zero, terrain);
        for (var x = 0; x < terrain.Resolution; x++)
            for (var z = 0; z < terrain.Resolution; z++)
                terrain.Data.SetHeight(x, z, (ushort)(x / (float)(terrain.Resolution - 1) * 0.8f * 65535));   // 16 m over 64 m: about 14 degrees
        var cover = new GroundCover { Area = new Vector2(48, 48), MaxSlope = 89 };
        cover.Layers = [CoverLayer.Preset(CoverKind.Litter), CoverLayer.Preset(CoverKind.Ferns)];
        cover.Layers.ForEach(l => { l.PatchStrength = 0; l.UnderTrees = 0; });
        Add(scene, "Cover", new Vector3(32, 0, 32), cover);
        var litter = cover.MakeChunk(0, 1, 1).Items;
        var ferns = cover.MakeChunk(1, 1, 1).Items;
        Assert.NotEmpty(litter);
        Assert.NotEmpty(ferns);
        Assert.All(litter.Concat(ferns), m =>
        {
            Assert.True(m.M14 > 0.5f);                                                       // the ground's colour, packed
            Assert.True(m.M24 < -0.05f, $"the ground faces {m.M24:0.00} along x");
            Assert.Equal(1f, m.M44, 4);
        });
        // A patch of leaves lies on the slope; a fern stands up.
        Assert.All(litter, m => Assert.True(m.M22 < 0.999f * new Vector3(m.M21, m.M22, m.M23).Length()));          // tilted off straight up
        Assert.True(litter.Average(m => m.M22 / new Vector3(m.M21, m.M22, m.M23).Length()) < 0.99f);
        Assert.All(ferns, m => Assert.Equal(new Vector3(m.M21, m.M22, m.M23).Length(), m.M22, 3));
    }

    [Fact]
    public void Cover_FollowsTheSameRulesAsTheGrass_AndIsSaved()
    {
        var scene = new Scene { Name = "Rules" };
        var cover = new GroundCover { Area = new Vector2(32, 32), MinHeight = 5 };
        Add(scene, "Cover", Vector3.Zero, cover);
        Assert.Empty(cover.MakeChunk(0, 0, 0).Items);                                        // the ground is at 0: too low

        var saved = new GroundCover { Area = new Vector2(50, 70), Seed = 9, Layer = 2, MaxSlope = 30 };
        saved.Layers = [CoverLayer.Preset(CoverKind.Litter)];
        saved.Layers[0].Density = 2.5f;
        saved.Layers[0].UnderTrees = 0.3f;
        saved.Layers[0].Material.Properties["Variation"] = [0.7f];
        var one = new Scene { Name = "Save" };
        Add(one, "Cover", Vector3.Zero, saved);
        var json = SceneFile.Serialize(one);
        Assert.True(json.Length < 6000, $"{json.Length} characters");                      // settings, not the cover
        var loaded = SceneFile.Deserialize(json).All().Select(e => e.Get<GroundCover>()).OfType<GroundCover>().Single();
        Assert.Equal((new Vector2(50, 70), 9, 2, 30f), (loaded.Area, loaded.Seed, loaded.Layer, loaded.MaxSlope));
        var layer = Assert.Single(loaded.Layers);
        Assert.Equal((CoverKind.Litter, 2.5f, 0.3f, 0.7f), (layer.Kind, layer.Density, layer.UnderTrees, layer.Material.Properties["Variation"][0]));
        Assert.Equal(0, loaded.Loaded);
    }

    [Fact]
    public void TheCoverReachesTheRenderer_AsInstancedDraws()
    {
        var scene = new Scene { Name = "Draw" };
        Add(scene, "Sun", Vector3.Zero, new Light());
        var cover = new GroundCover { Area = new Vector2(48, 48) };
        cover.Layers.ForEach(l => { l.PatchStrength = 0; l.UnderTrees = 0; });
        Add(scene, "Cover", new Vector3(24, 0, 24), cover);
        var eye = new Vector3(24, 1.7f, 24);
        cover.Warm(eye);
        var context = new RecordingContext();
        var view = Matrix4x4.CreateLookAt(eye, eye + new Vector3(6, -4, 6), Vector3.UnitY) * Matrix4x4.CreatePerspectiveFieldOfView(1.2f, 1.6f, 0.1f, 300);
        SceneRenderer.Render(context, scene, new SceneView(view, Vector4.One));
        Assert.Contains(context.Instanced, d => d.Mesh.TriangleCount is 28 or 10 or 6 && d.Count > 0);      // ferns
        Assert.Contains(context.Instanced, d => d.Mesh.TriangleCount is 4 or 2 && d.Count > 0);              // leaves
        Assert.True(cover.DrawnLast > 0);
        Assert.True(cover.TrianglesLast > 0);
    }

    [Fact]
    public void TheGroundCoverCreator_FitsTheSceneTerrain_AndTheInspectorOffersItsLayers()
    {
        var editor = new EditorContext();
        new Host.Extensions.ExtensionHost(editor).LoadBuiltin(typeof(SceneViewPanel).Assembly, "Standard");
        editor.Scenes.CreateEntity("Land", setup: e =>
        {
            e.Add(new Terrain { Resolution = 129, Size = new Vector3(300, 20, 200) });
            e.Transform.Position = new Vector3(10, 0, 5);
        });
        var entity = SceneCommands.CreateGroundCover(editor);
        var cover = entity.Get<GroundCover>()!;
        Assert.Equal(new Vector2(300, 200), cover.Area);
        Assert.Equal(new Vector3(10, 0, 5), entity.Transform.WorldPosition());

        editor.Selection.Select([entity]);
        var gui = new FakeGui { SectionsOpen = true };
        (editor.Panels.OpenPanels.FirstOrDefault(p => p.Descriptor.Id == "geewiz.inspector") ?? editor.Panels.Open("geewiz.inspector")).OnGui(gui);
        var ids = gui.ItemIds.Select(i => i.Split('/').Last()).ToList();
        var missing = new[] { "Area", "Ferns##addcoverFerns", "Fallen Leaves##addcoverLitter", "Paint Layer", "Max Slope", "Grow Again##cover" }.Where(id => !ids.Contains(id)).ToList();
        Assert.True(missing.Count == 0, "missing " + string.Join(", ", missing));
    }
}
