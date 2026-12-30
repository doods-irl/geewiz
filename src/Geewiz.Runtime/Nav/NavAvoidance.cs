using System.Numerics;

namespace Geewiz;

/// <summary>
/// Finds the velocity nearest to the one something wants that doesn't run it into its neighbours. Each neighbour rules out one side of a line in velocity space
/// (the idea of "optimal reciprocal collision avoidance"): everything that would touch it within a few seconds, with the two sharing the work of getting out of
/// the way. With at most a handful of lines the best velocity is on one of them, where two cross, or where one meets the speed limit, so those are all tried.
/// </summary>
internal static class NavAvoidance
{
    /// <summary>Most neighbours that count: the nearest.</summary>
    public const int Most = 8;

    /// <summary>One neighbour as seen from the one steering: where it is from there, how fast it goes, how near the two may come, and how much of the turning is ours (0 to 1).</summary>
    public readonly record struct Neighbour(Vector2 Offset, Vector2 Velocity, float Reach, float Share);

    /// <summary>A line in velocity space; velocities to the side of <see cref="Out"/> are allowed.</summary>
    readonly record struct Edge(Vector2 Point, Vector2 Out)
    {
        public float Beyond(Vector2 velocity) => Vector2.Dot(velocity - Point, Out);
        public Vector2 Along => new(-Out.Y, Out.X);
    }

    public static Vector2 Steer(Vector2 wanted, Vector2 velocity, float fastest, ReadOnlySpan<Neighbour> near, float lookAhead, float seconds)
    {
        Span<Edge> edges = stackalloc Edge[Most];
        var count = 0;
        foreach (var other in near)
            if (count < Most && other.Share > 0) edges[count++] = EdgeOf(velocity, other, lookAhead, seconds);
        edges = edges[..count];

        var (best, bestOff, bestWorst) = (Vector2.Zero, float.MaxValue, float.MaxValue);
        void Consider(Span<Edge> all, Vector2 v)
        {
            var speed = v.Length();
            if (speed > fastest) { if (speed > fastest * 1.001f + 1e-4f) return; v *= fastest / speed; }
            var worst = 0f;                                     // how far on the wrong side of a line it is
            foreach (var edge in all) worst = MathF.Max(worst, -edge.Beyond(v));
            if (worst < 1e-3f) worst = 0;
            var off = Vector2.DistanceSquared(v, wanted);
            if (worst < bestWorst - 1e-4f || worst <= bestWorst + 1e-4f && off < bestOff) (best, bestOff, bestWorst) = (v, off, worst);
        }

        if (wanted.Length() > fastest) wanted *= fastest / wanted.Length();
        Consider(edges, wanted);
        if (bestWorst == 0) return wanted;
        Consider(edges, Vector2.Zero);
        for (var i = 0; i < count; i++)
        {
            var (point, along) = (edges[i].Point, edges[i].Along);
            Consider(edges, point + along * Vector2.Dot(wanted - point, along));
            // Where it meets the speed limit.
            var middle = Vector2.Dot(-point, along);
            var foot = point + along * middle;
            if (fastest * fastest - foot.LengthSquared() is > 0 and var left)
            {
                Consider(edges, foot + along * MathF.Sqrt(left));
                Consider(edges, foot - along * MathF.Sqrt(left));
            }
            for (var j = 0; j < i; j++)
            {
                var facing = Vector2.Dot(along, edges[j].Out);
                if (MathF.Abs(facing) > 1e-5f) Consider(edges, point - along * (edges[j].Beyond(point) / facing));
            }
        }
        return best;
    }

    static Edge EdgeOf(Vector2 velocity, Neighbour other, float lookAhead, float seconds)
    {
        var closing = velocity - other.Velocity;                // how the gap changes, seen from the neighbour
        var apart = other.Offset.Length();
        Vector2 change, out_;
        if (apart <= other.Reach)
        {
            // Too near already: move apart within a few frames.
            var away = apart > 1e-4f ? -other.Offset / apart : Vector2.UnitX;
            var needed = (other.Reach - apart) / MathF.Max(seconds * 6, .05f);
            (out_, change) = (away, away * (needed - Vector2.Dot(closing, away)));
        }
        else
        {
            // Every velocity that touches it within the time looked ahead is in a cone with a rounded tip.
            var tip = closing - other.Offset / lookAhead;
            var into = Vector2.Dot(tip, other.Offset);
            var length = tip.Length();
            // On its way into the rounded tip, the shortest change is to brake; while there is room, going round is better.
            var roundIt = length < other.Reach / lookAhead && other.Reach < apart * .75f;
            if (!roundIt && into < 0 && into * into > other.Reach * other.Reach * length * length)
            {
                out_ = tip / length;
                change = out_ * (other.Reach / lookAhead - length);
            }
            else
            {
                // The nearer side of the cone; dead ahead, always the same one, so two that meet head on part.
                var way = other.Offset / apart;
                var sine = other.Reach / apart;
                var cosine = MathF.Sqrt(MathF.Max(0, 1 - sine * sine));
                var toward = roundIt ? closing : tip;
                var left = way.X * toward.Y - way.Y * toward.X > 1e-3f;
                var turn = left ? sine : -sine;
                var side = new Vector2(way.X * cosine - way.Y * turn, way.X * turn + way.Y * cosine);
                out_ = left ? new(-side.Y, side.X) : new(side.Y, -side.X);
                change = side * Vector2.Dot(closing, side) - closing;
            }
        }
        return new(velocity + change * other.Share, out_);
    }
}
