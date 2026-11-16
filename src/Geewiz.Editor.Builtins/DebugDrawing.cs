using System.Numerics;

namespace Geewiz.Editor.Builtins;

/// <summary>Shows what scripts drew with <see cref="Debug"/> in a view: its lines in the 3D picture, and its labels over it.</summary>
public static class DebugDrawing
{
    static readonly List<ColoredVertex> Hidden = [], Over = [];

    /// <summary>Draws the lines (those that respect depth first, then those that go over everything).</summary>
    public static void DrawLines(IRenderContext context, Matrix4x4 viewProjection)
    {
        var lines = Debug.Lines;
        if (lines.Count == 0) return;
        Hidden.Clear();
        Over.Clear();
        foreach (var line in lines)
        {
            var target = line.DepthTest ? Hidden : Over;
            target.Add(new ColoredVertex(line.From, line.Color));
            target.Add(new ColoredVertex(line.To, line.Color));
        }
        if (Hidden.Count > 0) context.DrawLines(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(Hidden), viewProjection, true);
        if (Over.Count > 0) context.DrawLines(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(Over), viewProjection, false);
    }

    /// <summary>Where a world point lands in a view <paramref name="size"/> pixels across, or null when it's behind the camera or off the edge.</summary>
    public static Vector2? Project(Vector3 world, Matrix4x4 viewProjection, Vector2 size)
    {
        var clip = Vector4.Transform(new Vector4(world, 1), viewProjection);
        if (clip.W <= 0.01f) return null;
        var ndc = new Vector2(clip.X, clip.Y) / clip.W;
        if (MathF.Abs(ndc.X) > 1.05f || MathF.Abs(ndc.Y) > 1.05f) return null;
        return new Vector2((ndc.X + 1) / 2 * size.X, (1 - ndc.Y) / 2 * size.Y);
    }

    /// <summary>Draws the labels over the view (<paramref name="scale"/> turns view pixels into panel pixels).</summary>
    public static void DrawLabels(Gui gui, Matrix4x4 viewProjection, Vector2 size, Vector2 scale)
    {
        foreach (var label in Debug.Labels)
        {
            if (Project(label.Position, viewProjection, size) is not { } at) continue;
            var position = at * scale;
            var width = gui.MeasureText(label.Text, 14).X;
            position -= new Vector2(width / 2, 7); // centred on the point
            gui.OverlayText(position + new Vector2(1, 1), label.Text, new Vector4(0, 0, 0, 0.85f));
            gui.OverlayText(position, label.Text, label.Color with { W = 1 });
        }
    }
}
