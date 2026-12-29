using System.Numerics;
using Geewiz.Editor.Builtins;

namespace Geewiz.Editor.Tests;

/// <summary>Painted things that are solid: bodies made only where something is, following painting, erasing and undo in a running game.</summary>
[Collection("Prefabs")]
public class PaintedPhysicsTests(Xunit.Abstractions.ITestOutputHelper output)
{
    const float Dt = 1 / 60f;

    static (Scene Scene, Entity Entity, PaintedInstances Layer) Make(params ScatterInstance[] things)
    {
        var scene = new Scene { Name = "Rocks" };
        var entity = new Entity { Name = "Rocks" };
        var layer = new PaintedInstances { Palette = [new ScatterBrush { Shape = PrimitiveShape.Cube, Collide = true }, new ScatterBrush { Name = "Flower", Shape = PrimitiveShape.Cube }] };
        layer.Items.AddRange(things);
        entity.Add(layer);
        scene.Attach(entity, null);
        return (scene, entity, layer);
    }

    static ScatterInstance Rock(float x, float z, float size = 2, int brush = 0, float y = 0) => new(brush, new Vector3(x, y, z), Quaternion.Identity, size);

    static Entity Ball(Scene scene, Vector3 at, bool trigger = false)
    {
        var ball = new Entity { Name = "Ball" };
        ball.Transform.Position = at;
        var collider = Collider.Sphere(0.5f);
        collider.IsTrigger = trigger;
        ball.Add(collider);
        ball.Add(new Rigidbody { IsKinematic = trigger });
        scene.Attach(ball, null);
        return ball;
    }

    static void Run(ScriptRunner runner, int steps) { for (var i = 0; i < steps; i++) runner.Tick(Dt); }

    static bool Down(float x, float z, out RayHit hit) => Down(x, z, 50, out hit);
    static bool Down(float x, float z, float from, out RayHit hit) => Physics.Raycast(new Vector3(x, from, z), -Vector3.UnitY, out hit, from * 2);

    [Fact]
    public void ABodyRestsOnAPaintedRock_AndRaysSweepsAndOverlapsFindIt()
    {
        var (scene, entity, _) = Make(Rock(0, 0), Rock(20, 0, brush: 1));
        var ball = Ball(scene, new Vector3(0, 3, 0));
        using var runner = new ScriptRunner(scene);
        Run(runner, 240);
        Assert.InRange(ball.Transform.Position.Y, 1.45f, 1.55f);    // a 2 m cube's top, and the ball's radius

        Assert.True(Down(0.8f, 0.8f, out var hit));
        Assert.Same(entity, hit.Entity);
        Assert.InRange(hit.Point.Y, 0.98f, 1.02f);
        Assert.True(hit.Normal.Y > 0.99f);
        Assert.True(Physics.SphereCast(new Vector3(-10, 0, 0), 0.3f, Vector3.UnitX, out var swept));
        Assert.InRange(swept.Distance, 8.65f, 8.75f);
        Assert.Contains(entity, Physics.OverlapBox(new Vector3(6, 0, 0), new Vector3(5.2f, 1, 1)));   // only its far end reaches the rock
        Assert.False(Down(20, 0, out _));                           // that brush isn't solid
    }

    [Fact]
    public void OffByDefault_AndTheSettingIsKeptInTheScene()
    {
        Assert.False(new ScatterBrush().Collide);
        var (scene, _, layer) = Make(Rock(0, 0));
        layer.Palette[0].Collide = false;
        Ball(scene, new Vector3(0, 3, 0));
        using (var runner = new ScriptRunner(scene))
        {
            Run(runner, 10);
            Assert.False(Down(0, 0.9f, out _));
            Assert.Equal(0, Physics.World!.PaintedBodyCount);
        }
        var off = System.Text.Json.JsonSerializer.Serialize(layer.Palette[0]);
        Assert.DoesNotContain("Collide", off);
        layer.Palette[0].Collide = true;
        Assert.True(System.Text.Json.JsonSerializer.Deserialize<ScatterBrush>(System.Text.Json.JsonSerializer.Serialize(layer.Palette[0]))!.Collide);
    }

