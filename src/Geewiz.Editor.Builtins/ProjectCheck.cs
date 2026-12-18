using System.Text.Json;
using System.Text.RegularExpressions;
using Geewiz.Core;

namespace Geewiz.Editor.Builtins;

/// <summary>
/// Looks over a whole project for what would break or misbehave in a build: files referred to that aren't there, scripts that don't compile or don't
/// exist, scene links to scenes that don't exist, physics set up so it can't work, required fields left empty, and a start scene that is gone.
/// </summary>
public static partial class ProjectCheck
{
    public enum Severity { Info, Warning, Error }

    /// <summary>One problem: in which file, on which object (its id and path, when it is in a scene) and component, and what is wrong.</summary>
    public sealed record Issue(Severity Severity, string File, string Message, Guid? Entity = null, string? Where = null, string? Component = null);

    static readonly string[] SceneData = [".scene", ".prefab", ".preset"];

    [GeneratedRegex(@"""(Assets/[^""\r\n]+?\.[A-Za-z0-9]{1,8})""")]
    private static partial Regex AssetPath();

    /// <summary>Checks the project at <paramref name="root"/>. Scenes are loaded to check their objects; other files are read as text.</summary>
    public static IReadOnlyList<Issue> Run(string root)
    {
        var issues = new List<Issue>();
        var assets = Path.Combine(root, "Assets");
        // (macOS keeps each file's metadata beside it as "._Name" on some drives: not project files.)
        var files = Directory.Exists(assets) ? Directory.EnumerateFiles(assets, "*", SearchOption.AllDirectories).Where(f => !Path.GetFileName(f).StartsWith("._", StringComparison.Ordinal)).ToList() : [];
        var settings = Path.Combine(root, "ProjectSettings");
        if (Directory.Exists(settings)) files.AddRange(Directory.EnumerateFiles(settings, "*.json"));
        string Relative(string path) => Path.GetRelativePath(root, path).Replace('\\', '/');
        var sceneNames = files.Where(f => f.EndsWith(".scene", StringComparison.OrdinalIgnoreCase))
            .Select(f => Path.GetFileNameWithoutExtension(f)).ToHashSet(StringComparer.Ordinal);
        var scriptNames = files.Where(f => f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            .Select(f => Path.GetFileNameWithoutExtension(f)).ToHashSet(StringComparer.Ordinal);

        // Paths to files that aren't there (models, textures, sounds, LUTs, prefabs...), in scene data and settings.
        // (Build.json's start scene is checked on its own below, with what a missing one means.)
        foreach (var file in files.Where(f => SceneData.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase)
                     || f.StartsWith(settings, StringComparison.Ordinal) && Path.GetFileName(f) != "Build.json"))
        {
            string text;
            try { text = File.ReadAllText(file); }
            catch (IOException) { continue; }
            foreach (var path in AssetPath().Matches(text).Select(m => m.Groups[1].Value).Distinct(StringComparer.Ordinal))
                if (!File.Exists(Path.Combine(root, path)) && !Directory.Exists(Path.Combine(root, path)))
                    issues.Add(Relative(file) == "ProjectSettings/SceneFlow.json"
                        ? new Issue(Severity.Info, Relative(file), $"Keeps a place in the scene flow for {path}, which isn't in the project (harmless).")
                        : new Issue(Severity.Error, Relative(file), $"Refers to {path}, which isn't in the project."));
        }

        // The build's start scene.
        var build = Path.Combine(settings, "Build.json");
        if (File.Exists(build))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(build));
                if (doc.RootElement.TryGetProperty("startScene", out var start) && start.GetString() is { Length: > 0 } scene && !File.Exists(Path.Combine(root, scene)))
                    issues.Add(new Issue(Severity.Error, "ProjectSettings/Build.json", $"The start scene {scene} isn't in the project: a build would start in the Main scene instead."));
            }
            catch (JsonException e) { issues.Add(new Issue(Severity.Error, "ProjectSettings/Build.json", $"Can't be read: {e.Message}")); }
        }

        // Each scene, loaded: what its objects are set up to do.
        foreach (var file in files.Where(f => f.EndsWith(".scene", StringComparison.OrdinalIgnoreCase)).Order(StringComparer.Ordinal))
        {
            Scene scene;
            try { scene = SceneFile.Load(file); }
            catch (Exception e) when (e is IOException or JsonException or InvalidOperationException or NotSupportedException)
            {
                issues.Add(new Issue(Severity.Error, Relative(file), $"Can't be opened: {e.Message}"));
                continue;
            }
            foreach (var entity in scene.All())
                foreach (var component in entity.Components)
                    foreach (var (severity, message) in ComponentChecks.Problems(component, sceneNames, scriptNames))
                        issues.Add(new Issue(severity, Relative(file), message, entity.Id, PathOf(entity), component.GetType().Name));
        }
        return [.. issues.OrderByDescending(i => i.Severity).ThenBy(i => i.File, StringComparer.Ordinal).ThenBy(i => i.Where, StringComparer.Ordinal)];
    }

    /// <summary>An object's place in its scene: "Parent/Child".</summary>
    public static string PathOf(Entity entity)
    {
        var names = new List<string>();
        for (var e = entity; e is not null; e = e.Parent) names.Add(e.Name);
        names.Reverse();
        return string.Join('/', names);
    }
}

