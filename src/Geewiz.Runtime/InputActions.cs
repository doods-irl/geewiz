using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>What an action gives scripts: a button (pressed or not), an axis (−1..1) or a direction (a 2D vector).</summary>
public enum InputActionType { Button, Axis, Vector }

/// <summary>What a single control gives: a button, a 1D value (a trigger, a stick's X, the scroll wheel) or a 2D one (a stick, mouse movement).</summary>
public enum InputControlKind { Button, Axis, Stick }

/// <summary>
/// A named thing the player does ("Jump", "Move"), bound to any number of controls. Scripts ask for the
/// action, so the same code works with keyboard, mouse and gamepad, and players' bindings can change.
/// </summary>
public sealed class InputAction
{
    public string Name { get; set; } = "New Action";
    public InputActionType Type { get; set; } = InputActionType.Button;

    /// <summary>
    /// Each binding is a control name ("Space", "Mouse Left", "Gamepad A", "Gamepad Left Stick"), or keys
    /// combined with "|": two for an axis ("S|W": negative then positive), four for a vector ("W|S|A|D":
    /// up, down, left, right). "+" holds one with another: "Shift+F", "Gamepad Left Bumper+Gamepad A"; then F
    /// alone doesn't also count. Any binding can drive the action; the strongest wins.
    /// </summary>
    public List<string> Bindings { get; set; } = [];

    /// <summary>
    /// What it belongs to ("On Foot", "Driving"); empty: always on. A game switches a whole group with <see cref="Input.EnableGroup"/>, the same key can do different things in different
    /// groups, and a controls menu puts each under its own heading.
    /// </summary>
    public string Group { get; set; } = "";

    /// <summary>For a button: one press switches it on and the next off, instead of holding it. A player can choose for themselves (<see cref="Controls.SetToggle"/>).</summary>
    public bool Toggle { get; set; }

    /// <summary>Whether a player may put it on other keys. Off for what must always be there.</summary>
    public bool CanRebind { get; set; } = true;
}

/// <summary>A project's input actions, saved in ProjectSettings/Input.json and edited in Project Settings.</summary>
public sealed class InputSettings
{
    public const string File = "ProjectSettings/Input.json";

    public List<InputAction> Actions { get; set; } = Defaults();

    /// <summary>How far a stick has to move (0..1) before it counts; past it the value starts again from 0.</summary>
    public float StickDeadZone { get; set; } = 0.15f;

    /// <summary>How far a stick has to move (0..1) to count as pushed all the way: less than 1 for sticks that don't quite reach their edge.</summary>
    public float StickEdge { get; set; } = 1;

    /// <summary>Two presses within this many seconds are a double tap.</summary>
    public float DoubleTapSeconds { get; set; } = 0.3f;

    /// <summary>How a stick answers: 1 evenly; 2 gently near the middle, for careful aiming.</summary>
    public float StickCurve { get; set; } = 1;

    /// <summary>
    /// The left mouse button acts as a finger, for <see cref="Input.Touches"/> and <see cref="Gestures"/> (so touch controls work and can be tried on a
    /// desktop). In the Game view, Alt adds a second finger mirrored about the middle (pinch and twist), and Alt+Shift one beside it (two-finger drag).
    /// </summary>
    public bool MouseAsTouch { get; set; } = true;

