using System.Numerics;

namespace Geewiz;

/// <summary>
/// Builds a <see cref="Mesh"/> piece by piece: triangles, quads, boxes, cylinders, flat polygons, whole meshes copied in, and shapes swept along a path
/// (roads, rails, pipes, rivers, trails). The building blocks of every procedural mesh.
/// </summary>
public sealed class MeshBuilder
{
    readonly List<Vector3> _positions = [];
    readonly List<Vector3> _normals = [];
    readonly List<Vector2> _uvs = [];
    readonly List<uint> _indices = [];
    readonly List<Vector4> _dynamics = [];
    bool _hasDynamics;
    readonly List<Vector4> _anchors = [];
    bool _hasAnchors;

    /// <summary>The two anchors given to every vertex added from now on (see <see cref="Mesh.Anchors"/>). Zero by default; a mesh only carries them if they were ever set.</summary>
    public (Vector4 First, Vector4 Second) VertexAnchors { get; set; }

    /// <summary>The per-vertex data given to every vertex added from now on (see <see cref="Mesh.Dynamics"/>). Zero by default; a mesh only carries it if this was ever set.</summary>
    public Vector4 VertexData { get; set; }

    public int VertexCount => _positions.Count;
    public int TriangleCount => _indices.Count / 3;

    /// <summary>Adds one vertex and returns its index.</summary>
    public int AddVertex(Vector3 position, Vector3 normal = default, Vector2 uv = default)
    {
        _positions.Add(position);
        _normals.Add(normal);
        _uvs.Add(uv);
        _dynamics.Add(VertexData);
        if (VertexData != default) _hasDynamics = true;
        _anchors.Add(VertexAnchors.First);
        _anchors.Add(VertexAnchors.Second);
        if (VertexAnchors != default) _hasAnchors = true;
        return _positions.Count - 1;
    }

    public void AddTriangle(int a, int b, int c) => _indices.AddRange([(uint)a, (uint)b, (uint)c]);

    /// <summary>A quad from four vertices in order (counter-clockwise seen from the front): two triangles.</summary>
    public void AddQuad(int a, int b, int c, int d)
    {
        AddTriangle(a, b, c);
        AddTriangle(a, c, d);
    }

    /// <summary>A flat triangle with its own vertices, so its edges are sharp.</summary>
    public void AddFlatTriangle(Vector3 a, Vector3 b, Vector3 c, Vector2 uvA = default, Vector2 uvB = default, Vector2 uvC = default)
    {
        var normal = Maths.Normalize(Vector3.Cross(b - a, c - a));
        AddTriangle(AddVertex(a, normal, uvA), AddVertex(b, normal, uvB), AddVertex(c, normal, uvC));
    }

    /// <summary>A flat quad (corners counter-clockwise from the front) with its UVs covering 0..1.</summary>
    public void AddFlatQuad(Vector3 a, Vector3 b, Vector3 c, Vector3 d)
    {
        var normal = Maths.Normalize(Vector3.Cross(b - a, d - a));
        AddQuad(AddVertex(a, normal, new Vector2(0, 0)), AddVertex(b, normal, new Vector2(1, 0)), AddVertex(c, normal, new Vector2(1, 1)), AddVertex(d, normal, new Vector2(0, 1)));
    }

    /// <summary>An axis-aligned box with sharp edges.</summary>
    public void AddBox(Vector3 center, Vector3 size)
    {
        var h = size * .5f;
        Vector3 P(float x, float y, float z) => center + new Vector3(x * h.X, y * h.Y, z * h.Z);
        AddFlatQuad(P(-1, -1, 1), P(1, -1, 1), P(1, 1, 1), P(-1, 1, 1));       // +Z
        AddFlatQuad(P(1, -1, -1), P(-1, -1, -1), P(-1, 1, -1), P(1, 1, -1));   // -Z
        AddFlatQuad(P(1, -1, 1), P(1, -1, -1), P(1, 1, -1), P(1, 1, 1));       // +X
        AddFlatQuad(P(-1, -1, -1), P(-1, -1, 1), P(-1, 1, 1), P(-1, 1, -1));   // -X
        AddFlatQuad(P(-1, 1, 1), P(1, 1, 1), P(1, 1, -1), P(-1, 1, -1));       // +Y
        AddFlatQuad(P(-1, -1, -1), P(1, -1, -1), P(1, -1, 1), P(-1, -1, 1));   // -Y
    }

