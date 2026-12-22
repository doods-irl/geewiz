using System.Numerics;

namespace Geewiz;

/// <summary>The kinds of land the generator can simulate. Each is a starting shape plus the erosion that suits it.</summary>
public enum TerrainStyle
{
    /// <summary>Rolling land with wide valleys and gentle rivers.</summary>
    Hills,
    /// <summary>High ridges, steep valleys, deep rivers and snow.</summary>
    Mountains,
    /// <summary>Flat-topped mesas and canyons cut through layered rock (hard caps over soft bands make the cliffs).</summary>
    CanyonDesert,
    /// <summary>Land rising from the sea, wearing down to beaches and river mouths.</summary>
    Islands,
}

/// <summary>
/// The maps a simulation produces. Materials are painted from these (see <see cref="TerrainMaterialRule"/>): "rock where it's steep", "mud where it's wet",
/// "sand where the river dropped its load".
/// </summary>
public enum TerrainMask
{
    /// <summary>Height as a share of the terrain's range, 0..1.</summary>
    Height,
    /// <summary>Steepness in degrees.</summary>
    Slope,
    /// <summary>Convex ridges are positive, hollows negative, −1..1.</summary>
    Curvature,
    /// <summary>How much water drains through a cell, on a log scale, 0..1.</summary>
    Flow,
    /// <summary>Where a stream or river runs, 0..1.</summary>
    River,
    /// <summary>Depth of standing water (lakes and sea) in metres.</summary>
    Water,
    /// <summary>How wet the ground stays: valley floors and the edges of water, 0..1.</summary>
    Wetness,
    /// <summary>Where eroded soil settled: fans, flood plains and river banks, 0..1.</summary>
    Sediment,
    /// <summary>How deep the soil is: thick in hollows and plains, none on cliffs and ridges, 0..1.</summary>
    SoilDepth,
    /// <summary>Air temperature in °C (falls with height).</summary>
    Temperature,
    /// <summary>Rainfall: wet on the windward side of ranges and dry behind them, 0..1.</summary>
    Moisture,
    /// <summary>Where in a rock band the ground is: a repeating 0..1 along height, for banded cliffs.</summary>
    Strata,
    Hardness, RockExposure, SolarExposure, Habitat, Canopy,
    Gravel, Sand, Silt, Groundwater,
    /// <summary>Groundwater reaching the surface from upslope after Erode Over Time: seeps, spring lines and wetlands.</summary>
    Seepage,
}

/// <summary>What a mask measures, for editing rules: its natural range and unit.</summary>
public static class TerrainMaskInfo
{
    /// <summary>The range a condition on this mask makes sense over (the mask's own units).</summary>
    public static (float Min, float Max) Range(TerrainMask mask) => mask switch
    {
        TerrainMask.Slope => (0, 90),
        TerrainMask.Curvature => (-1, 1),
        TerrainMask.Water => (0, 30),
        TerrainMask.Temperature => (-30, 45),
        _ => (0, 1),
    };

    /// <summary>The unit shown after values: degrees, metres, °C, or nothing for 0..1 shares.</summary>
    public static string Unit(TerrainMask mask) => mask switch
    {
        TerrainMask.Slope => "°",
        TerrainMask.Water => " m",
        TerrainMask.Temperature => " °C",
        _ => "",
    };

    /// <summary>What a mask means, in a few words, for a tooltip.</summary>
    public static string Describe(TerrainMask mask) => mask switch
    {
        TerrainMask.Height => "How high the ground is, as a share of the terrain's height range",
        TerrainMask.Slope => "How steep it is, in degrees",
        TerrainMask.Curvature => "Convex ridges are positive, hollows negative",
        TerrainMask.Flow => "How much water drains through (log scale)",
        TerrainMask.River => "Where a stream or river runs",
        TerrainMask.Water => "Depth of lakes and sea, in metres",
        TerrainMask.Wetness => "How wet the ground stays: valley floors and the edges of water",
        TerrainMask.Sediment => "Where eroded soil settled: fans, flood plains, river banks",
        TerrainMask.SoilDepth => "How deep the soil is: thick in hollows, none on cliffs",
        TerrainMask.Temperature => "Air temperature, falling with height",
        TerrainMask.Hardness => "Resistance of the exposed beds to erosion",
        TerrainMask.RockExposure => "Steep ground with little soil",
        TerrainMask.SolarExposure => "Sun-facing slopes under a reference sky",
        TerrainMask.Habitat => "Ground cover after climate, drainage, rocks and canopy shade",
        TerrainMask.Gravel => "Coarse deposits after Erode Over Time",
        TerrainMask.Sand => "Sand cover after Erode Over Time",
        TerrainMask.Silt => "Fine deposits after Erode Over Time",
        TerrainMask.Groundwater => "Shallow groundwater availability after Erode Over Time",
        TerrainMask.Seepage => "Springs and wetlands where groundwater surfaces, after Erode Over Time",
        TerrainMask.Canopy => "Tree crown cover for woodland floor and understory paint",
        TerrainMask.Moisture => "Rainfall: wet on the windward side of ranges, dry behind them",
        _ => "Where in a rock band the ground is, repeating along height, for banded cliffs",
    };
}

/// <summary>Everything that shapes a simulated map. <see cref="For"/> gives the settings that suit a style.</summary>
public sealed class TerrainSimulationSettings
{
    public TerrainProvince? Province { get; set; }
    public int Seed { get; set; }
    public TerrainStyle Style { get; set; } = TerrainStyle.Hills;

    /// <summary>Grid points along a side, 33 to 2049. The result can be larger than the terrain it is applied to is, so big maps simulate coarse and gain detail afterwards.</summary>
    public int Resolution { get; set; } = 257;

    /// <summary>Width, highest height and depth in metres.</summary>
    public Vector3 Size { get; set; } = new(2000, 300, 2000);

    /// <summary>How many bumps of the starting shape fit across the map.</summary>
    public float Scale { get; set; } = 3;
    public int Octaves { get; set; } = 6;

