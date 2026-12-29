using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;
using Geewiz.Editor.Host.Extensions;
using Geewiz.Editor.Host.Graphics;

namespace Geewiz.Editor.Tests;

/// <summary>Fog that reaches the horizon: atmosphere fog that thins with height, the volumetric fog's tail past its stepping, and water that fog and focus can see.</summary>
[Collection("Sea")] // Water.ClockOverride is shared
public class FogHazeTests
{
    static readonly Matrix4x4 View = Matrix4x4.CreateLookAt(new Vector3(0, 6, 20), new Vector3(0, 0, 0), Vector3.UnitY)
        * Matrix4x4.CreatePerspectiveFieldOfView(1, 1.5f, 0.1f, 500);

    static Entity Add(Scene scene, string name, Vector3 position, params Component[] components)
    {
        var entity = new Entity { Name = name };
        entity.Transform.Position = position;
        foreach (var c in components) entity.Add(c);
        scene.Attach(entity, null);
        return entity;
    }

    // ---------------------------------------------------------------- air thins with height

    [Fact]
    public void TheAirThinsWithHeight_SoARayThroughHigherAirIsFoggedLess()
    {
        Assert.Equal(1f, FogView.HeightFactor(0, 5000, 100));                              // no scale height: the same everywhere
        Assert.Equal(1f, FogView.HeightFactor(2800, 0, 0), 4);                              // along the ground: all of it
        Assert.Equal(MathF.Exp(-1f), FogView.HeightFactor(2800, 2800, 2800), 4);            // level, one scale height up: 37%
        Assert.True(FogView.HeightFactor(2800, 500, 500) > FogView.HeightFactor(2800, 2000, 2000));
        // From a mountain down to the sea (or up) is the average over the way: the same either direction.
        Assert.Equal(FogView.HeightFactor(2800, 1500, 0), FogView.HeightFactor(2800, 0, 1500), 5);
        // It is that average: compare with adding up the air along the way.
        float sum = 0;
        for (var i = 0; i < 10000; i++) sum += MathF.Exp(-(1500f * (i + 0.5f) / 10000) / 2800);
        Assert.Equal(sum / 10000, FogView.HeightFactor(2800, 1500, 0), 4);
        Assert.Equal(1f, FogView.HeightFactor(2800, -50, -10), 4);                          // below sea level counts as sea level
    }

    [Fact]
    public void ThePhysicalSkysAtmosphereFog_KnowsHowHighTheHazeReaches()
    {
        var earth = Atmosphere.From(new EnvironmentSettings { Sky = SkyMode.Physical });
        Assert.InRange(earth.FogScaleHeight(), 1500, 4500);                                  // haze is thick but low, air thin but deep
        var clear = Atmosphere.From(new EnvironmentSettings { Sky = SkyMode.Physical, Haze = 0 });
        Assert.InRange(clear.FogScaleHeight(), 7000, 9000);                                  // without it, just the air's 8 km
        Assert.True(earth.FogScaleHeight() < clear.FogScaleHeight());

        var scene = new Scene();
        scene.Environment.Sky = SkyMode.Physical;
        scene.Environment.Fog = FogMode.Atmosphere;
        var fog = FogView.From(scene.Environment, Lighting.From(scene))!.Value;
        Assert.InRange(fog.ScaleHeight, 1500, 4500);
        // The same distance is fogged less seen from a height than along the ground.
        Assert.True(fog.Amount(5000, 1500, 1500) < fog.Amount(5000, 0, 0));
        Assert.True(fog.Amount(5000, 1500, 0) < fog.Amount(5000, 0, 0));

        Assert.Equal(0f, FogView.From(new EnvironmentSettings { Fog = FogMode.Exponential })!.Value.ScaleHeight);         // the other modes do not thin
        scene.Environment.Sky = SkyMode.Gradient;
        Assert.Equal(0f, FogView.From(scene.Environment)!.Value.ScaleHeight);
        Assert.Equal(FogView.From(scene.Environment)!.Value.Amount(100, 0, 0), FogView.From(scene.Environment)!.Value.Amount(100, 3000, 3000));
    }

    [Fact]
    public void TheShadersThinTheFogToo_WithTheSameSumsAsTheCode()
    {
        var shader = Shaders.Find("Lit")!;
        var glsl = Shaders.FragmentSource(shader);
        Assert.Contains("uniform float uFogScaleHeight;", glsl);
        Assert.Contains("float FogHeightFactor()", glsl);
        Assert.Contains("* FogHeightFactor()", glsl);
        Assert.Contains("(exp(-a) - exp(-b)) / (b - a)", glsl);                               // the same average as FogView.HeightFactor
    }

