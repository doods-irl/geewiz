using System.Numerics;

namespace Geewiz;

/// <summary>
/// How a lens bends the picture. An ordinary (rectilinear) lens keeps straight lines straight and pays for it at the edges, where a short one stretches everything outwards; a fisheye keeps
/// every degree the same size and lets lines curve, which is how it sees half the world at once. Both are ends of one family: a direction <c>a</c> from the middle lands at
/// <c>tan(k·a)/k</c> (in focal lengths), with <paramref name="Straight"/> = k: 0 a fisheye, ½ in between (faces at the edge keep their shape), 1 straight lines.
/// The scene is drawn as a straight picture wide enough to hold everything the lens sees, and the picture is bent as it is finished.
/// </summary>
/// <param name="HalfHeight">Half the picture's height, in focal lengths (12 mm of a 24 mm sensor over the focal length).</param>
public readonly record struct LensBend(float HalfHeight, float Straight)
{
    /// <summary>The widest angle from the middle that is drawn (80°); past it a lens that short shows its round image, dark outside it.</summary>
    public const float Widest = 1.3962634f;

    /// <summary>The direction (radians from the middle) that lands <paramref name="r"/> focal lengths from the middle of the picture.</summary>
    public float AngleAt(float r) => Straight > 1e-3f ? MathF.Atan(Straight * r) / Straight : r;

    /// <summary>How far from the middle (focal lengths) a direction lands.</summary>
    public float RadiusOf(float angle) => Straight > 1e-3f ? MathF.Tan(MathF.Min(Straight * angle, 1.55f)) / Straight : angle;

    /// <summary>Half the straight picture's width and height (as tangents) that holds all this lens shows.</summary>
    public Vector2 Extents(float aspect)
    {
        var half = new Vector2(HalfHeight * aspect, HalfHeight);
        var corner = half.Length();
        var r = MathF.Min(corner, RadiusOf(Widest));
        return Vector2.Min(half, new Vector2(r)) * (MathF.Tan(MathF.Min(AngleAt(r), Widest)) / MathF.Max(r, 1e-5f));
    }

    /// <summary>How much larger the straight picture has to be for the middle to stay as sharp as without the bend.</summary>
    public float Stretch(float aspect)
    {
        var wide = Extents(aspect);
        return MathF.Max(MathF.Max(wide.X / (HalfHeight * aspect), wide.Y / HalfHeight), 1);
    }

    /// <summary>The point of the straight picture (−1..1) shown at a point of the finished one (−1..1). Points outside the lens's round image give its rim.</summary>
    public Vector2 Source(Vector2 shown, float aspect)
    {
        var p = shown * new Vector2(HalfHeight * aspect, HalfHeight);
        var r = p.Length();
        if (r > 1e-5f) p *= MathF.Tan(MathF.Min(AngleAt(r), Widest)) / r;
        return p / Extents(aspect);
    }

    /// <summary>Where a direction in the camera's own space (−Z ahead) lands on the finished picture (−1..1; beyond that is off it).</summary>
    public Vector2 Shown(Vector3 view, float aspect)
    {
        var side = new Vector2(view.X, view.Y);
        var length = side.Length();
        if (length < 1e-6f) return Vector2.Zero;
        return side / length * RadiusOf(MathF.Atan2(length, -view.Z)) / new Vector2(HalfHeight * aspect, HalfHeight);
    }

    /// <summary>The same sums for a shader: <c>LensSource(uv, inside)</c>, from uniforms <c>uLensBend</c> (half the finished and half the straight picture) and <c>uLensShape</c> (k, the widest angle).</summary>
    public const string Glsl = """
        uniform vec4 uLensBend;
        uniform vec2 uLensShape;
        vec2 LensSource(vec2 uv, out float inside)
        {
            inside = 1.0;
            if (uLensBend.x <= 0.0) return uv;
            vec2 p = (uv * 2.0 - 1.0) * uLensBend.xy;
            float r = length(p);
            float a = uLensShape.x > 0.001 ? atan(uLensShape.x * r) / uLensShape.x : r;
            inside = 1.0 - smoothstep(uLensShape.y - 0.015, uLensShape.y, a);
            if (r > 1e-5) p *= tan(min(a, uLensShape.y)) / r;
            return p / uLensBend.zw * 0.5 + 0.5;
        }
        """;

    public float[] BendUniform(float aspect)
    {
        var wide = Extents(aspect);
        return [HalfHeight * aspect, HalfHeight, wide.X, wide.Y];
    }

    public float[] ShapeUniform => [Straight, Widest];
}
