using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;
using Geewiz.Editor.Host.Extensions;

namespace Geewiz.Editor.Tests;

public class UniverseTests
{
    [Fact]
    public void SolarSystem_IsARealScaleParentChildHierarchy()
    {
        var universe = SolarSystem.Create();

        Assert.Equal("Sun", Assert.Single(universe.Roots).Name);
        Assert.Same(universe["sun"], universe["earth"].Parent);
        Assert.Same(universe["earth"], universe["moon"].Parent);
        Assert.Same(universe["saturn"], universe["saturn-rings"].Parent);
        Assert.Contains(universe["jupiter"].Children, b => b.Id == "ganymede");
        Assert.True(universe.Bodies.Count >= 25);
        Assert.InRange(universe["earth"].RadiusKm, 6378, 6379);
        Assert.InRange(universe["earth"].SurfaceGravity, 9.79, 9.81);
    }

    [Fact]
    public void PlanetAndMoonPositions_AreDeterministicAndAtAstronomicalScale()
    {
        var universe = SolarSystem.Create();
        var earth = universe["earth"];
        var moon = universe["moon"];
        var first = earth.Position(Astro.J2000);
        var again = earth.Position(Astro.J2000);

        Assert.Equal(first, again);
        Assert.InRange(first.Length / Astro.AstronomicalUnit, .98, 1.02);
        Assert.InRange(Vector3d.Distance(moon.Position(Astro.J2000), first), 350_000, 410_000);
        Assert.InRange(universe["neptune"].Position(Astro.J2000).Length / Astro.AstronomicalUnit, 29, 31);
    }

    [Fact]
    public void CameraRelativeDoublePrecision_KeepsMetresAcrossTheSolarSystem()
    {
        var far = new Vector3d(4_500_000_000, -2_000_000_000, 800_000_000);
        var camera = far + new Vector3d(.001, -.002, .003); // kilometres: metre-scale difference
        var relativeMetres = (camera - far) * 1000;

        Assert.InRange(relativeMetres.X, .999, 1.001);
        Assert.InRange(relativeMetres.Y, -2.001, -1.999);
        Assert.InRange(relativeMetres.Z, 2.999, 3.001);
    }

    [Fact]
    public void Observation_ReportsAngularSizeAndPhase()
    {
        var universe = SolarSystem.Create();
        var earth = universe["earth"];
        var moon = universe["moon"];
        var sun = universe["sun"];
        var earthAt = earth.Position(Astro.J2000);
        var view = CelestialObservation.From(moon, earthAt, sun, Astro.J2000);

        Assert.InRange(view.AngularDiameterDegrees, .45, .60);
        Assert.InRange(view.IlluminatedFraction, 0, 1);
        Assert.InRange(view.Direction.Length, .999999, 1.000001);
    }

    [Theory]
    [InlineData(1, 1, 0, 1)]
    [InlineData(1, .5, 0, .25)]
    [InlineData(1, 1, 2, 0)]
    public void Occultation_HandlesTotalCentralAndMissedEclipses(double light, double blocker, double separation, double expected)
    {
        Assert.Equal(expected, Occultation.CoveredFraction(light, blocker, separation), 8);
    }

    [Fact]
    public void UniverseClock_ScalesAndPausesTime()
    {
        var clock = new UniverseClock { JulianDate = Astro.J2000, TimeScale = 86400 };
        clock.Tick(2);
        Assert.Equal(Astro.J2000 + 2, clock.JulianDate);
        clock.Paused = true;
        clock.Tick(10);
        Assert.Equal(Astro.J2000 + 2, clock.JulianDate);
    }

    [Fact]
    public void JulianDate_RoundTripsUtc()
    {
        var utc = new DateTime(2026, 11, 20, 12, 34, 56, DateTimeKind.Utc);
        Assert.InRange(Math.Abs((Astro.ToDateTime(Astro.JulianDate(utc)) - utc).TotalMilliseconds), 0, 1);
    }

