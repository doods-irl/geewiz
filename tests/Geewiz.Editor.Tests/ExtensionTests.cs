using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Geewiz.Editor.Host;
using Geewiz.Editor.Host.Extensions;
using Geewiz.Editor.Host.Layout;

namespace Geewiz.Editor.Tests;

// ---------------------------------------------------------------- types for the scanner to find

[Panel("Good Panel", Id = "test.good", Zone = DockZone.Left, Shortcut = "Cmd+G", Width = 300)]
public sealed class GoodPanel : EditorPanel
{
    protected internal override void OnGui(Gui gui) { }
}

[Panel("Bad Panel")]
public sealed class NotAPanel;

[Panel("Defaults")]
public sealed class DefaultIdPanel : EditorPanel
{
    protected internal override void OnGui(Gui gui) { }
}

public static class TestMenuItems
{
    public static int Runs;
    public static bool Allowed;

    [MenuItem("Tools/Run Me", Shortcut = "Cmd+Shift+R", Order = 5, Validate = nameof(CanRun))]
    static void RunMe(IEditorContext editor) => Runs++;

    static bool CanRun() => Allowed;

    [MenuItem("Tools/Bad Shortcut", Shortcut = "Hyper+K")]
    static void BadShortcut() { }

    [MenuItem("NoMenu")]
    static void NoMenu() { }

    [MenuItem("Tools/Wrong Params")]
    static void WrongParams(int x) { }
}

public sealed class InstanceMenuItem
{
    [MenuItem("Tools/Instance")]
    public void NotStatic() { }
}

public sealed class TestEntryPoint : IEditorExtension
{
    public void OnLoad(IEditorContext editor) { }
}

public sealed record Note(string Text, int Priority);

public sealed class PersistPanel : EditorPanel
{
    [Persist] public int Count;
    [Persist] public Vector3 Position;
    [Persist] public List<string> Tags = [];
    [Persist] public Note? Note;
    public int NotPersisted;
    protected internal override void OnGui(Gui gui) { }
}

// ---------------------------------------------------------------- tests

public class ScannerTests
{
    static ScanResult ScanTestTypes() => ExtensionScanner.Scan(
        [typeof(GoodPanel), typeof(NotAPanel), typeof(DefaultIdPanel), typeof(TestMenuItems), typeof(InstanceMenuItem), typeof(TestEntryPoint)],
        new EditorContext());

    [Fact]
    public void FindsPanels_WithAttributeSettings()
    {
        var scan = ScanTestTypes();
        var good = scan.Panels.Single(p => p.Id == "test.good");
        Assert.Equal("Good Panel", good.Title);
        Assert.Equal(DockZone.Left, good.DefaultZone);
        Assert.Equal(Shortcut.Parse("Cmd+G"), good.Shortcut);
        Assert.Equal(300, good.DefaultSize.X);
        Assert.IsType<GoodPanel>(good.Create());

        Assert.Contains(scan.Panels, p => p.Id == typeof(DefaultIdPanel).FullName);
    }

    [Fact]
    public void FindsMenuItems_BindingEditorAndValidation()
    {
        var scan = ScanTestTypes();
        var run = scan.Commands.Single(c => c.MenuPath == "Tools/Run Me");
        Assert.Equal($"{typeof(TestMenuItems).FullName}.RunMe", run.Id);
        Assert.Equal("Tools: Run Me", run.Label);
        Assert.Equal(5, run.MenuOrder);

        TestMenuItems.Allowed = false;
        Assert.False(run.IsEnabled);
        TestMenuItems.Allowed = true;
        Assert.True(run.IsEnabled);

        var before = TestMenuItems.Runs;
        run.Execute();
        Assert.Equal(before + 1, TestMenuItems.Runs);
    }

    [Fact]
    public void ReportsMistakes_WithoutStoppingTheRest()
    {
        var scan = ScanTestTypes();

        Assert.Contains(scan.Errors, e => e.Contains(nameof(NotAPanel)));
        Assert.Contains(scan.Errors, e => e.Contains("NotStatic") && e.Contains("static"));
        Assert.Contains(scan.Errors, e => e.Contains("NoMenu") && e.Contains("needs a menu"));
        Assert.Contains(scan.Errors, e => e.Contains("WrongParams"));
        Assert.Contains(scan.Errors, e => e.Contains("Hyper"));

        // The bad shortcut drops the shortcut, not the command.
        Assert.Null(scan.Commands.Single(c => c.MenuPath == "Tools/Bad Shortcut").Shortcut);
        Assert.Equal([typeof(TestEntryPoint)], scan.EntryPoints);
    }
}

