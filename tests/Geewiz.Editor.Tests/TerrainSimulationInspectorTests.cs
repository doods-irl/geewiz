using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;

namespace Geewiz.Editor.Tests;

/// <summary>The Terrain Inspector's Simulate section: set up a run, watch it in the background, look at the maps, apply it as one undo step.</summary>
[Collection("Prefabs")]
public class TerrainSimulationInspectorTests
{
    static (Terrain Terrain, EditorContext Editor) Make()
    {
        var editor = new EditorContext();
        new Host.Extensions.ExtensionHost(editor).LoadBuiltin(typeof(SceneViewPanel).Assembly, "Standard");
        var entity = editor.Scenes.CreateEntity("Land", setup: e => e.Add(new Terrain { Resolution = 65, Size = new Vector3(64, 10, 64) }));
        return (entity.Get<Terrain>()!, editor);
    }

    static FakeGui Frame(EditorContext editor, Action<FakeGui>? setup = null)
    {
        var gui = new FakeGui { SectionsOpen = true };
        setup?.Invoke(gui);
        var panel = editor.Panels.OpenPanels.FirstOrDefault(p => p.Descriptor.Id == "geewiz.inspector") ?? editor.Panels.Open("geewiz.inspector");
        panel.OnGui(gui);
        return gui;
    }

    static void Quick(TerrainSimulationInspector.State state, TerrainStyle style = TerrainStyle.Hills)
    {
        state.Settings = TerrainSimulationSettings.For(style, 3);
        state.Settings.Resolution = 129;
        state.Settings.Iterations = 8;
        state.Materials = TerrainPresets.Materials(style);
        state.Style = style;
        state.Initialised = true;
    }

    static void WaitForResult(EditorContext editor, TerrainSimulationInspector.State state)
    {
        var until = DateTime.UtcNow.AddSeconds(30);
        while (state.Result is null && DateTime.UtcNow < until) { Thread.Sleep(20); Frame(editor); }
        Assert.NotNull(state.Result);
    }

    [Fact]
    public void RegionalAirIsOptInAndUndoesTogether()
    {
        var (terrain, editor) = Make();
        var env = editor.Scenes.Active.Environment;
        env.Sky = SkyMode.Gradient;
        env.Fog = FogMode.Exponential;
        env.AtmosphereFogScale = 17;
        TerrainSimulationInspector.StateOf(terrain).Settings.Province = new TerrainProvince();
        Frame(editor);
        Assert.Equal(FogMode.Exponential,env.Fog);
        Frame(editor,g => g.Click.Add("Use atmospheric distance"));
        Assert.Equal((SkyMode.Physical,FogMode.Atmosphere),(env.Sky,env.Fog));
        Assert.InRange(env.AtmosphereFogScale,1,6);
        editor.Undo.Undo();
        Assert.Equal((SkyMode.Gradient,FogMode.Exponential),(env.Sky,env.Fog));
        Assert.Equal(17,env.AtmosphereFogScale);
    }

    [Fact]
    public void Section_OffersStyles_AndTheControlsThatShapeTheRun()
    {
        var (terrain, editor) = Make();
        var gui = Frame(editor);
        Assert.Equal(["Hills", "Mountains", "Canyon desert", "Islands"], gui.DropdownOptions["Style"]);
        Assert.Contains("Simulate", gui.Drawn);
        foreach (var slider in new[] { "Size (m)", "Height (m)", "Erosion rounds", "River cutting", "Rain", "Wind direction", "Sea level" })
            Assert.Contains(slider, gui.Sliders.Keys);
        Assert.Contains("Seed", gui.Drawn);
        Assert.Null(TerrainSimulationInspector.StateOf(terrain).Result); // nothing runs until asked
    }

