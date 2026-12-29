using System.Numerics;

namespace Geewiz;

public static partial class LivingLand
{
    sealed partial class World
    {
        // What the drops of the last rounds left behind for the next to feel: water passing (square metres of rained-on land) and the way it was going.
        float[] _water = [], _goX = [], _goZ = [];
        float[] _level = [];                 // the surface water would stand at: the ground, or a lake's top
        public float[] Lake = [];            // depth of standing water
        public float[] Wet = [];             // how damp the ground stays, 0..1
        public float[] Shock = [];           // metres the ground moved lately: what topples trees
        int[] _to = [], _order = [];         // the neighbour each point drains to, and an order with those first
        bool[] _marine = [], _closed = [];
        float[] _pick = [], _room = [], _newH = [];

        const int Kinds = 3;                 // what water carries: gravel, sand and silt (humus goes as silt)
        const float RainUnit = 256;          // a drop counts as this many whole units, so sums don't depend on which core did them
        const byte Stop = 9;                 // the end of a drop's recorded path
        const float SoilUnit = 1e-6f;        // and what it drops, in millionths of a metre

        /// <summary>Rained-on land (square metres) it takes before water gathers into something that cuts.</summary>
        float Head => MathF.Max(260, 3 * CellArea);

        void AllocateWater()
        {
            var n = N * N;
            (_water, _goX, _goZ, _level) = (new float[n], new float[n], new float[n], new float[n]);
            (Lake, Wet, Shock, _room, _newH) = (new float[n], new float[n], new float[n], new float[n], new float[n]);
            (_to, _order, _marine, _closed) = (new int[n], new int[n], new bool[n], new bool[n]);
            _pick = new float[n * Kinds];
            Array.Fill(Wet, .4f);
        }

        float[][] SaveWater() => [_water, _goX, _goZ, Wet];

        void LoadWater(Func<float[], int, int, float> read, float[][] was) => Rows(z =>
        {
            for (var x = 0; x < N; x++)
            {
                var i = z * N + x;
                (_water[i], _goX[i], _goZ[i], Wet[i]) = (read(was[0], x, z), read(was[1], x, z), read(was[2], x, z), read(was[3], x, z));
            }
        });

        /// <summary>
        /// Finds the level water would stand at everywhere and where each point spills to, by flooding in from the edges and the sea, lowest first. A drop that would be stuck in a hollow
        /// follows this across the lake to its outlet instead of ending there, which is what lets big rivers form.
        /// </summary>
        void Flood()
        {
            Array.Clear(_closed);
            Array.Clear(_marine);
            var open = new PriorityQueue<int, float>(N * 4);
            var flat = new Queue<int>();
            var count = 0;
            for (var k = 0; k < N; k++)
                foreach (var i in (ReadOnlySpan<int>)[k, N * (N - 1) + k, k * N, k * N + N - 1])
                {
                    if (_closed[i]) continue;
                    _closed[i] = true;
                    _to[i] = -1;
                    _marine[i] = H[i] < _sea;
                    _level[i] = MathF.Max(H[i], _sea);
                    open.Enqueue(i, _level[i]);
                }
            var step = 2e-4f * MathF.Sqrt(Cell);
            while (flat.Count > 0 || open.Count > 0)
            {
                var c = flat.Count > 0 ? flat.Dequeue() : open.Dequeue();
                _order[count++] = c;
                int cx = c % N, cz = c / N;
                foreach (var (dx, dz, _) in Around)
                {
                    int x = cx + dx, z = cz + dz;
                    if ((uint)x >= (uint)N || (uint)z >= (uint)N) continue;
                    var i = z * N + x;
                    if (_closed[i]) continue;
                    _closed[i] = true;
                    _to[i] = c;
                    if (_marine[c] && H[i] < _sea)
                    {
                        // The sea is one level, reached from the edge: water that gets to it has arrived.
                        _marine[i] = true;
                        _level[i] = _sea;
                        flat.Enqueue(i);
                    }
                    else if (H[i] <= _level[c])
                    {
                        _level[i] = _level[c] + step * (.3f + .7f * Hashing.Unit(Hashing.Mix((uint)i + 77u)));
                        flat.Enqueue(i);
                    }
                    else { _level[i] = H[i]; open.Enqueue(i, H[i]); }
                }
            }
            Rows(z =>
            {
                for (var i = z * N; i < (z + 1) * N; i++)
                {
                    var depth = _level[i] - H[i];
                    Lake[i] = _marine[i] ? 0 : depth > .08f ? depth : 0;
                }
            });
        }

