using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Geewiz.Core;

public enum AssetImportStatus { Imported, UpToDate, Failed }

/// <summary>The outcome of importing one source asset into the rebuildable Library cache.</summary>
public sealed record AssetImportResult(Guid Id, string Path, AssetImportStatus Status, IReadOnlyList<string> Artifacts, string? Error = null);

/// <summary>Creates deterministic, incremental artifacts in Library/Artifacts from the GUID asset database.</summary>
public sealed class AssetPipeline
{
    static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    readonly AssetDatabase _database;
    readonly string _library;
    readonly string _statePath;
    State _state;

    public AssetPipeline(AssetDatabase database)
    {
        _database = database;
        _library = System.IO.Path.Combine(database.Root, "Library", "Artifacts");
        _statePath = System.IO.Path.Combine(database.Root, "Library", "asset-imports.json");
        _state = LoadState();
    }

    /// <summary>Imports changed assets and returns every asset's status.</summary>
    public IReadOnlyList<AssetImportResult> ImportAll(bool force = false)
    {
        _database.Refresh();
        PruneRemovedAssets();
        var results = _database.Assets.OrderBy(a => a.Path, StringComparer.Ordinal).Select(a => Import(a.Id, force)).ToArray();
        SaveState();
        return results;
    }

    void PruneRemovedAssets()
    {
        var live = _database.Assets.Select(asset => Key(asset.Id)).ToHashSet(StringComparer.Ordinal);
        foreach (var removed in _state.Imports.Keys.Where(key => !live.Contains(key)).ToArray())
        {
            _state.Imports.Remove(removed);
            var folder = System.IO.Path.Combine(_library, removed);
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>Imports one asset. The default artifact is a byte-for-byte copy ready for typed importers to replace later.</summary>
    public AssetImportResult Import(Guid id, bool force = false)
    {
        if (_database.Find(id) is not { } asset)
            return new(id, "", AssetImportStatus.Failed, [], "The asset is not in the database.");

        var source = Full(asset.Path);
        try
        {
            var fingerprint = Fingerprint(source, asset);
            if (!force && _state.Imports.TryGetValue(Key(id), out var previous) && previous.Fingerprint == fingerprint &&
                previous.Artifacts.All(p => File.Exists(Full(p))))
                return new(id, asset.Path, AssetImportStatus.UpToDate, previous.Artifacts);

            var folder = System.IO.Path.Combine(_library, Key(id));
            Directory.CreateDirectory(folder);
            var artifact = System.IO.Path.Combine(folder, System.IO.Path.GetFileName(source));
            File.Copy(source, artifact, overwrite: true);
            var relativeArtifact = Relative(artifact);
            _state.Imports[Key(id)] = new ImportState(fingerprint, [relativeArtifact]);
            SaveState();
            return new(id, asset.Path, AssetImportStatus.Imported, [relativeArtifact]);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new(id, asset.Path, AssetImportStatus.Failed, [], e.Message);
        }
    }

    public string? ArtifactOf(Guid id) => _state.Imports.TryGetValue(Key(id), out var import)
        ? import.Artifacts.FirstOrDefault()
        : null;

    static string Fingerprint(string source, AssetRecord asset)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using (var stream = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            var buffer = new byte[64 * 1024];
            for (var read = stream.Read(buffer); read > 0; read = stream.Read(buffer)) hash.AppendData(buffer, 0, read);
        }
        hash.AppendData(Encoding.UTF8.GetBytes("\0" + asset.Importer + "\0pipeline-v1"));
        foreach (var (key, value) in asset.Settings.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            hash.AppendData(Encoding.UTF8.GetBytes("\0" + key + "=" + value));
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    State LoadState()
    {
        try
        {
            return File.Exists(_statePath)
                ? JsonSerializer.Deserialize<State>(File.ReadAllText(_statePath), Json) ?? new()
                : new();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return new(); }
    }

    void SaveState()
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(_statePath)!);
        File.WriteAllText(_statePath, JsonSerializer.Serialize(_state, Json) + "\n");
    }

    string Full(string relative) => System.IO.Path.Combine(_database.Root, relative.Replace('/', System.IO.Path.DirectorySeparatorChar));
    string Relative(string full) => System.IO.Path.GetRelativePath(_database.Root, full).Replace('\\', '/');
    static string Key(Guid id) => id.ToString("N");

    sealed class State
    {
        public SortedDictionary<string, ImportState> Imports { get; set; } = new(StringComparer.Ordinal);
    }

    sealed record ImportState(string Fingerprint, List<string> Artifacts);
}
