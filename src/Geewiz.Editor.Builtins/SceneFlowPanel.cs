using System.Numerics;
using Geewiz.Core;

namespace Geewiz.Editor.Builtins;

/// <summary>The flow, read from the project, shared by the panel and the Inspector's view of what is selected in it.</summary>
public static class SceneFlowCache
{
    static SceneFlowModel? _model;
    static string _stamp = "";
    static string? _root;
    static DateTime _readAt;

    /// <summary>The current flow: read again when a scene file changes, or every quarter second (the open scene changes in memory).</summary>
    public static SceneFlowModel Get(IEditorContext editor, bool force = false)
    {
        var root = editor.Project.Root;
        var stamp = SceneFlowModel.Stamp(editor);
        if (force || _model is null || root != _root || stamp != _stamp || DateTime.UtcNow - _readAt > TimeSpan.FromMilliseconds(250))
        {
            _model = SceneFlowModel.Read(editor);
            (_root, _stamp, _readAt) = (root, stamp, DateTime.UtcNow);
        }
        return _model;
    }

    /// <summary>Forces the next <see cref="Get"/> to read the project again (after a change).</summary>
    public static void Invalidate() => _model = null;
}

/// <summary>
/// The game's scenes and how they lead to each other, as a graph: Game Start, scenes, loading screens, menus and their buttons.
/// Joining two ports with the mouse does what it says in the scene files; Delete takes a link away; right-click makes things.
/// What's selected shows in the Inspector, where it can be changed.
/// </summary>
[Panel("Scene & Menu Flow", Id = "geewiz.sceneFlow", Zone = DockZone.Center, Menu = "Window/Scene & Menu Flow", MenuOrder = 18, Width = 980, Height = 680)]
public sealed class SceneFlowPanel : EditorPanel
{
    const string MenuPopup = "##flowMenu", DropPopup = "##flowDrop";

    readonly NodeGraphState _graph = new();
    Dictionary<string, Vector2> _saved = [];
    string? _positionsFor;
    GraphContext? _context;
    GraphDrop? _drop;
    string? _selectLink;

    static (float Width, float Height) SizeOf(FlowNode node) => (WidthOf(node), HeightOf(node));
    static float WidthOf(FlowNode node) => node.Kind switch { FlowNodeKind.Entry => 170, FlowNodeKind.Scene => 210, _ => 200 };
    static float HeightOf(FlowNode node) => GraphNode.HeaderHeight + Math.Max(node.Inputs.Count, node.Outputs.Count) * GraphNode.RowHeight
        + (node.Lines.Count > 0 ? node.Lines.Count * GraphNode.LineHeight + 4 : 0) + GraphNode.Padding;

    protected override void OnGui(Gui gui)
    {
        if (Editor.Project.Root is not { } root)
        {
            gui.Paragraph("Open a project to see its scene and menu flow.", TextTone.Muted);
            return;
        }

        var model = SceneFlowCache.Get(Editor);
        EnsurePositions(root, model);

        // Opened with nothing selected, the Inspector starts on the flow as a whole rather than empty.
        if (!_opened) { _opened = true; if (Editor.Selection.Objects.Count == 0) Editor.Selection.Select(new FlowItem(null, null)); }
        using var content = DrawNav(gui, model);
        DrawToolbar(gui, root, model);

        var nodes = BuildNodes(model);
        var links = BuildLinks(model);
        var options = new NodeGraphOptions
        {
            Validate = (from, to) => SceneFlowEditor.Validate(model, from, to),
            EmptyHint = "No scenes yet. Right-click to make one.",
        };
        var result = NodeGraph.Draw(gui, "##sceneFlowGraph", 0, _graph, nodes, links, options);
        HandleResult(root, model, result);
        DrawPopups(gui, root, model);

        // A link just made is shown selected, so its settings are in the Inspector.
        if (_selectLink is { } wanted && model.Link(wanted) is not null)
        {
            _graph.ClearSelection();
            _graph.SelectedLink = wanted;
            Editor.Selection.Select(new FlowItem(null, wanted));
            _selectLink = null;
        }
    }