/// <summary>What is wrong with one component, as data: the same rules its Inspector shows, for checks that look at a whole project.</summary>
public static class ComponentChecks
{
    /// <param name="sceneNames">The project's scene names, for scene links (null: not checked).</param>
    /// <param name="scriptNames">The project's script file names, to tell a script that doesn't compile from one that doesn't exist (null: not told apart).</param>
    public static IEnumerable<(ProjectCheck.Severity Severity, string Message)> Problems(Component component, IReadOnlySet<string>? sceneNames = null, IReadOnlySet<string>? scriptNames = null)
    {
        const ProjectCheck.Severity Error = ProjectCheck.Severity.Error, Warning = ProjectCheck.Severity.Warning, Info = ProjectCheck.Severity.Info;
        var entity = component.Entity;
        switch (component)
        {
            case MissingScript missing:
                yield return scriptNames?.Contains(missing.ScriptName) == true
                    ? (Warning, $"The script \"{missing.ScriptName}\" isn't compiled (see the Console for its errors). Its saved values are kept.")
                    : (Error, $"There is no script \"{missing.ScriptName}\": it was deleted or renamed. Its saved values are kept until one exists.");
                yield break;
            case Rigidbody body when entity is not null:
                if (entity.Get<Collider>() is null) yield return (Warning, "A Rigidbody with no Collider: it falls through everything.");
                else if (!entity.Components.OfType<Collider>().Any(c => c.Enabled)) yield return (Warning, "All of this Rigidbody's colliders are disabled.");
                if (!body.IsKinematic && body.Mass <= 0) yield return (Warning, "A moving Rigidbody with no mass can't be pushed.");
                break;
            case Collider collider:
                if (collider.MeshOnDynamicBody) yield return (Info, "A Mesh collider on a moving body collides as its convex hull.");
                bool usable;
                try { usable = collider.HasCollisionGeometry(); }
                catch (Exception e) when (e is IOException or InvalidOperationException or ArgumentException) { usable = false; }
                if (!usable) yield return (Warning, "A Mesh or Convex Hull collider with no usable geometry: choose a model or add a MeshRenderer.");
                break;
            case Joint joint when entity is not null:
                if (joint.ConnectedBody is null && joint.ConnectedId is not null) yield return (Error, "The joint's connected object is missing.");
                if (joint.ConnectedBody == entity) yield return (Error, "The joint connects to its own object.");
                else if (joint.ConnectedBody is { } other && !other.Components.OfType<Collider>().Any(c => c.Enabled)) yield return (Warning, $"The joint connects to {other.Name}, which has no enabled collider.");
                if (entity.Get<Rigidbody>() is null || entity.Get<Collider>() is null) yield return (Warning, "A joint needs a Rigidbody and a Collider on its own object.");
                break;
            case SceneLink link when sceneNames is not null:
                if (string.IsNullOrWhiteSpace(link.Target)) yield return (Warning, "The scene link has no target scene.");
                else if (!sceneNames.Contains(link.Target)) yield return (Error, $"The scene link goes to \"{link.Target}\", which isn't a scene in the project.");
                if (link.Via is { Length: > 0 } via && !sceneNames.Contains(via)) yield return (Error, $"The scene link goes via \"{via}\", which isn't a scene in the project.");
                break;
        }
        // Fields marked [Required] that are empty.
        foreach (var member in ReflectionInspector.Members(component.GetType()))
        {
            if (member.Required is not { } required) continue;
            object? value;
            try { value = member.GetValue(component); }
            catch (Exception) { continue; }
            if (InspectorConditions.IsEmpty(value)) yield return (Warning, required.Message ?? $"{member.Label} is required.");
        }
    }
}

