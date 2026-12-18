using System.Text.Json;

namespace Geewiz;

/// <summary>
/// A whole look for a scene's surroundings: the time of day, the clouds (how much, how high, heaped or layered, and the thin sheets above), the weather (rain and wind),
/// and the air (haze, and mist close to the ground). Built in (<see cref="BuiltIn"/>) or saved as a <c>.environment</c> file. Two of them blend smoothly, so a scene can go
/// from one to the next.
/// </summary>
public sealed record EnvironmentPreset
{
    public const string Extension = ".environment";

    public string Name { get; init; } = "Preset";
    public string Description { get; init; } = "";

    /// <summary>Hours, 0 to 24: where the sun is (and the moon and stars at night).</summary>
    public float TimeOfDay { get; init; } = 12;

    // The low clouds: how much of the sky, how thick, how high their base and how deep the layer (metres), heaped (0) or in flat sheets (1), and how wispy.
    public float CloudCover { get; init; } = 0.3f;
    public float CloudDensity { get; init; } = 1;
    public float CloudBase { get; init; } = 1500;
    public float CloudDepth { get; init; } = 1200;
    public float CloudLayering { get; init; }
    public float CloudDetail { get; init; } = 0.5f;

    /// <summary>The thin sheets above: altocumulus around 4 km and cirrus around 8 km, 0 to 1 of the sky.</summary>
    public float MiddleClouds { get; init; }
    public float HighClouds { get; init; } = 0.15f;

    /// <summary>0 to 1: how hard it rains.</summary>
    public float Rain { get; init; }

    /// <summary>The wind's strength (0 calm, 1 a stiff breeze, 2 a gale) and how gusty it is (0 to 1).</summary>
    public float Wind { get; init; } = 0.4f;
    public float Gustiness { get; init; } = 0.4f;

    /// <summary>How hazy the air is (1 is a usual clear day; higher is milkier and shortens how far you can see).</summary>
    public float Haze { get; init; } = 1;

    /// <summary>Mist lying close to the ground: how much it thickens per metre (0 none; 0.02 is a thick sea fog).</summary>
    public float Mist { get; init; }

    /// <summary>How high the mist reaches, in metres above the sea (or the ground): it thins upwards, so the sky clears overhead.</summary>
    public float MistHeight { get; init; } = 60;

    /// <summary>Between two presets: every number eased from one to the other (the time of day the short way round the clock).</summary>
    public static EnvironmentPreset Lerp(EnvironmentPreset a, EnvironmentPreset b, float t)
    {
        static float L(float x, float y, float t) => x + (y - x) * t;
        var hours = b.TimeOfDay - a.TimeOfDay;
        hours -= 24 * MathF.Round(hours / 24);
        var time = (a.TimeOfDay + hours * t + 24) % 24;
        return new EnvironmentPreset
        {
            Name = t < 0.5f ? a.Name : b.Name, Description = t < 0.5f ? a.Description : b.Description, TimeOfDay = time,
            CloudCover = L(a.CloudCover, b.CloudCover, t), CloudDensity = L(a.CloudDensity, b.CloudDensity, t), CloudBase = L(a.CloudBase, b.CloudBase, t),
            CloudDepth = L(a.CloudDepth, b.CloudDepth, t), CloudLayering = L(a.CloudLayering, b.CloudLayering, t), CloudDetail = L(a.CloudDetail, b.CloudDetail, t),
            MiddleClouds = L(a.MiddleClouds, b.MiddleClouds, t), HighClouds = L(a.HighClouds, b.HighClouds, t), Rain = L(a.Rain, b.Rain, t), Wind = L(a.Wind, b.Wind, t),
            Gustiness = L(a.Gustiness, b.Gustiness, t), Haze = L(a.Haze, b.Haze, t), Mist = L(a.Mist, b.Mist, t), MistHeight = L(a.MistHeight, b.MistHeight, t),
        };
    }

