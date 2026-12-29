using System.Diagnostics;
using System.Text.RegularExpressions;
using Geewiz.Core;

namespace Geewiz.Editor.Builtins;

/// <summary>What in a project refers to a file, and which files nothing refers to: the two questions Unity can't answer without a plugin.</summary>
public static class AssetUsage
{
    /// <summary>A file that refers to the asset, and how many times.</summary>
    public sealed record Use(string File, int Count);

    static readonly HashSet<string> Searched = new(StringComparer.OrdinalIgnoreCase) { ".scene", ".prefab", ".shader", ".layout", ".preset", ".cs", ".json" };

    // The files' text, read at most every couple of seconds however often the Inspector asks.
    static string? _root;
    static long _readAt;
    static List<(string File, string Text)> _corpus = [];

    /// <summary>Forgets the files read, so the next question sees them as they are now.</summary>
    public static void Refresh() => _root = null;

    static IReadOnlyList<(string File, string Text)> Corpus(string root)
    {
        if (_root == root && Stopwatch.GetElapsedTime(_readAt).TotalSeconds < 2) return _corpus;
        var files = new List<(string, string)>();
        IEnumerable<string> paths = Directory.Exists(Path.Combine(root, "Assets"))
            ? Directory.EnumerateFiles(Path.Combine(root, "Assets"), "*", SearchOption.AllDirectories)
            : [];
        if (Directory.Exists(Path.Combine(root, "ProjectSettings"))) paths = paths.Concat(Directory.EnumerateFiles(Path.Combine(root, "ProjectSettings"), "*.json"));
        if (File.Exists(Path.Combine(root, "project.json"))) paths = paths.Append(Path.Combine(root, "project.json"));
        foreach (var path in paths.Order(StringComparer.Ordinal))
        {
            if (!Searched.Contains(Path.GetExtension(path))) continue;
            try { files.Add((Path.GetRelativePath(root, path).Replace('\\', '/'), File.ReadAllText(path))); }
            catch (IOException) { }
        }
        (_root, _readAt, _corpus) = (root, Stopwatch.GetTimestamp(), files);
        return files;
    }

    static bool IsCode(string file) => file.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);
    static bool IsSceneData(string file) => file.EndsWith(".scene", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".preset", StringComparison.OrdinalIgnoreCase);

    /// <summary>The files that refer to <paramref name="relative"/> (a project path such as <c>Assets/Sounds/Hum.wav</c>), most references first.</summary>
    public static IReadOnlyList<Use> UsedBy(string root, string relative) => UsedBy(Corpus(root), relative);

    static IReadOnlyList<Use> UsedBy(IReadOnlyList<(string File, string Text)> corpus, string relative)
    {
        relative = relative.Replace('\\', '/');
        var fileName = Path.GetFileName(relative);
        var name = Path.GetFileNameWithoutExtension(relative);
        var extension = Path.GetExtension(relative).ToLowerInvariant();

        // Scenes and scripts are named, not pathed: a Scene Link says "target": "Level 2", a scene says "script": "Spinner".
        var byName = extension switch
        {
            ".scene" => new Regex($@"""(target|via)""\s*:\s*""{Regex.Escape(name)}"""),
            ".cs" when ProjectPanel.IsGameScript(relative) => new Regex($@"""script""\s*:\s*""{Regex.Escape(name)}"""),
            _ => null,
        };
        var inCode = extension == ".scene" ? new Regex($@"""{Regex.Escape(name)}""") : null;

        var uses = new List<Use>();
        foreach (var (file, text) in corpus)
        {
            if (file == relative) continue;
            var count = CountOf(text, relative) + (IsCode(file) && fileName != relative ? CountOf(text, fileName) : 0);
            if (byName is not null && IsSceneData(file) || byName is not null && file.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) count += byName.Matches(text).Count;
            if (inCode is not null && IsCode(file)) count += inCode.Matches(text).Count;
            if (count > 0) uses.Add(new Use(file, count));
        }
        return [.. uses.OrderByDescending(u => u.Count).ThenBy(u => u.File, StringComparer.Ordinal)];
    }

    static int CountOf(string text, string needle)
    {
        var count = 0;
        for (var i = text.IndexOf(needle, StringComparison.Ordinal); i >= 0; i = text.IndexOf(needle, i + needle.Length, StringComparison.Ordinal)) count++;
        return count;
    }

    static readonly HashSet<string> Kinds = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".tga", ".bmp", ".gif", ".wav", ".ogg", ".mp3", ".fbx", ".obj", ".gltf", ".glb", ".shader", ".prefab", ".preset", ".ttf", ".otf", ".ttc",
    };

    /// <summary>Assets that nothing in the project refers to: images, models, sounds, shaders, prefabs and presets. Scenes and scripts are left out, since they are started by name, by the game or by hand.</summary>
    public static IReadOnlyList<string> Unused(string root)
    {
        var corpus = Corpus(root);
        var assets = Directory.Exists(Path.Combine(root, "Assets"))
            ? Directory.EnumerateFiles(Path.Combine(root, "Assets"), "*", SearchOption.AllDirectories)
                .Select(f => Path.GetRelativePath(root, f).Replace('\\', '/'))
                .Where(f => Kinds.Contains(Path.GetExtension(f)) && !f.Split('/').Any(p => p.Equals("Editor", StringComparison.OrdinalIgnoreCase)))
                .Order(StringComparer.Ordinal)
            : Enumerable.Empty<string>();
        // A model's textures are found by name next to it, and a preset is used by its place: neither is "referred to" in the files.
        return [.. assets.Where(a => !a.EndsWith(ComponentPreset.Extension, StringComparison.OrdinalIgnoreCase) && UsedBy(corpus, a).Count == 0)];
    }
}

/// <summary>Project-wide checks, in the Assets menu.</summary>
public static class AssetCommands
{
    [MenuItem("Assets/Reimport Selected", Order = 80)]
    static void ReimportSelected(IEditorContext editor)
    {
        if (editor.Project.Root is not { } root || editor.Selection.Active is not ProjectItem item || item.IsFolder)
        {
            Log.Warning("Select an asset to reimport.");
            return;
        }
        var database = new AssetDatabase(root);
        database.Refresh();
        var relative = Path.GetRelativePath(root, item.Path).Replace('\\', '/');
        if (database.IdOf(relative) is not { } id)
        {
            Log.Warning($"{relative} is not an asset.");
            return;
        }
        var result = new AssetPipeline(database).Import(id, force: true);
        if (result.Status == AssetImportStatus.Failed) Log.Error($"Couldn't reimport {relative}: {result.Error}");
        else Log.Info($"Reimported {relative} to {string.Join(", ", result.Artifacts)}.");
    }

    [MenuItem("Assets/Find Unused Assets", Order = 90)]
    static void FindUnused(IEditorContext editor)
    {
        if (editor.Project.Root is not { } root)
        {
            Log.Warning("Open a project first.");
            return;
        }
        AssetUsage.Refresh();
        var unused = AssetUsage.Unused(root);
        if (unused.Count == 0)
        {
            Log.Info("Every image, model, sound, shader and prefab is used by something.");
            return;
        }
        Log.Info($"{unused.Count} asset{(unused.Count == 1 ? "" : "s")} nothing refers to (a script may still load one by a name it builds itself, and a model's textures are found by name):\n  " + string.Join("\n  ", unused));
    }
}
