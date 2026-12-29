using System.Numerics;

namespace Geewiz;

/// <summary>What <see cref="LandscapeEvolution"/> does to a terrain over the years. Rates are real-world ones, scaled by these (1 is typical).</summary>
public sealed class ErosionSettings
{
    public int Seed { get; set; } = 1;

    /// <summary>How long the land is left to the weather, in years.</summary>
    public float Years { get; set; } = 20_000;

    /// <summary>How rainy it is. More water makes more and bigger rivers.</summary>
    public float Rain { get; set; } = 1;

    /// <summary>Rain infiltrating the shallow aquifer, relative to typical soil.</summary>
    public float Recharge { get; set; } = 1;

    /// <summary>How soft the rock is: how fast running water cuts it.</summary>
    public float Softness { get; set; } = 1;

    /// <summary>How fast the land rises, in millimetres a year (the map's edge stays where it is).</summary>
    public float Uplift { get; set; }

    /// <summary>How fast soil creeps down hillsides, rounding the ridges.</summary>
    public float Creep { get; set; } = 1;

    /// <summary>The steepest a slope can stand before it collapses, degrees.</summary>
    public float Talus { get; set; } = 38;

    /// <summary>How readily rivers drop what they carry (floodplains, fans, deltas). 0 carries everything off the map.</summary>
    public float Deposition { get; set; } = 1;

    /// <summary>How much big rivers undercut their valley sides, widening the valley floor.</summary>
    public float Widening { get; set; } = 1;

    /// <summary>Maximum fraction of lateral scour resisted by established bank vegetation.</summary>
    public float RootProtection { get; set; } = .55f;

    /// <summary>How much rivers swing about on gentle ground (0 none).</summary>
    public float Meander { get; set; } = 1;

    /// <summary>The sea's surface in metres above the terrain's base; below zero is no sea.</summary>
    public float SeaLevel { get; set; } = -1;

    /// <summary>How much land has to drain through a point before it is a river, in hectares.</summary>
    public float RiverHectares { get; set; } = 6;

    /// <summary>0 disables final channel carving and river objects. 1 preserves the catchment and width calibration.</summary>
    public float RiverProminence { get; set; } = 1;

    /// <summary>Signed fraction of marine export available for longshore transport. Positive is right facing downstream.</summary>
    public float CoastalDrift { get; set; } = .55f;

    /// <summary>The most rivers (main streams and tributaries) that are laid on the map.</summary>
    public int MaxRivers { get; set; } = 12;

    /// <summary>Grid points a side the erosion is worked out on; a finer terrain keeps its own detail on top.</summary>
    public int Resolution { get; set; } = 513;

    public ErosionSettings Clone() => (ErosionSettings)MemberwiseClone();
}

/// <summary>
/// One river the erosion left: its path in the terrain's own space (x and z from the middle, y the water's surface above the base), downstream,
/// never rising. <see cref="Oxbow"/> marks a loop a meander cut off, holding still water.
/// </summary>
/// <summary>
/// A river the years made: its path, water width at each point, mean depth, and for channels (not oxbows) the depth, bankfull
/// discharge in m³/s and braiding (0..1) at each point.
/// </summary>
public sealed record ErosionRiver(IReadOnlyList<Vector3> Points, IReadOnlyList<float> Widths, float Depth, bool Oxbow = false,
    IReadOnlyList<float>? Depths = null, IReadOnlyList<float>? Discharge = null, IReadOnlyList<float>? Braiding = null);

