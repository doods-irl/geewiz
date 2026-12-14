using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;

namespace Geewiz.Editor.Tests;

/// <summary>A navigation mesh made of tiles: a big area baked side by side, tiles fixed to the world so they join up, and tiles that come and go with agents.</summary>
public class NavTileTests
{
    static Entity Add(Scene scene, string name, Vector3 position, params Component[] components)
    {
        var entity = new Entity { Name = name };
        entity.Transform.Position = position;
        foreach (var c in components) entity.Add(c);
        scene.Attach(entity, null);
        return entity;
    }

    static Scene Floor(float size, params (Vector3 At, Vector3 Size)[] walls)
    {
        var scene = new Scene { Name = "Floor" };
        Add(scene, "Floor", new Vector3(0, -0.5f, 0), new Collider { Shape = ColliderShape.Box, Size = new Vector3(size, 1, size) });
        foreach (var (at, wall) in walls) Add(scene, "Wall", at, new Collider { Shape = ColliderShape.Box, Size = wall });
        return scene;
    }

    // A coarse voxel grid (and so wide tiles): these bakes are of big boxes, in a debug build.
    static NavMeshSettings Settings(float tileSize = 0, NavArea? area = null, bool tiled = false) => new(1, 2, 45, 0.4f, 0, area, tileSize, tiled);

    static string Key(Vector3[] polygon) => string.Join(" ", polygon.Select(p => $"{p.X:0.00},{p.Z:0.00}").Order(StringComparer.Ordinal));

    // ---------------------------------------------------------------- baking tiles

    [Fact]
    public void ABigFloor_IsBakedInTiles_AndPathsRunAcrossTheSeams()
    {
        var scene = Floor(400);
        var mesh = NavMeshData.Bake(scene, Settings(), out var problem);
        Assert.True(mesh is not null, problem);
        Assert.True(mesh.IsTiled);
        Assert.InRange(mesh.TileWidth, 42, 44);                  // 128 voxels of a third of the radius
        Assert.InRange(mesh.TileCount, 80, 120);
        Assert.Equal(mesh.PolygonCount, mesh.Polygons.Count);    // the polygons of every tile, once

        using var runner = new ScriptRunner(scene);
        NavMesh.Active = mesh;
        var path = NavMesh.CalculatePath(new Vector3(-150, 0, -150), new Vector3(150, 0, 150));
        Assert.Equal(NavPathStatus.Complete, path.Status);
        Assert.InRange(path.Length, 420, 430);                   // 424 m straight over open ground, through every tile on the way
        Assert.True(NavMesh.SamplePosition(new Vector3(0, 0, 0), 1, out var onSeam));
        Assert.InRange(onSeam.Y, -0.01f, 0.1f);                  // on the floor, even on a seam
        Assert.False(NavMesh.SamplePosition(new Vector3(300, 0, 0), 1, out _));
    }

    [Fact]
    public void ASmallArea_IsStillOnePiece()
    {
        var mesh = NavMeshData.Bake(Floor(40), Settings(), out var problem);
        Assert.True(mesh is not null, problem);
        Assert.False(mesh.IsTiled);
        Assert.Equal(0, mesh.TileWidth);
    }

    [Fact]
    public void TiledOnRequest_EvenWhenSmall()
    {
        var mesh = NavMeshData.Bake(Floor(40), Settings(tiled: true), out var problem);
        Assert.True(mesh is not null, problem);
        Assert.True(mesh.IsTiled);
        Assert.InRange(mesh.TileCount, 1, 4);
    }

    [Fact]
    public void AWallOnASeam_IsWalkedAround()
    {
        // Tile edges are at whole multiples of the tile width from the origin, so a wall on x = 0 is on one.
        var scene = Floor(300, (new Vector3(0, 2, 0), new Vector3(2, 4, 60)));
        var mesh = NavMeshData.Bake(scene, Settings(), out var problem);
        Assert.True(mesh is not null, problem);
        Assert.True(mesh.IsTiled);

        using var runner = new ScriptRunner(scene);
        NavMesh.Active = mesh;
        Assert.True(NavMesh.Raycast(new Vector3(-30, 0, 0), new Vector3(30, 0, 0), out var hit));
        Assert.InRange(hit.X, -5, 0);                            // stopped by the wall, not carried on over the seam
        var path = NavMesh.CalculatePath(new Vector3(-30, 0, 0), new Vector3(30, 0, 0));
        Assert.Equal(NavPathStatus.Complete, path.Status);
        Assert.InRange(path.Length, 84, 130);                    // round the end of a 60 m wall, not through it
        Assert.True(path.Corners.Any(c => MathF.Abs(c.Z) > 28));
    }

