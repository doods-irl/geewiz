using System.Numerics;

namespace Geewiz;

public static partial class LandscapeEvolution
{
    /// <summary>One stream while it is being shaped: its path in metres from the terrain's middle, downstream, and how it was before it moved.</summary>
    sealed class Stream
    {
        public List<Vector2> Line = [];
        public float[] Bed = [], Wide = [];      // water surface and width, by share of the length (see At)
        public bool[] Pond = [];                  // that share lies in a lake
        public int Parent = -1;
        public Vector2 Join;
        public float Width, Depth, Freedom = 1;

        public float At(float[] by, float share)
        {
            var x = Math.Clamp(share, 0, 1) * (by.Length - 1);
            var i = Math.Min((int)x, by.Length - 2);
            return by[i] + (by[i + 1] - by[i]) * (x - i);
        }

        public bool InPond(float share) => Pond[(int)MathF.Round(Math.Clamp(share, 0, 1) * (Pond.Length - 1))];
    }

    static (IReadOnlyList<ErosionRiver> Rivers, int Cutoffs) Rivers(Grid g, ErosionSettings s, float years, float riverArea, float[] heights, int res, Vector3 size, float[] deposit, CancellationToken cancel)
    {
        var half = new Vector2(size.X, size.Z) / 2;
        var cell = MathF.Max(size.X, size.Z) / (res - 1);
        var streams = Trace(g, s, riverArea, half, cell);
        var plain = new float[res * res];
        Array.Fill(plain, float.MaxValue);
        var oxbows = new List<(List<Vector2> Loop, float Level, float Width, float Depth)>();
        var cutoffs = 0;
        var random = new NoiseSource(s.Seed + 101);
        var done = new List<(List<Vector2> Line, float[] Surface, bool[] Pond)>();

        for (var index = 0; index < streams.Count; index++)
        {
            cancel.ThrowIfCancellationRequested();
            var stream = streams[index];
            var step = MathF.Max(stream.Width * .8f, cell * 1.5f);
            var line = Even(stream.Line, step);
            var meander = Math.Clamp(s.Meander, 0, 2);
            var rounds = meander > 0 ? Math.Clamp((int)(years / 110), 0, 280) : 0;
            var original = stream.Line;

            // The other rivers are in the way: this one may not wander into them.
            var others = new Taken(MathF.Max(40, stream.Width * 3));
            for (var j = 0; j < streams.Count; j++)
                if (j != index) others.Add(j < done.Count ? done[j].Line : Even(streams[j].Line, step), streams[j].Width);
            // Nor out into the sea.
            bool Sea(Vector2 p) => Bilinear(heights, res, (p.X / size.X + .5f) * (res - 1), (p.Y / size.Z + .5f) * (res - 1)) < g.Sea - .6f;
            bool Blocked(Vector2 from, Vector2 to) =>
                Sea(to) || others.Near(to, stream.Width) is var after && after < 0 && after < others.Near(from, stream.Width);

            // A nudge off the straight: bends grow from small irregularities.
            if (rounds > 0)
            {
                var along = 0f;
                for (var i = 1; i < line.Count - 1; i++)
                {
                    along += Vector2.Distance(line[i - 1], line[i]);
                    var share = i / (float)(line.Count - 1);
                    var flat = Flatness(stream, share, Length(line));
                    var to = line[i] + Left(line, i) * random.Perlin(along / (stream.Width * 7 + 20), index * 3.7f, 0) * stream.Width * 1.6f * flat * Math.Min(1, meander);
                    if (!Blocked(line[i], to)) line[i] = to;
                }
            }

            for (var round = 0; round < rounds; round++)
            {
                line = Migrate(line, stream, step, meander, heights, res, size, Blocked);
                cutoffs += CutOff(line, stream, step, oxbows);
                line = Even(line, step);
                if (round % 6 == 0) Plane(plain, line, stream, res, size);
            }

            // A tributary still has to arrive at the river it feeds, wherever that now runs: it joins where it first reaches it.
            if (stream.Parent >= 0)
            {
                var parent = done[stream.Parent];
                var meet = line.Count - 1;
                for (var i = 4; i < line.Count; i++)
                    if (Vector2.Distance(line[i], parent.Line[Nearest(parent.Line, line[i])]) < streams[stream.Parent].Width + step) { meet = i; break; }
                line.RemoveRange(meet + 1, line.Count - meet - 1);
                var miss = parent.Line[Nearest(parent.Line, line[^1])] - line[^1];
                var reach = Math.Min(line.Count - 1, 8);
                for (var i = line.Count - reach; i < line.Count; i++)
                {
                    var t = (i - (line.Count - reach) + 1) / (float)reach;
                    line[i] += miss * (t * t * (3 - 2 * t));
                }
                line = Even(line, step);
            }
            if (rounds > 0) Plane(plain, line, stream, res, size);

            // The water's surface along the finished path: the same fall, spread over the longer way, never rising.
            var surface = new float[line.Count];
            var pond = new bool[line.Count];
            var total = MathF.Max(Length(line), 1);
            var run = 0f;
            for (var i = 0; i < line.Count; i++)
            {
                if (i > 0) run += Vector2.Distance(line[i - 1], line[i]);
                var share = run / total;
                surface[i] = stream.At(stream.Bed, share);
                pond[i] = stream.InPond(share);
                if (i > 0) surface[i] = Math.Min(surface[i], surface[i - 1]);
            }
            if (stream.Parent >= 0)
            {
                var parent = done[stream.Parent];
                var floor = parent.Surface[Nearest(parent.Line, line[^1])];
                for (var i = 0; i < surface.Length; i++) surface[i] = Math.Max(surface[i], floor);
                surface[^1] = floor;
            }
            done.Add((line, surface, pond));
        }

        // Flood plains first, then the channels cut into them.
        Spread(plain, heights, deposit, res);

        var rivers = new List<ErosionRiver>();
        var kept = oxbows.OrderByDescending(o => Length(o.Loop)).Take(6).ToList();
        foreach (var o in kept)
        {
            var level = o.Level - o.Depth * .2f;
            var points = Controls(o.Loop, Enumerable.Repeat(level, o.Loop.Count).ToArray(), MathF.Max(o.Width * 1.2f, cell * 2), _ => o.Width * .8f, out var widths);
            Carve(heights, deposit, res, size, points, widths, o.Depth * .7f, null);
            rivers.Add(new ErosionRiver(points, widths, o.Depth * .7f, Oxbow: true));
        }
        for (var index = 0; index < streams.Count; index++)
        {
            var stream = streams[index];
            var (line, surface, pond) = done[index];
            var points = Controls(line, surface, MathF.Max(stream.Width * 1.1f, cell * 2), share => stream.At(stream.Wide, share), out var widths);
            Carve(heights, deposit, res, size, points, widths, stream.Depth, share => pond[(int)(share * (pond.Length - 1))]);
            rivers.Insert(index, new ErosionRiver(points, widths, stream.Depth));
        }
        return (rivers, cutoffs);
    }

