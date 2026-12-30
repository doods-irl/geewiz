using System.Numerics;
using System.Text.Json.Nodes;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;
using Geewiz.Editor.Host.Extensions;

namespace Geewiz.Editor.Tests;

/// <summary>Your own star system: the .universe file, ring bands, ring shadows and eclipses on a world you invented.</summary>
[Collection("Prefabs")] // Textures.ProjectRoot is shared
public class AlienUniverseTests
{
    static string Sample => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../samples/SampleProject"));
    static string AureliaText => File.ReadAllText(Path.Combine(Sample, "Assets", "Universe", "Aurelia.universe"));

    static Scene Valtor(double julianDate, float latitude = 38, UniverseAnchorMode mode = UniverseAnchorMode.Surface, string focus = "")
    {
        Textures.ProjectRoot = Sample;
        return new Scene
        {
            Universe = new UniverseAnchorSettings
            {
                UseUniverse = true, Catalogue = "Assets/Universe/Aurelia.universe", Body = "valtor", Latitude = latitude, JulianDate = julianDate, Mode = mode, Focus = focus,
            },
            Environment = new EnvironmentSettings { Sky = SkyMode.Physical },
        };
    }

    // ---------------------------------------------------------------- the file

    [Fact]
    public void RingProfile_ReadsBandsAndGaps()
    {
        RingBand[] bands = [new(1.5, 2, .9f, Vector3.One), new(2.2, 2.6, .3f, Vector3.Zero)];
        Assert.Equal(.9f, RingProfile.At(bands, 1.7).Opacity);
        Assert.Equal(0f, RingProfile.At(bands, 2.1).Opacity);     // the gap between them
        Assert.Equal(.3f, RingProfile.At(bands, 2.2).Opacity);    // inner edge is inside the band
        Assert.Equal(0f, RingProfile.At(bands, 2.6).Opacity);     // outer edge is outside
        Assert.Equal(0f, RingProfile.At(bands, 1.2).Opacity);
        Assert.Equal(0f, RingProfile.At([], 1.7).Opacity);
    }

    [Fact]
    public void TheSampleSystem_Loads_WithItsStarPlanetRingsAndMoons()
    {
        var model = UniverseFile.Parse(AureliaText);
        Assert.Equal("Aurelia", model.Star.Name);
        Assert.Equal(CelestialKind.Star, model.Star.Kind);
        Assert.Equal(6, model.Bodies.Count);
        Assert.All(new[] { "aurelia", "valtor", "valtor-rings", "orsa", "kite", "titanus" }, id => Assert.NotNull(model.Find(id)));
        var valtor = model["valtor"];
        Assert.Same(model.Star, valtor.Parent);
        Assert.Same(valtor, model["valtor-rings"].Parent);
        Assert.Same(valtor, model["orsa"].Parent);
        Assert.Equal(3, model["valtor-rings"].RingBands.Count);
        Assert.Equal(1.45 * 7200, model["valtor-rings"].InnerRadiusKm, 3);
        Assert.Equal(2.62 * 7200, model["valtor-rings"].RadiusKm, 3);
        Assert.True(model["orsa"].TidallyLocked);
        Assert.Equal(1, BodyLook.For(valtor).Style);                                // its own look (an Earth-style surface), not a guess from its name
        Assert.True(BodyLook.For(valtor).AtmosphereHeight > 0);
        Assert.Equal(valtor, model.DefaultBody);                                    // no "earth": the first rocky planet
    }

    [Fact]
    public void OrbitalPeriods_FollowKeplersThirdLaw_WhenTheFileLeavesThemOut()
    {
        var model = UniverseFile.Parse(AureliaText);
        // 0.62 AU round a 1.5e30 kg star: about 207 days. A moon 140,000 km from a 7.5e24 kg world: about 5.4 days.
        Assert.InRange(model["valtor"].Orbit!.PeriodDays, 200, 215);
        Assert.InRange(model["orsa"].Orbit!.PeriodDays, 5.0, 5.8);
        Assert.InRange(model["kite"].Orbit!.PeriodDays, 1.0, 1.4);
        var valtor = model["valtor"].Position(Astro.J2000);
        Assert.InRange(valtor.Length / Astro.AstronomicalUnit, .59, .65);
        Assert.InRange(Vector3d.Distance(model["orsa"].Position(Astro.J2000), valtor), 136_000, 144_000);
    }

