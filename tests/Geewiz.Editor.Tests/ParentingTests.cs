using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;
using Geewiz.Editor.Host.Extensions;

namespace Geewiz.Editor.Tests;

public class ParentingTests
{
    static (EditorContext Editor, Entity A, Entity B, Entity C) Setup()
    {
        var editor = new EditorContext();
        new ExtensionHost(editor).LoadBuiltin(typeof(HierarchyPanel).Assembly, "Standard");
        editor.Scenes.Delete(editor.Scenes.Active.Roots.ToList());
        var a = editor.Scenes.CreateEntity("A");
        a.Transform.Position = new Vector3(10, 0, 0);
        a.Transform.Rotation = new Vector3(0, 90, 0);
        a.Transform.Scale = new Vector3(2, 2, 2);
        var b = editor.Scenes.CreateEntity("B");
        b.Transform.Position = new Vector3(1, 2, 3);
        var c = editor.Scenes.CreateEntity("C");
        return (editor, a, b, c);
    }

    static bool Near(Vector3 x, Vector3 y) => Vector3.Distance(x, y) < 0.001f;

    [Fact]
    public void Parenting_KeepsTheWorldPosition_AndUndoes()
    {
        var (editor, a, b, _) = Setup();

        Assert.True(editor.Scenes.SetParent([b], a));

        Assert.Same(a, b.Parent);
        Assert.True(Near(new Vector3(1, 2, 3), b.Transform.WorldPosition()), b.Transform.WorldPosition().ToString());
        Assert.True(Near(Vector3.One, b.Transform.Scale * 2)); // local scale halves under a ×2 parent

        editor.Undo.Undo();
        Assert.Null(b.Parent);
        Assert.Equal(new Vector3(1, 2, 3), b.Transform.Position);
        Assert.Equal(1, editor.Scenes.Active.Roots.IndexOf(b)); // back in its place
    }

    [Fact]
    public void NothingGoesInsideItself()
    {
        var (editor, a, b, _) = Setup();
        editor.Scenes.SetParent([b], a);
        Assert.False(editor.Scenes.SetParent([a], b));
        Assert.False(editor.Scenes.SetParent([a], a));
    }

    [Fact]
    public void HierarchyDrops_GoBeforeAfterOrInside()
    {
        var (editor, a, b, c) = Setup();
        var panel = editor.Panels.Open("geewiz.hierarchy");
        void Drop(Entity dragged, string onto, DropPlacement placement)
        {
            editor.Selection.Clear();
            panel.OnGui(new FakeGui { Drop = { [PrefabCommands.EntityDragKind] = dragged.Id.ToString() }, DropOn = onto, DropPlacement = placement });
        }

        Drop(c, "A", DropPlacement.Before);
        Assert.Equal([c, a, b], editor.Scenes.Active.Roots);

        Drop(c, "B", DropPlacement.After);
        Assert.Equal([a, b, c], editor.Scenes.Active.Roots);

        Drop(c, "A", DropPlacement.Inside);
        Assert.Same(a, c.Parent);

        // Dropped on empty space (no row takes it): back to the top level.
        panel.OnGui(new FakeGui { Drop = { [PrefabCommands.EntityDragKind] = c.Id.ToString() }, DropOn = "no row" });
        Assert.Null(c.Parent);
    }

    [Fact]
    public void RowTickboxes_TurnObjectsOnAndOff_Undoably()
    {
        var (editor, a, b, c) = Setup();
        var panel = editor.Panels.Open("geewiz.hierarchy");

        panel.OnGui(new FakeGui { ToggleRows = { "B" } });
        Assert.False(b.Active);
        Assert.True(a.Active);
        Assert.Contains("B (inactive)", Drawn(panel));

        // Ticking a selected object sets every selected one.
        editor.Selection.Select([a, c]);
        panel.OnGui(new FakeGui { ToggleRows = { "A" } });
        Assert.False(a.Active);
        Assert.False(c.Active);

        editor.Undo.Undo();
        Assert.True(a.Active && c.Active);
        editor.Undo.Undo();
        Assert.True(b.Active);
    }

