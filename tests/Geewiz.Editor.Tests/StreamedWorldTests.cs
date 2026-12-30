using System.Diagnostics;
using System.Numerics;
using Xunit.Abstractions;

namespace Geewiz.Editor.Tests;

/// <summary>Worlds cut into cells that come and go: what is there, what still finds what, what is remembered, and that it does so without hitches.</summary>
[Collection("Prefabs")] // ScriptTypes and SavedGame.Folder are shared
public sealed class StreamedWorldTests : IDisposable
{
    readonly TempDir _saves = new();
    readonly ITestOutputHelper _out;

    public StreamedWorldTests(ITestOutputHelper output)
    {
        (_out, SavedGame.Folder) = (output, _saves.Path);
        ScriptTypes.Set([typeof(Watcher), typeof(Keeper)]);
    }

    public void Dispose() { SavedGame.DefaultFolder(); ScriptTypes.Set([]); _saves.Dispose(); }

    public sealed class Watcher : Script { public Entity? other; public MeshRenderer? look; public int starts; public bool saw; public void Start() { starts++; saw = other?.Scene is not null; } }
    public sealed class Keeper : Script { public Entity? box; public List<Entity> boxes = []; public Collider? solid; }

    static Entity Put(Scene scene, string name, Entity? parent, Vector3 at, params Component[] components)
    {
        var entity = new Entity { Name = name };
        foreach (var c in components) entity.Add(c);
        entity.Transform.Position = at;
        scene.Attach(entity, parent);
        return entity;
    }

    /// <summary>A line of boxes 50 m apart, in a folder, with the camera at the first.</summary>
    static (Scene Scene, Entity Camera, StreamedWorld World) Line(int count = 20, Action<StreamedWorld>? set = null)
    {
        var scene = new Scene { Name = "Line" };
        var camera = Put(scene, "Main Camera", null, new(0, 1, 0), new Camera());
        var world = new StreamedWorld { CellSize = 40, Distance = 100, LookAhead = 0 };
        set?.Invoke(world);
        var top = Put(scene, "World", null, default, world);
        var folder = Put(scene, "Boxes", top, default);
        for (var i = 0; i < count; i++) Put(scene, $"Box {i}", folder, new(i * 50, 0, 0), new MeshRenderer(), Collider.Box());
        return (scene, camera, world);
    }

    static List<string> There(GameSession session) => [.. session.Scene.All().Where(e => e.Name.StartsWith("Box ")).Select(e => e.Name)];
    static void Run(GameSession session, int frames = 40) { for (var i = 0; i < frames; i++) { session.Tick(1 / 60f); Thread.Sleep(2); } }

    static void Until(GameSession session, Func<bool> done)
    {
        for (var i = 0; i < 2000 && !done(); i++) { session.Tick(1 / 60f); Thread.Sleep(2); }
        Assert.True(done());
    }

    [Fact]
    public void OnlyWhatIsNearIsThere_FromTheFirstFrame_AndItFollowsTheCamera()
    {
        var (scene, camera, world) = Line();
        using var session = new GameSession(scene);
        Assert.Equal(["Box 0", "Box 1", "Box 2"], There(session));
        Assert.Equal(20, world.Cells);
        Assert.Equal("Boxes", scene.All().First(e => e.Name == "Box 1").Parent!.Name);
        session.Tick(1 / 60f);
        Assert.True(Physics.Raycast(new(50, 5, 0), -Vector3.UnitY, out _, 10));
        Assert.False(Physics.Raycast(new(500, 5, 0), -Vector3.UnitY, out _, 10));

        camera.Transform.Position = new(500, 1, 0);
        session.Tick(1 / 60f);
        Assert.Contains("Box 10", There(session));      // what one stands in is there at once
        Until(session, () => There(session).Order().SequenceEqual(new[] { "Box 10", "Box 11", "Box 12", "Box 8", "Box 9" }));
        session.Tick(1 / 60f);
        Assert.True(Physics.Raycast(new(500, 5, 0), -Vector3.UnitY, out _, 10));
        camera.Transform.Position = new(0, 1, 0);
        Until(session, () => There(session).Order().SequenceEqual(new[] { "Box 0", "Box 1", "Box 2" }));
        Assert.All(There(session), name => Assert.Single(scene.All(), e => e.Name == name));
    }

    [Fact]
    public void CellsLookedAheadTo_AndPreparedOnes_AreThereInTime()
    {
        var (scene, camera, world) = Line(40, w => { w.Distance = 60; w.LookAhead = 2; });
        using var session = new GameSession(scene);
        var early = float.MaxValue;
        for (var x = 0f; x < 1000; x += .5f)            // 30 m a second
        {
            camera.Transform.Position = new(x, 1, 0);
            session.Tick(1 / 60f);
            Thread.Sleep(1);
            var ahead = There(session).Select(n => int.Parse(n[4..]) * 50f).DefaultIfEmpty(0).Max() - x;
            if (x > 200) early = MathF.Min(early, ahead);
        }
        Assert.True(early > 45, $"only {early} m ahead");
        Assert.False(world.Prepare(new(1900, 0, 0)));
        for (var i = 0; i < 500 && !world.Prepare(new(1900, 0, 0)); i++) { session.Tick(1 / 60f); Thread.Sleep(2); }
        Assert.Contains("Box 38", There(session));
        Assert.Contains("Box 20", There(session));
    }

