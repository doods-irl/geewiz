using System.Numerics;

namespace Geewiz;

/// <summary>
/// A planet's atmosphere, simulated the way physically based skies do it (like HDRP's): sunlight travels
/// through layers of air (scatters blue: Rayleigh), haze (scatters all colours forward: Mie) and ozone
/// (absorbs orange, making twilight blue), thinning with height above a round planet. The sky's colour is the
/// light scattered towards you along each view; the sun's colour is what's left after its trip through the air
/// (white at noon, gold and red near the horizon). The editor draws the sky with the same sums on the GPU.
/// Distances are in kilometres.
/// </summary>
public sealed class Atmosphere
{
    /// <summary>Earth's air at sea level, per km: red, green and blue scatter by wavelength⁻⁴.</summary>
    public static readonly Vector3 EarthRayleigh = new(5.802e-3f, 13.558e-3f, 33.1e-3f);

    /// <summary>The air colour that stands for Earth's air (<see cref="RayleighFor"/> gives <see cref="EarthRayleigh"/> for it).</summary>
    public static Vector4 EarthAirColor => new(0.3364f, 0.5725f, 1f, 1f);

    /// <summary>
    /// How strongly air of a given sky colour scatters each of red, green and blue (per km, at sea level). The strongest channel scatters as strongly as Earth's blue; the others
    /// fall off with the colour, so that Earth's own colour gives Earth's air.
    /// </summary>
    public static Vector3 RayleighFor(Vector4 color)
    {
        if (Vector4.DistanceSquared(color, EarthAirColor) < 1e-6f) return EarthRayleigh;
        var rgb = Vector3.Max(new Vector3(color.X, color.Y, color.Z), Vector3.Zero);
        var strongest = MathF.Max(rgb.X, MathF.Max(rgb.Y, rgb.Z));
        if (strongest <= 1e-4f) return Vector3.Zero;
        return new Vector3(MathF.Pow(rgb.X / strongest, 1.6f), MathF.Pow(rgb.Y / strongest, 1.6f), MathF.Pow(rgb.Z / strongest, 1.6f)) * EarthRayleigh.Z;
    }
    public const float EarthMieScattering = 3.996e-3f, EarthMieAbsorption = 4.4e-3f;
    public static readonly Vector3 EarthOzone = new(0.65e-3f, 1.881e-3f, 0.085e-3f);

    /// <summary>The sky's brightness for sunlight of strength 1, before exposure (HDR to display), when it isn't physical (see <see cref="SkyScale"/>).</summary>
    public const float SkyBrightness = 20f;

    Vector3? _skyScale;

    /// <summary>
    /// What the sky's radiance (per unit of sunlight above the air) is multiplied by to be drawn, with the sun's light. With <see cref="PhysicalSkyLight"/>: π over the air's
    /// transmittance straight up, per colour, the same units the sky's light on surfaces is in (see <see cref="AmbientLight"/>), so the sky looks exactly as bright as the
    /// light it gives. Otherwise the display constant <see cref="SkyBrightness"/>, which suits a sky full of lit air. With no air there is only the bare ground to the
    /// horizon, which is then drawn as bright as any other ground in the same light (π: at the sky's own scale it would be six times that, and burn out to white).
    /// </summary>
    public Vector3 SkyScale => _skyScale ??= PhysicalSkyLight ? new Vector3(MathF.PI) / Vector3.Max(SunTransmittance(Vector3.UnitY), new Vector3(1e-6f))
        : new Vector3(Airless ? MathF.PI : SkyBrightness);

    /// <summary>Nothing in the sky to scatter light: black by day, and the stars show.</summary>
    public bool Airless => Rayleigh.X + Rayleigh.Y + Rayleigh.Z + MieScattering < 1e-6f;

    public float PlanetRadius { get; init; } = 6360;
    public float AtmosphereRadius { get; init; } = 6460;
    public Vector3 Rayleigh { get; init; } = EarthRayleigh;
    public float RayleighHeight { get; init; } = 8;
    public float MieScattering { get; init; } = EarthMieScattering;
    public float MieExtinction { get; init; } = EarthMieScattering + EarthMieAbsorption;
    public float MieHeight { get; init; } = 1.2f;

