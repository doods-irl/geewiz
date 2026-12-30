using System.Numerics;

namespace Geewiz;

/// <summary>
/// A built-in rigged person, made in code (no file to ship): a 1.8 m figure of tapered limbs on a 20-bone skeleton with the usual humanoid names, standing with its soles at 0 and facing -Z, with
/// the clips <c>Walk</c>, <c>Idle</c> and <c>Run</c>, and for layers <c>Aim</c>, <c>Reload</c>, <c>Recoil</c> and <c>Breathe</c>. For trying inverse kinematics and the active ragdoll without a character asset, and as a stand-in while one is made. Use it as a MeshRenderer's model:
/// <see cref="Path"/>.
/// </summary>
public static class HumanoidModel
{
    /// <summary>The model's path: use it for a MeshRenderer's <c>Model</c>.</summary>
    public const string Path = "builtin:Humanoid";

    // Name, parent, offset from the parent in the bind pose. (The character's left is -X: it faces -Z.)
    static readonly (string Name, string? Parent, Vector3 Offset)[] Bones =
    [
        ("Hips", null, new(0, 0.95f, 0)),
        ("Spine", "Hips", new(0, 0.12f, 0)),
        ("Chest", "Spine", new(0, 0.25f, 0)),
        ("Neck", "Chest", new(0, 0.22f, 0)),
        ("Head", "Neck", new(0, 0.1f, 0)),
        ("LeftUpperLeg", "Hips", new(-0.09f, -0.06f, 0)),
        ("LeftLowerLeg", "LeftUpperLeg", new(0, -0.40f, 0)),
        ("LeftFoot", "LeftLowerLeg", new(0, -0.40f, 0)),
        ("LeftToes", "LeftFoot", new(0, -0.06f, -0.14f)),
        ("RightUpperLeg", "Hips", new(0.09f, -0.06f, 0)),
        ("RightLowerLeg", "RightUpperLeg", new(0, -0.40f, 0)),
        ("RightFoot", "RightLowerLeg", new(0, -0.40f, 0)),
        ("RightToes", "RightFoot", new(0, -0.06f, -0.14f)),
        ("LeftUpperArm", "Chest", new(-0.20f, 0.15f, 0)),
        ("LeftLowerArm", "LeftUpperArm", new(0, -0.28f, 0)),
        ("LeftHand", "LeftLowerArm", new(0, -0.26f, 0)),
        ("RightUpperArm", "Chest", new(0.20f, 0.15f, 0)),
        ("RightLowerArm", "RightUpperArm", new(0, -0.28f, 0)),
        ("RightHand", "RightLowerArm", new(0, -0.26f, 0)),
    ];

