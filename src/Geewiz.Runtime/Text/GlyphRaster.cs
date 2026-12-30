using System.Numerics;

namespace Geewiz;

/// <summary>Fills letter shapes into pixels: each pixel gets the exact share of it the shape covers, at the very size the letter is drawn. Thicker (bold, outlines) and softer (shadows, glows) versions go by each pixel's distance to the shape's edge.</summary>
static class GlyphRaster
{
    /// <summary>A drawn letter: its coverage (0..255), and where its top left pixel is from the pen's place on the baseline (down positive).</summary>
    public sealed record Image(int Left, int Top, int Width, int Height, byte[] Coverage);

    static readonly Image Nothing = new(0, 0, 0, 0, []);

    /// <param name="outline">Closed outlines in font units, up positive.</param>
    /// <param name="scale">Pixels per font unit.</param>
    /// <param name="shift">How far right of a whole pixel the pen is (0..1).</param>
    /// <param name="grow">Pixels to thicken it by, all round.</param>
    /// <param name="soft">Pixels its edge fades over, outwards and inwards.</param>
    /// <param name="slant">How far it leans right for each pixel up.</param>
    public static Image Draw(IReadOnlyList<Vector2[]> outline, float scale, float shift = 0, float grow = 0, float soft = 0, float slant = 0)
    {
        var lines = new List<(Vector2 A, Vector2 B)>();
        Vector2 min = new(float.MaxValue), max = new(float.MinValue);
        foreach (var contour in outline)
        {
            Vector2 Place(Vector2 p) => new((p.X + p.Y * slant) * scale + shift, -p.Y * scale);
            var from = Place(contour[^1]);
            foreach (var point in contour)
            {
                var to = Place(point);
                lines.Add((from, to));
                (min, max) = (Vector2.Min(min, to), Vector2.Max(max, to));
                from = to;
            }
        }
        if (lines.Count == 0) return Nothing;
        var pad = grow + soft;
        var (left, top) = ((int)MathF.Floor(min.X - pad), (int)MathF.Floor(min.Y - pad));
        var (width, height) = ((int)MathF.Ceiling(max.X + pad) - left, (int)MathF.Ceiling(max.Y + pad) - top);
        if (width <= 0 || height <= 0) return Nothing;
        var origin = new Vector2(left, top);
        for (var i = 0; i < lines.Count; i++) lines[i] = (lines[i].A - origin, lines[i].B - origin);

        var cover = Fill(lines, width, height);
        if (pad > 0) Thicken(cover, lines, width, height, grow, soft);
        var bytes = new byte[width * height];
        for (var i = 0; i < bytes.Length; i++) bytes[i] = (byte)(Math.Clamp(cover[i], 0, 1) * 255 + 0.5f);
        return new Image(left, top, width, height, bytes);
    }

    /// <summary>
    /// Every edge adds, to the pixels it passes, how much area lies to its right; summing along a row then gives each pixel's covered share exactly
    /// (no samples, so near-level and near-upright edges are as smooth as they can be).
    /// </summary>
    static float[] Fill(List<(Vector2 A, Vector2 B)> lines, int width, int height)
    {
        var area = new float[(width + 1) * height + 1];
        var stride = width + 1;
        foreach (var (a, b) in lines)
        {
            if (a.Y == b.Y) continue;
            var (direction, p, q) = a.Y < b.Y ? (1f, a, b) : (-1f, b, a);
            var slope = (q.X - p.X) / (q.Y - p.Y);
            var x = p.X;
            for (int y = Math.Max(0, (int)p.Y), last = Math.Min(height, (int)MathF.Ceiling(q.Y)); y < last; y++)
            {
                var row = y * stride;
                var dy = MathF.Min(y + 1, q.Y) - MathF.Max(y, p.Y);
                if (dy <= 0) continue;
                var next = x + slope * dy;
                var d = dy * direction;
                var (x0, x1) = x < next ? (x, next) : (next, x);
                (x0, x1) = (Math.Clamp(x0, 0, width), Math.Clamp(x1, 0, width));
                var first = MathF.Floor(x0);
                var i0 = (int)first;
                var end = MathF.Ceiling(x1);
                var i1 = (int)end;
                if (i1 <= i0 + 1)
                {
                    var middle = 0.5f * (x0 + x1) - first;
                    area[row + i0] += d - d * middle;
                    area[row + i0 + 1] += d * middle;
                }
                else
                {
                    var s = 1 / (x1 - x0);
                    var f0 = x0 - first;
                    var a0 = 0.5f * s * (1 - f0) * (1 - f0);
                    var f1 = x1 - end + 1;
                    var am = 0.5f * s * f1 * f1;
                    area[row + i0] += d * a0;
                    if (i1 == i0 + 2) area[row + i0 + 1] += d * (1 - a0 - am);
                    else
                    {
                        var a1 = s * (1.5f - f0);
                        area[row + i0 + 1] += d * (a1 - a0);
                        for (var i = i0 + 2; i < i1 - 1; i++) area[row + i] += d * s;
                        var a2 = a1 + (i1 - i0 - 3) * s;
                        area[row + i1 - 1] += d * (1 - a2 - am);
                    }
                    area[row + i1] += d * am;
                }
                x = next;
            }
        }
        var cover = new float[width * height];
        for (var y = 0; y < height; y++)
        {
            var sum = 0f;
            for (var x = 0; x < width; x++)
            {
                sum += area[y * stride + x];
                cover[y * width + x] = MathF.Min(MathF.Abs(sum), 1);
            }
        }
        return cover;
    }

    static void Thicken(float[] cover, List<(Vector2 A, Vector2 B)> lines, int width, int height, float grow, float soft)
    {
        // Squared distance from each pixel's middle to the nearest edge, found only as far out as matters.
        var reach = grow + soft + 1;
        var near = new float[width * height];
        Array.Fill(near, reach * reach);
        foreach (var (a, b) in lines)
        {
            var along = b - a;
            var length = along.LengthSquared();
            var (x0, x1) = ((int)MathF.Max(0, MathF.Min(a.X, b.X) - reach), (int)MathF.Min(width - 1, MathF.Max(a.X, b.X) + reach));
            var (y0, y1) = ((int)MathF.Max(0, MathF.Min(a.Y, b.Y) - reach), (int)MathF.Min(height - 1, MathF.Max(a.Y, b.Y) + reach));
            for (var y = y0; y <= y1; y++)
                for (var x = x0; x <= x1; x++)
                {
                    var p = new Vector2(x + 0.5f, y + 0.5f) - a;
                    var t = length > 0 ? Math.Clamp(Vector2.Dot(p, along) / length, 0, 1) : 0;
                    var d = (p - along * t).LengthSquared();
                    ref var known = ref near[y * width + x];
                    if (d < known) known = d;
                }
        }
        for (var i = 0; i < cover.Length; i++)
        {
            var distance = MathF.Sqrt(near[i]) * (cover[i] >= 0.5f ? -1 : 1) - grow; // from the grown edge: outside is positive
            if (soft <= 0) { cover[i] = MathF.Max(cover[i], Math.Clamp(0.5f - distance, 0, 1)); continue; }
            var t = Math.Clamp(0.5f - distance / (2 * soft), 0, 1);
            cover[i] = t * t * (3 - 2 * t);
        }
    }
}
