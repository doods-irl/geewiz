using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;
using Geewiz.Editor.Host.Extensions;

namespace Geewiz.Editor.Tests;

/// <summary>The Universe Editor: the editable document, and the panel that edits .universe files.</summary>
[Collection("Prefabs")] // Textures.ProjectRoot is shared
public class UniverseEditorTests : IDisposable
{
    static string Sample => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../samples/SampleProject"));
    static string AureliaText => File.ReadAllText(Path.Combine(Sample, "Assets", "Universe", "Aurelia.universe"));

    readonly string _root = Path.Combine(Path.GetTempPath(), "geewiz-ued-" + Guid.NewGuid().ToString("N"));
    readonly string? _previousRoot = Textures.ProjectRoot;

    public UniverseEditorTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "Assets", "Universe"));
        File.WriteAllText(Path.Combine(_root, "Assets", "Universe", "Aurelia.universe"), AureliaText);
        Textures.ProjectRoot = _root;
    }

    public void Dispose()
    {
        Textures.ProjectRoot = _previousRoot;
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    const string Aurelia = "Assets/Universe/Aurelia.universe";

    static (EditorContext Editor, UniverseEditorPanel Panel) Open()
    {
        var editor = new EditorContext();
        new ExtensionHost(editor).LoadBuiltin(typeof(UniversePanel).Assembly, "Standard");
        return (editor, (UniverseEditorPanel)editor.Panels.Open("geewiz.universeeditor"));
    }

    static FakeGui Frame(UniverseEditorPanel panel, Action<FakeGui>? setup = null)
    {
        var gui = new FakeGui();
        setup?.Invoke(gui);
        panel.OnGui(gui);
        return gui;
    }

    static (EditorContext Editor, UniverseEditorPanel Panel) OpenAurelia(string select = "valtor")
    {
        var (editor, panel) = Open();
        Assert.True(panel.Load(Aurelia));
        Frame(panel, g => { g.CanvasClicks.Add("body." + select); g.Pointer = new Vector2(150, 12); });
        return (editor, panel);
    }

    // ---------------------------------------------------------------- the document

    [Fact]
    public void ADocument_RoundTripsTheSampleFile_IntoTheSameUniverse()
    {
        var original = UniverseFile.Parse(AureliaText);
        var document = UniverseDocument.Parse(AureliaText);
        var again = document.Build();
        Assert.Equal(original.Bodies.Select(b => b.Id).OrderBy(i => i), again.Bodies.Select(b => b.Id).OrderBy(i => i));
        foreach (var id in new[] { "valtor", "orsa", "kite", "titanus" })
            Assert.Equal(original[id].Position(Astro.J2000 + 123), again[id].Position(Astro.J2000 + 123));   // the same orbits, to the last digit
        Assert.Equal(original["valtor-rings"].RingBands, again["valtor-rings"].RingBands);
        Assert.Equal(BodyLook.For(original["valtor"]), BodyLook.For(again["valtor"]));
        // And writing it out and reading it in again changes nothing.
        Assert.Equal(document.ToJson(), UniverseDocument.Parse(document.ToJson()).ToJson());
    }

    [Fact]
    public void Writing_LeavesOutDefaults_AndKeepsTheFileReadable()
    {
        var json = UniverseDocument.Starter().ToJson();
        Assert.DoesNotContain("polarRadiusKm", json);
        Assert.DoesNotContain("bondAlbedo", json);
        Assert.DoesNotContain("rings", json);
        Assert.DoesNotContain("eccentricity\": 0,", json);
        Assert.Contains("\"kind\": \"star\"", json);
        Assert.Contains("semiMajorKm", json);       // a moon's orbit uses kilometres, a planet's AU
        Assert.Contains("semiMajorAu", json);
        Assert.StartsWith("{", json);
        Assert.EndsWith("\n", json);
    }

    [Fact]
    public void TheStarter_IsAValidUniverse()
    {
        var model = UniverseDocument.Starter().Build();
        Assert.Equal(3, model.Bodies.Count);
        Assert.Equal(CelestialKind.Star, model.Star.Kind);
        Assert.InRange(model["moon"].Orbit!.PeriodDays, 25, 30);     // a moon-mass moon at 384,400 km round an Earth-mass world: a month
        Assert.InRange(model["planet"].Orbit!.PeriodDays, 350, 380);
    }

    [Fact]
    public void RemovingABody_TakesEverythingThatOrbitsIt()
    {
        var document = UniverseDocument.Parse(AureliaText);
        Assert.Equal(["valtor", "orsa", "kite"], document.Subtree("valtor").OrderBy(i => Array.IndexOf(new[] { "valtor", "orsa", "kite" }, i)));
        Assert.Equal(3, document.Remove("valtor"));
        Assert.Equal(["aurelia", "titanus"], document.Bodies.Select(b => b.Id));
        Assert.False(UniverseDocument.Parse(AureliaText).CanParent("valtor", "orsa"));   // a planet can't orbit its own moon
        Assert.True(UniverseDocument.Parse(AureliaText).CanParent("orsa", "titanus"));
        Assert.Equal("planet-2", UniverseDocument.Starter().UniqueId("planet"));
        Assert.Equal("moon-2", UniverseDocument.Starter().UniqueId("Moon"));
    }

    [Fact]
    public void TryBuild_NamesWhatIsWrong()
    {
        var document = UniverseDocument.Starter();
        document.Find("moon")!.Orbit!.SemiMajorKm = 100;               // inside the planet
        var (model, error) = document.TryBuild();
        Assert.Null(model);
        Assert.Contains("inside its parent", error);
        Assert.Throws<UniverseFileException>(() => UniverseDocument.Parse("{ nope"));
        Assert.Throws<UniverseFileException>(() => UniverseDocument.Parse("{}"));
    }

    // ---------------------------------------------------------------- the panel

    [Fact]
    public void ThePanel_ShowsTheTree_TheOrbits_ThePreviewAndTheForms()
    {
        var (_, panel) = OpenAurelia();
        var gui = Frame(panel);
        var rows = gui.CanvasButtons.Select(b => b.Id).Where(id => id.StartsWith("body.", StringComparison.Ordinal)).Select(id => id[5..]).ToList();
        Assert.Equal(["aurelia", "valtor", "orsa", "kite", "titanus"], rows);
        Assert.Contains("orbits.valtor", gui.CanvasButtons.Select(b => b.Id));
        Assert.Contains("Valtor", gui.Drawn);
        foreach (var label in new[] { "Name", "Id", "Kind", "Orbits", "Radius (km)", "Mass (kg)", "Rotation period (hours)", "Distance (AU)", "Lap time (days)", "Surface", "Main colour" })
            Assert.Contains(label, gui.Drawn);
        Assert.Contains("ringStrip.valtor", gui.CanvasButtons.Select(b => b.Id));
        Assert.Contains("1.26 Earth masses · surface gravity 9.66 m/s² (0.98 g)", gui.Drawn);
        Assert.Contains(gui.Drawn, t => t.StartsWith("One lap takes 205", StringComparison.Ordinal));
    }

    [Fact]
    public void WithRoom_TheFormsArePages_AndOnlyThoseThatApply()
    {
        var (editor, panel) = OpenAurelia();
        FakeGui Page(string page) => Frame(panel, g => { g.Width = UniverseEditorPanel.WideFrom; g.Pages["universe"] = page; });
        var gui = Page("Size and mass");
        Assert.Equal(["What it is", "Size and mass", "How it moves", "How it spins", "How it looks", "Rings", "A scene here"], gui.Navs["universe"].Select(p => p.Label).ToArray());
        Assert.Contains("Radius (km)", gui.Drawn);
        Assert.DoesNotContain("Distance (AU)", gui.Drawn);
        Assert.Contains("Distance (AU)", Page("How it moves").Drawn);
        Assert.Contains("ringStrip.valtor", Page("Rings").CanvasButtons.Select(b => b.Id));

        // The page stays from one body to the next, or falls back to the first: a star has no orbit.
        Page("How it moves");
        gui = Frame(panel, g => { g.Width = UniverseEditorPanel.WideFrom; g.CanvasClicks.Add("body.aurelia"); g.Pointer = new Vector2(150, 12); });
        gui = Frame(panel, g => g.Width = UniverseEditorPanel.WideFrom);
        Assert.DoesNotContain("How it moves", gui.Navs["universe"].Select(p => p.Label));
        Assert.Contains("Kind", gui.Drawn);

        Frame(panel, g => { g.Width = UniverseEditorPanel.WideFrom; g.Pages["universe"] = "Size and mass"; g.NumberEdits["Radius (km)"] = 9000; });
        Assert.Equal(9000, panel.Document.Find("aurelia")!.RadiusKm);
        editor.Undo.Undo();
        Assert.NotEqual(9000, panel.Document.Find("aurelia")!.RadiusKm);
        Assert.DoesNotContain("universe", Frame(panel).Navs.Keys);          // narrow: foldouts, as before
    }

    [Fact]
    public void EditingAField_ChangesTheDocument_MarksItUnsaved_AndUndoes()
    {
        var (editor, panel) = OpenAurelia();
        Assert.False(panel.IsDirty);
        Frame(panel, g => g.NumberEdits["Radius (km)"] = 9000);
        Assert.Equal(9000, panel.Document.Find("valtor")!.RadiusKm);
        Assert.True(panel.IsDirty);
        Assert.EndsWith(" *", panel.Title);
        Assert.Contains(Frame(panel).Drawn, t => t.Contains("Earth masses"));   // the readout follows

        editor.Undo.Undo();
        Assert.Equal(7200, panel.Document.Find("valtor")!.RadiusKm);
        Assert.False(panel.IsDirty);
        editor.Undo.Redo();
        Assert.Equal(9000, panel.Document.Find("valtor")!.RadiusKm);
    }

    [Fact]
    public void Save_WritesTheFile_AndScenesPickItUp()
    {
        var (_, panel) = OpenAurelia();
        Frame(panel, g => g.NumberEdits["Radius (km)"] = 9000);
        var scene = new Scene { Universe = new UniverseAnchorSettings { UseUniverse = true, Catalogue = Aurelia } };
        Assert.Equal(7200, UniverseSky.ModelFor(scene)["valtor"].RadiusKm);

        Frame(panel, g => g.Click.Add("Save"));
        Assert.False(panel.IsDirty);
        File.SetLastWriteTimeUtc(Path.Combine(_root, Aurelia), DateTime.UtcNow.AddSeconds(5));
        Assert.Equal(9000, UniverseSky.ModelFor(scene)["valtor"].RadiusKm);               // saved: a scene using the file sees it
        Assert.Contains("\"radiusKm\": 9000", File.ReadAllText(Path.Combine(_root, Aurelia)));
    }

    [Fact]
    public void AMistake_IsNamed_TheLastGoodUniverseStaysUp_AndSaveWaits()
    {
        var (editor, panel) = OpenAurelia("orsa");
        Frame(panel, g => g.NumberEdits["Distance (km)"] = 100);                  // inside Valtor
        Assert.Contains("inside its parent", panel.Error);
        var gui = Frame(panel);
        Assert.Contains(gui.Callouts, c => c.Tone == TextTone.Error && c.Text.Contains("Showing the last valid universe"));
        Assert.Contains("body.valtor", gui.CanvasButtons.Select(b => b.Id));       // still drawn
        Assert.Contains("Save", gui.DisabledItems);
        var before = File.ReadAllText(Path.Combine(_root, Aurelia));
        Frame(panel, g => g.Click.Add("Save"));
        Assert.Equal(before, File.ReadAllText(Path.Combine(_root, Aurelia)));      // nothing written

        editor.Undo.Undo();
        Assert.Null(panel.Error);
    }

    [Fact]
    public void AddingAMoon_Duplicating_AndDeleting_AreEachOneUndoableStep()
    {
        var (editor, panel) = OpenAurelia();
        Frame(panel, g => g.Click.Add("Add moon"));
        var added = panel.Document.Bodies.Single(b => b.Id == "moon");
        Assert.Equal("valtor", added.Parent);
        Assert.Equal("moon", added.Kind);
        Assert.True(added.Orbit!.SemiMajorKm > panel.Document.Find("orsa")!.Orbit!.SemiMajorKm);   // outside the others
        Assert.Null(panel.Error);
        Assert.Contains("Moon 3", Frame(panel).Drawn);                                           // selected, so its card is open

        editor.Undo.Undo();
        Assert.Null(panel.Document.Find("moon"));

        Frame(panel, g => { g.CanvasClicks.Add("body.valtor"); g.Pointer = new Vector2(150, 12); });   // undo moved the selection off the removed moon
        Frame(panel, g => g.Click.Add("Duplicate"));
        Assert.NotNull(panel.Document.Find("valtor-2"));
        editor.Undo.Undo();
        Assert.Null(panel.Document.Find("valtor-2"));

        Frame(panel, g => { g.CanvasClicks.Add("body.valtor"); g.Pointer = new Vector2(150, 12); });
        Frame(panel, g => g.Click.Add("Delete"));                                                 // deletes Valtor with its moons
        Assert.Equal(["aurelia", "titanus"], panel.Document.Bodies.Select(b => b.Id));
        Assert.Null(panel.Error);
        editor.Undo.Undo();
        Assert.Equal(6 - 1, panel.Document.Bodies.Count);                                         // five bodies (the rings belong to Valtor)
        Assert.NotNull(panel.Document.Find("orsa"));
    }

    [Fact]
    public void RenamingTheId_KeepsEverythingThatOrbitsIt()
    {
        var (_, panel) = OpenAurelia();
        Frame(panel, g => g.Typed["Id"] = "valtor-prime");
        Assert.Equal("valtor-prime", panel.Document.Find("valtor-prime")!.Id);
        Assert.Equal("valtor-prime", panel.Document.Find("orsa")!.Parent);
        Assert.Null(panel.Error);
        Frame(panel, g => g.Typed["Id"] = "titanus");                       // taken: refused
        Assert.NotNull(panel.Document.Find("valtor-prime"));
    }

    [Fact]
    public void ChangingTheKind_OfAPlanetToAStar_IsRefusedWithTheReason()
    {
        var (_, panel) = OpenAurelia();
        Frame(panel, g => g.DropdownChoice["Kind"] = 0);                    // Star
        Assert.Contains("a star with a parent", panel.Error);
    }

    [Fact]
    public void TheRings_CanBeEdited_WithAStripThatShowsThem()
    {
        var (editor, panel) = OpenAurelia();
        var valtor = panel.Document.Find("valtor")!;
        Assert.Equal(3, valtor.Rings.Count);
        var strip = Frame(panel, g => { g.CanvasClicks.Add("ringStrip.valtor"); g.Pointer = new Vector2(300, 20); });
        Assert.True(strip.OverlayShapes > 6);
        Frame(panel, g => g.NumberEdits["Thickness (opacity)"] = .2f);
        Assert.Single(panel.Document.Find("valtor")!.Rings, r => Math.Abs(r.Opacity - .2) < 1e-6);   // the selected band is now faint, the others are as they were

        Frame(panel, g => g.Click.Add("Add band"));
        Assert.Equal(4, panel.Document.Find("valtor")!.Rings.Count);
        Assert.Null(panel.Error);
        Frame(panel, g => g.Click.Add("Remove band"));
        Assert.Equal(3, panel.Document.Find("valtor")!.Rings.Count);
        editor.Undo.Undo();
        Assert.Equal(4, panel.Document.Find("valtor")!.Rings.Count);

        Frame(panel, g => g.NumberEdits["Inner edge (radii)"] = 1.5f);                              // the selected band (the new one) now starts inside an older one
        Assert.Contains("overlap", panel.Error ?? "");
        Assert.Contains(Frame(panel).Drawn, t => t.StartsWith("Bands can't overlap", StringComparison.Ordinal));
    }

    [Fact]
    public void APlanetWithoutRings_CanGetThem()
    {
        var (_, panel) = OpenAurelia("titanus");
        Assert.Empty(panel.Document.Find("titanus")!.Rings);
        Frame(panel, g => g.Click.Add("Add rings"));
        Assert.Single(panel.Document.Find("titanus")!.Rings);
        Assert.Null(panel.Error);
        Assert.Equal(1, panel.Document.Build().Bodies.Count(b => b.Kind == CelestialKind.Rings && b.Parent!.Id == "titanus"));
    }

    [Fact]
    public void TheLook_CanBeCustomisedAndReset()
    {
        var (_, panel) = OpenAurelia("kite");
        Frame(panel, g => g.Typed["Name"] = "Kite!");
        Assert.Equal("Kite!", panel.Document.Find("kite")!.Name);
        Frame(panel, g => g.Click.Add("Back to the default look"));
        Assert.Null(panel.Document.Find("kite")!.Look);
        Assert.Contains("Using the default look for its kind", Frame(panel).Drawn);
        Frame(panel, g => g.Click.Add("Customise the look"));
        Assert.NotNull(panel.Document.Find("kite")!.Look);
        Frame(panel, g => g.DropdownChoice["Surface"] = 5);                       // desert
        Assert.Equal("desert", panel.Document.Find("kite")!.Look!.Style);
        Frame(panel, g => g.NumberEdits["Feature size"] = 10);
        Assert.Equal(10, panel.Document.Find("kite")!.Look!.Scale);
    }

    [Fact]
    public void TheOrbit_CanChangeType_AndTheLapFollowsTheMass()
    {
        var (_, panel) = OpenAurelia("orsa");
        Frame(panel, g => g.NumberEdits["Distance (km)"] = 280000);
        var before = panel.Document.Build()["orsa"].Orbit!.PeriodDays;
        Assert.InRange(before, 13, 16);                                           // twice the distance: 2^1.5 = 2.83 times the lap
        Frame(panel, g => g.NumberEdits["Lap time (days)"] = 3);
        Assert.Equal(3, panel.Document.Build()["orsa"].Orbit!.PeriodDays, 6);     // an explicit lap overrides the mass
        Frame(panel, g => g.DropdownChoice["Moves"] = 2);                          // fixed
        Assert.Equal("fixed", panel.Document.Find("orsa")!.Orbit!.Type);
        Assert.Null(panel.Error);
    }

    [Fact]
    public void TheMassIsTypedInScientificNotation()
    {
        var (_, panel) = OpenAurelia();
        Frame(panel, g => g.Typed["Mass (kg)"] = "1.2e25");
        Assert.Equal(1.2e25, panel.Document.Find("valtor")!.MassKg);
        Frame(panel, g => g.Typed["Mass (kg)"] = "1.");                            // half-typed: waits
        Assert.Equal(1.0, panel.Document.Find("valtor")!.MassKg);
        Assert.Contains("Mass (kg)", Frame(panel).Drawn);
    }

    [Fact]
    public void NewUniverse_CreatesAValidFile_AndOpensIt()
    {
        var (_, panel) = Open();
        var path = panel.NewFile();
        Assert.Equal("Assets/Universe/New Universe.universe", path);
        Assert.True(File.Exists(Path.Combine(_root, path)));
        Assert.Equal(path, panel.Path);
        Assert.Null(panel.Error);
        Assert.False(panel.IsDirty);
        Assert.Equal("Assets/Universe/New Universe 2.universe", panel.NewFile());   // never overwrites
        var gui = Frame(panel);
        Assert.Contains(gui.CanvasButtons, b => b.Id == "body.planet");
    }

    [Fact]
    public void UseInThisScene_SetsTheCatalogue_AndUndoes()
    {
        var (editor, panel) = OpenAurelia();
        Frame(panel, g => g.Click.Add("Use in this scene"));
        Assert.Equal(Aurelia, editor.Scenes.Active.Universe.Catalogue);
        Assert.True(editor.Scenes.Active.Universe.UseUniverse);
        editor.Undo.Undo();
        Assert.Equal("", editor.Scenes.Active.Universe.Catalogue);
    }

    [Fact]
    public void RevertThrowsAwayEdits()
    {
        var (_, panel) = OpenAurelia();
        Frame(panel, g => g.NumberEdits["Radius (km)"] = 1234);
        Assert.True(panel.IsDirty);
        Frame(panel, g => g.Click.Add("Revert"));
        Assert.Equal(7200, panel.Document.Find("valtor")!.RadiusKm);
        Assert.False(panel.IsDirty);
    }

    [Fact]
    public void ACommentedFile_WarnsThatSavingDropsTheComments()
    {
        var (_, panel) = Open();
        panel.Load(Aurelia);                                                       // the sample has comments
        Assert.Contains(Frame(panel).Callouts, c => c.Text.Contains("without its comments"));
        panel.NewFile();
        Assert.DoesNotContain(Frame(panel).Callouts, c => c.Text.Contains("without its comments"));
    }

    [Fact]
    public void ABrokenFile_FailsToOpenWithItsReason()
    {
        File.WriteAllText(Path.Combine(_root, "Assets", "Universe", "Bad.universe"), "{ not json");
        var (_, panel) = Open();
        Assert.False(panel.Load("Assets/Universe/Bad.universe"));
        Assert.Contains("not valid JSON", panel.Error);
    }

    [Fact]
    public void ThePreview_UsesTheEditorsOwnUniverse()
    {
        var (_, panel) = OpenAurelia();
        Frame(panel);
        var scene = new Scene { Universe = new UniverseAnchorSettings { UseUniverse = true, Mode = UniverseAnchorMode.Space, Catalogue = UniverseSky.InMemory + "nothing", Focus = "valtor" } };
        Assert.Same(UniverseSky.Solar, UniverseSky.ModelFor(scene));              // an unknown in-memory name falls back
        var key = UniverseSky.InMemory + "test";
        UniverseSky.Register(key, UniverseDocument.Starter().Build());
        scene.Universe.Catalogue = key;
        Assert.Equal("Star", UniverseSky.ModelFor(scene).Star.Name);
        UniverseSky.Unregister(key);
        Assert.Throws<ArgumentException>(() => UniverseSky.Register("file.universe", UniverseDocument.Starter().Build()));
    }
}