public class PersistTests
{
    static readonly JsonSerializerOptions Json = new() { IncludeFields = true };

    [Fact]
    public void RoundTripsPersistFields_Only()
    {
        var panel = new PersistPanel
        {
            Count = 3, Position = new Vector3(1, 2, 3), Tags = ["a", "b"], Note = new Note("hi", 2), NotPersisted = 9,
        };

        var data = PersistSerializer.Capture(panel, Json)!;
        Assert.Equal(4, data.Count);

        var restored = new PersistPanel();
        PersistSerializer.Restore(restored, data, Json);
        Assert.Equal(3, restored.Count);
        Assert.Equal(new Vector3(1, 2, 3), restored.Position);
        Assert.Equal(["a", "b"], restored.Tags);
        Assert.Equal(new Note("hi", 2), restored.Note);
        Assert.Equal(0, restored.NotPersisted);
    }

    [Fact]
    public void Restore_SkipsFieldsWhoseTypeChanged()
    {
        var data = new Dictionary<string, JsonElement>
        {
            ["Count"] = JsonSerializer.SerializeToElement("not a number"),
            ["Tags"] = JsonSerializer.SerializeToElement(new[] { "kept" }),
        };
        var panel = new PersistPanel { Count = 7 };
        PersistSerializer.Restore(panel, data, Json);

        Assert.Equal(7, panel.Count);
        Assert.Equal(["kept"], panel.Tags);
    }

    [Fact]
    public void UnregisteredPanels_GoDormant_AndReturnWithTheirState()
    {
        var editor = new EditorContext();
        var descriptor = new PanelDescriptor { Id = "p", Title = "P", Create = () => new PersistPanel() };
        editor.Panels.Register(descriptor);
        ((PersistPanel)editor.Panels.Open("p")).Count = 42;

        editor.Panels.Unregister("p");
        Assert.Empty(editor.Panels.OpenPanels);
        Assert.Null(editor.Commands.Find("panel.p"));
        var saved = Assert.Single(editor.Panels.Capture()); // dormant panels are still saved
        Assert.Equal("p", saved.Type);

        editor.Panels.Register(descriptor);
        Assert.Equal(42, ((PersistPanel)Assert.Single(editor.Panels.OpenPanels)).Count);
    }

    [Fact]
    public void RestoringUnknownPanels_KeepsThemForLater()
    {
        var editor = new EditorContext();
        editor.Panels.Restore([new PanelState("from.missing.extension", "from.missing.extension")]);

        Assert.Empty(editor.Panels.OpenPanels);
        Assert.Equal("from.missing.extension", Assert.Single(editor.Panels.Capture()).Type);
    }
}

public class ServiceTests
{
    [Fact]
    public void Selection_TracksActiveAndNotifies()
    {
        var editor = new EditorContext();
        var selection = (ISelection)editor.Selection;
        var changes = 0;
        selection.Changed += () => changes++;

        selection.Select("a");
        selection.Toggle("b");
        Assert.Equal(["a", "b"], selection.Objects);
        Assert.Equal("b", selection.Active);

        selection.Toggle("a");
        selection.Select((object?)null);
        Assert.Null(selection.Active);
        Assert.Equal(4, changes);
    }

