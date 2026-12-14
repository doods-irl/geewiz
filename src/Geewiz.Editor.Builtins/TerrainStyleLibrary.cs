using System.Diagnostics;
using Geewiz.Core;

namespace Geewiz.Editor.Builtins;

/// <summary>A terrain style the editor can offer: the editor's own, or a <c>.terrainstyle</c> file in the project.</summary>
/// <param name="File">The project-relative path of the file; null for a built-in style.</param>
public sealed record TerrainStyleEntry(TerrainStyleFile Style, string? File)
{
    public bool IsBuiltIn => File is null;
    public string Name => Style.Name;
}

/// <summary>
/// Where terrain styles live: the editor's four and <c>.terrainstyle</c> files anywhere under <c>Assets/</c>. A project's style with the same name as a built-in
/// one replaces it, so any of them can be changed by saving a copy into the project (the same overlay as <see cref="PresetLibrary"/>).
/// </summary>
public static class TerrainStyleLibrary
{
    /// <summary>Where saved styles go: <c>Assets/Terrain Styles/{Name}.terrainstyle</c>.</summary>
    public const string Folder = "Assets/Terrain Styles";

    static string? _scannedRoot;
    static long _scannedAt;
    static List<TerrainStyleEntry> _scanned = [];
    static readonly HashSet<string> Warned = [];

    /// <summary>Forgets what was read, so the next look sees the files as they are now.</summary>
    public static void Refresh() => _scannedRoot = null;

    /// <summary>Every style file in the project.</summary>
    public static IReadOnlyList<TerrainStyleEntry> ProjectFiles(IEditorContext editor)
    {
        var root = editor.Project.Root;
        if (root is null || !Directory.Exists(Path.Combine(root, "Assets"))) return [];
        if (_scannedRoot == root && Stopwatch.GetElapsedTime(_scannedAt).TotalSeconds < 0.5) return _scanned;

        var found = new List<TerrainStyleEntry>();
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "Assets"), "*" + TerrainStyleFile.Extension, SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            try
            {
                if (TerrainStyleFile.Parse(File.ReadAllText(file), Path.GetFileNameWithoutExtension(file), out var problem) is { } style) found.Add(new TerrainStyleEntry(style, relative));
                else if (Warned.Add($"{relative}|{File.GetLastWriteTimeUtc(file).Ticks}")) Log.Warning($"{relative}: {problem}");
            }
            catch (IOException) { }
        }
        (_scannedRoot, _scannedAt, _scanned) = (root, Stopwatch.GetTimestamp(), found);
        return found;
    }

    /// <summary>The styles to choose from: the editor's, with the project's replacing those of the same name, then the project's other ones.</summary>
    public static IReadOnlyList<TerrainStyleEntry> All(IEditorContext editor)
    {
        var project = ProjectFiles(editor);
        var result = new List<TerrainStyleEntry>();
        foreach (var builtIn in TerrainStyleFile.BuiltIn)
            result.Add(project.FirstOrDefault(p => string.Equals(p.Name, builtIn.Name, StringComparison.OrdinalIgnoreCase)) ?? new TerrainStyleEntry(builtIn, null));
        result.AddRange(project.Where(p => !result.Contains(p)).OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase));
        return result;
    }

    public static TerrainStyleEntry? Find(IEditorContext editor, string name) =>
        All(editor).FirstOrDefault(e => string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Saves a style as a file named after it and returns the path: over the project's file of that name if there is one (wherever it is), otherwise a new file in
    /// <see cref="Folder"/>. Null (with a warning) when there is no project or no usable name.
    /// </summary>
    public static string? Save(IEditorContext editor, TerrainStyleFile style)
    {
        if (editor.Project.Root is not { } root)
        {
            Log.Warning("Open a project to save styles in.");
            return null;
        }
        var name = string.Concat(style.Name.Trim().Where(c => !Path.GetInvalidFileNameChars().Contains(c)));
        if (name.Length == 0)
        {
            Log.Warning("Give the style a name to save it.");
            return null;
        }
        var existing = ProjectFiles(editor).FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        var path = existing?.File is { } relative ? Path.Combine(root, relative) : Path.Combine(root, Folder, name + TerrainStyleFile.Extension);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, (style with { Name = name }).ToText());
        Log.Info($"Saved {Path.GetRelativePath(root, path)}.");
        Refresh();
        return path;
    }

    /// <summary>Copies a built-in style into the project under its own name (so it replaces the editor's); an existing file is left as it is. Returns the path.</summary>
    public static string? CopyToAssets(IEditorContext editor, TerrainStyleFile style)
    {
        if (editor.Project.Root is { } root && File.Exists(Path.Combine(root, Folder, style.Name + TerrainStyleFile.Extension))) return Path.Combine(root, Folder, style.Name + TerrainStyleFile.Extension);
        return Save(editor, style);
    }
}
