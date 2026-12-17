using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;
using Geewiz.Editor.Host.Extensions;

namespace Geewiz.Editor.Tests;

public class PostProcessingTests
{
    static readonly Matrix4x4 View = Matrix4x4.CreateLookAt(new Vector3(0, 2, 8), Vector3.Zero, Vector3.UnitY)
        * Matrix4x4.CreatePerspectiveFieldOfView(1, 1.5f, 0.1f, 100);

    static Volume AddVolume(Scene scene, string name, Action<Volume> setup, Vector3 position = default)
    {
        var entity = new Entity { Name = name };
        entity.Transform.Position = position;
        var volume = new Volume();
        setup(volume);
        entity.Add(volume);
        scene.Attach(entity, null);
        return volume;
    }

    [Fact]
    public void NoVolumes_NothingToDo()
    {
        var settings = PostSettings.Blend(new Scene(), Vector3.Zero);
        Assert.True(settings.IsNeutral);
        Assert.False(PostSettings.Blend(new Scene(), Vector3.Zero, Antialiasing.FXAA).IsNeutral); // anti-aliasing alone needs the pass
    }

    [Fact]
    public void LightShafts_AreAVolumeEffect_ThatBlendsByWeight_AndNeedsThePostPass()
    {
        var scene = new Scene();
        var volume = AddVolume(scene, "Sunbeams", v => (v.LightShafts.Active, v.LightShafts.Intensity, v.LightShafts.Length) = (true, 1.2f, 0.5f));
        var settings = PostSettings.Blend(scene, Vector3.Zero);
        Assert.Equal((1.2f, 0.5f), (settings.ShaftIntensity, settings.ShaftLength));
        Assert.False(settings.IsNeutral);
        volume.Weight = 0.5f;
        Assert.Equal(0.6f, PostSettings.Blend(scene, Vector3.Zero).ShaftIntensity, 4);
        volume.LightShafts.Active = false;
        Assert.True(PostSettings.Blend(scene, Vector3.Zero).IsNeutral);
    }

    [Fact]
    public void GlobalVolume_AppliesItsActiveOverrides_ByWeight()
    {
        var scene = new Scene();
        var volume = AddVolume(scene, "Global", v =>
        {
            (v.Bloom.Active, v.Bloom.Intensity) = (true, 0.8f);
            (v.Tonemapping.Active, v.Tonemapping.Mode) = (true, Tonemapping.ACES);
            v.Vignette.Intensity = 0.9f; // not active: ignored
        });
        var settings = PostSettings.Blend(scene, Vector3.Zero);
        Assert.Equal((0.8f, Tonemapping.ACES, 0f), (settings.BloomIntensity, settings.Tonemapping, settings.VignetteIntensity));
        Assert.True(settings.TonemapsSky);

        volume.Weight = 0.5f;
        Assert.Equal(0.4f, PostSettings.Blend(scene, Vector3.Zero).BloomIntensity, 4);
        volume.Enabled = false;
        Assert.True(PostSettings.Blend(scene, Vector3.Zero).IsNeutral);
    }

    [Fact]
    public void LocalVolumes_FadeInAroundTheirBox_AndHigherPriorityWins()
    {
        var scene = new Scene();
        AddVolume(scene, "Global", v => (v.ColorAdjustments.Active, v.ColorAdjustments.Saturation) = (true, 20));
        var cave = AddVolume(scene, "Cave", v =>
        {
            (v.IsGlobal, v.Size, v.BlendDistance, v.Priority) = (false, new Vector3(4, 4, 4), 2, 1);
            (v.ColorAdjustments.Active, v.ColorAdjustments.Saturation) = (true, -60);
        }, new Vector3(10, 0, 0));

        Assert.Equal(1, cave.InfluenceAt(new Vector3(10, 1, 0)));     // inside
        Assert.Equal(0.5f, cave.InfluenceAt(new Vector3(7, 0, 0)), 3); // 1 m outside a 2 m fade
        Assert.Equal(0, cave.InfluenceAt(new Vector3(0, 0, 0)));

        Assert.Equal(20, PostSettings.Blend(scene, Vector3.Zero).Saturation);
        Assert.Equal(-60, PostSettings.Blend(scene, new Vector3(10, 0, 0)).Saturation);
        Assert.Equal(-20, PostSettings.Blend(scene, new Vector3(7, 0, 0)).Saturation, 3); // halfway between

        cave.Entity!.Transform.Scale = new Vector3(2); // the box grows with the object
        Assert.Equal(1, cave.InfluenceAt(new Vector3(6.5f, 0, 0)));
    }

