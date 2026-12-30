using System.Numerics;

namespace Geewiz;

public static partial class LandscapeEvolution
{
    /// <summary>One stream while it is being shaped: its path in metres from the terrain's middle, downstream, and how it was before it moved.</summary>
    sealed class Stream
    {
        public List<Vector2> Line = [];
        public float[] Bed = [], Wide = [];      // water surface and width, by share of the length (see At)
        public float[] Flow = [], Slope = [], Braid = [], Deep = [];   // discharge (rain-weighted m²), bed slope, braiding 0..1, depth
        public bool[] Pond = [];                  // that share lies in a lake
        public int Parent = -1, Outlet = -1;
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

    static (IReadOnlyList<ErosionRiver> Rivers, int Cutoffs, RiverMetrics Channels) Rivers(Grid g, ErosionSettings s, float years, float riverArea, float[] heights, int res, Vector3 size, float[] deposit, CancellationToken cancel)
    {
        if (s.RiverProminence <= 0 || s.MaxRivers <= 0) return ([], 0, RiverMetrics.Measure([]));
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
            var points = Controls(o.Loop, Enumerable.Repeat(level, o.Loop.Count).ToArray(), MathF.Max(o.Width * 1.2f, cell * 2), share => o.Width * (.12f + .68f * Maths.SmoothStep(0, .18f, Math.Min(share, 1 - share))), out var widths);
            Carve(heights, deposit, res, size, points, widths, [.. widths.Select(_ => o.Depth * .7f)], null, g.Sea);
            rivers.Add(new ErosionRiver(points, widths, o.Depth * .7f, Oxbow: true));
        }
        var channels = new List<(ErosionRiver River, bool[] Pond)>();
        for (var index = 0; index < streams.Count; index++)
        {
            var stream = streams[index];
            var (line, surface, pond) = done[index];
            Shape(line, stream, s.Seed * 31 + index, cell, out var wideAt, out var deepAt);
            // Control points close enough to hold the pool and riffle rhythm: several to each one.
            var apart = Math.Max(cell * 1.5f, stream.Wide.Min() * 1.2f);
            var points = Controls(line, surface, apart, (i, _) => wideAt[i], (i, _) => deepAt[i], out var widths, out var depths);
            // Springs emerge gradually instead of starting with a rectangular cap.
            for (int i = 0; i < widths.Length; i++)
                widths[i] *= .2f + .8f * Maths.SmoothStep(0, 2, i);
            Carve(heights, deposit, res, size, points, widths, depths, share => pond[(int)(share * (pond.Length - 1))], g.Sea);
            float Along(int i) => i / (float)Math.Max(1, points.Length - 1);
            channels.Add((new ErosionRiver(points, widths, depths.Average(), Depths: depths,
                Discharge: [.. Enumerable.Range(0, points.Length).Select(i => Bankfull(stream.At(stream.Flow, Along(i))))],
                Braiding: [.. Enumerable.Range(0, points.Length).Select(i => stream.At(stream.Braid, Along(i)))]),
                [.. Enumerable.Range(0, points.Length).Select(i => pond[(int)(Along(i) * (pond.Length - 1))])]));
        }
        // Do this last. A later bank, plain or oxbow must not dam an earlier outlet.
        foreach (var stream in streams)
            if (stream.Outlet >= 0) OpenMouth(g, stream, heights, deposit, res, size);
        // Only now is the ground final: let each river find its own level in it, parents before the tributaries that join them.
        var staged = new List<ErosionRiver>();
        for (int index = 0; index < channels.Count; index++)
        {
            float? floor = streams[index].Parent >= 0 && streams[index].Parent < staged.Count
                ? Level(staged[streams[index].Parent], channels[index].River.Points[^1]) : null;
            staged.Add(Stage(channels[index].River, channels[index].Pond, heights, res, size, g.Sea, floor));
        }
        rivers.InsertRange(0, staged);
        return (rivers, cutoffs, RiverMetrics.Measure(channels.Select(c => c.River)));
    }

