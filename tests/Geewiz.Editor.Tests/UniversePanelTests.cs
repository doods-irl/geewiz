using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;
using Geewiz.Editor.Host.Extensions;

namespace Geewiz.Editor.Tests;

/// <summary>The Universe tab: the orbit tree, the orbit diagram, the selected body's card, and the two ways to put a scene on or beside a body.</summary>
public class UniversePanelTests
{
    static (EditorContext Editor, EditorPanel Panel, UniverseAnchorSettings Universe) Open(string body = "earth")
    {
        var editor = new EditorContext();
        new ExtensionHost(editor).LoadBuiltin(typeof(UniversePanel).Assembly, "Standard");
        editor.Scenes.Active.Universe.UseUniverse = true;
        editor.Scenes.Active.Universe.Body = body;
        var panel = editor.Panels.Open("geewiz.universe");
        Frame(panel, g => g.Segments[""] = 2);        // these are about the list; the map has tests of its own
        return (editor, panel, editor.Scenes.Active.Universe);
    }

    static FakeGui Frame(EditorPanel panel, Action<FakeGui>? setup = null)
    {
        var gui = new FakeGui();
        setup?.Invoke(gui);
        panel.OnGui(gui);
        return gui;
    }

    static IEnumerable<string> Rows(FakeGui gui) => gui.CanvasButtons.Select(b => b.Id).Where(id => id.StartsWith("body.", StringComparison.Ordinal)).Select(id => id[5..]);

    [Fact]
    public void TheTree_StartsWithTheSunOpen_ShowingEveryPlanet_AndNoMoonsYet()
    {
        var (_, panel, _) = Open();
        var rows = Rows(Frame(panel)).ToList();
        Assert.Equal("sun", rows[0]);
        Assert.Equal(["mercury", "venus", "earth", "mars", "jupiter", "saturn", "uranus", "neptune", "pluto"], rows.Skip(1));
        Assert.DoesNotContain("moon", rows);                    // folded under Earth
    }

    [Fact]
    public void ClickingAnArrow_UnfoldsWhatOrbitsIt_AndClickingTheRowSelects()
    {
        var (_, panel, _) = Open();
        // The arrow sits at the row's left: x = 12 + depth × 18 − 6; a click right of it is a click on the row.
        Frame(panel, g => { g.CanvasClicks.Add("body.earth"); g.Pointer = new Vector2(24, 12); });
        var unfolded = Rows(Frame(panel)).ToList();
        Assert.Equal("earth", unfolded[unfolded.IndexOf("moon") - 1]); // the Moon right under Earth
        Frame(panel, g => { g.CanvasClicks.Add("body.earth"); g.Pointer = new Vector2(24, 12); });
        Assert.DoesNotContain("moon", Rows(Frame(panel)));              // folded again

        var gui = Frame(panel, g => { g.CanvasClicks.Add("body.saturn"); g.Pointer = new Vector2(150, 12); });
        gui = Frame(panel);
        Assert.Contains("Saturn", gui.Drawn);                            // its card
        Assert.Contains("Sun  ›  Saturn", gui.Drawn);                    // what it orbits
        Assert.Contains(gui.CanvasButtons, b => b.Id == "body.saturn" && b.Selected);
        Assert.Contains("orbits.saturn", gui.CanvasButtons.Select(b => b.Id));
        Assert.Contains(gui.Drawn, t => t.StartsWith("Moons: ", StringComparison.Ordinal) && t.Contains("Titan"));
        Assert.Contains("Has rings, which shade the planet and are shaded by it", gui.Drawn);
    }

    [Fact]
    public void ExpandAll_ShowsEveryMoon_AndCollapseGoesBackToThePlanets()
    {
        var (_, panel, _) = Open();
        var all = Rows(Frame(panel, g => g.Click.Add("Expand all"))).ToList();
        all = Rows(Frame(panel)).ToList();
        Assert.Contains("ganymede", all);
        Assert.Contains("triton", all);
        Assert.Equal(UniverseViews.ChildrenOf(SolarSystem.Create()["jupiter"]).Count(), 4);
        Frame(panel, g => g.Click.Add("Collapse"));
        Assert.Equal(10, Rows(Frame(panel)).Count());
    }

    [Fact]
    public void ThePanel_OpensOnTheSceneAnchorsBody_AndMarksIt()
    {
        var (_, panel, _) = Open("mars");
        var gui = Frame(panel);
        Assert.Contains("Mars", gui.Drawn);
        Assert.Contains(gui.CanvasButtons, b => b.Id == "body.mars" && b.Selected);
    }

    [Fact]
    public void StandOn_PutsTheSceneOnASurface_FlyTo_PutsItBesideTheBody_AndBothUndo()
    {
        var (editor, panel, universe) = Open();
        Frame(panel, g => { g.CanvasClicks.Add("body.mars"); g.Pointer = new Vector2(150, 12); });
        var card = Frame(panel);
        Assert.Contains("Stand on Mars", card.Drawn);
        Frame(panel, g => g.Click.Add("Stand on Mars"));
        Assert.Equal(("mars", UniverseAnchorMode.Surface), (universe.Body, universe.Mode));
        editor.Undo.Undo();
        Assert.Equal(("earth", UniverseAnchorMode.Surface), (universe.Body, universe.Mode));

        Frame(panel, g => { g.CanvasClicks.Add("body.saturn"); g.Pointer = new Vector2(150, 12); });
        Frame(panel, g => g.Click.Add("Fly to Saturn"));
        Assert.Equal(("saturn", UniverseAnchorMode.Space), (universe.Focus, universe.Mode));
        Assert.True(editor.Scenes.HasUnsavedChanges);
        editor.Undo.Undo();
        Assert.Equal(UniverseAnchorMode.Surface, universe.Mode);
        Assert.Equal("", universe.Focus);
    }

