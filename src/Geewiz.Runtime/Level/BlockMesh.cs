using System.Numerics;
using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>One flat side of a <see cref="BlockMesh"/>: its corners in order, anticlockwise seen from outside. It can have any number, and bend inwards (an L, a U).</summary>
public sealed class BlockFace
{
    public BlockFace() { }
    public BlockFace(params int[] points) => Points = points;

    /// <summary>Which of the shape's points are its corners.</summary>
    public int[] Points { get; set; } = [];

    /// <summary>Which surface it is painted with: 0 is the object's own Mesh Renderer, the others are its <see cref="LevelBlockSurface"/> children.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public int Surface { get; set; }

    /// <summary>Faces with the same number (above 0) are shaded as one curved surface where they meet. 0 is flat.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public int Smooth { get; set; }

    /// <summary>Slides the texture, in metres.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public Vector2 TextureOffset { get; set; }

    /// <summary>Turns the texture, in degrees.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public float TextureTurn { get; set; }

    /// <summary>How many metres of this face one picture covers. 0: as the whole block says.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public float TextureSize { get; set; }

    public BlockFace Copy() => With([.. Points]);

    /// <summary>A face painted and textured like this one, with other corners.</summary>
    public BlockFace With(params int[] points) => new() { Points = points, Surface = Surface, Smooth = Smooth, TextureOffset = TextureOffset, TextureTurn = TextureTurn, TextureSize = TextureSize };
}

/// <summary>An edge between two points of a <see cref="BlockMesh"/>, whichever way round.</summary>
public readonly record struct BlockEdge
{
    public BlockEdge(int a, int b) => (A, B) = a < b ? (a, b) : (b, a);
    public int A { get; }
    public int B { get; }
}

/// <summary>
/// A shape made of points and flat faces that share them, which can be pulled about, cut and added to: what a <see cref="LevelBlock"/> is made of. Neighbouring faces use the same points, so
/// it has no gaps to come apart at, and every operation keeps it that way.
/// </summary>
public sealed class BlockMesh
{
    public List<Vector3> Points { get; set; } = [];
    public List<BlockFace> Faces { get; set; } = [];

    /// <summary>Counts up with each change, so that what is drawn knows to follow. Call <see cref="Changed"/> after changing the lists yourself.</summary>
    [JsonIgnore] public int Version { get; private set; }

    public void Changed() { Version++; _triangles = null; }

    public BlockMesh Copy() => new() { Points = [.. Points], Faces = [.. Faces.Select(f => f.Copy())] };

    // ---------------------------------------------------------------- looking at it

    /// <summary>The way a face looks (its average, if its corners aren't quite in a plane).</summary>
    public Vector3 Normal(BlockFace face)
    {
        var sum = AreaNormal(face);
        return sum.LengthSquared() > 1e-16f ? Vector3.Normalize(sum) : Vector3.UnitY;
    }

    Vector3 AreaNormal(BlockFace face)
    {
        var (sum, loop) = (Vector3.Zero, face.Points);
        if (loop.Length == 0) return sum;
        var from = Points[loop[0]];
        for (var i = 1; i + 1 < loop.Length; i++) sum += Vector3.Cross(Points[loop[i]] - from, Points[loop[i + 1]] - from);
        return sum / 2;
    }

    public float Area(BlockFace face) => AreaNormal(face).Length();
    public Vector3 Centre(BlockFace face) => face.Points.Aggregate(Vector3.Zero, (sum, p) => sum + Points[p]) / Math.Max(face.Points.Length, 1);

    /// <summary>The face's own directions: across (to the right, seen from outside) and up. On floors and ceilings, up is −Z.</summary>
    public (Vector3 Right, Vector3 Up) Directions(BlockFace face)
    {
        var normal = Normal(face);
        var up = MathF.Abs(normal.Y) < 0.9f ? Vector3.UnitY : -Vector3.UnitZ;
        up = Vector3.Normalize(up - normal * Vector3.Dot(up, normal));
        return (Vector3.Cross(up, normal), up);
    }

    Vector2[] Flat(BlockFace face, Vector3 right, Vector3 up) => [.. face.Points.Select(p => new Vector2(Vector3.Dot(Points[p], right), Vector3.Dot(Points[p], up)))];

    static IEnumerable<(int A, int B)> Sides(BlockFace face)
    {
        for (var i = 0; i < face.Points.Length; i++) yield return (face.Points[i], face.Points[(i + 1) % face.Points.Length]);
    }

    public List<BlockEdge> EdgesOf(BlockFace face) => [.. Sides(face).Select(s => new BlockEdge(s.A, s.B))];

    /// <summary>Every edge, with the faces on either side of it (one, for an open edge).</summary>
    public Dictionary<BlockEdge, List<int>> Edges()
    {
        var edges = new Dictionary<BlockEdge, List<int>>();
        for (var f = 0; f < Faces.Count; f++)
            foreach (var edge in EdgesOf(Faces[f]))
            {
                if (!edges.TryGetValue(edge, out var faces)) edges[edge] = faces = [];
                faces.Add(f);
            }
        return edges;
    }

    /// <summary>Whether it is solid: every edge has exactly two faces, facing the same way round.</summary>
    [JsonIgnore]
    public bool IsClosed
    {
        get
        {
            var sides = new HashSet<(int, int)>();
            foreach (var side in Faces.SelectMany(Sides)) if (!sides.Add(side)) return false;
            return sides.All(s => sides.Contains((s.Item2, s.Item1)));
        }
    }

    /// <summary>How much space it takes up (when it is closed), in cubic metres.</summary>
    [JsonIgnore]
    public float Volume => Triangles().Sum(t => Vector3.Dot(Points[t.A], Vector3.Cross(Points[t.B], Points[t.C]))) / 6;

    List<(int Face, int A, int B, int C)>? _triangles;

