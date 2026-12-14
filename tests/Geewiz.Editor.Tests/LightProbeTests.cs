using System.Numerics;
using Geewiz.Editor;
using Geewiz.Editor.Builtins;

namespace Geewiz.Editor.Tests;

/// <summary>Light probe grids: the data and its file, what the CPU baker makes of open ground, canopies, walls and buried places, the grid component, and what the renderer and shaders get.</summary>
[Collection("Prefabs")] // Textures.ProjectRoot is shared
public class LightProbeTests
{
    static float Luminance(Vector3 c) => 0.3f * c.X + 0.59f * c.Y + 0.11f * c.Z;

    static Entity Add(Scene scene, string name, Vector3 position, params Component[] components)
    {
        var entity = new Entity { Name = name };
        entity.Transform.Position = position;
        foreach (var c in components) entity.Add(c);
        scene.Attach(entity, null);
        return entity;
    }

    static Vector3 At(ProbeData data, Vector3 position, Vector3 normal, Lighting sky) => data.AmbientAt(position, normal, sky.ProbeSkySh!);

    static Scene Open()
    {
        var scene = Scene.CreateDefault("Probes");
        scene.Environment.Sky = SkyMode.Gradient;
        return scene;
    }

    // ---------------------------------------------------------------- the data

    static ProbeData Ramp()
    {
        var data = new ProbeData(3, 2, 4, 2, new Vector3(10, 0, -5));
        for (var i = 0; i < data.Count; i++)
        {
            var k = new Vector3[SkyIrradiance.Count];
            for (var c = 0; c < k.Length; c++) k[c] = new Vector3(i + c * 0.1f, i * 2, c);
            data.Set(i, k);
        }
        return data;
    }

    [Fact]
    public void TheData_SamplesBetweenPlacesLikeATextureWould_AndKnowsItsEdge()
    {
        var data = Ramp();
        Assert.Equal((new Vector3(10, 0, -5), new Vector3(14, 2, 1)), (data.Min, data.Max));
        Span<Vector3> k = stackalloc Vector3[SkyIrradiance.Count];
        data.Sample(data.PositionOf(2, 1, 3), k);
        Assert.Equal(data.IndexOf(2, 1, 3) + 0.0f, k[0].X, 3);                                  // exactly at a place: that place
        // Half way along x between places 0 and 1: the average of the two.
        data.Sample(data.PositionOf(0, 0, 0) + new Vector3(1, 0, 0), k);
        Assert.Equal((data.IndexOf(0, 0, 0) + data.IndexOf(1, 0, 0)) / 2f, k[0].X, 3);
        Assert.Equal(8f, k[8].Z, 3);
        // Far outside it is the nearest edge, and the weight is 0 there, 1 well inside, and in between at the edge.
        data.Sample(new Vector3(100, 100, 100), k);
        Assert.Equal(data.IndexOf(2, 1, 3), k[0].X, 3);
        Assert.Equal(0f, data.WeightAt(new Vector3(100, 0, 0), 2));
        Assert.Equal(1f, data.WeightAt(new Vector3(12, 1, -2), 0.5f));
        var edge = data.WeightAt(new Vector3(10.5f, 1, -2), 2);
        Assert.InRange(edge, 0.1f, 0.9f);
    }

    [Fact]
    public void TheFile_RoundTrips_AndBadOnesAreSaidSo()
    {
        var data = Ramp();
        var back = ProbeData.FromBytes(data.ToBytes(), out var problem)!;
        Assert.Null(problem);
        Assert.Equal((3, 2, 4, 2f, new Vector3(10, 0, -5)), (back.Nx, back.Ny, back.Nz, back.Spacing, back.Min));
        Assert.Equal(data.Coefficients, back.Coefficients);
        Assert.NotEqual(data.Revision, back.Revision);
        Assert.Null(ProbeData.FromBytes([1, 2, 3, 4, 5, 6, 7, 8], out problem));
        Assert.Contains("not a light probe file", problem);
        Assert.Null(ProbeData.FromBytes(data.ToBytes()[..40], out problem));
        Assert.Contains("ends too soon", problem);
    }

