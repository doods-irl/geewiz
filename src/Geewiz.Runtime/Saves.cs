using System.IO.Compression;
using System.Text.Json;

namespace Geewiz;

public readonly record struct SaveInfo(string Slot, int Version, DateTime SavedUtc, long Bytes);

/// <summary>Atomic, versioned JSON save slots with optional gzip compression and migration.</summary>
public static class Saves
{
    sealed record Envelope<T>(int Version, DateTime SavedUtc, T Data);
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, IncludeFields = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    public static string Root { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create), "Geewiz", "Saves");

    public static void Save<T>(string slot, T data, int version = 1, bool compressed = false)
    {
        Directory.CreateDirectory(Root); var path = PathOf(slot, compressed); var temp = path + ".tmp";
        using (var file = File.Create(temp))
        {
            Stream output = compressed ? new GZipStream(file, CompressionLevel.SmallestSize, leaveOpen: false) : file;
            using (output) JsonSerializer.Serialize(output, new Envelope<T>(version, DateTime.UtcNow, data), Json);
        }
        File.Move(temp, path, overwrite: true);
    }

    public static T? Load<T>(string slot, Func<int, JsonElement, T>? migrate = null)
    {
        var path = Existing(slot); if (path is null) return default;
        using var file = File.OpenRead(path); Stream input = path.EndsWith(".gz", StringComparison.Ordinal) ? new GZipStream(file, CompressionMode.Decompress) : file;
        using (input) using (var document = JsonDocument.Parse(input))
        {
            var root = document.RootElement; var version = root.GetProperty("version").GetInt32(); var data = root.GetProperty("data");
            return migrate is null ? data.Deserialize<T>(Json) : migrate(version, data);
        }
    }

    public static bool Exists(string slot) => Existing(slot) is not null;
    public static bool Delete(string slot)
    {
        var found = false;
        foreach (var path in new[] { PathOf(slot, false), PathOf(slot, true) }) if (File.Exists(path)) { File.Delete(path); found = true; }
        return found;
    }
    public static IReadOnlyList<SaveInfo> List()
    {
        if (!Directory.Exists(Root)) return [];
        var result = new List<SaveInfo>();
        foreach (var path in Directory.EnumerateFiles(Root, "*.save*"))
        {
            try
            {
                using var file = File.OpenRead(path); Stream input = path.EndsWith(".gz", StringComparison.Ordinal) ? new GZipStream(file, CompressionMode.Decompress) : file;
                using (input) using (var document = JsonDocument.Parse(input))
                    result.Add(new SaveInfo(Path.GetFileName(path).Split(".save", 2)[0], document.RootElement.GetProperty("version").GetInt32(), document.RootElement.GetProperty("savedUtc").GetDateTime(), new FileInfo(path).Length));
            }
            catch { }
        }
        return result.OrderByDescending(s => s.SavedUtc).ToList();
    }
    static string? Existing(string slot) => new[] { PathOf(slot, false), PathOf(slot, true) }.FirstOrDefault(File.Exists);
    static string PathOf(string slot, bool compressed)
    {
        var safe = string.Concat(slot.Where(c => char.IsLetterOrDigit(c) || c is '-' or '_'));
        if (safe.Length == 0) throw new ArgumentException("A save slot needs a file-safe name.", nameof(slot));
        return Path.Combine(Root, safe + ".save" + (compressed ? ".gz" : ""));
    }
}
