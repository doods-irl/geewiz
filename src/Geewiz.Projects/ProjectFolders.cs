using Geewiz.Core;

namespace Geewiz.Projects;

/// <summary>
/// The standard project layout, like Unity's:
/// <code>
/// MyGame/
///   project.json
///   Assets/            everything you add: scenes, scripts, prefabs, layouts...
///     Editor/          editor scripts (compiled into the editor, not the game)
///     Scenes/  Scripts/
///   ProjectSettings/   physics, graphics and input settings
///   Packages/          imported packages
///   Library/           derived files the editor can rebuild (not saved in .geewiz files or git)
/// </code>
/// </summary>
public static class ProjectFolders
{
    public const string Assets = "Assets";
    public const string EditorScripts = "Assets/Editor";
    public const string Scripts = "Assets/Scripts";
    public const string Scenes = "Assets/Scenes";
    public const string ProjectSettings = "ProjectSettings";
    public const string Packages = "Packages";
    public const string Library = "Library";

    public static string Full(string root, string relative) => Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>Creates the standard folders for a new project.</summary>
    public static void Create(string root)
    {
        foreach (var folder in new[] { Scenes, Scripts, EditorScripts, ProjectSettings, Packages })
            Directory.CreateDirectory(Full(root, folder));
    }

    /// <summary>
    /// Brings an existing project up to the current layout: an old root-level Editor/ moves into Assets/,
    /// and the Assets and ProjectSettings folders are created if missing. Returns what changed, for the log.
    /// </summary>
    public static List<string> Upgrade(string root)
    {
        var changes = new List<string>();
        var oldEditor = Path.Combine(root, "Editor");
        var newEditor = Full(root, EditorScripts);
        if (Directory.Exists(oldEditor) && !Directory.Exists(newEditor))
        {
            Directory.CreateDirectory(Full(root, Assets));
            Directory.Move(oldEditor, newEditor);
            changes.Add("moved Editor/ to Assets/Editor/");
        }
        foreach (var folder in new[] { Assets, ProjectSettings })
        {
            if (Directory.Exists(Full(root, folder))) continue;
            Directory.CreateDirectory(Full(root, folder));
            changes.Add($"created {folder}/");
        }
        if (changes.Count > 0) Log.Info($"Updated the project layout in {root}: {string.Join(", ", changes)}.");
        return changes;
    }
}
