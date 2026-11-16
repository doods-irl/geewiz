using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace Geewiz.Projects;

/// <param name="Path">Relative to the project root, '/'-separated; where the file lands when imported.</param>
public sealed record PackageFile(string Path, long Size, string Sha256);

/// <summary>package.json inside a .gwpkg.</summary>
public sealed record PackageManifest
{
    public const string FileName = "package.json";
    public const string FilesFolder = "files/";
    public const int CurrentFormat = 1;

    public int Format { get; init; } = CurrentFormat;
    public required string Name { get; init; }

    /// <summary>The project it was exported from, for information.</summary>
    public string? SourceProject { get; init; }

    public required List<PackageFile> Files { get; init; }
}

public enum ImportStatus
{
    /// <summary>The file doesn't exist in the project yet.</summary>
    New,
    /// <summary>The project has this file with different content; importing overwrites it.</summary>
    Changed,
    /// <summary>The project already has exactly this file.</summary>
    Identical,
}

public sealed record ImportItem(PackageFile File, ImportStatus Status)
{
    /// <summary>
    /// Scripts run code: editor scripts (in an Editor folder) as soon as they're imported, game scripts in Play mode.
    /// </summary>
    public bool IsEditorScript => File.Path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// .gwpkg: a bundle of project files to move between projects (the Geewiz take on a .unitypackage).
/// Files keep their project-relative paths, so importing puts them where they were.
/// </summary>
public static class Package
{
    public const string Extension = ".gwpkg";

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    /// <summary>
    /// Expands <paramref name="selection"/> (files and folders, relative to the project) into the files a
    /// package would contain: folders contribute every content file under them.
    /// </summary>
    public static List<string> ResolveSelection(string projectRoot, IEnumerable<string> selection)
    {
        var all = ProjectFiles.Enumerate(projectRoot);
        var chosen = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var raw in selection)
        {
            var item = raw.Replace('\\', '/').Trim('/');
            if (item.Length == 0) chosen.UnionWith(all);
            else if (all.Contains(item)) chosen.Add(item);
            else chosen.UnionWith(all.Where(f => f.StartsWith(item + "/", StringComparison.Ordinal)));
        }
        chosen.Remove(ProjectManifest.FileName); // a package never replaces the target's project.json
        return [.. chosen];
    }

    /// <summary>Writes a .gwpkg with <paramref name="files"/> (from <see cref="ResolveSelection"/>). Deterministic, like project archives.</summary>
    public static PackageManifest Export(string projectRoot, IReadOnlyList<string> files, string packagePath, string name)
    {
        if (files.Count == 0) throw new ArgumentException("Choose at least one file to export.", nameof(files));

        var manifest = new PackageManifest
        {
            Name = name,
            SourceProject = ProjectManifest.TryLoad(projectRoot)?.Name,
            Files = [.. files.Select(f =>
            {
                var full = Path.Combine(projectRoot, f);
                return new PackageFile(f, new FileInfo(full).Length, Convert.ToHexStringLower(ProjectFiles.FileHash(full)));
            })],
        };

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(packagePath))!);
        var temp = packagePath + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write))
            {
                // No timestamps anywhere, so exporting the same files twice gives identical packages.
                var manifestBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(manifest, Json) + "\n");
                ProjectArchive.WriteZip(stream, projectRoot, files, [], PackageManifest.FilesFolder, [(PackageManifest.FileName, manifestBytes)]);
            }
            File.Move(temp, packagePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
        return manifest;
    }

    public static PackageManifest ReadManifest(string packagePath)
    {
        using var zip = ZipFile.OpenRead(packagePath);
        return ReadManifest(zip, packagePath);
    }

    static PackageManifest ReadManifest(ZipArchive zip, string packagePath)
    {
        var entry = zip.GetEntry(PackageManifest.FileName)
            ?? throw new InvalidDataException($"{Path.GetFileName(packagePath)} isn't a Geewiz package (no {PackageManifest.FileName}).");
        using var stream = entry.Open();
        var manifest = JsonSerializer.Deserialize<PackageManifest>(stream, Json)
            ?? throw new InvalidDataException($"{Path.GetFileName(packagePath)} has an empty manifest.");
        if (manifest.Format > PackageManifest.CurrentFormat)
            throw new InvalidDataException($"{Path.GetFileName(packagePath)} is package format {manifest.Format}; this editor reads up to {PackageManifest.CurrentFormat}.");

        foreach (var file in manifest.Files)
        {
            if (ProjectFiles.SafeCombine("/project", file.Path) is null || file.Path == ProjectManifest.FileName)
                throw new InvalidDataException($"{Path.GetFileName(packagePath)} contains an unsafe path: {file.Path}");
            if (zip.GetEntry(PackageManifest.FilesFolder + file.Path) is null)
                throw new InvalidDataException($"{Path.GetFileName(packagePath)} is missing {file.Path}.");
        }
        return manifest;
    }

    /// <summary>What importing into <paramref name="projectRoot"/> would do to each file.</summary>
    public static List<ImportItem> PlanImport(string packagePath, string projectRoot)
    {
        var manifest = ReadManifest(packagePath);
        return [.. manifest.Files.Select(file =>
        {
            var target = ProjectFiles.SafeCombine(projectRoot, file.Path)!;
            if (!File.Exists(target)) return new ImportItem(file, ImportStatus.New);
            var same = new FileInfo(target).Length == file.Size && Convert.ToHexStringLower(ProjectFiles.FileHash(target)) == file.Sha256;
            return new ImportItem(file, same ? ImportStatus.Identical : ImportStatus.Changed);
        })];
    }

    /// <summary>
    /// Writes the chosen files (by package path) into the project. Each file is written to a temp file and
    /// moved into place, and checked against the manifest's hash. Returns the number of files written.
    /// </summary>
    public static int Import(string packagePath, string projectRoot, IReadOnlySet<string> paths)
    {
        using var zip = ZipFile.OpenRead(packagePath);
        var manifest = ReadManifest(zip, packagePath);
        var written = 0;

        foreach (var file in manifest.Files.Where(f => paths.Contains(f.Path)))
        {
            var target = ProjectFiles.SafeCombine(projectRoot, file.Path)!;
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            var temp = target + ".tmp";
            try
            {
                zip.GetEntry(PackageManifest.FilesFolder + file.Path)!.ExtractToFile(temp, overwrite: true);
                if (Convert.ToHexStringLower(ProjectFiles.FileHash(temp)) != file.Sha256)
                    throw new InvalidDataException($"{file.Path} in {Path.GetFileName(packagePath)} is corrupt (hash mismatch).");
                File.SetLastWriteTimeUtc(temp, DateTime.UtcNow);
                File.Move(temp, target, overwrite: true);
                written++;
            }
            finally
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
        }
        return written;
    }
}