    /// <summary>The water level of a river at the point of it nearest to a place.</summary>
    static float Level(ErosionRiver river, Vector3 at)
    {
        int best = 0;
        for (int i = 1; i < river.Points.Count; i++)
            if (Vector2.DistanceSquared(new(river.Points[i].X, river.Points[i].Z), new(at.X, at.Z)) <
                Vector2.DistanceSquared(new(river.Points[best].X, river.Points[best].Z), new(at.X, at.Z))) best = i;
        return river.Points[best].Y;
    }

    // ---------------------------------------------------------------- the water in its channel

    /// <summary>Everyday flow as a share of bankfull: the channel is shaped by floods, the water usually sits lower in it.</summary>
    internal const float Everyday = .4f;

    /// <summary>
    /// Manning's roughness: 0.035 for a clean natural channel (Chow 1959), rising on steep, rough mountain streams after Jarrett (1984),
    /// n = 0.39 S^0.38 R^-0.16.
    /// </summary>
    internal static float Roughness(float slope, float radius) =>
        Math.Clamp(Math.Max(.035f, .39f * MathF.Pow(Math.Max(slope, 1e-5f), .38f) * MathF.Pow(Math.Max(radius, .05f), -.16f)), .03f, .12f);

    /// <summary>
    /// Discharge (m³/s) through a cross-section of ground (heights every <paramref name="step"/> metres) with water at a level, by
    /// Manning's equation Q = A R^(2/3) S^(1/2) / n, counting only the water connected to the lowest point near the middle.
    /// Returns the wet extent too, as offsets from the middle.
    /// </summary>
    internal static float Carry(float[] ground, float step, int thalweg, float level, float slope, out float left, out float right)
    {
        int a = thalweg, b = thalweg;
        while (a > 0 && ground[a - 1] < level) a--;
        while (b < ground.Length - 1 && ground[b + 1] < level) b++;
        float area = 0, wetted = 0;
        for (int i = a; i <= b; i++)
        {
            area += (level - ground[i]) * step;
            if (i > a) wetted += MathF.Sqrt(step * step + (ground[i] - ground[i - 1]) * (ground[i] - ground[i - 1]));
        }
        // The banks: from the last wet sample to where the surface meets the ground.
        float Edge(int wet, int dry) => dry < 0 || dry >= ground.Length ? 0 : step * (level - ground[wet]) / Math.Max(1e-4f, ground[dry] - ground[wet]);
        float ea = Edge(a, a - 1), eb = Edge(b, b + 1);
        wetted += ea + eb + 1e-3f;
        area += (level - ground[a]) * ea * .5f + (level - ground[b]) * eb * .5f;
        int middle = ground.Length / 2;
        left = (a - middle) * step - ea;
        right = (b - middle) * step + eb;
        if (ground[thalweg] >= level) return 0;
        float radius = area / wetted;
        return area * MathF.Pow(radius, 2f / 3) * MathF.Sqrt(Math.Max(slope, 1e-5f)) / Roughness(slope, radius);
    }

    /// <summary>The level at which a cross-section carries a discharge (bisection on <see cref="Carry"/>, which only grows with the level).</summary>
    internal static float Normal(float[] ground, float step, int thalweg, float discharge, float slope)
    {
        float low = ground[thalweg], high = low + 12;
        for (int k = 0; k < 32; k++)
        {
            float mid = (low + high) * .5f;
            if (Carry(ground, step, thalweg, mid, slope, out _, out _) < discharge) low = mid; else high = mid;
        }
        return (low + high) * .5f;
    }

