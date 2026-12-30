using System.Diagnostics;
using System.Numerics;
using DotRecast.Core;
using DotRecast.Core.Numerics;
using DotRecast.Detour;
using DotRecast.Recast;
using DotRecast.Recast.Geom;
using Geewiz.Core;

namespace Geewiz;

/// <summary>How well a path reaches where it was asked to go.</summary>
public enum NavPathStatus
{
    /// <summary>There is no way: either end isn't near walkable ground.</summary>
    Invalid,
    /// <summary>It gets as close as it can, but the target can't be reached (it's walled off, or on an island).</summary>
    Partial,
    /// <summary>It reaches the target.</summary>
    Complete,
}

/// <summary>A route: the corners to walk between, from the start to the end.</summary>
public sealed record NavPath(Vector3[] Corners, NavPathStatus Status)
{
    public static readonly NavPath None = new([], NavPathStatus.Invalid);

    /// <summary>For each corner, the link that starts there and ends at the next one (null: a walk). Empty when the path has none.</summary>
    public IReadOnlyList<NavCrossing?> Crossings { get; init; } = [];

    /// <summary>How far it is to walk along it.</summary>
    public float Length
    {
        get
        {
            var total = 0f;
            for (var i = 1; i < Corners.Length; i++) total += Vector3.Distance(Corners[i - 1], Corners[i]);
            return total;
        }
    }
}

/// <summary>
/// What a navigation mesh is baked with: the size of the thing that walks on it, and (optionally) the box of the world it is baked for. A big area is cut into
/// square tiles of <paramref name="TileSize"/> metres (0: 256 voxels), baked side by side; <paramref name="Tiled"/> cuts a small one too (so that tiles can be
/// added and dropped as agents move: see <see cref="NavMeshSurface.Follow"/>). Drops, gaps and low walls up to these sizes, in metres, are joined up.
/// </summary>
public readonly record struct NavMeshSettings(float AgentRadius, float AgentHeight, float MaxSlope, float StepHeight, float VoxelSize, NavArea? Area = null, float TileSize = 0, bool Tiled = false,
    float Drop = 0, float Jump = 0, float Vault = 0);

/// <summary>
/// A navigation mesh: the ground agents can walk on, as polygons joined to their neighbours, baked from the scene's solid scenery for an agent of a
/// given size. Paths are found over it with A*, then pulled straight. A big area is made of tiles that join up; with Follow, tiles come and go as agents walk.
/// </summary>
public sealed class NavMeshData
{
    internal readonly DtNavMesh Mesh;
    internal readonly DtNavMeshQuery Query;
    readonly DtMeshData? _single;
    readonly NavBakeSpec? _spec;
    readonly Dictionary<(int X, int Z), DtMeshData?> _tiles = []; // every tile that was baked: null when there was nothing to walk on in it
    List<Vector3[]>? _polygons;
    (Vector3 Min, Vector3 Max)? _bounds;
    int _polygonCount = -1;

    public NavMeshSettings Settings { get; internal set; }

    /// <summary>How many polygons the walkable ground came to.</summary>
    public int PolygonCount => _single?.header.offMeshBase ?? (_polygonCount >= 0 ? _polygonCount : _polygonCount = _tiles.Values.Sum(t => t?.header.offMeshBase ?? 0));

    /// <summary>How long the bake took (the first one, for a mesh that follows agents).</summary>
    public double BakeMilliseconds { get; internal set; }

    /// <summary>The corners of the box round everything walkable.</summary>
    public (Vector3 Min, Vector3 Max) Bounds => _bounds ??= ComputeBounds();

    /// <summary>Whether the ground is cut into tiles.</summary>
    public bool IsTiled => _spec is not null && _single is null;

    /// <summary>How many tiles have ground in them.</summary>
    public int TileCount => _tiles.Values.Count(t => t is not null);

    /// <summary>How wide a tile is, in metres (0 for a mesh that isn't tiled).</summary>
    public float TileWidth => IsTiled ? _spec!.Width : 0;

    /// <summary>Counts up each time tiles are added or dropped, so drawings of the mesh know to be made again.</summary>
    public int Revision { get; private set; }

    internal readonly NavTileStreamer? Streamer;

    /// <summary>Bakes the ground again where the scenery has changed.</summary>
    internal readonly NavRepairs Repairs;

