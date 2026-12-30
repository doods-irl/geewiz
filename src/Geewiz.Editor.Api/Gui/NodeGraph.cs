using System.Numerics;

namespace Geewiz.Editor;

// A reusable node graph: boxes with ports, joined by curves, on an endless pan-and-zoom surface. It knows nothing about what the
// nodes mean. A view describes its nodes and links each frame (cheap: plain records), draws them with NodeGraph.Draw, and
// acts on what comes back: a link the user made, a node they deleted, a menu they asked for. See SceneFlowPanel for one.

/// <summary>Which end of a link a port is.</summary>
public enum PortSide { Input, Output }

/// <summary>A small picture drawn in a node's header.</summary>
public enum GraphIcon { None, Play, Scene, Menu, Loading, Button, Plus, Dot }

/// <summary>A connection point on a node: inputs sit on its left edge, outputs on its right.</summary>
/// <param name="Id">Unique within the node.</param>
/// <param name="MaxLinks">How many links it takes (0: any number). An input that takes one replaces its link when a new one is dropped on it.</param>
public sealed record GraphPort(string Id, string Label, PortSide Side, Vector4? Color = null, int MaxLinks = 0);

/// <summary>A node: described each frame by the view, positioned by <see cref="NodeGraphState"/>.</summary>
public sealed class GraphNode(string id, string title, Vector2 position)
{
    public const float HeaderHeight = 34, RowHeight = 22, LineHeight = 16, Padding = 9;

    public string Id { get; } = id;
    public string Title { get; set; } = title;
    public string Subtitle { get; set; } = "";
    public GraphIcon Icon { get; set; }

    /// <summary>A small tag at the header's right end ("START", "LOADING").</summary>
    public string Badge { get; set; } = "";

    /// <summary>Where it goes when the state has no position for it yet.</summary>
    public Vector2 Position { get; set; } = position;

    public float Width { get; set; } = 200;
    public Vector4 Color { get; set; } = new(.4f, .65f, 1, 1);
    public List<GraphPort> Inputs { get; } = [];
    public List<GraphPort> Outputs { get; } = [];

    /// <summary>Text under the ports, muted.</summary>
    public List<string> Lines { get; } = [];

    /// <summary>How strongly it is lit up, 0 to 1 (a block that just ran).</summary>
    public float Glow { get; set; }

    /// <summary>False pins it: dragging it moves nothing.</summary>
    public bool Movable { get; set; } = true;

    public bool Deletable { get; set; } = true;

    public float Height => HeaderHeight + Math.Max(Inputs.Count, Outputs.Count) * RowHeight + (Lines.Count > 0 ? Lines.Count * LineHeight + 4 : 0) + Padding;

    /// <summary>A port's centre relative to the node's top-left, in node units.</summary>
    public Vector2 PortOffset(GraphPort port)
    {
        var list = port.Side == PortSide.Input ? Inputs : Outputs;
        var row = Math.Max(0, list.IndexOf(port));
        return new Vector2(port.Side == PortSide.Input ? 0 : Width, HeaderHeight + row * RowHeight + RowHeight / 2);
    }

    public GraphPort? Port(string portId) => Inputs.Concat(Outputs).FirstOrDefault(p => p.Id == portId);
}

/// <summary>A curve from an output port to an input port.</summary>
/// <param name="Id">Unique among the links; what comes back when the user deletes or selects it.</param>
public sealed record GraphLink(string Id, string FromNode, string FromPort, string ToNode, string ToPort)
{
    public string? Label { get; init; }
    public Vector4? Color { get; init; }
    public bool Dashed { get; init; }
    public bool RouteBelow { get; init; }

    /// <summary>How strongly it is lit up, 0 to 1.</summary>
    public float Glow { get; init; }

    /// <summary>False: shown, but selecting it and pressing Delete does nothing (a link the view works out itself).</summary>
    public bool Deletable { get; init; } = true;
}

/// <summary>One end of a link being made or checked.</summary>
public readonly record struct GraphPortRef(string NodeId, string PortId, PortSide Side);

public sealed record GraphConnect(string FromNode, string FromPort, string ToNode, string ToPort);

/// <summary>A link dragged from a port and dropped on empty space (so the view can offer to make something there).</summary>
public sealed record GraphDrop(GraphPortRef From, Vector2 World);

/// <summary>A right-click that wasn't a drag: where, and what was under it.</summary>
public sealed record GraphContext(Vector2 World, string? NodeId, string? LinkId);

/// <summary>What happened in the graph this frame. Everything is a request: nothing in the model has changed.</summary>
public sealed class NodeGraphResult
{
    /// <summary>Nodes whose drag just ended: their new places are in <see cref="NodeGraphState.Positions"/>.</summary>
    public List<string> Moved { get; } = [];

    /// <summary>The user made a link (always from an output to an input).</summary>
    public GraphConnect? Connect { get; set; }

    public GraphDrop? DroppedOnEmpty { get; set; }

    /// <summary>Delete was pressed with these selected.</summary>
    public List<string> DeleteNodes { get; } = [];
    public List<string> DeleteLinks { get; } = [];

    /// <summary>A node was double-clicked.</summary>
    public string? Activated { get; set; }

    public GraphContext? Context { get; set; }

    /// <summary>The mouse is over the graph (for a view's own keys).</summary>
    public bool Hovered { get; set; }
    public bool SelectionChanged { get; set; }

    public bool Any => Moved.Count > 0 || Connect is not null || DroppedOnEmpty is not null || DeleteNodes.Count > 0 || DeleteLinks.Count > 0
        || Activated is not null || Context is not null || SelectionChanged;
}

public sealed class NodeGraphOptions
{
    /// <summary>
    /// Whether a link from <c>from</c> (an output) to <c>to</c> (an input) may be made: null for yes, else why not (shown while dragging).
    /// Checked after the built-in rules (not onto itself, not twice).
    /// </summary>
    public Func<GraphPortRef, GraphPortRef, string?>? Validate { get; init; }

    public bool Minimap { get; init; } = true;
    public bool SnapToGrid { get; init; } = true;
    public float GridSize { get; init; } = 20;
    public bool ReadOnly { get; init; }

    /// <summary>Shows the little Grab / Select switch in the corner.</summary>
    public bool ToolSwitch { get; init; } = true;

