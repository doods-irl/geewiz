using System.Text.Json;
using System.Text.Json.Serialization;
using Geewiz.Core;

namespace Geewiz;

/// <summary>A saved game, for a list of them.</summary>
/// <param name="Title">What <see cref="SavedGame.Title"/> was, or the scene's name.</param>
/// <param name="SavedAt">Local time.</param>
public sealed record SavedSlot(string Name, string Scene, string Title, DateTime SavedAt, TimeSpan Played, long Bytes);

/// <summary>
/// The player's saved games: everything ticked with <see cref="SaveThis"/>, script fields marked <c>[Saved]</c>, dialogue variables, and values of your own.
/// <code>
/// SavedGame.Save("Save 1");
/// SavedGame.Load("Save 1");             // goes to the scene it was saved in, and puts everything back
/// SavedGame.Set("coins", 12);
/// var coins = SavedGame.Get("coins", 0);
/// </code>
/// A script's <c>OnSaving()</c> is called just before a save, and <c>OnLoaded()</c> once a loaded game is ready (after every <c>Start</c>).
/// </summary>
public static class SavedGame
{
    static SavedState? State(string doing)
    {
        if (GameSession.Current is { } session) return session.Saved;
        Log.Warning($"Games are saved and loaded while playing; can't {doing} now.");
        return null;
    }

    /// <summary>Saves the game as <paramref name="slot"/>, over what was there. False (and a message in the Console) when it couldn't.</summary>
    public static bool Save(string slot = "Save 1") => State("save")?.Save(slot) ?? false;

    /// <summary>Loads a saved game (null: the newest), showing a loading scene meanwhile if one is given. False when there is none, or it can't be read; the game then carries on as it was.</summary>
    public static bool Load(string? slot = null, string? via = null) => State("load")?.Load(slot, via) ?? false;

    /// <summary>Forgets everything of the game so far (the saved games stay) and starts a scene, if one is given.</summary>
    public static bool New(string? scene = null, string? via = null) => State("start a new game")?.New(scene, via) ?? false;

    /// <summary>What this game's saves are called in a list, such as a chapter's name. Null: the scene's name.</summary>
    public static string? Title
    {
        get => GameSession.Current?.Saved.Data.Title;
        set { if (State("set a title") is { } state) state.Data.Title = value; }
    }

    /// <summary>How long this game has been played, over all its sessions (menus don't count).</summary>
    public static TimeSpan Played => TimeSpan.FromSeconds(GameSession.Current?.Saved.Data.PlaySeconds ?? 0);

    // ---------------------------------------------------------------- values of your own

    /// <summary>Keeps a value with the game, whatever the scene: a number, text, or a class of yours with public fields.</summary>
    public static void Set<T>(string name, T value) { if (State("keep a value") is { } state) state.Data.Values[name] = JsonSerializer.SerializeToElement(value, SceneFile.Options); }

    /// <summary>A value kept with <see cref="Set"/>, or <paramref name="otherwise"/> when there is none.</summary>
    public static T Get<T>(string name, T otherwise)
    {
        if (GameSession.Current?.Saved.Data.Values.TryGetValue(name, out var json) != true) return otherwise;
        try { return json.Deserialize<T>(SceneFile.Options) ?? otherwise; }
        catch (JsonException) { Log.Warning($"The saved value \"{name}\" isn't a {typeof(T).Name}."); return otherwise; }
    }

    public static bool Has(string name) => GameSession.Current?.Saved.Data.Values.ContainsKey(name) == true;
    public static void Remove(string name) => GameSession.Current?.Saved.Data.Values.Remove(name);

    // ---------------------------------------------------------------- the files

    /// <summary>Where the project keeps its settings; the editor and the player set it with the open project.</summary>
    static string? Root => Prefabs.ProjectRoot;

    static string? _folder;

    /// <summary>The folder this game's saves are in: the player's own data, by the game's ID (Project Settings &gt; Platform) or else its name.</summary>
    public static string Folder { get => _folder ?? Path.Combine(Saves.Root, "Games", GameName()); set => _folder = value; }

    internal static void DefaultFolder() => _folder = null;