    /// <summary>An upright cylinder with smooth sides, standing on y = 0 (capped when asked).</summary>
    public void AddCylinder(float radius, float height, int segments = 24, bool caps = true, Vector3 offset = default)
    {
        segments = Math.Max(3, segments);
        var bottom = new int[segments + 1];
        var top = new int[segments + 1];
        for (var i = 0; i <= segments; i++)
        {
            var angle = MathF.Tau * i / segments;
            var direction = new Vector3(MathF.Cos(angle), 0, MathF.Sin(angle));
            bottom[i] = AddVertex(offset + direction * radius, direction, new Vector2((float)i / segments, 0));
            top[i] = AddVertex(offset + direction * radius + Vector3.UnitY * height, direction, new Vector2((float)i / segments, 1));
        }
        for (var i = 0; i < segments; i++) AddQuad(bottom[i + 1], bottom[i], top[i], top[i + 1]);
        if (!caps) return;
        for (var cap = 0; cap < 2; cap++)
        {
            var y = cap == 0 ? 0 : height;
            var normal = cap == 0 ? -Vector3.UnitY : Vector3.UnitY;
            var centre = AddVertex(offset + Vector3.UnitY * y, normal, new Vector2(.5f));
            var ring = new int[segments + 1];
            for (var i = 0; i <= segments; i++)
            {
                var angle = MathF.Tau * i / segments;
                ring[i] = AddVertex(offset + new Vector3(MathF.Cos(angle) * radius, y, MathF.Sin(angle) * radius), normal, new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * .5f + new Vector2(.5f));
            }
            for (var i = 0; i < segments; i++) { if (cap == 0) AddTriangle(centre, ring[i], ring[i + 1]); else AddTriangle(centre, ring[i + 1], ring[i]); }
        }
    }

    /// <summary>
    /// A flat polygon (in the plane y = <paramref name="height"/>, corners given as x and z) filled with triangles, facing up (see <see cref="Triangulation.EarClip"/>).
    /// UVs are the corners' own coordinates divided by <paramref name="uvScale"/>.
    /// </summary>
    public void AddPolygonXZ(IReadOnlyList<Vector2> corners, float height = 0, float uvScale = 1)
    {
        var first = _positions.Count;
        foreach (var c in corners) AddVertex(new Vector3(c.X, height, c.Y), Vector3.UnitY, c / uvScale);
        // Ear clipping works with y up; here the plane's second axis is z, which flips the winding, so reverse the triangles to face up.
        var triangles = Triangulation.EarClip(corners);
        for (var i = 0; i < triangles.Length; i += 3) AddTriangle(first + triangles[i], first + triangles[i + 2], first + triangles[i + 1]);
    }

    /// <summary>Copies another mesh in, moved by <paramref name="transform"/>.</summary>
    public void Append(Mesh mesh, Matrix4x4 transform)
    {
        var first = _positions.Count;
        var normalMatrix = Matrix4x4.Invert(transform, out var inverse) ? Matrix4x4.Transpose(inverse) : Matrix4x4.Identity;
        for (var i = 0; i < mesh.Positions.Count; i++)
            {
            if (mesh.Dynamics is { } data) VertexData = data[i];
            if (mesh.Anchors is { } anchors) VertexAnchors = (anchors[2 * i], anchors[2 * i + 1]);
            AddVertex(Vector3.Transform(mesh.Positions[i], transform), Maths.Normalize(Vector3.TransformNormal(mesh.Normals[i], normalMatrix)), mesh.UVs is { } uvs ? uvs[i] : default);
        }
        foreach (var index in mesh.Indices) _indices.Add((uint)(first + index));
    }