    /// <summary>Shown in the middle when there are no nodes.</summary>
    public string EmptyHint { get; init; } = "";
}

/// <summary>The view's own state: where the camera is, what's selected, what's being dragged. Keep one per graph on screen.</summary>
public sealed class NodeGraphState
{
    public Vector2 Pan { get; set; } = new(40, 40);
    public float Zoom { get; set; } = 1;

    /// <summary>Where each node is, as moved by the user. The view saves these; a node without an entry is where its description says.</summary>
    public Dictionary<string, Vector2> Positions { get; } = [];

    public HashSet<string> SelectedNodes { get; } = [];
    public string? SelectedLink { get; set; }

    /// <summary>What dragging on empty space does: <see cref="NodeGraphTool.Grab"/> moves the view (the default), <see cref="NodeGraphTool.Select"/> draws a selection box.</summary>
    public NodeGraphTool Tool { get; set; } = NodeGraphTool.Grab;

    /// <summary>The camera shows everything on the next draw (true at first).</summary>
    public bool FramePending { get; private set; } = true;

    public void RequestFrame() => FramePending = true;

    /// <summary>Everything is selected, or cleared.</summary>
    public void ClearSelection()
    {
        SelectedNodes.Clear();
        SelectedLink = null;
    }

    /// <summary>Selects one node and brings it to the middle on the next draw, at the zoom the view has.</summary>
    public void Show(string nodeId)
    {
        ClearSelection();
        SelectedNodes.Add(nodeId);
        Wanted = nodeId;
    }

    internal string? Wanted { get; set; }

    public Vector2 WorldToScreen(Vector2 world) => world * Zoom + Pan;
    public Vector2 ScreenToWorld(Vector2 screen) => (screen - Pan) / Zoom;

    /// <summary>Zooms and pans to fit <paramref name="nodes"/> in <paramref name="viewport"/>.</summary>
    public void Frame(IEnumerable<GraphNode> nodes, Vector2 viewport)
    {
        var list = nodes.ToList();
        FramePending = false;
        if (list.Count == 0) return;
        var min = new Vector2(float.MaxValue);
        var max = new Vector2(float.MinValue);
        foreach (var node in list)
        {
            var at = PositionOf(node);
            min = Vector2.Min(min, at);
            max = Vector2.Max(max, at + new Vector2(node.Width, node.Height));
        }
        var size = Vector2.Max(max - min, new Vector2(1));
        const float margin = 70;
        Zoom = Math.Clamp(MathF.Min((viewport.X - margin) / size.X, (viewport.Y - margin) / size.Y), .25f, 1.25f);
        Pan = viewport / 2 - (min + max) / 2 * Zoom;
    }

    public Vector2 PositionOf(GraphNode node) => Positions.TryGetValue(node.Id, out var at) ? at : node.Position;

    // What the pointer is doing (kept between frames).
    internal enum Mode { None, MoveNodes, MakeLink, BoxSelect, Pan, Minimap }
    internal Mode Doing;
    internal Dictionary<string, Vector2> DragStart = [];
    internal HashSet<string> DragHadPosition = [];
    internal Vector2 DragTravel;
    internal GraphPortRef LinkFrom;
    internal Vector2 BoxStart;
    internal bool BoxAdds;
    internal float PanTravel;
    internal bool PanWithRight;
    internal bool PanFromEmpty;
}

/// <summary>What a left drag on empty space does in a node graph.</summary>
public enum NodeGraphTool
{
    /// <summary>Drags the view around, like grabbing the paper. A click on empty space just clears the selection.</summary>
    Grab,

    /// <summary>Draws a selection box round the nodes it touches (Shift or Cmd/Ctrl adds). Hold Space to move the view meanwhile.</summary>
    Select,
}

/// <summary>
/// Draws and drives a <see cref="NodeGraphState"/> over a list of nodes and links.
/// <list type="bullet">
/// <item>Wheel: zoom around the pointer and nothing else (the panel behind never scrolls, and sideways scrolling is ignored). F: show everything or the selection.</item>
/// <item>The <see cref="NodeGraphState.Tool"/>, switched by the buttons in the corner: Grab (the default) drags the view around when you drag on empty space; Select draws a selection box there (Shift adds).
/// Middle or right drag, or Space + left drag, always move the view whichever tool is on.</item>
/// <item>Click a node or a link to select it, Shift/Cmd-click to add or remove.</item>
/// <item>Drag a node to move it (the whole selection moves; snaps to the grid, hold Option to move freely).</item>
/// <item>Drag from a port to another node's port to make a link, from either end. Drop it on empty space to ask for a new node there.</item>
/// <item>Delete, double-click and right-click come back as requests in the result.</item>
/// </list>
/// </summary>
public static class NodeGraph
{
    static readonly Vector4 Background = new(.075f, .08f, .09f, 1f);
    static readonly Vector4 BodyColor = new(.135f, .145f, .165f, 1f);
    static readonly Vector4 Accent = new(.4f, .66f, 1f, 1f);
    static readonly Vector4 GlowColor = new(1f, .85f, .35f, 1f);
    static readonly Vector4 LinkColor = new(.58f, .63f, .72f, .9f);
    static readonly Vector4 Text = new(.9f, .92f, .95f, 1f);
    static readonly Vector4 Muted = new(.62f, .66f, .74f, 1f);
    static readonly Vector4 Good = new(.38f, .85f, .55f, 1f);
    static readonly Vector4 Bad = new(.95f, .4f, .38f, 1f);
    const float PortRadius = 5.5f, PortHit = 11f, LinkHit = 7f, MinZoom = .25f, MaxZoom = 2.5f;

