using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Geewiz.Core;

namespace Geewiz;

/// <summary>What happens when a player picks a key that already does something else.</summary>
public enum ClashRule
{
    /// <summary>The other action gets the key this one had, so nothing is left without one.</summary>
    Swap,
    /// <summary>The other action loses it.</summary>
    Take,
    /// <summary>Nothing changes: the player is told what the key does.</summary>
    Refuse,
    /// <summary>Both do it.</summary>
    Allow,
}

/// <summary>One place in an action's bindings a player can change: <paramref name="Part"/> is -1 for a whole binding, else which key of an axis (0 minus, 1 plus) or a direction (0 up, 1 down, 2 left, 3 right).</summary>
public readonly record struct BindingSlot(string Action, InputDevice Device, int Part = -1, int Which = 0);

/// <summary>How picking a key went: whether it was <paramref name="Bound"/>, what to, and the other action it <paramref name="Clashed"/> with (empty: none), with words for the player.</summary>
public readonly record struct BindResult(bool Bound, string Control, string Clashed, string Message);

/// <summary>
/// The controls as the player likes them: their keys and buttons, how fast the camera turns, how much a gamepad shakes. Kept apart from the project's own actions (Project Settings &gt;
/// Input), saved beside the game's saved games as Controls.json, and read when the game starts. <see cref="Input"/> follows them by itself.
/// </summary>
public static class Controls
{
    /// <summary>In place of a control: nothing.</summary>
    public const string None = "None", GamepadNone = "Gamepad None";