    /// <summary>The sky's light on things in the same units as the sun's (see <see cref="AmbientLight"/>), not the older brighter estimate.</summary>
    public bool PhysicalSkyLight { get; init; }
    public float MieAnisotropy { get; init; } = 0.8f;
    public Vector3 Ozone { get; init; } = EarthOzone;
    public float OzoneAltitude { get; init; } = 25;
    public float OzoneThickness { get; init; } = 30;
    public Vector3 GroundAlbedo { get; init; } = new(0.3f);
    public float MultipleScattering { get; init; } = 0.4f;

    /// <summary>The night sky's own faint light (HDR, not scaled by the sun).</summary>
    public Vector3 NightLight { get; init; } = new(0.008f, 0.011f, 0.024f);

    /// <summary>Lift the sun near the horizon as air bends its light (see <see cref="ApparentSun"/>).</summary>
    public bool Refraction { get; init; } = true;

    public const int ViewSteps = 16, SunSteps = 6;

    /// <summary>The atmosphere a scene's environment describes.</summary>
    public static Atmosphere From(EnvironmentSettings e)
    {
        var radius = Math.Clamp(e.PlanetRadius, 1f, 100000f);
        return new Atmosphere
        {
            PlanetRadius = radius,
            AtmosphereRadius = radius + Math.Clamp(e.AtmosphereThickness, 1f, 1000f),
            Rayleigh = RayleighFor(e.AirColor) * MathF.Max(0, e.AirDensity),
            RayleighHeight = Math.Clamp(e.AirHeight, 0.1f, 100f),
            MieScattering = EarthMieScattering * MathF.Max(0, e.Haze),
            MieExtinction = (EarthMieScattering + EarthMieAbsorption) * MathF.Max(0, e.Haze),
            MieHeight = Math.Clamp(e.HazeHeight, 0.05f, 50f),
            PhysicalSkyLight = e.PhysicalSkyLight,
            MieAnisotropy = Math.Clamp(e.HazeForwardScattering, 0f, 0.95f),
            Ozone = EarthOzone * MathF.Max(0, e.Ozone),
            OzoneAltitude = MathF.Max(0, e.OzoneAltitude),
            OzoneThickness = Math.Clamp(e.OzoneThickness, 0.1f, 200f),
            GroundAlbedo = new Vector3(e.GroundColor.X, e.GroundColor.Y, e.GroundColor.Z),
            MultipleScattering = Math.Clamp(e.MultipleScattering, 0, 1),
            Refraction = e.AtmosphericRefraction,
            NightLight = new Vector3(MathF.Max(0, e.NightSky.X), MathF.Max(0, e.NightSky.Y), MathF.Max(0, e.NightSky.Z)),
        };
    }

    // ---------------------------------------------------------------- the sums (mirrored in the sky shader)

    /// <summary>How much air, haze and ozone there is at a height, relative to sea level (ozone: a layer peaking at its altitude).</summary>
    public Vector3 Density(float height) => new(
        MathF.Exp(-MathF.Max(height, 0) / RayleighHeight),
        MathF.Exp(-MathF.Max(height, 0) / MieHeight),
        MathF.Max(0, 1 - MathF.Abs(height - OzoneAltitude) / (OzoneThickness * 0.5f)));

    Vector3 Extinction(Vector3 density) => Rayleigh * density.X + new Vector3(MieExtinction * density.Y) + Ozone * density.Z;

    /// <summary>Where a ray from <paramref name="origin"/> enters and leaves a sphere at the planet's centre (−1, −1: misses).</summary>
    static (float Near, float Far) RaySphere(Vector3 origin, Vector3 direction, float radius)
    {
        var b = Vector3.Dot(origin, direction);
        var c = Vector3.Dot(origin, origin) - radius * radius;
        var h = b * b - c;
        if (h < 0) return (-1, -1);
        h = MathF.Sqrt(h);
        return (-b - h, -b + h);
    }

