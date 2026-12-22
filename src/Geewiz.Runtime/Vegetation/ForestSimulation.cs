using System.Numerics;

namespace Geewiz;

/// <summary>Optional artist overrides for a brush. Distances are metres and ages are growing seasons.</summary>
public sealed class ForestProfile
{
    public float Moisture { get; set; } = .55f;
    public float ShadeTolerance { get; set; } = .55f;
    public float SeedRange { get; set; } = 12;
    public float MatureRadius { get; set; }
    public int Maturity { get; set; } = 5;
    public int Lifespan { get; set; } = 55;

    public static ForestProfile From(PlantSpecies s) => new()
    {
        Moisture = s.Moisture, ShadeTolerance = s.Shade, SeedRange = s.Spread, Maturity = s.Matures, Lifespan = s.Lives
    };
}

/// <summary>
/// How a kind of plant lives: how much room a grown one takes, how far its seed usually falls, the years (rounds) until it seeds and until it dies, where it can stand, how
/// wet it likes the ground (0 dry ridges to 1 water's edge) and how well its seedlings do in others' shade (0 to 1).
/// </summary>
public sealed record PlantSpecies(string Name, float Spacing, float Spread, int Matures, int Lives, float MinHeight, float MaxHeight, float MaxSlope, float Moisture, float Shade)
{
    /// <summary>How much of the forest this kind may come to, against the others (a painter's brush gives its weight).</summary>
    public float Share { get; init; } = 1;

    /// <summary>A species for a painter's brush: its room, heights and slopes, with the habits of the tree its name suggests.</summary>
    public static PlantSpecies For(ScatterBrush brush)
    {
        var name = (brush.Name + " " + brush.Tree).ToLowerInvariant();
        bool Is(params string[] words) => words.Any(name.Contains);
        var (moisture, shade, matures, lives) = Is("bush", "shrub", "scrub") ? (0.4f, 0.8f, 2, 14)
            : Is("pine", "fir", "spruce", "conifer") ? (0.35f, 0.3f, 4, 40)
            : Is("juniper", "cactus", "desert") ? (0.2f, 0.2f, 4, 45)
            : Is("birch", "willow", "aspen") ? (0.75f, 0.1f, 2, 18)
            : Is("palm", "reed") ? (0.85f, 0.2f, 3, 30)
            : (0.55f, 0.55f, 5, 55);
        var spacing = MathF.Max(brush.Spacing, 0.5f);
        float spread = spacing * 3 + 4;
        if (brush.Ecology is { } profile)
        {
            moisture = Math.Clamp(profile.Moisture, 0, 1);
            shade = Math.Clamp(profile.ShadeTolerance, 0, 1);
            spread = Math.Clamp(profile.SeedRange, .5f, 200);
            matures = Math.Clamp(profile.Maturity, 1, 100);
            lives = Math.Clamp(profile.Lifespan, matures + 1, 1000);
        }
        return new PlantSpecies(brush.Name, spacing, spread, matures, lives, brush.MinHeight, brush.MaxHeight, brush.MaxSlope, moisture, shade) { Share = MathF.Max(brush.Weight, 0.1f) };
    }
}

/// <summary>One plant a forest grew: which species, where (world x and z), and how grown it is (0 seedling to 1 mature).</summary>
public readonly record struct GrownPlant(int Species, Vector2 At, float Grown);

/// <summary>
/// What each part of a terrain is like to grow on: its height (world), slope (degrees) and how wet it is (0 to 1: how much ground drains through it against how fast it
/// drains away).
/// </summary>
public sealed class GrowingGround
{
    readonly Terrain _terrain;
    internal float Habitat(Vector2 world)
    {
        if (_terrain.Landscape == null && _terrain.Banks == null) return 1;
        var local = Vector3.Transform(new Vector3(world.X, _water.Up, world.Y), _water.Inverse);
        return _terrain.HabitatAtLocal(local.X, local.Z);
    }
    readonly Hydrology _water;
    readonly float[] _slope, _wet;

