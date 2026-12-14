using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>The flowing water: it keeps its volume, lies still over uneven ground, and runs downhill.</summary>
public class ShallowWaterTests
{
    static ShallowWater Make(float fill = 0)
    {
        var scene = new Scene();
        var entity = new Entity { Name = "Pool" };
        var water = new ShallowWater { Size = new Vector2(24, 12), CellSize = 0.5f, FillLevel = fill };
        entity.Add(water);
        scene.Attach(entity, null);
        return water;
    }

    static void Run(ShallowWater water, float seconds)
    {
        for (var i = 0; i < seconds * 60; i++) water.Step(1f / 60);
    }

    [Fact]
    public void StillWaterOverBumpsAndShores_StaysStill()
    {
        var water = Make(fill: 1);
        water.Restart();
        // A slope, a hump under water and an island, put in after filling: the surface is put back level round each.
        for (var x = -12f; x < 12; x += 0.5f)
        {
            var bed = 0.05f * (x + 12);
            if (MathF.Abs(x) < 1) bed = 1.6f;
            var cells = (From: new Vector3(x, 0, -6), To: new Vector3(x + 0.4f, 0, 5.9f));
            var depth = water.HeightAt(new Vector3(x + 0.2f, 0, 0)) - water.BedAt(new Vector3(x + 0.2f, 0, 0));
            water.SetBed(cells.From, cells.To, bed);
            water.AddWater(new Vector3(x + 0.2f, 0, 0), 0.1f, (MathF.Max(1 - bed, 0) - depth) * 0.25f);
            for (var z = -5.75f; z < 6; z += 0.5f)
                if (MathF.Abs(z - 0.25f) > 0.1f) water.AddWater(new Vector3(x + 0.2f, 0, z), 0.1f, (MathF.Max(1 - bed, 0) - 1) * 0.25f);
        }
        var before = water.Volume;
        Run(water, 5);
        Assert.True(water.FastestFlow < 0.02f, $"{water.FastestFlow}");
        Assert.InRange(water.Volume, before * 0.999f, before * 1.001f);
    }

    [Fact]
    public void ADamBreak_Spreads_KeepsItsVolume_AndSettlesLevel()
    {
        var water = Make();
        water.AddWater(new Vector3(-8, 0, 0), 3, 40);
        var before = water.Volume;
        Run(water, 1);
        Assert.True(water.Contains(new Vector3(-2, 0, 0)));
        Assert.True(water.FlowAt(new Vector3(-3, 0, 0)).X > 0.2f);
        Run(water, 120);
        Assert.InRange(water.Volume, before * 0.998f, before * 1.002f);
        Assert.InRange(water.HeightAt(new Vector3(10, 0, 4)) - water.HeightAt(new Vector3(-10, 0, -4)), -0.025f, 0.025f);
    }

    [Fact]
    public void ItsSurfaceIsHandedToTheRenderer()
    {
        var water = Make(fill: 0.5f);
        var field = water.InstanceLayers().Single().Field;
        var draw = field.Visible(new Frustum(Matrix4x4.CreateOrthographic(100_000, 100_000, -100_000, 100_000)), Vector3.Zero, 0).ToArray().Single();
        Assert.Equal(0.5f, draw.Mesh.Positions[0].Y, 3);
    }

    [Fact]
    public void ItTakesItsBedFromTheTerrain_AndTheSceneFindsItAsWater()
    {
        var scene = new Scene();
        var land = new Entity { Name = "Land" };
        var terrain = new Terrain { Size = new Vector3(40, 10, 40) };
        land.Add(terrain);
        scene.Attach(land, null);
        for (var z = 0; z < terrain.Data.Resolution; z++)
            for (var x = 0; x < terrain.Data.Resolution; x++)
                terrain.SetHeightAtGrid(x, z, 4f * x / (terrain.Data.Resolution - 1));
        var pool = new Entity { Name = "Pool" };
        pool.Transform.Position = new Vector3(0, 2, 0);
        var water = new ShallowWater { Size = new Vector2(20, 20), FillLevel = 0.5f };
        pool.Add(water);
        scene.Attach(pool, null);

        Assert.Equal(terrain.HeightAt(new Vector3(-8.25f, 0, 0.25f)), water.BedAt(new Vector3(-8.25f, 0, 0.25f)), 2);
        var low = new Vector3(-8, 0, 0);
        Assert.Same(water, WaterSurface.At(scene, low));
        Assert.Equal(2.5f, water.HeightAt(low), 2);
        Assert.False(water.Contains(new Vector3(9, 0, 0)));   // up the slope it is dry
    }

    [Fact]
    public void SomethingMovingThroughIt_LeavesAWake_WithoutMakingWater_AndSomethingStillDoesNot()
    {
        var water = Make(fill: 1);
        var scene = water.Entity!.Scene!;
        var boat = new Entity { Name = "Boat" };
        boat.Transform.Position = new Vector3(-8, 1, 0);
        var floater = new Buoyant();
        boat.Add(new Rigidbody());
        boat.Add(floater);
        scene.Attach(boat, null);
        floater.Step(1f / 60);
        Assert.True(floater.Submerged > 0);
        var before = water.Volume;

        for (var i = 0; i < 60; i++) { water.Stir(floater, 1f / 60); water.Step(1f / 60); }
        Assert.True(water.FastestFlow < 0.01f, "still");
        boat.Transform.Position = new Vector3(0, 1, 0);       // put somewhere else
        water.Stir(floater, 1f / 60);
        water.Step(1f / 60);
        Assert.True(water.FastestFlow < 0.01f, "teleported");

        for (var i = 0; i < 120; i++)
        {
            boat.Transform.Position += new Vector3(3f / 60, 0, 0);
            water.Stir(floater, 1f / 60);
            water.Step(1f / 60);
        }
        Assert.True(water.FoamAt(new Vector3(4, 0, 0)) > 0.1f, $"{water.FoamAt(new Vector3(4, 0, 0))}");
        Assert.True(water.FastestFlow > 0.3f);
        Assert.InRange(water.Volume, before * 0.999f, before * 1.001f);
    }

    [Fact]
    public void BesideTheSea_ItStartsLevelWithIt_AndFollowsIt()
    {
        var scene = new Scene();
        var ocean = new Entity { Name = "Sea" };
        var sea = new Water();
        ocean.Transform.Position = new Vector3(0, 1, 0);
        ocean.Add(sea);
        scene.Attach(ocean, null);
        var entity = new Entity { Name = "Pool" };
        var water = new ShallowWater { Size = new Vector2(12, 12) };
        entity.Add(water);
        scene.Attach(entity, null);

        Assert.Equal(1f, water.HeightAt(Vector3.Zero), 3);
        ocean.Transform.Position = new Vector3(0, 2, 0);
        Run(water, 90);
        Assert.InRange(water.HeightAt(Vector3.Zero), 1.85f, 2.15f);
    }

    [Fact]
    public void OpenEdges_LetItRunOff_AndASpringFeedsIt()
    {
        var water = Make(fill: 0.5f);
        water.OpenEdges = true;
        var full = water.Volume;
        Run(water, 20);
        Assert.True(water.Volume < full * 0.5f, $"{water.Volume} of {full}");

        var fed = Make();
        fed.Spring = 2;
        Run(fed, 5);
        Assert.InRange(fed.Volume, 9.5f, 10.5f);
    }
}