    static List<string> Drawn(EditorPanel panel)
    {
        var gui = new FakeGui();
        panel.OnGui(gui);
        return gui.Drawn;
    }

    [Fact]
    public void RowMenu_Duplicates_AndUnparents()
    {
        var (editor, a, b, _) = Setup();
        editor.Scenes.SetParent([b], a);
        var panel = editor.Panels.Open("geewiz.hierarchy");
        var before = editor.Scenes.Active.All().Count();

        panel.OnGui(new FakeGui { OpenContextMenus = { "##rowMenu" }, Click = { "Duplicate" } });
        Assert.True(editor.Scenes.Active.All().Count() > before); // (the fake opens every row's menu at once)

        while (editor.Scenes.Active.All().Count() > before) editor.Undo.Undo();
        editor.Selection.Select(b);
        Assert.True(editor.Scenes.SetParent([b], parent: null));
        Assert.Null(b.Parent);
    }

    [Fact]
    public void TheHierarchy_DrawsOnlyTheRowsOnScreen_AndRemembersFolds()
    {
        var editor = new EditorContext();
        new ExtensionHost(editor).LoadBuiltin(typeof(HierarchyPanel).Assembly, "Standard");
        editor.Scenes.Delete(editor.Scenes.Active.Roots.ToList());
        var group = editor.Scenes.CreateEntity("Group");
        for (var i = 0; i < 200; i++) editor.Scenes.CreateEntity($"Item {i}", group);
        var panel = editor.Panels.Open("geewiz.hierarchy");

        panel.OnGui(new FakeGui { VisibleHeight = 100 }); // the first frame learns the row height
        var gui = new FakeGui { VisibleHeight = 100 };
        panel.OnGui(gui);
        Assert.Contains("Item 3", gui.Drawn);
        Assert.DoesNotContain("Item 10", gui.Drawn);
        Assert.Equal(201 * 20, gui.CursorY); // the rows not drawn still take their room, so the scroll bar is right

        // Folding the group hides its children from then on.
        panel.OnGui(new FakeGui { Folded = { "Group" } });
        var folded = new FakeGui();
        panel.OnGui(folded);
        Assert.Contains("Group", folded.Drawn);
        Assert.DoesNotContain("Item 0", folded.Drawn);
    }

