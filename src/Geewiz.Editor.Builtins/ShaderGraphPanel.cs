using System.Globalization;
using System.Numerics;
using Geewiz.Core;

namespace Geewiz.Editor.Builtins;

/// <summary>
/// Edits a <c>.shadergraph</c> file: nodes joined into a surface shader. Drag from a port to join it (or into empty space to pick what goes there), right-click to add nodes,
/// Delete to take them away. The selected node's settings, and the values of inputs nothing is joined to, are on the right, under a live preview. Every change is written to the file at
/// once (so objects using the shader change with it) and can be undone.
/// </summary>
[Panel("Shader Graph", Id = Id, Zone = DockZone.Center, Menu = "Window/Shader Graph", MenuOrder = 19, Width = 1200, Height = 760)]
public sealed class ShaderGraphPanel : EditorPanel
{
    public const string Id = "geewiz.shadergraph";

    /// <summary>The least zoom Frame All goes to: below it the ports' names aren't drawn.</summary>
    const float MinFramedZoom = 0.7f;
    const string AddPopup = "##shaderGraphAdd", NodePopup = "##shaderGraphNode";

    ShaderGraph _graph = ShaderGraph.Starter();
    ShaderGraph _frameStart = ShaderGraph.Starter();
    ShaderGraph? _gestureBefore;
    bool _gestureActive;
    string? _path, _error;
    string _json = "";
    List<ShaderGraph.Problem> _problems = [];
    string _code = "";
    readonly NodeGraphState _view = new();
    Vector2 _addAt;
    GraphPortRef? _addFrom;
    string? _contextNode;
    string _search = "";

    // The preview: a shape wearing the shader, lit by a sun, under the sky.
    RenderTexture? _target;
    Scene? _previewScene;
    Entity? _previewShape;
    int _previewShapeIndex;
    bool _spin = true;
    static readonly string[] PreviewShapes = ["Sphere", "Cube", "Cylinder", "Plane"];
    static readonly PrimitiveShape[] PreviewPrimitives = [PrimitiveShape.Sphere, PrimitiveShape.Cube, PrimitiveShape.Cylinder, PrimitiveShape.Plane];

    /// <summary>The graph being edited.</summary>
    public ShaderGraph Graph => _graph;

    /// <summary>The file it is written to (a project path such as Assets/Shaders/Glow.shadergraph), or null.</summary>
    public string? Path => _path;

    /// <summary>What is wrong with the graph as it stands (each on its node, or on the graph as a whole).</summary>
    public IReadOnlyList<ShaderGraph.Problem> Problems => _problems;

    /// <summary>The .shader text the graph makes.</summary>
    public string Code => _code;

    /// <summary>The node selected in the graph (its settings are shown), or null.</summary>
    public string? Selected => _view.SelectedNodes.Count == 1 ? _view.SelectedNodes.First() : null;

    public string? Error => _error;

    public override string Title => $"Shader Graph{(_path is null ? "" : " · " + System.IO.Path.GetFileNameWithoutExtension(_path))}";

    string? Full(string? path) =>
        path is null ? null : System.IO.Path.IsPathRooted(path) ? path : System.IO.Path.Combine(Editor.Project.Root ?? Textures.ProjectRoot ?? "", path);

    // ---------------------------------------------------------------- opening

    /// <summary>Opens the editor on a .shadergraph file (from the Project panel).</summary>
    public static ShaderGraphPanel? OpenFile(IEditorContext editor, string path)
    {
        if (editor.Panels.Open(Id) is not ShaderGraphPanel panel) return null;
        panel.Load(path);
        return panel;
    }

    /// <summary>Reads a graph file to edit. False (with <see cref="Error"/> set) when it can't be read.</summary>
    public bool Load(string path)
    {
        try
        {
            var graph = ShaderGraph.Parse(File.ReadAllText(Full(path)!));
            _path = path;
            _error = null;
            Adopt(graph);
            Editor.Undo.Clear();
            return true;
        }
        catch (Exception e) when (e is IOException or System.Text.Json.JsonException or UnauthorizedAccessException)
        {
            _error = $"{path} can't be read: {e.Message}";
            return false;
        }
    }

