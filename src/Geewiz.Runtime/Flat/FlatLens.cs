using System.Numerics;

namespace Geewiz;

/// <summary>
/// How a camera without perspective is done: as one so far back, through a lens so long, that near and far things are the same size to within a hundredth. Everything that works
/// from an eye and its picture (shadows, culling, reflections, depth) goes on working as it is.
/// </summary>
public static class FlatLens
{
    // Half of half a degree, top to bottom.
    static readonly float Tangent = MathF.Tan(.25f * MathF.PI / 180);

    /// <summary>What is this far in front of the camera has exactly the size asked for.</summary>
    const float ExactAt = 10;

    /// <summary>How far behind the camera's own place the eye is, for a picture that is <paramref name="halfHeight"/> metres from its middle to its top.</summary>
    public static float Behind(float halfHeight) => MathF.Max(Clean(halfHeight) / Tangent - ExactAt, 1);

    static float Clean(float halfHeight) => float.IsFinite(halfHeight) ? Math.Clamp(halfHeight, .05f, 20_000) : 5;

    public static Matrix4x4 Projection(float halfHeight, float aspect, float near, float far)
    {
        var behind = Behind(halfHeight);
        var start = behind + MathF.Max(near, .001f);
        var tall = 2 * Clean(halfHeight) * start / (behind + ExactAt);
        return Matrix4x4.CreatePerspective(tall * MathF.Max(aspect, .01f), tall, start, MathF.Max(behind + far, start + .01f));
    }
}