    [Fact]
    public void OnlyRocksNearSomething_HaveBodies_AndTheyAreLetGoOf()
    {
        var things = new List<ScatterInstance>();
        for (var x = 0; x < 160; x++) for (var z = 0; z < 160; z++) things.Add(Rock((x - 80) * 10, (z - 80) * 10));
        var (scene, entity, _) = Make([.. things]);
        var ball = Ball(scene, new Vector3(0, 2, 0));
        using var runner = new ScriptRunner(scene);
        Run(runner, 60);
        var world = Physics.World!;
        Assert.InRange(world.PaintedBodyCount, 1, 8);               // of 25,600

        // A long slanting ray brings in what it passes, and no more.
        Assert.True(Physics.Raycast(new Vector3(-795, 0, 5), Vector3.Normalize(new Vector3(1, 0, 0.004f)), out var hit, 2000));
        Assert.Same(entity, hit.Entity);
        Assert.InRange(world.PaintedBodyCount, 1, 400);
        // Even something as big as the land doesn't make them all.
        Assert.Contains(entity, Physics.OverlapSphere(Vector3.Zero, 2000));
        Assert.InRange(world.PaintedBodyCount, 1, 1000);

        Run(runner, 200);
        Assert.InRange(world.PaintedBodyCount, 1, 8);
        Assert.InRange(ball.Transform.Position.Y, 1.4f, 1.6f);      // the one in use stays, asleep on it or not
        scene.Detach(ball);
        Run(runner, 200);
        Assert.Equal(0, world.PaintedBodyCount);
        Assert.True(Down(100, 100, out _));                         // and they come back when wanted
        Assert.Equal(1, world.PaintedBodyCount);
    }

    [Fact]
    public void RaysFindEveryRock_WhicheverWayTheyGo()
    {
        var random = new RandomStream(5);
        var things = Enumerable.Range(0, 300).Select(_ => Rock(random.Range(-200, 200), random.Range(-200, 200), random.Range(0.5f, 40))).ToArray();
        var (scene, _, _) = Make(things);
        using var runner = new ScriptRunner(scene);
        Run(runner, 1);
        for (var i = 0; i < 300; i++)
        {
            Run(runner, 1);
            var thing = things[i];
            var turn = random.Range(0, MathF.Tau);
            var from = thing.Position + new Vector3(MathF.Cos(turn), random.Range(0.1f, 1), MathF.Sin(turn)) * random.Range(30, 300);
            Assert.Contains(Physics.RaycastAll(from, thing.Position - from, 1000), h => h.Distance < Vector3.Distance(from, thing.Position));
        }
    }

    [Fact]
    public void ErasingWakesWhatRestedOnIt_AndUndoPutsTheRockBack()
    {
        var (scene, _, layer) = Make(Rock(0, 0), Rock(4, 0));
        var ball = Ball(scene, new Vector3(0, 1.6f, 0));
        using var runner = new ScriptRunner(scene);
        Run(runner, 300);                                           // long enough to fall asleep
        Assert.InRange(ball.Transform.Position.Y, 1.45f, 1.55f);

        var erased = layer.Erase(Vector3.Zero, 1);
        Assert.Single(erased);
        Assert.False(Down(0.9f, 0.9f, out _));                      // gone for queries before the next step
        Run(runner, 30);
        Assert.True(ball.Transform.Position.Y < 0.9f, $"still at {ball.Transform.Position.Y}");
        Assert.True(Down(4, 0.9f, out _));                          // its neighbour is as it was

        layer.Apply(erased, []);                                    // undo
        Assert.True(Down(0.9f, 0.9f, out _));
        layer.Apply([], erased);                                    // redo
        Assert.False(Down(0.9f, 0.9f, out _));

        layer.Items.Add(Rock(30, 0));                               // painted while playing
        Assert.True(Down(30, 0, out _));
    }

    [Fact]
    public void PaintingFlowers_LeavesTheRocksBodiesAlone()
    {
        var (scene, _, layer) = Make(Rock(30, 0, brush: 1), Rock(0, 0));
        Ball(scene, new Vector3(0, 1.5f, 0));
        using var runner = new ScriptRunner(scene);
        Run(runner, 10);
        var heard = Physics.World!.PaintedBodyCount;
        layer.Erase(new Vector3(30, 0, 0), 1);                      // the list shifts under the rock
        layer.Items.Add(Rock(8, 0, brush: 1));
        Run(runner, 10);
        Assert.Equal(heard, Physics.World.PaintedBodyCount);
        Assert.True(Down(0.9f, 0.9f, out var hit));
        Assert.InRange(hit.Point.Y, 0.98f, 1.02f);
    }