    /// <summary>
    /// Lets the everyday flow find its own level in the carved channel: at each point, the normal depth by Manning's equation across the
    /// actual ground, never rising downstream, never below the sea or the river it joins. The width is wherever that level meets the
    /// ground, and the path moves to the middle of the water.
    /// </summary>
    static ErosionRiver Stage(ErosionRiver river, bool[] pond, float[] heights, int res, Vector3 size, float sea, float? floor)
    {
        int count = river.Points.Count;
        if (river.Discharge is not { } bankfull || count < 2) return river;
        float cell = Math.Max(size.X, size.Z) / (res - 1);
        float Ground(Vector2 p) => Bilinear(heights, res, (p.X / size.X + .5f) * (res - 1), (p.Y / size.Z + .5f) * (res - 1));
        var along = new float[count];
        for (int i = 1; i < count; i++) along[i] = along[i - 1] + Vector2.Distance(new(river.Points[i].X, river.Points[i].Z), new(river.Points[i - 1].X, river.Points[i - 1].Z));
        var sections = new float[count][];
        var thalwegs = new int[count];
        var across = new Vector2[count];
        var steps = new float[count];
        var level = new float[count];
        for (int i = 0; i < count; i++)
        {
            var p = new Vector2(river.Points[i].X, river.Points[i].Z);
            var prev = river.Points[Math.Max(0, i - 1)];
            var next = river.Points[Math.Min(count - 1, i + 1)];
            var way = new Vector2(next.X - prev.X, next.Z - prev.Z);
            across[i] = way.LengthSquared() > 1e-8f ? Vector2.Normalize(new Vector2(-way.Y, way.X)) : Vector2.UnitX;
            float reach = Math.Max(river.Widths[i] * 1.5f, cell * 3);
            float step = steps[i] = Math.Clamp(Math.Min(cell / 3, reach / 24), .1f, 1.5f);
            int half = (int)MathF.Ceiling(reach / step);
            var section = sections[i] = new float[2 * half + 1];
            for (int k = 0; k < section.Length; k++) section[k] = Ground(p + across[i] * ((k - half) * step));
            // The deepest point near the middle: where the water gathers first.
            int near = Math.Max(1, (int)MathF.Ceiling(Math.Max(river.Widths[i] * .5f, cell) / step)), thalweg = half;
            for (int k = Math.Max(0, half - near); k <= Math.Min(section.Length - 1, half + near); k++)
                if (section[k] < section[thalweg]) thalweg = k;
            thalwegs[i] = thalweg;
            // The water's slope over a few widths, from the bed the bake laid down.
            int a = i, b = i;
            while (a > 0 && along[i] - along[a] < river.Widths[i] * 3) a--;
            while (b < count - 1 && along[b] - along[i] < river.Widths[i] * 3) b++;
            float slope = Math.Max(1e-4f, (river.Points[a].Y - river.Points[b].Y) / Math.Max(1, along[b] - along[a]));
            level[i] = pond[i] ? river.Points[i].Y : Normal(section, step, thalweg, bankfull[i] * Everyday, slope);
        }
        // A water surface is smooth over a few widths: average the normal depths (not the levels, which fall downstream).
        var depth = new float[count];
        for (int i = 0; i < count; i++) depth[i] = level[i] - sections[i][thalwegs[i]];
        for (int i = 0; i < count; i++)
        {
            if (pond[i]) continue;
            float sum = 0, weight = 0;
            for (int j = i - 1; j >= 0 && along[i] - along[j] < river.Widths[i] * 2; j--) { sum += depth[j]; weight++; }
            for (int j = i; j < count && along[j] - along[i] < river.Widths[i] * 2; j++) { sum += depth[j]; weight++; }
            level[i] = sections[i][thalwegs[i]] + sum / weight;
        }
        // Water does not run uphill, and stands no lower than what it flows into.
        float bottom = Math.Max(floor ?? float.MinValue, sea > float.MinValue ? sea : float.MinValue);
        for (int i = 0; i < count; i++)
        {
            if (bottom > float.MinValue) level[i] = Math.Max(level[i], bottom);
            if (i > 0) level[i] = Math.Min(level[i], level[i - 1]);
        }
        // A rise in the bed doesn't leave a river dry: it stands a little deeper behind it (from the mouth up), and wears down what is left (below).
        var wanted = new float[count];
        for (int i = 0; i < count; i++) wanted[i] = Math.Max(.1f, depth[i]);
        for (int i = count - 2; i >= 0; i--)
            if (!pond[i] && level[i] < level[i + 1]) level[i] = Math.Min(level[i + 1], level[i] + wanted[i] * .4f);
        for (int i = 1; i < count; i++) level[i] = Math.Min(level[i], level[i - 1]);
        bool worn = false;
        for (int i = 0; i < count; i++)
        {
            if (pond[i] || level[i] - sections[i][thalwegs[i]] >= wanted[i] * .7f) continue;
            // (what is nearest the middle goes down to the bed: the grid has no finer points. Away from that the sides rise so that the water is as wide as it should be.)
            float half = Math.Max(.5f, river.Widths[i] * .4f), held = Math.Max(0, cell * .71f - half), surface = level[i], bed = wanted[i];
            var middle = new Vector2(river.Points[i].X, river.Points[i].Z);
            Disc(res, size, middle, half + held + cell, (k, d) =>
            {
                float share = Math.Max(0, d - held) / half;
                heights[k] = Math.Max(0, Math.Min(heights[k], surface - bed * (1 - share * share)));
            }, margin: 0);
            worn = true;
        }
        if (worn)
            for (int i = 0; i < count; i++)
            {
                var section = sections[i];
                int half = section.Length / 2, near = Math.Max(1, (int)MathF.Ceiling(Math.Max(river.Widths[i] * .5f, cell) / steps[i]));
                var p = new Vector2(river.Points[i].X, river.Points[i].Z);
                for (int k = 0; k < section.Length; k++) section[k] = Ground(p + across[i] * ((k - half) * steps[i]));
                thalwegs[i] = half;
                for (int k = Math.Max(0, half - near); k <= Math.Min(section.Length - 1, half + near); k++) if (section[k] < section[thalwegs[i]]) thalwegs[i] = k;
            }
        var points = new Vector3[count];
        var widths = new float[count];
        var depths = new float[count];
        var shift = new float[count];
        for (int i = 0; i < count; i++)
        {
            var section = sections[i];
            Carry(section, steps[i], thalwegs[i], level[i], 1e-3f, out float left, out float right);
            bool wet = section[thalwegs[i]] < level[i];
            shift[i] = wet ? (left + right) * .5f : 0;
            widths[i] = wet ? Math.Max(.3f, right - left) : .3f;
            depths[i] = Math.Max(.05f, level[i] - section[thalwegs[i]]);
        }
        // The path follows the middle of the water, eased so it does not zigzag between sections.
        for (int i = 0; i < count; i++)
        {
            float sum = 0; int m = 0;
            for (int j = Math.Max(0, i - 2); j <= Math.Min(count - 1, i + 2); j++) { sum += shift[j]; m++; }
            float move = i == 0 || i == count - 1 ? 0 : sum / m;
            var p = new Vector2(river.Points[i].X, river.Points[i].Z) + across[i] * move;
            points[i] = new Vector3(p.X, level[i], p.Y);
        }
        return river with { Points = points, Widths = widths, Depths = depths, Depth = depths.Average() };
    }

