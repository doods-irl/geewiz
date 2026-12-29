using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;

namespace Geewiz.Editor.Tests;

/// <summary>The Terrain tab from an empty scene to a finished land: its steps, what each says is done, and that work already there is never replaced unasked.</summary>
public class TerrainWorkflowTests
{
    static (EditorContext Editor, EditorPanel Panel, TerrainDesign Design) Setup()
    {
        var editor = new EditorContext();
        new Host.Extensions.ExtensionHost(editor).LoadBuiltin(typeof(SceneViewPanel).Assembly, "Standard");
        var panel = editor.Panels.Open("geewiz.terrain.tools");
        var context = (IEditorContext)typeof(EditorPanel).GetProperty("Editor", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(panel)!;
        return (editor, panel, TerrainDesign.Of(context));
    }

    static FakeGui Draw(EditorPanel panel, params string[] click)
    {
        var gui = new FakeGui { SectionsOpen = false };
        foreach (var c in click) (c.StartsWith("land") ? gui.CanvasClicks : gui.Click).Add(c);
        panel.OnGui(gui);
        return gui;
    }

    static Terrain? Land(EditorContext editor) => editor.Scenes.Active.Active<Terrain>().FirstOrDefault();
    static bool Done(FakeGui gui, string step) => gui.Navs["terrain"].Single(i => i.Label == step).Done;

    static void Wait(EditorPanel panel, Terrain terrain)
    {
        var state = LivingLandInspector.StateOf(terrain);
        var until = DateTime.UtcNow.AddSeconds(90);
        while (state.Job is not null && DateTime.UtcNow < until) { Thread.Sleep(20); Draw(panel); }
        Assert.Null(state.Job);
    }

    static void MakeSmall(LivingLandInspector.State state)
    {
        (state.Settings.Resolution, state.Settings.Rounds, state.Settings.Width) = (129, 40, 1200);
        (state.Finish, state.Dress) = (0, false);
    }

    [Fact]
    public void FromAnEmptyScene_TheStepsLeadOnFromMakingTheLand()
    {
        var (editor, panel, design) = Setup();
        var gui = Draw(panel);
        Assert.Contains("Make This Land", gui.Drawn);
        Assert.Contains("Next: Shape", gui.DisabledItems);                     // nothing to shape yet
        Assert.Equal(Enumerable.Range(1, 9), gui.Navs["terrain"].Select(i => i.Step));
        Assert.DoesNotContain(gui.Navs["terrain"], i => i.Done);
        design.Mode = DesignMode.Plants;
        Draw(panel, "Go to Start");
        Assert.Equal(DesignMode.Start, design.Mode);

        Draw(panel, "landFlat");
        (design.PlainWidth, design.PlainHeight, design.PlainQuality) = (400, 100, 0);
        Assert.Null(Land(editor));                                             // choosing makes nothing
        Draw(panel, "Make This Land");
        var terrain = Land(editor)!;
        Assert.Equal(new Vector3(400, 100, 400), terrain.Size);
        Assert.Equal(25, terrain.HeightAtLocal(30, -40), 0.1f);
        editor.Undo.Undo();
        Assert.Null(Land(editor));
        editor.Undo.Redo();
        terrain = Land(editor)!;

        Assert.False(Done(Draw(panel), "Finish"));                             // nothing made yet, whatever else the scene has
        gui = Draw(panel, "Next: Shape");
        Assert.True(Done(gui, "Start"));
        Assert.False(Done(gui, "Shape"));
        Assert.Equal(DesignMode.Shape, design.Mode);
        design.Shape = ShapeTool.Mountain;
        design.Click(new Vector3(0, 25, 0));
        design.Changed();
        Assert.True(Done(Draw(panel), "Shape"));

        // Next goes through every step to the last, and Back returns.
        foreach (var step in TerrainWorkflow.Steps.Skip(2))
        {
            Draw(panel, "Next: " + step.Label);
            Assert.Equal(step.Mode, design.Mode);
        }
        Assert.DoesNotContain(Draw(panel).Drawn, d => d.StartsWith("Next:"));
        Draw(panel, "Back");
        Assert.Equal(DesignMode.Beyond, design.Mode);
    }

    [Fact]
    public void NaturalLand_GoesStraightOntoBlankGround_ButOnlyShowsOnLandThatHasWork()
    {
        var (editor, panel, design) = Setup();
        Draw(panel, "landIsland");
        MakeSmall(LivingLandInspector.StateOf(design.Draft));
        Draw(panel, "Make This Land");
        var terrain = Land(editor)!;
        var gui = Draw(panel);
        Assert.False(Done(gui, "Start"));                                      // still being made
        Assert.Contains("Next: Shape", gui.DisabledItems);
        design.Mode = DesignMode.Finish;                                       // it arrives whichever step is showing
        Wait(panel, terrain);
        Assert.Equal(1200, terrain.Size.X);
        design.Changed();
        gui = Draw(panel);
        Assert.All(["Start", "Shape", "Water", "Ground"], s => Assert.True(Done(gui, s), s));

        // Now there is something to lose: the next one is only shown.
        design.Mode = DesignMode.Start;
        Assert.DoesNotContain("Use This Land", Draw(panel).Drawn);             // the one just made isn't offered again
        var before = terrain.HeightsInMetres();
        LivingLandInspector.StateOf(terrain).Settings.Seed = 9;
        Draw(panel, "Try This Land");
        Wait(panel, terrain);
        Assert.Equal(before, terrain.HeightsInMetres());
        Assert.Contains("Use This Land", Draw(panel).Drawn);
        Draw(panel, "Use This Land");
        Assert.NotEqual(before, terrain.HeightsInMetres());
        editor.Undo.Undo();
        Assert.Equal(before, terrain.HeightsInMetres());
    }

    [Fact]
    public void GroundChangedWhileTheLandWasMade_IsKept()
    {
        var (editor, panel, design) = Setup();
        Draw(panel, "landHills");
        MakeSmall(LivingLandInspector.StateOf(design.Draft));
        Draw(panel, "Make This Land");
        var terrain = Land(editor)!;
        terrain.Flatten(7);
        Wait(panel, terrain);
        Assert.Equal(7, terrain.HeightAtLocal(0, 0), 0.05f);
        Assert.Contains(Draw(panel).Drawn, d => d.Contains("was not used"));
    }

    [Fact]
    public void Finish_SaysWhatIsMissing_AndPutsItRight()
    {
        var (editor, panel, design) = Setup();
        foreach (var e in editor.Scenes.Active.All().ToList()) editor.Scenes.Active.Detach(e);
        var terrain = editor.Scenes.CreateEntity("Land", null, e => e.Add(new Terrain { Collide = false })).Get<Terrain>()!;
        design.Mode = DesignMode.Finish;
        var gui = Draw(panel);
        Assert.All(["Use Natural Light", "Add a Camera", "Make It Solid"], b => Assert.Contains(b, gui.Drawn));
        Assert.False(TerrainWorkflow.Checks(editor.Scenes.Active, terrain).Any(c => c.Fine));

        Draw(panel, "Make It Solid");
        Assert.True(terrain.Collide);
        editor.Undo.Undo();
        Assert.False(terrain.Collide);
        editor.Undo.Redo();
        Draw(panel, "Add a Camera");
        Draw(panel, "Use Natural Light");
        Assert.All(TerrainWorkflow.Checks(editor.Scenes.Active, terrain), c => Assert.True(c.Fine, c.Missing));
    }
}
