using System.Numerics;
using Geewiz.Editor.Builtins;

namespace Geewiz.Editor.Tests;

/// <summary>What makes the grass look like grass: its blades, the ground colour and slope each clump carries, the wind field, and what pushes it aside.</summary>
public class GrassLookTests
{
    static Entity Add(Scene scene, string name, Vector3 position, params Component[] components)
    {
        var entity = new Entity { Name = name };
        entity.Transform.Position = position;
        foreach (var c in components) entity.Add(c);
        scene.Attach(entity, null);
        return entity;
    }

    // ---------------------------------------------------------------- the blades

    [Fact]
    public void ABladeRunsFromAFootToAPoint_AndBendsOver()
    {
        var mesh = GrassMesh.Clumps(1 + 1, 1f, 0.06f, 0.05f, 2)[0];
        // Per blade (V's whole part): the foot is as wide as asked, and the tip is one vertex, further out than the foot.
        foreach (var blade in new[] { 0, 1 })
        {
            var ids = Enumerable.Range(0, mesh.Positions.Count).Where(i => GrassMesh.Blade(mesh.UVs![i].Y) == blade).ToList();
            var tip = ids.Where(i => GrassMesh.Along(mesh.UVs![i].Y) > 0.999f).ToList();
            Assert.Single(tip);
            var foot = ids.Where(i => GrassMesh.Along(mesh.UVs![i].Y) < 0.001f).ToList();
            Assert.Equal(2, foot.Count);
            Assert.InRange((mesh.Positions[foot[0]] - mesh.Positions[foot[1]]).Length(), 0.06f * 0.69f, 0.06f * 1.31f);   // blades differ: finer and broader than asked
            var lean = new Vector2(mesh.Positions[tip[0]].X - mesh.Positions[foot[0]].X, mesh.Positions[tip[0]].Z - mesh.Positions[foot[0]].Z).Length();
            Assert.True(lean > 0.1f, $"blade {blade} leans {lean:0.00}");            // it arcs over: the tip is not above the foot
        }
    }

    [Fact]
    public void TheNormalsFanAcrossABlade_SoEachOneIsRibbedWithLight()
    {
        var mesh = GrassMesh.Clumps(3, 0.6f, 0.05f, 0.1f)[0];
        var pairs = Enumerable.Range(0, mesh.Positions.Count).Where(i => mesh.UVs![i].X < 0.01f).ToList();
        Assert.NotEmpty(pairs);
        foreach (var left in pairs)
        {
            var right = Enumerable.Range(0, mesh.Positions.Count).First(i => mesh.UVs![i].X > 0.99f && Math.Abs(mesh.UVs![i].Y - mesh.UVs![left].Y) < 1e-5f);
            Assert.True(Vector3.Dot(mesh.Normals[left], mesh.Normals[right]) < 0.98f);
        }
    }

    // ---------------------------------------------------------------- the ground under a clump

    [Fact]
    public void AColourPacksIntoOneFloat_AndComesBackAsTheShaderTakesItApart()
    {
        foreach (var colour in new[] { new Vector3(0.36f, 0.55f, 0.22f), new Vector3(1, 1, 1), new Vector3(0.01f, 0.5f, 0.99f) })
        {
            var packed = Grass.PackColour(colour);
            Assert.True(packed > 0.5f);
            // The same arithmetic as the Grass shader's surface block.
            var r = MathF.Floor(packed / 65536f);
            var g = MathF.Floor((packed - r * 65536f) / 256f);
            var b = packed - r * 65536f - g * 256f;
            Assert.Equal(colour.X, r / 255f, 2);
            Assert.Equal(colour.Y, g / 255f, 2);
            Assert.Equal(colour.Z, b / 255f, 2);
        }
        Assert.Equal(0f, Grass.PackColour(Vector3.Zero));                              // no colour given
        Assert.True(Grass.PackColour(new Vector3(0, 0, 0.0001f)) > 0.5f);             // but a dark one is not "none"
    }

