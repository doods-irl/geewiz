using System.Numerics;

namespace Geewiz.Editor.Tests;

public class CharacterControllerTests
{
    /// <summary>A static box: <paramref name="size"/> metres, its middle at <paramref name="at"/>, turned by <paramref name="rotation"/> degrees.</summary>
    static Entity Solid(Scene scene, string name, Vector3 at, Vector3 size, Vector3? rotation = null)
    {
        var entity = new Entity { Name = name };
        entity.Transform.Position = at;
        entity.Transform.Scale = size;
        if (rotation is { } turn) entity.Transform.Rotation = turn;
        entity.Add(Collider.Box());
        scene.Attach(entity, null);
        return entity;
    }

    static Scene World() 
    {
        var scene = new Scene { Name = "Walk" };
        Solid(scene, "Floor", new Vector3(0, -0.5f, 0), new Vector3(100, 1, 100)); // its top is y = 0
        return scene;
    }

    static (CharacterController Controller, Entity Entity) Player(Scene scene, Vector3? at = null, Action<CharacterController>? setup = null)
    {
        var entity = new Entity { Name = "Player" };
        entity.Transform.Position = at ?? new Vector3(0, 0.95f, 0); // the capsule's middle: feet just above the floor
        var controller = new CharacterController();
        setup?.Invoke(controller);
        entity.Add(controller);
        scene.Attach(entity, null);
        return (controller, entity);
    }

    /// <summary>Runs frames, walking at <paramref name="velocity"/> each; returns how many frames it was grounded.</summary>
    static int Walk(ScriptRunner runner, CharacterController controller, Vector3 velocity, float seconds, Action? each = null)
    {
        var grounded = 0;
        for (var t = 0f; t < seconds - 1e-5f; t += 1f / 60)
        {
            runner.Tick(1f / 60);
            if (controller.SimpleMove(velocity)) grounded++;
            each?.Invoke();
        }
        return grounded;
    }

    static float FeetY(CharacterController c) => c.Feet.Y;

    [Fact]
    public void ItFallsAndLands_AndStaysStandingOnTheFloor()
    {
        var scene = World();
        var (controller, _) = Player(scene, new Vector3(0, 4, 0));
        using var runner = new ScriptRunner(scene);
        Walk(runner, controller, Vector3.Zero, 2);
        Assert.True(controller.IsGrounded);
        Assert.InRange(FeetY(controller), 0f, 0.06f); // a skin's width above the floor
        Assert.Equal(Vector3.UnitY, controller.GroundNormal);
        Assert.Equal("Floor", controller.GroundEntity!.Name);
        Assert.True(controller.Flags.HasFlag(ControllerFlags.Below));
        Assert.Equal(0f, controller.VerticalSpeed, 1);

        var settled = FeetY(controller);
        Walk(runner, controller, Vector3.Zero, 1);
        Assert.Equal(settled, FeetY(controller), 3); // no sinking, no jitter
    }

    [Fact]
    public void ItWalksAtTheSpeedItIsAsked()
    {
        var scene = World();
        var (controller, entity) = Player(scene);
        using var runner = new ScriptRunner(scene);
        Walk(runner, controller, Vector3.Zero, 0.5f);
        var start = entity.Transform.WorldPosition();
        var grounded = Walk(runner, controller, new Vector3(4, 0, 0), 1);
        Assert.InRange(entity.Transform.WorldPosition().X - start.X, 3.9f, 4.1f);
        Assert.InRange(entity.Transform.WorldPosition().Y - start.Y, -0.01f, 0.01f); // stays level
        Assert.True(grounded >= 58); // on the ground the whole way
        Assert.InRange(controller.Velocity.X, 3.9f, 4.1f);
    }

    [Fact]
    public void ItStopsAtAWall_SlidesAlongIt_AndNeverGoesThrough()
    {
        var scene = World();
        Solid(scene, "Wall", new Vector3(5, 2, 0), new Vector3(1, 4, 20)); // faces −X at x = 4.5
        var (controller, entity) = Player(scene);
        using var runner = new ScriptRunner(scene);
        Walk(runner, controller, Vector3.Zero, 0.5f);
        Walk(runner, controller, new Vector3(5, 0, 0), 2); // straight in
        var x = entity.Transform.WorldPosition().X;
        Assert.InRange(x, 3.9f, 4.5f - controller.Radius + 0.001f);
        Assert.True(controller.Flags.HasFlag(ControllerFlags.Sides));
        Assert.Equal("Wall", controller.WallEntity!.Name);
        Assert.True(controller.WallNormal.X < -0.9f);

        var z = entity.Transform.WorldPosition().Z;
        Walk(runner, controller, new Vector3(5, 0, 3), 1); // diagonally: keeps going along the wall
        Assert.InRange(entity.Transform.WorldPosition().Z - z, 2.5f, 3.1f);
        Assert.InRange(entity.Transform.WorldPosition().X, 3.9f, 4.5f - controller.Radius + 0.001f);
    }