    public GrowingGround(Terrain terrain, float? sea = null)
    {
        _terrain = terrain;
        _water = new Hydrology(terrain, sea);
        var n = _water.N;
        _slope = new float[n * n];
        _wet = new float[n * n];
        var index = new float[n * n];
        for (var z = 0; z < n; z++)
            for (var x = 0; x < n; x++)
            {
                var i = z * n + x;
                var sx = (_water.Ground[z * n + Math.Min(x + 1, n - 1)] - _water.Ground[z * n + Math.Max(x - 1, 0)]) / (2 * _water.Cell.X);
                var sz = (_water.Ground[Math.Min(z + 1, n - 1) * n + x] - _water.Ground[Math.Max(z - 1, 0) * n + x]) / (2 * _water.Cell.Y);
                var rise = MathF.Sqrt(sx * sx + sz * sz);
                _slope[i] = float.RadiansToDegrees(MathF.Atan(rise));
                index[i] = MathF.Log(_water.Gathered[i] / MathF.Max(rise, 0.02f));
            }
        var sorted = (float[])index.Clone();
        Array.Sort(sorted);
        var (low, high) = (sorted[sorted.Length / 20], sorted[sorted.Length * 19 / 20]);
        for (var i = 0; i < index.Length; i++) _wet[i] = Math.Clamp((index[i] - low) / MathF.Max(high - low, 0.01f), 0, 1);
    }

    /// <summary>The ground at a world x and z; null off the terrain or under the sea.</summary>
    public (float Height, float Slope, float Wet)? At(Vector2 world)
    {
        var local = Vector3.Transform(new Vector3(world.X, _water.Up, world.Y), _water.Inverse);
        if (MathF.Abs(local.X) > _water.Half.X || MathF.Abs(local.Z) > _water.Half.Y) return null;
        var i = _water.Nearest(local.X, local.Z);
        var fresh = _terrain.FreshwaterAtLocal(local.X, local.Z);
        if (fresh < 0 || _water.Ground[i] <= _water.SeaLocal) return null;
        var mix = _terrain.SoilAtLocal(local.X, local.Z);
        // Surfacing groundwater keeps spring lines and flushes wet even where nothing drains through.
        float moisture = Maths.Lerp(_wet[i], 1, .75f * Math.Max(Math.Max(fresh, mix.W), _terrain.SeepAtLocal(local.X, local.Z)));
        moisture *= 1 - (.27f * mix.X + .15f * mix.Y) * (1 - mix.W);
        return (_water.Ground[i] + _water.Up, _slope[i], moisture);
    }

    /// <summary>The world rectangle (of an unturned terrain): its lowest corner and its size.</summary>
    public (Vector2 Low, Vector2 Size) Area => (new Vector2(_water.World.M41, _water.World.M43) - _water.Half, _water.Half * 2);
}

/// <summary>
/// A forest that spreads as forests do, instead of being sprinkled: a few founders take root where the ground suits them; each year grown plants drop seed round
/// themselves, seedlings take where there is room and the ground is good for their kind, old ones die and leave gaps, now and then seed travels far and starts a new stand,
/// and now and then fire or wind clears a patch. What stands at the end is clustered: dense groves in the good places, each mostly of the kinds that do well there, thinning
/// to scattered outliers, with clearings. The same seed grows the same forest.
/// </summary>
public static class ForestSimulation
{
    sealed class Individual
    {
        public int Species, Age, Lives;
        public Vector2 At;
        public bool Dead;
    }

