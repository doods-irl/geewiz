using System.Numerics;
using System.Runtime.CompilerServices;

namespace Geewiz;

/// <summary>How something comes apart.</summary>
public enum BreakPattern
{
    /// <summary>Lumps of about the same size: stone, concrete, plaster, pottery.</summary>
    Chunks,
    /// <summary>Long thin pieces along the object's length: planks, posts, crates.</summary>
    Splinters,
    /// <summary>Courses of bricks, each row half a brick along from the last.</summary>
    Bricks,
    /// <summary>A star of cracks round the place that was hit, small near it and large further out: windows, screens, ice.</summary>
    Shards,
}

/// <summary>How a shape is to be cut (see <see cref="Fracture"/>).</summary>
/// <param name="Hit">Where it was hit, for <see cref="BreakPattern.Shards"/>, in the shape's own space. Null: its middle.</param>
internal readonly record struct CutSettings(BreakPattern Pattern, int Pieces, int Seed, Vector3 BrickSize, Vector3? Hit = null);

/// <summary>A triangle's corner.</summary>
internal readonly record struct CutVertex(Vector3 Position, Vector3 Normal, Vector2 UV)
{
    public static CutVertex Lerp(in CutVertex a, in CutVertex b, float t)
    {
        var normal = Vector3.Lerp(a.Normal, b.Normal, t);
        return new(Vector3.Lerp(a.Position, b.Position, t), normal.LengthSquared() > 1e-12f ? Vector3.Normalize(normal) : a.Normal, Vector2.Lerp(a.UV, b.UV, t));
    }
}

/// <summary>A triangle of a shape being cut: which skin it is drawn with, and for a cut face, the cell on the other side of the cut (-1: it was on the outside).</summary>
internal readonly record struct CutTriangle(CutVertex A, CutVertex B, CutVertex C, int Skin, int Across = -1)
{
    public Vector3 Cross => Vector3.Cross(B.Position - A.Position, C.Position - A.Position);
}

/// <summary>One piece of a broken shape. Its triangles are around its own middle, <see cref="Centre"/>, which is where it was in the whole.</summary>
internal sealed class CutPiece
{
    public required Vector3 Centre { get; init; }
    /// <summary>The box round it, in the whole shape's space.</summary>
    public required Vector3 Min { get; init; }
    public required Vector3 Max { get; init; }
    /// <summary>Cubic metres.</summary>
    public required float Volume { get; init; }
    public required CutTriangle[] Triangles { get; init; }
    /// <summary>What it is drawn with: a mesh for each skin it shows.</summary>
    public required (int Skin, Mesh Mesh)[] Skins { get; init; }
    /// <summary>All of it, for the shape it collides as.</summary>
    public required Mesh Whole { get; init; }
    /// <summary>The pieces it is stuck to, by their place in the list.</summary>
    public int[] Links { get; set; } = [];

    CollisionGeometry? _hull;
    internal CollisionGeometry Hull => _hull ??= new CollisionGeometry(Whole, HullPoints);
    internal const int HullPoints = 24;

    (Mesh Mesh, CollisionGeometry Hull)? _loose;
    /// <summary>
    /// What it collides as once it is loose: a few millimetres smaller all round. Pieces fit the hole they came from exactly, and would jam in it.
    /// </summary>
    internal (Mesh Mesh, CollisionGeometry Hull) Loose
    {
        get
        {
            if (_loose is { } made) return made;
            var half = Vector3.Max(Vector3.Max(Max - Centre, Centre - Min), new Vector3(1e-4f));
            var less = Vector3.One - new Vector3(MathF.Min(0.008f / half.X, 0.1f), MathF.Min(0.008f / half.Y, 0.1f), MathF.Min(0.008f / half.Z, 0.1f));
            var mesh = new Mesh("Piece", [.. Whole.Positions.Select(p => p * less)], [.. Whole.Normals], [.. Whole.Indices]);
            _loose = made = (mesh, new CollisionGeometry(mesh, HullPoints));
            return made;
        }
    }

    (Vector3 A, Vector3 B)[]? _edges;
    /// <summary>The lines along its sharp edges, around its middle.</summary>
    public (Vector3 A, Vector3 B)[] Edges => _edges ??= Fracture.SharpEdges(Triangles);
}

/// <summary>
/// Cuts closed shapes into closed pieces. Each piece is what is left of the shape inside a cell (the space nearest one of many scattered points, or a brick), so the pieces fill the
/// shape exactly: cut by one flat plane after another, with every cut filled in. Shapes made of several that run into each other (a crate built of planks) are filled as one.
/// </summary>
internal static class Fracture
{
    // (The heavy parts are made fast at once instead of after many uses: a window is cut a few times in a whole game, and each time while somebody watches.)