    // ---------------------------------------------------------------- finding them

    /// <summary>The main streams (biggest water first, followed up from where it leaves) and the tributaries that feed them, parents before children.</summary>
    static List<Stream> Trace(Grid g, ErosionSettings s, float riverArea, Vector2 half, float cell)
    {
        var n = g.N;
        var donors = new List<int>?[n * n];
        for (var c = 0; c < n * n; c++)
            if (g.Receiver[c] >= 0) (donors[g.Receiver[c]] ??= []).Add(c);
        bool Wet(int c) => g.Under(c);
        var streams = new List<Stream>();
        var owner = new Dictionary<int, int>();
        var open = new PriorityQueue<(int Head, int Join), float>();
        for (var c = 0; c < n * n; c++)
        {
            var r = g.Receiver[c];
            // Where a stream leaves: into the sea, or onto the edge.
            if (!Wet(c) && r >= 0 && (Wet(r) || g.Receiver[r] < 0) && g.Area[c] >= riverArea) open.Enqueue((c, r), -g.Area[c]);
        }
        var margin = 2;
        while (streams.Count < Math.Max(0, s.MaxRivers) && open.TryDequeue(out var next, out _))
        {
            if (owner.ContainsKey(next.Head)) continue;
            var cells = new List<int> { next.Head };
            while (true)
            {
                var best = -1;
                foreach (var d in donors[cells[^1]] ?? [])
                    if (!owner.ContainsKey(d) && g.Area[d] >= riverArea * .5f && !Wet(d) && (best < 0 || g.Area[d] > g.Area[best])) best = d;
                if (best < 0) break;
                cells.Add(best);
            }
            cells.Reverse();
            cells.RemoveAll(c => c % n < margin || c / n < margin || c % n >= n - margin || c / n >= n - margin);
            if (cells.Count < 14) continue;
            var parent = owner.TryGetValue(next.Join, out var p) ? p : -1;
            cells.Add(next.Join);

            var stream = new Stream { Parent = parent };
            var line = cells.Select(c => new Vector2(c % n * g.CellX - half.X, c / n * g.CellZ - half.Y)).ToList();
            for (var pass = 0; pass < 10; pass++)
            {
                var eased = new List<Vector2>(line);
                for (var i = 1; i < line.Count - 1; i++) eased[i] = line[i - 1] * .25f + line[i] * .5f + line[i + 1] * .25f;
                line = eased;
            }
            stream.Line = line;
            stream.Join = line[^1];
            var area = cells.Select(c => g.Area[c]).ToArray();
            area[^1] = area[^2];
            for (var i = 1; i < area.Length; i++) area[i] = Math.Max(area[i], area[i - 1]);
            stream.Wide = area.Select(a => Math.Clamp(.014f * MathF.Sqrt(a), cell * 1.4f, MathF.Max(60, cell * 3))).ToArray();
            stream.Width = stream.Wide.Average();
            stream.Depth = Math.Clamp(.4f + stream.Wide.Max() * .09f, .8f, 3.5f);
            stream.Bed = new float[cells.Count];
            stream.Pond = new bool[cells.Count];
            var level = float.MaxValue;
            for (var i = 0; i < cells.Count; i++)
            {
                var c = cells[i];
                var pond = g.Filled[c] > g.H[c] + .3f;
                stream.Pond[i] = pond;
                // The water sits a little below the ground it runs through (in a hollow, at the lake's own level).
                var here = pond ? g.Filled[c] - .1f : g.H[c] - stream.Depth * .15f;
                if (g.Sea > float.MinValue) here = Math.Max(here, g.Sea);
                level = Math.Min(level, here);
                stream.Bed[i] = level;
            }
            var index = streams.Count;
            streams.Add(stream);
            for (var i = 0; i < cells.Count - 1; i++) owner[cells[i]] = index;
            for (var i = 1; i < cells.Count - 1; i++)
                foreach (var d in donors[cells[i]] ?? [])
                    if (!owner.ContainsKey(d) && g.Area[d] >= riverArea && !Wet(d)) open.Enqueue((d, cells[i]), -g.Area[d]);
        }
        var widest = streams.Count > 0 ? streams.Max(r => r.Width) : 1;
        foreach (var stream in streams) stream.Freedom = Maths.Lerp(.3f, 1, Maths.SmoothStep(.35f, .85f, stream.Width / widest));
        return streams;
    }