    void Adopt(ShaderGraph graph)
    {
        _graph = graph;
        _view.Positions.Clear();
        _view.ClearSelection();
        _view.RequestFrame();
        Touch(write: false);
        if (_previewShape?.Get<MeshRenderer>() is { } renderer) renderer.Shader = _path ?? Shaders.Default;
    }

    protected override void OnOpen()
    {
        Touch(write: false);
        // Dev/test: GEEWIZ_SHADERGRAPH_FILE=Assets/... opens that graph when the panel opens with nothing loaded (so a capture can show it).
        if (_path is null && Environment.GetEnvironmentVariable("GEEWIZ_SHADERGRAPH_FILE") is { Length: > 0 } file) Load(file);
    }

    protected override void OnClose() => _target?.Dispose();

    // ---------------------------------------------------------------- changing it

    /// <summary>The graph changed: make its shader text and problems again, and write it to the file (objects using the shader pick it up).</summary>
    void Touch(bool write = true)
    {
        _json = _graph.ToJson();
        (_code, _problems) = _graph.Compile();
        if (!write || Full(_path) is not { } full) return;
        try { File.WriteAllText(full, _json); _error = null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _error = $"Couldn't write {_path}: {e.Message}"; }
    }

    /// <summary>Puts a whole graph back (an undo or a redo).</summary>
    void Replace(ShaderGraph graph)
    {
        _graph = graph;
        _view.Positions.Clear();
        _view.SelectedNodes.RemoveWhere(id => graph.Node(id) is null);
        Touch();
    }

    void Record(string name, ShaderGraph before)
    {
        var after = _graph.Clone();
        Editor.Undo.Record(new UndoableAction(name, () => Replace(after.Clone()), () => Replace(before.Clone())));
    }

    /// <summary>A change made now, undoable as one step.</summary>
    public void Change(string name, Action<ShaderGraph> change)
    {
        var before = _graph.Clone();
        change(_graph);
        Touch();
        Record(name, before);
    }

    /// <summary>After a widget that edited the graph in place: a drag or a typing session is one undo step.</summary>
    void Edited(Gui gui, string name, bool changed)
    {
        if (gui.ItemActivated) { _gestureBefore = _frameStart; _gestureActive = true; }
        if (_gestureActive && gui.ItemDeactivatedAfterEdit) { _gestureActive = false; Touch(); Record(name, _gestureBefore!); }
        else if (changed)
        {
            Touch();
            if (!_gestureActive) Record(name, _frameStart);
        }
    }

    /// <summary>Adds a node of a kind at a place in the graph (and selects it). Returns its id, or null for a kind there's no such of (or a second Surface).</summary>
    public string? AddNode(string type, Vector2 at)
    {
        if (ShaderGraph.Types.Find(type) is null) return null;
        if (type == "Surface" && _graph.Nodes.Any(n => n.Type == "Surface")) return null;
        var node = new ShaderGraphNode { Type = type, Position = Snap(at) };
        while (_graph.Node(node.Id) is not null) node.Id = Guid.NewGuid().ToString("N")[..8];
        Change($"Add {ShaderGraph.Types.Find(type)!.Title}", g => g.Nodes.Add(node));
        _view.ClearSelection();
        _view.SelectedNodes.Add(node.Id);
        return node.Id;
    }

    static Vector2 Snap(Vector2 at) => new(MathF.Round(at.X / 20) * 20, MathF.Round(at.Y / 20) * 20);

    /// <summary>Why an output can't be joined to an input (null: it can): not onto its own node, and not round in a loop.</summary>
    public string? CanConnect(string fromNode, string toNode)
    {
        if (fromNode == toNode) return "A node can't take its own output.";
        // A loop: the input's node already feeds (through any number of links) the output's node.
        var feeding = new Stack<string>([toNode]);
        var seen = new HashSet<string>();
        while (feeding.Count > 0)
        {
            var node = feeding.Pop();
            if (node == fromNode) return "That would make a loop.";
            if (!seen.Add(node)) continue;
            foreach (var link in _graph.Links.Where(l => l.From == node)) feeding.Push(link.To);
        }
        return null;
    }

