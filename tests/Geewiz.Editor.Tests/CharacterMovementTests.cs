using System.Numerics;

namespace Geewiz.Editor.Tests;

public class CharacterMovementTests
{
    static readonly Vector3 Ahead = -Vector3.UnitZ;

    sealed class Place : IDisposable
    {
        public readonly Scene Scene = new() { Name = "Moves" };
        public readonly Entity Player = new() { Name = "Player" };
        public readonly CharacterController Body = new();
        public readonly CharacterMovement Moves = new() { PlayerControlled = false };
        public readonly List<MoveState> Did = [];
        ScriptRunner? _runner;

        public Place(float floor = 0, bool ground = true)
        {
            if (ground) Solid("Floor", new(0, floor - .5f, 0), new(200, 1, 200));
            Player.Add(Body);
            Player.Add(Moves);
            Player.Transform.Position = new(0, floor + .93f, 0);
            Moves.Changed += (_, now) => Did.Add(now);
        }

        public Entity Solid(string name, Vector3 at, Vector3 size, Vector3 turn = default)
        {
            var e = new Entity { Name = name };
            (e.Transform.Position, e.Transform.Scale, e.Transform.Rotation) = (at, size, turn);
            e.Add(Collider.Box());
            Scene.Attach(e, null);
            return e;
        }

        public T Put<T>(T component, Vector3 at, Vector3 turn = default) where T : Component
        {
            var e = new Entity { Name = typeof(T).Name };
            (e.Transform.Position, e.Transform.Rotation) = (at, turn);
            e.Add(component);
            Scene.Attach(e, null);
            return component;
        }

        /// <summary>Runs until something is so (or the time is up); says whether it was.</summary>
        public bool Run(float seconds, Action? each = null, Func<bool>? until = null)
        {
            if (Player.Scene is null) Scene.Attach(Player, null);
            _runner ??= new ScriptRunner(Scene);
            for (var t = 0f; t < seconds; t += 1f / 60)
            {
                each?.Invoke();
                _runner.Tick(1f / 60);
                Assert.True(float.IsFinite(Body.Feet.Length()));
                if (until?.Invoke() == true) return true;
            }
            return until is null;
        }

        public void Dispose() => _runner?.Dispose();
    }

    [Fact]
    public void ItWalks_Runs_AndJumpsAsHighAsAsked()
    {
        using var p = new Place();
        p.Run(.5f);
        Assert.Equal(MoveState.Walking, p.Moves.State);
        p.Run(1, () => p.Moves.Go(Ahead));
        Assert.InRange(p.Moves.Speed, 3.4f, 3.6f);
        p.Run(1, () => p.Moves.Go(Ahead, run: true));
        Assert.InRange(p.Moves.Speed, 6.4f, 6.6f);
        p.Run(1);
        Assert.InRange(p.Moves.Speed, 0, .01f);
        var top = 0f;
        p.Moves.Jump();
        p.Run(1.5f, () => top = MathF.Max(top, p.Body.Feet.Y));
        Assert.InRange(top, 1f, 1.2f);
        Assert.Equal(MoveState.Walking, p.Moves.State);
        Assert.Contains(MoveState.Falling, p.Did);
    }

    [Fact]
    public void Crouched_ItGoesUnderAThingIt_CantStandUnder_AndStandsUpAfter()
    {
        using var p = new Place();
        p.Solid("Beam", new(0, 2.3f, -4), new(6, 2, 2));                 // 1.3 m of room under it
        p.Player.Add(new Collider { Shape = ColliderShape.Capsule, Radius = .35f, Height = 1.8f });
        p.Player.Add(new Rigidbody { IsKinematic = true });
        p.Run(2.5f, () => p.Moves.Go(Ahead));
        Assert.True(p.Body.Feet.Z > -3, "It walked through the beam");
        p.Moves.Crouch();
        Assert.True(p.Run(4, () => p.Moves.Go(Ahead), () => p.Body.Feet.Z < -4), $"Stuck at {p.Body.Feet}");
        Assert.Equal(MoveState.Crouching, p.Moves.State);
        Assert.Equal(1.1f, p.Player.Get<Collider>()!.Height, 2);
        p.Moves.Crouch(false);
        p.Run(.5f);
        Assert.True(p.Moves.IsLow, "It stood up into the beam");
        p.Run(3, () => p.Moves.Go(Ahead));
        Assert.False(p.Moves.IsLow);
        Assert.Equal(1.8f, p.Body.Height, 3);
        Assert.Equal(1.8f, p.Player.Get<Collider>()!.Height, 3);
        Assert.InRange(p.Body.Feet.Y, 0, .05f);
        Assert.InRange(p.Moves.EyeDrop, 0, .01f);
    }

