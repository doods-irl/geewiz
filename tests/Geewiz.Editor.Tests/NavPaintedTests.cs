using System.Diagnostics;
using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>Navigation meshes go round the painted things and tree trunks that physics makes solid, and over the ones it doesn't, also when a tree is felled in the running game.</summary>
[Collection("Prefabs")]
public class NavPaintedTests(Xunit.Abstractions.ITestOutputHelper output)
{
    const float Dt = 1 / 60f;

    static Entity Add(Scene scene, string name, Vector3 at, params Component[] parts)
    {
        var entity = new Entity { Name = name };
        entity.Transform.Position = at;
        foreach (var part in parts) entity.Add(part);
        scene.Attach(entity, null);
        return entity;
    }

    /// <summary>A flat floor with its top at 0, and somewhere to bake.</summary>
    static Scene Floor(float size = 30, NavMeshSurface? surface = null)
    {
        var scene = new Scene { Name = "Floor" };
        Add(scene, "Floor", new Vector3(0, -0.5f, 0), Collider.Box(new Vector3(size, 1, size)));
        Add(scene, "Navigation", default, surface ?? new NavMeshSurface());
        return scene;
    }

    static ScatterInstance Thing(float x, float z, int brush = 0, float size = 1) => new(brush, new Vector3(x, 0, z), Quaternion.Identity, size);

    static PaintedInstances Forest(params ScatterInstance[] trees)
    {
        var layer = new PaintedInstances { Palette = [new ScatterBrush { Tree = "Pine", TreeVariants = 3 }] };
        layer.Items.AddRange(trees);
        return layer;
    }

    /// <summary>How far the way from one side of a place to the other strays from the straight line between them.</summary>
    static float Detour(float x, float z)
    {
        var path = NavMesh.CalculatePath(new Vector3(x - 6, 0, z), new Vector3(x + 6, 0, z));
        Assert.Equal(NavPathStatus.Complete, path.Status);
        return path.Corners.Max(c => MathF.Abs(c.Z - z));
    }

    static void Settle(ScriptRunner runner)
    {
        var until = DateTime.UtcNow.AddSeconds(60);
        do { runner.Tick(Dt); Thread.Sleep(2); } while (DateTime.UtcNow < until && (NavMesh.IsRepairing || NavMesh.IsFollowing));
        Assert.False(NavMesh.IsRepairing);
    }

    // ---------------------------------------------------------------- rocks

    [Fact]
    public void APathGoesRoundASolidRock_AndStraightThroughABrushThatIsNot()
    {
        var scene = Floor();
        var layer = new PaintedInstances { Palette = [new ScatterBrush { Shape = PrimitiveShape.Cube, Collide = true }, new ScatterBrush { Name = "Bush", Shape = PrimitiveShape.Cube }] };
        layer.Items.AddRange([Thing(0, -8, 0, 3), Thing(0, 8, 1, 3)]);
        var rocks = Add(scene, "Rocks", default, layer);
        using (new ScriptRunner(scene))
        {
            Assert.InRange(Detour(0, -8), 1.9f, 2.6f);          // half of a 3 m cube, and the agent's radius
            Assert.InRange(Detour(0, 8), 0, 0.01f);
            Assert.True(NavMesh.Raycast(new Vector3(-6, 0, -8), new Vector3(6, 0, -8), out var hit));
            Assert.InRange(hit.X, -2.5f, -1.9f);
        }
        // Switched off, they are neither solid nor in the way.
        layer.Enabled = false;
        using (new ScriptRunner(scene)) Assert.InRange(Detour(0, -8), 0, 0.01f);
        layer.Enabled = true;
        rocks.Active = false;
        using (new ScriptRunner(scene)) Assert.InRange(Detour(0, -8), 0, 0.01f);
    }

    [Fact]
    public void WhatIsWalkable_IsWhatPhysicsLeavesFree()
    {
        // Turned, scaled and tilted, on an object that is moved and scaled itself (which moves neither what is drawn nor what is solid).
        var random = new Random(4);
        var scene = Floor(60);
        var layer = new PaintedInstances { Palette = [new ScatterBrush { Shape = PrimitiveShape.Cube, Collide = true }, new ScatterBrush { Shape = PrimitiveShape.Cube }] };
        for (var i = 0; i < 60; i++)
            layer.Items.Add(new ScatterInstance(i % 2, new Vector3(random.NextSingle() * 50 - 25, 0.5f, random.NextSingle() * 50 - 25),
                Quaternion.CreateFromYawPitchRoll(random.NextSingle() * 6, random.NextSingle() * 0.3f, 0), 1.5f + random.NextSingle() * 2));
        var rocks = Add(scene, "Rocks", new Vector3(7, 3, 2), layer);
        rocks.Transform.Scale = new Vector3(2);
        using var runner = new ScriptRunner(scene);
        runner.Tick(Dt);
        var (free, blocked) = (0, 0);
        for (var i = 0; i < 3000; i++)
        {
            var at = new Vector3(random.NextSingle() * 56 - 28, 0, random.NextSingle() * 56 - 28);
            // A little under and a little over the agent's own radius (0.5): the ground is sampled on a 17 cm grid.
            bool Near(float radius) => Physics.OverlapBox(at + new Vector3(0, 1, 0), new Vector3(radius, 0.5f, radius)).Contains(rocks);
            var walkable = NavMesh.SamplePosition(at, 0.1f, out var on) && on.Y < 0.2f;
            if (Near(0.05f)) { blocked++; Assert.False(walkable, $"{at} is inside a rock"); }
            else if (!Near(1)) { free++; Assert.True(walkable, $"{at} is clear of every rock"); }
        }
        Assert.True(free > 300 && blocked > 100, $"{free} free, {blocked} blocked");
    }

