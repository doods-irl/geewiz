using System.Numerics;

namespace Geewiz;

/// <summary>A corner of a triangle of UI: where on the screen, where in the picture (0..1), and a colour the picture is multiplied by.</summary>
public readonly record struct UIVertex(Vector2 Position, Vector2 Uv, Vector4 Color);

/// <summary>Triangles for the UI, cut to any shape without corners: how pictures are filled part of the way, rounded, and laid out as slices and tiles.</summary>
public sealed class UIShape
{
    /// <summary>Three to a triangle.</summary>
    public List<UIVertex> Triangles { get; private set; } = [];
    List<UIVertex> _next = [];

    public void Quad(Vector2 min, Vector2 max, Vector2 uvMin, Vector2 uvMax, Vector4 color)
    {
        if (max.X <= min.X || max.Y <= min.Y) return;
        UIVertex a = new(min, uvMin, color), b = new(new(max.X, min.Y), new(uvMax.X, uvMin.Y), color), c = new(max, uvMax, color), d = new(new(min.X, max.Y), new(uvMin.X, uvMax.Y), color);
        Triangles.AddRange([a, b, c, a, c, d]);
    }

    /// <summary>A shape without inward corners in one colour, its edge softened over <paramref name="soft"/> pixels.</summary>
    public static UIShape Convex(ReadOnlySpan<Vector2> points, Vector4 color, float soft = 1)
    {
        var shape = new UIShape();
        var (inner, outer) = (Grown(points, -soft / 2), Grown(points, soft / 2));
        for (var i = 1; i + 1 < inner.Length; i++) shape.Triangles.AddRange([new(inner[0], default, color), new(inner[i], default, color), new(inner[i + 1], default, color)]);
        var clear = color with { W = 0 };
        for (var i = 0; i < inner.Length; i++)
        {
            var n = (i + 1) % inner.Length;
            UIVertex a = new(inner[i], default, color), b = new(inner[n], default, color), c = new(outer[n], default, clear), d = new(outer[i], default, clear);
            shape.Triangles.AddRange([a, b, c, a, c, d]);
        }
        return shape;
    }

    /// <summary>Keeps what is inside a shape without inward corners, softening the cut edge over <paramref name="soft"/> pixels (0: cut hard).</summary>
    public void Cut(ReadOnlySpan<Vector2> points, float soft = 1)
    {
        _next.Clear();
        if (soft <= 0) Keep(points, null);
        else
        {
            var (inner, outer) = (Grown(points, -soft / 2), Grown(points, soft / 2));
            Keep(inner, null);
            for (var i = 0; i < inner.Length; i++)
            {
                var n = (i + 1) % inner.Length;
                Keep([inner[i], inner[n], outer[n], outer[i]], (outer[i], Vector2.Normalize(Side(outer[i], outer[n]) * MathF.Sign(Area(points))), soft));
            }
        }
        (Triangles, _next) = (_next, Triangles);
    }

    /// <summary>Keeps only the pie slices given (each a shape of its own, side by side).</summary>
    void CutToAny(IEnumerable<Vector2[]> shapes)
    {
        _next.Clear();
        foreach (var shape in shapes) Keep(shape, null);
        (Triangles, _next) = (_next, Triangles);
    }

    /// <summary>The share of a clock face, from the top (or from <paramref name="start"/> degrees round), clockwise unless <paramref name="backwards"/>.</summary>
    public void CutToClock(Vector2 middle, float reach, float share, bool backwards = false, float start = 0)
    {
        if (share >= 1) return;
        if (share <= 0) { Triangles.Clear(); return; }
        var (all, from) = (share * MathF.Tau, start * MathF.PI / 180);
        var parts = (int)MathF.Ceiling(all / (MathF.PI / 2) - 1e-4f);
        Vector2 At(int i)
        {
            var a = from + (backwards ? -1 : 1) * all * i / parts;
            return middle + new Vector2(MathF.Sin(a), -MathF.Cos(a)) * reach * 2;
        }
        CutToAny(Enumerable.Range(0, parts).Select(i => new[] { middle, At(i), At(i + 1) }));
    }

    public void Turn(Vector2 around, float degrees)
    {
        if (degrees == 0) return;
        var turn = Matrix3x2.CreateRotation(degrees * MathF.PI / 180, around);
        for (var i = 0; i < Triangles.Count; i++) Triangles[i] = Triangles[i] with { Position = Vector2.Transform(Triangles[i].Position, turn) };
    }