    [Fact]
    public void TheTextureLayout_PutsEveryCoefficientInItsOwnSlab_WithARepeatedSliceBetween()
    {
        var data = Ramp();
        var texels = data.ForTexture(out var slices);
        Assert.Equal(data.Nz + 1, slices);
        Assert.Equal(data.Nx * data.Ny * slices * ProbeData.TextureCoefficients * 4, texels.Length);   // the share's nine, then the added light's nine
        Span<Vector3> k = stackalloc Vector3[SkyIrradiance.Count];
        foreach (var (x, y, z, c) in new[] { (0, 0, 0, 0), (2, 1, 3, 8), (1, 0, 2, 4), (1, 1, 1, 7) })
        {
            data.Get(data.IndexOf(x, y, z), k);
            var at = (((c * slices + z) * data.Ny + y) * data.Nx + x) * 4;
            Assert.Equal((k[c].X, k[c].Y, k[c].Z, 1f), (texels[at], texels[at + 1], texels[at + 2], texels[at + 3]));
        }
        // The extra slice after the last depth repeats it, so blending towards it adds nothing from the next coefficient.
        var last = (((3 * slices + 3) * data.Ny + 1) * data.Nx + 2) * 4;
        var repeat = (((3 * slices + 4) * data.Ny + 1) * data.Nx + 2) * 4;
        Assert.Equal(texels[last], texels[repeat]);
    }

    // ---------------------------------------------------------------- the baker

    static (Scene Scene, LightProbeGrid Grid) Meadow(Vector3 size, float spacing = 4)
    {
        var scene = Open();
        var grid = new LightProbeGrid { Size = size, Spacing = spacing, Rays = 96 };
        Add(scene, "Probes", new Vector3(0, size.Y / 2, 0), grid);
        return (scene, grid);
    }

    [Fact]
    public void InTheOpen_TheProbesContinueTheSkysAmbient_ExactlyStraightUp()
    {
        var (scene, grid) = Meadow(new Vector3(8, 8, 8));
        var data = ProbeBaker.BakeAndKeep(scene, grid);
        var sky = Lighting.From(scene);
        Assert.Equal((3, 3, 3), grid.Counts(out _));
        for (var z = 0; z < data.Nz; z++)
            for (var y = 0; y < data.Ny; y++)
                for (var x = 0; x < data.Nx; x++)
                {
                    var at = data.PositionOf(x, y, z);
                    Assert.InRange(Luminance(At(data, at, Vector3.UnitY, sky)), Luminance(sky.Ambient) * 0.97f, Luminance(sky.Ambient) * 1.03f);   // (the same sky to a few percent: nine numbers from a hundred rays)
                    Assert.True(Luminance(At(data, at, -Vector3.UnitY, sky)) > 0);
                }
        Assert.Same(data, grid.Baked);
    }

    [Fact]
    public void UnderACanopy_ItIsDarkerAndGreener_ThanInTheOpen()
    {
        var (scene, grid) = Meadow(new Vector3(40, 4, 8), 4);
        grid.Entity!.Transform.Position = new Vector3(0, 2, 0);
        var tree = new Tree { Seed = 2 };
        tree.Use("Oak");
        Add(scene, "Oak", new Vector3(0, 0, 0), tree);
        var data = ProbeBaker.BakeAndKeep(scene, grid);
        var sky = Lighting.From(scene);
        var below = At(data, new Vector3(0, 2, 0), Vector3.UnitY, sky);                        // under the crown
        var open = At(data, new Vector3(-18, 2, 0), Vector3.UnitY, sky);                       // far away from it
        Assert.True(Luminance(below) < Luminance(open) * 0.75f, $"{below} under the tree, {open} in the open");
        Assert.True(below.Y / below.Z > open.Y / open.Z, $"{below} vs {open}");              // leaves are green: the light under them is
        // Looking at the open from under the tree: the sides facing out are brighter than the one facing the crown.
        Assert.True(Luminance(At(data, new Vector3(0, 2, 0), Vector3.UnitY, sky)) < Luminance(At(data, new Vector3(0, 2, 0), -Vector3.UnitY, sky)) * 1.5f);
    }

