using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>Navigation over what ground doesn't join (links, ladders, doors, drops, jumps, low walls), and agents keeping out of each other's way.</summary>
public class NavLinkTests
{
    static Entity Add(Scene scene, string name, Vector3 position, params Component[] components)
    {
        var entity = new Entity { Name = name };
        entity.Transform.Position = position;
        foreach (var c in components) entity.Add(c);
        scene.Attach(entity, null);
        return entity;
    }

    static Entity Slab(Scene scene, Vector3 top, float width, float depth, float tall = 1) =>
        Add(scene, "Slab", top - new Vector3(0, tall / 2, 0), new Collider { Shape = ColliderShape.Box, Size = new Vector3(width, tall, depth) });

    /// <summary>Two floors, each 10 × 10, with 2 m of nothing between them along X.</summary>
    static Scene Gap(NavMeshSurface? surface = null, float drop = 0)
    {
        var scene = new Scene { Name = "Gap" };
        Slab(scene, new(-6, 0, 0), 10, 10);
        Slab(scene, new(6, -drop, 0), 10, 10);
        Add(scene, "Navigation", Vector3.Zero, surface ?? new NavMeshSurface());
        return scene;
    }

    /// <summary>A 20 × 10 floor cut in two by a wall along Z, with a doorway 1.6 m wide in the middle.</summary>
    static (Scene Scene, Entity Door) Rooms(params Component[] onDoor)
    {
        var scene = new Scene { Name = "Rooms" };
        Slab(scene, Vector3.Zero, 20, 10);
        foreach (var z in new[] { -2.9f, 2.9f }) Add(scene, "Wall", new(0, 1.25f, z), Collider.Box(new(.3f, 2.5f, 4.2f)));
        var door = Add(scene, "Door", new(0, 1.1f, 0), [Collider.Box(new(.1f, 2.2f, 1.6f)), new Geewiz.Door { Hinge = new(0, 0, -.8f), Seconds = .4f }, .. onDoor]);
        Add(scene, "Navigation", Vector3.Zero, new NavMeshSurface());
        return (scene, door);
    }

    static NavAgent Walker(Scene scene, Vector3 at, NavAgent? agent = null) => Add(scene, "Walker", at, agent ?? new NavAgent()).Get<NavAgent>()!;

    static float RunUntil(ScriptRunner runner, Func<bool> done, float most, Action? each = null)
    {
        for (var t = 0f; t < most; t += 1 / 60f)
        {
            if (done()) return t;
            runner.Tick(1 / 60f);
            Geewiz.Door.UpdateAll(ScriptRunner.ActiveScene!, 1 / 60f);
            each?.Invoke();
        }
        return done() ? most : float.PositiveInfinity;
    }

    static Vector3 At(NavAgent agent) => agent.Entity!.Transform.WorldPosition();

    [Theory]
    [InlineData(NavLinkKind.Jump)]
    [InlineData(NavLinkKind.Walk)]
    [InlineData(NavLinkKind.Teleport)]
    public void ALink_TakesAgentsOverAGap_BothWays(NavLinkKind kind)
    {
        var scene = Gap();
        Add(scene, "Link", new(-1.6f, 0, 0), new NavLink { Kind = kind, To = new(3.2f, 0, 0) });
        var walker = Walker(scene, new(-9, 0, 2));
        using var runner = new ScriptRunner(scene);

        foreach (var goal in new[] { new Vector3(9, 0, -2), new Vector3(-9, 0, 2) })
        {
            Assert.True(walker.SetDestination(goal));
            Assert.Equal(NavPathStatus.Complete, walker.PathStatus);
            var highest = 0f;
            NavLinkKind? crossed = null;
            Assert.True(RunUntil(runner, () => walker.State == NavAgentState.Arrived, 10, () =>
            {
                highest = MathF.Max(highest, At(walker).Y);
                crossed ??= walker.Crossing?.Kind;
            }) < 10);
            Assert.True(Vector3.Distance(At(walker), goal) < .3f, $"{At(walker)}");
            if (kind == NavLinkKind.Jump) Assert.InRange(highest, .4f, .8f);
            else Assert.True(highest < .15f, $"{highest}");
            if (kind != NavLinkKind.Teleport) Assert.Equal(kind, crossed);
        }
    }