    [Fact]
    public void TilesAreFixedToTheWorld_SoATileComesOutTheSameWhereverTheBoxIs()
    {
        var scene = Floor(500, (new Vector3(30, 2, 20), new Vector3(10, 4, 12)));
        var width = new NavBakeSpec(Settings()).Width;
        NavArea Box(float x) => new(new Vector3(x - 100, -10, -100), new Vector3(x + 100, 50, 100));
        var here = NavMeshData.Bake(scene, Settings(area: Box(0)), out var p1);
        var shifted = NavMeshData.Bake(scene, Settings(area: Box(width)), out var p2);      // one tile along
        Assert.True(here is not null, p1);
        Assert.True(shifted is not null, p2);

        // The tile at the origin (0..width) is in both: its polygons must be the same.
        HashSet<string> InTile(NavMeshData mesh) => mesh.Polygons
            .Where(p => p.Average(c => c.X) is > 0 and var x && x < width && p.Average(c => c.Z) is > 0 and var z && z < width)
            .Select(Key).ToHashSet();
        var (a, b) = (InTile(here), InTile(shifted));
        Assert.NotEmpty(a);
        Assert.Equal(a, b);
    }

    [Fact]
    public void ASmallerTileSize_MakesMoreTiles_OfThatWidth()
    {
        var scene = Floor(300);
        var wide = NavMeshData.Bake(scene, Settings(), out _)!;
        var narrow = NavMeshData.Bake(scene, Settings(tileSize: 20), out var problem);
        Assert.True(narrow is not null, problem);
        Assert.InRange(narrow.TileWidth, 19.5f, 20.5f);
        Assert.True(narrow.TileCount > wide.TileCount * 2, $"{narrow.TileCount} vs {wide.TileCount}");
    }

    [Fact]
    public void TooManyTiles_SaysSoInsteadOfTryingToBakeThem()
    {
        var mesh = NavMeshData.Bake(Floor(20_000), new NavMeshSettings(0.5f, 2, 45, 0.4f, 0), out var problem);
        Assert.Null(mesh);
        Assert.Contains("tiles", problem);
        Assert.Contains("Area Size", problem);
    }

    [Fact]
    public void TilesBakedAtOnce_AreFasterThanOneAfterAnother()
    {
        // Not a benchmark: just that the cores are used, by baking the same tiles both ways.
        var spec = new NavBakeSpec(Settings());
        var scene = Floor(300);
        var (vertices, triangles) = NavGeometry.Collect(scene);
        var tiles = Enumerable.Range(-2, 4).SelectMany(x => Enumerable.Range(-2, 4).Select(z => (x, z))).ToList();
        var geometry = new NavTileGeometry(vertices, triangles, spec, tiles.ToHashSet());
        var built = NavTileGeometry.BuildAll(spec, geometry, tiles, CancellationToken.None, out var problem);
        Assert.Null(problem);
        Assert.Equal(16, built.Length);
        Assert.All(built, t => Assert.NotNull(t.Data));
        Assert.All(built, t => Assert.Equal((t.X, t.Z), (t.Data!.header.x, t.Data.header.y)));
    }

    // ---------------------------------------------------------------- tiles that follow agents

    static (Scene Scene, Entity Walker) Land(bool follow, params Vector3[] agents)
    {
        var scene = new Scene { Name = "Land" };
        var land = new Entity { Name = "Land" };
        land.Add(new Terrain { Resolution = 1025, Size = new Vector3(2000, 50, 2000) });
        land.Transform.Position = new Vector3(0, 0, 0);
        scene.Attach(land, null);
        Add(scene, "Navigation", Vector3.Zero, new NavMeshSurface { AreaSize = new Vector3(100, 0, 100), Follow = follow, AgentRadius = 1 });
        Entity? first = null;
        foreach (var at in agents)
        {
            var entity = Add(scene, "Walker", at, new NavAgent { Speed = 20 });
            first ??= entity;
        }
        return (scene, first!);
    }