        /// <summary>A drop on its way: where it is, which way it is going, and how many steps it has gone into the sea.</summary>
        struct Drop { public float X, Z, DirX, DirZ; public int At, Marine; public uint Hash; }

        /// <summary>
        /// Moves a drop to the next point: downhill, but carrying on the way it was going and drawn along by the current other drops left. It never goes to a higher level,
        /// so it always gets somewhere. False when it has left the map or is far out to sea.
        /// </summary>
        bool Step(ref Drop d)
        {
            var i = d.At;
            int x = i % N, z = i / N;
            if (x == 0 || z == 0 || x == N - 1 || z == N - 1) return false;
            if (_marine[i])
            {
                // Carries straight on and spreads out, dropping its load as it goes.
                if (++d.Marine > 14) return false;
                var turn = (Hashing.Unit(Hashing.Mix(d.Hash + (uint)d.Marine * 7919u)) - .5f) * 1.1f;
                (d.DirX, d.DirZ) = (d.DirX - d.DirZ * turn, d.DirZ + d.DirX * turn);
            }
            else
            {
                float gx = (_level[i - 1] - _level[i + 1]) / (2 * Cell), gz = (_level[i - N] - _level[i + N]) / (2 * Cell);
                var fall = MathF.Sqrt(gx * gx + gz * gz);
                // On a steep slope gravity decides; on a flat valley floor the water's own way matters more.
                var keep = _s.Momentum / (1 + fall * 22);
                if (fall > 1e-9f) { gx /= fall; gz /= fall; }
                var way = _goX[i] * d.DirX + _goZ[i] * d.DirZ;
                var pull = _s.Momentum * MathF.Max(0, way) * 1.3f / (1 + fall * 10);
                d.DirX = gx + d.DirX * keep + _goX[i] * pull;
                d.DirZ = gz + d.DirZ * keep + _goZ[i] * pull;
            }
            var most = MathF.Max(MathF.Abs(d.DirX), MathF.Abs(d.DirZ));
            if (most > 1e-9f)
            {
                var length = MathF.Sqrt(d.DirX * d.DirX + d.DirZ * d.DirZ);
                float nx = Math.Clamp(d.X + d.DirX / most, 0, N - 1), nz = Math.Clamp(d.Z + d.DirZ / most, 0, N - 1);
                // Never more than one point over: on the line between two, rounding can otherwise make it two.
                int toX = Math.Clamp((int)(nx + .5f), x - 1, x + 1), toZ = Math.Clamp((int)(nz + .5f), z - 1, z + 1);
                var j = toZ * N + toX;
                if (j != i && (_marine[i] || _level[j] < _level[i]))
                {
                    (d.X, d.Z, d.At) = (nx, nz, j);
                    d.DirX /= length;
                    d.DirZ /= length;
                    return true;
                }
            }
            if (_marine[i]) return false;
            var to = _to[i];
            if (to < 0) return false;
            float tx = to % N - x, tz = to / N - z, far = MathF.Sqrt(tx * tx + tz * tz);
            // Turned aside by a bank: it goes the way the ground spills, keeping some of its swing.
            (d.X, d.Z, d.At, d.DirX, d.DirZ) = (to % N, to / N, to, tx / far, tz / far);
            return true;
        }

