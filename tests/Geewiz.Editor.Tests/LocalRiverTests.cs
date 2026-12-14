using System.Numerics;

namespace Geewiz.Editor.Tests;

public class LocalRiverTests
{
    static (Scene scene, River river, ShallowWater water) Reach(bool rock = true)
    {
        var scene = new Scene { Name = "Reach" };
        void Add(params Component[] components)
        {
            var e = new Entity { Name = "Object" };
            foreach (var component in components) e.Add(component);
            scene.Attach(e, null);
        }
        var river = new River { Width = 9, Depth = 1, Speed = 2.4f };
        Add(new Spline { Points = [new(0,0,-20), new(0,0,20)] }, river);
        if (rock)
        {
            var rocks = new PaintedInstances();
            rocks.Items.Add(new(0, Vector3.Zero, Quaternion.Identity, 3));
            Add(rocks);
        }
        var water = new ShallowWater { Size = new(16,20), CellSize = .4f, JoinRiver = true,
            SettlingSpeed = .06f, BackgroundSilt = .008f };
        Add(water);
        water.Step(0);
        return (scene, river, water);
    }

    static void Run(ShallowWater w, int frames)
    {
        for (int i = 0; i < frames; i++) w.Step(1f/60);
    }

    [Fact]
    public void ObstacleRaisesAnUpstreamWaveAndSplitsTheCurrent()
    {
        var (_, river, w) = Reach();
        Assert.True(w.RiverConnected);
        float start = w.Volume;
        Run(w, 240);
        Assert.False(w.Contains(default));
        Assert.False(river.Contains(default));
        Assert.True(w.HeightAt(new(0,0,-2)) > w.HeightAt(new(0,0,2)) + .03f);
        Assert.True(w.FlowAt(new(-1,0,-1.6f)).X < -.05f);
        Assert.True(w.FlowAt(new(1,0,-1.6f)).X > .05f);
        Assert.True(w.FlowAt(new(.55f,0,2.3f)).Z < 0); // recirculating eddy
        Assert.True(w.FlowAt(new(0,0,2)).Z < w.FlowAt(new(2,0,2)).Z);
        Assert.True(w.FoamAt(new(1.6f,0,1)) > .01f);
        Assert.Equal(w.FlowAt(new(2,0,0)), river.FlowAt(new(2,0,0)));
        Assert.InRange(Math.Abs(w.Volume - start - w.BoundaryVolume), 0, .002);
        Assert.InRange(w.FastestFlow, 1, 12);
    }

    [Fact]
    public void SedimentEntersSettlesInTheLeeAndBalancesAtTheOutlet()
    {
        var (_, _, w) = Reach();
        Run(w, 540);
        Assert.True(w.SedimentIn > 0 && w.SedimentOut > 0);
        Assert.True(w.DepositedVolume > 0);
        Assert.True(w.DepositAt(new(0,0,2.3f)) > w.DepositAt(new(2.5f,0,2.3f)));
        Assert.InRange(Math.Abs(w.SedimentIn - w.SedimentOut - w.SuspendedVolume - w.DepositedVolume), 0, .0001);
    }

    [Fact]
    public void WaterSpreadsOntoTheBankAndKeepsMovingAfterTheSourceStops()
    {
        var (_, river, w) = Reach(false);
        var bank = new Vector3(5.4f,0,0);
        Assert.False(w.Contains(bank));
        w.AddWater(new(3.4f,0,0), 1.2f, 5);
        Run(w, 55);
        Assert.True(w.Contains(bank));
        Assert.True(w.FlowAt(bank).X > .05f);
        Assert.Equal(w.DepthAt(bank), river.DepthAt(bank));
        float before = w.DepthAt(bank);
        Run(w, 80);
        Assert.True(w.DepthAt(bank) < before);
    }

    [Fact]
    public void LinkingIsOptionalAndRuntimeStateDoesNotSerialize()
    {
        var (scene, river, w) = Reach();
        Run(w, 10);
        Assert.Equal("River", w.InstanceLayers().Single().Settings.Shader);
        Assert.True(river.InstanceLayers().Single().Settings.Properties.ContainsKey("LocalRect"));
        var copy = SceneFile.Deserialize(SceneFile.Serialize(scene)).Active<ShallowWater>().Single();
        Assert.True(copy.JoinRiver);
        Assert.Equal(0, copy.SedimentIn);
        w.Enabled = false;
        Assert.False(river.InstanceLayers().Single().Settings.Properties.ContainsKey("LocalRect"));
        w.Enabled = true;
        w.JoinRiver = false;
        w.Restart();
        Assert.False(w.RiverConnected);
        Assert.Equal("Flood", w.InstanceLayers().Single().Settings.Shader);
    }