    /// <summary>The fraction of sunlight (per colour) reaching a point (km from the planet's centre) from a direction.</summary>
    public Vector3 TransmittanceToSun(Vector3 point, Vector3 sun)
    {
        if (RaySphere(point, sun, PlanetRadius).Near > 0) return Vector3.Zero; // the planet is in the way
        var length = RaySphere(point, sun, AtmosphereRadius).Far;
        if (length <= 0) return Vector3.One;
        var step = length / SunSteps;
        var depth = Vector3.Zero;
        for (var i = 0; i < SunSteps; i++)
            depth += Density((point + sun * (step * (i + 0.5f))).Length() - PlanetRadius) * step;
        return Exp(-Extinction(depth));
    }

    /// <summary>The fraction of sunlight reaching the ground (at <paramref name="altitude"/> km) from a direction.</summary>
    public Vector3 SunTransmittance(Vector3 sun, float altitude = 0.001f) =>
        TransmittanceToSun(new Vector3(0, PlanetRadius + MathF.Max(altitude, 0.001f), 0), Vector3.Normalize(sun));

    /// <summary>
    /// The sky's light coming from <paramref name="direction"/>, seen from <paramref name="altitude"/> km, with the
    /// sun towards <paramref name="sun"/> at strength 1 (HDR, linear; multiply by the sun's strength). Rays that hit
    /// the planet see its lit ground through the air.
    /// </summary>
    public Vector3 Radiance(Vector3 direction, Vector3 sun, float altitude = 0.001f)
    {
        direction = Vector3.Normalize(direction);
        sun = Vector3.Normalize(sun);
        var origin = new Vector3(0, PlanetRadius + MathF.Max(altitude, 0.001f), 0);
        var end = RaySphere(origin, direction, AtmosphereRadius).Far;
        var ground = RaySphere(origin, direction, PlanetRadius).Near;
        var hitsGround = ground > 0;
        if (hitsGround) end = ground;
        if (end <= 0) return Vector3.Zero;

        var mu = Vector3.Dot(direction, sun);
        var rayleighPhase = 3f / (16 * MathF.PI) * (1 + mu * mu);
        var g = MieAnisotropy;
        var miePhase = 3f / (8 * MathF.PI) * (1 - g * g) * (1 + mu * mu) / ((2 + g * g) * MathF.Pow(1 + g * g - 2 * g * mu, 1.5f));
        var isotropic = MultipleScattering / (4 * MathF.PI);

        var step = end / ViewSteps;
        var transmittance = Vector3.One;
        var light = Vector3.Zero;
        for (var i = 0; i < ViewSteps; i++)
        {
            var point = origin + direction * (step * (i + 0.5f));
            var density = Density(point.Length() - PlanetRadius);
            var extinction = Extinction(density);
            var through = Exp(-extinction * step);
            var sunlight = TransmittanceToSun(point, sun);
            var scattering = (Rayleigh * density.X * (rayleighPhase + isotropic) + new Vector3(MieScattering * density.Y * (miePhase + isotropic))) * sunlight;
            // Integrated across the step (energy-conserving), then dimmed by the air before it.
            light += transmittance * scattering * (Vector3.One - through) / Vector3.Max(extinction, new Vector3(1e-7f));
            transmittance *= through;
        }
        if (hitsGround)
        {
            var point = origin + direction * end;
            var normal = Vector3.Normalize(point);
            light += transmittance * GroundAlbedo / MathF.PI * MathF.Max(Vector3.Dot(normal, sun), 0) * TransmittanceToSun(point + normal * 0.01f, sun);
        }
        return light;
    }

    static Vector3 Exp(Vector3 v) => new(MathF.Exp(v.X), MathF.Exp(v.Y), MathF.Exp(v.Z));