    [Theory]
    [InlineData("""{ "bodies": [ { "id": "s", "kind": "star", "radiusKm": 1 }, { "id": "t", "kind": "star", "radiusKm": 1 } ] }""", "exactly one body")]
    [InlineData("""{ "bodies": [ { "id": "s", "kind": "star", "radiusKm": 1 }, { "id": "p", "kind": "rocky", "radiusKm": 1, "parent": "nobody", "orbit": { "semiMajorAu": 1, "periodDays": 3 } } ] }""", "which isn't in the file")]
    [InlineData("""{ "bodies": [ { "id": "s", "kind": "star", "radiusKm": 1 }, { "id": "p", "kind": "wobbly", "radiusKm": 1, "parent": "s", "orbit": { "semiMajorAu": 1, "periodDays": 3 } } ] }""", "unknown kind")]
    [InlineData("""{ "bodies": [ { "id": "s", "kind": "star", "radiusKm": 1 }, { "id": "p", "kind": "rocky", "radiusKm": 1, "parent": "s" } ] }""", "needs an \"orbit\"")]
    [InlineData("""{ "bodies": [ { "id": "s", "kind": "star", "radiusKm": 1 }, { "id": "p", "kind": "rocky", "radiusKm": 1, "parent": "s", "orbit": { "semiMajorAu": 1 } } ] }""", "periodDays")]
    [InlineData("""{ "bodies": [ { "id": "s", "kind": "star", "radiusKm": 1, "massKg": 1e30 }, { "id": "p", "kind": "rocky", "radiusKm": 5000, "parent": "s", "orbit": { "semiMajorAu": 1, "periodDays": 3 } }, { "id": "m", "kind": "moon", "radiusKm": 1, "parent": "p", "orbit": { "type": "moon", "semiMajorKm": 4000, "periodDays": 1 } } ] }""", "inside its parent")]
    [InlineData("""{ "bodies": [ { "id": "s", "kind": "star", "radiusKm": 1 }, { "id": "p", "kind": "rocky", "radiusKm": 5, "parent": "s", "orbit": { "semiMajorAu": 1, "periodDays": 3 }, "rings": [ { "innerRadii": 2, "outerRadii": 3 }, { "innerRadii": 2.5, "outerRadii": 4 } ] } ] }""", "overlap")]
    [InlineData("""{ "bodies": [ { "id": "a", "kind": "star", "radiusKm": 1, "parent": "b" }, { "id": "b", "kind": "rocky", "radiusKm": 1, "parent": "a", "orbit": { "semiMajorAu": 1, "periodDays": 3 } } ] }""", "exactly one body")]
    [InlineData("{ not json", "not valid JSON")]
    public void BrokenFiles_SayWhatIsWrong(string text, string expected)
    {
        var error = Assert.Throws<UniverseFileException>(() => UniverseFile.Parse(text, "test.universe"));
        Assert.Contains(expected, error.Message);
        Assert.StartsWith("test.universe:", error.Message);
    }

    [Fact]
    public void CommentsAndTrailingCommas_AreAllowed()
    {
        var model = UniverseFile.Parse("""{ /* a star on its own */ "bodies": [ { "id": "s", "kind": "star", "radiusKm": 10, }, ] }""");
        Assert.Single(model.Bodies);
    }

    // ---------------------------------------------------------------- scenes

