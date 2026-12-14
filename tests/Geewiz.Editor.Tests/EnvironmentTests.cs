using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;
using Geewiz.Editor.Host.Extensions;

namespace Geewiz.Editor.Tests;

public class EnvironmentTests
{
    [Fact]
    public void Environment_SavesWithTheScene_AndOldScenesGetDefaults()
    {
        var scene = new Scene();
        scene.Environment.Fog = FogMode.Linear;
        scene.Environment.SkyTop = new Vector4(1, 0, 0, 1);
        var loaded = SceneFile.Deserialize(SceneFile.Serialize(scene));
        Assert.Equal((FogMode.Linear, new Vector4(1, 0, 0, 1)), (loaded.Environment.Fog, loaded.Environment.SkyTop));

        var old = SceneFile.Deserialize("""{"name":"Old","roots":[]}""");
        Assert.Equal((SkyMode.Gradient, FogMode.Off), (old.Environment.Sky, old.Environment.Fog));
    }

    [Fact]
    public void AmbientLight_ComesFromTheSky_OrOneColour()
    {
        var environment = new EnvironmentSettings { AmbientIntensity = 1 };
        var (sky, ground) = environment.AmbientLight();
        Assert.True(sky.Z > sky.X);              // bluish from above
        Assert.Equal(new Vector3(0.33f, 0.32f, 0.31f), ground);

        environment.Ambient = AmbientMode.Color;
        environment.AmbientColor = new Vector4(0.5f, 0.5f, 0.5f, 1);
        Assert.Equal((new Vector3(0.5f), new Vector3(0.5f)), environment.AmbientLight());
    }

    [Fact]
    public void Lighting_UsesTheScenesAmbient()
    {
        var scene = Scene.CreateDefault("S");
        scene.Environment.Ambient = AmbientMode.Color;
        scene.Environment.AmbientColor = new Vector4(1, 0, 0, 1);
        scene.Environment.AmbientIntensity = 0.5f;
        var lighting = Lighting.From(scene);
        Assert.Equal(new Vector3(0.5f, 0, 0), lighting.Ambient);
        Assert.Equal(new Vector3(0.5f, 0, 0), lighting.AmbientBelow);
    }

    [Theory]
    [InlineData(FogMode.Linear, 10, 0)]
    [InlineData(FogMode.Linear, 45, 0.5f)]
    [InlineData(FogMode.Linear, 200, 1)]
    [InlineData(FogMode.Exponential, 0, 0)]
    public void Fog_ThickensWithDistance(FogMode mode, float distance, float expected)
    {
        var fog = FogView.From(new EnvironmentSettings { Fog = mode, FogStart = 10, FogEnd = 80 })!.Value;
        Assert.Equal(expected, fog.Amount(distance), 3);
        Assert.Null(FogView.From(new EnvironmentSettings()));
    }

    [Fact]
    public void Fog_MatchesTheHorizon_UnlessToldOtherwise()
    {
        var environment = new EnvironmentSettings { Fog = FogMode.Exponential, SkyHorizon = new Vector4(0.1f, 0.2f, 0.3f, 1) };
        Assert.Equal(new Vector3(0.1f, 0.2f, 0.3f), FogView.From(environment)!.Value.Color);
        environment.FogMatchesSky = false;
        environment.FogColor = new Vector4(1, 1, 1, 1);
        Assert.Equal(Vector3.One, FogView.From(environment)!.Value.Color);
    }

    [Fact]
    public void Shaders_GetFogAndTheSkysAmbient_TwoToneWhenTheSceneHasNoCoefficients()
    {
        var glsl = Shaders.FragmentSource(Shaders.Find("Lit")!);
        Assert.Contains("FogAmount(", glsl);
        Assert.Contains("return mix(uAmbientBelow, uAmbient, n.y * 0.5 + 0.5);", glsl);   // the flat model, when the scene has no coefficients
        Assert.Contains("Ambient = AmbientAt(Normal);", glsl);
    }

    [Fact]
    public void Sky_PutsEachSunWhereItsLightComesFrom()
    {
        var scene = new Scene();
        var sun = new Entity { Name = "Sun" };
        sun.Transform.Rotation = new Vector3(-90, 0, 0); // shining straight down
        var light = new Light();
        sun.Add(light);
        scene.Attach(sun, null);

        var sky = SkyView.From(scene, Lighting.From(scene));
        var body = Assert.Single(sky.Bodies);
        Assert.Equal(0, Vector3.Distance(Vector3.UnitY, body.Direction), 4);

        light.ShowInSky = false;
        Assert.Empty(SkyView.From(scene, Lighting.From(scene)).Bodies);
    }

    [Fact]
    public void EnvironmentPanel_EditsTheScene_AndPresetsAreUndoable()
    {
        var editor = new EditorContext();
        new ExtensionHost(editor).LoadBuiltin(typeof(EnvironmentPanel).Assembly, "Standard");
        var panel = editor.Panels.Open("geewiz.environment");
        var gui = new FakeGui { Click = { "Night" } };
        panel.OnGui(gui);

        var environment = editor.Scenes.Active.Environment;
        Assert.Equal(FogMode.ExponentialSquared, environment.Fog);
        Assert.Contains("Fog Density", gui.Drawn.Concat(Draw(panel)));
        Assert.DoesNotContain("Fog Start", Draw(panel)); // only what applies

        editor.Undo.Undo();
        Assert.Equal(FogMode.Off, environment.Fog);
    }

    static List<string> Draw(EditorPanel panel)
    {
        var gui = new FakeGui();
        panel.OnGui(gui);
        return gui.Drawn;
    }
}
