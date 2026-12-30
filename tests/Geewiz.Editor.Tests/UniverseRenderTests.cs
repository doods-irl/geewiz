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
        Assert.Contains(Sky(Space("mercury", 3)).Spheres, s => s.Style == 4);                // in space it has its corona from as far as Mercury
        Assert.DoesNotContain(Sky(Space("pluto", 3)).Spheres, s => s.Style == 4);            // and is only a glowing disc from Pluto
    }

    [Fact]
    public void BodyLooks_CoverTheCatalogue()
    {
        foreach (var body in SolarSystem.Create().Bodies.Where(b => b.Kind != CelestialKind.Rings))
        {
            var look = BodyLook.For(body);
            Assert.InRange(look.Style, 0, 8);
            Assert.True(look.ColorA.Length() > 0, body.Id);
            Assert.Equal(body.Kind == CelestialKind.Star, look.Style == 4);
        }
        Assert.True(BodyLook.For(SolarSystem.Create()["earth"]).AtmosphereHeight > 0);
        Assert.Equal(0, BodyLook.For(SolarSystem.Create()["moon"]).AtmosphereHeight);
    }

    // ---------------------------------------------------------------- standing on a planet: its ground, its sun, eclipses and moonlight

    static Scene Standing(string body, DateTime utc, float latitude, float longitude)
    {
        var scene = PlanetScene.Create("", body, latitude, longitude);
        scene.Universe.JulianDate = Astro.JulianDate(utc);
        Atmosphere.ApplySun(scene);
        return scene;
    }

    static float Bright(Vector3 c) => Vector3.Dot(c, new(.2126f, .7152f, .0722f));
    static readonly DateTime Totality = new(2024, 4, 8, 18, 19, 0, DateTimeKind.Utc);   // over Torreón, to within the few minutes the Moon's place is known to here

    static Scene Darkest(DateTime about, float latitude, float longitude) =>
        Enumerable.Range(-20, 41).Select(m => Standing("earth", about.AddMinutes(m * .5), latitude, longitude)).MinBy(UniverseSky.SunVisible)!;

    [Fact]
    public void WithNoAir_TheGroundToTheHorizon_IsAsBrightAsTheGroundUnderfoot()
    {
        var scene = PlanetScene.Create("", "mercury");
        Atmosphere.ApplySun(scene);
        var lighting = Lighting.From(scene);
        var air = Atmosphere.From(scene.Environment);
        Assert.True(air.Airless);
        var sun = -Vector3.Normalize(lighting.Direction);
        var drawn = air.Radiance(new Vector3(0, -.3f, -1), air.Apparent(sun)) * air.SkyScale * lighting.SunLight;
        var lit = air.GroundAlbedo * lighting.Color * sun.Y;                      // what a flat piece of the same colour is lit to
        Assert.InRange(Bright(drawn) / Bright(lit), .9f, 1.15f);
        Assert.False(Atmosphere.From(PlanetScene.Create("", "earth").Environment).Airless);
    }

    [Fact]
    public void TheSun_IsAGlare_UnlessItsSurfaceIsAskedFor()
    {
        SkySphere Star(Scene s) => Sky(s).Spheres.Single(b => b.Style == 4);
        var space = Space("mercury", 30, 90);
        Assert.Equal(2, Star(space).Extra.W, .001f);                               // over 1: a glare, all of it showing
        space.Universe.StarSurface = true;
        Assert.Equal(0, Star(space).Extra.W);
        Assert.Equal(0, Star(Space("sun", 5)).Extra.W);                            // flown to, it has a face to look at
    }

    [Fact]
    public void AnEclipse_DarkensTheScenesOwnLight_AndLeavesOneSunInTheSky()
    {
        var before = Standing("earth", Totality.AddHours(-2), 25.5f, -103.4f);
        var during = Darkest(Totality, 25.5f, -103.4f);
        var clear = Lighting.From(before);
        var dark = Lighting.From(during);
        Assert.Equal(1, UniverseSky.SunVisible(before), .001f);
        Assert.True(UniverseSky.SunVisible(during) < .06f, $"{UniverseSky.SunVisible(during)}");
        Assert.True(Bright(dark.SunLight) < .06f * Bright(clear.SunLight));
        Assert.True(Bright(dark.Ambient) < .5f * Bright(clear.Ambient), "the sky darkens with it");
        Assert.Equal(Vector3.Zero, Sky(during).Bodies[0].DiscColor);                // the light's own disc, which is bigger than the Moon
        during.Universe.UseUniverse = false;
        Assert.True(Bright(Sky(during).Bodies[0].DiscColor) > 0, "a scene of its own keeps it");
    }

    [Theory]
    [InlineData(1), InlineData(2), InlineData(3), InlineData(4), InlineData(5), InlineData(6)]
    public void ANewPlanetScene_StartsInFullSun(int seed)
    {
        var model = UniverseGenerator.StarSystem(seed).Build();
        var key = $"{UniverseSky.InMemory}start-{seed}";
        UniverseSky.Register(key, model);
        try
        {
            foreach (var body in model.Bodies.Where(b => b.Kind != CelestialKind.Rings && PlanetScene.CanStandOn(b)))
            {
                var scene = PlanetScene.Create(key, body.Id);
                Assert.True(UniverseSky.SunVisible(scene) > .98f, $"{body.Name}: {UniverseSky.SunVisible(scene)}");
            }
        }
        finally { UniverseSky.Unregister(key); }
    }

    [Fact]
    public void AFullMoon_LightsTheNight_ACrescentLess_AndNotTheDay()
    {
        var full = Standing("earth", new(2024, 1, 25, 18, 0, 0, DateTimeKind.Utc), 20, 90);          // midnight there
        var moon = UniverseSky.Moonlight(full)!.Value;
        Assert.Equal("moon", moon.Body.Id);
        Assert.InRange(moon.Strength, .07f, .13f);
        var night = Lighting.From(full);
        Assert.True(night.MoonLeads);
        var lit = night.ByTheBrightest();
        Assert.True(Vector3.Dot(lit.Direction, -moon.Towards) > .9999f, "its light, and the shadows, come from the Moon");
        Assert.Equal(night.SunLight, lit.SunLight);                                 // the sky is still the sun's

        var half = UniverseSky.Moonlight(Standing("earth", new(2024, 1, 18, 11, 0, 0, DateTimeKind.Utc), 20, 90))!.Value;
        Assert.True(half.Strength < moon.Strength * .8f, $"{half.Strength} of {moon.Strength}");

        var day = Lighting.From(Standing("earth", new(2024, 1, 18, 9, 0, 0, DateTimeKind.Utc), 20, 90));
        Assert.False(day.MoonLeads);
        Assert.True(day.Moon is null || Bright(day.Moon.Value.Color) < .01f);

        full.Universe.Moonlight = 0;
        Assert.Null(Lighting.From(full).Moon);
    }

    [Fact]
    public void TheEarth_LightsTheMoonsNight_FarMoreThanTheMoonLightsOurs()
    {
        var newMoon = Standing("moon", new(2024, 1, 11, 12, 0, 0, DateTimeKind.Utc), 0, 0);          // the near side's midnight, under a full Earth
        var earth = UniverseSky.Moonlight(newMoon)!.Value;
        Assert.Equal("earth", earth.Body.Id);
        Assert.InRange(earth.Strength, .15f, .4f);
        Assert.True(Lighting.From(newMoon).MoonLeads);
    }

    [Fact]
    public void ALunarEclipse_TakesTheMoonlight()
    {
        var clear = UniverseSky.Moonlight(Standing("earth", new(2025, 3, 14, 3, 0, 0, DateTimeKind.Utc), 10, -100))!.Value.Strength;
        var shaded = UniverseSky.Moonlight(Standing("earth", new(2025, 3, 14, 6, 59, 0, DateTimeKind.Utc), 10, -100))?.Strength ?? 0;
        Assert.True(shaded < .05f * clear, $"{shaded} of {clear}");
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
