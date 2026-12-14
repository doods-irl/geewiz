using System.Numerics;

namespace Geewiz;

/// <summary>
/// The ground a model takes up: half its size across (x) and along (z), in its own axes, and which way its front looks, in degrees from its +z axis. What the layout needs to
/// know about a piece, whatever the model.
/// </summary>
public readonly record struct Footprint(Vector2 Half, float FrontYaw = 0, float Weight = 1);

/// <summary>Where a piece goes: which of the footprints given, where its middle stands (world x and z), and how it is turned (degrees, as an object's yaw).</summary>
public readonly record struct Placement(int Piece, Vector2 At, float Yaw);

/// <summary>
/// The rules for setting out a settlement from pieces: a wall or fence along a line, buildings facing a street, a camp or compound filling an area. Pure geometry: it says
/// where things go, and never puts two where they would overlap. The same seed gives the same layout.
/// </summary>
public static class SettlementLayout
{
    /// <summary>The axes of a turned footprint: where its local x and z point (as an object turned by <paramref name="yaw"/> degrees does).</summary>
    public static (Vector2 X, Vector2 Z) Axes(float yaw)
    {
        var (sin, cos) = MathF.SinCos(yaw * MathF.PI / 180);
        return (new Vector2(cos, -sin), new Vector2(sin, cos));
    }

    public static Vector2[] Corners(Vector2 at, Vector2 half, float yaw)
    {
        var (x, z) = Axes(yaw);
        return [at - x * half.X - z * half.Y, at + x * half.X - z * half.Y, at + x * half.X + z * half.Y, at - x * half.X + z * half.Y];
    }

    /// <summary>Whether two turned rectangles come within <paramref name="margin"/> of each other (separating axes).</summary>
    public static bool Overlaps(Vector2 atA, Vector2 halfA, float yawA, Vector2 atB, Vector2 halfB, float yawB, float margin = 0)
    {
        var (ax, az) = Axes(yawA);
        var (bx, bz) = Axes(yawB);
        var between = atB - atA;
        foreach (var axis in new[] { ax, az, bx, bz })
        {
            var a = halfA.X * MathF.Abs(Vector2.Dot(ax, axis)) + halfA.Y * MathF.Abs(Vector2.Dot(az, axis));
            var b = halfB.X * MathF.Abs(Vector2.Dot(bx, axis)) + halfB.Y * MathF.Abs(Vector2.Dot(bz, axis));
            if (MathF.Abs(Vector2.Dot(between, axis)) > a + b + margin) return false;
        }
        return true;
    }

    static int Pick(IReadOnlyList<Footprint> pieces, Random random)
    {
        var total = pieces.Sum(p => MathF.Max(p.Weight, 0));
        var at = (float)random.NextDouble() * total;
        for (var i = 0; i < pieces.Count; i++)
        {
            at -= MathF.Max(pieces[i].Weight, 0);
            if (at <= 0) return i;
        }
        return pieces.Count - 1;
    }

    // ---------------------------------------------------------------- a wall, a fence, a barricade

    /// <summary>
    /// Pieces end to end along a line, their long sides following it, each stretch filled exactly (pieces close up or spread a little). <paramref name="closed"/> joins the
    /// last point back to the first; <paramref name="gate"/> leaves a gap that wide in the middle of the first stretch; <paramref name="jitter"/> 0 to 1 knocks them askew.
    /// </summary>
    public static List<Placement> Line(IReadOnlyList<Vector2> points, IReadOnlyList<Footprint> pieces, bool closed = false, float gate = 0, float jitter = 0, int seed = 1)
    {
        var placed = new List<Placement>();
        if (points.Count < 2 || pieces.Count == 0) return placed;
        var random = new Random(seed);
        var stretches = closed && points.Count > 2 ? points.Count : points.Count - 1;
        for (var s = 0; s < stretches; s++)
        {
            var (from, to) = (points[s], points[(s + 1) % points.Count]);
            var length = Vector2.Distance(from, to);
            if (length < 0.1f) continue;
            var way = (to - from) / length;
            // The pieces of this stretch, until they about fill it; then spread to fill it exactly.
            var chosen = new List<(int Piece, float Long)>();
            var used = 0f;
            while (chosen.Count < 2000)
            {
                var piece = Pick(pieces, random);
                var side = MathF.Max(pieces[piece].Half.X, pieces[piece].Half.Y) * 2;
                if (chosen.Count > 0 && used + side * 0.5f > length) break;
                chosen.Add((piece, side));
                used += side;
            }
            var stretch = length / MathF.Max(used, 0.01f);
            var along = 0f;
            foreach (var (piece, side) in chosen)
            {
                var middle = (along + side / 2) * stretch;
                along += side;
                if (s == 0 && gate > 0 && MathF.Abs(middle - length / 2) < (gate + side) / 2) continue;
                // Its long axis along the line: x if it is wider than deep, else z.
                var yaw = pieces[piece].Half.X >= pieces[piece].Half.Y ? MathF.Atan2(-way.Y, way.X) : MathF.Atan2(way.X, way.Y);
                var askew = jitter * ((float)random.NextDouble() - 0.5f);
                var offset = new Vector2(-way.Y, way.X) * (jitter * ((float)random.NextDouble() - 0.5f) * 0.6f);
                placed.Add(new Placement(piece, from + way * middle + offset, yaw * 180 / MathF.PI + askew * 14));
            }
        }
        return placed;
    }