    [Fact]
    public void Preferences_PersistToDisk_AndTolerateWrongTypes()
    {
        var dir = Path.Combine(Path.GetTempPath(), "geewiz-prefs-" + Guid.NewGuid().ToString("N"));
        try
        {
            var first = new EditorContext(dir);
            first.Preferences.Set("test.size", 12);
            first.Preferences.Set("test.list", new List<string> { "x" });

            var second = new EditorContext(dir);
            Assert.Equal(12, second.Preferences.Get("test.size", 0));
            Assert.Equal(["x"], second.Preferences.Get("test.list", new List<string>()));
            Assert.Equal("fallback", second.Preferences.Get("test.size", "fallback")); // wrong type
            Assert.Equal(5, second.Preferences.Get("missing", 5));
            Assert.True(second.Preferences.Remove("test.size"));
            Assert.False(second.Preferences.Contains("test.size"));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Events_IsolateFailingHandlers()
    {
        var editor = new EditorContext();
        var ran = false;
        ((IEditorEvents)editor.Events).Update += () => throw new Exception("boom");
        ((IEditorEvents)editor.Events).Update += () => ran = true;

        editor.Events.RaiseUpdate();
        Assert.True(ran);
    }
}

/// <summary>Loads the real HelloExtension sample DLL into a collectible context, uses it, unloads it.</summary>
public class ExtensionLoadingTests
{
    static string SampleDll()
    {
        var baseDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
        var configuration = Path.GetFileName(Path.GetDirectoryName(baseDir))!; // .../bin/<Config>/net10.0
        var root = new DirectoryInfo(baseDir);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Geewiz.sln"))) root = root.Parent;
        Assert.NotNull(root);
        var dll = Path.Combine(root.FullName, "samples", "HelloExtension", "bin", configuration, "net10.0", "HelloExtension.dll");
        Assert.True(File.Exists(dll), $"Sample extension not built: {dll}");
        return dll;
    }

    [Fact]
    public void LoadUseUnloadReload_ReleasesMemory_AndKeepsPanelState()
    {
        var editor = new EditorContext();
        var host = new ExtensionHost(editor);

        var extension = host.LoadFile(SampleDll());
        Assert.Equal(ExtensionState.Loaded, extension.State);
        Assert.Empty(extension.Errors);
        Assert.Equal("1.0.0", extension.Version);
        Assert.Equal(["hello.panel", "hello.planetInfo", "hello.planets"], extension.Panels);
        Assert.Contains("hello.logSelection", extension.Commands);
        Assert.Contains("HelloExtension.HelloCommands.SayHi", extension.Commands);

        UseExtensionEverywhere(editor);
        Assert.NotEmpty(editor.Selection.Objects);
        Assert.True(editor.Undo.CanUndo);

        host.Unload(extension);
        Assert.Empty(editor.Selection.Objects);           // selected Planet came from the extension
        Assert.False(editor.Undo.CanUndo);                // history ran extension code
        Assert.Null(editor.Commands.Find("hello.logSelection"));
        Assert.DoesNotContain(editor.Panels.Descriptors, d => d.Id.StartsWith("hello."));
        Assert.Contains(editor.Panels.DormantPanels, s => s.Type == "hello.panel");

        for (var i = 0; i < 20 && extension.State == ExtensionState.Unloading; i++) host.Tick();
        Assert.Equal(ExtensionState.Unloaded, extension.State); // not Leaked: nothing kept it alive

        var reloaded = host.LoadFile(SampleDll());
        Assert.Equal(ExtensionState.Loaded, reloaded.State);
        Assert.Contains("Clicked 1 times", DrawOpenPanel(editor, "hello.panel")); // [Persist] survived the reload
    }

    // Kept out of the test method so no local variable holds extension objects while we check unloading.
    [MethodImpl(MethodImplOptions.NoInlining)]
    static void UseExtensionEverywhere(EditorContext editor)
    {
        // (Debug builds keep temporaries alive until the method returns, so anything that touches
        // extension objects, even a command's delegate, must happen in here, not in the test method.)
        Assert.Equal(Shortcut.Parse("Cmd+Shift+H"), editor.Commands.Find("HelloExtension.HelloCommands.SayHi")!.Shortcut);

        var gui = new FakeGui { Click = { "Clicked 0 times", "Jupiter" } };

        foreach (var id in new[] { "hello.panel", "hello.planets", "hello.planetInfo" })
            if (!editor.Panels.IsOpen(id)) editor.Panels.Open(id);
        foreach (var panel in editor.Panels.OpenPanels) panel.OnGui(gui);

        var info = new FakeGui();
        editor.Panels.OpenPanels.Single(p => p.InstanceId == "hello.planetInfo").OnGui(info);
        Assert.Contains("Jupiter", info.Drawn);
        Assert.Contains("Radius: 69,911 km", info.Drawn);

        editor.Events.RaiseUpdate();

        // [MenuItem] with a Validate method: enabled only while something is selected.
        Assert.True(editor.Commands.TryExecute("HelloExtension.HelloCommands.ClearSelection"));
        Assert.Empty(editor.Selection.Objects);
        Assert.False(editor.Commands.TryExecute("HelloExtension.HelloCommands.ClearSelection"));

        // Leave an extension object selected, to check unloading drops it.
        editor.Panels.OpenPanels.Single(p => p.InstanceId == "hello.planets").OnGui(new FakeGui { Click = { "Mars" } });
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static List<string> DrawOpenPanel(EditorContext editor, string instanceId)
    {
        var gui = new FakeGui();
        editor.Panels.OpenPanels.Single(p => p.InstanceId == instanceId).OnGui(gui);
        return gui.Drawn;
    }

    [Fact]
    public void MissingFile_FailsCleanly()
    {
        var host = new ExtensionHost(new EditorContext());
        var extension = host.LoadFile("/nonexistent/Nope.dll");
        Assert.Equal(ExtensionState.Failed, extension.State);
        Assert.NotEmpty(extension.Errors);
    }
}