    /// <summary>
    /// Grows a forest over a terrain. <paramref name="years"/> is how many rounds it is left to spread (more: bigger, more closed stands), <paramref name="founders"/> how many
    /// places it starts from per square kilometre, <paramref name="open"/> says where nothing may grow (water, roads), <paramref name="most"/> caps the plants.
    /// </summary>
    public static List<GrownPlant> Grow(GrowingGround ground, IReadOnlyList<PlantSpecies> species, int years = 30, float founders = 60, int seed = 1,
        Func<Vector2, bool>? open = null, int most = 40_000)
    {
        if (species.Count == 0 || most <= 0) return [];
        var random = new Random(seed);
        var (low, size) = ground.Area;
        var cell = MathF.Max(species.Max(s => s.Spacing), 2);
        var grid = new Dictionary<(int, int), List<Individual>>();
        var all = new List<Individual>();
        // A kind can come to no more than half as much again as its share, so a quick spreader doesn't take the ground the slow ones need.
        var shares = species.Sum(s => s.Share);
        var limit = species.Select(s => species.Count == 1 ? most : (int)(most * MathF.Min(s.Share / shares * 1.5f, 1))).ToArray();
        var standingOf = new int[species.Count];

        float Suits(int kind, Vector2 at)
        {
            var s = species[kind];
            if (ground.At(at) is not { } g || g.Height < s.MinHeight || g.Height > s.MaxHeight || g.Slope > s.MaxSlope) return 0;
            if (open is not null && !open(at)) return 0;
            var thirst = (g.Wet - s.Moisture) / 0.32f;
            return ground.Habitat(at) * MathF.Exp(-thirst * thirst) * (1 - 0.6f * Maths.SmoothStep(s.MaxSlope * 0.5f, s.MaxSlope, g.Slope));
        }

        (int, int) Key(Vector2 p) => ((int)MathF.Floor(p.X / cell), (int)MathF.Floor(p.Y / cell));

        bool Room(int kind, Vector2 at)
        {
            var s = species[kind];
            var (x, z) = Key(at);
            for (var dx = -1; dx <= 1; dx++)
                for (var dz = -1; dz <= 1; dz++)
                    if (grid.TryGetValue((x + dx, z + dz), out var near))
                        foreach (var other in near)
                        {
                            // Seedlings that bear shade can stand closer under bigger plants.
                            var apart = (s.Spacing + species[other.Species].Spacing) * 0.5f * (1 - 0.55f * s.Shade);
                            if (Vector2.DistanceSquared(other.At, at) < apart * apart) return false;
                        }
            return true;
        }

        void Take(int kind, Vector2 at, int age)
        {
            var plant = new Individual { Species = kind, At = at, Age = age, Lives = (int)(species[kind].Lives * (0.6f + 0.8f * (float)random.NextDouble())) };
            all.Add(plant);
            standingOf[kind]++;
            if (!grid.TryGetValue(Key(at), out var list)) grid[Key(at)] = list = [];
            list.Add(plant);
        }

        // A patch of one kind where the ground suits it: how a stand starts.
        void Found(int count)
        {
            // Each kind finds its own places, however little of the ground suits it.
            for (var kind = 0; kind < species.Count; kind++)
            {
                var wanted = Math.Max(count / species.Count, 1);
                for (var tries = 0; tries < 600 + wanted * 20 && wanted > 0; tries++)
                {
                    var at = low + new Vector2((float)random.NextDouble() * size.X, (float)random.NextDouble() * size.Y);
                    if (random.NextDouble() > Suits(kind, at) || !Room(kind, at) || all.Count >= most || standingOf[kind] >= limit[kind]) continue;
                    Take(kind, at, species[kind].Matures);
                    wanted--;
                }
            }
        }

        var starts = Math.Max((int)MathF.Round(founders * size.X * size.Y / 1_000_000), species.Count);
        Found(starts);
        for (var year = 0; year < years; year++)
        {
            var standing = all.Count;
            // In a different order each year, so no kind has the first pick of the ground.
            var order = Enumerable.Range(0, standing).OrderBy(_ => random.Next()).ToArray();
            foreach (var i in order)
            {
                var parent = all[i];
                var s = species[parent.Species];
                parent.Age++;
                var suits = Suits(parent.Species, parent.At);
                if (parent.Age > parent.Lives || random.NextDouble() > 0.99 - 0.06 * (1 - suits)) { parent.Dead = true; continue; }
                if (parent.Age < s.Matures || all.Count >= most || standingOf[parent.Species] >= limit[parent.Species]) continue;
                for (var k = 0; k < 2; k++)
                {
                    // Mostly close by; one seed in fifty carried far, to begin a stand of its own.
                    var far = random.NextDouble() < 0.02 ? 8f : 1f;
                    var reach = s.Spacing + s.Spread * far * (float)-Math.Log(1 - random.NextDouble() * 0.98) * 0.6f;
                    var angle = (float)random.NextDouble() * MathF.Tau;
                    var at = parent.At + new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * reach;
                    var good = Suits(parent.Species, at);
                    if (random.NextDouble() < good * good && Room(parent.Species, at) && all.Count < most && standingOf[parent.Species] < limit[parent.Species]) Take(parent.Species, at, 0);
                }
            }
            // Fire, wind, beetles: a clearing now and then.
            if (year % 6 == 5 && all.Count > 0)
            {
                var centre = all[random.Next(all.Count)].At;
                var radius = 12 + (float)random.NextDouble() * 40;
                foreach (var plant in all)
                    if (Vector2.DistanceSquared(plant.At, centre) < radius * radius) plant.Dead = true;
            }
            foreach (var plant in all)
                if (plant.Dead) standingOf[plant.Species]--;
            all.RemoveAll(p => p.Dead);
            foreach (var list in grid.Values) list.RemoveAll(p => p.Dead);
            if (all.Count < species.Count) Found(starts);
        }
        return [.. all.Select(p => new GrownPlant(p.Species, p.At, Math.Clamp((p.Age + 1f) / (species[p.Species].Matures * 2 + 1), 0.15f, 1)))];
    }

