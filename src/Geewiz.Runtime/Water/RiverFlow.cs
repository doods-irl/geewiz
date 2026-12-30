using System.Numerics;

namespace Geewiz;

/// <summary>What <see cref="RiverFlow.Form"/> is asked for. Lengths in metres.</summary>
public sealed class RiverFlowSettings
{
    /// <summary>Water running off each square kilometre, in cubic metres a second. 1 is a wet country's usual flow; rivers that fill their banks have two or three.</summary>
    public float Runoff { get; set; } = 2.5f;

    /// <summary>How much land (hectares) has to drain to a place before a stream runs there. Smaller makes more, thinner streams.</summary>
    public float SmallestCatchment { get; set; } = 6;

    /// <summary>How far the water shapes its own bed: 0 leaves the ground as it is, 1 gives every stream a channel, with pools, shoals, and bars on the inside of its bends.</summary>
    public float Shaping { get; set; } = 1;

    /// <summary>How much rivers wander where the ground is nearly level, 0 to 1.</summary>
    public float Meander { get; set; } = .6f;

    /// <summary>The bed's roughness (Manning's n): 0.03 is clean gravel, 0.05 stones and weed. Rougher is slower and deeper.</summary>
    public float Roughness { get; set; } = .038f;

    /// <summary>
    /// How wide the biggest river gets, in metres, as if it came from a country larger than this. 0 is only the water that falls here, which on two kilometres of land is a stream. The others
    /// swell by how much they have gathered against the biggest, so headwaters stay brooks. Big rivers run slow and deep, in a valley and over a level floodplain they have cut.
    /// </summary>
    public float MainWidth { get; set; }

    /// <summary>The sea's surface, on the scale the ground's heights are on. Not a number: no sea.</summary>
    public float Sea { get; set; } = float.NaN;

    public int Seed { get; set; } = 1;
}

/// <summary>Water standing and running on a square of land, a value a grid point, row by row.</summary>
public sealed class RiverFlowResult
{
    public required int Side { get; init; }
    public required float Cell { get; init; }
    /// <summary>The ground, as the water left it.</summary>
    public required float[] Ground { get; init; }
    /// <summary>Depth in metres (0: dry), the speed east and south in metres a second.</summary>
    public required float[] Depth { get; init; }
    public required float[] East { get; init; }
    public required float[] South { get; init; }
    /// <summary>1 where the water is the land's own, falling to 0 some way out into the sea.</summary>
    public required float[] Fresh { get; init; }
    public required bool[] Marine { get; init; }
    /// <summary>What ran in from the rain, and what left over the edges and into the sea by the end, in cubic metres a second. Equal once the flow has settled.</summary>
    public required float Inflow { get; init; }
    /// <summary>The streams' own lines, biggest first, for whoever wants to follow one: grid coordinates (x, level, z), and a width for each point in metres. Without shaping there are none.</summary>
    public required IReadOnlyList<(IReadOnlyList<Vector3> Points, IReadOnlyList<float> Widths)> Courses { get; init; }
    public required float Outflow { get; init; }

    public float Level(int i) => Ground[i] + Depth[i];
}

/// <summary>
/// Rivers and lakes the way land really gets them. Rain on every part of the ground gathers downhill until there is enough of it to run as a stream; from there the water is simulated (depth and
/// flow on a grid, the "local inertial" form of the shallow water equations: Bates, Horritt and Fewtrell 2010) until as much runs out as rains in. Nothing says where a river is, how wide it
/// is or which way it goes: water fills the bed, spreads over what is low, backs up behind what is high, joins what it meets and stands level with the sea it reaches. On the way it shapes
/// its bed: a channel as big as its water needs, winding where the land is flat, deeper outside bends and with a bar inside them.
/// </summary>
public static class RiverFlow
{
    const float Gravity = 9.81f, Dry = .004f, DeepWave = 2.5f;
    const int Tile = 16;

    /// <summary>Runs the water. The ground's heights are changed when <see cref="RiverFlowSettings.Shaping"/> is above 0.</summary>
    /// <param name="rain">How much rain each point gets against the usual (1); null for the same everywhere.</param>
    public static RiverFlowResult Form(float[] ground, int n, float cell, float[]? rain, RiverFlowSettings settings, Action<float>? progress = null, CancellationToken cancel = default)
    {
        if (ground.Length != n * n) throw new ArgumentException("The ground must be a square grid.");
        var run = new Run(ground, n, cell, rain, settings, cancel);
        run.Drain();
        progress?.Invoke(.1f);
        if (settings.Shaping > 0)
        {
            // A channel for each stream; then where the water goes is worked out afresh, over the ground as it has become.
            run.Channels();
            run.Drain();
        }
        progress?.Invoke(.2f);
        run.Fill();
        if (settings.Shaping > 0)
            for (var round = 0; round < 14; round++)
            {
                run.Flow(round == 0 ? 160 : 24);
                run.Bed();
                progress?.Invoke(.2f + .4f * (round + 1) / 14);
            }
        // The bed is done. Where its lakes now spill has moved a little, so they are filled to there again and what runs through them is worked out for the last time.
        run.Drain();
        run.Fill();
        // Until as much runs out as rains in (or it is clear that a big lake will take days to fill the last bit).
        for (var part = 0; part < 60 && (part < 10 || !run.Settled); part++) { run.Flow(110); progress?.Invoke(1 - .4f * MathF.Exp(-part / 15f)); }
        return run.Finish();
    }

