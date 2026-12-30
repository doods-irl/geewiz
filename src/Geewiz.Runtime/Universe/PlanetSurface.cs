using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Compression;
using System.Numerics;
using System.Runtime.InteropServices;

namespace Geewiz;

/// <summary>
/// How a planet's surface is made by simulating it: plates drift and collide, rain wears the ranges down into valleys, and winds carry the clouds. The same settings and seed always make the
/// same planet. A body with one of these (<see cref="BodyLook.Surface"/>) is drawn from what came out; one without is painted from noise.
/// </summary>
public sealed record SurfaceRecipe
{
    /// <summary>How many plates the crust starts in (0: a dead world that never had any, with volcanoes and old highlands instead of ranges).</summary>
    public int Plates { get; init; } = 14;

    /// <summary>How far the plates have travelled (0..1): more is more collisions, higher and longer ranges, and continents scattered further.</summary>
    public float Drift { get; init; } = .6f;

    /// <summary>How long rivers have worn the land (0..1).</summary>
    public float Erosion { get; init; } = .5f;

    /// <summary>How much it rains (0..1): green lands and lakes, or dust.</summary>
    public float Rain { get; init; } = .5f;

    /// <summary>Which day's weather the clouds show: another number is another sky over the same land.</summary>
    public int Weather { get; init; } = 1;

    /// <summary>How finely it is made: 0 draft, 1 normal, 2 finest (slower to make, and more memory).</summary>
    public int Detail { get; init; } = 1;

    /// <summary>A recipe within what the simulation takes.</summary>
    internal SurfaceRecipe Clamped() => this with
    {
        Plates = Math.Clamp(Plates, 0, 40), Drift = Within(Drift), Erosion = Within(Erosion), Rain = Within(Rain), Detail = Math.Clamp(Detail, 0, 2),
    };

    static float Within(float v) => float.IsFinite(v) ? MathF.Round(Math.Clamp(v, 0, 1), 3) : .5f;
}

/// <summary>A planet's simulated surface as maps the shader reads: longitude across, latitude down from the north pole.</summary>
public sealed class PlanetSurface
{
    /// <summary>Height above the sea (1: the highest ranges, about) and which way it rises per radian (three components, in the body's own axes).</summary>
    public required Texture Land { get; init; }

    /// <summary>Rain, standing and running water, how much collisions raised the ground, and cloud (a byte each).</summary>
    public required Texture Cover { get; init; }

    /// <summary>How much of it is under the sea.</summary>
    public float SeaShare { get; init; }

    /// <summary>The height above the sea in a direction (in the body's axes: z is north, x the prime meridian).</summary>
    public float HeightAt(Vector3 way)
    {
        var (x, y) = Pixel(way);
        return Land.Floats![(y * Land.Width + x) * 4];
    }

    /// <summary>Rain, water, raised ground and cloud in a direction, each 0..1.</summary>
    public Vector4 CoverAt(Vector3 way)
    {
        var (x, y) = Pixel(way);
        var i = (y * Cover.Width + x) * 4;
        return new Vector4(Cover.Pixels[i], Cover.Pixels[i + 1], Cover.Pixels[i + 2], Cover.Pixels[i + 3]) / 255;
    }

    (int X, int Y) Pixel(Vector3 way)
    {
        way = Vector3.Normalize(way);
        var u = MathF.Atan2(way.Y, way.X) / MathF.Tau;
        return (Math.Clamp((int)((u - MathF.Floor(u)) * Land.Width), 0, Land.Width - 1), Math.Clamp((int)(MathF.Acos(Math.Clamp(way.Z, -1, 1)) / MathF.PI * Land.Height), 0, Land.Height - 1));
    }

    // ---------------------------------------------------------------- making one

    sealed record Ground(SurfaceGrid Grid, float[] Height, float[] Water, float[] Rain, float[] Rise, float SeaShare);

    static readonly Kept<PlateTectonics.Crust> Crusts = new(4);
    static readonly Kept<Ground> Grounds = new(3);

    /// <summary>The last few results of a stage, so that changing a later one (the weather) doesn't run the earlier ones again.</summary>
    sealed class Kept<T>(int most) where T : class
    {
        readonly List<(object Key, T Value)> _all = [];