    [Fact]
    public void ALayerOnAMovedAndScaledObject_IsSolidWhereItIsDrawn()
    {
        var (scene, entity, layer) = Make(Rock(5, 5));
        entity.Transform.Position = new Vector3(100, 20, 0);
        entity.Transform.Scale = new Vector3(3);
        entity.Transform.Rotation = new Vector3(0, 40, 0);
        using var runner = new ScriptRunner(scene);
        Run(runner, 1);
        var drawn = Assert.Single(layer.Layers()[0].Field.Visible(new Frustum(Matrix4x4.CreateOrthographic(100_000, 100_000, -100_000, 100_000)), Vector3.Zero, 0).ToArray().SelectMany(d => d.Worlds.Take(d.Count)));
        Assert.Equal(new Vector3(5, 0, 5), drawn.Translation);
        Assert.True(Down(5, 5, out var hit));
        Assert.InRange(hit.Point.Y, 0.98f, 1.02f);
        entity.Transform.Position = new Vector3(-40, 0, 0);
        Run(runner, 2);
        Assert.True(Down(5, 5, out _));
    }

    [Fact]
    public void TurningTheSettingOff_ChangingTheShape_DisablingAndTheLayerMask_TakeHold()
    {
        var (scene, entity, layer) = Make(Rock(0, 0));
        using var runner = new ScriptRunner(scene);
        void Look(bool expected)
        {
            Run(runner, 1);
            Assert.Equal(expected, Down(0.9f, 0.9f, out _));
        }
        Look(true);
        layer.Palette[0].Shape = PrimitiveShape.Sphere;             // a ball has no corner there
        Look(false);
        layer.Palette[0].Shape = PrimitiveShape.Cube;
        Look(true);
        layer.Palette[0].Collide = false;
        Look(false);
        layer.Palette[0].Collide = true;
        Look(true);
        entity.Layer = 3;
        Run(runner, 1);
        Assert.False(Physics.Raycast(new Vector3(0, 50, 0), -Vector3.UnitY, out _, layerMask: ~(1 << 3)));
        layer.Enabled = false;
        Look(false);
        layer.Enabled = true;
        Look(true);
        entity.Active = false;
        Look(false);
        entity.Active = true;
        Look(true);
        scene.Detach(entity);
        Look(false);
        Assert.Equal(0, Physics.World!.PaintedBodyCount);
    }

    [Fact]
    public void ABigTrigger_BringsNoRocksIn()
    {
        var (scene, _, _) = Make(Rock(0, 0));
        Ball(scene, new Vector3(0, 1, 0), trigger: true);
        using var runner = new ScriptRunner(scene);
        Run(runner, 5);
        Assert.Equal(0, Physics.World!.PaintedBodyCount);
    }

    public class Ears : Script
    {
        public int Hits, Ends;
        public Entity? What;
        public void OnHit(Collision hit) { Hits++; What = hit.Other; }
        public void OnHitEnd(Entity other) => Ends++;
    }

    [Fact]
    public void ScriptsHearOneHit_AndItsEndWhenTheRockIsErased()
    {
        var (scene, entity, layer) = Make(Rock(0, 0));
        var ears = new Ears();
        Ball(scene, new Vector3(0, 1.6f, 0)).Add(ears);
        using var runner = new ScriptRunner(scene);
        Run(runner, 30);                                            // (a body that falls asleep ends its touch, on this as on any collider)
        Assert.Equal((1, 0), (ears.Hits, ears.Ends));
        Assert.Same(entity, ears.What);
        layer.Erase(Vector3.Zero, 1);
        Run(runner, 30);
        Assert.Equal((1, 1), (ears.Hits, ears.Ends));
    }

    [Fact]
    public void ACharacter_CannotWalkThroughARock()
    {
        var (scene, _, _) = Make(Rock(0, 0, 4), Rock(0, 0, 400, y: -200.5f));   // a rock, and one so big it is the ground
        var walker = new Entity { Name = "Walker" };
        walker.Transform.Position = new Vector3(-6, 1, 0);
        var controller = new CharacterController();
        walker.Add(controller);
        scene.Attach(walker, null);
        using var runner = new ScriptRunner(scene);
        Run(runner, 2);
        for (var i = 0; i < 180; i++)
        {
            controller.Move(new Vector3(4 * Dt, -2 * Dt, 0));
            runner.Tick(Dt);
        }
        Assert.InRange(walker.Transform.Position.X, -3f, -2f);
    }