    [Fact]
    public void OnATerrain_EachClumpCarriesThePaintColourAndWhichWayTheGroundFaces()
    {
        var scene = new Scene { Name = "Hill" };
        var terrain = new Terrain { Size = new Vector3(64, 20, 64) };
        terrain.Layers[0].Color = new Vector4(1, 0, 0, 1);
        Add(scene, "Terrain", Vector3.Zero, terrain);
        // A ramp rising towards +X: the ground faces up and towards -X.
        for (var x = 0; x < terrain.Resolution; x++)
            for (var z = 0; z < terrain.Resolution; z++)
                terrain.Data.SetHeight(x, z, (ushort)(x / (float)(terrain.Resolution - 1) * 0.8f * 65535));   // 16 m over the 64 m: about 14 degrees
        var grass = new Grass { Area = new Vector2(48, 48), Density = 2, PatchStrength = 0, MaxSlope = 89 };
        Add(scene, "Grass", new Vector3(32, 0, 32), grass);
        var clumps = grass.MakeChunk(1, 1).Clumps;
        Assert.NotEmpty(clumps);
        Assert.All(clumps, m =>
        {
            var packed = m.M14;
            Assert.True(packed > 0.5f);
            Assert.Equal(255, MathF.Floor(packed / 65536f));                           // red: the first layer is all there is (paint weights 1, 0, ...)
            Assert.True(m.M24 < -0.05f, $"faces {m.M24:0.00} along x");                  // the ground faces away from the slope's high side
            Assert.InRange(MathF.Abs(m.M34), 0, 0.05f);
            Assert.Equal(1f, m.M44, 4);                                                // still a placement matrix: the corner is only data, and w stays 1
        });
    }

    [Fact]
    public void WithoutATerrain_ThereIsNoGroundColourToFollow()
    {
        var scene = new Scene { Name = "Flat" };
        var grass = new Grass { Area = new Vector2(32, 32), Density = 1, PatchStrength = 0 };
        Add(scene, "Grass", Vector3.Zero, grass);
        var clumps = grass.MakeChunk(0, 0).Clumps;
        Assert.NotEmpty(clumps);
        Assert.All(clumps, m => Assert.Equal(0f, m.M14));
    }

    // ---------------------------------------------------------------- the shader

    [Fact]
    public void TheGrassShader_UsesTheGroundTheWindFieldAndTheBenders()
    {
        var shader = Shaders.Find("Grass")!;
        Assert.Null(shader.Error);
        foreach (var property in new[] { "GroundBlend", "GroundLight", "Variation", "RootDarkness", "Translucency", "Sway" })
            Assert.NotNull(shader.Find(property));
        Assert.Contains("InstanceData", shader.Vertex);
        Assert.Contains("Trample(", shader.Vertex);
        Assert.Contains("through", shader.Surface);                                    // the sun shining through a blade
        var vertex = Shaders.VertexSourceFor(shader);
        Assert.Contains("float WindGust(vec2 xz)", vertex);
        Assert.Contains("vec3 Trample(", vertex);
        Assert.Contains("flat out vec4 vInstance;", vertex);
        Assert.Contains("flat in vec4 vInstance;", Shaders.FragmentSource(shader));
        // A plain mesh's shader drops the corner of the copy's matrix: its w stays 1 whatever a component put there.
        Assert.Contains("vec4(((copy ? aWorld : uWorld) * vec4(aPosition, 1.0)).xyz, 1.0)", Shaders.VertexSource);
    }

    [Fact]
    public void EveryMaterialProperty_TheGrassComponentSets_ExistsInTheShader()
    {
        var shader = Shaders.Find("Grass")!;
        var grass = new Grass();
        Assert.All(grass.Material.Properties.Keys, name => Assert.NotNull(shader.Find(name)));
    }

    // ---------------------------------------------------------------- what pushes grass aside