    // Follow the connected marine shallows to deeper water, including around spits.
    // The sea surface supplies the water here. Only lower the bed, never add a levee.
    static void OpenMouth(Grid g, Stream stream, float[] heights, float[] deposit, int res, Vector3 size)
    {
        int start = stream.Outlet, n = g.N;
        var back = new Dictionary<int, int> { [start] = -1 };
        var open = new Queue<int>();
        open.Enqueue(start);
        float depth = Math.Min(2, stream.Depth);
        int end = start;
        while (open.TryDequeue(out int c) && back.Count < 4096)
        {
            if (g.H[c] < g.H[end]) end = c;
            if (g.H[c] < g.Sea - depth || g.Edge(c)) { end = c; break; }
            foreach (var (dx, dz) in Around)
            {
                int x = c % n + dx, z = c / n + dz;
                if ((uint)x >= n || (uint)z >= n) continue;
                int i = z*n+x;
                if (g.Under(i) && back.TryAdd(i, c)) open.Enqueue(i);
            }
        }
        Vector2 Position(int i) => new(i % n * g.CellX - size.X * .5f, i / n * g.CellZ - size.Z * .5f);
        float cell = Math.Max(size.X, size.Z) / (res - 1);
        float radius = Math.Max(cell * 1.6f, stream.Wide[^1] * .55f);
        for (int i = end; i >= 0; i = back[i])
        {
            var a = Position(i);
            var b = back[i] < 0 ? a : Position(back[i]);
            int steps = Math.Max(1, (int)MathF.Ceiling(Vector2.Distance(a, b) / cell * 2));
            for (int k = 0; k < steps; k++)
                Disc(res, size, Vector2.Lerp(a, b, (float)k / steps), radius, (j, d) =>
                {
                    float bed = Math.Max(0, g.Sea - depth * (1 - d*d/(radius*radius)));
                    if (heights[j] <= bed) return;
                    deposit[j] = Math.Max(0, deposit[j] - (heights[j] - bed));
                    heights[j] = bed;
                });
        }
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
        // Prefer established channels at competing headwaters, but never follow an
        // abandoned route or make an old flood wider than the current catchment.
        float Persistent(int c) => .75f * g.Area[c] + .25f * Math.Min(g.Area[c], g.RecentFlow[c]);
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
                    if (!owner.ContainsKey(d) && Persistent(d) >= riverArea * .5f && !Wet(d) && (best < 0 || Persistent(d) > Persistent(best))) best = d;
                if (best < 0) break;
                cells.Add(best);
            }
            cells.Reverse();
            cells.RemoveAll(c => c % n < margin || c / n < margin || c % n >= n - margin || c / n >= n - margin);
            if (cells.Count < 14) continue;
            var parent = owner.TryGetValue(next.Join, out var p) ? p : -1;
            cells.Add(next.Join);