    [Fact]
    public void InACorner_ItStopsWithoutShakingOrSlipping()
    {
        var scene = World();
        Solid(scene, "Wall X", new Vector3(5, 2, 0), new Vector3(1, 4, 20));
        Solid(scene, "Wall Z", new Vector3(0, 2, 5), new Vector3(20, 4, 1));
        var (controller, entity) = Player(scene, new Vector3(3, 0.95f, 3));
        using var runner = new ScriptRunner(scene);
        Walk(runner, controller, new Vector3(3, 0, 3), 3);
        var p = entity.Transform.WorldPosition();
        Walk(runner, controller, new Vector3(3, 0, 3), 1);
        Assert.Equal(p.X, entity.Transform.WorldPosition().X, 2);
        Assert.Equal(p.Z, entity.Transform.WorldPosition().Z, 2);
        Assert.InRange(p.X, 3.5f, 4.5f - controller.Radius + 0.001f);
        Assert.InRange(p.Z, 3.5f, 4.5f - controller.Radius + 0.001f);
    }

    [Fact]
    public void ItStepsUpStairs_ButNotOverAHighLedge()
    {
        var scene = World();
        for (var i = 0; i < 6; i++) // 0.25 m steps, the last one a long landing
        {
            var width = i == 5 ? 12f : 0.5f;
            Solid(scene, $"Step {i}", new Vector3(2.75f + i * 0.5f + width / 2, 0.125f * (i + 1), 0), new Vector3(width, 0.25f * (i + 1), 6));
        }
        var (controller, entity) = Player(scene);
        using var runner = new ScriptRunner(scene);
        Walk(runner, controller, Vector3.Zero, 0.5f);
        Walk(runner, controller, new Vector3(3, 0, 0), 3);
        Assert.True(entity.Transform.WorldPosition().X > 5.2f, $"stuck at {entity.Transform.WorldPosition()}");
        Assert.InRange(FeetY(controller), 1.4f, 1.6f); // up on the top step
        Assert.True(controller.IsGrounded);

        var tall = World();
        Solid(tall, "Ledge", new Vector3(5, 0.6f, 0), new Vector3(1, 1.2f, 10)); // 1.2 m: too high
        var (blocked, other) = Player(tall);
        using var runner2 = new ScriptRunner(tall);
        Walk(runner2, blocked, Vector3.Zero, 0.5f);
        Walk(runner2, blocked, new Vector3(3, 0, 0), 3);
        Assert.InRange(other.Transform.WorldPosition().X, 3.9f, 4.5f - blocked.Radius + 0.001f);
        Assert.InRange(FeetY(blocked), 0f, 0.06f);
    }

    [Fact]
    public void ItWalksUpAGentleSlope_ButNotAnOverSteepOne()
    {
        float Climb(float degrees)
        {
            var scene = World();
            // A long ramp rising towards +X from x = 3.
            var length = 30f;
            var angle = float.DegreesToRadians(degrees);
            var ramp = Solid(scene, "Ramp", new Vector3(3 + MathF.Cos(angle) * length / 2, MathF.Sin(angle) * length / 2 - 0.5f * MathF.Cos(angle), 0), new Vector3(length, 1, 10), new Vector3(0, 0, degrees));
            _ = ramp;
            var (controller, entity) = Player(scene);
            using var runner = new ScriptRunner(scene);
            Walk(runner, controller, Vector3.Zero, 0.5f);
            Walk(runner, controller, new Vector3(4, 0, 0), 3);
            return FeetY(controller);
        }
        Assert.InRange(Climb(25), 1.5f, 5f);   // it went up (4 m/s × 3 s along a 25° slope)
        Assert.True(Climb(65) < 1.2f);          // 65° is a wall as far as it's concerned
    }

