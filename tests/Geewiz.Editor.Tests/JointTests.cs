using System.Numerics;

namespace Geewiz.Editor.Tests;

public sealed class BreakListener : Script
{
    public int Breaks;
    void OnJointBreak(Joint joint) => Breaks++;
}

/// <summary>Joints and the extra physics queries: in the physics class, as they use the shared physics world.</summary>
public partial class PhysicsTests
{
    static Joint JoinToWorld(Entity entity, JointKind kind, Vector3 anchor, Action<Joint>? setup = null)
    {
        var joint = new Joint { Kind = kind, Anchor = anchor };
        setup?.Invoke(joint);
        entity.Add(joint);
        return joint;
    }

    static float AngleAroundZ(Entity e) => MathF.Atan2(e.Transform.Forward().X, -e.Transform.Forward().Z);

    [Fact]
    public void BallJoint_SwingsLikeAPendulum_OnAFixedLength()
    {
        var scene = NewScene();
        var bob = Add(scene, "Bob", new Vector3(1, 5, 0), Collider.Sphere(0.2f), new Rigidbody());
        JoinToWorld(bob, JointKind.Ball, new Vector3(-1, 0, 0)); // pivot at (0, 5, 0)
        using var runner = new ScriptRunner(scene);
        var lowest = 5f;
        Run(runner, 1.5f, () =>
        {
            Assert.InRange(Vector3.Distance(bob.Transform.Position, new Vector3(0, 5, 0)), 0.93f, 1.07f);
            lowest = MathF.Min(lowest, bob.Transform.Position.Y);
        });
        Assert.True(lowest < 4.2f, $"lowest {lowest}"); // it swung down
    }

    [Fact]
    public void FixedJoint_HoldsAgainstGravity_UntilItsBreakForce()
    {
        var scene = NewScene();
        var held = Add(scene, "Held", new Vector3(0, 3, 0), Collider.Box(), new Rigidbody());
        var joint = JoinToWorld(held, JointKind.Fixed, Vector3.Zero);
        using var runner = new ScriptRunner(scene);
        Run(runner, 1);
        Assert.InRange(held.Transform.Position.Y, 2.97f, 3.03f);
        Assert.False(joint.Broken);
        Assert.InRange(joint.CurrentForce, 5f, 15f); // about its weight, 9.8 N

        var listener = new BreakListener();
        held.Add(listener);
        joint.BreakForce = 5;
        Run(runner, 1);
        Assert.True(joint.Broken);
        Assert.Equal(1, listener.Breaks);
        Assert.True(held.Transform.Position.Y < 0, $"y {held.Transform.Position.Y} v {held.Get<Rigidbody>()!.Velocity}"); // falling now
    }

    [Fact]
    public void HingeMotor_TurnsAWheel_AtItsSpeed()
    {
        var scene = NewScene();
        var wheel = Add(scene, "Wheel", new Vector3(0, 3, 0), Collider.Cylinder(0.5f, 0.2f, Axis.Z), new Rigidbody());
        JoinToWorld(wheel, JointKind.Hinge, Vector3.Zero, j => (j.Axis, j.UseMotor, j.MotorSpeed, j.MotorForce) = (Vector3.UnitZ, true, 90, 1000));
        using var runner = new ScriptRunner(scene);
        Run(runner, 1);
        var spin = wheel.Get<Rigidbody>()!.AngularVelocity;
        Assert.Equal(MathF.PI / 2, spin.Z, 1); // anticlockwise around +Z
        Assert.InRange(MathF.Abs(spin.X) + MathF.Abs(spin.Y), 0, 0.05f);
        Assert.InRange(Vector3.Distance(wheel.Transform.Position, new Vector3(0, 3, 0)), 0, 0.03f);
    }

    [Fact]
    public void HingeLimits_StopTheSwing()
    {
        // A rod sticking out sideways, hinged at its end around Z: gravity swings it down, the limit stops it at 30°.
        var scene = NewScene();
        var rod = Add(scene, "Rod", new Vector3(1, 3, 0), Collider.Box(new Vector3(2, 0.1f, 0.1f)), new Rigidbody());
        JoinToWorld(rod, JointKind.Hinge, new Vector3(-1, 0, 0), j => (j.Axis, j.UseLimits, j.LowerLimit, j.UpperLimit) = (Vector3.UnitZ, true, -30, 30));
        using var runner = new ScriptRunner(scene);
        Run(runner, 2);
        var tip = Vector3.Transform(new Vector3(1, 0, 0), rod.Transform.WorldMatrix());
        var angle = float.RadiansToDegrees(MathF.Asin(Math.Clamp((3 - tip.Y) / 2, -1, 1)));
        Assert.InRange(angle, 24, 36);
    }

