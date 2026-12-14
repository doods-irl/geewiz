using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;
using Geewiz.Editor.Host.Extensions;

namespace Geewiz.Editor.Tests;

/// <summary>What the Universe hands the renderer: spheres, rings, shadows, earthshine, stars, and the space view's own frame.</summary>
public class UniverseRenderTests
{
    static Scene Space(string focus, float distance = 4, float phase = 40, DateTime? utc = null) => new()
    {
        Universe = new UniverseAnchorSettings
        {
            UseUniverse = true, Mode = UniverseAnchorMode.Space, Focus = focus, FocusDistance = distance, FocusPhase = phase,
            JulianDate = Astro.JulianDate(utc ?? new DateTime(2026, 11, 20, 12, 0, 0, DateTimeKind.Utc)),
        },
    };

    static SkyView Sky(Scene scene) => SkyView.From(scene, Lighting.From(scene));

    [Fact]
    public void FocusingOnABody_PutsItStraightAhead_ThePlanetFillingTheRightShareOfTheSky()
    {
        var scene = Space("earth", distance: 4);
        var earth = Sky(scene).Spheres.First(s => MathF.Abs(s.RadiusKm - 6378.137f) < 1);
        Assert.True(Vector3.Dot(earth.Direction, -Vector3.UnitZ) > .9999f, "the camera's forward (−Z) looks at the focus");
        Assert.Equal(.25f, earth.RadiusRatio, 3);                       // 4 radii away
        Assert.Equal(4 * 6378.137f, earth.DistanceKm, 0);
        Assert.True(earth.Axis.Y > .85f, "the ecliptic's north is up, so the Earth's pole is tilted just a little from up");
        Assert.Equal(1, earth.Style);
        Assert.True(earth.Atmosphere.W > 0, "Earth has air");
    }

    [Fact]
    public void FocusDistanceAndPhase_PlaceTheViewerAroundTheBody()
    {
        var universe = SolarSystem.Create();
        var settings = new UniverseAnchorSettings { Mode = UniverseAnchorMode.Space, Focus = "jupiter", FocusDistance = 10, FocusPhase = 0, JulianDate = Astro.J2000 };
        var jupiter = universe["jupiter"].Position(Astro.J2000);
        var offset = settings.Position(universe) - jupiter;
        Assert.Equal(10 * universe["jupiter"].RadiusKm, offset.Length, 1);
        var towardsSun = (-jupiter).Normalized;
        Assert.True(Vector3d.Dot(offset.Normalized, towardsSun) > .9999, "phase 0 looks from the Sun's side: the face is fully lit");
        settings.FocusPhase = 180;
        Assert.True(Vector3d.Dot((settings.Position(universe) - jupiter).Normalized, towardsSun) < -.998, "phase 180 looks at the night side");
        settings.Focus = "";
        settings.SpacePositionKm = new Vector3d(1, 2, 3);
        Assert.Equal(new Vector3d(1, 2, 3), settings.Position(universe)); // no focus: a fixed place
    }

    [Fact]
    public void Saturn_HasRings_WithTheRealProportions()
    {
        var saturn = Sky(Space("saturn", 8)).Spheres.First(s => s.RadiusKm > 60000 && s.RadiusKm < 61000);
        Assert.InRange(saturn.Light.Z, 1.05f, 1.2f);   // inner edge, in Saturn radii
        Assert.InRange(saturn.Light.W, 2.2f, 2.4f);    // outer edge
        Assert.Equal(2, saturn.Style);
        Assert.True(Sky(Space("jupiter", 8)).Spheres.All(s => s.Light.W == 0 || MathF.Abs(s.RadiusKm - 60268) < 1), "only Saturn has rings");
    }

    [Fact]
    public void TheMoon_SeenFromSpace_GetsEarthshineOnItsDarkSide()
    {
        var spheres = Sky(Space("moon", 6, 125)).Spheres;
        var moon = spheres.First(s => MathF.Abs(s.RadiusKm - 1737.4f) < 1);
        Assert.True(moon.Shine.W > .01f, "the Earth lights the Moon's night side");
        Assert.InRange(moon.Shine.XYZ().Length(), .999f, 1.001f); // a direction, towards the Earth
        Assert.Contains(spheres, s => MathF.Abs(s.RadiusKm - 6378.137f) < 1); // and the Earth itself is in the sky too (nothing is hidden when floating in space)
    }