    [Fact]
    public void Tonemappers_KeepDarksAndRollOffHighlights()
    {
        Assert.Equal(1, PostSettings.Tonemap(Tonemapping.None, 5));
        foreach (var mode in new[] { Tonemapping.Neutral, Tonemapping.ACES })
        {
            Assert.InRange(PostSettings.Tonemap(mode, 0.18f), 0.1f, 0.3f);
            Assert.InRange(PostSettings.Tonemap(mode, 4), 0.9f, 1f);
            Assert.True(PostSettings.Tonemap(mode, 2) > PostSettings.Tonemap(mode, 1));
        }
        Assert.Equal(0.5f, PostSettings.Tonemap(Tonemapping.Neutral, 0.5f)); // untouched below the shoulder
        var warm = new PostSettings { Temperature = 100 }.WhiteBalance;
        Assert.True(warm.X > 1 && warm.Z < 1);
    }

    [Fact]
    public void Frames_AreDrawnAsLight_OnlyWhenPostProcessingApplies()
    {
        var scene = new Scene();
        var cube = new Entity { Name = "Cube" };
        cube.Add(new MeshRenderer());
        scene.Attach(cube, null);

        var plain = new RecordingContext();
        SceneRenderer.Render(plain, scene, new SceneView(View, new Vector4(0.5f, 0.5f, 0.5f, 1)));
        Assert.Null(plain.Post);
        Assert.False(plain.LastView.Hdr);
        Assert.Equal((SkyOutput.Display, new Vector4(0.5f, 0.5f, 0.5f, 1)), (plain.Sky, plain.Cleared));

        var volume = AddVolume(scene, "Global", v => (v.Bloom.Active, v.AmbientOcclusion.Active) = (true, true));
        var bloom = new RecordingContext();
        SceneRenderer.Render(bloom, scene, new SceneView(View, new Vector4(0.5f, 0.5f, 0.5f, 1)));
        Assert.NotNull(bloom.Post);
        Assert.True(bloom.LastView.Hdr && bloom.PostView.Hdr);
        Assert.Equal(SkyOutput.Linear, bloom.Sky);                        // no tonemapper: the sky keeps its own look
        Assert.Equal(MathF.Pow(0.5f, 2.2f), bloom.Cleared.X, 4);          // the background as light

        volume.Tonemapping.Active = true;
        var filmic = new RecordingContext();
        SceneRenderer.Render(filmic, scene, new SceneView(View, default));
        Assert.Equal(SkyOutput.Raw, filmic.Sky);                          // the frame's tonemapper shapes the sky too

        var off = new RecordingContext();
        SceneRenderer.Render(off, scene, new SceneView(View, default, PostProcessing: false)); // the Scene view with Effects off
        Assert.Null(off.Post);

        var camera = new RecordingContext();
        volume.Enabled = false;
        SceneRenderer.Render(camera, scene, new SceneView(View, default, Antialiasing: Antialiasing.FXAA));
        Assert.Equal(Antialiasing.FXAA, camera.Post!.Antialiasing);
    }

    [Fact]
    public void PbrShader_AndHdrOutput_AreInEverySurfaceShader()
    {
        var pbr = Shaders.Find("PBR")!;
        Assert.Null(pbr.Error);
        Assert.Equal(["Color", "Texture", "Metallic", "Smoothness", "NormalMap", "NormalStrength", "Emission", "EmissionMap", "EmissionIntensity"], pbr.Properties.Select(p => p.Name));
        Assert.Equal(new Vector4(128, 128, 255, 255) / 255, pbr.Properties.First(p => p.Name == "NormalMap").Fallback!.Value); // flat when no map is set
        var glsl = Shaders.FragmentSource(pbr);
        Assert.Contains("vec3 PBR(vec3 albedo, float metallic, float smoothness, vec3 emission)", glsl);
        Assert.Contains("color.rgb = uHdr > 0.5 ? seen : ToSrgb(seen);", glsl);   // light itself for HDR, fog and cloud mixed in linear first
        Assert.Contains("uniform vec3 uSkyTop;", Shaders.FragmentSource(Shaders.Find("Lit")!));
        Assert.NotNull(Shaders.Parse("properties { float PBR = 1 }\nsurface { return vec4(1); }", "X").Error); // reserved
        // Custom shaders can use it too.
        Assert.Null(Shaders.Parse("properties { color Color = #ffffff }\nsurface { return vec4(PBR(Color.rgb, 1.0, 0.8, vec3(0.0)), 1.0); }", "Mine").Error);
    }

