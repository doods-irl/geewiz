using System.Numerics;

namespace Geewiz;

/// <summary>
/// The six planes of what a camera sees, for skipping what is certainly off screen. Built from a view-projection matrix (System.Numerics conventions: the one
/// the renderer is given). Tests are conservative: they may say "maybe visible" for something just outside, never "hidden" for something inside.
/// </summary>
public readonly record struct Frustum
{
    // Each plane: a unit normal pointing into the view and the offset, so a point is inside when dot(normal, point) + offset >= 0.
    readonly Vector4 _left, _right, _bottom, _top, _near, _far;

    public Frustum(Matrix4x4 m)
    {
        // A point p (as a row, w = 1) is inside when each clip coordinate is within ±w: w + x >= 0 (left), w - x >= 0 (right), and so on.
        // The near plane is the loose one (w + z >= 0) so both depth conventions are covered.
        _left = Plane(m.M14 + m.M11, m.M24 + m.M21, m.M34 + m.M31, m.M44 + m.M41);
        _right = Plane(m.M14 - m.M11, m.M24 - m.M21, m.M34 - m.M31, m.M44 - m.M41);
        _bottom = Plane(m.M14 + m.M12, m.M24 + m.M22, m.M34 + m.M32, m.M44 + m.M42);
        _top = Plane(m.M14 - m.M12, m.M24 - m.M22, m.M34 - m.M32, m.M44 - m.M42);
        _near = Plane(m.M14 + m.M13, m.M24 + m.M23, m.M34 + m.M33, m.M44 + m.M43);
        _far = Plane(m.M14 - m.M13, m.M24 - m.M23, m.M34 - m.M33, m.M44 - m.M43);
    }

    static Vector4 Plane(float a, float b, float c, float d)
    {
        var length = MathF.Sqrt(a * a + b * b + c * c);
        return length > 1e-12f ? new Vector4(a, b, c, d) / length : new Vector4(0, 0, 0, 1); // a degenerate plane contains everything
    }

    static float Distance(Vector4 plane, Vector3 point) => plane.X * point.X + plane.Y * point.Y + plane.Z * point.Z + plane.W;

    /// <summary>Whether a sphere is at least partly inside (or too close to tell).</summary>
    public bool Intersects(Vector3 centre, float radius) =>
        Distance(_left, centre) >= -radius && Distance(_right, centre) >= -radius && Distance(_bottom, centre) >= -radius
        && Distance(_top, centre) >= -radius && Distance(_near, centre) >= -radius && Distance(_far, centre) >= -radius;

    /// <summary>Whether a box is at least partly inside (or too close to tell).</summary>
    public bool Intersects(Vector3 min, Vector3 max) =>
        Outside(_left, min, max) is false && Outside(_right, min, max) is false && Outside(_bottom, min, max) is false
        && Outside(_top, min, max) is false && Outside(_near, min, max) is false && Outside(_far, min, max) is false;

    /// <summary>Whether a box is wholly inside: nothing in it needs looking at one by one.</summary>
    public bool Holds(Vector3 min, Vector3 max) =>
        Inside(_left, min, max) && Inside(_right, min, max) && Inside(_bottom, min, max) && Inside(_top, min, max) && Inside(_near, min, max) && Inside(_far, min, max);

    static bool Inside(Vector4 plane, Vector3 min, Vector3 max) =>
        Distance(plane, new Vector3(plane.X >= 0 ? min.X : max.X, plane.Y >= 0 ? min.Y : max.Y, plane.Z >= 0 ? min.Z : max.Z)) >= 0;

    /// <summary>Whether the whole box is behind a plane: tested at the box corner furthest along the plane's normal.</summary>
    static bool Outside(Vector4 plane, Vector3 min, Vector3 max)
    {
        var corner = new Vector3(plane.X >= 0 ? max.X : min.X, plane.Y >= 0 ? max.Y : min.Y, plane.Z >= 0 ? max.Z : min.Z);
        return Distance(plane, corner) < 0;
    }

    /// <summary>Whether a mesh's bounding box, placed in the world by <paramref name="world"/>, is at least partly inside.</summary>
    public bool Intersects(BoundingBox bounds, Matrix4x4 world)
    {
        var centre = Vector3.Transform(bounds.Center, world);
        var scale = MathF.Sqrt(MathF.Max(new Vector3(world.M11, world.M12, world.M13).LengthSquared(),
            MathF.Max(new Vector3(world.M21, world.M22, world.M23).LengthSquared(), new Vector3(world.M31, world.M32, world.M33).LengthSquared())));
        return Intersects(centre, (bounds.Size * 0.5f).Length() * scale);
    }
}