    /// <summary>Moving, looking, jumping, sprinting, crouching, firing, interacting and pausing, on keyboard, mouse and gamepad.</summary>
    public static List<InputAction> Defaults() =>
    [
        new() { Name = "Move", Type = InputActionType.Vector, Bindings = ["W|S|A|D", "Up|Down|Left|Right", "Gamepad Left Stick"] },
        new() { Name = "Look", Type = InputActionType.Vector, Bindings = ["Mouse Delta", "Gamepad Right Stick"] },
        new() { Name = "Jump", Type = InputActionType.Button, Bindings = ["Space", "Gamepad A"] },
        new() { Name = "Sprint", Type = InputActionType.Button, Bindings = ["Shift", "Gamepad Left Stick Press"] },
        new() { Name = "Crouch", Type = InputActionType.Button, Bindings = ["C", "Gamepad B"] },
        new() { Name = "Fire", Type = InputActionType.Button, Bindings = ["Mouse Left", "Gamepad Right Trigger"] },
        new() { Name = "Interact", Type = InputActionType.Button, Bindings = ["E", "Gamepad X"] },
        new() { Name = "Pause", Type = InputActionType.Button, Bindings = ["Escape", "Gamepad Start"] },
    ];

    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };

    public static InputSettings Load(string? projectRoot)
    {
        if (projectRoot is null) return new InputSettings();
        var path = Path.Combine(projectRoot, File);
        try
        {
            return System.IO.File.Exists(path) ? JsonSerializer.Deserialize<InputSettings>(System.IO.File.ReadAllText(path), Json) ?? new() : new();
        }
        catch (Exception e) when (e is JsonException or IOException)
        {
            Core.Log.Warning($"Couldn't read {File} ({e.Message}); using the default input actions.");
            return new InputSettings();
        }
    }

    public void Save(string projectRoot)
    {
        var path = Path.Combine(projectRoot, File);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        System.IO.File.WriteAllText(path, ToJson());
    }

    public string ToJson() => JsonSerializer.Serialize(this, Json) + "\n";

    public static InputSettings FromJson(string json) => JsonSerializer.Deserialize<InputSettings>(json, Json) ?? new();

    public InputSettings Clone() => JsonSerializer.Deserialize<InputSettings>(ToJson(), Json)!;

    /// <summary>Takes everything from another set.</summary>
    public void CopyFrom(InputSettings other)
    {
        Actions = other.Clone().Actions;
        (StickDeadZone, StickEdge, StickCurve, DoubleTapSeconds, MouseAsTouch) = (other.StickDeadZone, other.StickEdge, other.StickCurve, other.DoubleTapSeconds, other.MouseAsTouch);
    }

    public InputAction? Find(string name) => Actions.FirstOrDefault(a => string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase));
}

/// <summary>The names of every control, and what kind each is.</summary>
public static class InputControls
{
    public const string MouseLeft = "Mouse Left", MouseRight = "Mouse Right", MouseMiddle = "Mouse Middle";
    public const string MouseBack = "Mouse 4", MouseForward = "Mouse 5", ScrollUp = "Mouse Scroll Up", ScrollDown = "Mouse Scroll Down";
    public const string MouseDelta = "Mouse Delta", MouseScroll = "Mouse Scroll";
    public const string LeftStick = "Gamepad Left Stick", RightStick = "Gamepad Right Stick";
    public const string LeftTrigger = "Gamepad Left Trigger", RightTrigger = "Gamepad Right Trigger";

    /// <summary>Gamepad buttons, by the names bindings use.</summary>
    public static readonly string[] GamepadButtons =
    [
        "Gamepad A", "Gamepad B", "Gamepad X", "Gamepad Y", "Gamepad Left Bumper", "Gamepad Right Bumper",
        "Gamepad Back", "Gamepad Start", "Gamepad Left Stick Press", "Gamepad Right Stick Press",
        "Gamepad DPad Up", "Gamepad DPad Down", "Gamepad DPad Left", "Gamepad DPad Right",
        "Gamepad Touchpad", "Gamepad Paddle 1", "Gamepad Paddle 2", "Gamepad Paddle 3", "Gamepad Paddle 4", "Gamepad Extra",
    ];

    /// <summary>Every control: keys, mouse and gamepad.</summary>
    public static IReadOnlyList<string> All { get; } =
    [
        .. Enum.GetNames<Key>(), MouseLeft, MouseRight, MouseMiddle, MouseBack, MouseForward, MouseDelta, MouseScroll, ScrollUp, ScrollDown,
        .. GamepadButtons, LeftTrigger, RightTrigger,
        "Gamepad Left Stick X", "Gamepad Left Stick Y", "Gamepad Right Stick X", "Gamepad Right Stick Y", LeftStick, RightStick,
    ];