    sealed class Run(float[] h, int n, float cell, float[]? rain, RiverFlowSettings s, CancellationToken cancel)
    {
        readonly float[] _level = new float[n * n], _area = new float[n * n], _depth = new float[n * n], _qx = new float[n * n], _qz = new float[n * n], _source = new float[n * n];
        readonly int[] _to = new int[n * n];
        readonly bool[] _marine = new bool[n * n], _stream = new bool[n * n];
        readonly int _tiles = (n + Tile - 1) / Tile;
        readonly List<(Vector2[] Line, float[] Widths)> _courses = [];
        bool[]? _low;
        int[] _active = [];
        float _inflow, _outflow;

        public bool Settled => MathF.Abs(_outflow - _inflow) < .04f * _inflow;

        // What the biggest river carries over what fell here, and the land it drains.
        float _swell, _most = 1;

        float Discharge(int i) => _area[i] * 1e-6f * s.Runoff * (1 + _swell * _area[i] / _most);

        static float WidthOf(float q) => 3.4f * MathF.Sqrt(q) + .8f;

        /// <summary>How much of a big river this much water is: 0 a stream, 1 from about forty cubic metres a second. None when rivers are the size the rain makes them.</summary>
        float Big(float q) => s.MainWidth > 0 ? Maths.SmoothStep(3, 40, q) : 0;

        // The bed's roughness, squared: greater in a big river, whose pools, bends and weed hold it back, so that it stands deep.
        float[]? _rough;

        /// <summary>The level water must stand at everywhere to get away, the neighbour it goes to, and how much land drains through each point.</summary>
        public void Drain()
        {
            cancel.ThrowIfCancellationRequested();
            Array.Clear(_marine);
            // The sea is what was sea before the water dug: a bed cut below its level is still the river's, up to the old shore.
            _low ??= [.. h.Select(y => y < s.Sea)];
            var closed = new bool[n * n];
            var open = new PriorityQueue<int, float>(n * 8);
            var flat = new Queue<int>();
            // The sea first, in from the edges, so that a river cut below its level can't claim any of it.
            for (var k = 0; k < n; k++)
                foreach (var i in (ReadOnlySpan<int>)[k, n * (n - 1) + k, k * n, k * n + n - 1])
                    if (_low[i] && !_marine[i]) { _marine[i] = true; flat.Enqueue(i); }
            while (flat.TryDequeue(out var c))
            {
                (closed[c], _to[c], _level[c]) = (true, -1, s.Sea);
                int cx = c % n, cz = c / n;
                var shore = false;
                for (var dz = -1; dz <= 1; dz++)
                    for (var dx = -1; dx <= 1; dx++)
                    {
                        int x = cx + dx, z = cz + dz;
                        if ((uint)x >= (uint)n || (uint)z >= (uint)n || _marine[z * n + x]) continue;
                        if (_low[z * n + x]) { _marine[z * n + x] = true; flat.Enqueue(z * n + x); }
                        else shore = true;
                    }
                if (shore) open.Enqueue(c, s.Sea);
            }
            for (var k = 0; k < n; k++)
                foreach (var i in (ReadOnlySpan<int>)[k, n * (n - 1) + k, k * n, k * n + n - 1])
                {
                    if (closed[i]) continue;
                    closed[i] = true;
                    _to[i] = -1;
                    _level[i] = h[i];
                    open.Enqueue(i, _level[i]);
                }
            while (flat.Count > 0 || open.Count > 0)
            {
                var c = flat.Count > 0 ? flat.Dequeue() : open.Dequeue();
                
                int cx = c % n, cz = c / n;
                for (var dz = -1; dz <= 1; dz++)
                    for (var dx = -1; dx <= 1; dx++)
                    {
                        int x = cx + dx, z = cz + dz;
                        if ((uint)x >= (uint)n || (uint)z >= (uint)n) continue;
                        var i = z * n + x;
                        if (closed[i]) continue;
                        closed[i] = true;
                        _to[i] = c;
                        if (h[i] <= _level[c]) { _level[i] = _level[c] + 1e-5f; flat.Enqueue(i); }
                        else { _level[i] = h[i]; open.Enqueue(i, h[i]); }
                    }
            }
            // Downhill is the steepest way, not the way the search happened to come from, wherever the ground itself falls.
            Jobs.ParallelFor(1, n - 1, z =>
            {
                for (var x = 1; x < n - 1; x++)
                {
                    var i = z * n + x;
                    if (_marine[i] || _level[i] > h[i]) continue;
                    var (best, steep) = (_to[i], 0f);
                    for (var dz = -1; dz <= 1; dz++)
                        for (var dx = -1; dx <= 1; dx++)
                        {
                            if ((dx | dz) == 0) continue;
                            var j = i + dz * n + dx;
                            var fall = (_level[i] - _level[j]) / (dx * dz == 0 ? 1 : 1.4142f);
                            if (fall > steep) (best, steep) = (j, fall);
                        }
                    _to[i] = best;
                }
            });
            for (var i = 0; i < _area.Length; i++) _area[i] = (rain?[i] ?? 1) * cell * cell;
            // (By level, highest first: every point comes before the one it drains to.)
            var byLevel = Enumerable.Range(0, n * n).ToArray();
            Array.Sort((float[])_level.Clone(), byLevel);
            for (var o = byLevel.Length - 1; o >= 0; o--)
                if (_to[byLevel[o]] is var t && t >= 0 && !_marine[byLevel[o]]) _area[t] += _area[byLevel[o]];
            var least = MathF.Max(s.SmallestCatchment, .05f) * 1e4f;
            Array.Clear(_source);
            _inflow = 0;
            _most = least;
            for (var i = 0; i < _area.Length; i++) if (_stream[i] = _area[i] >= least && !_marine[i]) _most = MathF.Max(_most, _area[i]);
            var wanted = MathF.Max(MathF.Min(s.MainWidth, n * cell * .06f) - .8f, 0) / 3.4f;
            _swell = MathF.Max(wanted * wanted / (_most * 1e-6f * MathF.Max(s.Runoff, .01f)) - 1, 0);
            // Streams take in what drains to them: a spring's worth at their head, the rest along the way.
            for (var i = 0; i < _area.Length; i++)
            {
                if (!_stream[i]) continue;
                _source[i] += Discharge(i);
                if (_to[i] is var t && t >= 0 && _stream[t]) _source[t] -= Discharge(i);
            }
            foreach (ref var q in _source.AsSpan()) { q = MathF.Max(q, 0); _inflow += q; }
        }