        Drop Start(int k, int stride, uint salt)
        {
            // One drop somewhere in every run of points, so rain is even without falling in lines.
            var hash = Hashing.Hash(k, 0, 0, salt);
            var i = Math.Min(k * stride + (int)(Hashing.Unit(hash) * stride), H.Length - 1);
            return new Drop { At = i, X = i % N, Z = i / N, Hash = hash };
        }

        /// <summary>
        /// Rain, once: the drops run down ground that stands still, first to find where water goes, then along the very same paths carrying what it cuts.
        /// </summary>
        void Flow(int round, float years)
        {
            _cancel.ThrowIfCancellationRequested();
            Drain();
            Flood();
            // Enough drops that a stream just big enough to cut sees a few every round; on fine grids that is far fewer than one a point.
            var stride = Math.Max(1, (int)MathF.Round(Math.Clamp(Head / CellArea / 3, 2, 16) / Math.Clamp(_s.Drops, .1f, 8)));
            var drops = (H.Length + stride - 1) / stride;
            var perDrop = CellArea * stride / RainUnit;                 // square metres one unit stands for
            var salt = Seed(round, 0xA11);
            var teams = Math.Clamp(Environment.ProcessorCount, 1, 12);

            // Where the water goes. Whole numbers, a set for each core, added up at the end.
            var sums = new int[teams][];
            var paths = new byte[teams][];
            Jobs.ParallelFor(0, teams, t =>
            {
                var sum = new int[H.Length * 3];
                sums[t] = sum;
                // The way each drop went, a byte a step (which neighbour), so the second pass follows it instead of working it out again.
                var (path, steps) = (new byte[1 << 16], 0);
                for (var k = (int)((long)drops * t / teams); k < (int)((long)drops * (t + 1) / teams); k++)
                {
                    var d = Start(k, stride, salt);
                    var weight = (int)(_rain[d.At] * RainUnit);
                    if (weight <= 0) continue;
                    while (true)
                    {
                        var was = d.At;
                        var i = was * 3;
                        sum[i] += weight;
                        var moving = Step(ref d);
                        if (steps == path.Length) Array.Resize(ref path, steps * 2);
                        path[steps++] = moving ? (byte)((d.At / N - was / N + 1) * 3 + d.At % N - was % N + 1) : Stop;
                        sum[i + 1] += (int)(d.DirX * weight);
                        sum[i + 2] += (int)(d.DirZ * weight);
                        if (!moving) break;
                    }
                }
                paths[t] = path;
            });
            var passed = new int[H.Length];
            var rate = round == 0 ? 1 : .3f;
            float[] nextX = new float[H.Length], nextZ = new float[H.Length];
            Rows(z =>
            {
                for (var i = z * N; i < (z + 1) * N; i++)
                {
                    int w = 0, mx = 0, mz = 0;
                    foreach (var sum in sums) { w += sum[i * 3]; mx += sum[i * 3 + 1]; mz += sum[i * 3 + 2]; }
                    passed[i] = w;
                    var was = _water[i];
                    _water[i] += rate * (w * perDrop - was);
                    // The current: the way the water goes here, as strong as there is water enough to have one.
                    var strength = Maths.SmoothStep(8 * CellArea, 220 * CellArea, _water[i]);
                    float ux = w > 0 ? mx / (float)w * strength : 0, uz = w > 0 ? mz / (float)w * strength : 0;
                    nextX[i] = Maths.Lerp(_goX[i], ux, rate);
                    nextZ[i] = Maths.Lerp(_goZ[i], uz, rate);
                    // Rivers that swell onto a point drown what grows there.
                    if (_water[i] > was * 1.5f + 6000) Shock[i] += .5f;
                }
            });

            Cut(years, passed, nextX, nextZ);
            Carry(years, passed, sums, paths, drops, stride, salt, teams);
            (_goX, _goZ) = (nextX, nextZ);
            Damp();
        }

