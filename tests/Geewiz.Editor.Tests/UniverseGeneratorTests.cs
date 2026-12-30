using System.Numerics;

namespace Geewiz.Editor.Tests;

public class UniverseGeneratorTests
{
    [Fact]
    public void AStarSystem_IsTheSameForASeed_DifferentForAnother_AndAlwaysValid()
    {
        Assert.Equal(UniverseGenerator.StarSystem(7).ToJson(), UniverseGenerator.StarSystem(7).ToJson());
        Assert.NotEqual(UniverseGenerator.StarSystem(7).ToJson(), UniverseGenerator.StarSystem(8).ToJson());
        for (var seed = 1; seed <= 200; seed++)
        {
            var doc = UniverseGenerator.StarSystem(seed);
            var (model, error) = doc.TryBuild();
            Assert.True(error is null, $"seed {seed}: {error}");
            var planets = model!.Star.Children.ToList();
            Assert.InRange(planets.Count, 5, 8);
            Assert.Equal(planets.Select(p => p.Orbit!.PeriodDays).Order(), planets.Select(p => p.Orbit!.PeriodDays));   // each further out than the last
            Assert.All(model.Bodies.Where(b => b.Kind == CelestialKind.TerrestrialPlanet), b => Assert.InRange(b.SurfaceGravity, .5, 16));
            Assert.All(doc.Bodies.Where(b => b.Kind == "moon"), m => Assert.True(m.RadiusKm < doc.Find(m.Parent)!.RadiusKm));
        }
    }

    [Theory]
    [InlineData(WorldType.Garden, 1), InlineData(WorldType.Ocean, 1), InlineData(WorldType.Desert, 5), InlineData(WorldType.Frozen, 8), InlineData(WorldType.Molten, 7)]
    [InlineData(WorldType.Barren, 0), InlineData(WorldType.Shrouded, 6), InlineData(WorldType.GasGiant, 2), InlineData(WorldType.IceGiant, 3)]
    public void EveryTypeOfWorld_HasItsOwnStyle_AndRollsDifferentOnes(WorldType type, int style)
    {
        var looks = Enumerable.Range(1, 20).Select(seed =>
        {
            var doc = UniverseDocument.Starter();
            UniverseGenerator.Become(doc.Find("planet")!, seed, type);
            var body = doc.Build().Find("planet")!;
            Assert.Equal(style, body.Look!.Value.Style);
            return body.Look.Value;
        }).ToList();
        Assert.Equal(20, looks.Distinct().Count());
    }

    [Fact]
    public void BecomingAnotherWorld_KeepsWhereItIs_AndAMoonKeepsItsSize()
    {
        var doc = UniverseDocument.Starter();
        var (planet, moon) = (doc.Find("planet")!, doc.Find("moon")!);
        UniverseGenerator.Become(planet, 3, WorldType.GasGiant);
        Assert.Equal(("planet", "Planet", 1.0), (planet.Id, planet.Name, planet.Orbit!.SemiMajorAu));
        UniverseGenerator.Become(moon, 3, WorldType.GasGiant);                    // a moon can't be a giant
        Assert.Equal(("moon", 1737.0, "rock"), (moon.Kind, moon.RadiusKm, moon.Look!.Style));
    }

    [Fact]
    public void TheNewLookSettings_SurviveTheFile_AndDefaultsAreLeftOut()
    {
        var doc = UniverseDocument.Starter();
        var look = doc.Find("planet")!.Look!;
        Assert.DoesNotContain("relief", doc.ToJson());
        (look.Style, look.Seed, look.Relief, look.Sea, look.CityLights, look.Storms, look.Craters, look.Aurora) = ("lava", 42, 1.5, .7, .8, .9, .1, .6);
        var read = UniverseDocument.Parse(doc.ToJson());
        Assert.Equal(doc.ToJson(), read.ToJson());
        var built = BodyLook.For(read.Build().Find("planet")!);
        Assert.Equal((7, 42, 1.5f, .7f, .8f, .9f, .1f, .6f), (built.Style, built.Seed, built.Relief, built.Sea, built.CityLights, built.Storms, built.Craters, built.Aurora));
        Assert.Equal(42, built.SeedFor("planet"));
    }