    [Fact]
    public void ALinkTurnedOff_OrOneWay_OrNotForThisAgent_IsNotAWay()
    {
        var scene = Gap();
        var link = Add(scene, "Link", new(-1.6f, 0, 0), new NavLink { To = new(3.2f, 0, 0), BothWays = false }).Get<NavLink>()!;
        var walker = Walker(scene, new(-9, 0, 0));
        using var runner = new ScriptRunner(scene);
        Vector3 left = new(-9, 0, 0), right = new(9, 0, 0);
        Assert.Equal(NavPathStatus.Complete, NavMesh.CalculatePath(left, right).Status);
        Assert.Equal(NavPathStatus.Partial, NavMesh.CalculatePath(right, left).Status);
        walker.UsesLinks = false;
        Assert.Equal(NavPathStatus.Partial, NavMesh.CalculatePath(left, right, walker).Status);
        walker.UsesLinks = true;

        // Turned off under way: it finds out, and only gets near.
        walker.SetDestination(right);
        link.Enabled = false;
        runner.Tick(1 / 60f);
        Assert.Equal(NavPathStatus.Partial, walker.PathStatus);
    }

    [Fact]
    public void ALadder_IsClimbedUpAndDown_WithoutALinkOfItsOwn()
    {
        var scene = new Scene { Name = "Ladder" };
        Slab(scene, Vector3.Zero, 16, 8);
        Slab(scene, new(5, 3, 0), 6, 8, 3);                       // a block, its side at x = 2
        var ladder = Add(scene, "Ladder", new(1.95f, 0, 0), new Ladder { Height = 3 });
        ladder.Transform.Rotation = new(0, 90, 0);
        Assert.True(Vector3.Distance(ladder.Get<Ladder>()!.Out, -Vector3.UnitX) < .01f, $"{ladder.Get<Ladder>()!.Out}");
        Add(scene, "Navigation", Vector3.Zero, new NavMeshSurface());
        var walker = Walker(scene, new(-6, 0, 2));
        using var runner = new ScriptRunner(scene);
        foreach (var goal in new[] { new Vector3(6, 3, 1), new Vector3(-6, 0, 2) })
        {
            Assert.True(walker.SetDestination(goal));
            Assert.Equal(NavPathStatus.Complete, walker.PathStatus);
            var inside = false;
            Assert.True(RunUntil(runner, () => walker.State == NavAgentState.Arrived, 15, () => inside |= At(walker) is { X: > 2.1f, Y: < 2.8f }) < 15);
            Assert.False(inside, "it went through the block");
            Assert.True(Vector3.Distance(At(walker), goal) < .3f, $"{At(walker)}");
        }
        ladder.Get<Ladder>()!.CanClimb = false;
        Assert.Equal(NavPathStatus.Partial, NavMesh.CalculatePath(new(-6, 0, 2), new(6, 3, 1)).Status);
    }

    [Fact]
    public void AShutDoor_IsOpenedAndWalkedThrough()
    {
        var (scene, door) = Rooms();
        var walker = Walker(scene, new(-7, 0, 1));
        using var runner = new ScriptRunner(scene);
        Assert.True(walker.SetDestination(new(7, 0, 1)));
        Assert.Equal(NavPathStatus.Complete, walker.PathStatus);
        var throughShut = false;
        Assert.True(RunUntil(runner, () => walker.State == NavAgentState.Arrived, 12, () => throughShut |= MathF.Abs(At(walker).X) < .1f && door.Get<Geewiz.Door>()!.Amount < .7f) < 12);
        Assert.True(door.Get<Geewiz.Door>()!.IsOpen);
        Assert.False(throughShut);
        Assert.True(Vector3.Distance(At(walker), new(7, 0, 1)) < .3f, $"{At(walker)}");
    }