        /// <summary>The map's edge is where water leaves: each edge point is kept just below the ground inside it.</summary>
        void Drain()
        {
            void Lower(int edge, int inland)
            {
                var by = H[edge] - (H[inland] - .01f * Cell);
                if (by <= 0 || H[edge] < _sea) return;
                var left = by;
                while (left > Trace && _count[edge] > 0) left -= TakeTop(edge, left);
                if (left > 0) _rock[edge] -= left;
                H[edge] -= by;
                _exported += by * CellArea;
            }
            for (var k = 0; k < N; k++)
            {
                var c = Math.Clamp(k, 1, N - 2);
                Lower(k, N + c);
                Lower(N * (N - 1) + k, N * (N - 2) + c);
                Lower(k * N, c * N + 1);
                Lower(k * N + N - 1, c * N + N - 2);
            }
        }

        /// <summary>
        /// How much the water cuts from every point: stream power (the more water and the steeper, the faster), solved from the outlet up so no step is too long to be stable. It goes down
        /// through the layers there, quickly in loose ground and slowly in rock, and roots hold it back. What is cut waits for the drops passing to take it.
        /// </summary>
        void Cut(float years, int[] passed, float[] goX, float[] goZ)
        {
            Array.Clear(_pick);
            var k = 1.0e-4f * _s.Softness * years;
            for (var o = 0; o < _order.Length; o++)
            {
                var i = _order[o];
                var to = _to[i];
                var h = H[i];
                _newH[i] = h;
                if (to < 0 || passed[i] <= 0 || _marine[i] || Lake[i] > 0) continue;
                // Under plants the rain soaks in, and it takes more water before it gathers into a rill.
                var power = _water[i] - Head * (1 + 3 * Cover[i]);
                if (power <= 0) continue;
                var foot = MathF.Max(_newH[to], Lake[to] > 0 || _marine[to] ? _level[to] : float.MinValue);
                if (foot >= h) continue;
                var far = (Math.Abs(i % N - to % N) + Math.Abs(i / N - to / N) == 2 ? 1.4142135f : 1) * Cell;
                var push = k * MathF.Sqrt(power) / far;
                var held = (1 - .8f * Cover[i]) * (1 - _shelter[i]);          // roots, and rocks it has to go round
                var time = 1f;
                var at = i * Kinds;
                var guard = 0;
                while (time > .01f && h - foot > 1e-4f && guard++ < 24)
                {
                    var bare = _count[i] == 0;
                    var layer = i * Deep + _count[i] - 1;
                    var ease = bare ? 1 / Hardness(i, h) : Loose[(int)_kind[layer]] * held;
                    var f = push * ease * time;
                    var cut = (h - foot) * f / (1 + f);
                    if (bare)
                    {
                        // A round's cut in rock is checked bed by bed, so a hard bed stops it when it is reached.
                        var step = MathF.Min(cut, _s.BedThickness > 0 ? _s.BedThickness * .15f : cut);
                        time *= 1 - (cut > 1e-6f ? step / cut : 1);
                        _rock[i] -= step;
                        h -= step;
                        _pick[at] += step * .4f;
                        _pick[at + 1] += step * .33f;
                        _pick[at + 2] += step * .27f;
                        if (step >= cut) break;
                    }
                    else
                    {
                        var kind = Math.Min((int)_kind[layer], Kinds - 1);
                        var had = _thick[layer];
                        var took = TakeTop(i, cut);
                        _pick[at + kind] += took;
                        h -= took;
                        if (took < had - Trace) break;
                        time *= 1 - Math.Clamp(cut > 0 ? had / cut : 1, 0, 1);
                    }
                }
                _newH[i] = h;
            }

            // Banks: water that is heading into higher ground eats it, and carries it off from its own bed.
            if (_s.BankErosion > 0)
                for (var o = 0; o < _order.Length; o++)
                {
                    var i = _order[o];
                    if (passed[i] <= 0 || _water[i] < 9000 || _marine[i] || Lake[i] > 0 || Edge(i)) continue;
                    float ux = goX[i], uz = goZ[i];
                    var reach = 2.4e-4f * _s.BankErosion * _s.Softness * MathF.Sqrt(_water[i]) * years / Cell;
                    foreach (var (dx, dz, far) in Around)
                    {
                        var j = i + dz * N + dx;
                        if (Edge(j)) continue;
                        var bank = _newH[j] - _newH[i];
                        if (bank < .15f) continue;
                        var into = (ux * dx + uz * dz) / far;
                        // Some wear on both sides, most on the outside of a bend.
                        var attack = .06f + MathF.Max(0, into - .25f);
                        if (into < -.3f) continue;
                        var bare = _count[j] == 0;
                        var ease = bare ? .16f / Hardness(j, _newH[j]) : 1 - .75f * Cover[j];
                        var take = bank * Math.Clamp(reach * attack * ease, 0, .35f);
                        if (take < 1e-4f) continue;
                        if (bare)
                        {
                            _rock[j] -= take;
                            _pick[i * Kinds] += take * .5f;
                            _pick[i * Kinds + 1] += take * .5f;
                        }
                        else
                        {
                            var kind = Math.Min((int)_kind[j * Deep + _count[j] - 1], Kinds - 1);
                            take = TakeTop(j, take);
                            _pick[i * Kinds + kind] += take;
                        }
                        _newH[j] -= take;
                        Shock[j] += take;
                    }
                }

            // How much each point has room for: up to its lake's surface or the sea's, or part way to the ground that drains into it.
            Array.Fill(_room, float.MaxValue);
            for (var o = 0; o < _order.Length; o++)
            {
                var i = _order[o];
                if (_to[i] >= 0) _room[_to[i]] = MathF.Min(_room[_to[i]], MathF.Max(0, _newH[i] - _newH[_to[i]]));
            }
            Rows(z =>
            {
                for (var i = z * N; i < (z + 1) * N; i++)
                    _room[i] = Edge(i) ? 0 : _marine[i] ? MathF.Max(0, _sea - .5f - _newH[i]) * .5f : Lake[i] > 0 ? Lake[i] * .7f : _room[i] == float.MaxValue ? 0 : MathF.Min(_room[i] * .5f, 1.5f);
            });
        }

