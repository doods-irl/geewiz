using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;

namespace Geewiz.Editor.Tests;

/// <summary>The Terrain Inspector's Erode Over Time section: run it in the background, get new ground and rivers as one undo step.</summary>
[Collection("Prefabs")]
public class TerrainErosionInspectorTests
{
    static (Terrain Terrain, EditorContext Editor) Make()
    {
        var editor = new EditorContext();
        new Host.Extensions.ExtensionHost(editor).LoadBuiltin(typeof(SceneViewPanel).Assembly, "Standard");
        var entity = editor.Scenes.CreateEntity("Land", setup: e => e.Add(new Terrain { Resolution = 129, Size = new Vector3(1200, 120, 1200) }));
        var terrain = entity.Get<Terrain>()!;
        var noise = new NoiseSource(4);
        for (var z = 0; z < 129; z++)
            for (var x = 0; x < 129; x++) terrain.SetHeightAtGrid(x, z, 20 + (128 - z) * .45f + noise.Fbm(x / 30f, z / 30f, 0, 5) * 15);
        terrain.Refresh();
        editor.Selection.Select((object)entity);
        return (terrain, editor);
    }

    static FakeGui Frame(EditorContext editor, Action<FakeGui>? setup = null)
    {
        var gui = new FakeGui { SectionsOpen = true };
        setup?.Invoke(gui);
        var panel = editor.Panels.OpenPanels.FirstOrDefault(p => p.Descriptor.Id == "geewiz.inspector") ?? editor.Panels.Open("geewiz.inspector");
        panel.OnGui(gui);
        return gui;
    }

    static void Wait(EditorContext editor, TerrainErosionInspector.State state)
    {
        var until = DateTime.UtcNow.AddSeconds(60);
        while (state.Job is not null && DateTime.UtcNow < until) { Thread.Sleep(20); Frame(editor); }
        Assert.Null(state.Job);
    }

    static float[] Heights(Terrain terrain) => terrain.HeightsInMetres();

    static int Rivers(EditorContext editor) => editor.Scenes.Active.All().Count(e => e.Get<River>() is not null);

    [Fact]
    public void Run_ChangesTheGroundAndMakesRivers_AsOneUndoStep()
    {
        var (terrain, editor) = Make();
        var state = TerrainErosionInspector.StateOf(terrain);
        state.Settings.Years = 5000;
        var before = Heights(terrain);
        var undoBefore = editor.Undo.UndoEntries.Count;

        var gui = Frame(editor);
        Assert.Contains("Years", gui.Sliders.Keys);
        Frame(editor, g => g.Click.Add("Erode Over Time"));
        Assert.NotNull(state.Job);
        Wait(editor, state);

        Assert.NotEqual(before, Heights(terrain));
        Assert.True(Rivers(editor) > 0, state.Report);
        Assert.Equal(undoBefore + 1, editor.Undo.UndoEntries.Count);
        Assert.Same(terrain.Entity, editor.Selection.Objects[0]);

        // Run again: the old rivers are replaced, not piled up.
        Frame(editor, g => g.Click.Add("Erode Over Time"));
        Wait(editor, state);
        Assert.Single(editor.Scenes.Active.All(), e => e.Name == TerrainErosionInspector.RiversName);

        editor.Undo.Undo();
        editor.Undo.Undo();
        Assert.Equal(before, Heights(terrain));
        Assert.Equal(0, Rivers(editor));
        editor.Undo.Redo();
        Assert.True(Rivers(editor) > 0);
        Assert.NotEqual(before, Heights(terrain));
    }

    [Fact]
    public void Cancel_ChangesNothing()
    {
        var (terrain, editor) = Make();
        var state = TerrainErosionInspector.StateOf(terrain);
        state.Settings.Years = 100_000;
        var before = Heights(terrain);
        Frame(editor, g => g.Click.Add("Erode Over Time"));
        Frame(editor, g => g.Click.Add("Cancel"));
        Wait(editor, state);
        Assert.Equal(before, Heights(terrain));
        Assert.Equal(0, Rivers(editor));
    }
}