    [Fact]
    public void ALockedDoor_IsAWallToThoseWithoutTheKey_UntilItStandsOpen()
    {
        var key = new GameItem();
        var (scene, door) = Rooms(new Usable { Needs = key });
        var guard = Walker(scene, new(-7, 0, 1));
        var stranger = Walker(scene, new(-7, 0, -1));
        var bag = new Inventory();
        guard.Entity!.Add(bag);
        bag.Add(key);
        using var runner = new ScriptRunner(scene);
        stranger.SetDestination(new(7, 0, -1));
        Assert.Equal(NavPathStatus.Partial, stranger.PathStatus);
        guard.SetDestination(new(7, 0, 1));
        Assert.Equal(NavPathStatus.Complete, guard.PathStatus);
        Assert.True(RunUntil(runner, () => guard.State == NavAgentState.Arrived, 12) < 12);
        Assert.True(door.Get<Geewiz.Door>()!.IsOpen);
        stranger.SetDestination(new(7, 0, -1));
        Assert.Equal(NavPathStatus.Complete, stranger.PathStatus);
        Assert.True(RunUntil(runner, () => stranger.State == NavAgentState.Arrived, 12) < 12);

        guard.OpensDoors = false;
        door.Get<Geewiz.Door>()!.Shut();
        Assert.Equal(NavPathStatus.Partial, NavMesh.CalculatePath(new(7, 0, 0), new(-7, 0, 0), guard).Status);
    }