    [Fact]
    public void CrouchingAtARun_Slides_ThenCrouches()
    {
        using var p = new Place();
        p.Run(1, () => p.Moves.Go(Ahead, true));
        p.Moves.Crouch();
        p.Run(.1f, () => p.Moves.Go(Ahead, true));
        Assert.Equal(MoveState.Sliding, p.Moves.State);
        Assert.True(p.Moves.Speed > 7);
        p.Run(2, () => p.Moves.Go(Ahead, true));
        Assert.Equal(MoveState.Crouching, p.Moves.State);
        Assert.InRange(p.Moves.Speed, 1.7f, 1.9f);
    }

    [Fact]
    public void RunningAtALowWall_VaultsIt_AndKeepsRunning()
    {
        using var p = new Place();
        p.Solid("Wall", new(0, .5f, -8), new(6, 1, .3f));
        Assert.True(p.Run(4, () => p.Moves.Go(Ahead, true), () => p.Body.Feet.Z < -11.5f), $"Stuck at {p.Body.Feet}, {string.Join(" ", p.Did)}");
        Assert.Contains(MoveState.Vaulting, p.Did);
        Assert.True(p.Moves.Speed > 5);
        Assert.InRange(p.Body.Feet.Y, 0, .1f);
    }

    [Fact]
    public void AgainstALowWallAlready_RunningGoesOverIt()
    {
        using var p = new Place();
        p.Solid("Wall", new(0, .5f, -.6f), new(6, 1, .3f));
        p.Run(.5f);
        Assert.True(p.Run(2, () => p.Moves.Go(Ahead, true), () => p.Body.Feet.Z < -2), $"Stuck at {p.Body.Feet}");
    }

    [Fact]
    public void AVeryLongFrame_DoesntCarryItOverOrThroughThings()
    {
        using var p = new Place();
        p.Solid("Block", new(0, 1.45f, -5), new(6, 2.9f, 5));
        p.Run(1, () => p.Moves.Go(Ahead));
        p.Moves.Jump();
        p.Run(.1f, () => p.Moves.Go(Ahead));
        using var runner = new ScriptRunner(p.Scene);
        p.Moves.Go(Ahead);
        runner.Tick(3);
        Assert.Contains(MoveState.Hanging, p.Did);                      // half a second of it: enough to catch the ledge
        Assert.True(p.Body.Feet.Z > -2.9f || p.Body.Feet.Y > 2.8f);
    }

    [Fact]
    public void AWalkingOne_IsStoppedByTheWall_UntilItJumps()
    {
        using var p = new Place();
        p.Solid("Wall", new(0, .5f, -3), new(6, 1, .3f));
        p.Run(2, () => p.Moves.Go(Ahead));
        Assert.True(p.Body.Feet.Z > -3);
        p.Moves.Jump();
        p.Run(1.5f, () => p.Moves.Go(Ahead));
        Assert.True(p.Body.Feet.Z < -3.5f);
        Assert.Contains(MoveState.Vaulting, p.Did);
    }

    [Theory]
    [InlineData(1.3f)]
    [InlineData(1.9f)]
    [InlineData(2.9f)]
    public void ItGetsUpOntoThings_ByClimbingOrByCatchingTheLedge(float height)
    {
        using var p = new Place();
        p.Solid("Block", new(0, height / 2, -5), new(6, height, 5));     // its face is at z = -2.5
        p.Run(1.5f, () => p.Moves.Go(Ahead));
        p.Moves.Jump();
        Assert.True(p.Run(3, () => p.Moves.Go(Ahead), () => p.Moves.State == MoveState.Walking && p.Body.Feet.Y > height - .05f), $"At {p.Body.Feet}: {string.Join(" ", p.Did)}");
        Assert.Contains(MoveState.Climbing, p.Did);
        Assert.Equal(height > 2.5f, p.Did.Contains(MoveState.Hanging));
        Assert.InRange(p.Body.Feet.Y, height - .02f, height + .05f);
    }

