using System.Diagnostics;
using System.Numerics;
using DotRecast.Core.Numerics;
using DotRecast.Detour;
using DotRecast.Recast;
using DotRecast.Recast.Geom;

namespace Geewiz;

/// <summary>
/// How a navigation mesh is baked for an agent of a given size, and the grid of square tiles a big one is cut into. The grid is fixed to the world (a tile's
/// corner is a whole number of tile widths from the origin, and a tile is a whole number of voxels wide), so a tile comes out the same wherever the baked area
/// is, and tiles baked at different times join up.
/// </summary>
internal sealed class NavBakeSpec
{
    /// <summary>Most tiles a mesh can hold (a Detour polygon reference has to fit a tile number, a polygon number and a salt into 32 bits).</summary>
    public const int MaxTiles = 4096;

    /// <summary>Most polygons a tile can hold.</summary>
    public const int MaxPolysPerTile = 1024;

    /// <summary>How many voxels wide a tile is when none was asked for.</summary>
    const int AutomaticTileCells = 128;

    public readonly float Radius, Cell, CellHeight, Height, Climb, Slope;
    public readonly int TileCells, BorderCells;

    public NavBakeSpec(NavMeshSettings settings)
    {
        Radius = MathF.Max(settings.AgentRadius, 0.05f);
        Cell = settings.VoxelSize > 0.01f ? settings.VoxelSize : Math.Clamp(Radius / 3, 0.05f, 0.5f);
        CellHeight = MathF.Min(Cell / 2, 0.05f); // the mesh sits up to one cell height above the ground, so keep that small
        Height = MathF.Max(settings.AgentHeight, 0.2f);
        Climb = MathF.Max(settings.StepHeight, 0);
        Slope = Math.Clamp(settings.MaxSlope, 0, 89);
        TileCells = settings.TileSize > 0 ? Math.Max(16, (int)MathF.Round(settings.TileSize / Cell)) : AutomaticTileCells;
        BorderCells = (int)MathF.Ceiling(Radius / Cell) + 3;
    }

    /// <summary>How wide (and deep) a tile is, in metres.</summary>
    public float Width => TileCells * Cell;

    /// <summary>How far the voxels of a tile reach past its edge, in metres: the ground there shapes the tile's rim, but belongs to the next tile.</summary>
    public float Border => BorderCells * Cell;

    /// <summary>Whether a baked area of this size is cut into tiles: one that's more than a tile and a half across.</summary>
    public bool ShouldTile(float extentX, float extentZ) => MathF.Max(extentX, extentZ) > Width * 1.5f;

    /// <summary>
    /// The box rounded out to whole tiles, and to the border beyond them: everything a mesh made of those tiles needs to be read from the scene (a tile is baked
    /// whole, so reading only the box would leave the tiles at its edge half empty).
    /// </summary>
    public NavArea RoundOut(NavArea area)
    {
        var reach = Border + Cell;
        var (x0, z0) = TileAt(area.Min.X, area.Min.Z);
        var (x1, z1) = TileAt(area.Max.X, area.Max.Z);
        return new NavArea(new Vector3(x0 * Width - reach, area.Min.Y, z0 * Width - reach), new Vector3((x1 + 1) * Width + reach, area.Max.Y, (z1 + 1) * Width + reach));
    }

    /// <summary>The tile a point is in.</summary>
    public (int X, int Z) TileAt(float x, float z) => ((int)MathF.Floor(x / Width), (int)MathF.Floor(z / Width));

    /// <summary>The settings Recast wants for one piece (the whole area, as a single mesh).</summary>
    public RcConfig WholeConfig(bool detail) => new(RcPartition.WATERSHED, Cell, CellHeight, Slope, Height, Radius, Climb,
        8, 20, 12, 1.3f, 6, MathF.Max(Cell * 6, 0.9f), CellHeight, true, true, true, new RcAreaModification(63), detail);

    /// <summary>The settings Recast wants for a tile: voxels all round it, with a border.</summary>
    RcConfig TileConfig(bool detail) => new(true, TileCells, TileCells, BorderCells, RcPartition.WATERSHED, Cell, CellHeight, Slope, Height, Radius, Climb,
        8 * 8 * Cell * Cell, 20 * 20 * Cell * Cell, 12, 1.3f, 6, DetailSampleDistance, MathF.Max(CellHeight, 0.1f), true, true, true, new RcAreaModification(63), detail);

