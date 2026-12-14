using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;

namespace Geewiz.Editor.Tests;

/// <summary>Navigation on big maps: baking a box of the world (a terrain gives just the ground in it, at full resolution), the large-terrain default, and an area that follows an agent.</summary>
public class NavAreaTests
{
    static (Scene Scene, Entity Entity, Terrain Terrain) World(int resolution, Vector3 size, Action<Terrain>? setup = null, Vector3? at = null)
    {
        var scene = new Scene { Name = "World" };
        var entity = new Entity { Name = "Terrain" };
        entity.Transform.Position = at ?? Vector3.Zero;
        var terrain = new Terrain { Resolution = resolution, Size = size };
        setup?.Invoke(terrain);
        entity.Add(terrain);
        scene.Attach(entity, null);
        return (scene, entity, terrain);
    }

    static Entity Add(Scene scene, string name, Vector3 position, params Component[] components)
    {
        var entity = new Entity { Name = name };
        entity.Transform.Position = position;
        foreach (var c in components) entity.Add(c);
        scene.Attach(entity, null);
        return entity;
    }

    static void Run(ScriptRunner runner, float seconds)
    {
        for (var t = 0f; t < seconds; t += 1 / 60f) runner.Tick(1 / 60f);
    }

    static void Hill(Terrain t, int cx, int cz, int radius, float height)
    {
        for (var z = cz - radius; z <= cz + radius; z++)
            for (var x = cx - radius; x <= cx + radius; x++)
            {
                var d = MathF.Sqrt((x - cx) * (x - cx) + (z - cz) * (z - cz)) / radius;
                if (d < 1) t.SetHeightAtGrid(x, z, height * (1 - d));
            }
        t.Refresh();
    }

    // ---------------------------------------------------------------- the terrain's triangles in a box

    [Fact]
    public void ABoxOfTerrain_GivesItsCellsAtFullResolution_NotAFewerPoints()
    {
        var (_, _, terrain) = World(2049, new Vector3(2000, 100, 2000));
        // cells are 0.976 m; a 100 m box holds about 103 × 103 of them
        var triangles = terrain.NavTriangles(new Vector3(-50, 0, -50), new Vector3(50, 100, 50));
        Assert.InRange(triangles.Length, 2 * 100 * 100, 2 * 106 * 106);
        Assert.All(triangles, t => Assert.InRange(t.A.X, -52, 52));
        // the whole map through the collision list is still decimated
        Assert.InRange(terrain.CollisionTriangles().Length, 400_000, 600_000);
    }

    [Fact]
    public void TriangleHeights_AreTheGroundsHeights_AndTilesOutsideTheBoxAreNeverLoaded()
    {
        var (_, _, terrain) = World(2049, new Vector3(2000, 100, 2000));
        Hill(terrain, 1024, 1024, 60, 40);
        var loaded = terrain.Data.LoadedTiles;
        var triangles = terrain.NavTriangles(new Vector3(-30, 0, -30), new Vector3(30, 100, 30));
        Assert.Equal(loaded, terrain.Data.LoadedTiles); // reading was by rectangle: (those tiles were loaded by the hill already)
        foreach (var t in triangles.Take(200)) Assert.Equal(terrain.HeightAtLocal(t.A.X, t.A.Z), t.A.Y, 2);
        Assert.Contains(triangles, t => t.A.Y > 30);

        var (_, _, fresh) = World(2049, new Vector3(2000, 100, 2000));
        fresh.NavTriangles(new Vector3(-30, 0, -30), new Vector3(30, 100, 30));
        Assert.Equal(0, fresh.Data.LoadedTiles);        // a flat terrain stays unallocated, and nothing outside the box is touched
    }