    /// <summary>Draws the graph into a box of <paramref name="height"/> (0: the room that's left) and handles the pointer and keys.</summary>
    public static NodeGraphResult Draw(Gui gui, string id, float height, NodeGraphState state,
        IReadOnlyList<GraphNode> nodes, IReadOnlyList<GraphLink> links, NodeGraphOptions? options = null)
    {
        options ??= new NodeGraphOptions();
        var result = new NodeGraphResult();
        var size = gui.Canvas(id, height);
        var input = gui.CanvasInteraction;
        result.Hovered = input.Hovered;
        var byId = nodes.ToDictionary(n => n.Id);
        if (state.FramePending && nodes.Count > 0) state.Frame(nodes, size);
        if (state.Wanted is { } wanted)
        {
            state.Wanted = null;
            if (byId.TryGetValue(wanted, out var show)) state.Pan = size / 2 - (state.PositionOf(show) + new Vector2(show.Width, show.Height) / 2) * state.Zoom;
        }

        // Selection only holds what exists.
        state.SelectedNodes.RemoveWhere(n => !byId.ContainsKey(n));
        if (state.SelectedLink is { } selectedLink && links.All(l => l.Id != selectedLink)) state.SelectedLink = null;

        (Vector2, Vector2)? minimap = options.Minimap && nodes.Count > 1 ? MinimapRect(size) : null;
        var overMinimap = minimap is { } mm && input.Hovered && Inside(input.MousePosition, mm.Item1, mm.Item2);
        var toolRects = options.ToolSwitch ? ToolRects() : null;
        var overTool = toolRects is not null && input.Hovered ? ToolAt(toolRects, input.MousePosition) : null;

        Navigate(state, input, size, overMinimap);
        Hit hit = default;
        if (input.Hovered && !overMinimap && overTool is null && state.Doing != NodeGraphState.Mode.Minimap) hit = HitTest(state, nodes, links, byId, input.MousePosition);
        Interact(state, options, result, input, nodes, links, byId, hit, overMinimap, minimap, size, overTool);

        DrawGrid(gui, state, size, options.GridSize);
        // Nothing lights up under the pointer while it is busy with something else.
        var shown = state.Doing is NodeGraphState.Mode.Pan or NodeGraphState.Mode.Minimap or NodeGraphState.Mode.BoxSelect or NodeGraphState.Mode.MoveNodes ? default : hit;
        DrawLinks(gui, state, links, byId, shown);
        DrawNodes(gui, state, nodes, byId, shown, options);
        DrawPendingLink(gui, state, options, input, byId, hit);
        DrawSelectionBox(gui, state, input);
        if (minimap is { } rect) DrawMinimap(gui, state, nodes, rect, size);
        if (toolRects is not null) DrawToolSwitch(gui, state, toolRects, overTool);
        if (nodes.Count == 0 && options.EmptyHint.Length > 0)
        {
            var measure = gui.MeasureText(options.EmptyHint, 15);
            gui.OverlayText((size - measure) / 2, options.EmptyHint, Muted with { W = .8f }, 15);
        }
        return result;
    }

    // ---------------------------------------------------------------- camera

    static void Navigate(NodeGraphState state, CanvasInput input, Vector2 size, bool overMinimap)
    {
        if (input.Hovered && input.Scroll != 0 && !overMinimap)
        {
            var before = state.ScreenToWorld(input.MousePosition);
            state.Zoom = Math.Clamp(state.Zoom * MathF.Pow(1.1f, input.Scroll), MinZoom, MaxZoom);
            state.Pan = input.MousePosition - before * state.Zoom;
        }
    }

    // ---------------------------------------------------------------- what's under the pointer

    readonly record struct Hit(GraphNode? Node, GraphPort? Port, string? Link)
    {
        public bool Empty => Node is null && Link is null;
    }

    static Hit HitTest(NodeGraphState state, IReadOnlyList<GraphNode> nodes, IReadOnlyList<GraphLink> links, Dictionary<string, GraphNode> byId, Vector2 pointer)
    {
        // Ports first (they stick out of the node), later nodes cover earlier ones.
        for (var i = nodes.Count - 1; i >= 0; i--)
        {
            var node = nodes[i];
            var origin = state.WorldToScreen(state.PositionOf(node));
            foreach (var port in node.Inputs.Concat(node.Outputs))
                if (Vector2.Distance(pointer, origin + node.PortOffset(port) * state.Zoom) <= MathF.Max(PortHit, PortRadius * state.Zoom + 4))
                    return new Hit(node, port, null);
        }
        for (var i = nodes.Count - 1; i >= 0; i--)
        {
            var node = nodes[i];
            var origin = state.WorldToScreen(state.PositionOf(node));
            if (Inside(pointer, origin, origin + new Vector2(node.Width, node.Height) * state.Zoom)) return new Hit(node, null, null);
        }
        string? best = null;
        var bestDistance = LinkHit;
        foreach (var link in links)
        {
            if (!TryCurve(state, byId, link, out var points)) continue;
            for (var i = 1; i < points.Length; i++)
            {
                var distance = DistanceToSegment(pointer, points[i - 1], points[i]);
                if (distance < bestDistance) (best, bestDistance) = (link.Id, distance);
            }
        }
        return new Hit(null, null, best);
    }

    static bool Inside(Vector2 p, Vector2 min, Vector2 max) => p.X >= min.X && p.Y >= min.Y && p.X <= max.X && p.Y <= max.Y;

    static float DistanceToSegment(Vector2 p, Vector2 a, Vector2 b)
    {
        var ab = b - a;
        var length = ab.LengthSquared();
        var t = length < 1e-4f ? 0 : Math.Clamp(Vector2.Dot(p - a, ab) / length, 0, 1);
        return Vector2.Distance(p, a + ab * t);
    }

    // ---------------------------------------------------------------- doing things

