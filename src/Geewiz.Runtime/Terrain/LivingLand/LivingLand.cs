using System.Numerics;

namespace Geewiz;

/// <summary>The broad shape <see cref="LivingLand"/> begins from, before anything has happened to it.</summary>
public enum LivingLandStart
{
    /// <summary>Long ranges with valleys between, rising as they are worn down.</summary>
    Ranges,
    /// <summary>Low rolling country with wide valleys.</summary>
    Hills,
    /// <summary>High ground rising out of the sea.</summary>
    Island,
    /// <summary>Dry tableland under a sheet of sand, for the wind to work on.</summary>
    Drylands,
    /// <summary>The terrain as it is now.</summary>
    ThisTerrain,
}

/// <summary>Everything that shapes a <see cref="LivingLand"/> run. Lengths are metres and times years.</summary>
public sealed class LivingLandSettings
{
    public int Seed { get; set; } = 1;
    public LivingLandStart Start { get; set; }

    /// <summary>Width of the (square) map, and the relief it starts with.</summary>
    public float Width { get; set; } = 2000;
    public float Relief { get; set; } = 620;

    /// <summary>Grid points along a side: 129, 257, 513, 1025 or 2049 (one more than a multiple of four).</summary>
    public int Resolution { get; set; } = 513;

    public float Years { get; set; } = 60_000;

    /// <summary>How many rounds those years are worked out in. Each round is water, slopes, weathering, wind and plants, in turn, each acting on what the last one left.</summary>
    public int Rounds { get; set; } = 110;

    /// <summary>How many raindrops are followed each round, against what the grid needs (1). More is smoother and slower.</summary>
    public float Drops { get; set; } = 1;

    public float Rain { get; set; } = 1;

    /// <summary>How easily bedrock wears, and how fast the high ground rises (millimetres a year).</summary>
    public float Softness { get; set; } = 1;
    public float Uplift { get; set; } = 2.4f;

    /// <summary>Thickness of the beds in the rock (0: the same all through) and how much harder the hard ones are.</summary>
    public float BedThickness { get; set; } = 45;
    public float BedContrast { get; set; } = 3;

    /// <summary>How much moving water keeps its direction and follows the current already there: 0 falls straight downhill, 1 swings.</summary>
    public float Momentum { get; set; } = .6f;

    /// <summary>How wide the biggest river gets, in metres, as if it came from a larger country. 0 is only what the rain on this land feeds: streams, on two kilometres of it.</summary>
    public float MainRiver { get; set; } = 28;

    /// <summary>How fast rivers eat into the bank they are pushed against.</summary>
    public float BankErosion { get; set; } = 1;

    /// <summary>The sea's surface above the terrain's base; zero or less for no sea.</summary>
    public float SeaLevel { get; set; }

    /// <summary>Wind strength (0 none) and the direction it blows towards, degrees from +x towards +z.</summary>
    public float Wind { get; set; } = .3f;
    public float WindDegrees { get; set; } = 20;

    /// <summary>Loose sand lying on the ground at the start, metres.</summary>
    public float StartingSand { get; set; }

    /// <summary>Yearly mean at the terrain's base in °C, and how much colder it gets with each kilometre up.</summary>
    public float Temperature { get; set; } = 10;
    public float LapseRate { get; set; } = 6.5f;

    /// <summary>How much rock the land sheds: 1 about what such country has, 0 none. Blocks break from the cliffs that fail, roll, get buried and uncovered, and are rounded by rivers.</summary>
    public float Rocks { get; set; } = 1;

    /// <summary>Whether anything grows. Without plants the slopes are bare and the rivers have no roots to hold their banks.</summary>
    public bool Plants { get; set; } = true;
    public float PlantVigour { get; set; } = 1;
    public int MostTrees { get; set; } = 40_000;

    /// <summary>Heights (metres, row by row, <see cref="Resolution"/> squared) for <see cref="LivingLandStart.ThisTerrain"/>.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public float[]? Heights { get; set; }

    /// <summary>Cut a bed along each river's line at the end of the run. Off when <see cref="LivingLand.Rain"/> follows, which lets the water cut its own.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public bool CutRivers { get; set; } = true;

    public LivingLandSettings Clone() => (LivingLandSettings)MemberwiseClone();

