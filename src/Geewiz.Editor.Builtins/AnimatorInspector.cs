using System.Runtime.CompilerServices;
using System.Numerics;
using Geewiz.Core;

namespace Geewiz.Editor.Builtins;

/// <summary>
/// The Animator's Inspector: its controller file (or a single clip to loop), speed and root motion, mistakes in the file; while editing a scrubber
/// to pose the model at any moment of a clip; while playing the state each layer is in and every parameter, to set by hand; and which of the model's bones is which part of a body.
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
        gui.Tooltip("Move the object by the motion of the skeleton's root bone, so a walk cycle travels instead of staying in place");
        Field(nameof(Animator.PoseLodDistance), 0, 5000);
        gui.Tooltip("Beyond this many metres from the camera the pose is worked out less often. 0: always at the full rate");

        if (problem is not null) gui.Callout(problem, TextTone.Warning);
        if (AnimatorControllers.Find(animator.Controller) is { } controller) DrawMistakes(gui, editor, controller);

        var playing = editor.PlayMode.State != PlayState.Editing;
        if (playing) DrawRunning(gui, animator);
        else
        {
            DrawLayers(gui, animator);
            if (animator.ClipNames() is { Count: > 0 } clips) DrawPreview(gui, animator, clips);
        }
        DrawMorphs(gui, animator);
        if (animator.Model is { } model && animator.Entity?.Get<MeshRenderer>()?.Model is { } shown && (model.Skins.Count > 0 || model.Clips.Count > 0)) DrawBones(gui, editor, model, shown, "Body Bones");
        // A file of only animations is never on an object of its own, so its bones are put right here too: the one played, and any whose names didn't say enough.
        foreach (var file in animator.ClipNames().Select(c => c.IndexOf('#') is > 0 and var h ? c[..h] : c).Where(Models.IsModel).Distinct())
            if (Models.Load(file) is { } source && (animator.Clip?.StartsWith(file, StringComparison.Ordinal) == true || !HumanoidBones.Find(ModelRig.Of(source)).IsHumanoid))
                DrawBones(gui, editor, source, file, $"Body Bones in {Path.GetFileName(file)}");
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
        else if (animator.Controller == HumanoidMoves.Controller)
        {
            if (gui.Button("Copy to Edit##animator"))
            {
                var folder = Path.Combine(root, "Assets", "Animation");
                Directory.CreateDirectory(folder);
                var name = "Moves.animator";
                for (var n = 2; File.Exists(Path.Combine(folder, name)); n++) name = $"Moves {n}.animator";
                File.WriteAllText(Path.Combine(folder, name), HumanoidMoves.ControllerText + "\n");
                SetController(editor, animator, $"Assets/Animation/{name}");
                editor.Project.OpenInCodeEditor(Path.Combine(folder, name));
            }
            gui.Tooltip("The built-in controller plays the right move for whatever a Character Movement does. A copy can have your own clips in it");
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
        void Set(string? after)
        {
            var before = animator.Clip;
            if (after == before) return;
            editor.Undo.Execute("Set Clip", () => { animator.Clip = after; editor.Scenes.MarkDirty(); }, () => { animator.Clip = before; editor.Scenes.MarkDirty(); });
        }

        // A clip from another file is its path, with #Name when the file has several.
        var hash = animator.Clip?.IndexOf('#') ?? -1;
        var file = animator.Clip is not { } reference ? null : hash > 0 ? reference[..hash] : ClipFiles.IsClip(reference) || Models.IsModel(reference) && animator.Model?.Clip(reference) is null ? reference : null;
        if (animator.Clips.Count > 0 && file is null)
        {
            var names = new List<string> { "None" };
            names.AddRange(animator.Clips.Select(c => c.Name));
            var index = animator.Clip is { } current && names.IndexOf(current) is var at and >= 0 ? at : 0;
            var chosen = index;
            if (gui.Dropdown("Clip", ref chosen, names) && chosen != index) Set(chosen == 0 ? null : names[chosen]);
        }
        else if (file is null && animator.Clip is { } stray) gui.Text($"Clip: {stray}", TextTone.Muted);

        var result = gui.Slot("Animation File", file is null ? null : Path.GetFileName(file), AssetSlots.ClipFile(editor, animator, file));
        if (result.Chosen is { } picked) Set(!ClipFiles.IsClip(picked) && Models.Load(picked) is { Clips.Count: > 1 } several ? $"{picked}#{several.Clips[0].Name}" : picked);
        else if (result.Cleared) Set(null);
        if (result.Reveal) AssetSlots.Reveal(editor, file);
        if (file is not null && !ClipFiles.IsClip(file) && Models.Load(file) is { Clips.Count: > 1 } from)
        {
            var names = from.Clips.Select(c => c.Name).ToList();
            var index = Math.Max(hash > 0 ? names.IndexOf(animator.Clip![(hash + 1)..]) : 0, 0);
            var chosen = index;
            if (gui.Dropdown("Clip in File", ref chosen, names) && chosen != index) Set($"{file}#{names[chosen]}");
        }
        members.Draw(gui, editor, animator, all[nameof(Animator.Loop)]);
        if (gui.Button("Edit Animation##animator")) editor.Panels.Open(AnimationPanel.Id);
        gui.Tooltip("Opens the Animation panel: pose the character in the Scene view and make clips, or copy one it has to change it");
    }

    /// <summary>A blend of two parameters as a picture: each clip a dot as big as its share, and the point the parameters are at, which can be dragged about.</summary>
    static void DrawPlane(Gui gui, Animator animator, AnimatorState state)
    {
        const float High = 170, Margin = 26;
        var size = gui.Canvas("##plane", High);
        var reach = MathF.Max(state.Blend.Max(b => MathF.Max(MathF.Abs(b.Threshold), MathF.Abs(b.Second))), .01f);
        var scale = (High / 2 - Margin) / reach;
        var middle = size / 2;
        Vector2 On(float x, float y) => middle + new Vector2(x, -y) * scale;
        var line = new Vector4(.5f, .5f, .55f, .35f);
        gui.OverlayLine(new(middle.X - High / 2, middle.Y), new(middle.X + High / 2, middle.Y), line, 1);
        gui.OverlayLine(new(middle.X, 0), new(middle.X, High), line, 1);
        gui.OverlayText(new(4, 2), $"{state.BlendParameter} across, {state.SecondParameter} up", new(.65f, .65f, .7f, 1));
        var (x, y) = (animator.GetFloat(state.BlendParameter!), animator.GetFloat(state.SecondParameter!));
        var input = gui.CanvasInteraction;
        if (input is { Hovered: true, LeftDown: true })
        {
            var to = (input.MousePosition - middle) / scale;
            (x, y) = (Math.Clamp(to.X, -reach, reach), Math.Clamp(-to.Y, -reach, reach));
            animator.SetFloat(state.BlendParameter!, x);
            animator.SetFloat(state.SecondParameter!, y);
        }
        var weights = state.Mix(x, y);
        for (var i = 0; i < weights.Length; i++)
        {
            var at = On(state.Blend[i].Threshold, state.Blend[i].Second);
            gui.OverlayCircle(at, 3 + 9 * MathF.Sqrt(weights[i]), new(.35f, .6f, .95f, .35f + .6f * weights[i]), filled: true);
            gui.OverlayText(at + new Vector2(8, 5), state.Blend[i].Clip.Split('#')[^1], new(.85f, .85f, .88f, .45f + .55f * weights[i]));
        }
        gui.OverlayCircle(On(x, y), 5, new(1, .75f, .3f, 1), filled: true);
        gui.Tooltip("Drag to try other values. The size of a dot is how much of its clip plays");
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

    static void DrawPreview(Gui gui, Animator animator, IReadOnlyList<string> clips)
    {
        if (!gui.Section("Preview", defaultOpen: true)) return;
        var scrub = Scrubs.GetOrCreateValue(animator);
        scrub.Clip = Math.Clamp(scrub.Clip, 0, clips.Count - 1);
        var chosen = scrub.Clip;
        var clipChanged = gui.Dropdown("Preview Clip##preview", ref chosen, [.. clips.Select(c => c.IndexOf('#') is > 0 and var h ? $"{c[(h + 1)..]} ({Path.GetFileName(c[..h])})" : Models.IsModel(c) ? Path.GetFileName(c) : c)]);
        if (clipChanged) scrub.Clip = chosen;
        if (animator.ClipNamed(clips[scrub.Clip]) is not { } clip) return;
        var time = Math.Clamp(scrub.Time, 0, MathF.Max(clip.Duration, 0.01f));
        if (gui.Slider("Time##preview", ref time, 0, MathF.Max(clip.Duration, 0.01f)) || clipChanged || scrub.Time != time)
        {
            scrub.Time = time;
            animator.Preview(clips[scrub.Clip], time);
        }
        gui.Text($"{clip.Duration:0.0#} s · {clip.Tracks.Count} bones{(animator.IsFitted(clip) ? " · fitted from another skeleton" : "")}", TextTone.Muted);
        if (gui.Button("Stop Preview##animator")) animator.StopPreview();
        gui.Tooltip("Puts the model back in its bind pose (previewing is only for looking; it isn't saved)");
    }

    // ---------------------------------------------------------------- layers

    /// <summary>While editing: what each of the controller's layers moves, and how much of this model that is.</summary>
    static void DrawLayers(Gui gui, Animator animator)
    {
        if (animator.Loaded is not { IsValid: true, Layers.Count: > 1 } controller || !gui.Section($"Layers ({controller.Layers.Count - 1})")) return;
        using var indent = gui.Indent();
        foreach (var layer in controller.Layers.Skip(1))
        {
            var bones = animator.BonesIn(layer.Name);
            gui.LabeledValue(layer.Name, layer.Kind == AnimationLayerKind.Override ? layer.Mask.Text : $"{layer.Mask.Text}, added on top");
            gui.Tooltip($"{layer.States.Count} state{(layer.States.Count == 1 ? "" : "s")} over the layers before it, on {bones} of this model's bones."
                + (layer.WeightParameter is { } by ? $" As strong as the parameter {by}." : layer.Weight < 1 ? $" Weight {layer.Weight:0.##}." : ""));
        }
        gui.Paragraph("Each plays over the ones before it. They are written in the controller file: layer, mask, weight, additive.", TextTone.Muted);
    }

    // ---------------------------------------------------------------- which bone is which

    /// <summary>
    /// Which of the model's bones is which part of a body: found by name, and put right here when a skeleton's names don't say. Masks, inverse kinematics, the ragdoll and animations from other
    /// characters all go by it. Kept with the model file, for everything that uses it.
    /// </summary>
    static void DrawBones(Gui gui, IEditorContext editor, Model model, string reference, string title)
    {
        if (reference == HumanoidModel.Path) return;
        var rig = ModelRig.Of(model);
        var bones = HumanoidBones.Find(rig);
        var known = HumanoidBones.Slots.Count(s => bones[s] >= 0);
        if (!gui.Section($"{title} ({known} of {HumanoidBones.Slots.Length})##bodybones{reference}", defaultOpen: false)) return;
        using var indent = gui.Indent();
        gui.Paragraph(bones.IsHumanoid ? "Its body is known, so animations are shared between it and other characters."
            : known == 0 ? "These names don't look like a body's. If it is a person, say which bone is which; if not, leave them."
            : "Hips, both arms and both legs have to be known before animations made for other characters fit this one.", bones.IsHumanoid || known == 0 ? TextTone.Muted : TextTone.Warning);
        var byName = HumanoidBones.FindByName(rig);
        var candidates = Enumerable.Range(0, rig.Count).Where(i => model.Parts[i].Mesh is null).Select(i => rig.Names[i]).ToList();
        foreach (var slot in HumanoidBones.Slots)
        {
            var found = byName[slot] >= 0 ? rig.Names[byName[slot]] : null;
            List<string> options = [found is null ? "Not found" : $"{found} (by name)", "None", .. candidates];
            var index = !model.BoneNames.TryGetValue(slot, out var set) ? 0 : set.Length == 0 ? 1 : candidates.IndexOf(set) is >= 0 and var at ? at + 2 : 0;
            var chosen = index;
            if (!gui.Dropdown($"{Spaced(slot)}##bone{reference}", ref chosen, options) || chosen == index) continue;
            var after = new Dictionary<string, string>(model.BoneNames);
            if (chosen == 0) after.Remove(slot);
            else after[slot] = chosen == 1 ? "" : options[chosen];
            Change($"Set {Spaced(slot)} Bone", after);
        }
        if (model.BoneNames.Count > 0 && gui.Button($"Find by Name Again##bones{reference}")) Change("Find Bones by Name", new Dictionary<string, string>());

        void Change(string name, IReadOnlyDictionary<string, string> after)
        {
            var before = model.BoneNames;
            void Use(IReadOnlyDictionary<string, string> names)
            {
                Models.SetBoneNames(model, names);
                var file = editor.Project.Root is { } root && !Path.IsPathRooted(reference) ? Path.Combine(root, reference) : reference;
                AssetDatabase.EditSettings(file, settings => Models.BoneSettings(settings, names));
            }
            editor.Undo.Execute(name, () => Use(after), () => Use(before));
        }
    }

    static string Spaced(string name) => string.Concat(name.Select((c, i) => i > 0 && char.IsUpper(c) ? " " + char.ToLowerInvariant(c) : c.ToString()));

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

        foreach (var layer in animator.LayerNames)
        {
            var weight = animator.GetLayerWeight(layer);
            gui.Meter($"{layer}: {animator.StateOf(layer) ?? "not playing"}", Math.Clamp(animator.TimeOf(layer), 0, 1), $"{animator.TimeOf(layer) * 100:0}%", weight > 0 ? TextTone.Accent : TextTone.Muted);
            if (gui.Slider($"{layer} weight##layer", ref weight, 0, 1)) animator.SetLayerWeight(layer, weight);
        }
        if (animator.Loaded is not { IsValid: true } controller || controller.Params.Count == 0) return;
        if (controller.States.FirstOrDefault(s => s.SecondParameter is not null && s.Name == animator.CurrentState)
            is { } plane) DrawPlane(gui, animator, plane);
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
