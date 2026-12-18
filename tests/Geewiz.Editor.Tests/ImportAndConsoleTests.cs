using Geewiz.Core;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;
using Geewiz.Editor.Host.Extensions;

namespace Geewiz.Editor.Tests;

/// <summary>Files dragged in from outside, and copying errors out of the Console.</summary>
public class ImportAndConsoleTests
{
    [Fact]
    public void DroppedFiles_AreCopiedIntoTheFolderTheProjectPanelShows()
    {
        using var project = new TempDir();
        using var outside = new TempDir();
        var fbx = outside.Write("Car.fbx", "model bytes");
        var shown = Path.Combine(project.Path, "Assets/Models");
        Directory.CreateDirectory(shown);

        var imported = AssetImport.Import([fbx], project.Path, shown);

        Assert.Equal([Path.Combine(shown, "Car.fbx")], imported);
        Assert.Equal("model bytes", File.ReadAllText(imported[0]));
        Assert.True(File.Exists(fbx)); // copied, not moved
    }

    [Fact]
    public void WithNoFolderShown_OrOneOutsideTheProject_FilesGoToAssets()
    {
        using var project = new TempDir();
        using var outside = new TempDir();
        var file = outside.Write("Hit.wav", "x");

        Assert.Equal(Path.Combine(project.Path, "Assets"), AssetImport.TargetFolder(project.Path, null));
        Assert.Equal(Path.Combine(project.Path, "Assets"), AssetImport.TargetFolder(project.Path, outside.Path));
        Assert.Equal(Path.Combine(project.Path, "Assets"), AssetImport.TargetFolder(project.Path, Path.Combine(project.Path, "Gone")));

        var imported = AssetImport.Import([file], project.Path, outside.Path);
        Assert.Equal(Path.Combine(project.Path, "Assets", "Hit.wav"), Assert.Single(imported));
    }

    [Fact]
    public void ExistingFiles_AreNeverOverwritten()
    {
        using var project = new TempDir();
        using var outside = new TempDir();
        var assets = Path.Combine(project.Path, "Assets");
        Directory.CreateDirectory(assets);
        File.WriteAllText(Path.Combine(assets, "Car.fbx"), "original");
        var file = outside.Write("Car.fbx", "new");

        var first = AssetImport.Import([file], project.Path, assets);
        var second = AssetImport.Import([file], project.Path, assets);

        Assert.Equal("original", File.ReadAllText(Path.Combine(assets, "Car.fbx")));
        Assert.Equal(Path.Combine(assets, "Car 1.fbx"), first[0]);
        Assert.Equal(Path.Combine(assets, "Car 2.fbx"), second[0]);
    }

    [Fact]
    public void DroppedFolders_AreCopiedWithEverythingInThem()
    {
        using var project = new TempDir();
        using var outside = new TempDir();
        outside.Write("Pack/a.png", "a");
        outside.Write("Pack/Sub/b.png", "b");

        var imported = AssetImport.Import([Path.Combine(outside.Path, "Pack")], project.Path, null);

        Assert.Equal("a", File.ReadAllText(Path.Combine(imported[0], "a.png")));
        Assert.Equal("b", File.ReadAllText(Path.Combine(imported[0], "Sub", "b.png")));
    }

    [Fact]
    public void AFileThatIsGone_IsSkipped()
    {
        using var project = new TempDir();
        Assert.Empty(AssetImport.Import([Path.Combine(project.Path, "nothing.fbx")], project.Path, null));
    }

    // ---------------------------------------------------------------- console

    static LogEntry Entry(string message) => new(1, new DateTime(2026, 11, 13, 14, 5, 9, 123), LogLevel.Error, message);

    [Fact]
    public void CopiedErrors_HaveEverythingNeededToDebugThem()
    {
        var text = ConsoleReport.Format(Entry("Boom\n   at Foo.Bar() in /game/Foo.cs:line 12"), "Sample Project");

        Assert.Contains("Error at 2026-11-13 14:05:09.123", text);
        Assert.Contains("Project: Sample Project", text);
        Assert.Contains("Geewiz editor", text);
        Assert.Contains(".NET", text);
        Assert.EndsWith("Boom\n   at Foo.Bar() in /game/Foo.cs:line 12", text); // the whole message, stack trace included
        Assert.DoesNotContain("Project:", ConsoleReport.Format(Entry("x"), null));
    }