    // ---------------------------------------------------------------- trees

    [Fact]
    public void APathGoesRoundASolidTrunk_AndThroughATreeThatIsNot()
    {
        var scene = Floor();
        var layer = Forest(Thing(0, -8));
        var forest = Add(scene, "Forest", default, layer);
        var single = Add(scene, "Pine", new Vector3(0, 0, 8), new Tree { Source = "Pine" });
        using (new ScriptRunner(scene))
        {
            Assert.InRange(Detour(0, -8), 0, 0.01f);
            Assert.InRange(Detour(0, 8), 0, 0.01f);
        }
        layer.Palette[0].Collide = true;
        using (new ScriptRunner(scene)) Assert.InRange(Detour(0, -8), 0.5f, 1.5f);
        layer.Palette[0].Collide = false;
        forest.Add(new FellableTrees());
        single.Add(new FellableTrees());
        using (new ScriptRunner(scene))
        {
            Assert.InRange(Detour(0, -8), 0.5f, 1.5f);           // its trunk, not its branches
            Assert.InRange(Detour(0, 8), 0.5f, 1.5f);            // also a tree that is an object of its own, which has no collider until physics first runs
        }
    }

    [Theory]
    [InlineData("whole")]
    [InlineData("tiles")]
    [InlineData("follow")]
    public void AFelledTree_StopsBlocking_AndItsNeighbourDoesNot(string kind)
    {
        var scene = kind switch
        {
            "whole" => Floor(),
            "tiles" => Floor(120),
            _ => Floor(400, new NavMeshSurface { AreaSize = new Vector3(60, 0, 60), Follow = true }),
        };
        // (tiles meet at 0: the first tree stands on a seam)
        var layer = Forest(Thing(0, 0), Thing(0, 8));
        Add(scene, "Forest", default, layer, new FellableTrees { StumpHeight = 0.2f });
        var single = Add(scene, "Pine", new Vector3(0, 0, -8), new Tree { Source = "Pine" }, new FellableTrees { StumpHeight = 1 });
        var walker = Add(scene, "Walker", new Vector3(-6, 0, 0), new NavAgent { Speed = 0.01f });
        using var runner = new ScriptRunner(scene);
        Assert.Equal(kind != "whole", NavMesh.Active!.IsTiled);
        Settle(runner);
        Assert.InRange(Detour(0, 0), 0.5f, 1.5f);
        Assert.InRange(Detour(0, -8), 0.5f, 1.5f);
        var agent = walker.Get<NavAgent>()!;
        Assert.True(agent.SetDestination(new Vector3(6, 0, 0)));
        Assert.True(agent.Path.Count > 2);
        var version = NavMesh.Version;

        Assert.NotNull(FellableTrees.Chop(new Vector3(0, 1, 0), Vector3.UnitX, 1e6f)!.Fallen);
        Assert.NotNull(FellableTrees.Chop(new Vector3(0, 1, -8), Vector3.UnitX, 1e6f)!.Fallen);
        Assert.True(NavMesh.IsRepairing);
        Settle(runner);
        Assert.InRange(Detour(0, 0), 0, 0.3f);                    // over a stump low enough to step on
        Assert.InRange(Detour(0, 8), 0.5f, 1.5f);                 // the tree next to it still stands
        Assert.InRange(Detour(0, -8), 0.5f, 1.5f);                // and a stump a metre high is in the way as the tree was
        Assert.True(NavMesh.Version > version);
        Assert.True(agent.RemainingDistance < 12.2f, "the agent found the shorter way");
        Assert.Equal(kind != "whole", NavMesh.Active!.IsTiled);

        // One felled while the ground is still being baked for another is not forgotten.
        layer.Items.AddRange([Thing(3, 0)]);
        NavMesh.Rebuild();
        Assert.True(Detour(3, 0) > 0.5f);
        Assert.NotNull(FellableTrees.Chop(new Vector3(0, 1, 8), Vector3.UnitX, 1e6f)!.Fallen);
        runner.Tick(Dt);
        Assert.NotNull(FellableTrees.Chop(new Vector3(3, 1, 0), Vector3.UnitX, 1e6f)!.Fallen);
        Settle(runner);
        Assert.InRange(Detour(0, 8), 0, 0.3f);
        Assert.InRange(Detour(3, 0), 0, 0.3f);
    }

