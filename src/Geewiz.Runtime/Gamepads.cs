using System.Numerics;

namespace Geewiz;

/// <summary>What a controller looks like to the player, for button prompts: Xbox's A is PlayStation's Cross.</summary>
public enum GamepadKind { Generic, Xbox, PlayStation, Nintendo }

/// <summary>The device the player used last: the keyboard and mouse, or a gamepad. Games show matching prompts.</summary>
public enum InputDevice { KeyboardMouse, Gamepad }

/// <summary>How full a gamepad's battery is.</summary>
public enum GamepadBattery { Unknown, Empty, Low, Medium, Full, Wired }

/// <summary>One connected gamepad in a frame of input: which slot it's in, what it is, and what its controls are doing.</summary>
public sealed class GamepadState
{
    /// <summary>The slot (0, 1, 2…) the system gave it: stays the same while it's plugged in, so a player keeps their pad.</summary>
    public int Slot { get; init; }

    public string Name { get; init; } = "";
    public GamepadKind Kind { get; init; }
    public bool CanRumble { get; internal set; }
    public GamepadBattery Battery { get; internal set; }
    internal Vector3 Turning;

    /// <summary>Only this gamepad's controls ("Gamepad A", "Gamepad Left Stick"…), for per-player input.</summary>
    public InputFrame Controls { get; } = new();
}

/// <summary>
/// Gamepads: how many are plugged in, what they are, who is who, and rumble. Reading them as input is
/// <see cref="Input"/>: <c>Input.Vector("Move")</c> follows every gamepad, <c>Input.Vector("Move", player: 1)</c> only the
/// second one.
/// </summary>
public static class Gamepad
{
    /// <summary>How many gamepads are plugged in.</summary>
    public static int Count => Frame.Pads.Count;

    /// <summary>The slots of the plugged-in gamepads, in order: 0 and 1 for two pads, or 0 and 2 if the first of three was pulled out.</summary>
    public static IReadOnlyList<int> Slots => [.. Frame.Pads.Select(p => p.Slot)];

    /// <summary>Whether there's a gamepad in this slot.</summary>
    public static bool IsConnected(int player) => Frame.Pad(player) is not null;

    /// <summary>The gamepad's name as the system reports it ("Xbox Wireless Controller"), or empty.</summary>
    public static string Name(int player) => Frame.Pad(player)?.Name ?? "";

    /// <summary>What sort of gamepad it is (for prompts). Generic when not connected or unknown.</summary>
    public static GamepadKind Kind(int player) => Frame.Pad(player)?.Kind ?? GamepadKind.Generic;

    /// <summary>The slots of gamepads that were plugged in since the last frame.</summary>
    public static IReadOnlyList<int> ConnectedThisFrame => Input.ConnectedThisFrame;

    /// <summary>The slots of gamepads that were unplugged since the last frame (pause the game and ask for it back).</summary>
    public static IReadOnlyList<int> DisconnectedThisFrame => Input.DisconnectedThisFrame;

    static InputFrame Frame => Input.CurrentFrame;

    // ---------------------------------------------------------------- what kind

    /// <summary>Guesses a gamepad's kind from the name the system gives it.</summary>
    public static GamepadKind KindOf(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return GamepadKind.Generic;
        var n = name.ToLowerInvariant();
        if (n.Contains("playstation") || n.Contains("dualshock") || n.Contains("dualsense") || n.Contains("ps3") || n.Contains("ps4") || n.Contains("ps5")
            || n.Contains("wireless controller") && !n.Contains("xbox")) return GamepadKind.PlayStation;
        if (n.Contains("nintendo") || n.Contains("switch") || n.Contains("joy-con") || n.Contains("pro controller")) return GamepadKind.Nintendo;
        if (n.Contains("xbox") || n.Contains("xinput") || n.Contains("360") || n.Contains("microsoft")) return GamepadKind.Xbox;
        return GamepadKind.Generic;
    }