    [Fact]
    public void GoingDownhill_ItStaysOnTheGround_InsteadOfHoppingDown()
    {
        var scene = World();
        var angle = float.DegreesToRadians(-20);
        Solid(scene, "Hill", new Vector3(6 + MathF.Cos(angle) * 10, MathF.Sin(angle) * 10 + 4, 0), new Vector3(20, 1, 10), new Vector3(0, 0, -20));
        var (controller, _) = Player(scene, new Vector3(0, 4.95f, 0));
        using var runner = new ScriptRunner(scene);
        Walk(runner, controller, Vector3.Zero, 2); // settle on the top
        var airborne = 0;
        Walk(runner, controller, new Vector3(5, 0, 0), 2, () => { if (!controller.IsGrounded) airborne++; });
        Assert.True(airborne <= 3, $"left the ground for {airborne} frames");
    }

    [Fact]
    public void ItJumps_Once_AndLandsAgain()
    {
        var scene = World();
        var (controller, _) = Player(scene);
        using var runner = new ScriptRunner(scene);
        Walk(runner, controller, Vector3.Zero, 0.5f);
        Assert.True(controller.Jump(5));
        var apex = 0f;
        var landed = false;
        for (var i = 0; i < 120; i++)
        {
            runner.Tick(1f / 60);
            controller.SimpleMove(Vector3.Zero);
            apex = MathF.Max(apex, FeetY(controller));
            if (i > 10 && controller.IsGrounded) { landed = true; break; }
        }
        Assert.InRange(apex, 1.1f, 1.5f); // 5² ÷ (2 × 9.81) ≈ 1.27 m
        Assert.True(landed);
        Assert.InRange(FeetY(controller), 0f, 0.06f);

        controller.Jump(5);
        runner.Tick(1f / 60);
        controller.SimpleMove(Vector3.Zero);
        Assert.False(controller.Jump(5)); // already in the air
        Assert.True(controller.Jump(5, evenInTheAir: true));
    }

    [Fact]
    public void ABump_OnTheHead_StopsTheJump()
    {
        var scene = World();
        Solid(scene, "Ceiling", new Vector3(0, 2.5f, 0), new Vector3(10, 1, 10)); // underside at 2 m
        var (controller, _) = Player(scene);
        using var runner = new ScriptRunner(scene);
        Walk(runner, controller, Vector3.Zero, 0.5f);
        controller.Jump(8);
        var bumped = false;
        for (var i = 0; i < 30; i++)
        {
            runner.Tick(1f / 60);
            controller.SimpleMove(Vector3.Zero);
            bumped |= controller.Flags.HasFlag(ControllerFlags.Above);
            Assert.True(controller.WorldCenter.Y + controller.Height / 2 <= 2.0f + 1e-3f, "went through the ceiling");
        }
        Assert.True(bumped);
    }

    [Fact]
    public void ItCannotWalkIntoAGapLowerThanItself()
    {
        var scene = World();
        Solid(scene, "Beam", new Vector3(4, 1.5f, 0), new Vector3(2, 1, 10)); // underside at 1 m: lower than the 1.8 m capsule
        var (controller, entity) = Player(scene);
        using var runner = new ScriptRunner(scene);
        Walk(runner, controller, Vector3.Zero, 0.5f);
        Walk(runner, controller, new Vector3(4, 0, 0), 2);
        Assert.InRange(entity.Transform.WorldPosition().X, 2f, 3f - controller.Radius + 0.2f);

        var tall = World();
        Solid(tall, "Arch", new Vector3(4, 3, 0), new Vector3(2, 1, 10)); // underside at 2.5 m: clear
        var (passes, other) = Player(tall);
        using var runner2 = new ScriptRunner(tall);
        Walk(runner2, passes, Vector3.Zero, 0.5f);
        Walk(runner2, passes, new Vector3(4, 0, 0), 2);
        Assert.True(other.Transform.WorldPosition().X > 6);
    }

    [Fact]
    public void ItWalksOverTerrain_FollowingTheGround()
    {
        var scene = new Scene { Name = "Hills" };
        var land = new Entity { Name = "Terrain" };
        var terrain = new Terrain { Resolution = 65, Size = new Vector3(64, 10, 64) };
        for (var z = 0; z < 65; z++)
            for (var x = 0; x < 65; x++) terrain.SetHeightAtGrid(x, z, x / 64f * 6); // a gentle rise to the right: ~5°
        terrain.Refresh();
        land.Add(terrain);
        scene.Attach(land, null);
        var start = new Vector3(-20, terrain.HeightAt(new Vector3(-20, 0, 0)) + 2, 0);
        var (controller, entity) = Player(scene, start);
        using var runner = new ScriptRunner(scene);
        Walk(runner, controller, Vector3.Zero, 1.5f);
        var airborne = 0;
        Walk(runner, controller, new Vector3(4, 0, 0), 3, () => { if (!controller.IsGrounded) airborne++; });
        var feet = controller.Feet;
        Assert.True(entity.Transform.WorldPosition().X > -9, $"at {entity.Transform.WorldPosition()}");
        Assert.InRange(feet.Y - terrain.HeightAt(feet), 0f, 0.1f); // on the surface
        Assert.True(airborne <= 3);
    }