    /// <summary>Joins an output to an input (replacing what was joined to the input). False when it can't be.</summary>
    public bool Connect(string fromNode, string fromPort, string toNode, string toPort)
    {
        if (CanConnect(fromNode, toNode) is not null || _graph.Node(fromNode) is null || _graph.Node(toNode) is null) return false;
        Change("Join", g =>
        {
            g.Links.RemoveAll(l => l.To == toNode && l.ToPort == toPort);
            g.Links.Add(new ShaderGraphLink(fromNode, fromPort, toNode, toPort));
        });
        return true;
    }

    /// <summary>Takes nodes away, and the links to and from them.</summary>
    public void DeleteNodes(IReadOnlyCollection<string> ids)
    {
        if (ids.Count == 0) return;
        Change(ids.Count == 1 ? "Delete Node" : "Delete Nodes", g =>
        {
            g.Nodes.RemoveAll(n => ids.Contains(n.Id));
            g.Links.RemoveAll(l => ids.Contains(l.From) || ids.Contains(l.To));
        });
        _view.SelectedNodes.ExceptWith(ids);
    }

    /// <summary>Copies nodes (and the links between them) a little down and to the right, and selects the copies.</summary>
    public void Duplicate(IReadOnlyCollection<string> ids)
    {
        var copies = new Dictionary<string, string>();
        Change("Duplicate", g =>
        {
            foreach (var node in g.Nodes.Where(n => ids.Contains(n.Id) && n.Type != "Surface").ToList())
            {
                var copy = new ShaderGraphNode { Type = node.Type, Position = node.Position + new Vector2(40, 40), Settings = new(node.Settings) };
                copies[node.Id] = copy.Id;
                g.Nodes.Add(copy);
            }
            foreach (var link in g.Links.Where(l => copies.ContainsKey(l.From) && copies.ContainsKey(l.To)).ToList())
                g.Links.Add(link with { From = copies[link.From], To = copies[link.To] });
        });
        _view.ClearSelection();
        _view.SelectedNodes.UnionWith(copies.Values);
    }

    static string LinkId(ShaderGraphLink l) => $"{l.From}.{l.FromPort}>{l.To}.{l.ToPort}";

    // ---------------------------------------------------------------- the panel

    protected override void OnGui(Gui gui)
    {
        _frameStart = _graph.Clone();
        DrawHeader(gui);
        if (_error is not null) gui.Callout(_error, TextTone.Error);

        using (gui.Table("##shaderGraphSplit", [0.7f, 0.3f]))
        {
            gui.NextCell();
            DrawGraph(gui);
            gui.NextCell();
            using (gui.ScrollArea("##shaderGraphSide")) DrawSide(gui);
        }
        DrawPopups(gui);
    }

    void DrawHeader(Gui gui)
    {
        if (_path is null) gui.Text("Not saved anywhere: open a .shadergraph file from the Project panel, or make one there (Create > New Shader Graph).", TextTone.Muted);
        else gui.Text(_path, TextTone.Muted);
        gui.SameLine();
        if (gui.Button("Frame All")) _view.RequestFrame();
        gui.Tooltip("Show every node (F)");
        gui.SameLine();
        if (gui.Button("Add Node..."))
        {
            (_addAt, _addFrom, _search) = (_view.ScreenToWorld(new Vector2(240, 160)), null, "");
            _pendingPopup = AddPopup;
        }
        gui.Tooltip("Pick a kind of node to add (or right-click in the graph)");
        gui.SameLine();
        var count = _problems.Count;
        gui.Text(count == 0 ? $"{_graph.Nodes.Count} nodes  ·  compiles" : $"{count} problem{(count == 1 ? "" : "s")}", count == 0 ? TextTone.Muted : TextTone.Warning);
        if (count > 0) gui.Tooltip(string.Join("\n", _problems.Select(p => p.Message)));
    }

    // ---------------------------------------------------------------- the graph

    static Vector4 ColorOf(GraphValue type) => type switch
    {
        GraphValue.Float => new(.7f, .72f, .76f, 1),
        GraphValue.Vector2 => new(.45f, .85f, .55f, 1),
        GraphValue.Vector3 => new(.98f, .82f, .35f, 1),
        GraphValue.Vector4 => new(.92f, .5f, .85f, 1),
        _ => new(.55f, .75f, 1f, 1),
    };