    /// <summary>
    /// Sweeps a 2D <paramref name="profile"/> along <paramref name="frames"/> (see <see cref="PathFrames"/>): a road's cross-section becomes a road, a circle becomes a pipe.
    /// U runs round the profile, V along the path in <paramref name="metresPerV"/> metre steps. <paramref name="scale"/> can thin or widen the profile along the path.
    /// </summary>
    /// <param name="closedProfile">The profile is a loop (a pipe) rather than an open strip (a road).</param>
    public void Sweep(IReadOnlyList<Vector2> profile, IReadOnlyList<PathFrame> frames, bool closedProfile = false, float metresPerV = 1, Func<float, float>? scale = null, bool caps = false, Func<float, Vector4>? data = null, Func<float, (Vector4, Vector4)>? anchors = null)
    {
        if (profile.Count < 2 || frames.Count < 2) return;
        var ring = profile.Count + (closedProfile ? 1 : 0);
        var rows = new int[frames.Count][];
        var total = frames[^1].Distance;
        // Profile normals: the outward perpendicular of each edge, averaged at corners (smooth) so a circle stays round.
        var normals = new Vector2[profile.Count];
        for (var i = 0; i < profile.Count; i++)
        {
            Vector2 prev = profile[closedProfile ? (i + profile.Count - 1) % profile.Count : Math.Max(i - 1, 0)], next = profile[closedProfile ? (i + 1) % profile.Count : Math.Min(i + 1, profile.Count - 1)];
            var edge = next - prev;
            normals[i] = edge.LengthSquared() > 1e-12f ? Vector2.Normalize(new Vector2(edge.Y, -edge.X)) : Vector2.UnitX;
        }
        var profileLength = 0f;
        var uAt = new float[ring];
        for (var i = 1; i < ring; i++) { profileLength += Vector2.Distance(profile[i % profile.Count], profile[i - 1]); uAt[i] = profileLength; }

        for (var f = 0; f < frames.Count; f++)
        {
            var frame = frames[f];
            var s = scale?.Invoke(total > 0 ? frame.Distance / total : 0) ?? 1;
            if (data is not null) VertexData = data(total > 0 ? frame.Distance / total : 0);
            if (anchors is not null) VertexAnchors = anchors(total > 0 ? frame.Distance / total : 0);
            rows[f] = new int[ring];
            for (var i = 0; i < ring; i++)
            {
                var index = i % profile.Count;
                var normal = Maths.Normalize(frame.Normal * normals[index].X + frame.Binormal * normals[index].Y);
                rows[f][i] = AddVertex(frame.Place(profile[index] * s), normal, new Vector2(profileLength > 0 ? uAt[i] / profileLength : 0, frame.Distance / MathF.Max(metresPerV, 1e-4f)));
            }
        }
        for (var f = 0; f < frames.Count - 1; f++)
            for (var i = 0; i < ring - 1; i++) AddQuad(rows[f][i], rows[f + 1][i], rows[f + 1][i + 1], rows[f][i + 1]);

        if (!caps || !closedProfile) return;
        for (var end = 0; end < 2; end++)
        {
            var frame = frames[end == 0 ? 0 : ^1];
            var s = scale?.Invoke(end == 0 ? 0 : 1) ?? 1;
            var normal = end == 0 ? -frame.Tangent : frame.Tangent;
            var centre = AddVertex(frame.Position, normal, new Vector2(.5f));
            var ringIndices = profile.Select(p => AddVertex(frame.Place(p * s), normal, p * .5f + new Vector2(.5f))).ToArray();
            for (var i = 0; i < ringIndices.Length; i++)
            {
                var (a, b) = (ringIndices[i], ringIndices[(i + 1) % ringIndices.Length]);
                if (end == 0) AddTriangle(centre, b, a); else AddTriangle(centre, a, b);
            }
        }
    }

    /// <summary>Recomputes smooth normals from the triangles (area-weighted average at each vertex). Vertices shared between sharp faces will round off: add sharp faces with their own vertices and call this only on smooth shapes.</summary>
    public void RecalculateNormals()
    {
        var sums = new Vector3[_positions.Count];
        for (var i = 0; i + 2 < _indices.Count; i += 3)
        {
            int a = (int)_indices[i], b = (int)_indices[i + 1], c = (int)_indices[i + 2];
            var faceNormal = Vector3.Cross(_positions[b] - _positions[a], _positions[c] - _positions[a]); // length is twice the area
            sums[a] += faceNormal;
            sums[b] += faceNormal;
            sums[c] += faceNormal;
        }
        for (var i = 0; i < sums.Length; i++) _normals[i] = Maths.Normalize(sums[i]);
    }

    /// <summary>Puts the triangles in order from the top down: for things drawn from above (a crown's shadow from the sun), whose lower parts are then hidden before they are drawn.</summary>
    public void SortDownwards()
    {
        var count = _indices.Count / 3;
        var keys = new float[count];
        var triangles = new (uint A, uint B, uint C)[count];
        for (var i = 0; i < count; i++)
        {
            var t = triangles[i] = (_indices[3 * i], _indices[3 * i + 1], _indices[3 * i + 2]);
            keys[i] = -(_positions[(int)t.A].Y + _positions[(int)t.B].Y + _positions[(int)t.C].Y);
        }
        Array.Sort(keys, triangles);
        for (var i = 0; i < count; i++) (_indices[3 * i], _indices[3 * i + 1], _indices[3 * i + 2]) = triangles[i];
    }

    public Mesh ToMesh(string name = "Mesh") => new(name, [.. _positions], [.. _normals], [.. _indices], [.. _uvs], dynamics: _hasDynamics ? [.. _dynamics] : null, anchors: _hasAnchors ? [.. _anchors] : null);
}
