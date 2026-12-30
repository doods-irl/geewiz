using System.Numerics;

namespace Geewiz.Editor.Builtins;

/// <summary>
/// Posing in the Scene view while the Animation panel edits a clip: the skeleton is drawn over the character, a click chooses a bone, and the usual move and rotate handles work on it. Hands and
/// feet that are moved bend their limb after them; the hips carry the body, with the feet left standing. Each drag is a key at the playhead.
/// </summary>
public static class AnimationTools
{
    static readonly TransformGizmo Gizmo = new();
    static readonly Entity Stand = new() { Name = "Bone" };
    static ModelPose? _from;
    static Matrix4x4 _placed;
    static int _bone = -1;
    static bool _was;

    /// <summary>The skeletons of the keys before and after are drawn too.</summary>
    public static bool Ghosts { get; set; } = true;

    /// <summary>Bones can be posed now, so the object's own handles stay away.</summary>
    public static bool Busy => AnimationEditing.Current is { CanPose: true, Posing: true, Animator.Entity: not null };

    /// <summary>The pointer is on a bone, so a click isn't for what is behind it.</summary>
    public static bool Holds { get; private set; }

    static readonly Vector4 Middle = new(.95f, .85f, .5f, .95f), LeftSide = new(.95f, .45f, .4f, .95f), RightSide = new(.45f, .65f, 1, .95f), Chosen = new(1, 1, 1, 1);

    /// <summary>Draws and handles the skeleton. True when it has the mouse.</summary>
    public static bool Update(Gui gui, IEditorContext editor, ViewportInput input, Vector2 size, Vector3 eye, Matrix4x4 viewProjection, TransformTool tool, TransformSpace space)
    {
        Holds = false;
        if (!Busy || AnimationEditing.Current is not { Rig: { } rig } editing || editing.PoseNow() is not { } pose) { Gizmo.Cancel(); _from = null; return false; }
        var entity = editing.Animator!.Entity!;
        if (entity.Scene != editor.Scenes.Active) return false;
        var toWorld = entity.Transform.WorldMatrix();
        var bones = Bones(rig);
        Vector2? On(Vector3 at) => GizmoMath.TryProject(Vector3.Transform(at, toWorld), viewProjection, size, out var p) ? p : null;

        if (Ghosts && editing.File is { } file && !Gizmo.IsDragging)
        {
            var times = file.Bones.SelectMany(b => b.Keys).Select(k => k.Time).Distinct().Order().ToList();
            var before = times.FindLastIndex(t => t < editing.Time - .004f);
            var after = times.FindIndex(t => t > editing.Time + .004f);
            if (before >= 0) Ghost(times[before], new(.9f, .5f, .35f, .35f));
            if (after >= 0) Ghost(times[after], new(.4f, .8f, .5f, .35f));
        }

        void Ghost(float time, Vector4 color)
        {
            var there = AnimationEditing.PoseAt(rig, editing.Shown!, time).World();
            foreach (var i in bones) if (Up(rig, bones, i) is >= 0 and var up && On(there[i].Translation) is { } a && On(there[up].Translation) is { } b) gui.OverlayLine(a, b, color, 2);
        }

        // The skeleton: a long diamond from each joint to the next, and a dot to take hold of.
        var world = pose.World();
        var chosen = editing.Bone is { } name ? rig.IndexOf(name) : -1;
        var nearest = -1;
        var best = 11f;
        var pointed = input.Hovered && !input.LeftDown || input.Clicked;
        foreach (var i in bones)
        {
            if (On(world[i].Translation) is not { } at) continue;
            if (pointed && Vector2.Distance(at, input.MousePosition) is var d && d < best) (nearest, best) = (i, d);
        }
        if (nearest < 0 && pointed)
            foreach (var i in bones)
                if (Up(rig, bones, i) is >= 0 and var up && On(world[i].Translation) is { } a && On(world[up].Translation) is { } b
                    && GizmoMath.DistanceToSegment(input.MousePosition, a, b) is var d && d < 5) nearest = up;
        foreach (var i in bones)
        {
            if (On(world[i].Translation) is not { } at) continue;
            if (Up(rig, bones, i) is >= 0 and var up && On(world[up].Translation) is { } from)
            {
                var color = up == chosen ? Chosen : Tint(rig, i);
                var along = at - from;
                var side = new Vector2(-along.Y, along.X) * .07f;
                var wide = from + along * .16f;
                gui.OverlayPolygon([from, wide + side, at, wide - side], color with { W = up == chosen ? .5f : .22f });
                gui.OverlayPolyline([from, wide + side, at, wide - side], color, closed: true, thickness: 1.2f);
            }
            gui.OverlayCircle(at, i == chosen ? 5.5f : i == nearest ? 5 : 3.5f, i == chosen ? Chosen : i == nearest ? new(1, .85f, .25f, 1) : Tint(rig, i), filled: true);
        }
        if (nearest >= 0 && !Gizmo.IsDragging && nearest != chosen && On(world[nearest].Translation) is { } label) gui.OverlayText(label + new Vector2(9, -16), rig.Names[nearest], new(1, .95f, .8f, 1));

        var held = false;
        if (chosen >= 0)
        {
            if (!Gizmo.IsDragging)
            {
                Stand.Transform.Position = Vector3.Transform(world[chosen].Translation, toWorld);
                Stand.Transform.Scale = Vector3.One;
                Stand.Transform.SetWorldRotation(Quaternion.Normalize(entity.Transform.WorldRotation() * pose.WorldRotationOf(chosen)));
                (_from, _placed, _bone) = (pose, Stand.Transform.WorldMatrix(), chosen);
            }
            _was = Gizmo.IsDragging;
            held = Gizmo.Update(gui, editor, input, size, eye, viewProjection, tool == TransformTool.Scale ? TransformTool.Rotate : tool, space, [Stand]);
            if (Gizmo.IsDragging && _from is { } from && Stand.Transform.WorldMatrix() is var now && now != _placed) Drag(editing, from, entity, tool, now);
            if (_was && !Gizmo.IsDragging) editing.Commit();
        }
        Holds = nearest >= 0 || held;
        if (held) return true;
        if (input.Clicked && nearest >= 0) { editing.Bone = rig.Names[nearest]; return true; }
        return nearest >= 0 && input.LeftDown;
    }