    static Vector4 CategoryColor(string category) => category switch
    {
        "Output" => new(.95f, .55f, .3f, 1),
        "Properties" => new(.55f, .6f, 1f, 1),
        "Inputs" => new(.4f, .78f, .95f, 1),
        "Maths" => new(.55f, .62f, .72f, 1),
        "Vectors" => new(.5f, .8f, .6f, 1),
        "Patterns" => new(.8f, .6f, .95f, 1),
        "UV" => new(.45f, .85f, .7f, 1),
        "Lighting" => new(.98f, .82f, .35f, 1),
        "Vertex" => new(.95f, .45f, .55f, 1),
        _ => new(.6f, .65f, .75f, 1),
    };

    List<GraphNode> BuildNodes()
    {
        var nodes = new List<GraphNode>();
        foreach (var node in _graph.Nodes)
        {
            var type = ShaderGraph.Types.Find(node.Type);
            var view = new GraphNode(node.Id, type?.Title ?? node.Type, node.Position)
            {
                Subtitle = type?.Category.ToUpperInvariant() ?? "UNKNOWN",
                Color = type is null ? new Vector4(.95f, .4f, .38f, 1) : CategoryColor(type.Category),
                Width = node.Type == "Surface" ? 220 : 190,
            };
            if (type is not null)
            {
                foreach (var p in type.Inputs) view.Inputs.Add(new GraphPort(p.Id, InputLabel(node, p), PortSide.Input, ColorOf(p.Type), MaxLinks: 1));
                foreach (var p in type.Outputs) view.Outputs.Add(new GraphPort(p.Id, p.Label, PortSide.Output, ColorOf(p.Type)));
                var settings = ShaderGraph.SettingsOf(node);
                foreach (var s in type.Settings.Take(2)) view.Lines.Add($"{s.Label}: {Short(settings.GetValueOrDefault(s.Id, s.Default))}");
            }
            var problem = _problems.FirstOrDefault(p => p.Node == node.Id);
            if (problem is not null)
            {
                view.Badge = "PROBLEM";
                view.Color = new Vector4(.95f, .4f, .38f, 1);
                view.Lines.Add(problem.Message.Length > 60 ? problem.Message[..57] + "..." : problem.Message);
            }
            nodes.Add(view);
        }
        return nodes;
    }

    // An input's label, with its value when nothing is joined to it.
    string InputLabel(ShaderGraphNode node, GraphPortType port) =>
        _graph.LinkInto(node.Id, port.Id) is not null ? port.Label : $"{port.Label}  {Short(node.Settings.GetValueOrDefault("in." + port.Id, port.Default))}";

    static string Short(string value) => value.Length > 18 ? value[..15] + "..." : value;

    List<GraphLink> BuildLinks() =>
    [
        .. _graph.Links.Select(l => new GraphLink(LinkId(l), l.From, l.FromPort, l.To, l.ToPort)
        {
            Color = ShaderGraph.Types.Find(_graph.Node(l.From)?.Type ?? "")?.Outputs.FirstOrDefault(o => o.Id == l.FromPort) is { } port ? ColorOf(port.Type) : null,
        }),
    ];

