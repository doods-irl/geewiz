using System.Numerics;
using System.Runtime.CompilerServices;

namespace Geewiz.Editor.Builtins;

/// <summary>The Feedback's Inspector: Play, the effects one under another, and what is true of all of them.</summary>
public static class FeedbackInspector
{
    const string DragKind = "geewiz.feedback.effect";

    /// <summary>Every effect there is, as the Add menu groups them.</summary>
    public static readonly (string Group, Type Type)[] Kinds =
    [
        ("Object", typeof(SquashEffect)), ("Object", typeof(MoveEffect)), ("Object", typeof(TurnEffect)), ("Object", typeof(FlashEffect)), ("Object", typeof(BlinkEffect)), ("Object", typeof(MaterialEffect)),
        ("Camera", typeof(ShakeCameraEffect)), ("Camera", typeof(KickCameraEffect)), ("Camera", typeof(ZoomEffect)),
        ("Screen", typeof(FlashScreenEffect)), ("Screen", typeof(ScreenPulseEffect)),
        ("Time", typeof(FreezeEffect)), ("Time", typeof(SlowMotionEffect)), ("Time", typeof(WaitEffect)),
        ("World", typeof(ParticlesEffect)), ("World", typeof(LightEffect)), ("World", typeof(FloatingTextEffect)), ("World", typeof(SpawnEffect)),
        ("Sound and Touch", typeof(SoundEffect)), ("Sound and Touch", typeof(RumbleEffect)),
        ("Other", typeof(CallScriptEffect)), ("Other", typeof(PlayFeedbackEffect)),
    ];
    static readonly FlyoutItem[] AddItems = [.. Kinds.Select(k => new FlyoutItem(k.Group, ScriptTypes.DisplayName(k.Type)))];
    static readonly FeedbackPreset[] Presets = Enum.GetValues<FeedbackPreset>();

    static readonly Dictionary<Type, List<InspectorMember>> Members = [];
    static List<InspectorMember> MembersOf(Type type) => Members.TryGetValue(type, out var known) ? known : Members[type] = [.. ReflectionInspector.Members(type)];
    static readonly HashSet<string> Common = [nameof(FeedbackEffect.Enabled), nameof(FeedbackEffect.Delay), nameof(FeedbackEffect.Chance), nameof(FeedbackEffect.Repeat), nameof(FeedbackEffect.Interval)];

