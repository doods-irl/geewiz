using System.Text.Json;
using System.Text.Json.Nodes;
using Geewiz.Core;

namespace Geewiz;

/// <summary>
/// What the player has chosen in the options, kept on this computer from one run to the next and apart from their saved games: a new game, or a deleted save, doesn't lose them.
/// What a settings menu changes (<see cref="UISettingBinding"/>: volumes, subtitles, shaking, graphics) is kept by itself, and back in place when the game starts. A game keeps
/// options of its own here as well:
/// <code>PlayerSettings.Set("difficulty", 2);   var difficulty = PlayerSettings.Get("difficulty", 1);</code>
/// Keys and sensitivities are kept by <see cref="Controls"/>.
/// </summary>
public static class PlayerSettings
{
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, IncludeFields = true };

    // Per thread, like Input.
    [ThreadStatic] static JsonObject? _kept;
    [ThreadStatic] static Dictionary<GameSetting, float>? _before;
    [ThreadStatic] static bool _unsaved;
    [ThreadStatic] static float _quiet;

    static JsonObject Mine => _kept ??= [];
    static string KeyOf(GameSetting setting) => "engine." + setting;

    /// <summary>Where they are kept.</summary>
    public static string File => Path.Combine(SavedGame.Folder, "Settings.json");

    /// <summary>An option of the game's own, or <paramref name="fallback"/> when it was never set (or is of another kind).</summary>
    public static T Get<T>(string name, T fallback)
    {
        if (Mine[name] is not { } value) return fallback;
        try { return value.Deserialize<T>(Json) is { } read ? read : fallback; }
        catch (Exception e) when (e is JsonException or InvalidOperationException or NotSupportedException) { return fallback; }
    }

    /// <summary>Keeps an option: a number, a text, yes or no, a vector, a class of your own. It is written to disk soon after.</summary>
    public static void Set<T>(string name, T value)
    {
        Mine[name] = JsonSerializer.SerializeToNode(value, Json);
        (_unsaved, _quiet) = (true, 0);
    }

    public static bool Has(string name) => Mine.ContainsKey(name);

    public static void Forget(string name) { if (Mine.Remove(name)) (_unsaved, _quiet) = (true, 0); }

    /// <summary>Forgets all of it: volumes, subtitles, shaking and graphics go back to how the game has them, and the game's own options to their fallbacks.</summary>
    public static void ForgetAll()
    {
        PutBack();
        _kept = [];
        (_unsaved, _quiet) = (true, 0);
    }

    // ---------------------------------------------------------------- the engine's own

    /// <summary>The player has changed one of the engine's settings in a menu.</summary>
    internal static void Keep(GameSetting setting, float value)
    {
        if (KeptByControls(setting)) { UISettingBinding.Write(setting, value); return; }
        Remember(setting);
        UISettingBinding.Write(setting, value);
        Set(KeyOf(setting), UISettingBinding.Read(setting));
    }

    static bool KeptByControls(GameSetting setting) => setting is GameSetting.MouseSensitivity or GameSetting.StickSensitivity or GameSetting.InvertLook or GameSetting.Vibration;

    /// <summary>What a setting was before the player's came: put back when the game ends, so that playing in the editor leaves the project's settings alone.</summary>
    static void Remember(GameSetting setting) => (_before ??= []).TryAdd(setting, UISettingBinding.Read(setting));

    static void PutBack()
    {
        foreach (var (setting, value) in _before ?? []) UISettingBinding.Write(setting, value);
        _before = null;
    }

    // ---------------------------------------------------------------- keeping it

    /// <summary>Reads them, and puts the engine's settings as the player left them. A game does it as it starts.</summary>
    internal static void Load()
    {
        (_kept, _before, _unsaved) = (null, null, false);
        try
        {
            if (!System.IO.File.Exists(File)) return;
            _kept = JsonNode.Parse(System.IO.File.ReadAllText(File)) as JsonObject;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { Log.Warning($"The player's settings couldn't be read ({e.Message}); using the game's own."); }
        foreach (var setting in Enum.GetValues<GameSetting>())
        {
            if (KeptByControls(setting) || Get(KeyOf(setting), float.NaN) is var value && !float.IsFinite(value)) continue;
            var (least, most) = UISettingBinding.Range(setting);
            Remember(setting);
            UISettingBinding.Write(setting, Math.Clamp(value, least, most));
        }
    }

    internal static void Tick(float seconds)
    {
        if (_unsaved && (_quiet += seconds) > 0.5f) Save();     // not at every step of a slider
    }

    /// <summary>Writes them to disk now. It happens by itself soon after a change, and when the game ends.</summary>
    public static void Save()
    {
        _unsaved = false;
        try
        {
            Directory.CreateDirectory(SavedGame.Folder);
            var temporary = File + ".tmp";
            System.IO.File.WriteAllText(temporary, Mine.ToJsonString(Json));
            System.IO.File.Move(temporary, File, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Warning($"The player's settings couldn't be saved: {e.Message}"); }
    }

    internal static void Finish()
    {
        if (_unsaved) Save();
        PutBack();
        _kept = null;
    }
}
