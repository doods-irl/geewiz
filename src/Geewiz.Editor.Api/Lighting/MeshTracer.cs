using System.Numerics;
using System.Runtime.CompilerServices;

namespace Geewiz.Editor;

/// <summary>
/// Rays against the scene's meshes as they are (their triangles, not boxes round them), for the light probe bake. Two levels: each mesh's triangles are sorted once into a tree of boxes in
/// the mesh's own space (shared by every copy of it, so a thousand painted rocks cost one rock's tree), and the copies placed in the world are sorted into a tree of their own. A ray is taken
/// into each copy's space by its inverse matrix (lengths along it stay the same, so a distance found there is the distance in the world). Triangles are hit from either side; which side was
/// hit is told, so a place inside a closed mesh can be told from one outside it.
/// </summary>
internal sealed class MeshTracer
{
    const int LeafSize = 4;

    // A box of the tree: its children (or, at a leaf, its run of triangles or copies) are Count items from First; an inner box's two children are First and First + 1.
    struct Node
    {
        public Vector3 Min, Max;
        public int First, Count;          // Count 0: an inner box
    }

    /// <summary>One mesh's triangles in its own space, in tree order, each with the way its front faces (the side its vertex normals lean to).</summary>
    sealed class Shape
    {
        public Vector3[] A = [], B = [], C = [], Normal = [];
        public Node[] Nodes = [];
        public int Version;
    }

    readonly record struct Copy(Shape Shape, Matrix4x4 World, Matrix4x4 Inverse, Matrix4x4 NormalToWorld, Vector3 Albedo, Vector3 Min, Vector3 Max);

    static readonly ConditionalWeakTable<Mesh, Shape> Shapes = [];

    readonly List<Copy> _copies = [];
    Copy[] _sorted = [];
    Node[] _top = [];

    public int CopyCount => _copies.Count;

    /// <summary>Adds a copy of a mesh placed by <paramref name="world"/>, of colour <paramref name="albedo"/> (linear). Call <see cref="Build"/> once all are added.</summary>
    public void Add(Mesh mesh, Matrix4x4 world, Vector3 albedo)
    {
        if (mesh.TriangleCount == 0 || !Matrix4x4.Invert(world, out var inverse)) return;
        var shape = ShapeOf(mesh);
        if (shape.A.Length == 0) return;
        var root = shape.Nodes[0];
        var (min, max) = (new Vector3(float.MaxValue), new Vector3(float.MinValue));
        for (var c = 0; c < 8; c++)
        {
            var corner = Vector3.Transform(new Vector3((c & 1) == 0 ? root.Min.X : root.Max.X, (c & 2) == 0 ? root.Min.Y : root.Max.Y, (c & 4) == 0 ? root.Min.Z : root.Max.Z), world);
            (min, max) = (Vector3.Min(min, corner), Vector3.Max(max, corner));
        }
        _copies.Add(new Copy(shape, world, inverse, Matrix4x4.Transpose(inverse), albedo, min, max));
    }

    /// <summary>Sorts the copies into their tree. Rays may be cast from any number of threads after this.</summary>
    public void Build()
    {
        _sorted = [.. _copies];
        if (_sorted.Length == 0) { _top = []; return; }        // nothing to meet
        var centres = _sorted.Select(c => (c.Min + c.Max) * 0.5f).ToArray();
        var nodes = new List<Node>();
        BuildTree(nodes, _sorted.Length, i => (_sorted[i].Min, _sorted[i].Max), i => centres[i], (i, j) => { (_sorted[i], _sorted[j]) = (_sorted[j], _sorted[i]); (centres[i], centres[j]) = (centres[j], centres[i]); });
        _top = [.. nodes];
    }

    // ---------------------------------------------------------------- queries