    // ---------------------------------------------------------------- a street

    /// <summary>
    /// Buildings down both sides of a street, each turned to face it, standing <paramref name="setback"/> metres back from its edge (<paramref name="half"/> from the middle),
    /// with about <paramref name="gap"/> metres between neighbours. Where <paramref name="blocked"/> (given a footprint's corners) or another building is in the way, it moves on.
    /// </summary>
    public static List<Placement> Street(IReadOnlyList<Vector2> points, IReadOnlyList<Footprint> pieces, float half, float setback = 3, float gap = 3, int seed = 1,
        Func<Vector2[], bool>? blocked = null, bool bothSides = true)
    {
        var placed = new List<Placement>();
        if (points.Count < 2 || pieces.Count == 0) return placed;
        var random = new Random(seed);
        var along = new float[points.Count];
        for (var i = 1; i < points.Count; i++) along[i] = along[i - 1] + Vector2.Distance(points[i - 1], points[i]);
        var length = along[^1];

        (Vector2 At, Vector2 Way) On(float d)
        {
            var i = 1;
            while (i < points.Count - 1 && along[i] < d) i++;
            var way = Vector2.Normalize(points[i] - points[i - 1]);
            return (points[i - 1] + way * (d - along[i - 1]), way);
        }

        foreach (var side in bothSides ? new[] { 1, -1 } : [1])
        {
            var d = 1f;
            var guard = 0;
            while (d < length - 2 && guard++ < 2000)
            {
                var done = false;
                for (var attempt = 0; attempt < 5 && !done; attempt++)
                {
                    var piece = Pick(pieces, random);
                    var f = pieces[piece];
                    // How wide it is along the street and how deep back from it, with its front turned to the street.
                    var sideways = MathF.Abs(MathF.Sin(f.FrontYaw * MathF.PI / 180)) > 0.7f;
                    var (wide, deep) = sideways ? (f.Half.Y * 2, f.Half.X * 2) : (f.Half.X * 2, f.Half.Y * 2);
                    if (d + wide > length) continue;
                    var (at, way) = On(d + wide / 2);
                    var out_ = new Vector2(-way.Y, way.X) * side;
                    var centre = at + out_ * (half + setback + deep / 2);
                    var yaw = MathF.Atan2(-out_.X, -out_.Y) * 180 / MathF.PI - f.FrontYaw;
                    if (placed.Any(o => Overlaps(centre, f.Half, yaw, o.At, pieces[o.Piece].Half, o.Yaw, 0.5f))) continue;
                    if (blocked?.Invoke(Corners(centre, f.Half, yaw)) == true) continue;
                    placed.Add(new Placement(piece, centre, yaw));
                    d += wide + gap * (0.5f + (float)random.NextDouble());
                    done = true;
                }
                if (!done) d += 4;
            }
        }
        return placed;
    }

    // ---------------------------------------------------------------- an area

    public static bool Inside(IReadOnlyList<Vector2> polygon, Vector2 p)
    {
        var inside = false;
        for (int i = 0, j = polygon.Count - 1; i < polygon.Count; j = i++)
            if (polygon[i].Y > p.Y != polygon[j].Y > p.Y && p.X < (polygon[j].X - polygon[i].X) * (p.Y - polygon[i].Y) / (polygon[j].Y - polygon[i].Y) + polygon[i].X)
                inside = !inside;
        return inside;
    }

    /// <summary>The way the longest side of an area runs, as a yaw: what its contents are squared to.</summary>
    public static float Heading(IReadOnlyList<Vector2> polygon)
    {
        var best = Vector2.UnitX;
        var longest = 0f;
        for (var i = 0; i < polygon.Count; i++)
        {
            var edge = polygon[(i + 1) % polygon.Count] - polygon[i];
            if (edge.Length() > longest) (longest, best) = (edge.Length(), edge);
        }
        return MathF.Atan2(-best.Y, best.X) * 180 / MathF.PI;
    }