/// <summary>
/// Statistics of the river network to check against real rivers: the hydraulic geometry exponent b in w ∝ Q^b (about 0.5;
/// Leopold and Maddock 1953), length-weighted sinuosity (path over straight distance; 1.5 and more for meandering rivers),
/// local width variation (standard deviation of width about its running mean along the river) and the share of channel
/// length that braids. Measured on the channels the floods shape, as the published figures are; everyday water sits lower and unevenly in them.
/// </summary>
public readonly record struct RiverMetrics(float WidthExponent, float Sinuosity, float WidthVariation, float BraidedShare, int Channels)
{
    public static RiverMetrics Measure(IEnumerable<ErosionRiver> rivers)
    {
        double sx = 0, sy = 0, sxx = 0, sxy = 0; int m = 0;
        double sinuous = 0, sinuousWeight = 0, variation = 0, braided = 0, length = 0;
        int channels = 0, varied = 0;
        foreach (var r in rivers)
        {
            if (r.Oxbow || r.Discharge is not { } q || r.Points.Count < 8) continue;
            channels++;
            int count = r.Points.Count, from = count / 10;
            var along = new float[count];
            for (int i = 1; i < count; i++) along[i] = along[i - 1] + Vector2.Distance(new(r.Points[i].X, r.Points[i].Z), new(r.Points[i - 1].X, r.Points[i - 1].Z));
            for (int i = from; i < count; i++)
            {
                if (q[i] <= 0 || r.Widths[i] <= 0) continue;
                double x = Math.Log(q[i]), y = Math.Log(r.Widths[i]);
                sx += x; sy += y; sxx += x * x; sxy += x * y; m++;
            }
            float straight = Vector2.Distance(new(r.Points[0].X, r.Points[0].Z), new(r.Points[^1].X, r.Points[^1].Z));
            if (straight > 1) { sinuous += along[^1] / straight * along[^1]; sinuousWeight += along[^1]; }
            double sq = 0; int k = 0;
            for (int i = from; i < count; i++)
            {
                float sum = 0; int c = 0;
                for (int j = Math.Max(from, i - 5); j <= Math.Min(count - 1, i + 5); j++) { sum += r.Widths[j]; c++; }
                double ratio = r.Widths[i] / Math.Max(1e-3, sum / c) - 1;
                sq += ratio * ratio; k++;
            }
            if (k > 0) { variation += Math.Sqrt(sq / k); varied++; }
            if (r.Braiding is { } braid)
                for (int i = 1; i < count; i++)
                {
                    float d = along[i] - along[i - 1];
                    length += d;
                    if (braid[i] > .5f) braided += d;
                }
        }
        double slope = m > 2 && m * sxx - sx * sx > 1e-9 ? (m * sxy - sx * sy) / (m * sxx - sx * sx) : 0;
        return new((float)slope, sinuousWeight > 0 ? (float)(sinuous / sinuousWeight) : 1, varied > 0 ? (float)(variation / varied) : 0,
            length > 0 ? (float)(braided / length) : 0, channels);
    }
}

/// <summary>What the years did: the new ground (metres, <see cref="Resolution"/> squared), the rivers in it and the soil balance.</summary>
public sealed class ErosionResult
{
    public RiparianMap? Banks { get; internal set; }
    public required int Resolution { get; init; }
    public required Vector3 Size { get; init; }
    public required float[] Heights { get; init; }
    /// <summary>How much loose material lies on each point, metres: floodplains, fans and deltas.</summary>
    public required float[] Deposit { get; init; }
    /// <summary>Rain-weighted ground draining through each point, square metres.</summary>
    public required float[] Drainage { get; init; }
    public required IReadOnlyList<ErosionRiver> Rivers { get; init; }
    /// <summary>Soil volumes in cubic metres: cut from rock and soil, laid down again, and carried off the map. <see cref="Uplifted"/> is what rose.</summary>
    public double Eroded { get; init; }
    public double Deposited { get; init; }
    public double Exported { get; init; }
    /// <summary>Part of Deposited laid down by coastal drift, cubic metres before later erosion.</summary>
    public double CoastalDeposit { get; init; }
    public float SeaLevel { get; init; } = -1;
    public RiverMetrics RiverStats { get; init; }
    public double Uplifted { get; init; }
    /// <summary>Meander loops cut off.</summary>
    public int Cutoffs { get; init; }
    public int Steps { get; init; }
}

/// <summary>
/// Erodes land that already exists over a number of years. Each step: rain runs downhill (hollows fill and spill), the water through each point cuts it
/// (the stream-power law, solved implicitly so long steps stay stable), what was cut is carried downstream and dropped where the water slows (flood plains,
/// fans, deltas and lake beds), big rivers undercut their valley sides, soil creeps and slopes too steep to stand collapse. Then the rivers found on the
/// finished land swing into meanders (migration driven by bend curvature, after Howard and Knutson), cutting off loops, planing a flood plain and carving
/// their channels, so each river lies in the bed it made. Deterministic for a seed; plain data, so run it on a background job.
/// </summary>
public static partial class LandscapeEvolution
{
    const float K = 2.5e-4f;            // stream-power coefficient, per year (area exponent .5, slope exponent 1)
    const float Transport = .03f;       // transport capacity per year, per unit drainage area and slope
    const float Diffusivity = .02f;     // hillslope creep, square metres a year
    const int MostSteps = 300;

    static readonly (int X, int Y)[] Around = [(1, 0), (-1, 0), (0, 1), (0, -1), (1, 1), (-1, 1), (1, -1), (-1, -1)];

    /// <summary>The state of one run on the working grid.</summary>
    sealed class Grid
    {
        public int N;
        public float CellX, CellZ, CellArea, Sea;
        public float[] H = [], Filled = [], Next = [], Area = [], Load = [], Deposit = [];
        public int[] Receiver = [], Order = [];
        // Thickness by fraction. Silt is the balance. Erosion removes a representative mixture.
        public float[] Gravel = [], Sand = [], IncomingGrade = [];
        public void Lay(int i, float depth, float gravel, float sand)
        {
            Deposit[i] += depth;
            Gravel[i] += gravel * depth;
            Sand[i] += sand * depth;
        }

