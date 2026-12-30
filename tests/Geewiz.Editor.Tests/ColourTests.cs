using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;
using Geewiz.Editor.Host.Extensions;
using Geewiz.Scripting;

namespace Geewiz.Editor.Tests;

/// <summary>Colours of rows in the Hierarchy and of folders in the Project panel.</summary>
[Collection("Prefabs")]
public sealed class ColourTests : IDisposable
{
    readonly TempDir _dir = new(), _copy = new();
    readonly EditorContext _editor = new();
    static Vector4 Named(string name) => Palette.Of(name)!.Value;
    string Saved => Path.Combine(_dir.Path, ProjectColours.File);

    public ColourTests()
    {
        foreach (var folder in new[] { "Textures/Walls", "Props/Textures", "Sounds" }) Directory.CreateDirectory(Path.Combine(_dir.Path, "Assets", folder));
        _editor.Project.Session = ProjectSession.Open(_dir.Path, _copy.Path);
        new ExtensionHost(_editor).LoadBuiltin(typeof(HierarchyPanel).Assembly, "Standard");
        _editor.Scenes.Delete(_editor.Scenes.Active.Roots.ToList());
    }

    public void Dispose() { _dir.Dispose(); _copy.Dispose(); }

    FakeGui Draw(string panel, Action<FakeGui>? setup = null)
    {
        var gui = new FakeGui();
        setup?.Invoke(gui);
        _editor.Panels.Open(panel).OnGui(gui);
        return gui;
    }

    FakeGui Rows(Action<FakeGui>? setup = null) => Draw("geewiz.hierarchy", setup);

    [Fact]
    public void Rows_SayWhatAnObjectIs_AndLinesShowWhatItIsInside()
    {
        var group = _editor.Scenes.CreateEntity("Group");
        var lamp = _editor.Scenes.CreateEntity("Lamp", group, e => { e.Add(new MeshRenderer()); e.Add(new AudioSource()); e.Add(new Light()); e.Add(new SimpleLight()); });
        _editor.Scenes.CreateEntity("Bulb", lamp, e => e.Add(new Collider()));
        var gui = Rows();
        Assert.Equal([RowMark.Light, RowMark.Sound], gui.Marks["Lamp"]);    // each once, what matters most first
        Assert.Equal(["Lamp"], gui.Marks.Keys);                              // plain shapes and colliders have none
        Assert.Equal([1, 2], gui.Guides);

        var marks = new List<RowMark>();
        lamp.Add(new Rigidbody()); lamp.Add(new Camera()); lamp.Add(new Animator());
        RowMarks.Of(lamp, marks);
        Assert.Equal([RowMark.Camera, RowMark.Light, RowMark.Sound, RowMark.Motion], marks);

        Rows(g => { g.OpenContextMenus.Add("##listMenu"); g.Click.Add("Hide Icons"); g.Click.Add("Hide Tree Lines"); });
        gui = Rows();
        Assert.Empty(gui.Marks);
        Assert.Empty(gui.Guides);
        Assert.False(_editor.Preferences.Get("hierarchy.icons", true));
    }

    [Fact]
    public void AnObjectsColour_IsOnItsRow_AndPalerOnTheOnesInside()
    {
        var group = _editor.Scenes.CreateEntity("Enemies");
        var inside = _editor.Scenes.CreateEntity("Guard", group);
        _editor.Scenes.CreateEntity("Boss", inside);
        var other = _editor.Scenes.CreateEntity("Tree");
        Assert.Empty(Rows().Tints);
        RowLooks.Change(_editor, "Colour", [group], r => r with { Color = "Red" });
        RowLooks.Change(_editor, "Colour", [inside], r => r with { Color = "#102030" });
        var tints = Rows().Tints;
        Assert.Equal(["Boss", "Enemies", "Guard"], tints.Keys.Order());
        Assert.Equal(Named("Red"), tints["Enemies"].Color);
        Assert.Equal("#102030", Palette.Hex(tints["Boss"].Color));
        Assert.True(tints["Boss"].Strength < tints["Guard"].Strength);

        // It is in the scene's file, in copies, and undone; an object without one adds nothing to the file.
        var text = SceneFile.Serialize(_editor.Scenes.Active);
        Assert.Equal(2, text.Split("\"row\"").Length - 1);
        Assert.DoesNotContain("heading", text);
        Assert.Equal(new RowLook("Red"), SceneFile.Copy(_editor.Scenes.Active).Find(group.Id)!.Row);
        Assert.Equal("Red", _editor.Scenes.Duplicate([group]).Single().Row?.Color);
        _editor.Undo.Undo();
        _editor.Undo.Undo();
        Assert.Null(inside.Row);
        _editor.Undo.Undo();
        Assert.Null(group.Row);
        Assert.Null(other.Row);
    }

