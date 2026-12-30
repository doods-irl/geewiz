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
        Assert.Contains("Fog Density", Draw(panel, "Fog"));
        Assert.DoesNotContain("Fog Start", Draw(panel, "Fog")); // only what applies
        Assert.DoesNotContain("Fog Density", Draw(panel, "Sky")); // and only the page that's chosen

        editor.Undo.Undo();
        Assert.Equal(FogMode.Off, environment.Fog);
    }

    [Fact]
    public void EnvironmentPanel_HasAPageForEachPart_ThatAddsItOrEditsItInPlace()
    {
        var editor = new EditorContext();
        new ExtensionHost(editor).LoadBuiltin(typeof(EnvironmentPanel).Assembly, "Standard");
        foreach (var root in editor.Scenes.Active.Roots.ToList()) editor.Scenes.Active.Detach(root);
        var panel = editor.Panels.Open("geewiz.environment");
        FakeGui On(string page, params string[] click)
        {
            var gui = new FakeGui { Pages = { ["environment"] = page } };
            foreach (var c in click) gui.Click.Add(c);
            panel.OnGui(gui);
            return gui;
        }

        Assert.Equal(["Presets", "Camera", "Sun", "Global Volume", "Weather", "Director", "Sky", "Clouds", "Wind", "Ambient Light", "Fog"], On("Presets").Navs["environment"].Select(i => i.Label));
        Assert.Equal(TextTone.Warning, On("Presets").Navs["environment"][1].Tone);          // no camera yet
        foreach (var (page, add, has) in new (string, string, Func<Scene, bool>)[]
                 {
                     ("Camera", "Add camera", s => s.Active<Camera>().Any()), ("Sun", "Add sun", s => s.Active<Light>().Any()), ("Global Volume", "Add global volume", s => s.Active<Volume>().Any(v => v.IsGlobal)),
                     ("Weather", "Add weather", s => Weather.Of(s) is not null), ("Director", "Add director", s => EnvironmentDirector.Of(s) is not null),
                 })
        {
            Assert.Contains(add, On(page).Drawn);
            On(page, add);
            Assert.True(has(editor.Scenes.Active), page);
            var after = On(page);
            Assert.DoesNotContain(add, after.Drawn);
            Assert.Contains("Select", after.Drawn);
            Assert.True(after.Drawn.Count > 6, $"{page} shows its settings: {string.Join(", ", after.Drawn)}");
            Assert.Equal(TextTone.Normal, after.Navs["environment"].Single(i => i.Label == page).Tone);
        }
    }

    static List<string> Draw(EditorPanel panel, string page)
    {
        var gui = new FakeGui { Pages = { ["environment"] = page } };
        panel.OnGui(gui);
        return gui.Drawn;
    }
}