    [Fact]
    public void ABoxMissingTheTerrain_GivesNothing_AndAHugeOneIsThinnedToTheCap()
    {
        var (_, _, terrain) = World(1025, new Vector3(1000, 50, 1000));
        Assert.Empty(terrain.NavTriangles(new Vector3(600, 0, 0), new Vector3(700, 50, 100)));
        var all = terrain.NavTriangles(new Vector3(-600, 0, -600), new Vector3(600, 50, 600), maxTriangles: 100_000);
        Assert.InRange(all.Length, 40_000, 100_000);
        Assert.Equal(1000, all.Max(t => t.C.X) - all.Min(t => t.A.X), 2);  // thinner, but it still reaches both edges
    }

    [Fact]
    public void Collect_WithAnArea_TakesTheGroundInItAndTheCollidersThatTouchIt()
    {
        var (scene, _, terrain) = World(1025, new Vector3(1000, 50, 1000), at: new Vector3(100, 5, 0));
        Add(scene, "Near", new Vector3(110, 8, 10), Collider.Box(new Vector3(2, 2, 2)));
        Add(scene, "Far", new Vector3(400, 8, 10), Collider.Box(new Vector3(2, 2, 2)));
        var area = new NavArea(new Vector3(60, -10, -40), new Vector3(140, 100, 40));
        var (vertices, triangles) = NavGeometry.Collect(scene, area);
        var near = vertices.Where(v => v.X is > 108 and < 112 && v.Z is > 8 and < 12).ToList();
        Assert.NotEmpty(near);                                              // the box that touches it
        Assert.DoesNotContain(vertices, v => v.X is > 398 and < 402);       // the one that doesn't
        var groundVertices = vertices.Where(v => v.Y < 7.5f || near.Count == 0).ToList();
        Assert.True(vertices.Min(v => v.X) > 55 && vertices.Max(v => v.X) < 145, $"{vertices.Min(v => v.X)}..{vertices.Max(v => v.X)}"); // only the ground round the area, in the world
        Assert.InRange(triangles.Count / 3, 2 * 75 * 75, 2 * 95 * 95);
        _ = terrain;
        _ = groundVertices;
    }

    // ---------------------------------------------------------------- baking a box

    static NavMeshSurface Surface(Scene scene, Vector3 at, Vector3 area, bool follow = false)
    {
        var entity = Add(scene, "Navigation", at, new NavMeshSurface { AreaSize = area, Follow = follow, AgentRadius = 1 }); // a coarser voxel grid: these bakes are of big boxes
        return entity.Get<NavMeshSurface>()!;
    }

    [Fact]
    public void ABigTerrain_IsBakedInTheBoxAroundTheSurface_AndPathsStayInIt()
    {
        var (scene, _, _) = World(2049, new Vector3(2000, 100, 2000), t => Hill(t, 1024, 1024, 40, 6));
        Surface(scene, new Vector3(0, 0, 0), new Vector3(120, 0, 120));
        var mesh = NavMeshData.Bake(scene, NavMeshSurface.Of(scene)!.Settings, out var problem);
        Assert.True(mesh is not null, problem);
        Assert.InRange(mesh.PolygonCount, 5, 20_000);
        Assert.InRange(mesh.Bounds.Min.X, -90, -50);   // the box is rounded out to whole tiles (85 m for this agent)
        Assert.InRange(mesh.Bounds.Max.X, 50, 90);
        Assert.InRange(mesh.BakeMilliseconds, 0, 30_000);

        using var runner = new ScriptRunner(scene);
        Assert.True(NavMesh.SamplePosition(new Vector3(30, 0, 30), 3, out _));
        Assert.False(NavMesh.SamplePosition(new Vector3(300, 0, 300), 3, out _));  // the map goes on, the mesh doesn't
        var path = NavMesh.CalculatePath(new Vector3(-40, 0, -40), new Vector3(40, 0, 40));
        Assert.Equal(NavPathStatus.Complete, path.Status);
        Assert.True(path.Length > 100);                                          // round or over the hill
    }