    [Fact]
    public void AWallWithNoLedgeInReach_IsJustAWall()
    {
        using var p = new Place();
        p.Solid("Block", new(0, 2.5f, -5), new(6, 5, 5));
        p.Run(1, () => p.Moves.Go(Ahead));
        p.Run(3, () => { p.Moves.Go(Ahead); p.Moves.Jump(); });
        Assert.DoesNotContain(MoveState.Hanging, p.Did);
        Assert.DoesNotContain(MoveState.Climbing, p.Did);
    }

    [Fact]
    public void Hanging_ItGoesAlongTheLedge_ToItsEnd_AndLetsGo()
    {
        using var p = new Place();
        p.Moves.Reach = .5f;
        p.Solid("Block", new(0, 1.45f, -5), new(6, 2.9f, 5));
        p.Run(1, () => p.Moves.Go(Ahead));
        p.Moves.Jump();
        Assert.True(p.Run(2, () => p.Moves.Go(Ahead), () => p.Moves.State == MoveState.Hanging));
        p.Run(.5f);
        Assert.Equal(MoveState.Hanging, p.Moves.State);
        Assert.InRange(p.Body.Feet.Y, 2.9f - 1.95f - .02f, 2.9f - 1.95f + .02f);
        p.Run(5, () => p.Moves.Go(Vector3.UnitX));
        Assert.Equal(MoveState.Hanging, p.Moves.State);
        Assert.InRange(p.Body.Feet.X, 2.4f, 3);                          // the block ends at 3
        p.Moves.LetGo();
        p.Run(1.5f);
        Assert.Equal(MoveState.Walking, p.Moves.State);
        Assert.InRange(p.Body.Feet.Y, 0, .05f);
    }

    [Fact]
    public void Hanging_ItGoesAlongWithWhatItHangsFrom()
    {
        using var p = new Place();
        var block = p.Solid("Block", new(0, 1.45f, -5), new(6, 2.9f, 5));
        block.Add(new Rigidbody { IsKinematic = true });
        p.Run(1, () => p.Moves.Go(Ahead));
        p.Moves.Jump();
        Assert.True(p.Run(2, () => p.Moves.Go(Ahead), () => p.Moves.State == MoveState.Hanging));
        var from = p.Body.Feet;
        p.Run(1.5f, () => block.Transform.Position += new Vector3(1, .5f, 0) / 60);
        Assert.Equal(MoveState.Hanging, p.Moves.State);
        Assert.InRange(p.Body.Feet.X - from.X, 1.4f, 1.6f);
        Assert.InRange(p.Body.Feet.Y - from.Y, .6f, .9f);
    }

    [Fact]
    public void ALadder_TakesItUpToTheFloor_AndDownAgain()
    {
        using var p = new Place();
        p.Solid("Tower", new(0, 2.5f, -5), new(6, 5, 5));                // its face at -2.5
        // Its front looks along -z by itself: turned about, towards the player.
        var ladder = p.Put(new Ladder { Height = 5 }, new(0, 0, -2.4f), new(0, 180, 0));
        Assert.True(ladder.Out.Z > .99f);
        Assert.True(p.Run(8, () => p.Moves.Go(Ahead), () => p.Body.IsGrounded && p.Body.Feet.Y > 4.9f), $"At {p.Body.Feet}: {string.Join(" ", p.Did)}");
        Assert.Contains(MoveState.OnLadder, p.Did);
        p.Run(1, () => p.Moves.Go(Ahead));
        p.Did.Clear();
        Assert.True(p.Run(10, () => p.Moves.Go(p.Moves.State == MoveState.OnLadder ? -Vector3.UnitY : Vector3.UnitZ), () => p.Did.Contains(MoveState.OnLadder)), $"At {p.Body.Feet}: {string.Join(" ", p.Did)}");
        Assert.True(p.Run(5, () => p.Moves.Go(-Vector3.UnitY), () => p.Moves.State == MoveState.Walking), $"At {p.Body.Feet}: {string.Join(" ", p.Did)}");
        Assert.InRange(p.Body.Feet.Y, 0, .1f);
        Assert.True(p.Body.Feet.Z > -2.4f);
    }

