using System.Numerics;
using System.Runtime.InteropServices;

namespace Geewiz;

/// <summary>
/// A sea made the way real ones are: not a few waves added together but thousands, each its own length and direction, with the energy spread over them by a wind-sea spectrum
/// (Phillips) and every one travelling at the speed deep water gives its length (ω = √(g·k)), so long swells outrun short ripples and the surface keeps changing instead of sliding
/// along. Summed with an inverse FFT (Tessendorf, "Simulating Ocean Water"), the same family of technique Sea of Thieves uses. Each point is also pushed sideways towards the crests
/// ("choppiness"), which sharpens the crests and flattens the troughs, and where the pushing bunches the surface up so much that it would fold (the Jacobian of the push drops
/// below 1) there is foam, which then lingers and spreads.
/// </summary>
/// <remarks>
/// Two cascades cover the lengths: a big tile of long waves and a small tile, eight times finer, of the short ones (the spectrum is split between them with a cross-fade, so no length is
/// counted twice or left out). The result is the same everywhere for the same <see cref="WaveSettings"/>, seed and time, so a boat, a script and the shader agree on where the
/// surface is, and so would two machines. The shader reads float textures (<see cref="Displacement"/>: sideways, up, sideways, foam; <see cref="Slopes"/>: how steep, east and south),
/// and <see cref="SurfaceAt"/> reads the same numbers for physics.
/// </remarks>
public sealed class Ocean
{
    public const int CascadeCount = 2;

    /// <summary>The time steps the sea moves in: the waves are worked out this many times a second, however often someone asks.</summary>
    public const float StepsPerSecond = 60;

    public const float Gravity = 9.81f;

    readonly Cascade[] _cascades = new Cascade[CascadeCount];
    readonly object _lock = new();
    long _step = long.MinValue;

    /// <summary>What shapes the sea. Its amplitude is the height of the tallest waves; its length the distance between the crests of the biggest.</summary>
    public WaveSettings Waves { get; }

    /// <summary>The same seed always gives the same sea.</summary>
    public int Seed { get; }

    /// <summary>How many points each tile has a side (a power of two).</summary>
    public int Resolution { get; }

    /// <summary>The time the sea is at now, in seconds (a multiple of 1/<see cref="StepsPerSecond"/>), or NaN before the first <see cref="Update"/>.</summary>
    public float Time => _step == long.MinValue ? float.NaN : _step / StepsPerSecond;

    /// <summary>How wide each cascade's tile is, in metres: the big one first.</summary>
    public float TileSize(int cascade) => _cascades[cascade].Tile;

    /// <summary>A cascade's displacement texture, for the shader: red the sideways push east, green the height, blue the sideways push south, alpha the foam (0 to 1).</summary>
    public Texture Displacement(int cascade) => _cascades[cascade].DisplacementTexture;

    /// <summary>A cascade's slopes: red the rise per metre going east, green going south (of the surface as it is after the sideways push). The first cascade's blue and alpha carry the second's.</summary>
    public Texture Slopes(int cascade) => _cascades[cascade].SlopeTexture;

    /// <summary>The names the textures are known by (see <see cref="Textures.AddEmbedded"/>).</summary>
    public string DisplacementKey(int cascade) => _cascades[cascade].DisplacementKey;
    public string SlopeKey(int cascade) => _cascades[cascade].SlopeKey;

    /// <summary>The standard deviation of the wave height the spectrum was scaled to, in metres (the tallest waves are about 2.6 times this).</summary>
    public float HeightDeviation { get; }

    /// <summary>How steep the short waves' tile is on the whole (the root mean square of its slope). The shader lays smaller copies of that tile over the sea as ripples, and divides by this to make them as steep as asked for.</summary>
    public float FineSteepness { get; private set; }

