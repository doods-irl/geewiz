using System.Numerics;
using DotRecast.Core.Numerics;
using DotRecast.Detour;

namespace Geewiz;

/// <summary>
/// Finds where agents could drop off an edge, jump a gap or climb over a low wall: from points along the rim of the walkable ground, it looks for more ground just
/// beyond, checks that nothing solid is in the way, and that it isn't a short walk there anyway. Touches no scene, so it runs on background jobs.
/// </summary>
internal sealed class NavJumps(NavMeshSettings settings, NavBakeSpec spec, NavTriangles solid)
{
    /// <summary>Most it finds in one tile (or a whole small mesh).</summary>
    const int Most = 96;

    /// <summary>How far apart the ones it finds are, in metres.</summary>
    const float Apart = 2;

    static readonly DtQueryDefaultFilter Any = new();

    public static bool Wanted(NavMeshSettings settings) => settings.Drop > 0 || settings.Jump > 0 || settings.Vault > 0;

    public List<NavCrossing> Find(DtNavMesh mesh, DtMeshData data)
    {
        var query = new DtNavMeshQuery(mesh);
        var found = new List<NavCrossing>();
        Vector3 Corner(int i) => new(data.verts[i * 3], data.verts[i * 3 + 1], data.verts[i * 3 + 2]);
        for (var i = 0; i < data.header.polyCount && found.Count < Most; i++)
        {
            var poly = data.polys[i];
            if (poly.GetPolyType() != 0) continue;
            var middle = Vector3.Zero;
            for (var v = 0; v < poly.vertCount; v++) middle += Corner(poly.verts[v]) / poly.vertCount;
            for (var v = 0; v < poly.vertCount && found.Count < Most; v++)
            {
                if (poly.neis[v] != 0) continue;            // more ground on the other side, or the next tile
                var (a, b) = (Corner(poly.verts[v]), Corner(poly.verts[(v + 1) % poly.vertCount]));
                var along = b - a;
                var length = along.Length();
                if (length < .1f) continue;
                along /= length;
                var out_ = Vector3.Cross(along, Vector3.UnitY) with { Y = 0 };
                if (out_.LengthSquared() < 1e-6f) continue;
                out_ = Vector3.Normalize(out_);
                if (Vector3.Dot(out_, a - middle) < 0) out_ = -out_;
                var count = Math.Max(1, (int)(length / Apart));
                for (var s = 0; s < count && found.Count < Most; s++) Try(query, a + along * (length * (s + .5f) / count), out_, found);
            }
        }
        return found;
    }

    void Try(DtNavMeshQuery query, Vector3 rim, Vector3 way, List<NavCrossing> found)
    {
        query.FindNearestPoly(NavMeshData.Rc(rim), new RcVec3f(spec.Cell * 2, spec.Climb + .3f, spec.Cell * 2), Any, out var here, out var on, out _);
        if (here == 0) return;
        var from = NavMeshData.Vec(on);
        // The rim is an agent's radius from the edge itself, and so is the ground on the far side.
        var least = spec.Radius * 2;
        var furthest = least + MathF.Max(settings.Jump, settings.Vault > 0 ? .9f : 0);
        if (settings.Jump > 0 || settings.Vault > 0)
            for (var far = least + spec.Cell; far <= furthest + .01f; far += MathF.Max(spec.Cell, .15f))
            {
                if (Ground(query, from + way * far, spec.Climb + .35f, out var there) is not { } to) continue;
                if (Crossing(from, to, way, far - least) is { } made && !Near(found, made) && !IsShortWalk(query, here, there, from, to)) { found.Add(made); return; }
                break;
            }
        if (settings.Drop <= 0) return;
        for (var far = least + spec.Cell; far <= least + 1.2f; far += .3f)
        {
            var half = (settings.Drop - spec.Climb) / 2;
            if (half <= 0) return;
            if (Ground(query, from + way * far - Vector3.UnitY * (spec.Climb + half), half, out var there) is not { } to) continue;
            var fall = from.Y - to.Y;
            if (fall <= spec.Climb || fall > settings.Drop) continue;
            var over = to with { Y = from.Y };
            if (!Clear(from, over, way, .1f) || !solid.Clear(over + new Vector3(0, spec.Climb + .1f, 0), to + new Vector3(0, spec.Climb + .1f, 0))) return;
            var made = new NavCrossing { From = from, To = to, Kind = NavLinkKind.Drop, BothWays = false, Height = .15f, Cost = fall };
            if (!Near(found, made) && !IsShortWalk(query, here, there, from, to)) found.Add(made);
            return;
        }
    }

    /// <summary>Walkable ground straight above or below a place.</summary>
    Vector3? Ground(DtNavMeshQuery query, Vector3 at, float upAndDown, out long poly)
    {
        query.FindNearestPoly(NavMeshData.Rc(at), new RcVec3f(spec.Cell, upAndDown, spec.Cell), Any, out poly, out var nearest, out _);
        if (poly == 0) return null;
        var found = NavMeshData.Vec(nearest);
        return new Vector2(found.X - at.X, found.Z - at.Z).Length() <= spec.Cell * 1.5f && MathF.Abs(found.Y - at.Y) <= upAndDown ? found : null;
    }

