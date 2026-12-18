using System.Numerics;

namespace Geewiz;

/// <summary>
/// Simplifies a mesh by <b>edge collapse</b> guided by quadric error (after Garland and Heckbert, 1997): each corner remembers the planes of the triangles round it, and the corner
/// whose removal moves the surface least is folded into a neighbour, again and again. Flat areas lose triangles first; ridges, silhouettes and open edges are kept until last.
/// Corners that share a place but not a texture coordinate or normal (a seam) are moved together, each half joining the neighbour's corner that matches it best, so seams
/// stay closed. Each surviving corner keeps its own normal and texture coordinate.
/// </summary>
static class EdgeCollapse
{
    /// <summary>A plane's squared distance as a symmetric 4 × 4 matrix (ten numbers).</summary>
    struct Quadric
    {
        public double A, B, C, D, E, F, G, H, I, J; // aa ab ac ad bb bc bd cc cd dd

        public static Quadric Plane(double a, double b, double c, double d, double w) =>
            new() { A = a * a * w, B = a * b * w, C = a * c * w, D = a * d * w, E = b * b * w, F = b * c * w, G = b * d * w, H = c * c * w, I = c * d * w, J = d * d * w };

        public void Add(in Quadric q) { A += q.A; B += q.B; C += q.C; D += q.D; E += q.E; F += q.F; G += q.G; H += q.H; I += q.I; J += q.J; }

        public readonly double At(Vector3 p)
        {
            double x = p.X, y = p.Y, z = p.Z;
            return A * x * x + 2 * B * x * y + 2 * C * x * z + 2 * D * x + E * y * y + 2 * F * y * z + 2 * G * y + H * z * z + 2 * I * z + J;
        }
    }