    // ---------------------------------------------------------------- the bar of scenes

    bool _opened;

    /// <summary>The flow as a whole, then every scene by its kind: picking one shows it in the graph and in the Inspector.</summary>
    IDisposable DrawNav(Gui gui, SceneFlowModel model)
    {
        List<NavItem> items = [new("Overview", "Game", model.Issues.Count > 0 ? TextTone.Warning : TextTone.Normal, "Where the game starts, and what is wrong with the flow")];
        List<string?> ids = [null];
        foreach (var (kind, group) in new[] { (SceneKind.World, "Scenes"), (SceneKind.Menu, "Menus"), (SceneKind.Loading, "Loading screens") })
            foreach (var scene in model.Scenes.Where(s => s.Kind == kind).OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase))
            {
                var problem = model.Issues.FirstOrDefault(i => i.NodeId == scene.Path);
                items.Add(new(scene.Name, group, problem is null ? TextTone.Normal : TextTone.Warning, problem?.Message ?? scene.Path));
                ids.Add(scene.Path);
            }

        var chosen = Editor.Selection.Active as FlowItem;
        var at = chosen is null || chosen.LinkId is not null ? -1 : ids.IndexOf(chosen.NodeId);
        var was = at;
        var content = gui.SideNav("scenes", ref at, items, samePage: true);
        if (at != was && at >= 0)
        {
            if (ids[at] is { } id) _graph.Show(id);
            else { _graph.ClearSelection(); _graph.RequestFrame(); }
            Editor.Selection.Select(new FlowItem(ids[at], null));
        }
        return content;
    }

    // ---------------------------------------------------------------- toolbar

    void DrawToolbar(Gui gui, string root, SceneFlowModel model)
    {
        if (gui.Button("Frame All")) _graph.RequestFrame();
        gui.Tooltip("Show every node (F)");
        gui.SameLine();
        if (gui.Button("Auto Layout"))
        {
            _saved.Clear();
            _graph.Positions.Clear();
            EnsurePositions(root, model); // everything is "missing" now: the whole layout is made again
            _graph.RequestFrame();
        }
        gui.Tooltip("Arrange the nodes left to right by how the game gets to them");
        gui.SameLine();
        if (gui.Button("New Scene..."))
        {
            _context = new GraphContext(_graph.ScreenToWorld(new Vector2(260, 140)), null, null);
            PendingPopup = MenuPopup;
        }
        gui.Tooltip("Make a scene and place it in the graph");
        gui.SameLine();

        var warnings = model.Issues.Count;
        var summary = $"{model.Scenes.Count} scene{(model.Scenes.Count == 1 ? "" : "s")}  ·  {model.Links.Count(l => l.Kind != FlowLinkKind.MenuAtStart)} link{(model.Links.Count(l => l.Kind != FlowLinkKind.MenuAtStart) == 1 ? "" : "s")}";
        gui.Text(summary, TextTone.Muted);
        if (warnings > 0)
        {
            gui.SameLine();
            gui.Text($"  ·  {warnings} problem{(warnings == 1 ? "" : "s")}", TextTone.Warning);
            gui.Tooltip(string.Join("\n", model.Issues.Take(12).Select(i => i.Message)));
            if (gui.ItemClicked) Editor.Selection.Select(new FlowItem(null, null));
        }
    }

    // ---------------------------------------------------------------- positions

    void EnsurePositions(string root, SceneFlowModel model)
    {
        if (_positionsFor != root)
        {
            _positionsFor = root;
            _saved = FlowFiles.LoadPositions(root);
            _graph.Positions.Clear();
            foreach (var (id, at) in _saved) _graph.Positions[id] = at;
            _graph.RequestFrame();
        }

        // A node nobody has placed gets a place from the layout, and keeps it: nodes never jump about when something else changes.
        var missing = model.Nodes.Where(n => !_saved.ContainsKey(n.Id)).ToList();
        if (missing.Count == 0) return;

        var first = _saved.Count == 0;
        var auto = FlowLayout.Auto(model, SizeOf);
        var taken = model.Nodes.Where(n => _saved.ContainsKey(n.Id)).Select(n => (At: _saved[n.Id], Size: new Vector2(WidthOf(n), HeightOf(n)))).ToList();
        foreach (var node in missing)
        {
            var size = new Vector2(WidthOf(node), HeightOf(node));
            var at = auto.GetValueOrDefault(node.Id);
            // Keep clear of what's already there: move down past anything in the way.
            for (var attempts = 0; attempts < 200; attempts++)
            {
                var blocker = taken.FirstOrDefault(t => at.X < t.At.X + t.Size.X + 24 && t.At.X < at.X + size.X + 24 && at.Y < t.At.Y + t.Size.Y + 24 && t.At.Y < at.Y + size.Y + 24);
                if (blocker.Size == default) break;
                at = new Vector2(at.X, blocker.At.Y + blocker.Size.Y + 30);
            }
            _saved[node.Id] = at;
            _graph.Positions[node.Id] = at;
            taken.Add((at, size));
        }
        FlowFiles.SavePositions(root, _saved);
        if (first) _graph.RequestFrame();
    }

    // ---------------------------------------------------------------- nodes and links

    List<GraphNode> BuildNodes(SceneFlowModel model)
    {
        var nodes = new List<GraphNode>();
        foreach (var flow in model.Nodes)
        {
            var node = new GraphNode(flow.Id, flow.Title, _saved.GetValueOrDefault(flow.Id))
            {
                Subtitle = flow.Subtitle,
                Width = WidthOf(flow),
                Deletable = false,
            };
            switch (flow.Kind)
            {
                case FlowNodeKind.Entry:
                    node.Icon = GraphIcon.Play;
                    node.Color = new Vector4(.92f, .4f, .72f, 1);
                    break;
                case FlowNodeKind.Scene:
                    node.Icon = ScenePresentation.Icon(flow.SceneKind);
                    node.Color = ScenePresentation.Color(flow.SceneKind);
                    if (flow.ScenePath == model.StartScene) node.Badge = "START";
                    break;
                case FlowNodeKind.Menu:
                    node.Icon = GraphIcon.Button;
                    node.Color = new Vector4(.72f, .56f, 1f, 1);
                    node.Subtitle = "MENU  ·  " + flow.Subtitle;
                    if (flow.StartVisible) node.Badge = "AT START";
                    break;
                case FlowNodeKind.Missing:
                    node.Icon = GraphIcon.Dot;
                    node.Color = new Vector4(.95f, .4f, .38f, 1);
                    break;
            }
            node.Inputs.AddRange(flow.Inputs);
            node.Outputs.AddRange(flow.Outputs);
            node.Lines.AddRange(flow.Lines);
            nodes.Add(node);
        }
        return nodes;
    }

    static List<GraphLink> BuildLinks(SceneFlowModel model) =>
    [
        .. model.Links.Select(link => new GraphLink(link.Id, link.FromNode, link.FromPort, link.ToNode, link.ToPort)
        {
            Label = link.Label,
            RouteBelow = link.Kind == FlowLinkKind.MenuBack,
            Color = link.Broken ? new Vector4(.95f, .4f, .38f, 1) : link.Kind == FlowLinkKind.Start ? new Vector4(.92f, .4f, .72f, 1)
                : link.ThroughLoading || link.Kind is FlowLinkKind.LoadingRoute or FlowLinkKind.LoadingTarget or FlowLinkKind.LoadingPassThrough ? ScenePresentation.Color(SceneKind.Loading)
                : link.Kind == FlowLinkKind.MenuAtStart ? new Vector4(.55f, .6f, .68f, .6f)
                : link.Kind is FlowLinkKind.ButtonMenu or FlowLinkKind.ButtonScene ? new Vector4(.72f, .56f, 1f, 1) : null,
            Dashed = link.Broken || link.ThroughLoading || link.Kind is FlowLinkKind.MenuAtStart or FlowLinkKind.MenuBack,
            Deletable = SceneFlowEditor.CanDisconnect(link),
        }),
    ];

    // ---------------------------------------------------------------- what the user did

    void HandleResult(string root, SceneFlowModel model, NodeGraphResult result)
    {
        if (result.Moved.Count > 0)
        {
            foreach (var id in result.Moved) if (_graph.Positions.TryGetValue(id, out var at)) _saved[id] = at;
            FlowFiles.SavePositions(root, _saved);
        }

        if (result.Connect is { } connect)
        {
            if (SceneFlowEditor.Connect(Editor, model, connect) is { } why) Log.Warning($"Scene flow: {why}");
            else
            {
                SceneFlowCache.Invalidate();
                _selectLink = LinkIdFor(SceneFlowCache.Get(Editor, force: true), connect);
            }
        }

        foreach (var linkId in result.DeleteLinks)
        {
            SceneFlowEditor.Disconnect(Editor, model, linkId);
            SceneFlowCache.Invalidate();
        }

        if (result.Activated is { } activated && model.Node(activated) is { ScenePath: { } path }) Editor.Scenes.OpenWithProgress(path);

        if (result.DroppedOnEmpty is { } drop)
        {
            _drop = drop;
            PendingPopup = DropPopup;
        }
        else if (result.Context is { } context)
        {
            _context = context;
            PendingPopup = MenuPopup;
        }

        if (result.SelectionChanged)
        {
            if (_graph.SelectedLink is { } link) Editor.Selection.Select(new FlowItem(null, link));
            else if (_graph.SelectedNodes.Count == 1) Editor.Selection.Select(new FlowItem(_graph.SelectedNodes.First(), null));
            else if (_graph.SelectedNodes.Count == 0) Editor.Selection.Select(new FlowItem(null, null));
        }
    }

    string? PendingPopup { get; set; }

    /// <summary>The id the link just made has in the model (a link from the same port to the same place).</summary>
    static string? LinkIdFor(SceneFlowModel model, GraphConnect connect) =>
        model.Links.LastOrDefault(l => l.FromNode == connect.FromNode && l.FromPort == connect.FromPort && l.ToNode == connect.ToNode)?.Id
        ?? model.Links.LastOrDefault(l => l.FromNode == connect.FromNode && l.FromPort == connect.FromPort)?.Id;

    // ---------------------------------------------------------------- menus

    void DrawPopups(Gui gui, string root, SceneFlowModel model)
    {
        if (PendingPopup is { } open)
        {
            gui.OpenPopup(open);
            PendingPopup = null;
        }

        if (gui.Popup(MenuPopup))
        {
            DrawContextMenu(gui, root, model);
            gui.EndContextMenu();
        }
        if (gui.Popup(DropPopup))
        {
            DrawDropMenu(gui, root, model);
            gui.EndContextMenu();
        }
    }

    void DrawContextMenu(Gui gui, string root, SceneFlowModel model)
    {
        var context = _context;
        if (context is null) return;
        var node = context.NodeId is null ? null : model.Node(context.NodeId);
        var link = context.LinkId is null ? null : model.Link(context.LinkId);

        if (link is not null)
        {
            if (gui.MenuItem("Delete Link", SceneFlowEditor.CanDisconnect(link), "Del"))
            {
                SceneFlowEditor.Disconnect(Editor, model, link.Id);
                SceneFlowCache.Invalidate();
            }
            return;
        }

        if (node is { Kind: FlowNodeKind.Scene, ScenePath: { } scenePath })
        {
            if (gui.MenuItem("Open Scene")) Editor.Scenes.OpenWithProgress(scenePath);
            if (gui.MenuItem("Set as Game Start", model.StartScene != scenePath)) { FlowFiles.SaveStart(root, scenePath); SceneFlowCache.Invalidate(); }
            gui.Separator();
            if (node.SceneKind == SceneKind.Loading)
            {
                if (gui.MenuItem("Add Route"))
                {
                    var route = SceneFlowEditor.FreeRoute(model.Scene(scenePath));
                    SceneFlowEditor.Edit(Editor, scenePath, scene => scene.Loading.Routes[route] = "");
                    SceneFlowCache.Invalidate();
                }
            }
            else if (gui.MenuItem("Add Menu"))
            {
                SceneFlowEditor.AddMenu(Editor, scenePath, "Menu");
                SceneFlowCache.Invalidate();
            }
            if (gui.MenuItem("Show in Project")) AssetSlots.Reveal(Editor, scenePath);
            return;
        }

        if (node is { Kind: FlowNodeKind.Menu, ScenePath: { } menuScene, MenuEntity: { } menuEntity })
        {
            if (gui.MenuItem("Add Button"))
            {
                SceneFlowEditor.AddButton(Editor, menuScene, menuEntity, "Button");
                SceneFlowCache.Invalidate();
            }
            if (gui.MenuItem("Show When Scene Starts", !node.StartVisible)) { SceneFlowEditor.ShowMenuAtStart(Editor, menuScene, menuEntity); SceneFlowCache.Invalidate(); }
            if (gui.MenuItem("Open Scene")) Editor.Scenes.OpenWithProgress(menuScene);
            return;
        }

        if (node is not null) return;

        // Empty space: make a scene right there.
        NewSceneItems(gui, context.World, null);
    }

    void DrawDropMenu(Gui gui, string root, SceneFlowModel model)
    {
        if (_drop is not { } drop) return;
        var from = drop.From;
        var source = model.Node(from.NodeId);
        if (source is null) return;

        if (from.Side == PortSide.Input)
        {
            gui.Text("Nothing goes here yet.", TextTone.Muted);
            return;
        }

        // What a link from this port can lead to: a scene, and for a button, a menu of its own scene.
        if (source.Kind == FlowNodeKind.Menu && source.ScenePath is { } scenePath && gui.MenuItem("New Menu Here"))
        {
            var menu = SceneFlowEditor.AddMenu(Editor, scenePath, "Menu");
            var menuNodeId = SceneFlowModel.MenuNodeId(scenePath, menu);
            Place(menuNodeId, drop.World);
            SceneFlowCache.Invalidate();
            var fresh = SceneFlowCache.Get(Editor, force: true);
            var connect = new GraphConnect(from.NodeId, from.PortId, menuNodeId, "show");
            if (SceneFlowEditor.Connect(Editor, fresh, connect) is { } why) Log.Warning($"Scene flow: {why}");
            else _selectLink = LinkIdFor(SceneFlowCache.Get(Editor, force: true), connect);
        }
        NewSceneItems(gui, drop.World, from);
    }

    void NewSceneItems(Gui gui, Vector2 world, GraphPortRef? connectFrom)
    {
        foreach (var (kind, label) in new[] { (SceneKind.World, "New Game Scene Here"), (SceneKind.Menu, "New Menu Scene Here"), (SceneKind.Loading, "New Loading Screen Here") })
        {
            if (!gui.MenuItem(label)) continue;
            var path = SceneFlowEditor.CreateScene(Editor, kind);
            Place(path, world);
            SceneFlowCache.Invalidate();
            if (connectFrom is not { } from) continue;
            var model = SceneFlowCache.Get(Editor, force: true);
            var connect = new GraphConnect(from.NodeId, from.PortId, path, "in");
            if (SceneFlowEditor.Connect(Editor, model, connect) is { } why) Log.Warning($"Scene flow: {why}");
            else _selectLink = LinkIdFor(SceneFlowCache.Get(Editor, force: true), connect);
        }
    }

    /// <summary>Puts a node where the pointer was (its middle there).</summary>
    void Place(string nodeId, Vector2 world)
    {
        var at = world - new Vector2(100, 30);
        _graph.Positions[nodeId] = at;
        _saved[nodeId] = at;
        if (Editor.Project.Root is { } root) FlowFiles.SavePositions(root, _saved);
    }
}