    /// <summary>Linear light to gamma-encoded (no curve, no clamp at white).</summary>
    public static Vector3 Gamma(Vector3 linear) => new(MathF.Pow(MathF.Max(linear.X, 0), 1 / 2.2f), MathF.Pow(MathF.Max(linear.Y, 0), 1 / 2.2f), MathF.Pow(MathF.Max(linear.Z, 0), 1 / 2.2f));

    /// <summary>Gamma-encoded colour to linear light.</summary>
    public static Vector3 Linear(Vector3 encoded) => new(MathF.Pow(MathF.Max(encoded.X, 0), 2.2f), MathF.Pow(MathF.Max(encoded.Y, 0), 2.2f), MathF.Pow(MathF.Max(encoded.Z, 0), 2.2f));

    /// <summary>
    /// The sky's light straight up, at the horizon and from the ground (linear), for reflections on shiny surfaces.
    /// </summary>
    public (Vector3 Top, Vector3 Horizon, Vector3 Ground) ReflectionColors(Vector3 sunDirection, Vector3 sunColor, float exposure, bool raw)
    {
        var sun = Apparent(sunDirection);
        var zenith = Radiance(Vector3.UnitY, sun) * SkyScale * sunColor + NightLight;
        var top = raw ? zenith * exposure : Linear(ToDisplay(zenith, exposure));
        var (away, towards) = HorizonColors(sunDirection, sunColor, exposure, raw);
        var horizon = Linear((away + towards) / 2);
        return (top, horizon, GroundAlbedo * (horizon * 0.35f + top * 0.25f));
    }

    // ---------------------------------------------------------------- display

    /// <summary>HDR light to a display colour: exposure, a filmic curve (ACES fit), then gamma. The sky shader does the same.</summary>
    public static Vector3 ToDisplay(Vector3 hdr, float exposure)
    {
        static float Curve(float x) => Math.Clamp(x * (2.51f * x + 0.03f) / (x * (2.43f * x + 0.59f) + 0.14f), 0, 1);
        var c = hdr * exposure;
        return new Vector3(MathF.Pow(Curve(c.X), 1 / 2.2f), MathF.Pow(Curve(c.Y), 1 / 2.2f), MathF.Pow(Curve(c.Z), 1 / 2.2f));
    }

    // ---------------------------------------------------------------- the sun

    /// <summary>
    /// How much the air lifts the sun as seen near the horizon, in degrees (Sæmundsson's formula): about 0.57°
    /// at the horizon, so the sun is still visible just after it has geometrically set. Nothing above ~80°.
    /// </summary>
    public static float RefractionDegrees(float elevationDegrees)
    {
        var h = MathF.Max(elevationDegrees, -1.9f);
        var arcminutes = 1.02f / MathF.Tan(float.DegreesToRadians(h + 10.3f / (h + 5.11f)));
        return Math.Clamp(arcminutes / 60f, 0f, 1f);
    }

    /// <summary>Where the sun appears (direction towards it), lifted by refraction.</summary>
    public static Vector3 ApparentSun(Vector3 sun)
    {
        sun = Vector3.Normalize(sun);
        var elevation = float.RadiansToDegrees(MathF.Asin(Math.Clamp(sun.Y, -1, 1)));
        var lifted = float.DegreesToRadians(elevation + RefractionDegrees(elevation));
        var flat = new Vector2(sun.X, sun.Z);
        flat = flat.LengthSquared() > 1e-10f ? Vector2.Normalize(flat) : Vector2.UnitY;
        return new Vector3(flat.X * MathF.Cos(lifted), MathF.Sin(lifted), flat.Y * MathF.Cos(lifted));
    }

    /// <summary>
    /// How squashed the sun's disc looks (1 round): near the horizon its bottom is lifted more than its top, so
    /// it looks flattened, as at sunset.
    /// </summary>
    public static float SunFlattening(Vector3 sun)
    {
        var elevation = float.RadiansToDegrees(MathF.Asin(Math.Clamp(Vector3.Normalize(sun).Y, -1, 1)));
        var spread = RefractionDegrees(elevation - 0.25f) - RefractionDegrees(elevation + 0.25f);
        return Math.Clamp(1 - spread / 0.5f, 0.5f, 1f);
    }