    [ComponentInspector(typeof(Feedback))]
    public static void Draw(Gui gui, IEditorContext editor, Feedback feedback, MemberEditor members)
    {
        var playing = editor.PlayMode.IsPlaying;
        using (gui.Disabled(feedback.Effects.Count == 0))
            if (gui.Button("Play##feedback")) { if (playing) feedback.Play(); else FeedbackPreview.Play(feedback); }
        gui.Tooltip(playing ? "Plays it in the running game" : "Shows it in the Scene view: what moves, stretches, colours or makes a sound. Press Play in the toolbar to see the camera, time and particles too");
        gui.SameLine();
        if (gui.Button("Stop##feedback")) { if (playing) feedback.Stop(); else FeedbackPreview.Stop(feedback); }
        gui.SameLine();
        gui.Text((playing ? feedback.IsPlaying : FeedbackPreview.IsPlaying(feedback)) ? "Playing" : $"{feedback.Duration:0.##} s", TextTone.Muted);

        void Change(string name, List<FeedbackEffect> after)
        {
            var before = feedback.Effects;
            editor.Undo.Execute(name, () => { feedback.Effects = after; editor.Scenes.MarkDirty(); }, () => { feedback.Effects = before; editor.Scenes.MarkDirty(); });
        }

        var add = -1;
        if (gui.FlyoutDropdown("##addeffect", "Add an Effect…", ref add, AddItems) && add >= 0)
            Change("Add Effect", [.. feedback.Effects, (FeedbackEffect)Activator.CreateInstance(Kinds[add].Type)!]);
        var set = 0;
        if (gui.Dropdown("##addset", ref set, ["Add a Ready-Made Set…", .. Presets.Select(p => ReflectionInspector.Pretty(p.ToString()))]) && set > 0)
            Change("Add Ready-Made Effects", [.. feedback.Effects, .. FeedbackPresets.Make(Presets[set - 1])]);
        if (feedback.Effects.Count == 0) gui.Text("Add effects, then call Play() from a script, or tick Play On Start.", TextTone.Muted);

        var effects = feedback.Effects;
        for (var i = 0; i < effects.Count; i++)
        {
            var (effect, index) = (effects[i], i);
            if (effect is null) continue;
            using var id = gui.Id(RuntimeHelpers.GetHashCode(effect));        // (it follows the effect when that is moved)
            var enabled = effect.Enabled;
            List<FeedbackEffect>? moved = null;
            var action = "";
            void MoveTo(int to)
            {
                moved = [.. effects];
                moved.RemoveAt(index);
                moved.Insert(Math.Clamp(to, 0, moved.Count), effect);
                action = "Move Effect";
            }
            var name = ScriptTypes.DisplayName(effect.GetType());
            var open = gui.Section($"{name}###effect", ref enabled, out var closed, defaultOpen: true, onHeader: () =>
            {
                gui.DragSource(DragKind, $"{RuntimeHelpers.GetHashCode(feedback)}:{index}", name);
                if (gui.DropTarget(DragKind, out var where) is { } payload && payload.Split(':') is [var owner, var from] && owner == RuntimeHelpers.GetHashCode(feedback).ToString() && int.TryParse(from, out var source) && source != index)
                {
                    moved = [.. effects];
                    var dragged = moved[source];
                    moved.RemoveAt(source);
                    moved.Insert(Math.Clamp(moved.IndexOf(effect) + (where == DropPlacement.After ? 1 : 0), 0, moved.Count), dragged);
                    action = "Move Effect";
                }
                if (!gui.ContextMenu("##effectmenu")) return;
                if (gui.MenuItem("Move Up", index > 0)) MoveTo(index - 1);
                if (gui.MenuItem("Move Down", index < effects.Count - 1)) MoveTo(index + 1);
                if (gui.MenuItem("Duplicate")) { moved = [.. effects]; moved.Insert(index + 1, effect.Copy()); action = "Duplicate Effect"; }
                if (gui.MenuItem("Remove")) { moved = [.. effects.Where(e => e != effect)]; action = "Remove Effect"; }
                gui.EndContextMenu();
            });
            if (enabled != effect.Enabled)
            {
                var to = enabled;
                editor.Undo.Execute(to ? "Turn Effect On" : "Turn Effect Off", () => { effect.Enabled = to; editor.Scenes.MarkDirty(); }, () => { effect.Enabled = !to; editor.Scenes.MarkDirty(); });
            }
            if (closed) { moved = [.. effects.Where(e => e != effect)]; action = "Remove Effect"; }
            if (moved is not null) { Change(action, moved); break; }
            if (!open) continue;
            using var indent = gui.Indent();
            DrawEffect(gui, editor, feedback, effect, members);
        }

        if (!gui.Section("All of It##feedback")) return;
        void Field(string name, float? min = null, float? max = null, string? tip = null)
        {
            members.Draw(gui, editor, feedback, MembersOf(typeof(Feedback)).First(m => m.Name == name), min: min, max: max);
            if (tip is not null) gui.Tooltip(tip);
        }
        Field(nameof(Feedback.Strength), 0, 3, "Multiplies how strong everything is");
        Field(nameof(Feedback.WhenPlaying), tip: "What another Play does before this one has ended");
        Field(nameof(Feedback.Cooldown), 0, 10, "Seconds before it can play again");
        Field(nameof(Feedback.PlayOnStart));
        Field(nameof(Feedback.Loop), tip: "Starts again each time it ends, until it is stopped");
        Field(nameof(Feedback.RealTime), tip: "Goes at real speed through slow motion and pauses: for menus");
    }

