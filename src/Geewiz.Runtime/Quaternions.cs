using System.Numerics;

namespace Geewiz;

/// <summary>
/// Readable game-facing quaternion helpers. Values are <see cref="Quaternion"/>, so they work directly with
/// physics, animation, transforms and System.Numerics without conversion. Angles passed here are degrees.
/// </summary>
public static class Quaternions
{
    public static Quaternion Identity => Quaternion.Identity;
    public static Quaternion Euler(float x, float y, float z) => Maths.Euler(x, y, z);
    public static Quaternion Euler(Vector3 degrees) => Maths.Euler(degrees);
    public static Vector3 ToEuler(Quaternion rotation) => Maths.ToEuler(rotation);
    public static Quaternion AngleAxis(float degrees, Vector3 axis) => axis.LengthSquared() < 1e-12f ? Identity : Maths.AngleAxis(degrees, axis);
    public static Quaternion Look(Vector3 forward, Vector3? up = null) => Maths.LookRotation(forward, up);
    public static Quaternion FromTo(Vector3 from, Vector3 to) => from.LengthSquared() < 1e-12f || to.LengthSquared() < 1e-12f ? Identity : Maths.FromToRotation(from, to);
    public static Quaternion Inverse(Quaternion rotation) => Quaternion.Inverse(rotation);
    public static Quaternion Normalize(Quaternion rotation) => rotation.LengthSquared() < 1e-12f ? Identity : Quaternion.Normalize(rotation);
    public static Quaternion Slerp(Quaternion from, Quaternion to, float t) => Quaternion.Slerp(from, Shortest(from, to), Maths.Clamp01(t));
    public static Quaternion SlerpUnclamped(Quaternion from, Quaternion to, float t) => Quaternion.Slerp(from, Shortest(from, to), t);
    public static Quaternion Lerp(Quaternion from, Quaternion to, float t) => Normalize(Quaternion.Lerp(from, Shortest(from, to), Maths.Clamp01(t)));
    public static Quaternion RotateTowards(Quaternion from, Quaternion to, float maxDegrees) => Maths.RotateTowards(from, to, MathF.Max(0, maxDegrees));
    public static float Angle(Quaternion from, Quaternion to) => Maths.Angle(from, to);

    /// <summary>Combines rotations in transform order: apply <paramref name="first"/>, then <paramref name="second"/>.</summary>
    public static Quaternion Then(Quaternion first, Quaternion second) => Normalize(second * first);

    public static Vector3 Rotate(Quaternion rotation, Vector3 vector) => Vector3.Transform(vector, rotation);
    public static Vector3 Right(Quaternion rotation) => Rotate(rotation, Vector3.UnitX);
    public static Vector3 Up(Quaternion rotation) => Rotate(rotation, Vector3.UnitY);
    public static Vector3 Forward(Quaternion rotation) => Rotate(rotation, -Vector3.UnitZ);

    static Quaternion Shortest(Quaternion from, Quaternion to) => Quaternion.Dot(from, to) < 0 ? Quaternion.Negate(to) : to;
}
