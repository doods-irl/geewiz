using System.Numerics;
using Geewiz.Core;

namespace Geewiz.Editor.Builtins;

/// <summary>Shared visual language for the three roles a scene can have.</summary>
public static class ScenePresentation
{
    public static string Label(SceneKind kind) => kind switch { SceneKind.Menu => "MENU", SceneKind.Loading => "LOADING", _ => "GAME" };
    public static string Symbol(SceneKind kind) => kind switch { SceneKind.Menu => "▣", SceneKind.Loading => "◌", _ => "◆" };
    public static TextTone Tone(SceneKind kind) => kind switch { SceneKind.Menu => TextTone.Success, SceneKind.Loading => TextTone.Warning, _ => TextTone.Accent };
    public static Vector4 Color(SceneKind kind) => kind switch
    {
        SceneKind.Menu => new(0.35f, 0.82f, 0.58f, 1),
        SceneKind.Loading => new(0.95f, 0.68f, 0.25f, 1),
        _ => new(0.38f, 0.64f, 1f, 1),
    };
}

public sealed record SceneFlowNode(string Path, string Name, SceneKind Kind, Vector2 Position);
public sealed record SceneFlowEdge(string Source, string Target, string? Via, SceneLinkTrigger Trigger);

/// <summary>Reads the scene-transition graph directly from project scene files.</summary>
public static class SceneFlowGraph
{
    public static (IReadOnlyList<SceneFlowNode> Nodes, IReadOnlyList<SceneFlowEdge> Edges) Read(IEditorContext editor, float width = 760)
    {
        var scenes = ProjectScenes.List(editor);
        var nodes = new List<SceneFlowNode>();
        var rows = new Dictionary<SceneKind, int>();
        foreach (var scene in scenes.OrderBy(s => s.Kind).ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase))
        {
            var row = rows.GetValueOrDefault(scene.Kind);
            rows[scene.Kind] = row + 1;
            var column = scene.Kind switch { SceneKind.Menu => 0, SceneKind.Loading => 1, _ => 2 };
            nodes.Add(new(scene.Path, scene.Name, scene.Kind, new Vector2(18 + column * MathF.Max(190, (width - 180) / 2), 38 + row * 76)));
        }

        var edges = new List<SceneFlowEdge>();
        if (editor.Project.Root is not { } root) return (nodes, edges);
        foreach (var entry in scenes)
        {
            try
            {
                var scene = SceneFile.Load(Path.Combine(root, entry.Path));
                edges.AddRange(scene.All().SelectMany(entity => entity.Components.OfType<SceneLink>())
                    .Where(link => !string.IsNullOrWhiteSpace(link.Target))
                    .Select(link => new SceneFlowEdge(entry.Name, link.Target, link.Via, link.When)));
                if (scene.Kind == SceneKind.Loading && !string.IsNullOrWhiteSpace(scene.Loading.Target))
                    edges.Add(new(entry.Name, scene.Loading.Target!, null, SceneLinkTrigger.OnStart));
            }
            catch (Exception e) when (e is IOException or System.Text.Json.JsonException or InvalidDataException) { }
        }
        return (nodes, edges);
    }
}

/// <summary>A project-wide node graph for menus, loading screens, gameplay scenes, and their real Scene Links.</summary>
[Panel("Scene Flow", Id = "geewiz.sceneFlow", Zone = DockZone.Center, Menu = "Window/Scene Flow", MenuOrder = 18, Width = 860, Height = 620)]
public sealed class SceneFlowPanel : EditorPanel
{
    string? _from, _to, _via;
    int _trigger = (int)SceneLinkTrigger.OnClick;
    static readonly string[] Triggers = ["On start", "On click", "On trigger", "From script"];

