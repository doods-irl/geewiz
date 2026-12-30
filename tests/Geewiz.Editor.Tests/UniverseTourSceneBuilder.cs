using System.Numerics;
using System.Runtime.CompilerServices;
using Geewiz.Editor.Host;

namespace Geewiz.Editor.Tests;

/// <summary>Builds the sample project's <b>Cinematic Planets</b> scene and its star system from code. Its script is <c>PlanetTour.cs</c> beside this, so the test runs the demo itself. Writes only with GEEWIZ_BUILD_UNIVERSEDEMO set.</summary>
[Collection("Prefabs")] // ScriptTypes, Input and Textures.ProjectRoot are shared
public sealed class UniverseTourSceneBuilder
{
    const string File1 = "Assets/Universe/Showcase.universe";

    [Fact]
    public void TheTour_VisitsEveryWorld_ThenMakesAnotherSystem()
    {
        var root = Path.Combine(Path.GetTempPath(), "geewiz-tour-" + Guid.NewGuid().ToString("N"));
        var previous = Textures.ProjectRoot;
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "Assets", "Universe"));
            File.WriteAllText(Path.Combine(root, File1), MakeSystem().ToJson());
            Textures.ProjectRoot = root;
            ScriptTypes.Set([typeof(PlanetTour)]);
            Input.Reset();
            using var session = new GameSession(SceneFile.Copy(Make()));
            var tour = session.Scene.All().Select(e => e.Get<PlanetTour>()).First(t => t is not null)!;
            var seen = new HashSet<string>();
            for (var time = 0f; time < 500 && (seen.Count < 2 || tour.At != 0); time += .05f) { session.Tick(.05f); seen.Add(tour.World); }
            Assert.True(seen.Count >= 10, string.Join(", ", seen));
            var sky = SkyView.From(session.Scene, Lighting.From(session.Scene));
            Assert.NotEmpty(sky.Spheres);
            Assert.NotNull(sky.Stars);
            tour.MakeSystem(3);
            session.Tick(.05f);
            Assert.DoesNotContain(tour.World, seen);
        }
        finally
        {
            Textures.ProjectRoot = previous;
            ScriptTypes.Set([]);
            UniverseSky.Unregister(UniverseSky.InMemory + "tour");
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void BuildTheCinematicPlanetsScene()
    {
        if (Environment.GetEnvironmentVariable("GEEWIZ_BUILD_UNIVERSEDEMO") is not { Length: > 0 } project) return;
        try
        {
            ScriptTypes.Set([typeof(PlanetTour)]);
            foreach (var folder in new[] { "Scripts", "Scenes", "Universe" }) Directory.CreateDirectory(Path.Combine(project, "Assets", folder));
            File.WriteAllText(Path.Combine(project, "Assets", "Scripts", "PlanetTour.cs"), File.ReadAllText(Source()).Replace("#nullable disable\n", ""));
            File.WriteAllText(Path.Combine(project, File1), MakeSystem().ToJson());
            File.WriteAllText(Path.Combine(project, "Assets", "Scenes", "Cinematic Planets.scene"), SceneFile.Serialize(Make()));
            foreach (var made in new[] { "Scripts/PlanetTour.cs", "Universe/Showcase.universe", "Scenes/Cinematic Planets.scene" })
                Geewiz.Core.AssetDatabase.EditSettings(Path.Combine(project, "Assets", made), settings => settings);
        }
        finally { ScriptTypes.Set([]); }
    }

    static string Source([CallerFilePath] string here = "") => Path.Combine(Path.GetDirectoryName(here)!, "PlanetTour.cs");

    /// <summary>The first generated system with something of everything worth seeing.</summary>
    static UniverseDocument MakeSystem()
    {
        for (var seed = 1; ; seed++)
        {
            var doc = UniverseGenerator.StarSystem(seed);
            bool Has(string style, Func<BodyDoc, bool>? also = null) => doc.Bodies.Any(b => b.Kind != "star" && b.Look?.Style == style && (also?.Invoke(b) ?? true));
            if (Has("lava") && Has("earth", b => b.Look!.Sea < .7) && Has("earth", b => b.Look!.Sea >= .7) && Has("frozen") && Has("desert", b => b.Kind == "rocky" && b.RadiusKm > 3000) && Has("gas", b => b.Rings.Count >= 3) && Has("ice")) return doc;
        }
    }

    static Scene Make()
    {
        var scene = new Scene { Name = "Cinematic Planets" };
        scene.Environment.Sky = SkyMode.Color;
        scene.Environment.SkyColor = new(0, 0, 0, 1);
        scene.Universe = new UniverseAnchorSettings { UseUniverse = true, Mode = UniverseAnchorMode.Space, Catalogue = File1, Focus = MakeSystem().Bodies.First(b => b.Rings.Count >= 3).Id, FocusDistance = 6, FocusPhase = 45 };
        scene.Universe.Stars.Use(Starfield.Presets.First(p => p.Name == "Rose nebula").Look);
        (scene.Universe.Stars.Seed, scene.Universe.Stars.Nebula, scene.Universe.Stars.NebulaBrightness) = (11, .42f, .55f);

        Entity Put(string name, Entity? parent, params Component[] with)
        {
            var e = new Entity { Name = name };
            foreach (var c in with) e.Add(c);
            scene.Attach(e, parent);
            return e;
        }
        // Turned a little aside, so that a world stands to the right of its name.
        Put("Main Camera", null, new Camera { FieldOfView = 42 }).Transform.Rotation = new(0, 11, 0);
        Put("Glow", null, new Volume { IsGlobal = true, Bloom = new() { Active = true, Threshold = 1f, Intensity = .35f } });
        Put("Tour", null, new PlanetTour());
        var canvas = Put("Screen", null, new Canvas());
        Put("Dark", canvas, new UIImage { Anchor = UIAnchor.Stretch, Offset = default, Size = default, Color = new(0, 0, 0, 0) });
        Put("Name", canvas, new UIText { Anchor = UIAnchor.Left, Offset = new(110, -40), Size = new(1000, 110), FontSize = 84, Align = TextAlign.Left, Text = "" });
        Put("Facts", canvas, new UIText { Anchor = UIAnchor.Left, Offset = new(114, 90), Size = new(900, 200), FontSize = 30, Align = TextAlign.Left, Text = "" });
        Put("Help", canvas, new UIText { Anchor = UIAnchor.Bottom, Offset = new(0, -30), Size = new(1800, 50), FontSize = 24, Color = new(.7f, .75f, .85f, .7f), Text = "<b>Right</b> and <b>Left</b> next and last     <b>G</b> another star system     <b>N</b> another sky" });
        return scene;
    }
}
