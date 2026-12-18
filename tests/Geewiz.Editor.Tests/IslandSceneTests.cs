using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>The sample project's Island scene (made by <c>IslandSceneBuilder</c>): the file loads, and has the sea, the land, the forest, the rocks, the cover, the light and the cameras it is meant to.</summary>
public class IslandSceneTests
{
    static string Project()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Geewiz.sln"))) dir = dir.Parent;
        return Path.Combine(dir!.FullName, "samples", "SampleProject");
    }

    static Scene Load()
    {
        Textures.ProjectRoot = Project();
        Models.ProjectRoot = Project();
        Models.Clear();
        return SceneFile.Deserialize(File.ReadAllText(Path.Combine(Project(), "Assets", "Scenes", "Island.scene")));
    }

    [Fact]
    public void TheIslandScene_HasTheLandTheSeaTheLightAndTheCameras()
    {
        var scene = Load();
        var names = scene.Roots.Select(r => r.Name).ToList();
        foreach (var expected in new[] { "Island", "Ocean", "Sea Floor", "Rocks", "Forest", "Grass", "Forest Floor", "Shore Stones", "Dock", "Rowing Boat", "Campfire", "Sun", "Global Volume", "Main Camera" })
            Assert.Contains(expected, names);

        var terrain = scene.Roots.First(r => r.Name == "Island").Get<Terrain>()!;
        Assert.Equal(513, terrain.Resolution);
        Assert.Equal(new Vector3(800, 130, 800), terrain.Size);
        Assert.Contains(terrain.Layers, l => l.Name == "Sand");
        var sea = scene.Roots.First(r => r.Name == "Ocean");
        Assert.True(sea.Get<Water>()!.Infinite);
        var seaLevel = sea.Transform.Position.Y;
        Assert.InRange(seaLevel, 20, 26);
        Assert.True(terrain.HeightAt(Vector3.Zero) > seaLevel, "there is land in the middle");
        Assert.True(terrain.HeightAt(new Vector3(390, 0, 390)) < seaLevel, "and sea at the edges");

        var sun = scene.Roots.First(r => r.Name == "Sun").Get<Light>()!;
        Assert.Equal(LightType.Directional, sun.Kind);
        Assert.NotEqual(ShadowMode.None, sun.Shadows);
        Assert.InRange(sun.Entity!.Transform.Rotation.X, -20, -3);                            // low: a golden-hour sun
        Assert.Equal(SkyMode.Physical, scene.Environment.Sky);
        Assert.True(scene.Environment.Clouds);

        var volume = scene.Roots.First(r => r.Name == "Global Volume").Get<Volume>()!;
        Assert.True(volume.VolumetricFog.Active);                                             // the light beams
        Assert.True(volume.Bloom.Active);
        Assert.Equal(Tonemapping.ACES, volume.Tonemapping.Mode);

        // One camera is the main one; the others are there to switch to.
        Assert.True(scene.Roots.First(r => r.Name == "Main Camera").Active);
        foreach (var other in new[] { "Camera Overview", "Camera Forest", "Camera Forest Floor" }) Assert.False(scene.Roots.First(r => r.Name == other).Active);
    }

    [Fact]
    public void TheForestRocksAndScatterFiles_AreThereAndLoad()
    {
        var scene = Load();
        var trees = scene.Roots.First(r => r.Name == "Forest").Get<PaintedInstances>()!;
        Assert.Equal(["Palms", "Oaks", "Birches", "Pines", "Bushes"], trees.Palette.Select(b => b.Name));
        Assert.All(trees.Palette, b => Assert.False(string.IsNullOrEmpty(b.Tree)));
        Assert.True(trees.Items.Count > 1500, $"{trees.Items.Count} trees");
        Assert.All(Enumerable.Range(0, 5), brush => Assert.Contains(trees.Items.Items, i => i.Brush == brush));

        var rocks = scene.Roots.First(r => r.Name == "Rocks").Get<PaintedInstances>()!;
        Assert.Equal(6, rocks.Palette.Count);
        Assert.True(rocks.Items.Count > 300, $"{rocks.Items.Count} rocks");
        foreach (var brush in rocks.Palette)
        {
            Assert.EndsWith(".obj", brush.Model);
            Assert.True(File.Exists(Path.Combine(Project(), brush.Model!)), brush.Model);
            Assert.Equal(320, brush.Mesh().TriangleCount);                                    // the generated rock models load
            Assert.Equal("Detail", brush.Shader);
        }
        // The painted things are all out of the water and on the land.
        var terrain = scene.Roots.First(r => r.Name == "Island").Get<Terrain>()!;
        var seaLevel = scene.Roots.First(r => r.Name == "Ocean").Transform.Position.Y;
        Assert.All(trees.Items.Items, t => Assert.True(terrain.HeightAt(t.Position) > seaLevel - 0.5f, "a tree in the sea"));
    }

    [Fact]
    public void TheGrassAndGroundCover_GrowOnTheJungleAndTheSand_AndEveryShaderInTheSceneIsBuiltInAndParses()
    {
        var scene = Load();
        var terrain = scene.Roots.First(r => r.Name == "Island").Get<Terrain>()!;
        var grass = scene.Roots.First(r => r.Name == "Grass").Get<Grass>()!;
        Assert.Equal("Jungle Floor", terrain.Layers[grass.Layer].Name);
        Assert.True(grass.FlowerDensity > 0);
        var floor = scene.Roots.First(r => r.Name == "Forest Floor").Get<GroundCover>()!;
        Assert.Equal("Jungle Floor", terrain.Layers[floor.Layer].Name);
        Assert.Contains(CoverKind.Mushrooms, floor.Layers.Select(l => l.Kind));
        Assert.Contains(CoverKind.Ferns, floor.Layers.Select(l => l.Kind));
        var shore = scene.Roots.First(r => r.Name == "Shore Stones").Get<GroundCover>()!;
        Assert.Equal("Sand", terrain.Layers[shore.Layer].Name);
        Assert.Contains(CoverKind.Pebbles, shore.Layers.Select(l => l.Kind));

        var used = scene.All().Select(e => e.Get<MeshRenderer>()?.Shader).OfType<string>()
            .Concat(scene.All().SelectMany(e => e.Components.OfType<PaintedInstances>()).SelectMany(p => p.Palette.Select(b => b.Shader)))
            .Distinct().ToList();
        Assert.All(used, name => Assert.Null(Shaders.Find(name)!.Error));
    }

    [Fact]
    public void TheDockHasPlanksAndPosts_TheBoatFloats_AndTheCampfireBurns()
    {
        var scene = Load();
        var dock = scene.Roots.First(r => r.Name == "Dock");
        Assert.True(dock.Children.Count(c => c.Name.StartsWith("Plank")) > 40);
        Assert.True(dock.Children.Count(c => c.Name.StartsWith("Post")) >= 16);
        // The lantern's glass is its light: a glowing mesh.
        var glass = dock.Children.First(c => c.Name == "Lantern").Children.First(c => c.Name == "Lantern Glass").Get<Light>();
        Assert.True(glass is { Kind: LightType.Mesh, GlowingMesh: true });
        var boat = scene.Roots.First(r => r.Name == "Rowing Boat");
        Assert.NotNull(boat.Get<Buoyant>());
        Assert.NotNull(boat.Get<Rigidbody>());
        var fire = scene.Roots.First(r => r.Name == "Campfire");
        Assert.NotNull(fire.Get<ParticleSystem>());
        Assert.NotNull(fire.Children.First(c => c.Name == "Campfire Light").Get<Light>());
        Assert.True(scene.All().Count(e => e.Get<ParticleSystem>() is { Blend: ParticleBlend.Additive }) >= 3, "fireflies");
    }

    [Fact]
    public void TheIslandSceneRenders_WithTreesAndWaterAndFog_WithoutTrouble()
    {
        var scene = Load();
        var camera = scene.Roots.First(r => r.Name == "Main Camera");
        var eye = camera.Transform.WorldPosition();
        var forward = Vector3.Transform(-Vector3.UnitZ, Matrix4x4.CreateFromYawPitchRoll(camera.Transform.Rotation.Y * MathF.PI / 180, camera.Transform.Rotation.X * MathF.PI / 180, 0));
        var view = Matrix4x4.CreateLookAt(eye, eye + forward, Vector3.UnitY) * Matrix4x4.CreatePerspectiveFieldOfView(1.1f, 1.78f, 0.15f, 3000);
        var context = new RecordingContext();
        Editor.Builtins.SceneRenderer.Render(context, scene, new Editor.Builtins.SceneView(view, Vector4.One));
        Assert.NotNull(context.Post);
        Assert.True(context.Post!.FogDensity > 0, "volumetric fog is on");
        Assert.True(context.Instanced.Count > 0, "things are drawn instanced");
        Assert.NotEmpty(context.ShadowCasters);
    }

    [FactWithSampleFiles("Assets/Lighting/Island.probes")]
    public void TheIsland_HasBakedLightProbesOverItsLand_ThatDarkenTheForestAndLeaveTheOpenBeachAlone()
    {
        var scene = Load();
        var grid = scene.Roots.First(r => r.Name == "Light Probes").Get<LightProbeGrid>()!;
        Assert.Equal("Assets/Lighting/Island.probes", grid.Data);
        var baked = grid.Baked;
        Assert.NotNull(baked);
        Assert.InRange(baked!.Count, 10_000, LightProbeGrid.MaximumProbes);
        var sky = Geewiz.Editor.Lighting.From(scene);
        var terrain = scene.Roots.First(r => r.Name == "Island").Get<Terrain>()!;
        var seaLevel = scene.Roots.First(r => r.Name == "Ocean").Transform.Position.Y;

        // Out to sea, in the open: the sky's ambient (the probes continue it exactly straight up).
        var sea = new Vector3(baked.Min.X + 40, seaLevel + 4, baked.Min.Z + 40);
        Assert.InRange(Luminance(grid.AmbientAt(sea, Vector3.UnitY, sky)), Luminance(sky.AmbientFor(Vector3.UnitY)) * 0.93f, Luminance(sky.AmbientFor(Vector3.UnitY)) * 1.07f);   // (the sea gives some light back)

        // Among the trees the light facing up is less than that of the open sky and greener, on average over the forest floor.
        var forestFloor = new List<Vector3>();
        foreach (var item in scene.Roots.First(r => r.Name == "Forest").Get<PaintedInstances>()!.Items.Items.Where(i => i.Brush >= 1).Take(400))
            forestFloor.Add(item.Position + Vector3.UnitY * 1.5f);
        Assert.NotEmpty(forestFloor);
        var under = forestFloor.Select(p => grid.AmbientAt(p, Vector3.UnitY, sky)).ToList();
        var openSky = Luminance(sky.AmbientFor(Vector3.UnitY));
        Assert.True(under.Average(Luminance) < openSky * 0.97f, $"{under.Average(Luminance)} among the trees, {openSky} in the open");
        Assert.True(under.Average(c => c.Y / c.X) > sky.AmbientFor(Vector3.UnitY).Y / sky.AmbientFor(Vector3.UnitY).X, "greener than the sky's");
    }

    static float Luminance(Vector3 c) => 0.3f * c.X + 0.59f * c.Y + 0.11f * c.Z;
}