    static string GameName()
    {
        var name = PlatformSettings.Current.GameId;
        if (name.Length == 0 && Root is { } root)
        {
            // A built game's folder is always called "Game"; the build wrote down what the project was called.
            try { if (File.Exists(Path.Combine(root, "ProjectSettings", "Build.json"))) name = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "ProjectSettings", "Build.json"))).RootElement.TryGetProperty("name", out var n) ? n.GetString() ?? "" : ""; }
            catch (Exception e) when (e is IOException or JsonException or InvalidOperationException or UnauthorizedAccessException) { }
            if (name.Length == 0) name = Path.GetFileName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)));
        }
        var safe = Safe(name);
        return safe.Length == 0 ? "Game" : safe;
    }

    static string Safe(string name) => string.Concat(name.Where(c => char.IsLetterOrDigit(c) || c is '-' or '_' or ' ')).Trim();

    internal static string? PathOf(string slot) => Safe(slot) is { Length: > 0 } safe ? Path.Combine(Folder, safe + ".save") : null;

    public static bool Exists(string slot) => PathOf(slot) is { } path && (File.Exists(path) || File.Exists(path + ".bak"));

    /// <summary>Deletes a saved game. Works in menus and in the editor too.</summary>
    public static bool Delete(string slot)
    {
        if (PathOf(slot) is not { } path || !Exists(slot)) return false;
        try { File.Delete(path); File.Delete(path + ".bak"); CloudSaves.Deleted(path); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Error($"Couldn't delete the saved game \"{slot}\": {e.Message}"); return false; }
    }

    /// <summary>The saved games, newest first.</summary>
    public static IReadOnlyList<SavedSlot> Slots
    {
        get
        {
            if (!Directory.Exists(Folder)) return [];
            var slots = new List<SavedSlot>();
            foreach (var name in Directory.EnumerateFiles(Folder).Select(f => f.EndsWith(".bak", StringComparison.Ordinal) ? f[..^4] : f).Where(f => f.EndsWith(".save", StringComparison.Ordinal)).Distinct().Select(f => Path.GetFileNameWithoutExtension(f)!))
                if (Read(name, quiet: true) is { } data)
                    slots.Add(new(name, data.Scene, string.IsNullOrWhiteSpace(data.Title) ? data.Scene : data.Title, data.SavedUtc.ToLocalTime(), TimeSpan.FromSeconds(data.PlaySeconds), SizeOf(name)));
            return [.. slots.OrderByDescending(s => s.SavedAt)];
        }
    }

    /// <summary>What is in a saved game, without loading it; null when it can't be read.</summary>
    public static SavedData? Open(string slot) => Read(slot);

    static long SizeOf(string slot) => PathOf(slot) is { } path && File.Exists(path) ? new FileInfo(path).Length : 0;

    /// <summary>The name of the newest saved game, or null when there are none: what "Continue" loads.</summary>
    public static string? Newest => Slots.FirstOrDefault()?.Name;

    /// <summary>Writes beside the old file and then swaps them, keeping the old one as a spare: a crash or a full disk never costs the player both.</summary>
    internal static void Write(string path, SavedData data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        using (var file = File.Create(temp))
        {
            JsonSerializer.Serialize(file, data, SceneFile.Options);
            file.Flush(flushToDisk: true);
        }
        if (File.Exists(path)) File.Move(path, path + ".bak", overwrite: true);
        File.Move(temp, path, overwrite: true);
        CloudSaves.Saved(path);
    }

    /// <summary>A saved game's contents, or the spare's when the file is damaged; null when neither can be read.</summary>
    internal static SavedData? Read(string slot, bool quiet = false)
    {
        if (PathOf(slot) is not { } path) return null;
        foreach (var file in new[] { path, path + ".bak" })
        {
            if (!File.Exists(file)) continue;
            try
            {
                using var stream = File.OpenRead(file);
                var data = JsonSerializer.Deserialize<SavedData>(stream, SceneFile.Options) ?? throw new JsonException("The file is empty.");
                if (data.Version > SavedData.Current) throw new InvalidDataException("It was saved by a newer version of the game.");
                if (file != path && !quiet) Log.Warning($"The saved game \"{slot}\" is damaged; its spare, from the save before, was used.");
                return data;
            }
            catch (Exception e) when (e is IOException or JsonException or InvalidDataException or UnauthorizedAccessException or NotSupportedException)
            {
                if (!quiet) Log.Warning($"Couldn't read the saved game \"{Path.GetFileName(file)}\": {e.Message}");
            }
        }
        return null;
    }
}

/// <summary>What is in a save file.</summary>
public sealed class SavedData
{
    public const int Current = 1;

    public int Version { get; set; } = Current;
    public DateTime SavedUtc { get; set; }

    /// <summary>The scene the game was in: its name, and its file in the project.</summary>
    public string Scene { get; set; } = "";
    public string? ScenePath { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Title { get; set; }
    public double PlaySeconds { get; set; }
    public Dictionary<string, JsonElement> Values { get; set; } = [];
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Dialogue { get; set; }

    /// <summary>What is known of each scene, by name: the one being played, and those left with something to remember.</summary>
    public Dictionary<string, SavedScene> Scenes { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class SavedScene
{
    /// <summary>By the object's id.</summary>
    public Dictionary<Guid, SavedObject> Objects { get; set; } = [];

    /// <summary>Objects that weren't in the scene's file: made while playing.</summary>
    public List<SavedMade> Made { get; set; } = [];

    /// <summary>Objects of the scene's file that were destroyed.</summary>
    public List<Guid> Gone { get; set; } = [];
}
