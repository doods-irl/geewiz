using System.Numerics;

namespace Geewiz.Editor;

/// <summary>Persistent camera and drag state for an infinite two-dimensional node canvas.</summary>
public sealed class NodeCanvasState
{
    public Vector2 Pan { get; set; } = new(24, 24);
    public float Zoom { get; set; } = 1;
    internal string? Dragging;
    internal bool Panning;
    internal bool PreviousLeft;

    public Vector2 WorldToScreen(Vector2 world) => world * Zoom + Pan;
    public Vector2 ScreenToWorld(Vector2 screen) => (screen - Pan) / Zoom;
    public void Frame(IEnumerable<NodeCanvasNode> nodes, Vector2 viewport)
    {
        var list = nodes.ToList(); if (list.Count == 0) return;
        var min = new Vector2(list.Min(n => n.Position.X), list.Min(n => n.Position.Y));
        var max = new Vector2(list.Max(n => n.Position.X + n.Size.X), list.Max(n => n.Position.Y + n.Size.Y));
        Zoom = Math.Clamp(MathF.Min(viewport.X / MathF.Max(1, max.X-min.X+80), viewport.Y / MathF.Max(1, max.Y-min.Y+80)), .2f, 2.5f);
        Pan = viewport / 2 - (min + max) / 2 * Zoom;
    }
}

/// <summary>A reusable node with a stable ID. Position and size are in the canvas's unlimited world space.</summary>
public sealed class NodeCanvasNode(string id, string title, Vector2 position)
{
    public string Id { get; } = id;
    public string Title { get; set; } = title;
    public string Subtitle { get; set; } = "";
    public Vector2 Position { get; set; } = position;
    public Vector2 Size { get; set; } = new(156, 52);
    public Vector4 Color { get; set; } = new(.4f, .65f, 1, 1);
}

public sealed record NodeCanvasEdge(string From, string To, string? Label = null, Vector4? Color = null);

/// <summary>
/// Reusable infinite node surface: drag empty space (or middle/right drag) to pan in any direction, zoom around the
/// pointer with the wheel, drag nodes with the left button, and render a world-space grid, ports, arrows and labelled edges.
/// </summary>
public static class NodeCanvas
{
    public static Vector2 Draw(Gui gui, string id, float height, NodeCanvasState state, IReadOnlyList<NodeCanvasNode> nodes, IReadOnlyList<NodeCanvasEdge> edges)
    {
        var size = gui.Canvas(id, height);
        var input = gui.CanvasInteraction;
        if (input.Hovered && (input.MiddleDown || input.RightDown)) state.Pan += input.MouseDelta;
        if (input.Hovered && input.Scroll != 0)
        {
            var before = state.ScreenToWorld(input.MousePosition);
            state.Zoom = Math.Clamp(state.Zoom * MathF.Pow(1.12f, input.Scroll), .15f, 3.5f);
            state.Pan = input.MousePosition - before * state.Zoom;
        }
        DrawGrid(gui, state, size);

        if (input.Hovered && input.LeftDown && !state.PreviousLeft)
        {
            state.Dragging = nodes.LastOrDefault(n => Contains(input.MousePosition, state.WorldToScreen(n.Position), n.Size * state.Zoom))?.Id;
            state.Panning = state.Dragging is null;
        }
        if (input.LeftDown && state.Panning) state.Pan += input.MouseDelta;
        if (input.LeftDown && state.Dragging is { } dragging && nodes.FirstOrDefault(n => n.Id == dragging) is { } moving)
            moving.Position += input.MouseDelta / state.Zoom;
        if (!input.LeftDown) { state.Dragging = null; state.Panning = false; }
        state.PreviousLeft = input.LeftDown;

        foreach (var edge in edges)
        {
            var from = nodes.FirstOrDefault(n => n.Id == edge.From); var to = nodes.FirstOrDefault(n => n.Id == edge.To);
            if (from is null || to is null) continue;
            var a = state.WorldToScreen(from.Position + new Vector2(from.Size.X, from.Size.Y/2));
            var b = state.WorldToScreen(to.Position + new Vector2(0, to.Size.Y/2));
            var color = edge.Color ?? new Vector4(.65f,.7f,.8f,.85f);
            var bend = MathF.Max(28, MathF.Abs(b.X-a.X)*.35f);
            var previous = a;
            for (var i=1;i<=16;i++)
            {
                var t=i/16f; var u=1-t;
                var point=u*u*u*a + 3*u*u*t*(a+new Vector2(bend,0)) + 3*u*t*t*(b-new Vector2(bend,0)) + t*t*t*b;
                gui.OverlayLine(previous, point, color, 2); previous=point;
            }
            gui.OverlayTriangle(b, b+new Vector2(-8,-5), b+new Vector2(-8,5), color);
            if (!string.IsNullOrWhiteSpace(edge.Label)) gui.OverlayText((a+b)/2 + new Vector2(4,-15), edge.Label!, color);
        }
        foreach (var node in nodes)
        {
            var min=state.WorldToScreen(node.Position); var max=min+node.Size*state.Zoom; var color=node.Color;
            gui.OverlayRect(min,max,color with { W=.16f },8); gui.OverlayRect(min,max,color,8,2);
            gui.OverlayRect(min+new Vector2(-4,node.Size.Y*state.Zoom/2-4),min+new Vector2(4,node.Size.Y*state.Zoom/2+4),color,4);
            gui.OverlayRect(max-new Vector2(4,node.Size.Y*state.Zoom/2+4),max+new Vector2(4,-node.Size.Y*state.Zoom/2+4),color,4);
            if (state.Zoom>.38f) gui.OverlayText(min+new Vector2(10,7)*state.Zoom,node.Title,color);
            if (state.Zoom>.62f && node.Subtitle.Length>0) gui.OverlayText(min+new Vector2(10,29)*state.Zoom,node.Subtitle,color with { W=.72f });
        }
        return size;
    }

    static bool Contains(Vector2 point, Vector2 min, Vector2 size) => point.X>=min.X && point.Y>=min.Y && point.X<=min.X+size.X && point.Y<=min.Y+size.Y;

    static void DrawGrid(Gui gui, NodeCanvasState state, Vector2 size)
    {
        var step=40*state.Zoom; if(step<14) step*=4; if(step>150) step/=4;
        var startX=((state.Pan.X%step)+step)%step; var startY=((state.Pan.Y%step)+step)%step;
        var color=new Vector4(.22f,.24f,.29f,.48f);
        for(var x=startX;x<size.X;x+=step) gui.OverlayLine(new Vector2(x,0),new Vector2(x,size.Y),color,1);
        for(var y=startY;y<size.Y;y+=step) gui.OverlayLine(new Vector2(0,y),new Vector2(size.X,y),color,1);
    }
}
