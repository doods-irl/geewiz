using System.Numerics;

namespace Geewiz;

/// <summary>Gradient: two colours and a sun. Color: flat. Physical: a simulated atmosphere around a planet, coloured by the sun.</summary>
public enum SkyMode { Gradient, Color, Physical }

public enum AmbientMode { Sky, Color }

/// <summary>Atmosphere: distant things fade into the physical sky's air (blue away from the sun, warm towards it).</summary>
public enum FogMode { Off, Linear, Exponential, ExponentialSquared, Atmosphere, Falloff }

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

    /// <summary>Cache clear-air radiance above the horizon for each main camera.</summary>
    public bool SkyViewLut { get; set; }

    /// <summary>Physical sky: the planet's radius in km (Earth: 6360). Smaller planets have a more curved horizon.</summary>
    public float PlanetRadius { get; set; } = 6360;

    /// <summary>Physical sky: how high the atmosphere reaches, in km.</summary>
    public float AtmosphereThickness { get; set; } = 100;

    /// <summary>Physical sky: how much air (scatters blue light: the blue sky and red sunsets). 1 is Earth's.</summary>
    public float AirDensity { get; set; } = 1;

    /// <summary>
    /// Physical sky: the colour a clear sky takes, which is how much of each colour of light the air scatters. The default is Earth's blue; a dusty tan gives a Martian sky
    /// (and bluer sunsets). With <see cref="AirDensity"/>, which says how much of that air there is.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public Vector4 AirColor { get; set; } = Atmosphere.EarthAirColor;

    /// <summary>Saved only when it isn't Earth's, so scene files made before stay as they were.</summary>
    [System.Text.Json.Serialization.JsonInclude, System.Text.Json.Serialization.JsonPropertyName("airColor")]
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    internal Vector4? SavedAirColor
    {
        get => AirColor == Atmosphere.EarthAirColor ? null : AirColor;
        set => AirColor = value ?? Atmosphere.EarthAirColor;
    }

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
    public bool AerialPerspectiveLut { get; set; }

    // ---------------------------------------------------------------- clouds

    /// <summary>Volumetric clouds: a layer of 3D cloud lit by the main light, casting shadows on the scene.</summary>
    public bool Clouds { get; set; }

    /// <summary>Procedural weather's map of the sky, while it runs: the clouds are shaped by it. Not saved.</summary>
    [System.Text.Json.Serialization.JsonIgnore, Hide] public StormField? Storms { get; set; }
    internal Weather? WeatherSource;

    /// <summary>How far simulated weather's wind has carried the cloud pattern (null: worked out from the wind and the time). Not saved.</summary>
    [System.Text.Json.Serialization.JsonIgnore, Hide] public System.Numerics.Vector2? CloudDrift { get; set; }

    /// <summary>With a storm map: how much of the layer's depth fair-weather cloud reaches (null: about half). Not saved.</summary>
    [System.Text.Json.Serialization.JsonIgnore, Hide] public float? CloudFair { get; set; }

    /// <summary>How much of the sky they cover, 0..1.</summary>
    public float CloudCoverage { get; set; } = 0.45f;

    /// <summary>Altocumulus: a thin broken sheet around 4 km up, 0 to 1 of the sky.</summary>
    public float CloudMiddle { get; set; }

    /// <summary>Cirrus: wisps of ice around 8 km up, drawn out by the wind, 0 to 1 of the sky.</summary>
    public float CloudHigh { get; set; }

    /// <summary>How thick (dark and solid) they are. 1 is fair-weather cumulus.</summary>
    public float CloudDensity { get; set; } = 1f;

    /// <summary>The cloud layer's bottom, in metres above the ground.</summary>
    public float CloudBase { get; set; } = 1500f;

    /// <summary>How tall the cloud layer is, in metres.</summary>
    public float CloudThickness { get; set; } = 1500f;

    /// <summary>How big the clouds are: metres across the cloud pattern.</summary>
    public float CloudSize { get; set; } = 5000f;

    /// <summary>The kind of low cloud: 0 heaped (cumulus), 1 flat layered sheets (stratus), with greyer, mottled lighting.</summary>
    public float CloudLayering { get; set; }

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

    /// <summary>
    /// With a physical sky and the sky's ambient: the sky lights things as much as the same atmosphere says it does against the sun (its radiance over the
    /// hemisphere, in the sun's own units), so the sun's side and the shadowed side differ as they do outdoors, by about 5 to 15 times at midday depending on the
    /// haze. <see cref="AmbientIntensity"/> 1 is then exactly that. Off: the older, brighter sky light (about four times as bright at the same intensity),
    /// kept so scenes made with it look as they did.
    /// </summary>
    public bool PhysicalSkyLight { get; set; }
    public float LandscapeBounce { get; set; }

    /// <summary>
    /// 0 to 1: how much painted trees' crowns keep the sky's light from what is under and in them (see <see cref="CanopySky"/>). 0 lights the floor of a wood as brightly as an open field,
    /// as scenes made before this looked; 1 is what the crowns let through.
    /// </summary>
    public float CanopyShade { get; set; }

    /// <summary>
    /// 0 to 1: how much the sky's ambient depends on which way a surface faces. 0 is the flat model (one colour for everything facing up, another for facing down); 1 is the sky's own light
    /// from every direction, as nine spherical-harmonic coefficients (see <see cref="SkyIrradiance"/>): walls take the warmth of a sunset on one side and the cool of the sky on the other, the
    /// lit ground lights what faces down, and by day vertical faces get 2 to 3 times what the flat model gave them (the sky is brighter at the horizon than overhead). Between the two is a
    /// blend; surfaces facing straight up are the same at any setting. Needs the sky to be physical or a gradient (a flat-colour sky has nothing to vary).
    /// </summary>
    public float DirectionalAmbient { get; set; } = 0.6f;

    // ---------------------------------------------------------------- fog

    public FogMode Fog { get; set; } = FogMode.Off;

    /// <summary>Use the sky's horizon colour, so distant things fade into the sky.</summary>
    public bool FogMatchesSky { get; set; } = true;

    public Vector4 FogColor { get; set; } = new(0.74f, 0.81f, 0.9f, 1f);

    /// <summary>Linear fog: where it starts and where it's complete, in metres from the camera.</summary>
    public float FogStart { get; set; } = 10f;

    public float FogEnd { get; set; } = 80f;

    /// <summary>Falloff fog: how much there is from <see cref="FogStart"/> (0 on the curve) to <see cref="FogEnd"/> (1 on it), 0 none to 1 completely. As many points as it takes.</summary>
    public Curve FogFalloff { get; set; } = Curve.Linear(0, 1);

    /// <summary>Exponential fog: how thick it is.</summary>
    public float FogDensity { get; set; } = 0.03f;

    /// <summary>
    /// Exponential fog: how high it reaches, in metres. It is thickest at <see cref="FogFloor"/> and thins upwards (to about a third this high above it), so mist lies in
    /// the valleys and the sky clears overhead. 0: the same thickness all the way up.
    /// </summary>
    public float FogHeight { get; set; }

    /// <summary>Exponential fog with a height: the height (world Y, metres) where it is thickest: the ground, or the sea.</summary>
    public float FogFloor { get; set; }

    // ---------------------------------------------------------------- wind

    // The wind's direction and speed (WindDirection, WindSpeed) are with the clouds above: the one wind moves both.

    /// <summary>
    /// How hard the wind pushes things that sway in it (a shader's <c>vertex</c> block calls <c>Wind(...)</c>; the built-in Foliage shader does).
    /// 0 is still air, 1 a strong wind, 2 a storm.
    /// </summary>
    public float WindStrength { get; set; } = 0.5f;

    /// <summary>How uneven the wind is: 0 is a steady push, 1 is gusts that come and go in waves across the land.</summary>
    public float WindGustiness { get; set; } = 0.5f;

    /// <summary>The direction the wind blows towards, as a unit vector in the ground plane.</summary>
    public Vector3 WindVector()
    {
        var a = WindDirection * MathF.PI / 180;
        return new Vector3(MathF.Sin(a), 0, -MathF.Cos(a));
    }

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
