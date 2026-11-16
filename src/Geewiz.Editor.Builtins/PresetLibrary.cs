using System.Diagnostics;
using Geewiz.Core;

namespace Geewiz.Editor.Builtins;

/// <summary>A preset the editor can offer: the editor's own, or a <c>.preset</c> file in the project (which replaces the editor's of the same name).</summary>
/// <param name="File">The project-relative path of the file; null for a built-in preset.</param>
public sealed record PresetEntry(ComponentPreset Preset, string? File)
{
    public bool IsBuiltIn => File is null;
    public string Name => Preset.Name;
}

/// <summary>
/// Where presets live: the editor's own (ready-made particle effects) and <c>.preset</c> files anywhere under <c>Assets/</c>.
/// A project's preset for the same component and name replaces the editor's, so any of them can be changed by copying it into the project.
/// </summary>
public static class PresetLibrary
{
    /// <summary>Where saved presets and copies of the editor's go: <c>Assets/Presets/{Component}/{Name}.preset</c>.</summary>
    public const string Folder = "Assets/Presets";

    // The project's files are read again at most twice a second, so a dropdown drawn every frame costs nothing.
    static string? _scannedRoot;
    static long _scannedAt;
    static List<PresetEntry> _scanned = [];
    static readonly HashSet<string> Warned = [];

    /// <summary>Forgets what was read, so the next look sees the files as they are now.</summary>
    public static void Refresh() => _scannedRoot = null;

    /// <summary>Every preset file in the project.</summary>
    public static IReadOnlyList<PresetEntry> ProjectFiles(IEditorContext editor)
    {
        var root = editor.Project.Root;
        if (root is null || !Directory.Exists(Path.Combine(root, "Assets"))) return [];
        if (_scannedRoot == root && Stopwatch.GetElapsedTime(_scannedAt).TotalSeconds < 0.5) return _scanned;

        var found = new List<PresetEntry>();
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "Assets"), "*" + ComponentPreset.Extension, SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            try
            {
                if (ComponentPreset.Parse(File.ReadAllText(file), Path.GetFileNameWithoutExtension(file), out var problem) is { } preset) found.Add(new PresetEntry(preset, relative));
                else if (Warned.Add($"{relative}|{File.GetLastWriteTimeUtc(file).Ticks}")) Log.Warning($"{relative}: {problem}"); // once per version of the file
            }
            catch (IOException) { }
        }
        (_scannedRoot, _scannedAt, _scanned) = (root, Stopwatch.GetTimestamp(), found);
        return found;
    }

    /// <summary>The presets for a component type: the editor's, with the project's replacing those of the same name, then the project's other ones.</summary>
    public static IReadOnlyList<PresetEntry> For(IEditorContext editor, Type component)
    {
        var project = ProjectFiles(editor).Where(p => p.Preset.Component == component.Name).ToList();
        var result = new List<PresetEntry>();
        foreach (var builtIn in ComponentPreset.BuiltIn.Where(p => p.Component == component.Name))
            result.Add(project.FirstOrDefault(p => string.Equals(p.Name, builtIn.Name, StringComparison.OrdinalIgnoreCase)) ?? new PresetEntry(builtIn, null));
        result.AddRange(project.Where(p => !result.Contains(p)).OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase));
        return result;
    }

    public static PresetEntry? Find(IEditorContext editor, Type component, string name) =>
        For(editor, component).FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Gives a component a preset's values (undoable). Settings the preset names that the component doesn't have are reported.</summary>
    public static void Apply(IEditorContext editor, Entity entity, Component component, ComponentPreset preset)
    {
        Component fresh;
        try
        {
            if (preset.Unknown(component) is { Count: > 0 } unknown) Log.Warning($"The {preset.Name} preset sets {string.Join(", ", unknown)}, which {component.GetType().Name} doesn't have; ignored.");
            fresh = preset.Instantiate(component);
        }
        catch (Exception e) when (e is InvalidDataException or System.Text.Json.JsonException or InvalidOperationException)
        {
            Log.Warning($"Couldn't apply the {preset.Name} preset: {e.Message}");
            return;
        }
        ComponentMenu.Replace(editor, entity, component, fresh, $"{component.GetType().Name}: {preset.Name}");
    }

    /// <summary>Saves a component's values as a new preset file, named after the component, and returns its path (null when there is no project).</summary>
    public static string? Save(IEditorContext editor, Component component)
    {
        var name = component.GetType().Name;
        return Write(editor, ComponentPreset.Capture(component, name), unique: true);
    }

    /// <summary>Copies the editor's preset into the project, under its own name (so it replaces the editor's); an existing file is left as it is. Returns the path.</summary>
    public static string? CopyToAssets(IEditorContext editor, ComponentPreset preset) => Write(editor, preset, unique: false);

    static string? Write(IEditorContext editor, ComponentPreset preset, bool unique)
    {
        if (editor.Project.Root is not { } root)
        {
            Log.Warning("Open a project to save presets in.");
            return null;
        }
        var folder = Path.Combine(root, Folder, preset.Component);
        var path = Path.Combine(folder, preset.Name + ComponentPreset.Extension);
        if (unique) for (var n = 2; File.Exists(path); n++) path = Path.Combine(folder, $"{preset.Name} {n}{ComponentPreset.Extension}");
        if (!File.Exists(path))
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(path, (unique ? preset with { Name = Path.GetFileNameWithoutExtension(path) } : preset).ToText());
            Log.Info($"Saved {Path.GetRelativePath(root, path)}.");
        }
        Refresh();
        return path;
    }
}
