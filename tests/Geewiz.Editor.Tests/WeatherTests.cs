namespace Geewiz.Editor.Tests;

/// <summary>Weather presets, the change between them, and wetness.</summary>
[Collection("Sea")]
public class WeatherTests
{
    static (Scene Scene, Weather Weather) Make()
    {
        var scene = new Scene();
        var weather = new Weather { Procedural = false, TransitionSeconds = 10 };
        var entity = new Entity { Name = "Weather" };
        entity.Add(weather);
        scene.Attach(entity, null);
        return (scene, weather);
    }

    static void Run(Weather weather, float seconds)
    {
        for (var i = 0; i < seconds * 10; i++) weather.Step(0.1f);
    }

    [Fact]
    public void APreset_IsEasedInto_AndSetsTheSceneUp()
    {
        var (scene, weather) = Make();
        Run(weather, 1);
        Assert.Equal(0.25f, scene.Environment.WindStrength);
        weather.Preset = WeatherPreset.Storm;
        Run(weather, 5);
        Assert.InRange(scene.Environment.WindStrength, 0.7f, 1.2f);   // half way
        Run(weather, 6);
        Assert.Equal(1.6f, scene.Environment.WindStrength, 3);
        Assert.Equal(0.95f, scene.Environment.CloudCoverage, 3);
    }

    [Fact]
    public void RainWets_AndItDriesAfterwards()
    {
        var (_, weather) = Make();
        weather.Preset = WeatherPreset.Rain;
        Run(weather, 60);
        var wet = weather.Wetness;
        Assert.InRange(wet, 0.75f, 0.9f);
        weather.Preset = WeatherPreset.Clear;
        Run(weather, 300);
        Assert.InRange(weather.Wetness, 0, wet * 0.15f);
    }

    [Fact]
    public void ChangingWeather_IsTheSameForTheSameSeed_AndSavesAndLoads()
    {
        List<WeatherPreset> Sequence(int seed)
        {
            var (_, weather) = Make();
            (weather.Changing, weather.HoldSeconds, weather.Seed) = (true, 1, seed);
            var seen = new List<WeatherPreset>();
            for (var i = 0; i < 20; i++) { Run(weather, 1.1f); seen.Add(weather.Preset); }
            return seen;
        }
        Assert.Equal(Sequence(4), Sequence(4));
        Assert.True(Sequence(4).Distinct().Count() > 1);

        var (scene, original) = Make();
        original.Preset = WeatherPreset.Overcast;
        Assert.Equal(WeatherPreset.Overcast, SceneFile.Deserialize(SceneFile.Serialize(scene)).Active<Weather>().Single().Preset);
    }

    [Fact]
    public void RainEndsAtTheSurfaceOfWater()
    {
        var scene = new Scene();
        var sea = new Entity { Name = "Sea" };
        sea.Add(new Water { Infinite = true, WaveHeight = 0 });
        scene.Attach(sea, null);
        var cloud = new Entity { Name = "Cloud" };
        cloud.Transform.Position = new System.Numerics.Vector3(0, -3, 0); // under the surface: every drop is born wet
        var drops = new ParticleSystem();
        drops.ApplyPreset(ParticlePreset.Rain);
        cloud.Add(drops);
        scene.Attach(cloud, null);
        Assert.True(drops.DiesInWater);
        drops.Play();

        for (var i = 0; i < 30; i++) drops.Simulate(0.05f);
        var wet = drops.ParticleCount;
        drops.DiesInWater = false;
        for (var i = 0; i < 30; i++) drops.Simulate(0.05f);
        Assert.True(wet < drops.ParticleCount / 5, $"{wet} under water against {drops.ParticleCount}");
    }
}
