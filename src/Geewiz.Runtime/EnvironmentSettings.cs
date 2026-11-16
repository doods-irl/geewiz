using System.Numerics;

namespace Geewiz;

/// <summary>Gradient: two colours and a sun. Color: flat. Physical: a simulated atmosphere around a planet, coloured by the sun.</summary>
public enum SkyMode { Gradient, Color, Physical }

public enum AmbientMode { Sky, Color }

/// <summary>Atmosphere: distant things fade into the physical sky's air (blue away from the sun, warm towards it).</summary>
public enum FogMode { Off, Linear, Exponential, ExponentialSquared, Atmosphere }

/// <summary>What fills the background of a camera: the scene's sky, or the camera's own background colour.</summary>
public enum CameraClear { Sky, Color }

/// <summary>
/// A scene's surroundings: the sky (a gradient with a sun disc, a flat colour, or a physically simulated
/// atmosphere), where the sun is (by time of day), the ambient light that fills shadows, and fog. Saved with
/// the scene; edited in Window > Environment.
/// </summary>
public sealed class EnvironmentSettings
{
    // ---------------------------------------------------------------- sky

    public SkyMode Sky { get; set; } = SkyMode.Gradient;

    /// <summary>Gradient sky: straight up.</summary>
    public Vector4 SkyTop { get; set; } = new(0.32f, 0.5f, 0.8f, 1f);

    /// <summary>Gradient sky: at the horizon.</summary>
    public Vector4 SkyHorizon { get; set; } = new(0.74f, 0.81f, 0.9f, 1f);

    /// <summary>Gradient sky: below the horizon.</summary>
    public Vector4 SkyGround { get; set; } = new(0.33f, 0.32f, 0.31f, 1f);

    /// <summary>How quickly the sky turns from horizon to top colour: higher is a thinner horizon band.</summary>
    public float HorizonSharpness { get; set; } = 2.5f;

    /// <summary>Flat sky: its colour.</summary>
    public Vector4 SkyColor { get; set; } = new(0.19f, 0.3f, 0.47f, 1f);

    // ---------------------------------------------------------------- physical sky (see Atmosphere)

    /// <summary>Physical sky: brightness, in stops (+1 is twice as bright).</summary>
    public float Exposure { get; set; }

    /// <summary>Physical sky: the planet's radius in km (Earth: 6360). Smaller planets have a more curved horizon.</summary>
    public float PlanetRadius { get; set; } = 6360;

    /// <summary>Physical sky: how high the atmosphere reaches, in km.</summary>
    public float AtmosphereThickness { get; set; } = 100;

    /// <summary>Physical sky: how much air (scatters blue light: the blue sky and red sunsets). 1 is Earth's.</summary>
    public float AirDensity { get; set; } = 1;

    /// <summary>Physical sky: how quickly the air thins with height, in km (it's ~37% as dense this high up).</summary>
    public float AirHeight { get; set; } = 8;

    /// <summary>Physical sky: dust and water droplets (a whitish glow around the sun, hazy horizons). 1 is a clear day.</summary>
    public float Haze { get; set; } = 1;

    /// <summary>Physical sky: haze stays low; how quickly it thins with height, in km.</summary>
    public float HazeHeight { get; set; } = 1.2f;

    /// <summary>Physical sky: how much haze scatters light forwards (0 evenly, 0.95 a tight bright halo around the sun).</summary>
    public float HazeForwardScattering { get; set; } = 0.8f;

    /// <summary>Physical sky: the ozone layer absorbs orange light, keeping twilight skies blue. 1 is Earth's.</summary>
    public float Ozone { get; set; } = 1;

    /// <summary>Physical sky: the ozone layer's middle and thickness, in km.</summary>
    public float OzoneAltitude { get; set; } = 25;

    public float OzoneThickness { get; set; } = 30;

    /// <summary>Physical sky: the planet's surface colour, seen below the horizon and lighting things from below.</summary>
    public Vector4 GroundColor { get; set; } = new(0.3f, 0.28f, 0.25f, 1f);

    /// <summary>Physical sky: light scattered more than once (brightens the sky, softens twilight). 0..1.</summary>
    public float MultipleScattering { get; set; } = 0.4f;

    /// <summary>Physical sky: the faint glow of a night sky (stars, airglow), so nights aren't pitch black.</summary>
    public Vector4 NightSky { get; set; } = new(0.008f, 0.011f, 0.024f, 1f);

    /// <summary>Physical sky: near the horizon the air bends sunlight, lifting and flattening the sun's disc.</summary>
    public bool AtmosphericRefraction { get; set; } = true;

    /// <summary>
    /// Atmosphere fog: how many times thicker than real air (real air only hazes things kilometres away;
    /// larger values bring the effect into a scene's scale).
    /// </summary>
    public float AtmosphereFogScale { get; set; } = 40;