    [Fact]
    public void ADoorThatALeverWorks_IsNotOpenedByHand()
    {
        var (scene, door) = Rooms();
        Add(scene, "Lever", new(-5, 1, -4), new Usable { AlsoId = door.Id });
        using var runner = new ScriptRunner(scene);
        Assert.Equal(NavPathStatus.Partial, NavMesh.CalculatePath(new(-7, 0, 0), new(7, 0, 0)).Status);
        door.Get<Geewiz.Door>()!.Open();
        Assert.Equal(NavPathStatus.Complete, NavMesh.CalculatePath(new(-7, 0, 0), new(7, 0, 0)).Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheSurface_FindsGapsToJump_AndDrops(bool tiled)
    {
        NavMeshSurface Surface(float jump, float drop) => new() { JumpDistance = jump, DropHeight = drop, TileSize = tiled ? 5 : 0 };
        Vector3 left = new(-9, 0, 0), right = new(9, 0, 0);
        using (new ScriptRunner(Gap(Surface(2.5f, 0))))
        {
            Assert.Equal(tiled, NavMesh.Active!.IsTiled);
            Assert.All(NavMesh.Active.Crossings, c => Assert.Equal(NavLinkKind.Jump, c.Kind));
            Assert.InRange(NavMesh.Active.Crossings.Count, 2, 12);
            Assert.Equal(NavPathStatus.Complete, NavMesh.CalculatePath(left, right).Status);
        }
        using (new ScriptRunner(Gap(Surface(1.2f, 0)))) Assert.Equal(NavPathStatus.Partial, NavMesh.CalculatePath(left, right).Status);   // too wide

        // A step down of 2.5 m: down, but not up again.
        var scene = new Scene { Name = "Step" };
        Slab(scene, new(-5, 0, 0), 10, 10, 4);
        Slab(scene, new(5, -2.5f, 0), 10, 10);
        Add(scene, "Navigation", Vector3.Zero, Surface(0, 3));
        var walker = Walker(scene, new(-8, 0, 0));
        using var runner = new ScriptRunner(scene);
        var below = new Vector3(8, -2.5f, 0);
        Assert.Equal(NavPathStatus.Partial, NavMesh.CalculatePath(below, new(-8, 0, 0)).Status);
        Assert.True(walker.SetDestination(below));
        Assert.True(RunUntil(runner, () => walker.State == NavAgentState.Arrived, 10) < 10);
        Assert.True(Vector3.Distance(At(walker), below) < .3f, $"{At(walker)}");
    }

    [Fact]
    public void LowWalls_AreClimbedOver_AndTallOnesArent()
    {
        Scene Walled(float tall)
        {
            var scene = new Scene { Name = "Wall" };
            Slab(scene, Vector3.Zero, 20, 10);
            Add(scene, "Wall", new(0, tall / 2, 0), Collider.Box(new(.3f, tall, 10)));
            Add(scene, "Navigation", Vector3.Zero, new NavMeshSurface { VaultHeight = 1.1f });
            return scene;
        }
        using (new ScriptRunner(Walled(2))) Assert.Equal(NavPathStatus.Partial, NavMesh.CalculatePath(new(-8, 0, 0), new(8, 0, 0)).Status);
        var low = Walled(1);
        var walker = Walker(low, new(-8, 0, 0));
        using var runner = new ScriptRunner(low);
        Assert.All(NavMesh.Active!.Crossings, c => Assert.Equal(NavLinkKind.Vault, c.Kind));
        Assert.True(walker.SetDestination(new(8, 0, 0)));
        var through = false;
        Assert.True(RunUntil(runner, () => walker.State == NavAgentState.Arrived, 10, () => through |= MathF.Abs(At(walker).X) < .15f && At(walker).Y < 1) < 10);
        Assert.False(through);
    }

    [Fact]
    public void TwoHeadOn_WalkRoundEachOther()
    {
        var scene = new Scene { Name = "Street" };
        Slab(scene, Vector3.Zero, 24, 10);
        Add(scene, "Navigation", Vector3.Zero, new NavMeshSurface());
        var (a, b) = (Walker(scene, new(-9, 0, 0)), Walker(scene, new(9, 0, 0)));
        using var runner = new ScriptRunner(scene);
        a.SetDestination(new(9, 0, 0));
        b.SetDestination(new(-9, 0, 0));
        var nearest = float.MaxValue;
        var took = RunUntil(runner, () => a.State == NavAgentState.Arrived && b.State == NavAgentState.Arrived, 10, () => nearest = MathF.Min(nearest, Vector3.Distance(At(a), At(b))));
        Assert.True(nearest > .85f, $"{nearest}");
        Assert.InRange(took, 5, 6.2f);                          // 18 m at 3.5 m/s is 5.1 s: hardly any longer
    }

    [Fact]
    public void ACrowdCrossingOver_DoesntCollide_AndGetsThere()
    {
        var scene = new Scene { Name = "Crowd" };
        Slab(scene, Vector3.Zero, 40, 40);
        Add(scene, "Navigation", Vector3.Zero, new NavMeshSurface());
        var crowd = new List<(NavAgent Agent, Vector3 Goal)>();
        for (var i = 0; i < 20; i++)
        {
            var angle = MathF.Tau * i / 20;
            var place = new Vector3(MathF.Cos(angle), 0, MathF.Sin(angle)) * 14;
            crowd.Add((Walker(scene, place), -place));           // everybody to the far side, through the same middle
        }
        using var runner = new ScriptRunner(scene);
        foreach (var (agent, goal) in crowd) agent.SetDestination(goal);
        var worst = float.MaxValue;
        var took = RunUntil(runner, () => crowd.All(c => c.Agent.State == NavAgentState.Arrived), 40, () =>
        {
            for (var i = 0; i < crowd.Count; i++)
                for (var j = 0; j < i; j++) worst = MathF.Min(worst, Vector3.Distance(At(crowd[i].Agent), At(crowd[j].Agent)));
        });
        Assert.True(took < 25, $"took {took}");
        Assert.True(worst > .7f, $"nearest {worst}");             // 1 m would be touching: a little squeezing in the thick of it is allowed
        Assert.All(crowd, c => Assert.True(Vector3.Distance(At(c.Agent), c.Goal) < 1.5f));
    }

    [Fact]
    public void ACrowdSentToOnePlace_GathersRoundIt_AndStops()
    {
        var scene = new Scene { Name = "Meeting" };
        Slab(scene, Vector3.Zero, 30, 30);
        Add(scene, "Navigation", Vector3.Zero, new NavMeshSurface());
        var crowd = Enumerable.Range(0, 9).Select(i => Walker(scene, new(-12 + i * 3, 0, 12))).ToList();
        using var runner = new ScriptRunner(scene);
        foreach (var agent in crowd) agent.SetDestination(new(0, 0, -5));
        Assert.True(RunUntil(runner, () => crowd.All(a => a.State == NavAgentState.Arrived), 20) < 20, string.Join(" ", crowd.Select(a => $"{a.State} {At(a)}")));
        Assert.All(crowd, a => Assert.True(Vector3.Distance(At(a), new(0, 0, -5)) < 5, $"{At(a)}"));
        for (var i = 0; i < crowd.Count; i++)
            for (var j = 0; j < i; j++) Assert.True(Vector3.Distance(At(crowd[i]), At(crowd[j])) > .7f);
    }

    [Fact]
    public void OneThatMatters_KeepsItsLine_AndSomebodyStanding_IsWalkedRound()
    {
        var scene = new Scene { Name = "Street" };
        Slab(scene, Vector3.Zero, 24, 10);
        Add(scene, "Navigation", Vector3.Zero, new NavMeshSurface());
        var (king, other) = (Walker(scene, new(-9, 0, 0), new NavAgent { Priority = 90 }), Walker(scene, new(9, 0, 0)));
        using var runner = new ScriptRunner(scene);
        king.SetDestination(new(9, 0, 0));
        other.SetDestination(new(-9, 0, 0));
        var (swerved, stood) = (0f, 0f);
        RunUntil(runner, () => king.State == NavAgentState.Arrived, 10, () => swerved = MathF.Max(swerved, MathF.Abs(At(king).Z)));
        Assert.True(swerved < .02f, $"{swerved}");
        RunUntil(runner, () => other.State == NavAgentState.Arrived, 10);

        other.Stop();
        other.Warp(new(0, 0, 0));
        king.SetDestination(new(-9, 0, 0));
        var nearest = float.MaxValue;
        Assert.True(RunUntil(runner, () => king.State == NavAgentState.Arrived, 10, () => { nearest = MathF.Min(nearest, Vector3.Distance(At(king), At(other))); stood = MathF.Max(stood, At(other).Length()); }) < 10);
        Assert.True(nearest > .8f, $"{nearest}");
        Assert.True(stood < .1f, $"{stood}");
    }

    [Fact]
    public void ACharacterWithMovement_IsSteered_ClimbsAndJumps()
    {
        var scene = Gap(new NavMeshSurface { JumpDistance = 2.5f, AgentRadius = .4f });
        Slab(scene, new(9, 2.5f, 0), 4, 10, 2.5f);                // a block at the far end of the far floor: side at x = 7
        Add(scene, "Ladder", new(6.95f, 0, 3), new Ladder { Height = 2.5f }).Transform.Rotation = new(0, 90, 0);
        var body = Add(scene, "Guard", new(-9, .92f, 0), new CharacterController(), new CharacterMovement { PlayerControlled = false }, new NavAgent { Speed = 3.5f });
        var (agent, movement) = (body.Get<NavAgent>()!, body.Get<CharacterMovement>()!);
        using var runner = new ScriptRunner(scene);
        for (var i = 0; i < 20; i++) runner.Tick(1 / 60f);
        Assert.True(agent.SetDestination(new(9.5f, 2.5f, -2)));
        Assert.Equal(NavPathStatus.Complete, agent.PathStatus);
        var states = new HashSet<MoveState>();
        Assert.True(RunUntil(runner, () => agent.State == NavAgentState.Arrived, 20, () => states.Add(movement.State)) < 20, $"{agent.State} {movement.State} {body.Transform.WorldPosition()} {string.Join(",", states)}");
        Assert.Contains(MoveState.Falling, states);
        Assert.Contains(MoveState.OnLadder, states);
        for (var i = 0; i < 30; i++) runner.Tick(1 / 60f);
        var feet = body.Get<CharacterController>()!.Feet;
        Assert.True(Vector3.Distance(feet, new(9.5f, 2.5f, -2)) < .4f, $"{feet}");
    }

    [Fact]
    public void LinksAndSettings_SurviveSaving()
    {
        var scene = new Scene { Name = "Saved" };
        var far = Add(scene, "Far", new(5, 1, 0));
        Add(scene, "Link", Vector3.Zero, new NavLink { Kind = NavLinkKind.Walk, To = new(1, 2, 3), BothWays = false, Width = 2, Cost = 4, TargetId = far.Id },
            new NavMeshSurface { DropHeight = 3, JumpDistance = 2, VaultHeight = 1 }, new NavAgent { AvoidOthers = false, Priority = 7, Radius = .3f, OpensDoors = false, UsesLinks = false, ClimbSpeed = 1 });
        var loaded = SceneFile.Deserialize(SceneFile.Serialize(scene)).All().Single(e => e.Name == "Link");
        var link = loaded.Get<NavLink>()!;
        Assert.Equal((NavLinkKind.Walk, new Vector3(1, 2, 3), false, 2f, 4f), (link.Kind, link.To, link.BothWays, link.Width, link.Cost));
        Assert.Equal(new Vector3(5, 1, 0), link.End);
        var surface = loaded.Get<NavMeshSurface>()!;
        Assert.Equal((3f, 2f, 1f), (surface.DropHeight, surface.JumpDistance, surface.VaultHeight));
        var agent = loaded.Get<NavAgent>()!;
        Assert.Equal((false, 7, .3f, false, false, 1f), (agent.AvoidOthers, agent.Priority, agent.Radius, agent.OpensDoors, agent.UsesLinks, agent.ClimbSpeed));
    }
}