    internal NavMeshData(DtNavMesh mesh, DtMeshData data, NavMeshSettings settings, double milliseconds)
    {
        Mesh = mesh;
        Query = new DtNavMeshQuery(mesh);
        _single = data;
        Relink();
        Repairs = new NavRepairs(this);
        Settings = settings;
        BakeMilliseconds = milliseconds;
    }

    /// <summary>A tiled mesh with no tiles yet (add them with <see cref="SetTile"/>).</summary>
    internal NavMeshData(NavBakeSpec spec, NavMeshSettings settings, double milliseconds, bool follows)
    {
        _spec = spec;
        Mesh = spec.EmptyMesh();
        Query = new DtNavMeshQuery(Mesh);
        Repairs = new NavRepairs(this);
        Settings = settings;
        BakeMilliseconds = milliseconds;
        if (follows && settings.Area is { } area) Streamer = new NavTileStreamer(this, spec, new Vector2(area.Max.X - area.Min.X, area.Max.Z - area.Min.Z));
    }

    internal NavBakeSpec Spec => _spec!;

    internal static Vector3 Vec(RcVec3f v) => new(v.X, v.Y, v.Z);
    internal static RcVec3f Rc(Vector3 v) => new(v.X, v.Y, v.Z);

    /// <summary>Whether a tile was baked (even if nothing in it could be walked on).</summary>
    internal bool HasTile(int x, int z) => _tiles.ContainsKey((x, z));

    internal IEnumerable<(int X, int Z)> TileCoordinates => _tiles.Keys;

    /// <summary>Puts a tile's ground in (replacing what was there); null records the tile as baked with nothing walkable in it.</summary>
    internal void SetTile(int x, int z, DtMeshData? data)
    {
        DropTile(x, z);
        _tiles[(x, z)] = data;
        if (data is not null) Mesh.AddTile(data, 0, 0, out _);
        Changed();
    }

    /// <summary>Forgets a tile, so it can be baked again (or never is).</summary>
    internal void RemoveTile(int x, int z)
    {
        DropTile(x, z);
        Changed();
    }

    void DropTile(int x, int z)
    {
        if (!_tiles.Remove((x, z), out var old) || old is null) return;
        Mesh.RemoveTile(Mesh.GetTileRefAt(x, z, 0));
    }

    void Changed()
    {
        (_polygons, _bounds, _polygonCount, _crossings) = (null, null, -1, null);
        Revision++;
    }

    // ---------------------------------------------------------------- links

    List<NavCrossing>? _crossings;
    int _linkState;

    /// <summary>The ways across that are in the mesh: links, ladders, doors, and the drops and jumps it found.</summary>
    public IReadOnlyList<NavCrossing> Crossings => _crossings ?? Relink();

    List<NavCrossing> Relink()
    {
        _crossings = [];
        foreach (var data in _single is not null ? [_single] : _tiles.Values.ToArray())
            if (data is not null) _crossings.AddRange(NavBakeSpec.CrossingsOf(data));
        _linkState = StateOfLinks();
        return _crossings;
    }

    int StateOfLinks()
    {
        var hash = new HashCode();
        foreach (var crossing in _crossings!) if (crossing.Source is not null) hash.Add(crossing.State);
        return hash.ToHashCode();
    }

    /// <summary>Whether a link was turned on or off, or a door opened or shut, since this was last asked.</summary>
    internal bool LinksChanged()
    {
        if (Crossings.Count == 0) return false;
        var now = StateOfLinks();
        if (now == _linkState) return false;
        _linkState = now;
        return true;
    }

    (Vector3 Min, Vector3 Max) ComputeBounds()
    {
        var (min, max) = (new Vector3(float.MaxValue), new Vector3(float.MinValue));
        foreach (var data in _single is not null ? new[] { _single } : _tiles.Values.ToArray())
        {
            if (data is null) continue;
            // The corners of the polygons, not the tile's own box: a tile's box reaches to its edge whether or not ground does.
            for (var i = 0; i < data.header.vertCount - 2 * data.header.offMeshConCount; i++)
            {
                var corner = new Vector3(data.verts[i * 3], data.verts[i * 3 + 1], data.verts[i * 3 + 2]);
                min = Vector3.Min(min, corner);
                max = Vector3.Max(max, corner);
            }
        }
        return min.X > max.X ? (Vector3.Zero, Vector3.Zero) : (min, max);
    }

    /// <summary>The walkable polygons, each as its corners in the world (for drawing).</summary>
    public IReadOnlyList<Vector3[]> Polygons => _polygons ??= BuildPolygons();