        /// <summary>Digs each stream a bed the size its water needs, along the way it runs (rounded off and, on level ground, wound into bends), never uphill.</summary>
        public void Channels()
        {
            var taken = new bool[n * n];
            var into = new int[n * n];
            Array.Fill(into, -1);
            for (var i = 0; i < into.Length; i++) if (_stream[i] && _to[i] is var t && t >= 0 && (into[t] < 0 || _area[i] > _area[into[t]])) into[t] = i;
            var mouths = new List<int>();
            for (var i = 0; i < into.Length; i++) if (_stream[i] && (_to[i] < 0 || !_stream[_to[i]] || into[_to[i]] != i)) mouths.Add(i);
            var before = (float[])h.Clone();
            foreach (var mouth in mouths.OrderByDescending(i => _area[i]).ThenBy(i => i))
            {
                cancel.ThrowIfCancellationRequested();
                var path = new List<int>();
                for (var i = mouth; i >= 0 && !taken[i]; i = into[i]) { path.Add(i); taken[i] = true; }
                path.Reverse();
                if (path.Count < 4) continue;
                if (_to[mouth] >= 0) path.Add(_to[mouth]);
                Dig(path, before);
            }
        }

        void Dig(List<int> path, float[] before)
        {
            var line = path.Select(i => new Vector2(i % n, i / n)).ToArray();
            void Round(int times)
            {
                for (var k = 0; k < times; k++)
                {
                    var next = (Vector2[])line.Clone();
                    for (var i = 1; i < line.Length - 1; i++) next[i] = line[i] * .5f + (line[i - 1] + line[i + 1]) * .25f;
                    line = next;
                }
            }
            Round(Math.Clamp((int)(14 / cell), 3, 10));
            float Q(int k) => Discharge(path[Math.Min(k, path.Count - 2)]);
            float Wide(int k) => WidthOf(Q(k));
            // Bends grow where a river has level ground to swing over: the outside of a bend wears back, a little way downstream of where it is sharpest (Howard and Knutson 1984).
            if (s.Meander > 0)
            {
                var random = new RandomStream((ulong)(s.Seed * 7919 + path[0]));
                for (var i = 2; i < line.Length - 2; i++) line[i] += new Vector2(random.Value() - .5f, random.Value() - .5f) * .3f;
                for (var round = 0; round < (int)(500 * s.Meander); round++)
                {
                    var push = new Vector2[line.Length];
                    var lagged = 0f;
                    for (var i = 2; i < line.Length - 2; i++)
                    {
                        var wide = MathF.Max(Wide(i) / cell, 1.2f);
                        Vector2 a = line[i] - line[i - 1], b = line[i + 1] - line[i];
                        float la = a.Length(), lb = b.Length();
                        if (la < 1e-3f || lb < 1e-3f) continue;
                        var bend = MathF.Atan2(a.X * b.Y - a.Y * b.X, Vector2.Dot(a, b)) / ((la + lb) / 2) * wide;
                        var keep = MathF.Exp(-la / (wide * 3.5f));
                        lagged = lagged * keep + bend * (1 - keep);
                        var side = Vector2.Normalize(new Vector2(b.Y, -b.X) + new Vector2(a.Y, -a.X));
                        var move = Math.Clamp((2.4f * lagged - bend) * .22f, -.12f, .12f) * MathF.Min(wide, 3);
                        var to = line[i] + side * (move + MathF.Sign(move) * wide * .7f);
                        int x = Math.Clamp((int)(to.X + .5f), 0, n - 1), z = Math.Clamp((int)(to.Y + .5f), 0, n - 1);
                        // It stops at a bank too high to undercut, and at the edge of the map.
                        var bank = before[z * n + x] - _level[path[i]];
                        push[i] = side * move * (1 - Maths.SmoothStep(.5f, 2.2f, bank)) * (1 - Maths.SmoothStep(.01f, .05f, Fall(path, i)));
                    }
                    for (var i = 2; i < line.Length - 2; i++) line[i] = Vector2.Clamp(line[i] + push[i], new(1), new(n - 2));
                    if (round % 3 == 0) Round(1);
                    if (round % 6 == 0) Even();
                }
                Round(2);
            }

            // Points crowd on the inside of a growing bend and thin out on the outside: spread evenly again (the same number, so each still knows its water).
            void Even()
            {
                var along = new float[line.Length];
                for (var i = 1; i < line.Length; i++) along[i] = along[i - 1] + Vector2.Distance(line[i - 1], line[i]);
                var next = (Vector2[])line.Clone();
                for (int i = 1, k = 1; i < line.Length - 1; i++)
                {
                    var at = along[^1] * i / (line.Length - 1);
                    while (k < line.Length - 1 && along[k] < at) k++;
                    next[i] = Vector2.Lerp(line[k - 1], line[k], (at - along[k - 1]) / MathF.Max(along[k] - along[k - 1], 1e-5f));
                }
                line = next;
            }

            _courses.Add((line, [.. Enumerable.Range(0, line.Length).Select(Wide)]));
            var end = 0;
            while (end < line.Length && !_marine[path[end]]) end++;
            float Deep(int k) => (.5f * MathF.Pow(Q(k), .36f) * (1 + .45f * Big(Q(k))) + .15f) * s.Shaping;
            float[] beds = new float[end], cut = new float[end];
            var bed = float.MaxValue;
            for (var k = 0; k < end; k++)
            {
                var i = path[k];
                var deep = Deep(k);
                // The top of the bank here: the ground on the river's line. A puddle is drained by the channel cut through its lip; a lake keeps its water, so there the river runs on its surface.
                var at = _level[i] - before[i] > 1 ? _level[i] : MathF.Min(Read(before, line[k].X, line[k].Y), _level[i]);
                bed = MathF.Min(bed, at - deep);
                if (!float.IsNaN(s.Sea)) bed = MathF.Max(bed, s.Sea - deep * 1.4f);
                beds[k] = bed;
                cut[k] = _level[i] - before[i] > 1 ? 0 : 16 * Big(Q(k)) * MathF.Min(s.Shaping, 1);
            }
            // A big river has had time to wear its bed to a gentle slope, from its mouth up, and lies in a valley where the land is higher. Not under a lake it runs through, nor close below one.
            for (var k = 1; k < end; k++) cut[k] = MathF.Min(cut[k], cut[k - 1] + cell * .09f);
            for (var k = end - 2; k >= 0; k--)
            {
                cut[k] = MathF.Min(cut[k], cut[k + 1] + cell * .09f);
                var graded = MathF.Max(MathF.Min(beds[k], beds[k + 1] + Maths.Lerp(.6f, .0035f, MathF.Sqrt(Big(Q(k)))) * cell), beds[k] - cut[k]);
                (cut[k], beds[k]) = (beds[k] - graded, graded);
            }
            if (end > 0) cut[end - 1] = 0;
            for (var k = 0; k < end; k++)
            {
                bed = beds[k];
                float half = MathF.Max(Wide(k) / 2 / cell, .75f), big = Big(Q(k)), deep = Deep(k);
                int above = Math.Max(0, k - 8), below = Math.Min(end - 1, k + 8);
                var slope = (beds[above] - beds[below]) / MathF.Max((below - above) * cell, 1);
                // The level ground a big river has made for itself, here wide and there pinched between slopes: in widths of the river, and only as far as the land beside it is low.
                var plain = big <= 0 ? 0 : big * (1 - Maths.SmoothStep(.02f, .08f, slope)) * half * 2 * Math.Clamp(.8f + 1.7f * Noise.Perlin(k * cell / 170 + path[0] % 97, 3.3f), .25f, 1.7f) * MathF.Min(s.Shaping, 1);
                for (var part = 0; part < 2; part++)
                {
                    var p = k + 1 < line.Length ? Vector2.Lerp(line[k], line[k + 1], part * .5f) : line[k];
                    var reach = (int)MathF.Ceiling(half * 2.4f + 1 + plain * 1.5f + cut[k] / (cell * .55f));
                    for (var z = Math.Max(0, (int)p.Y - reach); z <= Math.Min(n - 1, (int)p.Y + reach + 1); z++)
                        for (var x = Math.Max(0, (int)p.X - reach); x <= Math.Min(n - 1, (int)p.X + reach + 1); x++)
                        {
                            var off = Vector2.Distance(new(x, z), p) / half;
                            // A bowl to the edge of the water; then a bank that lies back, more gently the lower it is.
                            var wall = off < 1 ? bed + deep * off * off * .85f : bed + deep * .85f + (off - 1) * half * cell * .55f;
                            // Beyond the bank of a big river, its floodplain: nearly level, with hollows that stay wet, up to where the valley's side stands.
                            if (plain > 1 && off > 1)
                            {
                                var beyond = (off - 1) * half;
                                var flat = bed + deep * .85f + MathF.Min(beyond * cell * .55f, deep * .15f) + beyond * cell * .008f + .55f * Noise.Perlin(x * cell / 26, z * cell / 26 + 9);
                                flat += MathF.Max(beyond - plain, 0) * cell * .5f;
                                if (before[z * n + x] - flat < 7 + 9 * big + cut[k]) wall = MathF.Min(wall, flat);
                            }
                            // Uneven, more so away from the middle, so that no bank is a drawn line.
                            wall += Noise.Perlin(x * cell / MathF.Max(9, cell * 5), z * cell / MathF.Max(9, cell * 5) + 40) * .35f * MathF.Min(deep * 1.6f, 1) * Math.Clamp(off - .35f, 0, 1);
                            var c = z * n + x;
                            if (wall < h[c]) h[c] = wall;
                        }
                }
            }
        }