        public void Strip(int i, float depth)
        {
            if (Deposit[i] <= 0) return;
            float left = Math.Max(0, Deposit[i] - depth);
            float keep = left / Deposit[i];
            Gravel[i] *= keep;
            Sand[i] *= keep;
            Deposit[i] = left;
        }

        public float[] RecentFlow = [], Roots = [];
        public bool HasFlowHistory;
        public float[] Far = [];                     // distance to each of the eight neighbours
        public bool[] Closed = [], Wet = [];          // wet: under a lake or the sea at the start of the step
        public double Eroded, Deposited, Exported, CoastalDeposit;
        public int Seed;

        /// <summary>Open sea: below its surface and reached from the map's edge. A hollow or a channel worn down inland is not.</summary>
        public bool Under(int i) => Marine[i];
        public bool[] Marine = [];

        public bool Edge(int i) => i % N == 0 || i % N == N - 1 || i < N || i >= N * (N - 1);
        public float Distance(int a, int b) => MathF.Sqrt(MathF.Pow((a % N - b % N) * CellX, 2) + MathF.Pow((a / N - b / N) * CellZ, 2));
    }

    /// <summary>
    /// Runs the years over <paramref name="heights"/> (metres, row by row, <paramref name="resolution"/> a side; not changed) of a terrain
    /// <paramref name="size"/> metres. <paramref name="progress"/> gets 0..1 and a step name; cancelling throws <see cref="OperationCanceledException"/>.
    /// </summary>
    public static ErosionResult Run(float[] heights, int resolution, Vector3 size, ErosionSettings settings, Action<float, string>? progress = null, CancellationToken cancel = default)
    {
        if (heights.Length != resolution * resolution) throw new ArgumentException("The heights don't match the resolution.", nameof(heights));
        var s = settings;
        var n = Math.Min(Math.Clamp(s.Resolution, 33, 2049), resolution);
        var coarse = Resample(heights, resolution, n);
        var g = new Grid
        {
            N = n, CellX = size.X / (n - 1), CellZ = size.Z / (n - 1), Sea = s.SeaLevel >= 0 ? s.SeaLevel : float.MinValue, Seed = s.Seed,
            H = (float[])coarse.Clone(), Filled = new float[n * n], Next = new float[n * n], Area = new float[n * n], Load = new float[n * n],
            Gravel = new float[n * n], Sand = new float[n * n], IncomingGrade = new float[n * n], Roots = new float[n * n], RecentFlow = new float[n * n], Deposit = new float[n * n], Receiver = new int[n * n], Order = new int[n * n], Closed = new bool[n * n], Wet = new bool[n * n], Marine = new bool[n * n],
        };
        g.CellArea = g.CellX * g.CellZ;
        g.Far = Around.Select(a => MathF.Sqrt(a.X * a.X * g.CellX * g.CellX + a.Y * a.Y * g.CellZ * g.CellZ)).ToArray();

        // A few centimetres of roughness: on perfectly smooth ground streams would have nothing to choose between.
        var noise = new NoiseSource(s.Seed);
        for (var i = 0; i < g.H.Length; i++)
            if (!g.Edge(i)) g.H[i] += noise.Perlin(i % n * g.CellX / 23f, i / n * g.CellZ / 23f, 3) * .25f;

        // Rain is patchy, so the same land drains a little differently under a different seed.
        var rain = new float[n * n];
        Jobs.ParallelFor(0, n, y =>
        {
            for (var x = 0; x < n; x++) rain[y * n + x] = MathF.Max(0, s.Rain) * (1 + .35f * noise.Fbm(x * g.CellX / 900f + 11, y * g.CellZ / 900f + 5, 29, 3));
        });

        var years = Math.Clamp(s.Years, 0, 1_000_000);
        var steps = years <= 0 ? 0 : Math.Clamp((int)MathF.Ceiling(years / 250), 4, MostSteps);
        var dt = steps > 0 ? years / steps : 0;
        var uplifted = 0.0;
        var talus = MathF.Tan(Math.Clamp(s.Talus, 5, 85) * MathF.PI / 180) * (g.CellX + g.CellZ) / 2;
        var prominence = Math.Clamp(s.RiverProminence, .25f, 2);
        var riverArea = MathF.Max(s.RiverHectares, .1f) * 10_000 / (prominence * prominence);
        for (var step = 0; step < steps; step++)
        {
            cancel.ThrowIfCancellationRequested();
            progress?.Invoke(.85f * step / steps, $"Year {step * dt:N0} of {years:N0}");
            var rise = s.Uplift * .001f * dt;
            if (rise != 0)
                for (var i = 0; i < g.H.Length; i++)
                    if (!g.Edge(i)) { g.H[i] += rise; uplifted += rise * g.CellArea; }
            DrainEdges(g);
            Route(g);
            Accumulate(g, rain);
            Incise(g, s, dt, riverArea);
            if (s.RootProtection > 0 && s.Widening > 0) GrowRoots(g, s, dt, riverArea);
            Carry(g, s, dt, riverArea);
            Creep(g, s.Creep * Diffusivity * dt);
            Collapse(g, talus, 6);
        }
        if (steps > 0) Collapse(g, talus, 250);
        DrainEdges(g);
        Route(g);
        Accumulate(g, rain);

        // The change is put back on the full terrain, so its own fine detail stays.
        progress?.Invoke(.86f, "Finding the rivers");
        var change = new float[n * n];
        for (var i = 0; i < change.Length; i++) change[i] = g.H[i] - coarse[i];
        var full = Resample(change, n, resolution);
        for (var i = 0; i < full.Length; i++) full[i] += heights[i];
        var deposit = Resample(g.Deposit, n, resolution);
        var drainage = Resample(g.Area, n, resolution);

        progress?.Invoke(.9f, "Meandering the rivers");
        var (rivers, cutoffs, channels) = Rivers(g, s, years, riverArea, full, resolution, size, deposit, cancel);
        progress?.Invoke(.97f, "Mapping freshwater habitat");
        var result = new ErosionResult
        {
            Resolution = resolution, Size = size, Heights = full, Deposit = deposit, Drainage = drainage, Rivers = rivers, Cutoffs = cutoffs, Steps = steps,
            Eroded = g.Eroded, Deposited = g.Deposited, Exported = g.Exported, CoastalDeposit = g.CoastalDeposit, SeaLevel = s.SeaLevel, Uplifted = uplifted,
            RiverStats = channels,
        };
        int side = Math.Min(1025, resolution);
        result.Banks = Banks(result, cancel, Resample(g.Gravel, n, side), Resample(g.Sand, n, side),
            Resample(g.Deposit, n, side), Resample(rain, n, side), s.Recharge, s.Seed);
        progress?.Invoke(1, "Done");
        return result;
    }