    void DrawGraph(Gui gui)
    {
        var options = new NodeGraphOptions
        {
            Validate = (from, to) => CanConnect(from.NodeId, to.NodeId),
            EmptyHint = "Right-click to add a node.",
        };
        var framing = _view.FramePending;
        var nodes = BuildNodes();
        var result = NodeGraph.Draw(gui, "##shaderGraph", 0, _view, nodes, BuildLinks(), options);
        // Framed out so far that the ports' names wouldn't show (below about two thirds): come back in to where they do, keeping the middle of the graph where it was.
        if (framing && !_view.FramePending && _view.Zoom < MinFramedZoom && nodes.Count > 0)
        {
            var min = nodes.Aggregate(new Vector2(float.MaxValue), (m, n) => Vector2.Min(m, _view.PositionOf(n)));
            var max = nodes.Aggregate(new Vector2(float.MinValue), (m, n) => Vector2.Max(m, _view.PositionOf(n) + new Vector2(n.Width, n.Height)));
            var middle = (min + max) / 2;
            var onScreen = _view.Pan + middle * _view.Zoom;
            _view.Zoom = MinFramedZoom;
            _view.Pan = onScreen - middle * MinFramedZoom;
        }

        if (result.Moved.Count > 0)
            Change(result.Moved.Count == 1 ? "Move Node" : "Move Nodes", g =>
            {
                foreach (var id in result.Moved)
                    if (g.Node(id) is { } node && _view.Positions.TryGetValue(id, out var at)) node.Position = at;
            });
        if (result.Connect is { } c) Connect(c.FromNode, c.FromPort, c.ToNode, c.ToPort);
        if (result.DeleteLinks.Count > 0)
            Change("Delete Link", g => g.Links.RemoveAll(l => result.DeleteLinks.Contains(LinkId(l))));
        if (result.DeleteNodes.Count > 0) DeleteNodes(result.DeleteNodes);
        if (result.DroppedOnEmpty is { } drop)
        {
            (_addAt, _addFrom, _search) = (drop.World, drop.From, "");
            _pendingPopup = AddPopup;
        }
        else if (result.Context is { } context)
        {
            if (context.NodeId is { } node)
            {
                _contextNode = node;
                _pendingPopup = NodePopup;
            }
            else if (context.LinkId is { } link) Change("Delete Link", g => g.Links.RemoveAll(l => LinkId(l) == link));
            else
            {
                (_addAt, _addFrom, _search) = (context.World, null, "");
                _pendingPopup = AddPopup;
            }
        }
    }

    // ---------------------------------------------------------------- menus

    // A popup asked for inside the table, opened outside it (a popup's name counts where it is opened).
    string? _pendingPopup;

    void DrawPopups(Gui gui)
    {
        if (_pendingPopup is { } open) { gui.OpenPopup(open); _pendingPopup = null; }
        if (gui.Popup(AddPopup))
        {
            DrawAddMenu(gui);
            gui.EndContextMenu();
        }
        if (gui.Popup(NodePopup))
        {
            var ids = _view.SelectedNodes.Contains(_contextNode ?? "") ? _view.SelectedNodes.ToList() : [.. new[] { _contextNode! }];
            if (gui.MenuItem("Duplicate", ids.Any(id => _graph.Node(id)?.Type != "Surface"))) Duplicate(ids);
            if (gui.MenuItem("Delete", shortcut: "Del")) DeleteNodes(ids);
            gui.EndContextMenu();
        }
    }

    void DrawAddMenu(Gui gui)
    {
        gui.SearchField("##shaderGraphSearch", ref _search, "Search nodes");
        var types = ShaderGraph.Types.All.Where(t => t.Id != "Surface" || !_graph.Nodes.Any(n => n.Type == "Surface"));
        if (_addFrom is { } from)
        {
            // Dragged from a port: only kinds with something to join it to.
            types = types.Where(t => from.Side == PortSide.Output ? t.Inputs.Length > 0 : t.Outputs.Length > 0);
        }
        if (_search.Trim() is { Length: > 0 } search)
        {
            foreach (var type in types.Where(t => t.Title.Contains(search, StringComparison.OrdinalIgnoreCase) || t.Category.Contains(search, StringComparison.OrdinalIgnoreCase)))
                if (gui.MenuItem($"{type.Title}##{type.Id}")) Picked(type);
            return;
        }
        foreach (var category in types.GroupBy(t => t.Category))
        {
            if (!gui.Menu(category.Key)) continue;
            foreach (var type in category)
            {
                if (gui.MenuItem($"{type.Title}##{type.Id}")) Picked(type);
                if (type.Description.Length > 0) gui.Tooltip(type.Description);
            }
            gui.EndMenu();
        }
    }

    // A kind picked from the add menu: made where it was asked for, and joined to the port it was dragged from.
    void Picked(GraphNodeType type)
    {
        if (AddNode(type.Id, _addAt) is not { } id || _addFrom is not { } from) return;
        if (from.Side == PortSide.Output) Connect(from.NodeId, from.PortId, id, type.Inputs[0].Id);
        else Connect(id, type.Outputs[0].Id, from.NodeId, from.PortId);
        _addFrom = null;
    }

    // ---------------------------------------------------------------- the side: preview, settings, problems