    public Ocean(in WaveSettings settings, int seed, int resolution = 128)
    {
        Waves = settings;
        Seed = seed;
        Resolution = (int)BitOperations.RoundUpToPowerOf2((uint)Math.Clamp(resolution, 16, 512));
        var length = MathF.Max(settings.Length, 0.5f);
        // The big tile holds sixteen of the biggest waves (it must hold whole waves and enough different ones, or the pattern shows); the small one is eight times finer.
        var big = MathF.Max(length * 16, 40);
        var tiles = new[] { big, big / 8 };
        var nyquistBig = MathF.PI * Resolution / tiles[0];             // the shortest wave the big tile can hold has half a wave a point
        var nyquistSmall = MathF.PI * Resolution / tiles[1];
        var split = nyquistBig * 0.55f;                                // where the big tile hands over to the small
        var direction = settings.Direction * MathF.PI / 180;
        var wind = new Vector2(MathF.Sin(direction), -MathF.Cos(direction));
        var peak = MathF.Tau / length;
        var l = 1 / (MathF.Sqrt(2) * peak);                            // puts the peak of the Phillips curve at the biggest wave's length
        var smooth = length / 160;

        // The spectrum: how much energy a wave of each length and direction carries. Both tiles are scaled together afterwards to the height asked for.
        float Spectrum(Vector2 k)
        {
            var kk = k.Length();
            if (kk < 1e-6f) return 0;
            var along = Vector2.Dot(k / kk, wind);
            var p = MathF.Exp(-1 / (kk * l * kk * l)) / (kk * kk * kk * kk) * along * along;
            if (along < 0) p *= 0.05f;                                 // waves running against the wind are weak
            return p * MathF.Exp(-kk * kk * smooth * smooth);          // and the tiniest ones are smoothed away
        }

        var raw = 0.0;
        for (var c = 0; c < CascadeCount; c++)
        {
            _cascades[c] = new Cascade(Resolution, tiles[c], c, seed);
            var big_ = c == 0;
            raw += _cascades[c].Prepare(Spectrum, k => Window(k, split, big_), (big_ ? nyquistBig : nyquistSmall) * 0.95f);
        }
        // The amplitude asked for is the height of the tallest wave: with thousands of waves, that is about 2.6 standard deviations above the mean.
        var wanted = MathF.Max(settings.Amplitude, 1e-4f) / 2.6f;
        var scale = (float)(wanted / Math.Sqrt(Math.Max(raw, 1e-20)));
        foreach (var cascade in _cascades) cascade.Scale(scale);
        HeightDeviation = wanted;
    }

    /// <summary>How much of a wave number belongs to a cascade: the big tile has the long waves, the small one the short, cross-faded round the split.</summary>
    static float Window(float k, float split, bool big)
    {
        var s = Math.Clamp((k - split / 1.5f) / (split * 1.5f - split / 1.5f), 0f, 1f);
        s = s * s * (3 - 2 * s);
        return big ? MathF.Cos(s * MathF.PI / 2) : MathF.Sin(s * MathF.PI / 2);
    }

    /// <summary>Moves the sea to a time (in seconds). Does nothing when it is already there (to the nearest 1/<see cref="StepsPerSecond"/>).</summary>
    public void Update(float time)
    {
        var step = (long)MathF.Floor(time * StepsPerSecond);
        lock (_lock)
        {
            if (step == _step) return;
            var dt = _step == long.MinValue ? 10f : MathF.Abs(step - _step) / StepsPerSecond;
            _step = step;
            using var timed = Profiler.Scope("Ocean waves");
            var t = step / StepsPerSecond * Waves.Speed;
            var choppiness = Math.Clamp(Waves.Choppiness, 0, 1.2f) * 1.6f;     // 1 pushes every wave sideways by 1.6 times its own height: crests sharp, the biggest just breaking
            System.Threading.Tasks.Parallel.For(0, CascadeCount, c => _cascades[c].Evaluate(t, choppiness, dt));
            // The short waves' slopes also go in the blue and alpha of the long waves' picture, so the shader reads both from one texture slot.
            var into = _cascades[0].SlopeTexture;
            var from = _cascades[1].SlopeTexture.Floats!;
            var steep = 0.0;
            for (var i = 0; i < from.Length; i += 4)
            {
                into.Floats![i + 2] = from[i];
                into.Floats[i + 3] = from[i + 1];
                steep += from[i] * from[i] + from[i + 1] * from[i + 1];
            }
            FineSteepness = (float)Math.Sqrt(steep / (from.Length / 4));
            into.Touch();
        }
    }

    /// <summary>
    /// Where the surface is over a point of the world: its height above the still level and the way it faces. The sea pushes points sideways, so this finds the point that ends up
    /// here (six rounds of looking where it came from) and reads that point's height. <see cref="Update"/> first, to the time wanted.
    /// </summary>
    public (float Height, Vector3 Normal) SurfaceAt(float x, float z, float share = 1)
    {
        float px = x, pz = z;
        lock (_lock)
        {
            for (var i = 0; i < 6; i++)
            {
                var (dx, _, dz, _, _) = Sample(px, pz);
                px = x - dx * share;
                pz = z - dz * share;
            }
            var (_, h, _, sx, sz) = Sample(px, pz);
            return (h * share, Vector3.Normalize(new Vector3(-sx * share, 1, -sz * share)));
        }
    }