        public T Get(object key, Func<T> make)
        {
            lock (_all)
                if (_all.FindIndex(e => e.Key.Equals(key)) is >= 0 and var i) return _all[i].Value;
            var made = make();
            lock (_all)
            {
                _all.Add((key, made));
                if (_all.Count > most) _all.RemoveAt(0);
            }
            return made;
        }
    }

    /// <summary>Runs the whole history (a few seconds: call it off the main thread). <paramref name="sea"/> is the share of it under water, 0 for a world without any.</summary>
    public static PlanetSurface Make(int seed, float sea, SurfaceRecipe recipe, IProgress<string>? progress = null, CancellationToken stop = default)
    {
        recipe = recipe.Clamped();
        sea = MathF.Round(Math.Clamp(sea, 0, .97f), 3);
        var ground = Grounds.Get((seed, sea, recipe with { Weather = 0 }), () => MakeGround(seed, sea, recipe, progress, stop));
        progress?.Report("Winds and clouds");
        var width = ground.Grid.N * 4;
        var clouds = SurfaceWeather.Clouds(ground.Grid, ground.Height, 0, ground.Rain, seed * 31 + recipe.Weather, width, stop);
        return Bake(ground, clouds, width, $"planet {seed}");
    }

    static Ground MakeGround(int seed, float sea, SurfaceRecipe recipe, IProgress<string>? progress, CancellationToken stop)
    {
        // ---- the crust
        const int coarse = 128;
        var plated = recipe.Plates >= 2;
        progress?.Report(plated ? "Drifting plates" : "Old crust");
        var continents = MathF.Round(Math.Clamp(1.12f - sea, .22f, .62f), 2);
        var crust = Crusts.Get((seed, plated ? recipe.Plates : 0, plated ? recipe.Drift : 0, continents),
            () => PlateTectonics.Run(coarse, seed, plated ? recipe.Plates : 1, plated ? recipe.Drift : 0, continents, stop));
        var grid = crust.Grid;
        var (land, rise, trench, age, fire) = (grid.Smooth(crust.Land, sea > .02f ? 2 : 9), grid.Smooth(crust.Rise, 1), grid.Smooth(crust.Trench, 1), grid.Smooth(crust.Age, 2), grid.Smooth(crust.Fire, 1));
        var random = new Random(seed * 101 + 7);
        var cones = Enumerable.Range(0, plated ? 5 : 11).Select(_ =>
        {
            var z = random.NextSingle() * 1.7f - .85f;
            var (sin, cos) = MathF.SinCos(random.NextSingle() * MathF.Tau);
            return (Way: new Vector3(cos * MathF.Sqrt(1 - z * z), sin * MathF.Sqrt(1 - z * z), z), Reach: (plated ? .035f : .07f) * (.6f + random.NextSingle()), Tall: .45f + .6f * random.NextSingle());
        }).ToArray();
        var height = new float[grid.Count];
        var raised = new float[grid.Count];
        Parallel.For(0, grid.Count, c =>
        {
            var d = grid.Way[c];
            var broad = SurfaceNoise.Layers(d * 2.3f, seed + 11, 5);
            var fine = SurfaceNoise.Layers(d * 7, seed + 12, 6, .62f);
            var ridged = 1 - MathF.Abs(SurfaceNoise.Layers(d * 13 + new Vector3(fine * .4f), seed + 13, 3, .55f));
            float h;
            if (plated)
            {
                // The crust is pulled about a little, and its ranges are higher here and lower there: rock is uneven, and plates never meet along a straight line.
                var pulled = grid.Corners(Vector3.Normalize(d + new Vector3(SurfaceNoise.Layers(d * 6, seed + 14, 4, .6f), SurfaceNoise.Layers(d * 6, seed + 15, 4, .6f), SurfaceNoise.Layers(d * 6, seed + 16, 4, .6f)) * .06f));
                var uneven = Math.Clamp(.72f + .85f * SurfaceNoise.Layers(d * 5, seed + 17, 4, .6f), .12f, 1.35f);
                raised[c] = SurfaceGrid.Mix(rise, pulled) * uneven;
                var continent = PlateTectonics.Smoothstep(.12f, .72f, SurfaceGrid.Mix(land, pulled) + fine * .34f + broad * .12f);
                h = float.Lerp(-.27f - .33f * MathF.Sqrt(age[c]), .07f + .08f * broad, continent);
                h += raised[c] * (.35f + .6f * ridged) + fire[c] * .85f * PlateTectonics.Smoothstep(-.1f, .5f, fine) - (sea > .02f ? trench[c] * .22f * (1 - continent) : 0);
                if (sea <= .02f) h = MathF.Max(h, -.6f + h * .25f) * (h < 0 ? .6f : 1);                          // no weight of water ever pressed the old sea floor down
            }
            else h = broad * .3f + MathF.Max(broad, 0) * .25f + MathF.Max(ridged - .72f, 0) * .5f;
            foreach (var cone in cones)
            {
                var r = Vector3.Distance(d, cone.Way) / cone.Reach;
                if (r < 1) h += cone.Tall * (r < .12f ? .7f : MathF.Pow(1 - r, 1.6f));                       // a shield volcano, with a crater at its top
            }
            height[c] = h + fine * .06f;
        });
        rise = raised;

        // ---- rain, and what it wears away: long ages on a coarse grid, then the detail on finer ones
        var wet = sea > .02f;
        var level = PlateTectonics.Quantile(height, wet ? sea : .03f);
        for (var c = 0; c < height.Length; c++) height[c] -= level;
        float[] Rainfall(SurfaceGrid g, float[] h) =>
            wet ? SurfaceWeather.Rain(g, h, 0, .25f + recipe.Rain * 1.1f, seed) : [.. g.Way.Select(d => Math.Clamp(recipe.Rain * (1 + SurfaceNoise.Layers(d * 2, seed + 21, 3)), 0, 1.5f))];
        progress?.Report("Rain");
        var rain = Rainfall(grid, height);
        var water = new SurfaceWater(grid);
        int[] passes = [26, 12, 5, 3];
        var finest = recipe.Detail switch { 0 => 256, 1 => 512, _ => 1024 };
        for (var stage = 0; ; stage++)
        {
            progress?.Report(stage == 0 ? "Rivers" : "Valleys");
            var falls = new float[grid.Count];
            var lift = new float[grid.Count];
            for (var c = 0; c < falls.Length; c++)
            {
                falls[c] = .08f + rain[c];
                lift[c] = height[c] > 0 ? rise[c] * .012f / (1 + stage) : 0;                                   // ranges are still rising as they wear
            }
            for (var pass = 0; pass < passes[stage]; pass++)
            {
                stop.ThrowIfCancellationRequested();
                // Slopes creep, and are never quite even: without that water runs along the rows of cells.
                var (crept, salt, step) = (grid.Smooth(height, 1, .10f), (uint)(seed + pass * 7 + stage * 131) * 40503u, .9f / grid.N);
                Parallel.ForEach(Partitioner.Create(0, height.Length), range =>
                {
                    for (var c = range.Item1; c < range.Item2; c++)
                        if (height[c] > 0) crept[c] = MathF.Max(crept[c], 1e-4f) + (((((uint)c * 2654435761u + salt) >> 13) & 1023) / 1023f - .5f) * step * Math.Clamp(height[c] * 3, 0, 1);
                        else crept[c] = height[c];
                });
                height = crept;
                water.Route(height, 0, falls);
                water.Cut(height, lift, .045f * recipe.Erosion * recipe.Erosion + .001f, 26, stage < 2 ? .4f : .15f);
            }
            if (grid.N == finest) break;

            var next = SurfaceGrid.Of(grid.N * 2);
            var (from, fresh, nextRise, nextRain) = (grid, new float[next.Count], new float[next.Count], new float[next.Count]);
            var (oldHeight, oldRise, oldRain, frequency) = (height, rise, rain, next.N * .28f);
            Parallel.For(0, next.Count, c =>
            {
                var d = next.Way[c];
                // Pulled about by less than a cell, so that the coarser grid's squares don't show.
                var bent = Vector3.Normalize(d + new Vector3(SurfaceNoise.At(d * frequency, seed + 31), SurfaceNoise.At(d * frequency, seed + 32), SurfaceNoise.At(d * frequency, seed + 33)) * (.55f / from.N));
                var corners = from.Corners(bent);
                nextRise[c] = SurfaceGrid.Mix(oldRise, corners);
                nextRain[c] = SurfaceGrid.Mix(oldRain, corners);
                var h = SurfaceGrid.Mix(oldHeight, corners);
                fresh[c] = h + SurfaceNoise.Layers(d * frequency * .8f, seed + 34, 2) * (h > 0 ? .008f + .10f * nextRise[c] + .05f * MathF.Min(h, 1) : .03f) * 128 / from.N;
            });
            (grid, height, rise, rain, water) = (next, fresh, nextRise, nextRain, new SurfaceWater(next));
        }

        // ---- lakes fill the hollows that are left where it rains enough, and great rivers show
        progress?.Report("Lakes");
        water.Route(height, 0, rain);
        var standing = new float[grid.Count];
        var seaCells = 0;
        for (var c = 0; c < grid.Count; c++)
        {
            if (height[c] <= 0) { seaCells++; continue; }
            var deep = water.Surface[c] - height[c];
            var river = PlateTectonics.Smoothstep(.0012f, .03f, water.Flow[c]) * .45f;
            standing[c] = rain[c] > .18f ? MathF.Max(.62f + MathF.Min((deep - .012f - .11f * MathF.Pow(1 - MathF.Min(rain[c], 1), 2)) * 14, .38f), river) : river;
            if (standing[c] > .66f) height[c] = water.Surface[c];
        }
        return new Ground(grid, height, standing, rain, rise, wet ? seaCells / (float)grid.Count : 0);
    }