        /// <summary>The same drops again, each taking its share of what was cut where it passes and dropping what it can no longer carry: gravel first, silt last.</summary>
        void Carry(float years, int[] passed, int[][] sums, byte[][] paths, int drops, int stride, uint salt, int teams)
        {
            var lost = new long[teams];
            var wear = 1 - MathF.Exp(-Cell / 700);
            // How much each square metre's rain can carry in the round, for each unit of slope: a great deal of silt, little gravel.
            float gravel = .011f * years, sand = .05f * years, silt = .5f * years;
            Jobs.ParallelFor(0, teams, t =>
            {
                var laid = sums[t];
                var (path, step) = (paths[t], 0);
                Array.Clear(laid);
                Span<float> load = stackalloc float[Kinds];
                Span<float> able = stackalloc float[Kinds];
                Span<float> settle = stackalloc float[Kinds];
                var gone = 0.0;
                for (var k = (int)((long)drops * t / teams); k < (int)((long)drops * (t + 1) / teams); k++)
                {
                    var i = Start(k, stride, salt).At;
                    var weight = (int)(_rain[i] * RainUnit);
                    if (weight <= 0) continue;
                    load.Clear();
                    var rained = weight * CellArea * stride / RainUnit;
                    while (true)
                    {
                        var share = weight / (float)Math.Max(passed[i], 1);
                        // Stones knock together and wear down as they travel, so it is sand and silt that get far.
                        var worn = load[0] * wear;
                        load[0] -= worn;
                        load[1] += worn * .5f;
                        load[2] += worn * .5f;
                        for (var c = 0; c < Kinds; c++) load[c] += _pick[i * Kinds + c] * CellArea * share;
                        var total = load[0] + load[1] + load[2];
                        if (total > 1e-6f && _room[i] > 0)
                        {
                            if (_marine[i] || Lake[i] > 0) { able.Clear(); settle[0] = .9f; settle[1] = .45f; settle[2] = .09f; }
                            else
                            {
                                var to = _to[i];
                                var slope = to < 0 ? 0 : MathF.Max(0, H[i] - H[to]) / Cell;
                                var deep = MathF.Pow(MathF.Max(_water[i], CellArea) * 1e-4f, .22f);        // big rivers carry more for the same slope
                                (able[0], able[1], able[2]) = (gravel * rained * slope * deep, sand * rained * slope * deep, silt * rained * (slope + .002f) * deep);
                                settle[0] = .35f; settle[1] = .16f; settle[2] = .05f;
                            }
                            var space = _room[i] * CellArea * share;
                            for (var c = 0; c < Kinds && space > 0; c++)
                            {
                                var drop = MathF.Min(MathF.Max(0, load[c] - able[c]) * settle[c], space);
                                var units = (int)(drop / CellArea / SoilUnit);
                                if (units <= 0) continue;
                                laid[i * 3 + c] += units;
                                drop = units * SoilUnit * CellArea;
                                load[c] = MathF.Max(0, load[c] - drop);
                                space -= drop;
                            }
                        }
                        var way = path[step++];
                        if (way == Stop) break;
                        i += (way / 3 - 1) * N + way % 3 - 1;
                    }
                    gone += load[0] + load[1] + load[2];
                }
                lost[t] = (long)(gone * 1000);
            });
            Rows(z =>
            {
                for (var i = z * N; i < (z + 1) * N; i++)
                {
                    H[i] = _newH[i];
                    for (var c = 0; c < Kinds; c++)
                    {
                        long units = 0;
                        foreach (var sum in sums) units += sum[i * 3 + c];
                        if (units == 0) continue;
                        var amount = units * SoilUnit;
                        Push(i, (GroundKind)c, amount);
                        H[i] += amount;
                        if (amount > .25f) Shock[i] += amount;
                    }
                }
            });
            _exported += lost.Sum() / 1000.0;
        }