    static void Interact(NodeGraphState state, NodeGraphOptions options, NodeGraphResult result, CanvasInput input, IReadOnlyList<GraphNode> nodes,
        IReadOnlyList<GraphLink> links, Dictionary<string, GraphNode> byId, Hit hit, bool overMinimap, (Vector2, Vector2)? minimap, Vector2 size, NodeGraphTool? overTool)
    {
        var additive = (input.Modifiers & (KeyModifiers.Shift | KeyModifiers.Primary)) != 0;

        // Keys.
        if ((input.Keys & CanvasKeys.SelectAll) != 0)
        {
            foreach (var node in nodes) state.SelectedNodes.Add(node.Id);
            result.SelectionChanged = true;
        }
        if ((input.Keys & CanvasKeys.Frame) != 0)
        {
            var chosen = state.SelectedNodes.Count > 0 ? nodes.Where(n => state.SelectedNodes.Contains(n.Id)) : nodes;
            state.Frame(chosen, size);
        }
        if ((input.Keys & CanvasKeys.Cancel) != 0)
        {
            if (state.Doing == NodeGraphState.Mode.MakeLink) state.Doing = NodeGraphState.Mode.None;
            else if (state.SelectedNodes.Count > 0 || state.SelectedLink is not null) { state.ClearSelection(); result.SelectionChanged = true; }
        }
        if ((input.Keys & CanvasKeys.Delete) != 0 && !options.ReadOnly)
        {
            result.DeleteNodes.AddRange(nodes.Where(n => state.SelectedNodes.Contains(n.Id) && n.Deletable).Select(n => n.Id));
            if (state.SelectedLink is { } linkId && links.FirstOrDefault(l => l.Id == linkId) is { Deletable: true }) result.DeleteLinks.Add(linkId);
        }

        // Pressing.
        if (input.LeftPressed || input.RightPressed)
        {
            if (overTool is { } chosenTool && input.LeftPressed)
            {
                state.Tool = chosenTool; // a click on the switch only changes the tool
            }
            else if (overMinimap && minimap is { } box && input.LeftPressed)
            {
                state.Doing = NodeGraphState.Mode.Minimap;
            }
            else if (input.RightPressed || input.SpaceHeld)
            {
                state.Doing = NodeGraphState.Mode.Pan;
                state.PanWithRight = input.RightPressed;
                state.PanTravel = 0;
                state.PanFromEmpty = false;
            }
            else if (hit.Port is { } port && hit.Node is { } owner && !options.ReadOnly)
            {
                state.Doing = NodeGraphState.Mode.MakeLink;
                state.LinkFrom = new GraphPortRef(owner.Id, port.Id, port.Side);
            }
            else if (hit.Node is { } node)
            {
                var wasSelected = state.SelectedNodes.Contains(node.Id);
                if (additive)
                {
                    if (wasSelected) state.SelectedNodes.Remove(node.Id); else state.SelectedNodes.Add(node.Id);
                }
                else if (!wasSelected)
                {
                    state.ClearSelection();
                    state.SelectedNodes.Add(node.Id);
                }
                state.SelectedLink = null;
                result.SelectionChanged = true;
                if (state.SelectedNodes.Contains(node.Id) && !options.ReadOnly)
                {
                    state.Doing = NodeGraphState.Mode.MoveNodes;
                    state.DragTravel = Vector2.Zero;
                    state.DragStart = nodes.Where(n => state.SelectedNodes.Contains(n.Id) && n.Movable).ToDictionary(n => n.Id, n => state.PositionOf(n));
                    state.DragHadPosition = [.. state.DragStart.Keys.Where(state.Positions.ContainsKey)];
                }
            }
            else if (hit.Link is { } linkHit)
            {
                if (!additive) state.ClearSelection();
                state.SelectedLink = linkHit;
                result.SelectionChanged = true;
            }
            else if (state.Tool == NodeGraphTool.Grab)
            {
                // Empty space with the Grab tool: drag the view. A click that never moved clears the selection when it's let go.
                state.Doing = NodeGraphState.Mode.Pan;
                state.PanWithRight = false;
                state.PanFromEmpty = true;
                state.PanTravel = 0;
            }
            else
            {
                state.Doing = NodeGraphState.Mode.BoxSelect;
                state.BoxStart = input.MousePosition;
                state.BoxAdds = additive;
                if (!additive && (state.SelectedNodes.Count > 0 || state.SelectedLink is not null)) { state.ClearSelection(); result.SelectionChanged = true; }
            }
        }
        if (input.LeftDoubleClicked && hit.Node is { } doubled && hit.Port is null) result.Activated = doubled.Id;

        if (input.MiddleDown && state.Doing == NodeGraphState.Mode.None && input.Hovered)
        {
            state.Doing = NodeGraphState.Mode.Pan;
            state.PanWithRight = false;
            state.PanFromEmpty = false;
            state.PanTravel = 0;
        }

        // Carrying on.
        switch (state.Doing)
        {
            case NodeGraphState.Mode.Pan:
                var held = state.PanWithRight ? input.RightDown : input.LeftDown || input.MiddleDown;
                if (held)
                {
                    state.Pan += input.MouseDelta;
                    state.PanTravel += input.MouseDelta.Length();
                }
                break;
            case NodeGraphState.Mode.MoveNodes when input.LeftDown:
                state.DragTravel += input.MouseDelta / state.Zoom;
                var free = (input.Modifiers & KeyModifiers.Alt) != 0 || !options.SnapToGrid;
                foreach (var (nodeId, start) in state.DragStart)
                {
                    var moved = start + state.DragTravel;
                    state.Positions[nodeId] = free ? moved : new Vector2(MathF.Round(moved.X / 10) * 10, MathF.Round(moved.Y / 10) * 10);
                }
                break;
            case NodeGraphState.Mode.Minimap when input.LeftDown && minimap is { } map:
                state.Pan = size / 2 - MinimapToWorld(state, nodes, map, size, input.MousePosition) * state.Zoom;
                break;
        }

        // Letting go.
        var released = input.LeftReleased || input.RightReleased || (state.Doing == NodeGraphState.Mode.Pan && !input.LeftDown && !input.RightDown && !input.MiddleDown);
        if (!released) return;
        switch (state.Doing)
        {
            case NodeGraphState.Mode.MoveNodes:
                foreach (var nodeId in state.DragStart.Keys.Where(n => state.Positions.ContainsKey(n))) result.Moved.Add(nodeId);
                if (state.DragTravel.Length() < 1.5f / state.Zoom)
                {
                    // Only a click: nothing moved.
                    result.Moved.Clear();
                    foreach (var (nodeId, start) in state.DragStart)
                        if (state.DragHadPosition.Contains(nodeId)) state.Positions[nodeId] = start; else state.Positions.Remove(nodeId);
                }
                break;
            case NodeGraphState.Mode.MakeLink:
                FinishLink(state, options, result, input, byId, hit);
                break;
            case NodeGraphState.Mode.BoxSelect:
                var a = Vector2.Min(state.BoxStart, input.MousePosition);
                var b = Vector2.Max(state.BoxStart, input.MousePosition);
                if ((b - a).Length() > 4)
                {
                    foreach (var node in nodes)
                    {
                        var origin = state.WorldToScreen(state.PositionOf(node));
                        var end = origin + new Vector2(node.Width, node.Height) * state.Zoom;
                        if (end.X >= a.X && origin.X <= b.X && end.Y >= a.Y && origin.Y <= b.Y) state.SelectedNodes.Add(node.Id);
                    }
                    result.SelectionChanged = true;
                }
                break;
            case NodeGraphState.Mode.Pan when state.PanFromEmpty && state.PanTravel < 4:
                if (state.SelectedNodes.Count > 0 || state.SelectedLink is not null) { state.ClearSelection(); result.SelectionChanged = true; }
                break;
            case NodeGraphState.Mode.Pan when state.PanWithRight && input.RightReleased && state.PanTravel < 5:
                // A right click that didn't drag asks for a menu.
                result.Context = new GraphContext(state.ScreenToWorld(input.MousePosition), hit.Node?.Id, hit.Link);
                if (hit.Node is { } rightNode && !state.SelectedNodes.Contains(rightNode.Id)) { state.ClearSelection(); state.SelectedNodes.Add(rightNode.Id); result.SelectionChanged = true; }
                else if (hit.Link is { } rightLink) { state.ClearSelection(); state.SelectedLink = rightLink; result.SelectionChanged = true; }
                break;
        }
        state.Doing = NodeGraphState.Mode.None;
        state.PanFromEmpty = false;
    }