    // ---------------------------------------------------------------- where the water goes

    /// <summary>The map's edge is where water leaves: each edge point is kept just below the ground inside it.</summary>
    static void DrainEdges(Grid g)
    {
        var n = g.N;
        void Lower(int edge, int inland)
        {
            var to = g.H[inland] - .02f;
            if (g.H[edge] <= to) return;
            g.Exported += (g.H[edge] - to) * (double)g.CellArea;
            g.H[edge] = to;
        }
        for (var k = 1; k < n - 1; k++)
        {
            Lower(k, n + k);
            Lower((n - 1) * n + k, (n - 2) * n + k);
            Lower(k * n, k * n + 1);
            Lower(k * n + n - 1, k * n + n - 2);
        }
    }

    /// <summary>
    /// Priority flood from the edge and the sea (Barnes and others), so hollows fill to their lip; then each point drains to its steepest way down on that
    /// surface, with a fixed random lean per neighbour so streams don't run in the grid's eight straight directions.
    /// </summary>
    static void Route(Grid g)
    {
        var n = g.N;
        FindSea(g);
        Array.Clear(g.Closed);
        var open = new PriorityQueue<int, float>(n * 8);
        var pits = new Queue<int>();
        for (var i = 0; i < n * n; i++)
            if (g.Edge(i) || g.Under(i)) { g.Closed[i] = true; g.Receiver[i] = -1; g.Filled[i] = g.Under(i) ? g.Sea : g.H[i]; open.Enqueue(i, g.Filled[i]); }
        var count = 0;
        while (open.Count > 0 || pits.Count > 0)
        {
            var c = pits.Count > 0 ? pits.Dequeue() : open.Dequeue();
            g.Order[count++] = c;
            int cx = c % n, cy = c / n;
            foreach (var (dx, dy) in Around)
            {
                int x = cx + dx, y = cy + dy;
                if (x < 0 || y < 0 || x >= n || y >= n) continue;
                var i = y * n + x;
                if (g.Closed[i]) continue;
                g.Closed[i] = true;
                g.Receiver[i] = c;
                if (g.H[i] <= g.Filled[c]) { g.Filled[i] = g.Filled[c] + .001f; pits.Enqueue(i); }
                else { g.Filled[i] = g.H[i]; open.Enqueue(i, g.Filled[i]); }
            }
        }
        Jobs.ParallelFor(1, n - 1, y =>
        {
            for (var x = 1; x < n - 1; x++)
            {
                var c = y * n + x;
                if (g.Receiver[c] < 0) continue;
                var best = 0f;
                for (var k = 0; k < 8; k++)
                {
                    var i = (y + Around[k].Y) * n + x + Around[k].X;
                    var fall = (g.Filled[c] - g.Filled[i]) / g.Far[k];
                    if (fall <= 0) continue;
                    fall *= .6f + .8f * Hashing.Unit(Hashing.Mix((uint)(c * 8 + k) ^ (uint)(g.Seed * 7919)));
                    if (fall > best) (best, g.Receiver[c]) = (fall, i);
                }
            }
        });
        Sort(g);
    }