    [Fact]
    public void GasGiantsAndTheSun_CanBeFlownTo_ButNotStoodOn()
    {
        var (_, panel, _) = Open();
        Frame(panel, g => { g.CanvasClicks.Add("body.jupiter"); g.Pointer = new Vector2(150, 12); });
        var card = Frame(panel);
        Assert.Contains("Fly to Jupiter", card.Drawn);
        Assert.DoesNotContain("Stand on Jupiter", card.Drawn);
        Frame(panel, g => { g.CanvasClicks.Add("body.sun"); g.Pointer = new Vector2(150, 12); });
        Assert.DoesNotContain("Stand on Sun", Frame(panel).Drawn);
    }

    [Fact]
    public void TheOrbitDiagram_DrawsTheSystem_AndItsDotsAreClickable()
    {
        var universe = SolarSystem.Create();
        var snapshot = new UniverseSnapshot(universe, Astro.J2000);
        var saturn = universe["saturn"];
        var drawn = new FakeGui();
        Assert.Null(UniverseViews.DrawOrbits(drawn, universe, snapshot, saturn, null, null));
        Assert.True(drawn.OverlayShapes >= 2 * UniverseViews.ChildrenOf(saturn).Count());   // a circle and a dot for each orbit, and labels
        Assert.Contains("Titan", drawn.OverlayTexts);

        var found = new HashSet<string>();
        for (var x = 0; x < 400; x += 4)
            for (var y = 0; y < 210; y += 4)
            {
                var gui = new FakeGui { Pointer = new Vector2(x, y) };
                gui.CanvasClicks.Add("orbits.saturn");
                if (UniverseViews.DrawOrbits(gui, universe, snapshot, saturn, null, null) is { } id) found.Add(id);
            }
        Assert.Contains("titan", found);
        Assert.All(found, id => Assert.Equal(saturn, universe[id].Parent));
    }

    [Fact]
    public void SystemOf_UsesTheBodyItself_OrWhatItOrbits()
    {
        var universe = SolarSystem.Create();
        Assert.Equal(universe["sun"], UniverseViews.SystemOf(universe["sun"]));
        Assert.Equal(universe["earth"], UniverseViews.SystemOf(universe["earth"]));
        Assert.Equal(universe["mars"], UniverseViews.SystemOf(universe["phobos"]));
        Assert.Equal(universe["sun"], UniverseViews.SystemOf(universe["mercury"]));   // no moons: shown among the planets
        Assert.Equal(["Sun", "Saturn", "Titan"], UniverseViews.PathTo(universe["titan"]).Select(b => b.Name));
    }

    [Fact]
    public void RowInfo_GivesDistanceAndLap()
    {
        var universe = SolarSystem.Create();
        var snapshot = new UniverseSnapshot(universe, Astro.J2000);
        Assert.Equal("0.98 AU", UniverseViews.Distance(universe["earth"], snapshot)); // early January: near perihelion
        Assert.Matches(@"^[34]\d\d,\d{3}km$", UniverseViews.Distance(universe["moon"], snapshot).Replace(" ", ""));
        Assert.Equal("", UniverseViews.Distance(universe["sun"], snapshot));
        Assert.Equal("1 y", UniverseViews.Period(universe["earth"]));
        Assert.Equal("88 d", UniverseViews.Period(universe["mercury"]));
        Assert.Equal("27.3 d", UniverseViews.Period(universe["moon"]));
        Assert.Equal("", UniverseViews.Period(universe["sun"]));
    }

    [Fact]
    public void TurningUniverseOff_HidesTheTab_AndNothingElse()
    {
        var (_, panel, universe) = Open();
        universe.UseUniverse = false;
        var gui = Frame(panel);
        Assert.DoesNotContain(gui.CanvasButtons, b => b.Id.StartsWith("body.", StringComparison.Ordinal));
        Assert.Contains(gui.Callouts, c => c.Text.StartsWith("Off:", StringComparison.Ordinal));
    }
}

public class SceneViewResetTests
{
    [Fact]
    public void ResetView_LooksAtTheFocusedBody_InASpaceScene_AndUsesTheDefaultElsewhere()
    {
        var space = new Scene { Universe = new UniverseAnchorSettings { UseUniverse = true, Mode = UniverseAnchorMode.Space, Focus = "saturn" } };
        var camera = OrbitCamera.DefaultFor(space);
        Assert.Equal((0f, 0f), (camera.Yaw, camera.Pitch));
        var forward = Vector3.Normalize(camera.Target - camera.Position);
        Assert.True(Vector3.Dot(forward, -Vector3.UnitZ) > .9999f, "a camera looking along −Z sees the focused body dead ahead");

        Assert.Equal(OrbitCamera.Default, OrbitCamera.DefaultFor(new Scene()));
        space.Universe.Focus = "";
        Assert.Equal(OrbitCamera.Default, OrbitCamera.DefaultFor(space));
        space.Universe.Mode = UniverseAnchorMode.Surface;
        Assert.Equal(OrbitCamera.Default, OrbitCamera.DefaultFor(space));
        Assert.Equal(OrbitCamera.Default, OrbitCamera.DefaultFor(null));
    }
}