    static void FinishLink(NodeGraphState state, NodeGraphOptions options, NodeGraphResult result, CanvasInput input, Dictionary<string, GraphNode> byId, Hit hit)
    {
        var from = state.LinkFrom;
        if (hit.Node is { } target && hit.Port is { } port)
        {
            var other = new GraphPortRef(target.Id, port.Id, port.Side);
            if (Check(options, byId, from, other, out var output, out var inputRef) is null)
                result.Connect = new GraphConnect(output.NodeId, output.PortId, inputRef.NodeId, inputRef.PortId);
        }
        else if (hit.Empty && input.Hovered)
        {
            result.DroppedOnEmpty = new GraphDrop(from, state.ScreenToWorld(input.MousePosition));
        }
    }

    /// <summary>Why a link between two ports can't be made (null: it can). Also says which is the output and which the input.</summary>
    static string? Check(NodeGraphOptions options, Dictionary<string, GraphNode> byId, GraphPortRef a, GraphPortRef b, out GraphPortRef output, out GraphPortRef inputRef)
    {
        (output, inputRef) = a.Side == PortSide.Output ? (a, b) : (b, a);
        if (a.Side == b.Side) return a.Side == PortSide.Output ? "Join an output to an input" : "Join an input to an output";
        if (a.NodeId == b.NodeId) return "A node can't link to itself";
        if (options.Validate?.Invoke(output, inputRef) is { } reason) return reason;
        return null;
    }

    // ---------------------------------------------------------------- drawing

    static void DrawGrid(Gui gui, NodeGraphState state, Vector2 size, float cell)
    {
        gui.OverlayRect(Vector2.Zero, size, Background, 4);
        var minor = cell * state.Zoom;
        while (minor < 12) minor *= 5;
        var major = minor * 5;
        void Lines(float step, Vector4 color)
        {
            var startX = ((state.Pan.X % step) + step) % step;
            var startY = ((state.Pan.Y % step) + step) % step;
            for (var x = startX; x < size.X; x += step) gui.OverlayLine(new Vector2(x, 0), new Vector2(x, size.Y), color, 1);
            for (var y = startY; y < size.Y; y += step) gui.OverlayLine(new Vector2(0, y), new Vector2(size.X, y), color, 1);
        }
        Lines(minor, new Vector4(1, 1, 1, .028f));
        Lines(major, new Vector4(1, 1, 1, .055f));
    }

    /// <summary>The screen points of a link's curve.</summary>
    static bool TryCurve(NodeGraphState state, Dictionary<string, GraphNode> byId, GraphLink link, out Vector2[] points)
    {
        points = [];
        if (!byId.TryGetValue(link.FromNode, out var from) || !byId.TryGetValue(link.ToNode, out var to)) return false;
        if (from.Port(link.FromPort) is not { } fromPort || to.Port(link.ToPort) is not { } toPort) return false;
        var a = state.WorldToScreen(state.PositionOf(from) + from.PortOffset(fromPort));
        var b = state.WorldToScreen(state.PositionOf(to) + to.PortOffset(toPort));
        if (link.RouteBelow && a.X >= b.X)
        {
            // Use the same path for hit testing, label placement and drawing.
            float y = Math.Max(state.PositionOf(from).Y + from.Height, state.PositionOf(to).Y + to.Height);
            float lane = state.WorldToScreen(new Vector2(0, y + 36)).Y;
            int spans = Math.Clamp((int)((a.X - b.X) / (24 * state.Zoom)), 1, 128) * 2;
            points = new Vector2[spans + 25];
            for (int i = 0; i <= 12; i++)
            {
                float angle = i * (MathF.PI / 12);
                var offset = new Vector2(40 * state.Zoom * MathF.Sin(angle), 0);
                float t = .5f - .5f * MathF.Cos(angle);
                points[i] = Vector2.Lerp(a, new Vector2(a.X, lane), t) + offset;
                points[points.Length - 1 - i] = Vector2.Lerp(b, new Vector2(b.X, lane), t) - offset;
            }
            for (int i = 1; i < spans; i++)
                points[12 + i] = Vector2.Lerp(points[12], points[^13], (float)i / spans);
        }
        else points = Curve(a, b, state.Zoom);
        return true;
    }

    static Vector2[] Curve(Vector2 a, Vector2 b, float zoom)
    {
        var reach = Math.Clamp(MathF.Abs(b.X - a.X) * .5f, 40 * zoom, 240 * zoom);
        var c1 = a + new Vector2(reach, 0);
        var c2 = b - new Vector2(reach, 0);
        const int segments = 28;
        var points = new Vector2[segments + 1];
        for (var i = 0; i <= segments; i++)
        {
            var t = i / (float)segments;
            var u = 1 - t;
            points[i] = u * u * u * a + 3 * u * u * t * c1 + 3 * u * t * t * c2 + t * t * t * b;
        }
        return points;
    }