    /// <summary>The mesh reduced to at most <paramref name="target"/> triangles, or null when it can't get there without folding the surface over.</summary>
    public static Mesh? Reduce(Mesh mesh, int target, Action<int[]>? retained=null)
    {
        var vertexCount = mesh.Positions.Count;
        var positions = mesh.Positions;
        var normals = mesh.Normals;
        var uvs = mesh.UVs;

        // Corners that share a place are one group: the simplifier works on groups, so seams move as one.
        var groupOf = new int[vertexCount];
        var byPlace = new Dictionary<Vector3, int>();
        var members = new List<List<int>>();
        var place = new List<Vector3>();
        for (var v = 0; v < vertexCount; v++)
        {
            if (!byPlace.TryGetValue(positions[v], out var g))
            {
                g = members.Count;
                byPlace[positions[v]] = g;
                members.Add([]);
                place.Add(positions[v]);
            }
            groupOf[v] = g;
            members[g].Add(v);
        }
        var groups = members.Count;

        var corners = mesh.Indices.Select(i => (int)i).ToArray();
        var triangles = corners.Length / 3;
        var alive = new bool[triangles];
        var groupTris = new List<int>[groups];
        for (var g = 0; g < groups; g++) groupTris[g] = [];
        var live = 0;
        for (var t = 0; t < triangles; t++)
        {
            int a = groupOf[corners[t * 3]], b = groupOf[corners[t * 3 + 1]], c = groupOf[corners[t * 3 + 2]];
            if (a == b || b == c || a == c) continue;
            alive[t] = true;
            live++;
            groupTris[a].Add(t); groupTris[b].Add(t); groupTris[c].Add(t);
        }

        // Each group's quadric: the planes of its triangles (weighted by area), and for an open edge a plane standing along it, so holes and borders keep their outline.
        var quadric = new Quadric[groups];
        var edgeUse = new Dictionary<(int, int), int>();
        static (int, int) Key(int a, int b) => a < b ? (a, b) : (b, a);
        for (var t = 0; t < triangles; t++)
        {
            if (!alive[t]) continue;
            int a = groupOf[corners[t * 3]], b = groupOf[corners[t * 3 + 1]], c = groupOf[corners[t * 3 + 2]];
            var n = Vector3.Cross(place[b] - place[a], place[c] - place[a]);
            var area = n.Length();
            if (area < 1e-12f) continue;
            n /= area;
            var q = Quadric.Plane(n.X, n.Y, n.Z, -Vector3.Dot(n, place[a]), area);
            quadric[a].Add(q); quadric[b].Add(q); quadric[c].Add(q);
            foreach (var e in new[] { Key(a, b), Key(b, c), Key(c, a) }) edgeUse[e] = edgeUse.GetValueOrDefault(e) + 1;
        }
        var size = mesh.Bounds.Size.Length();
        var borderWeight = size * size * 10;
        for (var t = 0; t < triangles; t++)
        {
            if (!alive[t]) continue;
            int a = groupOf[corners[t * 3]], b = groupOf[corners[t * 3 + 1]], c = groupOf[corners[t * 3 + 2]];
            var face = Vector3.Cross(place[b] - place[a], place[c] - place[a]);
            foreach (var (p, r) in new[] { (a, b), (b, c), (c, a) })
            {
                if (edgeUse.GetValueOrDefault(Key(p, r)) != 1) continue;
                var along = place[r] - place[p];
                var n = Vector3.Cross(along, face);
                if (n.LengthSquared() < 1e-20f) continue;
                n = Vector3.Normalize(n);
                var q = Quadric.Plane(n.X, n.Y, n.Z, -Vector3.Dot(n, place[p]), borderWeight);
                quadric[p].Add(q); quadric[r].Add(q);
            }
        }

        // The corner of group v that best matches corner x (same texture coordinate and normal as near as possible).
        int Match(int x, int v)
        {
            var best = members[v][0];
            var bestScore = float.MaxValue;
            foreach (var y in members[v])
            {
                var score = 1 - Vector3.Dot(normals[x], normals[y]);
                if (uvs is not null) score += Vector2.DistanceSquared(uvs[x], uvs[y]) * 8;
                if (score < bestScore) (best, bestScore) = (y, score);
            }
            return best;
        }

        // How much a seam corner loses by joining v: the worst mismatch among its corners, as an extra cost.
        double SeamCost(int u, int v)
        {
            if (members[u].Count == 1 && members[v].Count == 1) return 0;
            var worst = 0f;
            foreach (var x in members[u])
            {
                var y = Match(x, v);
                var score = 1 - Vector3.Dot(normals[x], normals[y]);
                if (uvs is not null) score += Vector2.DistanceSquared(uvs[x], uvs[y]) * 8;
                worst = MathF.Max(worst, score);
            }
            return worst * size * size * 0.05;
        }

        var dead = new bool[groups];
        var version = new int[groups];

        // Folding u onto v: refused when it would turn a triangle round u over or squash it flat.
        double Cost(int u, int v)
        {
            var to = place[v];
            foreach (var t in groupTris[u])
            {
                if (!alive[t]) continue;
                int a = groupOf[corners[t * 3]], b = groupOf[corners[t * 3 + 1]], c = groupOf[corners[t * 3 + 2]];
                if (a == v || b == v || c == v) continue; // goes away
                var before = Vector3.Cross(place[b] - place[a], place[c] - place[a]);
                Vector3 pa = a == u ? to : place[a], pb = b == u ? to : place[b], pc = c == u ? to : place[c];
                var after = Vector3.Cross(pb - pa, pc - pa);
                if (Vector3.Dot(before, after) <= 0.2f * before.Length() * after.Length() || after.LengthSquared() < 1e-14f * size * size * size * size) return double.PositiveInfinity;
            }
            var q = quadric[u];
            q.Add(quadric[v]);
            // Thin limbs can be almost planar in bind pose. Penalise a collapse
            // across a joint even if the static surface error is tiny.
            double bend=0;
            if (mesh.Skin is { } skin)
            {
                int a=4*members[u][0], b=4*members[v][0];
                float overlap=0;
                for (int i=a;i<a+4;i++)
                    for (int j=b;j<b+4;j++)
                        if (skin.Joints[i]==skin.Joints[j])
                            overlap+=Math.Min(skin.Weights[i],skin.Weights[j]);
                bend=Vector3.DistanceSquared(place[u],to)*size*size*.001*Math.Max(0,1-overlap);
            }
            return q.At(to) + SeamCost(u, v) + bend;
        }

        var neighbours = new HashSet<int>();
        void Neighbours(int g)
        {
            neighbours.Clear();
            foreach (var t in groupTris[g])
            {
                if (!alive[t]) continue;
                for (var k = 0; k < 3; k++) { var h = groupOf[corners[t * 3 + k]]; if (h != g) neighbours.Add(h); }
            }
        }

        var queue = new PriorityQueue<(int U, int V, int Version), double>();
        void Consider(int u)
        {
            version[u]++;
            Neighbours(u);
            var (best, cost) = (-1, double.PositiveInfinity);
            foreach (var v in neighbours)
            {
                var c = Cost(u, v);
                if (c < cost) (best, cost) = (v, c);
            }
            if (best >= 0) queue.Enqueue((u, best, version[u]), cost);
        }
        for (var g = 0; g < groups; g++) if (groupTris[g].Count > 0) Consider(g);

        var touched = new List<int>();
        while (live > target && queue.TryDequeue(out var entry, out _))
        {
            var (u, v, seen) = entry;
            if (dead[u] || dead[v] || seen != version[u]) continue;
            if (double.IsPositiveInfinity(Cost(u, v))) { Consider(u); continue; } // the neighbourhood changed: think again
            // Fold u onto v: triangles with both go, the rest take v's matching corners.
            foreach (var t in groupTris[u])
            {
                if (!alive[t]) continue;
                int a = groupOf[corners[t * 3]], b = groupOf[corners[t * 3 + 1]], c = groupOf[corners[t * 3 + 2]];
                if (a == v || b == v || c == v) { alive[t] = false; live--; continue; }
                for (var k = 0; k < 3; k++)
                    if (groupOf[corners[t * 3 + k]] == u) corners[t * 3 + k] = Match(corners[t * 3 + k], v);
                groupTris[v].Add(t);
            }
            groupTris[u].Clear();
            quadric[v].Add(quadric[u]);
            dead[u] = true;
            groupTris[v].RemoveAll(t => !alive[t]);
            Neighbours(v);
            touched.Clear();
            touched.AddRange(neighbours);
            Consider(v);
            foreach (var h in touched) Consider(h);
        }
        if (live > target) return null;

        // Only the corners still used, in their first-use order.
        var remap = new Dictionary<int, uint>();
        var outPositions = new List<Vector3>();
        var outNormals = new List<Vector3>();
        var outUVs = new List<Vector2>();
        var indices = new List<uint>(live * 3);
        uint Use(int x)
        {
            if (remap.TryGetValue(x, out var id)) return id;
            id = (uint)outPositions.Count;
            remap[x] = id;
            outPositions.Add(positions[x]);
            outNormals.Add(normals[x]);
            if (uvs is not null) outUVs.Add(uvs[x]);
            return id;
        }
        for (var t = 0; t < triangles; t++)
            if (alive[t]) indices.AddRange([Use(corners[t * 3]), Use(corners[t * 3 + 1]), Use(corners[t * 3 + 2])]);
        if (indices.Count == 0) return null;
        // Collapses always retain an original corner. Carry that exact corner's joint
        // influences, seam data and blend shapes through the same first-use remap.
        var source = new int[remap.Count];
        foreach (var (original, compact) in remap) source[compact] = original;
        retained?.Invoke(source);
        MeshSkin? skin = null;
        if (mesh.Skin is { } binding)
        {
            int[] joints = new int[source.Length*4];
            float[] weights = new float[joints.Length];
            for (int i=0;i<source.Length;i++)
            {
                Array.Copy(binding.Joints,4*source[i],joints,4*i,4);
                Array.Copy(binding.Weights,4*source[i],weights,4*i,4);
            }
            skin = new(joints,weights);
        }
        Vector3[] Remap(Vector3[] input) => Array.ConvertAll(source,i=>input[i]);
        return new Mesh(mesh.Name + " (simplified)", [.. outPositions], [.. outNormals], [.. indices], uvs is null ? null : [.. outUVs],skin)
        {
            Morphs = [.. mesh.Morphs.Select(m=>m with {
                Positions=Remap(m.Positions), Normals=m.Normals is null ? null : Remap(m.Normals) })]
        };
    }
}