    // ---------------------------------------------------------------- meandering

    /// <summary>How free a river is to wander at a share of its length: all on flat ground, not at all where it falls steeply or crosses a lake.</summary>
    static float Flatness(Stream stream, float share, float length)
    {
        if (stream.InPond(share)) return 0;
        var window = Math.Max(.04f, 40 / MathF.Max(length, 40));
        float a = Math.Max(0, share - window), b = Math.Min(1, share + window);
        var slope = (stream.At(stream.Bed, a) - stream.At(stream.Bed, b)) / MathF.Max((b - a) * length, 1);
        return 1 - Maths.SmoothStep(.01f, .06f, slope) * .94f;
    }

    static Vector2 Left(List<Vector2> line, int i)
    {
        var way = line[Math.Min(i + 1, line.Count - 1)] - line[Math.Max(i - 1, 0)];
        return way.LengthSquared() < 1e-8f ? Vector2.Zero : Vector2.Normalize(new Vector2(-way.Y, way.X));
    }

    /// <summary>One round of banks moving: outer banks of bends wear away, driven by the bend here and those just upstream (Howard and Knutson).</summary>
    static List<Vector2> Migrate(List<Vector2> line, Stream stream, float step, float meander, float[] heights, int res, Vector3 size, Func<Vector2, Vector2, bool> blocked)
    {
        var count = line.Count;
        if (count < 8) return line;
        var bend = new float[count];
        for (var i = 1; i < count - 1; i++)
        {
            var a = line[i] - line[i - 1];
            var b = line[i + 1] - line[i];
            var turn = MathF.Atan2(a.X * b.Y - a.Y * b.X, Vector2.Dot(a, b));
            bend[i] = Math.Clamp(turn / step * stream.Width, -.7f, .7f);   // width over radius, signed
        }
        var reach = Math.Max(stream.Width * 1.5f, step * 1.5f);
        var decay = MathF.Exp(-step / reach);
        var total = MathF.Max(Length(line), 1);
        var moved = new List<Vector2>(line);
        float carried = 0, weights = 0, run = 0;
        for (var i = 1; i < count - 1; i++)
        {
            run += Vector2.Distance(line[i - 1], line[i]);
            var upstream = weights > 0 ? carried / weights : bend[i];
            var rate = -bend[i] + 2.5f * upstream;
            carried = (carried + bend[i]) * decay;
            weights = (weights + 1) * decay;
            var share = run / total;
            // Held at the source and the mouth.
            var ends = Maths.SmoothStep(0, 6 * step, Math.Min(run, total - run));
            // Small streams and upper reaches are held more by their banks than the big water lower down.
            var free = Flatness(stream, share, total) * ends * Math.Min(1.5f, meander) * stream.Freedom * (.35f + .65f * share);
            if (free <= 0) continue;
            var to = line[i] - Left(line, i) * (Math.Clamp(rate, -.6f, .6f) * step * .28f * free);
            if (MathF.Abs(to.X) > size.X / 2 - 2 * step || MathF.Abs(to.Y) > size.Z / 2 - 2 * step) continue;
            // High valley sides slow the bank down.
            var high = Bilinear(heights, res, (to.X / size.X + .5f) * (res - 1), (to.Y / size.Z + .5f) * (res - 1)) - stream.At(stream.Bed, share) - 2;
            to = Vector2.Lerp(line[i], to, 1 / (1 + MathF.Max(0, high) / 12));
            if (!blocked(line[i], to)) moved[i] = to;
        }
        var smooth = new List<Vector2>(moved);
        for (var i = 1; i < count - 1; i++) smooth[i] = moved[i] * .86f + (moved[i - 1] + moved[i + 1]) * .07f;
        return smooth;
    }