    static void DrawCurve(Gui gui, Vector2[] points, Vector4 color, float thickness, bool dashed, bool arrow)
    {
        if (dashed)
        {
            for (var i = 1; i < points.Length; i += 2) gui.OverlayLine(points[i - 1], points[i], color, thickness);
        }
        else gui.OverlayPolyline(points, color, false, thickness);
        if (!arrow) return;
        var tip = points[^1];
        var direction = Vector2.Normalize(tip - points[^3] is var d && d.LengthSquared() > 1e-6f ? d : Vector2.UnitX);
        var side = new Vector2(-direction.Y, direction.X);
        var size = MathF.Max(5, thickness * 2.6f);
        gui.OverlayTriangle(tip, tip - direction * size * 1.7f + side * size, tip - direction * size * 1.7f - side * size, color);
    }

    static void DrawLinks(Gui gui, NodeGraphState state, IReadOnlyList<GraphLink> links, Dictionary<string, GraphNode> byId, Hit hit)
    {
        foreach (var link in links)
        {
            if (!TryCurve(state, byId, link, out var points)) continue;
            var selected = state.SelectedLink == link.Id;
            var hovered = hit.Link == link.Id;
            var touching = state.SelectedNodes.Contains(link.FromNode) || state.SelectedNodes.Contains(link.ToNode);
            var color = link.Color ?? LinkColor;
            if (selected) color = Accent;
            else if (hovered || touching) color = color with { W = 1 };
            else color = color with { W = color.W * .8f };
            var thickness = (selected ? 3.2f : hovered ? 2.8f : 2f) * MathF.Min(1.4f, MathF.Max(.7f, state.Zoom));
            if (link.Glow > 0) DrawCurve(gui, points, GlowColor with { W = link.Glow * .5f }, thickness * 3, dashed: false, arrow: false);
            DrawCurve(gui, points, color, thickness, link.Dashed, arrow: true);

            if (!string.IsNullOrWhiteSpace(link.Label) && state.Zoom > .5f)
            {
                var middle = points[points.Length / 2];
                var fontSize = 11.5f * state.Zoom;
                var measure = gui.MeasureText(link.Label!, fontSize);
                var pad = new Vector2(6, 3) * state.Zoom;
                var min = middle - measure / 2 - pad;
                var max = middle + measure / 2 + pad;
                gui.OverlayRect(min, max, Background with { W = .92f }, 6 * state.Zoom);
                gui.OverlayRect(min, max, color with { W = .55f }, 6 * state.Zoom, 1);
                gui.OverlayText(middle - measure / 2, link.Label!, Text, fontSize);
            }
        }
    }

    static void DrawNodes(Gui gui, NodeGraphState state, IReadOnlyList<GraphNode> nodes, Dictionary<string, GraphNode> byId, Hit hit, NodeGraphOptions options)
    {
        var z = state.Zoom;
        // Selected nodes on top.
        foreach (var node in nodes.Where(n => !state.SelectedNodes.Contains(n.Id)).Concat(nodes.Where(n => state.SelectedNodes.Contains(n.Id))))
        {
            var min = state.WorldToScreen(state.PositionOf(node));
            var max = min + new Vector2(node.Width, node.Height) * z;
            var selected = state.SelectedNodes.Contains(node.Id);
            var hovered = hit.Node == node;
            var round = 7 * z;

            gui.OverlayRect(min + new Vector2(2, 4) * z, max + new Vector2(2, 4) * z, new Vector4(0, 0, 0, .35f), round);
            if (node.Glow > 0) gui.OverlayRect(min - new Vector2(5) * z, max + new Vector2(5) * z, GlowColor with { W = node.Glow * .6f }, round + 4 * z);
            if (selected) gui.OverlayRect(min - new Vector2(3) * z, max + new Vector2(3) * z, Accent with { W = .28f }, round + 2 * z);
            gui.OverlayRect(min, max, hovered && !selected ? BodyColor + new Vector4(.03f, .03f, .035f, 0) : BodyColor, round);

            // Header tinted by the node's colour.
            var headerMax = new Vector2(max.X, min.Y + GraphNode.HeaderHeight * z);
            gui.OverlayRect(min, headerMax, node.Color with { W = .30f }, round);
            gui.OverlayRect(new Vector2(min.X, headerMax.Y - round), headerMax, node.Color with { W = .30f });
            gui.OverlayRect(min, new Vector2(min.X + 4 * z, headerMax.Y), node.Color, round);
            gui.OverlayRect(min, max, selected ? Accent : new Vector4(1, 1, 1, hovered ? .22f : .11f), round, selected ? 2f : 1f);

            if (z > .35f)
            {
                var iconCentre = min + new Vector2(20, GraphNode.HeaderHeight / 2) * z;
                DrawIcon(gui, node.Icon, iconCentre, 6.5f * z, node.Color);
                var textX = min.X + (node.Icon == GraphIcon.None ? 12 : 34) * z;
                var titleSize = 14f * z;
                var badgeWidth = node.Badge.Length > 0 ? gui.MeasureText(node.Badge, 9.5f * z).X + 12 * z : 0;
                var room = max.X - textX - badgeWidth - 8 * z;
                var title = Fit(gui, node.Title, titleSize, room);
                var subtitle = node.Subtitle.Length > 0 && z > .55f;
                var titleY = min.Y + (subtitle ? 4.5f : 10f) * z;
                gui.OverlayText(new Vector2(textX, titleY), title, Text, titleSize);
                if (subtitle) gui.OverlayText(new Vector2(textX, min.Y + 20.5f * z), Fit(gui, node.Subtitle, 10f * z, room), Muted, 10f * z);
                if (node.Badge.Length > 0)
                {
                    var measure = gui.MeasureText(node.Badge, 9.5f * z);
                    var badgeMax = new Vector2(max.X - 8 * z, min.Y + 24 * z);
                    var badgeMin = new Vector2(badgeMax.X - measure.X - 10 * z, min.Y + 10 * z);
                    gui.OverlayRect(badgeMin, badgeMax, node.Color with { W = .22f }, 4 * z);
                    gui.OverlayText(new Vector2(badgeMin.X + 5 * z, badgeMin.Y + (badgeMax.Y - badgeMin.Y - measure.Y) / 2), node.Badge, node.Color, 9.5f * z);
                }
            }

            foreach (var port in node.Inputs.Concat(node.Outputs))
            {
                var centre = min + node.PortOffset(port) * z;
                var hot = hit.Node == node && hit.Port == port;
                var pending = state.Doing == NodeGraphState.Mode.MakeLink;
                var color = port.Color ?? node.Color;
                var radius = PortRadius * z * (hot ? 1.3f : 1f);
                var compatible = pending && PortCompatible(state, options, byId, node, port);
                if (pending && !compatible) color = color with { W = .35f };
                if (compatible) gui.OverlayCircle(centre, radius + 4 * z, Good with { W = .35f }, true);
                gui.OverlayCircle(centre, radius + 1.5f * z, BodyColor, true);
                gui.OverlayCircle(centre, radius, color, true);
                if (hot) gui.OverlayCircle(centre, radius + 3 * z, Text with { W = .8f }, false, 1.5f);

                if (z > .5f && port.Label.Length > 0)
                {
                    var fontSize = 12f * z;
                    var label = Fit(gui, port.Label, fontSize, (node.Width / 2 + 10) * z);
                    var measure = gui.MeasureText(label, fontSize);
                    var x = port.Side == PortSide.Input ? centre.X + 10 * z : centre.X - 10 * z - measure.X;
                    gui.OverlayText(new Vector2(x, centre.Y - measure.Y / 2), label, port.Side == PortSide.Input ? Muted : Text, fontSize);
                }
            }

            if (node.Lines.Count > 0 && z > .6f)
            {
                var y = min.Y + (GraphNode.HeaderHeight + Math.Max(node.Inputs.Count, node.Outputs.Count) * GraphNode.RowHeight + 4) * z;
                foreach (var line in node.Lines)
                {
                    gui.OverlayText(new Vector2(min.X + 12 * z, y), Fit(gui, line, 11f * z, (node.Width - 24) * z), Muted with { W = .8f }, 11f * z);
                    y += GraphNode.LineHeight * z;
                }
            }
        }
    }

