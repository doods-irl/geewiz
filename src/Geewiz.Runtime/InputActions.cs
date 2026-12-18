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
    /// up, down, left, right). Any binding can drive the action; the strongest wins.
    /// </summary>
    public List<string> Bindings { get; set; } = [];
}

/// <summary>A project's input actions, saved in ProjectSettings/Input.json and edited in Project Settings.</summary>
public sealed class InputSettings
{
    public const string File = "ProjectSettings/Input.json";

    public List<InputAction> Actions { get; set; } = Defaults();

    /// <summary>How far a stick has to move (0..1) before it counts; past it the value starts again from 0.</summary>
    public float StickDeadZone { get; set; } = 0.15f;

    /// <summary>
    /// The left mouse button acts as a finger, for <see cref="Input.Touches"/> and <see cref="Gestures"/> (so touch controls work and can be tried on a
    /// desktop). In the Game view, Alt adds a second finger mirrored about the middle (pinch and twist), and Alt+Shift one beside it (two-finger drag).
    /// </summary>
    public bool MouseAsTouch { get; set; } = true;

    /// <summary>Moving, looking, jumping, firing, interacting and pausing, on keyboard, mouse and gamepad.</summary>
    public static List<InputAction> Defaults() =>
    [
        new() { Name = "Move", Type = InputActionType.Vector, Bindings = ["W|S|A|D", "Up|Down|Left|Right", "Gamepad Left Stick"] },
        new() { Name = "Look", Type = InputActionType.Vector, Bindings = ["Mouse Delta", "Gamepad Right Stick"] },
        new() { Name = "Jump", Type = InputActionType.Button, Bindings = ["Space", "Gamepad A"] },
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

    public InputAction? Find(string name) => Actions.FirstOrDefault(a => string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase));
}

/// <summary>The names of every control, and what kind each is.</summary>
public static class InputControls
{
    public const string MouseLeft = "Mouse Left", MouseRight = "Mouse Right", MouseMiddle = "Mouse Middle";
    public const string MouseDelta = "Mouse Delta", MouseScroll = "Mouse Scroll";
    public const string LeftStick = "Gamepad Left Stick", RightStick = "Gamepad Right Stick";
    public const string LeftTrigger = "Gamepad Left Trigger", RightTrigger = "Gamepad Right Trigger";

    /// <summary>Gamepad buttons, by the names bindings use.</summary>
    public static readonly string[] GamepadButtons =
    [
        "Gamepad A", "Gamepad B", "Gamepad X", "Gamepad Y", "Gamepad Left Bumper", "Gamepad Right Bumper",
        "Gamepad Back", "Gamepad Start", "Gamepad Left Stick Press", "Gamepad Right Stick Press",
        "Gamepad DPad Up", "Gamepad DPad Down", "Gamepad DPad Left", "Gamepad DPad Right",
    ];

    /// <summary>Every control: keys, mouse and gamepad.</summary>
    public static IReadOnlyList<string> All { get; } =
    [
        .. Enum.GetNames<Key>(), MouseLeft, MouseRight, MouseMiddle, MouseDelta, MouseScroll,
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

    public static bool Exists(string control) => All.Contains(control);

    /// <summary>"W|S|A|D" → "W / S / A / D".</summary>
    public static string Describe(string binding) => binding.Replace("|", " / ");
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

    /// <summary>The plugged-in gamepads, by slot. Their controls are also merged into <see cref="Values"/> and <see cref="Vectors"/>.</summary>
    public List<GamepadState> Pads { get; } = [];

    public GamepadState? Pad(int slot) => Pads.FirstOrDefault(p => p.Slot == slot);

    /// <summary>
    /// Adds a gamepad: its controls stay apart (for per-player input) and also count in the shared values, where
    /// with several gamepads the strongest push on each control wins.
    /// </summary>
    public GamepadState AddPad(int slot, string name, Action<InputFrame> read)
    {
        var pad = new GamepadState { Slot = slot, Name = name, Kind = Gamepad.KindOf(name) };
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

    /// <summary>The plugged-in gamepads (slot, name, kind), in edit mode as well as play.</summary>
    public static IReadOnlyList<GamepadState> Gamepads { get; internal set; } = [];

    /// <summary>Set while a tool waits for a key to bind, so editor shortcuts leave keys alone.</summary>
    public static bool Listening { get; set; }

    internal static void Update(string? justPressed, bool gamepad, IReadOnlyList<GamepadState>? pads = null) =>
        (JustPressed, GamepadConnected, Gamepads) = (justPressed, gamepad, pads ?? []);
}
