using System.Text.Json;
using System.Text.RegularExpressions;

namespace Geewiz.Core;

/// <summary>A project asset's stable identity and the other assets its file refers to.</summary>
public sealed record AssetRecord(
    Guid Id,
    string Path,
    string Importer,
    IReadOnlyDictionary<string, string> Settings,
    IReadOnlyList<Guid> Dependencies);

/// <summary>
/// Stable identities for files under Assets/. Each asset has a small <c>.meta</c> sidecar; the database can
/// resolve paths in either direction and answer dependency and reverse-dependency questions.
/// </summary>
public sealed class AssetDatabase
{
    public const string MetaExtension = ".meta";

    static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    static readonly HashSet<string> TextFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        ".anim", ".animator", ".asset", ".cs", ".graph", ".htn", ".json", ".layout", ".prefab", ".preset", ".scene", ".terrainstyle", ".shader", ".txt", ".universe", ".xml", ".yaml", ".yml",
    };

    readonly Dictionary<Guid, AssetRecord> _byId = [];
    readonly Dictionary<string, AssetRecord> _byPath = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<Guid, List<Guid>> _usedBy = [];

    public AssetDatabase(string projectRoot) => Root = System.IO.Path.GetFullPath(projectRoot);

    public string Root { get; }
    public IReadOnlyCollection<AssetRecord> Assets => _byId.Values;

    /// <summary>
    /// Folders whose contents belong to one thing and aren't assets of their own: a terrain's folder of tiles ("Hills.terrain") would otherwise get a sidecar
    /// for every tile.
    /// </summary>
    public const string OpaqueFolderExtension = ".terrain";

    static bool InOpaqueFolder(string file, string assetsFolder)
    {
        var relative = System.IO.Path.GetRelativePath(assetsFolder, System.IO.Path.GetDirectoryName(file) ?? assetsFolder);
        return relative.Split(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar)
            .Any(part => part.EndsWith(OpaqueFolderExtension, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Creates missing sidecars, repairs invalid or duplicate ids, and rebuilds dependencies.</summary>
    public void Refresh()
    {
        _byId.Clear();
        _byPath.Clear();
        _usedBy.Clear();

        var folder = System.IO.Path.Combine(Root, "Assets");
        if (!Directory.Exists(folder)) return;

        foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
                     .Where(p => !IsMeta(p) && !InOpaqueFolder(p, folder)).Order(StringComparer.Ordinal))
        {
            var path = Relative(file);
            var meta = ReadMeta(file);
            if (!Guid.TryParseExact(meta?.Guid, "N", out var id) || _byId.ContainsKey(id)) id = Guid.NewGuid();
            var record = new AssetRecord(id, path, meta?.Importer ?? ImporterFor(file), meta?.Settings ?? new Dictionary<string, string>(), []);
            _byId.Add(id, record);
            _byPath.Add(path, record);
        }

        // Resolve the old, human-readable paths once and persist stable ids beside the asset. Existing project
        // formats remain readable; importers can migrate individual fields to ids over time.
        var paths = _index = new PathIndex(_byPath.Keys);
        foreach (var current in _byPath.Values.ToArray())
        {
            var full = Full(current.Path);
            var dependencies = TextFiles.Contains(System.IO.Path.GetExtension(full))
                ? ReadDependencies(full, current.Path, paths)
                : [];
            var updated = current with { Dependencies = dependencies };
            _byPath[current.Path] = updated;
            _byId[current.Id] = updated;
            WriteMeta(full, updated);
        }

        foreach (var asset in _byId.Values)
            foreach (var dependency in asset.Dependencies)
            {
                if (!_usedBy.TryGetValue(dependency, out var users)) _usedBy[dependency] = users = [];
                users.Add(asset.Id);
            }
    }

    PathIndex? _index;

    /// <summary>
    /// Brings the database up to date after these files changed (full paths, as a file watcher reports them), doing only what they need:
    /// assets that are still where they were are read again (their sidecar, and what they mention). Anything else (a file added, removed or
    /// moved, a folder, a sidecar whose id changed) can change what other files point at, so it does a full <see cref="Refresh"/>.
    /// Returns the assets read again, or null after a full refresh. Files that came and went in between (an editor's temporary file) are ignored.
    /// </summary>
    public IReadOnlyList<AssetRecord>? Update(IEnumerable<string> changedFiles)
    {
        var folder = System.IO.Path.Combine(Root, "Assets");
        if (_index is null || !Directory.Exists(folder)) { Refresh(); return null; }
        var touched = new Dictionary<string, AssetRecord>(StringComparer.OrdinalIgnoreCase);
        foreach (var changed in changedFiles.Select(System.IO.Path.GetFullPath).Distinct())
        {
            var asset = IsMeta(changed) ? changed[..^MetaExtension.Length] : changed;
            var relative = Relative(asset);
            if (relative.StartsWith("..", StringComparison.Ordinal) || System.IO.Path.IsPathRooted(relative)) continue;   // outside Assets
            if (InOpaqueFolder(asset, folder)) continue;                                                                    // a terrain's tiles: not assets of their own
            var exists = File.Exists(asset);
            if (Directory.Exists(asset)) { Refresh(); return null; }
            if (_byPath.TryGetValue(relative, out var record))
            {
                if (!exists) { Refresh(); return null; }                                                                   // removed
                if (Guid.TryParseExact(ReadMeta(asset)?.Guid, "N", out var id) && id != record.Id) { Refresh(); return null; } // its id was changed
                touched[relative] = record;
            }
            else if (exists || _byPath.Keys.Any(k => k.StartsWith(relative + "/", StringComparison.OrdinalIgnoreCase))) { Refresh(); return null; } // new, or a folder gone
        }

        var updated = new List<AssetRecord>();
        foreach (var record in touched.Values)
        {
            var full = Full(record.Path);
            var meta = ReadMeta(full);
            var fresh = record with
            {
                Importer = meta?.Importer ?? ImporterFor(full),
                Settings = meta?.Settings ?? new Dictionary<string, string>(),
                Dependencies = TextFiles.Contains(System.IO.Path.GetExtension(full)) ? ReadDependencies(full, record.Path, _index) : [],
            };
            _byPath[record.Path] = fresh;
            _byId[record.Id] = fresh;
            WriteMeta(full, fresh);
            updated.Add(fresh);
        }
        if (updated.Count > 0)
        {
            _usedBy.Clear();
            foreach (var asset in _byId.Values)
                foreach (var dependency in asset.Dependencies)
                {
                    if (!_usedBy.TryGetValue(dependency, out var users)) _usedBy[dependency] = users = [];
                    users.Add(asset.Id);
                }
        }
        return updated;
    }

    public AssetRecord? Find(Guid id) => _byId.GetValueOrDefault(id);
    public AssetRecord? Find(string projectPath) => _byPath.GetValueOrDefault(Normalize(projectPath));
    public string? PathOf(Guid id) => Find(id)?.Path;
    public Guid? IdOf(string projectPath) => Find(projectPath)?.Id;

    /// <summary>Updates importer settings in the sidecar. The next pipeline pass will reimport the asset.</summary>
    public bool SetSettings(Guid id, IReadOnlyDictionary<string, string> settings)
    {
        if (Find(id) is not { } asset) return false;
        var updated = asset with { Settings = new Dictionary<string, string>(settings, StringComparer.Ordinal) };
        _byId[id] = updated;
        _byPath[asset.Path] = updated;
        WriteMeta(Full(asset.Path), updated);
        return true;
    }

    public IReadOnlyList<AssetRecord> DependenciesOf(Guid id) => Find(id) is { } asset
        ? [.. asset.Dependencies.Select(Find).OfType<AssetRecord>()]
        : [];

    public IReadOnlyList<AssetRecord> UsedBy(Guid id) => _usedBy.TryGetValue(id, out var users)
        ? [.. users.Select(Find).OfType<AssetRecord>().OrderBy(a => a.Path, StringComparer.Ordinal)]
        : [];

    /// <summary>Moves a file's sidecar after the file itself has been moved. Folders already carry their sidecars.</summary>
    public static void MoveSidecar(string source, string destination)
    {
        var from = MetaPath(source);
        if (!File.Exists(from)) return;
        var to = MetaPath(destination);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(to)!);
        File.Move(from, to);
    }

    /// <summary>Sidecars must not be copied: a duplicate is a new asset and receives a new id on refresh.</summary>
    public static bool IsMeta(string path) => path.EndsWith(MetaExtension, StringComparison.OrdinalIgnoreCase);
    public static string MetaPath(string assetPath) => assetPath + MetaExtension;

    /// <summary>Every asset's project path, for finding them in a file's text without trying each one against it.</summary>
    sealed class PathIndex
    {
        public readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> Lookup;
        public readonly int[] Lengths; // the lengths paths have, shortest first

        public PathIndex(IEnumerable<string> paths)
        {
            var set = new HashSet<string>(paths, StringComparer.Ordinal);
            Lookup = set.GetAlternateLookup<ReadOnlySpan<char>>();
            Lengths = [.. set.Select(p => p.Length).Distinct().Order()];
        }
    }

    /// <summary>
    /// The assets a text file mentions, by project path (standing on its own: not part of a longer path or name) or by id (32 hex
    /// digits, or the dashed form). One pass over the text: each place a path could start ("Assets/") is looked up at each length
    /// paths have, and each run of hex digits is read for ids, instead of trying every asset against the text.
    /// </summary>
    List<Guid> ReadDependencies(string file, string ownPath, PathIndex paths)
    {
        string text;
        try { text = File.ReadAllText(file); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }

        var ids = new HashSet<Guid>();
        for (var at = text.IndexOf("Assets/", StringComparison.Ordinal); at >= 0; at = text.IndexOf("Assets/", at + 1, StringComparison.Ordinal))
        {
            if (at > 0 && IsPathChar(text[at - 1])) continue;
            foreach (var length in paths.Lengths)
            {
                if (at + length > text.Length) break;
                if (at + length < text.Length && IsPathChar(text[at + length])) continue;
                if (paths.Lookup.TryGetValue(text.AsSpan(at, length), out var path) && !path.Equals(ownPath, StringComparison.OrdinalIgnoreCase)
                    && _byPath.TryGetValue(path, out var target))
                    ids.Add(target.Id);
            }
        }
        foreach (var id in GuidsIn(text))
            if (_byId.TryGetValue(id, out var target) && !target.Path.Equals(ownPath, StringComparison.OrdinalIgnoreCase)) ids.Add(id);
        return [.. ids.Order()];
    }

    /// <summary>What may sit right next to a path in text without being part of it (a path is only found standing on its own).</summary>
    static bool IsPathChar(char c) => char.IsAsciiLetterOrDigit(c) || c is '_' or '.' or '/' or '-';

    /// <summary>Every id written in the text, as 32 hex digits or in the dashed form, anywhere (inside longer runs too).</summary>
    public static HashSet<Guid> GuidsIn(string text)
    {
        var found = new HashSet<Guid>();
        var i = 0;
        while (i < text.Length)
        {
            if (!(char.IsAsciiHexDigit(text[i]) || text[i] == '-')) { i++; continue; }
            var start = i;
            while (i < text.Length && (char.IsAsciiHexDigit(text[i]) || text[i] == '-')) i++;
            var run = text.AsSpan(start, i - start);
            if (run.Length < 32) continue;
            for (var k = 0; k + 32 <= run.Length; k++)
                if (Guid.TryParseExact(run.Slice(k, 32), "N", out var id)) found.Add(id);
            for (var k = 0; k + 36 <= run.Length; k++)
                if (run[k + 8] == '-' && run[k + 13] == '-' && run[k + 18] == '-' && run[k + 23] == '-' && Guid.TryParseExact(run.Slice(k, 36), "D", out var id))
                    found.Add(id);
        }
        return found;
    }

    /// <summary>
    /// Changes an asset file's settings in its sidecar (made if there isn't one yet) without a database, for tools that have only the file. A database that is open reads the sidecar again when it
    /// next looks at the file.
    /// </summary>
    public static void EditSettings(string file, Func<IReadOnlyDictionary<string, string>, IReadOnlyDictionary<string, string>> change)
    {
        var meta = ReadMeta(file);
        var id = Guid.TryParseExact(meta?.Guid, "N", out var known) ? known : Guid.NewGuid();
        var settings = change(meta?.Settings ?? new Dictionary<string, string>());
        var dependencies = (meta?.Dependencies ?? []).Select(d => Guid.TryParseExact(d, "N", out var g) ? g : (Guid?)null).OfType<Guid>().ToList();
        WriteMeta(file, new AssetRecord(id, file, meta?.Importer ?? ImporterFor(file), new Dictionary<string, string>(settings), dependencies));
    }

    static MetaFile? ReadMeta(string asset)
    {
        try
        {
            var path = MetaPath(asset);
            return File.Exists(path) ? JsonSerializer.Deserialize<MetaFile>(File.ReadAllText(path), Json) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    static void WriteMeta(string asset, AssetRecord record)
    {
        var meta = new MetaFile
        {
            Guid = record.Id.ToString("N"),
            Importer = record.Importer,
            Settings = new SortedDictionary<string, string>(record.Settings.ToDictionary(pair => pair.Key, pair => pair.Value), StringComparer.Ordinal),
            Dependencies = [.. record.Dependencies.Select(id => id.ToString("N"))],
        };
        var path = MetaPath(asset);
        var contents = JsonSerializer.Serialize(meta, Json) + "\n";
        try
        {
            if (!File.Exists(path) || File.ReadAllText(path) != contents) File.WriteAllText(path, contents);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    static string ImporterFor(string file) => System.IO.Path.GetExtension(file).TrimStart('.').ToLowerInvariant() switch
    {
        "png" or "jpg" or "jpeg" or "tga" or "bmp" or "gif" => "texture",
        "wav" or "ogg" or "mp3" => "audio",
        "fbx" or "obj" or "gltf" or "glb" => "model",
        "cs" => "script",
        "scene" => "scene",
        "prefab" => "prefab",
        "shader" => "shader",
        var extension when extension.Length > 0 => extension,
        _ => "file",
    };

    string Relative(string full) => Normalize(System.IO.Path.GetRelativePath(Root, full));
    string Full(string relative) => System.IO.Path.Combine(Root, relative.Replace('/', System.IO.Path.DirectorySeparatorChar));
    static string Normalize(string path) => path.Replace('\\', '/').TrimStart('/');

    sealed class MetaFile
    {
        public string Guid { get; set; } = "";
        public string Importer { get; set; } = "";
        public IReadOnlyDictionary<string, string> Settings { get; set; } = new Dictionary<string, string>();
        public List<string> Dependencies { get; set; } = [];
    }
}