    /// <summary>Whether the port being dragged from can end on this one (for lighting up the choices).</summary>
    static bool PortCompatible(NodeGraphState state, NodeGraphOptions options, Dictionary<string, GraphNode> byId, GraphNode node, GraphPort port) =>
        Check(options, byId, state.LinkFrom, new GraphPortRef(node.Id, port.Id, port.Side), out _, out _) is null;

    static void DrawPendingLink(Gui gui, NodeGraphState state, NodeGraphOptions options, CanvasInput input, Dictionary<string, GraphNode> byId, Hit hit)
    {
        if (state.Doing != NodeGraphState.Mode.MakeLink) return;
        var from = state.LinkFrom;
        if (!byId.TryGetValue(from.NodeId, out var node) || node.Port(from.PortId) is not { } port) return;
        var start = state.WorldToScreen(state.PositionOf(node) + node.PortOffset(port));
        var end = input.MousePosition;
        string? why = null;
        var valid = false;
        if (hit.Node is { } target && hit.Port is { } targetPort)
        {
            why = Check(options, byId, from, new GraphPortRef(target.Id, targetPort.Id, targetPort.Side), out _, out _);
            valid = why is null;
            end = state.WorldToScreen(state.PositionOf(target) + target.PortOffset(targetPort));
        }
        var color = valid ? Good : why is not null ? Bad : Accent;
        // Drawn from the output to the input, whichever end the user began at.
        var points = from.Side == PortSide.Output ? Curve(start, end, state.Zoom) : Curve(end, start, state.Zoom);
        DrawCurve(gui, points, color, 2.6f, false, arrow: from.Side == PortSide.Output);
        if (why is not null)
        {
            var measure = gui.MeasureText(why, 12);
            var at = input.MousePosition + new Vector2(14, 16);
            gui.OverlayRect(at - new Vector2(6, 3), at + measure + new Vector2(6, 3), Background with { W = .95f }, 4);
            gui.OverlayRect(at - new Vector2(6, 3), at + measure + new Vector2(6, 3), Bad with { W = .7f }, 4, 1);
            gui.OverlayText(at, why, Text, 12);
        }
    }

    static void DrawSelectionBox(Gui gui, NodeGraphState state, CanvasInput input)
    {
        if (state.Doing != NodeGraphState.Mode.BoxSelect) return;
        var a = Vector2.Min(state.BoxStart, input.MousePosition);
        var b = Vector2.Max(state.BoxStart, input.MousePosition);
        gui.OverlayRect(a, b, Accent with { W = .12f }, 2);
        gui.OverlayRect(a, b, Accent with { W = .8f }, 2, 1);
    }

    static string Fit(Gui gui, string text, float size, float room)
    {
        if (room <= 0 || size < 4) return "";
        if (gui.MeasureText(text, size).X <= room) return text;
        for (var length = text.Length - 1; length > 0; length--)
        {
            var shorter = text[..length].TrimEnd() + "...";
            if (gui.MeasureText(shorter, size).X <= room) return shorter;
        }
        return "";
    }

    static void DrawIcon(Gui gui, GraphIcon icon, Vector2 c, float r, Vector4 color)
    {
        switch (icon)
        {
            case GraphIcon.Play:
                gui.OverlayTriangle(c + new Vector2(-r * .7f, -r), c + new Vector2(-r * .7f, r), c + new Vector2(r, 0), color);
                break;
            case GraphIcon.Scene:
                gui.OverlayQuad(c + new Vector2(0, -r), c + new Vector2(r, 0), c + new Vector2(0, r), c + new Vector2(-r, 0), color);
                break;
            case GraphIcon.Menu:
                gui.OverlayRect(c - new Vector2(r, r * .8f), c + new Vector2(r, r * .8f), color, r * .25f, 1.6f);
                gui.OverlayLine(c + new Vector2(-r * .55f, -r * .2f), c + new Vector2(r * .55f, -r * .2f), color, 1.4f);
                gui.OverlayLine(c + new Vector2(-r * .55f, r * .3f), c + new Vector2(r * .2f, r * .3f), color, 1.4f);
                break;
            case GraphIcon.Loading:
                gui.OverlayCircle(c, r, color, false, 1.8f);
                gui.OverlayLine(c, c + new Vector2(0, -r * .7f), color, 1.6f);
                gui.OverlayLine(c, c + new Vector2(r * .5f, r * .2f), color, 1.6f);
                break;
            case GraphIcon.Button:
                gui.OverlayRect(c - new Vector2(r, r * .55f), c + new Vector2(r, r * .55f), color, r * .5f);
                break;
            case GraphIcon.Plus:
                gui.OverlayLine(c - new Vector2(r, 0), c + new Vector2(r, 0), color, 2);
                gui.OverlayLine(c - new Vector2(0, r), c + new Vector2(0, r), color, 2);
                break;
            case GraphIcon.Dot:
                gui.OverlayCircle(c, r * .6f, color, true);
                break;
        }
    }