    [Fact]
    public void TheNearestBenders_GoToTheShaders_RelativeToTheRenderOrigin()
    {
        var scene = new Scene { Name = "Walkers" };
        Add(scene, "Sun", Vector3.Zero, new Light());
        for (var i = 0; i < 12; i++) Add(scene, "Walker " + i, new Vector3(i * 3, 0, 5), new GrassBender { Radius = 1 + i * 0.1f, Strength = 0.5f });
        Add(scene, "Off", new Vector3(1, 0, 5), new GrassBender { Enabled = false });
        var context = new RecordingContext();
        var view = Matrix4x4.CreateLookAt(new Vector3(0, 2, -6), new Vector3(0, 0, 5), Vector3.UnitY) * Matrix4x4.CreatePerspectiveFieldOfView(1, 1.6f, 0.1f, 300);
        Add(scene, "Cube", new Vector3(0, 0, 5), new MeshRenderer { Shape = PrimitiveShape.Cube });
        SceneRenderer.Render(context, scene, new SceneView(view, Vector4.One));
        var benders = context.LastView.Benders;
        Assert.NotNull(benders);
        Assert.Equal(GrassBender.Most, benders!.Length);                                // the nearest eight of twelve (and the disabled one is not among them)
        Assert.All(benders, b => Assert.Equal(0.5f, b.Strength));
        Assert.Equal(1f, benders.Min(b => b.Radius), 3);                                // the nearest is walker 0, 1 m
        Assert.Equal(new Vector3(0, 0, 5) - context.LastView.Origin, benders.OrderBy(b => b.Radius).First().Position);
        Assert.DoesNotContain(benders, b => b.Radius > 1.75f);                          // walkers 8 to 11 are too far to count
    }

    [Fact]
    public void WithoutBenders_TheViewCarriesNone()
    {
        var scene = new Scene { Name = "Empty" };
        Add(scene, "Cube", new Vector3(0, 0, 5), new MeshRenderer { Shape = PrimitiveShape.Cube });
        var context = new RecordingContext();
        SceneRenderer.Render(context, scene, new SceneView(Matrix4x4.CreateLookAt(new Vector3(0, 2, -6), new Vector3(0, 0, 5), Vector3.UnitY) * Matrix4x4.CreatePerspectiveFieldOfView(1, 1.6f, 0.1f, 300), Vector4.One));
        Assert.Null(context.LastView.Benders);
    }

    [Fact]
    public void ABender_IsASavedComponent()
    {
        var scene = new Scene { Name = "Save" };
        Add(scene, "Walker", Vector3.Zero, new GrassBender { Radius = 2.5f, Strength = 0.8f, Offset = new Vector3(0, 0.1f, 0) });
        var loaded = SceneFile.Deserialize(SceneFile.Serialize(scene)).All().Select(e => e.Get<GrassBender>()).OfType<GrassBender>().Single();
        Assert.Equal((2.5f, 0.8f, 0.1f), (loaded.Radius, loaded.Strength, loaded.Offset.Y));
    }

    // ---------------------------------------------------------------- flowers

    [Fact]
    public void AFlower_IsAStemWithAHeadOfPetalsAndAMiddle_InThreeLevelsOfDetail()
    {
        var meshes = GrassMesh.Flowers(0.5f, 0.06f);
        Assert.Equal(GrassMesh.LodCount, meshes.Length);
        Assert.Equal([24, 11, 6], meshes.Select(m => m.TriangleCount));
        Assert.Equal([GrassMesh.FlowerTriangles(3, 6, true, 6), GrassMesh.FlowerTriangles(1, 5, false, 4), GrassMesh.FlowerTriangles(1, 4, false, 0)], meshes.Select(m => m.TriangleCount));

        var mesh = meshes[0];
        int Part(int i) => GrassMesh.Blade(mesh.UVs![i].Y);                                // (the whole part of V: stem, petals, middle)
        var stem = Enumerable.Range(0, mesh.Positions.Count).Where(i => Part(i) == GrassMesh.Stem).ToList();
        var petals = Enumerable.Range(0, mesh.Positions.Count).Where(i => Part(i) == GrassMesh.Petals).ToList();
        var middle = Enumerable.Range(0, mesh.Positions.Count).Where(i => Part(i) == GrassMesh.Middle).ToList();
        Assert.Equal(8, stem.Count);                                                         // four rows of two
        Assert.Equal(6 * 4, petals.Count);                                                   // six kites of four points
        Assert.Equal(1 + 6, middle.Count);                                                   // a point and a ring
        Assert.InRange(stem.Min(i => mesh.Positions[i].Y), -0.001f, 0.001f);                 // it stands on the ground
        var top = stem.Where(i => GrassMesh.Along(mesh.UVs![i].Y) > 0.999f).Select(i => mesh.Positions[i]).Aggregate(Vector3.Zero, (a, b) => a + b) / 2;
        Assert.InRange(top.Y, 0.5f * 0.9f, 0.5f);                                            // the stem is as tall as asked
        // The head is round the top of the stem, no wider than its size.
        Assert.All(petals.Concat(middle), i => Assert.InRange((mesh.Positions[i] - top).Length(), 0, 0.06f * 1.3f));
        Assert.Contains(petals, i => (mesh.Positions[i] - top).Length() > 0.06f * 0.9f);     // and the petals do reach the size
    }