    /// <summary>Rounds of rain and rock-wear. More cuts deeper valleys; around 20 is a mature landscape.</summary>
    public int Iterations { get; set; } = 20;

    /// <summary>How fast the land rises each round, as a share of the height range.</summary>
    public float Uplift { get; set; } = .02f;

    /// <summary>How easily rivers cut rock (0 none, 1 very soft).</summary>
    public float Erodibility { get; set; } = .6f;

    /// <summary>How much more water bigger rivers carry, which is how fast they cut: higher makes deep main channels and shallow tributaries.</summary>
    public float AreaExponent { get; set; } = .5f;

    /// <summary>How much the hillsides creep downhill and soften between rivers, 0..1.</summary>
    public float Diffusion { get; set; } = .15f;

    /// <summary>The steepest a slope can stand before it crumbles, degrees.</summary>
    public float Talus { get; set; } = 38;
    public int ThermalPasses { get; set; } = 12;

    /// <summary>Sea level as a share of the height range (0 for no sea).</summary>
    public float SeaLevel { get; set; }

    /// <summary>How rainy it is overall.</summary>
    public float Rain { get; set; } = 1;

    /// <summary>The direction the wind blows towards, degrees from +x (east) towards +z.</summary>
    public float WindDegrees { get; set; } = 0;

    /// <summary>How high the lowest ground is above sea level, metres (a mountain range stands on a high plateau, so it is colder).</summary>
    public float BaseElevation { get; set; }

    /// <summary>Temperature at sea level, °C, and how fast it falls with height (°C per km).</summary>
    public float SeaTemperature { get; set; } = 16;
    public float LapseRate { get; set; } = 6.5f;

    /// <summary>How many hard-soft rock bands fit in the height range (0: uniform rock), and how much harder the hard ones are.</summary>
    public float StrataBands { get; set; }
    public float StrataContrast { get; set; } = 4;

    /// <summary>How much the bands shape the land itself, 0..1: the hard layers stand as cliffs and the soft ones step back as ledges (needs <see cref="StrataBands"/>).</summary>
    public float Terracing { get; set; }

    /// <summary>Roughness added to steep rock after the land is shaped, metres: cracks, flutes and blocks that the erosion is too coarse to leave.</summary>
    public float RockDetail { get; set; }

    /// <summary>
    /// How much land must drain through a point before it cuts a channel, as a share of the map. Smaller makes finely branched gullies, larger
    /// leaves smooth hillsides and fewer, longer valleys.
    /// </summary>
    public float ChannelHead { get; set; } = .0006f;

    /// <summary>Random roughness added before erosion, which seeds the branching of the streams.</summary>
    public float Roughness { get; set; } = .006f;

    /// <summary>Where streams start becoming rivers, as a share of the map draining through one point.</summary>
    public float RiverArea { get; set; } = .004f;

    /// <summary>
    /// Land to start from instead of the style's starting shape (<see cref="Resolution"/> squared heights, 0..1 of the height range), for reworking
    /// part of an existing map. With <see cref="PinEdges"/> the map's edge keeps these heights, as the fixed edge of a window onto a larger map.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore] public float[]? Start { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public bool PinEdges { get; set; }

    /// <summary>
    /// How much more land is simulated beyond each edge and then cut away, as a share of the map's width. The simulation has to let its water out somewhere, which lowers the
    /// ground along the border of what it works on; with a margin that happens outside what is kept, so the map is a window onto a larger land rather than an island in a moat.
    /// </summary>
    public float Margin { get; set; } = .08f;

    /// <summary>A copy that can be changed without changing this one.</summary>
    public TerrainSimulationSettings Clone() => new()
    {
        Province = Province, Seed = Seed, Style = Style, Resolution = Resolution, Size = Size, Margin = Margin, Scale = Scale, Octaves = Octaves, Iterations = Iterations, Uplift = Uplift,
        Erodibility = Erodibility, AreaExponent = AreaExponent, Diffusion = Diffusion, Talus = Talus, ThermalPasses = ThermalPasses, SeaLevel = SeaLevel,
        Rain = Rain, WindDegrees = WindDegrees, BaseElevation = BaseElevation, SeaTemperature = SeaTemperature, LapseRate = LapseRate,
        StrataBands = StrataBands, StrataContrast = StrataContrast, Terracing = Terracing, RockDetail = RockDetail, Roughness = Roughness, RiverArea = RiverArea, ChannelHead = ChannelHead,
    };

    /// <summary>The settings that make the style look right.</summary>
    public static TerrainSimulationSettings For(TerrainStyle style, int seed = 0)
    {
        var s = new TerrainSimulationSettings { Style = style, Seed = seed };
        switch (style)
        {
            case TerrainStyle.Hills:
                s.Size = new(2000, 160, 2000); s.Scale = 2.5f; s.Octaves = 6; s.Iterations = 24; s.Uplift = .015f; s.Erodibility = 1.2f; s.Diffusion = .2f; s.Talus = 32;
                s.SeaLevel = 0; s.SeaTemperature = 17; s.BaseElevation = 100; break;
            case TerrainStyle.Mountains:
                s.Size = new(3500, 700, 3500); s.ThermalPasses = 12; s.Scale = 2.2f; s.Octaves = 7; s.Iterations = 40; s.Uplift = .03f; s.Erodibility = 3.5f; s.AreaExponent = .55f; s.Diffusion = .1f; s.Talus = 42;
                s.SeaTemperature = 14; s.BaseElevation = 1700; break;
            case TerrainStyle.CanyonDesert:
                s.Size = new(2000, 380, 2000); s.Scale = 2; s.Octaves = 5; s.Uplift = .02f; s.Erodibility = .9f; s.Diffusion = .06f; s.Talus = 62; s.ThermalPasses = 20;
                s.StrataBands = 9; s.StrataContrast = 6; s.Terracing = .85f; s.RockDetail = 3; s.SeaTemperature = 30; s.BaseElevation = 400; s.Rain = .35f; s.Roughness = .004f; s.RiverArea = .006f; break;
            case TerrainStyle.Islands:
                s.Size = new(2500, 240, 2500); s.Scale = 3; s.Octaves = 6; s.Uplift = .02f; s.Erodibility = .6f; s.Diffusion = .2f; s.Talus = 40;
                s.SeaLevel = .18f; s.SeaTemperature = 26; s.Rain = 1.5f; break;
        }
        return s;
    }
}