    static PlanetSurface Bake(Ground ground, float[] clouds, int width, string name)
    {
        var tall = width / 2;
        var (land, cover) = (new float[width * tall * 4], new byte[width * tall * 4]);
        var grid = ground.Grid;
        var slopes = grid.Slopes(ground.Height);
        Parallel.For(0, tall, y =>
        {
            var (sinLat, cosLat) = MathF.SinCos(MathF.PI * (.5f - (y + .5f) / tall));
            for (var x = 0; x < width; x++)
            {
                var (sinLon, cosLon) = MathF.SinCos(MathF.Tau * (x + .5f) / width);
                var corners = grid.Corners(new Vector3(cosLat * cosLon, cosLat * sinLon, sinLat));
                var slope = SurfaceGrid.Mix(slopes, corners);
                var i = (y * width + x) * 4;
                (land[i], land[i + 1], land[i + 2], land[i + 3]) = (SurfaceGrid.Mix(ground.Height, corners), slope.X, slope.Y, slope.Z);
                cover[i] = Byte(SurfaceGrid.Mix(ground.Rain, corners) / 1.6f);
                cover[i + 1] = Byte(SurfaceGrid.Mix(ground.Water, corners));
                cover[i + 2] = Byte(SurfaceGrid.Mix(ground.Rise, corners));
                cover[i + 3] = Byte(clouds[y * width + x]);
            }
        });
        return new PlanetSurface { Land = Texture.OfFloats(name + " land", width, tall, land), Cover = new Texture(name + " cover", width, tall, cover), SeaShare = ground.SeaShare };

        static byte Byte(float v) => (byte)(Math.Clamp(v, 0, 1) * 255 + .5f);
    }