    [Fact]
    public void WhatPointsAtEachOther_StillDoes_WhereverItIs()
    {
        var (scene, camera, _) = Line();
        Entity Box(int i) => scene.All().First(e => e.Name == $"Box {i}");
        var keeper = new Keeper { box = Box(10), boxes = [Box(1), Box(10)], solid = Box(10).Get<Collider>() };
        Put(scene, "Keeper", null, default, keeper);
        Box(10).Add(new Watcher { other = keeper.Entity });         // something that always stays
        Box(9).Add(new Watcher { other = Box(10), look = Box(10).Get<MeshRenderer>() });       // something in another cell
        using var session = new GameSession(SceneFile.Copy(scene));
        scene = session.Scene;
        camera = scene.All().First(e => e.Name == "Main Camera");
        keeper = scene.All().Select(e => e.Get<Keeper>()).OfType<Keeper>().Single();
        Assert.Null(keeper.box!.Scene);
        Assert.Same(Box(1), keeper.boxes[0]);
        for (var again = 0; again < 2; again++)
        {
            camera.Transform.Position = new(500, 1, 0);
            Until(session, () => There(session).Contains("Box 9") && There(session).Contains("Box 10") && !There(session).Contains("Box 0"));
            Run(session, 3);
            Assert.Same(Box(10), keeper.box);
            Assert.Same(Box(10), keeper.boxes[1]);
            Assert.Same(Box(10).Get<Collider>(), keeper.solid);
            Assert.True(Box(10).Get<Watcher>() is { starts: 1, saw: true } w && w.other == keeper.Entity);
            Assert.Same(Box(10), Box(9).Get<Watcher>()!.other);
            Assert.Same(Box(10).Get<MeshRenderer>(), Box(9).Get<Watcher>()!.look);
            camera.Transform.Position = new(0, 1, 0);
            Until(session, () => There(session).Order().SequenceEqual(new[] { "Box 0", "Box 1", "Box 2" }));
        }
    }

    [Fact]
    public void WhatChanged_IsStillSo_AndTicksAreSaved()
    {
        var (scene, camera, _) = Line();
        Put(scene, "Box saved", scene.All().First(e => e.Name == "Boxes"), new(60, 0, 0), new MeshRenderer(), new SaveThis { Place = true, Destroyed = true });
        Entity? Box(string name) => camera.Scene!.All().FirstOrDefault(e => e.Name == name);
        var first = SceneFile.Copy(scene);
        using var session = new GameSession(first, again: () => SceneFile.Copy(scene));
        camera = first.All().First(e => e.Name == "Main Camera");
        session.Tick(1 / 60f);
        ScriptRunner.QueueDestroy(Box("Box 1")!);
        Box("Box 2")!.Transform.Position = new(100, 3, 0);
        Box("Box saved")!.Transform.Position = new(61, 4, 0);
        session.Tick(1 / 60f);
        camera.Transform.Position = new(600, 1, 0);
        Until(session, () => Box("Box 0") is null && Box("Box saved") is null);
        Assert.True(SavedGame.Save("far"));
        camera.Transform.Position = new(0, 1, 0);
        Until(session, () => Box("Box 0") is not null && Box("Box saved") is not null && Box("Box 2") is not null);
        Assert.Null(Box("Box 1"));
        Assert.Equal(3, Box("Box 2")!.Transform.Position.Y);
        Assert.Equal(4, Box("Box saved")!.Transform.Position.Y);

        Assert.True(SavedGame.Load("far"));
        Until(session, () => session.Scene != first);
        camera = session.Scene.All().First(e => e.Name == "Main Camera");
        camera.Transform.Position = new(0, 1, 0);
        Until(session, () => Box("Box saved") is not null && Box("Box 1") is not null);
        Assert.Equal(4, Box("Box saved")!.Transform.Position.Y);        // it was ticked
        Assert.NotNull(Box("Box 1"));                                   // it wasn't
    }

    [Fact]
    public void AMoverThatStaysWithThePlayer_IsNotTakenAway()
    {
        var (scene, camera, _) = Line();
        scene.All().First(e => e.Name == "Box 0").Add(new Rigidbody { UseGravity = false });
        using var session = new GameSession(scene);
        var box = scene.All().First(e => e.Name == "Box 0");
        for (var x = 0f; x < 400; x += 4)
        {
            camera.Transform.Position = new(x, 1, 0);
            box.Transform.Position = new(x, 0, 5);
            session.Tick(1 / 60f);
        }
        Assert.Same(scene, box.Scene);
        Until(session, () => !There(session).Contains("Box 1"));
        box.Transform.Position = new(0, 0, 5);
        Until(session, () => !There(session).Contains("Box 0"));
    }