    [Fact]
    public void ALivingLandsBigRocks_AreSolid_AndItsRubbleIsNot()
    {
        var root = Directory.CreateTempSubdirectory("geewiz-solid-rocks-").FullName;
        var (textures, models) = (Textures.ProjectRoot, Models.ProjectRoot);
        try
        {
            Textures.ProjectRoot = Models.ProjectRoot = root;
            var editor = new Host.EditorContext();
            new Host.Extensions.ExtensionHost(editor).LoadBuiltin(typeof(SceneViewPanel).Assembly, "Standard");
            var terrain = editor.Scenes.CreateEntity("Land", setup: e => e.Add(new Terrain { Resolution = 129, Size = new Vector3(1200, 120, 1200) })).Get<Terrain>()!;
            var state = LivingLandInspector.StateOf(terrain);
            state.Settings = LivingLandSettings.For(LivingLandStart.Hills, 3);
            (state.Settings.Resolution, state.Settings.Rounds, state.Settings.Width) = (129, 30, 1200);
            LivingLandInspector.Start(terrain, state, root);
            while (!state.Job!.IsDone) Thread.Sleep(20);
            LivingLandInspector.Collect(terrain, state);
            LivingLandInspector.Apply(editor, terrain, state);

            var scene = editor.Scenes.Active;
            var layers = scene.Active<PaintedInstances>().ToDictionary(l => l.Entity!.Name);
            var rocks = layers[LivingLandStones.RocksName];
            Assert.All(layers.Values, l => Assert.All(l.Palette, b => Assert.Equal(l == rocks, b.Collide)));

            using var runner = new ScriptRunner(scene);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            Run(runner, 1);
            var first = clock.Elapsed.TotalMilliseconds;
            var world = Physics.World!;
            Assert.InRange(world.PaintedBodyCount, 0, 40);
            var big = rocks.Items.Items.OrderByDescending(i => i.Scale).Take(40).ToList();
            var stood = 0;
            foreach (var rock in big)
                if (Down(rock.Position.X, rock.Position.Z, 500, out var hit) && hit.Entity == rocks.Entity && hit.Point.Y > terrain.HeightAt(rock.Position)) stood++;
            Assert.True(stood >= 36, $"{stood} of 40 big rocks stand solid above the ground");

            // A ball dropped on the biggest lands on it, not through it.
            var top = Down(big[0].Position.X, big[0].Position.Z, 500, out var peak) ? peak.Point.Y : 0;
            var ball = Ball(scene, new Vector3(big[0].Position.X, top + 1, big[0].Position.Z));
            var lowest = float.MaxValue;
            for (var i = 0; i < 30; i++) { Run(runner, 1); lowest = MathF.Min(lowest, ball.Transform.Position.Y); }
            Assert.True(lowest > top + 0.2f, $"fell to {lowest}, the top is at {top}");
            clock.Restart();
            Run(runner, 200);
            output.WriteLine($"{rocks.Items.Count} rocks; first step {first:0} ms, then {clock.Elapsed.TotalMilliseconds / 200:0.00} ms each with {world.PaintedBodyCount} bodies");
            Assert.InRange(world.PaintedBodyCount, 0, 60);
        }
        finally
        {
            (Textures.ProjectRoot, Models.ProjectRoot) = (textures, models);
            Directory.Delete(root, true);
        }
    }

    [Theory]
    [InlineData(RockKind.Boulder)]
    [InlineData(RockKind.Slab)]
    [InlineData(RockKind.Outcrop)]
    public void ARocksHull_IsCloseToTheRock(RockKind kind)
    {
        var mesh = RockMaker.Make(kind, 1, 4);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var hull = new CollisionGeometry(mesh, PhysicsWorld.PaintedHullPoints);
        var took = clock.Elapsed.TotalMilliseconds;
        // How far each point of the rock sticks out of its hull (below 0: how deep inside it is).
        var planes = hull.Triangles.Select(t =>
        {
            var a = hull.Points[t.I1];
            return (At: a, Normal: Vector3.Normalize(Vector3.Cross(hull.Points[t.I2] - a, hull.Points[t.I3] - a)));
        }).ToList();
        var gaps = mesh.Positions.Select(p => planes.Max(f => Vector3.Dot(f.Normal, p - f.At))).Order().ToList();
        output.WriteLine($"{kind}: {mesh.Positions.Count} points, {hull.Triangles.Count} faces, {took:0.0} ms; the rock is {-gaps[gaps.Count / 2]:0.000} inside its hull (median), {-gaps[0]:0.000} (deepest), and sticks out {gaps[^1]:0.000} at most, at size 1");
        Assert.InRange(gaps[gaps.Count / 2], -0.1f, 0.05f);
        Assert.InRange(gaps[^1], -0.01f, 0.08f);
    }
}
