using System.Numerics;

namespace Geewiz;

/// <summary>Inverse kinematics on a <see cref="ModelPose"/>: bones are turned (never stretched) so that limbs reach points, chains aim, and feet stand on what is under them. All positions and directions are in the model's space.</summary>
public static class PoseIk
{
    /// <summary>The turn of a bone in the model's space (its scale left out).</summary>
    public static Quaternion WorldRotationOf(this ModelPose pose, int bone)
    {
        var world = pose.World()[bone];
        return Matrix4x4.Decompose(world, out _, out var rotation, out _) ? Quaternion.Normalize(rotation) : Quaternion.CreateFromRotationMatrix(world);
    }

    /// <summary>Turns a bone about its own position by <paramref name="turn"/>, a turn in the model's space (what hangs from it goes with it).</summary>
    public static void RotateWorld(this ModelPose pose, int bone, Quaternion turn)
    {
        var parent = pose.Rig.Parent[bone];
        var parentTurn = parent >= 0 ? pose.WorldRotationOf(parent) : Quaternion.Identity;
        var world = turn * pose.WorldRotationOf(bone);
        pose.Rotation[bone] = Quaternion.Normalize(Quaternion.Inverse(parentTurn) * world);
    }

    /// <summary>Moves a bone by <paramref name="delta"/> in the model's space (what hangs from it goes with it).</summary>
    public static void TranslateWorld(this ModelPose pose, int bone, Vector3 delta)
    {
        var parent = pose.Rig.Parent[bone];
        if (parent < 0) { pose.Position[bone] += delta; return; }
        if (!Matrix4x4.Invert(pose.World()[parent], out var inverse)) return;
        pose.Position[bone] += Vector3.TransformNormal(delta, inverse);
    }

    /// <summary>
    /// Bends the limb <paramref name="root"/> (a shoulder or hip), <paramref name="mid"/> (elbow or knee), <paramref name="tip"/> (wrist or ankle) so that the tip reaches <paramref name="target"/>,
    /// the middle joint bending towards <paramref name="pole"/>. <paramref name="weight"/> blends from the pose as it was (0) to the solution (1). Returns the tip's place afterwards.
    /// </summary>
    public static Vector3 SolveTwoBone(this ModelPose pose, int root, int mid, int tip, Vector3 target, Vector3 pole, float weight = 1)
    {
        var world = pose.World();
        Vector3 p0 = world[root].Translation, p1 = world[mid].Translation, p2 = world[tip].Translation;
        if (weight <= 1e-4f) return p2;
        float upper = Vector3.Distance(p0, p1), lower = Vector3.Distance(p1, p2);
        if (upper < 1e-5f || lower < 1e-5f) return p2;
        var (originalRoot, originalMid) = (pose.Rotation[root], pose.Rotation[mid]);
        var bent = IkMaths.TwoBoneMiddle(p0, target, upper, lower, pole, out var reach);

        pose.RotateWorld(root, IkMaths.FromTo(Normal(p1 - p0), Normal(bent - p0)));
        world = pose.World();
        p1 = world[mid].Translation;
        p2 = world[tip].Translation;
        pose.RotateWorld(mid, IkMaths.FromTo(Normal(p2 - p1), Normal(reach - p1)));

        if (weight < 1)
        {
            pose.Rotation[root] = Quaternion.Slerp(originalRoot, pose.Rotation[root], weight);
            pose.Rotation[mid] = Quaternion.Slerp(originalMid, pose.Rotation[mid], weight);
        }
        return pose.World()[tip].Translation;
    }

    /// <summary>Bends a chain of bones (root first) so that its last reaches <paramref name="target"/> (FABRIK), blended by <paramref name="weight"/>. For tails, tentacles, spines and anything longer than a limb.</summary>
    public static void SolveChain(this ModelPose pose, int[] bones, Vector3 target, float weight = 1, int iterations = 16)
    {
        if (bones.Length < 2 || weight <= 1e-4f) return;
        var world = pose.World();
        var joints = bones.Select(b => world[b].Translation).ToArray();
        var lengths = new float[bones.Length - 1];
        for (var i = 0; i < lengths.Length; i++) lengths[i] = Vector3.Distance(joints[i], joints[i + 1]);
        var originals = bones.Select(b => pose.Rotation[b]).ToArray();
        var wanted = (Vector3[])joints.Clone();
        IkMaths.Fabrik(wanted, lengths, target, iterations);
        for (var i = 0; i < bones.Length - 1; i++)
        {
            var now = pose.World()[bones[i + 1]].Translation - pose.World()[bones[i]].Translation;
            pose.RotateWorld(bones[i], IkMaths.FromTo(Normal(now), Normal(wanted[i + 1] - wanted[i])));
        }
        if (weight < 1) for (var i = 0; i < bones.Length - 1; i++) pose.Rotation[bones[i]] = Quaternion.Slerp(originals[i], pose.Rotation[bones[i]], weight);
    }

    /// <summary>
    /// Turns a chain of bones so that the way the last of them faces (<paramref name="facing"/>, a direction in that bone's own space, such as the way a head looks) points at
    /// <paramref name="target"/>: the whole turn is shared out over the chain by <paramref name="shares"/> (the head turns most, the spine least), and is limited to <paramref name="maxRadians"/>.
    /// Returns the turn applied.
    /// </summary>
    public static Quaternion AimChain(this ModelPose pose, int[] bones, float[] shares, Vector3 facing, Vector3 target, float maxRadians, float weight = 1)
    {
        var last = bones[^1];
        var total = shares.Sum();
        if (bones.Length == 0 || total <= 1e-5f || weight <= 1e-4f) return Quaternion.Identity;
        var world = pose.World();
        var from = Normal(Vector3.Transform(facing, pose.WorldRotationOf(last)));
        var to = Normal(target - world[last].Translation);
        var turn = IkMaths.Limit(IkMaths.FromTo(from, to), maxRadians);
        turn = Quaternion.Slerp(Quaternion.Identity, turn, weight);
        for (var i = 0; i < bones.Length; i++)
            pose.RotateWorld(bones[i], Quaternion.Slerp(Quaternion.Identity, turn, shares[i] / total));
        return turn;
    }

    static Vector3 Normal(Vector3 v)
    {
        var length = v.Length();
        return length > 1e-8f ? v / length : Vector3.UnitY;
    }
}