/// <summary>A simulated map: the land and every mask worked out from it. All fields are <see cref="Resolution"/> × <see cref="Resolution"/>.</summary>
public sealed class TerrainSimulationResult(int resolution, Vector3 size, float seaLevel, float strataBands)
{
    public int Resolution { get; } = resolution;
    public Vector3 Size { get; } = size;

    /// <summary>The land, 0..1 of the height range.</summary>
    public Field2D Height { get; init; } = new(resolution, resolution);
    public Field2D Slope { get; init; } = new(resolution, resolution);
    public Field2D Curvature { get; init; } = new(resolution, resolution);
    public Field2D Flow { get; init; } = new(resolution, resolution);
    public Field2D River { get; init; } = new(resolution, resolution);
    public Field2D Water { get; init; } = new(resolution, resolution);
    public Field2D Wetness { get; init; } = new(resolution, resolution);
    public Field2D Sediment { get; init; } = new(resolution, resolution);
    public Field2D SoilDepth { get; init; } = new(resolution, resolution);
    public Field2D Temperature { get; init; } = new(resolution, resolution);
    public Field2D Moisture { get; init; } = new(resolution, resolution);
    public TerrainLandscape? Landscape { get; internal set; }
    public TerrainBoundary? Boundary { get; internal set; }
    internal Field2D[]? Geology;
    Field2D? _empty;
    public Field2D Strata { get; init; } = new(resolution, resolution);

    public float SeaLevel { get; } = seaLevel;
    public float StrataBands { get; } = strataBands;

    internal Field2D[]? Subsoil;

    /// <summary>The mask by name.</summary>
    public Field2D Mask(TerrainMask mask) => mask switch
    {
        TerrainMask.Gravel or TerrainMask.Sand or TerrainMask.Silt or TerrainMask.Groundwater or TerrainMask.Seepage =>
            Subsoil?.ElementAtOrDefault((int)mask - (int)TerrainMask.Gravel) ?? (_empty ??= new(Resolution, Resolution)),
        TerrainMask.Height => Height,
        TerrainMask.Slope => Slope,
        TerrainMask.Curvature => Curvature,
        TerrainMask.Flow => Flow,
        TerrainMask.River => River,
        TerrainMask.Water => Water,
        TerrainMask.Wetness => Wetness,
        TerrainMask.Sediment => Sediment,
        TerrainMask.SoilDepth => SoilDepth,
        TerrainMask.Temperature => Temperature,
        TerrainMask.Moisture => Moisture,
        TerrainMask.Strata => Strata,
        TerrainMask.Hardness or TerrainMask.RockExposure or TerrainMask.SolarExposure or TerrainMask.Habitat or TerrainMask.Canopy =>
            Geology?[(int)mask - (int)TerrainMask.Hardness] ?? (_empty ??= new(Resolution, Resolution)),
        _ => throw new ArgumentOutOfRangeException(nameof(mask)),
    };
}

/// <summary>
/// Makes land by simulating how it forms rather than by drawing a heightmap. A starting shape rises a little each round while rain runs downhill and wears
/// the rock away where most water flows (the stream-power law, solved implicitly so any step size is stable and a round costs one pass over the map), hillsides
/// creep and crumble to their steepest stable angle, and rock bands of different hardness stand out as cliffs. Afterwards the flow, wetness, soil, climate and
/// sediment maps are worked out from the finished land, which is what materials are painted from. Plain data throughout: run it on a background job.
/// </summary>
public static partial class TerrainSimulator
{
    static readonly (int X, int Y, float Distance)[] Neighbours =
        [(1, 0, 1), (-1, 0, 1), (0, 1, 1), (0, -1, 1), (1, 1, 1.4142135f), (-1, 1, 1.4142135f), (1, -1, 1.4142135f), (-1, -1, 1.4142135f)];

    /// <summary>Runs the simulation. <paramref name="progress"/> gets 0..1 and a step name; cancelling throws <see cref="OperationCanceledException"/>.</summary>
    public static TerrainSimulationResult Run(TerrainSimulationSettings settings, Action<float, string>? progress = null, CancellationToken cancel = default)
        => RunCore(settings, progress, cancel, null);