    public static InputControlKind KindOf(string control) => control switch
    {
        MouseDelta or LeftStick or RightStick => InputControlKind.Stick,
        MouseScroll or LeftTrigger or RightTrigger => InputControlKind.Axis,
        _ when control.EndsWith(" X", StringComparison.Ordinal) || control.EndsWith(" Y", StringComparison.Ordinal) => InputControlKind.Axis,
        _ => InputControlKind.Button,
    };

    static readonly HashSet<string> Names = [.. All, Controls.None, Controls.GamepadNone];

    public static bool Exists(string control) => Names.Contains(control);

    /// <summary>"W|S|A|D" → "W / S / A / D".</summary>
    public static string Describe(string binding) => binding.Replace("|", " / ");

    /// <summary>What a combination does its work with: F of "Shift+F".</summary>
    public static string Last(string control) => control.LastIndexOf('+') is >= 0 and var at ? control[(at + 1)..] : control;

    /// <summary>Held with others rather than pressed for itself: Shift, Control, Alt, a gamepad's bumpers and triggers.</summary>
    public static bool IsModifier(string control) => control is "Shift" or "Control" or "Alt" or "Gamepad Left Bumper" or "Gamepad Right Bumper" or LeftTrigger or RightTrigger || IsOneSide(control) && control != "NumpadEnter";

    /// <summary>A key that is also part of a wider one: LeftShift goes down as LeftShift and as Shift.</summary>
    public static bool IsOneSide(string control) => Wider(control) is not null;

    static string? Wider(string control) => control switch
    {
        "LeftShift" or "RightShift" => "Shift",
        "LeftControl" or "RightControl" => "Control",
        "LeftAlt" or "RightAlt" => "Alt",
        "NumpadEnter" => "Enter",
        _ => null,
    };

    /// <summary>Whether pressing one also presses the other: the same control, Shift and LeftShift, a stick and its sideways half.</summary>
    public static bool Overlap(string a, string b)
    {
        if (a is Controls.None or Controls.GamepadNone or "") return false;
        return a == b || Wider(a) == b || Wider(b) == a || a.StartsWith("Gamepad ", StringComparison.Ordinal) && (Half(a, b) || Half(b, a));
        static bool Half(string stick, string axis) => axis.Length == stick.Length + 2 && axis.StartsWith(stick, StringComparison.Ordinal) && axis[^2] == ' ' && stick is LeftStick or RightStick;
    }
}

/// <summary>
/// One frame of raw input, from the engine: values of 1D controls (keys and buttons are 0 or 1) and 2D ones
/// (sticks, mouse movement), by control name.
/// </summary>
public sealed class InputFrame
{
    public Dictionary<string, float> Values { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, Vector2> Vectors { get; } = new(StringComparer.Ordinal);
    public Vector2 MousePosition { get; set; }
    public bool MouseOverGame { get; set; }

    /// <summary>The fingers on the screen this frame (from a touchscreen, or the mouse acting as one), in game pixels.</summary>
    public List<TouchContact> Touches { get; } = [];
    public bool GamepadConnected { get; set; }

    /// <summary>The characters typed this frame, as the keyboard's language makes them (é, ß, @).</summary>
    public string Typed { get; set; } = "";

    /// <summary>The key for shortcuts is held: Control, or Command on a Mac.</summary>
    public bool Command { get; set; }

    /// <summary>The plugged-in gamepads, by slot. Their controls are also merged into <see cref="Values"/> and <see cref="Vectors"/>.</summary>
    public List<GamepadState> Pads { get; } = [];

    /// <summary>Controls that are doing their part in a combination, so they don't also count alone. Kept until they are let go.</summary>
    internal HashSet<string>? Taken;

    InputFrame? _keyboard;
    /// <summary>Only the keyboard and mouse, without any gamepad.</summary>
    internal InputFrame Keyboard
    {
        get
        {
            if (_keyboard is not null) return _keyboard;
            _keyboard = new InputFrame { Taken = Taken };
            foreach (var (control, value) in Values) if (!control.StartsWith("Gamepad ", StringComparison.Ordinal)) _keyboard.Values[control] = value;
            foreach (var (control, value) in Vectors) if (!control.StartsWith("Gamepad ", StringComparison.Ordinal)) _keyboard.Vectors[control] = value;
            return _keyboard;
        }
    }

    /// <summary>Everything pressed or pushed at least halfway (not the mouse's movement).</summary>
    public HashSet<string> DownNow()
    {
        var down = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (control, value) in Values) if (MathF.Abs(value) >= 0.5f) down.Add(control);
        foreach (var (control, value) in Vectors) if (control != InputControls.MouseDelta && value.Length() >= 0.5f) down.Add(control);
        return down;
    }

