using Geewiz.Core;
using ImGuiNET;
using Silk.NET.Input;

namespace Geewiz.Editor.Host.Commands;

using Key = Silk.NET.Input.Key; // inside the namespace, so it wins over the game's Geewiz.Key

/// <summary>
/// Turns key presses into command invocations. Presses are queued and run at the start of the next
/// frame, so commands always execute inside an ImGui frame.
/// </summary>
public sealed class ShortcutRouter
{
    readonly ICommandRegistry _commands;
    readonly Action<string> _enqueue;
    Dictionary<Shortcut, string>? _table;

    /// <summary>When true (Play mode), shortcuts without Cmd/Ctrl/Alt are left to the game (W, A, S, D, F...).</summary>
    public Func<bool> LeavePlainKeysToGame { get; set; } = () => false;

    /// <summary>True while the pointer is over a view flown with the keyboard: plain W, A, S, D, Q and E move it and aren't shortcuts.</summary>
    public Func<bool> LeaveMovementToView { get; set; } = () => false;

    public static bool IsMovementKey(string key) => key.ToUpperInvariant() is "W" or "A" or "S" or "D" or "Q" or "E";

    public ShortcutRouter(ICommandRegistry commands, IInputContext input, Action<string> enqueue)
    {
        _commands = commands;
        _enqueue = enqueue;
        _commands.Changed += () => _table = null;
        foreach (var keyboard in input.Keyboards) keyboard.KeyDown += OnKeyDown;
    }

    void OnKeyDown(IKeyboard keyboard, Key key, int scancode)
    {
        if (IsModifier(key)) return;

        // Let text fields keep their own shortcuts (Cmd+Z inside a text box undoes text, not the editor).
        if (ImGui.GetCurrentContext() != 0 && ImGui.GetIO().WantTextInput) return;
        if (Input.IsTyping) return; // the same for a text box in the running game

        var chord = new Shortcut(key.ToString(), ReadModifiers(keyboard));
        if ((chord.Modifiers & (KeyModifiers.Primary | KeyModifiers.Alt)) == 0 && LeavePlainKeysToGame()) return;
        if ((chord.Modifiers & (KeyModifiers.Primary | KeyModifiers.Alt)) == 0 && IsMovementKey(chord.Key) && LeaveMovementToView()) return;
        if (Lookup(chord) is { } id) _enqueue(id);
    }

    public string? Lookup(Shortcut chord) => (_table ??= BuildTable(_commands.All)).GetValueOrDefault(chord);

    /// <summary>Shortcut → command id. Logs conflicts and unknown key names; the first registration wins.</summary>
    public static Dictionary<Shortcut, string> BuildTable(IEnumerable<EditorCommand> commands)
    {
        var table = new Dictionary<Shortcut, string>();
        foreach (var command in commands.OrderBy(c => c.Id, StringComparer.Ordinal))
        {
            if (command.Shortcut is not { } shortcut) continue;

            if (!Enum.TryParse<Key>(shortcut.Key, ignoreCase: true, out _))
            {
                Log.Warning($"Command '{command.Id}' has shortcut '{shortcut}' with unknown key '{shortcut.Key}'.");
                continue;
            }
            if (!table.TryAdd(shortcut, command.Id))
                Log.Warning($"Shortcut {shortcut} is used by both '{table[shortcut]}' and '{command.Id}'; keeping the first.");
        }
        return table;
    }

    internal static KeyModifiers ReadModifiers(IKeyboard keyboard)
    {
        var mods = KeyModifiers.None;
        var primary = OperatingSystem.IsMacOS()
            ? keyboard.IsKeyPressed(Key.SuperLeft) || keyboard.IsKeyPressed(Key.SuperRight)
            : keyboard.IsKeyPressed(Key.ControlLeft) || keyboard.IsKeyPressed(Key.ControlRight);
        if (primary) mods |= KeyModifiers.Primary;
        if (keyboard.IsKeyPressed(Key.ShiftLeft) || keyboard.IsKeyPressed(Key.ShiftRight)) mods |= KeyModifiers.Shift;
        if (keyboard.IsKeyPressed(Key.AltLeft) || keyboard.IsKeyPressed(Key.AltRight)) mods |= KeyModifiers.Alt;
        return mods;
    }

    static bool IsModifier(Key key) => key is Key.ShiftLeft or Key.ShiftRight or Key.ControlLeft or Key.ControlRight
        or Key.AltLeft or Key.AltRight or Key.SuperLeft or Key.SuperRight;
}