    /// <summary>Builds the model (a new one each time; <see cref="Models"/> keeps one for <see cref="Path"/>).</summary>
    public static Model Create()
    {
        var parts = new List<ModelPart>();
        var index = new Dictionary<string, int>();
        var world = new Dictionary<string, Vector3>();
        foreach (var (name, parent, offset) in Bones)
        {
            index[name] = parts.Count;
            world[name] = (parent is null ? Vector3.Zero : world[parent]) + offset;
            parts.Add(new ModelPart(name, null, Matrix4x4.CreateTranslation(offset), parent is null ? -1 : index[parent], Vector4.One));
        }

        // The body: tapered prisms from joint to joint, each carried wholly by its joint.
        var positions = new List<Vector3>();
        var normals = new List<Vector3>();
        var uvs = new List<Vector2>();
        var indices = new List<uint>();
        var joints = new List<int>();
        void Limb(string joint, Vector3 from, Vector3 to, float radiusFrom, float radiusTo)
        {
            var axis = Vector3.Normalize(to - from);
            var side = Vector3.Normalize(Vector3.Cross(axis, MathF.Abs(axis.Z) < 0.9f ? Vector3.UnitZ : Vector3.UnitX));
            var front = Vector3.Cross(axis, side);
            // A round end, the taper, and the other round end: rings from pole to pole.
            const int sides = 14, bend = 4;
            var length = Vector3.Distance(from, to);
            var slope = (radiusFrom - radiusTo) / MathF.Max(length, 1e-4f);
            var first = (uint)positions.Count;
            var rings = 2 * (bend + 1);
            for (var ring = 0; ring < rings; ring++)
            {
                var end = ring > bend;
                var up = MathF.PI / 2 * (end ? ring - bend - 1 : ring - bend) / bend;             // -90 degrees at one pole, 90 at the other
                var (radius, centre) = end ? (radiusTo, to) : (radiusFrom, from);
                for (var s = 0; s <= sides; s++)
                {
                    var angle = MathF.Tau * s / sides;
                    var radial = side * MathF.Cos(angle) + front * MathF.Sin(angle);
                    positions.Add(centre + (radial * MathF.Cos(up) + axis * MathF.Sin(up)) * radius);
                    normals.Add(Vector3.Normalize(radial * MathF.Cos(up) + axis * (MathF.Sin(up) + slope * MathF.Cos(up))));
                    uvs.Add(new Vector2((float)s / sides, ring / (rings - 1f)));
                    joints.Add(index[joint]);
                }
            }
            for (var ring = 0; ring < rings - 1; ring++)
                for (var s = 0; s < sides; s++)
                {
                    uint a = first + (uint)(ring * (sides + 1) + s), b = a + 1, c = a + sides + 1, d = c + 1;
                    indices.AddRange([a, b, c, b, d, c]);
                }
        }
        void Between(string joint, string to, float radiusFrom, float radiusTo) => Limb(joint, world[joint], world[to], radiusFrom, radiusTo);
        Between("Hips", "Spine", 0.15f, 0.14f);
        Between("Spine", "Chest", 0.14f, 0.16f);
        Between("Chest", "Neck", 0.17f, 0.07f);
        Between("Neck", "Head", 0.05f, 0.05f);
        Limb("Head", world["Head"] + new Vector3(0, 0.075f, -0.01f), world["Head"] + new Vector3(0, 0.135f, 0), 0.075f, 0.095f);
        Limb("Chest", world["Chest"] + new Vector3(-0.13f, 0.13f, 0), world["Chest"] + new Vector3(0.13f, 0.13f, 0), 0.075f, 0.075f);
        foreach (var side in new[] { "Left", "Right" })
        {
            Between(side + "UpperLeg", side + "LowerLeg", 0.075f, 0.055f);
            Between(side + "LowerLeg", side + "Foot", 0.055f, 0.045f);
            Limb(side + "Foot", world[side + "Foot"] + new Vector3(0, -0.05f, 0.04f), world[side + "Toes"] + new Vector3(0, -0.005f, 0), 0.045f, 0.04f);
            Limb(side + "Toes", world[side + "Toes"], world[side + "Toes"] + new Vector3(0, 0, -0.07f), 0.04f, 0.035f);
            Between(side + "UpperArm", side + "LowerArm", 0.05f, 0.04f);
            Between(side + "LowerArm", side + "Hand", 0.04f, 0.03f);
            Limb(side + "Hand", world[side + "Hand"], world[side + "Hand"] + new Vector3(0, -0.09f, 0), 0.03f, 0.025f);
        }

        var weights = new float[positions.Count * 4];
        var skinJoints = new int[positions.Count * 4];
        for (var v = 0; v < positions.Count; v++) { skinJoints[v * 4] = joints[v]; weights[v * 4] = 1; }
        var mesh = new Mesh("Humanoid", [.. positions], [.. normals], [.. indices], [.. uvs], new MeshSkin(skinJoints, weights));
        parts.Add(new ModelPart("Body", mesh, Matrix4x4.Identity, -1, new Vector4(0.78f, 0.62f, 0.5f, 1), Skin: 0));

        var skinBones = Enumerable.Range(0, Bones.Length).ToArray();
        var inverseBind = Bones.Select(b => { Matrix4x4.Invert(Matrix4x4.CreateTranslation(world[b.Name]), out var inverse); return inverse; }).ToArray();
        ModelSkin[] skins = [new ModelSkin("Humanoid", skinBones, inverseBind)];
        return new Model("Humanoid", parts, skins, [.. HumanoidMoves.For(new Model("Humanoid", parts, skins)), Aim(), Reload(), Recoil(), Breathe()]);
    }