        float Fall(List<int> path, int k)
        {
            int a = Math.Max(0, k - 8), b = Math.Min(path.Count - 1, k + 8);
            return MathF.Max(0, _level[path[a]] - _level[path[b]]) / MathF.Max((b - a) * cell, 1);
        }

        float Read(float[] f, float x, float z)
        {
            x = Math.Clamp(x, 0, n - 1.001f);
            z = Math.Clamp(z, 0, n - 1.001f);
            int i = (int)x, j = (int)z, c = j * n + i;
            return Maths.Lerp(Maths.Lerp(f[c], f[c + 1], x - i), Maths.Lerp(f[c + n], f[c + n + 1], x - i), z - j);
        }

        /// <summary>Where to begin: the sea and the lakes full, and each stream about as deep as its flow needs on its slope.</summary>
        public void Fill()
        {
            Array.Clear(_depth);
            Array.Clear(_qx);
            Array.Clear(_qz);
            _rough ??= new float[h.Length];
            Array.Fill(_rough, s.Roughness * s.Roughness);
            var todo = new Queue<int>();
            for (var i = 0; i < h.Length; i++)
            {
                if (_marine[i]) { _depth[i] = MathF.Max(s.Sea - h[i], 0); continue; }
                if (!_stream[i]) continue;
                var standing = _level[i] - h[i];
                if (standing > .02f) todo.Enqueue(i);
                var slope = _to[i] >= 0 ? MathF.Max((_level[i] - _level[_to[i]]) / cell, 1e-3f) : .01f;
                var each = Discharge(i) / MathF.Max(3.4f * MathF.Sqrt(Discharge(i)), cell);
                // Across the whole bed, not only on the stream's own line: starting near the end saves most of the running.
                var level = h[i] + MathF.Max(standing, MathF.Min(MathF.Pow(each * s.Roughness / MathF.Sqrt(slope), .6f) * 1.2f, 3));
                float half = 1.7f * MathF.Sqrt(Discharge(i)) / cell + .5f;
                int reach = (int)half, x = i % n, z = i / n;
                for (var dz = -reach; dz <= reach; dz++)
                    for (var dx = -reach; dx <= reach; dx++)
                    {
                        if ((uint)(x + dx) >= (uint)n || (uint)(z + dz) >= (uint)n || dx * dx + dz * dz > half * half) continue;
                        var c = i + dz * n + dx;
                        if (Big(Discharge(i)) is > 0 and var big) _rough[c] = MathF.Max(_rough[c], s.Roughness * s.Roughness * (1 + 2.6f * big));
                        if (!_marine[c]) _depth[c] = MathF.Max(_depth[c], level - slope * cell * MathF.Sqrt(dx * dx + dz * dz) - h[c]);
                    }
            }
            // A hollow a stream runs through is a lake, out to its shore. Hollows no stream reaches stay dry. A lake stands a little higher than its lip: as much as it takes to push its
            // river over it (critical flow over a wide sill).
            var seen = new bool[h.Length];
            var lake = new List<int>();
            while (todo.TryDequeue(out var first))
            {
                if (seen[first]) continue;
                lake.Clear();
                lake.Add(first);
                seen[first] = true;
                var most = 0f;
                for (var k = 0; k < lake.Count; k++)
                {
                    var c = lake[k];
                    most = MathF.Max(most, Discharge(c));
                    foreach (var i in (ReadOnlySpan<int>)[c - 1, c + 1, c - n, c + n])
                        if ((uint)i < (uint)h.Length && !seen[i] && !_marine[i] && _level[i] - h[i] > .02f && MathF.Abs(_level[i] - _level[c]) < .02f) { seen[i] = true; lake.Add(i); }
                }
                var head = 1.5f * MathF.Cbrt(MathF.Pow(most / MathF.Max(3.4f * MathF.Sqrt(most), cell), 2) / Gravity);
                foreach (var i in lake) _depth[i] = MathF.Max(_depth[i], _level[i] - h[i] + head);
            }
        }

