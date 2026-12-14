using System.Numerics;

namespace Geewiz;

/// <summary>
/// Makes a coarser copy of a mesh for seeing from far away. Edge collapse (<see cref="EdgeCollapse"/>) first: it removes the corners that change the shape least, so flat
/// areas go first and outlines stay. Where that can't get far enough without folding the surface over, <b>vertex clustering</b> instead: the mesh's box is cut into a grid,
/// every vertex in a cell becomes one at their average (crude, but it always gets there). Deterministic. Skinned meshes are returned as they are.
/// </summary>
public static class MeshSimplifier
{
    /// <summary>The fewest triangles worth reducing to; a mesh already this small is returned as it is.</summary>
    public const int MinimumTriangles = 12;

    /// <summary>
    /// A copy of <paramref name="mesh"/> with about <paramref name="detail"/> of its triangles (0.25: a quarter), never fewer than <see cref="MinimumTriangles"/>.
    /// Returns the same mesh when there is nothing to gain (detail 1 or more, a small mesh, a skinned one, or a grid that can't get below the mesh's own count).
    /// </summary>
    public static Mesh Reduce(Mesh mesh, float detail)
    {
        var triangles = mesh.TriangleCount;
        if (detail >= 1 || mesh.Skin is not null || triangles <= MinimumTriangles) return mesh;
        var target = Math.Max(MinimumTriangles, (int)(triangles * Math.Max(detail, 0)));
        if (target >= triangles) return mesh;
        if (EdgeCollapse.Reduce(mesh, target) is { } collapsed && collapsed.TriangleCount >= MinimumTriangles) return collapsed;

        // The finest grid that comes in at or under the target: a coarser grid always has fewer triangles, so search for the largest cells-per-axis that fits.
        var low = 1;
        var high = 128;
        Mesh? best = null;
        while (low <= high)
        {
            var mid = (low + high) / 2;
            var attempt = Cluster(mesh, mid);
            if (attempt is not null && attempt.TriangleCount <= target) { best = attempt; low = mid + 1; }
            else high = mid - 1;
        }
        return best is not null && best.TriangleCount < triangles ? best : mesh;
    }

    /// <summary>The mesh with its vertices merged on a grid of <paramref name="cells"/> cells along its longest side; null when nothing is left.</summary>
    static Mesh? Cluster(Mesh mesh, int cells)
    {
        var bounds = mesh.Bounds;
        var size = bounds.Size;
        var cell = MathF.Max(MathF.Max(size.X, size.Y), MathF.Max(size.Z, 1e-6f)) / cells;
        var ids = new Dictionary<(int, int, int), int>();
        var map = new int[mesh.Positions.Count];
        var sums = new List<(Vector3 Position, Vector3 Normal, int Count, Vector2 UV)>();
        for (var i = 0; i < map.Length; i++)
        {
            var p = mesh.Positions[i];
            var key = ((int)MathF.Floor((p.X - bounds.Min.X) / cell), (int)MathF.Floor((p.Y - bounds.Min.Y) / cell), (int)MathF.Floor((p.Z - bounds.Min.Z) / cell));
            if (!ids.TryGetValue(key, out var id))
            {
                id = sums.Count;
                ids[key] = id;
                sums.Add((Vector3.Zero, Vector3.Zero, 0, mesh.UVs?[i] ?? Vector2.Zero));
            }
            var s = sums[id];
            sums[id] = (s.Position + p, s.Normal + mesh.Normals[i], s.Count + 1, s.UV);
            map[i] = id;
        }

        // Triangles that keep three different corners (and each once), then only the vertices they use.
        var kept = new List<(int A, int B, int C)>();
        var seen = new HashSet<(int, int, int)>();
        for (var t = 0; t < mesh.Indices.Count; t += 3)
        {
            int a = map[mesh.Indices[t]], b = map[mesh.Indices[t + 1]], c = map[mesh.Indices[t + 2]];
            if (a == b || b == c || a == c) continue;
            var sorted = new[] { a, b, c }.Order().ToArray();
            if (!seen.Add((sorted[0], sorted[1], sorted[2]))) continue; // two triangles on the same three corners (a thin sliver folded flat)
            kept.Add((a, b, c));
        }
        if (kept.Count == 0) return null;

        var remap = new Dictionary<int, uint>();
        var positions = new List<Vector3>();
        var normals = new List<Vector3>();
        var uvs = new List<Vector2>();
        var indices = new List<uint>();
        uint Use(int id)
        {
            if (remap.TryGetValue(id, out var existing)) return existing;
            var s = sums[id];
            var normal = s.Normal.LengthSquared() > 1e-12f ? Vector3.Normalize(s.Normal) : Vector3.UnitY;
            remap[id] = (uint)positions.Count;
            positions.Add(s.Position / s.Count);
            normals.Add(normal);
            uvs.Add(s.UV);
            return remap[id];
        }
        foreach (var (a, b, c) in kept) indices.AddRange([Use(a), Use(b), Use(c)]);
        return new Mesh(mesh.Name + " (simplified)", [.. positions], [.. normals], [.. indices], mesh.UVs is null ? null : [.. uvs]);
    }
}