    /// <summary>
    /// Where low cover (grass, ground plants) has spread to, as a grid of 0 to 1 over a rectangle (<paramref name="side"/> points a side, row by row from <paramref name="low"/>):
    /// colonies start at random, creep outwards where the ground is good and die back where it is not, leaving swards, tongues and bare ground.
    /// </summary>
    public static float[] Meadow(Func<Vector2, float> quality, Vector2 low, Vector2 size, int side, int seed = 1, int rounds = 34)
    {
        var random = new Random(seed);
        var good = new float[side * side];
        var held = new bool[side * side];
        for (var z = 0; z < side; z++)
            for (var x = 0; x < side; x++)
            {
                good[z * side + x] = Math.Clamp(quality(low + new Vector2((x + 0.5f) / side * size.X, (z + 0.5f) / side * size.Y)), 0, 1);
                held[z * side + x] = random.NextDouble() < 0.006 * good[z * side + x];
            }
        var next = new bool[side * side];
        for (var round = 0; round < rounds; round++)
        {
            for (var z = 0; z < side; z++)
                for (var x = 0; x < side; x++)
                {
                    var i = z * side + x;
                    if (held[i])
                    {
                        next[i] = random.NextDouble() > 0.008 + 0.12 * (1 - good[i]) * (1 - good[i]);
                        continue;
                    }
                    var around = 0;
                    for (var dz = -1; dz <= 1; dz++)
                        for (var dx = -1; dx <= 1; dx++)
                            if ((dx | dz) != 0 && x + dx >= 0 && z + dz >= 0 && x + dx < side && z + dz < side && held[(z + dz) * side + x + dx]) around++;
                    next[i] = random.NextDouble() < good[i] * (around * 0.055 + 0.0002);
                }
            (held, next) = (next, held);
        }
        var cover = new float[side * side];
        for (var z = 0; z < side; z++)
            for (var x = 0; x < side; x++)
            {
                var (sum, count) = (0, 0);
                for (var dz = -1; dz <= 1; dz++)
                    for (var dx = -1; dx <= 1; dx++)
                        if (x + dx >= 0 && z + dz >= 0 && x + dx < side && z + dz < side)
                        {
                            count++;
                            if (held[(z + dz) * side + x + dx]) sum++;
                        }
                cover[z * side + x] = sum / (float)count;
            }
        return cover;
    }
}
