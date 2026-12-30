using System.Numerics;
using Geewiz.Core;

namespace Geewiz.Editor.Builtins;

/// <summary>The Inspectors of cloth and spring bones.</summary>
public static class SoftInspectors
{
    static readonly Dictionary<string, InspectorMember> ClothMembers = MembersOf(typeof(Cloth)), SpringMembers = MembersOf(typeof(SpringBones)), ChainMembers = MembersOf(typeof(SpringChain));
    static Dictionary<string, InspectorMember> MembersOf(Type type) => ReflectionInspector.Members(type).ToDictionary(m => m.Name);

    [ComponentInspector(typeof(Cloth))]
    public static void Draw(Gui gui, IEditorContext editor, Cloth cloth, MemberEditor members)
    {
        void Field(string name, float? min = null, float? max = null, string? label = null, string? tip = null)
        {
            members.Draw(gui, editor, cloth, ClothMembers[name], label, min, max);
            if (tip is not null) gui.Tooltip(tip);
        }
        var entity = cloth.Entity;
        if (entity is not null && entity.Get<MeshRenderer>() is null)
        {
            gui.Callout("A Mesh Renderer draws the cloth, with its shader and colour.", TextTone.Warning);
            if (gui.Button("Add Mesh Renderer##cloth")) editor.Scenes.AddComponent(entity, new MeshRenderer { Shader = "PBR" });
        }
        if (cloth.Problem is { } problem) gui.Callout(problem, TextTone.Warning);

        if (gui.Section("Sheet##cloth"))
        {
            Field(nameof(Cloth.UseModel), tip: "The Mesh Renderer's model is the cloth, instead of a sheet made here");
            if (!cloth.UseModel)
            {
                Field(nameof(Cloth.Width), 0.05f, 20);
                Field(nameof(Cloth.Height), 0.05f, 20);
                Field(nameof(Cloth.BottomWidth), 0.1f, 4, tip: "How wide the bottom is, compared with the top");
                Field(nameof(Cloth.Wrap), 0, 360, tip: "Degrees it is wrapped round: 0 is flat, 70 a cape, 360 a skirt");
                Field(nameof(Cloth.Detail), 0.02f, 0.5f, tip: "The size of its squares in metres. Smaller makes finer folds and takes more time");
            }
            Field(nameof(Cloth.Thickness), 0.001f, 0.1f, tip: "How far it stays from what it touches, in metres");
            gui.Text($"{cloth.PointCount:N0} points, {cloth.HeldCount:N0} held", cloth.HeldCount == 0 ? TextTone.Warning : TextTone.Muted);
        }
        if (gui.Section("Held By##cloth"))
        {
            Field(nameof(Cloth.Hold), tip: "Which part stays where it is");
            if (cloth.Hold == ClothHold.Points && cloth.HoldPoints.Count == 0) gui.Text("Nothing holds it: it falls onto what is below.", TextTone.Muted);
            Field(nameof(Cloth.HoldPoints), label: "More Points", tip: "Balls inside which it is held as well, in the object's own space");
            var wearer = cloth.Wearer;
            if (wearer is not null)
            {
                BoneSlot(gui, editor, "Bone##cloth", wearer, cloth.Bone, "The object", v => cloth.Bone = v);
                gui.Tooltip("The bone of the character that the held part moves with");
                if (gui.Button("Fit as a Cape##cloth")) FitCape(editor, cloth, wearer.Entity!);
                gui.Tooltip("Sizes it for the character, puts it at the back of the shoulders and hangs it from the chest");
            }
            else gui.Text("To wear it, make it a child of a character.", TextTone.Muted);
        }
        if (gui.Section("Movement##cloth"))
        {
            Field(nameof(Cloth.Weight), 0.02f, 3, tip: "Kilograms a square metre: 0.05 silk, 0.25 cotton, 0.8 leather. The wind moves light cloth more");
            Field(nameof(Cloth.Stiffness), 0, 1, tip: "How much it resists folding");
            Field(nameof(Cloth.Damping), 0, 1);
            Field(nameof(Cloth.Gravity), 0, 3);
            Field(nameof(Cloth.Wind), 0, 3, tip: "How much of the scene's wind it feels (Environment, Wind)");
        }
        if (gui.Section("Touches##cloth"))
        {
            Field(nameof(Cloth.TouchBody), tip: "Stays outside the body of the character wearing it");
            Field(nameof(Cloth.TouchScene), tip: "Rests on box, sphere, capsule and cylinder colliders, and on terrain. Mesh colliders aren't felt");
            Field(nameof(Cloth.Friction), 0, 1);
            Field(nameof(Cloth.MoveDistance), 0, 500, tip: "Farther from the camera than this it stops moving (0: never)");
        }
    }