    List<Vector3[]> BuildPolygons()
    {
        var list = new List<Vector3[]>();
        foreach (var data in _single is not null ? [_single] : _tiles.Values.Where(t => t is not null).Select(t => t!).ToArray())
            for (var i = 0; i < data.header.polyCount; i++)
            {
                var poly = data.polys[i];
                if (poly.GetPolyType() != 0) continue;      // (a link, not ground)
                var corners = new Vector3[poly.vertCount];
                for (var v = 0; v < corners.Length; v++)
                {
                    var at = poly.verts[v] * 3;
                    corners[v] = new Vector3(data.verts[at], data.verts[at + 1], data.verts[at + 2]);
                }
                list.Add(corners);
            }
        return list;
    }

    /// <summary>
    /// Bakes the walkable ground of a scene for an agent of this size. Null (with the reason) when there is nothing solid to walk on.
    /// </summary>
    public static NavMeshData? Bake(Scene scene, NavMeshSettings settings, out string? problem)
    {
        var watch = Stopwatch.StartNew();
        var (vertices, triangles) = CollectFor(scene, settings);
        return BakeGeometry(vertices, triangles, settings, out problem, watch, NavCrossing.Collect(scene, settings));
    }

    /// <summary>What a bake with these settings reads from the scene (on the main thread).</summary>
    internal static (List<Vector3> Vertices, List<int> Triangles) CollectFor(Scene scene, NavMeshSettings settings)
    {
        var area = settings.Area;
        var spec = new NavBakeSpec(settings);
        // Tiles are baked whole, so what is read from the scene is rounded out to whole tiles.
        if (area is { } box && (settings.Tiled || spec.ShouldTile(box.Max.X - box.Min.X, box.Max.Z - box.Min.Z))) area = spec.RoundOut(box);
        return NavGeometry.Collect(scene, area, spec.Height, spec.Cell / 2);
    }

    const string NothingInArea = "There is nothing solid to walk on inside the baked area: move the NavMeshSurface over the ground, or make its Area Size bigger.";

    /// <summary>
    /// Bakes solid triangles (see <see cref="NavGeometry.Collect"/>) into a mesh: one piece when it's small, otherwise tiles side by side, all at once across the
    /// cores. Touches no scene, so it can run on a background job.
    /// </summary>
    internal static NavMeshData? BakeGeometry(List<Vector3> vertices, List<int> triangles, NavMeshSettings settings, out string? problem, Stopwatch? watch = null, IReadOnlyList<NavCrossing>? crossings = null)
    {
        problem = null;
        watch ??= Stopwatch.StartNew();
        if (triangles.Count == 0)
        {
            problem = settings.Area is null ? "There is nothing solid to walk on: give the ground a Collider (or use a Terrain)." : NothingInArea;
            return null;
        }

        var spec = new NavBakeSpec(settings);
        var flat = new float[vertices.Count * 3];
        for (var i = 0; i < vertices.Count; i++)
        {
            flat[i * 3] = vertices[i].X;
            flat[i * 3 + 1] = vertices[i].Y;
            flat[i * 3 + 2] = vertices[i].Z;
        }
        var geometry = new RcSampleInputGeomProvider(flat, [.. triangles]);
        // Only the box asked for is voxelised (a terrain or floor may reach far past it).
        var (boundsMin, boundsMax) = (geometry.GetMeshBoundsMin(), geometry.GetMeshBoundsMax());
        if (settings.Area is { } area)
        {
            boundsMin = new RcVec3f(MathF.Max(boundsMin.X, area.Min.X), MathF.Max(boundsMin.Y, area.Min.Y), MathF.Max(boundsMin.Z, area.Min.Z));
            boundsMax = new RcVec3f(MathF.Min(boundsMax.X, area.Max.X), MathF.Min(boundsMax.Y, area.Max.Y), MathF.Min(boundsMax.Z, area.Max.Z));
            if (boundsMax.X <= boundsMin.X || boundsMax.Z <= boundsMin.Z)
            {
                problem = NothingInArea;
                return null;
            }
        }

        if (settings.Tiled || spec.ShouldTile(boundsMax.X - boundsMin.X, boundsMax.Z - boundsMin.Z))
            return BakeTiles(vertices, triangles, settings, spec, boundsMin, boundsMax, watch, crossings ?? [], out problem);

        RcBuilderResult built;
        try
        {
            built = new RcBuilder().Build(geometry, new RcBuilderConfig(spec.WholeConfig(true), boundsMin, boundsMax), false);
        }
        catch (Exception)
        {
            try
            {
                // The detail step can trip over odd polygons; the mesh is still good without it, just flatter between its corners.
                built = new RcBuilder().Build(geometry, new RcBuilderConfig(spec.WholeConfig(false), boundsMin, boundsMax), false);
            }
            catch (Exception e)
            {
                problem = $"The navigation mesh couldn't be built: {e.Message}";
                return null;
            }
        }
        var poly = built.Mesh;
        if (poly is null || poly.npolys == 0)
        {
            problem = "Nothing is walkable for an agent this size: the ground may be too steep, too narrow, or too low for the agent's height.";
            return null;
        }

        var links = new List<NavCrossing>(crossings ?? []);
        if (NavJumps.Wanted(settings) && spec.Make(built, 0, 0, []) is { } ground)
        {
            var draft = new DtNavMesh();
            if (draft.Init(ground, poly.nvp, 0).Succeeded()) links.AddRange(new NavJumps(settings, spec, new NavTriangles(vertices, triangles)).Find(draft, ground));
        }
        var data = spec.Make(built, 0, 0, links);
        if (data is null)
        {
            problem = "The navigation mesh couldn't be made from the baked ground.";
            return null;
        }
        var mesh = new DtNavMesh();
        if (mesh.Init(data, poly.nvp, 0).Failed())
        {
            problem = "The navigation mesh couldn't be loaded.";
            return null;
        }
        return new NavMeshData(mesh, data, settings, watch.Elapsed.TotalMilliseconds);
    }

