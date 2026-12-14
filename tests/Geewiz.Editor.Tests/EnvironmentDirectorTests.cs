namespace Geewiz.Editor.Tests;

/// <summary>The Environment Director: presets, blending between them, and handing the weather its part.</summary>
public class EnvironmentDirectorTests
{
    static (Scene Scene, EnvironmentDirector Director) Make(string preset, bool withWeather = false)
    {
        var scene = new Scene();
        var entity = new Entity { Name = "Director" };
        var director = new EnvironmentDirector { Preset = preset, TransitionSeconds = 10 };
        entity.Add(director);
        if (withWeather) entity.Add(new Weather { Procedural = false });
        scene.Attach(entity, null);
        return (scene, director);
    }

    [Fact]
    public void ThePresetsAreThere_ByNameWhateverTheCase_AndRoundTripAsFiles()
    {
        Assert.Equal(7, EnvironmentPreset.BuiltIn.Length);
        Assert.Equal("Golden Hour", EnvironmentPreset.Find("golden hour")!.Name);
        Assert.Null(EnvironmentPreset.Find("Somewhere Else"));
        var mist = EnvironmentPreset.Find("Coastal Mist")!;
        Assert.Equal(mist with { Name = mist.Name }, EnvironmentPreset.Parse(mist.ToJson()));
    }

    [Fact]
    public void APresetSetsTheScene_AndOnlyThePartsItIsInChargeOf()
    {
        var (scene, director) = Make("Heavy Rainfall");
        scene.Environment.TimeOfDay = 7;
        director.ControlTimeOfDay = false;
        director.ApplyNow();
        var e = scene.Environment;
        Assert.Equal(7, e.TimeOfDay);                        // left alone
        Assert.True(e.Clouds);
        Assert.Equal(1, e.CloudCoverage);
        Assert.Equal(1, e.CloudLayering);
        Assert.Equal(FogMode.Exponential, e.Fog);            // its mist
        Assert.Equal(1.1f, e.WindStrength, 3);               // no Weather: the wind is set directly

        director.Preset = "Clear Summer Afternoon";
        director.ApplyNow();
        Assert.Equal(FogMode.Off, e.Fog);                    // the mist it made goes again
    }

    [Fact]
    public void AChangeOfPreset_BlendsOverTheTransition_TheTimeTheShortWayRound()
    {
        var (scene, director) = Make("Moonlit Night");          // 23.5 h
        director.Step(0.1f);
        Assert.Equal(23.5f, scene.Environment.TimeOfDay, 3);
        director.Play("Coastal Mist", 4);                       // 9.5 h: forwards through midnight is 10 hours, backwards 14
        for (var i = 0; i < 20; i++) director.Step(0.1f);      // halfway
        Assert.InRange(director.Progress, 0.49f, 0.51f);
        Assert.InRange(scene.Environment.TimeOfDay, 4f, 5f);   // 23.5 + 5 = 28.5, i.e. 4.5 (not 16.5)
        var halfway = scene.Environment.CloudLayering;
        Assert.InRange(halfway, 0.3f, 0.7f);
        for (var i = 0; i < 30; i++) director.Step(0.1f);
        Assert.Equal(1, director.Progress);
        Assert.Equal(9.5f, scene.Environment.TimeOfDay, 3);
        Assert.Equal(1, scene.Environment.CloudLayering);
    }

    [Fact]
    public void WithAWeather_ItSaysTheRainAndWind_AndTheWeatherFollows()
    {
        var (scene, director) = Make("Heavy Rainfall", withWeather: true);
        var weather = Weather.Of(scene)!;
        director.Step(0.1f);
        Assert.Equal(1, weather.Override!.Value.Rain);
        weather.Step(0.1f);
        Assert.Equal(1, weather.Now.Rain);
        Assert.Equal(1, scene.Environment.CloudCoverage);
    }
}