    /// <summary>The faces cut into triangles, each with the face it is part of.</summary>
    public IReadOnlyList<(int Face, int A, int B, int C)> Triangles()
    {
        if (_triangles is { } known) return known;
        var made = new List<(int, int, int, int)>();
        for (var f = 0; f < Faces.Count; f++)
        {
            var loop = Faces[f].Points;
            if (loop.Length < 3) continue;
            if (loop.Length == 3) { made.Add((f, loop[0], loop[1], loop[2])); continue; }
            var (right, up) = Directions(Faces[f]);
            foreach (var (a, b, c) in Clip(Flat(Faces[f], right, up))) made.Add((f, loop[a], loop[b], loop[c]));
        }
        return _triangles = made;
    }

    /// <summary>
    /// Cuts a flat outline into triangles, using every one of its points (also those along a straight side, which a neighbour has a corner at), so that no cracks show. Of the corners that can be
    /// cut off it takes the one that leaves the best shaped triangle.
    /// </summary>
    static List<(int A, int B, int C)> Clip(Vector2[] outline)
    {
        static float Cross(Vector2 a, Vector2 b, Vector2 c) => (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
        var (left, result) = (Enumerable.Range(0, outline.Length).ToList(), new List<(int, int, int)>());
        while (left.Count > 3)
        {
            var (best, score) = (-1, 0f);
            for (var i = 0; i < left.Count; i++)
            {
                var (ia, ib, ic) = (left[(i + left.Count - 1) % left.Count], left[i], left[(i + 1) % left.Count]);
                var (a, b, c) = (outline[ia], outline[ib], outline[ic]);
                var area = Cross(a, b, c);
                var longest = MathF.Max(Vector2.DistanceSquared(a, b), MathF.Max(Vector2.DistanceSquared(b, c), Vector2.DistanceSquared(c, a)));
                if (longest < 1e-14f || area <= longest * 1e-5f || area / longest <= score) continue;
                var clear = true;
                foreach (var other in left)
                {
                    if (other == ia || other == ib || other == ic) continue;
                    var p = outline[other];
                    if (p == a || p == b || p == c) continue;
                    // (also not on the new side: that would leave a point on it that only one of the triangles has)
                    if (Cross(a, b, p) >= -longest * 1e-6f && Cross(b, c, p) >= -longest * 1e-6f && Cross(c, a, p) >= -longest * 1e-6f) { clear = false; break; }
                }
                if (clear) (best, score) = (i, area / longest);
            }
            if (best < 0) break;
            result.Add((left[(best + left.Count - 1) % left.Count], left[best], left[(best + 1) % left.Count]));
            left.RemoveAt(best);
        }
        for (var i = 1; i + 1 < left.Count; i++) result.Add((left[0], left[i], left[i + 1]));      // the last one (or, for an outline that crosses itself, whatever is left)
        return result;
    }

    /// <summary>The face a ray (in the block's own space) meets first from outside, and how far along; with <paramref name="inside"/>, one seen from behind when there is no other.</summary>
    public (int Face, float Distance)? Raycast(Ray ray, bool inside = true)
    {
        (int, float)? front = null, back = null;
        foreach (var (face, ia, ib, ic) in Triangles())
        {
            var (a, ab, ac) = (Points[ia], Points[ib] - Points[ia], Points[ic] - Points[ia]);
            var p = Vector3.Cross(ray.Direction, ac);
            var det = Vector3.Dot(ab, p);
            if (MathF.Abs(det) < 1e-12f) continue;
            var s = ray.Origin - a;
            var u = Vector3.Dot(s, p) / det;
            var q = Vector3.Cross(s, ab);
            var v = Vector3.Dot(ray.Direction, q) / det;
            if (u < -1e-5f || v < -1e-5f || u + v > 1 + 1e-5f) continue;
            var t = Vector3.Dot(ac, q) / det;
            if (t < 0) continue;
            ref var nearest = ref det > 0 ? ref front : ref back;
            if (nearest is not { } known || t < known.Item2) nearest = (face, t);
        }
        return front ?? (inside ? back : null);
    }

    // ---------------------------------------------------------------- keeping it tidy

    int Add(Vector3 point) { Points.Add(point); return Points.Count - 1; }

    /// <summary>Drops points no face uses, and faces with fewer than three corners. Returns where each point went (−1: gone).</summary>
    public int[] Tidy()
    {
        foreach (var face in Faces)
        {
            var loop = face.Points.Where((p, i) => p != face.Points[(i + 1) % face.Points.Length]).ToArray();
            if (loop.Length != face.Points.Length) face.Points = loop;
        }
        Faces.RemoveAll(f => f.Points.Distinct().Count() < 3);
        var used = Faces.SelectMany(f => f.Points).ToHashSet();
        var (map, kept) = (new int[Points.Count], new List<Vector3>());
        for (var i = 0; i < Points.Count; i++)
        {
            map[i] = used.Contains(i) ? kept.Count : -1;
            if (map[i] >= 0) kept.Add(Points[i]);
        }
        Points = kept;
        foreach (var face in Faces) face.Points = [.. face.Points.Select(p => map[p])];
        Changed();
        return map;
    }

    // ---------------------------------------------------------------- moving

    /// <summary>Moves points by a matrix.</summary>
    public void Transform(IEnumerable<int> points, Matrix4x4 by)
    {
        foreach (var p in points.Distinct()) Points[p] = Vector3.Transform(Points[p], by);
        Changed();
    }

    /// <summary>Puts points on the nearest crossing of a grid.</summary>
    public void Snap(IEnumerable<int> points, float step)
    {
        if (step <= 0) return;
        foreach (var p in points.Distinct())
            Points[p] = new(MathF.Round(Points[p].X / step) * step, MathF.Round(Points[p].Y / step) * step, MathF.Round(Points[p].Z / step) * step);
        Changed();
    }

    // ---------------------------------------------------------------- faces

    /// <summary>
    /// Pulls faces out (or pushes them in, below 0) with new sides behind them. <paramref name="together"/>: faces next to each other move as one; otherwise each along its own normal. The faces keep
    /// their numbers.
    /// </summary>
    public void Extrude(IEnumerable<int> faces, float distance, bool together = true)
    {
        var all = faces.Distinct().ToList();
        foreach (var group in together ? [all] : all.Select(f => new List<int> { f }).ToList())
        {
            var ways = new Dictionary<int, List<Vector3>>();
            foreach (var f in group)
            {
                var normal = Normal(Faces[f]);
                foreach (var p in Faces[f].Points)
                {
                    if (!ways.TryGetValue(p, out var normals)) ways[p] = normals = [];
                    if (!normals.Exists(n => Vector3.Dot(n, normal) > 0.9999f)) normals.Add(normal);
                }
            }
            var moved = ways.ToDictionary(w => w.Key, w =>
            {
                // So far that each of the faces meeting here ends up the full distance away.
                var way = w.Value.Aggregate(Vector3.Zero, (a, b) => a + b);
                if (way.LengthSquared() < 1e-8f) way = w.Value[0];
                way = Vector3.Normalize(way);
                return Add(Points[w.Key] + way * (distance / MathF.Max(w.Value.Min(n => Vector3.Dot(n, way)), 0.25f)));
            });
            var sides = group.SelectMany(f => Sides(Faces[f]).Select(s => (Side: s, Face: Faces[f]))).ToList();
            var inner = sides.Select(s => s.Side).ToHashSet();
            var walls = sides.Where(s => !inner.Contains((s.Side.B, s.Side.A))).Select(s => Wall(s.Face, s.Side.A, s.Side.B, moved[s.Side.B], moved[s.Side.A])).ToList();
            foreach (var f in group) Faces[f].Points = [.. Faces[f].Points.Select(p => moved[p])];
            Faces.AddRange(walls);
        }
        Tidy();
    }

    /// <summary>A new side: painted like the face it came from, with the texture lying as on any other side.</summary>
    static BlockFace Wall(BlockFace like, params int[] points) => new(points) { Surface = like.Surface, TextureSize = like.TextureSize };

    /// <summary>Makes each face smaller within itself, with a border round it: for frames, ledges, panels. Never so small that it turns inside out. The faces keep their numbers.</summary>
    public void Inset(IEnumerable<int> faces, float amount)
    {
        foreach (var f in faces.Distinct().ToList())
        {
            var face = Faces[f];
            var (normal, loop) = (Normal(face), face.Points);
            Vector3[]? Try(float by)
            {
                var result = new Vector3[loop.Length];
                for (var i = 0; i < loop.Length; i++)
                {
                    var (from, at, to) = (Points[loop[(i + loop.Length - 1) % loop.Length]], Points[loop[i]], Points[loop[(i + 1) % loop.Length]]);
                    var (a, b) = (Vector3.Cross(normal, Unit(at - from)), Vector3.Cross(normal, Unit(to - at)));
                    var way = Unit(a + b);
                    result[i] = at + way * (by / MathF.Max(Vector3.Dot(way, b), 0.2f));
                }
                for (var i = 0; i < loop.Length; i++)
                    if (Vector3.Dot(result[(i + 1) % loop.Length] - result[i], Points[loop[(i + 1) % loop.Length]] - Points[loop[i]]) <= 0) return null;
                return result;
            }
            var inside = Try(amount);
            for (var by = amount; inside is null && by > 1e-4f; inside = Try(by)) by *= 0.8f;
            if (inside is null) continue;
            var made = inside.Select(Add).ToArray();
            for (var i = 0; i < loop.Length; i++)
            {
                var next = (i + 1) % loop.Length;
                Faces.Add(face.With(loop[i], loop[next], made[next], made[i]));
            }
            face.Points = made;
        }
        Tidy();
    }

    static Vector3 Unit(Vector3 v) => v.LengthSquared() > 1e-16f ? Vector3.Normalize(v) : Vector3.Zero;

    /// <summary>Takes faces away, leaving a hole.</summary>
    public void Delete(IEnumerable<int> faces)
    {
        foreach (var f in faces.Distinct().OrderDescending()) Faces.RemoveAt(f);
        Tidy();
    }

    /// <summary>Turns faces to look the other way.</summary>
    public void Flip(IEnumerable<int> faces)
    {
        foreach (var f in faces.Distinct()) Array.Reverse(Faces[f].Points);
        Changed();
    }

    /// <summary>Cuts each face into one piece per corner, meeting in the middle. Returns all the pieces.</summary>
    public List<int> Subdivide(IEnumerable<int> faces)
    {
        var chosen = faces.Distinct().ToList();
        var corners = chosen.ToDictionary(f => f, f => Faces[f].Points.ToArray());
        var middle = chosen.SelectMany(f => EdgesOf(Faces[f])).Distinct().ToList().ToDictionary(e => e, e => SplitEdge(e, 0.5f));
        var made = new List<int>();
        foreach (var f in chosen)
        {
            var (loop, centre) = (corners[f], Add(corners[f].Aggregate(Vector3.Zero, (sum, p) => sum + Points[p]) / corners[f].Length));
            for (var i = 0; i < loop.Length; i++)
            {
                int[] piece = [middle[new(loop[(i + loop.Length - 1) % loop.Length], loop[i])], loop[i], middle[new(loop[i], loop[(i + 1) % loop.Length])], centre];
                if (i == 0) { corners[f] = piece; made.Add(f); }
                else { Faces.Add(Faces[f].With(piece)); made.Add(Faces.Count - 1); }
            }
        }
        foreach (var f in chosen) Faces[f].Points = corners[f];
        Changed();
        return made;
    }

    /// <summary>Makes one face of several next to each other. Returns its number, or null when they aren't in one piece (or go round a hole).</summary>
    public int? Merge(IEnumerable<int> faces)
    {
        var chosen = faces.Distinct().Order().ToList();
        if (chosen.Count < 2) return null;
        var sides = chosen.SelectMany(f => Sides(Faces[f])).ToHashSet();
        var loops = Loops(sides.Where(s => !sides.Contains((s.B, s.A))));
        if (loops.Count != 1) return null;
        Faces[chosen[0]].Points = [.. loops[0]];
        foreach (var f in chosen.Skip(1).Reverse()) Faces.RemoveAt(f);
        Tidy();
        return chosen[0];
    }

    /// <summary>Joins sides end to end into closed loops (those that don't close are left out).</summary>
    static List<List<int>> Loops(IEnumerable<(int A, int B)> sides)
    {
        var next = sides.GroupBy(s => s.A).ToDictionary(g => g.Key, g => new Queue<int>(g.Select(s => s.B)));
        var loops = new List<List<int>>();
        foreach (var start in next.Keys.ToList())
            while (next[start].Count > 0)
            {
                var loop = new List<int>();
                var at = start;
                while (next.TryGetValue(at, out var on) && on.TryDequeue(out var to)) { loop.Add(at); at = to; if (at == start) break; }
                if (at == start && loop.Count > 2) loops.Add(loop);
            }
        return loops;
    }

    /// <summary>Takes two faces away and joins their edges with a tunnel (through a wall) or a bridge (between two blocks' ends). They need as many corners as each other.</summary>
    public bool BridgeFaces(int first, int second)
    {
        if (first == second || first < 0 || second < 0) return false;
        var (a, b, like) = (Faces[first].Points, Faces[second].Points, Faces[first]);
        if (a.Length != b.Length || a.Intersect(b).Any()) return false;
        // The way round that twists least.
        var n = a.Length;
        var turn = Enumerable.Range(0, n).MinBy(k => Enumerable.Range(0, n).Sum(i => Vector3.DistanceSquared(Points[a[i]], Points[b[(k - i + n) % n]])));
        var walls = Enumerable.Range(0, n).Select(i => Wall(like, a[i], a[(i + 1) % n], b[(turn - i - 1 + 2 * n) % n], b[(turn - i + n) % n])).ToList();
        Faces.AddRange(walls);
        Delete([first, second]);
        return true;
    }

    // ---------------------------------------------------------------- edges and points

    /// <summary>Puts a new point on an edge, <paramref name="t"/> of the way from its A to its B. Returns the point.</summary>
    public int SplitEdge(BlockEdge edge, float t)
    {
        var made = Add(Vector3.Lerp(Points[edge.A], Points[edge.B], t));
        foreach (var face in Faces)
            for (var i = 0; i < face.Points.Length; i++)
                if (new BlockEdge(face.Points[i], face.Points[(i + 1) % face.Points.Length]) == edge)
                {
                    face.Points = [.. face.Points[..(i + 1)], made, .. face.Points[(i + 1)..]];
                    break;
                }
        Changed();
        return made;
    }

    /// <summary>Cuts a face in two from one of its corners to another. Returns the new half, or null when they aren't both in one face or already have an edge between them.</summary>
    public int? Connect(int a, int b)
    {
        for (var f = 0; f < Faces.Count; f++) if (Connect(f, a, b) is { } made) return made;
        return null;
    }

    int? Connect(int f, int a, int b)
    {
        var loop = Faces[f].Points;
        var (i, j) = (Array.IndexOf(loop, a), Array.IndexOf(loop, b));
        if (i < 0 || j < 0) return null;
        if (i > j) (i, j) = (j, i);
        if (j - i < 2 || i + loop.Length - j < 2) return null;
        Faces.Add(Faces[f].With(loop[i..(j + 1)]));
        Faces[f].Points = [.. loop[j..], .. loop[..(i + 1)]];
        Changed();
        return Faces.Count - 1;
    }

    /// <summary>Cuts across every face that two (or more) of the edges belong to, from the middle of one to the middle of the next. Returns the new edges.</summary>
    public List<BlockEdge> ConnectEdges(IEnumerable<BlockEdge> edges)
    {
        var middles = edges.Distinct().ToList().Select(e => SplitEdge(e, 0.5f)).ToHashSet();
        var made = new List<BlockEdge>();
        for (var f = Faces.Count - 1; f >= 0; f--)
        {
            var on = Faces[f].Points.Where(middles.Contains).ToList();
            for (var i = 0; i + 1 < on.Count; i += 2) if (Connect(on[i], on[i + 1]) is not null) made.Add(new(on[i], on[i + 1]));
        }
        return made;
    }

    /// <summary>The edges side by side with this one round the block, through four-sided faces: what <see cref="CutLoop"/> cuts. Each from the same side to the other.</summary>
    public List<(int From, int To)> Ring(BlockEdge edge) => Walk(edge).Rungs;

    (List<(int From, int To)> Rungs, List<int> Faces, bool Closed) Walk(BlockEdge edge)
    {
        var edges = Edges();
        if (!edges.TryGetValue(edge, out var beside)) return ([], [], false);
        List<(int, int)> rungs = [(edge.A, edge.B)];
        var crossed = new List<int>();
        foreach (var way in beside.ToList())
        {
            var (face, rung) = (way, (A: edge.A, B: edge.B));
            var found = new List<(int, int)>();
            while (Faces[face].Points is { Length: 4 } q && !crossed.Contains(face))
            {
                var i = Array.IndexOf(q, rung.A);
                // The far side, the same way round as this one.
                rung = q[(i + 1) % 4] == rung.B ? (q[(i + 3) % 4], q[(i + 2) % 4]) : (q[(i + 1) % 4], q[(i + 2) % 4]);
                crossed.Add(face);
                if (new BlockEdge(rung.A, rung.B) == edge) { rungs.AddRange(found); return (rungs, crossed, true); }
                found.Add(rung);
                var on = edges[new(rung.A, rung.B)].Where(f => f != face).ToList();
                if (on.Count != 1) break;
                face = on[0];
            }
            rungs.AddRange(found);
        }
        return (rungs, crossed, false);
    }

    /// <summary>Cuts right round the block through the faces side by side with an edge, <paramref name="t"/> of the way along it. Returns the new edges.</summary>
    public List<BlockEdge> CutLoop(BlockEdge edge, float t = 0.5f)
    {
        var (rungs, crossed, _) = Walk(edge);
        var on = new HashSet<int>();
        foreach (var (from, to) in rungs) on.Add(SplitEdge(new(from, to), from < to ? t : 1 - t));
        var made = new List<BlockEdge>();
        foreach (var f in crossed)
            if (Faces[f].Points.Where(on.Contains).ToList() is [var a, var b] && Connect(f, a, b) is not null) made.Add(new(a, b));
        return made;
    }

    /// <summary>
    /// Cuts edges off flat, <paramref name="width"/> back along the faces on either side: softens a corner. Corners where several meet get a face of their own. Open edges are left. Returns the new faces.
    /// </summary>
    public List<int> Bevel(IEnumerable<BlockEdge> edges, float width)
    {
        var known = Edges();
        var cut = edges.Where(e => known.TryGetValue(e, out var beside) && beside.Count == 2).ToHashSet();
        if (cut.Count == 0 || width <= 0) return [];
        var touched = cut.SelectMany(e => new[] { e.A, e.B }).ToHashSet();
        // Never past the middle of a side, or two cuts would cross.
        foreach (var face in Faces)
            foreach (var (a, b) in Sides(face))
                if (touched.Contains(a) || touched.Contains(b)) width = MathF.Min(width, Vector3.Distance(Points[a], Points[b]) * 0.45f);

        var slid = new Dictionary<(int, int), int>();
        int Slide(int from, int to, float by)
        {
            if (slid.TryGetValue((from, to), out var made)) return made;
            var length = Vector3.Distance(Points[from], Points[to]);
            return slid[(from, to)] = Add(Vector3.Lerp(Points[from], Points[to], MathF.Min(by / MathF.Max(length, 1e-6f), 0.45f)));
        }

        // Where each face's corners go. First the faces beside a cut, which say how far; then the ones that only have a corner taken off.
        var corner = new Dictionary<(int Face, int Point), int[]>();
        foreach (var beside in new[] { true, false })
            for (var f = 0; f < Faces.Count; f++)
            {
                var loop = Faces[f].Points;
                for (var i = 0; i < loop.Length; i++)
                {
                    var (from, at, to) = (loop[(i + loop.Length - 1) % loop.Length], loop[i], loop[(i + 1) % loop.Length]);
                    if (!touched.Contains(at)) continue;
                    var (before, after) = (cut.Contains(new(from, at)), cut.Contains(new(at, to)));
                    if (beside != (before || after)) continue;
                    var (back, on) = (Unit(Points[from] - Points[at]), Unit(Points[to] - Points[at]));
                    var sine = MathF.Max(Vector3.Cross(back, on).Length(), 0.3f);
                    corner[(f, at)] = (before, after) switch
                    {
                        (true, true) => [Add(Points[at] + (back + on) * (width / sine))],
                        (true, false) => [Slide(at, to, width / sine)],
                        (false, true) => [Slide(at, from, width / sine)],
                        _ => [Slide(at, from, width), Slide(at, to, width)],
                    };
                }
            }

        var made = new List<int>();
        var gaps = touched.ToDictionary(p => p, _ => new List<(int, int)>());
        void Cut(BlockFace like, int[] points)
        {
            points = [.. points.Where((p, i) => p != points[(i + 1) % points.Length])];
            if (points.Distinct().Count() < 3) return;
            Faces.Add(Wall(like, points));
            made.Add(Faces.Count - 1);
        }
        foreach (var edge in cut)
        {
            var (f, g) = (known[edge][0], known[edge][1]);
            if (!Sides(Faces[f]).Contains((edge.A, edge.B))) (f, g) = (g, f);
            var (a1, b1, a2, b2) = (corner[(f, edge.A)][0], corner[(f, edge.B)][0], corner[(g, edge.A)][0], corner[(g, edge.B)][0]);
            Cut(Faces[f], [b1, a1, a2, b2]);
            if (a1 != a2) gaps[edge.A].Add((a2, a1));
            if (b1 != b2) gaps[edge.B].Add((b1, b2));
        }
        var painted = touched.ToDictionary(p => p, p => Faces.First(f => f.Points.Contains(p)));
        foreach (var ((_, point), to) in corner) if (to.Length == 2) gaps[point].Add((to[1], to[0]));
        foreach (var group in corner.GroupBy(c => c.Key.Face))
        {
            var at = group.ToDictionary(c => c.Key.Point, c => c.Value);
            Faces[group.Key].Points = [.. Faces[group.Key].Points.SelectMany(p => at.TryGetValue(p, out var to) ? to : [p])];
        }
        foreach (var (point, sides) in gaps)
        {
            var set = sides.ToHashSet();
            foreach (var loop in Loops(set.Where(s => !set.Contains((s.Item2, s.Item1))).Select(s => (s.Item1, s.Item2)))) Cut(painted[point], [.. loop]);
        }
        Tidy();
        return made;
    }

    /// <summary>Joins two open edges with a new face. Returns it, or null when either has faces on both sides.</summary>
    public int? BridgeEdges(BlockEdge first, BlockEdge second)
    {
        if (first == second || Open(first) is not { } a || Open(second) is not { } b) return null;
        int[] loop = [a.B, a.A, b.B, b.A];
        Faces.Add(Wall(a.Face, [.. loop.Where((p, i) => p != loop[(i + 1) % 4])]));
        Changed();
        return Faces.Count - 1;
    }

    (int A, int B, BlockFace Face)? Open(BlockEdge edge)
    {
        var on = Faces.SelectMany(f => Sides(f).Where(s => new BlockEdge(s.A, s.B) == edge).Select(s => (s.A, s.B, f))).Take(2).ToList();
        return on.Count == 1 ? on[0] : null;
    }

    /// <summary>Pulls open edges out into new faces, joined where the edges are. Returns the edges that moved (none, if any of them has faces on both sides).</summary>
    public List<BlockEdge> ExtrudeEdges(IEnumerable<BlockEdge> edges, Vector3 by)
    {
        var sides = edges.Distinct().Select(Open).ToList();
        if (sides.Exists(s => s is null)) return [];
        var moved = sides.SelectMany(s => new[] { s!.Value.A, s.Value.B }).Distinct().ToDictionary(p => p, p => Add(Points[p] + by));
        foreach (var (a, b, face) in sides.Select(s => s!.Value)) Faces.Add(Wall(face, b, a, moved[a], moved[b]));
        Changed();
        return [.. sides.Select(s => new BlockEdge(moved[s!.Value.A], moved[s.Value.B]))];
    }

    /// <summary>Closes the hole an open edge is part of with a face. Returns it, or null when there is no hole.</summary>
    public int? Fill(BlockEdge edge)
    {
        if (Open(edge) is not { } side) return null;
        var sides = Faces.SelectMany(Sides).ToHashSet();
        foreach (var loop in Loops(sides.Where(s => !sides.Contains((s.B, s.A))).Select(s => (s.B, s.A))))
        {
            if (!loop.Contains(side.A) || !loop.Contains(side.B)) continue;
            Faces.Add(Wall(side.Face, [.. loop]));
            Changed();
            return Faces.Count - 1;
        }
        return null;
    }

    /// <summary>Makes one point of several, in their middle. Returns it.</summary>
    public int? Weld(IEnumerable<int> points)
    {
        var chosen = points.Distinct().ToHashSet();
        if (chosen.Count < 2) return null;
        var into = chosen.Min();
        Points[into] = chosen.Aggregate(Vector3.Zero, (sum, p) => sum + Points[p]) / chosen.Count;
        foreach (var face in Faces) face.Points = [.. face.Points.Select(p => chosen.Contains(p) ? into : p)];
        return Tidy()[into] is >= 0 and var at ? at : null;
    }

    /// <summary>Joins points that are (nearly) in the same place: two shapes that touch become one. Returns how many went.</summary>
    public int WeldNear(float distance = 0.001f)
    {
        var (first, before) = (new Dictionary<int, int>(), Points.Count);
        for (var i = 0; i < Points.Count; i++)
        {
            first[i] = i;
            for (var j = 0; j < i; j++) if (first[j] == j && Vector3.DistanceSquared(Points[i], Points[j]) <= distance * distance) { first[i] = j; break; }
        }
        foreach (var face in Faces) face.Points = [.. face.Points.Select(p => first[p])];
        Tidy();
        return before - Points.Count;
    }

    // ---------------------------------------------------------------- openings

    /// <summary>
    /// Draws a rectangle on a face and makes it a face of its own, to paint, push in or pull out. Its middle and size are along the face's <see cref="Directions"/>, in metres. It has to lie inside the
    /// face; its bottom may be on the face's edge, as a door's is. Returns it, or null when it doesn't fit.
    /// </summary>
    public int? Imprint(int f, Vector2 middle, Vector2 size)
    {
        var face = Faces[f];
        var (right, up) = Directions(face);
        var depth = Vector3.Dot(Centre(face), Normal(face));
        Vector3 Place(float x, float y) => right * x + up * y + Normal3(right, up) * depth;
        if (!Fits(f, right, up, middle, size, out var sill)) return null;
        var (low, high) = (middle - size / 2, middle + size / 2);

        // A door: the sill's edge gets the two feet, and the outline goes round.
        if (sill is { } bottom)
        {
            var (a, b) = OnEdge(bottom, Place(low.X, low.Y), Place(high.X, low.Y));
            var (c, d) = (Add(Place(high.X, high.Y)), Add(Place(low.X, high.Y)));
            face.Points = Between(face.Points, a, b, [d, c]);
            Faces.Add(face.With(a, b, c, d));
            Changed();
            return Faces.Count - 1;
        }

        // A window: the face is cut in two through its middle, from the edge above to the edge below, and each half goes round its side of it.
        var flat = Flat(face, right, up);
        (float Y, int Side)? over = null, under = null;
        for (var i = 0; i < flat.Length; i++)
        {
            var (a, b) = (flat[i], flat[(i + 1) % flat.Length]);
            if ((a.X <= middle.X) == (b.X <= middle.X)) continue;
            var y = a.Y + (b.Y - a.Y) * (middle.X - a.X) / (b.X - a.X);
            if (y > middle.Y && (over is null || y < over.Value.Y)) over = (y, i);
            if (y < middle.Y && (under is null || y > under.Value.Y)) under = (y, i);
        }
        if (over is not { } o || under is not { } u) return null;
        int Side(int i, float y)
        {
            var (a, b) = (face.Points[i], face.Points[(i + 1) % face.Points.Length]);
            var place = Place(middle.X, y);
            if (Vector3.DistanceSquared(place, Points[a]) < 1e-8f) return a;
            if (Vector3.DistanceSquared(place, Points[b]) < 1e-8f) return b;
            var edge = new BlockEdge(a, b);
            return SplitEdge(edge, Along(edge, place));
        }
        var (first, second) = o.Side > u.Side ? (o, u) : (u, o);      // the later one first, so the other keeps its number
        var (p, q) = (Side(first.Side, first.Y), Side(second.Side, second.Y));
        var (top, foot) = o.Side > u.Side ? (p, q) : (q, p);
        if (Connect(f, top, foot) is not { } other) return null;
        // Which half is which: seen from outside, the left one goes down the cut (its corners run anticlockwise: the cut is on its right, going up).
        var leftHalf = Next(Faces[f].Points, foot) == top ? f : other;
        var rightHalf = leftHalf == f ? other : f;
        var (tm, bm) = (Add(Place(middle.X, high.Y)), Add(Place(middle.X, low.Y)));
        var (tl, bl, tr, br) = (Add(Place(low.X, high.Y)), Add(Place(low.X, low.Y)), Add(Place(high.X, high.Y)), Add(Place(high.X, low.Y)));
        Faces[leftHalf].Points = Between(Faces[leftHalf].Points, foot, top, [bm, bl, tl, tm]);
        Faces[rightHalf].Points = Between(Faces[rightHalf].Points, top, foot, [tm, tr, br, bm]);
        Faces.Add(Faces[f].With(bl, bm, br, tr, tm, tl));
        Changed();
        return Faces.Count - 1;
    }

    static Vector3 Normal3(Vector3 right, Vector3 up) => Vector3.Cross(right, up);
    static int Next(int[] loop, int point) => loop[(Array.IndexOf(loop, point) + 1) % loop.Length];
    static int[] Between(int[] loop, int a, int b, int[] put) => Next(loop, a) == b ? [.. loop.SelectMany(p => p == a ? [p, .. put] : new[] { p })] : loop;

    float Along(BlockEdge edge, Vector3 place)
    {
        var (a, b) = (Points[edge.A], Points[edge.B]);
        return Math.Clamp(Vector3.Dot(place - a, b - a) / MathF.Max(Vector3.DistanceSquared(a, b), 1e-12f), 0, 1);
    }

    /// <summary>Two points on a side of a face, in the way the side runs; its own ends, when they are there.</summary>
    (int A, int B) OnEdge((int A, int B) side, Vector3 a, Vector3 b)
    {
        if (Vector3.Dot(b - a, Points[side.B] - Points[side.A]) < 0) (a, b) = (b, a);
        int Put(int from, int to, Vector3 place)
        {
            if (Vector3.DistanceSquared(place, Points[from]) < 1e-8f) return from;
            if (Vector3.DistanceSquared(place, Points[to]) < 1e-8f) return to;
            var edge = new BlockEdge(from, to);
            return SplitEdge(edge, Along(edge, place));
        }
        var first = Put(side.A, side.B, a);
        return (first, Put(first, side.B, b));
    }

    /// <summary>Whether a rectangle lies inside a face, and the side its bottom is on, if any.</summary>
    bool Fits(int f, Vector3 right, Vector3 up, Vector2 middle, Vector2 size, out (int A, int B)? sill)
    {
        sill = null;
        const float near = 1e-3f;
        if (size.X < 0.01f || size.Y < 0.01f) return false;
        var (flat, loop) = (Flat(Faces[f], right, up), Faces[f].Points);
        if (!Polygon2D.Contains(flat, middle)) return false;
        var (low, high) = (middle - size / 2, middle + size / 2);
        for (var i = 0; i < flat.Length; i++)
        {
            var (a, b) = (flat[i], flat[(i + 1) % flat.Length]);
            // Along the bottom, and reaching from one end of it to the other.
            if (MathF.Abs(a.Y - low.Y) < near && MathF.Abs(b.Y - low.Y) < near && MathF.Min(a.X, b.X) < low.X + near && MathF.Max(a.X, b.X) > high.X - near) { sill = (loop[i], loop[(i + 1) % loop.Length]); continue; }
            // Any other side has to stay out of the rectangle: clip it to that.
            var (from, to, way) = (0f, 1f, b - a);
            bool Clip(float start, float step, float min, float max)
            {
                if (MathF.Abs(step) < 1e-9f) return start > min && start < max;
                var (t0, t1) = ((min - start) / step, (max - start) / step);
                (from, to) = (MathF.Max(from, MathF.Min(t0, t1)), MathF.Min(to, MathF.Max(t0, t1)));
                return from < to;
            }
            if (Clip(a.X, way.X, low.X - near / 2, high.X + near / 2) && Clip(a.Y, way.Y, low.Y - near / 2, high.Y + near / 2) && !(MathF.Abs(a.Y - low.Y) < near && MathF.Abs(b.Y - low.Y) < near)) return false;
        }
        return true;
    }

    /// <summary>Whether <see cref="CutOpening"/> would work here, without doing it.</summary>
    public bool CanCutOpening(int f, Vector2 middle, Vector2 size)
    {
        var (right, up) = Directions(Faces[f]);
        return Fits(f, right, up, middle, size, out _) && Behind(f, middle, size) is not null;
    }

    /// <summary>
    /// Cuts a doorway or a window right through a wall: a rectangle on this face (see <see cref="Imprint"/>), the same on the face behind it, and the sides between. A door, whose bottom is on the face's edge,
    /// is open to the floor. False when it doesn't fit, or there is no flat face behind it to come out at.
    /// </summary>
    public bool CutOpening(int f, Vector2 middle, Vector2 size)
    {
        var (right, up) = Directions(Faces[f]);
        if (!Fits(f, right, up, middle, size, out _) || Behind(f, middle, size) is not { } back) return false;
        var undo = Copy();
        if (Imprint(f, middle, size) is { } here && Imprint(back.Face, back.Middle, size) is { } there)
        {
            // Both feet on edges of one face underneath: that strip of it goes, or the doorway would have a floor as thin as paper.
            var (a, b) = (Faces[here].Points, Faces[there].Points);
            var strip = -1;
            if (a.Length == 4 && b.Length == 4 && a.Concat(b.Take(2)).Distinct().Count() == 6)
            {
                int[] feet = [a[0], a[1], b[0], b[1]];
                if (Faces.FindIndex(face => feet.All(face.Points.Contains)) is >= 0 and var under)
                {
                    Connect(under, a[0], b[1]);
                    Connect(a[1], b[0]);
                    strip = Faces.FindIndex(face => face.Points.Length == 4 && feet.All(face.Points.Contains));
                }
            }
            var foot = (Points[a[0]] + Points[a[1]] + Points[b[0]] + Points[b[1]]) / 4;
            if (strip >= 0) Faces[strip].Points = [];
            if (BridgeFaces(here, there))
            {
                // (The bridge made a floor for the doorway too: the one lying where the strip was.)
                if (strip >= 0 && Faces.FindLastIndex(face => face.Points.Length == 4 && Vector3.DistanceSquared(Centre(face), foot) < 1e-6f) is >= 0 and var floor) Delete([floor]);
                return true;
            }
        }
        (Points, Faces) = (undo.Points, undo.Faces);
        Changed();
        return false;
    }

    /// <summary>The nearest face straight behind that looks the other way and has room for the rectangle, with where its middle is there.</summary>
    (int Face, Vector2 Middle)? Behind(int f, Vector2 middle, Vector2 size)
    {
        var normal = Normal(Faces[f]);
        var (right, up) = Directions(Faces[f]);
        var here = Vector3.Dot(Centre(Faces[f]), normal);
        var place = right * middle.X + up * middle.Y + normal * here;
        (int, Vector2)? found = null;
        var nearest = float.MaxValue;
        for (var g = 0; g < Faces.Count; g++)
        {
            if (Vector3.Dot(Normal(Faces[g]), normal) > -0.999f) continue;
            var depth = here - Vector3.Dot(Centre(Faces[g]), normal);
            if (depth < 1e-3f || depth >= nearest) continue;
            var (r, u) = Directions(Faces[g]);
            var there = place - normal * depth;
            var at = new Vector2(Vector3.Dot(there, r), Vector3.Dot(there, u));
            // The first one behind the middle decides, whether it has room or not: what lies beyond it is another wall.
            if (!Polygon2D.Contains(Flat(Faces[g], r, u), at)) continue;
            nearest = depth;
            found = Fits(g, r, u, at, MathF.Abs(Vector3.Dot(r, right)) > 0.999f ? size : new Vector2(-1), out _) ? (g, at) : null;
        }
        return found;
    }

    // ---------------------------------------------------------------- choosing

    /// <summary>The faces that lie in one flat piece with a face.</summary>
    public List<int> Coplanar(int f) => Spread(f, (a, b) => Vector3.Dot(Normal(Faces[a]), Normal(Faces[b])) > 0.999f);

    /// <summary>Every face joined to a face, however far round.</summary>
    public List<int> Island(int f) => Spread(f, (_, _) => true);

    List<int> Spread(int f, Func<int, int, bool> across)
    {
        var beside = Edges();
        var (found, todo) = (new HashSet<int> { f }, new Queue<int>([f]));
        while (todo.TryDequeue(out var at))
            foreach (var other in EdgesOf(Faces[at]).SelectMany(e => beside[e]))
                if (across(at, other) && found.Add(other)) todo.Enqueue(other);
        return [.. found.Order()];
    }

    // ---------------------------------------------------------------- drawing

    /// <summary>
    /// A mesh to draw of the faces painted with some surfaces. Textures lie flat on each face and are measured in metres, so they run on across neighbouring blocks and keep their size when a face is pulled.
    /// </summary>
    public (Vector3[] Positions, Vector3[] Normals, Vector2[] UVs, uint[] Indices) Build(float textureSize, Func<int, bool>? surfaces = null)
    {
        var round = new Dictionary<(int Point, int Smooth), Vector3>();
        foreach (var face in Faces)
            if (face.Smooth > 0)
            {
                var normal = AreaNormal(face);
                foreach (var p in face.Points) round[(p, face.Smooth)] = round.GetValueOrDefault((p, face.Smooth)) + normal;
            }
        var (positions, normals, uvs, indices) = (new List<Vector3>(), new List<Vector3>(), new List<Vector2>(), new List<uint>());
        var (current, at) = (-1, new Dictionary<int, uint>());
        foreach (var (f, a, b, c) in Triangles())
        {
            var face = Faces[f];
            if (surfaces is not null && !surfaces(face.Surface)) continue;
            if (f != current)
            {
                (current, at) = (f, []);
                var normal = Normal(face);
                var (right, up) = Directions(face);
                var (sin, cos) = MathF.SinCos(face.TextureTurn * MathF.PI / 180);
                var size = MathF.Max(face.TextureSize > 0 ? face.TextureSize : textureSize, 0.001f);
                foreach (var p in face.Points)
                {
                    if (!at.TryAdd(p, (uint)positions.Count)) continue;
                    positions.Add(Points[p]);
                    normals.Add(face.Smooth > 0 && round[(p, face.Smooth)] is var sum && sum.LengthSquared() > 1e-16f ? Vector3.Normalize(sum) : normal);
                    var flat = new Vector2(Vector3.Dot(Points[p], right), Vector3.Dot(Points[p], up)) - face.TextureOffset;
                    flat = new(flat.X * cos + flat.Y * sin, flat.Y * cos - flat.X * sin);
                    uvs.Add(new(flat.X / size, -flat.Y / size));
                }
            }
            indices.AddRange([at[a], at[b], at[c]]);
        }
        if (indices.Count == 0) return ([default, default, default], [Vector3.UnitY, Vector3.UnitY, Vector3.UnitY], [default, default, default], [0, 1, 2]);     // (nothing to see)
        return ([.. positions], [.. normals], [.. uvs], [.. indices]);
    }
}
