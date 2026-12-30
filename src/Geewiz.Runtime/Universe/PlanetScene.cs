using System.Numerics;

namespace Geewiz;

/// <summary>
/// A scene set down on a planet: anchored to it at a latitude and longitude, with the planet's gravity, an air and sky to match its look, a clock that turns its days, and the
/// ground, sun and camera to start from. Everything is ordinary scene data, so it can be changed afterwards like any other.
/// </summary>
public static class PlanetScene
{
    /// <summary>Seconds of the planet's day that pass in each second of play in a new planet scene (an Earth day then lasts 24 minutes).</summary>
    public const float DayPace = 60;

    /// <summary>Whether a scene can stand on a body: it needs a solid surface, so not a star or a giant planet.</summary>
    public static bool CanStandOn(CelestialBody body) => body.Kind is not (CelestialKind.Star or CelestialKind.GasGiant or CelestialKind.IceGiant);

    /// <param name="catalogue">The <c>.universe</c> file (project path) the body is in; empty for the real Solar System.</param>
    /// <exception cref="InvalidOperationException">The body doesn't exist or has no surface to stand on.</exception>
    public static Scene Create(string catalogue, string bodyId, float latitude = 0, float longitude = 0)
    {
        var scene = Scene.CreateDefault();
        scene.Universe.Catalogue = catalogue;
        var model = UniverseSky.ModelFor(scene);
        var body = model.Find(bodyId) ?? throw new InvalidOperationException($"There is no body \"{bodyId}\" in {(catalogue.Length > 0 ? catalogue : "the Solar System")}.");
        if (!CanStandOn(body)) throw new InvalidOperationException($"{body.Name} has no surface to stand on.");

        scene.Name = $"{body.Name} Surface";
        var anchor = scene.Universe;
        anchor.UseUniverse = true;
        anchor.Mode = UniverseAnchorMode.Surface;
        anchor.Body = body.Id;
        anchor.Latitude = Math.Clamp(latitude, -90, 90);
        anchor.Longitude = longitude;
        anchor.AltitudeKm = 0.01f;
        anchor.PlanetGravity = true;
        anchor.PlanetSky = true;
        anchor.RunClock = true;
        anchor.TimeScale = DayPace;
        anchor.JulianDate = MidMorning(scene, body);

        Sky(scene.Environment, body);

        var look = BodyLook.For(body);
        var ground = scene.Create("Ground");
        ground.Add(new MeshRenderer { Shape = PrimitiveShape.Plane, Color = new Vector4(GroundOf(look), 1), CastShadows = false });
        ground.Transform.Scale = new Vector3(50, 1, 50);

        var camera = scene.All().First(e => e.Get<Camera>() is not null);
        camera.Transform.Position = new Vector3(0, 1.7f, 8);
        camera.Transform.Rotation = new Vector3(-3, 0, 0);
        camera.Get<Camera>()!.FarClip = 5000;
        return scene;
    }

    /// <summary>The sky colour of a body's air, as the sky settings want it. An Earth-like world gets exactly Earth's.</summary>
    static Vector4 AirColorOf(BodyLook look) => look.Style == 1 && Vector3.Distance(look.AtmosphereColor, new Vector3(0.32f, 0.56f, 1f)) < 0.05f
        ? Atmosphere.EarthAirColor : new Vector4(look.AtmosphereColor, 1);