    /// <summary>The nearest triangle a ray meets within <paramref name="reach"/>: how far, the way it faces (turned towards the ray: the side that was hit), its colour, and whether the ray met its back.</summary>
    public bool Raycast(Vector3 origin, Vector3 direction, float reach, out float distance, out Vector3 normal, out Vector3 albedo, out bool back)
    {
        (distance, normal, albedo, back) = (reach, Vector3.UnitY, Vector3.Zero, false);
        if (_top.Length == 0) return false;
        var found = -1;
        var foundNormal = Vector3.Zero;
        Span<int> stack = stackalloc int[64];
        var inv = Inverse(direction);
        var top = 0;
        stack[top++] = 0;
        while (top > 0)
        {
            var node = _top[stack[--top]];
            if (!Slab(origin, inv, node.Min, node.Max, distance)) continue;
            if (node.Count == 0) { Push(stack, ref top, node.First, origin, inv, _top); continue; }
            for (var i = node.First; i < node.First + node.Count; i++)
            {
                var copy = _sorted[i];
                if (!Slab(origin, inv, copy.Min, copy.Max, distance)) continue;
                var o = Vector3.Transform(origin, copy.Inverse);
                var d = Vector3.TransformNormal(direction, copy.Inverse);
                if (Nearest(copy.Shape, o, d, ref distance, out var n)) { found = i; foundNormal = n; }
            }
        }
        if (found < 0) return false;
        var c = _sorted[found];
        var world = Vector3.Normalize(Vector3.TransformNormal(foundNormal, c.NormalToWorld));
        back = Vector3.Dot(world, direction) > 0;
        normal = back ? -world : world;
        albedo = c.Albedo;
        return true;
    }

    /// <summary>Whether anything at all is in the way within <paramref name="reach"/> (for shadows: it stops at the first triangle).</summary>
    public bool Blocked(Vector3 origin, Vector3 direction, float reach)
    {
        if (_top.Length == 0) return false;
        Span<int> stack = stackalloc int[64];
        var inv = Inverse(direction);
        var top = 0;
        stack[top++] = 0;
        while (top > 0)
        {
            var node = _top[stack[--top]];
            if (!Slab(origin, inv, node.Min, node.Max, reach)) continue;
            if (node.Count == 0) { Push(stack, ref top, node.First, origin, inv, _top); continue; }
            for (var i = node.First; i < node.First + node.Count; i++)
            {
                var copy = _sorted[i];
                if (!Slab(origin, inv, copy.Min, copy.Max, reach)) continue;
                var t = reach;
                if (Nearest(copy.Shape, Vector3.Transform(origin, copy.Inverse), Vector3.TransformNormal(direction, copy.Inverse), ref t, out _, any: true)) return true;
            }
        }
        return false;
    }

    static readonly Vector3[] InsideDirections = SkyIrradiance.EvenDirections(16);

    /// <summary>
    /// Whether a point is inside a mesh, or within <paramref name="margin"/> of one's surface: most of the rays from it meet the back of a triangle first (they are leaving a closed mesh), or
    /// a triangle is that near.
    /// </summary>
    public bool IsInside(Vector3 point, float margin)
    {
        if (_top.Length == 0) return false;
        if (margin > 0 && NearSurface(point, margin)) return true;
        var backs = 0;
        foreach (var d in InsideDirections)
            if (Raycast(point, d, 1e4f, out _, out _, out _, out var back) && back) backs++;
        return backs * 2 > InsideDirections.Length;
    }

    /// <summary>Whether any triangle is within <paramref name="margin"/> of a point.</summary>
    public bool NearSurface(Vector3 point, float margin)
    {
        if (_top.Length == 0) return false;
        Span<int> stack = stackalloc int[64];
        var top = 0;
        stack[top++] = 0;
        var reach = new Vector3(margin);
        while (top > 0)
        {
            var node = _top[stack[--top]];
            if (!Overlaps(point - reach, point + reach, node.Min, node.Max)) continue;
            if (node.Count == 0) { stack[top++] = node.First; stack[top++] = node.First + 1; continue; }
            for (var i = node.First; i < node.First + node.Count; i++)
            {
                var copy = _sorted[i];
                if (!Overlaps(point - reach, point + reach, copy.Min, copy.Max)) continue;
                if (WithinOf(copy, point, margin)) return true;
            }
        }
        return false;
    }