    static void FindSea(Grid g)
    {
        var n = g.N;
        Array.Clear(g.Marine);
        var open = new Stack<int>();
        void Offer(int i)
        {
            if (g.Marine[i] || g.H[i] > g.Sea - .1f) return;
            g.Marine[i] = true;
            open.Push(i);
        }
        for (var i = 0; i < n * n; i++)
            if (g.Edge(i)) Offer(i);
        while (open.TryPop(out var c))
            foreach (var (dx, dy) in Around)
            {
                int x = c % n + dx, y = c / n + dy;
                if (x >= 0 && y >= 0 && x < n && y < n) Offer(y * n + x);
            }
    }

    /// <summary>
    /// The order the passes walk in, every point after the one it drains to. Worked out from the drainage links themselves: the flood's own order is only nearly
    /// level on flats, and a point out of turn would lose all the water gathered above it.
    /// </summary>
    static void Sort(Grid g)
    {
        var waiting = new int[g.Receiver.Length];           // how many points still drain into each
        foreach (var r in g.Receiver)
            if (r >= 0) waiting[r]++;
        var ready = new Stack<int>();
        for (var i = 0; i < waiting.Length; i++)
            if (waiting[i] == 0) ready.Push(i);
        var at = g.Order.Length;                            // filled from the back: sources end up last
        while (ready.TryPop(out var c))
        {
            g.Order[--at] = c;
            var r = g.Receiver[c];
            if (r >= 0 && --waiting[r] == 0) ready.Push(r);
        }
        // Sources popped first sit at the back, so a walk from the front meets receivers first.
    }

    static void Accumulate(Grid g, float[] rain)
    {
        for (var i = 0; i < g.Area.Length; i++) g.Area[i] = rain[i] * g.CellArea;
        for (var k = g.Order.Length - 1; k >= 0; k--)
        {
            var c = g.Order[k];
            if (g.Receiver[c] >= 0) g.Area[g.Receiver[c]] += g.Area[c];
        }
        // Remember repeated drainage separately from instantaneous discharge. Never
        // send historical water or sediment through today's receiver network.
        if (!g.HasFlowHistory) Array.Copy(g.Area, g.RecentFlow, g.Area.Length);
        else for (int i = 0; i < g.Area.Length; i++)
            g.RecentFlow[i] += .25f * (g.Area[i] - g.RecentFlow[i]);
        g.HasFlowHistory = true;
    }

    // ---------------------------------------------------------------- cutting

    /// <summary>Rivers cut: implicit stream power, receivers before the points that drain to them, so any step length is stable. Nothing is cut under water.</summary>
    static void Incise(Grid g, ErosionSettings s, float dt, float riverArea)
    {
        Array.Copy(g.H, g.Next, g.H.Length);
        Array.Clear(g.Load);
        var head = riverArea * .03f;   // below this much drainage there is no channel, only hillside
        for (var i = 0; i < g.Wet.Length; i++) g.Wet[i] = g.Filled[i] > g.H[i] + .05f || g.Under(i);
        foreach (var c in g.Order)
        {
            var r = g.Receiver[c];
            if (r < 0 || g.Edge(c) || g.Wet[c]) continue;
            var below = Math.Max(g.Next[r], g.Sea);
            if (g.H[c] <= below) continue;
            var factor = K * Math.Max(0, s.Softness) * MathF.Sqrt(Math.Max(0, g.Area[c] - head)) * dt / g.Distance(c, r);
            var value = (g.H[c] + factor * below) / (1 + factor);
            var cut = g.H[c] - value;
            g.Next[c] = value;
            // Loose material goes first; the rest is new rock broken off.
            g.Strip(c, cut);
            g.Load[c] = cut * g.CellArea;
            g.Eroded += cut * (double)g.CellArea;
        }
        (g.H, g.Next) = (g.Next, g.H);
    }

    // ---------------------------------------------------------------- carrying and dropping