        void Awake()
        {
            var wet = new bool[_tiles * _tiles];
            Jobs.ParallelFor(0, _tiles, tz =>
            {
                for (var tx = 0; tx < _tiles; tx++)
                {
                    for (var z = tz * Tile; z < Math.Min(n, (tz + 1) * Tile); z++)
                        for (var x = tx * Tile; x < Math.Min(n, (tx + 1) * Tile); x++)
                            if (_depth[z * n + x] > Dry && !_marine[z * n + x] || _source[z * n + x] > 0) { wet[tz * _tiles + tx] = true; goto next; }
                    next:;
                }
            });
            var list = new List<int>();
            for (var t = 0; t < wet.Length; t++)
            {
                int tx = t % _tiles, tz = t / _tiles;
                var any = false;
                for (var dz = -1; dz <= 1 && !any; dz++)
                    for (var dx = -1; dx <= 1 && !any; dx++)
                        any = (uint)(tx + dx) < (uint)_tiles && (uint)(tz + dz) < (uint)_tiles && wet[(tz + dz) * _tiles + tx + dx];
                if (any) list.Add(t);
            }
            _active = [.. list];
        }

        /// <summary>Lets the water run for a number of steps.</summary>
        public void Flow(int steps)
        {
            var dt = .4f * cell / MathF.Sqrt(Gravity * DeepWave);
            var rough = Gravity * dt;
            var bands = Math.Clamp(Environment.ProcessorCount - 1, 1, 12);
            var lost = new float[bands];
            for (var step = 0; step < steps; step++)
            {
                if (step % 20 == 0) { cancel.ThrowIfCancellationRequested(); Awake(); }
                // Each point owns the flow to its east and to its south.
                Jobs.ParallelFor(0, bands, b =>
                {
                    for (var a = _active.Length * b / bands; a < _active.Length * (b + 1) / bands; a++)
                    {
                        int tx = _active[a] % _tiles * Tile, tz = _active[a] / _tiles * Tile;
                        for (var z = tz; z < Math.Min(n, tz + Tile); z++)
                            for (int x = tx, i = z * n + tx; x < Math.Min(n, tx + Tile); x++, i++)
                            {
                                if (x < n - 1) _qx[i] = Through(i, i + 1, _qx[i], dt, rough);
                                if (z < n - 1) _qz[i] = Through(i, i + n, _qz[i], dt, rough);
                            }
                    }
                });
                Jobs.ParallelFor(0, bands, b =>
                {
                    var gone = 0f;
                    for (var a = _active.Length * b / bands; a < _active.Length * (b + 1) / bands; a++)
                    {
                        int tx = _active[a] % _tiles * Tile, tz = _active[a] / _tiles * Tile;
                        for (var z = tz; z < Math.Min(n, tz + Tile); z++)
                            for (int x = tx, i = z * n + tx; x < Math.Min(n, tx + Tile); x++, i++)
                            {
                                var into = (x > 0 ? _qx[i - 1] : 0) - (x < n - 1 ? _qx[i] : 0) + (z > 0 ? _qz[i - n] : 0) - (z < n - 1 ? _qz[i] : 0);
                                if (_marine[i]) { gone += into * cell; continue; }        // the sea keeps its level whatever runs into it
                                var d = MathF.Max(_depth[i] + dt * (into / cell + _source[i] / (cell * cell)), 0);
                                if (x == 0 || z == 0 || x == n - 1 || z == n - 1)
                                {
                                    var off = d * MathF.Min(.9f, .6f * MathF.Sqrt(Gravity * d) * dt / cell);
                                    d -= off;
                                    gone += off * cell * cell / dt;
                                }
                                _depth[i] = d;
                            }
                    }
                    lost[b] = gone;
                });
                _outflow = Maths.Lerp(_outflow, lost.Sum(), step == 0 && _outflow == 0 ? 1 : .02f);
            }
        }

