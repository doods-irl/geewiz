using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>Storm cells and recorded weather.</summary>
[Collection("Sea")]
public class ProceduralWeatherTests
{
    static readonly WeatherState Calm = new(0, 0.3f, 0.3f, 0, 1);

    [Fact]
    public void ACellRainsUnderItself_NotFarAway_AndTravelsWithTheWind()
    {
        var storms = new StormField(1);
        storms.Step(0.1f, Calm, Vector2.Zero);
        storms.Add(new Vector2(4000, 4000), 1000, strength: 1, life: 1000, age: 0.5f);

        Assert.True(storms.Sample(new Vector2(4000, 4000)).Rain > 0.5f);
        Assert.Equal(0, storms.Sample(new Vector2(9000, 4000)).Rain);
        // It repeats with the tile.
        Assert.Equal(storms.Sample(new Vector2(4000, 4000)).Rain, storms.Sample(new Vector2(4000 + StormField.Tile, 4000)).Rain, 3);

        for (var i = 0; i < 100; i++) storms.Step(1, Calm, new Vector2(20, 0));
        Assert.True(storms.Sample(new Vector2(6000, 4000)).Rain > 0.5f);
        Assert.Equal(0, storms.Sample(new Vector2(4000, 4000)).Rain);
    }

    [Fact]
    public void CellsAreBornInHumidAir_AndDie()
    {
        var storms = new StormField(3);
        storms.Step(1, new WeatherState(1, 1, 1, 0.9f, 1), Vector2.Zero);
        Assert.InRange(storms.Cells, 10, 32);
        for (var i = 0; i < 2000; i++) storms.Step(1, Calm, Vector2.Zero);
        Assert.Equal(0, storms.Cells);
    }

    [Fact]
    public void TheSameSeed_GivesTheSameSky()
    {
        float[] Run()
        {
            var storms = new StormField(7);
            for (var i = 0; i < 50; i++) storms.Step(1, new WeatherState(0.5f, 1, 1, 0.7f, 1), new Vector2(10, 3));
            return [.. Enumerable.Range(0, 200).Select(i => storms.Sample(new Vector2(i * 83, i * 59)).Cover)];
        }
        Assert.Equal(Run(), Run());
    }

    static AirState Air(int stage, float hour, int seed = 1) => new AirModel(seed, stage).At(hour);

    [Fact]
    public void SunnyDays_GrowCumulusFromMidMorning_AndItGoesAtNight()
    {
        // High pressure (stage 0), in summer.
        AirState dawn = Air(0, 4), afternoon = Air(0, 15);
        Assert.False(dawn.Convective);                                   // the ground is colder than the air: nothing rises
        Assert.True(afternoon.Convective);
        Assert.InRange(afternoon.CloudBase, 700, 2000);                  // fair-weather cumulus bases
        Assert.InRange(afternoon.CloudTop - afternoon.CloudBase, 100, 1500); // flattened under the inversion
        Assert.True(afternoon.CloudBase > Air(0, 9).CloudBase);          // bases lift as the day warms and dries
        Assert.Equal(0, afternoon.LayerRain);
    }

    [Fact]
    public void HumidUnstableAfternoons_BuildThunderclouds()
    {
        AirState fair = Air(0, 15), sultry = Air(5, 15);
        Assert.True(sultry.CloudTop > 6000, $"top {sultry.CloudTop}");
        Assert.True(sultry.Energy > 500, $"energy {sultry.Energy}");
        Assert.True(sultry.Energy > fair.Energy * 3);
        Assert.True(sultry.Energy > Air(5, 5).Energy);                   // and less in the night
    }

    [Fact]
    public void AWarmFront_ShowsHighCloudFirst_ThenLower_ThenRain()
    {
        var model = new AirModel(1, 0);
        float firstHigh = -1, firstMiddle = -1, firstRain = -1;
        for (var h = 0f; h < 70; h += 0.5f)
        {
            model.Advance(0.5f);
            var air = model.At(6);
            if (firstHigh < 0 && air.High > 0.5f) firstHigh = h;
            if (firstMiddle < 0 && air.Middle > 0.6f) firstMiddle = h;
            if (firstRain < 0 && air.LayerRain > 0.2f) firstRain = h;
        }
        Assert.True(firstHigh >= 0 && firstHigh < firstMiddle && firstMiddle < firstRain, $"{firstHigh} {firstMiddle} {firstRain}");
    }

    [Fact]
    public void RisingAir_CoolsMoreSlowlyOnceItCondenses()
    {
        Assert.InRange(AirModel.MoistLapse(25, 1000) * 1000, 3.5f, 5);   // warm and wet: much heat given back
        Assert.InRange(AirModel.MoistLapse(-30, 500) * 1000, 8, 9.8f);   // cold and dry: nearly as dry air
    }

    [Fact]
    public void Weather_RunsTheModel_AndTheSkyFollows()
    {
        var scene = new Scene();
        scene.Environment.TimeOfDay = 13;
        var sky = new Entity { Name = "Sky" };
        var weather = new Weather { Preset = WeatherPreset.Storm, HoursPerMinute = 2, Seed = 4 };
        sky.Add(weather);
        scene.Attach(sky, null);

        for (var i = 0; i < 60; i++) weather.Step(1);
        var air = weather.Air!.Value;
        Assert.Equal(15, scene.Environment.TimeOfDay, 0.01f);
        Assert.Equal(air.CloudBase, scene.Environment.CloudBase);
        Assert.Equal(air.High, scene.Environment.CloudHigh);
        Assert.True(scene.Environment.CloudThickness > 3000);
        Assert.NotNull(scene.Environment.CloudDrift);
        Assert.True(weather.Storms!.Cells > 0);
    }
}
