using System.Numerics;

namespace Geewiz.Vulkan;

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
