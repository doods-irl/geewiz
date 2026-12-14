using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>Scenes set down on a planet: anchored to it, with its gravity, air, daylight and passing days.</summary>
[Collection("Prefabs")]   // Textures.ProjectRoot is shared
public class PlanetSceneTests
{
    [Theory]
    [InlineData("earth", 9.8f, true)]
    [InlineData("mars", 3.72f, true)]
    [InlineData("moon", 1.62f, false)]
    public void ASceneOnABody_IsAnchoredThere_WithItsGravity_ItsAir_AndTheSunUp(string body, float gravity, bool air)
    {
        var scene = PlanetScene.Create("", body, latitude: 20, longitude: 30);
        Assert.True(scene.Universe.UseUniverse);
        Assert.Equal(body, scene.Universe.Body);
        Assert.Equal(20f, scene.Universe.Latitude);
        Assert.Equal(UniverseAnchorMode.Surface, scene.Universe.Mode);
        Assert.EndsWith("Surface", scene.Name);
        Assert.Equal(air, scene.Environment.AirDensity > 0);
        Assert.True(UniverseSky.DirectionToSun(scene)!.Value.Y > 0.1f, $"the sun is {UniverseSky.DirectionToSun(scene)!.Value.Y} high");
        Assert.Contains(scene.All(), e => e.Name == "Ground");
        Assert.Contains(scene.All(), e => e.Get<Camera>() is not null);

        using var world = new PhysicsWorld(scene);
        Assert.Equal(gravity, -world.Gravity.Y, 0.1f);
    }

    [Fact]
    public void Gravity_AndPassingDays_AreOptIn_SoScenesMadeBeforeBehaveAsTheyDid()
    {
        var plain = Scene.CreateDefault();
        plain.Universe.UseUniverse = true;
        plain.Universe.Body = "mars";
        using (var world = new PhysicsWorld(plain)) Assert.Equal(Physics.Settings.Gravity, world.Gravity);
        var text = SceneFile.Serialize(plain);
        Assert.DoesNotContain("runClock", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("planetGravity", text, StringComparison.OrdinalIgnoreCase);

        var made = SceneFile.Deserialize(SceneFile.Serialize(PlanetScene.Create("", "mars")));
        Assert.True(made.Universe.PlanetGravity);
        Assert.True(made.Universe.RunClock);
        Assert.Equal(PlanetScene.DayPace, made.Universe.TimeScale);
    }

    [Fact]
    public void WhilePlaying_TheDayMovesOn()
    {
        var scene = PlanetScene.Create("", "earth");
        var start = scene.Universe.JulianDate;
        using var runner = new ScriptRunner(scene);
        for (var i = 0; i < 10; i++) runner.Tick(0.1f);                                  // one second of play
        Assert.Equal(PlanetScene.DayPace / 86400.0, scene.Universe.JulianDate - start, 1e-6);
    }

    [Fact]
    public void YouCannotStandOnAStarOrAGiant_OrABodyThatIsNotThere()
    {
        Assert.Throws<InvalidOperationException>(() => PlanetScene.Create("", "sun"));
        Assert.Throws<InvalidOperationException>(() => PlanetScene.Create("", "jupiter"));
        Assert.Throws<InvalidOperationException>(() => PlanetScene.Create("", "vulcan"));
    }

    [Fact]
    public void AUniverseOfYourOwn_WorksToo()
    {
        var folder = Path.Combine(Path.GetTempPath(), "geewiz-planetscene-" + Guid.NewGuid().ToString("N"));
        var before = Textures.ProjectRoot;
        try
        {
            Directory.CreateDirectory(Path.Combine(folder, "Assets", "Universe"));
            Textures.ProjectRoot = folder;
            var document = UniverseDocument.Starter();
            File.WriteAllText(Path.Combine(folder, "Assets", "Universe", "Mine.universe"), document.ToJson());
            var planet = document.Bodies.First(b => b.Kind == "rocky");
            var scene = PlanetScene.Create("Assets/Universe/Mine.universe", planet.Id);
            Assert.Equal("Assets/Universe/Mine.universe", scene.Universe.Catalogue);
            using var world = new PhysicsWorld(scene);
            Assert.Equal(9.8f, -world.Gravity.Y, 0.2f);                                 // the starter planet is Earth-sized
        }
        finally
        {
            Textures.ProjectRoot = before;
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void EarthsAirColour_GivesEarthsAir_AndATanOneScattersRedMost()
    {
        Assert.Equal(Atmosphere.EarthRayleigh, Atmosphere.RayleighFor(Atmosphere.EarthAirColor));
        var computed = Atmosphere.RayleighFor(new Vector4(0.337f, 0.575f, 1f, 1));           // just off the default: worked out, and still Earth's
        Assert.Equal(Atmosphere.EarthRayleigh.X, computed.X, 0.0005f);
        Assert.Equal(Atmosphere.EarthRayleigh.Y, computed.Y, 0.001f);
        var tan = Atmosphere.RayleighFor(new Vector4(0.85f, 0.6f, 0.45f, 1));
        Assert.True(tan.X > tan.Y && tan.Y > tan.Z);
        Assert.Equal(Vector3.Zero, Atmosphere.RayleighFor(new Vector4(0, 0, 0, 1)));
    }

    [Fact]
    public void APlanetsAirColour_DecidesTheSky_AndTheScenesFollowIt()
    {
        var earth = PlanetScene.Create("", "earth");
        Assert.Equal(Atmosphere.EarthAirColor, earth.Environment.AirColor);                // exactly the Earth sky every other scene has
        var mars = PlanetScene.Create("", "mars");
        Assert.True(mars.Universe.PlanetSky);
        var zenith = Atmosphere.From(mars.Environment).Rayleigh;
        Assert.True(zenith.X > zenith.Z, "a Martian sky leans red");

        // The colour is saved with the scene only when it isn't Earth's.
        Assert.DoesNotContain("airColor", SceneFile.Serialize(earth), StringComparison.Ordinal);
        Assert.Equal(mars.Environment.AirColor, SceneFile.Deserialize(SceneFile.Serialize(mars)).Environment.AirColor);

        // Moving the scene to another world changes the sky with it; turning the switch off leaves it alone.
        mars.Universe.Body = "earth";
        PlanetScene.FollowPlanetSky(mars);
        Assert.Equal(Atmosphere.EarthAirColor, mars.Environment.AirColor);
        mars.Universe.Body = "moon";
        PlanetScene.FollowPlanetSky(mars);
        Assert.Equal(0f, mars.Environment.AirDensity);
        mars.Universe.PlanetSky = false;
        mars.Universe.Body = "mars";
        PlanetScene.FollowPlanetSky(mars);
        Assert.Equal(0f, mars.Environment.AirDensity);
    }
}