    /// <summary>
    /// The cut material goes downstream (sources first). Water can carry so much, set by its flow and how steeply it runs; the rest settles on the bed and
    /// the low ground beside it. Reaching a lake or the sea, it spreads out from there and fills the water, building deltas. Big rivers also undercut their sides.
    /// </summary>
    static void Carry(Grid g, ErosionSettings s, float dt, float riverArea)
    {
        var n = g.N;
        var seen = new Dictionary<int, bool>();
        var spread = new PriorityQueue<int, float>();
        Array.Clear(g.IncomingGrade);
        for (var k = g.Order.Length - 1; k >= 0; k--)
        {
            var c = g.Order[k];
            var r = g.Receiver[c];
            var load = g.Load[c];
            if (g.Wet[c])
            {
                if (load > 0 && s.Deposition > 0)
                {
                    // The sea takes most of what reaches it away along the coast; a lake keeps the lot.
                    var away = g.Under(c) ? load * .65f : 0;
                    // A steep stream drops its gravel as soon as it meets standing water (a Gilbert delta).
                    var coarse = .75f * Competence(g.IncomingGrade[c] / load, g.Area[c], riverArea);
                    load = Fill(g, c, load - away, seen, spread, coarse) + away;
                }
            }
            else if (r >= 0 && !g.Edge(c))
            {
                var area = g.Area[c];
                if (s.Widening > 0 && area > riverArea) load += Undercut(g, c, r, K * s.Softness * MathF.Sqrt(area) * dt * .004f * s.Widening);
                var slope = Math.Max(0, g.H[c] - Math.Max(g.H[r], g.Sea)) / g.Distance(c, r);
                var capacity = Transport * area * slope * dt / Math.Max(s.Deposition, 1e-3f);
                // At a sudden flattening the outgoing slope is nearly zero, yet a
                // steep tributary can still deliver gravel. Merge grades by load.
                if (load > 0)
                {
                    float incoming = g.IncomingGrade[c] / load;
                    if (load > capacity && s.Deposition > 0)
                        load -= Settle(g, c, (load - capacity) * .6f, area, riverArea, Grade(slope, incoming));
                    g.IncomingGrade[r] += load * Passed(slope, incoming);
                }
            }
            // Divert only the mobile share of the sediment reaching open water. Keep the
            // incoming direction here, before the marine cell combines several discharges.
            if (r >= 0 && !g.Under(c) && g.Under(r) && g.Area[c] >= riverArea &&
                s.Deposition > 0 && s.CoastalDrift != 0 && load > 0)
            {
                float budget = load * .65f * Math.Min(1, Math.Abs(s.CoastalDrift)) * Math.Min(1, s.Deposition);
                load -= Drift(g, c, r, budget, Math.Sign(s.CoastalDrift));
            }
            if (r >= 0) g.Load[r] += load;
            else g.Exported += load;
        }
    }

    /// <summary>0..1: how coarse a grain the flow can still move, from gradient and discharge (stream power).</summary>
    internal static float Competence(float slope, float area, float riverArea) =>
        Maths.SmoothStep(.001f, .03f, slope * MathF.Sqrt(Math.Clamp(area / riverArea, .1f, 12)));

    /// <summary>The grade that sorts a deposit: the steeper of the local slope and what the load arrived with.</summary>
    internal static float Grade(float slope, float incoming) => Math.Max(slope, incoming);

    /// <summary>The grade a load carries on downstream: mostly the local slope, some memory of upstream.</summary>
    internal static float Passed(float slope, float incoming) => .55f * slope + .45f * incoming;

    /// <summary>Raises the bed and the low ground around it. Returns the volume used.</summary>
    static float Settle(Grid g, int c, float volume, float area, float riverArea, float slope)
    {
        // Channel competence rises with gradient and discharge. Coarse grains
        // drop near the bed while fine sediment travels farther over the banks.
        float energy = Competence(slope, area, riverArea);
        var n = g.N;
        var used = 0f;
        var level = g.H[c];
        var reach = area > riverArea ? Math.Min(1 + (int)MathF.Sqrt(area / riverArea / 2), 6) : 1;
        int cx = c % n, cy = c / n;
        // Overbank: low ground near the channel fills up towards the water's level first, which is what makes valley floors flat.
        for (var ring = 1; ring <= reach && used < volume; ring++)
            for (var dy = -ring; dy <= ring; dy++)
                for (var dx = -ring; dx <= ring; dx++)
                {
                    if (Math.Max(Math.Abs(dx), Math.Abs(dy)) != ring) continue;
                    int x = cx + dx, y = cy + dy;
                    if (x < 1 || y < 1 || x >= n - 1 || y >= n - 1) continue;
                    var i = y * n + x;
                    var room = level + .15f - g.H[i];
                    if (room <= 0) continue;
                    var raise = Math.Min(Math.Min(room * .5f, 2), (volume - used) / g.CellArea);
                    if (raise <= 0) continue;
                    g.H[i] += raise;
                    float coarse = (.12f + .7f * energy) / (ring * ring);
                    g.Lay(i, raise, coarse, (1 - coarse) * (.72f / ring));
                    used += raise * g.CellArea;
                }
        // Then the bed itself, never so high that it dams what flows into it.
        var upstream = float.MaxValue;
        foreach (var (dx, dy) in Around)
        {
            var i = (cy + dy) * n + cx + dx;
            if (g.Receiver[i] == c) upstream = Math.Min(upstream, g.H[i]);
        }
        if (upstream < float.MaxValue && used < volume)
        {
            var raise = Math.Min(Math.Max(0, (upstream - level) * .5f), (volume - used) / g.CellArea);
            g.H[c] += raise;
            float coarse = .25f + .65f * energy;
            g.Lay(c, raise, coarse, .8f * (1 - coarse));
            used += raise * g.CellArea;
        }
        g.Deposited += used;
        return used;
    }