    [Fact]
    public void AtTheEclipse_TheMoonIsAnOccluderOfTheEarth()
    {
        var scene = Space("earth", 3.2f, 8, new DateTime(2024, 4, 8, 18, 17, 0, DateTimeKind.Utc));
        var earth = Sky(scene).Spheres.First(s => MathF.Abs(s.RadiusKm - 6378.137f) < 1);
        Assert.InRange(earth.Occluder0.W, 1737f, 1738f);                         // the Moon's radius
        Assert.InRange(new Vector3(earth.Occluder0.X, earth.Occluder0.Y, earth.Occluder0.Z).Length(), 350_000f, 410_000f);

        var ordinary = Space("earth", 3.2f, 8, new DateTime(2024, 4, 24, 0, 0, 0, DateTimeKind.Utc)); // a fortnight later: the Moon is on the other side
        Assert.Equal(0, Sky(ordinary).Spheres.First(s => MathF.Abs(s.RadiusKm - 6378.137f) < 1).Occluder0.W);
    }

    [Fact]
    public void OnTheGround_TheMoonIsASphere_TheSunAndStarsStayDiscs()
    {
        var scene = new Scene
        {
            Universe = new UniverseAnchorSettings { UseUniverse = true, Body = "earth", Latitude = -43.5f, Longitude = 172.6f, JulianDate = Astro.JulianDate(new DateTime(2026, 11, 20, 10, 0, 0, DateTimeKind.Utc)) },
            Environment = new EnvironmentSettings { Sky = SkyMode.Physical },
        };
        var sky = Sky(scene);
        Assert.Contains(sky.Spheres, s => MathF.Abs(s.RadiusKm - 1737.4f) < 1);          // the Moon, 0.26° radius, drawn lit with its real phase
        Assert.DoesNotContain(sky.Spheres, s => s.Style == 4);                            // the Sun is a glowing disc from here
        Assert.DoesNotContain(sky.Spheres, s => MathF.Abs(s.RadiusKm - 6378.137f) < 1);   // you are standing on the Earth
        Assert.NotNull(sky.Stars);
        Assert.False(sky.Space);
    }

    [Fact]
    public void SpaceHasNoSkyOfAir_AndUniverseOffHasNoStars()
    {
        var sky = Sky(Space("mars", 5));
        Assert.True(sky.Space);
        Assert.Equal(Vector3.Zero, sky.Horizon);
        Assert.Null(sky.Physical);
        Assert.Null(sky.Clouds);
        Assert.NotNull(sky.Stars);

        var off = Sky(new Scene());
        Assert.Null(off.Stars);
        Assert.Empty(off.Spheres ?? []);
    }

    [Fact]
    public void LocalVectors_KeepTheirLength_AndTurnLikeDirections()
    {
        var scene = Space("earth", 4);
        var v = new Vector3d(3000, -4000, 12000);
        var local = UniverseSky.LocalVector(scene, v);
        Assert.Equal((float)v.Length, local.Length(), 1);
        Assert.True(Vector3.Dot(Vector3.Normalize(local), UniverseSky.LocalDirection(scene, v)) > .99999f);
    }

    [Fact]
    public void TheSun_IsASphere_OnlyWhenYouAreCloseEnoughToSeeItsDisc()
    {
        var scene = Space("");
        scene.Universe.SpacePositionKm = new Vector3d(.2 * Astro.AstronomicalUnit, 0, 0);   // 1.3° across the radius
        Assert.Contains(Sky(scene).Spheres, s => s.Style == 4);
        Assert.DoesNotContain(Sky(Space("mercury", 3)).Spheres, s => s.Style == 4);          // from Mercury it is still a glowing disc
    }

    [Fact]
    public void BodyLooks_CoverTheCatalogue()
    {
        foreach (var body in SolarSystem.Create().Bodies.Where(b => b.Kind != CelestialKind.Rings))
        {
            var look = BodyLook.For(body);
            Assert.InRange(look.Style, 0, 6);
            Assert.True(look.ColorA.Length() > 0, body.Id);
            Assert.Equal(body.Kind == CelestialKind.Star, look.Style == 4);
        }
        Assert.True(BodyLook.For(SolarSystem.Create()["earth"]).AtmosphereHeight > 0);
        Assert.Equal(0, BodyLook.For(SolarSystem.Create()["moon"]).AtmosphereHeight);
    }

}

static class Vector4Extensions
{
    public static Vector3 XYZ(this Vector4 v) => new(v.X, v.Y, v.Z);
}

public class UniverseSampleSceneTests
{
    [Fact]
    public void PlanetsFromSpace_LoadsAndShowsTheFocusedPlanetAsASphere()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../samples/SampleProject"));
        var scene = SceneFile.Deserialize(File.ReadAllText(Path.Combine(root, "Assets", "Scenes", "Planets From Space.scene")));
        Assert.Equal(UniverseAnchorMode.Space, scene.Universe.Mode);
        var focused = SolarSystem.Create()[scene.Universe.Focus];                // whichever body the sample was last saved looking at
        var sky = SkyView.From(scene, Lighting.From(scene));
        Assert.Contains(sky.Spheres, s => MathF.Abs(s.RadiusKm - (float)focused.RadiusKm) < 1);
        Assert.True(sky.Space);
        Assert.NotNull(Camera.MainIn(scene));
    }
}