    /// <summary>Where two parts of the river have worn through to each other it takes the short way, leaving the loop behind.</summary>
    static int CutOff(List<Vector2> line, Stream stream, float step, List<(List<Vector2>, float, float, float)> oxbows)
    {
        var close = MathF.Max(stream.Width * 1.15f, step * 1.3f);
        var gap = (int)MathF.Ceiling(close * 2.5f / step) + 2;
        var cuts = 0;
        var total = MathF.Max(Length(line), 1);
        var run = 0f;
        for (var i = 1; i < line.Count - gap; i++)
        {
            run += Vector2.Distance(line[i - 1], line[i]);
            for (var j = Math.Min(line.Count - 2, i + 90); j >= i + gap; j--)
            {
                if (Vector2.DistanceSquared(line[i], line[j]) > close * close) continue;
                var loop = line.GetRange(i, j - i + 1);
                if (loop.Count >= gap + 2) oxbows.Add((loop.GetRange(1, loop.Count - 2), stream.At(stream.Bed, run / total), stream.Width, stream.Depth));
                line.RemoveRange(i + 1, j - i - 1);
                cuts++;
                break;
            }
        }
        return cuts;
    }

    /// <summary>Where the other rivers run, looked up by square.</summary>
    sealed class Taken(float square)
    {
        readonly Dictionary<(int, int), List<(Vector2 At, float Width)>> _squares = [];