    [Fact]
    public void ADynamicCrate_IsSolid_ToTheController()
    {
        var scene = World();
        var crate = new Entity { Name = "Crate" };
        crate.Transform.Position = new Vector3(3, 0.5f, 0);
        crate.Add(Collider.Box());
        crate.Add(new Rigidbody { IsKinematic = true }); // held still, so it's a fixed obstacle
        scene.Attach(crate, null);
        var (controller, entity) = Player(scene);
        using var runner = new ScriptRunner(scene);
        Walk(runner, controller, Vector3.Zero, 0.5f);
        Walk(runner, controller, new Vector3(3, 0, 0), 2);
        Assert.InRange(entity.Transform.WorldPosition().X, 1.5f, 2.5f - controller.Radius + 0.15f);
        Assert.Equal("Crate", controller.WallEntity?.Name);
    }

    [Fact]
    public void ItIgnoresItsOwnCollider()
    {
        var scene = World();
        var (controller, entity) = Player(scene);
        entity.Add(Collider.Capsule(0.35f, 1.8f));
        entity.Add(new Rigidbody { IsKinematic = true });
        using var runner = new ScriptRunner(scene);
        Walk(runner, controller, Vector3.Zero, 1);
        Assert.True(controller.IsGrounded);
        Walk(runner, controller, new Vector3(3, 0, 0), 1);
        Assert.InRange(entity.Transform.WorldPosition().X, 2.8f, 3.2f);
    }

    [Fact]
    public void OutsidePlayMode_MoveJustMoves()
    {
        var entity = new Entity { Name = "Free" };
        var controller = new CharacterController();
        entity.Add(controller);
        new Scene().Attach(entity, null);
        Assert.Equal(ControllerFlags.None, controller.Move(new Vector3(1, 2, 3)));
        Assert.Equal(new Vector3(1, 2, 3), entity.Transform.WorldPosition());
    }

    [Fact]
    public void ControllersSaveAndLoad_TheirSettings()
    {
        var scene = new Scene { Name = "Save" };
        var (controller, entity) = Player(scene, setup: c => (c.Height, c.Radius, c.SlopeLimit, c.StepHeight, c.SnapToGround, c.Center, c.PushStrength) = (2.1f, 0.4f, 50f, 0.5f, false, new Vector3(0, 0.1f, 0), 250f));
        controller.VerticalSpeed = 3; // runtime state isn't saved
        var json = SceneFile.Serialize(scene);
        Assert.DoesNotContain("verticalSpeed", json, StringComparison.OrdinalIgnoreCase);
        var loaded = SceneFile.Deserialize(json).Find(entity.Id)!.Get<CharacterController>()!;
        Assert.Equal((2.1f, 0.4f, 50f, 0.5f, false, new Vector3(0, 0.1f, 0), 250f), (loaded.Height, loaded.Radius, loaded.SlopeLimit, loaded.StepHeight, loaded.SnapToGround, loaded.Center, loaded.PushStrength));
        Assert.Equal(0f, loaded.VerticalSpeed);
    }

    [Fact]
    public void ScriptsCanAskWhetherACapsuleFits()
    {
        var scene = World();
        Solid(scene, "Beam", new Vector3(0, 3, 0), new Vector3(4, 1, 4)); // underside at 2.5
        using var runner = new ScriptRunner(scene);
        runner.Tick(1f / 60);
        Assert.True(Physics.CapsuleCast(new Vector3(0, 1, 0), 0.35f, 1.8f, Vector3.UnitY, out var up, 10));
        Assert.Equal("Beam", up.Entity.Name);
        Assert.Equal(0.6f, up.Distance, 1); // the capsule's top is at 1.9; the beam's underside at 2.5
        Assert.False(Physics.CapsuleCast(new Vector3(0, 1, 5), 0.35f, 1.8f, Vector3.UnitX, out _, 10));
        Assert.Empty(Physics.OverlapCapsule(new Vector3(0, 1, 5), 0.35f, 1.8f));
        Assert.Contains(Physics.OverlapCapsule(new Vector3(0, 1.8f, 0), 0.35f, 1.8f), e => e.Name == "Beam");
    }
}