        /// <summary>How damp the ground stays: water arriving against how fast it can leave, what the soil holds, and standing water close by.</summary>
        void Damp()
        {
            var near = new Field2D(N, N);
            for (var i = 0; i < H.Length; i++) near.Data[i] = Lake[i] > 0 ? 1 : Maths.SmoothStep(9000, 60_000, _water[i]);
            near.Blur(Math.Max(1, (int)MathF.Round(9 / Cell)), 2);
            Rows(z =>
            {
                for (var i = z * N; i < (z + 1) * N; i++)
                {
                    var index = MathF.Log(MathF.Max(_water[i], CellArea) / (Cell * (SlopeAt(i) + .015f)));     // the topographic wetness index
                    var held = 1f;
                    if (_count[i] == 0) held = .7f;
                    else held = _kind[i * Deep + _count[i] - 1] switch { GroundKind.Gravel => .72f, GroundKind.Sand => .78f, GroundKind.Silt => 1.08f, _ => 1.12f };
                    var damp = (.31f * MathF.Min(_rain[i], 2) + Math.Clamp((index - 3.5f) / 9, 0, 1) * (.3f + .5f * MathF.Min(_rain[i], 1.3f))) * held + .45f * MathF.Min(1, near.Data[i] * 1.6f);
                    Wet[i] = Lake[i] > 0 || _marine[i] ? 1 : Math.Clamp(damp, 0, 1);
                }
            });
        }
    }
}