        float Through(int a, int b, float q, float dt, float rough)
        {
            if (_marine[a] && _marine[b]) return 0;
            float da = _depth[a], db = _depth[b];
            if (da <= Dry && db <= Dry) return 0;
            float ha = h[a], hb = h[b], la = ha + da, lb = hb + db;
            var deep = MathF.Max(la, lb) - MathF.Max(ha, hb);
            if (deep <= Dry) return 0;
            // Waves in a deep lake would need tiny steps and change nothing about where water ends up, so they are slowed.
            var d = MathF.Min(deep, DeepWave);
            q = (q - Gravity * d * dt * (lb - la) / cell) / (1 + rough * _rough![a] * MathF.Abs(q) / (d * d * MathF.Cbrt(d)));
            var most = MathF.Min(d * MathF.Sqrt(Gravity * d), (q > 0 ? da : db) * cell / (4 * dt));
            return Math.Clamp(q, -most, most);
        }

        (float East, float South) Speed(int i)
        {
            int x = i % n, z = i / n;
            var d = MathF.Max(_depth[i], .05f);
            return (((x > 0 ? _qx[i - 1] : 0) + _qx[i]) / 2 / d, ((z > 0 ? _qz[i - n] : 0) + _qz[i]) / 2 / d);
        }

        /// <summary>
        /// One round of the river working on its bed. Fast water picks sand and gravel up and slow water drops it; in a bend the water near the bed runs towards the inside, and takes it there.
        /// Banks left too steep slump in.
        /// </summary>
        public void Bed()
        {
            float[] east = new float[h.Length], south = new float[h.Length], loadX = new float[h.Length], loadZ = new float[h.Length];
            void Cells(Action<int, int, int> each) => Jobs.ParallelFor(0, _active.Length, a =>
            {
                int tx = _active[a] % _tiles * Tile, tz = _active[a] / _tiles * Tile;
                for (var z = Math.Max(tz, 2); z < Math.Min(n - 2, tz + Tile); z++)
                    for (var x = Math.Max(tx, 2); x < Math.Min(n - 2, tx + Tile); x++) each(z * n + x, x, z);
            });
            Cells((i, _, _) => { if (_depth[i] > .03f && !_marine[i]) (east[i], south[i]) = Speed(i); });
            Cells((i, _, _) =>
            {
                float u = east[i], v = south[i], fast = MathF.Sqrt(u * u + v * v);
                if (fast < .15f) return;
                float ux = (east[i + 1] - east[i - 1]) / (2 * cell), uz = (east[i + n] - east[i - n]) / (2 * cell), vx = (south[i + 1] - south[i - 1]) / (2 * cell), vz = (south[i + n] - south[i - n]) / (2 * cell);
                var bend = Math.Clamp((u * (u * vx + v * vz) - v * (u * ux + v * uz)) / (fast * fast * fast), -.15f, .15f);
                float across = Math.Clamp(6 * _depth[i] * bend, -.7f, .7f);
                float dx = u / fast - v / fast * across, dz = v / fast + u / fast * across;
                // And downhill, so that a bar's side stays a slope.
                dx -= (h[i + 1] - h[i - 1]) / (2 * cell) * .9f;
                dz -= (h[i + n] - h[i - n]) / (2 * cell) * .9f;
                var load = .05f * MathF.Pow(MathF.Max(fast * fast - .1f, 0), 1.2f) * MathF.Min(1, _depth[i] / .15f);
                (loadX[i], loadZ[i]) = (dx * load, dz * load);
            });
            var change = new float[h.Length];
            Cells((i, _, _) =>
            {
                if (_marine[i] || _depth[i] <= .03f) return;
                float gain = 0;
                // What comes over each side from the point upstream of it, less what leaves.
                void Side(float a, float b, int from) { var l = (a + b) / 2; gain += l > 0 ? a : b * (_depth[from] > .03f ? 1 : 0); }
                Side(loadX[i - 1], loadX[i], i);
                Side(-loadX[i + 1], -loadX[i], i);
                Side(loadZ[i - n], loadZ[i], i);
                Side(-loadZ[i + n], -loadZ[i], i);
                gain -= MathF.Abs(loadX[i]) + MathF.Abs(loadZ[i]);
                change[i] = Math.Clamp(gain * s.Shaping, -.07f, MathF.Min(.07f, _depth[i] * .35f));
            });
            // Grains land over a patch, not on a point: without this the bed would grow a chequer the size of the grid.
            Cells((i, _, _) =>
            {
                if (_depth[i] <= .03f || _marine[i]) return;
                float sum = change[i] * 2, count = 2;
                foreach (var j in (ReadOnlySpan<int>)[i - 1, i + 1, i - n, i + n]) if (_depth[j] > .03f && !_marine[j]) { sum += change[j] + (h[j] - h[i]) * .12f; count++; }
                loadX[i] = sum / count;
            });
            Cells((i, _, _) => { if (_depth[i] > .03f && !_marine[i]) h[i] += loadX[i]; });
            // Undercut banks come down: half of what is over the steepest a bank stands goes into the water.
            var fell = new float[h.Length];
            for (var a = 0; a < _active.Length; a++)
            {
                int tx = _active[a] % _tiles * Tile, tz = _active[a] / _tiles * Tile;
                for (var z = Math.Max(tz, 1); z < Math.Min(n - 1, tz + Tile); z++)
                    for (var x = Math.Max(tx, 1); x < Math.Min(n - 1, tx + Tile); x++)
                    {
                        var i = z * n + x;
                        if (_depth[i] <= .03f || _marine[i]) continue;
                        foreach (var j in (ReadOnlySpan<int>)[i - 1, i + 1, i - n, i + n])
                        {
                            if (_depth[j] > .03f || h[j] - h[i] > 4) continue;                // a cliff is rock, and stays
                            var over = h[j] - h[i] - cell * .7f;
                            if (over <= 0) continue;
                            fell[j] -= over * .2f;
                            fell[i] += over * .2f;
                        }
                    }
            }
            for (var i = 0; i < h.Length; i++) if (fell[i] != 0) h[i] += Math.Clamp(fell[i], -.3f, .3f);
        }