    /// <summary>Ready-made looks (numbers our own).</summary>
    public static readonly EnvironmentPreset[] BuiltIn =
    [
        new() { Name = "Clear Summer Afternoon", Description = "High sun, a few fair-weather clouds, a light breeze.", TimeOfDay = 15.5f,
            CloudCover = 0.4f, CloudBase = 1500, CloudDepth = 900, CloudDetail = 0.6f, HighClouds = 0.15f, Wind = 0.3f, Gustiness = 0.3f },
        new() { Name = "Overcast Morning", Description = "A low grey sheet of stratus, flat light and a little haze.", TimeOfDay = 8.5f,
            CloudCover = 0.97f, CloudDensity = 1.2f, CloudBase = 600, CloudDepth = 500, CloudLayering = 1, CloudDetail = 0.3f, MiddleClouds = 0.3f, HighClouds = 0,
            Wind = 0.5f, Haze = 1.6f, Mist = 0.003f },
        new() { Name = "Golden Hour", Description = "A low warm sun, long shadows, broken cloud catching the light.", TimeOfDay = 19.2f,
            CloudCover = 0.3f, CloudBase = 1400, CloudDepth = 900, MiddleClouds = 0.45f, HighClouds = 0.3f, Wind = 0.2f, Gustiness = 0.2f, Haze = 1.3f },
        new() { Name = "Coastal Mist", Description = "Sea fog lying on the ground under a low layer, the sun a pale disc.", TimeOfDay = 9.5f,
            CloudCover = 0.6f, CloudBase = 400, CloudDepth = 400, CloudLayering = 1, CloudDetail = 0.3f, HighClouds = 0.1f, Wind = 0.3f, Haze = 2.5f, Mist = 0.02f },
        new() { Name = "Approaching Thunderstorm", Description = "Towering storm clouds building, the wind picking up, the first rain.", TimeOfDay = 16.5f,
            CloudCover = 0.55f, CloudDensity = 1.3f, CloudBase = 900, CloudDepth = 6500, CloudDetail = 0.6f, MiddleClouds = 0.25f, HighClouds = 0.2f,
            Rain = 0.3f, Wind = 1.2f, Gustiness = 0.8f, Haze = 1.4f },
        new() { Name = "Heavy Rainfall", Description = "A thick grey rain cloud from horizon to horizon, rain, gusty wind.", TimeOfDay = 13,
            CloudCover = 1, CloudDensity = 1.6f, CloudBase = 450, CloudDepth = 1800, CloudLayering = 1, CloudDetail = 0.3f, MiddleClouds = 0.8f, HighClouds = 0.5f,
            Rain = 1, Wind = 1.1f, Gustiness = 0.7f, Haze = 2, Mist = 0.0035f },
        new() { Name = "Moonlit Night", Description = "Late night, a few clouds, stars, still air.", TimeOfDay = 23.5f,
            CloudCover = 0.2f, CloudBase = 1500, CloudDepth = 900, HighClouds = 0.2f, Wind = 0.2f, Gustiness = 0.2f },
    ];

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public string ToJson() => JsonSerializer.Serialize(this, Json) + "\n";

    public static EnvironmentPreset Parse(string json) => JsonSerializer.Deserialize<EnvironmentPreset>(json, Json) ?? new EnvironmentPreset();

    /// <summary>The project's folder, for finding .environment files. Set by the editor.</summary>
    public static string? ProjectRoot { get; set; }

    /// <summary>A preset by built-in name or project path (null if there's none).</summary>
    public static EnvironmentPreset? Find(string? reference)
    {
        if (string.IsNullOrWhiteSpace(reference)) return null;
        if (BuiltIn.FirstOrDefault(p => string.Equals(p.Name, reference, StringComparison.OrdinalIgnoreCase)) is { } builtIn) return builtIn;
        if (ProjectRoot is not { } root || !reference.EndsWith(Extension, StringComparison.OrdinalIgnoreCase)) return null;
        var path = Path.Combine(root, reference.Replace('/', Path.DirectorySeparatorChar));
        try { return File.Exists(path) ? Parse(File.ReadAllText(path)) with { Name = Path.GetFileNameWithoutExtension(path) } : null; }
        catch (Exception e) when (e is IOException or JsonException) { Core.Log.Warning($"Couldn't read {reference}: {e.Message}"); return null; }
    }

    /// <summary>Every preset to choose from: the built-ins, then the project's .environment files.</summary>
    public static IReadOnlyList<string> Available()
    {
        var list = BuiltIn.Select(p => p.Name).ToList();
        if (ProjectRoot is { } root && Directory.Exists(Path.Combine(root, "Assets")))
            list.AddRange(Directory.EnumerateFiles(Path.Combine(root, "Assets"), "*" + Extension, SearchOption.AllDirectories)
                .Select(f => Path.GetRelativePath(root, f).Replace('\\', '/')).Order(StringComparer.OrdinalIgnoreCase));
        return list;
    }

    /// <summary>
    /// Sets the scene's surroundings to this look. <paramref name="time"/>, <paramref name="clouds"/> and <paramref name="air"/> say which parts it is in charge of; rain and wind
    /// go to the scene's <see cref="Weather"/> when it has one (which makes the rain fall and things wet), or straight to the wind otherwise.
    /// </summary>
    public void ApplyTo(Scene scene, bool time = true, bool clouds = true, bool weather = true, bool air = true)
        => Apply(scene,time,clouds,weather,air,null);