    // ---------------------------------------------------------------- one copy

    // The nearest triangle of a shape along a ray in its space, nearer than t (which it shortens). The triangle's front, in the shape's space.
    static bool Nearest(Shape shape, Vector3 origin, Vector3 direction, ref float t, out Vector3 normal, bool any = false)
    {
        normal = Vector3.Zero;
        var hit = false;
        Span<int> stack = stackalloc int[64];
        var inv = Inverse(direction);
        var top = 0;
        stack[top++] = 0;
        var nodes = shape.Nodes;
        while (top > 0)
        {
            var node = nodes[stack[--top]];
            if (!Slab(origin, inv, node.Min, node.Max, t)) continue;
            if (node.Count == 0) { Push(stack, ref top, node.First, origin, inv, nodes); continue; }
            for (var i = node.First; i < node.First + node.Count; i++)
                if (Triangle(origin, direction, shape.A[i], shape.B[i], shape.C[i], t, out var at))
                {
                    (t, normal, hit) = (at, shape.Normal[i], true);
                    if (any) return true;
                }
        }
        return hit;
    }

    // Whether a point is within a distance of any of a copy's triangles (measured in the world: the point's distance to each triangle placed by the copy's matrix).
    static bool WithinOf(in Copy copy, Vector3 point, float margin)
    {
        var shape = copy.Shape;
        var local = Vector3.Transform(point, copy.Inverse);
        // How far a world margin can reach in the shape's space at most (the inverse matrix's largest stretch).
        var stretch = MathF.Max(new Vector3(copy.Inverse.M11, copy.Inverse.M12, copy.Inverse.M13).Length(),
            MathF.Max(new Vector3(copy.Inverse.M21, copy.Inverse.M22, copy.Inverse.M23).Length(), new Vector3(copy.Inverse.M31, copy.Inverse.M32, copy.Inverse.M33).Length()));
        var reach = new Vector3(margin * stretch);
        Span<int> stack = stackalloc int[64];
        var top = 0;
        stack[top++] = 0;
        while (top > 0)
        {
            var node = shape.Nodes[stack[--top]];
            if (!Overlaps(local - reach, local + reach, node.Min, node.Max)) continue;
            if (node.Count == 0) { stack[top++] = node.First; stack[top++] = node.First + 1; continue; }
            for (var i = node.First; i < node.First + node.Count; i++)
            {
                var a = Vector3.Transform(shape.A[i], copy.World);
                var b = Vector3.Transform(shape.B[i], copy.World);
                var c = Vector3.Transform(shape.C[i], copy.World);
                if (Vector3.DistanceSquared(ClosestOnTriangle(point, a, b, c), point) <= margin * margin) return true;
            }
        }
        return false;
    }

    static Shape ShapeOf(Mesh mesh)
    {
        lock (Shapes)
        {
            if (Shapes.TryGetValue(mesh, out var cached) && cached.Version == mesh.Version) return cached;
            var shape = Build(mesh);
            Shapes.AddOrUpdate(mesh, shape);
            return shape;
        }
    }

