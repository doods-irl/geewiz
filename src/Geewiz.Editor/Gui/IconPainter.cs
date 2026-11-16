using System.Numerics;
using ImGuiNET;

namespace Geewiz.Editor.Host;

/// <summary>Draws tile icons with ImGui's draw list: simple flat shapes, so no image files are needed.</summary>
static class IconPainter
{
    public static void Draw(ImDrawListPtr draw, Icon icon, Vector2 at, float s)
    {
        switch (icon.Shape)
        {
            case IconShape.Folder: Folder(draw, at, s, icon.Color); break;
            case IconShape.Page: Page(draw, at, s, icon.Color, icon.Badge); break;
            case IconShape.Sphere: Sphere(draw, at, s, icon.Color); break;
            case IconShape.Cube: Cube(draw, at, s, icon.Color); break;
        }
    }

    static uint U32(Vector4 c) => ImGui.GetColorU32(c);
    static Vector4 Shade(Vector4 c, float f) => new(Math.Clamp(c.X * f, 0, 1), Math.Clamp(c.Y * f, 0, 1), Math.Clamp(c.Z * f, 0, 1), c.W);
    static Vector2 P(Vector2 at, float s, float x, float y) => at + new Vector2(x * s, y * s);

    static void Folder(ImDrawListPtr draw, Vector2 at, float s, Vector4 color)
    {
        var rounding = s * 0.06f;
        // The tab, the back, then the front flap a little lower and lighter.
        draw.AddRectFilled(P(at, s, 0.1f, 0.2f), P(at, s, 0.46f, 0.34f), U32(Shade(color, 0.72f)), rounding);
        draw.AddRectFilled(P(at, s, 0.1f, 0.27f), P(at, s, 0.9f, 0.82f), U32(Shade(color, 0.78f)), rounding);
        draw.AddRectFilled(P(at, s, 0.1f, 0.37f), P(at, s, 0.9f, 0.82f), U32(color), rounding);
    }

    static void Page(ImDrawListPtr draw, Vector2 at, float s, Vector4 color, string? badge)
    {
        var paper = new Vector4(0.86f, 0.88f, 0.92f, 1);
        var fold = 0.18f;
        Span<Vector2> body =
        [
            P(at, s, 0.2f, 0.08f), P(at, s, 0.8f - fold, 0.08f), P(at, s, 0.8f, 0.08f + fold), P(at, s, 0.8f, 0.92f), P(at, s, 0.2f, 0.92f),
        ];
        draw.AddConvexPolyFilled(ref body[0], body.Length, U32(paper));
        draw.AddTriangleFilled(P(at, s, 0.8f - fold, 0.08f), P(at, s, 0.8f - fold, 0.08f + fold), P(at, s, 0.8f, 0.08f + fold), U32(Shade(paper, 0.75f)));

        // A few "lines of text", then a coloured badge saying what kind of file it is.
        for (var i = 0; i < 3; i++)
            draw.AddRectFilled(P(at, s, 0.3f, 0.32f + i * 0.09f), P(at, s, i == 2 ? 0.55f : 0.7f, 0.355f + i * 0.09f), U32(Shade(paper, 0.8f)), s * 0.01f);
        if (string.IsNullOrEmpty(badge))
        {
            draw.AddRectFilled(P(at, s, 0.2f, 0.82f), P(at, s, 0.8f, 0.92f), U32(color));
            return;
        }
        var min = P(at, s, 0.14f, 0.62f);
        var max = P(at, s, 0.86f, 0.86f);
        draw.AddRectFilled(min, max, U32(color), s * 0.05f);
        var size = ImGui.CalcTextSize(badge);
        var scale = MathF.Min(1, (max.X - min.X - 4) / MathF.Max(1, size.X));
        var fontSize = ImGui.GetFontSize() * scale;
        var textSize = size * scale;
        draw.AddText(ImGui.GetFont(), fontSize, (min + max) / 2 - textSize / 2, U32(new Vector4(1, 1, 1, 1)), badge);
    }

    static void Sphere(ImDrawListPtr draw, Vector2 at, float s, Vector4 color)
    {
        var center = P(at, s, 0.5f, 0.5f);
        var radius = s * 0.34f;
        draw.AddCircleFilled(center, radius, U32(Shade(color, 0.7f)), 32);
        draw.AddCircleFilled(center - new Vector2(radius * 0.12f, radius * 0.12f), radius * 0.86f, U32(color), 32);
        draw.AddCircleFilled(center - new Vector2(radius * 0.35f, radius * 0.38f), radius * 0.28f, U32(Shade(color, 1.45f) with { W = 0.9f }), 24);
    }

    static void Cube(ImDrawListPtr draw, Vector2 at, float s, Vector4 color)
    {
        var c = P(at, s, 0.5f, 0.52f);
        var r = s * 0.34f;
        var w = r * 0.866f;
        var top = c + new Vector2(0, -r);
        var right = c + new Vector2(w, -r / 2);
        var left = c + new Vector2(-w, -r / 2);
        var bottom = c + new Vector2(0, r);
        draw.AddQuadFilled(top, right, c, left, U32(Shade(color, 1.25f)));
        draw.AddQuadFilled(left, c, bottom, c + new Vector2(-w, r / 2), U32(Shade(color, 0.85f)));
        draw.AddQuadFilled(c, right, c + new Vector2(w, r / 2), bottom, U32(Shade(color, 0.62f)));
    }
}
