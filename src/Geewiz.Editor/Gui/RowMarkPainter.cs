using System.Numerics;
using ImGuiNET;

namespace Geewiz.Editor.Host;

/// <summary>Draws <see cref="RowMark"/>s with lines and simple shapes, about 14 pixels wide at a <c>scale</c> of 1.</summary>
static class RowMarkPainter
{
    public static void Draw(ImDrawListPtr draw, RowMark mark, Vector2 c, float scale, float strength)
    {
        var tint = mark switch
        {
            RowMark.Missing => new Vector4(1f, 0.42f, 0.38f, 1), RowMark.Light => new(1f, 0.85f, 0.45f, 1), RowMark.Script => new(0.6f, 0.85f, 0.6f, 1),
            RowMark.Water => new(0.45f, 0.72f, 1f, 1), RowMark.Plant => new(0.5f, 0.82f, 0.45f, 1), RowMark.Land => new(0.78f, 0.66f, 0.5f, 1),
            RowMark.Sound => new(0.85f, 0.65f, 1f, 1), RowMark.Effect => new(1f, 0.65f, 0.4f, 1), _ => new(0.78f, 0.82f, 0.9f, 1),
        };
        var ink = ImGui.GetColorU32(tint with { W = mark == RowMark.Missing ? 1 : strength });
        Vector2 P(float x, float y) => c + new Vector2(x, y) * scale;
        void Line(float x0, float y0, float x1, float y1, float width = 1.3f) => draw.AddLine(P(x0, y0), P(x1, y1), ink, width);
        void Box(float x0, float y0, float x1, float y1, bool filled = false, float round = 1)
        {
            if (filled) draw.AddRectFilled(P(x0, y0), P(x1, y1), ink, round);
            else draw.AddRect(P(x0, y0), P(x1, y1), ink, round, ImDrawFlags.None, 1.3f);
        }
        void Dot(float x, float y, float r) => draw.AddCircleFilled(P(x, y), r * scale, ink);
        void Wave(float y)
        {
            Line(-6, y, -3, y - 2); Line(-3, y - 2, 0, y); Line(0, y, 3, y - 2); Line(3, y - 2, 6, y);
        }
        switch (mark)
        {
            case RowMark.Missing:
                draw.AddTriangle(P(0, -6), P(6, 5), P(-6, 5), ink, 1.4f);
                Line(0, -2, 0, 1.6f); Dot(0, 3.4f, 0.8f);
                break;
            case RowMark.Camera:
                Box(-6, -4, 2.5f, 4, filled: true);
                draw.AddTriangleFilled(P(3, 0), P(6.5f, -3.5f), P(6.5f, 3.5f), ink);
                break;
            case RowMark.Light:
                Dot(0, 0, 2.6f);
                for (var i = 0; i < 8; i++)
                {
                    var (sin, cos) = MathF.SinCos(i * MathF.PI / 4);
                    Line(cos * 4.2f, sin * 4.2f, cos * 6.2f, sin * 6.2f);
                }
                break;
            case RowMark.Script:                    // angle brackets round a slash
                Line(-3, -4, -6.5f, 0); Line(-6.5f, 0, -3, 4); Line(3, -4, 6.5f, 0); Line(6.5f, 0, 3, 4); Line(1.3f, -5, -1.3f, 5);
                break;
            case RowMark.Sound:
                draw.AddTriangleFilled(P(-5.5f, 0), P(0, -5), P(0, 5), ink);
                Box(-6, -2, -3, 2, filled: true, round: 0);
                draw.PathArcTo(P(1, 0), 3 * scale, -0.9f, 0.9f, 8); draw.PathStroke(ink, ImDrawFlags.None, 1.2f);
                draw.PathArcTo(P(1, 0), 5.4f * scale, -0.9f, 0.9f, 8); draw.PathStroke(ink, ImDrawFlags.None, 1.2f);
                break;
            case RowMark.Effect:                    // a four-pointed spark and a small one
                draw.AddTriangleFilled(P(-2, -6), P(-0.4f, 1), P(-3.6f, 1), ink); draw.AddTriangleFilled(P(-2, 6.4f), P(-0.4f, 1), P(-3.6f, 1), ink);
                draw.AddTriangleFilled(P(-7, 0.6f), P(-2, -1), P(-2, 2.2f), ink); draw.AddTriangleFilled(P(3, 0.6f), P(-2, -1), P(-2, 2.2f), ink);
                Dot(4.4f, -4, 1.5f);
                break;
            case RowMark.Look:                      // a circle, half filled
                draw.AddCircle(c, 5.3f * scale, ink, 20, 1.3f);
                draw.PathArcTo(c, 5.3f * scale, MathF.PI / 2, MathF.PI * 1.5f, 12); draw.PathFillConvex(ink);
                break;
            case RowMark.Motion:                    // a play sign with speed lines
                draw.AddTriangleFilled(P(-0.5f, -4.5f), P(6, 0), P(-0.5f, 4.5f), ink);
                Line(-6, -2.5f, -2.5f, -2.5f); Line(-5, 0, -2.5f, 0); Line(-6, 2.5f, -2.5f, 2.5f);
                break;
            case RowMark.Land:
                draw.AddTriangleFilled(P(-7, 5), P(-2, -4.5f), P(3, 5), ink); draw.AddTriangleFilled(P(0, 5), P(3.6f, -1), P(7, 5), ink);
                break;
            case RowMark.Water:
                Wave(-2); Wave(1.6f); Wave(5.2f);
                break;
            case RowMark.Plant:
                draw.AddTriangleFilled(P(0, -6.5f), P(4.8f, 2.6f), P(-4.8f, 2.6f), ink); Line(0, 2, 0, 6, 1.8f);
                break;
            case RowMark.Interface:
                Box(-6, -5, 6, 5); Line(-6, -2, 6, -2); Box(-3.5f, 0.6f, 3.5f, 2.8f, filled: true, round: 0);
                break;
            case RowMark.Body:                      // a crate seen from a corner
                Line(0, -6, 5.4f, -3); Line(5.4f, -3, 5.4f, 3); Line(5.4f, 3, 0, 6); Line(0, 6, -5.4f, 3); Line(-5.4f, 3, -5.4f, -3); Line(-5.4f, -3, 0, -6);
                Line(0, 0, 5.4f, -3); Line(0, 0, -5.4f, -3); Line(0, 0, 0, 6);
                break;
            case RowMark.Zone:                      // a dashed box
                foreach (var (x, y) in new[] { (-1, -1), (1, -1), (1, 1), (-1, 1) }) { Line(x * 5.5f, y * 5.5f, x * 2.2f, y * 5.5f); Line(x * 5.5f, y * 5.5f, x * 5.5f, y * 2.2f); }
                break;
        }
    }
}
