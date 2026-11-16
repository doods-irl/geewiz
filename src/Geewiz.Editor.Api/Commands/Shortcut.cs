namespace Geewiz.Editor;

[Flags]
public enum KeyModifiers
{
    None = 0,
    /// <summary>Cmd on macOS, Ctrl elsewhere.</summary>
    Primary = 1,
    Shift = 2,
    /// <summary>Option on macOS, Alt elsewhere.</summary>
    Alt = 4,
}

/// <summary>
/// A keyboard chord such as <c>Primary+Shift+Z</c>. Parse with <see cref="Parse"/>:
/// "Cmd", "Ctrl", "Primary" all mean the platform's primary modifier, so one string works everywhere.
/// <see cref="Key"/> uses the host's key names ("Z", "F5", "Number1", "Escape", "Comma"...).
/// </summary>
public readonly struct Shortcut : IEquatable<Shortcut>
{
    static readonly Dictionary<string, string> KeyAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["esc"] = "Escape", ["return"] = "Enter", ["del"] = "Delete", ["ins"] = "Insert",
        ["pgup"] = "PageUp", ["pgdn"] = "PageDown", ["pageup"] = "PageUp", ["pagedown"] = "PageDown",
        ["backspace"] = "Backspace", ["space"] = "Space", ["tab"] = "Tab", ["enter"] = "Enter",
        ["escape"] = "Escape", ["delete"] = "Delete", ["insert"] = "Insert", ["home"] = "Home", ["end"] = "End",
        ["left"] = "Left", ["right"] = "Right", ["up"] = "Up", ["down"] = "Down",
        [","] = "Comma", ["."] = "Period", ["/"] = "Slash", ["-"] = "Minus", ["="] = "Equal",
        [";"] = "Semicolon", ["'"] = "Apostrophe", ["["] = "LeftBracket", ["]"] = "RightBracket",
        ["\\"] = "BackSlash", ["`"] = "GraveAccent",
    };

    static readonly Dictionary<string, string> KeyDisplay = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Comma"] = ",", ["Period"] = ".", ["Slash"] = "/", ["Minus"] = "-", ["Equal"] = "=",
        ["Semicolon"] = ";", ["Apostrophe"] = "'", ["LeftBracket"] = "[", ["RightBracket"] = "]",
        ["BackSlash"] = "\\", ["GraveAccent"] = "`", ["Escape"] = "Esc",
    };

    public Shortcut(string key, KeyModifiers modifiers = KeyModifiers.None)
    {
        if (string.IsNullOrWhiteSpace(key)) throw new ArgumentException("Shortcut key is empty.", nameof(key));
        Key = NormalizeKey(key.Trim());
        Modifiers = modifiers;
    }

    public string Key { get; }
    public KeyModifiers Modifiers { get; }

    /// <summary>Parses strings like "Cmd+Shift+P", "Ctrl+Z", "F5", "Alt+1".</summary>
    public static Shortcut Parse(string text)
    {
        if (!TryParse(text, out var shortcut, out var error)) throw new FormatException(error);
        return shortcut;
    }

    public static bool TryParse(string text, out Shortcut shortcut, out string? error)
    {
        shortcut = default;
        error = null;
        if (string.IsNullOrWhiteSpace(text)) { error = "Shortcut is empty."; return false; }

        // A literal '+' key can't be written here; use "Shift+Equal" instead.
        var parts = text.Split('+', StringSplitOptions.TrimEntries);
        if (parts.Any(p => p.Length == 0)) { error = $"Malformed shortcut '{text}'."; return false; }

        var modifiers = KeyModifiers.None;
        foreach (var part in parts[..^1])
        {
            var mod = part.ToLowerInvariant() switch
            {
                "cmd" or "command" or "ctrl" or "control" or "primary" or "mod" => KeyModifiers.Primary,
                "shift" => KeyModifiers.Shift,
                "alt" or "option" or "opt" => KeyModifiers.Alt,
                _ => (KeyModifiers?)null,
            };
            if (mod is null) { error = $"Unknown modifier '{part}' in '{text}'."; return false; }
            if ((modifiers & mod.Value) != 0) { error = $"Modifier '{part}' repeated in '{text}'."; return false; }
            modifiers |= mod.Value;
        }

        shortcut = new Shortcut(parts[^1], modifiers);
        return true;
    }

    static string NormalizeKey(string key)
    {
        if (KeyAliases.TryGetValue(key, out var alias)) return alias;
        if (key.Length == 1 && char.IsLetter(key[0])) return key.ToUpperInvariant();
        if (key.Length == 1 && char.IsDigit(key[0])) return "Number" + key;
        if (key.Length is 2 or 3 && (key[0] is 'f' or 'F') && int.TryParse(key.AsSpan(1), out _)) return "F" + key[1..];
        return key;
    }

    /// <summary>Human-readable form, e.g. "Cmd+Shift+P" on macOS and "Ctrl+Shift+P" elsewhere.</summary>
    public string ToDisplayString(bool mac)
    {
        var parts = new List<string>(4);
        if (Modifiers.HasFlag(KeyModifiers.Primary)) parts.Add(mac ? "Cmd" : "Ctrl");
        if (Modifiers.HasFlag(KeyModifiers.Shift)) parts.Add("Shift");
        if (Modifiers.HasFlag(KeyModifiers.Alt)) parts.Add(mac ? "Option" : "Alt");
        parts.Add(KeyDisplay.TryGetValue(Key, out var shown) ? shown
            : Key.StartsWith("Number", StringComparison.Ordinal) && Key.Length == 7 ? Key[6..]
            : Key);
        return string.Join('+', parts);
    }

    public override string ToString() => ToDisplayString(OperatingSystem.IsMacOS());

    public bool Equals(Shortcut other) =>
        Modifiers == other.Modifiers && string.Equals(Key, other.Key, StringComparison.OrdinalIgnoreCase);

    public override bool Equals(object? obj) => obj is Shortcut other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(Modifiers, StringComparer.OrdinalIgnoreCase.GetHashCode(Key ?? ""));
    public static bool operator ==(Shortcut a, Shortcut b) => a.Equals(b);
    public static bool operator !=(Shortcut a, Shortcut b) => !a.Equals(b);
}