    /// <summary>Takes these controls out (null: all of them), for whoever reads the frame next.</summary>
    internal void Silence(IReadOnlyCollection<string>? controls)
    {
        if (controls is null) { Values.Clear(); Vectors.Clear(); Typed = ""; Command = false; Touches.Clear(); }
        else foreach (var control in controls) { Values.Remove(control); Vectors.Remove(control); }
        foreach (var pad in Pads) pad.Controls.Silence(controls);
        _keyboard = null;
    }

    public GamepadState? Pad(int slot) => Pads.FirstOrDefault(p => p.Slot == slot);

    /// <summary>
    /// Adds a gamepad: its controls stay apart (for per-player input) and also count in the shared values, where
    /// with several gamepads the strongest push on each control wins.
    /// </summary>
    public GamepadState AddPad(int slot, string name, Action<InputFrame> read, GamepadKind? kind = null)
    {
        var pad = new GamepadState { Slot = slot, Name = name, Kind = kind ?? Gamepad.KindOf(name) };
        read(pad.Controls);
        Pads.Add(pad);
        GamepadConnected = true;
        foreach (var (control, value) in pad.Controls.Values)
            if (MathF.Abs(value) > MathF.Abs(Values.GetValueOrDefault(control))) Values[control] = value;
        foreach (var (control, value) in pad.Controls.Vectors)
            if (value.LengthSquared() > Vectors.GetValueOrDefault(control).LengthSquared()) Vectors[control] = value;
        return pad;
    }

    public float Value(string control) => Values.GetValueOrDefault(control);
    public Vector2 Vector(string control) => Vectors.GetValueOrDefault(control);

    /// <summary>The control that went down in this frame and not the one before (for "press a key to bind").</summary>
    public string? NewlyPressed(InputFrame previous) =>
        Values.Where(v => v.Value >= 0.5f && previous.Value(v.Key) < 0.5f).Select(v => v.Key).FirstOrDefault();
}

/// <summary>
/// What the editor's input devices are doing right now, in edit mode as well as play, for tools like
/// Project Settings' "press a key to bind". Updated by the editor every frame.
/// </summary>
public static class InputDevices
{
    /// <summary>A key or gamepad button that went down this frame, or null.</summary>
    public static string? JustPressed { get; internal set; }

    public static bool GamepadConnected { get; internal set; }

    /// <summary>The last frame read, for tools that show what is pressed.</summary>
    public static InputFrame Frame { get; internal set; } = new();

    /// <summary>What a key prints on this computer's keyboard ("Z" for the key an American keyboard has W on), or null. Set by the editor; keys are named by where they are.</summary>
    internal static Func<Key, string?>? KeyLabel { get; set; }

    /// <summary>The plugged-in gamepads (slot, name, kind), in edit mode as well as play.</summary>
    public static IReadOnlyList<GamepadState> Gamepads { get; internal set; } = [];

    /// <summary>Set while a tool waits for a key to bind, so editor shortcuts leave keys alone.</summary>
    public static bool Listening { get; set; }

    internal static void Update(string? justPressed, bool gamepad, IReadOnlyList<GamepadState>? pads = null) =>
        (JustPressed, GamepadConnected, Gamepads) = (justPressed, gamepad, pads ?? []);
}