        public RiverFlowResult Finish()
        {
            float[] east = new float[h.Length], south = new float[h.Length], fresh = new float[h.Length];
            // A deep river sways for a long while after it has filled, and may have been left at the bottom of a swing. Whatever is open to the sea stands at least as high as the sea does.
            var up = new Queue<int>(Enumerable.Range(0, h.Length).Where(i => _marine[i] && Beside(i).Any(j => !_marine[j] && h[j] < s.Sea)));
            while (up.TryDequeue(out var c))
                foreach (var i in Beside(c))
                    if (!_marine[i] && h[i] + _depth[i] < s.Sea - .001f) { _depth[i] = s.Sea - h[i]; up.Enqueue(i); }
            for (var i = 0; i < h.Length; i++)
            {
                if (_marine[i]) continue;
                if (_depth[i] <= .015f) { _depth[i] = 0; continue; }
                (east[i], south[i]) = Speed(i);
                fresh[i] = 1;
            }
            // Out into the sea the current goes on, spreading and dying away: each point of the sea takes what its neighbours nearer the mouth have.
            var reach = Math.Max(3, (int)(45 / cell));
            var edge = Enumerable.Range(0, h.Length).Where(i => _marine[i] && Beside(i).Any(j => fresh[j] >= 1 && _depth[j] > 0)).ToList();
            for (var ring = 1; ring <= reach && edge.Count > 0; ring++)
            {
                var values = edge.Select(i =>
                {
                    float u = 0, v = 0, count = 0, most = 0;
                    foreach (var j in Beside(i)) if (fresh[j] > 0) { u += east[j]; v += south[j]; most = MathF.Max(most, fresh[j]); count++; }
                    return (u / count * .95f, v / count * .95f, MathF.Max(0, most - 1f / reach));
                }).ToList();
                for (var k = 0; k < edge.Count; k++) (east[edge[k]], south[edge[k]], fresh[edge[k]]) = values[k];
                edge = [.. edge.SelectMany(i => Beside(i).ToArray()).Where(i => _marine[i] && fresh[i] <= 0).Distinct()];
            }
            var courses = new List<(IReadOnlyList<Vector3>, IReadOnlyList<float>)>();
            foreach (var (line, widths) in _courses)
            {
                var (points, wide) = (new List<Vector3>(), new List<float>());
                for (var k = 0; k < line.Length; k++)
                {
                    var i = (int)(line[k].Y + .5f) * n + (int)(line[k].X + .5f);
                    if (_marine[i]) break;
                    points.Add(new(line[k].X, h[i] + _depth[i], line[k].Y));
                    wide.Add(widths[k]);
                }
                if (points.Count >= 4) courses.Add((points, wide));
            }
            return new RiverFlowResult { Courses = courses, Side = n, Cell = cell, Ground = h, Depth = _depth, East = east, South = south, Fresh = fresh, Marine = _marine, Inflow = _inflow, Outflow = _outflow };

            IEnumerable<int> Beside(int i)
            {
                int x = i % n, z = i / n;
                if (x > 0) yield return i - 1;
                if (x < n - 1) yield return i + 1;
                if (z > 0) yield return i - n;
                if (z < n - 1) yield return i + n;
            }
        }
    }
}
