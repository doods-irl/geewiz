using System.Numerics;

namespace Geewiz.Editor.Builtins;

/// <summary>
/// What a naturalist would note walking a Living Land before planting or painting it: how near water is, where stones that fall from the cliffs come to rest, which way each slope faces, and
/// where animals would walk. Worked out once from the simulation and read by the planting, the paint and the rocks, so they all agree.
/// </summary>
public sealed class LivingLandSite
{
    /// <summary>Cells along a side of the maps here, and of the finer one for trails.</summary>
    public const int Grid = 512, Fine = 1024;

    readonly float _width, _half;
    readonly LivingLandResult _land;
    readonly Field2D _slope, _soil, _wet, _deep, _height, _gravel;

    /// <summary>2 on open running water, falling from 1 to 0 over the twenty metres or so of bank beside it.</summary>
    public float[] Water { get; }

    /// <summary>How near running water is, by the river's own width there: 1 on it and beside it, 0 past its banks (<see cref="Fine"/> cells a side).</summary>
    public float[] Shore { get; }

    /// <summary>Where <see cref="Shore"/> is above 0: how far from the water's edge, in metres (below 0 on the river), and the river's level, in metres above the terrain's base.</summary>
    public float[] Edge { get; }
    public float[] Level { get; }

    /// <summary>Where slack water drops what it carries, on the inside of bends mostly: 1 on a bar of sand and shingle, 0 against a bank the river cuts.</summary>
    public float[] Bar { get; }

    /// <summary>Wet ground, 0 to 1: level, hardly higher than the river or lake beside it, and in stretches rather than everywhere (<see cref="Fine"/> cells a side). Reaches into the shallows.</summary>
    public float[] Marsh { get; }

    /// <summary>How far past the water's edge a river has shaped its banks, in metres.</summary>
    public const float Banks = 18;

    /// <summary>Loose stone lying on slopes, 0 to 1: under cliffs, where the simulation left gravel, and round the blocks that came down.</summary>
    public float[] Scree { get; }

    /// <summary>Trodden ground, 0 to 1 (<see cref="Fine"/> cells a side).</summary>
    public float[] Trail { get; }

    /// <summary>The trails as lines, in the terrain's own space.</summary>
    public IReadOnlyList<IReadOnlyList<Vector2>> Trails { get; }

    public LivingLandSite(LivingLandResult land, int seed, bool trails = true, float marshes = 1)
    {
        _land = land;
        var map = land.Map;
        (_width, _half) = (map.Size.X, map.Size.X / 2);
        (_slope, _soil, _wet, _deep, _height, _gravel) = (map.Mask(TerrainMask.Slope), map.Mask(TerrainMask.SoilDepth), map.Mask(TerrainMask.Wetness), map.Mask(TerrainMask.Water), map.Mask(TerrainMask.Height), map.Mask(TerrainMask.Gravel));
        Water = Rivers();
        (Shore, Edge, Level, Bar) = Shores(seed);
        if (land.Water is { } water) Waterline(water);
        Marsh = Marshes(seed, marshes);
        Scree = Falls();
        Trails = trails ? Walk(seed) : [];
        Trail = Tread();
    }

    static float Read(Field2D field, float u, float v) => field.Data[Math.Clamp((int)(v * (field.Height - 1) + .5f), 0, field.Height - 1) * field.Width + Math.Clamp((int)(u * (field.Width - 1) + .5f), 0, field.Width - 1)];

    public float Slope(float x, float z) => Read(_slope, (x + _half) / _width, (z + _half) / _width);
    public float Soil(float x, float z) => Read(_soil, (x + _half) / _width, (z + _half) / _width);
    /// <summary>How much of what shows is gravel, 0 to 1.</summary>
    public float Gravel(float x, float z) => Read(_gravel, (x + _half) / _width, (z + _half) / _width);
    public float Wet(float x, float z) => Read(_wet, (x + _half) / _width, (z + _half) / _width);
    public float Deep(float x, float z) => Read(_deep, (x + _half) / _width, (z + _half) / _width);

