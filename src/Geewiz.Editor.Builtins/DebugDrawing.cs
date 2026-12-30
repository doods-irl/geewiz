using System.Numerics;

namespace Geewiz.Editor.Builtins;

/// <summary>Shows what scripts drew with <see cref="Debug"/> in a view: its lines in the 3D picture, and its labels over it.</summary>
public static class DebugDrawing
{
    static readonly List<ColoredVertex> Hidden = [], Over = [];

    /// <summary>Draws the lines (those that respect depth first, then those that go over everything).</summary>
    /// <param name="through">The camera whose picture they are drawn on: with a lens that bends it, the lines bend too (and always show, as the picture's depth is no longer under them).</param>
    public static void DrawLines(IRenderContext context, Matrix4x4 viewProjection, Camera? through = null)
    {
        var lines = Debug.Lines;
        if (lines.Count == 0) return;
        Hidden.Clear();
        Over.Clear();
        if (through?.Bend is { } bend)
        {
            const int Parts = 12;
            var (view, aspect) = (through.View(), context.Width / (float)Math.Max(context.Height, 1));
            foreach (var line in lines)
            {
                Vector3 from = Vector3.Transform(line.From, view), to = Vector3.Transform(line.To, view);
                for (var i = 0; i < Parts; i++)
                {
                    Vector3 a = Vector3.Lerp(from, to, i / (float)Parts), b = Vector3.Lerp(from, to, (i + 1f) / Parts);
                    if (a.Z > 0 || b.Z > 0) continue;
                    Over.Add(new ColoredVertex(new Vector3(bend.Shown(a, aspect), .5f), line.Color));
                    Over.Add(new ColoredVertex(new Vector3(bend.Shown(b, aspect), .5f), line.Color));
                }
            }
            if (Over.Count > 0) context.DrawLines(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(Over), Matrix4x4.Identity, false);
            return;
        }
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
    public static void DrawLabels(Gui gui, Matrix4x4 viewProjection, Vector2 size, Vector2 scale, Camera? through = null)
    {
        foreach (var label in Debug.Labels)
        {
            if (Project(label.Position, viewProjection, size) is not { } at) continue;
            if (through?.Bend is { } bend)
            {
                var shown = bend.Shown(Vector3.Transform(label.Position, through.View()), size.X / size.Y);
                at = new Vector2((shown.X + 1) / 2 * size.X, (1 - shown.Y) / 2 * size.Y);
            }
            var position = at * scale;
            var width = gui.MeasureText(label.Text, 14).X;
            position -= new Vector2(width / 2, 7); // centred on the point
            gui.OverlayText(position + new Vector2(1, 1), label.Text, new Vector4(0, 0, 0, 0.85f));
            gui.OverlayText(position, label.Text, label.Color with { W = 1 });
        }
    }
}