    static Shape Build(Mesh mesh)
    {
        var positions = mesh.Positions;
        var normals = mesh.Normals;
        var indices = mesh.Indices;
        var count = indices.Count / 3;
        var a = new Vector3[count];
        var b = new Vector3[count];
        var c = new Vector3[count];
        var front = new Vector3[count];
        var centres = new Vector3[count];
        var kept = 0;
        for (var t = 0; t < count; t++)
        {
            int i0 = (int)indices[t * 3], i1 = (int)indices[t * 3 + 1], i2 = (int)indices[t * 3 + 2];
            if (i0 >= positions.Count || i1 >= positions.Count || i2 >= positions.Count) continue;
            var (p0, p1, p2) = (positions[i0], positions[i1], positions[i2]);
            var n = Vector3.Cross(p1 - p0, p2 - p0);
            if (n.LengthSquared() < 1e-14f) continue;                         // no area: never hit
            n = Vector3.Normalize(n);
            // The front is the side the vertex normals lean to (whichever way round the mesh's triangles are wound).
            if (normals.Count == positions.Count && Vector3.Dot(n, normals[i0] + normals[i1] + normals[i2]) < 0) n = -n;
            (a[kept], b[kept], c[kept], front[kept], centres[kept]) = (p0, p1, p2, n, (p0 + p1 + p2) / 3);
            kept++;
        }
        Array.Resize(ref a, kept); Array.Resize(ref b, kept); Array.Resize(ref c, kept); Array.Resize(ref front, kept); Array.Resize(ref centres, kept);
        var nodes = new List<Node>();
        if (kept > 0)
            BuildTree(nodes, kept,
                i => (Vector3.Min(a[i], Vector3.Min(b[i], c[i])), Vector3.Max(a[i], Vector3.Max(b[i], c[i]))),
                i => centres[i],
                (i, j) => { (a[i], a[j]) = (a[j], a[i]); (b[i], b[j]) = (b[j], b[i]); (c[i], c[j]) = (c[j], c[i]); (front[i], front[j]) = (front[j], front[i]); (centres[i], centres[j]) = (centres[j], centres[i]); });
        return new Shape { A = a, B = b, C = c, Normal = front, Nodes = [.. nodes], Version = mesh.Version };
    }

    // ---------------------------------------------------------------- the trees

    // Sorts items into a tree of boxes: each box split in two at the middle of its items' centres along its longest side (the halves made even when that leaves one empty). The two
    // children of a box are kept side by side.
    static void BuildTree(List<Node> nodes, int count, Func<int, (Vector3 Min, Vector3 Max)> bounds, Func<int, Vector3> centre, Action<int, int> swap)
    {
        nodes.Add(default);
        var work = new Stack<(int Node, int First, int Count)>();
        work.Push((0, 0, count));
        while (work.Count > 0)
        {
            var (index, first, n) = work.Pop();
            Vector3 min = new(float.MaxValue), max = new(float.MinValue), cmin = new(float.MaxValue), cmax = new(float.MinValue);
            for (var i = first; i < first + n; i++)
            {
                var (lo, hi) = bounds(i);
                (min, max) = (Vector3.Min(min, lo), Vector3.Max(max, hi));
                var c = centre(i);
                (cmin, cmax) = (Vector3.Min(cmin, c), Vector3.Max(cmax, c));
            }
            if (n <= LeafSize) { nodes[index] = new Node { Min = min, Max = max, First = first, Count = n }; continue; }
            var extent = cmax - cmin;
            var axis = extent.X >= extent.Y && extent.X >= extent.Z ? 0 : extent.Y >= extent.Z ? 1 : 2;
            var split = axis == 0 ? (cmin.X + cmax.X) / 2 : axis == 1 ? (cmin.Y + cmax.Y) / 2 : (cmin.Z + cmax.Z) / 2;
            var mid = first;
            for (var i = first; i < first + n; i++)
            {
                var c = centre(i);
                if ((axis == 0 ? c.X : axis == 1 ? c.Y : c.Z) < split) swap(i, mid++);
            }
            if (mid == first || mid == first + n) mid = first + n / 2;      // all on one side (equal centres): halve them as they are
            var left = nodes.Count;
            nodes.Add(default);
            nodes.Add(default);
            nodes[index] = new Node { Min = min, Max = max, First = left, Count = 0 };
            work.Push((left, first, mid - first));
            work.Push((left + 1, mid, first + n - mid));
        }
    }

    // Pushes an inner box's two children, the nearer one last (so it is looked in first).
    static void Push(Span<int> stack, ref int top, int first, Vector3 origin, Vector3 inv, Node[] nodes)
    {
        if (top + 2 > stack.Length) return;
        var near = Entry(origin, inv, nodes[first].Min, nodes[first].Max) <= Entry(origin, inv, nodes[first + 1].Min, nodes[first + 1].Max) ? first : first + 1;
        stack[top++] = near == first ? first + 1 : first;
        stack[top++] = near;
    }

