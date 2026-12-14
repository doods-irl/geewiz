using System.Numerics;

namespace Geewiz;

/// <summary>The kind of collision shape a ragdoll part has.</summary>
public enum RagdollShape { Capsule, Box, Sphere }

/// <summary>How a ragdoll part is joined to its parent part.</summary>
public enum RagdollJointKind { None, Swing, Hinge }

/// <summary>Which group of muscles a part belongs to: the Ragdoll's strength sliders work on groups.</summary>
public enum RagdollGroup { Spine, Head, Legs, Arms }

/// <summary>One rigid piece of a ragdoll: a bone, the shape that stands for it, how it hangs from its parent and how strong its muscles are.</summary>
public sealed class RagdollPart
{
    public string Name = "";
    public int Bone;
    /// <summary>The part this one hangs from (-1 for the root, the pelvis).</summary>
    public int Parent = -1;
    public RagdollGroup Group;
    public RagdollShape Shape;

    // The bone as it is in the bind pose, in the model's space.
    public Vector3 BindPosition;
    public Quaternion BindRotation = Quaternion.Identity;

    // The shape, in the bone's own space. A capsule lies along its local Y (turned by ShapeTurn).
    public Vector3 ShapeCenter;
    public Quaternion ShapeTurn = Quaternion.Identity;
    public float Radius, HalfCylinder;
    public Vector3 BoxHalf;

    public float MassShare;
    /// <summary>The most the muscles can twist this joint, in newton-metres for a 70 kg character of normal size.</summary>
    public float MaxTorque;

    // The joint to the parent, at the bone's position, in the model's space for the bind pose.
    public RagdollJointKind Joint;
    public Vector3 TwistAxis, PlaneAxis, HingeAxis, HingeNormal;
    /// <summary>Radians: how far a swing joint bends in any direction.</summary>
    public float SwingLimit;
    /// <summary>Radians: a swing joint's twist range; a hinge's angle range.</summary>
    public float LowerLimit, UpperLimit;
}

/// <summary>The pieces a humanoid rig is made into: what is a part, what shape, how it is jointed. Worked out from the bones' names and their bind pose.</summary>
public sealed class RagdollDefinition
{
    public List<RagdollPart> Parts { get; } = [];
    /// <summary>The part a bone is the root of (or -1): index by bone.</summary>
    public int[] PartOfBone { get; private set; } = [];
    /// <summary>Which way is up, to the left and forward for the character in the model's space (from the bind pose).</summary>
    public Vector3 Up { get; private set; } = Vector3.UnitY;

    public Vector3 Side { get; private set; } = Vector3.UnitX;

    public Vector3 Forward { get; private set; } = -Vector3.UnitZ;
    /// <summary>1 for a person about 1.7 m tall; sizes and strengths scale with it.</summary>
    public float Size { get; private set; } = 1;

    public int Hips => Parts.FindIndex(p => p.Parent < 0);

    /// <summary>Whether a rig has what a ragdoll needs: a pelvis and at least a leg or a spine above it.</summary>
    public static bool CanBuild(HumanoidBones b) => b.Hips >= 0 && (b.HasLegs || b.Spine >= 0 || b.Chest >= 0);

