using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;
using Geewiz.Editor.Host.Extensions;

namespace Geewiz.Editor.Tests;

/// <summary>Terrain styles as files: the format, the editor's own four with a project's files replacing them by name, and the editor for rules and layers.</summary>
[Collection("Prefabs")]
public class TerrainStyleTests : IDisposable
{
    readonly TempDir _dir = new();
    readonly EditorContext _editor = new();

    public TerrainStyleTests()
    {
        new ExtensionHost(_editor).LoadBuiltin(typeof(SceneViewPanel).Assembly, "Geewiz Standard Panels");
        Root = ProjectSession.Create("Styles", _dir.Path, asArchive: false);
        _editor.Project.Session = ProjectSession.Open(Root, Path.Combine(_dir.Path, "cache"));
        TerrainStyleLibrary.Refresh();
    }

    string Root { get; }

    public void Dispose() { TerrainStyleLibrary.Refresh(); _dir.Dispose(); }

    void Write(string relative, string text)
    {
        var file = Path.Combine(Root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);
        TerrainStyleLibrary.Refresh();
    }

    // ---------------------------------------------------------------- the format

    static void AssertSame(TerrainSimulationSettings a, TerrainSimulationSettings b)
    {
        foreach (var p in typeof(TerrainSimulationSettings).GetProperties().Where(p => p.CanRead && p.GetIndexParameters().Length == 0 && p.Name is not ("Start" or "PinEdges")))
            Assert.Equal(p.GetValue(a), p.GetValue(b));
    }

    static void AssertSame(TerrainMaterialSet a, TerrainMaterialSet b)
    {
        Assert.Equal(a.Layers.Select(l => (l.Name, l.Color, l.Tiling, l.Texture)), b.Layers.Select(l => (l.Name, l.Color, l.Tiling, l.Texture)));
        Assert.Equal(a.Rules.Count, b.Rules.Count);
        for (var i = 0; i < a.Rules.Count; i++)
        {
            Assert.Equal((a.Rules[i].Name, a.Rules[i].Layer, a.Rules[i].Weight), (b.Rules[i].Name, b.Rules[i].Layer, b.Rules[i].Weight));
            Assert.Equal(a.Rules[i].Conditions, b.Rules[i].Conditions);
        }
    }

    [Fact]
    public void EveryBuiltInStyle_RoundTripsThroughItsFile()
    {
        Assert.Equal(["Hills", "Mountains", "Canyon desert", "Islands"], TerrainStyleFile.BuiltIn.Select(s => s.Name));
        foreach (var style in TerrainStyleFile.BuiltIn)
        {
            var read = TerrainStyleFile.Parse(style.ToText(), style.Name, out var problem)!;
            Assert.Null(problem);
            AssertSame(style.Settings, read.Settings);
            AssertSame(style.Materials, read.Materials);
        }
    }

    [Fact]
    public void AStyleFile_IsReadableText_AndLeavesOutWhatIsOnlyForARegion()
    {
        var settings = TerrainSimulationSettings.For(TerrainStyle.Islands, 4);
        settings.Start = [1, 2, 3];
        settings.PinEdges = true;
        var text = new TerrainStyleFile("x", settings, TerrainPresets.Materials(TerrainStyle.Islands)).ToText();
        Assert.Contains("\"style\": \"Islands\"", text);
        Assert.Contains("\"mask\": \"Slope\"", text);
        Assert.DoesNotContain("\"start\"", text);
        Assert.DoesNotContain("pinEdges", text);
    }

    [Fact]
    public void ARulesRunOnAParsedStyle_GiveTheSamePaint_AsTheOriginal()
    {
        var style = TerrainStyleFile.BuiltIn[2];
        var read = TerrainStyleFile.Parse(style.ToText(), "x", out _)!;
        var settings = read.Settings.Clone();
        settings.Resolution = 65;
        settings.Iterations = 4;
        var map = TerrainSimulator.Run(settings);
        var a = style.Materials.ToPaint(map, 32, 4);
        var b = read.Materials.ToPaint(map, 32, 4);
        Assert.Equal(a[0], b[0]);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("{ \"settings\": {}, \"materials\": { \"layers\": [], \"rules\": [] } }")]
    [InlineData("{ \"settings\": {}, \"materials\": { \"layers\": [ { \"name\": \"a\" } ], \"rules\": [ { \"name\": \"r\", \"layer\": 3 } ] } }")]
    public void AnythingElse_IsRefusedWithAReason(string text)
    {
        Assert.Null(TerrainStyleFile.Parse(text, "bad", out var problem));
        Assert.False(string.IsNullOrEmpty(problem));
    }