    [Fact]
    public void ALadder_CanBeStoodOn_JumpedOff_AndTurnedOff()
    {
        using var p = new Place();
        p.Solid("Tower", new(0, 2.5f, -5), new(6, 5, 5));
        var ladder = p.Put(new Ladder { Height = 5 }, new(0, 0, -2.4f), new(0, 180, 0));
        Assert.True(p.Run(4, () => p.Moves.Go(Ahead), () => p.Body.Feet.Y > 2));
        var at = p.Body.Feet;
        p.Run(1);
        Assert.InRange(Vector3.Distance(at, p.Body.Feet), 0, .1f);
        p.Moves.Jump();
        p.Run(1.5f);
        Assert.Equal(MoveState.Walking, p.Moves.State);
        Assert.True(p.Body.Feet.Z > at.Z + .5f);
        ladder.CanClimb = false;
        p.Did.Clear();
        p.Run(3, () => p.Moves.Go(Ahead));
        Assert.DoesNotContain(MoveState.OnLadder, p.Did);
    }

    /// <summary>A pool 4 m deep, its surface at 0, with a jetty at z = −5 a third of a metre out of the water.</summary>
    static Place Pool()
    {
        var p = new Place(floor: -4);
        p.Put(new Water { Size = new(60, 60), WaveHeight = 0 }, default);
        p.Solid("Jetty", new(0, -1.85f, -8), new(8, 4.3f, 6));
        return p;
    }

    [Fact]
    public void InDeepWater_ItFloats_Swims_AndClimbsOut()
    {
        using var p = Pool();
        p.Player.Transform.Position = new(0, 2, 2);
        p.Run(4);
        Assert.Equal(MoveState.Swimming, p.Moves.State);
        Assert.InRange(p.Body.Feet.Y, -1.65f, -1.3f);                    // most of it under, its head out
        p.Run(1, () => p.Moves.Go(Ahead));
        Assert.InRange(p.Moves.Speed, 1.9f, 2.3f);
        Assert.True(p.Run(6, () => p.Moves.Go(Ahead), () => p.Moves.State == MoveState.Walking), $"At {p.Body.Feet}: {string.Join(" ", p.Did)}");
        Assert.InRange(p.Body.Feet.Y, .25f, .4f);
    }

    [Fact]
    public void ItDives_RunsOutOfBreath_AndComesUp()
    {
        using var p = Pool();
        (p.Moves.Breath, p.Moves.Drowning) = (2, 10);
        var health = new Health();
        p.Player.Add(health);
        p.Player.Transform.Position = new(0, 0, 2);
        p.Run(2);
        p.Moves.Crouch();
        p.Run(3);
        Assert.Equal(MoveState.Diving, p.Moves.State);
        Assert.True(p.Body.Feet.Y < -3.5f);
        Assert.InRange(health.Current, 70, 99);
        p.Moves.Crouch(false);
        p.Run(12);
        Assert.Equal(MoveState.Swimming, p.Moves.State);
        Assert.Equal(2, p.Moves.BreathLeft, 2);
    }

    [Fact]
    public void InShallowWater_ItWades()
    {
        using var p = new Place();
        p.Put(new Water { Size = new(60, 60), WaveHeight = 0 }, new(0, 1, 0));
        p.Run(1, () => p.Moves.Go(Ahead));
        Assert.Equal(MoveState.Walking, p.Moves.State);
    }

    [Fact]
    public void APlatform_CarriesIt_UpDownAlongAndRound()
    {
        using var p = new Place();
        var lift = p.Solid("Lift", new(0, .1f, 0), new(4, .2f, 4));
        lift.Add(new Rigidbody { IsKinematic = true });
        p.Player.Transform.Position = new(1, 1.15f, 0);
        p.Run(.5f);
        var from = p.Body.Feet;
        p.Run(2, () => lift.Transform.Position += new Vector3(1, 1.5f, 0) / 60);
        Assert.InRange(p.Body.Feet.X - from.X, 1.9f, 2.05f);
        Assert.InRange(p.Body.Feet.Y - from.Y, 2.9f, 3.05f);
        Assert.Equal(MoveState.Walking, p.Moves.State);
        p.Run(1, () => lift.Transform.Position -= new Vector3(0, 2, 0) / 60);
        p.Run(.1f);
        Assert.InRange(p.Body.Feet.Y - from.Y, .95f, 1.05f);
        Assert.DoesNotContain(MoveState.Falling, p.Did);
        // A quarter turn takes what stands a metre along x to a metre along −z.
        p.Run(1, () => lift.Transform.Rotation += new Vector3(0, 1.5f, 0));
        p.Run(.1f);
        var off = p.Body.Feet - lift.Transform.Position;
        Assert.InRange(off.X, -.1f, .1f);
        Assert.InRange(off.Z, -1.1f, -.9f);
        Assert.InRange(p.Player.Transform.Rotation.Y, 88, 92);
    }