    [Fact]
    public void TheInspector_SaysWhereTheGroundIsSaved()
    {
        var (terrain, editor) = Make();
        Assert.Contains("Saved inside the scene file", Frame(editor).Drawn);
        terrain.Resolution = 1025;
        var drawn = Frame(editor).Drawn;
        Assert.Contains(drawn, d => d.StartsWith("Saved as tiles in "));
        Assert.Contains("Resolution: 1,025 points a side", drawn);   // not one of the three presets
    }

    [Fact]
    public void ChoosingAStyle_LoadsItsSettingsAndRules_KeepingTheSeed()
    {
        var (terrain, editor) = Make();
        var state = TerrainSimulationInspector.StateOf(terrain);
        Frame(editor);
        state.Settings.Seed = 42;
        Frame(editor, g => g.DropdownChoice["Style"] = (int)TerrainStyle.CanyonDesert);
        Assert.Equal(TerrainStyle.CanyonDesert, state.Style);
        Assert.Equal(42, state.Settings.Seed);
        Assert.True(state.Settings.StrataBands > 0);
        Assert.Contains(state.Materials.Layers, l => l.Name == "Red Rock");
    }

    [Fact]
    public void Simulate_RunsOnABackgroundJob_ThenApplyReshapesTheGround_AsOneUndoStep()
    {
        var (terrain, editor) = Make();
        var state = TerrainSimulationInspector.StateOf(terrain);
        Quick(state, TerrainStyle.Mountains);
        var undoBefore = editor.Undo.UndoEntries.Count;

        Frame(editor, g => g.Click.Add("Simulate"));
        Assert.NotNull(state.Job);                                   // started, not waited for
        WaitForResult(editor, state);
        Assert.Equal(129, state.Result!.Resolution);
        Assert.Equal(65, terrain.Resolution);                        // nothing changes until Apply
        Assert.Equal(undoBefore, editor.Undo.UndoEntries.Count);

        var gui = Frame(editor);
        Assert.Contains("Show", gui.DropdownOptions.Keys);
        Assert.Contains("##simPreview", gui.Canvases);

        Frame(editor, g => g.Click.Add("Apply"));
        Assert.Equal(129, terrain.Resolution);
        Assert.Equal(state.Settings.Size, terrain.Size);
        Assert.Equal("Alpine Grass", terrain.Layers[0].Name);
        Assert.True(terrain.Coverage().Count(c => c > .02f) >= 2, "the paint follows the land");
        Assert.Equal(undoBefore + 1, editor.Undo.UndoEntries.Count);
        Assert.True(editor.Scenes.HasUnsavedChanges);

        editor.Undo.Undo();
        Assert.Equal(65, terrain.Resolution);
        Assert.Equal(new Vector3(64, 10, 64), terrain.Size);
        Assert.Equal("Grass", terrain.Layers[0].Name);   // the layers come back too
    }

    [Fact]
    public void PaintOff_KeepsTheExistingPaint()
    {
        var (terrain, editor) = Make();
        var state = TerrainSimulationInspector.StateOf(terrain);
        Quick(state);
        state.Paint = false;
        TerrainSimulationInspector.Start(state);
        WaitForResult(editor, state);
        TerrainSimulationInspector.Apply(editor, terrain, state);
        Assert.Equal(129, terrain.Resolution);
        var coverage = terrain.Coverage();
        Assert.True(coverage[0] > .99f, "all the first layer, as before");
    }

    [Fact]
    public void Cancel_StopsTheRun_AndChangesNothing()
    {
        var (terrain, editor) = Make();
        var state = TerrainSimulationInspector.StateOf(terrain);
        Quick(state);
        state.Settings.Resolution = 513;
        state.Settings.Iterations = 60;
        Frame(editor, g => g.Click.Add("Simulate"));
        var job = state.Job!;
        var gui = Frame(editor, g => g.Click.Add("Cancel"));
        Assert.Contains(gui.Drawn, d => d.Contains('%'));            // progress was shown while it ran
        var until = DateTime.UtcNow.AddSeconds(30);
        while (!job.IsDone && DateTime.UtcNow < until) Thread.Sleep(20);
        Assert.True(job.IsCanceled);
        Frame(editor);
        Assert.Null(state.Job);
        Assert.Null(state.Result);
        Assert.Equal(65, terrain.Resolution);
    }

