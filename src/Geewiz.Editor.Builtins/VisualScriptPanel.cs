using System.Numerics;
using Geewiz.Core;

namespace Geewiz.Editor.Builtins;

/// <summary>
/// Edits a visual script (a <c>.graph</c> file): blocks joined by wires, starting from events. Drag from a port to join it (or into empty space to pick what goes there),
/// right-click to add blocks. The selected block's settings, the graph's variables and what is wrong with it are on the right. Every change is written to the file at once, so a
/// running game takes it up, and can be undone. While the game plays, blocks light up as they run and show the values they gave.
/// </summary>
[Panel("Visual Script", Id = Id, Zone = DockZone.Center, Menu = "Window/Visual Script", MenuOrder = 18, Width = 1200, Height = 760)]
public sealed class VisualScriptPanel : EditorPanel
{
    public const string Id = "geewiz.visualScript";
    const float MinFramedZoom = 0.85f, GlowSeconds = 0.6f;
    const string AddPopup = "##graphAdd", BlockPopup = "##graphBlock";

    VisualGraph _graph = VisualGraph.Starter();
    VisualGraph _frameStart = VisualGraph.Starter();
    VisualGraph? _gestureBefore;
    bool _gestureActive;
    string? _path, _error;
    VisualProgram _program = VisualProgram.Compile(new());
    readonly NodeGraphState _view = new();

    Vector2 _addAt;
    GraphPortRef? _addFrom;
    string? _contextBlock;
    string _search = "";
    bool _focusSearch;
    List<Entry> _entries = [];
    static string? _clipboard;

    /// <summary>A block the add menu offers: a kind, with settings already made (Get speed).</summary>
    sealed record Entry(string Title, string Category, string Type, string Tip, BlockPorts Ports, (string Name, string Value)[] Set);

    public VisualGraph Graph => _graph;

    /// <summary>The file it is written to (a project path such as Assets/Graphs/Door.graph), or null.</summary>
    public string? Path => _path;
    public IReadOnlyList<GraphProblem> Problems => _program.Problems;
    public string? Error => _error;

    /// <summary>The one block selected, or null.</summary>
    public string? Selected => _view.SelectedNodes.Count == 1 ? _view.SelectedNodes.First() : null;

    public override string Title => $"Visual Script{(_path is null ? "" : " · " + System.IO.Path.GetFileNameWithoutExtension(_path))}";

    string? Full(string? path) => path is null ? null : System.IO.Path.IsPathRooted(path) ? path : System.IO.Path.Combine(Editor.Project.Root ?? Prefabs.ProjectRoot ?? "", path);

    // ---------------------------------------------------------------- opening

    public static VisualScriptPanel? OpenFile(IEditorContext editor, string path)
    {
        if (editor.Panels.Open(Id) is not VisualScriptPanel panel) return null;
        panel.Load(path);
        return panel;
    }

    /// <summary>Reads a graph file to edit. False (with <see cref="Error"/> set) when it can't be read.</summary>
    public bool Load(string path)
    {
        try
        {
            var graph = VisualGraph.Parse(File.ReadAllText(Full(path)!));
            (_path, _error, _graph, _gestureActive) = (path, null, graph, false);
            _view.Positions.Clear();
            _view.ClearSelection();
            _view.RequestFrame();
            Compile();
            return true;
        }
        catch (Exception e) when (e is IOException or System.Text.Json.JsonException or UnauthorizedAccessException)
        {
            _error = $"{path} can't be read: {e.Message}";
            return false;
        }
    }

    protected override void OnOpen()
    {
        Compile();
        // Dev/test: GEEWIZ_GRAPH_FILE=Assets/... opens that graph with the panel (so a capture can show it).
        if (_path is null && Environment.GetEnvironmentVariable("GEEWIZ_GRAPH_FILE") is { Length: > 0 } file) Load(file);
    }

    // ---------------------------------------------------------------- changing it

    void Compile() => _program = VisualProgram.Compile(_graph, _path ?? "");

    /// <summary>The graph changed: look for problems again and write it to the file.</summary>
    void Touch()
    {
        Compile();
        if (_path is not null) Write(_path, _graph);
    }