    void DrawSide(Gui gui)
    {
        DrawPreview(gui);
        gui.Separator();
        if (Selected is { } id && _graph.Node(id) is { } node) DrawNode(gui, node);
        else DrawGraphSettings(gui);

        if (_problems.Count > 0 && gui.Section("Problems"))
            foreach (var problem in _problems)
            {
                if (gui.Selectable(problem.Message, problem.Node is not null && Selected == problem.Node, TextTone.Warning) && problem.Node is { } at)
                {
                    _view.ClearSelection();
                    _view.SelectedNodes.Add(at);
                }
            }
        if (gui.Section("Shader Code", defaultOpen: false)) gui.SelectableText("##shaderGraphCode", _code, 260);
    }

    void DrawGraphSettings(Gui gui)
    {
        gui.Heading("Shader");
        var name = _graph.Name;
        var changed = gui.TextField("Name", ref name, 80);
        if (changed) _graph.Name = name;
        gui.Tooltip("What the shader is called in the shader menus");
        Edited(gui, "Rename Shader", changed);
        var description = _graph.Description;
        changed = gui.TextArea("Description", ref description, 60, 400);
        if (changed) _graph.Description = description;
        Edited(gui, "Describe Shader", changed);
        gui.Paragraph("Select a node to change its settings.", TextTone.Muted);
    }

    void DrawNode(Gui gui, ShaderGraphNode node)
    {
        if (ShaderGraph.Types.Find(node.Type) is not { } type)
        {
            gui.Callout($"There's no kind of node called \"{node.Type}\".", TextTone.Error);
            return;
        }
        gui.Heading(type.Title);
        if (type.Description.Length > 0) gui.Paragraph(type.Description, TextTone.Muted);
        if (_problems.FirstOrDefault(p => p.Node == node.Id) is { } problem) gui.Callout(problem.Message, TextTone.Warning);

        var settings = ShaderGraph.SettingsOf(node);
        foreach (var setting in type.Settings)
        {
            var value = settings.GetValueOrDefault(setting.Id, setting.Default);
            var label = $"{setting.Label}##{node.Id}.{setting.Id}";
            switch (setting.Kind)
            {
                case GraphSettingKind.Number:
                {
                    var f = Number(value);
                    var changed = setting.Max > setting.Min && setting.Max - setting.Min <= 100 ? gui.Slider(label, ref f, setting.Min, setting.Max) : gui.FloatField(label, ref f, 0.01f);
                    if (changed) node.Settings[setting.Id] = ShaderGraph.Glsl(f);
                    Edited(gui, $"Change {setting.Label}", changed);
                    break;
                }
                case GraphSettingKind.Color:
                {
                    var c = ShaderGraph.ParseColor(value);
                    var changed = gui.ColorField(label, ref c);
                    if (changed) node.Settings[setting.Id] = Hex(c);
                    Edited(gui, $"Change {setting.Label}", changed);
                    break;
                }
                case GraphSettingKind.Text:
                {
                    var text = value;
                    var changed = gui.TextField(label, ref text, 64);
                    if (changed) node.Settings[setting.Id] = text;
                    Edited(gui, $"Change {setting.Label}", changed);
                    break;
                }
                case GraphSettingKind.Choice:
                {
                    var choices = setting.Choices ?? [];
                    var index = Math.Max(0, Array.IndexOf(choices, value));
                    var changed = gui.Dropdown(label, ref index, choices);
                    if (changed) node.Settings[setting.Id] = choices[index];
                    Edited(gui, $"Change {setting.Label}", changed);
                    break;
                }
            }
        }

        // The values of inputs nothing is joined to.
        var open = type.Inputs.Where(p => _graph.LinkInto(node.Id, p.Id) is null).ToList();
        if (open.Count == 0) return;
        gui.Space();
        gui.Text("Inputs not joined to anything", TextTone.Muted);
        foreach (var port in open) DrawInputValue(gui, node, port);
    }