    // ---------------------------------------------------------------- close up

    static Texture? _relief;
    static Task? _reliefTask;

    /// <summary>
    /// A patch of worn ground that repeats, the same for every planet: what the shader lays over the maps close up, where their cells would show. Red is the height (−1..1 about), green and blue
    /// how it rises across the patch, alpha how near a stream's bed. Null until it has been made (it starts being made when first asked for).
    /// </summary>
    public static Texture? Relief
    {
        get
        {
            if (_relief is null && _reliefTask is null) _reliefTask = Task.Run(() => MakeRelief());
            return _relief;
        }
    }

    /// <summary>Makes the close-up patch now, if it isn't there yet.</summary>
    public static Texture MakeRelief()
    {
        lock (Crusts)
        {
            if (_relief is not null) return _relief;
            const int finest = 1024;
            var file = FileFor("relief", (Version, finest));
            if (file is not null && ReadFloats(file, finest * finest * 4) is { } kept) return _relief = Texture.OfFloats("planet relief", finest, finest, kept);
            var side = 256;
            var mesh = CellMesh.Patch(side, 1);
            var height = new float[mesh.Count];
            float Bumps(int x, int y, int n) => SurfaceNoise.Layers(new Vector3((x + .5f) / n * 5, (y + .5f) / n * 5, .5f), 71, 6, .55f, 5);
            for (var c = 0; c < height.Length; c++) height[c] = Bumps(c % side, c / side, side) * .16f;
            var lift = new float[mesh.Count];
            for (var c = 0; c < lift.Length; c++) lift[c] = .0011f * (1 + .8f * SurfaceNoise.Layers(new Vector3((c % side + .5f) / side * 3, (c / side + .5f) / side * 3, 8.5f), 72, 3, .5f, 3));
            SurfaceWater water;
            for (var passes = 70; ; passes = side == 512 ? 22 : 9)
            {
                water = new SurfaceWater(mesh);
                for (var pass = 0; pass < passes; pass++)
                {
                    // A little unevenness every time, and creep that rounds the slopes: without them water runs along the rows of cells.
                    var salt = side + pass;
                    var (old1, step) = (height, .22f / side);
                    height = mesh.Smooth(height, 1, .12f);
                    for (var c = 0; c < height.Length; c++) height[c] += (((c * 2654435761u + (uint)salt * 40503u) >> 13 & 1023) / 1023f - .5f) * step;
                    water.Route(height, PlateTectonics.Quantile(height, .03f), null);
                    water.Cut(height, lift, .05f, 9, .35f);
                }
                if (side == finest) break;
                var (from, old, oldLift) = (side, height, lift);
                side *= 2;
                mesh = CellMesh.Patch(side, 1);
                (height, lift) = (new float[mesh.Count], new float[mesh.Count]);
                for (var y = 0; y < side; y++)
                    for (var x = 0; x < side; x++)
                    {
                        float At(float[] f)
                        {
                            var (u, v) = (x * .5f - .25f + from, y * .5f - .25f + from);
                            var (i, j) = ((int)u, (int)v);
                            var (s, t) = (u - i, v - j);
                            float Cell(int a, int b) => f[b % from * from + a % from];
                            return (Cell(i, j) * (1 - s) + Cell(i + 1, j) * s) * (1 - t) + (Cell(i, j + 1) * (1 - s) + Cell(i + 1, j + 1) * s) * t;
                        }
                        height[y * side + x] = At(old) + SurfaceNoise.At(new Vector3((x + .5f) / side * from * .5f, (y + .5f) / side * from * .5f, .5f), side, from / 2) * .5f / from;
                        lift[y * side + x] = At(oldLift) * .4f;
                    }
            }
            height = mesh.Smooth(height, 1, .5f);
            // The broad rises and falls belong to the planet's own map: keep what is small.
            var (low, high) = (PlateTectonics.Quantile(height, .02f), PlateTectonics.Quantile(height, .98f));
            var (middle, scale) = ((low + high) / 2, 2 / MathF.Max(high - low, 1e-5f));
            var pixels = new float[mesh.Count * 4];
            Parallel.For(0, side, y =>
            {
                for (var x = 0; x < side; x++)
                {
                    float At(int a, int b) => height[(b + side) % side * side + (a + side) % side];
                    var i = (y * side + x) * 4;
                    pixels[i] = Math.Clamp((At(x, y) - middle) * scale, -1.6f, 1.6f);
                    pixels[i + 1] = (At(x + 1, y) - At(x - 1, y)) * scale * side / 2;
                    pixels[i + 2] = (At(x, y + 1) - At(x, y - 1)) * scale * side / 2;
                    pixels[i + 3] = PlateTectonics.Smoothstep(-9.5f, -5.5f, MathF.Log(MathF.Max(water.Flow[y * side + x], 1e-9f)));
                }
            });
            if (file is not null) WriteFloats(file, pixels);
            return _relief = Texture.OfFloats("planet relief", side, side, pixels);
        }
    }