    [Fact]
    public void WithoutASeed_ABodyGetsItsOwnFromItsId()
    {
        var look = new BodyLook(0, Vector3.One, Vector3.One);
        Assert.Equal(look.SeedFor("a"), look.SeedFor("a"));
        Assert.NotEqual(look.SeedFor("a"), look.SeedFor("b"));
        Assert.InRange(look.SeedFor("a long name for a planet"), 1, 100_000);
    }

    [Fact]
    public void ALook_TurnsIntoEditableData_AndBack()
    {
        var earth = BodyLook.For(SolarSystem.Create()["earth"]);
        var doc = UniverseDocument.Starter();
        doc.Find("planet")!.Look = LookDoc.From(earth);
        Assert.Equal(earth, doc.Build().Find("planet")!.Look);
    }
}

public class StarfieldTests
{
    static SkyView Sky(Scene scene, float time = 0) => SkyView.From(scene, Lighting.From(scene), time);

    [Fact]
    public void AnyScene_CanHaveTheStarsAsABackdrop()
    {
        var scene = new Scene();
        Assert.Null(Sky(scene).Stars);
        scene.Universe.Stars.Backdrop = true;
        Assert.NotNull(Sky(scene).Stars);
        Assert.True(Sky(scene).HasUniverse);
        scene.Universe.Stars.Brightness = 0;
        Assert.False(Sky(scene).HasUniverse);
    }

    [Fact]
    public void ChangingASetting_ShowsInTheNextFrame()
    {
        var scene = new Scene();
        scene.Universe.Stars.Backdrop = true;
        scene.Universe.Stars.Nebula = .7f;
        Assert.Equal(.7f, Sky(scene).Stars!.Value.Look!.Nebula);
        Assert.Equal(Sky(scene).Stars!.Value.IcrfX, Sky(scene, 10).Stars!.Value.IcrfX);
        scene.Universe.Stars.TurnSpeed = 9;                                       // 90 degrees in 10 s
        Assert.True(MathF.Abs(Vector3.Dot(Sky(scene).Stars!.Value.IcrfX, Sky(scene, 10).Stars!.Value.IcrfX)) < .001f);
    }

    [Fact]
    public void TheyAreSavedWithTheScene_AndOldScenesGetTheUsualSky()
    {
        var scene = new Scene();
        scene.Universe.Stars.Use(Starfield.Presets.First(p => p.Name == "Rose nebula").Look);
        (scene.Universe.Stars.Seed, scene.Universe.Stars.Backdrop) = (77, true);
        var read = SceneFile.Deserialize(SceneFile.Serialize(scene)).Universe.Stars;
        foreach (var p in typeof(Starfield).GetProperties().Where(p => p.CanWrite)) Assert.Equal(p.GetValue(scene.Universe.Stars), p.GetValue(read));
        Assert.DoesNotContain("\"stars\"", SceneFile.Serialize(new Scene()));       // untouched: a scene doesn't carry them
        Assert.NotNull(SceneFile.Deserialize("""{"name":"S","universe":{"stars":null}}""").Universe.Stars);
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../samples/SampleProject"));
        Assert.Equal(1, SceneFile.Deserialize(File.ReadAllText(Path.Combine(root, "Assets", "Scenes", "Alien Eclipse.scene"))).Universe.Stars.Density);
    }

    [Fact]
    public void APreset_KeepsTheSeedAndTheTurn_AndRollingGivesTheSameSkyForTheSameSeed()
    {
        var stars = new Starfield { Seed = 5, Turn = 40, Backdrop = true };
        stars.Use(Starfield.Presets[^1].Look);
        Assert.Equal((5, 40f, true, .25f), (stars.Seed, stars.Turn, stars.Backdrop, stars.Density));
        var (a, b) = (new Starfield(), new Starfield());
        a.Roll(9); b.Roll(9);
        foreach (var p in typeof(Starfield).GetProperties().Where(p => p.CanWrite)) Assert.Equal(p.GetValue(a), p.GetValue(b));
        b.Roll(10);
        Assert.NotEqual(a.Seed, b.Seed);
    }
}