    static TerrainSimulationResult RunCore(TerrainSimulationSettings settings, Action<float, string>? progress, CancellationToken cancel, RiparianMap? banks)
    {
        var s = settings;
        var kept = Math.Clamp(s.Resolution, 33, 2049);
        var iterations = Math.Clamp(s.Iterations, 0, 200);
        var cellX = s.Size.X / (kept - 1);
        var cellMetres = MathF.Max(s.Size.X, s.Size.Z) / (kept - 1);
        var noise = new NoiseSource(s.Seed);

        progress?.Invoke(0, "Shaping the land");
        var given = s.Start is { } supplied && supplied.Length == kept * kept ? supplied : null;
        // The grid worked on is wider than the one kept (except when reworking given land, whose edges mean something).
        var province = s.Province?.Checked();
        var geology = province == null ? null : new TerrainGeology(province);
        var boundary = province == null ? null : Catchment(province, geology!, s.Size, kept, s.SeaLevel * s.Size.Y, cancel);
        var margin = given is null && province == null ? (int)MathF.Round(Math.Clamp(s.Margin, 0, .5f) * (kept - 1)) : 0;
        var n = kept + 2 * margin;
        var h = given != null ? (float[])given.Clone() : province == null ? BaseHeights(s, n, kept, margin, noise) : new float[n*n];
        if (province != null)
        {
            var lowest = 0;
            bool hasExit = false;
            for (int i = 0; i < h.Length; ++i)
            {
                if (i % n == 0) cancel.ThrowIfCancellationRequested();
                int x = i % n, z = i / n;
                float u = x / (n - 1f) - .5f, v = z / (n - 1f) - .5f;
                if (given == null)
                {
                    float regional = geology!.Height(province.East + u * s.Size.X, province.North + v * s.Size.Z);
                    float local = noise.Fbm(u * 13, v * 13, 32, 5) * .055f * Maths.SmoothStep(0, .08f, .5f - Math.Max(Math.Abs(u), Math.Abs(v)));
                    h[i] = Math.Clamp(regional / Math.Max(s.Size.Y, 1) + local * Maths.SmoothStep(0, 45, regional), 0, 1);
                }
                if (x != 0 && z != 0 && x != n-1 && z != n-1) continue;
                if (s.SeaLevel > 0 && h[i] <= s.SeaLevel) boundary!.Outlet[i] = true;
                hasExit |= boundary!.Outlet[i];
                if (h[i] < h[lowest]) lowest = i;
            }
            if (!hasExit) boundary!.Outlet[lowest] = true;
        }
        var start = (float[])h.Clone();
        var strataTilt = new float[n * n];
        Jobs.ParallelFor(0, n, y =>
        {
            for (var x = 0; x < n; x++) strataTilt[y * n + x] = province != null
                ? geology!.Offset(province.East + (x / (n-1f) - .5f) * s.Size.X, province.North + (y / (n-1f) - .5f) * s.Size.Z) / province.BedThickness
                : noise.Fbm((x - margin) / (float)(kept - 1) * 1.5f + 40, (y - margin) / (float)(kept - 1) * 1.5f + 40, 7, 3) * .6f
                + noise.Fbm((x - margin) * .018f, (y - margin) * .018f, 91, 3) * .12f; // the layers dip and wander, so ledges are not perfect lines round a hill
        });

        var edge = EdgeDistance(n);
        var uplift = new float[n * n];
        for (var i = 0; i < uplift.Length; i++) uplift[i] = s.Uplift * (province == null ? 1 : .12f) * (.25f + .75f * start[i]) * Maths.SmoothStep(0, .01f, edge[i]);

        var receiver = new int[n * n];
        var order = new int[n * n];
        var filled = new float[n * n];
        var area = new float[n * n];
        var next = new float[n * n];
        var eroded = new float[n * n];
        var talusPerCell = MathF.Tan(s.Talus * MathF.PI / 180) * cellMetres / MathF.Max(s.Size.Y, 1e-3f);

        // Rain: the wind loses its water crossing hills, so how much falls differs across the map.
        var rain = Precipitation(h, n, s);
        var rainWeight = new float[n * n];
        for (var i = 0; i < rainWeight.Length; i++) rainWeight[i] = rain.Data[i] * s.Rain;

        boundary?.Feed(rainWeight, s.Size, s.Rain);
        var strataBands = province == null ? s.StrataBands : s.Size.Y / province.BedThickness;
        for (var iteration = 0; iteration < iterations; iteration++)
        {
            cancel.ThrowIfCancellationRequested();
            progress?.Invoke(.05f + .8f * iteration / Math.Max(1, iterations), $"Eroding ({iteration + 1}/{iterations})");

            if (!s.PinEdges && boundary == null) DrainEdges(h, n);
            Route(h, n, receiver, order, filled, boundary: boundary);
            Accumulate(rainWeight, receiver, order, area);

            // Implicit stream power: each cell's new height is a blend of its own (plus uplift) and its receiver's new height, so cells are
            // solved in the order water leaves the map. The more water through a cell and the softer its rock, the more it is pulled down.
            var reference = (float)kept;
            var channelHead = s.ChannelHead * kept * kept;
            Array.Copy(h, next, h.Length);
            for (var k = 0; k < order.Length; k++)
            {
                var c = order[k];
                var r = receiver[c];
                if (r < 0) continue;
                var (dx, dy) = (Math.Abs(c % n - r % n), Math.Abs(c / n - r / n));
                var distance = dx + dy == 2 ? 1.4142135f : 1f;
                var hardness = strataBands > 0 ? Hardness(h[c], c, strataBands, s.StrataContrast, strataTilt) : 1f;
                var factor = s.Erodibility * hardness * MathF.Pow(MathF.Max(0, area[c] - channelHead) / reference, s.AreaExponent) / distance;
                var value = (h[c] + uplift[c] + factor * next[r]) / (1 + factor);
                eroded[c] += MathF.Max(0, h[c] + uplift[c] - value);
                next[c] = value;
            }

            // Hillsides creep: soften the ground away from rivers (where there's little water, so little channel).
            var diffusion = Math.Clamp(s.Diffusion, 0, .25f);
            if (diffusion > 0)
            {
                Jobs.ParallelFor(1, n - 1, y =>
                {
                    for (var x = 1; x < n - 1; x++)
                    {
                        var i = y * n + x;
                        var average = (next[i - 1] + next[i + 1] + next[i - n] + next[i + n]) * .25f;
                        var hillside = 1 / (1 + area[i] / (reference * .5f));
                        h[i] = next[i] + diffusion * hillside * (average - next[i]);
                    }
                });
                for (var x = 0; x < n; x++) { h[x] = next[x]; h[(n - 1) * n + x] = next[(n - 1) * n + x]; h[x * n] = next[x * n]; h[x * n + n - 1] = next[x * n + n - 1]; }
            }
            else Array.Copy(next, h, h.Length);

            if (s.ThermalPasses > 0 && (iteration % 3 == 2 || iteration == iterations - 1)) Thermal(h, n, talusPerCell, 1);
        }

        progress?.Invoke(.85f, "Settling the cliffs");
        if (s.ThermalPasses > 1) Thermal(h, n, talusPerCell, s.ThermalPasses * 3);
        cancel.ThrowIfCancellationRequested();

        if (margin > 0)
        {
            // Cut the margin away: from here on only the map itself.
            float[] Kept(float[] wide)
            {
                var part = new float[kept * kept];
                for (var y = 0; y < kept; y++) Array.Copy(wide, (y + margin) * n + margin, part, y * kept, kept);
                return part;
            }
            (h, strataTilt, eroded) = (Kept(h), Kept(strataTilt), Kept(eroded));
            n = kept;
        }

        if (given is not null || province != null)
        {
            // Reworking part of a map: heights are already on the map's scale, and a pinned edge is exactly as it was.
            for (var i = 0; i < h.Length; i++) h[i] = Math.Clamp(h[i], 0, 1);
            if (s.PinEdges && given != null)
                for (var k = 0; k < n; k++)
                    foreach (var i in new[] { k, (n - 1) * n + k, k * n, k * n + n - 1 }) h[i] = given[i];
        }
        else
        {
            // Back to 0..1: the edges are the base level, so the lowest ground stays at zero.
            var (min, max) = (h.Min(), h.Max());
            var scale = max - min > 1e-9f ? 1 / (max - min) : 0;
            if (s.SeaLevel > 0) scale = max > 1e-9f ? 1 / max : 0; // keep zero as the sea floor's lowest
            for (var i = 0; i < h.Length; i++) h[i] = Math.Clamp((h[i] - (s.SeaLevel > 0 ? 0 : min)) * scale, 0, 1);
        }

        if (given is null && strataBands > 0 && s.Terracing > 0)
        {
            progress?.Invoke(.88f, "Laying the strata");
            Terrace(h, n, s, noise, strataTilt, cellMetres, strataBands);
            Thermal(h, n, talusPerCell, 4);
        }

        progress?.Invoke(.9f, "Reading the land");
        var result = new TerrainSimulationResult(n, s.Size, s.SeaLevel, strataBands) { Boundary = boundary };
        Array.Copy(h, result.Height.Data, h.Length);
        Measure(result, s, noise, strataTilt, eroded, cellX);
        if (province != null)
        {
            progress?.Invoke(.96f, "Mapping habitat and jointed outcrops");
            result.Landscape = TerrainLandscape.Bake(result, province, s, cancel, banks);
        }
        progress?.Invoke(1, "Done");
        return result;
    }

