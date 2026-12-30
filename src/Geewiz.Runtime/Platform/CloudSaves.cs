using System.Text.Json;
using Geewiz.Core;

namespace Geewiz;

/// <summary>
/// The player's saved games in the store's cloud (Project Settings &gt; Platform &gt; Cloud Saves), so they are on their other computers too. It looks after itself: they are brought together when the
/// game starts, the newer of two with the same name wins, and each save goes up as it's made. The one that is replaced stays beside it as a spare (.bak).
/// </summary>
public static class CloudSaves
{
    static bool On => PlatformSettings.Current is { CloudSaves: true, Backend: not PlatformBackend.Local } && Platform.Backend.HasCloud;

    /// <summary>The names that have been in the cloud, so one deleted on another computer isn't sent up again from here.</summary>
    static string KnownPath => Path.Combine(SavedGame.Folder, "cloud.json");

    static HashSet<string> Known()
    {
        try { return File.Exists(KnownPath) ? JsonSerializer.Deserialize<HashSet<string>>(File.ReadAllText(KnownPath)) ?? [] : []; }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return []; }
    }

    static void Remember(HashSet<string> names)
    {
        try { Directory.CreateDirectory(SavedGame.Folder); File.WriteAllText(KnownPath, JsonSerializer.Serialize(names.Order(StringComparer.Ordinal))); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Warning($"Cloud saves: couldn't write {KnownPath} ({e.Message})."); }
    }

    static DateTime? When(byte[]? file)
    {
        if (file is null) return null;
        try { return JsonSerializer.Deserialize<SavedData>(file, SceneFile.Options)?.SavedUtc; }
        catch (JsonException) { return null; }
    }

    /// <summary>Brings this computer's saved games and the cloud's together. Returns how many came down and went up.</summary>
    public static (int Down, int Up) Sync()
    {
        if (!On) return default;
        var (store, known) = (Platform.Backend, Known());
        var (down, up) = (0, 0);
        try
        {
            Directory.CreateDirectory(SavedGame.Folder);
            var there = store.CloudFiles.Where(IsSave).ToHashSet(StringComparer.Ordinal);
            var here = Directory.EnumerateFiles(SavedGame.Folder, "*.save").Select(f => Path.GetFileName(f)!).ToHashSet(StringComparer.Ordinal);
            foreach (var name in there.Union(here).ToList())
            {
                var path = Path.Combine(SavedGame.Folder, name);
                var mine = here.Contains(name) ? File.ReadAllBytes(path) : null;
                var theirs = there.Contains(name) ? store.ReadCloud(name) : null;
                var (mineAt, theirsAt) = (When(mine), When(theirs));
                // (One that can't be read never replaces one that can.)
                if (theirsAt is not null && (mineAt is null || theirsAt > mineAt))
                {
                    var temp = path + ".tmp";
                    File.WriteAllBytes(temp, theirs!);
                    if (mine is not null) File.Move(path, path + ".bak", overwrite: true);
                    File.Move(temp, path, overwrite: true);
                    (down, _) = (down + 1, known.Add(name));
                }
                else if (mineAt is not null && (theirsAt is null || mineAt > theirsAt))
                {
                    if (!there.Contains(name) && known.Contains(name)) continue;             // deleted on another computer: it stays here only
                    if (store.WriteCloud(name, mine!)) { up++; known.Add(name); }
                    else Log.Warning($"Cloud saves: {name} couldn't be sent to {store.Name}.");
                }
                else if (theirsAt is not null) known.Add(name);
            }
            Remember(known);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Warning($"Cloud saves: {e.Message}"); }
        if (down + up > 0) Log.Info($"Cloud saves: {down} from {store.Name}, {up} to it.");
        return (down, up);
    }

    // A plain file name only: nothing from the cloud is written outside the saves' folder.
    static bool IsSave(string name) => name.EndsWith(".save", StringComparison.Ordinal) && name == Path.GetFileName(name) && name.IndexOfAny(['/', '\\', ':']) < 0 && SavedGame.PathOf(name[..^5]) is { } path && Path.GetFileName(path) == name;

    internal static void Saved(string path)
    {
        if (!On) return;
        var name = Path.GetFileName(path);
        try
        {
            if (!Platform.Backend.WriteCloud(name, File.ReadAllBytes(path))) { Log.Warning($"Cloud saves: {name} couldn't be sent to {Platform.Name}; it is saved on this computer."); return; }
            var known = Known();
            if (known.Add(name)) Remember(known);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Warning($"Cloud saves: {e.Message}"); }
    }

    internal static void Deleted(string path) { if (On) Platform.Backend.DeleteCloud(Path.GetFileName(path)); }
}