    /// <summary>Bakes the tiles of the grid that the box touches.</summary>
    static NavMeshData? BakeTiles(List<Vector3> vertices, List<int> triangles, NavMeshSettings settings, NavBakeSpec spec, RcVec3f boundsMin, RcVec3f boundsMax, Stopwatch watch, IReadOnlyList<NavCrossing> crossings, out string? problem)
    {
        problem = null;
        var (x0, z0) = spec.TileAt(boundsMin.X, boundsMin.Z);
        var (x1, z1) = spec.TileAt(boundsMax.X, boundsMax.Z);
        var count = (long)(x1 - x0 + 1) * (z1 - z0 + 1);
        if (count > NavBakeSpec.MaxTiles)
        {
            problem = $"The area to bake is {count} tiles of {spec.Width:0} m, more than the {NavBakeSpec.MaxTiles} a mesh can hold: set an Area Size, or a bigger Tile Size or Voxel Size.";
            return null;
        }
        var tiles = new List<(int X, int Z)>((int)count);
        for (var z = z0; z <= z1; z++)
            for (var x = x0; x <= x1; x++) tiles.Add((x, z));

        var sorted = new NavTileGeometry(vertices, triangles, spec, tiles.ToHashSet(), crossings, settings);
        var built = NavTileGeometry.BuildAll(spec, sorted, tiles, CancellationToken.None, out var why);
        if (built.All(t => t.Data is null))
        {
            problem = why ?? "Nothing is walkable for an agent this size: the ground may be too steep, too narrow, or too low for the agent's height.";
            return null;
        }
        if (why is not null) NavMesh.Report(why);

        var mesh = new NavMeshData(spec, settings, 0, follows: settings.Tiled);
        foreach (var (x, z, data) in built) mesh.SetTile(x, z, data);
        mesh.BakeMilliseconds = watch.Elapsed.TotalMilliseconds;
        return mesh;
    }

}

/// <summary>
/// Finding the way. The navigation mesh of the scene being played is baked when the game starts, from the first enabled
/// <see cref="NavMeshSurface"/>; these ask it where things can be reached and how.
/// </summary>
public static class NavMesh
{
    [ThreadStatic] static NavMeshData? _active;
    [ThreadStatic] static int _version;

    /// <summary>The navigation mesh of the game on this thread, or null (no NavMeshSurface, or not playing).</summary>
    public static NavMeshData? Active
    {
        get => _active;
        internal set
        {
            _active = value;
            _version++;
        }
    }

    /// <summary>Counts up each time the mesh is baked again, so things holding a path know it may be stale.</summary>
    public static int Version => _version;

    /// <summary>How far, in metres, a point may be from walkable ground and still be taken to be on it (up to this far to each side, and a little more up and down).</summary>
    public static float SnapDistance { get; set; } = 2f;

    static readonly DtQueryDefaultFilter Filter = new();