    /// <summary>
    /// The direction towards the sun at a time of day (hours, local solar time: 12 is noon), latitude (degrees,
    /// north positive) and day of the year (1–365), with north along −Z turned by <paramref name="northHeading"/> degrees.
    /// </summary>
    public static Vector3 SunDirection(float timeOfDay, float latitude, float dayOfYear, float northHeading = 0)
    {
        var declination = float.DegreesToRadians(-23.44f) * MathF.Cos(2 * MathF.PI / 365f * (dayOfYear + 10));
        var hourAngle = float.DegreesToRadians(15f * (timeOfDay - 12));
        var lat = float.DegreesToRadians(Math.Clamp(latitude, -90, 90));
        var sinElevation = MathF.Sin(lat) * MathF.Sin(declination) + MathF.Cos(lat) * MathF.Cos(declination) * MathF.Cos(hourAngle);
        var elevation = MathF.Asin(Math.Clamp(sinElevation, -1, 1));
        // Azimuth clockwise from north (east = 90°).
        var azimuth = MathF.Atan2(-MathF.Sin(hourAngle) * MathF.Cos(declination),
            MathF.Cos(lat) * MathF.Sin(declination) - MathF.Sin(lat) * MathF.Cos(declination) * MathF.Cos(hourAngle));
        azimuth += float.DegreesToRadians(northHeading);
        return new Vector3(MathF.Sin(azimuth) * MathF.Cos(elevation), MathF.Sin(elevation), -MathF.Cos(azimuth) * MathF.Cos(elevation));
    }

    /// <summary>The rotation (Euler degrees) that points a light away from the sun, so its light comes from there.</summary>
    public static Vector3 LightRotationFor(Vector3 sun)
    {
        sun = Vector3.Normalize(sun);
        var elevation = float.RadiansToDegrees(MathF.Asin(Math.Clamp(sun.Y, -1, 1)));
        var azimuth = float.RadiansToDegrees(MathF.Atan2(sun.X, -sun.Z));
        return new Vector3(-elevation, 180 - azimuth, 0);
    }

    /// <summary>
    /// When the scene is anchored in the Universe, or the environment sets the sun by time of day: turns the scene's main directional light to
    /// match. The Universe wins: its sun comes from the real date, place and orbits, and it is the same sun the sky draws.
    /// </summary>
    public static void ApplySun(Scene scene)
    {
        PlanetScene.FollowPlanetSky(scene);        // a scene on a planet that takes the planet's air takes it before anything is lit
        var environment = scene.Environment;
        Vector3 sun;
        if (UniverseSky.DirectionToSun(scene) is { } real) sun = real;
        else if (environment.SunFromTimeOfDay) sun = SunDirection(environment.TimeOfDay, environment.Latitude, environment.DayOfYear, environment.NorthHeading);
        else return;
        var light = scene.Active<ILightSource>()
            .FirstOrDefault(l => l.Enabled && l.Kind == LightType.Directional);
        if (light?.Entity is not { } entity) return;
        var rotation = LightRotationFor(sun);
        if (entity.Parent is null) entity.Transform.Rotation = rotation;
        else entity.Transform.SetWorldRotation(Quaternion.CreateFromYawPitchRoll(float.DegreesToRadians(rotation.Y), float.DegreesToRadians(rotation.X), 0));
    }

    // ---------------------------------------------------------------- what the scene gets

    /// <summary>Where the sun appears: lifted by refraction if that's on.</summary>
    public Vector3 Apparent(Vector3 sun) => Refraction ? ApparentSun(sun) : Vector3.Normalize(sun);

