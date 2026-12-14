using System.Numerics;

namespace Geewiz.Editor.Tests;

public class WatershedTests
{
    // A gentle lower reach forces sediment to settle before the outlet.
    static float Height(int x, int z) => 2 + Math.Max(56 - z, 0) * .25f
        + Math.Min(8, 64 - z) * .01f + Math.Abs(x - 32) * .15f;

    static (Scene, Terrain, Watershed, River) Valley()
    {
        var scene = new Scene { Name = "Valley" };
        var ground = new Entity { Name = "Land" };
        var terrain = new Terrain { Resolution = 65, Size = new(64, 30, 64) };
        for (int z = 0; z <= 64; z++)
        for (int x = 0; x <= 64; x++)
            terrain.SetHeightAtGrid(x, z, Height(x, z));
        terrain.Refresh();
        var basin = new Watershed { UseWeather = false, RainMmPerHour = 120, TimeScale = 120, UpdateTerrain = false };
        ground.Add(terrain);
        ground.Add(basin);
        scene.Attach(ground, null);
        var channel = new Entity { Name = "River" };
        var river = new River { Width = 2, Depth = 1, Speed = 1 };
        channel.Add(new Spline { Points = [new(0, 18, -32), new(0, 2, 32)] });
        channel.Add(river);
        scene.Attach(channel, null);
        return (scene, terrain, basin, river);
    }

    [Fact]
    public void RainAndSedimentBalanceThroughAnHourOfRunoff()
    {
        var (_, terrain, w, river) = Valley();
        int version = terrain.HeightVersion;
        w.Advance(30);
        Assert.Equal(64 * 64 * .12, w.RainVolume, 6);
        Assert.Equal(w.RainVolume, w.SurfaceVolume + w.SoilVolume + w.OutletVolume, 6);
        Assert.Equal(w.Eroded, w.Suspended + w.Exported + w.Deposited, 6);
        Assert.True(w.SoilVolume > 0);
        Assert.True(w.OutletFlow > 0);
        Assert.True(w.Exported > 0);
        Assert.True(w.Deposited > 0);
        Assert.Equal(version, terrain.HeightVersion);
        Assert.True(river.CurrentSpeed > river.Speed && river.SedimentFraction > 0);
        Assert.True(river.FlowAt(new Vector3(0, 10, 0)).Length() > river.Speed);
        float peak = river.RunoffDischarge;
        w.RainMmPerHour = 0;
        w.Advance(30);
        Assert.True(river.RunoffDischarge < peak);
        w.Enabled = false;
        Assert.Equal(river.Speed, river.CurrentSpeed);
    }

    [Fact]
    public void StormFieldFeedsTheGridAndFrameSplittingDoesNotChangeTheResult()
    {
        var (scene, _, a, _) = Valley();
        a.UseWeather = true;
        a.Advance(1);
        Assert.Equal(0, a.RainVolume);
        scene.Environment.Storms = new StormField(5) { SteadyRain = .5f };
        var (_, _, b, _) = Valley();
        b.RainMmPerHour = 60;
        for (int i = 0; i < 240; i++) a.Advance(1f / 60);
        b.Advance(4);
        Assert.True(a.RainVolume > 0);
        Assert.Equal(a.RainVolume, b.RainVolume, 7);
        Assert.Equal(a.OutletVolume, b.OutletVolume, 7);
        Assert.Equal(a.Map!.Pixels, b.Map!.Pixels);
    }

    [Fact]
    public void FlatGroundDrainsWithoutArtificialPoolsOrScour()
    {
        var (_, terrain, w, _) = Valley();
        for (int z = 0; z <= 64; z++)
        for (int x = 0; x <= 64; x++) terrain.SetHeightAtGrid(x, z, 5);
        terrain.Refresh();
        w.SoilCapacityMm = 0;
        w.Advance(1);
        w.RainMmPerHour = 0;
        w.Advance(60);
        Assert.Equal(0, w.Eroded);
        Assert.Equal(w.RainVolume, w.OutletVolume, 6);
    }

    [Fact]
    public void RainFallsOnlyUnderTheStorm()
    {
        var (scene, terrain, w, _) = Valley();
        terrain.Size = new(1000, 30, 1000);
        w.UseWeather = true;
        var storms = new StormField(3);
        storms.Add(new(250, 0), 120, 1, 500, .5f);
        scene.Environment.Storms = storms;
        w.Advance(.25f);
        var pixels = w.Map!.Pixels;
        Assert.True(pixels[(32 * 65 + 48) * 4] > 0);
        Assert.Equal(0, pixels[(32 * 65 + 16) * 4]);
    }

    [Fact]
    public void HeightEditsAreBatchedBoundedAndFeedBackIntoTheSolver()
    {
        var (_, terrain, w, _) = Valley();
        int version = terrain.HeightVersion;
        w.UpdateTerrain = true;
        w.MaxBedChange = .01f;
        w.Advance(1.75f);
        Assert.Equal(version, terrain.HeightVersion);
        w.Advance(28.25f);
        Assert.True(terrain.HeightVersion > version);
        Assert.Equal(w.RainVolume, w.SurfaceVolume + w.SoilVolume + w.OutletVolume, 6);
        Assert.Equal(w.Eroded, w.Suspended + w.Exported + w.Deposited, 6);
        for (int z = 0; z <= 64; z++)
        for (int x = 0; x <= 64; x++)
            Assert.InRange(Math.Abs(terrain.HeightAtLocal(x-32,z-32) - Height(x, z)), 0, .011f);
    }

    [Fact]
    public void OnlyConfigurationRoundTripsAndMovingARiverDisconnectsItsGauge()
    {
        var (scene, _, w, river) = Valley();
        w.Advance(10);
        Assert.True(river.RunoffDischarge > 0);
        river.Entity!.Transform.Position = new(500, 0, 0);
        w.Advance(.25f);
        Assert.Equal(0, w.ConnectedRivers);
        Assert.Equal(0, river.RunoffDischarge);
        var copy = SceneFile.Deserialize(SceneFile.Serialize(scene)).Active<Watershed>().Single();
        Assert.False(copy.UseWeather);
        Assert.Equal(120, copy.RainMmPerHour);
        Assert.Null(copy.Map);
        Assert.Equal(0, copy.RainVolume);
    }
}