    static void Drag(AnimationEditing editing, ModelPose from, Entity entity, TransformTool tool, Matrix4x4 now)
    {
        if (!Matrix4x4.Invert(entity.Transform.WorldMatrix(), out var toModel)) return;
        if (tool == TransformTool.Move) MoveBone(editing, from, _bone, Vector3.Transform(now.Translation, toModel));
        else
        {
            var turn = Quaternion.Normalize(Stand.Transform.WorldRotation() * Quaternion.Inverse(Quaternion.CreateFromRotationMatrix(_placed)));
            var body = entity.Transform.WorldRotation();
            TurnBone(editing, from, _bone, Quaternion.Normalize(Quaternion.Inverse(body) * turn * body));
        }
    }

    static ModelPose Copy(ModelPose from)
    {
        var pose = new ModelPose(from.Rig);
        from.Position.CopyTo(pose.Position, 0);
        from.Rotation.CopyTo(pose.Rotation, 0);
        from.Scale.CopyTo(pose.Scale, 0);
        return pose;
    }

    /// <summary>Turns a bone by a turn in the model's space, and keeps that as a key.</summary>
    public static void TurnBone(AnimationEditing editing, ModelPose from, int bone, Quaternion turn)
    {
        var pose = Copy(from);
        pose.RotateWorld(bone, turn);
        var changed = new List<int> { bone };
        if (Hips(pose.Rig) == bone && editing.PlantFeet) changed.AddRange(Plant(from, pose));
        editing.Keep("Pose", pose, changed);
    }

    /// <summary>Moves a bone to a place in the model's space, the way a body can: a hand or foot takes its limb along, the hips the whole body, and any other bone is reached by turning the one it hangs from.</summary>
    public static void MoveBone(AnimationEditing editing, ModelPose from, int bone, Vector3 to)
    {
        var pose = Copy(from);
        var rig = pose.Rig;
        var body = HumanoidBones.Find(rig);
        var changed = new List<int>();
        var limb = Limbs(body).FirstOrDefault(l => l.Tip == bone);
        var parent = rig.Parent[bone];
        if (limb.Tip == bone && limb.Tip > 0)
        {
            Reach(pose, limb, to);
            changed.AddRange([limb.Root, limb.Mid, limb.Tip]);
        }
        else if (parent < 0 || bone == Hips(rig) || !HasBoneAbove(rig, bone))
        {
            pose.TranslateWorld(bone, to - pose.PositionOf(bone));
            editing.Keep("Pose", pose, [bone], moves: true);
            if (!editing.PlantFeet) return;
            changed.AddRange(Plant(from, pose));
        }
        else
        {
            var (at, pivot) = (pose.PositionOf(bone), pose.PositionOf(parent));
            if (Vector3.Distance(at, pivot) < 1e-5f || Vector3.Distance(to, pivot) < 1e-5f) return;
            pose.RotateWorld(parent, IkMaths.FromTo(Vector3.Normalize(at - pivot), Vector3.Normalize(to - pivot)));
            changed.Add(parent);
        }
        if (changed.Count > 0) editing.Keep("Pose", pose, changed);
    }