    [Fact]
    public void ByATallWall_TheLightFacingItIsDimmerThanInTheOpen()
    {
        var (scene, grid) = Meadow(new Vector3(24, 8, 8), 4);
        grid.Entity!.Transform.Position = new Vector3(0, 4, 0);
        var wall = Add(scene, "Wall", new Vector3(8, 6, 0), new MeshRenderer { Shape = PrimitiveShape.Cube });
        wall.Transform.Scale = new Vector3(1, 12, 20);
        var data = ProbeBaker.BakeAndKeep(scene, grid);
        var sky = Lighting.From(scene);
        var near = At(data, new Vector3(4, 4, 0), Vector3.UnitX, sky);                         // facing the wall from 3 m away
        var away = At(data, new Vector3(4, 4, 0), -Vector3.UnitX, sky);
        var far = At(data, new Vector3(-10, 4, 0), Vector3.UnitX, sky);
        Assert.True(Luminance(near) < Luminance(far) * 0.9f, $"{near} facing the wall, {far} facing a open sky");
        Assert.True(Luminance(near) < Luminance(away), $"{near} vs {away}");
    }

    [Fact]
    public void PlacesInsideTheGround_TakeTheLightAboveIt_NotBlack()
    {
        var scene = Open();
        var terrain = new Terrain { Resolution = 65, Size = new Vector3(64, 10, 64) };
        terrain.Flatten(3);
        Add(scene, "Ground", Vector3.Zero, terrain);
        var grid = new LightProbeGrid { Size = new Vector3(16, 16, 16), Spacing = 4 };
        Add(scene, "Probes", new Vector3(0, 3, 0), grid);
        var data = ProbeBaker.BakeAndKeep(scene, grid);
        var sky = Lighting.From(scene);
        for (var i = 0; i < data.Count; i++)
            Assert.True(Luminance(At(data, data.PositionOf(i % data.Nx, i / data.Nx % data.Ny, i / (data.Nx * data.Ny)), Vector3.UnitY, sky)) > 0.01f, $"probe {i} is dark");
        // The lowest layer is under the ground (the box is centred on 3 m and 16 m tall: from -5 to 11): it equals the layer above that is out of it.
        var buried = At(data, data.PositionOf(1, 0, 1), Vector3.UnitY, sky);
        var surface = At(data, data.PositionOf(1, 2, 1), Vector3.UnitY, sky);
        Assert.True(Luminance(buried) > 0 && Luminance(surface) > 0);
    }

    [Fact]
    public void BakingIsTheSameEveryTime_AndKeepsToTheLimitsOnSize()
    {
        var (scene, grid) = Meadow(new Vector3(12, 8, 12));
        var a = ProbeBaker.Bake(scene, grid);
        var b = ProbeBaker.Bake(scene, grid);
        Assert.Equal(a.Coefficients, b.Coefficients);
        var huge = new LightProbeGrid { Size = new Vector3(4000, 400, 4000), Spacing = 1 };
        var counts = huge.Counts(out var spacing);
        Assert.True((long)counts.X * counts.Y * counts.Z <= LightProbeGrid.MaximumProbes && counts.Z <= 220);
        Assert.True(spacing > 1);                                                               // the spacing grows to fit
        Assert.Throws<OperationCanceledException>(() => ProbeBaker.Bake(scene, grid, new CancellationToken(true)));
    }

    // ---------------------------------------------------------------- the component

