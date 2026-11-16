using System.IO.Compression;
using System.Security.Cryptography;

namespace Geewiz.Projects;

/// <summary>
/// The .geewiz single-file form of a project: a zip of the project folder's content.
/// Archives are deterministic: entries in ordinal path order, fixed timestamps, no OS metadata. Packing
/// the same content twice gives byte-identical files, so they don't churn in version control or sync tools.
/// </summary>
public static class ProjectArchive
{
    public const string Extension = ".geewiz";

    /// <summary>All entries get this timestamp (zip can't store earlier than 1980).</summary>
    static readonly DateTimeOffset FixedTimestamp = new(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public static bool IsArchivePath(string path) => path.EndsWith(Extension, StringComparison.OrdinalIgnoreCase);

    /// <summary>Packs <paramref name="root"/> into <paramref name="zipPath"/>, replacing it atomically. Returns the zip's SHA-256.</summary>
    public static string Pack(string root, string zipPath)
    {
        if (ProjectManifest.TryLoad(root) is null)
            throw new InvalidDataException($"{root} isn't a Geewiz project (no {ProjectManifest.FileName}).");

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(zipPath))!);
        var temp = zipPath + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write))
                WriteZip(stream, root, ProjectFiles.Enumerate(root), ProjectFiles.EmptyFolders(root), prefix: "");
            var hash = FileSha256(temp);
            File.Move(temp, zipPath, overwrite: true);
            return hash;
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    /// <summary>
    /// Writes <paramref name="files"/> (relative to <paramref name="root"/>) under <paramref name="prefix"/> in
    /// the archive, plus empty folder entries. project.json / package.json go first when present.
    /// </summary>
    internal static void WriteZip(Stream output, string root, IReadOnlyList<string> files, IReadOnlyList<string> emptyFolders,
        string prefix, IEnumerable<(string Name, byte[] Content)>? leadingEntries = null)
    {
        using var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);

        foreach (var (name, content) in leadingEntries ?? [])
        {
            using var entry = Entry(zip, name).Open();
            entry.Write(content);
        }

        var ordered = files.OrderBy(f => f == ProjectManifest.FileName ? 0 : 1).ThenBy(f => f, StringComparer.Ordinal);
        foreach (var relative in ordered)
        {
            using var source = new FileStream(Path.Combine(root, relative), FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var entry = Entry(zip, prefix + relative).Open();
            source.CopyTo(entry);
        }

        foreach (var folder in emptyFolders) Entry(zip, prefix + folder, CompressionLevel.NoCompression);
    }

    static ZipArchiveEntry Entry(ZipArchive zip, string name, CompressionLevel level = CompressionLevel.Optimal)
    {
        var entry = zip.CreateEntry(name, level);
        entry.LastWriteTime = FixedTimestamp;
        entry.ExternalAttributes = 0;
        return entry;
    }

    /// <summary>Extracts a .geewiz into <paramref name="destination"/> (which must be empty or missing).</summary>
    public static void Unpack(string zipPath, string destination)
    {
        if (Directory.Exists(destination) && Directory.EnumerateFileSystemEntries(destination).Any())
            throw new IOException($"{destination} isn't empty.");
        Directory.CreateDirectory(destination);

        using var zip = ZipFile.OpenRead(zipPath);
        if (zip.GetEntry(ProjectManifest.FileName) is null)
            throw new InvalidDataException($"{zipPath} isn't a Geewiz project (no {ProjectManifest.FileName} inside).");

        foreach (var entry in zip.Entries)
        {
            var target = ProjectFiles.SafeCombine(destination, entry.FullName.TrimEnd('/'))
                ?? throw new InvalidDataException($"{zipPath} contains an unsafe path: {entry.FullName}");

            if (entry.FullName.EndsWith('/'))
            {
                Directory.CreateDirectory(target);
                continue;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            entry.ExtractToFile(target, overwrite: false);
            File.SetLastWriteTimeUtc(target, DateTime.UtcNow); // not the archive's fixed 1980 timestamp
        }
    }

    /// <summary>Copies a project's content (not its .git, Library or build output) into a new folder.</summary>
    public static void CopyProject(string root, string destination)
    {
        if (Directory.Exists(destination) && Directory.EnumerateFileSystemEntries(destination).Any())
            throw new IOException($"{destination} isn't empty.");
        foreach (var relative in ProjectFiles.Enumerate(root))
        {
            var target = Path.Combine(destination, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(Path.Combine(root, relative), target);
        }
        foreach (var folder in ProjectFiles.EmptyFolders(root)) Directory.CreateDirectory(Path.Combine(destination, folder));
    }

    /// <summary>
    /// A readable listing of a .geewiz or .gwpkg: one line per entry with size and a short content hash.
    /// Used as a git "textconv" so diffs of committed archives show which files changed.
    /// </summary>
    public static IEnumerable<string> List(string zipPath)
    {
        using var zip = ZipFile.OpenRead(zipPath);
        foreach (var entry in zip.Entries.OrderBy(e => e.FullName, StringComparer.Ordinal))
        {
            if (entry.FullName.EndsWith('/'))
            {
                yield return entry.FullName;
                continue;
            }
            using var stream = entry.Open();
            var hash = Convert.ToHexStringLower(SHA256.HashData(stream))[..12];
            yield return $"{entry.FullName}  {entry.Length} bytes  {hash}";
        }
    }

    public static string FileSha256(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }
}