    internal void Apply(Scene scene,bool time,bool clouds,bool weather,bool air,EnvironmentDirector? source)
    {
        var e = scene.Environment;
        if (time) (e.SunFromTimeOfDay, e.TimeOfDay) = (true, (TimeOfDay % 24 + 24) % 24);
        if (clouds)
        {
            e.Clouds = true;
            (e.CloudCoverage, e.CloudDensity, e.CloudBase, e.CloudThickness) = (Math.Clamp(CloudCover, 0, 1), MathF.Max(CloudDensity, 0), MathF.Max(CloudBase, 10), MathF.Max(CloudDepth, 10));
            (e.CloudLayering, e.CloudDetail, e.CloudMiddle, e.CloudHigh) = (Math.Clamp(CloudLayering, 0, 1), Math.Clamp(CloudDetail, 0, 1), Math.Clamp(MiddleClouds, 0, 1), Math.Clamp(HighClouds, 0, 1));
        }
        if (weather)
        {
            if (Weather.Of(scene) is { } w)
            {
                var state=new WeatherState(Math.Clamp(Rain,0,1),MathF.Max(Wind,0),Math.Clamp(Gustiness,0,1),Math.Clamp(CloudCover,0,1),MathF.Max(CloudDensity,0));
                if (source==null) w.Override=state;
                else w.Direct(source,state);
            }
            else (e.WindStrength, e.WindGustiness) = (MathF.Max(Wind, 0), Math.Clamp(Gustiness, 0, 1));
        }
        if (air)
        {
            e.Haze = MathF.Max(Haze, 0);
            if (Mist > 0)
            {
                (e.Fog, e.FogMatchesSky, e.FogDensity, e.FogHeight) = (FogMode.Exponential, true, Mist, MathF.Max(MistHeight, 1));
                // It lies on the sea when there is one.
                if (scene.Active<Water>().FirstOrDefault(w => w.Enabled && w.Infinite) is { } sea) e.FogFloor = sea.Level;
            }
            else if (e.Fog == FogMode.Exponential) e.Fog = FogMode.Off;
        }
    }
}

/// <summary>
/// Sets the whole look of a scene from one preset (<see cref="EnvironmentPreset"/>): time of day, clouds, weather and air, kept in step with each other. Change
/// <see cref="Preset"/> (or call <see cref="Play"/> from a script) and it blends to the new look over <see cref="TransitionSeconds"/>. The switches say which parts it
/// is in charge of, so a scene can keep its own time of day, say, and take only the weather. With a <see cref="Weather"/> on the scene it tells it the rain and wind
/// (and the weather's own preset and simulation wait while it does).
/// </summary>
public sealed class EnvironmentDirector : Component
{
    /// <summary>A built-in preset's name ("Golden Hour") or a project .environment file.</summary>
    public string Preset { get; set; } = "Clear Summer Afternoon";

    /// <summary>Seconds a change of preset takes to blend in.</summary>
    public float TransitionSeconds { get; set; } = 20;

    public bool ControlTimeOfDay { get; set; } = true;
    public bool ControlClouds { get; set; } = true;
    public bool ControlWeather { get; set; } = true;
    public bool ControlAir { get; set; } = true;

    EnvironmentPreset? _from, _shown;
    string? _heading;
    float _blend = 1, _length;

    /// <summary>The look as it is now, part way through a change.</summary>
    [System.Text.Json.Serialization.JsonIgnore, Hide] public EnvironmentPreset? Current => _shown;

    /// <summary>How far through a change it is (1: settled).</summary>
    [System.Text.Json.Serialization.JsonIgnore, Hide] public float Progress => _blend;

    /// <summary>Blends to another preset over <paramref name="seconds"/> (the usual <see cref="TransitionSeconds"/> when left out; 0 at once).</summary>
    public void Play(string preset, float seconds = -1)
    {
        Preset = preset;
        _length = seconds;
    }

    /// <summary>Moves the blend on and sets the scene (each frame of a running game).</summary>
    internal void Step(float dt)
    {
        if (Entity?.Scene is not { } scene) return;
        var target = EnvironmentPreset.Find(Preset);
        if (target is null)
        {
            _shown=null;
            Weather.Of(scene)?.Direct(this,null);
            return;
        }
        if (_shown is null) (_shown, _from, _heading, _blend) = (target, target, Preset, 1);
        if (Preset != _heading)
        {
            (_from, _heading, _blend) = (_shown, Preset, 0);
            if (_length < 0) _length = TransitionSeconds;
        }
        var length = _length >= 0 ? _length : TransitionSeconds;
        _blend = length <= 0 ? 1 : MathF.Min(_blend + dt / length, 1);
        if (_blend >= 1) _length = -1;
        _shown = EnvironmentPreset.Lerp(_from!, target, _blend * _blend * (3 - 2 * _blend));
        _shown.Apply(scene, ControlTimeOfDay, ControlClouds, ControlWeather, ControlAir,this);
    }

    /// <summary>Sets the scene to the preset at once (the editor's preview).</summary>
    public void ApplyNow()
    {
        if (Entity?.Scene is not { } scene || EnvironmentPreset.Find(Preset) is not { } preset) return;
        (_shown, _from, _heading, _blend) = (preset, preset, Preset, 1);
        preset.Apply(scene, ControlTimeOfDay, ControlClouds, ControlWeather, ControlAir,this);
    }

    public static EnvironmentDirector? Of(Scene scene) => scene.Active<EnvironmentDirector>().FirstOrDefault(d => d.Enabled);

    internal static void StepAll(Scene scene, float dt) => Of(scene)?.Step(dt);
}