    // ---------------------------------------------------------------- what it costs

    /// <summary>A rock to every 10 m² or so. GEEWIZ_NAV_ROCKS=25000 measures another number of them, on as much more ground.</summary>
    [Fact]
    public void BakingAmongThousandsOfRocks()
    {
        var count = int.TryParse(Environment.GetEnvironmentVariable("GEEWIZ_NAV_ROCKS"), out var asked) ? asked : 4000;
        var size = MathF.Sqrt(count * 9.6f);
        var scene = Floor(size + 10, new NavMeshSurface { AreaSize = new Vector3(size, 0, size) });
        var mesh = RockMaker.Make(RockKind.Boulder, 1, 4);
        var hull = new CollisionGeometry(mesh, PhysicsWorld.PaintedHullPoints);
        var layer = new PaintedInstances { Palette = [new ScatterBrush()] };
        var root = Directory.CreateTempSubdirectory("geewiz-nav-rocks-").FullName;
        var models = Models.ProjectRoot;
        try
        {
            Models.ProjectRoot = root;
            File.WriteAllText(Path.Combine(root, "rock.obj"),
                string.Concat(mesh.Positions.Select(p => FormattableString.Invariant($"v {p.X} {p.Y} {p.Z}\n"))) +
                string.Concat(mesh.Indices.Chunk(3).Select(t => $"f {t[0] + 1} {t[1] + 1} {t[2] + 1}\n")));
            layer.Palette[0].Model = "rock.obj";
            var random = new Random(1);
            for (var i = 0; i < count; i++)
                layer.Items.Add(new ScatterInstance(0, new Vector3((random.NextSingle() - 0.5f) * size, 0, (random.NextSingle() - 0.5f) * size), Quaternion.CreateFromYawPitchRoll(random.NextSingle() * 6, 0, 0), 0.4f + random.NextSingle()));
            Add(scene, "Rocks", default, layer);
            var settings = NavMeshSurface.Of(scene)!.Settings;
            NavMeshData.Bake(scene, settings, out _);
            var bare = NavMeshData.Bake(scene, settings, out var problem)!;
            Assert.Null(problem);
            layer.Palette[0].Collide = true;
            var clock = Stopwatch.StartNew();
            var (vertices, _) = NavGeometry.Collect(scene, settings.Area);
            var collect = clock.Elapsed.TotalMilliseconds;
            var among = NavMeshData.Bake(scene, settings, out problem)!;
            output.WriteLine($"{count} rocks of {hull.Triangles.Count} triangles ({mesh.Bounds.Size}): {bare.BakeMilliseconds:0} ms without them, {among.BakeMilliseconds:0} ms with (collecting {collect:0} ms, {vertices.Count / 3} triangles); {bare.PolygonCount} and {among.PolygonCount} polygons, problem: {problem ?? "none"}");
            Assert.Null(problem);
            // The simpler rocks it is baked from reach, on every side, to within half a voxel of what physics collides with.
            var (exact, simple) = (NavGeometry.Collect(scene, settings.Area), NavGeometry.Collect(scene, settings.Area, 2, 0.08f));
            output.WriteLine($"baked from {simple.Triangles.Count / 3} triangles");
            Assert.True(simple.Triangles.Count < exact.Triangles.Count / 2);
            layer.Items.Clear();
            layer.Items.Add(new ScatterInstance(0, default, Quaternion.Identity, 1.4f));
            exact = NavGeometry.Collect(scene, settings.Area);
            simple = NavGeometry.Collect(scene, settings.Area, 2, 0.08f);
            foreach (var way in Enumerable.Range(0, 200).Select(i => Vector3.Normalize(new Vector3(MathF.Sin(i * 2.4f), MathF.Sin(i * 0.7f), MathF.Cos(i * 2.4f)))))
            {
                // (past the floor's twelve triangles)
                var (far, near) = (exact.Vertices.Skip(36).Max(v => Vector3.Dot(v, way)), simple.Vertices.Skip(36).Max(v => Vector3.Dot(v, way)));
                Assert.InRange(near, far - 0.12f, far + 0.001f);
            }
            Assert.True(among.PolygonCount > bare.PolygonCount + count);
            Assert.InRange(among.BakeMilliseconds, 0, 60_000);
        }
        finally
        {
            Models.ProjectRoot = models;
            Directory.Delete(root, true);
        }
    }
}
