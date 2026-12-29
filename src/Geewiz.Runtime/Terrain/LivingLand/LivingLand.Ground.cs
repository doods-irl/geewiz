namespace Geewiz;

public static partial class LivingLand
{
    sealed partial class World
    {
        // Each point has a short stack of layers on its bedrock. The stack is a record: gravel under sand is an old river bed that a quieter river buried.
        const int Deep = 8;
        const float Trace = 1e-5f;
        float[] _rock = [], _thick = [];
        GroundKind[] _kind = [];
        byte[] _count = [];
        float[] _out = [];           // each neighbour's share of what leaves a point in one slide
        float[] _moved = [], _gone = [];

        // How much more easily running water lifts each kind than it cuts rock, and the slope (rise over run) each can stand at.
        static readonly float[] Loose = [3.2f, 9, 7, 5];
        static readonly float[] Stands = [.73f, .62f, .55f, .68f];

        void AllocateGround()
        {
            var n = N * N;
            (_rock, _thick, _kind, _count) = (new float[n], new float[n * Deep], new GroundKind[n * Deep], new byte[n]);
            (_out, _moved, _gone) = (new float[n * 8], new float[n * 4], new float[n]);
        }

        /// <summary>The ground at the start: rock, a skin of rotted rock, and any sand asked for.</summary>
        void LayGround() => Rows(z =>
        {
            Span<float> layers = stackalloc float[4];
            for (var x = 0; x < N; x++)
            {
                var i = z * N + x;
                layers.Clear();
                var hollow = .5f + .5f * _noise.Fbm(U(x) * _s.Width / 260, U(z) * _s.Width / 260, 61, 3);
                layers[0] = .25f * hollow;
                layers[1] = .1f + _s.StartingSand * Math.Clamp(hollow * 1.6f, 0, 2);
                layers[2] = .5f * hollow;
                SetGround(i, layers);
            }
        });

        /// <summary>Makes a point's stack from totals of each kind; the surface stays where it is and the rock is what is under them.</summary>
        void SetGround(int i, ReadOnlySpan<float> totals)
        {
            _count[i] = 0;
            var all = 0f;
            for (var k = 0; k < 4; k++) all += totals[k];
            _rock[i] = H[i] - all;
            for (var k = 0; k < 4; k++) if (totals[k] > 0) Push(i, (GroundKind)k, totals[k]);
        }

        float[] GroundTotals()
        {
            var totals = new float[N * N * 4];
            Rows(z =>
            {
                for (var i = z * N; i < (z + 1) * N; i++)
                    for (var l = 0; l < _count[i]; l++) totals[i * 4 + (int)_kind[i * Deep + l]] += _thick[i * Deep + l];
            });
            return totals;
        }

        float LooseDepth(int i)
        {
            var sum = 0f;
            for (var l = 0; l < _count[i]; l++) sum += _thick[i * Deep + l];
            return sum;
        }

        /// <summary>Lays material on top (the surface height is the caller's to change).</summary>
        void Push(int i, GroundKind kind, float amount)
        {
            if (amount <= 0) return;
            int at = i * Deep, n = _count[i];
            if (n > 0 && _kind[at + n - 1] == kind) { _thick[at + n - 1] += amount; return; }
            if (n == Deep)
            {
                // Full: the two thinnest neighbours become one, named for the thicker. Old thin seams blur first, as they do in the ground.
                var (best, least) = (0, float.MaxValue);
                for (var l = 0; l < Deep - 1; l++)
                {
                    var both = _thick[at + l] + _thick[at + l + 1];
                    if (both < least) (best, least) = (l, both);
                }
                if (_thick[at + best + 1] > _thick[at + best]) _kind[at + best] = _kind[at + best + 1];
                _thick[at + best] = least;
                for (var l = best + 1; l < Deep - 1; l++) (_thick[at + l], _kind[at + l]) = (_thick[at + l + 1], _kind[at + l + 1]);
                n--;
                if (_kind[at + n - 1] == kind) { _thick[at + n - 1] += amount; _count[i] = (byte)n; return; }
            }
            (_thick[at + n], _kind[at + n]) = (amount, kind);
            _count[i] = (byte)(n + 1);
        }