    // ---------------------------------------------------------------- clouds

    /// <summary>Volumetric clouds: a layer of 3D cloud lit by the main light, casting shadows on the scene.</summary>
    public bool Clouds { get; set; }

    /// <summary>How much of the sky they cover, 0..1.</summary>
    public float CloudCoverage { get; set; } = 0.45f;

    /// <summary>How thick (dark and solid) they are. 1 is fair-weather cumulus.</summary>
    public float CloudDensity { get; set; } = 1f;

    /// <summary>The cloud layer's bottom, in metres above the ground.</summary>
    public float CloudBase { get; set; } = 1500f;

    /// <summary>How tall the cloud layer is, in metres.</summary>
    public float CloudThickness { get; set; } = 1500f;

    /// <summary>How big the clouds are: metres across the cloud pattern.</summary>
    public float CloudSize { get; set; } = 5000f;

    /// <summary>Wispy, eroded edges (0: smooth puffs).</summary>
    public float CloudDetail { get; set; } = 0.5f;

    /// <summary>How brightly clouds glow when you look towards the sun through their edges (0..0.9).</summary>
    public float CloudSilverLining { get; set; } = 0.6f;

    /// <summary>Which way the wind blows the clouds, in degrees (0: towards −Z).</summary>
    public float WindDirection { get; set; } = 30f;

    /// <summary>Wind speed, metres per second.</summary>
    public float WindSpeed { get; set; } = 10f;

    /// <summary>Clouds shade the scene from the main light.</summary>
    public bool CloudShadows { get; set; } = true;

    /// <summary>How dark cloud shadows are, 0..1.</summary>
    public float CloudShadowStrength { get; set; } = 0.8f;

    // ---------------------------------------------------------------- sun position

    /// <summary>Turn the main directional light to where the sun is at <see cref="TimeOfDay"/>.</summary>
    public bool SunFromTimeOfDay { get; set; }

    /// <summary>Hours (local solar time): 12 is noon, when the sun is highest.</summary>
    public float TimeOfDay { get; set; } = 10;

    /// <summary>Degrees north of the equator (negative: south). Higher latitudes have lower suns and longer golden hours.</summary>
    public float Latitude { get; set; } = 45;

    /// <summary>1–365: the season (172 is the June solstice).</summary>
    public float DayOfYear { get; set; } = 172;

    /// <summary>Which way is north, in degrees turned from −Z.</summary>
    public float NorthHeading { get; set; }

    // ---------------------------------------------------------------- ambient

    /// <summary>Sky: shadows facing up are tinted like the sky, facing down like the ground. Color: one flat colour.</summary>
    public AmbientMode Ambient { get; set; } = AmbientMode.Sky;

    public Vector4 AmbientColor { get; set; } = new(0.22f, 0.23f, 0.26f, 1f);

    /// <summary>How bright the ambient light is.</summary>
    public float AmbientIntensity { get; set; } = 0.45f;

    // ---------------------------------------------------------------- fog

    public FogMode Fog { get; set; } = FogMode.Off;

    /// <summary>Use the sky's horizon colour, so distant things fade into the sky.</summary>
    public bool FogMatchesSky { get; set; } = true;

    public Vector4 FogColor { get; set; } = new(0.74f, 0.81f, 0.9f, 1f);

    /// <summary>Linear fog: where it starts and where it's complete, in metres from the camera.</summary>
    public float FogStart { get; set; } = 10f;

    public float FogEnd { get; set; } = 80f;

    /// <summary>Exponential fog: how thick it is.</summary>
    public float FogDensity { get; set; } = 0.03f;

    // ---------------------------------------------------------------- derived

    static Vector3 Rgb(Vector4 c) => new(c.X, c.Y, c.Z);

    /// <summary>The ambient light from above and from below (linear light, for shaders).</summary>
    public (Vector3 Sky, Vector3 Ground) AmbientLight()
    {
        var intensity = MathF.Max(0, AmbientIntensity);
        if (Ambient == AmbientMode.Color) return (Rgb(AmbientColor) * intensity, Rgb(AmbientColor) * intensity);
        var sky = Sky == SkyMode.Gradient ? Vector3.Lerp(Rgb(SkyTop), Rgb(SkyHorizon), 0.4f) : Rgb(SkyColor);
        var ground = Sky == SkyMode.Gradient ? Rgb(SkyGround) : Rgb(SkyColor) * 0.6f;
        return (sky * intensity, ground * intensity);
    }

    /// <summary>The colour distant things fade into.</summary>
    public Vector3 EffectiveFogColor() =>
        !FogMatchesSky ? Rgb(FogColor) : Sky == SkyMode.Gradient ? Rgb(SkyHorizon) : Rgb(SkyColor);
}
