using System.Numerics;

namespace Geewiz;

/// <summary>The geometry of inverse kinematics on positions: where the middle joint of a two-bone limb goes, how a longer chain bends towards a target, and the turns that carry one direction to another.</summary>
public static class IkMaths
{
    /// <summary>The turn that carries direction <paramref name="from"/> onto <paramref name="to"/> by the short way (both unit vectors). Opposite directions turn half a circle about any axis across them.</summary>
    public static Quaternion FromTo(Vector3 from, Vector3 to)
    {
        var dot = Math.Clamp(Vector3.Dot(from, to), -1f, 1f);
        if (dot > 0.999999f) return Quaternion.Identity;
        if (dot < -0.999999f)
        {
            var axis = Vector3.Cross(from, MathF.Abs(from.X) < 0.9f ? Vector3.UnitX : Vector3.UnitY);
            return Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), MathF.PI);
        }
        var cross = Vector3.Cross(from, to);
        return Quaternion.Normalize(new Quaternion(cross.X, cross.Y, cross.Z, 1 + dot));
    }

    /// <summary>The same turn, but no further than <paramref name="maxRadians"/>.</summary>
    public static Quaternion Limit(Quaternion turn, float maxRadians)
    {
        turn = Quaternion.Normalize(turn);
        if (turn.W < 0) turn = Quaternion.Negate(turn);
        var angle = 2 * MathF.Acos(Math.Clamp(turn.W, -1f, 1f));
        if (angle <= maxRadians || angle < 1e-6f) return turn;
        return Quaternion.Slerp(Quaternion.Identity, turn, maxRadians / angle);
    }

    /// <summary>How far a turn goes, in radians (0 to pi).</summary>
    public static float AngleOf(Quaternion turn) => 2 * MathF.Acos(Math.Clamp(MathF.Abs(Quaternion.Normalize(turn).W), 0f, 1f));

    /// <summary>
    /// Where the middle joint of a limb goes (an arm's elbow, a leg's knee) when its far end is to reach <paramref name="target"/>: the root and the target and the two lengths make a triangle
    /// (the law of cosines), and the middle joint sits on the side of the line between them that <paramref name="pole"/> points to. A target beyond the limb's reach is brought back to
    /// <paramref name="reach"/>, the nearest the limb can get (straight, or folded all the way if the target is too close).
    /// </summary>
    public static Vector3 TwoBoneMiddle(Vector3 root, Vector3 target, float upper, float lower, Vector3 pole, out Vector3 reach)
    {
        var line = target - root;
        var distance = line.Length();
        var direction = distance > 1e-6f ? line / distance : Vector3.UnitY;
        var clamped = Math.Clamp(distance, MathF.Abs(upper - lower) + 1e-4f, upper + lower - 1e-4f);
        reach = root + direction * clamped;
        var along = (upper * upper + clamped * clamped - lower * lower) / (2 * clamped);          // how far along the line the middle joint's foot is
        var height = MathF.Sqrt(MathF.Max(upper * upper - along * along, 0));                      // and how far it stands off the line
        var sideways = pole - direction * Vector3.Dot(pole, direction);
        if (sideways.LengthSquared() < 1e-8f) sideways = Vector3.Cross(direction, MathF.Abs(direction.X) < 0.9f ? Vector3.UnitX : Vector3.UnitY);
        return root + direction * along + Vector3.Normalize(sideways) * height;
    }

    /// <summary>
    /// Bends a chain of joints (<paramref name="joints"/>, root first, kept the lengths they have) so that its last joint reaches <paramref name="target"/>, with the root where it is (FABRIK: reach
    /// back from the target, then forward from the root, again and again). A target out of reach straightens the chain towards it. Returns how far the end is from the target.
    /// </summary>
    public static float Fabrik(Span<Vector3> joints, ReadOnlySpan<float> lengths, Vector3 target, int iterations = 16, float tolerance = 0.001f)
    {
        var last = joints.Length - 1;
        if (last < 1) return last == 0 ? Vector3.Distance(joints[0], target) : 0;
        var root = joints[0];
        var total = 0f;
        for (var i = 0; i < last; i++) total += lengths[i];
        if (Vector3.Distance(root, target) >= total)
        {
            var direction = Vector3.Normalize(target - root);
            for (var i = 1; i <= last; i++) joints[i] = joints[i - 1] + direction * lengths[i - 1];
            return Vector3.Distance(joints[last], target);
        }
        for (var iteration = 0; iteration < iterations; iteration++)
        {
            if (Vector3.Distance(joints[last], target) <= tolerance) break;
            joints[last] = target;
            for (var i = last - 1; i >= 0; i--) joints[i] = joints[i + 1] + Direction(joints[i], joints[i + 1]) * lengths[i];
            joints[0] = root;
            for (var i = 1; i <= last; i++) joints[i] = joints[i - 1] + Direction(joints[i], joints[i - 1]) * lengths[i - 1];
        }
        return Vector3.Distance(joints[last], target);

        // The way from b to a, a unit vector (any way when they coincide).
        static Vector3 Direction(Vector3 a, Vector3 b)
        {
            var d = a - b;
            var length = d.Length();
            return length > 1e-6f ? d / length : Vector3.UnitY;
        }
    }

    /// <summary>The share of the way to a value that a smoothing rate (per second) covers in <paramref name="seconds"/>: frame-rate independent easing.</summary>
    public static float Ease(float rate, float seconds) => 1 - MathF.Exp(-MathF.Max(rate, 0) * MathF.Max(seconds, 0));
}