    /// <summary>
    /// How far apart the ground's height is sampled inside a polygon. An open tile is a single big polygon, and the cost of its height detail grows with the square of
    /// the samples in it, so this is coarse (at most about 8 samples across a tile): finer is wasted on ground that is only a metre or so between its own points anyway.
    /// </summary>
    float DetailSampleDistance => MathF.Max(Cell * 12, Width / 8);

    /// <summary>
    /// Bakes one tile from the triangles that touch it (flat: nine floats a triangle). Null when nothing in it can be walked on (with a
    /// <paramref name="problem"/> only if it went wrong). Touches no scene and no shared state, so tiles can be baked on any number of threads at once.
    /// </summary>
    public DtMeshData? BuildTile(float[] vertices, int[] triangles, int tileX, int tileZ, out string? problem)
    {
        problem = null;
        if (triangles.Length == 0) return null;
        var geometry = new RcSampleInputGeomProvider(vertices, triangles);
        // The grid starts at the world's origin: Recast places tile (x, z) at the box's corner plus that many tile widths.
        var low = new RcVec3f(0, geometry.GetMeshBoundsMin().Y, 0);
        var high = new RcVec3f(Width, geometry.GetMeshBoundsMax().Y + 0.01f, Width);
        RcBuilderResult built;
        try
        {
            built = new RcBuilder().Build(geometry, new RcBuilderConfig(TileConfig(true), low, high, tileX, tileZ), false);
        }
        catch (Exception)
        {
            try { built = new RcBuilder().Build(geometry, new RcBuilderConfig(TileConfig(false), low, high, tileX, tileZ), false); }
            catch (Exception e)
            {
                problem = $"A navigation tile couldn't be built: {e.Message}";
                return null;
            }
        }
        if (built.Mesh is not { npolys: > 0 }) return null;
        if (built.Mesh.npolys > MaxPolysPerTile)
        {
            problem = $"A navigation tile came to {built.Mesh.npolys} polygons, more than the {MaxPolysPerTile} a tile can hold: make the Voxel Size bigger or the Tile Size smaller.";
            return null;
        }
        return Make(built, tileX, tileZ);
    }

    /// <summary>The runtime form of what Recast built: polygons that can be walked on, with the tile's place in the grid.</summary>
    public DtMeshData? Make(RcBuilderResult built, int tileX, int tileZ)
    {
        var poly = built.Mesh;
        for (var i = 0; i < poly.npolys; i++)
        {
            poly.flags[i] = 1; // walkable
            poly.areas[i] = 0;
        }
        return DtNavMeshBuilder.CreateNavMeshData(new DtNavMeshCreateParams
        {
            verts = poly.verts, vertCount = poly.nverts, polys = poly.polys, polyAreas = poly.areas, polyFlags = poly.flags, polyCount = poly.npolys, nvp = poly.nvp,
            detailMeshes = built.MeshDetail?.meshes, detailVerts = built.MeshDetail?.verts, detailVertsCount = built.MeshDetail?.nverts ?? 0,
            detailTris = built.MeshDetail?.tris, detailTriCount = built.MeshDetail?.ntris ?? 0,
            tileX = tileX, tileZ = tileZ, tileLayer = 0,
            walkableHeight = Height, walkableRadius = Radius, walkableClimb = Climb, bmin = poly.bmin, bmax = poly.bmax, cs = poly.cs, ch = poly.ch, buildBvTree = true,
        });
    }

    /// <summary>A mesh with nothing in it yet but room for tiles of this grid.</summary>
    public DtNavMesh EmptyMesh()
    {
        var mesh = new DtNavMesh();
        var parameters = new DtNavMeshParams { orig = new RcVec3f(0, 0, 0), tileWidth = Width, tileHeight = Width, maxTiles = MaxTiles, maxPolys = MaxPolysPerTile };
        if (mesh.Init(parameters, 6).Failed()) throw new InvalidOperationException("The navigation mesh couldn't be set up for tiles.");
        return mesh;
    }
}

/// <summary>
/// The triangles of a stretch of ground sorted into the tiles they touch (counting the border), so each tile is baked from only its own handful rather than from
/// everything. Read-only once made, so tiles can be baked from it on many threads.
/// </summary>
internal sealed class NavTileGeometry
{
    readonly Dictionary<(int X, int Z), List<int>> _bins = [];
    readonly float[] _flat;