    sealed class Kept
    {
        public Dictionary<string, List<string>> Bindings { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, bool> Toggles { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public float MouseSensitivity { get; set; } = 1;
        public float StickSensitivity { get; set; } = 1;
        public bool InvertLook { get; set; }
        public float Vibration { get; set; } = 1;
    }

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    // Per thread, like Input.
    [ThreadStatic] static Kept? _kept;
    [ThreadStatic] static Dictionary<string, InputAction>? _changed;
    [ThreadStatic] static bool _unsaved;
    [ThreadStatic] static float _quiet;
    [ThreadStatic] static int _version;

    static Kept Mine => _kept ??= new();

    /// <summary>Goes up whenever anything here changes.</summary>
    public static int Version => _version;

    static void Touch()
    {
        _version++;
        (_unsaved, _quiet, _changed) = (true, 0, null);
    }

    // ---------------------------------------------------------------- how it feels

    /// <summary>How far the mouse turns the camera, as a multiple: for direction actions that use mouse movement ("Look").</summary>
    public static float MouseSensitivity { get => Mine.MouseSensitivity; set => Set(value, 0.05f, 10, Mine.MouseSensitivity, v => Mine.MouseSensitivity = v); }

    /// <summary>The same for the stick that does what the mouse does.</summary>
    public static float StickSensitivity { get => Mine.StickSensitivity; set => Set(value, 0.05f, 10, Mine.StickSensitivity, v => Mine.StickSensitivity = v); }

    /// <summary>Pushing up looks down.</summary>
    public static bool InvertLook { get => Mine.InvertLook; set { if (Mine.InvertLook != value) { Mine.InvertLook = value; Touch(); } } }

    /// <summary>How hard gamepads shake, 0 (never) to 1.</summary>
    public static float Vibration { get => Mine.Vibration; set => Set(value, 0, 1, Mine.Vibration, v => Mine.Vibration = v); }

    static void Set(float value, float min, float max, float now, Action<float> set)
    {
        if (!float.IsFinite(value) || (value = Math.Clamp(value, min, max)) == now) return;
        set(value);
        Touch();
    }

    /// <summary>Whether an action stays on after one press until the next (crouching, aiming), instead of only while held. The player's choice, else the project's.</summary>
    public static bool IsToggle(string action) => Input.Settings.Find(action) is { } a && (Mine.Toggles.TryGetValue(a.Name, out var on) ? on : a.Toggle);

    public static void SetToggle(string action, bool on)
    {
        if (Input.Settings.Find(action) is not { } a || IsToggle(action) == on) return;
        if (on == a.Toggle) Mine.Toggles.Remove(a.Name); else Mine.Toggles[a.Name] = on;
        Touch();
    }

    // ---------------------------------------------------------------- bindings

    /// <summary>An action with the player's keys in it.</summary>
    internal static InputAction Of(InputAction project)
    {
        if (_kept is not { } mine || mine.Bindings.Count == 0 && mine.Toggles.Count == 0) return project;
        var bound = mine.Bindings.TryGetValue(project.Name, out var bindings);
        var toggled = mine.Toggles.TryGetValue(project.Name, out var toggle);
        if (!bound && !toggled) return project;
        if (!(_changed ??= new(StringComparer.OrdinalIgnoreCase)).TryGetValue(project.Name, out var action)) _changed[project.Name] = action = new InputAction();
        (action.Name, action.Type, action.Group, action.CanRebind) = (project.Name, project.Type, project.Group, project.CanRebind);
        (action.Bindings, action.Toggle) = (bound ? bindings! : project.Bindings, toggled ? toggle : project.Toggle);
        return action;
    }

    static InputAction? Find(string action) => Input.Settings.Find(action) is { } found ? Of(found) : null;

    static bool OnPad(string binding) => binding.StartsWith("Gamepad ", StringComparison.Ordinal);
    static bool IsNone(string control) => control is None or GamepadNone or "";

    /// <summary>Which of an action's bindings a slot is, or -1 when it has no such one yet.</summary>
    static int IndexOf(InputAction action, BindingSlot slot)
    {
        var left = slot.Which;
        for (var i = 0; i < action.Bindings.Count; i++)
            if (OnPad(action.Bindings[i]) == (slot.Device == InputDevice.Gamepad) && left-- == 0) return i;
        return -1;
    }

    /// <summary>What a slot has now ("Space", "Shift+F", "Gamepad A"), or empty for nothing.</summary>
    public static string Get(BindingSlot slot)
    {
        if (Find(slot.Action) is not { } action || IndexOf(action, slot) is not (>= 0 and var index)) return "";
        var binding = action.Bindings[index];
        var parts = binding.Split('|');
        var control = slot.Part < 0 ? parts.All(IsNone) ? "" : binding : parts.Length == 1 ? binding : slot.Part < parts.Length ? parts[slot.Part] : "";
        return IsNone(control) ? "" : control;
    }

    /// <summary>What a slot has now as the player knows it: "Left Mouse", "Cross". Empty for nothing.</summary>
    public static string Label(BindingSlot slot) => Input.Label(Get(slot));

    /// <summary>Whether a player can put another control there: not where the mouse's movement is, nor in an action the project keeps to itself.</summary>
    public static bool CanChange(BindingSlot slot)
    {
        if (Find(slot.Action) is not { CanRebind: true } action) return false;
        var now = Get(slot);
        if (now.Contains('|')) return false;                                                   // four keys at once: a slot for each
        if (InputControls.KindOf(InputControls.Last(now)) == InputControlKind.Stick && now.Length > 0) return OnPad(now) && (action.Type == InputActionType.Vector);
        return action.Type != InputActionType.Vector || slot.Part >= 0 || slot.Device == InputDevice.Gamepad;
    }

    /// <summary>Whether a control makes sense in a slot.</summary>
    static bool Fits(InputAction action, BindingSlot slot, string control)
    {
        if (IsNone(control)) return true;
        if (OnPad(control) != (slot.Device == InputDevice.Gamepad)) return false;
        var kind = InputControls.KindOf(InputControls.Last(control));
        if (WantsStick(action, slot)) return kind == InputControlKind.Stick;
        if (kind == InputControlKind.Stick) return false;
        // (A trigger is a button to most games; a stick's sideways half and the wheel's turning only suit an axis.)
        if (action.Type == InputActionType.Axis && slot.Part < 0) return kind == InputControlKind.Axis || Get(slot) is { Length: > 0 } now && InputControls.KindOf(InputControls.Last(now)) == InputControlKind.Button;
        return kind == InputControlKind.Button || control is InputControls.LeftTrigger or InputControls.RightTrigger;
    }

    static bool WantsStick(InputAction action, BindingSlot slot)
    {
        if (action.Type != InputActionType.Vector) return false;
        var index = IndexOf(action, slot);
        return index < 0 ? slot.Part < 0 : !action.Bindings[index].Contains('|');
    }

    /// <summary>The other places a control is used where it would matter: in the same group of actions, or one that is always on.</summary>
    public static IReadOnlyList<BindingSlot> Clashes(BindingSlot slot, string control)
    {
        var found = new List<BindingSlot>();
        if (IsNone(control) || Input.Settings.Find(slot.Action) is not { } mine) return found;
        foreach (var project in Input.Settings.Actions)
        {
            var action = Of(project);
            if (!Together(mine.Group, action.Group)) continue;
            int keys = 0, pads = 0;
            foreach (var binding in action.Bindings)
            {
                var pad = OnPad(binding);
                var which = pad ? pads++ : keys++;
                var parts = binding.Split('|');
                for (var p = 0; p < parts.Length; p++)
                {
                    var other = new BindingSlot(action.Name, pad ? InputDevice.Gamepad : InputDevice.KeyboardMouse, parts.Length == 1 ? -1 : p, which);
                    if (!Same(other, slot, action) && InputControls.Overlap(parts[p], control)) found.Add(other);
                }
            }
        }
        return found;
    }

    static bool Same(BindingSlot other, BindingSlot slot, InputAction action) => string.Equals(other.Action, slot.Action, StringComparison.OrdinalIgnoreCase) && other.Device == slot.Device
        && other.Which == slot.Which && (other.Part == slot.Part || other.Part < 0 && IndexOf(action, slot) >= 0);

    /// <summary>Two groups can be on at once unless they are different ones. (No group: always on.)</summary>
    static bool Together(string a, string b) => a.Length == 0 || b.Length == 0 || string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>Puts a control in a slot (<see cref="None"/> or empty: nothing). Says how it went, and what became of an action that had it.</summary>
    public static BindResult Bind(BindingSlot slot, string control, ClashRule rule = ClashRule.Swap)
    {
        if (Find(slot.Action) is not { } action) return new(false, control, "", $"There is no action called {slot.Action}.");
        if (IsNone(control)) { Put(slot, ""); return new(true, "", "", $"{Name(slot)} has nothing now."); }
        if (!control.Split('+').All(InputControls.Exists) || !Fits(action, slot, control)) return new(false, control, "", $"{Input.Label(control)} can't be used for {Name(slot)}.");
        if (!CanChange(slot)) return new(false, control, "", $"{Name(slot)} can't be changed.");

        var label = Input.Label(control);
        var clashes = rule == ClashRule.Allow ? [] : Clashes(slot, control);
        if (clashes.Count == 0) { Put(slot, control); return new(true, control, "", $"{Name(slot)} is {label}."); }
        var names = string.Join(" and ", clashes.Select(Name).Distinct());
        if (rule == ClashRule.Refuse || clashes.Any(c => Find(c.Action) is not { CanRebind: true })) return new(false, control, clashes[0].Action, $"{label} is already {names}.");

        var had = Get(slot);
        Put(slot, control);
        var given = false;
        foreach (var other in clashes)
        {
            var swap = rule == ClashRule.Swap && !given && had.Length > 0 && Find(other.Action) is { } its && Fits(its, other, had);
            Put(other, swap ? had : "");
            given |= swap;
        }
        return new(true, control, clashes[0].Action, given ? $"{Name(slot)} is {label}. {Name(clashes[0])} is {Input.Label(had)} now." : $"{Name(slot)} is {label}. {names} has nothing now.");
    }

    /// <summary>Leaves a slot with nothing.</summary>
    public static void Clear(BindingSlot slot) { if (CanChange(slot)) Put(slot, ""); }

    static void Put(BindingSlot slot, string control)
    {
        if (Input.Settings.Find(slot.Action) is not { } project) return;
        var action = Of(project);
        var bindings = Mine.Bindings.TryGetValue(project.Name, out var own) ? own : [.. project.Bindings];
        var pad = slot.Device == InputDevice.Gamepad;
        var none = pad ? GamepadNone : None;
        if (control.Length == 0) control = none;
        var index = IndexOf(action, slot);
        while (index < 0)
        {
            bindings.Add(slot.Part < 0 ? none : string.Join('|', Enumerable.Repeat(none, action.Type == InputActionType.Vector ? 4 : 2)));
            Mine.Bindings[project.Name] = bindings;
            index = IndexOf(new InputAction { Bindings = bindings }, slot);
        }
        var parts = bindings[index].Split('|');
        if (slot.Part >= 0 && parts.Length > 1) parts[Math.Min(slot.Part, parts.Length - 1)] = control; else parts = [control];
        bindings[index] = string.Join('|', parts);
        // Back to how the project has it: nothing of the player's to keep.
        if (bindings.SequenceEqual(project.Bindings)) Mine.Bindings.Remove(project.Name); else Mine.Bindings[project.Name] = bindings;
        Touch();
    }

    /// <summary>What a slot is for: "Jump", "Move Up", "Zoom +".</summary>
    public static string Name(BindingSlot slot)
    {
        if (Input.Settings.Find(slot.Action) is not { } action || slot.Part < 0) return slot.Action;
        return action.Type == InputActionType.Vector ? $"{action.Name} {new[] { "Up", "Down", "Left", "Right" }[Math.Clamp(slot.Part, 0, 3)]}" : $"{action.Name} {(slot.Part == 0 ? "−" : "+")}";
    }

    /// <summary>Whether the player changed this action's keys.</summary>
    public static bool IsChanged(string action) => Mine.Bindings.ContainsKey(action);

    /// <summary>One action back to the project's own keys.</summary>
    public static void Reset(string action)
    {
        if (Mine.Bindings.Remove(action) | Mine.Toggles.Remove(action)) Touch();
    }

    /// <summary>Every key back to the project's own (not the sensitivities).</summary>
    public static void ResetBindings()
    {
        Cancel();
        if (Mine.Bindings.Count + Mine.Toggles.Count == 0) return;
        Mine.Bindings.Clear();
        Mine.Toggles.Clear();
        Touch();
    }

    /// <summary>Everything back to how the project has it.</summary>
    public static void ResetAll()
    {
        Cancel();
        _kept = new();
        Touch();
    }

    // ---------------------------------------------------------------- waiting for a key

    sealed class Waiting
    {
        public BindingSlot Slot;
        public ClashRule Rule;
        public float Until, Now;
        public Action<BindResult>? Done;
        public ControlEar Ear = null!;
        public bool TakesEscape;
    }

    [ThreadStatic] static Waiting? _waiting;
    [ThreadStatic] static HashSet<string>? _ours;   // still held from when it was picked: not the game's until let go

    /// <summary>Waiting for the player to press something. The game sees no input meanwhile.</summary>
    public static bool IsListening => _waiting is not null;

    /// <summary>Waiting, or the mouse button that was just picked is still down: it doesn't click what is under it.</summary>
    internal static bool HasTheMouse => IsListening || _ours?.Contains(InputControls.MouseLeft) == true;

    /// <summary>What it waits for.</summary>
    public static BindingSlot? ListeningFor => _waiting?.Slot;

    /// <summary>Whether Escape gives up, rather than being a key that can be picked (for the action it was made for).</summary>
    internal static bool EscapeCancels => _waiting is { TakesEscape: false };

    /// <summary>Seconds until it gives up.</summary>
    public static float ListeningLeft => _waiting is { } w ? MathF.Max(0, w.Until - w.Now) : 0;

    /// <summary>The last thing that happened, in words for the player ("Jump is F. Interact is Space now.").</summary>
    public static string Message => _message ?? "";
    [ThreadStatic] static string? _message;

    /// <summary>
    /// "Press a key…": the next control that suits <paramref name="slot"/> goes in it. Escape (or B, when it waits for a key) gives up, and so does waiting <paramref name="seconds"/>.
    /// </summary>
    /// <param name="combinations">Also takes two at once, such as Shift+F.</param>
    /// <param name="done">Called with how it went (not when it is given up).</param>
    public static bool Listen(BindingSlot slot, ClashRule rule = ClashRule.Swap, bool combinations = false, float seconds = 8, Action<BindResult>? done = null)
    {
        if (!CanChange(slot)) { _message = $"{Name(slot)} can't be changed."; return false; }
        var action = Input.Settings.Find(slot.Action)!;
        _message = "";
        _waiting = new Waiting
        {
            Slot = slot, Rule = rule, Until = seconds, Done = done, Ear = new ControlEar(combinations, c => Fits(Of(action), slot, c)),
            TakesEscape = slot.Device == InputDevice.KeyboardMouse && action.Bindings.Any(b => b == nameof(Key.Escape)),
        };
        return true;
    }

    /// <summary>Stops waiting; nothing changes.</summary>
    public static void Cancel() => _waiting = null;

    /// <summary>Once a frame, before the game sees the frame: hears what is pressed while waiting, and keeps it from the game.</summary>
    internal static void Hear(InputFrame frame, float seconds)
    {
        if (_waiting is { } waiting)
        {
            waiting.Now += seconds;
            var control = waiting.Ear.Hear(frame);
            var escape = waiting.Ear.IsNew(nameof(Key.Escape)) && !waiting.TakesEscape || waiting.Slot.Device == InputDevice.KeyboardMouse && waiting.Ear.IsNew("Gamepad B");
            if (escape || waiting.Now >= waiting.Until) Cancel();
            else if (control is not null)
            {
                Cancel();
                var result = Bind(waiting.Slot, control, waiting.Rule);
                _message = result.Message;
                if (result.Bound) _version++;
                try { waiting.Done?.Invoke(result); }
                catch (Exception e) { Log.Error($"After binding {control}: {e}"); }
            }
            _ours = frame.DownNow();
            frame.Silence(null);
            return;
        }
        if (_ours is not { Count: > 0 } ours) return;
        ours.IntersectWith(frame.DownNow());
        frame.Silence(ours);
    }

    // ---------------------------------------------------------------- keeping it

    /// <summary>Where it is kept.</summary>
    public static string File => Path.Combine(SavedGame.Folder, "Controls.json");

    internal static void Tick(float seconds)
    {
        if (_unsaved && (_quiet += seconds) > 0.5f) Save();     // not at every step of a slider
    }

    /// <summary>Writes the player's controls to disk. It happens by itself soon after a change.</summary>
    public static void Save()
    {
        _unsaved = false;
        try
        {
            Directory.CreateDirectory(SavedGame.Folder);
            var temporary = File + ".tmp";
            System.IO.File.WriteAllText(temporary, JsonSerializer.Serialize(Mine, Json));
            System.IO.File.Move(temporary, File, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Warning($"The controls couldn't be saved: {e.Message}"); }
    }

    /// <summary>Reads them again: a game does it as it starts.</summary>
    public static void Load()
    {
        Forget();
        try
        {
            if (!System.IO.File.Exists(File) || JsonSerializer.Deserialize<Kept>(System.IO.File.ReadAllText(File), Json) is not { } read) return;
            var kept = new Kept { InvertLook = read.InvertLook };
            foreach (var (action, bindings) in read.Bindings ?? [])
                if (bindings is not null) kept.Bindings[action] = [.. bindings.Where(b => b is not null)];
            foreach (var (action, on) in read.Toggles ?? []) kept.Toggles[action] = on;
            static float Safe(float v, float min, float max) => float.IsFinite(v) ? Math.Clamp(v, min, max) : 1;
            (kept.MouseSensitivity, kept.StickSensitivity, kept.Vibration) = (Safe(read.MouseSensitivity, 0.05f, 10), Safe(read.StickSensitivity, 0.05f, 10), Safe(read.Vibration, 0, 1));
            _kept = kept;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { Log.Warning($"The player's controls couldn't be read ({e.Message}); using the project's."); }
    }

    internal static void Finish()
    {
        if (_unsaved) Save();
        Forget();
    }

    internal static void Forget()
    {
        (_kept, _changed, _waiting, _ours, _unsaved, _message) = (null, null, null, null, false, null);
        _version++;
    }
}

/// <summary>Listens for the next control somebody presses, on its own or (if wanted) held together with Shift, Control, Alt or a gamepad's shoulder.</summary>
public sealed class ControlEar(bool combinations, Func<string, bool>? takes = null)
{
    HashSet<string>? _before;
    HashSet<string> _new = [];
    string? _holding;

    /// <summary>Whether a control went down in the last frame heard.</summary>
    public bool IsNew(string control) => _new.Contains(control);

    /// <summary>What was picked in this frame, or null. What is already held when it starts doesn't count.</summary>
    public string? Hear(InputFrame frame)
    {
        var down = frame.DownNow();
        if (_before is null) { _before = down; return null; }
        _new = [.. down.Where(c => !_before.Contains(c))];
        _before = down;

        // The names of one key ("Shift" and "LeftShift") both go down: the wider one comes first.
        var pressed = down.Where(_new.Contains).Where(c => takes?.Invoke(c) != false).OrderBy(c => InputControls.IsOneSide(c) ? 1 : 0).ToList();
        if (!combinations) return pressed.FirstOrDefault();
        if (pressed.FirstOrDefault(c => !InputControls.IsModifier(c)) is { } control)
        {
            var with = down.Where(c => c != control && InputControls.IsModifier(c) && !InputControls.IsOneSide(c) && c.StartsWith("Gamepad ", StringComparison.Ordinal) == control.StartsWith("Gamepad ", StringComparison.Ordinal));
            return string.Join('+', with.Append(control));
        }
        if (_holding is { } alone && !down.Contains(alone)) return alone;      // let go with nothing else pressed: it is the key
        _holding ??= pressed.FirstOrDefault();
        return null;
    }
}