    /// <summary>Ground can be walked on by anybody; a link only by those it lets through, for the length of it and what it costs besides.</summary>
    sealed class LinkFilter(NavAgent? agent) : IDtQueryFilter
    {
        public bool PassFilter(long reference, DtMeshTile tile, DtPoly poly) => poly.GetPolyType() == 0 || NavBakeSpec.CrossingOf(tile.data, poly)?.Lets(agent) == true;

        public float GetCost(RcVec3f from, RcVec3f to, long previous, DtMeshTile previousTile, DtPoly previousPoly, long current, DtMeshTile tile, DtPoly poly, long next, DtMeshTile nextTile, DtPoly nextPoly) =>
            Vector3.Distance(NavMeshData.Vec(from), NavMeshData.Vec(to)) + (poly.GetPolyType() == 0 ? 0 : NavBakeSpec.CrossingOf(tile.data, poly)?.Cost ?? 0);
    }

    static RcVec3f Extents => new(SnapDistance, SnapDistance * 2, SnapDistance);

    /// <summary>Bakes the mesh again from the scene as it is now (after moving walls or changing the ground while playing).</summary>
    public static bool Rebuild()
    {
        if (ScriptRunner.ActiveScene is not { } scene) return false;
        _active = NavMeshSurface.BakeFor(scene);
        _version++;
        return _active is not null;
    }

    /// <summary>
    /// Bakes the mesh again with its area centred on <paramref name="centre"/> (a surface with an Area Size; with none, the whole scene as usual). Done now, on this
    /// thread: for a big map prefer <see cref="NavMeshSurface.Follow"/>, which does it in the background.
    /// </summary>
    public static bool Rebuild(Vector3 centre)
    {
        if (ScriptRunner.ActiveScene is not { } scene || NavMeshSurface.Of(scene) is not { } surface) return false;
        _active = NavMeshData.Bake(scene, surface.SettingsAround(centre), out var problem);
        if (_active is null && problem is not null) Report(problem);
        _version++;
        return _active is not null;
    }

    /// <summary>True from when tiles round an agent start baking in the background until they have been added (on the first frame after they finish).</summary>
    public static bool IsFollowing => _active?.Streamer?.IsBusy ?? false;

    /// <summary>
    /// Each frame, on a mesh made for a surface with Follow: adds the tiles that have finished baking, starts baking the ones agents are heading towards
    /// (in the background), and drops those left far behind. Agents keep walking on what is there until the new tiles are in.
    /// </summary>
    internal static void Follow(Scene scene)
    {
        if (_active?.Streamer is { } streamer && streamer.Update(scene)) _version++;
        if (_active?.LinksChanged() == true) _version++;
        if (_active is not { } mesh || !mesh.Repairs.Update(scene, out var replaced)) return;
        if (replaced is not null) _active = replaced;
        _version++;
    }

    /// <summary>True from when scenery is taken away (a tree felled) until the ground there has been baked again, in the background.</summary>
    internal static bool IsRepairing => _active?.Repairs.IsBusy ?? false;

    /// <summary>Solid scenery inside a box in the world has come or gone in the running game: the ground there is baked again in the background, over the next frames.</summary>
    internal static void SceneryChanged(Scene scene, Vector3 min, Vector3 max)
    {
        if (ReferenceEquals(scene, ScriptRunner.ActiveScene)) _active?.Repairs.Mark(min, max);
    }

    /// <summary>There is a mesh to walk on now.</summary>
    public static bool IsReady => _active is not null;

    /// <summary>The nearest walkable point to <paramref name="point"/>, if there is one within <paramref name="maxDistance"/>.</summary>
    public static bool SamplePosition(Vector3 point, float maxDistance, out Vector3 hit)
    {
        hit = point;
        if (_active is not { } mesh) return false;
        mesh.Query.FindNearestPoly(NavMeshData.Rc(point), new RcVec3f(maxDistance, maxDistance, maxDistance), Filter, out var poly, out var nearest, out _);
        if (poly == 0) return false;
        hit = NavMeshData.Vec(nearest);
        return Vector3.Distance(hit, point) <= maxDistance * 1.001f;
    }

    /// <summary>The way from one point to another over the navigation mesh, pulled tight round corners.</summary>
    public static NavPath CalculatePath(Vector3 from, Vector3 to) => CalculatePath(from, to, null);

