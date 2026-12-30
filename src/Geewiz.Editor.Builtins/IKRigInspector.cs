using System.Numerics;

namespace Geewiz.Editor.Builtins;

/// <summary>The Inspector for <see cref="IKRig"/>: whether the model has what each part needs, the feet, the head and the hands with their settings, and what the feet are doing now.</summary>
public static class IKRigInspector
{
    [ComponentInspector(typeof(IKRig))]
    public static void Draw(Gui gui, IEditorContext editor, IKRig rig, MemberEditor members)
    {
        var all = ReflectionInspector.Members(typeof(IKRig)).ToDictionary(m => m.Name);
        void Field(string name, string tip, float? min = null, float? max = null)
        {
            members.Draw(gui, editor, rig, all[name], min: min, max: max);
            gui.Tooltip(tip);
        }

        var animator = rig.Entity?.Get<Animator>();
        if (animator is null) gui.Callout("IK bends the pose an Animator makes: add an Animator to this object (on a MeshRenderer showing a rigged model).", TextTone.Warning);
        var bones = rig.Bones ?? (animator?.Model is { } model ? HumanoidBones.Find(ModelRig.Of(model)) : null);
        if (bones is not null)
        {
            gui.Text($"Legs {Mark(bones.HasLegs)}   Arms {Mark(bones.HasArms)}   Head {Mark(bones.Head >= 0)}   Spine {Mark(bones.Spine >= 0 || bones.Chest >= 0)}", TextTone.Muted);
            if (!bones.HasLegs && rig.GroundFeet) gui.Callout("The legs were not found by their names (hips, thigh/upper leg, shin/lower leg, foot), so the feet cannot be grounded.", TextTone.Warning);
        }

        Field(nameof(IKRig.Weight), "The whole rig's strength: 0 is the animation as it is", 0, 1);

        if (gui.Section("Feet"))
        {
            using var indent = gui.Indent();
            Field(nameof(IKRig.GroundFeet), "Each foot looks for the ground under it, the pelvis drops to the lower one, the legs bend to reach and the feet tip to the slope");
            if (rig.GroundFeet)
            {
                Field(nameof(IKRig.StepUp), "How high the ground may be above where the character stands, in metres: beyond it a foot ignores it (a wall's top)", 0, 1.5f);
                Field(nameof(IKRig.StepDown), "How far below it the ground may be, in metres: beyond it a foot ignores it (a hole)", 0, 1.5f);
                Field(nameof(IKRig.PelvisSpeed), "How quickly the pelvis rises and falls to follow the ground (per second)", 1, 40);
                Field(nameof(IKRig.MaxFootTilt), "How far, in degrees, a foot may tip to lie on a slope", 0, 70);
                Field(nameof(IKRig.AnkleHeight), "How far above the sole the ankle is, in metres. Negative: found from the model's pose", -1, 0.4f);
                if (editor.PlayMode.State == PlayState.Editing) gui.Text("Feet find colliders and terrains while the game runs; in the editor only terrains.", TextTone.Muted);
                if (rig.Feet[0].Found || rig.Feet[1].Found)
                    gui.Text($"Pelvis {rig.PelvisShift * 100:+0;-0;0} cm · ground under the left foot {rig.LeftFootOffset * 100:+0;-0;0} cm, right {rig.RightFootOffset * 100:+0;-0;0} cm", TextTone.Muted);
            }
        }
        if (gui.Section("Head"))
        {
            using var indent = gui.Indent();
            members.Draw(gui, editor, rig, all[nameof(IKRig.LookTarget)]);
            gui.Tooltip("The object to look at: the head and spine turn to it, the head most. Empty: looking ahead as animated (a script can LookAt a point)");
            Field(nameof(IKRig.LookWeight), "How strongly to look at it", 0, 1);
            Field(nameof(IKRig.LookRange), "The most the head and spine turn from looking ahead, in degrees", 5, 170);
            Field(nameof(IKRig.LookSpeed), "How quickly the look follows a moving target (per second)", 1, 40);
        }
        if (gui.Section("Hands"))
        {
            using var indent = gui.Indent();
            members.Draw(gui, editor, rig, all[nameof(IKRig.LeftHandTarget)]);
            Field(nameof(IKRig.LeftHandWeight), "How strongly the left hand reaches for its target", 0, 1);
            members.Draw(gui, editor, rig, all[nameof(IKRig.RightHandTarget)]);
            Field(nameof(IKRig.RightHandWeight), "How strongly the right hand reaches for its target", 0, 1);
            Field(nameof(IKRig.MatchHandRotation), "Turn the hand to the target's own turn (a grip on a handle) as well as reaching its place");
            Field(nameof(IKRig.HandSpeed), "How quickly a hand reaches for a target and lets go of it (per second)", 1, 40);
            gui.Text("A hand with no target stays as the animation has it. The elbows bend the way the animation had them.", TextTone.Muted);
        }
    }

    static string Mark(bool found) => found ? "yes" : "no";
}