    /// <summary>The sun's light colour after its trip through the air, relative to noon overhead (1: unchanged).</summary>
    public Vector3 SunTint(Vector3 sunDirection)
    {
        var apparent = Apparent(sunDirection);
        var here = SunTransmittance(apparent);
        var overhead = SunTransmittance(Vector3.UnitY);
        return here / Vector3.Max(overhead, new Vector3(1e-6f));
    }

    /// <summary>
    /// With <see cref="PhysicalSkyLight"/>: the sky's light under a share <paramref name="cover"/> (0..1) of cloud. A cloud deck takes the sun's light that falls
    /// on it and sends about half of it out of its base (the rest back up), as a grey glow from the whole dome; the clear part of the sky still sheds its own
    /// light. The direct sun itself is dimmed where the clouds are, by their shadows, not here. <paramref name="sunColor"/> as for <see cref="AmbientLight"/>.
    /// </summary>
    public (Vector3 Sky, Vector3 Ground) AmbientLightUnderCloud(Vector3 sunDirection, Vector3 sunColor, float cover)
    {
        var (sky, ground) = AmbientLight(sunDirection, sunColor);
        cover = Math.Clamp(cover, 0, 1);
        if (!PhysicalSkyLight || cover <= 0) return (sky, ground);
        var glow = CloudGlow(sunDirection, sunColor, cover);
        var clear = ClearShare(cover);
        // The ground's bounce: what it gets of the sun and the clear sky shrinks with the cloud; the clouds' glow lights it too.
        return (sky * clear + glow, ground * clear + GroundAlbedo * glow);
    }

    static float ClearShare(float cover) => 1 - cover * .85f;

    /// <summary>The grey light level ground gets from the undersides of the clouds.</summary>
    Vector3 CloudGlow(Vector3 sunDirection, Vector3 sunColor, float cover)
    {
        var sun = Apparent(sunDirection);
        var overhead = Vector3.Max(SunTransmittance(Vector3.UnitY), new Vector3(1e-6f));
        var sunOnLevel = SunTransmittance(sun) / overhead * MathF.Max(sun.Y, 0) * sunColor;
        // Grey: a cloud scatters all colours alike. Less than their share while they are scattered: there is sky between them (as much as the sky drawn with them sheds).
        return new Vector3(Vector3.Dot(sunOnLevel, new Vector3(0.2126f, 0.7152f, 0.0722f))) * (cover * MathF.Sqrt(cover) * CloudBaseShare);
    }

    /// <summary>The share of the sunlight a cloud deck intercepts that leaves through its base (thick cloud scatters much of it back up).</summary>
    public const float CloudBaseShare = 0.5f;

    /// <summary>The light the sky sheds on things (linear): average of the sky above, and of the lit ground below.</summary>
    public (Vector3 Sky, Vector3 Ground) AmbientLight(Vector3 sunDirection, Vector3 sunColor)
    {
        var sun = Apparent(sunDirection);
        var sky = Radiance(Vector3.UnitY, sun) * 0.25f;
        for (var i = 0; i < 6; i++)
        {
            var angle = i * MathF.PI / 3;
            sky += Radiance(new Vector3(MathF.Cos(angle) * 0.8f, 0.6f, MathF.Sin(angle) * 0.8f), sun) * 0.125f;
        }
        Vector3 sunOnGround;
        if (PhysicalSkyLight)
        {
            // The radiance's cosine-weighted average over the hemisphere (the seven directions above) times pi is the sky's irradiance on level ground, per
            // unit of sunlight above the air. The sun's light is given relative to noon overhead (see SunTint), so both are divided by the air's transmittance
            // straight up: what reaches the ground then stands against the sun exactly as the atmosphere makes it.
            var overhead = Vector3.Max(SunTransmittance(Vector3.UnitY), new Vector3(1e-6f));
            sky = sky * MathF.PI / overhead;
            sunOnGround = SunTransmittance(sun) * MathF.Max(sun.Y, 0) / overhead;
        }
        else
        {
            sky *= SkyBrightness * MathF.PI * 0.5f;
            sunOnGround = SunTransmittance(sun) * MathF.Max(sun.Y, 0) * SkyBrightness * 0.05f;
        }
        var ground = GroundAlbedo * (sunOnGround + sky);
        var night = NightLight * MathF.PI * 2; // starlight still fills shadows a little at night
        return (sky * sunColor + night, ground * sunColor + GroundAlbedo * night);
    }