    [Fact]
    public void OnlyBakedFramesPlayAndUndoRestoresUnbakedState()
    {
        var (scene, river, w) = Reach(false);
        w.Restart();
        ShallowWater.StepAll(scene, .5f);
        Assert.False(w.RiverConnected);
        var changes = RiverBake.Build(scene);
        Assert.Null(w.BakedFlow);
        changes.Apply();
        Assert.NotNull(river.BakedChannel);
        Assert.NotNull(w.BakedFlow);
        var copy = SceneFile.Copy(scene);
        var patch = copy.Active<ShallowWater>().Single();
        var channel = copy.Active<River>().Single();
        patch.Spring = 1000;
        ShallowWater.StepAll(copy, 1);
        Assert.True(patch.RiverConnected);
        Assert.True(channel.FlowAt(default).Z > 0);
        Assert.Equal(0, patch.BoundaryVolume);
        Assert.Equal(0, patch.SedimentIn);
        patch.Preview(5);
        float level = patch.Volume;
        ShallowWater.StepAll(copy, 60);
        float held = patch.Volume;
        ShallowWater.StepAll(copy, 60);
        Assert.Equal(held, patch.Volume);
        patch.Preview(5);
        Assert.Equal(level, patch.Volume);
        changes.Apply(false);
        Assert.Null(w.BakedFlow);
        Assert.Null(river.BakedChannel);
    }

    [Fact]
    public void ScrubbingTheBakedPulseShowsWaterArrivingAndReceding()
    {
        var (scene, _, w) = Reach(false);
        w.FloodRise = 1;
        RiverBake.Build(scene).Apply();
        w.Preview(0);
        float initial = w.Volume;
        w.Preview(2.5f);
        float peak = w.Volume;
        w.Preview(5.9f);
        Assert.True(peak > initial + 1 && w.Volume < peak);
        w.Preview(2.5f);
        Assert.Equal(peak, w.Volume);
    }

    [Fact]
    public void BakingLeavesTerrainAloneUntilTheArtistStampsIt()
    {
        var (scene, _, w) = Reach();
        var land = new Terrain { Size = new(24,10,24), Resolution = 65 };
        var entity = new Entity { Name = "Terrain" };
        entity.Add(land);
        scene.Attach(entity,null);
        int version = land.HeightVersion;
        var before = land.Capture();
        var bake = RiverBake.Build(scene);
        bake.Apply();
        Assert.Equal(version, land.HeightVersion);
        Assert.True(w.StampDeposits(land, 100));
        Assert.True(land.HeightVersion > version);
        Assert.True(land.HeightAtLocal(0,-2) > 0);
        land.Restore(before);
        Assert.Equal(0, land.HeightAtLocal(0,-2));
    }

    [Fact]
    public void RegionalBakeCommitsAndUndoesErosionSeparately()
    {
        var scene = new Scene { Name = "Basin" };
        var e = new Entity { Name = "Hill" };
        var land = new Terrain { Resolution = 65, Size = new(64,30,64) };
        for (int z = 0; z < 65; z++)
        for (int x = 0; x < 65; x++) land.SetHeightAtGrid(x,z,23-z*.3f);
        land.Refresh();
        var basin = new Watershed { UpdateTerrain = true, RainMmPerHour = 600, TimeScale = 240, UseWeather = false };
        e.Add(land);
        e.Add(basin);
        scene.Attach(e,null);
        int original = land.Data.GetHeight(32,32);
        var result = RiverBake.Build(scene);
        result.Apply();
        Assert.Equal(original, land.Data.GetHeight(32,32));
        Assert.NotNull(basin.BakedRunoff);
        Assert.Equal(0, basin.RainVolume);
        result.ApplyErosion();
        Assert.True(land.Data.GetHeight(32,32) < original);
        result.ApplyErosion(false);
        Assert.Equal(original, land.Data.GetHeight(32,32));
        result.Apply(false);
        Assert.Null(basin.BakedRunoff);
    }
}