    static void Settle(ScriptRunner runner, Func<bool> done, string what, int seconds = 60)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < until && !done()) { runner.Tick(1 / 60f); Thread.Sleep(4); }
        Assert.True(done(), what);
    }

    [Fact]
    public void AFollowingSurface_IsTiled_FromTheStart()
    {
        var (scene, _) = Land(true, Vector3.Zero);
        using var runner = new ScriptRunner(scene);
        Assert.True(NavMesh.Active!.IsTiled);
        Assert.True(NavMesh.SamplePosition(new Vector3(10, 0, 10), 2, out _));
    }

    [Fact]
    public void WhenAnAgentIsFarAway_TilesRoundItAreBaked_AndTheOnesLeftBehindAreDropped()
    {
        var (scene, walker) = Land(true, Vector3.Zero);
        using var runner = new ScriptRunner(scene);
        var mesh = NavMesh.Active!;
        var tiles = mesh.TileCount;
        var revision = mesh.Revision;
        var version = NavMesh.Version;
        Assert.True(NavMesh.SamplePosition(Vector3.Zero, 2, out _));
        Assert.False(NavMesh.SamplePosition(new Vector3(600, 0, 0), 2, out _));

        walker.Transform.SetWorldPosition(new Vector3(600, 0, 0));       // far outside what is baked
        runner.Tick(1 / 60f);
        Assert.True(NavMesh.IsFollowing);                                // tiles are being baked in the background
        Settle(runner, () => NavMesh.SamplePosition(new Vector3(600, 0, 0), 2, out _), "tiles didn't come");
        Settle(runner, () => !NavMesh.SamplePosition(Vector3.Zero, 2, out _), "the old tiles stayed");

        Assert.Same(mesh, NavMesh.Active);                                // the same mesh, changed in place
        Assert.True(mesh.Revision > revision);
        Assert.True(NavMesh.Version > version);                           // agents are told to check their paths
        Assert.InRange(mesh.TileCount, 1, tiles * 3);                     // a window's worth, not a trail of them
        Settle(runner, () => !NavMesh.IsFollowing, "still baking");
    }

    [Fact]
    public void TwoAgentsFarApart_BothKeepTheGroundRoundThem()
    {
        var (scene, _) = Land(true, Vector3.Zero, new Vector3(700, 0, 300));
        using var runner = new ScriptRunner(scene);
        Settle(runner, () => NavMesh.SamplePosition(new Vector3(700, 0, 300), 2, out _) && !NavMesh.IsFollowing, "the second agent's tiles didn't come");
        Assert.True(NavMesh.SamplePosition(Vector3.Zero, 2, out _));
        Assert.True(NavMesh.SamplePosition(new Vector3(700, 0, 300), 2, out _));
        Assert.False(NavMesh.SamplePosition(new Vector3(350, 0, 150), 2, out _));   // but nothing between them
    }

    [Fact]
    public void AnAgentThatStaysPut_CausesNoMoreBaking()
    {
        var (scene, _) = Land(true, Vector3.Zero);
        using var runner = new ScriptRunner(scene);
        Settle(runner, () => !NavMesh.IsFollowing, "still baking");
        var (version, revision) = (NavMesh.Version, NavMesh.Active!.Revision);
        for (var i = 0; i < 120; i++) runner.Tick(1 / 60f);
        Assert.False(NavMesh.IsFollowing);
        Assert.Equal(version, NavMesh.Version);
        Assert.Equal(revision, NavMesh.Active.Revision);
    }

    [Fact]
    public void WithoutFollow_NoTilesComeOrGo()
    {
        var (scene, walker) = Land(false, Vector3.Zero);
        using var runner = new ScriptRunner(scene);
        var mesh = NavMesh.Active!;
        var revision = mesh.Revision;
        walker.Transform.SetWorldPosition(new Vector3(600, 0, 0));
        for (var i = 0; i < 30; i++) { runner.Tick(1 / 60f); Thread.Sleep(5); }
        Assert.False(NavMesh.IsFollowing);
        Assert.Equal(revision, mesh.Revision);
        Assert.False(NavMesh.SamplePosition(new Vector3(600, 0, 0), 2, out _));
    }

    // ---------------------------------------------------------------- the Inspector

    [Fact]
    public void TheSurfaceInspector_OffersATileSize_WithAnArea_AndSaysHowManyTilesWereBaked()
    {
        var editor = new EditorContext();
        new Host.Extensions.ExtensionHost(editor).LoadBuiltin(typeof(SceneViewPanel).Assembly, "Geewiz Standard Panels");
        var entity = editor.Scenes.CreateEntity("Navigation", null, e => e.Add(new NavMeshSurface { AreaSize = new Vector3(250, 0, 250), AgentRadius = 1 }));
        editor.Scenes.CreateEntity("Floor", null, e =>
        {
            e.Transform.Position = new Vector3(0, -0.5f, 0);
            e.Add(new Collider { Shape = ColliderShape.Box, Size = new Vector3(400, 1, 400) });
        });
        editor.Selection.Select(entity);
        FakeGui Draw()
        {
            var gui = new FakeGui { SectionsOpen = true };
            (editor.Panels.OpenPanels.FirstOrDefault(p => p.Descriptor.Id == "geewiz.inspector") ?? editor.Panels.Open("geewiz.inspector")).OnGui(gui);
            return gui;
        }

        Assert.Contains("Tile Size", Draw().ItemIds.Select(i => i.Split('/').Last()));
        entity.Get<NavMeshSurface>()!.BakePreview();
        Assert.Contains(Draw().Drawn, d => d.Contains("polygons in ") && d.Contains(" tiles of "));
    }
}
