using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>Wakes: what a moving hull does to still water.</summary>
[Collection("Sea")]
public class WakeTests
{
    const float Dt = 1f / 60;

    static (Water Water, List<Buoyant> Hulls) Pond()
    {
        var scene = new Scene();
        var water = new Water { Infinite = true, WaveHeight = 0, UseWind = false };
        var sea = new Entity { Name = "Sea" };
        sea.Add(water);
        scene.Attach(sea, null);
        var boat = new Entity { Name = "Boat" };
        boat.Transform.Position = new Vector3(0, 0.2f, 0);
        boat.Transform.Scale = new Vector3(2, 1, 4);
        var hull = new Buoyant();
        boat.Add(hull);
        scene.Attach(boat, null);
        return (water, [hull]);
    }

    static void Drive(Water water, List<Buoyant> hulls, float speed, float seconds)
    {
        for (var i = 0; i < seconds / Dt; i++)
        {
            hulls[0].Entity!.Transform.Position += new Vector3(0, 0, speed * Dt);
            water.StepWake(hulls, Dt);
        }
    }

    static float Most(Water water, float z0, float z1, Func<(float Height, float Foam), float> read)
    {
        var most = 0f;
        for (var z = z0; z <= z1; z += 0.4f)
            for (var x = -8f; x <= 8; x += 0.4f) most = MathF.Max(most, read(water.Wake!.At(x, z)));
        return most;
    }

    [Fact]
    public void AStillHull_LeavesNothing()
    {
        var (water, hulls) = Pond();
        Drive(water, hulls, 0, 2);
        Assert.False(water.Wake!.Active);
        Assert.False(water.InstanceLayers().Single().Settings.Textures.ContainsKey("WakeMap"));
    }

    [Fact]
    public void AMovingHull_LeavesRingsAndFoam_ThatDieAwayAfterItStops()
    {
        var (water, hulls) = Pond();
        Drive(water, hulls, 6, 4);
        Assert.InRange(Most(water, 0, 30, w => MathF.Abs(w.Height)), 0.03f, 0.6f);
        Assert.True(Most(water, 5, 20, w => w.Foam) > 0.2f);
        Assert.True(water.InstanceLayers().Single().Settings.Textures.ContainsKey("WakeMap"));
        Assert.Contains(Enumerable.Range(0, 200), i => MathF.Abs(water.HeightAt(new Vector3(3, 0, i * 0.15f))) > 0.01f);

        Drive(water, hulls, 0, 5);
        Assert.True(Most(water, 5, 20, w => w.Foam) > 0.05f);       // the foam outlasts the hull's passing
        Drive(water, hulls, 0, 60);
        Assert.False(water.Wake!.Active);
    }

    [Fact]
    public void ATeleport_MakesNoWake_AndWakesCanBeTurnedOff()
    {
        var (water, hulls) = Pond();
        water.StepWake(hulls, Dt);
        hulls[0].Entity!.Transform.Position += new Vector3(0, 0, 40);
        water.StepWake(hulls, Dt);
        Assert.False(water.Wake!.Active);

        water.Wakes = false;
        Drive(water, hulls, 6, 1);
        Assert.Null(water.Wake);
    }
}
