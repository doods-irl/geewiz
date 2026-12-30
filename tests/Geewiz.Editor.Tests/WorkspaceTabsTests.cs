using System.Numerics;
using Geewiz.Editor.Host;
using Geewiz.Editor.Host.Layout;
using Geewiz.Editor.Host.Panels;

namespace Geewiz.Editor.Tests;

/// <summary>The workspace tabs along the top of the editor: their order, which shows, and panels that live in a tab instead of the docked layout.</summary>
public class WorkspaceTabsTests
{
    [Fact]
    public void TheTabs_AreInTheOrderAWorldIsSetUp_AndTheEditorOpensOnTheClassicSceneTab()
    {
        var tabs = new WorkspaceTabs();
        Assert.Equal(["scenes", "universe", "environment", "terrain", "water", "scene"], tabs.Tabs.Select(t => t.Id).ToArray());
        Assert.Equal(["scenes", "universe", "environment", "terrain", "scene"], tabs.Visible.Select(t => t.Id).ToArray());   // Water waits for content; Terrain is where land is made
        Assert.Equal(WorkspaceTabs.SceneId, tabs.SelectedId);
        Assert.True(tabs.ClassicShowing);
        Assert.Equal("geewiz.sceneFlow", tabs.Tabs[0].PanelId);
        Assert.Single(tabs.Tabs, t => t.IsClassic);
    }

    [Fact]
    public void SelectingATab_ShowsIt_ReportsTheChangeOnce_AndRefusesAnUnknownTab()
    {
        var tabs = new WorkspaceTabs();
        var changes = 0;
        tabs.Changed += () => changes++;
        Assert.True(tabs.Select("universe"));
        Assert.Equal("universe", tabs.Selected.Id);
        Assert.False(tabs.ClassicShowing);
        Assert.True(tabs.Select("universe"));
        Assert.Equal(1, changes);
        Assert.False(tabs.Select("nope"));
        Assert.Equal("universe", tabs.SelectedId);
    }

    [Fact]
    public void Playing_ReturnsToTheSceneTab_WhereTheGameIsDrawn_AndStoppingLeavesItThere()
    {
        var tabs = new WorkspaceTabs();
        tabs.Select("scenes");
        tabs.PlayStateChanged(playing: false);
        Assert.Equal("scenes", tabs.SelectedId);
        tabs.PlayStateChanged(playing: true);
        Assert.Equal(WorkspaceTabs.SceneId, tabs.SelectedId);
        tabs.PlayStateChanged(playing: false);
        Assert.Equal(WorkspaceTabs.SceneId, tabs.SelectedId);
    }

    [Fact]
    public void ATabsPanel_IsOpenedOnce_AndNoLongerBelongsToTheDockedLayout()
    {
        var editor = new EditorContext();
        new Geewiz.Editor.Host.Extensions.ExtensionHost(editor).LoadBuiltin(typeof(Geewiz.Editor.Builtins.SceneViewPanel).Assembly, "Standard");
        var panels = editor.Panels;
        Assert.False(panels.IsOpen("geewiz.sceneFlow"));

        var hosted = panels.Host("geewiz.sceneFlow");
        Assert.NotNull(hosted);
        Assert.True(panels.IsHosted(hosted!));
        Assert.Same(hosted, panels.Host("geewiz.sceneFlow"));                                 // the same panel, not another
        Assert.Single(panels.OpenPanels, p => p.Descriptor.Id == "geewiz.sceneFlow");
        Assert.Null(panels.Host("no.such.panel"));

        panels.Close(hosted);
        Assert.False(panels.IsHosted(hosted));

        // A panel restored with the workspace is taken into its tab, not drawn in the dock.
        var restored = panels.Open("geewiz.environment");
        Assert.False(panels.IsHosted(restored));
        panels.AdoptIfOpen("geewiz.environment");
        Assert.True(panels.IsHosted(restored));
    }