    [Fact]
    public void TheFlowerShader_IsBuiltIn_AndKnowsItsParts()
    {
        var shader = Shaders.Find("Flower")!;
        Assert.Null(shader.Error);
        Assert.Equal(ShaderCull.Off, shader.Cull);
        foreach (var property in new[] { "StemColor", "MiddleColor", "Sway", "Translucency", "Height", "FadeStart", "FadeEnd" }) Assert.NotNull(shader.Find(property));
        Assert.Contains("Trample(", shader.Vertex);
        Assert.Contains("UnpackColour(InstanceData.x)", shader.Surface);                      // the petals' colour comes with each flower
        Assert.Contains("vec3 UnpackColour(float colour)", Shaders.FragmentSource(shader));
        Assert.Contains("FarBlend", Shaders.Find("Grass")!.Properties.Select(p => p.Name));
    }

    [Fact]
    public void WithoutFlowers_ThereIsOneLayer_WithThem_ASecondWithTheirOwnMeshesAndDistance()
    {
        var scene = new Scene { Name = "Flowery" };
        var grass = new Grass { Area = new Vector2(32, 32), FlowerDensity = 0 };
        Add(scene, "Grass", Vector3.Zero, grass);
        Assert.Single(grass.InstanceLayers());

        grass.FlowerDensity = 1;
        grass.FlowerHeight = 0.4f;
        grass.FlowerDistance = 30;
        var layers = grass.InstanceLayers();
        Assert.Equal(2, layers.Count);
        Assert.Equal("Flower", layers[1].Settings.Shader);
        Assert.Equal(0.4f, layers[1].Settings.Properties["Height"][0]);
        Assert.Equal(30f, layers[1].Settings.Properties["FadeEnd"][0]);
        Assert.Equal(30f * 0.72f, layers[1].Settings.Properties["FadeStart"][0], 3);
        Assert.Equal(30f, layers[1].DrawDistance);
        Assert.Equal(grass.FlowerMeshes.Select(m => m.TriangleCount), [24, 11, 6]);

        grass.FlowerColors = [];
        Assert.Single(grass.InstanceLayers());                                              // nothing to colour them with: none grow
    }

    [Fact]
    public void AChunkOfFlowers_GrowsAboutTheDensity_WithEachOneAColourFromThePalette()
    {
        var palette = new List<Vector4> { new(1, 0, 0, 1), new(0, 1, 0, 1), new(0, 0, 1, 1) };
        var scene = new Scene { Name = "Flowers" };
        var grass = new Grass { Area = new Vector2(64, 64), Density = 1, FlowerDensity = 2, FlowerPatchStrength = 0, FlowerColors = palette };
        Add(scene, "Grass", Vector3.Zero, grass);
        var (flowers, _, _) = grass.MakeChunk(0, 0, true);
        Assert.InRange(flowers.Length, 2 * 256 * 0.85f, 2 * 256 * 1.2f);
        var colours = flowers.Select(m => (int)MathF.Floor(m.M14 / 65536f) * 4 + 0).ToList();   // the red channel of each: 255 for red, 1 for the others
        Assert.All(flowers, m =>
        {
            var packed = m.M14;
            var (r, g, b) = (MathF.Floor(packed / 65536f), MathF.Floor((packed - MathF.Floor(packed / 65536f) * 65536f) / 256f), packed % 256f);
            Assert.Equal(1, new[] { r > 128, g > 128, b > 128 }.Count(on => on));         // exactly one of the palette's three
        });
        Assert.Equal(3, flowers.Select(m => m.M14).Distinct().Count());                    // and all three turn up (a patch is mostly one, not only one)
        // They are not the grass: another seed of random numbers, so they don't land where the grass does.
        Assert.NotEqual(grass.MakeChunk(0, 0).Clumps.Select(m => (m.M41, m.M43)).Take(20), flowers.Select(m => (m.M41, m.M43)).Take(20));
    }