    /// <summary>Metres above the terrain's base.</summary>
    public float Height(float x, float z) => Smoothly(_height.Data, _height.Width, x, z) * _land.Map.Size.Y;

    /// <summary>How far a slope is turned away from the sun, 0 to 1 (north faces, which stay damp).</summary>
    public float Shaded(float x, float z)
    {
        var step = _width / Grid;
        float dx = Height(x + step, z) - Height(x - step, z), dz = Height(x, z + step) - Height(x, z - step);
        var steep = MathF.Sqrt(dx * dx + dz * dz) / (2 * step);
        return steep < .05f ? .4f : Math.Clamp(.5f + .5f * dz / (steep * 2 * step), 0, 1) * Maths.SmoothStep(.05f, .4f, steep) + .4f * (1 - Maths.SmoothStep(.05f, .4f, steep));
    }

    /// <summary>One of the square maps here at a place, blended between cells.</summary>
    public float Smoothly(float[] field, int n, float x, float z)
    {
        float gx = Math.Clamp((x + _half) / _width * n - .5f, 0, n - 1.001f), gz = Math.Clamp((z + _half) / _width * n - .5f, 0, n - 1.001f);
        int x0 = (int)gx, z0 = (int)gz;
        float fx = gx - x0, fz = gz - z0;
        return (field[z0 * n + x0] * (1 - fx) + field[z0 * n + x0 + 1] * fx) * (1 - fz) + (field[(z0 + 1) * n + x0] * (1 - fx) + field[(z0 + 1) * n + x0 + 1] * fx) * fz;
    }

    float[] Rivers()
    {
        var water = new float[Grid * Grid];
        foreach (var river in _land.Rivers)
            for (var k = 1; k < river.Points.Count; k++)
            {
                var steps = Math.Max(1, (int)(Vector3.Distance(river.Points[k - 1], river.Points[k]) / _width * Grid * 2));
                for (var q = 0; q < steps; q++)
                {
                    var p = Vector3.Lerp(river.Points[k - 1], river.Points[k], q / (float)steps);
                    float gx = (p.X + _half) / _width * Grid, gz = (p.Z + _half) / _width * Grid, wide = river.Widths[k] * .5f / _width * Grid;
                    var reach = (int)MathF.Ceiling(wide + 5);
                    for (var z = Math.Max(0, (int)gz - reach); z <= Math.Min(Grid - 1, (int)gz + reach); z++)
                        for (var x = Math.Max(0, (int)gx - reach); x <= Math.Min(Grid - 1, (int)gx + reach); x++)
                        {
                            var off = MathF.Sqrt((x + .5f - gx) * (x + .5f - gx) + (z + .5f - gz) * (z + .5f - gz)) - wide;
                            water[z * Grid + x] = MathF.Max(water[z * Grid + x], off < .35f ? 2 : Math.Clamp(1 - off / 5, 0, 1));
                        }
                }
            }
        return water;
    }

