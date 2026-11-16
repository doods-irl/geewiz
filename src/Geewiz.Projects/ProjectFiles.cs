using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Geewiz.Projects;

/// <summary>project.json: marks a folder (or the root of a .geewiz) as a Geewiz project.</summary>
public sealed record ProjectManifest
{
    public const string FileName = "project.json";
    public const int CurrentFormat = 1;

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public int Format { get; init; } = CurrentFormat;
    public required string Name { get; init; }

    /// <summary>Stable identity, so a copy or moved project is still recognisably the same project.</summary>
    public string Id { get; init; } = Guid.NewGuid().ToString("N");

    public static string PathIn(string root) => Path.Combine(root, FileName);

    public static ProjectManifest? TryLoad(string root)
    {
        var path = PathIn(root);
        if (!File.Exists(path)) return null;
        var manifest = JsonSerializer.Deserialize<ProjectManifest>(File.ReadAllText(path), Json)
            ?? throw new InvalidDataException($"{path} is empty.");
        if (manifest.Format > CurrentFormat)
            throw new InvalidDataException($"{path} is format {manifest.Format}; this editor reads up to {CurrentFormat}.");
        return manifest;
    }

    public void Save(string root) => File.WriteAllText(PathIn(root), JsonSerializer.Serialize(this, Json) + "\n");
}

/// <summary>Which files belong to a project, and content hashing that ignores timestamps.</summary>
public static class ProjectFiles
{
    /// <summary>Folders that are never project content: version control, build output, the local cache.</summary>
    public static readonly IReadOnlySet<string> ExcludedFolders =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".git", ".svn", ".hg", "Library", "bin", "obj", ".vs", ".idea" };

    /// <summary>OS clutter and temp files that are never project content.</summary>
    public static readonly IReadOnlySet<string> ExcludedFiles =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".DS_Store", "Thumbs.db", "desktop.ini" };

    /// <summary>
    /// Every content file under <paramref name="root"/>, as '/'-separated relative paths in ordinal order
    /// (so archives and hashes come out identical on every machine).
    /// </summary>
    public static List<string> Enumerate(string root)
    {
        var files = new List<string>();
        Walk(root, "");
        files.Sort(StringComparer.Ordinal);
        return files;

        void Walk(string directory, string prefix)
        {
            foreach (var file in Directory.EnumerateFiles(directory))
            {
                var name = Path.GetFileName(file);
                if (!ExcludedFiles.Contains(name) && !name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
                    files.Add(prefix + name);
            }
            foreach (var sub in Directory.EnumerateDirectories(directory))
            {
                var name = Path.GetFileName(sub);
                if (ExcludedFolders.Contains(name)) continue;
                if (new DirectoryInfo(sub).LinkTarget is not null) continue; // don't follow symlinked folders out of the project
                Walk(sub, prefix + name + "/");
            }
        }
    }

    /// <summary>Folders (relative, '/'-separated) that contain no content files, so archives can keep them.</summary>
    public static List<string> EmptyFolders(string root)
    {
        var empty = new List<string>();
        Walk(root, "");
        empty.Sort(StringComparer.Ordinal);
        return empty;

        bool Walk(string directory, string prefix) // returns whether this folder has content
        {
            var hasContent = Directory.EnumerateFiles(directory).Any(f => !ExcludedFiles.Contains(Path.GetFileName(f)));
            foreach (var sub in Directory.EnumerateDirectories(directory))
            {
                var name = Path.GetFileName(sub);
                if (ExcludedFolders.Contains(name)) continue;
                var relative = prefix + name + "/";
                if (Walk(sub, relative)) hasContent = true;
                else empty.Add(relative);
            }
            return hasContent;
        }
    }

    /// <summary>
    /// A hash of the project's content (paths and bytes, not timestamps). Equal hashes mean nothing to save.
    /// </summary>
    public static string ContentHash(string root)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var relative in Enumerate(root))
        {
            hash.AppendData(Encoding.UTF8.GetBytes(relative));
            hash.AppendData([0]);
            hash.AppendData(FileHash(Path.Combine(root, relative)));
        }
        foreach (var folder in EmptyFolders(root))
        {
            hash.AppendData(Encoding.UTF8.GetBytes(folder));
            hash.AppendData([1]);
        }
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    public static byte[] FileHash(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return SHA256.HashData(stream);
    }

    /// <summary>
    /// Turns an archive entry path into a full path under <paramref name="root"/>, or null if it would escape
    /// it ("../", absolute paths, drive letters): archives from elsewhere must not write outside the project.
    /// </summary>
    public static string? SafeCombine(string root, string relative)
    {
        if (string.IsNullOrWhiteSpace(relative) || relative.Contains('\\') || relative.Contains(':') ||
            relative.StartsWith('/') || relative.Split('/').Any(part => part is ".." or "."))
            return null;

        var rootFull = Path.GetFullPath(root);
        var full = Path.GetFullPath(Path.Combine(rootFull, relative.Replace('/', Path.DirectorySeparatorChar)));
        return full.StartsWith(rootFull.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            ? full
            : null;
    }
}