    [Fact]
    public void FlowersGrowInPatches_AndPatchesLeaveBareGroundBetween()
    {
        var scene = new Scene { Name = "Patches" };
        var even = new Grass { Area = new Vector2(200, 200), FlowerDensity = 2, FlowerPatchStrength = 0 };
        var patchy = new Grass { Area = new Vector2(200, 200), FlowerDensity = 2, FlowerPatchStrength = 1, FlowerPatchScale = 12 };
        Add(scene, "Even", Vector3.Zero, even);
        Add(scene, "Patchy", Vector3.Zero, patchy);
        var evenCount = Enumerable.Range(0, 4).Sum(i => even.MakeChunk(i, 0, true).Clumps.Length);
        var patchyChunks = Enumerable.Range(0, 4).Select(i => patchy.MakeChunk(i, 0, true).Clumps.Length).ToList();
        Assert.True(patchyChunks.Sum() < evenCount * 0.7f, $"{patchyChunks.Sum()} vs {evenCount}");
        Assert.True(patchyChunks.Sum() > 0);
        Assert.True(patchyChunks.Max() > patchyChunks.Min() * 2 + 10, $"chunks: {string.Join(", ", patchyChunks)}");      // some chunks are in a patch, some not
    }

    [Fact]
    public void Flowers_FollowTheSameRulesAsTheGrass_AndAreSavedWithIt()
    {
        var scene = new Scene { Name = "Rules" };
        var grass = new Grass { Area = new Vector2(32, 32), FlowerDensity = 2, FlowerPatchStrength = 0, MinHeight = 5 };    // the ground is at 0: too low for either
        Add(scene, "Grass", Vector3.Zero, grass);
        Assert.Empty(grass.MakeChunk(0, 0, true).Clumps);
        Assert.Empty(grass.MakeChunk(0, 0).Clumps);

        var saved = new Grass { FlowerDensity = 0.7f, FlowerHeight = 0.3f, FlowerSize = 0.09f, FlowerDistance = 60, FlowerPatchScale = 5, FlowerPatchStrength = 0.4f, FlowerColors = [new(1, 0.5f, 0, 1), new(0, 0.5f, 1, 1)] };
        var one = new Scene { Name = "Save" };
        Add(one, "Grass", Vector3.Zero, saved);
        var loaded = SceneFile.Deserialize(SceneFile.Serialize(one)).All().Select(e => e.Get<Grass>()).OfType<Grass>().Single();
        Assert.Equal((0.7f, 0.3f, 0.09f, 60f, 5f, 0.4f), (loaded.FlowerDensity, loaded.FlowerHeight, loaded.FlowerSize, loaded.FlowerDistance, loaded.FlowerPatchScale, loaded.FlowerPatchStrength));
        Assert.Equal(saved.FlowerColors, loaded.FlowerColors);
    }

    [Fact]
    public void TheFlowersReachTheRenderer_AsTheirOwnInstancedDraws()
    {
        var scene = new Scene { Name = "Draw" };
        Add(scene, "Sun", Vector3.Zero, new Light());
        var grass = new Grass { Area = new Vector2(48, 48), Density = 2, PatchStrength = 0, FlowerDensity = 2, FlowerPatchStrength = 0 };
        Add(scene, "Grass", new Vector3(24, 0, 24), grass);
        var eye = new Vector3(24, 1.7f, 24);
        grass.Warm(eye);
        var context = new RecordingContext();
        var view = Matrix4x4.CreateLookAt(eye, eye + new Vector3(8, -4, 8), Vector3.UnitY) * Matrix4x4.CreatePerspectiveFieldOfView(1.2f, 1.6f, 0.1f, 300);
        SceneRenderer.Render(context, scene, new SceneView(view, Vector4.One));
        var flowerSizes = new HashSet<int> { 24, 11, 6 };
        Assert.Contains(context.Instanced, d => flowerSizes.Contains(d.Mesh.TriangleCount) && d.Count > 0);
        Assert.True(grass.FlowersLoaded > 0);
        Assert.True(grass.FlowersDrawn > 0);
    }
}
