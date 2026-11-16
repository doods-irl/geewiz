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

/// <summary>What a navigation mesh is baked with: the size of the thing that walks on it.</summary>
public readonly record struct NavMeshSettings(float AgentRadius, float AgentHeight, float MaxSlope, float StepHeight, float VoxelSize);

/// <summary>
/// A navigation mesh: the ground agents can walk on, as polygons joined to their neighbours, baked from the scene's solid scenery for an agent of a
/// given size. Paths are found over it with A*, then pulled straight.
/// </summary>
public sealed class NavMeshData
{
    internal readonly DtNavMesh Mesh;
    internal readonly DtNavMeshQuery Query;
    readonly DtMeshData _data;
    List<Vector3[]>? _polygons;

    public NavMeshSettings Settings { get; }

    /// <summary>How many polygons the walkable ground came to.</summary>
    public int PolygonCount => _data.header.polyCount;

    /// <summary>How long the bake took.</summary>
    public double BakeMilliseconds { get; }

    /// <summary>The corners of the box round everything walkable.</summary>
    public (Vector3 Min, Vector3 Max) Bounds { get; }

    internal NavMeshData(DtNavMesh mesh, DtMeshData data, NavMeshSettings settings, double milliseconds)
    {
        Mesh = mesh;
        Query = new DtNavMeshQuery(mesh);
        _data = data;
        Settings = settings;
        BakeMilliseconds = milliseconds;
        Bounds = (Vec(data.header.bmin), Vec(data.header.bmax));
    }

    internal static Vector3 Vec(RcVec3f v) => new(v.X, v.Y, v.Z);
    internal static RcVec3f Rc(Vector3 v) => new(v.X, v.Y, v.Z);

    /// <summary>The walkable polygons, each as its corners in the world (for drawing).</summary>
    public IReadOnlyList<Vector3[]> Polygons => _polygons ??= BuildPolygons();

    List<Vector3[]> BuildPolygons()
    {
        var list = new List<Vector3[]>();
        for (var i = 0; i < _data.header.polyCount; i++)
        {
            var poly = _data.polys[i];
            var corners = new Vector3[poly.vertCount];
            for (var v = 0; v < corners.Length; v++)
            {
                var at = poly.verts[v] * 3;
                corners[v] = new Vector3(_data.verts[at], _data.verts[at + 1], _data.verts[at + 2]);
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
        problem = null;
        var watch = Stopwatch.StartNew();
        var (vertices, triangles) = NavGeometry.Collect(scene);
        if (triangles.Count == 0)
        {
            problem = "There is nothing solid to walk on: give the ground a Collider (or use a Terrain).";
            return null;
        }

        var radius = MathF.Max(settings.AgentRadius, 0.05f);
        var cell = settings.VoxelSize > 0.01f ? settings.VoxelSize : Math.Clamp(radius / 3, 0.05f, 0.5f);
        var cellHeight = MathF.Min(cell / 2, 0.05f); // the mesh sits up to one cell height above the ground, so keep that small
        var height = MathF.Max(settings.AgentHeight, 0.2f);
        var climb = MathF.Max(settings.StepHeight, 0);
        RcConfig Config(bool detail) => new(RcPartition.WATERSHED, cell, cellHeight, Math.Clamp(settings.MaxSlope, 0, 89), height, radius, climb,
            8, 20, 12, 1.3f, 6, MathF.Max(cell * 6, 0.9f), cellHeight, true, true, true, new RcAreaModification(63), detail);

        var flat = new float[vertices.Count * 3];
        for (var i = 0; i < vertices.Count; i++)
        {
            flat[i * 3] = vertices[i].X;
            flat[i * 3 + 1] = vertices[i].Y;
            flat[i * 3 + 2] = vertices[i].Z;
        }
        var geometry = new RcSampleInputGeomProvider(flat, [.. triangles]);

        RcBuilderResult built;
        try
        {
            built = new RcBuilder().Build(geometry, new RcBuilderConfig(Config(true), geometry.GetMeshBoundsMin(), geometry.GetMeshBoundsMax()), false);
        }
        catch (Exception)
        {
            try
            {
                // The detail step can trip over odd polygons; the mesh is still good without it, just flatter between its corners.
                built = new RcBuilder().Build(geometry, new RcBuilderConfig(Config(false), geometry.GetMeshBoundsMin(), geometry.GetMeshBoundsMax()), false);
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

        for (var i = 0; i < poly.npolys; i++)
        {
            poly.flags[i] = 1; // walkable
            poly.areas[i] = 0;
        }
        var create = new DtNavMeshCreateParams
        {
            verts = poly.verts, vertCount = poly.nverts, polys = poly.polys, polyAreas = poly.areas, polyFlags = poly.flags, polyCount = poly.npolys, nvp = poly.nvp,
            detailMeshes = built.MeshDetail?.meshes, detailVerts = built.MeshDetail?.verts, detailVertsCount = built.MeshDetail?.nverts ?? 0,
            detailTris = built.MeshDetail?.tris, detailTriCount = built.MeshDetail?.ntris ?? 0,
            walkableHeight = height, walkableRadius = radius, walkableClimb = climb, bmin = poly.bmin, bmax = poly.bmax, cs = poly.cs, ch = poly.ch, buildBvTree = true,
        };
        var data = DtNavMeshBuilder.CreateNavMeshData(create);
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

    static RcVec3f Extents => new(SnapDistance, SnapDistance * 2, SnapDistance);

    /// <summary>Bakes the mesh again from the scene as it is now (after moving walls or changing the ground while playing).</summary>
    public static bool Rebuild()
    {
        if (ScriptRunner.ActiveScene is not { } scene) return false;
        _active = NavMeshSurface.BakeFor(scene);
        _version++;
        return _active is not null;
    }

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
    public static NavPath CalculatePath(Vector3 from, Vector3 to)
    {
        if (_active is not { } mesh) return NavPath.None;
        var query = mesh.Query;
        query.FindNearestPoly(NavMeshData.Rc(from), Extents, Filter, out var startRef, out var start, out _);
        query.FindNearestPoly(NavMeshData.Rc(to), Extents, Filter, out var endRef, out var end, out _);
        if (startRef == 0 || endRef == 0) return NavPath.None;

        var polys = new long[512];
        var status = query.FindPath(startRef, endRef, start, end, Filter, polys, out var count, polys.Length);
        if (status.Failed() || count == 0) return NavPath.None;
        var complete = polys[count - 1] == endRef;
        if (!complete) query.ClosestPointOnPoly(polys[count - 1], end, out end, out _); // as near as it gets

        var straight = new DtStraightPath[256];
        if (query.FindStraightPath(start, end, polys.AsSpan(0, count), count, straight, out var corners, straight.Length, 0).Failed() || corners == 0) return NavPath.None;
        return new NavPath([.. straight.Take(corners).Select(s => NavMeshData.Vec(s.pos))], complete ? NavPathStatus.Complete : NavPathStatus.Partial);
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