    [Fact]
    public void Reflections_ComeFromTheScenesSky()
    {
        var scene = Scene.CreateDefault("S");
        scene.Environment.SkyTop = new Vector4(0, 0, 1, 1);
        var lighting = Lighting.From(scene);
        Assert.Equal(new Vector3(0, 0, 1), lighting.SkyTop);
        Assert.Equal(MathF.Pow(scene.Environment.SkyGround.X, 2.2f), lighting.SkyGround.X, 4);

        scene.Environment.Sky = SkyMode.Physical;
        var shaped = Lighting.From(scene);
        var raw = Lighting.From(scene, rawSky: true);
        Assert.True(shaped.SkyTop.Z > shaped.SkyTop.X);       // a blue sky overhead
        Assert.NotEqual(shaped.SkyTop, raw.SkyTop);           // its light itself, when the frame tonemaps
        Assert.All(new[] { raw.SkyTop, raw.SkyHorizon, raw.SkyGround }, c => Assert.True(float.IsFinite(c.Length()) && c.Length() > 0));
    }

    [Theory]
    [InlineData(Antialiasing.FXAA)]
    [InlineData(Antialiasing.TAA)]
    public void Volumes_AndCameraAntialiasing_SaveWithTheScene(Antialiasing mode)
    {
        var scene = new Scene();
        AddVolume(scene, "Cave", v =>
        {
            (v.IsGlobal, v.Size, v.Priority) = (false, new Vector3(3, 4, 5), 2);
            (v.Exposure.Active, v.Exposure.Mode, v.Exposure.Compensation) = (true, ExposureMode.Automatic, -1.5f);
            (v.Vignette.Active, v.Vignette.Color) = (true, new Vector4(0.2f, 0, 0, 1));
        });
        var eye = new Entity { Name = "Camera" };
        eye.Add(new Camera { Antialiasing = mode });
        scene.Attach(eye, null);

        var loaded = SceneFile.Deserialize(SceneFile.Serialize(scene));
        var volume = loaded.Roots[0].Get<Volume>()!;
        Assert.Equal((false, new Vector3(3, 4, 5), 2f), (volume.IsGlobal, volume.Size, volume.Priority));
        Assert.Equal((true, ExposureMode.Automatic, -1.5f), (volume.Exposure.Active, volume.Exposure.Mode, volume.Exposure.Compensation));
        Assert.Equal((true, new Vector4(0.2f, 0, 0, 1), false), (volume.Vignette.Active, volume.Vignette.Color, volume.Bloom.Active));
        Assert.Equal(mode, loaded.Roots[1].Get<Camera>()!.Antialiasing);
    }

    [Fact]
    public void Inspector_EffectsThatShareFieldNames_DontShareWidgets()
    {
        var editor = new EditorContext();
        new ExtensionHost(editor).LoadBuiltin(typeof(InspectorPanel).Assembly, "Standard");
        var entity = SceneCommands.CreateVolume(editor, global: true);
        var volume = entity.Get<Volume>()!;
        foreach (var effect in new VolumeOverride[] { volume.Exposure, volume.Tonemapping, volume.Bloom, volume.ColorAdjustments, volume.WhiteBalance,
                     volume.Vignette, volume.FilmGrain, volume.AmbientOcclusion, volume.ScreenSpaceReflections })
            effect.Active = true;
        editor.Selection.Select(entity);
        var gui = new FakeGui();
        editor.Panels.Open("geewiz.inspector").OnGui(gui);

        // Bloom, Vignette, Film Grain, Ambient Occlusion and Screen Space Reflections all have an Intensity (Exposure and Tonemapping a Mode):
        // moving one must not move the others, so each needs its own ID.
        Assert.True(gui.ItemIds.Count(id => id.EndsWith("Intensity")) >= 5);
        Assert.Equal(gui.ItemIds.Count, gui.ItemIds.Distinct().Count());
    }

    [Fact]
    public void Inspector_ShowsEachEffect_AndTickingOneIsUndoable()
    {
        var editor = new EditorContext();
        new ExtensionHost(editor).LoadBuiltin(typeof(InspectorPanel).Assembly, "Standard");
        var entity = SceneCommands.CreateVolume(editor, global: true);
        var volume = entity.Get<Volume>()!;
        Assert.True(volume.Tonemapping.Active && volume.Bloom.Active); // a sensible starting look
        editor.Selection.Select(entity);
        var inspector = editor.Panels.Open("geewiz.inspector");
        var gui = new FakeGui();
        inspector.OnGui(gui);
        foreach (var effect in new[] { "Exposure", "Tonemapping", "Bloom", "Color Adjustments", "White Balance", "Vignette", "Film Grain", "Ambient Occlusion" })
            Assert.Contains(effect, gui.Drawn);
        Assert.DoesNotContain("Size", gui.Drawn); // a global volume has no box

        inspector.OnGui(new FakeGui { ToggleSection = { "Vignette" } });
        Assert.True(volume.Vignette.Active);
        editor.Undo.Undo();
        Assert.False(volume.Vignette.Active);
    }
}