    /// <summary>Pieces smaller than this share of the whole are left out: nobody would see them, and physics does not like them.</summary>
    const float Smallest = 1e-6f;

    sealed record Cell(Vector3 Seed, Vector3 BoxMin, Vector3 BoxMax);

    public static CutPiece[] Cut(IReadOnlyList<CutTriangle> shape, CutSettings settings, int insideSkin)
    {
        if (shape.Count == 0) return [];
        var (min, max) = Box(shape);
        var size = max - min;
        var random = new RandomStream((ulong)(uint)settings.Seed * 2654435761 + 977);
        var wanted = Math.Clamp(settings.Pieces, 2, 500);
        var weights = Vector3.One;
        List<Cell> cells;
        switch (settings.Pattern)
        {
            case BreakPattern.Bricks:
                cells = Bricks(min, max, settings.BrickSize, wanted);
                break;
            case BreakPattern.Shards:
                cells = Star(min, max, settings.Hit ?? (min + max) / 2, wanted, random);
                break;
            default:
                // Along the grain a piece reaches several times as far as across it.
                if (settings.Pattern == BreakPattern.Splinters) weights = Longest(size) switch { 0 => new(1 / 36f, 1, 1), 1 => new(1, 1 / 36f, 1), _ => new(1, 1, 1 / 36f) };
                cells = Scatter(shape, min, max, wanted, weights, random);
                break;
        }

        var whole = MathF.Max(Math.Abs(Measure(shape).Volume), 1e-9f);
        var found = new List<(List<CutTriangle> Triangles, CutPiece? Piece, int Cell)>[cells.Count];
        Parallel.For(0, cells.Count, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 4) }, i =>
        {
            var cut = settings.Pattern == BreakPattern.Bricks ? InBox(shape, cells[i], min, max, insideSkin) : Nearest(shape, cells, i, weights, insideSkin);
            found[i] = cut.Count == 0 ? [] : [.. Apart(cut, size.Length()).Select(part => (part, Make(part, whole), i)).Where(p => p.Item2 is not null)];
        });

        var pieces = new List<(CutPiece Piece, int Cell, Dictionary<int, float> Faces)>();
        foreach (var (triangles, made, cell) in found.SelectMany(f => f))
            if (made is { } piece)
            {
                var faces = new Dictionary<int, float>();
                foreach (var t in triangles) if (t.Across >= 0) faces[t.Across] = faces.GetValueOrDefault(t.Across) + t.Cross.Length() / 2;
                pieces.Add((piece, cell, faces));
            }
        Link(pieces, settings.Pattern == BreakPattern.Bricks, size.Length());
        return [.. pieces.Select(p => p.Piece)];
    }

    static int Longest(Vector3 size) => size.X >= size.Y && size.X >= size.Z ? 0 : size.Y >= size.Z ? 1 : 2;
    static int Thinnest(Vector3 size) => size.X <= size.Y && size.X <= size.Z ? 0 : size.Z <= size.Y ? 2 : 1;

    // ---------------------------------------------------------------- cells

    static Cell At(Vector3 seed) => new(seed, default, default);

    /// <summary>Points inside the shape, spread evenly: each is the farthest from the others of a few tries.</summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    static List<Cell> Scatter(IReadOnlyList<CutTriangle> shape, Vector3 min, Vector3 max, int count, Vector3 weights, RandomStream random)
    {
        var points = new List<Vector3>(count);
        var tests = 0;
        var most = Math.Clamp(4_000_000 / shape.Count, count, count * 12);     // a detailed model: fewer looks at whether a point is inside
        while (points.Count < count)
        {
            var (best, far) = (Vector3.Zero, -1f);
            for (var attempt = 0; attempt < 3; attempt++)
            {
                Vector3 p;
                do p = min + (max - min) * new Vector3(random.Value(), random.Value(), random.Value());
                while (tests++ < most && !Inside(shape, p));
                var near = points.Count == 0 ? 1 : points.Min(q => Vector3.Dot((p - q) * weights, p - q));
                if (near > far) (best, far) = (p, near);
            }
            points.Add(best);
        }
        return [.. points.Select(At)];
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    static bool Inside(IReadOnlyList<CutTriangle> shape, Vector3 p)
    {
        // Up through the shape, counting ways out less ways in: what several overlapping shells hold is inside too.
        var turns = 0;
        for (var i = 0; i < shape.Count; i++)
        {
            var (a, b, c) = (shape[i].A.Position - p, shape[i].B.Position - p, shape[i].C.Position - p);
            float ab = a.X * b.Z - a.Z * b.X, bc = b.X * c.Z - b.Z * c.X, ca = c.X * a.Z - c.Z * a.X;
            if (!(ab >= 0 && bc >= 0 && ca >= 0 || ab < 0 && bc < 0 && ca < 0)) continue;
            var area = ab + bc + ca;
            if (area == 0 || (a.Y * bc + b.Y * ca + c.Y * ab) / area <= 0) continue;
            turns += area > 0 ? 1 : -1;
        }
        return turns != 0;
    }

    static List<Cell> Bricks(Vector3 min, Vector3 max, Vector3 brick, int most)
    {
        var size = max - min;
        brick = Vector3.Max(brick, new Vector3(0.02f));
        // Lengthwise along the wall, courses going up; the brick's third side goes through the wall.
        var along = size.X >= size.Z;
        var each = along ? brick : new Vector3(brick.Z, brick.Y, brick.X);
        int Count(float room, float one) => Math.Max(1, (int)MathF.Round(room / one));
        (int X, int Y, int Z) n = (Count(size.X, each.X), Count(size.Y, each.Y), Count(size.Z, each.Z));
        // Never more than asked for: bigger bricks instead.
        while (n.X * n.Y * n.Z > most)
        {
            each *= 1.05f;
            n = (Count(size.X, each.X), Count(size.Y, each.Y), Count(size.Z, each.Z));
        }
        each = size / new Vector3(n.X, n.Y, n.Z);
        var cells = new List<Cell>();
        var length = along ? n.X : n.Z;
        for (var y = 0; y < n.Y; y++)
            for (var d = 0; d < (along ? n.Z : n.X); d++)
            {
                var shift = length > 1 && (y + d) % 2 == 1;
                for (var i = shift ? -1 : 0; i < length; i++)
                {
                    float from = Math.Max(i + (shift ? 0.5f : 0), 0), to = Math.Min(i + (shift ? 1.5f : 1), length);
                    var low = along ? new Vector3(from, y, d) : new Vector3(d, y, from);
                    var high = along ? new Vector3(to, y + 1, d + 1) : new Vector3(d + 1, y + 1, to);
                    cells.Add(new Cell(min + (low + high) / 2 * each, min + low * each, min + high * each));
                }
            }
        return cells;
    }

    static List<Cell> Star(Vector3 min, Vector3 max, Vector3 hit, int count, RandomStream random)
    {
        var size = max - min;
        var thin = Thinnest(size);
        var (across, up) = thin switch { 0 => (Vector3.UnitZ, Vector3.UnitY), 1 => (Vector3.UnitX, Vector3.UnitZ), _ => (Vector3.UnitX, Vector3.UnitY) };
        var normal = Vector3.Cross(across, up);
        var middle = Vector3.Clamp(hit, min, max);
        middle += normal * Vector3.Dot((min + max) / 2 - middle, normal);     // in the middle of the thickness, so every crack goes straight through
        // Out as far as the farthest corner.
        var farthest = Vector3.Max(max - middle, middle - min);
        var reach = new Vector2(Vector3.Dot(farthest, across), Vector3.Dot(farthest, up)).Length();
        // Points outside the pane don't count, so rings are added until there are enough inside.
        var cells = new List<Cell>();
        for (var spokes = 5; spokes < 60 && cells.Count < count; spokes++)
        {
            cells.Clear();
            var rings = Math.Max(3, spokes / 2);
            var turn = random.Range(0, MathF.Tau);
            for (var ring = 0; ring < rings; ring++)
            {
                var far = reach * MathF.Pow((ring + 0.6f) / rings, 1.8f);
                turn += MathF.PI / spokes;
                for (var i = 0; i < spokes; i++)
                {
                    var angle = turn + (i + random.Range(-0.3f, 0.3f)) * MathF.Tau / spokes;
                    var r = far * random.Range(0.85f, 1.15f);
                    var p = middle + across * (MathF.Cos(angle) * r) + up * (MathF.Sin(angle) * r);
                    if (Vector3.Clamp(p, min, max) == p || ring == 0) cells.Add(At(p));
                }
            }
        }
        return cells;
    }

    // ---------------------------------------------------------------- cutting

    /// <summary>What of the shape is nearer to one point than to any of the others.</summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    static List<CutTriangle> Nearest(IReadOnlyList<CutTriangle> shape, List<Cell> cells, int which, Vector3 weights, int skin)
    {
        var seed = cells[which].Seed;
        float Far(Vector3 p) => MathF.Sqrt(Vector3.Dot((p - seed) * weights, p - seed));
        var left = new List<CutTriangle>(shape);
        var spare = new List<CutTriangle>();
        var reach = Reach(left);
        foreach (var (other, distance) in cells.Select((c, i) => (i, Far(c.Seed))).Where(c => c.i != which).OrderBy(c => c.Item2))
        {
            if (distance / 2 > reach) break;     // everything left is nearer to this point than half way to that one
            var normal = weights * (cells[other].Seed - seed);
            var length = normal.Length();
            if (length < 1e-9f) continue;
            normal /= length;
            var along = (Vector3.Dot(weights * cells[other].Seed, cells[other].Seed) - Vector3.Dot(weights * seed, seed)) / (2 * length);
            if (!Clip(left, spare, normal, along, skin, other)) continue;
            (left, spare) = (spare, left);
            if (left.Count == 0) break;
            reach = Reach(left);
        }
        return left;

        float Reach(List<CutTriangle> triangles)
        {
            var far = 0f;
            foreach (var t in triangles) far = MathF.Max(far, MathF.Max(Far(t.A.Position), MathF.Max(Far(t.B.Position), Far(t.C.Position))));
            return far;
        }
    }

    /// <summary>What of a shape is behind a plane, with the cut filled.</summary>
    internal static List<CutTriangle> Slice(IReadOnlyList<CutTriangle> shape, Vector3 normal, float along, int skin)
    {
        var (all, kept) = (new List<CutTriangle>(shape), new List<CutTriangle>());
        return Clip(all, kept, normal, along, skin, 0) ? kept : all;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    static List<CutTriangle> InBox(IReadOnlyList<CutTriangle> shape, Cell cell, Vector3 min, Vector3 max, int skin)
    {
        var left = new List<CutTriangle>(shape);
        var spare = new List<CutTriangle>();
        var edge = (max - min).Length() * 1e-5f;
        for (var axis = 0; axis < 3 && left.Count > 0; axis++)
        {
            var way = axis == 0 ? Vector3.UnitX : axis == 1 ? Vector3.UnitY : Vector3.UnitZ;
            // (The sides on the outside need no cut.)
            if (cell.BoxMax[axis] < max[axis] - edge && Clip(left, spare, way, cell.BoxMax[axis], skin, 0)) (left, spare) = (spare, left);
            if (cell.BoxMin[axis] > min[axis] + edge && Clip(left, spare, -way, -cell.BoxMin[axis], skin, 0)) (left, spare) = (spare, left);
        }
        return left;
    }

    /// <summary>
    /// Cuts with a plane, keeping what is behind it (<c>normal · p ≤ along</c>), and fills the cut. False: the plane misses it and all of it is kept (<paramref name="kept"/> is not used).
    /// Which side a corner is on is decided once from its own place, and a new corner is always worked out from the inside to the outside, so triangles that share an edge agree exactly.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    static bool Clip(List<CutTriangle> shape, List<CutTriangle> kept, Vector3 normal, float along, int skin, int across)
    {
        var misses = true;
        foreach (var t in shape)
            if (Vector3.Dot(normal, t.A.Position) > along || Vector3.Dot(normal, t.B.Position) > along || Vector3.Dot(normal, t.C.Position) > along) { misses = false; break; }
        if (misses) return false;

        kept.Clear();
        var rim = new List<(Vector3 From, Vector3 To)>();
        Span<CutVertex> corner = stackalloc CutVertex[3];
        Span<float> side = stackalloc float[3];
        foreach (var t in shape)
        {
            (corner[0], corner[1], corner[2]) = (t.A, t.B, t.C);
            var outside = 0;
            for (var i = 0; i < 3; i++) if ((side[i] = Vector3.Dot(normal, corner[i].Position) - along) > 0) outside++;
            if (outside == 0) { kept.Add(t); continue; }
            if (outside == 3) continue;
            // Turned so that the corner alone on its side comes first.
            var alone = 0;
            for (var i = 0; i < 3; i++) if (side[i] > 0 == (outside == 1)) alone = i;
            int next = (alone + 1) % 3, last = (alone + 2) % 3;
            if (outside == 1)
            {
                CutVertex one = Between(corner[next], side[next], corner[alone], side[alone]), two = Between(corner[last], side[last], corner[alone], side[alone]);
                Keep(t with { A = one, B = corner[next], C = corner[last] });
                Keep(t with { A = one, B = corner[last], C = two });
                rim.Add((one.Position, two.Position));
            }
            else
            {
                CutVertex one = Between(corner[alone], side[alone], corner[next], side[next]), two = Between(corner[alone], side[alone], corner[last], side[last]);
                Keep(t with { A = corner[alone], B = one, C = two });
                rim.Add((two.Position, one.Position));
            }
        }
        if (kept.Count > 0) Fill(rim, normal, kept, skin, across);
        return true;

        void Keep(CutTriangle t) { if (t.Cross.LengthSquared() > 1e-18f) kept.Add(t); }
        static CutVertex Between(in CutVertex inside, float a, in CutVertex outside, float b) => CutVertex.Lerp(inside, outside, a / (a - b));
    }

    // ---------------------------------------------------------------- filling a cut

    static (Vector3 Right, Vector3 Up) Across(Vector3 normal)
    {
        var right = Vector3.Normalize(Vector3.Cross(MathF.Abs(normal.Y) > 0.9f ? Vector3.UnitX : Vector3.UnitY, normal));
        return (right, Vector3.Cross(normal, right));
    }

    /// <summary>Fills the flat outline a cut leaves. <paramref name="rim"/>'s lines go round what is solid anticlockwise, seen from in front of the cut.</summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    static void Fill(List<(Vector3 From, Vector3 To)> rim, Vector3 normal, List<CutTriangle> into, int skin, int across)
    {
        if (rim.Count < 3) return;
        var (right, up) = Across(normal);
        var plane = Vector3.Dot(rim[0].From, normal);
        var raw = new List<(Vector2 From, Vector2 To)>(rim.Count);
        foreach (var (from, to) in rim) raw.Add((new(Vector3.Dot(from, right), Vector3.Dot(from, up)), new(Vector3.Dot(to, right), Vector3.Dot(to, up))));

        // Joined up into outlines without the points along straight stretches: strips and slivers left in one cut would only make more in the next.
        var outlines = Outlines(raw);
        if (outlines is { Count: 1 })
        {
            var loop = outlines[0];
            if (Bulges(loop)) { for (var i = 1; i + 1 < loop.Count; i++) Add(P(loop[0]), P(loop[i]), P(loop[i + 1])); return; }
            if (loop.Count < 200 && Polygon2D.SignedArea(loop) > 0)
            {
                var ears = Triangulation.EarClip(loop);
                if (ears.Length == (loop.Count - 2) * 3)
                {
                    for (var i = 0; i < ears.Length; i += 3) Add(P(loop[ears[i]]), P(loop[ears[i + 1]]), P(loop[ears[i + 2]]));
                    return;
                }
            }
        }

        // Anything else (holes, several outlines, shells that run into each other): strips between the heights of its corners, filled wherever the lines passed so far leave us inside.
        if (outlines is not null)
        {
            raw.Clear();
            foreach (var loop in outlines) for (var i = 0; i < loop.Count; i++) raw.Add((loop[i], loop[(i + 1) % loop.Count]));
        }
        if (raw.Count == 0) return;
        var lines = new List<(Vector2 Low, Vector2 High, int Turn)>(raw.Count);
        var heights = new List<float>(raw.Count * 2);
        foreach (var (from, to) in raw)
        {
            heights.Add(from.Y);
            heights.Add(to.Y);
            if (from.Y != to.Y) lines.Add(from.Y < to.Y ? (from, to, -1) : (to, from, 1));
        }
        heights.Sort();
        var gap = (heights[^1] - heights[0]) * 1e-5f;
        lines.Sort(static (x, y) => x.Low.Y.CompareTo(y.Low.Y));
        var open = new List<(Vector2 Low, Vector2 High, int Turn)>();
        var crossing = new List<(float Bottom, float Top, int Turn)>();
        var next = 0;
        var bottom = heights[0];
        foreach (var top in heights)
        {
            if (top - bottom <= gap) continue;
            var middle = (bottom + top) / 2;
            while (next < lines.Count && lines[next].Low.Y < middle) open.Add(lines[next++]);
            open.RemoveAll(l => l.High.Y <= middle);
            crossing.Clear();
            foreach (var l in open)
            {
                float X(float y) => l.Low.X + (l.High.X - l.Low.X) * Math.Clamp((y - l.Low.Y) / (l.High.Y - l.Low.Y), 0, 1);
                crossing.Add((X(bottom), X(top), l.Turn));
            }
            crossing.Sort(static (x, y) => (x.Bottom + x.Top).CompareTo(y.Bottom + y.Top));
            var turns = 0;
            for (var i = 0; i < crossing.Count; i++)
            {
                var start = crossing[i];
                turns += start.Turn;
                if (turns == 0) continue;
                while (i + 1 < crossing.Count && turns + crossing[i + 1].Turn != 0) turns += crossing[++i].Turn;
                if (i + 1 >= crossing.Count) break;     // an open shape: nothing to close it with
                turns += crossing[++i].Turn;
                var end = crossing[i];
                Vector3 a = P(new(start.Bottom, bottom)), b = P(new(end.Bottom, bottom)), c = P(new(end.Top, top)), d = P(new(start.Top, top));
                Add(a, b, c);
                Add(a, c, d);
            }
            bottom = top;
        }

        Vector3 P(Vector2 p) => right * p.X + up * p.Y + normal * plane;
        void Add(Vector3 a, Vector3 b, Vector3 c)
        {
            CutVertex V(Vector3 p) => new(p, normal, new Vector2(Vector3.Dot(p, right), -Vector3.Dot(p, up)));     // a metre of the inside is once across its picture
            var t = new CutTriangle(V(a), V(b), V(c), skin, across);
            if (Vector3.Dot(t.Cross, normal) > 1e-10f) into.Add(t);
        }
    }

    /// <summary>The closed outlines some lines make, end to end, or null when they don't close. Ends that differ by rounding are the same point, and points on a straight stretch are left out.</summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    static List<List<Vector2>>? Outlines(List<(Vector2 From, Vector2 To)> lines)
    {
        Vector2 min = new(float.MaxValue), max = new(float.MinValue);
        foreach (var (from, to) in lines) (min, max) = (Vector2.Min(min, Vector2.Min(from, to)), Vector2.Max(max, Vector2.Max(from, to)));
        var near = MathF.Max((max - min).Length(), MathF.Max(min.Length(), max.Length()) * 0.05f) * 2e-5f;
        if (near <= 0) return null;
        var points = new List<Vector2>();
        var grid = new Dictionary<(int, int), List<int>>();
        int Id(Vector2 p)
        {
            int x = (int)MathF.Floor((p.X - min.X) / near), y = (int)MathF.Floor((p.Y - min.Y) / near);
            for (var i = -1; i <= 1; i++) for (var j = -1; j <= 1; j++)
                if (grid.TryGetValue((x + i, y + j), out var here)) foreach (var id in here) if (Vector2.DistanceSquared(points[id], p) <= near * near) return id;
            if (!grid.TryGetValue((x, y), out var own)) grid[(x, y)] = own = [];
            own.Add(points.Count);
            points.Add(p);
            return points.Count - 1;
        }
        var after = new Dictionary<int, List<int>>();
        var left = 0;
        foreach (var (from, to) in lines)
        {
            int a = Id(from), b = Id(to);
            if (a == b) continue;
            // There and back again is nothing.
            if (after.TryGetValue(b, out var back) && back.Remove(a)) { left--; continue; }
            if (!after.TryGetValue(a, out var next)) after[a] = next = [];
            next.Add(b);
            left++;
        }
        var loops = new List<List<Vector2>>();
        foreach (var start in after.Keys.ToList())
            while (after[start].Count > 0)
            {
                var loop = new List<Vector2>();
                var at = start;
                do
                {
                    if (!after.TryGetValue(at, out var next) || next.Count == 0) return null;
                    loop.Add(points[at]);
                    at = next[^1];
                    next.RemoveAt(next.Count - 1);
                }
                while (at != start);
                Straighten(loop, near / 2);
                if (loop.Count >= 3) loops.Add(loop);
            }
        return loops;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    static void Straighten(List<Vector2> loop, float near)
    {
        for (var i = 0; i < loop.Count && loop.Count > 2;)
        {
            Vector2 a = loop[(i + loop.Count - 1) % loop.Count], b = loop[i], c = loop[(i + 1) % loop.Count];
            var along = c - a;
            var length = along.Length();
            var off = length > 1e-12f ? MathF.Abs(along.X * (b.Y - a.Y) - along.Y * (b.X - a.X)) / length : 0;
            if (off <= near && Vector2.Dot(b - a, c - b) >= 0) loop.RemoveAt(i); else i++;
        }
    }

    /// <summary>Whether an outline turns left at every corner, once round.</summary>
    static bool Bulges(List<Vector2> loop)
    {
        var total = 0f;
        for (var i = 0; i < loop.Count; i++)
        {
            Vector2 a = loop[(i + 1) % loop.Count] - loop[i], b = loop[(i + 2) % loop.Count] - loop[(i + 1) % loop.Count];
            var turn = a.X * b.Y - a.Y * b.X;
            if (turn < 0) return false;
            total += MathF.Atan2(turn, Vector2.Dot(a, b));
        }
        return total < MathF.Tau * 1.5f;
    }

    // ---------------------------------------------------------------- pieces

    /// <summary>A cell can hold two ends of a bent shape that don't touch: those are pieces of their own.</summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    static List<List<CutTriangle>> Apart(List<CutTriangle> triangles, float size)
    {
        var near = MathF.Max(size * 1e-4f, 1e-6f);
        var ids = new Dictionary<(int, int, int), int>();
        var parents = new List<int>();
        int Root(int i) { while (parents[i] != i) i = parents[i] = parents[parents[i]]; return i; }
        int Id(Vector3 p)
        {
            var at = p / near;
            var key = ((int)MathF.Floor(at.X), (int)MathF.Floor(at.Y), (int)MathF.Floor(at.Z));
            if (ids.TryGetValue(key, out var known)) return known;
            var id = parents.Count;
            parents.Add(id);
            ids[key] = id;
            // Rounding can put the same corner in the box next door.
            for (var x = -1; x <= 1; x++) for (var y = -1; y <= 1; y++) for (var z = -1; z <= 1; z++)
                if (ids.TryGetValue((key.Item1 + x, key.Item2 + y, key.Item3 + z), out var beside)) parents[Root(id)] = Root(beside);
            return id;
        }
        var first = new int[triangles.Count];
        for (var i = 0; i < triangles.Count; i++)
        {
            int a = Id(triangles[i].A.Position), b = Id(triangles[i].B.Position), c = Id(triangles[i].C.Position);
            parents[Root(b)] = Root(a);
            parents[Root(c)] = Root(a);
            first[i] = a;
        }
        var parts = new Dictionary<int, List<CutTriangle>>();
        for (var i = 0; i < triangles.Count; i++)
        {
            var root = Root(first[i]);
            if (!parts.TryGetValue(root, out var part)) parts[root] = part = [];
            part.Add(triangles[i]);
        }
        if (parts.Count == 1) return [triangles];
        // Shells that run into each other (planks and their nails) stay together: only what is clear of the rest comes apart.
        var groups = new List<(List<CutTriangle> Triangles, Vector3 Min, Vector3 Max)>();
        foreach (var part in parts.Values)
        {
            var (min, max) = Box(part);
            var together = part;
            for (var i = groups.Count - 1; i >= 0; i--)
            {
                var g = groups[i];
                if (min.X > g.Max.X + near || g.Min.X > max.X + near || min.Y > g.Max.Y + near || g.Min.Y > max.Y + near || min.Z > g.Max.Z + near || g.Min.Z > max.Z + near) continue;
                together = [.. g.Triangles, .. together];
                (min, max) = (Vector3.Min(min, g.Min), Vector3.Max(max, g.Max));
                groups.RemoveAt(i);
                i = groups.Count;     // the bigger box may reach another
            }
            groups.Add((together, min, max));
        }
        return [.. groups.Select(g => g.Triangles)];
    }

    static CutPiece? Make(List<CutTriangle> triangles, float whole)
    {
        var (min, max) = Box(triangles);
        var (volume, centre) = Measure(triangles);
        var size = max - min;
        var box = size.X * size.Y * size.Z;
        if (box <= whole * Smallest || MathF.Min(size.X, MathF.Min(size.Y, size.Z)) < 1e-4f) return null;
        // An open or turned-out shape has no volume of its own to go by.
        if (volume < box * 0.02f || volume > box * 1.01f || Vector3.Clamp(centre, min, max) != centre) (volume, centre) = (box * 0.4f, (min + max) / 2);
        if (volume <= whole * Smallest) return null;
        CutVertex Move(in CutVertex v) => v with { Position = v.Position - centre };
        var moved = triangles.Select(t => t with { A = Move(t.A), B = Move(t.B), C = Move(t.C) }).ToArray();
        var piece = new CutPiece
        {
            Centre = centre, Min = min, Max = max, Volume = volume, Triangles = moved,
            Skins = [.. moved.GroupBy(t => t.Skin).OrderBy(g => g.Key).Select(g => (g.Key, Build([.. g], "Piece")))],
            Whole = Build(moved, "Piece"),
        };
        _ = (piece.Hull, piece.Loose);     // here, in the background, and not when it breaks
        return piece;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    internal static Mesh Build(IReadOnlyList<CutTriangle> triangles, string name)
    {
        var known = new Dictionary<CutVertex, uint>(triangles.Count * 2);
        var vertices = new List<CutVertex>(triangles.Count * 2);
        var indices = new uint[triangles.Count * 3];
        uint Id(in CutVertex v)
        {
            if (known.TryGetValue(v, out var id)) return id;
            known[v] = id = (uint)vertices.Count;
            vertices.Add(v);
            return id;
        }
        for (var i = 0; i < triangles.Count; i++)
        {
            var t = triangles[i];
            (indices[i * 3], indices[i * 3 + 1], indices[i * 3 + 2]) = (Id(t.A), Id(t.B), Id(t.C));
        }
        return new Mesh(name, [.. vertices.Select(v => v.Position)], [.. vertices.Select(v => v.Normal)], indices, [.. vertices.Select(v => v.UV)]);
    }

    /// <summary>How much space a closed shape takes up, and its middle.</summary>
    internal static (float Volume, Vector3 Centre) Measure(IReadOnlyList<CutTriangle> triangles)
    {
        if (triangles.Count == 0) return default;
        var origin = triangles[0].A.Position;     // near it, so little is lost to rounding
        double volume = 0, x = 0, y = 0, z = 0;
        foreach (var t in triangles)
        {
            Vector3 a = t.A.Position - origin, b = t.B.Position - origin, c = t.C.Position - origin;
            double part = Vector3.Dot(a, Vector3.Cross(b, c)) / 6;
            volume += part;
            var middle = (a + b + c) / 4;
            (x, y, z) = (x + middle.X * part, y + middle.Y * part, z + middle.Z * part);
        }
        return Math.Abs(volume) < 1e-15 ? (0, origin) : ((float)volume, origin + new Vector3((float)(x / volume), (float)(y / volume), (float)(z / volume)));
    }

    internal static (Vector3 Min, Vector3 Max) Box(IReadOnlyList<CutTriangle> triangles)
    {
        Vector3 min = new(float.MaxValue), max = new(float.MinValue);
        foreach (var t in triangles)
        {
            min = Vector3.Min(min, Vector3.Min(t.A.Position, Vector3.Min(t.B.Position, t.C.Position)));
            max = Vector3.Max(max, Vector3.Max(t.A.Position, Vector3.Max(t.B.Position, t.C.Position)));
        }
        return (min, max);
    }

    static void Link(List<(CutPiece Piece, int Cell, Dictionary<int, float> Faces)> pieces, bool boxes, float size)
    {
        var near = size * 1e-4f;
        for (var i = 0; i < pieces.Count; i++)
        {
            var (piece, cell, faces) = pieces[i];
            var links = new List<int>();
            for (var j = 0; j < pieces.Count; j++)
            {
                if (i == j) continue;
                var other = pieces[j];
                var shared = Vector3.Min(piece.Max, other.Piece.Max) - Vector3.Max(piece.Min, other.Piece.Min);
                if (shared.X < -near || shared.Y < -near || shared.Z < -near) continue;
                if (boxes)
                {
                    // Bricks: side to side, not corner to corner.
                    if ((shared.X > near * 10 ? 1 : 0) + (shared.Y > near * 10 ? 1 : 0) + (shared.Z > near * 10 ? 1 : 0) >= 2) links.Add(j);
                }
                else if (faces.GetValueOrDefault(other.Cell) > near * near * 100 && other.Faces.GetValueOrDefault(cell) > near * near * 100) links.Add(j);
            }
            piece.Links = [.. links];
        }
    }

    internal static (Vector3 A, Vector3 B)[] SharpEdges(IReadOnlyList<CutTriangle> triangles)
    {
        static (int, int, int) Key(Vector3 p) => ((int)MathF.Round(p.X * 2000), (int)MathF.Round(p.Y * 2000), (int)MathF.Round(p.Z * 2000));
        var edges = new Dictionary<((int, int, int), (int, int, int)), (Vector3 A, Vector3 B, Vector3 Normal, bool Sharp, int Count)>();
        foreach (var t in triangles)
        {
            var normal = Vector3.Normalize(t.Cross);
            Edge(t.A.Position, t.B.Position, normal);
            Edge(t.B.Position, t.C.Position, normal);
            Edge(t.C.Position, t.A.Position, normal);
        }
        return [.. edges.Values.Where(e => e.Sharp || e.Count == 1).Select(e => (e.A, e.B))];

        void Edge(Vector3 a, Vector3 b, Vector3 normal)
        {
            var (ka, kb) = (Key(a), Key(b));
            if (ka == kb) return;
            var key = ka.CompareTo(kb) < 0 ? (ka, kb) : (kb, ka);
            edges[key] = edges.TryGetValue(key, out var e) ? e with { Sharp = e.Sharp || Vector3.Dot(e.Normal, normal) < 0.94f, Count = e.Count + 1 } : (a, b, normal, false, 1);
        }
    }
}