    NavCrossing? Crossing(Vector3 from, Vector3 to, Vector3 way, float gap)
    {
        const float Up = .5f;
        if (settings.Jump > 0 && gap <= settings.Jump && Clear(from, to, way, 0) && Clear(from, to, way, Up))
            return new NavCrossing { From = from, To = to, Kind = NavLinkKind.Jump, Height = Up };
        // Something low is in between.
        if (settings.Vault > 0 && gap <= .91f && Clear(from, to, way, settings.Vault))
            return new NavCrossing { From = from, To = to, Kind = NavLinkKind.Vault, Height = settings.Vault, Cost = .5f };
        return null;
    }

    /// <summary>Whether something as big as the agent fits between two places, its feet this much off the ground.</summary>
    bool Clear(Vector3 from, Vector3 to, Vector3 way, float raised)
    {
        var side = Vector3.Cross(way, Vector3.UnitY) * (spec.Radius * .7f);
        var bottom = raised + (raised > .2f ? .05f : spec.Climb + .1f);
        // (somebody going over a wall bends down to it)
        var top = MathF.Max(raised > .6f ? raised + spec.Height * .55f : raised + spec.Height * .9f, bottom + .1f);
        for (var i = -1; i <= 1; i++)
            foreach (var up in (ReadOnlySpan<float>)[bottom, (bottom + top) / 2, top])
                if (!solid.Clear(from + side * i + Vector3.UnitY * up, to + side * i + Vector3.UnitY * up)) return false;
        return true;
    }

    static bool Near(List<NavCrossing> found, NavCrossing made)
    {
        static bool Close(Vector3 a, Vector3 b) => Vector3.DistanceSquared(a, b) < Apart * Apart * .7f;
        foreach (var other in found)
            if (Close(other.From, made.From) && Close(other.To, made.To) || other.BothWays && Close(other.From, made.To) && Close(other.To, made.From)) return true;
        return false;
    }

    static bool IsShortWalk(DtNavMeshQuery query, long here, long there, Vector3 from, Vector3 to)
    {
        var polys = new long[64];
        if (query.FindPath(here, there, NavMeshData.Rc(from), NavMeshData.Rc(to), Any, polys, out var count, polys.Length).Failed() || count == 0 || polys[count - 1] != there) return false;
        var corners = new DtStraightPath[64];
        if (query.FindStraightPath(NavMeshData.Rc(from), NavMeshData.Rc(to), polys.AsSpan(0, count), count, corners, out var turns, corners.Length, 0).Failed()) return false;
        var walk = 0f;
        for (var i = 1; i < turns; i++) walk += Vector3.Distance(NavMeshData.Vec(corners[i - 1].pos), NavMeshData.Vec(corners[i].pos));
        return walk < Vector3.Distance(from, to) * 2.5f + 1;
    }
}

/// <summary>Triangles sorted into squares over the ground, to ask whether a short line passes through any.</summary>
internal sealed class NavTriangles
{
    const float Square = 2;
    const int TooMany = 1024;

    readonly List<Vector3> _vertices;
    readonly List<int> _triangles;
    readonly Dictionary<(int, int), List<int>> _squares = [];
    readonly List<int> _huge = [];

    public NavTriangles(List<Vector3> vertices, List<int> triangles)
    {
        (_vertices, _triangles) = (vertices, triangles);
        for (var t = 0; t + 2 < triangles.Count; t += 3)
        {
            Vector3 a = vertices[triangles[t]], b = vertices[triangles[t + 1]], c = vertices[triangles[t + 2]];
            var (x0, z0) = At(Vector3.Min(a, Vector3.Min(b, c)));
            var (x1, z1) = At(Vector3.Max(a, Vector3.Max(b, c)));
            if ((long)(x1 - x0 + 1) * (z1 - z0 + 1) > TooMany) { _huge.Add(t); continue; }
            for (var z = z0; z <= z1; z++)
                for (var x = x0; x <= x1; x++)
                {
                    if (!_squares.TryGetValue((x, z), out var list)) _squares[(x, z)] = list = [];
                    list.Add(t);
                }
        }
    }

    static (int, int) At(Vector3 p) => ((int)MathF.Floor(p.X / Square), (int)MathF.Floor(p.Z / Square));

    public bool Clear(Vector3 from, Vector3 to)
    {
        foreach (var t in _huge) if (Hits(t, from, to)) return false;
        var (x0, z0) = At(Vector3.Min(from, to));
        var (x1, z1) = At(Vector3.Max(from, to));
        for (var z = z0; z <= z1; z++)
            for (var x = x0; x <= x1; x++)
                if (_squares.TryGetValue((x, z), out var list))
                    foreach (var t in list) if (Hits(t, from, to)) return false;
        return true;
    }

    bool Hits(int t, Vector3 from, Vector3 to)
    {
        Vector3 a = _vertices[_triangles[t]], b = _vertices[_triangles[t + 1]] - a, c = _vertices[_triangles[t + 2]] - a, way = to - from;
        var p = Vector3.Cross(way, c);
        var det = Vector3.Dot(b, p);
        if (MathF.Abs(det) < 1e-9f) return false;
        var s = from - a;
        var u = Vector3.Dot(s, p) / det;
        if (u is < 0 or > 1) return false;
        var q = Vector3.Cross(s, b);
        var v = Vector3.Dot(way, q) / det;
        if (v < 0 || u + v > 1) return false;
        return Vector3.Dot(c, q) / det is >= 0 and <= 1;
    }
}
