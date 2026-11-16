using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;
using Geewiz.Editor.Host.Extensions;

namespace Geewiz.Editor.Tests;

/// <summary>Volumetric fog: the volume effect, its blending, its setting and what it needs from the renderer.</summary>
public class VolumetricFogTests
{
    static readonly Matrix4x4 View = Matrix4x4.CreateLookAt(new Vector3(0, 2, 8), Vector3.Zero, Vector3.UnitY)
        * Matrix4x4.CreatePerspectiveFieldOfView(1, 1.5f, 0.1f, 100);

    static Volume AddVolume(Scene scene, Action<Volume> setup, Vector3 position = default)
    {
        var entity = new Entity { Name = "Volume" };
        entity.Transform.Position = position;
        var volume = new Volume();
        setup(volume);
        entity.Add(volume);
        scene.Attach(entity, null);
        return volume;
    }

    [Fact]
    public void Fog_IsOffByDefault_AndNeedsThePostPassWhenOn()
    {
        Assert.False(new VolumetricFogOverride().Active);
        Assert.True(PostSettings.Blend(new Scene(), Vector3.Zero).IsNeutral);

        var scene = new Scene();
        AddVolume(scene, v => v.VolumetricFog.Active = true);
        var settings = PostSettings.Blend(scene, Vector3.Zero);
        Assert.False(settings.IsNeutral); // the frame is drawn as light and finished
        Assert.Equal(0.012f, settings.FogDensity);

        var off = new Scene();
        AddVolume(off, v => v.VolumetricFog.Density = 0.5f); // not active: ignored
        Assert.Equal(0f, PostSettings.Blend(off, Vector3.Zero).FogDensity);
        var zero = new Scene();
        AddVolume(zero, v => (v.VolumetricFog.Active, v.VolumetricFog.Density) = (true, 0));
        Assert.True(PostSettings.Blend(zero, Vector3.Zero).IsNeutral); // active but no fog: nothing to do
    }

    [Fact]
    public void Settings_ArriveInTheBlend_ClampedToWhatTheShaderCanDo()
    {
        var scene = new Scene();
        AddVolume(scene, v =>
        {
            (v.VolumetricFog.Active, v.VolumetricFog.Density, v.VolumetricFog.Anisotropy, v.VolumetricFog.Intensity) = (true, 0.07f, 0.5f, 2f);
            (v.VolumetricFog.MaxDistance, v.VolumetricFog.BaseHeight, v.VolumetricFog.HeightFalloff, v.VolumetricFog.Ambient) = (60f, 3f, 0.2f, 0.9f);
            (v.VolumetricFog.Tint, v.VolumetricFog.LocalLights) = (new Vector4(1, 0.8f, 0.6f, 1), false);
        });
        var s = PostSettings.Blend(scene, Vector3.Zero);
        Assert.Equal((0.07f, 0.5f, 2f, 60f), (s.FogDensity, s.FogAnisotropy, s.FogIntensity, s.FogMaxDistance));
        Assert.Equal((3f, 0.2f, 0.9f, false), (s.FogBaseHeight, s.FogHeightFalloff, s.FogAmbient, s.FogLocalLights));
        Assert.Equal(new Vector4(1, 0.8f, 0.6f, 1), s.FogTint);

        var wild = new Scene();
        AddVolume(wild, v => (v.VolumetricFog.Active, v.VolumetricFog.Density, v.VolumetricFog.Anisotropy, v.VolumetricFog.MaxDistance, v.VolumetricFog.Intensity)
            = (true, 99, 5, 1e9f, -4));
        var clamped = PostSettings.Blend(wild, Vector3.Zero);
        Assert.Equal(2f, clamped.FogDensity);
        Assert.Equal(0.95f, clamped.FogAnisotropy); // 1 would be all in one direction: a division by zero in the phase function
        Assert.Equal(2000f, clamped.FogMaxDistance);
        Assert.Equal(0f, clamped.FogIntensity);
    }

    [Fact]
    public void ALocalFogVolume_FadesInAroundItsBox_LikeOtherEffects()
    {
        var scene = new Scene();
        AddVolume(scene, v =>
        {
            (v.IsGlobal, v.Size, v.BlendDistance) = (false, new Vector3(10, 10, 10), 4);
            (v.VolumetricFog.Active, v.VolumetricFog.Density) = (true, 0.1f);
        }, new Vector3(20, 0, 0));
        Assert.Equal(0.1f, PostSettings.Blend(scene, new Vector3(20, 0, 0)).FogDensity, 4); // inside
        Assert.Equal(0.05f, PostSettings.Blend(scene, new Vector3(27, 0, 0)).FogDensity, 4); // half way through the fade
        Assert.Equal(0f, PostSettings.Blend(scene, new Vector3(40, 0, 0)).FogDensity);      // far away
    }