    [Fact]
    public void EachTab_HasALayoutForItsJob_AndOwnsItsMainPanel()
    {
        var tabs = new WorkspaceTabs();
        var byId = tabs.Tabs.ToDictionary(t => t.Id);
        Assert.Empty(byId["scene"].Regions);
        Assert.Contains(byId["scenes"].Regions, r => r is { PanelId: "geewiz.inspector", Side: RegionSide.Right, Borrowed: true });
        Assert.Equal(["geewiz.pick.water", "geewiz.scene"], byId["water"].Regions.Select(r => r.PanelId).ToArray());    // its settings are on its own pages
        Assert.Contains(byId["environment"].Regions, r => r is { PanelId: "geewiz.scene", Side: RegionSide.Fill, Borrowed: true });
        Assert.Equal("geewiz.environment", byId["environment"].PanelId);          // the tab is about its own panel, not the view it borrows
        Assert.Equal("universe", tabs.Owning("geewiz.universeeditor")!.Id);
        Assert.Equal("environment", tabs.Owning("geewiz.environment")!.Id);
        Assert.Null(tabs.Owning("geewiz.inspector"));                             // borrowed, so it still belongs to the classic layout
        Assert.Null(tabs.Owning("geewiz.scene"));
    }

    [Fact]
    public void Regions_FillTheSpace_SidesFirst_AndShrinkWhenTheWindowIsNarrow()
    {
        WorkspaceRegion[] regions = [new("a", RegionSide.Left, 400), new("b", RegionSide.Fill), new("c", RegionSide.Right, 300)];
        var placed = WorkspaceTabs.Arrange(new Vector2(10, 20), new Vector2(1600, 900), regions).ToDictionary(p => p.Region.PanelId);
        Assert.Equal((new Vector2(10, 20), new Vector2(400, 900)), (placed["a"].Position, placed["a"].Size));
        Assert.Equal((new Vector2(1310, 20), new Vector2(300, 900)), (placed["c"].Position, placed["c"].Size));
        Assert.Equal((new Vector2(410, 20), new Vector2(900, 900)), (placed["b"].Position, placed["b"].Size));

        var narrow = WorkspaceTabs.Arrange(Vector2.Zero, new Vector2(800, 600), regions).ToDictionary(p => p.Region.PanelId);
        Assert.True(narrow["b"].Size.X >= 800 * WorkspaceTabs.MinimumFill - 2, $"{narrow["b"].Size.X}");
        Assert.Equal(800, narrow["a"].Size.X + narrow["b"].Size.X + narrow["c"].Size.X);
        Assert.True(narrow["a"].Size.X > narrow["c"].Size.X);                     // in the same proportion as before
    }

    [Fact]
    public void AskingForAPanelThatLivesInATab_ShowsThatTab_WhetherFromTheMenuOrCode()
    {
        var editor = new EditorContext();
        new Geewiz.Editor.Host.Extensions.ExtensionHost(editor).LoadBuiltin(typeof(Geewiz.Editor.Builtins.SceneViewPanel).Assembly, "Standard");
        var tabs = new WorkspaceTabs();
        editor.Panels.ShowInTab = id => tabs.Owning(id) is { } owner && tabs.Select(owner.Id);

        var universe = editor.Panels.Open("geewiz.universeeditor");              // as opening a .universe file does
        Assert.Equal("universe", tabs.SelectedId);
        Assert.True(editor.Panels.IsHosted(universe));

        tabs.Select(WorkspaceTabs.SceneId);
        editor.Commands.Find(Geewiz.Editor.Host.Panels.PanelManager.ToggleCommandId("geewiz.environment"))!.Execute();
        Assert.Equal("environment", tabs.SelectedId);

        var inspector = editor.Panels.Borrow("geewiz.inspector")!;                // borrowed panels stay in the classic layout
        Assert.False(editor.Panels.IsHosted(inspector));
        Assert.Same(inspector, editor.Panels.Borrow("geewiz.inspector"));
        Assert.Null(editor.Panels.Borrow("no.such.panel"));
    }

    static Entity Put(Scene scene, string name, Component component)
    {
        var entity = new Entity { Name = name };
        entity.Add(component);
        scene.Attach(entity, null);
        return entity;
    }