    static bool HasBoneAbove(ModelRig rig, int bone) => rig.Parent[bone] >= 0 && Bones(rig).Contains(rig.Parent[bone]);

    static IEnumerable<(int Root, int Mid, int Tip)> Limbs(HumanoidBones b) =>
    [
        (b.LeftUpperArm, b.LeftLowerArm, b.LeftHand), (b.RightUpperArm, b.RightLowerArm, b.RightHand), (b.LeftUpperLeg, b.LeftLowerLeg, b.LeftFoot), (b.RightUpperLeg, b.RightLowerLeg, b.RightFoot),
    ];

    // The limb bends towards where its elbow or knee is already, and the hand or foot stays turned as it was.
    static void Reach(ModelPose pose, (int Root, int Mid, int Tip) limb, Vector3 to)
    {
        var world = pose.World();
        var (a, b, c) = (world[limb.Root].Translation, world[limb.Mid].Translation, world[limb.Tip].Translation);
        var line = c - a;
        var pole = line.LengthSquared() > 1e-8f ? b - a - line * (Vector3.Dot(b - a, line) / line.LengthSquared()) : b - a;
        var body = HumanoidBones.Find(pose.Rig);
        if (pole.Length() < .01f * (b - a).Length())
        {
            // Quite straight: knees go forward and elbows back.
            var left = pose.PositionOf(body.LeftUpperLeg) - pose.PositionOf(body.RightUpperLeg);
            var forward = Vector3.Cross(left, Vector3.UnitY);
            pole = limb.Tip == body.LeftFoot || limb.Tip == body.RightFoot ? forward : -forward;
        }
        var turned = pose.WorldRotationOf(limb.Tip);
        pose.SolveTwoBone(limb.Root, limb.Mid, limb.Tip, to, pole);
        pose.RotateWorld(limb.Tip, turned * Quaternion.Inverse(pose.WorldRotationOf(limb.Tip)));
    }

    static IEnumerable<int> Plant(ModelPose from, ModelPose pose)
    {
        var body = HumanoidBones.Find(pose.Rig);
        if (!body.HasLegs) return [];
        var changed = new List<int>();
        foreach (var limb in Limbs(body).Skip(2))
        {
            var turned = from.WorldRotationOf(limb.Tip);
            Reach(pose, limb, from.PositionOf(limb.Tip));
            pose.RotateWorld(limb.Tip, turned * Quaternion.Inverse(pose.WorldRotationOf(limb.Tip)));
            changed.AddRange([limb.Root, limb.Mid, limb.Tip]);
        }
        return changed;
    }

    static int Hips(ModelRig rig) => HumanoidBones.Find(rig).Hips;

    /// <summary>The parts that are bones: a skin's joints, or everything with a name when the model has none.</summary>
    public static IReadOnlyList<int> Bones(ModelRig rig)
    {
        if (ReferenceEquals(_bonesOf, rig)) return _bones;
        var joints = rig.Model.Skins.SelectMany(s => s.Joints).Distinct().Order().ToArray();
        (_bonesOf, _bones) = (rig, joints.Length > 0 ? joints : [.. Enumerable.Range(0, rig.Count)]);
        return _bones;
    }
    static ModelRig? _bonesOf;
    static int[] _bones = [];

    static int Up(ModelRig rig, IReadOnlyList<int> bones, int bone) => rig.Parent[bone] is >= 0 and var up && bones.Contains(up) ? up : -1;

    static Vector4 Tint(ModelRig rig, int bone)
    {
        var partner = PartnersOf(rig)[bone];
        return partner == bone ? Middle : rig.Names[bone].Contains("left", StringComparison.OrdinalIgnoreCase) || rig.Names[bone].EndsWith("l", StringComparison.OrdinalIgnoreCase) || rig.Names[bone].StartsWith("l_", StringComparison.OrdinalIgnoreCase) ? LeftSide : RightSide;
    }
    static ModelRig? _partnersOf;
    static int[] _partners = [];
    static int[] PartnersOf(ModelRig rig)
    {
        if (!ReferenceEquals(_partnersOf, rig)) (_partnersOf, _partners) = (rig, PoseMirror.Partners(rig));
        return _partners;
    }
}