            var stream = new Stream { Parent = parent, Outlet = Wet(next.Join) ? next.Join : -1 };
            var line = cells.Select(c => new Vector2(c % n * g.CellX - half.X, c / n * g.CellZ - half.Y)).ToList();
            for (var pass = 0; pass < 10; pass++)
            {
                var eased = new List<Vector2>(line);
                for (var i = 1; i < line.Count - 1; i++) eased[i] = line[i - 1] * .25f + line[i] * .5f + line[i + 1] * .25f;
                line = eased;
            }
            stream.Line = line;
            stream.Join = line[^1];
            var area = cells.Select(Persistent).ToArray();
            area[^1] = area[^2];
            for (var i = 1; i < area.Length; i++) area[i] = Math.Max(area[i], area[i - 1]);
            stream.Flow = area;
            var scale = MathF.Sqrt(Math.Clamp(s.RiverProminence, .05f, 2));
            // Provisional, by discharge alone, to set the water a little below the ground. Hydraulic geometry follows below.
            stream.Depth = Math.Clamp(.4f + Math.Min(.014f * MathF.Sqrt(area[^1]) * scale, Math.Max(60, cell * 3)) * .09f, .8f, 3.5f);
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
            Geometry(g, stream, cells, scale, cell);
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

    // ---------------------------------------------------------------- hydraulic geometry

    /// <summary>Bankfull discharge in m³/s for a rain-weighted drainage area in m²: a regional curve, Q ∝ A^0.8 (about 1 m³/s per km²).</summary>
    internal static float Bankfull(float area) => MathF.Pow(Math.Max(area, 0) / 1e6f, .8f);