    static void FitCape(IEditorContext editor, Cloth cloth, Entity character)
    {
        var transform = cloth.Entity!.Transform;
        var before = (cloth.Hold, cloth.UseModel, cloth.Bone, cloth.Width, cloth.Height, cloth.BottomWidth, cloth.Wrap, cloth.Detail, cloth.Thickness, cloth.Weight, cloth.Wind, transform.Position, transform.Rotation);
        if (!cloth.FitAsCape(character))
        {
            Log.Warning($"The body of \"{character.Name}\" wasn't recognised from its bones, so the cape can't be fitted to it.");
            return;
        }
        editor.Undo.Execute("Fit as a Cape", () => { cloth.FitAsCape(character); editor.Scenes.MarkDirty(); }, () =>
        {
            (cloth.Hold, cloth.UseModel, cloth.Bone, cloth.Width, cloth.Height, cloth.BottomWidth, cloth.Wrap, cloth.Detail, cloth.Thickness, cloth.Weight, cloth.Wind, transform.Position, transform.Rotation) = before;
            editor.Scenes.MarkDirty();
        });
    }

    [ComponentInspector(typeof(SpringBones))]
    public static void Draw(Gui gui, IEditorContext editor, SpringBones springs, MemberEditor members)
    {
        void Field(string name, float? min = null, float? max = null, string? tip = null)
        {
            members.Draw(gui, editor, springs, SpringMembers[name], min: min, max: max);
            if (tip is not null) gui.Tooltip(tip);
        }
        var animator = springs.Entity?.Get<Animator>();
        if (animator is null)
        {
            gui.Callout("Spring bones move the skeleton an Animator poses.", TextTone.Warning);
            if (springs.Entity is { } entity && gui.Button("Add Animator##springs")) editor.Scenes.AddComponent(entity, new Animator());
        }
        var model = ModelOf(animator);
        void Change(string name, List<SpringChain> after)
        {
            var before = springs.Chains;
            editor.Undo.Execute(name, () => { springs.Chains = after; editor.Scenes.MarkDirty(); }, () => { springs.Chains = before; editor.Scenes.MarkDirty(); });
        }
        for (var i = 0; i < springs.Chains.Count; i++)
        {
            var chain = springs.Chains[i];
            void Part(string name, float? min = null, float? max = null, string? tip = null)
            {
                members.Draw(gui, editor, chain, ChainMembers[name], $"{ReflectionInspector.Pretty(name)}##chain{i}", min, max);
                if (tip is not null) gui.Tooltip(tip);
            }
            var open = gui.Section($"{(chain.Bone.Length > 0 ? chain.Bone : "Choose a bone")}###chain{i}", out var closed);
            if (closed)
            {
                Change("Remove Spring Bone", [.. springs.Chains.Where(c => c != chain)]);
                break;
            }
            if (!open) continue;
            using var indent = gui.Indent();
            if (animator is not null) BoneSlot(gui, editor, $"Bone##chain{i}", animator, chain.Bone, "Choose a bone", v => chain.Bone = v ?? "");
            else Part(nameof(SpringChain.Bone));
            gui.Tooltip("This bone and all those below it swing");
            Part(nameof(SpringChain.Springiness), 0.1f, 15, "Swings a second: 1 is a heavy rope, 3 hair, 8 a stiff ear");
            Part(nameof(SpringChain.Damping), 0, 1.5f, "How soon a swing dies away: 0 keeps swinging, 1 returns without swinging past");
            Part(nameof(SpringChain.Gravity), 0, 3);
            Part(nameof(SpringChain.KeepShape), tip: "It was modelled already hanging, so gravity only pulls once it is tipped over. Off: it droops from the shape it was made in");
            Part(nameof(SpringChain.Wind), 0, 3, "How much of the scene's wind it feels");
            Part(nameof(SpringChain.MaxBend), 0, 180, "The most each bone may turn from its shape, in degrees");
            Part(nameof(SpringChain.Radius), 0, 0.3f, "How thick it is where it touches the body, in metres");
        }
        if (gui.Button("Add Bone##springs")) Change("Add Spring Bone", [.. springs.Chains, new SpringChain()]);
        if (model is not null)
        {
            gui.SameLine();
            if (gui.Button("Find Hair and Tails##springs"))
            {
                var had = springs.Chains.Select(c => c.Bone).ToHashSet();
                var found = SpringBones.Suggest(ModelRig.Of(model)).Where(b => !had.Contains(b)).ToList();
                if (found.Count > 0) Change("Find Spring Bones", [.. springs.Chains.Where(c => c.Bone.Length > 0), .. found.Select(b => new SpringChain { Bone = b })]);
                else Log.Info("No more bones here have names like hair, tail, ear or strap: use Add Bone to choose one.");
            }
            gui.Tooltip("Adds the bones whose names say they are hair, tails, ears, straps and the like");
        }
        if (gui.Section("All of Them##springs"))
        {
            Field(nameof(SpringBones.Weight), 0, 1, "How much of the swing shows");
            Field(nameof(SpringBones.TouchBody), tip: "Stay outside the character's own body");
            Field(nameof(SpringBones.TouchScene), tip: "Stay outside box, sphere, capsule and cylinder colliders near by");
            Field(nameof(SpringBones.Inertia), 0, 1, "How much of the object's own movement they feel: lower it for a rider in a fast vehicle");
            Field(nameof(SpringBones.SwingDistance), 0, 500, "Farther from the camera than this they follow the animation (0: they always swing)");
        }
        if (!editor.PlayMode.IsPlaying) gui.Text("They swing while the game plays.", TextTone.Muted);
    }