    [Fact]
    public void ABigTerrain_WithNoAreaSize_IsBakedFiveHundredMetresRoundTheSurface_ForAFiniteBake()
    {
        var (scene, _, _) = World(1025, new Vector3(2000, 100, 2000));
        var surface = Surface(scene, new Vector3(0, 0, 0), Vector3.Zero);
        Assert.Equal(new Vector3(512, 0, 512), surface.EffectiveAreaSize);
        using var runner = new ScriptRunner(scene);
        var mesh = NavMesh.Active;
        Assert.NotNull(mesh);
        Assert.InRange(mesh.Bounds.Max.X - mesh.Bounds.Min.X, 480, 620);  // whole tiles round the 512 m box
        Assert.False(NavMesh.SamplePosition(new Vector3(800, 0, 0), 3, out _));
    }

    [Fact]
    public void ASmallScene_WithNoAreaSize_StillBakesEverything()
    {
        var scene = new Scene { Name = "Small" };
        Add(scene, "Floor", new Vector3(0, -0.5f, 0), new Collider { Shape = ColliderShape.Box, Size = new Vector3(2000, 1, 2000) });
        var surface = Surface(scene, Vector3.Zero, Vector3.Zero);
        Assert.Null(surface.EffectiveAreaSize);
        Assert.Null(surface.Settings.Area);
        var (small, _, _) = World(257, new Vector3(100, 10, 100));
        Assert.Null(Surface(small, Vector3.Zero, Vector3.Zero).EffectiveAreaSize);
    }

    [Fact]
    public void GroundSteeperThanTheMaxSlope_IsLeftOutOfTheBox()
    {
        var (scene, _, _) = World(1025, new Vector3(500, 100, 500), t => Hill(t, 512, 512, 24, 90)); // a 12 m wide spike 90 m tall: far too steep
        var surface = Surface(scene, Vector3.Zero, new Vector3(100, 0, 100));
        var mesh = NavMeshData.Bake(scene, surface.Settings, out var problem)!;
        Assert.NotNull(mesh);
        using var runner = new ScriptRunner(scene);
        Assert.False(NavMesh.SamplePosition(new Vector3(0, 40, 0), 2, out _));    // not up the spike
        Assert.True(NavMesh.SamplePosition(new Vector3(40, 0, 0), 2, out _));    // but the flats are
    }

    [Fact]
    public void AnAreaWithNothingInIt_SaysSo()
    {
        var (scene, _, _) = World(1025, new Vector3(1000, 50, 1000));
        var surface = Surface(scene, new Vector3(5000, 0, 5000), new Vector3(100, 0, 100));
        Assert.Null(NavMeshData.Bake(scene, surface.Settings, out var problem));
        Assert.Contains("inside the baked area", problem);
    }

    [Fact]
    public void ARebuildAroundAPoint_MovesTheBakedBox()
    {
        var (scene, _, _) = World(1025, new Vector3(2000, 50, 2000));
        Surface(scene, Vector3.Zero, new Vector3(100, 0, 100));
        using var runner = new ScriptRunner(scene);
        Assert.False(NavMesh.SamplePosition(new Vector3(600, 0, 0), 3, out _));
        var version = NavMesh.Version;
        Assert.True(NavMesh.Rebuild(new Vector3(600, 0, 0)));
        Assert.True(NavMesh.Version > version);
        Assert.True(NavMesh.SamplePosition(new Vector3(600, 0, 0), 3, out _));
        Assert.False(NavMesh.SamplePosition(new Vector3(0, 0, 0), 3, out _));
    }

    // ---------------------------------------------------------------- following an agent

