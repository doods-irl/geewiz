using System.Numerics;

namespace Geewiz;

/// <summary>A road as the connection planner sees it: its control points in the world, and its widths.</summary>
public sealed record RoadPath(IReadOnlyList<Vector3> Points, float Width = 6, float Shoulder = 1);

/// <summary>What is left of a road after connecting: which road it came from, its control points (world), and whether they differ from what they were.</summary>
public sealed record RoadPiece(int Source, IReadOnlyList<Vector3> Points, bool Changed);

/// <summary>
/// How a set of roads should be to meet properly: the pieces of road, the places where three or more of them end (each needs a <see cref="RoadJunction"/>), and how many meetings were mended.
/// A source with no piece was lying along another road for all its length.
/// </summary>
public sealed record RoadPlan(IReadOnlyList<RoadPiece> Pieces, IReadOnlyList<Vector3> Junctions, int Mended);

/// <summary>
/// Makes roads that touch meet properly, instead of lying on top of each other. An end that comes up to another road makes a T (the road it meets is cut there, and the end arrives squarely, on the
/// same level); roads that cross are cut into four at the crossing; a stretch of one road running along another is taken out, and what is left joins it where it parts from it; ends that nearly meet
/// are brought together. It only works out the shapes (<see cref="Plan"/>): applying them to a scene is the caller's.
/// </summary>
public static class RoadConnections
{
    sealed class Piece
    {
        public required int Source;
        public required List<Vector3> Points;
        public required float Half;          // the carriageway's
        public required float Total;         // with the shoulder
        public bool Changed;
        public (Vector3[] At, float[] Along)? Cache;

        public (Vector3[] At, float[] Along) Samples
        {
            get
            {
                if (Cache is { } c) return c;
                var spline = new Spline { Points = Points };
                var spans = Math.Max(Points.Count - 1, 1);
                // About a sample a metre and a half.
                var rough = 0f;
                for (var i = 1; i < Points.Count; i++) rough += Vector3.Distance(Points[i - 1], Points[i]);
                var n = Math.Clamp((int)(rough / 1.5f) + spans * 4, 8, 6000);
                var at = new Vector3[n + 1];
                var along = new float[n + 1];
                for (var i = 0; i <= n; i++)
                {
                    at[i] = spline.EvaluateLocal(i / (float)n);
                    if (i > 0) along[i] = along[i - 1] + Flat(at[i - 1], at[i]);
                }
                Cache = (at, along);
                return (at, along);
            }
        }

        public float Length => Samples.Along[^1];

        public void Set(List<Vector3> points) { Points = points; Cache = null; Changed = true; }
    }

    sealed class Network
    {
        public readonly List<Piece> Pieces = [];
        public readonly List<Vector3> Nodes = [];
        public float Reach, Radius;
        public int Mended;
        public IReadOnlySet<int>? Only;
        public bool Concerns(Piece piece) => Only is null || Only.Contains(piece.Source);
    }

    // Endpoints use the same vertical tolerance when finding, counting and
    // routing connections. Sharing a map coordinate alone can join two decks.
    public static bool SameLevel(Vector3 a, Vector3 b) => MathF.Abs(a.Y - b.Y) < 8;
    static bool AtNode(Vector3 a, Vector3 b) => SameLevel(a, b) && Flat(a, b) < .5f;