    [Fact]
    public void FarCells_AreSeenAsSimplerMeshes_InTheSamePlace()
    {
        var (scene, camera, world) = Line(6);
        var top = world.Entity!;
        (top.Transform.Position, top.Transform.Rotation, top.Transform.Scale) = (new(5, 0, 3), new(0, 30, 0), new(1.5f));
        var ball = Put(scene, "Ball", top, new(200, 2, 0), new MeshRenderer { Shape = PrimitiveShape.Sphere, Properties = { ["Color"] = [1, 0, 0, 1] } });
        var was = StreamedWorld.BoundsOf(ball);
        using var session = new GameSession(scene);
        List<Entity> Far() => [.. scene.All().Where(c => c.Get<FarMesh>() is not null)];
        Entity? Red() => Far().SingleOrDefault(f => f.Get<MeshRenderer>()!.Properties.TryGetValue("Color", out var c) && c is [1, 0, 0, 1]);
        Until(session, () => Red() is not null);
        var red = Red()!;
        Assert.All(Far(), f => Assert.True(StreamedWorld.BoundsOf(f).Min.X > 90));
        var centre = Vector3.Transform(red.Get<MeshRenderer>()!.Mesh().Bounds.Center, red.Transform.WorldMatrix());
        Assert.True(Vector3.Distance(centre, was.Center) < .15f, $"{centre} against {was}");
        Assert.InRange(red.Get<MeshRenderer>()!.Mesh().TriangleCount, 12, Primitives.Get(PrimitiveShape.Sphere).TriangleCount / 3);
        // Everything is seen once: as itself, or in a stand-in.
        var boxes = Far().Where(f => f != red).Sum(f => f.Get<MeshRenderer>()!.Mesh().TriangleCount) / 12;
        Assert.Equal(6, boxes + There(session).Count);
        camera.Transform.Position = was.Center;
        Until(session, () => Red() is null);
        Assert.Single(scene.All(), e => e.Name == "Ball");
    }

    [Fact]
    public void TheNavigationMesh_CoversTheWholeWorld()
    {
        var (scene, _, _) = Line(10);
        Put(scene, "Navigation", null, default, new NavMeshSurface());
        var folder = scene.All().First(e => e.Name == "Boxes");
        for (var i = 0; i < 10; i++)
        {
            var floor = Put(scene, $"Floor {i}", folder, new(i * 50, -1, 0), new MeshRenderer(), Collider.Box());
            floor.Transform.Scale = new(50, 1, 20);
        }
        using var session = new GameSession(scene);
        Assert.DoesNotContain(scene.All(), e => e.Name == "Floor 9");
        Assert.True(NavMesh.SamplePosition(new(450, 0, 5), 2, out _));
        var path = NavMesh.CalculatePath(new(0, 0, 5), new(450, 0, 5));
        Assert.Equal(450, path.Corners[^1].X, 1f);
    }

    /// <summary>12,000 solid objects over 1.2 km, with the camera flying across at 40 m/s: no frame may take long, and streaming must be much cheaper than having it all.</summary>
    [Fact]
    public void ABigWorld_StreamsWithoutHitches()
    {
        static Scene Big(bool streamed)
        {
            var random = new Random(3);
            var scene = new Scene { Name = "Big" };
            Put(scene, "Main Camera", null, new(-600, 10, 0), new Camera());
            var top = Put(scene, "World", null, default, streamed ? [new StreamedWorld { CellSize = 60, Distance = 150 }] : []);
            for (var i = 0; i < 12000; i++)
                Put(scene, "Thing", top, new(random.NextSingle() * 1200 - 600, 0, random.NextSingle() * 1200 - 600), new MeshRenderer { Properties = { ["Color"] = [i % 5 / 5f, .5f, .5f, 1] } }, Collider.Box());
            return scene;
        }
        (double Typical, double Late, double Worst, double Start) Measure(bool streamed, int frames, bool far = true)
        {
            var scene = Big(streamed);
            if (streamed) scene.Roots[1].Get<StreamedWorld>()!.FarView = far;
            var watch = Stopwatch.StartNew();
            using var session = new GameSession(scene);
            var start = watch.Elapsed.TotalMilliseconds;
            session.Tick(1 / 60f);
            var camera = scene.Roots[0];
            var times = new List<double>();
            for (var i = 0; i < frames; i++)
            {
                camera.Transform.Position += new Vector3(40 / 60f, 0, 0);
                watch.Restart();
                session.Tick(1 / 60f);
                times.Add(watch.Elapsed.TotalMilliseconds);
                Thread.Sleep(1);
            }
            times.Sort();
            return (times[times.Count / 2], times[(int)(times.Count * .99)], times[^1], start);
        }
        var all = Measure(false, 120);
        var parts = Measure(true, 600);
        _out.WriteLine($"MEASURED without the far view: {Measure(true, 200, far: false)}");
        _out.WriteLine($"MEASURED all: {all}; streamed: {parts}");
        Assert.True(parts.Typical < all.Typical / 2, $"{parts.Typical} against {all.Typical}");
        Assert.True(parts.Late < all.Late, $"{parts.Late} against {all.Late}");
    }
}