    /// <summary>How far the sea pushes a point of still water sideways (x and z) and up (summed over the cascades).</summary>
    public (float Dx, float Height, float Dz) PushAt(float x, float z)
    {
        lock (_lock)
        {
            var (dx, h, dz, _, _) = Sample(x, z);
            return (dx, h, dz);
        }
    }

    (float Dx, float H, float Dz, float Sx, float Sz) Sample(float x, float z)
    {
        float dx = 0, h = 0, dz = 0, slopeX = 0, slopeZ = 0;
        foreach (var cascade in _cascades)
        {
            cascade.Read(x, z, out var a, out var b, out var c, out var sx, out var sz);
            dx += a; h += b; dz += c; slopeX += sx; slopeZ += sz;
        }
        return (dx, h, dz, slopeX, slopeZ);
    }

    /// <summary>The foam at a point of still water, from 0 to 1 (the most of any cascade).</summary>
    public float FoamAt(float x, float z)
    {
        lock (_lock) return _cascades.Max(c => c.Foam(x, z));
    }

    // ---------------------------------------------------------------- shared cache

    static readonly List<(Key Key, Ocean Ocean)> Cache = [];
    readonly record struct Key(WaveSettings Waves, int Seed, int Resolution);

    /// <summary>The sea for these settings: the same one is shared by everything that asks (the FFTs are worked out once a step however many waters and boats there are).</summary>
    public static Ocean For(in WaveSettings settings, int seed, int resolution)
    {
        var key = new Key(settings, seed, resolution);
        lock (Cache)
        {
            for (var i = 0; i < Cache.Count; i++)
                if (Cache[i].Key == key)
                {
                    var found = Cache[i];
                    Cache.RemoveAt(i);
                    Cache.Add(found);                                   // most recently used last
                    return found.Ocean;
                }
            var ocean = new Ocean(settings, seed, resolution);
            Cache.Add((key, ocean));
            while (Cache.Count > 6)
            {
                var old = Cache[0].Ocean;
                Cache.RemoveAt(0);
                old.Release();
            }
            return ocean;
        }
    }

    void Release()
    {
        foreach (var cascade in _cascades) cascade.Release();
    }

    // ---------------------------------------------------------------- one tile

    sealed class Cascade
    {
        readonly int _n;
        readonly float[] _h0Re, _h0Im, _omega, _kx, _kz, _kLen;
        readonly float[] _aRe, _aIm, _bRe, _bIm, _cRe, _cIm;
        readonly float[] _foam, _fresh, _next;
        readonly float[] _a, _b;
        readonly Fft _fft;
        public readonly float Tile;
        public readonly string DisplacementKey = $"ocean:{Guid.NewGuid():N}:d", SlopeKey = $"ocean:{Guid.NewGuid():N}:s";
        public readonly Texture DisplacementTexture, SlopeTexture;
        readonly int _index, _seed;

        public Cascade(int n, float tile, int index, int seed)
        {
            (_n, Tile, _index, _seed) = (n, tile, index, seed);
            var size = n * n;
            _h0Re = new float[size]; _h0Im = new float[size]; _omega = new float[size]; _kx = new float[size]; _kz = new float[size]; _kLen = new float[size];
            _aRe = new float[size]; _aIm = new float[size]; _bRe = new float[size]; _bIm = new float[size]; _cRe = new float[size]; _cIm = new float[size];
            _foam = new float[size]; _fresh = new float[size]; _next = new float[size];
            _a = new float[size * 4]; _b = new float[size * 4];
            _fft = Fft.For(n);
            DisplacementTexture = Texture.OfFloats($"ocean displacement {index}", n, n, _a);
            SlopeTexture = Texture.OfFloats($"ocean slopes {index}", n, n, _b);
            Textures.AddEmbedded(DisplacementKey, DisplacementTexture);
            Textures.AddEmbedded(SlopeKey, SlopeTexture);
        }

        public void Release()
        {
            Textures.RemoveEmbedded(DisplacementKey);
            Textures.RemoveEmbedded(SlopeKey);
        }