    [Fact]
    public void EachTerrain_KeepsItsOwnRun()
    {
        var (a, editor) = Make();
        var b = new Terrain();
        Assert.NotSame(TerrainSimulationInspector.StateOf(a), TerrainSimulationInspector.StateOf(b));
        Assert.Same(TerrainSimulationInspector.StateOf(a), TerrainSimulationInspector.StateOf(a));
    }

    [Theory]
    [InlineData(SimulationView.Result)]
    [InlineData(SimulationView.Height)]
    [InlineData(SimulationView.Rivers)]
    [InlineData(SimulationView.Wetness)]
    [InlineData(SimulationView.Sediment)]
    [InlineData(SimulationView.Slope)]
    [InlineData(SimulationView.Soil)]
    [InlineData(SimulationView.Moisture)]
    [InlineData(SimulationView.Temperature)]
    public void EveryPreview_DrawsAPictureWithDetailInIt(SimulationView view)
    {
        var settings = TerrainSimulationSettings.For(TerrainStyle.Islands, 2);
        settings.Resolution = 129;
        var map = TerrainSimulator.Run(settings);
        var pixels = TerrainSimulationInspector.Pixels(map, TerrainPresets.Materials(TerrainStyle.Islands), view, 64);
        Assert.Equal(64 * 64 * 4, pixels.Length);
        Assert.All(Enumerable.Range(0, 64 * 64), i => Assert.Equal(255, pixels[i * 4 + 3]));
        var colours = Enumerable.Range(0, 64 * 64).Select(i => (pixels[i * 4], pixels[i * 4 + 1], pixels[i * 4 + 2])).Distinct().Count();
        Assert.True(colours > 20, $"{view} shows {colours} colours");
    }

    [Fact]
    public void ApplySimulation_KeepsAMapBiggerThanTheOldLimit_AndItsPaint()
    {
        var settings = TerrainSimulationSettings.For(TerrainStyle.Hills, 1);
        settings.Resolution = 600;
        settings.Iterations = 2;
        var map = TerrainSimulator.Run(settings);
        var terrain = new Terrain();
        terrain.ApplySimulation(map, TerrainPresets.Materials(TerrainStyle.Hills));
        Assert.Equal(600, terrain.Resolution);
        Assert.Equal(599, terrain.SplatResolution);
        Assert.True(terrain.UsesFiles);                      // too big for the scene file: saved as tiles
        // The same place has the same height.
        var expected = map.Height.Data[300 * 600 + 300] * map.Size.Y;
        Assert.Equal(expected, terrain.HeightAtGrid(300, 300), 1);
        Assert.Equal(["Grass", "Rock", "Sand", "Mud"], terrain.Layers.Select(l => l.Name));
    }

    // ---------------------------------------------------------------- large maps