    [Fact]
    public void AFileMayLeaveSettingsOut_TheyTakeTheirDefaults()
    {
        var style = TerrainStyleFile.Parse("{ \"settings\": { \"style\": \"Mountains\", \"iterations\": 7 }, \"materials\": { \"layers\": [ { \"name\": \"Only\" } ], \"rules\": [] } }", "slim", out var problem)!;
        Assert.Null(problem);
        Assert.Equal((TerrainStyle.Mountains, 7), (style.Settings.Style, style.Settings.Iterations));
        Assert.Equal(new TerrainSimulationSettings().Talus, style.Settings.Talus);
        Assert.Equal("Only", style.Materials.Layers[0].Name);
    }

    // ---------------------------------------------------------------- editing the rules (plain data)

    static TerrainMaterialSet Set() => new()
    {
        Layers = [new TerrainLayer { Name = "A" }, new TerrainLayer { Name = "B" }, new TerrainLayer { Name = "C" }],
        Rules = [new("ra", 0, 1), new("rb", 1, 1), new("rc", 2, 1), new("rb2", 1, .5f)],
    };

    [Fact]
    public void RemovingALayer_DropsItsRules_AndMovesTheLaterOnesDown()
    {
        var set = Set();
        set.RemoveLayer(1);
        Assert.Equal(["A", "C"], set.Layers.Select(l => l.Name));
        Assert.Equal(["ra", "rc"], set.Rules.Select(r => r.Name));
        Assert.Equal([0, 1], set.Rules.Select(r => r.Layer));
        set.RemoveLayer(0);
        set.RemoveLayer(0);
        Assert.Single(set.Layers); // never the last one
    }

    [Fact]
    public void LayersStopAtSixteen_AndRulesCanBeMovedAndCopied()
    {
        var set = Set();
        while (set.AddLayer() >= 0) { }
        Assert.Equal(16, set.Layers.Count);
        set.MoveRule(0, 2);
        Assert.Equal(["rb", "rc", "ra", "rb2"], set.Rules.Select(r => r.Name));
        var copy = set.DuplicateRule(1);
        Assert.Equal(2, copy);
        Assert.Equal("rc copy", set.Rules[2].Name);
        set.Rules[2].Conditions.Add(new MaskRange(TerrainMask.Height, 0, 1));
        Assert.Empty(set.Rules[1].Conditions); // a copy shares nothing
        var index = set.AddRule(5);
        Assert.Equal(5, set.Rules[index].Layer);
        Assert.Single(set.Rules[index].Conditions);
    }

    [Fact]
    public void ACloneShareNothing()
    {
        var set = Set();
        var clone = set.Clone();
        clone.Layers[0].Name = "changed";
        clone.Rules[0].Conditions.Add(new MaskRange(TerrainMask.Slope, 0, 10));
        Assert.Equal("A", set.Layers[0].Name);
        Assert.Empty(set.Rules[0].Conditions);
    }

    [Fact]
    public void EveryMask_HasARangeAUnitAndADescription()
    {
        foreach (var mask in Enum.GetValues<TerrainMask>())
        {
            var (min, max) = TerrainMaskInfo.Range(mask);
            Assert.True(max > min);
            Assert.False(string.IsNullOrEmpty(TerrainMaskInfo.Describe(mask)));
        }
        Assert.Equal("°", TerrainMaskInfo.Unit(TerrainMask.Slope));
        Assert.Equal("", TerrainMaskInfo.Unit(TerrainMask.Height));
    }

    // ---------------------------------------------------------------- the library

    [Fact]
    public void AProjectsStyleFile_ReplacesABuiltInOfTheSameName_AndOthersAreAdded()
    {
        var mine = TerrainStyleFile.BuiltIn[1].Copy();
        mine.Settings.Iterations = 3;
        Write("Assets/Terrain Styles/mountains.terrainstyle", mine.ToText());
        Write("Assets/Elsewhere/Badlands.terrainstyle", TerrainStyleFile.BuiltIn[2].ToText());

        var all = TerrainStyleLibrary.All(_editor);
        Assert.Equal(["Hills", "mountains", "Canyon desert", "Islands", "Badlands"], all.Select(e => e.Name));
        Assert.True(all[0].IsBuiltIn);
        Assert.Equal("Assets/Terrain Styles/mountains.terrainstyle", all[1].File);
        Assert.Equal(3, all[1].Style.Settings.Iterations);
        Assert.Equal("Assets/Elsewhere/Badlands.terrainstyle", TerrainStyleLibrary.Find(_editor, "badlands")!.File);
    }