    [Fact]
    public void ContentTabs_ComeAndGoWithWhatTheSceneHas()
    {
        var tabs = new WorkspaceTabs();
        var scene = new Scene();
        tabs.SceneIs(scene);
        Assert.False(tabs.IsVisible("water"));
        Assert.Equal(["scenes", "universe", "environment", "terrain", "scene"], tabs.Visible.Select(t => t.Id).ToArray());
        var same = tabs.Visible;
        tabs.SceneIs(scene);
        Assert.Same(same, tabs.Visible);                          // nothing changed: no new list every frame

        var lake = Put(scene, "Lake", new WaterBody());
        tabs.SceneIs(scene);
        Assert.True(tabs.IsVisible("water"));

        tabs.Select("water");
        scene.Detach(lake);
        tabs.SceneIs(scene);
        Assert.False(tabs.IsVisible("water"));
        Assert.Equal(WorkspaceTabs.SceneId, tabs.SelectedId);     // the tab that was showing no longer applies
    }

    [Fact]
    public void ThePicker_ListsOnlyItsKind_AndShowingOneSelectsIt()
    {
        var editor = new EditorContext();
        new Geewiz.Editor.Host.Extensions.ExtensionHost(editor).LoadBuiltin(typeof(Geewiz.Editor.Builtins.SceneViewPanel).Assembly, "Standard");
        var scene = editor.Scenes.Active;
        var land = Put(scene, "Land", new Terrain());
        var sea = Put(scene, "Sea", new Water());
        var lake = Put(scene, "Lake", new WaterBody());

        var waters = Assert.IsType<Geewiz.Editor.Builtins.WaterPickerPanel>(editor.Panels.Host("geewiz.pick.water"));
        Assert.Equal([sea, lake], waters.Items(scene));
        waters.Show(lake);
        Assert.Same(lake, editor.Selection.Active);
        Assert.Same(lake, waters.Current(waters.Items(scene)));
        Assert.NotNull(land);
    }

    [Fact]
    public void Water_HasAPageForEachPartOfItsSettings_ByItsKind()
    {
        var editor = new EditorContext();
        new Geewiz.Editor.Host.Extensions.ExtensionHost(editor).LoadBuiltin(typeof(Geewiz.Editor.Builtins.SceneViewPanel).Assembly, "Standard");
        var scene = editor.Scenes.Active;
        var sea = Put(scene, "Sea", new Water());
        var lake = Put(scene, "Lake", new WaterBody());
        var river = Put(scene, "River", new River());
        river.Add(new Spline());
        var panel = editor.Panels.Host("geewiz.pick.water")!;
        FakeGui Draw(string? page = null)
        {
            var gui = new FakeGui();
            if (page is not null) gui.Pages["Water"] = page;
            panel.OnGui(gui);
            return gui;
        }
        string[] Pages(FakeGui gui) => [.. gui.Navs["Water"].Select(p => p.Label)];

        Assert.Equal(["Shape", "Waves", "Look", "Depth", "Wakes", "Place"], Pages(Draw()));
        Assert.Same(sea, editor.Selection.Active);
        var waves = Draw("Waves");
        Assert.Contains("Wave Height", waves.Drawn);
        Assert.DoesNotContain("Clarity", waves.Drawn);              // that is Look's
        Assert.DoesNotContain("Quality", waves.Drawn);              // and that is Shape's
        Assert.Contains("Quality", Draw("Shape").Drawn);

        editor.Selection.Select((object)lake);
        Assert.Equal(["Shape", "Terrain", "Waves", "Look", "Wakes", "Place"], Pages(Draw("Look")));
        editor.Selection.Select((object)river);                     // the page stays when the next one has it too
        var look = Draw();
        Assert.Equal(["Shape", "Channel and floodplain", "Look", "Fit to the land", "River authoring", "Place"], Pages(look));
        Assert.Contains("Floating Leaves", look.Drawn);
        Assert.Contains("Carve Channel", Draw("Fit to the land").Drawn);
        Assert.Contains("Path", Draw("Place").Drawn);
        foreach (var water in new[] { sea, lake, river })           // every page of every kind has something on it
        {
            editor.Selection.Select((object)water);
            foreach (var page in Pages(Draw())) Assert.True(Draw(page).ItemIds.Count > 1, $"{water.Name}: {page}");
        }
    }

    [Fact]
    public void Framing_SeesTheWholeOfATerrain_NotAPointInIt()
    {
        var scene = new Scene();
        var land = Put(scene, "Land", new Terrain { Size = new Vector3(1000, 200, 800) });
        var bounds = Geewiz.Editor.Builtins.SceneRenderer.WorldBounds(land);
        Assert.Equal(new Vector3(1000, 200, 800), bounds.Size);
    }

