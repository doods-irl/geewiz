using Geewiz.Core;

namespace Geewiz.Editor.Host;

/// <summary>Files dragged in from outside (Finder) are copied into the project's assets.</summary>
public static class AssetImport
{
    /// <summary>
    /// Where dropped files go: the folder the Project panel is showing (if it's inside the project), else the project's
    /// Assets folder (made if it's missing).
    /// </summary>
    public static string TargetFolder(string projectRoot, string? shown)
    {
        if (shown is not null && Directory.Exists(shown) && IsInside(projectRoot, shown)) return shown;
        var assets = Path.Combine(projectRoot, "Assets");
        Directory.CreateDirectory(assets);
        return assets;
    }

    static bool IsInside(string root, string path)
    {
        var relative = Path.GetRelativePath(root, path);
        return !relative.StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(relative);
    }

    /// <summary>
    /// Copies a file, or a folder with everything in it, into <paramref name="folder"/>. An existing name is never
    /// overwritten: the copy gets " 1", " 2"... added. Returns the new path, or null if it couldn't be copied.
    /// </summary>
    public static string? Copy(string source, string folder)
    {
        try
        {
            var isFolder = Directory.Exists(source);
            if (!isFolder && !File.Exists(source)) { Log.Warning($"Couldn't import {source}: it no longer exists."); return null; }
            var name = Path.GetFileName(source.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            var target = Unique(folder, name, isFolder);
            if (isFolder) CopyFolder(source, target);
            else File.Copy(source, target);
            return target;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Error($"Couldn't import {source} into {folder}: {e}");
            return null;
        }
    }

    static string Unique(string folder, string name, bool isFolder)
    {
        var path = Path.Combine(folder, name);
        if (!File.Exists(path) && !Directory.Exists(path)) return path;
        var stem = isFolder ? name : Path.GetFileNameWithoutExtension(name);
        var extension = isFolder ? "" : Path.GetExtension(name);
        for (var n = 1; ; n++)
        {
            path = Path.Combine(folder, $"{stem} {n}{extension}");
            if (!File.Exists(path) && !Directory.Exists(path)) return path;
        }
    }

    static void CopyFolder(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var file in Directory.EnumerateFiles(source)) File.Copy(file, Path.Combine(target, Path.GetFileName(file)));
        foreach (var folder in Directory.EnumerateDirectories(source))
            if (!Path.GetFileName(folder).StartsWith('.')) CopyFolder(folder, Path.Combine(target, Path.GetFileName(folder)));
    }

    /// <summary>Imports each path into the folder, logging what happened. Returns the new paths.</summary>
    public static List<string> Import(IEnumerable<string> sources, string projectRoot, string? shown)
    {
        var folder = TargetFolder(projectRoot, shown);
        var imported = new List<string>();
        foreach (var source in sources)
        {
            if (Copy(source, folder) is not { } copied) continue;
            imported.Add(copied);
            Log.Info($"Imported {Path.GetFileName(source)} into {Path.GetRelativePath(projectRoot, folder).Replace('\\', '/')}.");
        }
        return imported;
    }
}