    // ---------------------------------------------------------------- the volumetric fog's tail

    static Volume AddVolume(Scene scene, Action<Volume> setup)
    {
        var volume = new Volume();
        setup(volume);
        Add(scene, "Volume", Vector3.Zero, volume);
        return volume;
    }

    [Fact]
    public void TheTail_IsOffByDefault_ClampedToAShare_BlendedAndSaved()
    {
        Assert.Equal(0f, new VolumetricFogOverride().Distant);
        var scene = new Scene { Name = "Haze" };
        AddVolume(scene, v => (v.VolumetricFog.Active, v.VolumetricFog.Density, v.VolumetricFog.Distant) = (true, 0.01f, 0.2f));
        Assert.Equal(0.2f, PostSettings.Blend(scene, Vector3.Zero).FogDistant);
        var wild = new Scene();
        AddVolume(wild, v => (v.VolumetricFog.Active, v.VolumetricFog.Density, v.VolumetricFog.Distant) = (true, 0.01f, 9f));
        Assert.Equal(1f, PostSettings.Blend(wild, Vector3.Zero).FogDistant);
        var none = new Scene();
        AddVolume(none, v => (v.VolumetricFog.Active, v.VolumetricFog.Density) = (true, 0.01f));
        Assert.Equal(0f, PostSettings.Blend(none, Vector3.Zero).FogDistant);

        var loaded = SceneFile.Deserialize(SceneFile.Serialize(scene)).All().Single().Get<Volume>()!.VolumetricFog;
        Assert.Equal(0.2f, loaded.Distant);
    }

    [Fact]
    public void TheRenderer_HandsTheTailToTheGpu_AndTheInspectorOffersIt()
    {
        var scene = new Scene { Name = "Haze" };
        Add(scene, "Cube", Vector3.Zero, new MeshRenderer());
        AddVolume(scene, v => (v.VolumetricFog.Active, v.VolumetricFog.Density, v.VolumetricFog.Distant) = (true, 0.01f, 0.15f));
        var context = new RecordingContext();
        SceneRenderer.Render(context, scene, new SceneView(View, new Vector4(0, 0, 0, 1)));
        Assert.Equal(0.15f, context.Post!.FogDistant);

        var editor = new EditorContext();
        new ExtensionHost(editor).LoadBuiltin(typeof(InspectorPanel).Assembly, "Standard");
        var entity = SceneCommands.CreateVolume(editor, global: true);
        editor.Selection.Select(entity);
        var inspector = editor.Panels.Open("geewiz.inspector");
        inspector.OnGui(new FakeGui { ToggleSection = { "Volumetric Fog" } });
        var open = new FakeGui();
        inspector.OnGui(open);
        Assert.Contains("Distant", open.Drawn.Select(d => d.Replace(" ", "")));
    }

    [Fact]
    public void TheCombineShader_SumsTheTailInOneStepAtFullSize_AndEndsInTheScenesFogColour()
    {
        foreach (var source in new[] { FogShaderCode.FogCombineFragment, FogShaderCode.CompositeScene })
        {
            Assert.Contains("float OpticalDepth(float y0, float vy, float t0, float t1)", source);
            Assert.Contains("uDistant", source);
            Assert.Contains("uNormalDepth", source);                                               // from the pixel's own depth, not the half-size fog's
            Assert.Contains("uHazeAway", source);                                                  // the colour distant things fade into, so the haze and the sky meet without a seam
            Assert.Contains("(from - to) / kv", source);                                            // the closed form of the height falloff
        }
    }