    /// <summary>
    /// Reach-scale width multiplier and braiding (0..1) from the bed slope, alluvial cover and bank roots, relative to the
    /// width discharge alone gives (Leopold and Maddock 1953, w ∝ Q^0.5):
    /// steeper channels are narrower at the same discharge (Finnegan et al. 2005, w ∝ S^-3/16), vegetated banks hold a channel
    /// narrower (Hey and Thorne 1986: 4.33 √Q with grassy banks down to 2.34 √Q under dense trees), and alluvial reaches steeper
    /// than Leopold and Wolman's (1957) threshold, S = 0.012 Q^-0.44, braid into wide, shallow, many-threaded beds.
    /// </summary>
    internal static (float Factor, float Braid) Reach(float slope, float area, float alluvium, float roots)
    {
        float s = Math.Max(slope, 5e-4f);
        float steep = Math.Clamp(MathF.Pow(s / .01f, -3f / 16), .6f, 1.5f);
        float banks = 1 - .46f * Maths.SmoothStep(0, .5f, roots);
        float threshold = .012f * MathF.Pow(Math.Max(Bankfull(area), .05f), -.44f);
        float braid = Math.Clamp(alluvium, 0, 1) * Maths.SmoothStep(.9f, 1.8f, s / threshold) * (1 - .6f * Maths.SmoothStep(0, .5f, roots));
        return (steep * banks * (1 + .8f * braid), braid);
    }

    /// <summary>Width over depth: about 12 for a single-thread alluvial channel, narrower and deeper in steep bedrock, 40 when braided.</summary>
    internal static float Aspect(float slope, float braid) => Maths.Lerp(Maths.Lerp(12, 7, Maths.SmoothStep(.01f, .06f, slope)), 40, braid);

    /// <summary>Width and depth along a traced stream, smoothed over a few cells so reaches change gradually.</summary>
    static void Geometry(Grid g, Stream stream, List<int> cells, float scale, float cell)
    {
        int count = cells.Count, n = g.N;
        float spacing = (g.CellX + g.CellZ) * .5f;
        var wide = new float[count];
        stream.Slope = new float[count];
        stream.Braid = new float[count];
        for (int i = 0; i < count; i++)
        {
            int a = Math.Max(0, i - 4), b = Math.Min(count - 1, i + 4);
            float slope = (stream.Bed[a] - stream.Bed[b]) / Math.Max(spacing, (b - a) * spacing);
            int c = cells[i], x = c % n, z = c / n;
            float roots = 0;
            for (int dz = -1; dz <= 1; dz++)
                for (int dx = -1; dx <= 1; dx++)
                    if ((uint)(x + dx) < n && (uint)(z + dz) < n) roots = Math.Max(roots, g.Roots[(z + dz) * n + x + dx]);
            var (factor, braid) = Reach(slope, stream.Flow[i], Maths.SmoothStep(.05f, .6f, g.Deposit[c]), roots);
            stream.Slope[i] = slope;
            stream.Braid[i] = braid;
            // 14 m at 1 m³/s bankfull (a square kilometre of rain), as the catchment slider was calibrated.
            wide[i] = 14 * MathF.Sqrt(Bankfull(stream.Flow[i])) * scale * factor;
        }
        // A reach changes over several widths, not from one cell to the next.
        float[] Smooth(float[] v, int k)
        {
            var o = new float[v.Length];
            for (int i = 0; i < v.Length; i++)
            {
                float sum = 0; int m = 0;
                for (int j = Math.Max(0, i - k); j <= Math.Min(v.Length - 1, i + k); j++) { sum += v[j]; m++; }
                o[i] = sum / m;
            }
            return o;
        }
        stream.Braid = Smooth(stream.Braid, 3);
        stream.Slope = Smooth(stream.Slope, 3);
        stream.Wide = Smooth(wide, 3).Select(w => Math.Clamp(w, 1.2f, Math.Max(60, cell * 3))).ToArray();
        stream.Deep = new float[count];
        for (int i = 0; i < count; i++)
            stream.Deep[i] = Math.Clamp(stream.Wide[i] / Aspect(stream.Slope[i], stream.Braid[i]), .3f, 4);
        // Meanders grow at the scale of the channel the grid can hold, though the water in it may be narrower.
        stream.Width = stream.Wide.Average(w => Math.Max(w, cell * 1.4f));
    }