    // A nearshore bar grows from one bank. Estimate the beach tangent from the
    // marine mask so an oblique river does not send the deposit out to deep water.
    static float Drift(Grid g, int from, int mouth, float budget, int sign)
    {
        int n = g.N, x = mouth % n, z = mouth / n;
        Vector2 Point(int c) => new(c % n * g.CellX, c / n * g.CellZ);
        var jet = Vector2.Normalize(Point(mouth) - Point(from));
        var normal = Vector2.Zero;
        for (int j = -2; j <= 2; j++)
            for (int i = -2; i <= 2; i++)
                if ((uint)(x+i) < n && (uint)(z+j) < n && g.Under((z+j)*n+x+i))
                    normal += new Vector2(i / g.CellX, j / g.CellZ);
        if (normal.LengthSquared() < 1e-10f) normal = jet;
        normal = Vector2.Normalize(normal);
        var along = sign * new Vector2(-normal.Y, normal.X);
        float cell = Math.Max(g.CellX, g.CellZ);
        float radius = Math.Clamp(.008f * MathF.Sqrt(g.Area[from]), cell, 4 * cell);
        float used = 0;
        // The plume initially follows the jet, turns along shore and hooks back
        // toward the beach. Deposit proximally first, with a submerged tip.
        for (int step = 0; step < 14 && used < budget; step++)
        {
            float t = step / 13f;
            var offset = along * (1.6f * radius + step * cell)
                + normal * (.5f + 2.5f * t * (1 - t) - t * t) * radius;
            int i = x + (int)MathF.Round(offset.X / g.CellX);
            int j = z + (int)MathF.Round(offset.Y / g.CellZ);
            if (i <= 0 || j <= 0 || i >= n-1 || j >= n-1) break;
            int c = j*n+i;
            if (!g.Under(c) && g.Deposit[c] <= 0) break;
            if (g.H[c] < g.Sea - 5 || g.Area[c] > g.Area[from] * .25f) break;
            float room = g.Sea + .65f - 1.2f*t*t - g.H[c];
            if (room <= 0) continue;
            float raise = Math.Min(Math.Min(room, .45f), (budget - used) / g.CellArea);
            g.H[c] += raise;
            g.Lay(c, raise, .03f, .93f); // wave-sorted beach
            used += raise * g.CellArea;
        }
        g.Deposited += used;
        g.CoastalDeposit += used;
        return used;
    }

    /// <summary>Load arriving in a lake or the sea settles outwards from where it arrived, filling nearest first to just under the surface. Returns what is left.</summary>
    static float Fill(Grid g, int start, float volume, Dictionary<int, bool> seen, PriorityQueue<int, float> open, float coarse = 0)
    {
        var n = g.N;
        seen.Clear();
        open.Clear();
        open.Enqueue(start, 0);
        seen[start] = true;
        int sx = start % n, sy = start / n;
        var looked = 0;
        while (volume > 0 && looked++ < 600 && open.TryDequeue(out var c, out _))
        {
            var surface = Math.Max(g.Filled[c], g.Sea);
            // Waves and currents keep the sea floor off the mouth from building right up to the surface.
            var room = surface - (g.Under(c) ? 1.5f : .1f) - g.H[c];
            if (room > 0 && g.Wet[c] && !g.Edge(c))
            {
                var raise = Math.Min(Math.Min(room, 3), volume / g.CellArea);
                g.H[c] += raise;
                // Gravel at the mouth, fading over a few cells; suspended fines settle in lakes.
                int ox = c % n - sx, oy = c / n - sy;
                float gravel = Math.Max(.02f, coarse * MathF.Exp(-MathF.Sqrt(ox * ox + oy * oy) / 3));
                g.Lay(c, raise, gravel, (1 - gravel) * (g.Under(c) ? .72f : .13f));
                volume -= raise * g.CellArea;
                g.Deposited += raise * (double)g.CellArea;
            }
            foreach (var (dx, dy) in Around)
            {
                int x = c % n + dx, y = c / n + dy;
                if (x < 1 || y < 1 || x >= n - 1 || y >= n - 1) continue;
                var i = y * n + x;
                if (!g.Wet[i] || !seen.TryAdd(i, true)) continue;
                open.Enqueue(i, (x - sx) * (x - sx) + (y - sy) * (y - sy));
            }
        }
        return volume;
    }