    // ---------------------------------------------------------------- the starting land

    static float[] BaseHeights(TerrainSimulationSettings s, int n, int kept, int margin, NoiseSource noise)
    {
        var heights = new Field2D(n, n);
        var octaves = Math.Clamp(s.Octaves, 1, 10);
        var edge = EdgeDistance(n);
        heights.Fill((x, y) =>
        {
            float u = (x - margin) / (float)(kept - 1), v = (y - margin) / (float)(kept - 1);   // 0..1 across the map that is kept
            var scale = s.Scale;
            float height;
            switch (s.Style)
            {
                case TerrainStyle.Mountains:
                {
                    var warp = noise.Fbm(u * scale + 9, v * scale + 3, 0, 3) * .35f;
                    height = noise.Ridged(u * scale + warp, v * scale - warp, 0, octaves) * .85f + noise.Fbm(u * scale * .5f, v * scale * .5f, 3, 3) * .15f + .1f;
                    break;
                }
                case TerrainStyle.CanyonDesert:
                {
                    // Broad flat-topped uplands cut by a few depressions: a gently warped plateau, stepped so the rim is a cliff from the start.
                    var warp = noise.Fbm(u * scale + 5, v * scale + 1, 0, 3) * .4f;
                    var broad = noise.Fbm(u * scale + warp, v * scale - warp, 0, octaves) * .5f + .5f;
                    height = Maths.SmoothStep(.3f, .62f, broad) * .8f + broad * .2f;
                    break;
                }
                case TerrainStyle.Islands:
                {
                    var (dx, dy) = (u - .5f, v - .5f);
                    var distance = MathF.Sqrt(dx * dx + dy * dy) * 2;
                    var shape = 1 - Maths.SmoothStep(.35f, 1f, distance + noise.Fbm(u * 3 + 20, v * 3 + 20, 0, 4) * .35f);
                    var land = noise.Fbm(u * scale, v * scale, 0, octaves) * .5f + .5f;
                    height = shape * (.25f + land * .55f + noise.Ridged(u * scale * 1.5f, v * scale * 1.5f, 0, 4) * .35f * shape);
                    break;
                }
                default:
                {
                    var warp = noise.Fbm(u * scale + 2, v * scale + 8, 0, 3) * .25f;
                    height = noise.Fbm(u * scale + warp, v * scale - warp, 0, octaves) * .5f + .5f;
                    break;
                }
            }
            height += noise.Perlin(u * kept * .12f, v * kept * .12f, 11) * s.Roughness;
            // The map edge is the base level that rivers drain to.
            return Math.Clamp(height, 0, 2) * Maths.SmoothStep(0, .008f, edge[y * n + x]);
        });
        return heights.Data;
    }

    /// <summary>
    /// Makes the map's edge a drain: each edge point sits just below its inland neighbours, so water leaves over the edge where it reaches it
    /// instead of pooling behind a rim.
    /// </summary>
    static void DrainEdges(float[] h, int n)
    {
        var edge = new float[4 * n];
        for (var k = 0; k < n; k++)
        {
            int a = Math.Clamp(k - 1, 1, n - 2), b = Math.Clamp(k + 1, 1, n - 2), c = Math.Clamp(k, 1, n - 2);
            edge[k] = Math.Min(Math.Min(h[n + a], h[n + b]), h[n + c]);                                    // top row looks down
            edge[n + k] = Math.Min(Math.Min(h[(n - 2) * n + a], h[(n - 2) * n + b]), h[(n - 2) * n + c]);   // bottom row looks up
            edge[2 * n + k] = Math.Min(Math.Min(h[a * n + 1], h[b * n + 1]), h[c * n + 1]);                // left column
            edge[3 * n + k] = Math.Min(Math.Min(h[a * n + n - 2], h[b * n + n - 2]), h[c * n + n - 2]);    // right column
        }
        for (var k = 0; k < n; k++)
        {
            h[k] = Math.Min(h[k], edge[k] - 1e-4f);
            h[(n - 1) * n + k] = Math.Min(h[(n - 1) * n + k], edge[n + k] - 1e-4f);
            h[k * n] = Math.Min(h[k * n], edge[2 * n + k] - 1e-4f);
            h[k * n + n - 1] = Math.Min(h[k * n + n - 1], edge[3 * n + k] - 1e-4f);
        }
    }