        (int, int) Of(Vector2 p) => ((int)MathF.Floor(p.X / square), (int)MathF.Floor(p.Y / square));

        public void Add(List<Vector2> line, float width)
        {
            foreach (var p in line)
            {
                if (!_squares.TryGetValue(Of(p), out var list)) _squares[Of(p)] = list = [];
                list.Add((p, width));
            }
        }

        /// <summary>The gap left between a river this wide at a point and the nearest other one (negative: too close; large if none is near).</summary>
        public float Near(Vector2 p, float width)
        {
            var (x, y) = Of(p);
            var gap = float.MaxValue;
            for (var dy = -1; dy <= 1; dy++)
                for (var dx = -1; dx <= 1; dx++)
                    if (_squares.TryGetValue((x + dx, y + dy), out var list))
                        foreach (var (at, wide) in list) gap = Math.Min(gap, Vector2.Distance(p, at) - (width + wide) * 1.2f);
            return gap;
        }
    }

    // ---------------------------------------------------------------- the ground under them

    /// <summary>Marks the ground the river has swept over with the level of its flood plain there.</summary>
    static void Plane(float[] plain, List<Vector2> line, Stream stream, int res, Vector3 size)
    {
        var total = MathF.Max(Length(line), 1);
        var run = 0f;
        for (var i = 1; i < line.Count - 1; i++)
        {
            run += Vector2.Distance(line[i - 1], line[i]);
            var share = run / total;
            if (Flatness(stream, share, total) < .5f) continue;
            var level = stream.At(stream.Bed, share) + .3f;
            Disc(res, size, line[i], stream.At(stream.Wide, share) * 1.4f, (k, _) => plain[k] = Math.Min(plain[k], level));
        }
    }

    /// <summary>Levels the swept ground into a flood plain: higher ground is worn down, old channels and hollows are partly filled.</summary>
    static void Spread(float[] plain, float[] heights, float[] deposit, int res)
    {
        var weight = new float[res * res];
        var level = new float[res * res];
        for (var i = 0; i < plain.Length; i++)
            if (plain[i] < float.MaxValue) (weight[i], level[i]) = (1, plain[i]);
        // A soft edge, so the plain runs into the valley sides.
        var soft = new Field2D(res, res, weight).Blur(3).Data;
        var carried = new Field2D(res, res, level.Select((v, i) => v * weight[i]).ToArray()).Blur(3).Data;
        for (var i = 0; i < heights.Length; i++)
        {
            if (soft[i] <= .01f) continue;
            var target = plain[i] < float.MaxValue ? plain[i] : carried[i] / soft[i];
            var t = plain[i] < float.MaxValue ? Math.Max(.7f, soft[i]) : soft[i];
            var above = heights[i] - target;
            // Only a little way down: a meander belt does not take a mountain with it.
            var change = above > 0 ? -Math.Min(above, 12) * t : -above * .6f * t;
            if (change > 0) deposit[i] += change;
            heights[i] += change;
        }
    }

    /// <summary>Cuts a channel along the spline through the control points: a bowl for the bed, banks that rise away from it.</summary>
    static void Carve(float[] heights, float[] deposit, int res, Vector3 size, Vector3[] points, float[] widths, float depth, Func<float, bool>? pond)
    {
        var cell = MathF.Max(size.X, size.Z) / (res - 1);
        var spline = new Spline { Points = [.. points] };
        var length = 0f;
        for (var i = 1; i < points.Length; i++) length += Vector3.Distance(points[i - 1], points[i]);
        var steps = Math.Clamp((int)(length / (cell * .5f)) + 2, 8, 20_000);
        var best = new Dictionary<int, (float Distance, float Surface, float Half, bool Pond)>();
        for (var k = 0; k <= steps; k++)
        {
            var share = k / (float)steps;
            var p = spline.EvaluateLocal(share);
            var along = share * (widths.Length - 1);
            var w = widths[Math.Min((int)along, widths.Length - 2)] / 2;
            var inPond = pond?.Invoke(share) ?? false;
            Disc(res, size, new Vector2(p.X, p.Z), w + cell * 4, (i, d) =>
            {
                if (!best.TryGetValue(i, out var b) || d - w < b.Distance - b.Half) best[i] = (d, p.Y, w, inPond);
            });
        }
        foreach (var (i, b) in best)
        {
            var h = heights[i];
            float target;
            if (b.Distance <= b.Half)
            {
                var a = b.Distance / b.Half;
                target = Math.Min(h, b.Surface - depth * (1 - a * a * .8f));
            }
            else
            {
                var beyond = b.Distance - b.Half;
                // Cut back to a gentle bank, and where the ground falls short of the water, a low levee holds it in.
                target = Math.Min(h, b.Surface + .35f + beyond * .45f);
                if (beyond < cell * 1.5f && !b.Pond) target = Math.Max(target, b.Surface + .2f);
            }
            if (target < h) deposit[i] = Math.Max(0, deposit[i] - (h - target));
            heights[i] = Math.Max(0, target);
        }
    }