    [Fact]
    public void SceneAnchor_SerializesAndFindsARealSurfacePosition()
    {
        var scene = new Scene { Name = "Moon Base", Universe = new UniverseAnchorSettings { UseUniverse = true, Body = "moon", Latitude = -43, Longitude = 172, AltitudeKm = .2f, JulianDate = 2461000.5 } };
        var copy = SceneFile.Deserialize(SceneFile.Serialize(scene));
        var universe = SolarSystem.Create();

        Assert.True(copy.Universe.UseUniverse);
        Assert.Equal("moon", copy.Universe.Body);
        var distanceFromMoon = Vector3d.Distance(copy.Universe.Position(universe), universe["moon"].Position(copy.Universe.JulianDate));
        Assert.InRange(distanceFromMoon, 1737.5, 1737.7);
    }

    [Fact]
    public void UniversePanel_IsAboveEnvironmentAndCanEnableTheSceneAnchor()
    {
        var editor = new EditorContext();
        new ExtensionHost(editor).LoadBuiltin(typeof(UniversePanel).Assembly, "Standard");
        var gui = new FakeGui();
        gui.FlipToggles.Add("Use Universe");

        editor.Panels.Open("geewiz.universe").OnGui(gui);

        Assert.True(editor.Scenes.Active.Universe.UseUniverse);
        Assert.True(editor.Scenes.HasUnsavedChanges);
        Assert.Contains(gui.Drawn, text => text.StartsWith("Above Environment", StringComparison.Ordinal));
    }

    [Fact]
    public void SolarSystemDemo_HasASpaceAnchorCameraAndCatalogueVisualizer()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../samples/SampleProject"));
        var path = Path.Combine(root, "Assets", "Scenes", "Solar System Demo.scene");
        var scene = SceneFile.Deserialize(File.ReadAllText(path));

