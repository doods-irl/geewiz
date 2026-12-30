using System.Numerics;

namespace Geewiz.Editor.Tests;

public partial class PhysicsTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RestingInATrigger_IsNotLeavingIt(bool kinematic)
    {
        var scene = NewScene();
        Add(scene, "Floor", new(0, -0.5f, 0), Collider.Box(new(20, 1, 20)));
        var counter = new TriggerCounter();
        Add(scene, "Trigger", new(0, 0.5f, 0), new Collider { Shape = ColliderShape.Box, Size = new(2, 1, 2), IsTrigger = true }, counter);
        var thing = Add(scene, "Thing", new(kinematic ? 3 : 0, kinematic ? 0.6f : 2, 0), Collider.Box(), new Rigidbody { IsKinematic = kinematic });
        using var runner = new ScriptRunner(scene);
        for (var i = 0; i < 300; i++)
        {
            if (kinematic && i < 60) thing.Transform.Position -= new Vector3(3f / 60, 0, 0);
            runner.Tick(1 / 60f);
        }
        Assert.Equal(["enter Thing"], counter.Events);

        // And it is noticed leaving, after all that rest.
        if (kinematic) for (var i = 0; i < 60; i++) { thing.Transform.Position += new Vector3(3f / 60, 0, 0); runner.Tick(1 / 60f); }
        else { thing.Get<Rigidbody>()!.Velocity = new(0, 9, 0); for (var i = 0; i < 20; i++) runner.Tick(1 / 60f); }
        Assert.Equal(["enter Thing", "exit Thing"], counter.Events);
    }
}