    /// <summary>Distance to the nearest map edge as a share of the map's width.</summary>
    static float[] EdgeDistance(int n)
    {
        var edge = new float[n * n];
        for (var y = 0; y < n; y++)
            for (var x = 0; x < n; x++)
                edge[y * n + x] = Math.Min(Math.Min(x, n - 1 - x), Math.Min(y, n - 1 - y)) / (float)(n - 1);
        return edge;
    }

    /// <summary>How resistant rock is at a height: 1 for soft rock, falling to 1/contrast for the hard bands.</summary>
    /// <summary>A number between 0 and 1 that is always the same for a band number and a seed (a band's own share of soft layer).</summary>
    static float BandShare(float band, int seed)
    {
        var x = MathF.Sin(band * 12.9898f + seed * 78.233f) * 43758.5453f;
        return x - MathF.Floor(x);
    }

    /// <summary>Where a band's soft layer ends and its hard one begins, as a share of the band: the band's own share, pulled towards a thin soft layer as terracing grows.</summary>
    static float StrataSplit(float band, TerrainSimulationSettings s)
    {
        var share = .22f + .58f * BandShare(band, s.Seed);
        return Maths.Lerp(share, .28f, Math.Clamp(s.Terracing, 0, 1));
    }

    /// <summary>
    /// Reshapes the land by its rock bands: height inside a band is moved so the soft layer takes a small part of it (a gentle ledge) and the hard layer
    /// the rest (a cliff), then steep rock gets cracks and blocks. The strata mask is read from the new heights, so the colours stay on the layers.
    /// </summary>
    static void Terrace(float[] h, int n, TerrainSimulationSettings s, NoiseSource noise, float[] tilt, float cellMetres, float bands)
    {
        var source = (float[])h.Clone();
        var strength = Math.Clamp(s.Terracing, 0, 1);
        var metresPerHeight = MathF.Max(s.Size.Y, 1e-3f);
        Jobs.ParallelFor(0, n, y =>
        {
            for (var x = 0; x < n; x++)
            {
                var i = y * n + x;
                var t = source[i] * bands + tilt[i];
                var band = MathF.Floor(t);
                var f = t - band;
                var share = .22f + .58f * BandShare(band, s.Seed);
                var split = StrataSplit(band, s);
                var eased = s.Province != null ? (f < .45f ? f * .55f : .2475f + (f - .45f) * (.7525f/.55f))
                    : f < share ? f / share * split : split + (f - share) / (1 - share) * (1 - split);
                h[i] = Math.Clamp(Maths.Lerp(source[i], (band + eased - tilt[i]) / bands, strength), 0, 1);
            }
        });
        if (s.RockDetail <= 0) return;
        var amplitude = s.RockDetail / metresPerHeight;
        var snapshot = (float[])h.Clone();
        Jobs.ParallelFor(1, n - 1, y =>
        {
            for (var x = 1; x < n - 1; x++)
            {
                var i = y * n + x;
                var gx = (snapshot[i + 1] - snapshot[i - 1]) * .5f * metresPerHeight / cellMetres;
                var gy = (snapshot[i + n] - snapshot[i - n]) * .5f * metresPerHeight / cellMetres;
                var steep = Maths.SmoothStep(.35f, 1.4f, MathF.Sqrt(gx * gx + gy * gy));
                if (steep <= 0) continue;
                // Blocky cracks (ridged) across the face, and flutes that run down it (stretched along the fall line is cheap here: stretched in height instead).
                var crack = noise.Ridged(x * .09f, y * .09f, 17, 3) - .5f;
                var flute = noise.Fbm(x * .3f, y * .3f, snapshot[i] * 260, 2);
                h[i] = Math.Clamp(snapshot[i] + (crack * .8f + flute * .5f) * amplitude * steep, 0, 1);
            }
        });
    }

    static float Hardness(float height, int cell, float bands, float contrast, float[] tilt)
    {
        var t = height * bands + tilt[cell];
        t -= MathF.Floor(t);
        var hard = Maths.SmoothStep(.0f, .12f, t) * (1 - Maths.SmoothStep(.4f, .52f, t)); // a thin hard cap over a thick soft band
        return 1 / (1 + hard * (Math.Max(1, contrast) - 1));
    }

    // ---------------------------------------------------------------- flow

    /// <summary>
    /// Works out where water goes from every cell: its receiver (the neighbour it drains to) and an order with receivers first, filling pits on the way
    /// (Barnes' priority flood), so every cell drains to the map's edge. Cheaper than a sort of the heights and it handles flat ground and basins.
    /// </summary>
    internal static void Route(float[] h, int n, int[] receiver, int[] order, float[] filled, float epsilon = 1e-4f, TerrainBoundary? boundary = null)
    {
        Array.Copy(h, filled, h.Length);
        var closed = new bool[h.Length];
        var open = new PriorityQueue<int, float>(n * 4);
        var pits = new Queue<int>();
        for (var x = 0; x < n; x++)
            foreach (var i in new[] { x, (n - 1) * n + x, x * n, x * n + n - 1 })
                if (!closed[i] && (boundary == null || boundary.Outlet[i])) { closed[i] = true; receiver[i] = -1; open.Enqueue(i, filled[i]); }

        var count = 0;
        while (open.Count > 0 || pits.Count > 0)
        {
            var c = pits.Count > 0 ? pits.Dequeue() : open.Dequeue();
            order[count++] = c;
            int cx = c % n, cy = c / n;
            foreach (var (dx, dy, _) in Neighbours)
            {
                int nx = cx + dx, ny = cy + dy;
                if (nx < 0 || ny < 0 || nx >= n || ny >= n) continue;
                var i = ny * n + nx;
                if (closed[i]) continue;
                closed[i] = true;
                receiver[i] = c;
                if (filled[i] <= filled[c]) { filled[i] = epsilon > 0 ? filled[c] + epsilon * (.3f + .7f * Hashing.Unit(Hashing.Mix((uint)i + 77u))) : MathF.BitIncrement(filled[c]); pits.Enqueue(i); } // a little jitter and slope keep flooded flats from draining in straight lines
                else open.Enqueue(i, filled[i]);
            }
        }
    }