    /// <summary>
    /// Width and depth at each point of the finished path. Pools and riffles alternate every five to seven widths (Keller and
    /// Melhorn 1978). Where the river meanders the pools sit at the bend apexes and the riffles at the crossings between them;
    /// a pool is narrower and deeper, a riffle wider and shallower. Braided reaches vary more and run shallow.
    /// </summary>
    static void Shape(List<Vector2> line, Stream stream, int seed, float cell, out float[] wide, out float[] deep)
    {
        int count = line.Count;
        wide = new float[count];
        deep = new float[count];
        var noise = new NoiseSource(seed);
        var bend = new float[count];
        for (int i = 1; i < count - 1; i++)
        {
            var a = line[i] - line[i - 1];
            var b = line[i + 1] - line[i];
            float step = Math.Max(.01f, (a.Length() + b.Length()) * .5f);
            float turn = MathF.Abs(MathF.Atan2(a.X * b.Y - a.Y * b.X, Vector2.Dot(a, b)));
            bend[i] = turn / step;   // curvature, 1/m
        }
        float total = Math.Max(Length(line), 1), run = 0, phase = noise.Perlin(.37f, .11f, 0) * MathF.Tau;
        var pools = new float[count];
        var meander = new float[count];
        for (int i = 0; i < count; i++)
        {
            if (i > 0) run += Vector2.Distance(line[i - 1], line[i]);
            // The rhythm follows the channel the grid holds: a pool shorter than two grid points would only alias.
            float share = run / total, w = Math.Max(stream.At(stream.Wide, share), cell * 1.4f);
            // Width over radius: about 0.1 on a gentle bend, 0.3 and more on a tight one.
            float apex = Maths.SmoothStep(.05f, .3f, bend[i] * w);
            meander[i] = apex;
            if (i > 0) phase += Vector2.Distance(line[i - 1], line[i]) / (w * (6 + noise.Perlin(run / (w * 20), seed * .13f, 1))) * MathF.Tau;
            pools[i] = .5f + .5f * MathF.Cos(phase);
        }
        // How much the reach meanders, over about four widths either side.
        var winding = new float[count];
        for (int i = 0; i < count; i++)
        {
            float sum = 0; int m = 0;
            for (int j = Math.Max(0, i - 6); j <= Math.Min(count - 1, i + 6); j++) { sum += meander[j]; m++; }
            winding[i] = Maths.SmoothStep(.08f, .3f, sum / m);
        }
        run = 0;
        for (int i = 0; i < count; i++)
        {
            if (i > 0) run += Vector2.Distance(line[i - 1], line[i]);
            float share = run / total, w = stream.At(stream.Wide, share), d = stream.At(stream.Deep, share), braid = stream.At(stream.Braid, share);
            float pool = Maths.Lerp(pools[i], meander[i], winding[i]);
            float wobble = noise.Perlin(run / (Math.Max(w, cell * 1.4f) * 4 + 1), seed * .71f, 2) * (.07f + .12f * braid);
            float width = w * (1 + .16f * (.5f - pool)) * (1 + wobble);
            float depth = d * (1 + .5f * (pool - .5f)) * (1 - .3f * wobble);
            // A spring seeps out over its first tens of metres before it is a channel.
            float source = .25f + .75f * Maths.SmoothStep(0, Math.Max(20, w * 6), run);
            width *= source;
            depth *= .5f + .5f * source;
            if (stream.InPond(share)) { width = w; depth = d; }
            wide[i] = Math.Max(1, width);
            deep[i] = Math.Max(.2f, depth);
        }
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
    static void Carve(float[] heights, float[] deposit, int res, Vector3 size, Vector3[] points, float[] widths, float[] depths, Func<float, bool>? pond, float sea)
    {
        var cell = MathF.Max(size.X, size.Z) / (res - 1);
        var spline = new Spline { Points = [.. points] };
        var length = 0f;
        for (var i = 1; i < points.Length; i++) length += Vector3.Distance(points[i - 1], points[i]);
        var steps = Math.Clamp((int)(length / (cell * .5f)) + 2, 8, 20_000);
        var best = new Dictionary<int, (float Distance, float Surface, float Half, bool Pond, float Depth)>();
        for (var k = 0; k <= steps; k++)
        {
            var share = k / (float)steps;
            var p = spline.EvaluateLocal(share);
            var along = share * (widths.Length - 1);
            int segment = Math.Min((int)along, widths.Length - 2);
            // The grid cannot hold a channel narrower than about a cell and a half, though the water in it may be.
            var w = Math.Max(cell * .7f, Maths.Lerp(widths[segment], widths[segment + 1], along - segment) / 2);
            var depth = Maths.Lerp(depths[segment], depths[segment + 1], along - segment);
            var inPond = pond?.Invoke(share) ?? false;
            Disc(res, size, new Vector2(p.X, p.Z), w + cell * 4, (i, d) =>
            {
                if (!best.TryGetValue(i, out var b) || d - w < b.Distance - b.Half) best[i] = (d, p.Y, w, inPond, depth);
            });
        }
        foreach (var (i, b) in best)
        {
            var h = heights[i];
            float target;
            if (b.Distance <= b.Half)
            {
                var a = b.Distance / b.Half;
                target = Math.Min(h, b.Surface - b.Depth * (1 - a * a * .8f));
            }
            else
            {
                var beyond = b.Distance - b.Half;
                // Cut back to a gentle bank, and where the ground falls short of the water, a low levee holds it in.
                target = Math.Min(h, b.Surface + .35f + beyond * .45f);
                if (beyond < cell * 1.5f && !b.Pond && h > sea) target = Math.Max(target, b.Surface + .2f);
            }
            if (target < h) deposit[i] = Math.Max(0, deposit[i] - (h - target));
            heights[i] = Math.Max(0, target);
        }
    }

    // ---------------------------------------------------------------- lines

    static void Disc(int res, Vector3 size, Vector2 at, float radius, Action<int, float> each, int margin = 1)
    {
        float cx = size.X / (res - 1), cz = size.Z / (res - 1);
        int x0 = Math.Max(margin, (int)MathF.Floor((at.X - radius + size.X / 2) / cx)), x1 = Math.Min(res - 1 - margin, (int)MathF.Ceiling((at.X + radius + size.X / 2) / cx));
        int z0 = Math.Max(margin, (int)MathF.Floor((at.Y - radius + size.Z / 2) / cz)), z1 = Math.Min(res - 1 - margin, (int)MathF.Ceiling((at.Y + radius + size.Z / 2) / cz));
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
        => Controls(line, surface, apart, (_, share) => width(share), (_, _) => 0, out widths, out _);

    static Vector3[] Controls(List<Vector2> line, float[] surface, float apart, Func<int, float, float> width, Func<int, float, float> depth, out float[] widths, out float[] depths)
    {
        var total = MathF.Max(Length(line), 1);
        var every = MathF.Max(apart, total / 400);
        var points = new List<Vector3>();
        var wide = new List<float>();
        var deep = new List<float>();
        float run = 0, last = float.MinValue;
        for (var i = 0; i < line.Count; i++)
        {
            if (i > 0) run += Vector2.Distance(line[i - 1], line[i]);
            if (i != 0 && i != line.Count - 1 && run - last < every) continue;
            last = run;
            points.Add(new Vector3(line[i].X, surface[i], line[i].Y));
            wide.Add(width(i, run / total));
            deep.Add(depth(i, run / total));
        }
        widths = [.. wide];
        depths = [.. deep];
        return [.. points];
    }
}