/// <summary>Window > Project Check: everything <see cref="ProjectCheck"/> finds, by file; click a problem to open its scene with the object selected.</summary>
[Panel("Project Check", Id = "geewiz.projectCheck", Zone = DockZone.Floating, Menu = "Window/Project Check", MenuOrder = 30, Width = 620, Height = 480)]
public sealed class ProjectCheckPanel : EditorPanel
{
    IReadOnlyList<ProjectCheck.Issue>? _issues;
    DateTime _checkedAt;
    bool _showInfo;

    protected override void OnGui(Gui gui)
    {
        if (Editor.Project.Root is not { } root)
        {
            gui.Text("Open a project to check it.", TextTone.Muted);
            return;
        }
        if (gui.Button(_issues is null ? "Check Project" : "Check Again")) Run(root);
        gui.Tooltip("Looks at every scene, prefab and setting for missing files and scripts, broken scene links, physics that can't work and required fields left empty");
        if (_issues is null)
        {
            gui.Paragraph("Finds what would break in a build before it does: files a scene refers to that aren't there, scripts that don't compile, scene links to scenes that don't exist, joints and bodies that can't work, required fields left empty, and a start scene that has gone.", TextTone.Muted);
            return;
        }
        gui.SameLine();
        gui.Toggle("Show notes", ref _showInfo);
        var (errors, warnings, notes) = (_issues.Count(i => i.Severity == ProjectCheck.Severity.Error), _issues.Count(i => i.Severity == ProjectCheck.Severity.Warning), _issues.Count(i => i.Severity == ProjectCheck.Severity.Info));
        gui.Text($"Checked at {_checkedAt:HH:mm:ss}: {errors} error{(errors == 1 ? "" : "s")}, {warnings} warning{(warnings == 1 ? "" : "s")}, {notes} note{(notes == 1 ? "" : "s")}.",
            errors > 0 ? TextTone.Error : warnings > 0 ? TextTone.Warning : TextTone.Muted);
        if (errors + warnings == 0 && (!_showInfo || notes == 0)) { gui.Text("Nothing to fix.", TextTone.Muted); return; }
        foreach (var group in _issues.Where(i => _showInfo || i.Severity != ProjectCheck.Severity.Info).GroupBy(i => i.File))
        {
            if (!gui.Section($"{group.Key} ({group.Count()})##file:{group.Key}", defaultOpen: true)) continue;
            using var indent = gui.Indent();
            var n = 0;
            foreach (var issue in group)
            {
                using var id = gui.Id(n++);
                var tone = issue.Severity switch { ProjectCheck.Severity.Error => TextTone.Error, ProjectCheck.Severity.Warning => TextTone.Warning, _ => TextTone.Muted };
                var where = issue.Where is null ? "" : $"{issue.Where}{(issue.Component is null ? "" : $" › {issue.Component}")}: ";
                if (issue.Entity is { } entity)
                {
                    if (gui.Button($"Select##go")) Reveal(issue.File, entity);
                    gui.Tooltip("Open the scene and select the object");
                    gui.SameLine();
                }
                gui.Text(where + issue.Message, tone);
            }
        }
    }

    void Run(string root)
    {
        _issues = ProjectCheck.Run(root);
        _checkedAt = DateTime.Now;
        Log.Info($"Project check: {_issues.Count(i => i.Severity == ProjectCheck.Severity.Error)} errors, {_issues.Count(i => i.Severity == ProjectCheck.Severity.Warning)} warnings.");
    }

    void Reveal(string file, Guid entity)
    {
        if (!string.Equals(Editor.Scenes.Path, file, StringComparison.Ordinal) && !Editor.Scenes.Open(file)) return;
        if (Editor.Scenes.Active.Find(entity) is { } found) Editor.Selection.Select(found);
    }
}