    /// <summary>Settings that suit a start.</summary>
    public static LivingLandSettings For(LivingLandStart start, int seed = 1) => start switch
    {
        LivingLandStart.Hills => new() { Start = start, Seed = seed, Relief = 150, Uplift = .35f, Softness = 1.3f, Temperature = 12, BedContrast = 2, Rain = 1.1f },
        LivingLandStart.Island => new() { Start = start, Seed = seed, Relief = 260, Uplift = .5f, SeaLevel = 30, Temperature = 20, Rain = 1.3f },
        LivingLandStart.Drylands => new() { Start = start, Seed = seed, Relief = 190, Uplift = .15f, Rain = .22f, MainRiver = 10, Wind = 1, StartingSand = 4, Temperature = 24, BedThickness = 28, BedContrast = 6, Softness = 1.6f },
        _ => new() { Start = start, Seed = seed },
    };
}

/// <summary>A kind of loose ground, coarsest first.</summary>
public enum GroundKind : byte { Gravel, Sand, Silt, Humus }

/// <summary>One layer in a column of ground: what it is and how thick, in metres.</summary>
public readonly record struct GroundLayer(GroundKind Kind, float Thickness);

/// <summary>A tree that was standing at the end: an index into <see cref="LivingLand.Species"/>, where it stands in the terrain's own space, and how grown it is, 0..1.</summary>
public readonly record struct LivingTree(int Species, float X, float Z, float Grown);

/// <summary>Volumes in cubic metres, so nothing appears or vanishes unaccounted for.</summary>
public readonly record struct LivingLandBalance(double Before, double After, double Uplifted, double Exported, double Grown)
{
    /// <summary>What is left over when everything is added up, as a share of the ground that moved off or onto the map.</summary>
    public double Error => (Before + Uplifted + Grown - Exported - After) / Math.Max(1, Uplifted + Exported + Grown);
}

/// <summary>What <see cref="LivingLand.Run"/> made. <see cref="Map"/> is the form the rest of the engine reads, so materials, previews and applying work as for any simulated land.</summary>
public sealed class LivingLandResult
{
    public required TerrainSimulationResult Map { get; init; }
    public required IReadOnlyList<LivingTree> Trees { get; set; }
    public required IReadOnlyList<ErosionRiver> Rivers { get; set; }

    /// <summary>The rivers and lakes as water, once <see cref="LivingLand.Rain"/> has let them form: heights in it are metres above the terrain's base.</summary>
    public RiverFlowResult? Water { get; internal set; }

    public required LivingLandBalance Balance { get; init; }

    /// <summary>The rocks the land made: fallen, uncovered or carried by rivers, and bedrock coming through.</summary>
    public required IReadOnlyList<LivingRock> Rocks { get; init; }

    /// <summary>What <see cref="LivingLandSettings.Rocks"/> was.</summary>
    public required float Stoniness { get; init; }

    /// <summary>How the ground under the map is made up, bottom first, four numbers of thickness a point (gravel, sand, silt, humus), metres.</summary>
    public required float[] Ground { get; init; }

    /// <summary>Water passing each point, as the square metres of land it was gathered from (weighted by rain).</summary>
    public required float[] Discharge { get; init; }

    /// <summary>The sea's surface above the terrain's base, or below zero for none.</summary>
    public required float SeaLevel { get; init; }

    internal Func<int, GroundLayer[]> Columns { get; init; } = _ => [];

    /// <summary>The layers under a grid point, bottom first: what a cutting or a cliff there would show above the bedrock.</summary>
    public GroundLayer[] ColumnAt(int x, int z) => Columns(z * Map.Resolution + x);
}