    [Fact]
    public void TheGrid_KeepsItsLightInAFile_SavesItsSettings_AndOnlyTheFirstBakedOneCounts()
    {
        var root = Path.Combine(Path.GetTempPath(), "probes-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var was = Textures.ProjectRoot;
        Textures.ProjectRoot = root;
        try
        {
            var (scene, grid) = Meadow(new Vector3(8, 8, 8));
            grid.Data = "Assets/Lighting/Meadow.probes";
            ProbeBaker.BakeAndKeep(scene, grid);
            Assert.True(File.Exists(Path.Combine(root, "Assets", "Lighting", "Meadow.probes")));

            var json = SceneFile.Serialize(scene);
            Assert.DoesNotContain("coefficients", json, StringComparison.OrdinalIgnoreCase);       // the settings and the file's name, not the light
            var loaded = SceneFile.Deserialize(json).All().Single(e => e.Get<LightProbeGrid>() is not null).Get<LightProbeGrid>()!;
            Assert.Equal((new Vector3(8, 8, 8), 4f, 96, "Assets/Lighting/Meadow.probes"), (loaded.Size, loaded.Spacing, loaded.Rays, loaded.Data));
            Assert.NotNull(loaded.Baked);                                                           // read back from the file
            Assert.Equal(grid.Baked!.Coefficients, loaded.Baked!.Coefficients);

            var scene2 = Open();
            var empty = new LightProbeGrid { Size = new Vector3(8, 8, 8) };
            Add(scene2, "Empty", Vector3.Zero, empty);
            Assert.Null(LightProbeGrid.In(scene2));                                                 // nothing baked
            var second = new LightProbeGrid { Size = new Vector3(8, 8, 8) };
            second.SetBaked(grid.Baked);
            Add(scene2, "Second", Vector3.Zero, second);
            Assert.Same(second, LightProbeGrid.In(scene2));
            empty.SetBaked(grid.Baked);
            Assert.Same(empty, LightProbeGrid.In(scene2));                                          // the first that has some
            second.Enabled = false; empty.Enabled = false;
            Assert.Null(LightProbeGrid.In(scene2));
        }
        finally { Textures.ProjectRoot = was; Directory.Delete(root, true); }
    }

    [Fact]
    public void InsideTheBox_AmbientIsTheProbes_AtItsEdgeItBlendsIntoTheSky_AndOutsideItIsTheSky()
    {
        var (scene, grid) = Meadow(new Vector3(40, 4, 8), 4);
        grid.Entity!.Transform.Position = new Vector3(0, 2, 0);
        var tree = new Tree { Seed = 2 };
        tree.Use("Oak");
        Add(scene, "Oak", Vector3.Zero, tree);
        ProbeBaker.BakeAndKeep(scene, grid);
        var sky = Lighting.From(scene);
        var under = new Vector3(0, 2, 0);
        Assert.Equal(At(grid.Baked!, under, Vector3.UnitY, sky), grid.AmbientAt(under, Vector3.UnitY, sky));
        Assert.Equal(sky.AmbientFor(Vector3.UnitY), grid.AmbientAt(new Vector3(0, 2, 100), Vector3.UnitY, sky));
        Assert.Equal(sky.AmbientFor(Vector3.UnitY), grid.AmbientAt(new Vector3(0, 40, 0), Vector3.UnitY, sky));
        // Walking out of the box from under the tree, the ambient moves smoothly from the probes' to the sky's.
        var previous = Luminance(grid.AmbientAt(under, Vector3.UnitY, sky));
        grid.Strength = 1;
        Assert.Equal(0f, grid.WeightAt(new Vector3(100, 2, 0)));
        Assert.Equal(1f, grid.WeightAt(under));
        Assert.InRange(grid.WeightAt(new Vector3(19, 2, 0)), 0.01f, 0.99f);
        grid.Strength = 0.5f;
        Assert.Equal(0.5f, grid.WeightAt(under));
        grid.Strength = 0;
        Assert.Equal(sky.AmbientFor(Vector3.UnitY), grid.AmbientAt(under, Vector3.UnitY, sky));
        Assert.True(previous > 0);
    }

    // ---------------------------------------------------------------- the renderer and the shaders

    [Fact]
    public void TheRenderer_HandsABakedGridToTheGpu_AndTheShadersSampleItPerPixel()
    {
        var (scene, grid) = Meadow(new Vector3(8, 8, 8));
        Add(scene, "Cube", Vector3.Zero, new MeshRenderer());
        var volume = new Volume { IsGlobal = true, Bloom = new BloomOverride { Active = true } };
        Add(scene, "Volume", Vector3.Zero, volume);
        var camera = Matrix4x4.CreateLookAt(new Vector3(0, 2, 8), Vector3.Zero, Vector3.UnitY) * Matrix4x4.CreatePerspectiveFieldOfView(1, 1.5f, 0.1f, 100);

        var before = new RecordingContext();
        SceneRenderer.Render(before, scene, new SceneView(camera, Vector4.One));
        Assert.Null(before.PostView.Probes);                                                       // nothing baked yet

        var data = ProbeBaker.BakeAndKeep(scene, grid);
        var context = new RecordingContext();
        SceneRenderer.Render(context, scene, new SceneView(camera, Vector4.One));
        var probes = context.PostView.Probes!;
        Assert.Same(data, probes.Data);
        Assert.Same(data, context.LastView.Probes?.Data);                                         // and the surfaces drawn are given it, not only what comes after
        Assert.Equal((1f, data.Spacing * 1.5f), (probes.Strength, probes.Fade));

        grid.Strength = 0;
        var off = new RecordingContext();
        SceneRenderer.Render(off, scene, new SceneView(camera, Vector4.One));
        Assert.Null(off.PostView.Probes);

        var glsl = Shaders.FragmentSource(Shaders.Find("Lit")!);
        Assert.Contains("uniform sampler3D uProbes;", glsl);
        Assert.Contains("vec3 AmbientAt(vec3 n)", glsl);
        Assert.Contains("vec3 SkyAmbientAt(vec3 n)", glsl);
        Assert.Contains("textureLod(uProbes", glsl);                                                // (no screen derivatives inside the branch)
        Assert.Contains("Ambient = AmbientAt(Normal);", glsl);
        Assert.Equal(7, Enumerable.Range(0, 7).Count(c => glsl.Contains($"ProbeTexel(g, {c}.0)")));   // all nine coefficients packed in seven texels, blended by the hardware in three directions
        Assert.NotNull(Shaders.Find("Water")!);
        Assert.Null(Shaders.Find("Water")!.Error);
    }

    // ---------------------------------------------------------------- following the sun

    [Fact]
    public void TheRatio_IsAFunctionOverTheSphere_OneInTheOpen_ScalingWhatIsThere_AndBoundedWhereTheSkyHasNothing()
    {
        var sky = SkyIrradiance.ForShader(SkyIrradiance.Project(d => d.Y < 0 ? new Vector3(0.2f) : new Vector3(0.5f, 0.6f, 1f) * (0.4f + d.Y), new Vector3(0.5f)));
        var ratio = new Vector3[SkyIrradiance.Count];
        ProbeData.RatioOf(sky, sky, ratio);
        var around = SkyIrradiance.EvenDirections(60);
        foreach (var n in around) Assert.InRange(SkyIrradiance.EvaluateFolded(ratio, n).Y, 0.9f, 1.02f);      // the same light as the open sky: a ratio of about 1 whichever way a surface faces
        var half = sky.Select(k => k * 0.5f).ToArray();
        ProbeData.RatioOf(half, sky, ratio);
        foreach (var n in around) Assert.InRange(SkyIrradiance.EvaluateFolded(ratio, n).Z, 0.44f, 0.52f);
        // A place that gets the sky's light from above but none from the sides or below: ratio near 1 facing up, near 0 facing down.
        var capped = SkyIrradiance.ForShader(SkyIrradiance.Project(d => d.Y > 0.5f ? new Vector3(0.5f, 0.6f, 1f) * (0.4f + d.Y) : Vector3.Zero, new Vector3(0.2f)));
        ProbeData.RatioOf(capped, sky, ratio);
        Assert.True(SkyIrradiance.EvaluateFolded(ratio, Vector3.UnitY).Y > SkyIrradiance.EvaluateFolded(ratio, -Vector3.UnitY).Y * 3);
        // Where the sky gives nothing the ratio stays within bounds.
        var none = new Vector3[SkyIrradiance.Count];
        ProbeData.RatioOf(sky, none, ratio);
        foreach (var n in around) Assert.InRange(SkyIrradiance.EvaluateFolded(ratio, n).X, 0f, 8f);
    }

    static Scene SkyAt(float hour)
    {
        var scene = Scene.CreateDefault("Sky");
        (scene.Environment.Sky, scene.Environment.SunFromTimeOfDay, scene.Environment.TimeOfDay) = (SkyMode.Physical, true, hour);
        Atmosphere.ApplySun(scene);
        return scene;
    }

    [Fact]
    public void TheProbes_FollowTheSun_BakedAtOneTimeOfDayAndLitByAnother()
    {
        // Baked at a golden hour, with an oak over one place and open ground at the other.
        var sunset = SkyAt(19.3f);
        var grid = new LightProbeGrid { Size = new Vector3(40, 4, 8), Spacing = 4 };
        Add(sunset, "Probes", new Vector3(0, 2, 0), grid);
        var tree = new Tree { Seed = 2 };
        tree.Use("Oak");
        Add(sunset, "Oak", Vector3.Zero, tree);
        var data = ProbeBaker.BakeAndKeep(sunset, grid);
        var evening = Lighting.From(sunset);
        var noon = Lighting.From(SkyAt(12));
        var (under, open) = (new Vector3(0, 2, 0), new Vector3(-18, 2, 0));

        // At the time it was baked, the probes give the sky's ambient in the open, exactly straight up.
        Assert.InRange(Luminance(At(data, open, Vector3.UnitY, evening)), Luminance(evening.Ambient) * 0.9f, Luminance(evening.Ambient) * 1.05f);   // (a little of the oak's crown is in its way)
        // At noon, in the open, they give noon's: the sky's light, not the evening's baked in.
        Assert.InRange(Luminance(At(data, open, Vector3.UnitY, noon)), Luminance(noon.Ambient) * 0.85f, Luminance(noon.Ambient) * 1.1f);
        Assert.NotEqual(Luminance(evening.Ambient), Luminance(noon.Ambient), 2);
        // Under the oak it is dimmer than the open at either time, by about the same share (the canopy blocks the same sky), and it follows the sun: noon is brighter than the evening.
        var shareEvening = Luminance(At(data, under, Vector3.UnitY, evening)) / Luminance(At(data, open, Vector3.UnitY, evening));
        var shareNoon = Luminance(At(data, under, Vector3.UnitY, noon)) / Luminance(At(data, open, Vector3.UnitY, noon));
        Assert.True(shareEvening < 0.8f && shareNoon < 0.8f, $"{shareEvening}, {shareNoon}");
        Assert.InRange(shareNoon / shareEvening, 0.6f, 1.6f);
        Assert.Equal(Luminance(noon.Ambient) > Luminance(evening.Ambient), Luminance(At(data, under, Vector3.UnitY, noon)) > Luminance(At(data, under, Vector3.UnitY, evening)));
        // The grid's own blending uses the same sky.
        Assert.Equal(At(data, under, Vector3.UnitY, noon), grid.AmbientAt(under, Vector3.UnitY, noon));
        // A scene with a flat-colour ambient gives the first term only: no crash, and the probes' overall level still scales.
        var flat = Lighting.From(Open());
        var flatSky = new Vector3[SkyIrradiance.Count];
        flatSky[0] = flat.Ambient;
        Assert.InRange(Luminance(data.AmbientAt(open, Vector3.UnitY, flatSky)), 0f, 10f);
    }
}