    protected override void OnGui(Gui gui)
    {
        if (Editor.Project.Root is null) { gui.Paragraph("Open a project to see its scene flow.", TextTone.Muted); return; }
        var (nodes, edges) = SceneFlowGraph.Read(Editor, gui.AvailableWidth);
        gui.Text("MENU", TextTone.Success); gui.SameLine(); gui.Text("→  LOADING", TextTone.Warning); gui.SameLine(); gui.Text("→  GAME", TextTone.Accent);
        gui.Tooltip("Nodes are scene files. Lines are real Scene Link components; a loading hop is shown in amber.");
        DrawGraph(gui, nodes, edges);

        gui.Separator();
        gui.Heading("Add transition");
        using (gui.LabelsOnLeft(0.22f))
        {
            ProjectScenes.Picker(gui, Editor, "From", ref _from, "Choose source scene");
            ProjectScenes.Picker(gui, Editor, "To", ref _to, "Choose destination scene");
            ProjectScenes.Picker(gui, Editor, "Via", ref _via, "Direct transition", SceneKind.Loading);
            gui.Dropdown("When", ref _trigger, Triggers);
        }
        using (gui.Disabled(string.IsNullOrWhiteSpace(_from) || string.IsNullOrWhiteSpace(_to)))
            if (gui.Button("Add Scene Link")) AddTransition();

        if (edges.Count > 0 && gui.Section($"Transitions ({edges.Count})", defaultOpen: false))
            foreach (var edge in edges)
                gui.Bullet($"{edge.Source}  →  {(string.IsNullOrWhiteSpace(edge.Via) ? "" : edge.Via + "  →  ")}{edge.Target}  · {edge.Trigger}");
    }

    static void DrawGraph(Gui gui, IReadOnlyList<SceneFlowNode> nodes, IReadOnlyList<SceneFlowEdge> edges)
    {
        var height = MathF.Max(240, nodes.Count == 0 ? 240 : nodes.Max(n => n.Position.Y) + 70);
        gui.Canvas("##sceneFlowGraph", height);
        SceneFlowNode? Find(string name) => nodes.FirstOrDefault(n => n.Name.Equals(name, StringComparison.OrdinalIgnoreCase) || n.Path == name);
        foreach (var edge in edges)
        {
            var from = Find(edge.Source); var to = Find(edge.Target);
            if (from is null || to is null) continue;
            var a = from.Position + new Vector2(154, 24);
            var b = to.Position + new Vector2(0, 24);
            var color = string.IsNullOrWhiteSpace(edge.Via) ? new Vector4(0.65f, 0.68f, 0.75f, 0.75f) : ScenePresentation.Color(SceneKind.Loading);
            gui.OverlayLine(a, b, color, 2);
            gui.OverlayTriangle(b, b + new Vector2(-8, -5), b + new Vector2(-8, 5), color);
        }
        foreach (var node in nodes)
        {
            var color = ScenePresentation.Color(node.Kind);
            gui.OverlayRect(node.Position, node.Position + new Vector2(154, 48), color with { W = 0.18f }, 7);
            gui.OverlayRect(node.Position, node.Position + new Vector2(154, 48), color, 7, 2);
            gui.OverlayText(node.Position + new Vector2(10, 7), $"{ScenePresentation.Symbol(node.Kind)}  {node.Name}", color);
            gui.OverlayText(node.Position + new Vector2(10, 27), ScenePresentation.Label(node.Kind), color with { W = 0.75f });
        }
        if (nodes.Count == 0) gui.OverlayText(new Vector2(20, 20), "No scene files in Assets", new Vector4(0.6f));
    }

    void AddTransition()
    {
        var scenes = ProjectScenes.List(Editor);
        var source = scenes.FirstOrDefault(s => s.Name == _from || s.Path == _from);
        if (source is null || _to is null || Editor.Project.Root is not { } root) return;
        var link = new SceneLink { Target = _to, Via = _via, When = (SceneLinkTrigger)_trigger };
        if (Editor.Scenes.Path == source.Path)
        {
            Editor.Scenes.CreateEntity($"To {_to}", setup: entity => entity.Add(link));
            Editor.Scenes.MarkDirty();
        }
        else
        {
            var full = Path.Combine(root, source.Path);
            var scene = SceneFile.Load(full);
            scene.Create($"To {_to}").Add(link);
            SceneFile.Save(scene, full);
        }
        AssetUsage.Refresh();
        Log.Info($"Added scene flow: {source.Name} → {(string.IsNullOrWhiteSpace(_via) ? "" : _via + " → ")}{_to}.");
    }
}