    public static RagdollDefinition Build(ModelRig rig, HumanoidBones b)
    {
        var def = new RagdollDefinition { PartOfBone = Enumerable.Repeat(-1, rig.Count).ToArray() };
        var pose = new ModelPose(rig);
        var world = pose.World();
        Vector3 P(int bone) => world[bone].Translation;
        Quaternion R(int bone) => pose.WorldRotationOf(bone);
        static Vector3 N(Vector3 v) => v.LengthSquared() > 1e-10f ? Vector3.Normalize(v) : Vector3.UnitY;

        // The character's own directions.
        var up = b.Head >= 0 && b.Hips >= 0 && (P(b.Head) - P(b.Hips)).LengthSquared() > 1e-6f ? N(P(b.Head) - P(b.Hips)) : Vector3.UnitY;
        var side = Vector3.UnitX;
        if (b.LeftUpperLeg >= 0 && b.RightUpperLeg >= 0) side = P(b.RightUpperLeg) - P(b.LeftUpperLeg);
        else if (b.LeftUpperArm >= 0 && b.RightUpperArm >= 0) side = P(b.RightUpperArm) - P(b.LeftUpperArm);
        side -= up * Vector3.Dot(side, up);
        side = side.LengthSquared() > 1e-8f ? Vector3.Normalize(side) : N(Vector3.Cross(up, Vector3.UnitZ));
        var forward = N(Vector3.Cross(up, side));
        def.Up = up; def.Side = side; def.Forward = forward;
        var back = -forward;
        var legLength = b.HasLegs ? Vector3.Distance(P(b.LeftUpperLeg), P(b.LeftLowerLeg)) + Vector3.Distance(P(b.LeftLowerLeg), P(b.LeftFoot)) : 0;
        var sc = legLength > 1e-4f ? legLength / 0.86f : b.Head >= 0 ? Vector3.Distance(P(b.Hips), P(b.Head)) / 0.6f : 1f;
        def.Size = sc;

        // The shape axes (side, up, back) as a turn, for boxes.
        var basis = Quaternion.CreateFromRotationMatrix(new Matrix4x4(side.X, side.Y, side.Z, 0, up.X, up.Y, up.Z, 0, back.X, back.Y, back.Z, 0, 0, 0, 0, 1));

        RagdollPart Add(string name, int bone, RagdollGroup group, float mass, float torque)
        {
            var part = new RagdollPart { Name = name, Bone = bone, Group = group, MassShare = mass, MaxTorque = torque, BindPosition = P(bone), BindRotation = R(bone) };
            def.PartOfBone[bone] = def.Parts.Count;
            def.Parts.Add(part);
            return part;
        }

        // A capsule from the bone towards a point.
        void Limb(RagdollPart part, Vector3 end, float radius)
        {
            var along = end - part.BindPosition;
            var length = along.Length();
            var dir = N(along);
            var inverse = Quaternion.Inverse(part.BindRotation);
            part.Shape = RagdollShape.Capsule;
            part.Radius = MathF.Min(radius, MathF.Max(length * 0.45f, 0.005f));
            part.HalfCylinder = MathF.Max(length / 2 - part.Radius, 0.004f);
            part.ShapeCenter = Vector3.Transform((part.BindPosition + end) / 2 - part.BindPosition, inverse);
            part.ShapeTurn = IkMaths.FromTo(Vector3.UnitY, Vector3.Transform(dir, inverse));
            part.TwistAxis = dir;
        }

        void Ball(RagdollPart part, Vector3 center, float radius)
        {
            part.Shape = RagdollShape.Sphere;
            part.Radius = radius;
            part.ShapeCenter = Vector3.Transform(center - part.BindPosition, Quaternion.Inverse(part.BindRotation));
        }

        void Block(RagdollPart part, Vector3 center, Vector3 half)
        {
            part.Shape = RagdollShape.Box;
            part.BoxHalf = half;
            part.ShapeCenter = Vector3.Transform(center - part.BindPosition, Quaternion.Inverse(part.BindRotation));
            part.ShapeTurn = Quaternion.Normalize(Quaternion.Inverse(part.BindRotation) * basis);
        }

        int Nearest(int bone) { for (var p = rig.Parent[bone]; p >= 0; p = rig.Parent[p]) if (def.PartOfBone[p] >= 0) return def.PartOfBone[p]; return -1; }
        static float Deg(float d) => float.DegreesToRadians(d);
        Vector3 PerpendicularTo(Vector3 axis)
        {
            var v = forward - axis * Vector3.Dot(forward, axis);
            if (v.LengthSquared() < 1e-4f) v = side - axis * Vector3.Dot(side, axis);
            return N(v);
        }

        void Swing(RagdollPart part, float swing, float twistLow, float twistHigh)
        {
            part.Joint = RagdollJointKind.Swing;
            part.SwingLimit = Deg(swing);
            part.LowerLimit = Deg(twistLow);
            part.UpperLimit = Deg(twistHigh);
            if (part.TwistAxis.LengthSquared() < 1e-8f) part.TwistAxis = up;
            part.PlaneAxis = PerpendicularTo(part.TwistAxis);
        }

        void Hinge(RagdollPart part, float low, float high)
        {
            part.Joint = RagdollJointKind.Hinge;
            part.HingeAxis = side;
            part.HingeNormal = up;
            part.LowerLimit = Deg(low);
            part.UpperLimit = Deg(high);
        }

        // ---- the trunk
        var spineTop = b.Chest >= 0 ? b.Chest : b.Neck >= 0 ? b.Neck : b.Head;
        var hips = Add("Pelvis", b.Hips, RagdollGroup.Spine, 0.14f, 320);
        var hipWidth = b.LeftUpperLeg >= 0 && b.RightUpperLeg >= 0 ? Vector3.Distance(P(b.LeftUpperLeg), P(b.RightUpperLeg)) : 0.22f * sc;
        Block(hips, P(b.Hips), new Vector3(hipWidth / 2 + 0.05f * sc, 0.085f * sc, 0.1f * sc));

        if (b.Spine >= 0 && b.Spine != b.Hips)
        {
            var spine = Add("Spine", b.Spine, RagdollGroup.Spine, 0.11f, 300);
            Limb(spine, spineTop >= 0 && spineTop != b.Spine ? P(spineTop) : P(b.Spine) + up * 0.15f * sc, 0.115f * sc);
            Swing(spine, 25, -20, 20);
        }
        if (b.Chest >= 0 && b.Chest != b.Spine && b.Chest != b.Hips)
        {
            var chest = Add("Chest", b.Chest, RagdollGroup.Spine, 0.15f, 260);
            var top = b.Neck >= 0 ? P(b.Neck) : b.Head >= 0 ? P(b.Head) : P(b.Chest) + up * 0.25f * sc;
            Limb(chest, top, 0.13f * sc);
            Swing(chest, 25, -20, 20);
        }
        if (b.Neck >= 0)
        {
            var neck = Add("Neck", b.Neck, RagdollGroup.Head, 0.02f, 45);
            Limb(neck, b.Head >= 0 ? P(b.Head) : P(b.Neck) + up * 0.1f * sc, 0.05f * sc);
            Swing(neck, 35, -40, 40);
        }
        if (b.Head >= 0)
        {
            var head = Add("Head", b.Head, RagdollGroup.Head, 0.07f, 30);
            Ball(head, P(b.Head) + up * 0.1f * sc, 0.105f * sc);
            head.TwistAxis = up;
            Swing(head, 40, -45, 45);
        }

        // ---- legs and arms
        foreach (var left in new[] { true, false })
        {
            var (ul, ll, ft, ua, la, hd) = left ? (b.LeftUpperLeg, b.LeftLowerLeg, b.LeftFoot, b.LeftUpperArm, b.LeftLowerArm, b.LeftHand)
                                                : (b.RightUpperLeg, b.RightLowerLeg, b.RightFoot, b.RightUpperArm, b.RightLowerArm, b.RightHand);
            var tag = left ? "Left " : "Right ";
            if (ul >= 0 && ll >= 0)
            {
                var upper = Add(tag + "Upper Leg", ul, RagdollGroup.Legs, 0.10f, 480);
                Limb(upper, P(ll), 0.085f * sc);
                Swing(upper, 75, -35, 35);
                if (ft >= 0)
                {
                    var lower = Add(tag + "Lower Leg", ll, RagdollGroup.Legs, 0.045f, 330);
                    Limb(lower, P(ft), 0.065f * sc);
                    Hinge(lower, -150, 5); // a knee folds the shin backwards
                    var foot = Add(tag + "Foot", ft, RagdollGroup.Legs, 0.016f, 160);
                    // The sole sits where the bind pose has the ground: the ankle's height above the model's origin.
                    var ankleHeight = Math.Clamp(Vector3.Dot(P(ft), up), 0.04f * sc, 0.16f * sc);
                    Block(foot, P(ft) + forward * 0.06f * sc - up * (ankleHeight - 0.035f * sc), new Vector3(0.045f * sc, 0.035f * sc, 0.105f * sc));
                    foot.TwistAxis = forward;
                    Swing(foot, 35, -15, 15);
                }
            }
            if (ua >= 0 && la >= 0)
            {
                var upper = Add(tag + "Upper Arm", ua, RagdollGroup.Arms, 0.027f, 130);
                Limb(upper, P(la), 0.048f * sc);
                Swing(upper, 100, -60, 60);
                if (hd >= 0)
                {
                    var lower = Add(tag + "Lower Arm", la, RagdollGroup.Arms, 0.016f, 90);
                    Limb(lower, P(hd), 0.04f * sc);
                    Hinge(lower, -5, 150); // an elbow folds the forearm forwards
                    var hand = Add(tag + "Hand", hd, RagdollGroup.Arms, 0.007f, 30);
                    var reach = N(P(hd) - P(la));
                    Ball(hand, P(hd) + reach * 0.06f * sc, 0.05f * sc);
                    hand.TwistAxis = reach;
                    Swing(hand, 60, -40, 40);
                }
            }
        }

        // Each part hangs from the nearest part above it in the skeleton.
        foreach (var part in def.Parts) part.Parent = part.Bone == b.Hips ? -1 : Nearest(part.Bone);
        // A part whose parent chain never reaches the pelvis hangs from the pelvis directly.
        var root = def.Parts.FindIndex(p => p.Bone == b.Hips);
        for (var i = 0; i < def.Parts.Count; i++)
            if (i != root && def.Parts[i].Parent < 0) def.Parts[i].Parent = root;
        // Reorder so parents come first.
        var order = new List<int>();
        void Visit(int i) { if (order.Contains(i)) return; if (def.Parts[i].Parent >= 0) Visit(def.Parts[i].Parent); order.Add(i); }
        for (var i = 0; i < def.Parts.Count; i++) Visit(i);
        var remap = new int[order.Count];
        for (var i = 0; i < order.Count; i++) remap[order[i]] = i;
        var sorted = order.Select(i => def.Parts[i]).ToList();
        foreach (var part in sorted) part.Parent = part.Parent < 0 ? -1 : remap[part.Parent];
        def.Parts.Clear();
        def.Parts.AddRange(sorted);
        Array.Fill(def.PartOfBone, -1);
        for (var i = 0; i < def.Parts.Count; i++) def.PartOfBone[def.Parts[i].Bone] = i;
        return def;
    }
}