    [Fact]
    public void JumpingOffAPlatform_KeepsItsSpeed()
    {
        using var p = new Place();
        var cart = p.Solid("Cart", new(0, .1f, 0), new(4, .2f, 4));
        cart.Add(new Rigidbody { IsKinematic = true });
        p.Player.Transform.Position = new(0, 1.15f, 0);
        p.Run(.3f);
        p.Run(1, () => cart.Transform.Position += new Vector3(4, 0, 0) / 60);
        var at = p.Body.Feet.X;
        p.Moves.Jump();
        p.Run(.4f, () => cart.Transform.Position += new Vector3(4, 0, 0) / 60);
        Assert.InRange(p.Body.Feet.X - at, .9f, 1.7f);
    }

    [Fact]
    public void ALightCrate_DoesntSweepItAlong()
    {
        using var p = new Place();
        var crate = p.Solid("Crate", new(0, .5f, 0), new(1, 1, 1));
        crate.Add(new Rigidbody { Mass = 20 });
        p.Player.Transform.Position = new(0, 1.95f, 0);
        p.Run(.5f);
        var at = p.Body.Feet.X;
        p.Run(.15f, () => crate.Get<Rigidbody>()!.Velocity = new(2, 0, 0));
        Assert.InRange(p.Body.Feet.X - at, -.02f, .02f);
    }

    [Fact]
    public void TheStandInShape_IsSquashed_AndPutBack()
    {
        using var p = new Place();
        var shape = new Entity { Name = "Body" };
        shape.Transform.Scale = new(.7f, .9f, .7f);
        p.Scene.Attach(p.Player, null);
        p.Scene.Attach(shape, p.Player);
        p.Moves.Body = shape;
        p.Run(.2f);
        p.Moves.Crouch();
        p.Run(1);
        Assert.Equal(.55f, shape.Transform.Scale.Y, 2);                   // 1.1 of 1.8 m
        Assert.Equal(-.35f, shape.Transform.Position.Y, 2);
        p.Moves.Crouch(false);
        p.Run(1);
        Assert.Equal(.9f, shape.Transform.Scale.Y, 2);
        Assert.Equal(0, shape.Transform.Position.Y, 2);
    }

    [Theory]
    [InlineData(typeof(StepSounds))]
    [InlineData(typeof(SpawnWave))]
    [InlineData(typeof(ShopItem))]
    [InlineData(typeof(QuestStep))]
    public void ListsOfTheEnginesOwnClasses_CanBeAddedTo(Type item)
    {
        Assert.Equal([item], ScriptTypes.DerivedTypes(item));
        Assert.False(ScriptTypes.IsPolymorphic(item));
    }

    [Fact]
    public void ItIsKeptInTheSceneFile()
    {
        var scene = new Scene { Name = "Kept" };
        var (a, shape) = (new Entity { Name = "Player" }, new Entity { Name = "Body" });
        a.Add(new CharacterController { RidePlatforms = false });
        a.Add(new CharacterMovement { JumpHeight = 2, CanSwim = false });
        scene.Attach(a, null);
        scene.Attach(shape, a);
        a.Get<CharacterMovement>()!.Body = shape;
        var ladder = new Entity { Name = "Ladder" };
        ladder.Add(new Ladder { Height = 7, Rungs = .4f });
        scene.Attach(ladder, null);
        var back = SceneFile.Deserialize(SceneFile.Serialize(scene));
        var moves = back.All().Select(e => e.Get<CharacterMovement>()).Single(m => m is not null)!;
        Assert.Equal((2, false, "Body"), (moves.JumpHeight, moves.CanSwim, moves.Body?.Name));
        Assert.False(moves.Entity!.Get<CharacterController>()!.RidePlatforms);
        var kept = back.All().Select(e => e.Get<Ladder>()).Single(l => l is not null)!;
        Assert.Equal((7, .4f), (kept.Height, kept.Rungs));
        Assert.InRange(kept.Mesh.Bounds.Max.Y, 7.8f, 8);
    }
}