    /// <summary>The way for one agent: through the doors it may open, and over links only if it uses them.</summary>
    public static NavPath CalculatePath(Vector3 from, Vector3 to, NavAgent? agent)
    {
        if (_active is not { } mesh) return NavPath.None;
        var query = mesh.Query;
        query.FindNearestPoly(NavMeshData.Rc(from), Extents, Filter, out var startRef, out var start, out _);
        query.FindNearestPoly(NavMeshData.Rc(to), Extents, Filter, out var endRef, out var end, out _);
        if (startRef == 0 || endRef == 0) return NavPath.None;

        var polys = new long[2048];
        var status = query.FindPath(startRef, endRef, start, end, new LinkFilter(agent), polys, out var count, polys.Length);
        if (status.Failed() || count == 0) return NavPath.None;
        var complete = polys[count - 1] == endRef;
        if (!complete) query.ClosestPointOnPoly(polys[count - 1], end, out end, out _); // as near as it gets

        var straight = new DtStraightPath[1024];
        if (query.FindStraightPath(start, end, polys.AsSpan(0, count), count, straight, out var corners, straight.Length, 0).Failed() || corners == 0) return NavPath.None;
        NavCrossing?[]? crossings = null;
        for (var i = 0; i + 1 < corners; i++)
            if ((straight[i].flags & DtStraightPathFlags.DT_STRAIGHTPATH_OFFMESH_CONNECTION) != 0 && mesh.Mesh.GetTileAndPolyByRef(straight[i].refs, out var tile, out var poly).Succeeded())
                (crossings ??= new NavCrossing?[corners])[i] = NavBakeSpec.CrossingOf(tile.data, poly);
        return new NavPath([.. straight.Take(corners).Select(s => NavMeshData.Vec(s.pos))], complete ? NavPathStatus.Complete : NavPathStatus.Partial) { Crossings = crossings ?? [] };
    }

    /// <summary>
    /// Walks a straight line over the ground from one point towards another. True when the way is blocked (by a wall or the edge of the ground),
    /// with <paramref name="hit"/> where it stopped.
    /// </summary>
    public static bool Raycast(Vector3 from, Vector3 to, out Vector3 hit)
    {
        hit = to;
        if (_active is not { } mesh) return false;
        mesh.Query.FindNearestPoly(NavMeshData.Rc(from), Extents, Filter, out var startRef, out var start, out _);
        if (startRef == 0) return false;
        var path = new long[64];
        var status = mesh.Query.Raycast(startRef, start, NavMeshData.Rc(to), Filter, out var t, out _, path, out _, path.Length);
        if (status.Failed() || t >= float.MaxValue / 2 || t >= 1) return false;
        hit = Vector3.Lerp(NavMeshData.Vec(start), to, t);
        return true;
    }

    /// <summary>A step over the ground from one place towards another, sliding along walls and edges. False when there is no ground at the start.</summary>
    internal static bool Slide(Vector3 from, Vector3 to, out Vector3 end)
    {
        end = from;
        if (_active is not { } mesh) return false;
        mesh.Query.FindNearestPoly(NavMeshData.Rc(from), Extents, Filter, out var startRef, out var start, out _);
        if (startRef == 0) return false;
        Span<long> passed = stackalloc long[16];
        if (mesh.Query.MoveAlongSurface(startRef, start, NavMeshData.Rc(to), Filter, out var reached, passed, out var count, passed.Length).Failed()) return false;
        end = NavMeshData.Vec(reached);
        if (count > 0 && mesh.Query.GetPolyHeight(passed[count - 1], reached, out var height).Succeeded()) end.Y = height;
        return true;
    }

    /// <summary>A random walkable point within <paramref name="radius"/> of a point (patrol somewhere new, scatter a crowd).</summary>
    public static bool RandomPoint(Vector3 center, float radius, out Vector3 point, Random? random = null)
    {
        point = center;
        if (_active is not { } mesh) return false;
        mesh.Query.FindNearestPoly(NavMeshData.Rc(center), Extents, Filter, out var startRef, out var start, out _);
        if (startRef == 0) return false;
        var rand = random ?? Random.Shared;
        var status = mesh.Query.FindRandomPointWithinCircle(startRef, start, radius, Filter, new Source(rand), out _, out var found);
        if (status.Failed()) return false;
        point = NavMeshData.Vec(found);
        return true;
    }

    sealed class Source(Random random) : IRcRand
    {
        public float Next() => random.NextSingle();
        public double NextDouble() => random.NextDouble();
        public int NextInt32() => random.Next();
    }

    /// <summary>Reports a baking problem once per scene run (so a scene with no ground doesn't repeat it every frame).</summary>
    internal static void Report(string problem) => Log.Warning($"Navigation: {problem}");
}