    static Quaternion Turn(float x, float y = 0, float z = 0) =>
        Quaternion.CreateFromAxisAngle(Vector3.UnitZ, float.DegreesToRadians(z)) * Quaternion.CreateFromAxisAngle(Vector3.UnitY, float.DegreesToRadians(y)) * Quaternion.CreateFromAxisAngle(Vector3.UnitX, float.DegreesToRadians(x));

    static BoneTrack Keys(string bone, params (float Time, Quaternion Turn)[] keys) => new(bone) { RotationTimes = [.. keys.Select(k => k.Time)], Rotations = [.. keys.Select(k => k.Turn)] };

    static BoneTrack Smooth(string bone, float seconds, Func<float, Quaternion> at)
    {
        var times = Enumerable.Range(0, 25).Select(i => i / 24f).ToArray();
        return new BoneTrack(bone) { RotationTimes = [.. times.Select(t => t * seconds)], Rotations = [.. times.Select(at)] };
    }

    // Both hands forward at shoulder height, as if holding something with two hands.
    static readonly Quaternion AimRight = Turn(78, 14), AimLeft = Turn(74, -24), AimRightElbow = Turn(14), AimLeftElbow = Turn(22);

    static AnimationClip Aim() => new("Aim", 1,
    [
        Keys("RightUpperArm", (0, AimRight)), Keys("RightLowerArm", (0, AimRightElbow)), Keys("LeftUpperArm", (0, AimLeft)), Keys("LeftLowerArm", (0, AimLeftElbow)),
        Keys("Spine", (0, Turn(-3))), Keys("Chest", (0, Turn(0))), Keys("Neck", (0, Turn(0))), Keys("Head", (0, Turn(0))),
    ]);

    // The left hand goes to the belt, comes back up, and slaps the magazine home.
    static AnimationClip Reload() => new("Reload", 1.6f,
    [
        Keys("LeftUpperArm", (0, AimLeft), (0.4f, Turn(4, 0, -16)), (0.7f, Turn(4, 0, -16)), (1.1f, Turn(50, -30)), (1.25f, Turn(66, -28)), (1.6f, AimLeft)),
        Keys("LeftLowerArm", (0, AimLeftElbow), (0.4f, Turn(55)), (0.7f, Turn(50)), (1.1f, Turn(62)), (1.25f, Turn(34)), (1.6f, AimLeftElbow)),
        Keys("RightUpperArm", (0, AimRight), (0.4f, Turn(52, 18)), (1.1f, Turn(52, 18)), (1.6f, AimRight)),
        Keys("RightLowerArm", (0, AimRightElbow), (0.4f, Turn(58)), (1.1f, Turn(58)), (1.6f, AimRightElbow)),
        Keys("Spine", (0, Turn(-3))), Keys("Chest", (0, Turn(0))), Keys("Neck", (0, Turn(0))),
        Keys("Head", (0, Turn(0)), (0.4f, Turn(-22, 12)), (1.1f, Turn(-22, 8)), (1.6f, Turn(0))),
    ]);

    // For an additive layer: a kick back through the arms and chest, and back to where it was.
    static AnimationClip Recoil() => new("Recoil", 0.3f,
    [
        Keys("Chest", (0, Turn(0)), (0.05f, Turn(6)), (0.3f, Turn(0))),
        Keys("RightUpperArm", (0, Turn(0)), (0.05f, Turn(12)), (0.3f, Turn(0))),
        Keys("LeftUpperArm", (0, Turn(0)), (0.05f, Turn(12)), (0.3f, Turn(0))),
    ]);

    // For an additive layer: the chest rises and falls.
    static AnimationClip Breathe() => new("Breathe", 3.2f,
    [
        Smooth("Chest", 3.2f, t => Turn(2.5f * (1 - MathF.Cos(MathF.Tau * t)))),
        Smooth("Head", 3.2f, t => Turn(-2 * (1 - MathF.Cos(MathF.Tau * t)))),
    ]);
}