    void DrawInputValue(Gui gui, ShaderGraphNode node, GraphPortType port)
    {
        var key = "in." + port.Id;
        var value = node.Settings.GetValueOrDefault(key, port.Default);
        var label = $"{port.Label}##{node.Id}.{key}";
        var parts = value.Split(',', StringSplitOptions.TrimEntries);
        bool changed;
        if (port.Type == GraphValue.Float || (port.Type == GraphValue.Any && parts.Length == 1))
        {
            var f = Number(parts[0]);
            changed = gui.FloatField(label, ref f, 0.01f);
            if (changed) node.Settings[key] = ShaderGraph.Glsl(f);
        }
        else if (port.Type == GraphValue.Vector3 && (port.Label.Contains("Color", StringComparison.OrdinalIgnoreCase) || port.Label.Contains("Emission", StringComparison.OrdinalIgnoreCase)))
        {
            // A colour typed into an input is linear, as the shader uses it: shown as a colour to pick.
            var c = new Vector4(Part(parts, 0), Part(parts, 1), Part(parts, 2), 1);
            changed = gui.ColorField(label, ref c);
            if (changed) node.Settings[key] = string.Join(",", ShaderGraph.Glsl(c.X), ShaderGraph.Glsl(c.Y), ShaderGraph.Glsl(c.Z));
        }
        else
        {
            var text = value;
            changed = gui.TextField(label, ref text, 64);
            gui.Tooltip("Numbers separated by commas: one for a number, two to four for a vector");
            if (changed) node.Settings[key] = text;
        }
        Edited(gui, $"Change {port.Label}", changed);
    }

    static float Number(string text) => float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var f) ? f : 0;

    static float Part(string[] parts, int i) => i < parts.Length ? Number(parts[i]) : 0;

    static string Hex(Vector4 c)
    {
        static int B(float v) => Math.Clamp((int)MathF.Round(v * 255), 0, 255);
        return $"#{B(c.X):x2}{B(c.Y):x2}{B(c.Z):x2}{B(c.W):x2}";
    }

    void DrawPreview(Gui gui)
    {
        if (_path is null) return;
        IGraphics graphics;
        try { graphics = Editor.Graphics; _target ??= graphics.CreateRenderTexture(); }
        catch (Exception e) when (e is NotSupportedException or InvalidOperationException) { return; }
        if (_previewScene is null)
        {
            _previewScene = new Scene { Name = "Shader Preview" };
            _previewShape = new Entity { Name = "Shape" };
            _previewShape.Add(new MeshRenderer { Shape = PrimitiveShape.Sphere, Shader = _path });
            _previewScene.Attach(_previewShape, null);
            var sun = new Entity { Name = "Sun" };
            sun.Transform.Rotation = new Vector3(-35, 40, 0);
            sun.Add(new Light { Kind = LightType.Directional, Intensity = 2.5f, Shadows = ShadowMode.None });
            _previewScene.Attach(sun, null);
        }
        var renderer = _previewShape!.Get<MeshRenderer>()!;
        renderer.Shader = _path;
        renderer.Shape = PreviewPrimitives[_previewShapeIndex];
        var flat = renderer.Shape == PrimitiveShape.Plane;
        _previewShape.Transform.Position = new Vector3(0, 0, -3.2f);
        _previewShape.Transform.Rotation = new Vector3(flat ? 55 : 0, _spin ? (float)(Environment.TickCount64 % 36000) / 100f * 2 : 30, 0);
        _previewShape.Transform.Scale = flat ? new Vector3(1.6f) : new Vector3(1.9f);

        var width = MathF.Max(gui.AvailableWidth, 40);
        var view = SceneView.From(Vector3.Zero, Matrix4x4.Identity, Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI * 40f / 180, 1, .05f, 100), new Vector4(.1f, .11f, .13f, 1),
            sky: true, fog: false, postProcessing: false);
        var pixels = (int)Math.Clamp(width * 1.5f, 256, 900);
        _target.Render(pixels, pixels, context => SceneRenderer.RenderPreview(context, _previewScene, view));
        gui.Viewport("##shaderGraphPreview", _target, new Vector2(width, width), aspect: 1);
        gui.Dropdown("Shape##shaderGraphShape", ref _previewShapeIndex, PreviewShapes);
        gui.Toggle("Spin##shaderGraphSpin", ref _spin);
        if (Shaders.Find(_path) is { Error: { } error } && _problems.Count == 0) gui.Callout(error, TextTone.Error);
    }
}