    [Fact]
    public void Console_ShowsTheWholeMessageSelectably_AndCopiesIt()
    {
        var editor = new EditorContext();
        new ExtensionHost(editor).LoadBuiltin(typeof(SceneViewPanel).Assembly, "Standard");
        Log.Clear();
        var message = $"Distinctive failure {Guid.NewGuid():N}\nline two of the stack";
        Log.Error(message);
        var id = Log.Version; // the entry is the newest
        var panel = editor.Panels.OpenPanels.FirstOrDefault(p => p.Descriptor.Id == "geewiz.console") ?? editor.Panels.Open("geewiz.console");

        var first = new FakeGui();
        panel.OnGui(first);
        var row = first.Drawn.First(d => d.Contains("Distinctive failure"));
        Assert.DoesNotContain("line two", row); // rows stay one line

        var entry = new List<LogEntry>();
        Log.CopyTo(entry);
        var selected = new FakeGui();
        selected.Click.Add(row);
        panel.OnGui(selected); // select it
        var details = new FakeGui();
        panel.OnGui(details);
        Assert.Contains(message, details.SelectableTexts); // whole message, as text that can be highlighted

        var copy = new FakeGui();
        copy.Click.Add("Copy");
        panel.OnGui(copy);
        Assert.Contains(message, copy.Clipboard);
        Assert.Contains("Error at", copy.Clipboard);

        var all = new FakeGui();
        all.Click.Add("Copy All");
        panel.OnGui(all);
        Assert.Contains(message, all.Clipboard);
        Assert.NotEqual(0, id);
    }

    [Fact]
    public void Console_DrawsOnlyTheRowsOnScreen()
    {
        var editor = new EditorContext();
        new ExtensionHost(editor).LoadBuiltin(typeof(SceneViewPanel).Assembly, "Standard");
        Log.Clear();
        for (var i = 0; i < 1000; i++) Log.Info($"Line {i:0000}");
        var panel = editor.Panels.OpenPanels.FirstOrDefault(p => p.Descriptor.Id == "geewiz.console") ?? editor.Panels.Open("geewiz.console");

        panel.OnGui(new FakeGui { VisibleHeight = 200 }); // learns the row height
        var gui = new FakeGui { VisibleHeight = 200 };
        panel.OnGui(gui);
        var rows = gui.Drawn.Count(d => d.Contains("Line "));
        Assert.InRange(rows, 1, 20);
        Assert.Contains(gui.Drawn, d => d.Contains("Line 0000"));
        Assert.True(gui.CursorY >= 1000 * 20, $"{gui.CursorY}"); // the rest still take their room

        var filtered = new FakeGui();
        panel.OnGui(new FakeGui());
        typeof(ConsolePanel).GetField("_filter", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.SetValue(panel, "Line 0999");
        panel.OnGui(filtered);
        Assert.Single(filtered.Drawn, d => d.Contains("Line "));
        Log.Clear();
    }

    [Fact]
    public void Collapse_ShowsARepeatedMessageOnce_WithItsCount()
    {
        var editor = new EditorContext();
        new ExtensionHost(editor).LoadBuiltin(typeof(SceneViewPanel).Assembly, "Standard");
        Log.Clear();
        for (var i = 0; i < 5; i++) Log.Warning("Again and again");
        Log.Info("Once");
        var panel = editor.Panels.OpenPanels.FirstOrDefault(p => p.Descriptor.Id == "geewiz.console") ?? editor.Panels.Open("geewiz.console");

        var all = new FakeGui();
        panel.OnGui(all);
        Assert.Equal(5, all.Drawn.Count(d => d.Contains("Again and again")));

        typeof(ConsolePanel).GetField("_collapse", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.SetValue(panel, true);
        var collapsed = new FakeGui();
        panel.OnGui(collapsed);
        Assert.Single(collapsed.Drawn, d => d.Contains("Again and again") && d.EndsWith("×5"));
        Assert.Single(collapsed.Drawn, d => d.Contains("Once") && !d.Contains('×'));
        Log.Clear();
    }
}

public class DragCursorTests
{
    static (DragCursor Cursor, List<string> Log) Make()
    {
        var log = new List<string>();
        return (new DragCursor(hold => log.Add(hold ? "hold" : "free"), at => log.Add($"at {at.X},{at.Y}")), log);
    }

    [Fact]
    public void DraggingAValue_HidesAndHoldsThePointer_AndGivesItBackWhereThePressBegan()
    {
        var (cursor, log) = Make();
        var pressed = new System.Numerics.Vector2(640, 300);

        cursor.Update(false, true, pressed); // pressed, not dragging yet: a click could still be typing
        Assert.False(cursor.Held);
        cursor.Update(true, true, pressed);
        Assert.True(cursor.Held);
        cursor.Update(true, true, pressed);
        cursor.Update(true, true, pressed);
        Assert.Equal(["hold"], log); // once

        cursor.Update(false, false, default); // let go
        Assert.False(cursor.Held);
        Assert.Equal(["hold", "free", "at 640,300"], log);
    }

    [Fact]
    public void AClickWithoutDragging_NeverTouchesThePointer()
    {
        var (cursor, log) = Make();
        cursor.Update(false, true, new System.Numerics.Vector2(5, 5));
        cursor.Update(false, false, default);
        Assert.Empty(log);
    }

    [Fact]
    public void LettingGo_IsNoticedEvenWhenTheWidgetIsNoLongerDrawn()
    {
        var (cursor, log) = Make();
        cursor.Update(true, true, new System.Numerics.Vector2(1, 2));
        cursor.Update(false, true, default); // still down, widget gone: stays held
        Assert.True(cursor.Held);
        cursor.Update(false, false, default); // the per-frame check
        Assert.Equal(["hold", "free", "at 1,2"], log);
        cursor.Release(); // releasing twice does nothing
        Assert.Equal(3, log.Count);
    }
}