    [Fact]
    public void WithFollow_TheBoxGoesWithAnAgentOverAMapBiggerThanItself_InTheBackground()
    {
        var (scene, _, _) = World(2049, new Vector3(2000, 50, 2000));
        Surface(scene, Vector3.Zero, new Vector3(100, 0, 100), follow: true);
        var agent = Add(scene, "Walker", new Vector3(0, 0, 0), new NavAgent { Speed = 25, StoppingDistance = 0.5f });
        using var runner = new ScriptRunner(scene);
        var nav = agent.Get<NavAgent>()!;
        Assert.InRange(NavMesh.Active!.Settings.Area!.Value.Centre.X, -1, 1);

        // Walking 45 m out takes the agent out of the middle third of the box, which starts a bake round it; the old mesh serves until the new one is ready.
        Assert.True(nav.SetDestination(new Vector3(45, 0, 0)));
        var until = DateTime.UtcNow.AddSeconds(60);
        while (DateTime.UtcNow < until && !(NavMesh.Active!.Settings.Area!.Value.Centre.X > 20)) { runner.Tick(1 / 60f); Thread.Sleep(5); }
        Assert.True(NavMesh.Active!.Settings.Area!.Value.Centre.X > 20, "the box didn't follow");

        // From there it can be sent on in legs: each starts inside the box, each takes the box further.
        for (var leg = 1; leg <= 4; leg++)
        {
            while (DateTime.UtcNow < until && (nav.State == NavAgentState.Moving || NavMesh.IsFollowing)) { runner.Tick(1 / 60f); Thread.Sleep(3); }
            var target = agent.Transform.WorldPosition() + new Vector3(25, 0, 0);
            Assert.True(nav.SetDestination(target), $"no path to {target} with the box round {NavMesh.Active!.Settings.Area!.Value.Centre}");
        }
        while (DateTime.UtcNow < until && nav.State == NavAgentState.Moving) { runner.Tick(1 / 60f); Thread.Sleep(3); }
        Assert.Equal(NavAgentState.Arrived, nav.State);
        Assert.InRange(agent.Transform.WorldPosition().X, 135, 160);                 // 140 m from where it started, over a box 100 m wide
    }

    [Fact]
    public void WithoutFollow_TheBoxStaysWhereItWas()
    {
        var (scene, _, _) = World(2049, new Vector3(2000, 50, 2000));
        Surface(scene, Vector3.Zero, new Vector3(100, 0, 100));
        var agent = Add(scene, "Walker", Vector3.Zero, new NavAgent { Speed = 25 });
        using var runner = new ScriptRunner(scene);
        agent.Get<NavAgent>()!.SetDestination(new Vector3(45, 0, 0));
        Run(runner, 3);
        Thread.Sleep(100);
        Run(runner, 0.2f);
        Assert.False(NavMesh.IsFollowing);
        Assert.InRange(NavMesh.Active!.Settings.Area!.Value.Centre.X, -1, 1);
    }

    // ---------------------------------------------------------------- the Inspector

    [Fact]
    public void TheSurfaceInspector_ShowsAreaSize_AndFollowWhenThereIsAnArea()
    {
        var editor = new EditorContext();
        new Host.Extensions.ExtensionHost(editor).LoadBuiltin(typeof(SceneViewPanel).Assembly, "Geewiz Standard Panels");
        var entity = editor.Scenes.CreateEntity("Navigation", null, e => e.Add(new NavMeshSurface()));
        editor.Selection.Select(entity);
        FakeGui Draw()
        {
            var gui = new FakeGui { SectionsOpen = true };
            (editor.Panels.OpenPanels.FirstOrDefault(p => p.Descriptor.Id == "geewiz.inspector") ?? editor.Panels.Open("geewiz.inspector")).OnGui(gui);
            return gui;
        }

        var plain = Draw();
        Assert.Contains("Area Size", plain.Drawn.Concat(plain.ItemIds.Select(i => i.Split('/').Last())));
        Assert.DoesNotContain("Follow", plain.ItemIds.Select(i => i.Split('/').Last()));

        entity.Get<NavMeshSurface>()!.AreaSize = new Vector3(200, 0, 200);
        Assert.Contains("Follow", Draw().ItemIds.Select(i => i.Split('/').Last()));

        var big = editor.Scenes.CreateEntity("Land", null, e => e.Add(new Terrain { Resolution = 1025, Size = new Vector3(2000, 50, 2000) }));
        entity.Get<NavMeshSurface>()!.AreaSize = Vector3.Zero;
        editor.Selection.Select(entity);
        var note = Draw();
        Assert.Contains(note.Drawn, d => d.StartsWith("A large terrain: only 512 m"));
        _ = big;
    }
}
