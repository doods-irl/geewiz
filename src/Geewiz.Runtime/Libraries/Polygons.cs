using System.Numerics;

namespace Geewiz;

/// <summary>Measurements on a flat polygon given as its corners in order (either winding).</summary>
public static class Polygon2D
{
    /// <summary>The area with a sign: positive when the corners run counter-clockwise (with y up), negative when clockwise.</summary>
    public static float SignedArea(IReadOnlyList<Vector2> polygon)
    {
        double sum = 0;
        for (int i = 0, j = polygon.Count - 1; i < polygon.Count; j = i++) sum += (double)polygon[j].X * polygon[i].Y - (double)polygon[i].X * polygon[j].Y;
        return (float)(sum * .5);
    }

    public static float Area(IReadOnlyList<Vector2> polygon) => MathF.Abs(SignedArea(polygon));
    public static bool IsCounterClockwise(IReadOnlyList<Vector2> polygon) => SignedArea(polygon) > 0;

    /// <summary>The centre of mass of the filled polygon.</summary>
    public static Vector2 Centroid(IReadOnlyList<Vector2> polygon)
    {
        double area = 0, cx = 0, cy = 0;
        for (int i = 0, j = polygon.Count - 1; i < polygon.Count; j = i++)
        {
            var cross = (double)polygon[j].X * polygon[i].Y - (double)polygon[i].X * polygon[j].Y;
            area += cross;
            cx += (polygon[j].X + polygon[i].X) * cross;
            cy += (polygon[j].Y + polygon[i].Y) * cross;
        }
        if (Math.Abs(area) < 1e-12) return polygon.Count == 0 ? Vector2.Zero : polygon.Aggregate(Vector2.Zero, (a, b) => a + b) / polygon.Count;
        return new Vector2((float)(cx / (3 * area)), (float)(cy / (3 * area)));
    }

    /// <summary>Whether a point is inside (crossing-number test; points on the edge may go either way).</summary>
    public static bool Contains(IReadOnlyList<Vector2> polygon, Vector2 point)
    {
        var inside = false;
        for (int i = 0, j = polygon.Count - 1; i < polygon.Count; j = i++)
        {
            var (a, b) = (polygon[i], polygon[j]);
            if ((a.Y > point.Y) != (b.Y > point.Y) && point.X < (b.X - a.X) * (point.Y - a.Y) / (b.Y - a.Y) + a.X) inside = !inside;
        }
        return inside;
    }

    public static bool IsConvex(IReadOnlyList<Vector2> polygon)
    {
        var sign = 0f;
        for (var i = 0; i < polygon.Count; i++)
        {
            var (a, b, c) = (polygon[i], polygon[(i + 1) % polygon.Count], polygon[(i + 2) % polygon.Count]);
            var cross = (b.X - a.X) * (c.Y - b.Y) - (b.Y - a.Y) * (c.X - b.X);
            if (MathF.Abs(cross) < 1e-9f) continue;
            if (sign != 0 && MathF.Sign(cross) != MathF.Sign(sign)) return false;
            sign = cross;
        }
        return true;
    }

    /// <summary>The smallest box around the polygon.</summary>
    public static (Vector2 Min, Vector2 Max) Bounds(IReadOnlyList<Vector2> polygon)
    {
        var min = new Vector2(float.MaxValue);
        var max = new Vector2(float.MinValue);
        foreach (var p in polygon) { min = Vector2.Min(min, p); max = Vector2.Max(max, p); }
        return (min, max);
    }
}

/// <summary>Turning polygons into triangles.</summary>
public static class Triangulation
{
    /// <summary>
    /// Ear clipping: splits a simple polygon (no holes, no self-crossing, either winding) into triangles. Returns indices into <paramref name="polygon"/>, three per triangle,
    /// all counter-clockwise (with y up). Works for concave shapes: roads' footprints, rooms, lakes.
    /// </summary>
    public static int[] EarClip(IReadOnlyList<Vector2> polygon)
    {
        var n = polygon.Count;
        if (n < 3) return [];
        var order = Enumerable.Range(0, n).ToList();
        if (Polygon2D.SignedArea(polygon) < 0) order.Reverse();
        var result = new List<int>((n - 2) * 3);
        var guard = n * n;
        while (order.Count > 3 && guard-- > 0)
        {
            var clipped = false;
            for (var i = 0; i < order.Count; i++)
            {
                int prev = order[(i + order.Count - 1) % order.Count], current = order[i], next = order[(i + 1) % order.Count];
                if (!IsEar(polygon, order, prev, current, next)) continue;
                result.AddRange([prev, current, next]);
                order.RemoveAt(i);
                clipped = true;
                break;
            }
            if (!clipped) break; // a degenerate or self-crossing shape: keep what was found
        }
        if (order.Count == 3) result.AddRange([order[0], order[1], order[2]]);
        return [.. result];
    }

    static bool IsEar(IReadOnlyList<Vector2> p, List<int> order, int a, int b, int c)
    {
        var (pa, pb, pc) = (p[a], p[b], p[c]);
        if ((pb.X - pa.X) * (pc.Y - pa.Y) - (pb.Y - pa.Y) * (pc.X - pa.X) <= 1e-9f) return false; // a reflex corner is not an ear
        foreach (var other in order)
        {
            if (other == a || other == b || other == c) continue;
            if (InTriangle(p[other], pa, pb, pc)) return false;
        }
        return true;
    }

    static bool InTriangle(Vector2 p, Vector2 a, Vector2 b, Vector2 c)
    {
        float Side(Vector2 u, Vector2 v) => (v.X - u.X) * (p.Y - u.Y) - (v.Y - u.Y) * (p.X - u.X);
        return Side(a, b) >= 0 && Side(b, c) >= 0 && Side(c, a) >= 0;
    }
}

/// <summary>The smallest convex shape around some points.</summary>
public static class ConvexHull
{
    /// <summary>Andrew's monotone chain: the hull's corners, counter-clockwise (with y up), without repeated corners.</summary>
    public static List<Vector2> Compute(IEnumerable<Vector2> points)
    {
        var sorted = points.Distinct().OrderBy(p => p.X).ThenBy(p => p.Y).ToList();
        if (sorted.Count < 3) return sorted;
        float Cross(Vector2 o, Vector2 a, Vector2 b) => (a.X - o.X) * (b.Y - o.Y) - (a.Y - o.Y) * (b.X - o.X);
        var hull = new List<Vector2>();
        foreach (var p in sorted)
        {
            while (hull.Count >= 2 && Cross(hull[^2], hull[^1], p) <= 0) hull.RemoveAt(hull.Count - 1);
            hull.Add(p);
        }
        var lower = hull.Count + 1;
        for (var i = sorted.Count - 2; i >= 0; i--)
        {
            while (hull.Count >= lower && Cross(hull[^2], hull[^1], sorted[i]) <= 0) hull.RemoveAt(hull.Count - 1);
            hull.Add(sorted[i]);
        }
        hull.RemoveAt(hull.Count - 1);
        return hull;
    }
}
