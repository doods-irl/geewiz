namespace Geewiz.Editor.Builtins;

/// <summary>The Inspector for <see cref="Ragdoll"/>: whether the model can be made into a body, the muscles, the balance and what happens when it falls, and (while playing) what it is doing, with buttons to knock it down and stand it up.</summary>
public static class RagdollInspector
{
    [ComponentInspector(typeof(Ragdoll))]
    public static void Draw(Gui gui, IEditorContext editor, Ragdoll ragdoll, MemberEditor members)
    {
        var all = ReflectionInspector.Members(typeof(Ragdoll)).ToDictionary(m => m.Name);
        void Field(string name, string tip, float? min = null, float? max = null)
        {
            members.Draw(gui, editor, ragdoll, all[name], min: min, max: max);
            gui.Tooltip(tip);
        }

        var animator = ragdoll.Entity?.Get<Animator>();
        if (animator is null) gui.Callout("A ragdoll follows the pose an Animator makes: add an Animator to this object (on a MeshRenderer showing a rigged humanoid).", TextTone.Warning);
        var model = animator?.Model ?? (ragdoll.Entity?.Get<MeshRenderer>()?.Model is { Length: > 0 } path ? Models.Load(path) : null);
        if (model is not null)
        {
            var bones = HumanoidBones.Find(ModelRig.Of(model));
            var parts = RagdollDefinition.CanBuild(bones) ? RagdollDefinition.Build(ModelRig.Of(model), bones).Parts.Count : 0;
            if (parts == 0) gui.Callout("The model has no pelvis or spine and legs that could be found by their names (hips, spine, thigh/upper leg, shin/lower leg, foot), so there is nothing to make a body of.", TextTone.Warning);
            else gui.Text($"{parts} parts: capsules, boxes and a ball for the head, joined with swing-twist joints and hinges at the knees and elbows.", TextTone.Muted);
        }

        var playing = editor.PlayMode.State != PlayState.Editing;
        if (!playing) gui.Text("The body exists while the game plays.", TextTone.Muted);
        else if (ragdoll.Active)
        {
            var tone = ragdoll.State switch { RagdollState.Standing => TextTone.Success, RagdollState.Stumbling => TextTone.Warning, RagdollState.GettingUp => TextTone.Accent, _ => TextTone.Error };
            gui.Text($"{ragdoll.State} · {ragdoll.FeetOnGround} foot/feet on the ground · lean {ragdoll.Lean:0}° · pushed {ragdoll.Displacement * 100:0} cm", tone);
            gui.Meter("Effort", Math.Clamp(ragdoll.Effort, 0, 1), $"{ragdoll.Effort * 100:0}%", ragdoll.Effort > 0.5f ? TextTone.Success : TextTone.Warning);
            if (ragdoll.State == RagdollState.Standing || ragdoll.State == RagdollState.Stumbling)
            {
                if (gui.Button("Knock Down##ragdoll")) ragdoll.Collapse();
                gui.Tooltip("Goes limp and falls over now, as if shot or tripped");
            }
            else if (ragdoll.State is RagdollState.Lying or RagdollState.Falling)
            {
                if (gui.Button("Stand Up##ragdoll")) ragdoll.Stand();
                gui.Tooltip("The muscles come back and bring it up to the animation's pose");
            }
        }

        if (gui.Section("Body"))
        {
            using var indent = gui.Indent();
            Field(nameof(Ragdoll.Mass), "The character's weight in kilograms, shared out over the parts", 10, 300);
            Field(nameof(Ragdoll.Friction), "How well the body grips what it touches", 0, 2);
        }
        if (gui.Section("Muscles"))
        {
            using var indent = gui.Indent();
            Field(nameof(Ragdoll.Strength), "How hard the muscles pull overall: 1 is full strength, 0 is limp (it collapses)", 0, 1);
            Field(nameof(Ragdoll.Stiffness), "How quickly a joint is pulled to where the animation wants it, in cycles per second. Higher is snappier; much too high shakes", 1, 12);
            Field(nameof(Ragdoll.Damping), "1 settles without overshoot; lower rings like a spring", 0.3f, 2);
            Field(nameof(Ragdoll.LegStrength), "Strength of the leg muscles on top of the overall strength", 0, 1);
            Field(nameof(Ragdoll.SpineStrength), "Strength of the pelvis, back and chest muscles", 0, 1);
            Field(nameof(Ragdoll.ArmStrength), "Strength of the arm muscles", 0, 1);
            Field(nameof(Ragdoll.HeadStrength), "Strength of the neck muscles (how well the head is kept up)", 0, 1);
        }
        if (gui.Section("Balance"))
        {
            using var indent = gui.Indent();
            Field(nameof(Ragdoll.Hold), "How firmly the pelvis is held where the animation has it while standing, and how weightless the body is. 1: a push shoves it only a little. 0: all physics, it needs real muscles to stay up", 0, 1);
            Field(nameof(Ragdoll.React), "A hard enough hit makes it stumble and fall (off: it only shoves it about while it stays on its feet)");
            if (ragdoll.React)
            {
                Field(nameof(Ragdoll.StumbleDistance), "How far a push has to shift the pelvis, in metres, before it counts as losing balance", 0.05f, 1);
                Field(nameof(Ragdoll.FallSpeed), "The sudden speed (m/s) a hit gives the whole body that knocks it over at once. Half of it makes it stumble first", 1, 15);
                Field(nameof(Ragdoll.StepToBalance), "While stumbling a foot steps out to where it would come down, to catch the fall");
                Field(nameof(Ragdoll.Brace), "While falling the arms reach for the ground and the head is kept up");
            }
        }
        if (gui.Section("Lying and getting up"))
        {
            using var indent = gui.Indent();
            Field(nameof(Ragdoll.GetUp), "After lying still it gets back up (off: it stays down until a script calls Stand)");
            if (ragdoll.GetUp) Field(nameof(Ragdoll.GetUpDelay), "Seconds it lies still before getting up", 0, 30);
            Field(nameof(Ragdoll.GetUpSeconds), "Seconds it takes to come up: the body is brought up to the animation's pose (there is no get-up animation to follow)", 0.3f, 4);
        }
        gui.Paragraph("From a script: Get<Ragdoll>().Hit(point, impulse) shoves or knocks it over, Collapse() drops it, Stand() brings it up, Grab(leftHand, point) takes hold of something. Bullets and rays hit the parts as this object. An OnRagdollState(RagdollState) method on a script hears each change.", TextTone.Muted);
    }
}