    /// <summary>
    /// For a scene that takes its planet's air (<see cref="UniverseAnchorSettings.PlanetSky"/>): copies the body's air colour into the sky settings, so editing the planet changes
    /// the sky of every scene standing on it. Where the body has no air there is none. How dense and hazy it is stays the scene's to choose. Cheap: called each frame.
    /// </summary>
    public static void FollowPlanetSky(Scene scene)
    {
        if (scene.Universe is not { UseUniverse: true, PlanetSky: true, Mode: UniverseAnchorMode.Surface }) return;
        var look = BodyLook.For(UniverseSky.AnchorBody(scene));
        var environment = scene.Environment;
        if (look.AtmosphereHeight <= 0)
        {
            environment.AirDensity = 0;
            environment.Haze = 0;
            environment.GroundColor = BareGround(look);                       // nothing hides it: the ground runs to the horizon in plain sight
            return;
        }
        var color = AirColorOf(look);
        if (environment.AirColor != color) environment.AirColor = color;
        if (environment.AirDensity <= 0) environment.AirDensity = 1;       // the planet has been given air since the scene was made
    }

    /// <summary>A colour for the first flat ground: the land's colour on an ocean world, otherwise between the planet's two.</summary>
    static Vector3 GroundOf(BodyLook look) => Vector3.Min(look.Style == 1 ? look.ColorB * 1.8f : Vector3.Lerp(look.ColorA, look.ColorB, 0.6f) * 1.2f, Vector3.One);

    /// <summary>The same colour as light sees it (the sky settings take it so), for the ground drawn beyond the scene's own.</summary>
    static Vector4 BareGround(BodyLook look)
    {
        var c = GroundOf(look);
        return new Vector4(MathF.Pow(c.X, 2.2f), MathF.Pow(c.Y, 2.2f), MathF.Pow(c.Z, 2.2f), 1);
    }

    /// <summary>The air and sky to suit the planet: none (a black sky) where there is no atmosphere, thin and dusty over a desert, otherwise like Earth's in the planet's size.</summary>
    static void Sky(EnvironmentSettings environment, CelestialBody body)
    {
        var look = BodyLook.For(body);
        environment.Sky = SkyMode.Physical;
        environment.Ambient = AmbientMode.Sky;
        environment.Fog = FogMode.Atmosphere;
        environment.SunFromTimeOfDay = false;                    // the sun is wherever the star is, from the date and the place
        environment.PlanetRadius = (float)body.RadiusKm;
        var air = look.AtmosphereHeight > 0;
        environment.GroundColor = air ? new Vector4(Vector3.Lerp(look.ColorA, look.ColorB, 0.5f), 1) : BareGround(look);
        var desert = look.Style == 5;
        var earth = look.Style == 1;
        environment.AirColor = air ? AirColorOf(look) : Atmosphere.EarthAirColor;
        environment.AirDensity = !air ? 0 : desert ? 0.35f : 1;
        environment.Haze = !air ? 0 : desert ? 1.2f : 0.75f;
        environment.Ozone = earth ? 1 : 0;
        environment.Clouds = air && look.Clouds > 0.05f;
        if (environment.Clouds) environment.CloudCoverage = look.Clouds;
    }

    /// <summary>A date when the star is well up and still rising where the scene stands (or as high as it gets, near a pole), so a new scene is not made in the dark (nor in an eclipse).</summary>
    static double MidMorning(Scene scene, CelestialBody body)
    {
        var anchor = scene.Universe;
        var days = Math.Max(Math.Abs(body.RotationHours) / 24, 1);   // a slow turner (or one locked to its planet) takes weeks to see the sun come round
        if (body.RotationHours == 0) days = 30;
        const int Steps = 192;
        var (best, bestHeight) = (Astro.J2000, float.MinValue);
        for (var i = 0; i < Steps; i++)
        {
            var date = Astro.J2000 + days * i / Steps;
            anchor.JulianDate = date;
            var height = UniverseSky.DirectionToSun(scene)?.Y ?? 0;
            if (height > 0 && UniverseSky.SunVisible(scene) < 0.99f) continue;
            anchor.JulianDate = date + days / Steps;
            var next = UniverseSky.DirectionToSun(scene)?.Y ?? 0;
            if (height is > 0.4f and < 0.75f && next > height) return date;
            if (height > bestHeight) (best, bestHeight) = (date, height);
        }
        return best;
    }
}