    static float Flat(Vector3 a, Vector3 b) => MathF.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Z - b.Z) * (a.Z - b.Z));

    static Vector3 Direction(Vector3 from, Vector3 to)
    {
        var d = new Vector3(to.X - from.X, 0, to.Z - from.Z);
        return d.LengthSquared() > 1e-8f ? Vector3.Normalize(d) : Vector3.UnitX;
    }

    /// <summary>The nearest place on a piece to a point, seen from above.</summary>
    static (float Distance, float Along, Vector3 Point) Nearest(Piece piece, Vector3 q)
    {
        var (at, along) = piece.Samples;
        var best = (Distance: float.MaxValue, Along: 0f, Point: at[0]);
        for (var i = 0; i < at.Length - 1; i++)
        {
            var (a, b) = (at[i], at[i + 1]);
            float abx = b.X - a.X, abz = b.Z - a.Z, apx = q.X - a.X, apz = q.Z - a.Z;
            var length2 = abx * abx + abz * abz;
            var u = length2 > 1e-10f ? Math.Clamp((apx * abx + apz * abz) / length2, 0, 1) : 0;
            float dx = apx - abx * u, dz = apz - abz * u;
            var d = MathF.Sqrt(dx * dx + dz * dz);
            if (d < best.Distance) best = (d, float.Lerp(along[i], along[i + 1], u), Vector3.Lerp(a, b, u));
        }
        return best;
    }

    static Vector3 PointAt(Piece piece, float s)
    {
        var (at, along) = piece.Samples;
        var i = 0;
        while (i < at.Length - 2 && along[i + 1] < s) i++;
        var span = along[i + 1] - along[i];
        return Vector3.Lerp(at[i], at[i + 1], span > 1e-6f ? Math.Clamp((s - along[i]) / span, 0, 1) : 0);
    }

    static Vector3 TangentAt(Piece piece, float s) => Direction(PointAt(piece, MathF.Max(s - 2, 0)), PointAt(piece, MathF.Min(s + 2, piece.Length)));

    /// <summary>Each control point with how far along the piece it is.</summary>
    static List<(Vector3 Point, float Along)> Controls(Piece piece)
    {
        var (at, along) = piece.Samples;
        var n = piece.Points.Count;
        var samples = at.Length - 1;
        var result = new List<(Vector3, float)>(n);
        for (var i = 0; i < n; i++)
        {
            var t = n == 1 ? 0 : i / (float)(n - 1) * samples;
            var k = Math.Min((int)t, samples - 1);
            result.Add((piece.Points[i], float.Lerp(along[k], along[k + 1], t - k)));
        }
        return result;
    }

    // ---------------------------------------------------------------- planning

    /// <summary>
    /// The roads as they should be. <paramref name="junctions"/> are the places that already have junctions; <paramref name="reach"/> is how far, beyond the two roads' own half widths, an end may
    /// stop short of a road (or another end) and still be taken to meet it; <paramref name="radius"/> is the junctions' kerb radius. With <paramref name="only"/> (indices into
    /// <paramref name="roads"/>) just the meetings that involve one of those roads are mended.
    /// </summary>
    public static RoadPlan Plan(IReadOnlyList<RoadPath> roads, IReadOnlyList<Vector3>? junctions = null, float reach = 10, float radius = 6, IReadOnlySet<int>? only = null)
    {
        var net = new Network { Reach = reach, Radius = radius, Only = only };
        for (var i = 0; i < roads.Count; i++)
            if (roads[i].Points.Count >= 2)
                net.Pieces.Add(new Piece { Source = i, Points = [.. roads[i].Points], Half = MathF.Max(roads[i].Width, 0.5f) / 2, Total = MathF.Max(roads[i].Width, 0.5f) / 2 + MathF.Max(roads[i].Shoulder, 0) });
        net.Nodes.AddRange(junctions ?? []);
        // Ends that already meet are meetings already.
        var ends = net.Pieces.SelectMany(p => new[] { p.Points[0], p.Points[^1] }).ToList();
        foreach (var end in ends)
            if (ends.Count(e => AtNode(e, end)) >= 2 && !net.Nodes.Any(n => AtNode(n, end))) net.Nodes.Add(end);

        for (var round = 0; round < 120; round++)
            if (!MendLoops(net) && !MendEndOnRoad(net) && !MendEnds(net) && !MendOverlap(net)) break;

        var made = net.Nodes.Where(n => Degree(net, n) >= 3).ToList();
        return new RoadPlan([.. net.Pieces.Select(p => new RoadPiece(p.Source, p.Points, p.Changed))], made, net.Mended);
    }

    static int Degree(Network net, Vector3 node) =>
        net.Pieces.Sum(p => (AtNode(p.Points[0], node) ? 1 : 0) + (AtNode(p.Points[^1], node) ? 1 : 0));

    static bool Attached(Network net, Vector3 end) => net.Nodes.Any(n => AtNode(n, end));

    /// <summary>How far an approach has to run straight to clear the junction's mouth (the corners reach further the less square the roads meet).</summary>
    static float Stub(Network net, Piece other) => other.Half + net.Radius * 1.4f + 5;

    /// <summary>The points of a straight approach out of a meeting: the curve is straight as far as <paramref name="length"/> only if a point lies on the same line beyond it.</summary>
    static Vector3[] Straight(Vector3 node, Vector3 way, float length) => [node + way * (length * 0.5f), node + way * length, node + way * (length + 5)];

    static float Clear(Network net, Piece a, Piece b) => a.Total + b.Total + net.Radius + 8;

    /// <summary>Two short links between the same two meetings (or one from a meeting back to itself) are the same road twice: the longer goes.</summary>
    static bool MendLoops(Network net)
    {
        const float shortest = 220, beside = 60;
        for (var i = 0; i < net.Pieces.Count; i++)
        {
            var a = net.Pieces[i];
            if (!Attached(net, a.Points[0]) || !Attached(net, a.Points[^1])) continue;
            if (AtNode(a.Points[0], a.Points[^1]))
            {
                if (a.Length >= shortest || !net.Concerns(a)) continue;
                net.Pieces.RemoveAt(i);
                net.Mended++;
                return true;
            }
            for (var j = i + 1; j < net.Pieces.Count; j++)
            {
                var b = net.Pieces[j];
                if (!(AtNode(a.Points[0], b.Points[0]) && AtNode(a.Points[^1], b.Points[^1]) || AtNode(a.Points[0], b.Points[^1]) && AtNode(a.Points[^1], b.Points[0]))) continue;
                if (!net.Concerns(a) && !net.Concerns(b) || a.Length >= shortest || b.Length >= shortest) continue;
                var (longer, other) = a.Length > b.Length ? (a, b) : (b, a);
                if (longer.Samples.At.Any(p => Nearest(other, p).Distance > beside)) continue;
                net.Pieces.Remove(longer);
                net.Mended++;
                return true;
            }
        }
        return false;
    }

    /// <summary>An end that stops on, or just short of, the side of another road: makes it a T there.</summary>
    static bool MendEndOnRoad(Network net)
    {
        (Piece Side, bool AtStart, Piece Through, float Score) found = default;
        found.Score = float.MaxValue;
        foreach (var side in net.Pieces)
            foreach (var atStart in new[] { true, false })
            {
                var end = atStart ? side.Points[0] : side.Points[^1];
                if (Attached(net, end)) continue;
                foreach (var through in net.Pieces)
                {
                    if (through == side || !net.Concerns(side) && !net.Concerns(through)) continue;
                    var near = Nearest(through, end);
                    if (near.Distance > through.Total + side.Total + net.Reach) continue;
                    // At (or near) the through road's own end this is two ends meeting.
                    var margin = Stub(net, side) * 1.5f;
                    if (near.Along < margin || near.Along > through.Length - margin) continue;
                    if (!SameLevel(near.Point, end)) continue;          // one passes over the other
                    // The narrower road is the side road.
                    var score = near.Distance - (through.Half - side.Half) * 4;
                    if (score < found.Score) found = (side, atStart, through, score);
                }
            }
        if (found.Side is null || found.Through is null) return false;
        ConnectEnd(net, found.Side, found.AtStart, found.Through);
        net.Mended++;
        return true;
    }

    /// <summary>Brings one end of <paramref name="side"/> into a proper meeting with <paramref name="through"/>.</summary>
    static void ConnectEnd(Network net, Piece side, bool atStart, Piece through)
    {
        if (!atStart) side.Points.Reverse();
        side.Cache = null;
        var clear = Clear(net, through, side);
        var (at, along) = side.Samples;
        var parts = -1;
        for (var i = 0; i < at.Length; i++)
            if (Nearest(through, at[i]).Distance >= clear) { parts = i; break; }
        if (parts < 0)
        {
            var far = Nearest(through, at[^1]).Distance;
            if (far <= through.Half + side.Half + 1) { net.Pieces.Remove(side); return; }     // it lies along the road all its length
            parts = at.Length - 1;                                                            // a short drive: it goes from its far end
        }
        var q = at[parts];
        var qAlong = along[parts];
        var near = Nearest(through, q);
        var node = Meet(net, through, near.Along, side);
        // Leave leaning the way the road is going on, so it needs no sharp bend to get back to its path.
        var out_ = Direction(node, q);
        var going = TangentAt(side, qAlong);
        var lean = out_ + going * 0.8f;
        var way = Squared(net, node, lean.LengthSquared() > 0.04f ? Direction(Vector3.Zero, lean) : out_, side);

        // Straight out of the meeting, then pick up the old path far enough on that the bend onto it is gentle.
        var stub = Stub(net, through);
        var points = new List<Vector3> { node };
        points.AddRange(Straight(node, way, stub));
        var enough = qAlong + stub * 7;
        while (qAlong < side.Length - 0.5f && qAlong < enough)
        {
            var p = PointAt(side, qAlong);
            if (Flat(p, points[^1]) > stub * 1.5f && Vector3.Dot(Direction(points[^1], p), way) > 0.6f) break;
            qAlong += 2;
        }
        var onward = PointAt(side, qAlong);
        var rest = Controls(side).Where(c => c.Along > qAlong + stub).Select(c => c.Point).ToList();
        if (rest.Count == 0) rest.Add(side.Points[^1]);
        if (Flat(onward, points[^1]) > 4 && Flat(onward, rest[0]) > 4) points.Add(onward);
        points.AddRange(rest);
        if (!atStart) points.Reverse();
        side.Set(points);
    }

    /// <summary>
    /// The place where something joins <paramref name="through"/> about <paramref name="s"/> along it: a meeting already there or near, else the road's own end, else a new cut made in it.
    /// </summary>
    static Vector3 Meet(Network net, Piece through, float s, Piece joining)
    {
        var point = PointAt(through, s);
        var merge = Stub(net, through) + Stub(net, joining) + 4;
        // A meeting that is there already (on this road).
        var known = net.Nodes.Where(n => SameLevel(n, point) && Flat(n, point) < merge && (AtNode(through.Points[0], n) || AtNode(through.Points[^1], n) || Nearest(through, n).Distance < 1))
            .OrderBy(n => Flat(n, point)).Cast<Vector3?>().FirstOrDefault();
        if (known is { } node && (AtNode(through.Points[0], node) || AtNode(through.Points[^1], node))) return node;
        if (known is { } on) { Cut(net, through, Nearest(through, on).Along, on); return on; }
        var length = through.Length;
        if (s < merge) { var end = through.Points[0]; if (!Attached(net, end)) net.Nodes.Add(end); return end; }
        if (s > length - merge) { var end = through.Points[^1]; if (!Attached(net, end)) net.Nodes.Add(end); return end; }
        net.Nodes.Add(point);
        Cut(net, through, s, point);
        return point;
    }

    /// <summary>Cuts a road in two at a place, both halves running straight into it and level with it.</summary>
    static void Cut(Network net, Piece road, float s, Vector3 node)
    {
        var stub = road.Half + net.Radius * 1.4f + 5;
        var length = road.Length;
        // Each half comes in from where it really is: on a bend, forcing both onto one line would put a kink in them.
        var back = Direction(node, PointAt(road, MathF.Max(s - stub * 1.6f, 0)));
        var onward = Direction(node, PointAt(road, MathF.Min(s + stub * 1.6f, length)));
        var controls = Controls(road);
        var first = controls.Where(c => c.Along < s - stub * 2.2f).Select(c => c.Point).ToList();
        if (first.Count == 0) first.Add(controls[0].Point);
        if (s > stub + 6) first.AddRange(Straight(node, back, stub).Reverse().Select(p => p with { Y = node.Y }));
        first.Add(node);
        var second = new List<Vector3> { node };
        if (length - s > stub + 6) second.AddRange(Straight(node, onward, stub).Select(p => p with { Y = node.Y }));
        var after = controls.Where(c => c.Along > s + stub * 2.2f).Select(c => c.Point).ToList();
        if (after.Count == 0) after.Add(controls[^1].Point);
        second.AddRange(after);
        road.Set(first);
        net.Pieces.Insert(net.Pieces.IndexOf(road) + 1, new Piece { Source = road.Source, Points = second, Half = road.Half, Total = road.Total, Changed = true });
    }

    /// <summary>A direction out of a meeting that keeps a good angle from the roads already leaving it.</summary>
    static Vector3 Squared(Network net, Vector3 node, Vector3 wanted, Piece except)
    {
        var taken = new List<float>();
        foreach (var piece in net.Pieces)
        {
            if (piece == except) continue;
            var length = piece.Length;
            var out_ = MathF.Min(10, length);
            if (AtNode(piece.Points[0], node)) taken.Add(Angle(Direction(node, PointAt(piece, out_))));
            if (AtNode(piece.Points[^1], node)) taken.Add(Angle(Direction(node, PointAt(piece, length - out_))));
        }
        const float apart = 65 * MathF.PI / 180;
        var angle = Angle(wanted);
        float Room(float a) => taken.Count == 0 ? float.MaxValue : taken.Min(t => MathF.Abs(MathF.IEEERemainder(a - t, MathF.Tau)));
        if (Room(angle) >= apart) return wanted;
        for (var turn = 0.04f; turn < MathF.PI; turn += 0.04f)
            foreach (var a in new[] { angle + turn, angle - turn })
                if (Room(a) >= apart) return new Vector3(MathF.Cos(a), 0, MathF.Sin(a));
        return wanted;

        static float Angle(Vector3 d) => MathF.Atan2(d.Z, d.X);
    }

    /// <summary>The first place where two roads lie on each other or cross, away from where they already meet.</summary>
    static bool MendOverlap(Network net)
    {
        // The wider (then longer) road of a pair is the one that stays as it is.
        var order = net.Pieces.OrderByDescending(p => p.Half).ThenByDescending(p => p.Length).ToList();
        for (var i = 0; i < order.Count; i++)
            for (var j = i + 1; j < order.Count; j++)
            {
                var (a, b) = (order[i], order[j]);
                if (!net.Concerns(a) && !net.Concerns(b)) continue;
                if (Overlap(net, a, b) is not var (from, to)) continue;
                var (at, along) = b.Samples;
                var middle = PointAt(b, (from + to) / 2);
                var before = PointAt(b, MathF.Max(from - 6, 0));
                var after = PointAt(b, MathF.Min(to + 6, b.Length));
                var crosses = Side(a, before) * Side(a, after) < 0;
                var touches = from < 1 || to > b.Length - 1;
                if (crosses && !touches && to - from < (a.Half + b.Half) * 4 + 8) CrossAt(net, a, b, from, to);
                else TakeOut(net, b, from, to);
                net.Mended++;
                return true;
            }
        return false;

        static float Side(Piece a, Vector3 p)
        {
            var near = Nearest(a, p);
            var t = TangentAt(a, near.Along);
            return MathF.Sign((p.X - near.Point.X) * -t.Z + (p.Z - near.Point.Z) * t.X);
        }
    }

    /// <summary>The first stretch (distances along <paramref name="b"/>) where its carriageway lies on <paramref name="a"/>'s.</summary>
    static (float From, float To)? Overlap(Network net, Piece a, Piece b)
    {
        var shared = net.Nodes.Where(n => (AtNode(a.Points[0], n) || AtNode(a.Points[^1], n)) && (AtNode(b.Points[0], n) || AtNode(b.Points[^1], n))).ToList();
        // Where either road ends at a meeting, the other pieces of that meeting are close by of right.
        var own = net.Nodes.Where(n => AtNode(b.Points[0], n) || AtNode(b.Points[^1], n)).ToList();
        var theirs = net.Nodes.Where(n => AtNode(a.Points[0], n) || AtNode(a.Points[^1], n)).ToList();
        var excuse = Clear(net, a, b) * 1.15f;
        var (min, max) = (new Vector2(float.MaxValue), new Vector2(float.MinValue));
        foreach (var p in a.Samples.At) { min = Vector2.Min(min, new Vector2(p.X, p.Z)); max = Vector2.Max(max, new Vector2(p.X, p.Z)); }
        var touch = a.Half + b.Half - 0.5f;
        var (at, along) = b.Samples;
        float? from = null;
        var to = 0f;
        for (var i = 0; i < at.Length; i++)
        {
            var p = at[i];
            var on = false;
            if (p.X >= min.X - touch && p.X <= max.X + touch && p.Z >= min.Y - touch && p.Z <= max.Y + touch)
            {
                var near = Nearest(a, p);
                on = near.Distance < touch && MathF.Abs(near.Point.Y - p.Y) < 3.5f
                    && !shared.Any(n => Flat(n, p) < excuse)
                    && !own.Any(n => Flat(n, p) < excuse * 0.8f) && !theirs.Any(n => Flat(n, p) < excuse * 0.8f);
            }
            if (on) { from ??= along[i]; to = along[i]; }
            else if (from is not null) break;
        }
        return from is { } start ? (start, to) : null;
    }

    /// <summary>Two roads that cross: both cut there, meeting squarely enough.</summary>
    static void CrossAt(Network net, Piece a, Piece b, float from, float to)
    {
        // The place on b nearest a's middle.
        var best = (Distance: float.MaxValue, B: from);
        for (var s = from; s <= to + 0.01f; s += 0.5f)
        {
            var d = Nearest(a, PointAt(b, s)).Distance;
            if (d < best.Distance) best = (d, s);
        }
        var near = Nearest(a, PointAt(b, best.B));
        var node = Meet(net, a, near.Along, b);

        // b is cut there too; each half arrives from the side it was on.
        var stub = Stub(net, a);
        var length = b.Length;
        var controls = Controls(b);
        var cut = Nearest(b, node).Along;
        var comingFrom = Direction(node, PointAt(b, MathF.Max(cut - stub * 2, 0)));
        var goingTo = Direction(node, PointAt(b, MathF.Min(cut + stub * 2, length)));
        var rest = new Piece { Source = b.Source, Half = b.Half, Total = b.Total, Changed = true, Points = [.. b.Points] };
        var index = net.Pieces.IndexOf(b);

        var first = controls.Where(c => c.Along < cut - stub * 2).Select(c => c.Point).ToList();
        var wayBack = Squared(net, node, comingFrom, b);
        if (first.Count == 0) first.Add(controls[0].Point);
        first.AddRange(Straight(node, wayBack, stub).Reverse());
        first.Add(node);
        b.Set(first);

        var wayOn = Squared(net, node, goingTo, rest);
        var second = new List<Vector3> { node };
        second.AddRange(Straight(node, wayOn, stub));
        var after = controls.Where(c => c.Along > cut + stub * 2).Select(c => c.Point).ToList();
        if (after.Count == 0) after.Add(controls[^1].Point);
        second.AddRange(after);
        rest.Set(second);
        net.Pieces.Insert(index + 1, rest);
        if (!Attached(net, node)) net.Nodes.Add(node);
    }

    /// <summary>Takes the stretch of a road that lies along another out of it; what is left each side then meets the other road where it parts from it.</summary>
    static void TakeOut(Network net, Piece road, float from, float to)
    {
        var length = road.Length;
        var controls = Controls(road);
        var index = net.Pieces.IndexOf(road);
        var made = new List<Piece>();
        if (from > 3)
        {
            var points = controls.Where(c => c.Along < from - 4).Select(c => c.Point).ToList();
            points.Add(PointAt(road, from));
            made.Add(new Piece { Source = road.Source, Points = points, Half = road.Half, Total = road.Total, Changed = true });
        }
        if (to < length - 3)
        {
            var points = new List<Vector3> { PointAt(road, to) };
            points.AddRange(controls.Where(c => c.Along > to + 4).Select(c => c.Point));
            if (points.Count == 1) points.Add(controls[^1].Point);
            made.Add(new Piece { Source = road.Source, Points = points, Half = road.Half, Total = road.Total, Changed = true });
        }
        net.Pieces.RemoveAt(index);
        net.Pieces.InsertRange(index, made.Where(p => p.Points.Count >= 2 && p.Length > 4));
    }

    /// <summary>Ends that stop near each other are brought to one place.</summary>
    static bool MendEnds(Network net)
    {
        var ends = net.Pieces.SelectMany(p => new[] { (Piece: p, AtStart: true, Point: p.Points[0]), (Piece: p, AtStart: false, Point: p.Points[^1]) }).ToList();
        foreach (var end in ends)
        {
            if (Attached(net, end.Point)) continue;
            // A meeting, or another road's end, within reach.
            var target = net.Nodes.Where(n => SameLevel(n, end.Point) && Flat(n, end.Point) < end.Piece.Total + net.Reach).Cast<Vector3?>()
                .Where(n => net.Concerns(end.Piece) || ends.Any(o => net.Concerns(o.Piece) && AtNode(o.Point, n!.Value)))
                .Concat(ends.Where(o => o.Piece != end.Piece && (net.Concerns(end.Piece) || net.Concerns(o.Piece)) && Flat(o.Point, end.Point) < o.Piece.Total + end.Piece.Total + net.Reach && SameLevel(o.Point, end.Point))
                    .OrderByDescending(o => o.Piece.Half).ThenBy(o => Flat(o.Point, end.Point)).Select(o => (Vector3?)o.Point))
                .FirstOrDefault();
            if (target is not { } node) continue;
            net.Mended++;
            if (!Attached(net, node)) net.Nodes.Add(node);
            var degree = Degree(net, node);
            var points = end.Piece.Points.ToList();
            if (!end.AtStart) points.Reverse();
            if (degree < 2) points[0] = node;             // two ends make one road: they only need to touch
            else
            {
                // Arriving at a junction: straight into it, at an angle from the others.
                var piece = new Piece { Source = end.Piece.Source, Points = points, Half = end.Piece.Half, Total = end.Piece.Total };
                var stub = Stub(net, end.Piece);
                var far = PointAt(piece, MathF.Min(stub * 2.2f, piece.Length));
                var way = Squared(net, node, Direction(node, far), end.Piece);
                var rest = Controls(piece).Where(c => c.Along > stub * 2.2f).Select(c => c.Point).ToList();
                if (rest.Count == 0) rest.Add(points[^1]);
                points = [node, .. Straight(node, way, stub), .. rest];
            }
            if (!end.AtStart) points.Reverse();
            end.Piece.Set(points);
            return true;
        }
        return false;
    }
}
