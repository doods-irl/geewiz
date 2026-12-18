using System.Text.Json;

namespace Geewiz.Editor.Builtins;

/// <summary>The project's scenes, with their kinds (read from the files, re-read when they change).</summary>
public static class ProjectScenes
{
    public sealed record Entry(string Path, string Name, SceneKind Kind);

    static readonly Dictionary<string, (DateTime Written, SceneKind Kind)> Kinds = new(StringComparer.Ordinal);

    public static IReadOnlyList<Entry> List(IEditorContext editor) => ProjectListing.Get(editor, "scenes", () => Scan(editor));

    static IReadOnlyList<Entry> Scan(IEditorContext editor)
    {
        if (editor.Project.Root is not { } root || !Directory.Exists(Path.Combine(root, "Assets"))) return [];
        var entries = new List<Entry>();
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "Assets"), "*" + SceneFile.Extension, SearchOption.AllDirectories).Order())
        {
            if (Path.GetFileName(file).StartsWith("._", StringComparison.Ordinal)) continue;   // macOS keeps a file's metadata beside it as "._Name": not a scene
            var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            entries.Add(new Entry(relative, Path.GetFileNameWithoutExtension(file), KindOf(file)));
        }
        return entries;
    }

    static SceneKind KindOf(string file)
    {
        var written = File.GetLastWriteTimeUtc(file);
        if (Kinds.TryGetValue(file, out var cached) && cached.Written == written) return cached.Kind;
        var kind = SceneKind.World;
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(file));
            if (document.RootElement.TryGetProperty("kind", out var k) && Enum.TryParse<SceneKind>(k.GetString(), out var parsed)) kind = parsed;
        }
        catch (Exception e) when (e is IOException or JsonException) { }
        Kinds[file] = (written, kind);
        return kind;
    }

    /// <summary>A slot for a scene (optionally only one kind of them), searchable, with scene files droppable on it. True when changed. The value is the scene's name.</summary>
    public static bool Picker(Gui gui, IEditorContext editor, string label, ref string? value, string none, SceneKind? kind = null)
    {
        var scenes = List(editor);
        var current = value;
        var match = string.IsNullOrWhiteSpace(current) ? null : scenes.FirstOrDefault(s => s.Path == current || string.Equals(s.Name, current, StringComparison.OrdinalIgnoreCase));
        var name = string.IsNullOrWhiteSpace(current) ? null : match?.Name ?? current;
        var result = gui.Slot(label, name, AssetSlots.Scene(editor, match?.Path ?? current, none, kind));
        if (result.Reveal && match is not null) AssetSlots.Reveal(editor, match.Path);
        if (result.Cleared) { value = null; return true; }
        if (result.Chosen is { } chosen)
        {
            value = scenes.FirstOrDefault(s => s.Path == chosen)?.Name ?? chosen;
            return true;
        }
        return false;
    }
}

/// <summary>The open scene's own settings: what kind of scene it is, and how a loading scene behaves.</summary>
[Panel("Scene Settings", Id = "geewiz.sceneSettings", Zone = DockZone.Floating, Menu = "Window/Scene Settings", MenuOrder = 17, Width = 440, Height = 420)]
public sealed class SceneSettingsPanel : EditorPanel
{
    static readonly string[] KindNames = ["World (gameplay)", "Menu", "Loading screen"];
    static readonly string[] ContinueNames = ["Automatically", "When a key is pressed"];

    protected override void OnGui(Gui gui)
    {
        var scene = Editor.Scenes.Active;
        gui.Callout($"{ScenePresentation.Symbol(scene.Kind)}  {ScenePresentation.Label(scene.Kind)} SCENE  ·  {scene.Name}", ScenePresentation.Tone(scene.Kind));
        gui.Text("Saved with the scene file.", TextTone.Muted);
        using var labels = gui.LabelsOnLeft(0.42f);

        var kind = (int)scene.Kind;
        if (gui.Dropdown("Kind", ref kind, KindNames))
        {
            var before = scene.Kind;
            Change("Change Scene Kind", () => scene.Kind = (SceneKind)kind, () => scene.Kind = before);
        }
        gui.Paragraph(scene.Kind switch
        {
            SceneKind.Menu => "A menu: the mouse is shown and free when it starts. Buttons with a Scene Link go to other scenes.",
            SceneKind.Loading => "A loading screen: shown while another scene loads in the background, then it makes way. Its own scripts and UI keep running meanwhile (Game.LoadProgress says how far along it is).",
            _ => "Gameplay. Scene Links (on buttons, triggers, or called from scripts) go to other scenes, read ahead of time while this one plays.",
        }, TextTone.Muted);

        if (scene.Kind == SceneKind.Loading) DrawLoading(gui, scene.Loading);

        var linked = GameSession.LinkedScenes(scene).Distinct().ToList();
        gui.Space();
        gui.Heading("Goes to");
        if (linked.Count == 0) gui.Text("No scene links yet: add a Scene Link component to an object.", TextTone.Muted);
        foreach (var target in linked)
            gui.Text($"{target}{(ProjectScenes.List(Editor).Any(s => s.Name.Equals(target, StringComparison.OrdinalIgnoreCase) || s.Path == target) ? "" : "  (missing)")}",
                ProjectScenes.List(Editor).Any(s => s.Name.Equals(target, StringComparison.OrdinalIgnoreCase) || s.Path == target) ? TextTone.Normal : TextTone.Warning);
        if (linked.Count > 0) gui.Text("These load in the background while this scene plays.", TextTone.Muted);
    }