    static void WaitUntil(EditorContext editor, Func<bool> done, int seconds = 60)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (!done() && DateTime.UtcNow < until) { Thread.Sleep(20); Frame(editor); }
        Assert.True(done());
    }

    [Fact]
    public void FinalDetail_OffersBiggerSizes_AndTheDetailControlsAppearWithOne()
    {
        var (terrain, editor) = Make();
        var state = TerrainSimulationInspector.StateOf(terrain);
        Quick(state);
        var gui = Frame(editor);
        Assert.Equal(["Same as the simulation", "1025", "2049", "4097 (very large)"], gui.DropdownOptions["Final detail"]);
        Assert.DoesNotContain("Fine detail", gui.Sliders.Keys);

        var chosen = Frame(editor, g => g.DropdownChoice["Final detail"] = 1);
        Assert.Equal(1, state.Output);
        var after = Frame(editor);
        Assert.Contains("Fine detail", after.Sliders.Keys);
        Assert.Contains("River bed (m)", after.Sliders.Keys);
    }

    [Fact]
    public void ApplyingWithABiggerFinalDetail_BuildsTheFineTerrainInTheBackground_AsOneUndoStep()
    {
        var (terrain, editor) = Make();
        var state = TerrainSimulationInspector.StateOf(terrain);
        Quick(state, TerrainStyle.Mountains);
        state.Output = 1; // 1025 from a 129 simulation
        Frame(editor, g => g.Click.Add("Simulate"));
        WaitForResult(editor, state);
        var undoBefore = editor.Undo.UndoEntries.Count;

        Frame(editor, g => g.Click.Add("Apply"));
        Assert.NotNull(state.DetailJob);                            // started, not waited for
        Assert.Equal(65, terrain.Resolution);                       // nothing changes until it is built
        WaitUntil(editor, () => terrain.Resolution == 1025);
        Assert.Equal(state.Settings.Size, terrain.Size);
        Assert.Equal("Alpine Grass", terrain.Layers[0].Name);
        Assert.True(terrain.Coverage().Count(c => c > .02f) >= 2);
        Assert.Equal(undoBefore + 1, editor.Undo.UndoEntries.Count);

        editor.Undo.Undo();
        Assert.Equal(65, terrain.Resolution);
        editor.Undo.Redo();
        Assert.Equal(1025, terrain.Resolution);
    }

    [Fact]
    public void ReworkingARegion_RunsInTheBackground_ChangesOnlyThatSquare_AndUndoes()
    {
        var (terrain, editor) = Make();
        var state = TerrainSimulationInspector.StateOf(terrain);
        Quick(state, TerrainStyle.Mountains);
        Frame(editor, g => g.Click.Add("Simulate"));
        WaitForResult(editor, state);
        Frame(editor, g => g.Click.Add("Apply"));
        var n = terrain.Resolution;
        var before = terrain.Data.AllHeights();
        var undoBefore = editor.Undo.UndoEntries.Count;

        var gui = Frame(editor);
        Assert.Contains("Region size (m)", gui.Sliders.Keys);
        Assert.Contains("##regionMap", gui.Canvases);
        state.RegionX = .3f;
        state.RegionZ = .6f;
        state.RegionMetres = terrain.Size.X * .3f;
        Frame(editor, g => g.Click.Add("Rework Region"));
        Assert.NotNull(state.RegionJob);
        WaitUntil(editor, () => editor.Undo.UndoEntries.Count == undoBefore + 1);

        var after = terrain.Data.AllHeights();
        Assert.NotEqual(before, after);
        var changed = Enumerable.Range(0, after.Length).Where(i => after[i] != before[i]).ToList();
        Assert.All(changed, i => Assert.True(i % n < n * .75f && i / n > n * .25f, "the change stays near the chosen square"));

        editor.Undo.Undo();
        Assert.Equal(before, terrain.Data.AllHeights());
    }

    [Fact]
    public void EditingTheRules_WhileTheFineTerrainBuilds_DoesNotDisturbIt()
    {
        var (terrain, editor) = Make();
        var state = TerrainSimulationInspector.StateOf(terrain);
        Quick(state, TerrainStyle.Mountains);
        state.Output = 1;
        Frame(editor, g => g.Click.Add("Simulate"));
        WaitForResult(editor, state);
        Frame(editor, g => g.Click.Add("Apply"));
        var until = DateTime.UtcNow.AddSeconds(60);
        while (terrain.Resolution != 1025 && DateTime.UtcNow < until)
        {
            // what the editor does every frame while a rule is open (and then some): touch the lists the job reads
            foreach (var rule in state.Materials.Rules) for (var c = 0; c < rule.Conditions.Count; c++) rule.Conditions[c] = rule.Conditions[c];
            Frame(editor);
        }
        Assert.Equal(1025, terrain.Resolution);
    }
}
