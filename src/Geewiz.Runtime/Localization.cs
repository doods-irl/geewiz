using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>A JSON string table under Assets/Localization: language codes to key/value translations.</summary>
public sealed class LocalizationTable
{
    public string DefaultLanguage { get; set; } = "en";
    public Dictionary<string, Dictionary<string, string>> Languages { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public static class Localization
{
    static LocalizationTable _table = new();
    public static string Language { get; private set; } = "en";
    public static IReadOnlyCollection<string> AvailableLanguages => _table.Languages.Keys;
    public static event Action? LanguageChanged;

    public static void Use(LocalizationTable table, string? language = null)
    {
        _table = table ?? new();
        SetLanguage(language ?? _table.DefaultLanguage);
    }

    public static bool Load(string path, string? language = null)
    {
        try { Use(JsonSerializer.Deserialize<LocalizationTable>(File.ReadAllText(path), Json) ?? new(), language); return true; }
        catch (Exception e) when (e is IOException or JsonException) { Core.Log.Warning($"Couldn't read localization table {path}: {e.Message}"); return false; }
    }

    public static void SetLanguage(string language)
    {
        Language = string.IsNullOrWhiteSpace(language) ? _table.DefaultLanguage : language;
        CultureInfo.CurrentUICulture = TryCulture(Language) ?? CultureInfo.CurrentUICulture;
        LanguageChanged?.Invoke();
    }

    public static string Get(string key, IReadOnlyDictionary<string, object?>? arguments = null)
    {
        var text = Find(Language, key) ?? Find(_table.DefaultLanguage, key) ?? key;
        if (arguments is null) return text;
        foreach (var (name, value) in arguments) text = text.Replace("{" + name + "}", Convert.ToString(value, CultureInfo.CurrentCulture), StringComparison.Ordinal);
        return text;
    }

    public static string Get(string key, params (string Name, object? Value)[] arguments) => Get(key, arguments.ToDictionary(x => x.Name, x => x.Value));

    static string? Find(string language, string key)
    {
        if (_table.Languages.TryGetValue(language, out var exact) && exact.TryGetValue(key, out var value)) return value;
        var neutral = language.Split('-')[0];
        return _table.Languages.TryGetValue(neutral, out var fallback) && fallback.TryGetValue(key, out value) ? value : null;
    }

    static CultureInfo? TryCulture(string name) { try { return CultureInfo.GetCultureInfo(name); } catch (CultureNotFoundException) { return null; } }
    static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
}

/// <summary>Displays a localization key and refreshes automatically when the language changes.</summary>
public sealed class LocalizedText : Component
{
    public string Key { get; set; } = "";
    public string Fallback { get; set; } = "";
    internal static void UpdateAll(Scene scene)
    {
        foreach (var value in scene.All().Where(e => e.IsActiveInHierarchy()).SelectMany(e => e.Components.OfType<LocalizedText>()).Where(x => x.Enabled))
            if (value.Entity?.Get<UIText>() is { } text) { var translated = Localization.Get(value.Key); text.Text = translated == value.Key && value.Fallback.Length > 0 ? value.Fallback : translated; }
    }
}