        /// <summary>Adds material straight onto the bedrock, under everything else.</summary>
        void PushUnder(int i, GroundKind kind, float amount)
        {
            int at = i * Deep, n = _count[i];
            if (n == 0) { Push(i, kind, amount); return; }
            if (_kind[at] == kind || n == Deep) { _thick[at] += amount; return; }
            for (var l = n; l > 0; l--) (_thick[at + l], _kind[at + l]) = (_thick[at + l - 1], _kind[at + l - 1]);
            (_thick[at], _kind[at]) = (amount, kind);
            _count[i] = (byte)(n + 1);
        }

        /// <summary>Takes up to an amount off the top layer only, and says how much there was.</summary>
        float TakeTop(int i, float amount)
        {
            if (_count[i] == 0) return 0;
            var at = i * Deep + _count[i] - 1;
            if (_thick[at] - amount > Trace) { _thick[at] -= amount; return amount; }
            var had = _thick[at];
            _count[i]--;
            return had;
        }

        /// <summary>How resistant the bedrock is at a height: about 1, up to <see cref="LivingLandSettings.BedContrast"/> times that in a hard bed.</summary>
        float Hardness(int i, float height)
        {
            if (_s.BedThickness <= 0) return _rockKind[i];
            var t = (height + _tilt[i]) / _s.BedThickness;
            var bed = MathF.Floor(t);
            t -= bed;
            float Bed(float b) => Hashing.Hash01((int)b, 0, 0, (uint)_s.Seed + 5u);
            // Beds change over a tenth of their thickness, so a cliff's foot is not a step in the numbers.
            var own = Bed(bed);
            if (t > .9f) own = Maths.Lerp(own, Bed(bed + 1), (t - .9f) * 10);
            return _rockKind[i] * (1 + (_s.BedContrast - 1) * Maths.SmoothStep(.4f, .7f, own));
        }

        /// <summary>Rock rots into soil: fastest under a thin cover that holds water, hardly at all under a deep one. Dead leaves build humus where plants grow.</summary>
        void Weather(float years)
        {
            var rows = new double[N];
            Rows(z =>
            {
                for (var i = z * N; i < (z + 1) * N; i++)
                {
                    _gone[i] = 0;
                    var depth = LooseDepth(i);
                    var rot = 1.8e-4f * years / MathF.Sqrt(Hardness(i, _rock[i])) * MathF.Exp(-depth / .55f) * (.45f + .55f * MathF.Min(1, depth / .12f)) * (.4f + .6f * MathF.Min(_rain[i], 1.5f));
                    rot = MathF.Min(rot, .25f);
                    if (rot > Trace)
                    {
                        _rock[i] -= rot;
                        if (SlopeAt(i) > 1) _fell[i] += rot;
                        else _core[i] += rot;
                        // Steep faces shed blocks; gentle ground rots right through, to sand where the rock is coarse and to silt elsewhere.
                        PushUnder(i, SlopeAt(i) > 1 ? GroundKind.Gravel : _rockKind[i] > (_s.Rain < .5f ? .95f : 1.3f) ? GroundKind.Sand : GroundKind.Silt, rot);
                    }
                    // Waves wash the fines off a shore and leave sand.
                    if (MathF.Abs(H[i] - _sea) < 2.2f && _count[i] > 0 && _kind[i * Deep + _count[i] - 1] >= GroundKind.Silt) _kind[i * Deep + _count[i] - 1] = GroundKind.Sand;
                    if (!_s.Plants) continue;
                    var top = _count[i] > 0 && _kind[i * Deep + _count[i] - 1] == GroundKind.Humus ? _thick[i * Deep + _count[i] - 1] : 0;
                    var cover = Cover[i];
                    // Litter piles up to a depth where it rots as fast as it falls.
                    var goal = .45f * cover * (.5f + .7f * Wet[i]);
                    var change = (goal - top) * (1 - MathF.Exp(-years / 1500));
                    if (change > Trace) { Push(i, GroundKind.Humus, change); }
                    else if (change < -Trace && top > 0) change = -TakeTop(i, -change);
                    else change = 0;
                    _gone[i] = change;               // kept until every point has looked at its neighbours' heights
                    rows[z] += change;
                }
            });
            Rows(z => { for (var i = z * N; i < (z + 1) * N; i++) H[i] += _gone[i]; });
            _grown += rows.Sum() * CellArea;
        }