    /// <summary>
    /// The sky's light as an ambient that depends on which way a surface faces (see <see cref="SkyIrradiance"/>): sampled over the whole sphere (the lit ground below the horizon included, seen
    /// through the air), tinted by the sun's colour, with starlight added. <paramref name="up"/> is the flat ambient straight up that it is scaled to match. With
    /// <see cref="PhysicalSkyLight"/> the clouds (<paramref name="cover"/>) add their own even, grey light instead of making the clear sky brighter; <paramref name="intensity"/> scales it all.
    /// </summary>
    public Vector3[] AmbientSh(Vector3 sunDirection, Vector3 sunColor, Vector3 up, float cover = 0, float intensity = 1)
    {
        var sun = Apparent(sunDirection);
        cover = Math.Clamp(cover, 0, 1);
        if (PhysicalSkyLight && cover > 0)
        {
            var (clear, glow) = (ClearShare(cover) * intensity, CloudGlow(sunDirection, sunColor, cover) * intensity);
            var both = AmbientSh(sunDirection, sunColor, AmbientLight(sunDirection, sunColor).Sky * clear);
            var under = GroundAlbedo * glow;
            both[0] += (glow + under) / 2 / SkyIrradiance.Flat;
            both[1] += (glow - under) / 2 / SkyIrradiance.Upwards;
            return both;
        }
        return SkyIrradiance.Project(d => Radiance(new Vector3(d.X, MathF.Abs(d.Y) < 0.02f ? (d.Y < 0 ? -0.02f : 0.02f) : d.Y, d.Z), sun) * SkyScale * sunColor + NightLight, up);
    }

    /// <summary>
    /// The sky's colour (display) at the horizon looking away from the sun and towards it: what distant things
    /// fade into with Atmosphere fog.
    /// </summary>
    /// <param name="raw">For frames with their own tonemapper: the light itself (gamma-encoded, as surface shaders work), not shaped by the sky's curve.</param>
    public (Vector3 Away, Vector3 Towards) HorizonColors(Vector3 sunDirection, Vector3 sunColor, float exposure, bool raw = false)
    {
        var sun = Apparent(sunDirection);
        var flat = new Vector3(sun.X, 0, sun.Z);
        flat = flat.LengthSquared() > 1e-8f ? Vector3.Normalize(flat) : Vector3.UnitX;
        Vector3 At(Vector3 horizontal)
        {
            var light = Radiance(Vector3.Normalize(horizontal + Vector3.UnitY * 0.05f), sun) * SkyScale * sunColor + NightLight;
            return raw ? Gamma(light * exposure) : ToDisplay(light, exposure);
        }
        return (At(-flat), At(flat));
    }

    /// <summary>
    /// The height, in metres, over which the air that dims distant things thins out: the air's and the haze's scale heights weighted by how much each dims the light at the ground
    /// (about 2.8 km on Earth: the haze is the thicker but the lower of the two). Things seen from a mountain through less air are fogged less.
    /// </summary>
    public float FogScaleHeight()
    {
        var air = (Rayleigh.X + Rayleigh.Y + Rayleigh.Z) / 3;
        var total = air + MieExtinction;
        var lapse = air / MathF.Max(RayleighHeight, 0.01f) + MieExtinction / MathF.Max(MieHeight, 0.01f);
        return lapse > 1e-9f ? total / lapse * 1000f : 0;
    }

    /// <summary>How quickly air and haze at the ground dim light, per metre, <paramref name="scale"/> times thicker than real.</summary>
    public Vector3 GroundExtinctionPerMetre(float scale) => (Rayleigh + new Vector3(MieExtinction) + Ozone * Density(0).Z) * MathF.Max(scale, 0) / 1000f;
}