        /// <summary>Draws the starting amplitudes for every wave the tile holds. Returns the variance they add up to (before scaling).</summary>
        public double Prepare(Func<Vector2, float> spectrum, Func<float, float> window, float cutoff)
        {
            var dk = MathF.Tau / Tile;
            var rng = new Gaussian((ulong)(uint)_seed * 2654435761UL + (ulong)_index * 0x9E3779B97F4A7C15UL + 1);
            double variance = 0;
            for (var j = 0; j < _n; j++)
                for (var i = 0; i < _n; i++)
                {
                    var idx = j * _n + i;
                    var kx = (i <= _n / 2 ? i : i - _n) * dk;
                    var kz = (j <= _n / 2 ? j : j - _n) * dk;
                    var k = new Vector2(kx, kz);
                    var len = k.Length();
                    (_kx[idx], _kz[idx], _kLen[idx]) = (kx, kz, len);
                    _omega[idx] = MathF.Sqrt(Gravity * len);
                    var (g1, g2) = rng.Pair();                                // drawn for every wave, used or not, so the sea stays the same when a limit moves
                    if (len < 1e-6f || len > cutoff) continue;
                    var amplitude = MathF.Sqrt(MathF.Max(spectrum(k), 0)) * window(len) * dk;
                    _h0Re[idx] = g1 * amplitude * 0.70710678f;
                    _h0Im[idx] = g2 * amplitude * 0.70710678f;
                    variance += 2.0 * amplitude * amplitude;
                }
            return variance;
        }

        public void Scale(float factor)
        {
            for (var i = 0; i < _h0Re.Length; i++) { _h0Re[i] *= factor; _h0Im[i] *= factor; }
        }

        /// <summary>The tile at a time: three inverse FFTs (height and one push; the other push and the slope east; the slope south), then the foam and the textures.</summary>
        public void Evaluate(float t, float choppiness, float dt)
        {
            var n = _n;
            for (var j = 0; j < n; j++)
                for (var i = 0; i < n; i++)
                {
                    var idx = j * n + i;
                    var mi = ((n - j) % n) * n + (n - i) % n;                 // the wave going the other way
                    var (s, c) = MathF.SinCos(_omega[idx] * t);
                    // h(k,t) = h0(k) e^{iωt} + conj(h0(−k)) e^{−iωt}: the second half is what makes the sum real.
                    var hr = _h0Re[idx] * c - _h0Im[idx] * s + _h0Re[mi] * c - _h0Im[mi] * s;
                    var hi = _h0Re[idx] * s + _h0Im[idx] * c - _h0Re[mi] * s - _h0Im[mi] * c;
                    var len = _kLen[idx];
                    float ux = 0, uz = 0;
                    if (len > 1e-6f) { ux = _kx[idx] / len; uz = _kz[idx] / len; }
                    // Sideways push towards the crests: D = λ·i·(k/|k|)·h, so a point just past a crest is pulled back towards it.
                    var dxr = -choppiness * ux * hi; var dxi = choppiness * ux * hr;
                    var dzr = -choppiness * uz * hi; var dzi = choppiness * uz * hr;
                    // Slope: i·k·h.
                    var sxr = -_kx[idx] * hi; var sxi = _kx[idx] * hr;
                    var szr = -_kz[idx] * hi; var szi = _kz[idx] * hr;
                    // Two real fields F1 and F2 share one transform as F1 + i·F2 (their spectra are Hermitian, so the results come out as the real and imaginary parts).
                    _aRe[idx] = hr - dxi; _aIm[idx] = hi + dxr;               // height + i·pushX
                    _bRe[idx] = dzr - sxi; _bIm[idx] = dzi + sxr;             // pushZ + i·slopeX
                    _cRe[idx] = szr; _cIm[idx] = szi;                         // slopeZ
                }
            _fft.Inverse(_aRe, _aIm);
            _fft.Inverse(_bRe, _bIm);
            _fft.Inverse(_cRe, _cIm);
            // Now: _aRe height, _aIm push x, _bRe push z, _bIm slope x, _cRe slope z.

            // Foam: where the push bunches the surface up (the determinant of the push's Jacobian falls towards 0) a wave is about to break.
            var cell = Tile / n;
            for (var j = 0; j < n; j++)
                for (var i = 0; i < n; i++)
                {
                    int i1 = (i + 1) % n, i0 = (i + n - 1) % n, j1 = (j + 1) % n, j0 = (j + n - 1) % n;
                    var dxx = (_aIm[j * n + i1] - _aIm[j * n + i0]) / (2 * cell);
                    var dxz = (_aIm[j1 * n + i] - _aIm[j0 * n + i]) / (2 * cell);
                    var dzx = (_bRe[j * n + i1] - _bRe[j * n + i0]) / (2 * cell);
                    var dzz = (_bRe[j1 * n + i] - _bRe[j0 * n + i]) / (2 * cell);
                    var jacobian = (1 + dxx) * (1 + dzz) - dxz * dzx;
                    var idx = j * n + i;
                    _fresh[idx] = Math.Clamp((0.62f - jacobian) * 3.2f, 0, 1) * (_index == 0 ? 1f : 0.35f);   // the small tile repeats every few metres: its foam is faint, so the pattern doesn't show
                    // The slopes of the surface as pushed: a stretched stretch is flatter, a bunched one steeper.
                    _b[idx * 4] = _bIm[idx] / MathF.Max(1 + dxx, 0.3f);
                    _b[idx * 4 + 1] = _cRe[idx] / MathF.Max(1 + dzz, 0.3f);
                    _b[idx * 4 + 3] = 1;
                    _a[idx * 4] = _aIm[idx]; _a[idx * 4 + 1] = _aRe[idx]; _a[idx * 4 + 2] = _bRe[idx];
                }
            // The foam stays, fades over a couple of seconds and spreads a little to its neighbours, so a breaking crest leaves a trail instead of blinking.
            var decay = MathF.Exp(-MathF.Min(dt, 0.5f) / 2.2f);
            for (var j = 0; j < n; j++)
                for (var i = 0; i < n; i++)
                {
                    int i1 = (i + 1) % n, i0 = (i + n - 1) % n, j1 = (j + 1) % n, j0 = (j + n - 1) % n;
                    var idx = j * n + i;
                    var around = (_foam[j * n + i1] + _foam[j * n + i0] + _foam[j1 * n + i] + _foam[j0 * n + i]) * 0.25f;
                    _next[idx] = MathF.Max((_foam[idx] * 0.7f + around * 0.3f) * decay, _fresh[idx]);
                }
            Array.Copy(_next, _foam, _foam.Length);
            for (var idx = 0; idx < n * n; idx++) _a[idx * 4 + 3] = _foam[idx];
            DisplacementTexture.Touch();
            SlopeTexture.Touch();
        }

