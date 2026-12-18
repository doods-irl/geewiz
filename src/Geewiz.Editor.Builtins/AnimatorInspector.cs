using System.Runtime.CompilerServices;

namespace Geewiz.Editor.Builtins;

/// <summary>
/// The Animator's Inspector: its controller file (or a single clip to loop), speed and root motion, mistakes in the file; while editing a scrubber
/// to pose the model at any moment of a clip; while playing the state it is in and every parameter, to set by hand.
/// </summary>
public static class AnimatorInspector
{
    sealed class Scrub
    {
        public int Clip;
        public float Time;
    }

    static readonly ConditionalWeakTable<Animator, Scrub> Scrubs = new();

    [ComponentInspector(typeof(Animator))]
    public static void Draw(Gui gui, IEditorContext editor, Animator animator, MemberEditor members)
    {
        var all = ReflectionInspector.Members(typeof(Animator)).ToDictionary(m => m.Name);
        void Field(string name, float? min = null, float? max = null) => members.Draw(gui, editor, animator, all[name], min: min, max: max);

        var problem = animator.Check();
        DrawController(gui, editor, animator);
        if (string.IsNullOrEmpty(animator.Controller)) DrawClip(gui, editor, animator, all, members);
        Field(nameof(Animator.Speed), 0, 4);
        gui.Tooltip("A multiplier on every animation's speed");
        Field(nameof(Animator.PlayOnAwake));
        gui.Tooltip("Start playing when the game starts; off, it stays in the bind pose until a script calls Play");
        Field(nameof(Animator.ApplyRootMotion));
        Field(nameof(Animator.PoseLodDistance), 0, 5000);
        gui.Tooltip("Move the object by the motion of the skeleton's root bone, so a walk cycle travels instead of staying in place");

        if (problem is not null) gui.Callout(problem, TextTone.Warning);
        if (AnimatorControllers.Find(animator.Controller) is { } controller) DrawMistakes(gui, editor, controller);

        var playing = editor.PlayMode.State != PlayState.Editing;
        if (playing) DrawRunning(gui, animator);
        else if (animator.Model is { Clips.Count: > 0 }) DrawPreview(gui, animator);
        DrawMorphs(gui, animator);
        gui.Paragraph("From a script: Get<Animator>().SetFloat(\"speed\", 2), SetTrigger(\"jump\"), Play(\"Wave\"), CrossFade(\"Run\", 0.2f). A method OnAnimationEvent(string name) hears a state's events.", TextTone.Muted);
    }

    // ---------------------------------------------------------------- controller and clip

    static void DrawController(Gui gui, IEditorContext editor, Animator animator)
    {
        var result = gui.Slot("Controller", animator.Controller is { } path ? Path.GetFileName(path) : null, AssetSlots.Controller(editor, animator.Controller));
        if (result.Chosen is { } file) SetController(editor, animator, file);
        else if (result.Cleared) SetController(editor, animator, null);
        if (result.Reveal) AssetSlots.Reveal(editor, animator.Controller);

        if (editor.Project.Root is not { } root) return;
        if (animator.Controller is { } current && File.Exists(Path.Combine(root, current)))
        {
            if (gui.Button("Edit Controller##animator")) editor.Project.OpenInCodeEditor(Path.Combine(root, current));
            gui.Tooltip("Opens the .animator file: states, blends and transitions are plain text");
        }
        else if (animator.Controller is null && gui.Button("New Controller##animator"))
        {
            var created = Path.GetRelativePath(root, ProjectFiles.NewAnimator(Path.Combine(root, "Assets", "Animation"))).Replace('\\', '/');
            SetController(editor, animator, created);
            editor.Project.OpenInCodeEditor(Path.Combine(root, created));
        }
    }

    static void SetController(IEditorContext editor, Animator animator, string? controller)
    {
        var before = animator.Controller;
        editor.Undo.Execute(controller is null ? "Clear Controller" : "Set Controller",
            () => { animator.Controller = controller; editor.Scenes.MarkDirty(); },
            () => { animator.Controller = before; editor.Scenes.MarkDirty(); });
    }

    static void DrawClip(Gui gui, IEditorContext editor, Animator animator, Dictionary<string, InspectorMember> all, MemberEditor members)
    {
        if (animator.Clips.Count > 0)
        {
            var names = new List<string> { "None" };
            names.AddRange(animator.Clips.Select(c => c.Name));
            var index = animator.Clip is { } current && names.IndexOf(current) is var at and >= 0 ? at : 0;
            var chosen = index;
            if (gui.Dropdown("Clip", ref chosen, names) && chosen != index)
            {
                var before = animator.Clip;
                var after = chosen == 0 ? null : names[chosen];
                editor.Undo.Execute("Set Clip", () => { animator.Clip = after; editor.Scenes.MarkDirty(); }, () => { animator.Clip = before; editor.Scenes.MarkDirty(); });
            }
        }
        else if (animator.Clip is { } stray) gui.Text($"Clip: {stray}", TextTone.Muted);
        members.Draw(gui, editor, animator, all[nameof(Animator.Loop)]);
    }