    static void DrawEffect(Gui gui, IEditorContext editor, Feedback feedback, FeedbackEffect effect, MemberEditor members)
    {
        if (!editor.PlayMode.IsPlaying && !effect.Previews) gui.Text("Shows in Play mode.", TextTone.Muted);
        if (effect is ScreenPulseEffect && feedback.Entity?.Scene?.Active<Volume>().Any(v => v.Enabled) == false)
        {
            gui.Callout("This needs a Volume in the scene.", TextTone.Warning);
            if (gui.Button("Add a Global Volume##pulse")) SceneCommands.CreateVolume(editor, global: true);
        }
        if (effect is RumbleEffect && !InputDevices.Gamepads.Any(p => p.CanRumble)) gui.Text("No gamepad that can shake is plugged in.", TextTone.Muted);
        if (effect.ActsOnObject)
        {
            var target = effect.TargetId is { } id ? feedback.Entity?.Scene?.Find(id) : null;
            var needs = effect is PlayFeedbackEffect ? "Feedback" : null;
            var slot = AssetSlots.Object(editor, target, needs is null ? null : e => e.Get<Feedback>() is not null && e != feedback.Entity, needs, needs is null ? "What it is played on" : null);
            var result = gui.Slot("Object##target", effect.TargetId is null ? null : target?.Name ?? "Missing", slot);
            void SetTarget(Guid? to)
            {
                var before = effect.TargetId;
                editor.Undo.Execute("Set Effect's Object", () => { effect.TargetId = to; editor.Scenes.MarkDirty(); }, () => { effect.TargetId = before; editor.Scenes.MarkDirty(); });
            }
            if (result.Chosen is { } chosen && Guid.TryParse(chosen, out var found)) SetTarget(found);
            else if (result.Cleared) SetTarget(null);
            if (result.Reveal && target is not null) editor.Selection.Select(target);
        }
        if (effect is SoundEffect sound)
        {
            ClipSlot(gui, editor, "Clip", sound.Clip, v => sound.Clip = v);
            for (var i = 0; i < sound.Others.Count; i++)
            {
                var at = i;
                ClipSlot(gui, editor, $"Or##{i}", sound.Others[i], v => sound.Others = v is null ? [.. sound.Others.Where((_, k) => k != at)] : [.. sound.Others.Select((o, k) => k == at ? v : o)], sound);
            }
            if (sound.Clip is { Length: > 0 } && gui.Button("Add Another to Choose From##sound"))
            {
                var before = sound.Others;
                editor.Undo.Execute("Add Sound", () => { sound.Others = [.. before, ""]; editor.Scenes.MarkDirty(); }, () => { sound.Others = before; editor.Scenes.MarkDirty(); });
            }
        }
        if (effect is SpawnEffect spawn)
        {
            var result = gui.Slot("Prefab", spawn.Prefab is { Length: > 0 } path ? Path.GetFileNameWithoutExtension(path) : null, AssetSlots.PrefabOrModel(editor, spawn.Prefab));
            if (result.Chosen is not null || result.Cleared)
            {
                var (before, after) = (spawn.Prefab, result.Chosen);
                editor.Undo.Execute("Set Prefab", () => { spawn.Prefab = after; editor.Scenes.MarkDirty(); }, () => { spawn.Prefab = before; editor.Scenes.MarkDirty(); });
            }
            if (result.Reveal) AssetSlots.Reveal(editor, spawn.Prefab);
        }
        foreach (var member in MembersOf(effect.GetType()))
            if (!Common.Contains(member.Name) && member.Name is not (nameof(SoundEffect.Clip) or nameof(SoundEffect.Others) or nameof(SpawnEffect.Prefab)))
                members.Draw(gui, editor, effect, member);

        if (effect is WaitEffect) return;
        var plain = effect is { Delay: 0, Chance: 100, Repeat: 1, Interval: 0 };
        if (!gui.TreeNode("When##when", defaultOpen: !plain)) return;
        void Timing(string name, float min, float max, string tip)
        {
            members.Draw(gui, editor, effect, MembersOf(effect.GetType()).First(m => m.Name == name), min: min, max: max);
            gui.Tooltip(tip);
        }
        Timing(nameof(FeedbackEffect.Delay), 0, 5, "Seconds before it starts");
        Timing(nameof(FeedbackEffect.Chance), 0, 100, "How often it happens at all, in percent");
        Timing(nameof(FeedbackEffect.Repeat), 1, 20, "How many times it goes, one after another");
        if (effect.Repeat > 1) Timing(nameof(FeedbackEffect.Interval), 0, 5, "Seconds between one time and the next");
        gui.TreePop();
    }

    static void ClipSlot(Gui gui, IEditorContext editor, string label, string? clip, Action<string?> set, SoundEffect? list = null)
    {
        var result = gui.Slot(label, string.IsNullOrEmpty(clip) ? null : Path.GetFileName(clip), AssetSlots.Clip(editor, clip));
        if (result.Reveal) AssetSlots.Reveal(editor, clip);
        if (result.Chosen is null && !result.Cleared) return;
        var after = result.Chosen;
        var others = list?.Others;
        editor.Undo.Execute("Set Sound", () => { set(after); editor.Scenes.MarkDirty(); }, () => { if (list is not null) list.Others = others!; else set(clip); editor.Scenes.MarkDirty(); });
    }
}

/// <summary>
/// Shows a Feedback in the Scene view while editing. What it changes is on only while the view's picture is made, so the scene itself is never touched and can't be saved with it on.
/// </summary>
public static class FeedbackPreview
{
    static FeedbackSystem? _system;
    static long _last = System.Diagnostics.Stopwatch.GetTimestamp();

    public static void Play(Feedback feedback)
    {
        if (feedback.Entity?.Scene is not { } scene) return;
        if (_system?.Scene != scene) _system = new FeedbackSystem(scene, preview: true);
        _system.Play(feedback, 1, null, null, null);
        _last = System.Diagnostics.Stopwatch.GetTimestamp();
    }

    public static void Stop(Feedback feedback) => _system?.Stop(feedback);
    public static bool IsPlaying(Feedback feedback) => _system?.IsPlaying(feedback) ?? false;

    public static void Tick(Scene scene, bool playing, float? seconds = null)
    {
        var now = System.Diagnostics.Stopwatch.GetTimestamp();
        var dt = seconds ?? Math.Min((float)System.Diagnostics.Stopwatch.GetElapsedTime(_last, now).TotalSeconds, 0.1f);
        _last = now;
        if (_system is null) return;
        if (playing || _system.Scene != scene) { _system.Clear(); _system = null; return; }
        _system.Tick(dt, dt);
    }

    /// <summary>Puts the effects on until it is disposed.</summary>
    public static IDisposable? Showing(Scene scene)
    {
        if (_system is not { Count: > 0 } system || system.Scene != scene) return null;
        system.Apply();
        return new Shown(system);
    }

    sealed class Shown(FeedbackSystem system) : IDisposable { public void Dispose() => system.Undo(); }
}