    // The nearest reach of river to each place beside one, and whether it lays ground down there or takes it away. A river swings its fast water to the outside of a bend and leaves its load on
    // the inside; on a straight it does so by turns, one side and then the other.
    (float[] Shore, float[] Edge, float[] Level, float[] Bar) Shores(int seed)
    {
        const int n = Fine;
        var (shore, edge, level, bar) = (new float[n * n], new float[n * n], new float[n * n], new float[n * n]);
        Array.Fill(edge, 1000);
        var cell = _width / n;
        var drift = seed * 13.7f;
        for (var r = 0; r < _land.Rivers.Count; r++)
        {
            var river = _land.Rivers[r];
            var points = river.Points;
            var run = 0f;
            for (var k = 1; k < points.Count; k++)
            {
                Vector3 a = points[k - 1], b = points[k];
                float dx = b.X - a.X, dz = b.Z - a.Z, length = MathF.Sqrt(dx * dx + dz * dz);
                if (length < 1e-3f) continue;
                // How sharply it turns here, seen over a few widths so that a kink in the path isn't a bend. Above 0 turns to the right of the way it flows.
                float half = MathF.Max(river.Widths[k] * .5f, .5f), was = MathF.Max(river.Widths[k - 1] * .5f, .5f);
                var over = Math.Max(2, (int)MathF.Ceiling(half * 3 / length));
                Vector3 from = points[Math.Max(0, k - over)], to = points[Math.Min(points.Count - 1, k + over)];
                Vector2 into = new(b.X - from.X, b.Z - from.Z), outof = new(to.X - a.X, to.Z - a.Z);
                var turn = into.LengthSquared() > 1e-4f && outof.LengthSquared() > 1e-4f ? MathF.Atan2(into.X * outof.Y - into.Y * outof.X, Vector2.Dot(into, outof)) : 0;
                var swing = turn * 2.4f + 1.5f * Noise.Perlin((run + r * 311) / (half * 9 + 14) + drift, 3.7f);
                var reach = half + Banks + cell * 2;
                int x0 = Math.Max(0, (int)((MathF.Min(a.X, b.X) - reach + _half) / cell)), x1 = Math.Min(n - 1, (int)((MathF.Max(a.X, b.X) + reach + _half) / cell));
                int z0 = Math.Max(0, (int)((MathF.Min(a.Z, b.Z) - reach + _half) / cell)), z1 = Math.Min(n - 1, (int)((MathF.Max(a.Z, b.Z) + reach + _half) / cell));
                for (var z = z0; z <= z1; z++)
                    for (var x = x0; x <= x1; x++)
                    {
                        float px = (x + .5f) * cell - _half - a.X, pz = (z + .5f) * cell - _half - a.Z;
                        var t = Math.Clamp((px * dx + pz * dz) / (length * length), 0, 1);
                        float ox = px - dx * t, oz = pz - dz * t, off = MathF.Sqrt(ox * ox + oz * oz), wide = float.Lerp(was, half, t);
                        var i = z * n + x;
                        if (off - wide >= edge[i] || off - wide > Banks + cell * 2) continue;
                        edge[i] = off - wide;
                        level[i] = float.Lerp(a.Y, b.Y, t);
                        shore[i] = 1 - Maths.SmoothStep(.25f, 1, edge[i] / MathF.Min(Banks, 5 + wide * 1.2f));
                        var side = dx * oz - dz * ox > 0 ? 1 : -1;
                        bar[i] = Maths.SmoothStep(.1f, .75f, swing * side);
                    }
                run += length;
            }
        }
        return (shore, edge, level, bar);
    }