    static Model? ModelOf(Animator? animator) => animator?.Entity?.Get<MeshRenderer>()?.Model is { Length: > 0 } path ? Models.Load(path) : null;

    /// <summary>A dropdown of a character's bones, as one undo step.</summary>
    static void BoneSlot(Gui gui, IEditorContext editor, string label, Animator animator, string? bone, string none, Action<string?> set)
    {
        if (ModelOf(animator) is not { } model) { gui.Text("The character has no model, so there are no bones to choose.", TextTone.Muted); return; }
        var rig = ModelRig.Of(model);
        List<string> options = [none, .. Enumerable.Range(0, rig.Count).Where(i => model.Skins.Count == 0 || model.Parts[i].Mesh is null).Select(i => rig.Names[i]).Distinct()];
        if (!string.IsNullOrEmpty(bone) && !options.Contains(bone)) options.Add(bone);
        var index = string.IsNullOrEmpty(bone) ? 0 : options.IndexOf(bone);
        var chosen = index;
        if (!gui.Dropdown(label, ref chosen, options) || chosen == index) return;
        var after = chosen == 0 ? null : options[chosen];
        editor.Undo.Execute("Choose Bone", () => { set(after); editor.Scenes.MarkDirty(); }, () => { set(bone); editor.Scenes.MarkDirty(); });
    }
}

/// <summary>Lets the selected objects' cloth hang and blow in the Scene view while you edit (not in Play mode, where the game runs it). Deselected, it goes back to how it was made.</summary>
public static class ClothPreview
{
    static readonly HashSet<Cloth> Showing = new(ReferenceEqualityComparer.Instance);
    static long _last = System.Diagnostics.Stopwatch.GetTimestamp();

    public static void Tick(IEnumerable<Entity> selected, bool playing, float? seconds = null)
    {
        var now = System.Diagnostics.Stopwatch.GetTimestamp();
        var dt = seconds ?? Math.Min((float)System.Diagnostics.Stopwatch.GetElapsedTime(_last, now).TotalSeconds, 0.1f);
        _last = now;
        List<Cloth> wanted = playing ? [] : [.. selected.SelectMany(e => e.SelfAndDescendants()).Distinct().Where(e => e.IsActiveInHierarchy()).Select(e => e.Get<Cloth>()).OfType<Cloth>().Where(c => c.Enabled)];
        foreach (var gone in Showing.Where(c => !wanted.Contains(c)).ToList())
        {
            if (!playing) gone.Clear();
            Showing.Remove(gone);
        }
        foreach (var cloth in wanted) Showing.Add(cloth);
        if (wanted.Count > 0) Cloth.Step(wanted, null, dt);
    }
}