    [Fact]
    public void HierarchySearch_FindsByNameAndComponent_AsAFlatList()
    {
        var editor = new EditorContext();
        new ExtensionHost(editor).LoadBuiltin(typeof(HierarchyPanel).Assembly, "Standard");
        editor.Scenes.Delete(editor.Scenes.Active.Roots.ToList());
        var house = editor.Scenes.CreateEntity("House");
        var lamp = editor.Scenes.CreateEntity("Desk Lamp", house);
        lamp.Add(new Light());
        editor.Scenes.CreateEntity("Lamp Post");

        Assert.True(HierarchyPanel.Matches(lamp, ["lamp"]));
        Assert.True(HierarchyPanel.Matches(lamp, ["desk", "LAMP"]));
        Assert.False(HierarchyPanel.Matches(lamp, ["post"]));
        Assert.True(HierarchyPanel.Matches(lamp, ["t:light"]));
        Assert.False(HierarchyPanel.Matches(house, ["t:light"]));

        var panel = editor.Panels.Open("geewiz.hierarchy");
        typeof(HierarchyPanel).GetField("_search", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.SetValue(panel, "lamp");
        var gui = new FakeGui();
        panel.OnGui(gui);
        Assert.Contains("Desk Lamp   ·  House", gui.Drawn);
        Assert.Contains("Lamp Post", gui.Drawn);
        Assert.DoesNotContain("House", gui.Drawn);
    }

    [Fact]
    public void SelectingElsewhere_UnfoldsAndScrollsTheHierarchyToIt()
    {
        var editor = new EditorContext();
        new ExtensionHost(editor).LoadBuiltin(typeof(HierarchyPanel).Assembly, "Standard");
        editor.Scenes.Delete(editor.Scenes.Active.Roots.ToList());
        var group = editor.Scenes.CreateEntity("Group");
        Entity? target = null;
        for (var i = 0; i < 100; i++) target = editor.Scenes.CreateEntity($"Item {i}", group);
        var panel = editor.Panels.Open("geewiz.hierarchy");
        editor.Selection.Clear();
        panel.OnGui(new FakeGui { VisibleHeight = 100 });
        panel.OnGui(new FakeGui { VisibleHeight = 100, Folded = { "Group" } }); // the user folds the group

        editor.Selection.Select(target!); // picked in the Scene view
        var gui = new FakeGui { VisibleHeight = 100 };
        panel.OnGui(gui);
        Assert.Equal(100 * 20, gui.ScrolledTo); // the last item's row: unfolded and scrolled to

        // A click in the Hierarchy itself doesn't jump.
        var click = new FakeGui { VisibleHeight = 100, Click = { "Item 1" } };
        panel.OnGui(click);
        var after = new FakeGui { VisibleHeight = 100 };
        panel.OnGui(after);
        Assert.Null(after.ScrolledTo);
    }

    [Fact]
    public void ArrowKeys_MoveThroughTheHierarchy_AndFoldIt()
    {
        var (editor, a, b, c) = Setup();
        var child = editor.Scenes.CreateEntity("A child", a);
        var panel = editor.Panels.Open("geewiz.hierarchy");
        panel.IsFocused = true;
        editor.Selection.Select(a);
        void Press(string key) { panel.OnGui(new FakeGui()); panel.OnGui(new FakeGui { Keys = { key } }); }

        Press("DownArrow");
        Assert.Same(child, editor.Selection.Active);
        Press("DownArrow");
        Assert.Same(b, editor.Selection.Active);
        Press("UpArrow");
        Assert.Same(child, editor.Selection.Active);
        Press("LeftArrow");              // a leaf: to its parent
        Assert.Same(a, editor.Selection.Active);
        Press("LeftArrow");              // open: folds it
        Assert.Same(a, editor.Selection.Active);
        Press("DownArrow");              // folded: the child is skipped
        Assert.Same(b, editor.Selection.Active);
        Press("UpArrow");
        Press("RightArrow");             // unfolds
        Press("RightArrow");             // open: to the first child
        Assert.Same(child, editor.Selection.Active);
    }

    [Fact]
    public void F2_RenamesTheRowInPlace_Undoably()
    {
        var (editor, a, _, _) = Setup();
        var panel = editor.Panels.Open("geewiz.hierarchy");
        panel.IsFocused = true;
        editor.Selection.Select(a);
        panel.OnGui(new FakeGui());
        panel.OnGui(new FakeGui { Keys = { "F2" } });
        typeof(HierarchyPanel).GetField("_newName", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.SetValue(panel, "  Door  ");
        var typing = new FakeGui { Keys = { "Enter" } };
        panel.OnGui(typing);
        Assert.Contains("##newName", typing.ItemIds.Select(i => i.Split('/')[^1]));
        Assert.Equal("Door", a.Name);
        editor.Undo.Undo();
        Assert.Equal("A", a.Name);

        // Escape leaves the name alone.
        panel.OnGui(new FakeGui { Keys = { "F2" } });
        typeof(HierarchyPanel).GetField("_newName", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.SetValue(panel, "Nope");
        panel.OnGui(new FakeGui { Keys = { "Escape" } });
        panel.OnGui(new FakeGui { Keys = { "Enter" } });
        Assert.Equal("A", a.Name);
    }
}