    [Fact]
    public void ABrokenFile_IsLeftOut()
    {
        Write("Assets/Terrain Styles/Broken.terrainstyle", "{ nope");
        Assert.DoesNotContain(TerrainStyleLibrary.All(_editor), e => e.Name == "Broken");
    }

    [Fact]
    public void SavingAStyle_WritesAFileInTheProject_AndSavingAgainReplacesIt_WhereverItIs()
    {
        var style = TerrainStyleFile.BuiltIn[0].Copy() with { Name = "My Hills" };
        var path = TerrainStyleLibrary.Save(_editor, style)!;
        Assert.Equal(Path.Combine(Root, "Assets", "Terrain Styles", "My Hills.terrainstyle"), path);
        Assert.Equal("My Hills", TerrainStyleLibrary.Find(_editor, "My Hills")!.Name);

        // The same style moved elsewhere in the project: saving goes to where it is now.
        var moved = Path.Combine(Root, "Assets", "Moved", "My Hills.terrainstyle");
        Directory.CreateDirectory(Path.GetDirectoryName(moved)!);
        File.Move(path, moved);
        TerrainStyleLibrary.Refresh();
        style.Settings.Iterations = 11;
        Assert.Equal(moved, TerrainStyleLibrary.Save(_editor, style));
        Assert.Equal(11, TerrainStyleLibrary.Find(_editor, "My Hills")!.Style.Settings.Iterations);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void NamesAreMadeSafeForAFile_AndEmptyOnesRefused()
    {
        Assert.EndsWith("a-b.terrainstyle", TerrainStyleLibrary.Save(_editor, TerrainStyleFile.BuiltIn[0] with { Name = "a/b".Replace('/', '-') })!);
        var path = TerrainStyleLibrary.Save(_editor, TerrainStyleFile.BuiltIn[0] with { Name = "x/y" });
        Assert.Equal("xy.terrainstyle", Path.GetFileName(path));
        Assert.Null(TerrainStyleLibrary.Save(_editor, TerrainStyleFile.BuiltIn[0] with { Name = "  " }));
    }

    [Fact]
    public void CopyToAssets_KeepsAnExistingFile()
    {
        var first = TerrainStyleLibrary.CopyToAssets(_editor, TerrainStyleFile.BuiltIn[3])!;
        File.WriteAllText(first, TerrainStyleFile.BuiltIn[3].Copy().Settings is var s && s is not null ? new TerrainStyleFile("Islands", new TerrainSimulationSettings { Iterations = 2 }, TerrainStyleFile.BuiltIn[3].Materials).ToText() : "");
        TerrainStyleLibrary.Refresh();
        Assert.Equal(first, TerrainStyleLibrary.CopyToAssets(_editor, TerrainStyleFile.BuiltIn[3]));
        Assert.Equal(2, TerrainStyleLibrary.Find(_editor, "Islands")!.Style.Settings.Iterations); // not overwritten
    }

    // ---------------------------------------------------------------- the Simulate section

    (Terrain Terrain, TerrainSimulationInspector.State State) Select()
    {
        var entity = _editor.Scenes.CreateEntity("Land", setup: e => e.Add(new Terrain { Resolution = 65, Size = new Vector3(64, 10, 64) }));
        var terrain = entity.Get<Terrain>()!;
        return (terrain, TerrainSimulationInspector.StateOf(terrain));
    }

    FakeGui Frame(Action<FakeGui>? setup = null)
    {
        var gui = new FakeGui { SectionsOpen = true };
        setup?.Invoke(gui);
        var panel = _editor.Panels.OpenPanels.FirstOrDefault(p => p.Descriptor.Id == "geewiz.inspector") ?? _editor.Panels.Open("geewiz.inspector");
        panel.OnGui(gui);
        return gui;
    }

    [Fact]
    public void TheStyleDropdown_ListsTheProjectsStyles_AndChoosingOneLoadsItKeepingTheSeed()
    {
        var mine = TerrainStyleFile.BuiltIn[2].Copy();
        mine.Settings.Iterations = 9;
        mine.Materials.Layers[0].Name = "Hardpan";
        Write("Assets/Terrain Styles/Salt Flats.terrainstyle", mine.ToText());
        var (_, state) = Select();
        Frame();
        state.Settings.Seed = 77;

        var gui = Frame();
        Assert.Equal(["Hills", "Mountains", "Canyon desert", "Islands", "Salt Flats  (project)"], gui.DropdownOptions["Style"]);
        Frame(g => g.DropdownChoice["Style"] = 4);
        Assert.Equal("Salt Flats", state.StyleName);
        Assert.Equal(TerrainStyle.CanyonDesert, state.Style);
        Assert.Equal((77, 9), (state.Settings.Seed, state.Settings.Iterations));
        Assert.Equal("Hardpan", state.Materials.Layers[0].Name);
        Assert.True(state.MaterialRevision > 0);
    }

    [Fact]
    public void PickingAStyle_ThenEditingIt_NeverChangesTheStyleItCameFrom()
    {
        var (_, state) = Select();
        Frame();
        Frame(g => g.DropdownChoice["Style"] = 1);
        state.Settings.Iterations = 1;
        state.Materials.Layers[0].Name = "edited";
        Assert.NotEqual(1, TerrainStyleFile.BuiltIn[1].Settings.Iterations);
        Assert.NotEqual("edited", TerrainStyleFile.BuiltIn[1].Materials.Layers[0].Name);
        Assert.NotEqual("edited", TerrainPresets.Materials(TerrainStyle.Mountains).Layers[0].Name);
    }

    [Fact]
    public void SaveStyle_WritesTheCurrentSettingsAndRules_UnderTheTypedName()
    {
        var (_, state) = Select();
        Frame();
        state.Settings.Iterations = 13;
        state.Materials.AddRule(1);
        Frame(g => g.Typed["Style name##styleName"] = "Rolling");
        Frame(g => g.Click.Add("Save Style"));
        var saved = TerrainStyleLibrary.Find(_editor, "Rolling")!;
        Assert.Equal("Assets/Terrain Styles/Rolling.terrainstyle", saved.File);
        Assert.Equal(13, saved.Style.Settings.Iterations);
        Assert.Equal(state.Materials.Rules.Count, saved.Style.Materials.Rules.Count);
        Assert.Equal("Rolling", state.StyleName);
    }

    [Fact]
    public void TheMaterialsEditor_ShowsEveryLayerAndRule_AndAddingOneIsAChange()
    {
        var (_, state) = Select();
        var gui = Frame();
        Assert.Contains("Layers (4)", gui.Drawn.Concat(gui.ItemIds.Select(i => i.Split('/').Last())).Select(s => s.Split("##")[0]));
        Assert.Contains(gui.ItemIds, i => i.EndsWith("Meadow · Grass##rule", StringComparison.Ordinal) || i.Contains(" · "));
        var rules = state.Materials.Rules.Count;
        var revision = state.MaterialRevision;

        Frame(g => g.RowClicks.Add("Rules (" + rules + ")/addRule"));
        Assert.Equal(rules + 1, state.Materials.Rules.Count);
        Assert.True(state.MaterialRevision > revision);
        var layers = state.Materials.Layers.Count;
        Frame(g => g.RowClicks.Add("Layers (" + layers + ")/addLayer"));
        Assert.Equal(layers + 1, state.Materials.Layers.Count);
    }

    [Fact]
    public void EditingARule_ChangesItsConditions_NamesAndLayer()
    {
        var (_, state) = Select();
        Frame();
        state.Materials = new TerrainMaterialSet
        {
            Layers = [new TerrainLayer { Name = "Grass" }, new TerrainLayer { Name = "Rock" }],
            Rules = [new("Cliffs", 1, 1, new MaskRange(TerrainMask.Slope, 30, 90, 5))],
        };
        var revision = state.MaterialRevision;

        Frame(g => { g.Typed["Name"] = "Crags"; g.DropdownChoice["Paints"] = 0; g.NumberEdits["Strength"] = 2; g.RangeDrags["Range"] = (40, 85); g.NumberEdits["Fade"] = 12; });
        var rule = state.Materials.Rules[0];
        Assert.Equal(("Crags", 0, 2f), (rule.Name, rule.Layer, rule.Weight));
        Assert.Equal(new MaskRange(TerrainMask.Slope, 40, 85, 12), rule.Conditions[0]);
        Assert.True(state.MaterialRevision > revision);

        Frame(g => g.DropdownChoice["Where"] = (int)TerrainMask.Height);
        var changed = state.Materials.Rules[0].Conditions[0];
        Assert.Equal(TerrainMask.Height, changed.Mask);
        Assert.True(changed.Max > changed.Min && changed.Max <= 1); // a fresh range that suits the new mask

        Frame(g => g.Click.Add("Add Condition"));
        Assert.Equal(2, state.Materials.Rules[0].Conditions.Count);
    }

    [Fact]
    public void RemovingRulesAndLayers_FromTheEditor_KeepsEverythingConsistent()
    {
        var (_, state) = Select();
        Frame();
        state.Materials = Set();
        Frame(g => g.RowClicks.Add("rb · B/remove"));
        Assert.Equal(["ra", "rc", "rb2"], state.Materials.Rules.Select(r => r.Name));
        Frame(g => g.RowClicks.Add("2. B/removeLayer"));
        Assert.Equal(["A", "C"], state.Materials.Layers.Select(l => l.Name));
        Assert.All(state.Materials.Rules, r => Assert.InRange(r.Layer, 0, 1));
    }

    [Fact]
    public void TheAdvancedSettings_ReachEveryErosionSetting()
    {
        var (_, state) = Select();
        var gui = Frame();
        foreach (var slider in new[] { "Bumps across", "Octaves", "Uplift", "Drainage power", "Hill creep", "Steepest slope (°)", "Crumble passes", "Channel head", "River size", "Base elevation (m)", "Sea temperature (°C)", "Cooling (°C/km)", "Rock bands", "Band hardness" })
            Assert.Contains(slider, gui.Sliders.Keys);
        Assert.Contains("Starting shape", gui.DropdownOptions.Keys);
        Frame(g => { g.NumberEdits["Base elevation (m)"] = 2500; g.NumberEdits["Channel head"] = 2; g.DropdownChoice["Starting shape"] = (int)TerrainStyle.Islands; });
        Assert.Equal(2500f, state.Settings.BaseElevation);
        Assert.Equal(.002f, state.Settings.ChannelHead, 5);
        Assert.Equal(TerrainStyle.Islands, state.Settings.Style);
    }

    [Fact]
    public void ChangingARule_ChangesWhatThePreviewShows()
    {
        var (_, state) = Select();
        Frame();
        state.Settings.Resolution = 65;
        state.Settings.Iterations = 3;
        state.Materials = new TerrainMaterialSet
        {
            Layers = [new TerrainLayer { Name = "Red", Color = new Vector4(1, 0, 0, 1) }, new TerrainLayer { Name = "Blue", Color = new Vector4(0, 0, 1, 1) }],
            Rules = [new("All", 0, 1, new MaskRange(TerrainMask.Height, 0, 1))],
        };
        TerrainSimulationInspector.Start(state);
        var until = DateTime.UtcNow.AddSeconds(30);
        while (state.Result is null && DateTime.UtcNow < until) { Thread.Sleep(20); Frame(); }
        Assert.NotNull(state.Result);
        Frame();
        var before = state.Preview!.Pixels.ToArray();

        state.Materials.Rules[0].Layer = 1;
        Frame(g => g.NumberEdits["Strength"] = 1.5f); // an edit through the editor bumps the revision
        Frame();
        Assert.NotEqual(before, state.Preview.Pixels);
    }

    // ---------------------------------------------------------------- the Built in folder

    [Fact]
    public void TheBuiltInStyles_AreInTheProjectPanelsBuiltInFolder_WithACopyToAssetsButton()
    {
        Assert.Contains(ProjectPanel.BuiltInStyles, ProjectPanel.BuiltIn + "Terrain Styles");
        var item = new BuiltInItem(BuiltInKind.TerrainStyle, "Islands");
        Assert.NotNull(item.Description);
        var gui = new FakeGui();
        item.OnInspectorGui(gui, _editor);
        Assert.Contains(gui.Drawn, d => d.StartsWith("Layers: "));
        Assert.Contains("Built-in terrain style", gui.Drawn);
        var click = new FakeGui();
        click.Click.Add("Copy to Assets to Edit");
        item.OnInspectorGui(click, _editor);
        Assert.NotNull(TerrainStyleLibrary.ProjectFiles(_editor).FirstOrDefault(e => e.Name == "Islands"));
    }
}