    /// <summary>The outline of a rectangle with round corners (a circle when the corners meet).</summary>
    public static Vector2[] Rounded(Vector2 min, Vector2 max, float radius)
    {
        radius = Math.Clamp(radius, 0, MathF.Min(max.X - min.X, max.Y - min.Y) / 2);
        if (radius < .5f) return [min, new(max.X, min.Y), max, new(min.X, max.Y)];
        var each = Math.Clamp((int)(MathF.Sqrt(radius) * 1.5f), 3, 24);
        var points = new List<Vector2>(4 * (each + 1));
        for (var corner = 0; corner < 4; corner++)
        {
            var middle = new Vector2(corner is 1 or 2 ? max.X - radius : min.X + radius, corner >= 2 ? max.Y - radius : min.Y + radius);
            for (var i = 0; i <= each; i++)
            {
                var a = MathF.PI + (corner + i / (float)each) * MathF.PI / 2;
                var p = middle + new Vector2(MathF.Cos(a), MathF.Sin(a)) * radius;
                if (points.Count == 0 || Vector2.DistanceSquared(points[^1], p) > 1e-4f && Vector2.DistanceSquared(points[0], p) > 1e-4f) points.Add(p);
            }
        }
        return [.. points];
    }

    static Vector2 Side(Vector2 from, Vector2 to) => new(-(to - from).Y, (to - from).X);

    static float Area(ReadOnlySpan<Vector2> points)
    {
        var sum = 0f;
        for (var i = 0; i < points.Length; i++)
        {
            var (a, b) = (points[i], points[(i + 1) % points.Length]);
            sum += a.X * b.Y - a.Y * b.X;
        }
        return sum;
    }

    static Vector2[] Grown(ReadOnlySpan<Vector2> points, float by)
    {
        var turn = MathF.Sign(Area(points));
        var grown = new Vector2[points.Length];
        for (var i = 0; i < points.Length; i++)
        {
            var (before, at, after) = (points[(i + points.Length - 1) % points.Length], points[i], points[(i + 1) % points.Length]);
            var (a, b) = (-Vector2.Normalize(Side(before, at)) * turn, -Vector2.Normalize(Side(at, after)) * turn);
            grown[i] = at + (a + b) / MathF.Max(1 + Vector2.Dot(a, b), .3f) * by;
        }
        return grown;
    }

    // Every triangle cut to the shape. With a fade: see-through at a line, whole that many pixels inside it.
    void Keep(ReadOnlySpan<Vector2> shape, (Vector2 At, Vector2 In, float Over)? fade)
    {
        var turn = MathF.Sign(Area(shape));
        if (turn == 0) return;
        Span<UIVertex> cut = stackalloc UIVertex[shape.Length + 4], spare = stackalloc UIVertex[shape.Length + 4];
        for (var t = 0; t + 2 < Triangles.Count; t += 3)
        {
            (cut[0], cut[1], cut[2]) = (Triangles[t], Triangles[t + 1], Triangles[t + 2]);
            var count = 3;
            for (var e = 0; e < shape.Length && count > 0; e++)
            {
                var from = shape[e];
                var side = Side(from, shape[(e + 1) % shape.Length]) * turn;
                var kept = 0;
                for (var i = 0; i < count; i++)
                {
                    var (a, b) = (cut[i], cut[(i + 1) % count]);
                    var (da, db) = (Vector2.Dot(a.Position - from, side), Vector2.Dot(b.Position - from, side));
                    if (da >= 0) spare[kept++] = a;
                    if (da >= 0 != db >= 0)
                    {
                        var s = da / (da - db);
                        spare[kept++] = new(Vector2.Lerp(a.Position, b.Position, s), Vector2.Lerp(a.Uv, b.Uv, s), Vector4.Lerp(a.Color, b.Color, s));
                    }
                }
                var other = cut; cut = spare; spare = other;
                count = kept;
            }
            if (count < 3) continue;
            if (fade is { } f)
                for (var i = 0; i < count; i++)
                    cut[i] = cut[i] with { Color = cut[i].Color with { W = cut[i].Color.W * Math.Clamp(Vector2.Dot(cut[i].Position - f.At, f.In) / f.Over, 0, 1) } };
            for (var i = 1; i + 1 < count; i++) { _next.Add(cut[0]); _next.Add(cut[i]); _next.Add(cut[i + 1]); }
        }
    }
}