/// <summary>
/// Makes land in one go by letting water, slopes, wind and plants work on the same ground together, instead of eroding a shape first and dressing it afterwards.
/// <para>
/// The ground is bedrock in beds of different hardness with a stack of loose layers on it (gravel, sand, silt, humus). Each round, raindrops with momentum run down it, follow
/// the current earlier drops left, pick up what the water can cut and drop it again where they slow: coarse first. Steep ground slides at the angle its own material can hold.
/// What breaks from a cliff rolls down as blocks that lie where they stop, until soil buries them or a flood takes them on, and shelter the ground they lie on.
/// Rock rots to soil under a thin cover, wind blows dry bare sand into dunes, and trees seed, compete for light and die. The parts feed each other: roots hold banks and slopes,
/// floods and landslides clear trees, soil depth and wetness decide what grows.
/// </para>
/// <para>
/// The ideas come from Nicholas McDonald's writing on particle hydrology and layered soil (SimpleHydrology, SoilMachine) and from Louis-Itty et al., "Interactive Control of
/// Large-Scale Ecosystem Simulation" (2026); the method and code here are this engine's own. Drops read ground that stands still while they run and add up in whole numbers, so
/// they are spread over every core and the same settings always give the same land. Plain data throughout: run it on a background job.
/// </para>
/// </summary>
public static partial class LivingLand
{
    /// <summary>Runs the years. <paramref name="progress"/> gets 0..1 and a step name; cancelling throws <see cref="OperationCanceledException"/>.</summary>
    public static LivingLandResult Run(LivingLandSettings settings, Action<float, string>? progress = null, CancellationToken cancel = default)
    {
        var s = settings.Clone();
        s.Resolution = Math.Clamp((s.Resolution - 1 + 2) / 4 * 4 + 1, 65, 2049);
        s.Width = Math.Clamp(s.Width, 50, 20_000);
        s.Rounds = Math.Clamp(s.Rounds, 0, 1000);
        s.Years = Math.Clamp(s.Years, 0, 2_000_000);
        s.Rocks = Math.Clamp(s.Rocks, 0, 4);

        // Broad valleys are found on a coarse grid, then the same land is carried to finer ones: quicker, and big rivers settle before small ones.
        var levels = s.Resolution >= 257 && s.Start != LivingLandStart.ThisTerrain ? 3 : s.Resolution >= 129 && s.Start != LivingLandStart.ThisTerrain ? 2 : 1;
        progress?.Invoke(0, "Laying the rock");
        var world = new World(s, 1 << (levels - 1), cancel);
        float[] shares = levels == 3 ? [.4f, .3f, .3f] : levels == 2 ? [.55f, .45f] : [1];
        var dt = s.Rounds > 0 ? s.Years / s.Rounds : 0;

        // Progress goes by the work done: a round on the finest grid costs sixteen on the coarsest.
        var counts = shares.Select(x => (int)MathF.Round(x * s.Rounds)).ToArray();
        counts[^1] = s.Rounds - counts[..^1].Sum();
        var total = 0f;
        for (var l = 0; l < levels; l++) total += counts[l] * MathF.Pow(4, l);
        var (done, round) = (0f, 0);
        for (var level = 0; level < levels; level++)
        {
            if (level > 0) world.Refine();
            for (var k = 0; k < counts[level]; k++, round++)
            {
                cancel.ThrowIfCancellationRequested();
                progress?.Invoke(.02f + .83f * done / Math.Max(total, 1), $"Year {round * dt:N0} of {s.Years:N0}");
                world.Round(round, dt);
                done += MathF.Pow(4, level);
            }
        }
        progress?.Invoke(.86f, "Letting the forest settle");
        world.Settle(cancel);
        progress?.Invoke(.93f, "Reading the land");
        var result = world.Finish(cancel);
        progress?.Invoke(1, "Done");
        return result;
    }

    /// <summary>The land while it is being made. One per run.</summary>
    sealed partial class World
    {
        readonly LivingLandSettings _s;
        readonly NoiseSource _noise;
        readonly CancellationToken _cancel;
        int _kept, _margin, N;           // points kept a side, points beyond each edge, points a side in all
        float Cell, CellArea;
        float[] H = [];                  // the surface, metres
        float[] _rain = [], _lift = [], _tilt = [], _rockKind = [];
        double _before, _uplifted, _exported, _grown;
        readonly float _sea;

        static readonly (int X, int Z, float Far)[] Around =
            [(1, 0, 1), (-1, 0, 1), (0, 1, 1), (0, -1, 1), (1, 1, 1.4142135f), (-1, 1, 1.4142135f), (1, -1, 1.4142135f), (-1, -1, 1.4142135f)];

        public World(LivingLandSettings s, int coarser, CancellationToken cancel)
        {
            (_s, _cancel, _noise) = (s, cancel, new NoiseSource(s.Seed));
            _sea = s.SeaLevel > 0 ? s.SeaLevel : float.MinValue;
            _kept = (s.Resolution - 1) / coarser + 1;
            // Water has to leave somewhere, which wears the border down, so a strip beyond the map is worked on too and cut off at the end.
            _margin = Math.Max(2, (int)((s.Resolution - 1) * .07f) / 4 * 4 / coarser);
            Allocate(_kept + 2 * _margin);
            Rows(z =>
            {
                for (var x = 0; x < N; x++) H[z * N + x] = StartHeight(U(x), U(z));
            });
            LayGround();
            _before = Volume();
        }