    [Fact]
    public void Slider_OnlyMovesAlongItsAxis_AndItsMotorDrivesIt()
    {
        var scene = NewScene();
        var drawer = Add(scene, "Drawer", new Vector3(0, 3, 0), Collider.Box(), new Rigidbody());
        JoinToWorld(drawer, JointKind.Slider, Vector3.Zero, j => (j.Axis, j.UseMotor, j.MotorSpeed, j.MotorForce) = (Vector3.UnitX, true, 1, 500));
        using var runner = new ScriptRunner(scene);
        Run(runner, 1);
        Assert.InRange(drawer.Transform.Position.Y, 2.97f, 3.03f); // gravity can't pull it off the rail
        Assert.InRange(drawer.Transform.Position.X, 0.85f, 1.1f);  // 1 m/s for a second
        Assert.InRange(drawer.Transform.Rotation.Length(), 0, 1f);
    }

    [Fact]
    public void Rope_HoldsUpToItsLength_SlackInside()
    {
        var scene = NewScene();
        var ball = Add(scene, "Ball", new Vector3(0, 4, 0), Collider.Sphere(0.2f), new Rigidbody());
        JoinToWorld(ball, JointKind.Rope, Vector3.Zero, j => (j.AutoConnectedAnchor, j.ConnectedAnchor, j.Length) = (false, new Vector3(0, 5, 0), 2));
        using var runner = new ScriptRunner(scene);
        Run(runner, 0.2f);
        Assert.InRange(ball.Transform.Position.Y, 3.6f, 3.99f); // falling freely while slack
        Run(runner, 2);
        Assert.InRange(ball.Transform.Position.Y, 2.9f, 3.1f);  // caught at 2 m below the pivot
    }

    [Fact]
    public void Spring_BouncesAroundItsRestLength_BetweenTwoBodies()
    {
        var scene = NewScene();
        var top = Add(scene, "Top", new Vector3(0, 5, 0), Collider.Box(new Vector3(0.3f)), new Rigidbody());
        JoinToWorld(top, JointKind.Fixed, Vector3.Zero);
        var weight = Add(scene, "Weight", new Vector3(0, 4, 0), Collider.Sphere(0.2f), new Rigidbody());
        var spring = new Joint { Kind = JointKind.Spring, ConnectedBody = top, SpringFrequency = 2, SpringDamping = 1 };
        weight.Add(spring);
        using var runner = new ScriptRunner(scene);
        Run(runner, 3);
        // Rest length 1 (the starting distance), stretched a little by the weight's pull, and settled.
        Assert.InRange(5 - weight.Transform.Position.Y, 1.0f, 1.2f);
        Assert.InRange(weight.Get<Rigidbody>()!.Velocity.Length(), 0, 0.1f);
    }

    [Fact]
    public void ConnectedBodies_PassThroughEachOther_UnlessCollisionIsOn()
    {
        var scene = NewScene();
        var a = Add(scene, "A", new Vector3(0, 3, 0), Collider.Box(), new Rigidbody());
        var b = Add(scene, "B", new Vector3(0.4f, 3, 0), Collider.Box(), new Rigidbody { UseGravity = false });
        JoinToWorld(a, JointKind.Fixed, Vector3.Zero);
        b.Add(new Joint { Kind = JointKind.Ball, ConnectedBody = a, Anchor = new Vector3(-0.4f, 0, 0) });
        using var runner = new ScriptRunner(scene);
        Run(runner, 0.5f);
        Assert.InRange(b.Transform.Position.X, 0.35f, 0.45f); // overlapping, yet not pushed apart
    }

    [Fact]
    public void JointLinks_SaveAsIds()
    {
        var scene = NewScene();
        var a = Add(scene, "A", Vector3.Zero, new Rigidbody());
        var b = Add(scene, "B", Vector3.UnitX);
        a.Add(new Joint { Kind = JointKind.Slider, ConnectedBody = b, Axis = Vector3.UnitZ, UseMotor = true });
        var loaded = SceneFile.Deserialize(SceneFile.Serialize(scene));
        var joint = loaded.Find(a.Id)!.Get<Joint>()!;
        Assert.Equal((JointKind.Slider, b.Id, Vector3.UnitZ, true), (joint.Kind, joint.ConnectedBody!.Id, joint.Axis, joint.UseMotor));
    }

    // ---------------------------------------------------------------- queries and helpers

