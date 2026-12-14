using System.Numerics;

namespace Geewiz;

/// <summary>Inverse kinematics: given where the end of a chain of bones should be, find where the joints go. For arms and legs, tails, tentacles, cranes and hands that reach.</summary>
public static class Ik
{
    /// <summary>
    /// Two bones (an arm, a leg): the elbow or knee for an end that should reach <paramref name="target"/>. <paramref name="pole"/> is a point the bend points towards (the
    /// knee goes towards where the toes are). If the target is too far the limb straightens towards it; too close, it folds as far as it can.
    /// </summary>
    public static (Vector3 Mid, Vector3 End) TwoBone(Vector3 root, Vector3 target, float upperLength, float lowerLength, Vector3 pole)
    {
        var toTarget = target - root;
        var distance = Math.Clamp(toTarget.Length(), MathF.Abs(upperLength - lowerLength) + 1e-4f, upperLength + lowerLength - 1e-4f);
        var direction = Maths.Normalize(toTarget);
        if (direction == Vector3.Zero) direction = -Vector3.UnitZ;
        // Law of cosines: how far along the line to the target the elbow's foot falls, and how far out the elbow sticks.
        var along = (upperLength * upperLength - lowerLength * lowerLength + distance * distance) / (2 * distance);
        var out_ = MathF.Sqrt(MathF.Max(0, upperLength * upperLength - along * along));
        var towardsPole = pole - root;
        var sideways = towardsPole - direction * Vector3.Dot(towardsPole, direction);
        sideways = sideways.LengthSquared() > 1e-8f ? Vector3.Normalize(sideways) : Maths.Normalize(Vector3.Cross(direction, Vector3.UnitY));
        var mid = root + direction * along + sideways * out_;
        return (mid, root + direction * distance);
    }

    /// <summary>
    /// FABRIK: moves a chain of joints (any length) so its last joint reaches <paramref name="target"/> while every bone keeps its length. The joints are changed in place.
    /// With <paramref name="fixedRoot"/> the first joint stays put. Returns whether the end got within <paramref name="tolerance"/> of the target.
    /// </summary>
    public static bool Fabrik(Vector3[] joints, Vector3 target, float tolerance = .001f, int iterations = 16, bool fixedRoot = true)
    {
        var n = joints.Length;
        if (n < 2) return n == 1 && Vector3.Distance(joints[0], target) <= tolerance;
        var lengths = new float[n - 1];
        var total = 0f;
        for (var i = 0; i < n - 1; i++) total += lengths[i] = Vector3.Distance(joints[i], joints[i + 1]);
        var root = joints[0];

        if (fixedRoot && Vector3.Distance(root, target) >= total) // out of reach: lay the chain straight towards it
        {
            var direction = Maths.Normalize(target - root);
            for (var i = 1; i < n; i++) joints[i] = joints[i - 1] + direction * lengths[i - 1];
            return false;
        }
        for (var iteration = 0; iteration < iterations; iteration++)
        {
            if (Vector3.Distance(joints[^1], target) <= tolerance) return true;
            joints[^1] = target;
            for (var i = n - 2; i >= 0; i--) joints[i] = joints[i + 1] + Maths.Normalize(joints[i] - joints[i + 1]) * lengths[i];
            if (fixedRoot) joints[0] = root;
            for (var i = 1; i < n; i++) joints[i] = joints[i - 1] + Maths.Normalize(joints[i] - joints[i - 1]) * lengths[i - 1];
        }
        return Vector3.Distance(joints[^1], target) <= tolerance;
    }
}