    // ---------------------------------------------------------------- kept on disk

    /// <summary>Raise it when surfaces would come out different, so that ones kept from before are not used.</summary>
    const int Version = 4;

    /// <summary>The most surfaces kept in a project's Library folder; the longest unused goes first.</summary>
    const int MostKept = 40;

    internal static string? FileFor(string kind, object key)
    {
        if (Textures.ProjectRoot is not { } root || !Directory.Exists(root)) return null;
        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(FormattableString.Invariant($"{Version} {key}")));
        return Path.Combine(root, "Library", "Planets", $"{kind}-{Convert.ToHexString(hash.AsSpan(0, 10))}.bin");
    }

    static float[]? ReadFloats(string file, int count)
    {
        try
        {
            if (!File.Exists(file)) return null;
            using var from = new GZipStream(File.OpenRead(file), CompressionMode.Decompress);
            var halves = new Half[count];
            from.ReadExactly(MemoryMarshal.AsBytes(halves.AsSpan()));
            return Array.ConvertAll(halves, h => (float)h);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { return null; }
    }

    static void WriteFloats(string file, float[] floats, byte[]? bytes = null)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var part = $"{file}.{Guid.NewGuid():N}";                       // written beside and then moved, so one half written is never read
            using (var to = new GZipStream(File.Create(part), CompressionLevel.Fastest))
            {
                to.Write(MemoryMarshal.AsBytes(Array.ConvertAll(floats, f => (Half)f).AsSpan()));
                if (bytes is not null) to.Write(bytes);
            }
            File.Move(part, file, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    internal static PlanetSurface? Read(string? file, int width)
    {
        if (file is null || !File.Exists(file)) return null;
        try
        {
            var count = width * width / 2 * 4;
            using var from = new GZipStream(File.OpenRead(file), CompressionMode.Decompress);
            var halves = new Half[count];
            var cover = new byte[count];
            from.ReadExactly(MemoryMarshal.AsBytes(halves.AsSpan()));
            from.ReadExactly(cover);
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow);
            var land = Array.ConvertAll(halves, h => (float)h);
            var name = Path.GetFileNameWithoutExtension(file);
            return new PlanetSurface { Land = Texture.OfFloats(name + " land", width, width / 2, land), Cover = new Texture(name + " cover", width, width / 2, cover) };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { return null; }
    }

    internal void Write(string? file)
    {
        if (file is null) return;
        WriteFloats(file, Land.Floats!, Cover.Pixels);
        try
        {
            foreach (var old in new DirectoryInfo(Path.GetDirectoryName(file)!).GetFiles("surface-*.bin").OrderByDescending(f => f.LastWriteTimeUtc).Skip(MostKept)) old.Delete();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}

/// <summary>
/// The simulated surfaces in use, made in the background. Asking for one that isn't there starts it and gives the body's last one meanwhile (or null: the body is painted from noise until its
/// surface is ready), so nothing waits; while a setting is being dragged only the latest value is made.
/// </summary>
public static class PlanetSurfaces
{
    readonly record struct Key(int Seed, float Sea, SurfaceRecipe Recipe);

    sealed class Entry
    {
        public PlanetSurface? Made;
        public string? Doing = "Waiting";
        /// <summary>Something else was asked for in its place. It is still finished if anyone goes on asking (another view, another universe with a world of the same name).</summary>
        public bool Replaced;
        public long Asked, Began;
        public float Size;
        public readonly CancellationTokenSource Stop = new();
    }

    static readonly Dictionary<Key, Entry> Entries = [];
    static readonly Dictionary<string, Key> Wanted = new(StringComparer.Ordinal), Shown = new(StringComparer.Ordinal);
    static bool _working;

    /// <summary>The most surfaces held in memory, and kept on disk, at once.</summary>
    const int Most = 10, MostKept = 40;

    /// <summary>Surfaces are made while the caller waits rather than in the background (for tests and for pictures that must be right the first time).</summary>
    public static bool Wait { get; set; }

    /// <summary>What is being done for a body now ("Drifting plates"), or null when its surface is ready or it has none.</summary>
    public static string? Doing(string id) { lock (Entries) return Wanted.TryGetValue(id, out var key) && Entries.TryGetValue(key, out var e) ? e.Doing : null; }

    /// <summary>
    /// The surface of a body with this look, or the one it had before while a new one is being made: null if there was none, and for bodies that are painted (giants, stars, and any without a
    /// recipe). They are made one at a time in the background, the one that looks largest (<paramref name="size"/>, its angular radius) first.
    /// </summary>
    public static PlanetSurface? For(string id, in BodyLook look, float size = 0)
    {
        if (look.Surface is not { } recipe || !HasGround(look.Style)) return null;
        var key = new Key(look.SeedFor(id), look.Style == 1 ? MathF.Round(look.Sea, 3) : 0, recipe.Clamped());
        Entry entry;
        lock (Entries)
        {
            var now = Stopwatch.GetTimestamp();
            if (!Entries.TryGetValue(key, out entry!))
            {
                Entries[key] = entry = new Entry { Began = now };
                foreach (var old in Entries.Where(e => e.Value.Doing is null && !Shown.ContainsValue(e.Key) || e.Value.Doing is null && Stopwatch.GetElapsedTime(e.Value.Asked).TotalSeconds > 5)
                    .OrderBy(e => e.Value.Asked).Take(Entries.Count - Most).Select(e => e.Key).ToList()) Entries.Remove(old);
            }
            if (Wanted.TryGetValue(id, out var before) && before != key && Entries.TryGetValue(before, out var last)) last.Replaced = true;
            Wanted[id] = key;
            (entry.Asked, entry.Size) = (now, size);
            if (entry.Doing is null)
            {
                if (entry.Made is not null) Shown[id] = key;
                return entry.Made ?? Before();
            }
            if (!Wait)
            {
                if (!_working) { _working = true; _ = Task.Run(Work); }
                return Before();
            }
        }
        Make(key, entry);
        lock (Entries) { if (entry.Made is not null) Shown[id] = key; return entry.Made; }

        PlanetSurface? Before() => Shown.TryGetValue(id, out var shown) && Entries.TryGetValue(shown, out var e) ? e.Made : null;
    }

    static bool GivenUp(Entry e) => e.Replaced && Stopwatch.GetElapsedTime(e.Asked).TotalSeconds > .5;

    static async Task Work()
    {
        for (; ; )
        {
            Key key;
            Entry entry;
            var settling = false;
            lock (Entries)
            {
                // Not begun, and nobody looks at it now (its scene was closed): it is begun again if they come back.
                foreach (var old in Entries.Where(e => e.Value.Doing is not null && (GivenUp(e.Value) || Stopwatch.GetElapsedTime(e.Value.Asked).TotalSeconds > 5)).Select(e => e.Key).ToList()) Entries.Remove(old);
                var waiting = Entries.Where(e => e.Value.Doing is not null).OrderByDescending(e => e.Value.Size).ToList();
                if (waiting.Count == 0) { _working = false; return; }
                (key, entry) = (waiting[0].Key, waiting[0].Value);
                settling = Stopwatch.GetElapsedTime(entry.Began).TotalSeconds < .25;                    // a slider may still be moving
            }
            if (settling) await Task.Delay(60); else Make(key, entry);
        }
    }

    static void Make(Key key, Entry entry)
    {
        try
        {
            var file = PlanetSurface.FileFor("surface", key);
            var made = PlanetSurface.Read(file, 1024 << key.Recipe.Detail);
            if (made is null)
            {
                made = PlanetSurface.Make(key.Seed, key.Sea, key.Recipe, new Said(what =>
                {
                    lock (Entries) { entry.Doing = what; if (GivenUp(entry)) entry.Stop.Cancel(); }
                }), Wait ? CancellationToken.None : entry.Stop.Token);
                made.Write(file);
                Prune(file);
            }
            lock (Entries) (entry.Made, entry.Doing) = (made, null);
        }
        catch (OperationCanceledException) { lock (Entries) Entries.Remove(key); }
        catch (Exception e)
        {
            Core.Log.Error($"A planet's surface could not be made: {e.Message}");
            lock (Entries) entry.Doing = null;
        }
    }

    /// <summary>Every change of a slider leaves a surface on disk: only the latest are kept.</summary>
    static void Prune(string? file)
    {
        if (file is null) return;
        try { foreach (var old in new DirectoryInfo(Path.GetDirectoryName(file)!).GetFiles("surface-*.bin").OrderByDescending(f => f.LastWriteTimeUtc).Skip(MostKept)) old.Delete(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    sealed class Said(Action<string> say) : IProgress<string> { public void Report(string value) => say(value); }

    /// <summary>Whether a style has ground that plates and rivers can shape.</summary>
    public static bool HasGround(int style) => style is 0 or 1 or 5 or 7 or 8;
}