    static void DrawMistakes(Gui gui, IEditorContext editor, AnimatorController controller)
    {
        var problems = controller.Diagnostics.Where(d => d.IsError).ToList();
        foreach (var problem in problems.Take(6))
        {
            gui.Text($"{Path.GetFileName(controller.Reference)}, line {problem.Line}: {problem.Message}", TextTone.Error);
            if (gui.ItemClicked && editor.Project.Root is { } root && controller.Reference is { } reference)
                editor.Project.OpenInCodeEditor(Path.Combine(root, reference), problem.Line);
        }
        if (problems.Count > 6) gui.Text($"…and {problems.Count - 6} more", TextTone.Muted);
    }

    // ---------------------------------------------------------------- blend shapes

    /// <summary>A slider for each of the model's blend shapes, to try them out (scripts call SetMorph with the same names).</summary>
    static void DrawMorphs(Gui gui, Animator animator)
    {
        var names = animator.MorphNames.ToList();
        if (names.Count == 0 || !gui.Section($"Blend Shapes ({names.Count})", defaultOpen: false)) return;
        foreach (var name in names)
        {
            var weight = animator.GetMorph(name);
            if (gui.Slider($"{name}##morph", ref weight, 0, 1)) animator.SetMorph(name, weight);
        }
        gui.Paragraph("Tried out here, not saved. From a script: Get<Animator>().SetMorph(\"Smile\", 0.8f); ClearMorph gives a shape back to the animation.", TextTone.Muted);
    }

    // ---------------------------------------------------------------- previewing

    static void DrawPreview(Gui gui, Animator animator)
    {
        if (!gui.Section("Preview", defaultOpen: true)) return;
        var scrub = Scrubs.GetOrCreateValue(animator);
        var clips = animator.Clips;
        scrub.Clip = Math.Clamp(scrub.Clip, 0, clips.Count - 1);
        var chosen = scrub.Clip;
        var clipChanged = gui.Dropdown("Preview Clip##preview", ref chosen, [.. clips.Select(c => c.Name)]);
        if (clipChanged) scrub.Clip = chosen;
        var clip = clips[scrub.Clip];
        var time = Math.Clamp(scrub.Time, 0, MathF.Max(clip.Duration, 0.01f));
        if (gui.Slider("Time##preview", ref time, 0, MathF.Max(clip.Duration, 0.01f)) || clipChanged || scrub.Time != time)
        {
            scrub.Time = time;
            animator.Preview(clip.Name, time);
        }
        gui.Text($"{clip.Duration:0.0#} s · {clip.Tracks.Count} bones", TextTone.Muted);
        if (gui.Button("Stop Preview##animator")) animator.StopPreview();
        gui.Tooltip("Puts the model back in its bind pose (previewing is only for looking; it isn't saved)");
    }

    // ---------------------------------------------------------------- playing

    static void DrawRunning(Gui gui, Animator animator)
    {
        gui.Separator();
        if (animator.CurrentState is not { } state)
        {
            gui.Text("Not playing", TextTone.Muted);
            return;
        }
        gui.Meter(animator.IsTransitioning ? $"{state} (fading in)" : state, Math.Clamp(animator.NormalizedTime, 0, 1), $"{animator.NormalizedTime * 100:0}%");

        if (animator.Loaded is not { IsValid: true } controller || controller.Params.Count == 0) return;
        if (!gui.Section("Parameters", defaultOpen: true)) return;
        foreach (var parameter in controller.Params)
        {
            switch (parameter.Kind)
            {
                case AnimatorParamKind.Float:
                {
                    var value = animator.GetFloat(parameter.Name);
                    if (gui.FloatField(parameter.Name, ref value, 0.05f)) animator.SetFloat(parameter.Name, value);
                    break;
                }
                case AnimatorParamKind.Int:
                {
                    var value = animator.GetInteger(parameter.Name);
                    if (gui.IntField(parameter.Name, ref value)) animator.SetInteger(parameter.Name, value);
                    break;
                }
                case AnimatorParamKind.Bool:
                {
                    var value = animator.GetBool(parameter.Name);
                    if (gui.Toggle(parameter.Name, ref value)) animator.SetBool(parameter.Name, value);
                    break;
                }
                default:
                    if (gui.Button($"{parameter.Name}##trigger")) animator.SetTrigger(parameter.Name);
                    gui.Tooltip("A trigger: it starts a transition that waits for it, and is used up by it");
                    break;
            }
        }
    }
}