    /// <summary>
    /// Where the water is known, and not just the lines it follows: how far each place is from its edge, how high it stands there, all measured from the water itself. Lakes, pools and the
    /// places where streams meet are then as wet as they look.
    /// </summary>
    void Waterline(RiverFlowResult water)
    {
        const int n = Fine;
        var side = water.Side;
        var cell = _width / n;
        var wet = new bool[n * n];
        var near = new int[n * n];                       // the nearest place on the other side of the water's edge
        Array.Fill(near, -1);
        int From(int i) => Math.Min((int)((i / n + .5f) / n * (side - 1) + .5f), side - 1) * side + Math.Min((int)((i % n + .5f) / n * (side - 1) + .5f), side - 1);
        for (var i = 0; i < wet.Length; i++) wet[i] = From(i) is var w && water.Depth[w] > .04f && water.Fresh[w] >= 1;
        float Far(int i, int j) => j < 0 ? 1e9f : MathF.Sqrt((i % n - j % n) * (i % n - j % n) + (i / n - j / n) * (i / n - j / n));
        for (var i = 0; i < wet.Length; i++)
        {
            int x = i % n, z = i / n;
            foreach (var (dx, dz) in ((int, int)[])[(1, 0), (0, 1), (-1, 0), (0, -1)])
                if ((uint)(x + dx) < n && (uint)(z + dz) < n && wet[i + dz * n + dx] != wet[i]) near[i] = i + dz * n + dx;
        }
        // Each place asks its neighbours for what they found; twice there and back is as good as exact.
        void Ask(int i, int j) { if (wet[i] == wet[j] && near[j] >= 0 && Far(i, near[j]) < Far(i, near[i])) near[i] = near[j]; }
        for (var round = 0; round < 2; round++)
        {
            for (var z = 1; z < n - 1; z++) for (var x = 1; x < n - 1; x++) { var i = z * n + x; Ask(i, i - 1); Ask(i, i - n); Ask(i, i - n - 1); Ask(i, i - n + 1); }
            for (var z = n - 2; z > 0; z--) for (var x = n - 2; x > 0; x--) { var i = z * n + x; Ask(i, i + 1); Ask(i, i + n); Ask(i, i + n + 1); Ask(i, i + n - 1); }
        }
        for (var i = 0; i < wet.Length; i++)
        {
            var far = Far(i, near[i]) * cell - cell * .5f;
            var off = near[i] < 0 ? (wet[i] ? -1000 : 1000) : wet[i] ? -far : far;
            Edge[i] = off;
            var at = wet[i] ? From(i) : near[i] < 0 ? -1 : From(near[i]);
            Level[i] = at < 0 ? 0 : water.Level(at);
            var speed = at < 0 ? 0 : MathF.Sqrt(water.East[at] * water.East[at] + water.South[at] * water.South[at]);
            // Big quick rivers have wide shores of shingle; a trickle has hardly any.
            var reach = MathF.Min(Banks, 4 + 6 * (at < 0 ? 0 : MathF.Min(water.Depth[at] * 2 + speed, 2)));
            Shore[i] = off > Banks + cell * 2 ? 0 : 1 - Maths.SmoothStep(.25f, 1, off / reach);
            // Shingle lies where the water beside it is slack; against quick water the bank is cut.
            Bar[i] = Shore[i] <= 0 ? 0 : MathF.Max(Bar[i] * .6f, 1 - Maths.SmoothStep(.25f, .8f, speed));
        }
        Array.Clear(Water);
        for (var i = 0; i < wet.Length; i++)
        {
            var c = i / n * Grid / n * Grid + i % n * Grid / n;
            Water[c] = MathF.Max(Water[c], wet[i] ? 2 : Math.Clamp(1 - Edge[i] / 20, 0, 1));
        }
    }

    float[] Marshes(int seed, float much)
    {
        const int n = Fine;
        const float reach = 75;
        var marsh = new float[n * n];
        if (much <= 0) return marsh;
        var cell = _width / n;
        var drift = seed * 3.7f + 61;
        Jobs.ParallelFor(0, n, z =>
        {
            for (var x = 0; x < n; x++)
            {
                var i = z * n + x;
                if (Edge[i] > reach || Edge[i] < -9) continue;
                float px = (x + .5f) * cell - _half, pz = (z + .5f) * cell - _half;
                var height = Height(px, pz);
                if (_land.SeaLevel > 0 && height < _land.SeaLevel - .2f) continue;
                var above = height - Level[i];
                // Some stretches of bank are marsh and some stay meadow, wood or shingle. Lower ground goes first.
                var stretch = .5f + .75f * Noise.Perlin(px / 130 + drift, pz / 130 - drift) + .22f * Noise.Perlin(px / 34 - drift, pz / 34);
                var low = 1 - Maths.SmoothStep(.55f, 1.7f, above + (stretch < .5f ? .5f : 0) * (1 - stretch * 2));
                // (Close to the water even a bank that leans stays wet.)
                var close = 1 - Maths.SmoothStep(5, 18, MathF.Max(Edge[i], 0));
                var level = Edge[i] < 0 ? 1 : 1 - Maths.SmoothStep(7 + 8 * close, 15 + 11 * close, Slope(px, pz));
                // Out into the shallows, but only where the water is slack.
                var shallow = Edge[i] < 0 ? Maths.SmoothStep(-1.5f, -.5f, above) * Bar[i] : 1;
                marsh[i] = low * level * shallow * (1 - Maths.SmoothStep(.4f, 1, Edge[i] / reach)) * Maths.SmoothStep(.62f - (.34f + .16f * close) * much, .8f - (.34f + .16f * close) * much, stretch);
            }
        });
        return marsh;
    }