    static Vector3 Inverse(Vector3 d) => new(1 / (MathF.Abs(d.X) < 1e-12f ? 1e-12f : d.X), 1 / (MathF.Abs(d.Y) < 1e-12f ? 1e-12f : d.Y), 1 / (MathF.Abs(d.Z) < 1e-12f ? 1e-12f : d.Z));

    static bool Slab(Vector3 origin, Vector3 inv, Vector3 min, Vector3 max, float reach)
    {
        var t0 = (min - origin) * inv;
        var t1 = (max - origin) * inv;
        var near = Vector3.Min(t0, t1);
        var far = Vector3.Max(t0, t1);
        var enter = MathF.Max(MathF.Max(near.X, near.Y), MathF.Max(near.Z, 0));
        var leave = MathF.Min(MathF.Min(far.X, far.Y), MathF.Min(far.Z, reach));
        return enter <= leave;
    }

    static float Entry(Vector3 origin, Vector3 inv, Vector3 min, Vector3 max)
    {
        var t0 = (min - origin) * inv;
        var t1 = (max - origin) * inv;
        var near = Vector3.Min(t0, t1);
        return MathF.Max(MathF.Max(near.X, near.Y), near.Z);
    }

    static bool Overlaps(Vector3 aMin, Vector3 aMax, Vector3 bMin, Vector3 bMax) =>
        aMin.X <= bMax.X && aMax.X >= bMin.X && aMin.Y <= bMax.Y && aMax.Y >= bMin.Y && aMin.Z <= bMax.Z && aMax.Z >= bMin.Z;

    // A ray and a triangle, from either side (Möller and Trumbore): the distance along the ray, when it is between 0 and reach.
    static bool Triangle(Vector3 origin, Vector3 direction, Vector3 a, Vector3 b, Vector3 c, float reach, out float t)
    {
        t = 0;
        var e1 = b - a;
        var e2 = c - a;
        var p = Vector3.Cross(direction, e2);
        var det = Vector3.Dot(e1, p);
        if (MathF.Abs(det) < 1e-12f) return false;
        var inv = 1 / det;
        var s = origin - a;
        var u = Vector3.Dot(s, p) * inv;
        if (u < 0 || u > 1) return false;
        var q = Vector3.Cross(s, e1);
        var v = Vector3.Dot(direction, q) * inv;
        if (v < 0 || u + v > 1) return false;
        t = Vector3.Dot(e2, q) * inv;
        return t > 1e-5f && t < reach;
    }

    // The point of a triangle nearest a point (by the regions round the triangle).
    static Vector3 ClosestOnTriangle(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
    {
        var ab = b - a; var ac = c - a; var ap = p - a;
        float d1 = Vector3.Dot(ab, ap), d2 = Vector3.Dot(ac, ap);
        if (d1 <= 0 && d2 <= 0) return a;
        var bp = p - b;
        float d3 = Vector3.Dot(ab, bp), d4 = Vector3.Dot(ac, bp);
        if (d3 >= 0 && d4 <= d3) return b;
        var vc = d1 * d4 - d3 * d2;
        if (vc <= 0 && d1 >= 0 && d3 <= 0) return a + ab * (d1 / (d1 - d3));
        var cp = p - c;
        float d5 = Vector3.Dot(ab, cp), d6 = Vector3.Dot(ac, cp);
        if (d6 >= 0 && d5 <= d6) return c;
        var vb = d5 * d2 - d1 * d6;
        if (vb <= 0 && d2 >= 0 && d6 <= 0) return a + ac * (d2 / (d2 - d6));
        var va = d3 * d6 - d5 * d4;
        if (va <= 0 && d4 - d3 >= 0 && d5 - d6 >= 0) return b + (c - b) * ((d4 - d3) / (d4 - d3 + (d5 - d6)));
        var denom = 1 / (va + vb + vc);
        return a + ab * (vb * denom) + ac * (vc * denom);
    }
}