    /// <summary>
    /// Fills an area with pieces, none overlapping and all wholly inside, at least <paramref name="gap"/> apart. <paramref name="orderly"/> sets them in rows squared to the
    /// area's longest side (a military camp, a market); otherwise they stand where they fit, squared to it by quarter turns with a little slack (a shanty town).
    /// </summary>
    public static List<Placement> Area(IReadOnlyList<Vector2> polygon, IReadOnlyList<Footprint> pieces, float gap = 3, bool orderly = false, int seed = 1,
        Func<Vector2[], bool>? blocked = null, int most = 200)
    {
        var placed = new List<Placement>();
        if (polygon.Count < 3 || pieces.Count == 0) return placed;
        var random = new Random(seed);
        var heading = Heading(polygon);
        var (axisX, axisZ) = Axes(heading);
        var origin = polygon[0];
        var local = polygon.Select(p => new Vector2(Vector2.Dot(p - origin, axisX), Vector2.Dot(p - origin, axisZ))).ToList();
        var low = local.Aggregate(Vector2.Min);
        var high = local.Aggregate(Vector2.Max);

        bool Fits(int piece, Vector2 at, float yaw)
        {
            var corners = Corners(at, pieces[piece].Half, yaw);
            return corners.All(c => Inside(polygon, c)) && !placed.Any(o => Overlaps(at, pieces[piece].Half, yaw, o.At, pieces[o.Piece].Half, o.Yaw, gap))
                && blocked?.Invoke(corners) != true;
        }

        if (orderly)
        {
            var cellX = pieces.Max(p => p.Half.X) * 2 + gap;
            var cellZ = pieces.Max(p => p.Half.Y) * 2 + gap;
            var row = 0;
            for (var z = low.Y + cellZ / 2; z < high.Y && placed.Count < most; z += cellZ, row++)
                for (var x = low.X + cellX / 2; x < high.X && placed.Count < most; x += cellX)
                {
                    var piece = Pick(pieces, random);
                    var at = origin + axisX * x + axisZ * z;
                    var yaw = heading + (row % 2 == 0 ? 0 : 180) - pieces[piece].FrontYaw;       // rows face one another
                    if (Fits(piece, at, yaw)) placed.Add(new Placement(piece, at, yaw));
                }
        }
        else
        {
            var tries = Math.Min(most * 40, 6000);
            for (var t = 0; t < tries && placed.Count < most; t++)
            {
                var piece = Pick(pieces, random);
                var at = origin + axisX * Maths.Lerp(low.X, high.X, (float)random.NextDouble()) + axisZ * Maths.Lerp(low.Y, high.Y, (float)random.NextDouble());
                var yaw = heading + random.Next(4) * 90 + ((float)random.NextDouble() - 0.5f) * 14 - pieces[piece].FrontYaw;
                if (Fits(piece, at, yaw)) placed.Add(new Placement(piece, at, yaw));
            }
        }
        return placed;
    }

    /// <summary>Small things strewn at random where there is room: <paramref name="count"/> of them inside an area, turned any way.</summary>
    public static List<Placement> Clutter(IReadOnlyList<Vector2> polygon, IReadOnlyList<Footprint> pieces, int count, int seed = 1, Func<Vector2[], bool>? blocked = null)
    {
        var placed = new List<Placement>();
        if (polygon.Count < 3 || pieces.Count == 0 || count <= 0) return placed;
        var random = new Random(seed);
        var low = polygon.Aggregate(Vector2.Min);
        var high = polygon.Aggregate(Vector2.Max);
        for (var t = 0; t < count * 20 && placed.Count < count; t++)
        {
            var piece = Pick(pieces, random);
            var at = new Vector2(Maths.Lerp(low.X, high.X, (float)random.NextDouble()), Maths.Lerp(low.Y, high.Y, (float)random.NextDouble()));
            var yaw = (float)random.NextDouble() * 360;
            if (!Inside(polygon, at) || placed.Any(o => Overlaps(at, pieces[piece].Half, yaw, o.At, pieces[o.Piece].Half, o.Yaw, 0.15f))) continue;
            if (blocked?.Invoke(Corners(at, pieces[piece].Half, yaw)) == true) continue;
            placed.Add(new Placement(piece, at, yaw));
        }
        return placed;
    }
}