        /// <summary>Reads the tile (repeating) at a point of still water, bilinearly.</summary>
        public void Read(float x, float z, out float dx, out float h, out float dz, out float sx, out float sz)
        {
            var (i0, j0, fx, fz) = Cell(x, z);
            int i1 = (i0 + 1) % _n, j1 = (j0 + 1) % _n;
            float ax = 0, ah = 0, az = 0, asx = 0, asz = 0;
            Add(i0, j0, (1 - fx) * (1 - fz)); Add(i1, j0, fx * (1 - fz)); Add(i0, j1, (1 - fx) * fz); Add(i1, j1, fx * fz);
            (dx, h, dz, sx, sz) = (ax, ah, az, asx, asz);

            void Add(int i, int j, float w)
            {
                var p = (j * _n + i) * 4;
                ax += _a[p] * w; ah += _a[p + 1] * w; az += _a[p + 2] * w; asx += _b[p] * w; asz += _b[p + 1] * w;
            }
        }

        public float Foam(float x, float z)
        {
            var (i0, j0, fx, fz) = Cell(x, z);
            int i1 = (i0 + 1) % _n, j1 = (j0 + 1) % _n;
            return _foam[j0 * _n + i0] * (1 - fx) * (1 - fz) + _foam[j0 * _n + i1] * fx * (1 - fz) + _foam[j1 * _n + i0] * (1 - fx) * fz + _foam[j1 * _n + i1] * fx * fz;
        }

        (int I, int J, float Fx, float Fz) Cell(float x, float z)
        {
            var gx = x / Tile * _n;
            var gz = z / Tile * _n;
            var fx = gx - MathF.Floor(gx);
            var fz = gz - MathF.Floor(gz);
            var i = (int)(((long)MathF.Floor(gx) % _n + _n) % _n);
            var j = (int)(((long)MathF.Floor(gz) % _n + _n) % _n);
            return (i, j, fx, fz);
        }
    }

    // ---------------------------------------------------------------- the FFT and the random numbers

    /// <summary>A 2D inverse FFT on a square of complex numbers (unscaled: the sum of h·e^{+ik·x}), in place.</summary>
    sealed class Fft
    {
        static readonly Dictionary<int, Fft> Instances = [];
        readonly int _n;
        readonly int[] _reverse;
        readonly float[] _cos, _sin;