    void DrawLoading(Gui gui, LoadingSettings loading)
    {
        gui.Space();
        gui.Heading("Loading");
        var target = loading.Target;
        if (ProjectScenes.Picker(gui, Editor, "Loads", ref target, "The scene the game asks for"))
        {
            var (before, after) = (loading.Target, target);
            Change("Change Loading Target", () => loading.Target = after, () => loading.Target = before);
        }
        gui.Tooltip("Used when the game starts in this scene; when a scene is loaded \"via\" this one, that's loaded instead");
        var minimum = loading.MinimumSeconds;
        if (gui.Slider("Show at least (s)", ref minimum, 0, 10)) Set("Change Loading Time", () => loading.MinimumSeconds, v => loading.MinimumSeconds = v, minimum);
        var mode = (int)loading.Continue;
        if (gui.Dropdown("Carry on", ref mode, ContinueNames))
        {
            var before = loading.Continue;
            Change("Change Loading Continue", () => loading.Continue = (ContinueMode)mode, () => loading.Continue = before);
        }
        var fade = loading.FadeSeconds;
        if (gui.Slider("Fade (s)", ref fade, 0, 2)) Set("Change Loading Fade", () => loading.FadeSeconds, v => loading.FadeSeconds = v, fade);
        var bar = loading.ShowProgressBar;
        if (gui.Toggle("Progress bar", ref bar))
        {
            var before = loading.ShowProgressBar;
            Change("Toggle Progress Bar", () => loading.ShowProgressBar = bar, () => loading.ShowProgressBar = before);
        }
    }

    void Set(string name, Func<float> get, Action<float> set, float value)
    {
        var before = get();
        Editor.Undo.Execute(name, () => { set(value); Editor.Scenes.MarkDirty(); }, () => { set(before); Editor.Scenes.MarkDirty(); });
    }

    void Change(string name, Action apply, Action undo)
    {
        Editor.Undo.Execute(name, () => { apply(); Editor.Scenes.MarkDirty(); }, () => { undo(); Editor.Scenes.MarkDirty(); });
    }
}

/// <summary>The Scene Link's Inspector: pick the scene (and a loading scene) from the project's scenes.</summary>
public static class SceneLinkInspector
{
    static readonly string[] WhenNames = ["When the scene starts", "When a button here is clicked", "When something enters a trigger here", "When a script calls Go()"];

    [ComponentInspector(typeof(SceneLink))]
    public static void Draw(Gui gui, IEditorContext editor, SceneLink link, MemberEditor members)
    {
        var target = (string?)link.Target;
        if (ProjectScenes.Picker(gui, editor, "Go to", ref target, "(choose a scene)"))
        {
            var (before, after) = (link.Target, target ?? "");
            editor.Undo.Execute("Change Scene Link", () => { link.Target = after; editor.Scenes.MarkDirty(); }, () => { link.Target = before; editor.Scenes.MarkDirty(); });
        }
        var via = link.Via;
        if (ProjectScenes.Picker(gui, editor, "Loading screen", ref via, "None (straight there)", SceneKind.Loading))
        {
            var before = link.Via;
            editor.Undo.Execute("Change Loading Screen", () => { link.Via = via; editor.Scenes.MarkDirty(); }, () => { link.Via = before; editor.Scenes.MarkDirty(); });
        }
        var when = (int)link.When;
        if (gui.Dropdown("When", ref when, WhenNames))
        {
            var before = link.When;
            editor.Undo.Execute("Change Scene Link Trigger", () => { link.When = (SceneLinkTrigger)when; editor.Scenes.MarkDirty(); }, () => { link.When = before; editor.Scenes.MarkDirty(); });
        }
        if (link.When == SceneLinkTrigger.OnStart) members.Draw(gui, editor, link, ReflectionInspector.Members(typeof(SceneLink)).First(m => m.Name == nameof(SceneLink.Delay)), min: 0, max: 30);
        var entity = link.Entity;
        if (link.When == SceneLinkTrigger.OnClick && entity?.Get<UIButton>() is null) gui.Text("Needs a UIButton on this object.", TextTone.Warning);
        if (link.When == SceneLinkTrigger.OnTriggerEnter && entity?.Components.OfType<Collider>().Any(c => c.IsTrigger) != true) gui.Text("Needs a trigger collider on this object.", TextTone.Warning);
        if (link.When == SceneLinkTrigger.Manual) gui.Text("From a script: Get<SceneLink>().Go(), or Game.LoadScene(\"Name\").", TextTone.Muted);
    }
}