        /// <summary>A grid column as a share of the kept map's width (below 0 or above 1 in the margin).</summary>
        float U(int x) => (x - _margin) / (float)(_kept - 1);
        void Rows(Action<int> row) => Jobs.ParallelFor(0, N, row);
        bool Edge(int i) => i < N || i >= N * (N - 1) || i % N == 0 || i % N == N - 1;
        uint Seed(int round, uint salt) => Hashing.Hash(_s.Seed, round, N, salt);

        void Allocate(int n)
        {
            N = n;
            Cell = _s.Width / (_kept - 1);
            CellArea = Cell * Cell;
            var count = n * n;
            H = new float[count];
            (_rain, _lift, _tilt, _rockKind) = (new float[count], new float[count], new float[count], new float[count]);
            Rows(z =>
            {
                for (var x = 0; x < n; x++)
                {
                    var i = z * n + x;
                    float u = U(x), v = U(z), mx = u * _s.Width, mz = v * _s.Width;
                    _rain[i] = MathF.Max(.02f, _s.Rain * (1 + .3f * _noise.Fbm(u * 2.2f + 11, v * 2.2f + 5, 29, 3)));
                    _lift[i] = _s.Start == LivingLandStart.ThisTerrain ? 1 : Math.Clamp(Shape(u, v), 0, 1.4f);
                    // Beds dip one way and are gently folded, so they come out as slanting ribs rather than contour lines.
                    _tilt[i] = mx * .035f - mz * .05f + _noise.Fbm(mx / 900, mz / 900, 41, 3) * 55;
                    _rockKind[i] = MathF.Exp(.55f * _noise.Fbm(mx / 520, mz / 520, 73, 4));
                }
            });
            AllocateGround();
            AllocateRocks();
            AllocateWater();
            AllocatePlants();
        }

        /// <summary>Where the high ground is, about 0..1: only the broad plan, since the detail is for the water to make.</summary>
        float Shape(float u, float v)
        {
            var width = _s.Width / 2000;          // the same size of hills on a wider map
            float x = u * width, z = v * width;
            float wx = _noise.Fbm(x * 1.3f + 3, z * 1.3f + 9, 0, 3) * .35f, wz = _noise.Fbm(x * 1.3f + 17, z * 1.3f + 1, 0, 3) * .35f;
            switch (_s.Start)
            {
                case LivingLandStart.Hills:
                    return .45f + .75f * _noise.Fbm((x + wx) * 1.7f, (z + wz) * 1.7f, 5, 4);
                case LivingLandStart.Island:
                {
                    var r = MathF.Sqrt((u - .5f) * (u - .5f) + (v - .5f) * (v - .5f)) * 2 + _noise.Fbm(u * 2.4f + 20, v * 2.4f + 20, 0, 4) * .42f;
                    var land = 1 - Maths.SmoothStep(.12f, .98f, r);
                    return land * (.75f + .5f * _noise.Fbm((x + wx) * 2.4f, (z + wz) * 2.4f, 5, 4));
                }
                case LivingLandStart.Drylands:
                {
                    var broad = .5f + .8f * _noise.Fbm((x + wx) * 1.5f, (z + wz) * 1.5f, 5, 4);
                    return .12f + .75f * Maths.SmoothStep(.5f, .68f, broad) + .1f * broad;
                }
                default:
                {
                    var ridge = _noise.Ridged((x + wx) * .95f, (z + wz) * .95f, 5, 3);
                    var broad = .5f + .7f * _noise.Fbm(x * .9f + 31, z * .9f + 7, 5, 3);
                    return .1f + .62f * ridge + .35f * broad - .12f;
                }
            }
        }

        float StartHeight(float u, float v)
        {
            if (_s.Start == LivingLandStart.ThisTerrain && _s.Heights is { } given && given.Length == _s.Resolution * _s.Resolution)
            {
                var n = _s.Resolution;
                int x = (int)MathF.Round(Math.Clamp(u, 0, 1) * (n - 1)), z = (int)MathF.Round(Math.Clamp(v, 0, 1) * (n - 1));
                return given[z * n + x];
            }
            float mx = u * _s.Width, mz = v * _s.Width;
            // Roughness at the scale of small hillocks gives the first streams something to choose between.
            var rough = _noise.Fbm(mx / 190, mz / 190, 13, 5) * (4 + _s.Relief * .055f);
            var shape = Shape(u, v);
            if (_s.Start == LivingLandStart.Island) return MathF.Max(1, _s.SeaLevel * .25f + shape * _s.Relief + rough * Math.Clamp(shape * 3, .15f, 1));
            return MathF.Max(1, 8 + shape * _s.Relief + rough);
        }