    // Stones roll from cliffs to whichever lower neighbour they have, losing some at each step and most where the ground levels out.
    float[] Falls()
    {
        var (height, slope, steep) = (new float[Grid * Grid], new float[Grid * Grid], new float[Grid * Grid]);
        Jobs.ParallelFor(0, Grid, z =>
        {
            for (var x = 0; x < Grid; x++)
            {
                float u = (x + .5f) / Grid, v = (z + .5f) / Grid;
                var i = z * Grid + x;
                height[i] = Read(_height, u, v);
                slope[i] = Read(_slope, u, v);
                steep[i] = Maths.SmoothStep(40, 56, slope[i]);
            }
        });
        var now = (float[])steep.Clone();
        for (var round = 0; round < 16; round++)
        {
            var next = (float[])now.Clone();
            Jobs.ParallelFor(1, Grid - 1, z =>
            {
                for (var x = 1; x < Grid - 1; x++)
                {
                    var i = z * Grid + x;
                    var keep = .6f + .32f * Maths.SmoothStep(6, 26, slope[i]);
                    for (var dz = -1; dz <= 1; dz++)
                        for (var dx = -1; dx <= 1; dx++)
                            if ((i + dz * Grid + dx) is var j && height[j] > height[i]) next[i] = MathF.Max(next[i], now[j] * keep);
                }
            });
            now = next;
        }
        for (var i = 0; i < now.Length; i++) now[i] *= (1 - steep[i]) * Maths.SmoothStep(4, 15, slope[i]) * (.3f + .7f * Read(_gravel, (i % Grid + .5f) / Grid, (i / Grid + .5f) / Grid));
        // A fall brings down more than its big blocks.
        var cell = _width / Grid;
        foreach (var rock in _land.Rocks)
        {
            if (rock.Travelled <= 0 || rock.Worn > .3f) continue;
            float gx = (rock.X + _half) / cell - .5f, gz = (rock.Z + _half) / cell - .5f, reach = (2 + rock.Size * 2.5f) / cell + .5f;
            for (var z = Math.Max(0, (int)(gz - reach)); z <= Math.Min(Grid - 1, (int)(gz + reach + 1)); z++)
                for (var x = Math.Max(0, (int)(gx - reach)); x <= Math.Min(Grid - 1, (int)(gx + reach + 1)); x++)
                    if (MathF.Sqrt((x - gx) * (x - gx) + (z - gz) * (z - gz)) / reach is < 1 and var d) now[z * Grid + x] = MathF.Min(1, now[z * Grid + x] + .4f * (1 - d));
        }
        return now;
    }