    [Fact]
    public void TheRowsMenu_ColoursTheSelection_AndMakesHeadings()
    {
        var a = _editor.Scenes.CreateEntity("A");
        var b = _editor.Scenes.CreateEntity("B");
        _editor.Selection.Select([a, b]);
        Rows(g => { g.OpenContextMenus.Add("##rowMenu"); g.SwatchClicks.Add("##rowColour/Teal"); });
        Assert.Equal(("Teal", "Teal"), (a.Row?.Color, b.Row?.Color));
        _editor.Undo.Undo();
        Assert.Null(a.Row);

        var heading = RowLooks.CreateHeading(_editor);
        Assert.True(Rows().Tints["Heading"].Strength > 0.9f);
        _editor.Selection.Select(heading);
        RowLooks.Change(_editor, "Plain", [heading], _ => new RowLook());
        Assert.Null(heading.Row);
    }

    [Fact]
    public void Rules_ColourWhatFits_InEveryScene_TheObjectsOwnComingFirst()
    {
        var lamp = _editor.Scenes.CreateEntity("Lamp", null, e => e.Add(new Light()));
        var enemy = _editor.Scenes.CreateEntity("Guard", null, e => e.Tags.Add("enemy"));
        var simple = _editor.Scenes.CreateEntity("Plain", null, e => e.Add(new SimpleLight()));
        ProjectColours.Change(_editor, "Rules", c => { c.SetRule("t:Light", "Yellow"); c.SetRule("#enemy", "Red"); });
        var tints = Rows().Tints;
        Assert.Equal((Named("Yellow"), Named("Red")), (tints["Lamp"].Color, tints["Guard"].Color));
        Assert.False(tints.ContainsKey("Plain"));       // a SimpleLight isn't a Light
        RowLooks.Change(_editor, "Own", [lamp], r => r with { Color = "Blue" });
        Assert.Equal(Named("Blue"), Rows().Tints["Lamp"].Color);
        Assert.Null(enemy.Row);
        Assert.Null(simple.Row);

        ProjectColours.Change(_editor, "Rules", c => { c.SetRule("t:light", null); c.SetRule("#enemy", null); });
        Assert.False(File.Exists(Saved));               // nothing coloured: no file left behind
        _editor.Undo.Undo();
        Assert.True(File.Exists(Saved));
        Assert.True(Rows().Tints.ContainsKey("Guard"));
    }

    [Fact]
    public void Folders_AreColoured_ByPathOrName_AndKeepItWhenMovedOrRenamed()
    {
        var root = _editor.Project.Root!;
        ProjectColours.Change(_editor, "Folder", c => { c.Folders["Assets/Textures"] = "Blue"; c.Folders["Assets/Textures/Walls"] = "Green"; c.FolderNames["textures"] = "Pink"; });
        (Vector4 Color, bool Own)? Of(string folder) => ProjectColours.Of(root).OfFolder(folder);
        Assert.Equal((Named("Blue"), true), Of("Assets/Textures"));
        Assert.Equal((Named("Pink"), true), Of("Assets/Props/Textures"));
        Assert.Equal((Named("Pink"), false), Of("Assets/Props/Textures/Old"));
        Assert.Null(Of("Assets/Sounds"));

        var gui = Draw("geewiz.project");
        Assert.Equal(Named("Blue"), gui.TileColours["Textures"]);
        Assert.Equal(Icons.Folder.Color, gui.TileColours["Sounds"]);
        Assert.True(gui.Tints.ContainsKey("Textures"));

        var renamed = ProjectFiles.Rename(_editor, Path.Combine(root, "Assets", "Textures"), "Pictures")!;
        Assert.Equal((Named("Blue"), true), Of("Assets/Pictures"));
        Assert.Equal((Named("Green"), true), Of("Assets/Pictures/Walls"));
        Assert.DoesNotContain("Assets/Textures", File.ReadAllText(Path.Combine(root, ProjectColours.File)));
        ((ProjectPanel)_editor.Panels.Open("geewiz.project")).Move("Assets/Pictures", Path.Combine(root, "Assets", "Props"));
        Assert.Equal((Named("Green"), true), Of("Assets/Props/Pictures/Walls"));
        Assert.NotNull(renamed);
    }

    [Fact]
    public void DraggingTheWheel_IsOneUndoStep_AndABrokenFileIsLeftAlone()
    {
        var thing = _editor.Scenes.CreateEntity("Thing");
        foreach (var hex in new[] { "#111111", "#222222", "#333333" }) RowLooks.Change(_editor, "Colour Row", [thing], r => r with { Color = hex }, merge: true);
        Assert.Equal("#333333", thing.Row?.Color);
        _editor.Undo.Undo();
        Assert.Null(thing.Row);

        foreach (var hex in new[] { "#111111", "#222222" }) ProjectColours.Change(_editor, "Colour Folder", c => c.Folders["Assets/Sounds"] = hex, merge: true);
        _editor.Undo.Undo();
        Assert.Null(ProjectColours.Of(_editor.Project.Root).OfFolder("Assets/Sounds"));
        Assert.Null(Palette.Of("nonsense"));
        Assert.Null(Palette.Of("#12"));
    }
}