    // ---------------------------------------------------------------- lines

    static void Disc(int res, Vector3 size, Vector2 at, float radius, Action<int, float> each)
    {
        float cx = size.X / (res - 1), cz = size.Z / (res - 1);
        int x0 = Math.Max(1, (int)MathF.Floor((at.X - radius + size.X / 2) / cx)), x1 = Math.Min(res - 2, (int)MathF.Ceiling((at.X + radius + size.X / 2) / cx));
        int z0 = Math.Max(1, (int)MathF.Floor((at.Y - radius + size.Z / 2) / cz)), z1 = Math.Min(res - 2, (int)MathF.Ceiling((at.Y + radius + size.Z / 2) / cz));
        for (var z = z0; z <= z1; z++)
            for (var x = x0; x <= x1; x++)
            {
                var d = Vector2.Distance(new Vector2(x * cx - size.X / 2, z * cz - size.Z / 2), at);
                if (d <= radius) each(z * res + x, d);
            }
    }

    static float Length(List<Vector2> line)
    {
        var total = 0f;
        for (var i = 1; i < line.Count; i++) total += Vector2.Distance(line[i - 1], line[i]);
        return total;
    }

    static int Nearest(List<Vector2> line, Vector2 to)
    {
        var best = 0;
        for (var i = 1; i < line.Count; i++)
            if (Vector2.DistanceSquared(line[i], to) < Vector2.DistanceSquared(line[best], to)) best = i;
        return best;
    }

    /// <summary>The same path with its points an equal distance apart (the ends kept).</summary>
    static List<Vector2> Even(List<Vector2> line, float apart)
    {
        var total = Length(line);
        var count = Math.Clamp((int)MathF.Round(total / apart), 2, 4000);
        var result = new List<Vector2>(count + 1) { line[0] };
        var segment = 0;
        var before = 0f;
        for (var i = 1; i < count; i++)
        {
            var d = total * i / count;
            while (segment < line.Count - 2 && before + Vector2.Distance(line[segment], line[segment + 1]) < d)
            {
                before += Vector2.Distance(line[segment], line[segment + 1]);
                segment++;
            }
            var span = Vector2.Distance(line[segment], line[segment + 1]);
            result.Add(Vector2.Lerp(line[segment], line[segment + 1], span > 1e-6f ? Math.Clamp((d - before) / span, 0, 1) : 0));
        }
        result.Add(line[^1]);
        return result;
    }

    /// <summary>Control points for a spline along a path: a few widths apart, with the surface and width at each.</summary>
    static Vector3[] Controls(List<Vector2> line, float[] surface, float apart, Func<float, float> width, out float[] widths)
    {
        var total = MathF.Max(Length(line), 1);
        var every = MathF.Max(apart, total / 400);
        var points = new List<Vector3>();
        var wide = new List<float>();
        float run = 0, last = float.MinValue;
        for (var i = 0; i < line.Count; i++)
        {
            if (i > 0) run += Vector2.Distance(line[i - 1], line[i]);
            if (i != 0 && i != line.Count - 1 && run - last < every) continue;
            last = run;
            points.Add(new Vector3(line[i].X, surface[i], line[i].Y));
            wide.Add(width(run / total));
        }
        widths = [.. wide];
        return [.. points];
    }
}