        double Volume()
        {
            var sum = 0.0;
            for (var i = 0; i < H.Length; i++) sum += H[i];
            return sum * CellArea;
        }

        /// <summary>One round: everything acts once, on what the last thing left.</summary>
        public void Round(int round, float years)
        {
            Rise(years);
            Flow(round, years);
            Weather(years);
            var slides = Cell < 6 ? 8 : 5;
            for (var k = 0; k < slides; k++) Slide(years / slides);
            if (_s.Rocks > 0) Tumble(round, years);
            if (_s.Wind > 0) Blow(round, years);
            if (_s.Plants) Grow(round, years);
        }

        void Rise(float years)
        {
            var rise = _s.Uplift * .001f * years;
            if (rise == 0) return;
            var rows = new double[N];
            Rows(z =>
            {
                for (var x = 0; x < N; x++)
                {
                    var i = z * N + x;
                    // The edge stays put (it is where rivers leave), rising inland over the margin.
                    var inland = Math.Min(Math.Min(x, N - 1 - x), Math.Min(z, N - 1 - z)) / (float)Math.Max(1, _margin);
                    var up = rise * _lift[i] * Math.Clamp(inland, 0, 1);
                    _rock[i] += up;
                    H[i] += up;
                    rows[z] += up;
                }
            });
            _uplifted += rows.Sum() * CellArea;
            // Rocks go up with the ground they lie on.
            foreach (ref var b in System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_blocks))
            {
                var i = CellOf(b.X, b.Z);
                int x = i % N, z = i / N;
                b.Foot += rise * _lift[i] * Math.Clamp(Math.Min(Math.Min(x, N - 1 - x), Math.Min(z, N - 1 - z)) / (float)Math.Max(1, _margin), 0, 1);
            }
        }

        /// <summary>Carries the land to a grid twice as fine.</summary>
        public void Refine()
        {
            var (oldN, oldH, before) = (N, H, Volume());
            var (loose, water, plants) = (GroundTotals(), SaveWater(), SavePlants());
            _kept = (_kept - 1) * 2 + 1;
            _margin *= 2;
            Allocate(_kept + 2 * _margin);
            float Read(float[] field, int x, int z, int stride = 1, int offset = 0)
            {
                int a = x / 2, b = z / 2, c = Math.Min(a + (x & 1), oldN - 1), d = Math.Min(b + (z & 1), oldN - 1);
                float At(int px, int pz) => field[(pz * oldN + px) * stride + offset];
                return (At(a, b) + At(c, b) + At(a, d) + At(c, d)) * .25f;
            }
            // Heights are read along a curve through four points, so the coarse grid does not show as facets on land nothing wears any more.
            static float Round(float[] h, int n, int x, int z)
            {
                float Row(int r)
                {
                    r = Math.Clamp(r, 0, n - 1) * n;
                    var a = x / 2;
                    if ((x & 1) == 0) return h[r + a];
                    return (h[r + a] + h[r + a + 1]) * .5625f - (h[r + Math.Max(a - 1, 0)] + h[r + Math.Min(a + 2, n - 1)]) * .0625f;
                }
                var b = z / 2;
                return (z & 1) == 0 ? Row(b) : (Row(b) + Row(b + 1)) * .5625f - (Row(b - 1) + Row(b + 2)) * .0625f;
            }
            Rows(z =>
            {
                Span<float> layers = stackalloc float[4];
                for (var x = 0; x < N; x++)
                {
                    var i = z * N + x;
                    var bump = _noise.Perlin(x * .37f, z * .37f, N) * Cell * .025f;       // so the new points are not a smooth sheet
                    H[i] = MathF.Max(0, Round(oldH, oldN, x, z) + bump);
                    for (var k = 0; k < 4; k++) layers[k] = Read(loose, x, z, 4, k);
                    SetGround(i, layers);
                }
            });
            LoadWater((f, x, z) => Read(f, x, z), water);
            LoadPlants((f, x, z) => Read(f, x, z), plants);
            // Reading between points is not exact, so the change is put down to the start rather than to the weather.
            _before += Volume() - before;
            Shade();
        }
    }
}