        /// <summary>Rise over run, from the points either side.</summary>
        float SlopeAt(int i)
        {
            int x = i % N, z = i / N;
            float gx = H[z * N + Math.Min(x + 1, N - 1)] - H[z * N + Math.Max(x - 1, 0)], gz = H[Math.Min(z + 1, N - 1) * N + x] - H[Math.Max(z - 1, 0) * N + x];
            return MathF.Sqrt(gx * gx + gz * gz) / (2 * Cell);
        }

        /// <summary>
        /// Slopes let go: ground moves to lower neighbours where it lies steeper than its material can stand, and soil creeps down any slope. A slide takes the top layer first and goes on
        /// down through whatever cannot hold that slope either, rock too, which falls as blocks and rubble. Every point first works out what leaves it, then gathers what comes, so the
        /// order does not matter.
        /// </summary>
        void Slide(float years)
        {
            var creep = MathF.Min(.02f * years / CellArea, .1f);
            Rows(z =>
            {
                Span<float> over = stackalloc float[8];
                for (var x = 0; x < N; x++)
                {
                    var i = z * N + x;
                    var row = _out.AsSpan(i * 8, 8);
                    var moved = _moved.AsSpan(i * 4, 4);
                    moved.Clear();
                    _gone[i] = 0;
                    // The steepest way down, as metres of fall for each metre along.
                    var steepest = 0f;
                    for (var k = 0; k < 8; k++)
                    {
                        var (dx, dz, far) = Around[k];
                        int px = x + dx, pz = z + dz;
                        over[k] = (uint)px >= (uint)N || (uint)pz >= (uint)N ? 0 : MathF.Max(0, (H[i] - H[pz * N + px]) / (far * Cell));
                        steepest = MathF.Max(steepest, over[k]);
                    }
                    if (steepest <= 1e-6f) continue;
                    var wet = H[i] < _sea ? .6f : 1;
                    float left = 0, least = steepest;
                    while (_count[i] > 0)
                    {
                        var kind = _kind[i * Deep + _count[i] - 1];
                        var stand = Stands[(int)kind] * (1 + .8f * Cover[i]) * (1 + .4f * _shelter[i]) * wet;     // roots tie loose ground together
                        var goes = (MathF.Max(0, steepest - stand) * .4f + steepest * creep) * Cell - left;
                        if (goes <= Trace) break;
                        least = MathF.Min(least, creep > 0 ? 0 : stand);
                        var had = _thick[i * Deep + _count[i] - 1];
                        var took = TakeTop(i, goes);
                        moved[(int)kind] += took;
                        left += took;
                        if (took < had) break;
                    }
                    if (_count[i] == 0)
                    {
                        var stand = (.54f + .22f * MathF.Min(Hardness(i, _rock[i]), 5)) * wet;
                        var goes = MathF.Max(0, steepest - stand) * .4f * Cell - left;
                        if (goes > Trace)
                        {
                            least = MathF.Min(least, stand);
                            _rock[i] -= goes;
                            _fell[i] += goes;
                            left += goes;
                            moved[0] += goes;
                        }
                    }
                    if (left <= 0) continue;
                    _gone[i] = left;
                    var sum = 0f;
                    for (var k = 0; k < 8; k++) { over[k] = MathF.Max(0, over[k] - least * .95f); sum += over[k]; }
                    for (var k = 0; k < 8; k++) row[k] = over[k] / sum;
                }
            });
            Rows(z =>
            {
                Span<float> come = stackalloc float[4];
                for (var x = 0; x < N; x++)
                {
                    var i = z * N + x;
                    come.Clear();
                    for (var k = 0; k < 8; k++)
                    {
                        var (dx, dz, _) = Around[k];
                        int px = x - dx, pz = z - dz;
                        if ((uint)px >= (uint)N || (uint)pz >= (uint)N) continue;
                        var from = pz * N + px;
                        if (_gone[from] <= 0) continue;
                        var share = _out[from * 8 + k];
                        for (var c = 0; c < 4; c++) come[c] += _moved[from * 4 + c] * share;
                    }
                    var change = -_gone[i];
                    for (var k = 0; k < 4; k++) if (come[k] > 0) { Push(i, (GroundKind)k, come[k]); change += come[k]; }
                    H[i] += change;
                    if (MathF.Abs(change) > .35f) Shock[i] += MathF.Abs(change);
                }
            });
        }