    [Fact]
    public void Queries_RaycastAll_SphereCast_AndOverlaps()
    {
        var scene = NewScene();
        var near = Add(scene, "Near", new Vector3(0, 0, -3), Collider.Box());
        var far = Add(scene, "Far", new Vector3(0, 0, -8), Collider.Box());
        var side = Add(scene, "Side", new Vector3(0.9f, 0, -5), Collider.Sphere(0.3f));
        Add(scene, "Distant", new Vector3(50, 0, 0), Collider.Box());
        using var runner = new ScriptRunner(scene);
        runner.Tick(1 / 60f);

        var hits = Physics.RaycastAll(Vector3.Zero, -Vector3.UnitZ);
        Assert.Equal([near, far], hits.Select(h => h.Entity));
        Assert.Equal(2.5f, hits[0].Distance, 2);

        // A thin ray past the side ball misses it; a fat one hits it.
        var origin = new Vector3(0.9f, 0, 0) + new Vector3(0.45f, 0, 0);
        Assert.False(Physics.Raycast(origin, -Vector3.UnitZ, out _, 20));
        Assert.True(Physics.SphereCast(origin, 0.3f, -Vector3.UnitZ, out var hit, 20));
        Assert.Same(side, hit.Entity);

        Assert.Equal([near], Physics.OverlapSphere(new Vector3(0, 0, -2), 1));
        Assert.Equal(new[] { near, side }.OrderBy(e => e.Name), Physics.OverlapBox(new Vector3(0, 0, -4), new Vector3(1, 1, 1.5f)).OrderBy(e => e.Name));
        Assert.Empty(Physics.OverlapSphere(new Vector3(20, 0, 0), 2));
    }

    [Fact]
    public void Explosions_PushAway_AndHitsOffCentre_Spin()
    {
        var scene = NewScene();
        var crate = Add(scene, "Crate", new Vector3(2, 5, 0), Collider.Box(), new Rigidbody { UseGravity = false });
        var spinner = Add(scene, "Spinner", new Vector3(-5, 5, 0), Collider.Box(), new Rigidbody { UseGravity = false });
        using var runner = new ScriptRunner(scene);
        runner.Tick(1 / 60f);

        crate.Get<Rigidbody>()!.AddExplosionForce(10, new Vector3(0, 5, 0), radius: 4);
        Assert.True(crate.Get<Rigidbody>()!.Velocity.X > 3); // away from the blast, at half strength
        crate.Get<Rigidbody>()!.AddExplosionForce(10, new Vector3(-20, 5, 0), radius: 4);
        Assert.InRange(crate.Get<Rigidbody>()!.Velocity.X, 3, 6); // too far away: nothing

        spinner.Get<Rigidbody>()!.AddImpulseAtPosition(new Vector3(0, 0, 2), new Vector3(-4.5f, 5, 0)); // on its right edge
        runner.Tick(1 / 60f);
        Assert.True(spinner.Get<Rigidbody>()!.AngularVelocity.Length() > 1);
    }

    [Fact]
    public void IgnoreCollision_LetsTwoObjectsPassThrough()
    {
        var scene = NewScene();
        var floor = Floor(scene);
        var ghost = Add(scene, "Ghost", new Vector3(0, 2, 0), Collider.Box(), new Rigidbody());
        using var runner = new ScriptRunner(scene);
        runner.Tick(1 / 60f);
        Physics.IgnoreCollision(ghost, floor);
        Run(runner, 1.5f);
        Assert.True(ghost.Transform.Position.Y < -1);
    }
}

public partial class PhysicsTests
{
    [Fact]
    public void SamplePlayground_JointsHold()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../samples/SampleProject"));
        var scene = SceneFile.Deserialize(File.ReadAllText(Path.Combine(root, "Assets/Scenes/Physics Playground.scene")));
        Entity Named(string name) => scene.All().First(e => e.Name == name);
        var ball = Named("Wrecking Ball");
        var start = Vector3.Distance(ball.Transform.Position, new Vector3(-3, 6, -3));
        using var runner = new ScriptRunner(scene);
        Run(runner, 3);
        Assert.InRange(Vector3.Distance(ball.Transform.Position, new Vector3(-3, 6, -3)), start - 0.6f, start + 0.1f); // swinging on its rope
        Assert.True(Named("Turnstile").Get<Rigidbody>()!.AngularVelocity.Y > 0.8f, Named("Turnstile").Get<Rigidbody>()!.AngularVelocity.ToString());
        Assert.InRange(Named("Door").Transform.Position.Y, 0.95f, 1.15f);
        Assert.All(scene.All(), e => Assert.False(float.IsNaN(e.Transform.Position.X), e.Name));
    }
}
