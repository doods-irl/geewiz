using System.Numerics;

namespace Geewiz;

/// <summary>
/// The outline, as the light sees it, of the part of the view one shadow cascade is read for. A thing's shadow falls straight along the light, so one that stands outside the outline
/// casts nothing the camera can see, though the cascade's square may well hold it (a wedge of view fills less than half of the square fitted round it).
/// </summary>
public sealed class ShadowSlice
{
    readonly Matrix4x4 _light;
    readonly Vector2[] _outline;       // convex, anticlockwise
    readonly float _scale, _margin;

    /// <param name="margin">How much wider to take it, in the light's clip units (the square is 2 across).</param>
    public ShadowSlice(ReadOnlySpan<Vector3> corners, in Matrix4x4 light, float margin)
    {
        _light = light;
        _margin = margin;
        // The longest a metre can get across the square.
        _scale = MathF.Sqrt(MathF.Max(light.M11 * light.M11 + light.M21 * light.M21 + light.M31 * light.M31, light.M12 * light.M12 + light.M22 * light.M22 + light.M32 * light.M32));
        var points = new Vector2[corners.Length];
        for (var i = 0; i < corners.Length; i++) points[i] = Flat(corners[i]);
        Array.Sort(points, (a, b) => a.X != b.X ? a.X.CompareTo(b.X) : a.Y.CompareTo(b.Y));
        var hull = new List<Vector2>();
        void Half(IEnumerable<Vector2> along)
        {
            var from = hull.Count;
            foreach (var p in along)
            {
                while (hull.Count - from >= 2 && Cross(hull[^1] - hull[^2], p - hull[^2]) <= 0) hull.RemoveAt(hull.Count - 1);
                hull.Add(p);
            }
            hull.RemoveAt(hull.Count - 1);
        }
        Half(points);
        Half(points.Reverse());
        _outline = [.. hull];
    }

    Vector2 Flat(Vector3 p) { var q = Vector4.Transform(p, _light); return new Vector2(q.X, q.Y); }

    static float Cross(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;

    /// <summary>Whether a ball's shadow can fall in it.</summary>
    public bool Reaches(Vector3 centre, float radius)
    {
        if (_outline.Length < 3) return true;
        var p = Flat(centre);
        var reach = radius * _scale + _margin;
        for (var i = 0; i < _outline.Length; i++)
        {
            var a = _outline[i];
            var edge = _outline[(i + 1) % _outline.Length] - a;
            if (Cross(edge, p - a) < -reach * edge.Length()) return false;
        }
        return true;
    }
}

/// <summary>
/// What a sun's cascades can show between them, asked of a whole group of things at once: a wood behind the camera whose shadows all fall behind it need not even be gathered.
/// Everything is relative to the render origin, as the cascades are.
/// </summary>
public sealed class ShadowSight
{
    readonly Frustum[] _faces;
    readonly ShadowSlice?[] _slices;

    /// <param name="cascades">Each cascade's view from the light, and the corners of the part of the camera's view it is read for (none: all of it).</param>
    /// <param name="resolution">How many texels across a cascade is.</param>
    public ShadowSight(IReadOnlyList<(Matrix4x4 Light, Vector3[]? Corners)> cascades, int resolution)
    {
        _faces = [.. cascades.Select(c => new Frustum(c.Light))];
        // (A few pixels wider, for the soft filter and the push along the surface.)
        _slices = [.. cascades.Select(c => c.Corners is { } corners ? new ShadowSlice(corners, c.Light, 32f / Math.Max(1, resolution)) : null)];
    }

    public int Count => _faces.Length;

    /// <summary>Whether a ball's shadow can be seen in one cascade.</summary>
    public bool Reaches(int face, Vector3 centre, float radius) => _faces[face].Intersects(centre, radius) && _slices[face]?.Reaches(centre, radius) != false;

    /// <summary>Whether a ball's shadow can be seen in any of the cascades asked for (one bit each).</summary>
    public bool Reaches(Vector3 centre, float radius, int faces)
    {
        for (var i = 0; i < _faces.Length; i++) if ((faces & (1 << i)) != 0 && Reaches(i, centre, radius)) return true;
        return false;
    }
}