    /// <summary>
    /// What a control is called on this kind of gamepad: "Gamepad A" is "A" on Xbox, "Cross" on PlayStation and
    /// "B" on Nintendo (where the buttons sit differently). Anything else comes back without its "Gamepad " prefix.
    /// </summary>
    public static string Label(string control, GamepadKind kind)
    {
        if (!control.StartsWith("Gamepad ", StringComparison.Ordinal)) return control;
        var name = control["Gamepad ".Length..];
        return (kind, name) switch
        {
            (GamepadKind.PlayStation, "A") => "Cross",
            (GamepadKind.PlayStation, "B") => "Circle",
            (GamepadKind.PlayStation, "X") => "Square",
            (GamepadKind.PlayStation, "Y") => "Triangle",
            (GamepadKind.PlayStation, "Left Bumper") => "L1",
            (GamepadKind.PlayStation, "Right Bumper") => "R1",
            (GamepadKind.PlayStation, "Left Trigger") => "L2",
            (GamepadKind.PlayStation, "Right Trigger") => "R2",
            (GamepadKind.PlayStation, "Back") => "Create",
            (GamepadKind.PlayStation, "Start") => "Options",
            (GamepadKind.PlayStation, "Left Stick Press") => "L3",
            (GamepadKind.PlayStation, "Right Stick Press") => "R3",
            (GamepadKind.PlayStation, "Extra") => "Mute",
            (GamepadKind.Nintendo, "Extra") => "Capture",
            (GamepadKind.Xbox, "Extra") => "Share",

            (GamepadKind.Nintendo, "A") => "B",
            (GamepadKind.Nintendo, "B") => "A",
            (GamepadKind.Nintendo, "X") => "Y",
            (GamepadKind.Nintendo, "Y") => "X",
            (GamepadKind.Nintendo, "Left Bumper") => "L",
            (GamepadKind.Nintendo, "Right Bumper") => "R",
            (GamepadKind.Nintendo, "Left Trigger") => "ZL",
            (GamepadKind.Nintendo, "Right Trigger") => "ZR",
            (GamepadKind.Nintendo, "Back") => "-",
            (GamepadKind.Nintendo, "Start") => "+",

            (_, "Left Bumper") => "LB",
            (_, "Right Bumper") => "RB",
            (_, "Left Trigger") => "LT",
            (_, "Right Trigger") => "RT",
            (_, "Back") => "View",
            (_, "Start") => "Menu",
            (_, "Left Stick Press") => "LS Press",
            (_, "Right Stick Press") => "RS Press",
            (_, "DPad Up") => "D-Pad Up", (_, "DPad Down") => "D-Pad Down", (_, "DPad Left") => "D-Pad Left", (_, "DPad Right") => "D-Pad Right",
            _ => name,
        };
    }

    // ---------------------------------------------------------------- rumble

    sealed class Effect
    {
        public int Player;
        public float Low, High, Remaining;
    }

    [ThreadStatic] static List<Effect>? _effects;
    static List<Effect> Effects => _effects ??= [];

    /// <summary>
    /// Shakes a gamepad: <paramref name="low"/> is the heavy motor (a rumble), <paramref name="high"/> the light one
    /// (a buzz), each 0..1, for <paramref name="seconds"/>. <paramref name="player"/> is the slot, or -1 for every
    /// gamepad. Several at once don't add up: each motor does the strongest one.
    /// </summary>
    /// <remarks>The player's <see cref="Controls.Vibration"/> makes it weaker or stops it. A gamepad without motors does nothing (<see cref="CanRumble"/>).</remarks>
    public static void Rumble(float low, float high, float seconds, int player = -1)
    {
        if (seconds <= 0) return;
        Effects.Add(new Effect { Player = player, Low = Math.Clamp(low, 0, 1), High = Math.Clamp(high, 0, 1), Remaining = seconds });
    }

    /// <summary>Stops every rumble shaking this gamepad (including ones meant for everyone), or all of them with -1.</summary>
    public static void StopRumble(int player = -1) => Effects.RemoveAll(e => player < 0 || e.Player < 0 || e.Player == player);

    /// <summary>What the motors of this slot should be doing right now: the strongest rumble asked of each.</summary>
    public static (float Low, float High) Motors(int player)
    {
        float low = 0, high = 0;
        foreach (var effect in Effects)
            if (effect.Player < 0 || effect.Player == player) (low, high) = (MathF.Max(low, effect.Low), MathF.Max(high, effect.High));
        return (low * Controls.Vibration, high * Controls.Vibration);
    }

    // ---------------------------------------------------------------- the rest of it

    /// <summary>Whether this gamepad has motors to shake.</summary>
    public static bool CanRumble(int player) => Frame.Pad(player)?.CanRumble == true;

    /// <summary>How full its battery is (Unknown for many, Wired on a cable).</summary>
    public static GamepadBattery Battery(int player) => Frame.Pad(player)?.Battery ?? GamepadBattery.Unknown;

    [ThreadStatic] static Dictionary<int, Vector4>? _lights;

    /// <summary>The colour of a gamepad's light, on those that have one (PlayStation's): a team's colour, or red when hurt. <paramref name="player"/> is the slot, or -1 for all.</summary>
    public static void SetLight(Vector4 color, int player = -1)
    {
        if (player < 0) (_lights ??= []).Clear();
        (_lights ??= [])[player] = Vector4.Clamp(color, Vector4.Zero, Vector4.One);
    }

    internal static Vector4? LightOf(int player) => _lights is null ? null : _lights.TryGetValue(player, out var own) ? own : _lights.TryGetValue(-1, out var all) ? all : null;

    [ThreadStatic] internal static bool WantsMotion;

    /// <summary>
    /// How fast the player is turning the gamepad in their hands, in degrees a second: X tipping it back, Y turning it left, Z rolling it left. For fine aiming. Zero for a gamepad that
    /// can't feel it; the sensor starts the first time this is asked.
    /// </summary>
    public static Vector3 Turning(int player = 0)
    {
        WantsMotion = true;
        return Frame.Pad(player)?.Turning ?? Vector3.Zero;
    }

    /// <summary>Counts rumbles down. Called by the engine every frame.</summary>
    internal static void Tick(float seconds)
    {
        foreach (var effect in Effects) effect.Remaining -= seconds;
        Effects.RemoveAll(e => e.Remaining <= 0);
    }

    internal static void Reset() { Effects.Clear(); (_lights, WantsMotion) = (null, false); }
}
