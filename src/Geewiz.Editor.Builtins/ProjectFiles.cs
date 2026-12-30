using System.Text.RegularExpressions;
using Geewiz.Core;

namespace Geewiz.Editor.Builtins;

/// <summary>
/// File operations behind the Project panel's menus: creating, renaming, duplicating and deleting (to the
/// Trash), keeping references working: shader paths in scenes, the open scene's file, and scripts' names.
/// </summary>
public static partial class ProjectFiles
{
    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_]*$")]
    private static partial Regex Identifier();

    static string Relative(string root, string path) => Path.GetRelativePath(root, path).Replace('\\', '/');

    /// <summary>"Name", "Name 2", "Name 3"... (or "Name2" for scripts, whose names must be C# names) not yet in <paramref name="folder"/>.</summary>
    public static string UniquePath(string folder, string name, string extension, bool identifier = false)
    {
        var path = Path.Combine(folder, name + extension);
        for (var n = 2; File.Exists(path) || Directory.Exists(path); n++)
            path = Path.Combine(folder, (identifier ? $"{name}{n}" : $"{name} {n}") + extension);
        return path;
    }

    public static string NewFolder(string parent)
    {
        var path = UniquePath(parent, "New Folder", "");
        Directory.CreateDirectory(path);
        return path;
    }

    public static string NewGameScript(string folder)
    {
        var path = UniquePath(folder, "NewScript", ".cs", identifier: true);
        File.WriteAllText(path, $$"""
            // {{Path.GetFileNameWithoutExtension(path)}}: add it to an object (drag it onto one, or Add Component), then press Play.
            // No class needed. Fields show in the Inspector and are saved with the scene.

            float speed = 90;      // degrees per second

            void Start()
            {
            }

            void Update()
            {
                Turn(0, speed * Time.Delta, 0);
            }

            """);
        return path;
    }

    /// <summary>A new shader graph (a colour into a surface) in the folder, for the Shader Graph editor.</summary>
    public static string NewShaderGraph(string folder)
    {
        var path = UniquePath(folder, "New Shader Graph", ShaderGraph.Extension);
        File.WriteAllText(path, ShaderGraph.Starter(Path.GetFileNameWithoutExtension(path)).ToJson());
        return path;
    }

    /// <summary>A new visual script (it turns its object round) in the folder, for the Visual Script editor.</summary>
    public static string NewGraph(string folder)
    {
        Directory.CreateDirectory(folder);
        var path = UniquePath(folder, "New Graph", VisualGraph.Extension);
        File.WriteAllText(path, VisualGraph.Starter().ToJson());
        return path;
    }

    public static string NewShader(string folder)
    {
        var path = UniquePath(folder, "New Shader", Shaders.Extension);
        var name = Path.GetFileNameWithoutExtension(path);
        File.WriteAllText(path, $$"""
            // {{name}}: edit and save; objects using it update straight away. Drag it onto a MeshRenderer's shader slot.
            shader "{{name}}"
            description "Lit, with a colour and a shine."

            properties {
                color Color = #d1d1d6
                float Shine = 0.5  range 0..1  tooltip "How bright the highlight is"
            }

            surface {
                vec3 rgb = Lit(Color.rgb) + LightColor * Specular(0.5) * Shine;
                return vec4(rgb, Color.a);
            }

            """);
        return path;
    }

    public static string NewClip(string folder)
    {
        Directory.CreateDirectory(folder);
        var path = UniquePath(folder, "New Clip", ClipFiles.Extension);
        File.WriteAllText(path, new ClipFile { Skeleton = HumanoidModel.Path }.Write());
        return path;
    }

    public static string NewAnimator(string folder)
    {
        Directory.CreateDirectory(folder);
        var path = UniquePath(folder, "New Animator", AnimatorControllers.Extension);
        File.WriteAllText(path, AnimatorController.Template.Replace("animator NewController", $"animator {Path.GetFileNameWithoutExtension(path).Replace(' ', '_')}") + "\n");
        return path;
    }

    /// <summary>A new data asset file of class <paramref name="type"/>, with its fields at their defaults.</summary>
    public static string NewDataAsset(string folder, Type type)
    {
        Directory.CreateDirectory(folder);
        var path = UniquePath(folder, $"New {type.Name}", DataAssets.Extension);
        File.WriteAllText(path, DataAssets.Serialize(DataAssets.Create(type)));
        return path;
    }

    public static string NewDomain(string folder)
    {
        Directory.CreateDirectory(folder);
        var path = UniquePath(folder, "New Domain", HtnDomains.Extension);
        File.WriteAllText(path, HtnDomain.Template.Replace("domain NewDomain", $"domain {Path.GetFileNameWithoutExtension(path).Replace(' ', '_')}") + "\n");
        return path;
    }

    /// <summary>A starter dialogue: two speakers, a choice, a variable and a jump, to edit.</summary>
    public const string DialogueTemplate = """
        title: Start
        ---
        // Lines are "Speaker: text". Rich text tags work: <wave>, <shake>, <color=orange>.
        Guide: Hello! You must be new here.
        -> Who are you?
            Guide: Just someone who knows the way.
        -> Where am I?
            Guide: Somewhere <wave>nice</wave>.
            <<set $askedWhere to true>>
        <<jump Goodbye>>
        ===
        title: Goodbye
        ---
        Guide: Good luck out there.
        Guide: I'll be here if you need me. <<if $askedWhere>>
        ===
        """;

    public static string NewDialogue(string folder)
    {
        Directory.CreateDirectory(folder);
        var path = UniquePath(folder, "New Dialogue", Dialogue.Extension);
        File.WriteAllText(path, DialogueTemplate + "\n");
        return path;
    }

    public static string NewScene(string folder)
    {
        var path = UniquePath(folder, "New Scene", SceneFile.Extension);
        SceneFile.Save(Scene.CreateNatural(Path.GetFileNameWithoutExtension(path)), path);
        return path;
    }

    /// <summary>The name shown and edited when renaming: files without their extension.</summary>
    public static string EditableName(string path) => Directory.Exists(path) ? Path.GetFileName(path) : Path.GetFileNameWithoutExtension(path);

    /// <summary>Why <paramref name="newName"/> can't be used, or null if it can.</summary>
    public static string? CheckName(string root, string path, string newName)
    {
        newName = newName.Trim();
        if (newName.Length == 0) return "Enter a name.";
        if (newName.IndexOfAny(['/', '\\', ':']) >= 0 || newName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return "Names can't contain / \\ or :.";
        if (newName is "." or "..") return "That name is reserved.";
        if (ProjectPanel.IsGameScript(Relative(root, path)) && !Identifier().IsMatch(newName))
            return "Script names are C# names: letters, digits and _, not starting with a digit.";
        var target = Path.Combine(Path.GetDirectoryName(path)!, newName + (Directory.Exists(path) ? "" : Path.GetExtension(path)));
        if (!string.Equals(target, path, StringComparison.Ordinal) && (File.Exists(target) || Directory.Exists(target)))
            return $"There's already something called {Path.GetFileName(target)} here.";
        return null;
    }

    /// <summary>Renames a file (keeping its extension) or folder; returns the new path, or null if it couldn't.</summary>
    public static string? Rename(IEditorContext editor, string path, string newName)
    {
        if (editor.Project.Root is not { } root) return null;
        newName = newName.Trim();
        if (CheckName(root, path, newName) is { } problem)
        {
            Log.Warning(problem);
            return null;
        }
        var isFolder = Directory.Exists(path);
        var target = Path.Combine(Path.GetDirectoryName(path)!, newName + (isFolder ? "" : Path.GetExtension(path)));
        if (target == path) return path;
        try
        {
            if (isFolder) Directory.Move(path, target);
            else
            {
                File.Move(path, target);
                AssetDatabase.MoveSidecar(path, target);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Error($"Couldn't rename {Path.GetFileName(path)}: {e.Message}");
            return null;
        }

        var (from, to) = (Relative(root, path), Relative(root, target));
        ProjectMoves.UpdateReferences(editor, root, from, to);
        if (!isFolder && ProjectPanel.IsGameScript(from))
        {
            // Scripts are named after their files: components and scene files follow the new name.
            var (oldName, newScript) = (Path.GetFileNameWithoutExtension(path), newName);
            ScriptTypes.Renamed(oldName, newScript);
            RenameScriptInScenes(root, oldName, newScript);
        }
        Log.Info($"Renamed {from} to {Path.GetFileName(target)}.");
        return target;
    }

    static void RenameScriptInScenes(string root, string from, string to)
    {
        var assets = Path.Combine(root, "Assets");
        if (!Directory.Exists(assets)) return;
        foreach (var file in Directory.EnumerateFiles(assets, "*" + SceneFile.Extension, SearchOption.AllDirectories))
        {
            try
            {
                var text = File.ReadAllText(file);
                var updated = text.Replace($"\"script\": \"{from}\"", $"\"script\": \"{to}\"", StringComparison.Ordinal);
                if (updated != text) File.WriteAllText(file, updated);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Log.Warning($"Couldn't update {Path.GetFileName(file)}: {e.Message}");
            }
        }
    }

    /// <summary>A copy next to the original ("Name 2", or "Name2" for scripts, whose class-free copy gets the new name).</summary>
    public static string Duplicate(string root, string path)
    {
        var folder = Path.GetDirectoryName(path)!;
        var isFolder = Directory.Exists(path);
        var script = !isFolder && ProjectPanel.IsGameScript(Relative(root, path));
        var target = UniquePath(folder, EditableName(path), isFolder ? "" : Path.GetExtension(path), identifier: script || Path.GetExtension(path) == ".cs");
        if (isFolder) CopyFolder(path, target);
        else File.Copy(path, target);
        return target;

        static void CopyFolder(string from, string to)
        {
            Directory.CreateDirectory(to);
            foreach (var file in Directory.GetFiles(from).Where(f => !AssetDatabase.IsMeta(f))) File.Copy(file, Path.Combine(to, Path.GetFileName(file)));
            foreach (var sub in Directory.GetDirectories(from)) CopyFolder(sub, Path.Combine(to, Path.GetFileName(sub)));
        }
    }

    /// <summary>Where Trash puts things instead of the system Trash (tests); null for the real one.</summary>
    public static string? TrashFolder { get; set; }

    /// <summary>Moves a file or folder to the system Trash (recoverable), or false with the reason logged.</summary>
    public static bool Trash(string path)
    {
        try
        {
            var isFolder = Directory.Exists(path);
            if (OperatingSystem.IsWindows() && TrashFolder is null)
            {
                if (isFolder) Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(path, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                else Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(path, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                return true;
            }

            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var trash = TrashFolder ?? (OperatingSystem.IsMacOS() ? Path.Combine(home, ".Trash") : Path.Combine(home, ".local", "share", "Trash", "files"));
            Directory.CreateDirectory(trash);
            var name = Path.GetFileName(path);
            var target = Path.Combine(trash, name);
            for (var n = 2; File.Exists(target) || Directory.Exists(target); n++)
                target = Path.Combine(trash, $"{Path.GetFileNameWithoutExtension(name)} {n}{Path.GetExtension(name)}");
            if (isFolder) Directory.Move(path, target);
            else
            {
                File.Move(path, target);
                var meta = AssetDatabase.MetaPath(path);
                if (File.Exists(meta)) File.Move(meta, AssetDatabase.MetaPath(target));
            }

            if (!OperatingSystem.IsMacOS() && TrashFolder is null)
            {
                // freedesktop.org Trash: an .trashinfo file says where it came from, so it can be put back.
                var info = Path.Combine(home, ".local", "share", "Trash", "info");
                Directory.CreateDirectory(info);
                File.WriteAllText(Path.Combine(info, Path.GetFileName(target) + ".trashinfo"),
                    $"[Trash Info]\nPath={Uri.EscapeDataString(path).Replace("%2F", "/")}\nDeletionDate={DateTime.Now:yyyy-MM-ddTHH:mm:ss}\n");
            }
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Error($"Couldn't move {Path.GetFileName(path)} to the Trash: {e.Message}");
            return false;
        }
    }
}
