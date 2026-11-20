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

    [Fact]
    public void SurfaceUniverse_DrivesTheSkyAndSunlightWithoutAHandPlacedLight()
    {
        var scene = new Scene
        {
            Universe = new UniverseAnchorSettings
            {
                UseUniverse = true, Body = "earth", Mode = UniverseAnchorMode.Surface,
                Latitude = -43.5321f, Longitude = 172.6362f, JulianDate = 2461366
            },
            Environment = new EnvironmentSettings { Sky = SkyMode.Physical, Ambient = AmbientMode.Sky }
        };

        var towardsSun = Assert.IsType<Vector3>(UniverseSky.DirectionToSun(scene));
        var lighting = Lighting.From(scene);
        var sky = SkyView.From(scene, lighting);

        Assert.InRange(towardsSun.Length(), .9999f, 1.0001f);
        Assert.True(towardsSun.Y > .2f, $"The ground demo should begin in daylight, but the Sun altitude vector was {towardsSun}.");
        Assert.True(lighting.SunLight.Length() > 1);
        Assert.True(Vector3.Dot(lighting.Direction, towardsSun) < -.999f);
        Assert.Contains(sky.Bodies, body => Vector3.Dot(body.Direction, towardsSun) > .999f);
        Assert.True(sky.Bodies.Length >= 2);
    }
}