        Assert.True(scene.Universe.UseUniverse);
        Assert.Equal(UniverseAnchorMode.Space, scene.Universe.Mode);
        Assert.NotNull(Camera.MainIn(scene));
        Assert.Contains(scene.All().SelectMany(e => e.Components), c => c is MissingScript { ScriptName: "SolarSystemDemo" });
    }

    static Scene Surface(double latitude, double longitude, DateTime utc) => new()
    {
        Universe = new UniverseAnchorSettings { UseUniverse = true, Body = "earth", Mode = UniverseAnchorMode.Surface, Latitude = (float)latitude, Longitude = (float)longitude, JulianDate = Astro.JulianDate(utc) },
        Environment = new EnvironmentSettings { Sky = SkyMode.Physical, Ambient = AmbientMode.Sky },
    };

    static (double RightAscension, double Declination) SunFromEarth(UniverseModel universe, DateTime utc)
    {
        var towards = -universe["earth"].Position(Astro.JulianDate(utc)).Normalized;
        return (Astro.Wrap360(Math.Atan2(towards.Y, towards.X) * Astro.RadToDeg), Math.Asin(towards.Z) * Astro.RadToDeg);
    }

    [Fact]
    public void TheSun_IsWhereTheAlmanacPutsIt_AtTheSolsticesAndEquinoxes()
    {
        var universe = SolarSystem.Create();
        var (_, juneDeclination) = SunFromEarth(universe, new DateTime(2026, 6, 21, 8, 24, 0, DateTimeKind.Utc));
        var (decemberRa, decemberDeclination) = SunFromEarth(universe, new DateTime(2026, 12, 21, 20, 50, 0, DateTimeKind.Utc));
        var (marchRa, marchDeclination) = SunFromEarth(universe, new DateTime(2026, 3, 20, 14, 46, 0, DateTimeKind.Utc));

        Assert.InRange(juneDeclination, 23.37, 23.50);
        Assert.InRange(decemberDeclination, -23.50, -23.37);
        Assert.InRange(decemberRa, 269.5, 270.5);                  // 18 h
        // The frame is the equinox of J2000; the equinox of 2026 has drifted from it by precession (0.36° along the ecliptic, 0.14° of tilt).
        Assert.InRange(marchDeclination, -.2, .0);
        Assert.InRange(Astro.Wrap180(marchRa), -.6, .6); // 0 h: the March equinox is where the frame's x axis points
    }

    [Fact]
    public void TheEarth_IsClosestInJanuary_AndFarthestInJuly()
    {
        var earth = SolarSystem.Create()["earth"];
        var perihelion = earth.Position(Astro.JulianDate(new DateTime(2026, 1, 3, 17, 15, 0, DateTimeKind.Utc))).Length / Astro.AstronomicalUnit;
        var aphelion = earth.Position(Astro.JulianDate(new DateTime(2026, 7, 6, 17, 30, 0, DateTimeKind.Utc))).Length / Astro.AstronomicalUnit;
        Assert.InRange(perihelion, .9830, .9836);
        Assert.InRange(aphelion, 1.0164, 1.0170);
    }

    static double MoonSunSeparationDegrees(UniverseModel universe, DateTime utc)
    {
        var jd = Astro.JulianDate(utc);
        var earth = universe["earth"].Position(jd);
        return Vector3d.Angle(universe["moon"].Position(jd) - earth, -earth) * Astro.RadToDeg;
    }

    [Fact]
    public void TheMoon_IsNewAtTheEclipse_AndFullTwoWeeksLater()
    {
        var universe = SolarSystem.Create();
        // The total solar eclipse of 8 April 2024 (greatest eclipse 18:17 UTC): from the Earth's centre the Moon is within a third of a degree of the Sun.
        Assert.InRange(MoonSunSeparationDegrees(universe, new DateTime(2024, 4, 8, 18, 17, 0, DateTimeKind.Utc)), 0, .6);
        // The new moon of 6 January 2000 (18:14 UTC) is when their ecliptic longitudes agree (the Moon can still be a few degrees north or south).
        var jd = Astro.JulianDate(new DateTime(2000, 1, 6, 18, 14, 0, DateTimeKind.Utc));
        var earth = universe["earth"].Position(jd);
        double Longitude(Vector3d equatorial) { var e = equatorial.RotateX(-Astro.ObliquityJ2000 * Astro.DegToRad); return Math.Atan2(e.Y, e.X) * Astro.RadToDeg; }
        Assert.InRange(Math.Abs(Astro.Wrap180(Longitude(universe["moon"].Position(jd) - earth) - Longitude(-earth))), 0, .5);
        // The full moon (and lunar eclipse) of 8 November 2022, 11:00 UTC: opposite the Sun.
        Assert.InRange(MoonSunSeparationDegrees(universe, new DateTime(2022, 11, 8, 11, 0, 0, DateTimeKind.Utc)), 179.0, 180.0);
    }

    [Fact]
    public void TheMoon_IsAboutAHalfDegreeWide_AndTheSunAboutTheSame()
    {
        var universe = SolarSystem.Create();
        var jd = Astro.JulianDate(new DateTime(2024, 4, 8, 18, 17, 0, DateTimeKind.Utc));
        var earth = universe["earth"].Position(jd);
        var moon = CelestialObservation.From(universe["moon"], earth, universe["sun"], jd);
        var sun = CelestialObservation.From(universe["sun"], earth, null, jd);
        Assert.InRange(moon.AngularDiameterDegrees, .50, .57);
        Assert.InRange(sun.AngularDiameterDegrees, .52, .54);
        Assert.InRange(moon.IlluminatedFraction, 0, .01); // new
    }

    [Fact]
    public void TheGalileanMoons_KeepTheirResonance_AndFaceJupiter()
    {
        var universe = SolarSystem.Create();
        var jupiter = universe["jupiter"];
        foreach (var jd in new[] { Astro.J2000, 2459000.5, 2461000.25 })
        {
            double Longitude(string id)
            {
                var local = jupiter.EquatorFrameJ2000.ToLocal(universe[id].Position(jd) - jupiter.Position(jd));
                return Math.Atan2(local.Y, local.X) * Astro.RadToDeg;
            }
            // Laplace resonance: Io − 3·Europa + 2·Ganymede stays at 180°.
            var resonance = Astro.Wrap360(Longitude("io") - 3 * Longitude("europa") + 2 * Longitude("ganymede"));
            Assert.InRange(resonance, 178, 182);
        }
        var io = universe["io"];
        var toJupiter = (jupiter.Position(Astro.J2000) - io.Position(Astro.J2000)).Normalized;
        Assert.True(Vector3d.Dot(io.FrameAt(Astro.J2000).X, toJupiter) > .999); // tidally locked
    }

    [Fact]
    public void TheEarthsRotation_PutsTheSunOverheadAtLocalNoon()
    {
        // The equinox, 12:00 UT on the Greenwich meridian at the equator: the Sun is almost straight up (the equation of time shifts noon a few minutes).
        var scene = Surface(0, 0, new DateTime(2026, 3, 20, 12, 7, 0, DateTimeKind.Utc));
        Assert.True(UniverseSky.DirectionToSun(scene)!.Value.Y > .995f);

        // Six hours later at the same place it is sunset: on the horizon, to the west.
        scene.Universe.JulianDate += .25;
        var sunset = UniverseSky.DirectionToSun(scene)!.Value;
        Assert.InRange(sunset.Y, -.05f, .05f);
        Assert.True(sunset.X < -.9f, $"{sunset}"); // x is east
        // And twelve hours on, the Sun is under our feet.
        scene.Universe.JulianDate += .25;
        Assert.True(UniverseSky.DirectionToSun(scene)!.Value.Y < -.99f);
    }

    [Fact]
    public void SurfaceUniverse_DrivesTheSkyAndSunlightWithoutAHandPlacedLight()
    {
        // Christchurch, at local noon: 00:30 UTC is 13:30 NZDT, and the November sun stands about 66° up in the north.
        var scene = Surface(-43.5321, 172.6362, new DateTime(2026, 11, 20, 0, 30, 0, DateTimeKind.Utc));
        var towardsSun = Assert.IsType<Vector3>(UniverseSky.DirectionToSun(scene));
        var lighting = Lighting.From(scene);
        var sky = SkyView.From(scene, lighting);

        Assert.InRange(towardsSun.Length(), .9999f, 1.0001f);
        Assert.InRange(MathF.Asin(towardsSun.Y) * 180 / MathF.PI, 60f, 70f);
        Assert.True(towardsSun.Z < 0, "In the southern hemisphere the midday Sun is to the north, which is -Z.");
        Assert.True(lighting.SunLight.Length() > 1);
        Assert.True(Vector3.Dot(lighting.Direction, towardsSun) < -.999f);
        Assert.Contains(sky.Bodies, body => Vector3.Dot(body.Direction, towardsSun) > .999f);
        Assert.True(sky.Bodies.Length >= 2);
    }

    [Fact]
    public void SurfaceUniverse_IsNightWhenTheSunIsOnTheOtherSideOfTheEarth()
    {
        // Midday UTC in New Zealand is the small hours of the next morning: the same instant the old data wrongly showed as daytime.
        var scene = Surface(-43.5321, 172.6362, new DateTime(2026, 11, 20, 12, 0, 0, DateTimeKind.Utc));
        Assert.True(UniverseSky.DirectionToSun(scene)!.Value.Y < -.3f);
    }

    [Fact]
    public void SurfacePositions_FollowTheFlattenedEarth()
    {
        var universe = SolarSystem.Create();
        var earth = universe["earth"];
        var pole = new UniverseAnchorSettings { Body = "earth", Latitude = 90, JulianDate = Astro.J2000 };
        var equator = new UniverseAnchorSettings { Body = "earth", Latitude = 0, JulianDate = Astro.J2000 };
        Assert.InRange(Vector3d.Distance(pole.Position(universe), earth.Position(Astro.J2000)), 6356.7, 6356.8);
        Assert.InRange(Vector3d.Distance(equator.Position(universe), earth.Position(Astro.J2000)), 6378.1, 6378.2);
    }

    [Fact]
    public void Eclipses_DarkenTheSun_WhereTheMoonsShadowFalls()
    {
        var universe = SolarSystem.Create();
        var jd = Astro.JulianDate(new DateTime(2024, 4, 8, 18, 17, 0, DateTimeKind.Utc));
        var snapshot = new UniverseSnapshot(universe, jd);
        var moon = snapshot.Position(universe["moon"]);
        var awayFromSun = (moon - snapshot.Position(universe["sun"])).Normalized;

        // Inside the umbra (300,000 km behind the Moon, on the line to the Sun) the Moon appears bigger than the Sun: total.
        Assert.True(snapshot.StarVisible(universe["sun"], moon + awayFromSun * 300_000) < .01);
        // Nearer the Moon than that the shadow is as wide as the Moon; a point just inside its edge is still dark, and one well outside is lit.
        Assert.True(snapshot.StarVisible(universe["sun"], moon + awayFromSun * 100_000) < .01);
        // Off to one side of the shadow it is all there.
        Assert.Equal(1, snapshot.StarVisible(universe["sun"], moon + awayFromSun * 300_000 + Vector3d.Cross(awayFromSun, Vector3d.UnitZ).Normalized * 5000), 6);
        // A lunar eclipse: the Moon of 8 November 2022 passes through the Earth's shadow.
        var full = new UniverseSnapshot(universe, Astro.JulianDate(new DateTime(2022, 11, 8, 11, 0, 0, DateTimeKind.Utc)));
        Assert.True(full.StarVisible(universe["sun"], full.Position(universe["moon"]), universe["moon"]) < .5);
    }

    [Fact]
    public void Brightness_FollowsTheMagnitudes()
    {
        var universe = SolarSystem.Create();
        var jd = Astro.JulianDate(new DateTime(2022, 11, 8, 11, 0, 0, DateTimeKind.Utc)); // full moon
        var snapshot = new UniverseSnapshot(universe, jd);
        var earth = snapshot.Position(universe["earth"]);
        double Magnitude(string id) => CelestialObservation.From(universe[id], snapshot.Position(universe[id]), earth, universe["sun"], Vector3d.Zero).ApparentMagnitude;

        Assert.InRange(Magnitude("moon"), -13.2, -12.0);
        Assert.InRange(Magnitude("sun"), -26.9, -26.6);
        Assert.InRange(Magnitude("jupiter"), -3.2, -1.5);   // Jupiter was near opposition (-2.9)
        Assert.True(Magnitude("neptune") > 6);                // beyond the naked eye
        Assert.True(Magnitude("jupiter") < Magnitude("saturn"));
    }

    [Fact]
    public void TheMainLight_FollowsTheUniverseSun_NotAStaleRotation()
    {
        var scene = Surface(0, 0, new DateTime(2026, 3, 20, 18, 0, 0, DateTimeKind.Utc)); // sunset on the equator
        var entity = new Entity { Name = "Sun" };
        entity.Add(new Light { Kind = LightType.Directional });
        entity.Transform.Rotation = new Vector3(-50, 30, 0); // pointing somewhere else entirely
        scene.Attach(entity, null);

        Atmosphere.ApplySun(scene);
        var towardsSun = UniverseSky.DirectionToSun(scene)!.Value;
        Assert.True(Vector3.Dot(-entity.Transform.Forward(), towardsSun) > .999f);
    }

    [Fact]
    public void Mars_GetsLessSunlightThanEarth()
    {
        var earth = Surface(0, 0, new DateTime(2026, 3, 20, 12, 0, 0, DateTimeKind.Utc));
        var mars = Surface(0, 0, new DateTime(2026, 3, 20, 12, 0, 0, DateTimeKind.Utc));
        mars.Universe.Body = "mars";
        Assert.InRange(UniverseSky.SunStrength(earth), .97f, 1.03f);
        Assert.InRange(UniverseSky.SunStrength(mars), .35f, .55f);
    }
}