    // Fraction of soil held by perennial roots. Repeated floods strip it, and a newly
    // abandoned bank takes time to recover. No individual trees are needed during erosion.
    static void GrowRoots(Grid g, ErosionSettings s, float dt, float riverArea)
    {
        float response = 1 - MathF.Exp(-dt / 35);
        for (int i = 0; i < g.H.Length; i++)
        {
            g.Roots[i] *= 1 - response;
            if (g.Wet[i] || g.Area[i] >= riverArea) g.Roots[i] = 0;
        }
        for (int c = 0; c < g.H.Length; c++)
        {
            if (g.Edge(c) || g.Under(c) || g.RecentFlow[c] < riverArea) continue;
            int r = g.Receiver[c];
            if (r < 0) continue;
            int offset = (r % g.N - c % g.N) * g.N - (r / g.N - c / g.N);
            for (int side = -1; side <= 1; side += 2)
            {
                int i = c + offset * side;
                if (g.Wet[i] || g.Area[i] >= riverArea) continue;
                float rise = g.H[i] - g.H[c];
                if (rise <= 0) continue;
                float suitable = (1 - Maths.SmoothStep(1, 5, rise)) * (.6f + .4f * Math.Min(1, g.Deposit[i]));
                g.Roots[i] = Math.Min(Math.Clamp(s.RootProtection, 0, 1), g.Roots[i] + response * suitable * s.RootProtection);
            }
        }
    }

    /// <summary>The river wears at the feet of the slopes beside it. Returns the volume brought down.</summary>
    static float Undercut(Grid g, int c, int r, float rate)
    {
        var n = g.N;
        var volume = 0f;
        int cx = c % n, cy = c / n, fx = r % n - cx, fy = r / n - cy;
        // The two cells square to the flow.
        for (var side = -1; side <= 1; side += 2)
        {
            int x = cx - fy * side, y = cy + fx * side;
            if (x < 1 || y < 1 || x >= n - 1 || y >= n - 1) continue;
            var i = y * n + x;
            var above = g.H[i] - g.H[c];
            if (above <= .3f) continue;
            var cut = Math.Min(above * .5f, rate * Math.Min(above, 20)) * (1 - g.Roots[i]);
            g.H[i] -= cut;
            g.Strip(i, cut);
            volume += cut * g.CellArea;
        }
        g.Eroded += volume;
        return volume;
    }

    // ---------------------------------------------------------------- hillsides

    /// <summary>Soil creeps downhill: what leaves one point arrives at its neighbour.</summary>
    static void Creep(Grid g, float amount)
    {
        if (amount <= 0) return;
        var n = g.N;
        var cell = Math.Min(g.CellX, g.CellZ);
        var rounds = Math.Clamp((int)MathF.Ceiling(amount / (cell * cell) / .2f), 1, 8);
        var share = Math.Min(amount / (cell * cell) / rounds, .2f);
        for (var round = 0; round < rounds; round++)
        {
            var source = g.H;
            var target = g.Next;
            Array.Copy(source, target, source.Length);
            Jobs.ParallelFor(1, n - 1, y =>
            {
                for (var x = 1; x < n - 1; x++)
                {
                    var i = y * n + x;
                    var sum = 0f;
                    // Only between inner points, so nothing is made or lost at the edge.
                    if (x > 1) sum += source[i - 1] - source[i];
                    if (x < n - 2) sum += source[i + 1] - source[i];
                    if (y > 1) sum += source[i - n] - source[i];
                    if (y < n - 2) sum += source[i + n] - source[i];
                    target[i] = source[i] + share * sum;
                }
            });
            (g.H, g.Next) = (target, source);
        }
    }

    /// <summary>Slopes steeper than the rock can stand slide down to their neighbours.</summary>
    static void Collapse(Grid g, float talus, int passes) => new Field2D(g.N, g.N, g.H).ThermalErode(passes, talus, .4f).Data.CopyTo(g.H, 0);

    // ---------------------------------------------------------------- grids

    internal static float[] Resample(float[] source, int from, int to)
    {
        if (from == to) return (float[])source.Clone();
        var result = new float[to * to];
        Jobs.ParallelFor(0, to, y =>
        {
            for (var x = 0; x < to; x++) result[y * to + x] = Bilinear(source, from, x / (float)(to - 1) * (from - 1), y / (float)(to - 1) * (from - 1));
        });
        return result;
    }

    internal static float Bilinear(float[] h, int n, float x, float y)
    {
        x = Math.Clamp(x, 0, n - 1);
        y = Math.Clamp(y, 0, n - 1);
        int ix = Math.Min((int)x, n - 2), iy = Math.Min((int)y, n - 2);
        float ax = x - ix, ay = y - iy;
        var i = iy * n + ix;
        return (h[i] * (1 - ax) + h[i + 1] * ax) * (1 - ay) + (h[i + n] * (1 - ax) + h[i + n + 1] * ax) * ay;
    }
}