    /// <summary><paramref name="vertices"/> and <paramref name="triangles"/> as <see cref="NavGeometry.Collect"/> returns them (every triangle has its own three vertices).</summary>
    public NavTileGeometry(List<Vector3> vertices, List<int> triangles, NavBakeSpec spec, IReadOnlySet<(int X, int Z)> wanted)
    {
        _flat = new float[vertices.Count * 3];
        for (var i = 0; i < vertices.Count; i++)
        {
            _flat[i * 3] = vertices[i].X;
            _flat[i * 3 + 1] = vertices[i].Y;
            _flat[i * 3 + 2] = vertices[i].Z;
        }
        var width = spec.Width;
        var border = spec.Border + spec.Cell;
        for (var t = 0; t + 2 < triangles.Count; t += 3)
        {
            Vector3 a = vertices[triangles[t]], b = vertices[triangles[t + 1]], c = vertices[triangles[t + 2]];
            var x0 = (int)MathF.Floor((MathF.Min(a.X, MathF.Min(b.X, c.X)) - border) / width);
            var x1 = (int)MathF.Floor((MathF.Max(a.X, MathF.Max(b.X, c.X)) + border) / width);
            var z0 = (int)MathF.Floor((MathF.Min(a.Z, MathF.Min(b.Z, c.Z)) - border) / width);
            var z1 = (int)MathF.Floor((MathF.Max(a.Z, MathF.Max(b.Z, c.Z)) + border) / width);
            // A huge triangle (a floor) touches many tiles: walk the ones that were asked for rather than every tile it spans.
            if ((long)(x1 - x0 + 1) * (z1 - z0 + 1) > wanted.Count)
            {
                foreach (var tile in wanted)
                    if (tile.X >= x0 && tile.X <= x1 && tile.Z >= z0 && tile.Z <= z1) Add(tile, t);
                continue;
            }
            for (var z = z0; z <= z1; z++)
                for (var x = x0; x <= x1; x++)
                    if (wanted.Contains((x, z))) Add((x, z), t);
        }
    }

    void Add((int X, int Z) tile, int triangle)
    {
        if (!_bins.TryGetValue(tile, out var list)) _bins[tile] = list = [];
        list.Add(triangle);
    }

    /// <summary>The flat vertices and indices of the triangles that touch a tile; empty when none do.</summary>
    public (float[] Vertices, int[] Triangles) For(int x, int z)
    {
        if (!_bins.TryGetValue((x, z), out var list)) return ([], []);
        var vertices = new float[list.Count * 9];
        var indices = new int[list.Count * 3];
        for (var i = 0; i < list.Count; i++)
        {
            Array.Copy(_flat, list[i] * 3, vertices, i * 9, 9); // a triangle's three vertices are stored together
            indices[i * 3] = i * 3;
            indices[i * 3 + 1] = i * 3 + 1;
            indices[i * 3 + 2] = i * 3 + 2;
        }
        return (vertices, indices);
    }

    /// <summary>Bakes the given tiles, all at once across the cores. A tile with nothing to walk on comes back null.</summary>
    public static (int X, int Z, DtMeshData? Data)[] BuildAll(NavBakeSpec spec, NavTileGeometry geometry, IReadOnlyList<(int X, int Z)> tiles, CancellationToken cancel, out string? problem)
    {
        var results = new (int X, int Z, DtMeshData? Data)[tiles.Count];
        string? firstProblem = null;
        Parallel.For(0, tiles.Count, new ParallelOptions { CancellationToken = cancel }, i =>
        {
            var (x, z) = tiles[i];
            var (vertices, triangles) = geometry.For(x, z);
            results[i] = (x, z, spec.BuildTile(vertices, triangles, x, z, out var why));
            if (why is not null) Interlocked.CompareExchange(ref firstProblem, why, null);
        });
        problem = firstProblem;
        return results;
    }
}

/// <summary>
/// Keeps the tiles of a navigation mesh going with the agents: tiles within the surface's Area Size of an agent (a little ahead of where it's heading) are baked
/// in the background and added, tiles well behind are dropped. Agents keep walking on what is there while the next tiles are made, so the walkable ground can
/// go with them over a map of any size, and several agents can be spread far apart.
/// </summary>
internal sealed class NavTileStreamer(NavMeshData mesh, NavBakeSpec spec, Vector2 windowSize)
{
    /// <summary>Most agents the window follows (the first ones in the scene).</summary>
    const int MaxAgents = 8;

    /// <summary>Tiles kept beyond the ones asked for, so an agent turning round doesn't bake what it just left.</summary>
    const int KeepMargin = 1;

    Job<((int X, int Z, DtMeshData? Data)[] Tiles, string? Problem)>? _job;
    IReadOnlyList<(int X, int Z)> _inFlight = [];
    NavArea _window;