        int[] _settled = [];

        /// <summary>
        /// Wind moves dry bare sand in hops: a slab is lifted, carried downwind and dropped, more readily on sand than on rock and always in the shelter behind a crest. That alone
        /// makes dunes (after B. T. Werner's slab model), and plants stop it.
        /// </summary>
        void Blow(int round, float years)
        {
            var angle = _s.WindDegrees * MathF.PI / 180;
            var (wx, wz) = (MathF.Cos(angle), MathF.Sin(angle));
            var slab = MathF.Min(.09f * Cell, .35f);
            var passes = _s.Rain < .5f ? 9 : 2;
            const float unit = 1e-5f;
            if (_settled.Length != H.Length) _settled = new int[H.Length];

            bool Sheltered(float x, float z, float height)
            {
                for (var k = 1; k <= 7; k++)
                {
                    int px = (int)MathF.Round(x - wx * k), pz = (int)MathF.Round(z - wz * k);
                    if ((uint)px >= (uint)N || (uint)pz >= (uint)N) return false;
                    if (H[pz * N + px] - height > .27f * k * Cell) return true;
                }
                return false;
            }
            bool Bare(int i) => _count[i] > 0 && _kind[i * Deep + _count[i] - 1] == GroundKind.Sand && Cover[i] < .35f && Wet[i] < .62f && H[i] > _sea + .4f;

            for (var pass = 0; pass < passes; pass++)
            {
                Array.Clear(_settled);
                var salt = Seed(round * 16 + pass, 0xD0E5);
                var lifted = new float[H.Length];
                Rows(z =>
                {
                    for (var x = 0; x < N; x++)
                    {
                        var i = z * N + x;
                        if (!Bare(i) || Hashing.Hash01(x, z, 0, salt) > .55f * _s.Wind * (1 - 2.5f * Cover[i]) || Sheltered(x, z, H[i])) continue;
                        // Whole units of a hundredth of a millimetre, so every core's share adds up the same.
                        var parcel = (int)(MathF.Min(slab, _thick[i * Deep + _count[i] - 1]) / unit);
                        if (parcel <= 0) continue;
                        float px = x, pz = z;
                        var hop = 2.6f + 2 * Hashing.Hash01(x, z, 1, salt);
                        for (var jump = 0; jump < 60; jump++)
                        {
                            px += wx * hop;
                            pz += wz * hop + (Hashing.Hash01(x, z, 3 + jump, salt) - .5f) * .8f;
                            int qx = (int)MathF.Round(px), qz = (int)MathF.Round(pz);
                            if ((uint)qx >= (uint)N || (uint)qz >= (uint)N) break;            // blown off the map
                            var j = qz * N + qx;
                            var stays = Cover[j] > .35f || Lake[j] > 0 || H[j] < _sea ? 1 : _count[j] > 0 && _kind[j * Deep + _count[j] - 1] == GroundKind.Sand ? .62f : .38f;
                            if (Hashing.Hash01(x, z, 100 + jump, salt) > stays && !Sheltered(qx, qz, H[j])) continue;
                            Interlocked.Add(ref _settled[j], parcel);
                            break;
                        }
                        lifted[i] = parcel * unit;
                    }
                });
                double up = 0, down = 0;
                for (var i = 0; i < H.Length; i++)
                {
                    if (lifted[i] > 0) { var took = TakeTop(i, lifted[i]); H[i] -= took; up += took; }
                    if (_settled[i] > 0) { var fell = _settled[i] * unit; Push(i, GroundKind.Sand, fell); H[i] += fell; down += fell; }
                }
                _exported += (up - down) * CellArea;
                Slide(0);
            }
        }
    }
}