    /// <summary>
    /// Paths animals would wear: between drinking places and open level ground, by the way that costs least, which means along slopes rather than up them, round cliffs and over water where it is narrow.
    /// </summary>
    List<IReadOnlyList<Vector2>> Walk(int seed)
    {
        const int n = 200;
        var random = new RandomStream((ulong)seed * 97 + 5);
        Vector2 Place(int i) => new((i % n + .5f) / n * _width - _half, (i / n + .5f) / n * _width - _half);
        var cost = new float[n * n];
        var (drink, rest) = (new List<int>(), new List<int>());
        for (var i = 0; i < cost.Length; i++)
        {
            var p = Place(i);
            float slope = Slope(p.X, p.Y), water = Smoothly(Water, Grid, p.X, p.Y);
            var dry = Deep(p.X, p.Y) < .05f && (_land.SeaLevel <= 0 || Height(p.X, p.Y) > _land.SeaLevel + 1);
            cost[i] = !dry || slope > 46 ? float.PositiveInfinity : 1 + slope * slope / 90 + (water > 1 ? 14 : 0) + Hashing.Hash01(i, 3, seed, 71) * .8f;
            if (!dry || slope > 13) continue;
            if (water is > .35f and < 1) drink.Add(i);
            else if (water < .05f && Soil(p.X, p.Y) > .1f) rest.Add(i);
        }
        var trails = new List<IReadOnlyList<Vector2>>();
        if (drink.Count < 4 || rest.Count < 4) return trails;
        // Spread out: each the best of a few tries at being far from the ones there are.
        List<int> Pick(List<int> from, int count)
        {
            var chosen = new List<int>();
            for (var k = 0; k < count; k++)
            {
                var (best, far) = (from[(int)(random.Value() * from.Count)], -1f);
                for (var t = 0; t < 12; t++)
                {
                    var c = from[(int)(random.Value() * from.Count)];
                    var d = chosen.Count == 0 ? 1 : chosen.Min(o => Vector2.Distance(Place(o), Place(c)));
                    if (d > far) (best, far) = (c, d);
                }
                chosen.Add(best);
            }
            return chosen;
        }
        var places = Pick(drink, 7);
        places.AddRange(Pick(rest, 9));
        var joined = new HashSet<(int, int)>();
        foreach (var from in places)
        {
            var (reached, back) = Spread(from);
            foreach (var to in places.Where(p => p != from && float.IsFinite(reached[p])).OrderBy(p => reached[p]).Take(2))
            {
                if (!joined.Add((Math.Min(from, to), Math.Max(from, to))) || Vector2.Distance(Place(from), Place(to)) > _width * .45f) continue;
                var line = new List<Vector2>();
                for (var at = to; at != from; at = back[at]) line.Add(Place(at));
                line.Add(Place(from));
                if (line.Count < 4) continue;
                // Cut the corners the grid put in, then let it wander a little.
                for (var round = 0; round < 3; round++)
                {
                    var softer = new List<Vector2> { line[0] };
                    for (var k = 1; k < line.Count; k++) { softer.Add(Vector2.Lerp(line[k - 1], line[k], .25f)); softer.Add(Vector2.Lerp(line[k - 1], line[k], .75f)); }
                    softer.Add(line[^1]);
                    line = softer;
                }
                trails.Add([.. line.Select(p => p + new Vector2(Noise.Perlin(p.X / 17, p.Y / 17), Noise.Perlin(p.X / 17 + 50, p.Y / 17)) * 3.5f)]);
            }
        }
        return trails;

        (float[] Reached, int[] Back) Spread(int from)
        {
            var (reached, back) = (new float[n * n], new int[n * n]);
            Array.Fill(reached, float.PositiveInfinity);
            reached[from] = 0;
            var open = new PriorityQueue<int, float>();
            open.Enqueue(from, 0);
            while (open.TryDequeue(out var i, out var d))
            {
                if (d > reached[i]) continue;
                for (var dz = -1; dz <= 1; dz++)
                    for (var dx = -1; dx <= 1; dx++)
                    {
                        int x = i % n + dx, z = i / n + dz;
                        if ((dx | dz) == 0 || (uint)x >= n || (uint)z >= n) continue;
                        var j = z * n + x;
                        var next = d + cost[j] * ((dx & dz & 1) != 0 ? 1.414f : 1);
                        if (next >= reached[j]) continue;
                        (reached[j], back[j]) = (next, i);
                        open.Enqueue(j, next);
                    }
            }
            return (reached, back);
        }
    }

    float[] Tread()
    {
        var trail = new float[Fine * Fine];
        var cell = _width / Fine;
        foreach (var line in Trails)
            for (var k = 1; k < line.Count; k++)
            {
                var steps = Math.Max(1, (int)(Vector2.Distance(line[k - 1], line[k]) / cell * 2));
                for (var q = 0; q < steps; q++)
                {
                    var p = Vector2.Lerp(line[k - 1], line[k], q / (float)steps);
                    float gx = (p.X + _half) / cell, gz = (p.Y + _half) / cell, half = 1.1f / cell;
                    var reach = (int)MathF.Ceiling(half + 1);
                    for (var z = Math.Max(0, (int)gz - reach); z <= Math.Min(Fine - 1, (int)gz + reach); z++)
                        for (var x = Math.Max(0, (int)gx - reach); x <= Math.Min(Fine - 1, (int)gx + reach); x++)
                        {
                            var off = MathF.Sqrt((x + .5f - gx) * (x + .5f - gx) + (z + .5f - gz) * (z + .5f - gz));
                            trail[z * Fine + x] = MathF.Max(trail[z * Fine + x], Math.Clamp(half + .5f - off, 0, 1));
                        }
                }
            }
        return trail;
    }
}