    /// <summary>True from when tiles start being baked until they have been added (on the first frame after they finish).</summary>
    public bool IsBusy => _job is not null;

    readonly record struct Wanted(Vector3 At, int X0, int Z0, int X1, int Z1)
    {
        public bool Contains(int x, int z, int margin) => x >= X0 - margin && x <= X1 + margin && z >= Z0 - margin && z <= Z1 + margin;
    }

    /// <summary>Once a frame, on the main thread. True when tiles were added or dropped, so anything holding a path should check it.</summary>
    public bool Update(Scene scene)
    {
        var changed = TakeFinished();
        var wanted = FindWanted(scene);
        if (wanted.Count == 0) return changed;

        foreach (var tile in mesh.TileCoordinates.ToArray())
        {
            if (wanted.Any(w => w.Contains(tile.X, tile.Z, KeepMargin))) continue;
            mesh.RemoveTile(tile.X, tile.Z);
            changed = true;
        }
        if (_job is not null) return changed;

        foreach (var w in wanted)
        {
            var missing = new List<(int X, int Z)>();
            for (var z = w.Z0; z <= w.Z1; z++)
                for (var x = w.X0; x <= w.X1; x++)
                    if (!mesh.HasTile(x, z)) missing.Add((x, z));
            if (missing.Count == 0 || mesh.TileCoordinates.Count() + missing.Count > NavBakeSpec.MaxTiles) continue;
            Start(scene, w, missing);
            break;
        }
        return changed;
    }

    List<Wanted> FindWanted(Scene scene)
    {
        var list = new List<Wanted>();
        var half = windowSize / 2;
        foreach (var entity in scene.All())
        {
            if (list.Count >= MaxAgents) break;
            if (!entity.IsActiveInHierarchy() || entity.Get<NavAgent>() is not { Enabled: true } agent) continue;
            // The window is centred a little ahead of the agent, the way it is going.
            var ahead = agent.Velocity * 1.5f;
            var at = entity.Transform.WorldPosition()
                + new Vector3(Math.Clamp(ahead.X, -half.X / 3, half.X / 3), 0, Math.Clamp(ahead.Z, -half.Y / 3, half.Y / 3));
            var (x0, z0) = spec.TileAt(at.X - half.X, at.Z - half.Y);
            var (x1, z1) = spec.TileAt(at.X + half.X, at.Z + half.Y);
            list.Add(new Wanted(at, x0, z0, x1, z1));
        }
        return list;
    }

    void Start(Scene scene, Wanted w, List<(int X, int Z)> missing)
    {
        var bounds = mesh.Settings.Area ?? new NavArea(new Vector3(float.MinValue / 2), new Vector3(float.MaxValue / 2));
        var (xs, zs) = (missing.Select(t => t.X).ToArray(), missing.Select(t => t.Z).ToArray());
        var box = spec.RoundOut(new NavArea(
            new Vector3(xs.Min() * spec.Width, bounds.Min.Y, zs.Min() * spec.Width),
            new Vector3((xs.Max() + 1) * spec.Width - 0.001f, bounds.Max.Y, (zs.Max() + 1) * spec.Width - 0.001f)));
        var (vertices, triangles) = NavGeometry.Collect(scene, box);
        var tiles = missing;
        _inFlight = tiles;
        var half = windowSize / 2;
        _window = new NavArea(w.At - new Vector3(half.X, 0, half.Y) + new Vector3(0, bounds.Min.Y, 0), w.At + new Vector3(half.X, 0, half.Y) + new Vector3(0, bounds.Max.Y, 0));
        var local = spec;
        _job = Jobs.Run(cancel =>
        {
            var sorted = new NavTileGeometry(vertices, triangles, local, tiles.ToHashSet());
            var built = NavTileGeometry.BuildAll(local, sorted, tiles, cancel, out var problem);
            return (built, problem);
        });
    }

    bool TakeFinished()
    {
        if (_job is not { IsDone: true } done) return false;
        _job = null;
        var tiles = _inFlight;
        _inFlight = [];
        if (done.IsCanceled) return false;
        if (done.IsFaulted)
        {
            NavMesh.Report($"Baking tiles in the background failed: {done.Error?.Message}");
            foreach (var (x, z) in tiles) mesh.SetTile(x, z, null); // don't try the same ones again every frame
            return true;
        }
        var (built, problem) = done.Result;
        if (problem is not null) NavMesh.Report(problem);
        foreach (var (x, z, data) in built) mesh.SetTile(x, z, data);
        mesh.Settings = mesh.Settings with { Area = _window };
        return true;
    }
}