    /// <summary>Adds up the rain draining through every cell (each cell's own, plus everything uphill).</summary>
    static void Accumulate(float[] rain, int[] receiver, int[] order, float[] area)
    {
        Array.Copy(rain, area, rain.Length);
        for (var k = order.Length - 1; k >= 0; k--)
        {
            var c = order[k];
            if (receiver[c] >= 0) area[receiver[c]] += area[c];
        }
    }

    static void Thermal(float[] h, int n, float talus, int passes)
    {
        var field = new Field2D(n, n, h);
        field.ThermalErode(passes, talus, .4f);
        Array.Copy(field.Data, h, h.Length);
    }

    // ---------------------------------------------------------------- climate

    /// <summary>
    /// Rain from a wind that crosses the map: it carries water in, drops some wherever it is forced up a slope, and arrives drier on the far side
    /// (rain shadow). Returns rain relative to the average, so 1 is typical.
    /// </summary>
    static Field2D Precipitation(float[] h, int n, TerrainSimulationSettings s)
    {
        var angle = s.WindDegrees * MathF.PI / 180;
        var wind = new Vector2(MathF.Cos(angle), MathF.Sin(angle));
        var keys = new float[n * n];
        var cells = new int[n * n];
        for (var i = 0; i < cells.Length; i++) { cells[i] = i; keys[i] = (i % n) * wind.X + (i / n) * wind.Y; }
        Array.Sort(keys, cells);

        var moisture = new Field2D(n, n);
        var height = new Field2D(n, n, h);
        var rain = new Field2D(n, n);
        var metresPerHeight = s.Size.Y / (MathF.Max(s.Size.X, s.Size.Z) / (n - 1));
        const float step = 1.5f;
        foreach (var c in cells)
        {
            float x = c % n, y = c / n;
            float ux = x - wind.X * step, uy = y - wind.Y * step;
            var outside = ux < 0 || uy < 0 || ux > n - 1 || uy > n - 1;
            var carried = outside ? 1f : moisture.Sample(ux, uy);
            var upwind = outside ? h[c] : height.Sample(ux, uy);
            var lift = Math.Clamp((h[c] - upwind) * metresPerHeight / step * 3, 0, 1);
            var fall = carried * (.004f + .12f * lift);
            rain.Data[c] = fall;
            var over = h[c] * s.Size.Y < s.SeaLevel * s.Size.Y; // wind over the sea picks water back up
            moisture.Data[c] = Math.Clamp(carried - fall + (over ? .02f : 0) + .0015f, 0, 1);
        }

        var mean = rain.Data.Average();
        for (var i = 0; i < rain.Data.Length; i++) rain.Data[i] = mean > 1e-9f ? Math.Clamp(rain.Data[i] / mean, .15f, 3f) : 1;
        return rain.Blur(2);
    }

    // ---------------------------------------------------------------- masks

    /// <summary>
    /// The masks for land that already exists (heights as 0..1 of <paramref name="size"/>'s height), so it can be painted by the same rules as simulated land.
    /// <paramref name="settled"/> says where loose material lies.
    /// </summary>
    internal static TerrainSimulationResult Describe(float[] heights, int n, Vector3 size, TerrainSimulationSettings s, float[] settled, RiparianMap? banks = null)
    {
        var settings = s.Clone();
        settings.Size = size;
        if (settings.Province != null && n >= 33)
        {
            settings.Resolution = n;
            settings.Start = heights;
            settings.ThermalPasses = settings.Iterations = 0;
            var measured = RunCore(settings, null, default, banks);
            measured.Landscape = measured.Landscape! with { Recipe = s.Clone() };
            return measured;
        }
        var result = new TerrainSimulationResult(n, size, settings.SeaLevel, settings.StrataBands);
        Array.Copy(heights, result.Height.Data, heights.Length);
        Measure(result, settings, new NoiseSource(settings.Seed), new float[n * n], settled, size.X / (n - 1));
        return result;
    }