    void Write(string path, VisualGraph graph)
    {
        try
        {
            File.WriteAllText(Full(path)!, graph.ToJson());
            _error = null;
            VisualGraphs.Changed(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _error = $"Couldn't write {path}: {e.Message}"; }
    }

    /// <summary>Puts a whole graph back (an undo or a redo), into the file it was a change of.</summary>
    void Replace(string? path, VisualGraph graph)
    {
        if (path != _path) { if (path is not null) Write(path, graph); return; }
        _graph = graph;
        _view.Positions.Clear();
        _view.SelectedNodes.RemoveWhere(id => graph.Block(id) is null);
        Touch();
    }

    void Record(string name, VisualGraph before)
    {
        var (after, path) = (_graph.Clone(), _path);
        Editor.Undo.Record(new UndoableAction(name, () => Replace(path, after.Clone()), () => Replace(path, before.Clone())));
    }

    /// <summary>A change made now, undoable as one step.</summary>
    public void Change(string name, Action<VisualGraph> change)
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

    static Vector2 Snap(Vector2 at) => new(MathF.Round(at.X / 20) * 20, MathF.Round(at.Y / 20) * 20);

    /// <summary>Adds a block of a kind and selects it. Returns its id, or null for a kind there's none of.</summary>
    public string? AddBlock(string type, Vector2 at, params (string Name, string Value)[] set)
    {
        if (BlockTypes.Find(type) is not { } kind) return null;
        GraphBlock? made = null;
        Change($"Add {kind.Title}", g => { var p = Snap(at); made = g.Add(type, p.X, p.Y, set); });
        _view.ClearSelection();
        _view.SelectedNodes.Add(made!.Id);
        return made.Id;
    }

    /// <summary>Why an output can't be joined to an input (null: it can).</summary>
    public string? CanConnect(string from, string output, string to, string input)
    {
        if (from == to && Port(from, output, false) is { IsFlow: false }) return "A block can't take its own value.";
        if (Port(from, output, false) is not { } source || Port(to, input, true) is not { } target) return "There's nothing to join here.";
        if (BlockValues.WhyNot(source.Type, target.Type) is { } why) return why;
        if (source.IsFlow || !IsValue(from)) return null;
        // A ring of values, each needing the next.
        var next = new Stack<string>([to]);
        var seen = new HashSet<string>();
        while (next.TryPop(out var at))
        {
            if (at == from) return "That value would need itself.";
            if (!seen.Add(at) || !IsValue(at)) continue;
            foreach (var wire in _graph.Wires.Where(w => w.From == at)) next.Push(wire.To);
        }
        return null;
    }

    bool IsValue(string block) => _graph.Block(block) is { } b && BlockTypes.Find(b.Type)?.Kind == BlockKind.Value;
    BlockPort? Port(string block, string port, bool input) => _graph.Block(block) is { } b && BlockTypes.Shape(_graph, b) is { } shape ? input ? shape.Input(port) : shape.Output(port) : null;

    /// <summary>Joins an output to an input. False when it can't be.</summary>
    public bool Connect(string from, string output, string to, string input)
    {
        if (CanConnect(from, output, to, input) is not null) return false;
        Change("Join", g => g.Join(g.Block(from)!, output, g.Block(to)!, input));
        return true;
    }

    /// <summary>Takes blocks away, and the wires to and from them.</summary>
    public void DeleteBlocks(IReadOnlyCollection<string> ids)
    {
        if (ids.Count == 0) return;
        Change(ids.Count == 1 ? "Delete Block" : "Delete Blocks", g =>
        {
            g.Blocks.RemoveAll(b => ids.Contains(b.Id));
            g.Wires.RemoveAll(w => ids.Contains(w.From) || ids.Contains(w.To));
        });
        _view.SelectedNodes.ExceptWith(ids);
    }

    string? Cut(IReadOnlyCollection<string> ids)
    {
        var part = _graph.Clone();
        part.Blocks.RemoveAll(b => !ids.Contains(b.Id));
        part.Wires.RemoveAll(w => !ids.Contains(w.From) || !ids.Contains(w.To));
        part.Variables.RemoveAll(v => !part.Blocks.Any(b => b.Set.GetValueOrDefault("variable") == v.Name));
        return part.Blocks.Count == 0 ? null : part.ToJson();
    }

    void Paste(string json, string name)
    {
        var part = VisualGraph.Parse(json);
        var ids = part.Blocks.ToDictionary(b => b.Id, _ => Guid.NewGuid().ToString("N")[..8]);
        Change(name, g =>
        {
            foreach (var variable in part.Variables.Where(v => g.Variable(v.Name) is null)) g.Variables.Add(variable);      // pasted from another graph, with what it needs
            foreach (var block in part.Blocks)
            {
                block.Id = ids[block.Id];
                block.At += new Vector2(40, 40);
                g.Blocks.Add(block);
            }
            g.Wires.AddRange(part.Wires.Select(w => w with { From = ids[w.From], To = ids[w.To] }));
        });
        _view.ClearSelection();
        _view.SelectedNodes.UnionWith(ids.Values);
    }

    /// <summary>Copies blocks, and the wires between them, a little down and to the right, and selects the copies.</summary>
    public void Duplicate(IReadOnlyCollection<string> ids) { if (Cut(ids) is { } part) Paste(part, "Duplicate"); }

    public void Copy(IReadOnlyCollection<string> ids) => _clipboard = Cut(ids) ?? _clipboard;
    public void PasteCopied() { if (_clipboard is not null) Paste(_clipboard, "Paste Blocks"); }

    // ---------------------------------------------------------------- variables

    /// <summary>Adds a variable, with a name none has yet. Returns the name.</summary>
    public string AddVariable(string name = "value", VariableKind kind = VariableKind.Number)
    {
        var free = Free(name);
        Change("Add Variable", g => g.Variables.Add(new() { Name = free, Kind = kind, Id = g.Variables.Any(v => v.Key == free) ? Guid.NewGuid().ToString("N")[..8] : null }));
        return free;
    }

    string Free(string name)
    {
        if (_graph.Variable(name) is null) return name;
        for (var n = 2; ; n++) if (_graph.Variable($"{name} {n}") is null) return $"{name} {n}";
    }

    /// <summary>Renames a variable, in the blocks that use it too. What objects and saved games have for it stays.</summary>
    public bool RenameVariable(string from, string to)
    {
        to = to.Trim();
        if (to.Length == 0 || to == from || _graph.Variable(to) is not null || _graph.Variable(from) is null) return false;
        Change("Rename Variable", g =>
        {
            var variable = g.Variable(from)!;
            variable.Id = variable.Key == to ? null : variable.Key;
            variable.Name = to;
            foreach (var block in g.Blocks.Where(b => b.Type.StartsWith("variable.", StringComparison.Ordinal) && b.Set.GetValueOrDefault("variable") == from)) block.Set["variable"] = to;
        });
        return true;
    }

    public void DeleteVariable(string name) => Change("Delete Variable", g => g.Variables.RemoveAll(v => v.Name == name));

    // ---------------------------------------------------------------- the panel

    protected override void OnGui(Gui gui)
    {
        _frameStart = _graph.Clone();
        if (_program.Catalogue != BlockTypes.Version) { _entries = []; Compile(); }        // the scripts were built again
        var watched = Watched();
        DrawHeader(gui, watched);
        if (_error is not null) gui.Callout(_error, TextTone.Error);
        if (_path is null && Editor.Selection.Active is Entity on && on.Get<VisualScript>() is { graph.Length: > 0 } script && File.Exists(Full(script.graph))) Load(script.graph);
        if (_path is null)
        {
            gui.Paragraph("Make behaviour by joining blocks instead of writing code. Open a .graph file from the Project panel, or start a new one.", TextTone.Muted);
            var chosen = gui.Slot("Open", null, AssetSlots.Graph(Editor, null));
            if (chosen.Chosen is { } file) Load(file);
            if (Editor.Project.Root is { } root && gui.Button("New Visual Script")) Load(System.IO.Path.GetRelativePath(root, ProjectFiles.NewGraph(System.IO.Path.Combine(root, "Assets", "Graphs"))).Replace('\\', '/'));
            return;
        }
        using (gui.Table("##graphSplit", [0.72f, 0.28f]))
        {
            gui.NextCell();
            DrawGraph(gui, watched);
            gui.NextCell();
            using (gui.ScrollArea("##graphSide")) DrawSide(gui, watched);
        }
        DrawPopups(gui);
    }

    /// <summary>The object in the running game whose blocks are shown: the selected one, or the first that runs this graph.</summary>
    VisualScript? Watched()
    {
        if (!Editor.PlayMode.IsPlaying || _path is null) return null;
        VisualScript? On(Entity e) => e.Components.OfType<VisualScript>().FirstOrDefault(v => v.graph == _path && v.Program is not null);
        return Editor.Selection.Active is Entity { Scene: not null } selected && On(selected) is { } chosen ? chosen : Editor.Scenes.Active.All().Select(On).FirstOrDefault(v => v is not null);
    }

    void DrawHeader(Gui gui, VisualScript? watched)
    {
        if (_path is null) return;
        gui.Text(_path, TextTone.Muted);
        gui.SameLine();
        if (gui.Button("Add Block...")) OpenAdd(_view.ScreenToWorld(new Vector2(260, 180)), null);
        gui.Tooltip("Pick a block to add (or right-click in the graph)");
        gui.SameLine();
        if (gui.Button("Frame All")) _view.RequestFrame();
        gui.Tooltip("Show every block (F)");
        gui.SameLine();
        var errors = Problems.Count(p => p.IsError);
        if (watched is not null)
        {
            gui.Text($"Showing {watched.Entity!.Name}", TextTone.Accent);
            gui.Tooltip("Blocks light up as this object runs them, with the values they gave. Select another object that uses this graph to see that one.");
        }
        else gui.Text(Problems.Count == 0 ? $"{_graph.Blocks.Count} blocks" : $"{Problems.Count} problem{(Problems.Count == 1 ? "" : "s")}", errors > 0 ? TextTone.Error : Problems.Count > 0 ? TextTone.Warning : TextTone.Muted);
    }

    // ---------------------------------------------------------------- the graph

    static string TitleOf(GraphBlock block, BlockType type) => type.Id switch
    {
        "variable.get" => $"Get {type.Option(block, "variable")}",
        "variable.set" => $"Set {type.Option(block, "variable")}",
        "variable.add" => $"Add to {type.Option(block, "variable")}",
        "event.message" => $"On \"{type.Option(block, "message")}\"",
        "event.key" => $"On {type.Option(block, "key")}",
        "event.action" => $"On {type.Option(block, "action")}",
        _ => type.Title,
    };

    static string Short(string value, int most = 22) => value.Length > most ? value[..(most - 1)] + "…" : value;

    static IEnumerable<string> Wrap(string text, int width)
    {
        foreach (var paragraph in text.Split('\n'))
        {
            var line = "";
            foreach (var word in paragraph.Split(' '))
            {
                if (line.Length > 0 && line.Length + word.Length + 1 > width) { yield return line; line = ""; }
                line += (line.Length > 0 ? " " : "") + word;
            }
            yield return line;
        }
    }

    float GlowOf(VisualScript? watched, string block) => watched?.SinceRan(block) is { } since ? Math.Clamp(1 - since / GlowSeconds, 0, 1) : 0;

    List<GraphNode> BuildNodes(VisualScript? watched)
    {
        var nodes = new List<GraphNode>();
        foreach (var block in _graph.Blocks)
        {
            var type = BlockTypes.Find(block.Type);
            var node = new GraphNode(block.Id, type is null ? block.Type : TitleOf(block, type), block.At)
            {
                Subtitle = type?.Category.Replace("/", " · ").ToUpperInvariant() ?? "MISSING",
                Color = type is null ? new Vector4(.95f, .4f, .38f, 1) : BlockFields.CategoryColor(type.Category),
                Icon = type?.Kind == BlockKind.Event ? GraphIcon.Play : GraphIcon.None,
                Glow = GlowOf(watched, block.Id),
            };
            if (type?.Kind == BlockKind.Note)
            {
                (node.Width, node.Subtitle) = (260, "");
                node.Lines.AddRange(Wrap(type.Option(block, "text"), 38));
                nodes.Add(node);
                continue;
            }
            if (type is not null && type.Shape(_graph, block) is var shape)
            {
                foreach (var p in shape.Inputs)
                    node.Inputs.Add(new(p.Id, p.IsFlow || _graph.Into(block.Id, p.Id) is not null ? p.Label : $"{p.Label}  {TypedValue(block, p)}", PortSide.Input, BlockFields.ColorOf(p.Type), MaxLinks: p.IsFlow ? 0 : 1));
                foreach (var p in shape.Outputs)
                    node.Outputs.Add(new(p.Id, watched?.LastOf(block.Id, p.Id) is { } value ? $"{p.Label}  {Short(value, 16)}".Trim() : p.Label, PortSide.Output, BlockFields.ColorOf(p.Type), MaxLinks: p.IsFlow ? 1 : 0));
                var options = type.Options.Where(o => o.Kind != BlockOptionKind.Variable && o.Id is not ("message" or "key" or "action" or "ways")).Select(o => (o.Label, Value: type.Option(block, o.Id))).Where(o => o.Value.Length > 0).ToList();
                if (options.Count > 0) node.Lines.Add(string.Join("  ·  ", options.Select(o => $"{o.Label}: {o.Value}")));
                float Widest(List<GraphPort> ports) => ports.Count == 0 ? 0 : ports.Max(p => p.Label.Length) * 6.6f + 14;
                node.Width = Math.Clamp(MathF.Ceiling(MathF.Max(node.Title.Length * 8f + 60, Widest(node.Inputs) + Widest(node.Outputs) + 24) / 20) * 20, 160, 320);
            }
            if ((watched?.ErrorOf(block.Id) ?? Problems.FirstOrDefault(p => p.Block == block.Id && p.IsError)?.Message ?? Problems.FirstOrDefault(p => p.Block == block.Id)?.Message) is { } wrong)
            {
                var warning = watched?.ErrorOf(block.Id) is null && !Problems.Any(p => p.Block == block.Id && p.IsError);
                node.Badge = warning ? "UNUSED" : "PROBLEM";
                if (!warning) { node.Color = new Vector4(.95f, .4f, .38f, 1); node.Lines.AddRange(Wrap(wrong, (int)(node.Width / 6.2f)).Take(4)); }
            }
            nodes.Add(node);
        }
        return nodes;
    }

    // What an input has when nothing is joined to it.
    static string TypedValue(GraphBlock block, BlockPort port)
    {
        var text = block.Set.TryGetValue(port.Id, out var typed) ? typed : port.Default;
        if (BlockFields.IsThing(port.Type!)) return text.Length == 0 || port.Type != typeof(Entity) ? "This object" : Short(text);
        if (BlockFields.IsList(port.Type!)) return "—";
        if (port.Type == typeof(string) || port.Type == typeof(object)) return text.Length == 0 ? "—" : Short(port.File is null ? text : System.IO.Path.GetFileNameWithoutExtension(text));
        try { return Short(BlockValues.Show(BlockValues.Parse(text, port.Type!))); }
        catch (BlockException) { return Short(text); }
    }

    static string WireId(GraphWire w) => $"{w.From}.{w.Out}>{w.To}.{w.In}";

    List<GraphLink> BuildLinks(VisualScript? watched) =>
    [
        .. _graph.Wires.Select(w => new GraphLink(WireId(w), w.From, w.Out, w.To, w.In)
        {
            Color = Port(w.From, w.Out, false) is { } port ? BlockFields.ColorOf(port.Type) : null,
            Glow = MathF.Min(GlowOf(watched, w.From), GlowOf(watched, w.To)),
        }),
    ];

    void DrawGraph(Gui gui, VisualScript? watched)
    {
        var options = new NodeGraphOptions { Validate = (from, to) => CanConnect(from.NodeId, from.PortId, to.NodeId, to.PortId), EmptyHint = "Right-click to add a block. Start with an event." };
        var framing = _view.FramePending;
        var nodes = BuildNodes(watched);
        var result = NodeGraph.Draw(gui, "##visualGraph", 0, _view, nodes, BuildLinks(watched), options);
        if (framing && !_view.FramePending && _view.Zoom < MinFramedZoom && nodes.Count > 0)
        {
            // Too far out to read: come in on the start (the top left) rather than the empty middle.
            var min = nodes.Aggregate(new Vector2(float.MaxValue), (m, n) => Vector2.Min(m, _view.PositionOf(n)));
            _view.Zoom = MinFramedZoom;
            _view.Pan = new Vector2(50, 60) - min * MinFramedZoom;
        }
        if (result.Moved.Count > 0)
            Change(result.Moved.Count == 1 ? "Move Block" : "Move Blocks", g =>
            {
                foreach (var id in result.Moved) if (g.Block(id) is { } block && _view.Positions.TryGetValue(id, out var at)) block.At = at;
            });
        if (result.Connect is { } c) Connect(c.FromNode, c.FromPort, c.ToNode, c.ToPort);
        if (result.DeleteLinks.Count > 0) Change("Delete Wire", g => g.Wires.RemoveAll(w => result.DeleteLinks.Contains(WireId(w))));
        if (result.DeleteNodes.Count > 0) DeleteBlocks(result.DeleteNodes);
        if (result.DroppedOnEmpty is { } drop) OpenAdd(drop.World, drop.From);
        else if (result.Context is { } context)
        {
            if (context.NodeId is { } node) (_contextBlock, _pendingPopup) = (node, BlockPopup);
            else if (context.LinkId is { } link) Change("Delete Wire", g => g.Wires.RemoveAll(w => WireId(w) == link));
            else OpenAdd(context.World, null);
        }
        if (result.Hovered && gui.Modifiers.HasFlag(KeyModifiers.Primary))
        {
            if (gui.KeyPressed("C")) Copy(_view.SelectedNodes);
            else if (gui.KeyPressed("X")) { Copy(_view.SelectedNodes); DeleteBlocks([.. _view.SelectedNodes]); }
            else if (gui.KeyPressed("V")) PasteCopied();
            else if (gui.KeyPressed("D")) Duplicate(_view.SelectedNodes);
        }
    }

    // ---------------------------------------------------------------- menus

    // A popup asked for inside the table, opened outside it (a popup's name counts where it is opened).
    string? _pendingPopup;

    void OpenAdd(Vector2 at, GraphPortRef? from)
    {
        (_addAt, _addFrom, _search, _focusSearch, _pendingPopup) = (at, from, "", true, AddPopup);
        _entries = Entries(from);
    }

    /// <summary>What can be added, in the order of the menu; only what can be joined to a port that was dragged from.</summary>
    List<Entry> Entries(GraphPortRef? from)
    {
        var port = from is { } f ? Port(f.NodeId, f.PortId, f.Side == PortSide.Input) : null;
        var all = new List<Entry>();
        foreach (var type in BlockTypes.All)
        {
            if (type.Id is "variable.get" or "variable.set" or "variable.add")
            {
                foreach (var variable in _graph.Variables.Where(v => type.Id != "variable.add" || v.Kind == VariableKind.Number)) Offer(type, ("variable", variable.Name));
                continue;
            }
            Offer(type);
        }
        return all;

        void Offer(BlockType type, params (string, string)[] set)
        {
            var block = new GraphBlock { Type = type.Id };
            foreach (var (name, value) in set) block.Set[name] = value;
            var shape = type.Shape(_graph, block);
            if (port is not null && Fitting(shape, port, from!.Value.Side) is null) return;
            all.Add(new(TitleOf(block, type), type.Category, type.Id, type.Tip, shape, set));
        }
    }

    /// <summary>The port of a new block that one dragged from should be joined to: the same kind of value if it has one, else one it can turn into.</summary>
    static BlockPort? Fitting(BlockPorts shape, BlockPort port, PortSide side)
    {
        var ports = side == PortSide.Output ? shape.Inputs : shape.Outputs;
        return ports.FirstOrDefault(p => p.Type == port.Type)
            ?? ports.FirstOrDefault(p => (side == PortSide.Output ? BlockValues.WhyNot(port.Type, p.Type) : BlockValues.WhyNot(p.Type, port.Type)) is null);
    }

    void DrawPopups(Gui gui)
    {
        if (_pendingPopup is { } open) { gui.OpenPopup(open); _pendingPopup = null; }
        if (gui.Popup(AddPopup))
        {
            DrawAddMenu(gui);
            gui.EndContextMenu();
        }
        if (gui.Popup(BlockPopup))
        {
            var ids = _view.SelectedNodes.Contains(_contextBlock ?? "") ? _view.SelectedNodes.ToList() : [.. new[] { _contextBlock! }];
            if (gui.MenuItem("Duplicate", shortcut: "Ctrl+D")) Duplicate(ids);
            if (gui.MenuItem("Copy", shortcut: "Ctrl+C")) Copy(ids);
            if (gui.MenuItem("Paste", _clipboard is not null, "Ctrl+V")) PasteCopied();
            if (gui.MenuItem("Remove Wires", _graph.Wires.Any(w => ids.Contains(w.From) || ids.Contains(w.To)))) Change("Remove Wires", g => g.Wires.RemoveAll(w => ids.Contains(w.From) || ids.Contains(w.To)));
            if (gui.MenuItem("Delete", shortcut: "Del")) DeleteBlocks(ids);
            gui.EndContextMenu();
        }
    }

    void DrawAddMenu(Gui gui)
    {
        if (_focusSearch) { gui.FocusNext(); _focusSearch = false; }
        gui.SearchField("##graphSearch", ref _search, "Search blocks");
        if (_search.Trim() is { Length: > 0 } search)
        {
            var words = search.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var found = _entries.Where(e => words.All(w => $"{e.Title} {e.Category}".Contains(w, StringComparison.OrdinalIgnoreCase)))
                .OrderBy(e => e.Title.StartsWith(search, StringComparison.OrdinalIgnoreCase) ? 0 : e.Title.Contains(search, StringComparison.OrdinalIgnoreCase) ? 1 : 2)
                .ThenBy(e => e.Category.StartsWith("Components", StringComparison.Ordinal) ? 1 : 0).Take(24).ToList();
            for (var i = 0; i < found.Count; i++)
            {
                if (gui.MenuItem($"{found[i].Title}##{i}", shortcut: found[i].Category.Replace("/", " · "))) { Picked(found[i]); return; }
                if (found[i].Tip.Length > 0) gui.Tooltip(found[i].Tip);
            }
            if (found.Count == 0) gui.Text("No block is called that.", TextTone.Muted);
            else if (gui.KeyPressed("Enter")) { Picked(found[0]); gui.ClosePopup(); }
            return;
        }
        foreach (var group in _entries.GroupBy(e => e.Category.Split('/')[0]))
        {
            if (!gui.Menu(group.Key)) continue;
            foreach (var part in group.GroupBy(e => e.Category))
            {
                var inner = part.Key.Contains('/');
                if (inner && !gui.Menu(BlockTypes.Pretty(part.Key[(part.Key.IndexOf('/') + 1)..]))) continue;
                var n = 0;
                foreach (var entry in part)
                {
                    if (gui.MenuItem($"{entry.Title}##{n++}")) Picked(entry);
                    if (entry.Tip.Length > 0) gui.Tooltip(entry.Tip);
                }
                if (inner) gui.EndMenu();
            }
            gui.EndMenu();
        }
    }

    // Made where it was asked for, and joined to the port it was dragged from, all as one step.
    void Picked(Entry entry)
    {
        var from = _addFrom;
        _addFrom = null;
        GraphBlock? made = null;
        Change($"Add {entry.Title}", g =>
        {
            var at = Snap(_addAt);
            made = g.Add(entry.Type, at.X, at.Y, entry.Set);
            if (from is not { } f || g.Block(f.NodeId) is not { } other || Port(f.NodeId, f.PortId, f.Side == PortSide.Input) is not { } port || Fitting(entry.Ports, port, f.Side) is not { } fits) return;
            if (f.Side == PortSide.Output) g.Join(other, port.Id, made, fits.Id);
            else g.Join(made, fits.Id, other, port.Id);
        });
        _view.ClearSelection();
        _view.SelectedNodes.Add(made!.Id);
    }

    // ---------------------------------------------------------------- the side: the block, the variables, the problems

    void DrawSide(Gui gui, VisualScript? watched)
    {
        using var labels = gui.LabelsOnLeft();
        if (Selected is { } id && _graph.Block(id) is { } block) DrawBlock(gui, block, watched);
        else
        {
            gui.Heading(System.IO.Path.GetFileNameWithoutExtension(_path) ?? "Graph");
            var description = _graph.Description;
            var changed = gui.TextArea("Description", ref description, 50, 600);
            if (changed) _graph.Description = description;
            Edited(gui, "Describe Graph", changed);
            gui.Paragraph("White wires are the order things happen in, starting from an event. Coloured wires carry values. Select a block to change it.", TextTone.Muted);
        }
        if (gui.Section("Variables")) DrawVariables(gui, watched);
        if (Problems.Count > 0 && gui.Section("Problems"))
            foreach (var (problem, i) in Problems.Select((p, i) => (p, i)).ToList())
                if (gui.Selectable($"{problem.Message}##problem{i}", problem.Block is not null && Selected == problem.Block, problem.IsError ? TextTone.Error : TextTone.Warning) && problem.Block is { } at)
                {
                    _view.ClearSelection();
                    _view.SelectedNodes.Add(at);
                }
    }

    void DrawBlock(Gui gui, GraphBlock block, VisualScript? watched)
    {
        if (BlockTypes.Find(block.Type) is not { } type)
        {
            gui.Heading(block.Type);
            gui.Callout(Problems.FirstOrDefault(p => p.Block == block.Id)?.Message ?? "There's no such block.", TextTone.Error);
            return;
        }
        gui.Heading(TitleOf(block, type));
        if (type.Tip.Length > 0) gui.Paragraph(type.Tip + ".", TextTone.Muted);
        if (watched?.ErrorOf(block.Id) is { } error) gui.Callout(error, TextTone.Error);
        foreach (var problem in Problems.Where(p => p.Block == block.Id).ToList()) gui.Callout(problem.Message, problem.IsError ? TextTone.Error : TextTone.Warning);

        foreach (var option in type.Options)
        {
            var value = type.Option(block, option.Id);
            var label = $"{option.Label}##{block.Id}.{option.Id}";
            var changed = false;
            switch (option.Kind)
            {
                case BlockOptionKind.LongText: changed = gui.TextArea(label, ref value, 90, 2000); break;
                case BlockOptionKind.Text: changed = gui.TextField(label, ref value, 200); break;
                case BlockOptionKind.YesNo: { var on = value == "yes"; changed = gui.Toggle(label, ref on); value = on ? "yes" : "no"; break; }
                default:
                {
                    var choices = option.Kind == BlockOptionKind.Variable ? _graph.Variables.Select(v => v.Name).ToList() : option.Choices ?? [];
                    var index = choices.ToList().IndexOf(value);
                    changed = gui.Dropdown(label, ref index, choices) && index >= 0;
                    if (changed) value = choices[index];
                    break;
                }
            }
            if (option.Tip.Length > 0) gui.Tooltip(option.Tip);
            if (changed) block.Set[option.Id] = value;
            Edited(gui, $"Change {option.Label}", changed);
        }

        foreach (var port in type.Shape(_graph, block).Inputs.Where(p => !p.IsFlow && _graph.Into(block.Id, p.Id) is null)) DrawInput(gui, block, port);
        if (block.Type.StartsWith("variable.", StringComparison.Ordinal) && _graph.Variables.Count == 0) gui.Paragraph("There are no variables yet: add one below.", TextTone.Muted);
    }

    void DrawInput(Gui gui, GraphBlock block, BlockPort port)
    {
        var text = block.Set.TryGetValue(port.Id, out var typed) ? typed : port.Default;
        var name = port.Label.Length > 0 ? port.Label : "Value";
        var label = $"{name}##{block.Id}.in.{port.Id}";
        if (port.Type == typeof(Entity) || port.File is not null)
        {
            SlotResult result;
            if (port.File is { } extension)
                result = gui.Slot(label, text.Length == 0 ? null : System.IO.Path.GetFileNameWithoutExtension(text), extension == SceneFile.Extension ? AssetSlots.Scene(Editor, text.Length == 0 ? null : text, "None") : AssetSlots.OfKind(Editor, extension, $"None: drop a {extension} file here"));
            else
            {
                var there = text.Length == 0 ? null : Editor.Scenes.Active.All().FirstOrDefault(e => e.Name == text);
                result = gui.Slot(label, text.Length == 0 ? null : text, AssetSlots.Object(Editor, there, empty: "This object"));
                gui.Tooltip("An object of the scene, found by its name. For a different one on each object, use a variable of the kind Object.");
            }
            if (result.Changed)
            {
                var chosen = result.Chosen is not { } value ? "" : port.File is { } kind ? kind == SceneFile.Extension ? value : System.IO.Path.GetFileNameWithoutExtension(value) : AssetSlots.EntityOf(Editor, value)?.Name ?? "";
                Change($"Change {name}", g => g.Block(block.Id)!.Set[port.Id] = chosen);
            }
            return;
        }
        if (BlockFields.IsThing(port.Type!) || BlockFields.IsList(port.Type!)) { gui.LabeledValue(name, BlockFields.IsList(port.Type!) ? "Join a list to it" : "This object, unless another is joined"); return; }
        var changed = BlockFields.Draw(gui, label, port.Type!, ref text);
        if (changed) block.Set[port.Id] = text;
        Edited(gui, $"Change {name}", changed);
    }

    string? _naming, _newName;

    void DrawVariables(Gui gui, VisualScript? watched)
    {
        foreach (var variable in _graph.Variables.ToList())
        {
            using var id = gui.Id(variable.Key);
            if (!gui.TreeNode($"{variable.Name}##variable")) continue;
            var name = _naming == variable.Key ? _newName! : variable.Name;
            if (gui.TextField("Name", ref name, 60)) (_naming, _newName) = (variable.Key, name);
            if (_naming == variable.Key && gui.ItemDeactivatedAfterEdit)
            {
                (_naming, _newName) = (null, null);
                if (name.Trim() != variable.Name && !RenameVariable(variable.Name, name)) Log.Warning(name.Trim().Length == 0 ? "A variable needs a name." : $"There is already a variable called \"{name.Trim()}\".");
            }
            var kind = (int)variable.Kind;
            if (gui.Dropdown("Kind", ref kind, BlockFields.KindNames)) Change("Change Kind", g => { var v = g.Variable(variable.Name)!; (v.Kind, v.Value) = ((VariableKind)kind, ""); });
            if (variable.Kind == VariableKind.Object) gui.Paragraph("Chosen on each object that runs the graph.", TextTone.Muted);
            else
            {
                var text = variable.Value;
                var changed = BlockFields.Draw(gui, "Starts as", variable.Type, ref text);
                if (changed) variable.Value = text;
                Edited(gui, "Change Variable", changed);
            }
            var shown = variable.Shown;
            if (gui.Toggle("In Inspector", ref shown)) Change("Change Variable", g => g.Variable(variable.Name)!.Shown = shown);
            gui.Tooltip("Each object that runs the graph can start with its own value");
            var saved = variable.Saved;
            if (gui.Toggle("Saved", ref saved)) Change("Change Variable", g => g.Variable(variable.Name)!.Saved = saved);
            gui.Tooltip("Kept in saved games, for every object that runs the graph");
            if (watched is not null) gui.LabeledValue("Now", BlockValues.Show(watched.Get<object?>(variable.Name, null)));
            var place = _view.ScreenToWorld(new Vector2(260, 180));
            if (gui.Button("Get")) AddBlock("variable.get", place, ("variable", variable.Name));
            gui.Tooltip("Adds a block that reads it");
            gui.SameLine();
            if (gui.Button("Set")) AddBlock("variable.set", place, ("variable", variable.Name));
            gui.Tooltip("Adds a block that changes it");
            gui.SameLine();
            if (gui.Button("Delete")) DeleteVariable(variable.Name);
            gui.TreePop();
        }
        if (gui.Button("Add Variable")) AddVariable();
    }
}