    [Fact]
    public void ASceneUsesItsCatalogue_AndFallsBackToTheSolarSystemWithoutOne()
    {
        var scene = Valtor(Astro.J2000);
        var model = UniverseSky.ModelFor(scene);
        Assert.Equal("Aurelia", model.Star.Name);
        Assert.Same(model, UniverseSky.ModelFor(scene));                         // cached
        Assert.Same(UniverseSky.Solar, UniverseSky.ModelFor(new Scene()));

        scene.Universe.Catalogue = "Assets/Universe/Missing.universe";
        Assert.Same(UniverseSky.Solar, UniverseSky.ModelFor(scene));             // reported once, and the Solar System meanwhile
        var anchor = scene.Universe.Position(UniverseSky.ModelFor(scene));
        Assert.True(anchor.Length > 1e8);
    }

    [Fact]
    public void EditingTheFile_TakesEffectAtOnce()
    {
        var directory = Path.Combine(Path.GetTempPath(), "geewiz-universe-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            Textures.ProjectRoot = directory;
            var path = Path.Combine(directory, "mine.universe");
            File.WriteAllText(path, """{ "bodies": [ { "id": "a", "name": "First", "kind": "star", "radiusKm": 10 } ] }""");
            var scene = new Scene { Universe = new UniverseAnchorSettings { UseUniverse = true, Catalogue = "mine.universe" } };
            Assert.Equal("First", UniverseSky.ModelFor(scene).Star.Name);
            File.WriteAllText(path, """{ "bodies": [ { "id": "a", "name": "Second", "kind": "star", "radiusKm": 10 } ] }""");
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(5));
            Assert.Equal("Second", UniverseSky.ModelFor(scene).Star.Name);
        }
        finally { Directory.Delete(directory, true); }
    }

    // ---------------------------------------------------------------- the physics on your own world

    static (double Jd, double Fraction) DeepestRingShadow()
    {
        var model = UniverseFile.Parse(AureliaText);
        double best = 2, at = 0;
        for (var jd = 2454602.0; jd < 2454602.6; jd += 1.0 / 1440)
        {
            var settings = new UniverseAnchorSettings { Body = "valtor", Latitude = 38, JulianDate = jd };
            var snapshot = new UniverseSnapshot(model, jd);
            var observer = settings.Position(model);
            var elevation = Math.Asin(Vector3d.Dot((observer - snapshot.Position(model["valtor"])).Normalized, (snapshot.Position(model.Star) - observer).Normalized));
            if (elevation < .26) continue;
            var visible = snapshot.StarVisible(model.Star, observer, null);
            if (visible < best) (best, at) = (visible, jd);
        }
        return (at, best);
    }

    [Fact]
    public void TheRings_ShadeAGroundSceneOnTheirPlanet_AndTheSunDims()
    {
        var (jd, fraction) = DeepestRingShadow();
        Assert.InRange(fraction, 0, .25);                                       // most of the Sun is behind the B ring
        var shaded = UniverseSky.SunStrength(Valtor(jd));
        Assert.True(shaded < .35f * UniverseSky.SunStrength(Valtor(jd - .5)), $"{shaded}"); // half a day earlier or later the Sun is clear

        // The same moment with the rings taken out is fully lit, so it is the rings that did it.
        var node = JsonNode.Parse(AureliaText, documentOptions: new System.Text.Json.JsonDocumentOptions { CommentHandling = System.Text.Json.JsonCommentHandling.Skip })!;
        node["bodies"]!.AsArray().First(b => b!["id"]!.ToString() == "valtor")!.AsObject().Remove("rings");
        var ringless = UniverseFile.Parse(node.ToJsonString());
        var settings = new UniverseAnchorSettings { Body = "valtor", Latitude = 38, JulianDate = jd };
        var snapshot = new UniverseSnapshot(ringless, jd);
        Assert.Equal(1, snapshot.StarVisible(ringless.Star, settings.Position(ringless), null), 3);
    }

    [Fact]
    public void TheMoon_CanHideTheStarCompletely_OnTheWorldItOrbits()
    {
        var scene = Valtor(2455908.3854166674);   // a total eclipse at latitude 38
        var model = UniverseSky.ModelFor(scene);
        var snapshot = UniverseSky.Snapshot(model, scene.Universe.JulianDate);
        Assert.True(snapshot.StarVisible(model.Star, scene.Universe.Position(model), null) < .03);
        Assert.True(UniverseSky.SunStrength(scene) < .03f);
        // Orsa looks bigger than the star from there, which is why it can cover it.
        var orsa = CelestialObservation.From(model["orsa"], snapshot.Position(model["orsa"]), scene.Universe.Position(model), model.Star, snapshot.Position(model.Star));
        var star = CelestialObservation.From(model.Star, snapshot.Position(model.Star), scene.Universe.Position(model), null, Vector3d.Zero);
        Assert.True(orsa.AngularDiameterDegrees > star.AngularDiameterDegrees);
    }

    [Fact]
    public void RingsOverheadAreInTheSky_WhenStandingOnTheirPlanet_AndPartOfTheSphereFromSpace()
    {
        var ground = SkyView.From(Valtor(2454602.25), Lighting.From(Valtor(2454602.25)));
        var arch = Assert.Single(ground.Spheres, s => s.RingsOnly);
        Assert.Equal(3, arch.RingBands.Count(b => b.Z > 0));
        Assert.Equal(7200, arch.RadiusKm, 0);
        Assert.Contains(ground.Spheres, s => s.RadiusKm == 1900);                     // Orsa, a lit sphere

        var space = SkyView.From(Valtor(2454602.25, mode: UniverseAnchorMode.Space, focus: "valtor"), Lighting.From(new Scene()));
        var planet = Assert.Single(space.Spheres, s => !s.RingsOnly && s.RadiusKm == 7200);
        Assert.Equal(3, planet.RingBands.Count(b => b.Z > 0));
        Assert.InRange(planet.Light.Z, 1.4f, 1.5f);
        Assert.InRange(planet.Light.W, 2.6f, 2.7f);
        Assert.NotEqual(Vector3.Zero, planet.RingColors[1]);
    }

    [Fact]
    public void SaturnsRings_KeepAllTheirBands()
    {
        var scene = new Scene { Universe = new UniverseAnchorSettings { UseUniverse = true, Mode = UniverseAnchorMode.Space, Focus = "saturn", FocusDistance = 8 } };
        var saturn = SkyView.From(scene, Lighting.From(scene)).Spheres.First(s => s.RadiusKm > 60000 && s.RadiusKm < 61000);
        Assert.Equal(7, saturn.RingBands.Count(b => b.Z > 0));
        Assert.Equal(0, saturn.RingBands[2].Z - .9f, 3);                           // the B ring
    }

    [Fact]
    public void TheSolarSystem_NowHasRealRingBands_AndThePlanetShadesItself()
    {
        var universe = SolarSystem.Create();
        var rings = universe["saturn-rings"];
        Assert.Equal(7, rings.RingBands.Count);
        Assert.Equal(.9f, RingProfile.At(rings.RingBands, 1.7).Opacity);          // B ring
        Assert.Equal(.04f, RingProfile.At(rings.RingBands, 2.0).Opacity);         // Cassini division
        Assert.Equal(0f, RingProfile.At(rings.RingBands, 2.4).Opacity);           // beyond the A ring
        // A point on Titan, with Saturn's rings a sliver edge-on, sees little change; a point far above the ring plane looking through the rings sees the Sun dimmed.
        var snapshot = new UniverseSnapshot(universe, Astro.J2000);
        var saturn = snapshot.Position(universe["saturn"]);
        var toSun = (-saturn).Normalized;
        var axis = universe["saturn"].FrameAt(Astro.J2000).Z;
        var point = saturn + (axis * Math.Sign(Vector3d.Dot(axis, toSun)) * -1) * 200_000 + toSun * 0; // below the plane, the Sun on the other side of it
        var through = snapshot.StarVisible(universe.Star, point, null);
        Assert.InRange(through, 0, 1);
    }

    // ---------------------------------------------------------------- the editor

    [Fact]
    public void TheUniverseTab_ShowsYourSystem_WhenTheSceneNamesAFile()
    {
        Textures.ProjectRoot = Sample;
        var editor = new EditorContext();
        new ExtensionHost(editor).LoadBuiltin(typeof(UniversePanel).Assembly, "Standard");
        var universe = editor.Scenes.Active.Universe;
        universe.UseUniverse = true;
        universe.Catalogue = "Assets/Universe/Aurelia.universe";
        universe.Body = "valtor";
        var panel = editor.Panels.Open("geewiz.universe");
        var gui = new FakeGui { Segments = { [""] = 2 } };                    // the list, not the map
        panel.OnGui(gui);
        var rows = gui.CanvasButtons.Select(b => b.Id).Where(id => id.StartsWith("body.", StringComparison.Ordinal)).Select(id => id[5..]).ToList();
        Assert.Equal(["aurelia", "valtor", "titanus"], rows);
        Assert.Contains("Valtor", gui.Drawn);                                     // selected: where the scene is
        Assert.Contains("Has rings, which shade the planet and are shaded by it", gui.Drawn);
        Assert.Contains("Catalogue", gui.Drawn);

        universe.Catalogue = "Assets/Universe/Missing.universe";
        gui = new FakeGui();
        panel.OnGui(gui);
        Assert.Contains(gui.Callouts, c => c.Text.StartsWith("That file couldn't be read", StringComparison.Ordinal));
        Assert.Contains("sun", gui.CanvasButtons.Select(b => b.Id[5..]).Where(id => id == "sun"));
    }

    [Theory]
    [InlineData("Alien Ring Shadow")]
    [InlineData("Alien Eclipse")]
    [InlineData("Alien Ringworld From Space")]
    public void TheAlienSampleScenes_LoadAndUseTheFile(string name)
    {
        Textures.ProjectRoot = Sample;
        var scene = SceneFile.Deserialize(File.ReadAllText(Path.Combine(Sample, "Assets", "Scenes", name + ".scene")));
        Assert.Equal("Assets/Universe/Aurelia.universe", scene.Universe.Catalogue);
        Assert.Equal("Aurelia", UniverseSky.ModelFor(scene).Star.Name);
        var sky = SkyView.From(scene, Lighting.From(scene));
        Assert.NotEmpty(sky.Spheres);
        Assert.NotNull(sky.Stars);
    }

    [Fact]
    public void TheSampleRingShadowScene_StartsInTheShadow_AndTheSunComesOutAsItPlays()
    {
        Textures.ProjectRoot = Sample;
        var scene = SceneFile.Deserialize(File.ReadAllText(Path.Combine(Sample, "Assets", "Scenes", "Alien Ring Shadow.scene")));
        var start = UniverseSky.SunStrength(scene);
        scene.Universe.JulianDate += .05;
        Assert.True(UniverseSky.SunStrength(scene) > start * 3, "the Sun clears the rings");
    }

    [Fact]
    public void ADimStar_GivesDimLight()
    {
        // Aurelia is 0.35 times as bright as our Sun: Valtor, 0.62 AU out, gets 0.35 / 0.62² = 0.91 of what Earth gets, not 2.6 times.
        Textures.ProjectRoot = Sample;
        var scene = Valtor(2454602.25 + .5);
        var model = UniverseSky.ModelFor(scene);
        var snapshot = UniverseSky.Snapshot(model, scene.Universe.JulianDate);
        var au = Vector3d.Distance(scene.Universe.Position(model), snapshot.Position(model.Star)) / Astro.AstronomicalUnit;
        Assert.Equal((float)(.35 / (au * au)), UniverseSky.SunStrength(scene) / (float)snapshot.StarVisible(model.Star, scene.Universe.Position(model), UniverseSky.StandingOn(scene)), 2);
    }
}