    [Fact]
    public void LookingDownThroughIt_FromFarAboveIt_TheGroundIsStillThere()
    {
        using var gpu = TestVulkan.Device(out _);
        if (gpu is null) return;
        var scene = new Scene { Name = "High up" };
        scene.Environment.Sky = SkyMode.Color;
        Add(scene, "Sun", Vector3.Zero, new Light { Shadows = ShadowMode.None }).Transform.Rotation = new(-60, 0, 0);
        Add(scene, "Ground", Vector3.Zero, new MeshRenderer()).Transform.Scale = new(20000, 1, 20000);
        AddVolume(scene, v =>
        {
            var fog = v.VolumetricFog;
            (fog.Active, fog.Density, fog.HeightFalloff, fog.MaxDistance, fog.Distant) = (true, .0008f, .082f, 155, .022f);
        });
        using var renderer = new Geewiz.Vulkan.VkSceneRenderer(gpu);
        using var target = renderer.CreateTarget(64, 48);
        byte[] From(float height)
        {
            var view = SceneView.From(new(0, height, 0), Matrix4x4.CreateLookAt(Vector3.Zero, new(0, -1, .2f), Vector3.UnitZ), Matrix4x4.CreatePerspectiveFieldOfView(1, 4f / 3, 1, 60000), new(0, 0, 0, 1));
            var context = new VulkanContext(64, 48, renderer);
            SceneRenderer.Render(context, scene, view);
            renderer.Draw(target, context.Frame());
            return renderer.ReadBack(target);
        }
        var near = From(400);
        foreach (var height in new[] { 1300f, 2500f, 9000f })                                       // (past about 1070 m it was black, with a white rim)
        {
            var far = From(height);
            for (var i = 0; i < far.Length; i += 4) Assert.InRange(far[i], near[i] - 40, near[i] + 40);
        }
        Assert.True(near.Where((_, i) => i % 4 == 0).Average(v => v) > 60);
    }

    // ---------------------------------------------------------------- water, for fog, focus and occlusion

    [Fact]
    public void WaterIsASheetAtTheStillLevel_SoFogAndFocusSeeTheSurfaceNotTheSeaFloor()
    {
        var lake = new Water { Size = new Vector2(100, 40), UseWind = false };
        Add(new Scene { Name = "Lake" }, "Lake", new Vector3(10, 3, 5), lake);
        var (mesh, world) = lake.Sheet(new Vector3(0, 50, 0));
        Assert.Equal(2, mesh.TriangleCount);
        Assert.Equal(new Vector3(10, 3, 5), world.Translation);
        Assert.Equal(new Vector3(60, 3, 25), Vector3.Transform(new Vector3(0.5f, 0, 0.5f), world));

        var ocean = new Water { Infinite = true, Radius = 700, UseWind = false };
        Add(new Scene { Name = "Sea" }, "Sea", new Vector3(0, 8, 0), ocean);
        var (_, sea) = ocean.Sheet(new Vector3(120, 30, -40));
        Assert.Equal(new Vector3(120 + 100_000, 8, -40 + 100_000), Vector3.Transform(new Vector3(0.5f, 0, 0.5f), sea));     // out to the horizon, past the waves (Radius)
    }

    [Fact]
    public void TheRenderer_CountsWaterAsSolid_ExceptFromBelow()
    {
        var scene = new Scene { Name = "Sea" };
        Add(scene, "Sea", new Vector3(0, 0, 0), new Water { Infinite = true, UseWind = false, WaveHeight = 0 });
        AddVolume(scene, v => v.ScreenSpaceReflections.Active = true);
        var context = new RecordingContext();
        SceneRenderer.Render(context, scene, new SceneView(View, new Vector4(0, 0, 0, 1)));
        Assert.True(context.Prepared);
        var sheet = Assert.Single(context.PreparedSolids);
        Assert.Equal(0f, sheet.Strength);                                                       // it hides, it gets no ink lines
        Assert.Equal(sheet.World, Assert.Single(context.PostView.Sheets!).World);               // and fog gets it as a sheet to add to the frame's depth (water writes none)

        var under = Matrix4x4.CreateLookAt(new Vector3(0, -3, 20), new Vector3(0, -1, 0), Vector3.UnitY) * Matrix4x4.CreatePerspectiveFieldOfView(1, 1.5f, 0.1f, 500);
        var below = new RecordingContext();
        SceneRenderer.Render(below, scene, new SceneView(under, new Vector4(0, 0, 0, 1)));
        Assert.Empty(below.PreparedSolids);                                                      // under it the surface is the way out
        Assert.Null(below.PostView.Sheets);
    }

    [Fact]
    public void FogReadsTheFramesOwnDepth_WithWatersSheetsAddedToACopy_AndFallsBackToTheSurfacesPass()
    {
        var march = FogShaderCode.FogFragment;
        Assert.Contains("float CloudSunTransmission(", march);
        Assert.Contains("mix(nearSun, farSun", march);
        foreach (var source in new[] { FogShaderCode.FogCombineFragment, FogShaderCode.CompositeScene, march })
        {
            Assert.Contains("float SurfaceDistance(vec2 uv, vec3 dir)", source);
            Assert.Contains("uniform sampler2D uSceneDepth;", source);
            Assert.Contains("texture(uSceneDepth, uv).r", source);                               // the depth buffer as drawn: leaves cut out and swayed by the wind
            Assert.Contains("texture(uNormalDepth, uv).w", source);                              // the fallback: the surfaces pass
        }
    }
}