    [Fact]
    public void FogQuality_SetsTheStepsPerRay_AndIsSavedWithTheGraphicsSettings()
    {
        var settings = new GraphicsSettings();
        Assert.Equal(40, settings.FogSteps);
        settings.FogQuality = FogQuality.Low;
        Assert.Equal(24, settings.FogSteps);
        settings.FogQuality = FogQuality.High;
        Assert.Equal(64, settings.FogSteps);

        var copy = new GraphicsSettings();
        copy.CopyFrom(settings);
        Assert.Equal(FogQuality.High, copy.FogQuality);
        Assert.Equal(FogQuality.High, settings.Clone().FogQuality);
        Assert.Equal(40, new GraphicsSettings().FogSteps);
    }

    [Fact]
    public void Volumes_SaveAndLoad_TheirFog()
    {
        var scene = new Scene { Name = "Fog" };
        var volume = AddVolume(scene, v =>
        {
            (v.VolumetricFog.Active, v.VolumetricFog.Density, v.VolumetricFog.Anisotropy, v.VolumetricFog.HeightFalloff) = (true, 0.05f, -0.3f, 0.4f);
            (v.VolumetricFog.Tint, v.VolumetricFog.LocalLights) = (new Vector4(0.5f, 0.6f, 0.7f, 1), false);
        });
        var loaded = SceneFile.Deserialize(SceneFile.Serialize(scene)).All().Single().Get<Volume>()!.VolumetricFog;
        Assert.True(loaded.Active);
        Assert.Equal((0.05f, -0.3f, 0.4f, false), (loaded.Density, loaded.Anisotropy, loaded.HeightFalloff, loaded.LocalLights));
        Assert.Equal(volume.VolumetricFog.Tint, loaded.Tint);
    }

    [Fact]
    public void TheRenderer_HandsTheFogToTheGpu_AndDrawsTheFrameAsLight()
    {
        var scene = new Scene { Name = "Haze" };
        var cube = new Entity { Name = "Cube" };
        cube.Add(new MeshRenderer());
        scene.Attach(cube, null);
        AddVolume(scene, v => (v.VolumetricFog.Active, v.VolumetricFog.Density, v.VolumetricFog.MaxDistance) = (true, 0.04f, 50));

        var context = new RecordingContext();
        SceneRenderer.Render(context, scene, new SceneView(View, new Vector4(0, 0, 0, 1)));
        Assert.NotNull(context.Post);
        Assert.Equal(0.04f, context.Post!.FogDensity);
        Assert.Equal(50f, context.Post.FogMaxDistance);
        Assert.True(context.PostView.Hdr);
    }

    [Fact]
    public void Terrain_CountsAsSolid_SoFogAndAmbientOcclusionSeeTheGround()
    {
        var scene = new Scene { Name = "Land" };
        var land = new Entity { Name = "Terrain" };
        land.Add(new Terrain { Resolution = 65, Size = new Vector3(64, 10, 64) });
        scene.Attach(land, null);
        AddVolume(scene, v => (v.VolumetricFog.Active, v.AmbientOcclusion.Active) = (true, true));

        var solids = new List<OutlineObject>();
        var next = 1;
        TerrainRenderer.AddSolids(solids, scene, new Vector3(0, 20, 40), ref next);
        Assert.Equal(4, solids.Count); // 2 × 2 chunks
        Assert.All(solids, s => Assert.Equal(0f, s.Strength)); // they hide things; they get no ink lines
        Assert.Equal(2, next);
    }

    [Fact]
    public void Inspector_OffersVolumetricFog_WithItsSettings_Undoably()
    {
        var editor = new EditorContext();
        new ExtensionHost(editor).LoadBuiltin(typeof(InspectorPanel).Assembly, "Standard");
        var entity = SceneCommands.CreateVolume(editor, global: true);
        var volume = entity.Get<Volume>()!;
        editor.Selection.Select(entity);
        var inspector = editor.Panels.Open("geewiz.inspector");
        var gui = new FakeGui();
        inspector.OnGui(gui);
        Assert.Contains("Volumetric Fog", gui.Drawn);

        inspector.OnGui(new FakeGui { ToggleSection = { "Volumetric Fog" } });
        Assert.True(volume.VolumetricFog.Active);
        var open = new FakeGui();
        inspector.OnGui(open);
        var names = open.Drawn.Select(d => d.Replace(" ", "")).ToList();
        foreach (var field in new[] { "Density", "Anisotropy", "MaxDistance", "BaseHeight", "HeightFalloff", "Ambient", "Tint", "LocalLights" })
            Assert.Contains(field, names);
        Assert.Equal(open.ItemIds.Count, open.ItemIds.Distinct().Count()); // shares field names (Intensity) with other effects

        editor.Undo.Undo();
        Assert.False(volume.VolumetricFog.Active);
    }
}