    // ---------------------------------------------------------------- minimap

    static (Vector2, Vector2) MinimapRect(Vector2 canvas)
    {
        var size = new Vector2(170, 108);
        var max = canvas - new Vector2(12);
        return (max - size, max);
    }

    /// <summary>The world rectangle the minimap shows: everything, plus what the camera sees.</summary>
    static (Vector2 Min, Vector2 Max) MinimapWorld(NodeGraphState state, IReadOnlyList<GraphNode> nodes, Vector2 canvas)
    {
        var min = state.ScreenToWorld(Vector2.Zero);
        var max = state.ScreenToWorld(canvas);
        foreach (var node in nodes)
        {
            var at = state.PositionOf(node);
            min = Vector2.Min(min, at);
            max = Vector2.Max(max, at + new Vector2(node.Width, node.Height));
        }
        return (min, max);
    }

    static (Vector2 Scale, Vector2 Offset) MinimapFit(NodeGraphState state, IReadOnlyList<GraphNode> nodes, (Vector2, Vector2) rect, Vector2 canvas)
    {
        var (min, max) = MinimapWorld(state, nodes, canvas);
        var inner = rect.Item2 - rect.Item1 - new Vector2(10);
        var scale = MathF.Min(inner.X / MathF.Max(1, max.X - min.X), inner.Y / MathF.Max(1, max.Y - min.Y));
        var used = (max - min) * scale;
        return (new Vector2(scale), rect.Item1 + new Vector2(5) + (inner - used) / 2 - min * scale);
    }

    static Vector2 MinimapToWorld(NodeGraphState state, IReadOnlyList<GraphNode> nodes, (Vector2, Vector2) rect, Vector2 canvas, Vector2 point)
    {
        var (scale, offset) = MinimapFit(state, nodes, rect, canvas);
        return (point - offset) / scale.X;
    }

    // ---------------------------------------------------------------- the Grab / Select switch

    static (Vector2 Min, Vector2 Max)[] ToolRects()
    {
        const float size = 28, gap = 4, margin = 10;
        return [(new Vector2(margin, margin), new Vector2(margin + size, margin + size)),
                (new Vector2(margin + size + gap, margin), new Vector2(margin + 2 * size + gap, margin + size))];
    }

    static NodeGraphTool? ToolAt((Vector2 Min, Vector2 Max)[] rects, Vector2 pointer)
    {
        for (var i = 0; i < rects.Length; i++)
            if (Inside(pointer, rects[i].Min, rects[i].Max)) return (NodeGraphTool)i;
        return null;
    }

    static void DrawToolSwitch(Gui gui, NodeGraphState state, (Vector2 Min, Vector2 Max)[] rects, NodeGraphTool? hovered)
    {
        string[] labels = ["Grab: drag to move around", "Select: drag a box round nodes (Space moves the view)"];
        for (var i = 0; i < rects.Length; i++)
        {
            var (min, max) = rects[i];
            var active = state.Tool == (NodeGraphTool)i;
            var lit = hovered == (NodeGraphTool)i;
            gui.OverlayRect(min, max, active ? Accent with { W = .28f } : Background with { W = lit ? .95f : .8f }, 5);
            gui.OverlayRect(min, max, active ? Accent : new Vector4(1, 1, 1, lit ? .3f : .14f), 5, 1);
            var centre = (min + max) / 2;
            var ink = active ? Text : Muted;
            if (i == 0) DrawMoveIcon(gui, centre, ink); else DrawSelectIcon(gui, centre, ink);
        }
        if (hovered is { } tool)
            gui.OverlayText(new Vector2(rects[^1].Max.X + 10, rects[0].Min.Y + 6), labels[(int)tool], Text with { W = .9f }, 13);
    }

    /// <summary>Four arrows pointing outward: move the view.</summary>
    static void DrawMoveIcon(Gui gui, Vector2 centre, Vector4 ink)
    {
        Vector2[] ways = [new(1, 0), new(-1, 0), new(0, 1), new(0, -1)];
        foreach (var way in ways)
        {
            var side = new Vector2(-way.Y, way.X);
            var tip = centre + way * 9;
            gui.OverlayLine(centre, tip - way * 2, ink, 1.6f);
            gui.OverlayTriangle(tip, tip - way * 4 + side * 3, tip - way * 4 - side * 3, ink);
        }
    }

    /// <summary>A dashed-looking box with a pointer at its corner: select.</summary>
    static void DrawSelectIcon(Gui gui, Vector2 centre, Vector4 ink)
    {
        var min = centre + new Vector2(-8, -8);
        var max = centre + new Vector2(5, 5);
        gui.OverlayRect(min, max, ink with { W = .85f }, 1, 1.4f);
        var tip = centre + new Vector2(1, 1);
        gui.OverlayTriangle(tip, tip + new Vector2(9, 4), tip + new Vector2(4, 9), ink);
    }

    static void DrawMinimap(Gui gui, NodeGraphState state, IReadOnlyList<GraphNode> nodes, (Vector2, Vector2) rect, Vector2 canvas)
    {
        gui.OverlayRect(rect.Item1, rect.Item2, Background with { W = .88f }, 5);
        gui.OverlayRect(rect.Item1, rect.Item2, new Vector4(1, 1, 1, .14f), 5, 1);
        var (scale, offset) = MinimapFit(state, nodes, rect, canvas);
        foreach (var node in nodes)
        {
            var at = state.PositionOf(node) * scale.X + offset;
            gui.OverlayRect(at, at + new Vector2(node.Width, node.Height) * scale.X, node.Color with { W = .85f }, 1.5f);
        }
        var viewMin = state.ScreenToWorld(Vector2.Zero) * scale.X + offset;
        var viewMax = state.ScreenToWorld(canvas) * scale.X + offset;
        gui.OverlayRect(Vector2.Max(viewMin, rect.Item1), Vector2.Min(viewMax, rect.Item2), Text with { W = .75f }, 1, 1);
    }
}
