using System.Numerics;

namespace Geewiz;

public readonly record struct Ray(Vector3 Origin, Vector3 Direction)
{
    public Vector3 At(float distance) => Origin + Direction * distance;

    /// <summary>The ray in another space (e.g. an object's local space via its inverse world matrix). Direction isn't normalized.</summary>
    public Ray Transform(Matrix4x4 matrix) => new(Vector3.Transform(Origin, matrix), Vector3.TransformNormal(Direction, matrix));
}

/// <summary>An axis-aligned box.</summary>
public readonly record struct BoundingBox(Vector3 Min, Vector3 Max)
{
    public Vector3 Center => (Min + Max) * 0.5f;
    public Vector3 Size => Max - Min;

    public static BoundingBox FromPoints(IEnumerable<Vector3> points)
    {
        Vector3 min = new(float.MaxValue), max = new(float.MinValue);
        foreach (var p in points)
        {
            min = Vector3.Min(min, p);
            max = Vector3.Max(max, p);
        }
        return new BoundingBox(min, max);
    }

    public IEnumerable<Vector3> Corners()
    {
        for (var i = 0; i < 8; i++)
            yield return new Vector3((i & 1) == 0 ? Min.X : Max.X, (i & 2) == 0 ? Min.Y : Max.Y, (i & 4) == 0 ? Min.Z : Max.Z);
    }

    /// <summary>Slab test. <paramref name="distance"/> is in units of the ray's direction length.</summary>
    public bool Intersects(Ray ray, out float distance)
    {
        distance = 0;
        float near = float.MinValue, far = float.MaxValue;
        for (var axis = 0; axis < 3; axis++)
        {
            float origin = ray.Origin[axis], direction = ray.Direction[axis], min = Min[axis], max = Max[axis];
            if (MathF.Abs(direction) < 1e-8f)
            {
                if (origin < min || origin > max) return false;
                continue;
            }
            var t1 = (min - origin) / direction;
            var t2 = (max - origin) / direction;
            near = MathF.Max(near, MathF.Min(t1, t2));
            far = MathF.Min(far, MathF.Max(t1, t2));
            if (near > far || far < 0) return false;
        }
        distance = near >= 0 ? near : far;
        return true;
    }
}

/// <summary>
/// Triangle geometry: positions and normals per vertex, three indices per triangle, counter-clockwise
/// when seen from the side the normals point to (the visible side).
/// </summary>
public sealed class Mesh
{
    public Mesh(string name, Vector3[] positions, Vector3[] normals, uint[] indices, Vector2[]? uvs = null, MeshSkin? skin = null)
    {
        if (skin is not null && (skin.Joints.Length != positions.Length * 4 || skin.Weights.Length != positions.Length * 4)) throw new ArgumentException("Skin weights must give four joints to every vertex.");
        Skin = skin;
        if (positions.Length != normals.Length) throw new ArgumentException("Every vertex needs a normal.");
        if (uvs is not null && uvs.Length != positions.Length) throw new ArgumentException("Texture coordinates must match the vertices.");
        UVs = uvs;
        if (indices.Length % 3 != 0) throw new ArgumentException("Indices must come in triangles.");
        if (indices.Any(i => i >= positions.Length)) throw new ArgumentException("An index is out of range.");
        Name = name;
        _positions = positions;
        _normals = normals;
        Indices = indices;
        Bounds = BoundingBox.FromPoints(positions);
    }

    readonly Vector3[] _positions, _normals;

    /// <summary>For skinned meshes: which joints move each vertex, and how much.</summary>
    public MeshSkin? Skin { get; }

    /// <summary>Counts up each time the vertices are rewritten (an animated mesh), so a GPU copy knows to refresh.</summary>
    public int Version { get; private set; }

    /// <summary>The vertex arrays an animator rewrites in place each frame; call <see cref="VerticesChanged"/> after.</summary>
    internal (Vector3[] Positions, Vector3[] Normals) Buffers => (_positions, _normals);

    internal void VerticesChanged()
    {
        Bounds = BoundingBox.FromPoints(_positions);
        Version++;
    }

    public string Name { get; }
    public IReadOnlyList<Vector3> Positions => _positions;
    public IReadOnlyList<Vector3> Normals => _normals;
    public IReadOnlyList<uint> Indices { get; }

    /// <summary>Texture coordinates per vertex, if the mesh has them (imported models do).</summary>
    public IReadOnlyList<Vector2>? UVs { get; }
    public BoundingBox Bounds { get; private set; }
    public int TriangleCount => Indices.Count / 3;

    /// <summary>
    /// The nearest triangle hit by <paramref name="ray"/> (in the mesh's own space), as a distance in units of
    /// the ray's direction length. Back faces count too, so thin shapes are easy to click.
    /// </summary>
    public bool Raycast(Ray ray, out float distance)
    {
        distance = float.MaxValue;
        if (!Bounds.Intersects(ray, out _)) return false;

        var hit = false;
        for (var i = 0; i < Indices.Count; i += 3)
        {
            if (IntersectTriangle(ray, Positions[(int)Indices[i]], Positions[(int)Indices[i + 1]], Positions[(int)Indices[i + 2]], out var t) && t < distance)
            {
                distance = t;
                hit = true;
            }
        }
        return hit;
    }

    // Möller–Trumbore.
    static bool IntersectTriangle(Ray ray, Vector3 a, Vector3 b, Vector3 c, out float t)
    {
        t = 0;
        var ab = b - a;
        var ac = c - a;
        var p = Vector3.Cross(ray.Direction, ac);
        var det = Vector3.Dot(ab, p);
        if (MathF.Abs(det) < 1e-9f) return false;
        var inverse = 1f / det;
        var s = ray.Origin - a;
        var u = Vector3.Dot(s, p) * inverse;
        if (u < 0 || u > 1) return false;
        var q = Vector3.Cross(s, ab);
        var v = Vector3.Dot(ray.Direction, q) * inverse;
        if (v < 0 || u + v > 1) return false;
        t = Vector3.Dot(ac, q) * inverse;
        return t >= 0;
    }
}