    [Fact]
    public void AScene_CanTurnTabsOffAndOn_SavedWithIt_AndOnlyWhatDiffersFromAutomatic()
    {
        var tabs = new WorkspaceTabs();
        var scene = new Scene();
        tabs.SceneIs(scene);

        scene.EditorTabs = tabs.ChoicesWith(scene, "universe", false);
        scene.EditorTabs = tabs.ChoicesWith(scene, "water", true);            // shown although there is no water
        tabs.SceneIs(scene);
        Assert.Equal(["scenes", "environment", "terrain", "water", "scene"], tabs.Visible.Select(t => t.Id).ToArray());

        var loaded = SceneFile.Deserialize(SceneFile.Serialize(scene));
        Assert.Equal(scene.EditorTabs, loaded.EditorTabs);

        scene.EditorTabs = tabs.ChoicesWith(scene, "universe", true);         // back to what it does anyway: not recorded
        scene.EditorTabs = tabs.ChoicesWith(scene, "water", false);
        Assert.Null(scene.EditorTabs);
        Assert.DoesNotContain("editorTabs", SceneFile.Serialize(scene), StringComparison.OrdinalIgnoreCase);

        Assert.Null(tabs.ChoicesWith(scene, WorkspaceTabs.SceneId, false));   // there has to be somewhere to be
        scene.EditorTabs = new() { [WorkspaceTabs.SceneId] = false };
        tabs.SceneIs(scene);
        Assert.True(tabs.IsVisible(WorkspaceTabs.SceneId));
    }

    [Fact]
    public void ChoosingTabs_IsUndoable_MarksTheSceneChanged_AndLeavesAHiddenTab()
    {
        var editor = new EditorContext();
        var tabs = new WorkspaceTabs();
        var choices = new TabChoices(editor, tabs);
        tabs.SceneIs(editor.Scenes.Active);
        tabs.Select("universe");

        choices.Toggle("universe");
        Assert.False(tabs.IsVisible("universe"));
        Assert.Equal(WorkspaceTabs.SceneId, tabs.SelectedId);                 // the tab showing was turned off
        Assert.True(editor.Scenes.HasUnsavedChanges);
        Assert.True(choices.AnyChosen);
        Assert.Contains(choices.Items, i => i is { Tab.Id: "universe", Shown: false, Chosen: true });
        Assert.DoesNotContain(choices.Items, i => i.Tab.Id == WorkspaceTabs.SceneId);

        editor.Undo.Undo();
        Assert.True(tabs.IsVisible("universe"));
        editor.Undo.Redo();
        Assert.False(tabs.IsVisible("universe"));
        choices.Reset();
        Assert.True(tabs.IsVisible("universe"));
        Assert.False(choices.AnyChosen);
    }

    [Fact]
    public void APanelWhoseTabIsHidden_OpensInTheDockedLayoutInstead()
    {
        var editor = new EditorContext();
        new Geewiz.Editor.Host.Extensions.ExtensionHost(editor).LoadBuiltin(typeof(Geewiz.Editor.Builtins.SceneViewPanel).Assembly, "Standard");
        var tabs = new WorkspaceTabs();
        var shown = true;
        editor.Panels.ShowInTab = id => shown && tabs.Owning(id) is { } owner && tabs.Select(owner.Id);

        var panel = editor.Panels.Open("geewiz.environment");
        Assert.True(editor.Panels.IsHosted(panel));
        shown = false;                                                        // the scene turned the tab off
        Assert.Same(panel, editor.Panels.Open("geewiz.environment"));
        Assert.False(editor.Panels.IsHosted(panel));                          // so it is drawn with the docked panels

        editor.Panels.Host("geewiz.environment");
        editor.Commands.Find(Geewiz.Editor.Host.Panels.PanelManager.ToggleCommandId("geewiz.environment"))!.Execute();
        Assert.True(editor.Panels.IsOpen("geewiz.environment"));              // asking from the menu shows it, never closes the unseen one
        Assert.False(editor.Panels.IsHosted(panel));
    }
}