        public static Fft For(int n)
        {
            lock (Instances) return Instances.TryGetValue(n, out var fft) ? fft : Instances[n] = new Fft(n);
        }

        Fft(int n)
        {
            _n = n;
            _reverse = new int[n];
            var bits = BitOperations.Log2((uint)n);
            for (var i = 0; i < n; i++)
            {
                var r = 0;
                for (var b = 0; b < bits; b++) if ((i >> b & 1) != 0) r |= 1 << (bits - 1 - b);
                _reverse[i] = r;
            }
            _cos = new float[n / 2];
            _sin = new float[n / 2];
            for (var i = 0; i < n / 2; i++) { _cos[i] = MathF.Cos(MathF.Tau * i / n); _sin[i] = MathF.Sin(MathF.Tau * i / n); }
        }

        public void Inverse(float[] re, float[] im)
        {
            // Along the rows, then down the columns. Down the columns goes many at a time (side by side in memory), so the rows are turned on their side to be done the same way.
            Turn(re, _n); Turn(im, _n);
            Columns(re, im);
            Turn(re, _n); Turn(im, _n);
            Columns(re, im);
        }

        /// <summary>Swaps rows and columns, in small blocks to keep to the processor's cache.</summary>
        static void Turn(float[] a, int n)
        {
            const int block = 16;
            for (var y0 = 0; y0 < n; y0 += block)
                for (var x0 = y0; x0 < n; x0 += block)
                    for (var y = y0; y < y0 + block; y++)
                        for (var x = Math.Max(x0, y + 1); x < x0 + block; x++)
                            (a[y * n + x], a[x * n + y]) = (a[x * n + y], a[y * n + x]);
        }

        /// <summary>The transform down every column at once.</summary>
        void Columns(float[] re, float[] im)
        {
            var n = _n;
            for (var i = 0; i < n; i++)
            {
                var j = _reverse[i];
                if (j <= i) continue;
                Swap(re.AsSpan(i * n, n), re.AsSpan(j * n, n));
                Swap(im.AsSpan(i * n, n), im.AsSpan(j * n, n));
            }
            for (var length = 2; length <= n; length <<= 1)
            {
                int half = length / 2, step = n / length;
                for (var i = 0; i < n; i += length)
                    for (var j = 0; j < half; j++)
                    {
                        int a = (i + j) * n, b = (i + j + half) * n;
                        Butterfly(re.AsSpan(a, n), im.AsSpan(a, n), re.AsSpan(b, n), im.AsSpan(b, n), _cos[j * step], _sin[j * step]);
                    }
            }
        }

        static void Swap(Span<float> a, Span<float> b)
        {
            for (var i = 0; i < a.Length; i++) (a[i], b[i]) = (b[i], a[i]);
        }

        // (The width is a power of two of at least 16, so it is always whole vectors.)
        static void Butterfly(Span<float> aRe, Span<float> aIm, Span<float> bRe, Span<float> bIm, float cos, float sin)
        {
            var ar = MemoryMarshal.Cast<float, Vector<float>>(aRe);
            var ai = MemoryMarshal.Cast<float, Vector<float>>(aIm);
            var br = MemoryMarshal.Cast<float, Vector<float>>(bRe);
            var bi = MemoryMarshal.Cast<float, Vector<float>>(bIm);
            var (wr, wi) = (new Vector<float>(cos), new Vector<float>(sin));
            for (var i = 0; i < ar.Length; i++)
            {
                var tr = wr * br[i] - wi * bi[i];
                var ti = wr * bi[i] + wi * br[i];
                br[i] = ar[i] - tr; bi[i] = ai[i] - ti;
                ar[i] += tr; ai[i] += ti;
            }
        }
    }

    /// <summary>A seeded source of normally distributed numbers (SplitMix64 and Box–Muller): the same on every machine.</summary>
    struct Gaussian(ulong state)
    {
        ulong _state = state;

        float Uniform()
        {
            _state += 0x9E3779B97F4A7C15UL;
            var z = _state;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            z ^= z >> 31;
            return ((z >> 40) + 0.5f) / (1UL << 24);
        }

        public (float, float) Pair()
        {
            var r = MathF.Sqrt(-2 * MathF.Log(Uniform()));
            var a = MathF.Tau * Uniform();
            return (r * MathF.Cos(a), r * MathF.Sin(a));
        }
    }
}