    static void Measure(TerrainSimulationResult r, TerrainSimulationSettings s, NoiseSource noise, float[] strataTilt, float[] eroded, float cell)
    {
        var n = r.Resolution;
        var h = r.Height;
        var metresPerHeight = s.Size.Y;
        var (cellX, cellZ) = (s.Size.X / (n - 1), s.Size.Z / (n - 1));

        // Flow on the finished land (with the sea as a drain).
        var receiver = new int[n * n];
        var order = new int[n * n];
        var filled = new float[n * n];
        var drained = (float[])h.Data.Clone();
        if (r.Boundary == null) DrainEdges(drained, n);
        Route(drained, n, receiver, order, filled, boundary: r.Boundary);
        var exact = new float[n * n];
        Route(drained, n, new int[n * n], new int[n * n], exact, 0, r.Boundary); // the same fill without the slope, so a lake's depth is its real depth
        var rain = Precipitation(h.Data, n, s);
        var rainWeight = new float[n * n];
        for (var i = 0; i < rainWeight.Length; i++) rainWeight[i] = rain.Data[i] * s.Rain;
        r.Boundary?.Feed(rainWeight, s.Size, s.Rain);
        var area = new float[n * n];
        Accumulate(rainWeight, receiver, order, area);

        var maxArea = Math.Max(1e-6f, area.Max());
        var riverStart = Math.Max(1, s.RiverArea * n * n * s.Rain);
        Jobs.ParallelFor(0, n, y =>
        {
            for (var x = 0; x < n; x++)
            {
                var i = y * n + x;
                var hx = (h[x + 1, y] - h[x - 1, y]) / (x == 0 || x == n - 1 ? 1 : 2) / cellX * metresPerHeight;
                var hz = (h[x, y + 1] - h[x, y - 1]) / (y == 0 || y == n - 1 ? 1 : 2) / cellZ * metresPerHeight;
                var slope = MathF.Atan(MathF.Sqrt(hx * hx + hz * hz)) * 180 / MathF.PI;
                r.Slope.Data[i] = slope;
                var laplacian = (h[x - 1, y] + h[x + 1, y] + h[x, y - 1] + h[x, y + 1] - 4 * h[x, y]) * metresPerHeight / cell;
                r.Curvature.Data[i] = MathF.Tanh(-laplacian * 3);
                r.Flow.Data[i] = MathF.Log(1 + area[i]) / MathF.Log(1 + maxArea);
                r.Moisture.Data[i] = Math.Clamp(rain.Data[i] / 2, 0, 1);
                var rise = s.BaseElevation + h.Data[i] * s.Size.Y;
                r.Temperature.Data[i] = s.SeaTemperature - s.LapseRate * rise / 1000 + (s.Province is { } climate
                    ? (climate.North + (y / (n-1f)-.5f)*s.Size.Z) / climate.Span * 3
                    : (y / (float)(n - 1) - .5f) * 3);
                r.Water.Data[i] = Math.Max(Math.Max(0, (exact[i] - drained[i]) * metresPerHeight - .25f), Math.Max(0, (s.SeaLevel - h.Data[i]) * metresPerHeight));
                var bands = r.StrataBands > 0 ? r.StrataBands : 1;
                var t = h.Data[i] * bands + strataTilt[i];
                // Each band has a thickness of its own (the first part of it, up to a changing share, is the soft layer's, the rest the hard cap's) so the stripes aren't evenly spaced
                // like a flag: the mask still runs 0 to 1 over a band, with the .45 mark moved to where that band's layers meet.
                var band = MathF.Floor(t);
                var f = t - band;
                var share = StrataSplit(band, s);
                r.Strata.Data[i] = r.Boundary != null ? f : f < share ? f / share * .45f : .45f + (f - share) / (1 - share) * .55f;
            }
        });

        // Rivers: wide where lots of water passes. A short blur gives banks a soft edge.
        for (var y = 0; y < n; y++)
            for (var x = 0; x < n; x++)
            {
                var i = y * n + x;
                var core = Maths.SmoothStep(riverStart * .6f, riverStart * 2.5f, area[i]) * (1 - Maths.SmoothStep(45, 75, r.Slope.Data[i]));
                if (core <= 0) continue;
                // Bigger rivers are wider: stamp a soft disc whose radius grows with the water they carry.
                var radius = Math.Min(5, .8f + .45f * MathF.Log2(1 + area[i] / riverStart));
                var reach = (int)MathF.Ceiling(radius);
                for (var dy = -reach; dy <= reach; dy++)
                    for (var dx = -reach; dx <= reach; dx++)
                    {
                        int px = x + dx, py = y + dy;
                        if (px < 0 || py < 0 || px >= n || py >= n) continue;
                        var fall = 1 - MathF.Sqrt(dx * dx + dy * dy) / (radius + .5f);
                        if (fall <= 0) continue;
                        var j = py * n + px;
                        r.River.Data[j] = MathF.Max(r.River.Data[j], core * Maths.SmoothStep(0, .6f, fall));
                    }
            }

        // Wetness: the topographic wetness index (water arriving per width, over how fast it leaves) scaled to 0..1, wettest at water's edge.
        var wet = new Field2D(n, n);
        for (var i = 0; i < wet.Data.Length; i++)
        {
            var tan = MathF.Tan(Math.Max(r.Slope.Data[i], .5f) * MathF.PI / 180);
            wet.Data[i] = MathF.Log(MathF.Max(area[i] * cell / tan, 1e-12f));
        }
        var (low, high) = Percentiles(wet.Data, .02f, .985f);
        for (var i = 0; i < wet.Data.Length; i++)
            r.Wetness.Data[i] = r.Water.Data[i] > 0 ? 1 : Math.Clamp(Math.Max((wet.Data[i] - low) / Math.Max(high - low, 1e-6f), r.River.Data[i] * .9f), 0, 1);

        // Sediment: what the rivers wore away travels downstream and settles where the ground flattens.
        var flux = new float[n * n];
        Array.Copy(eroded, flux, flux.Length);
        for (var k = order.Length - 1; k >= 0; k--)
        {
            var c = order[k];
            if (receiver[c] >= 0) flux[receiver[c]] += flux[c];
        }
        var settled = new Field2D(n, n);
        for (var i = 0; i < settled.Data.Length; i++)
        {
            var flat = 1 - Maths.SmoothStep(1.5f, 9, r.Slope.Data[i]);
            settled.Data[i] = MathF.Sqrt(flux[i]) * flat;
        }
        settled.Blur(2);
        var top = Percentiles(settled.Data, .5f, .98f).High;
        for (var i = 0; i < settled.Data.Length; i++) r.Sediment.Data[i] = Math.Clamp(settled.Data[i] / Math.Max(top, 1e-9f), 0, 1);

        // Soil: thick on gentle ground and in hollows, thin on steep ridges, with the settled sediment on top.
        for (var i = 0; i < r.SoilDepth.Data.Length; i++)
        {
            var steep = Maths.SmoothStep(18, 55, r.Slope.Data[i]);
            var hollow = .5f + r.Curvature.Data[i] * -.5f;
            r.SoilDepth.Data[i] = Math.Clamp((1 - steep) * (.35f + .4f * hollow) + .35f * r.Sediment.Data[i], 0, 1) * (1 - .7f * Maths.SmoothStep(.8f, 1f, r.Height.Data[i]));
        }
    }

    static (float Low, float High) Percentiles(float[] values, float lowShare, float highShare)
    {
        var sorted = (float[])values.Clone();
        Array.Sort(sorted);
        return (sorted[(int)(lowShare * (sorted.Length - 1))], sorted[(int)(highShare * (sorted.Length - 1))]);
    }
}
