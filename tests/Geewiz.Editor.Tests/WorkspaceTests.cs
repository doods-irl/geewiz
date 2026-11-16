using Geewiz.Editor.Host;
using Geewiz.Editor.Host.Layout;
using Geewiz.Editor.Host.Panels;

namespace Geewiz.Editor.Tests;

public class PanelManagerTests
{
    sealed class TestPanel : EditorPanel
    {
        public int Opened, Closed;
        protected internal override void OnOpen() => Opened++;
        protected internal override void OnClose() => Closed++;
        protected internal override void OnGui(Gui gui) { }
    }

    static (EditorContext Editor, List<TestPanel> Created) Setup()
    {
        var editor = new EditorContext();
        var created = new List<TestPanel>();
        editor.Panels.Register(new PanelDescriptor
        {
            Id = "single", Title = "Single", OpenByDefault = true,
            Create = () => { var p = new TestPanel(); created.Add(p); return p; },
        });
        editor.Panels.Register(new PanelDescriptor
        {
            Id = "multi", Title = "Multi", AllowMultiple = true,
            Create = () => { var p = new TestPanel(); created.Add(p); return p; },
        });
        return (editor, created);
    }

    [Fact]
    public void SingleInstance_OpenTwice_ReturnsTheSamePanel()
    {
        var (editor, created) = Setup();
        var first = editor.Panels.Open("single");
        var second = editor.Panels.Open("single");

        Assert.Same(first, second);
        Assert.Single(created);
        Assert.Equal("single", first.InstanceId);
        Assert.Equal(1, created[0].Opened);
    }

    [Fact]
    public void MultiInstance_GetsLowestFreeInstanceNumber()
    {
        var (editor, _) = Setup();
        var a = editor.Panels.Open("multi");
        var b = editor.Panels.Open("multi");
        Assert.Equal(["multi#1", "multi#2"], new[] { a.InstanceId, b.InstanceId });

        editor.Panels.Close(a);
        Assert.Equal("multi#1", editor.Panels.Open("multi").InstanceId);
    }

    [Fact]
    public void Register_GeneratesAToggleCommand()
    {
        var (editor, created) = Setup();
        var toggle = editor.Commands.Find(PanelManager.ToggleCommandId("single"))!;
        Assert.Equal("Window/Single", toggle.MenuPath);

        editor.Commands.TryExecute(toggle.Id);
        Assert.True(editor.Panels.IsOpen("single"));
        Assert.True(toggle.IsChecked!());

        editor.Panels.OpenPanels.Single().IsFocused = true; // toggling closes a focused panel (an unfocused one is brought forward)
        editor.Commands.TryExecute(toggle.Id);
        Assert.False(editor.Panels.IsOpen("single"));
        Assert.Equal(1, created[0].Closed);
    }

    [Fact]
    public void Register_RejectsBadOrDuplicateIds()
    {
        var (editor, _) = Setup();
        Assert.Throws<InvalidOperationException>(() =>
            editor.Panels.Register(new PanelDescriptor { Id = "single", Title = "x", Create = () => new TestPanel() }));
        Assert.Throws<ArgumentException>(() =>
            editor.Panels.Register(new PanelDescriptor { Id = "a#b", Title = "x", Create = () => new TestPanel() }));
    }

    [Fact]
    public void CaptureAndRestore_PreserveInstanceIds_AndSkipUnknownPanels()
    {
        var (editor, created) = Setup();
        editor.Panels.Open("single");
        editor.Panels.Open("multi");
        editor.Panels.Open("multi");
        var state = editor.Panels.Capture();
        state.Add(new PanelState("not.installed", "not.installed"));

        editor.Panels.Restore(state);

        Assert.Equal(["single", "multi#1", "multi#2"], editor.Panels.OpenPanels.Select(p => p.InstanceId));
        Assert.All(created.Take(3), p => Assert.Equal(1, p.Closed));
    }

    [Fact]
    public void OpenNewDefaults_AddsOnlyDefaultPanelsTheWorkspaceNeverKnew()
    {
        var (editor, _) = Setup();
        editor.Panels.Register(new PanelDescriptor { Id = "brand.new", Title = "New", OpenByDefault = true, Create = () => new TestPanel() });

        // "single" was known (the user closed it on purpose); "brand.new" arrived with an update.
        var added = editor.Panels.OpenNewDefaults(["single", "multi"]);

        Assert.Equal(["brand.new"], added);
        Assert.False(editor.Panels.IsOpen("single"));
        Assert.Empty(editor.Panels.OpenNewDefaults(["single", "multi", "brand.new"]));
    }

    [Fact]
    public void OpenDefaults_ReplacesOpenPanels()
    {
        var (editor, _) = Setup();
        editor.Panels.Open("multi");
        editor.Panels.OpenDefaults();
        Assert.Equal(["single"], editor.Panels.OpenPanels.Select(p => p.InstanceId));
    }

    [Fact]
    public void WindowName_KeepsLayoutIdentityWhenTitleChanges()
    {
        var (editor, _) = Setup();
        var panel = editor.Panels.Open("multi");
        Assert.Equal("Multi###multi#1", PanelManager.WindowName(panel));
    }
}

public sealed class WorkspaceStoreTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "geewiz-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    static WorkspaceState Sample() => new()
    {
        Panels = [new PanelState("geewiz.welcome", "geewiz.welcome"), new PanelState("x", "x#2")],
        ImGuiIni = "[Window][Welcome]\nPos=0,0\n",
        Zones = new() { [DockZone.Center] = 0x1234, [DockZone.Right] = 0xBEEF },
    };

    [Fact]
    public void Workspace_RoundTrips()
    {
        var store = new WorkspaceStore(_dir);
        Assert.Null(store.LoadWorkspace());

        store.SaveWorkspace(Sample());
        var loaded = store.LoadWorkspace()!;

        Assert.Equal(Sample().Panels, loaded.Panels);
        Assert.Equal(Sample().ImGuiIni, loaded.ImGuiIni);
        Assert.Equal(0xBEEFu, loaded.Zones[DockZone.Right]);
    }

    [Fact]
    public void Layouts_SaveListLoadDelete()
    {
        var store = new WorkspaceStore(_dir);
        store.SaveLayout("Wide", Sample());
        store.SaveLayout("animation", Sample());

        Assert.Equal(["animation", "Wide"], store.ListLayouts());
        Assert.NotNull(store.LoadLayout("Wide"));
        Assert.True(store.DeleteLayout("Wide"));
        Assert.False(store.DeleteLayout("Wide"));
        Assert.Equal(["animation"], store.ListLayouts());
    }

    [Fact]
    public void CorruptOrFutureFiles_AreIgnored()
    {
        var store = new WorkspaceStore(_dir);
        Directory.CreateDirectory(_dir);
        File.WriteAllText(store.WorkspacePath, "{ not json");
        Assert.Null(store.LoadWorkspace());

        File.WriteAllText(store.WorkspacePath, """{ "Version": 99 }""");
        Assert.Null(store.LoadWorkspace());
    }

    [Theory]
    [InlineData("  My Layout ", "My Layout")]
    [InlineData("", null)]
    [InlineData("../escape", null)]
    [InlineData(".hidden", null)]
    [InlineData("a:b", null)]
    public void ValidateLayoutName(string input, string? expected) =>
        Assert.Equal(expected, WorkspaceStore.ValidateLayoutName(input, out _));
}

public class EditorOptionsTests
{
    [Fact]
    public void Parse_ReadsDevHooks()
    {
        var o = EditorOptions.Parse(["--settings-dir", "/tmp/gw", "--exec", "a, b", "--exec", "c", "--capture", "/tmp/x.bmp"]);
        Assert.Equal("/tmp/gw", o.SettingsDirectory);
        Assert.Equal("/tmp/x.bmp", o.CapturePath);
        Assert.Equal(2, o.ExecSteps.Count);
        Assert.Equal(["a", "b"], o.ExecSteps[0]);
        Assert.True(o.SaveWorkspaceOnExit);
    }

    [Fact]
    public void CaptureWithoutSettingsDir_NeverTouchesTheUsersWorkspace() =>
        Assert.False(EditorOptions.Parse(["--capture", "x.bmp"]).SaveWorkspaceOnExit);

    [Fact]
    public void Parse_RejectsUnknownOrIncompleteArgs()
    {
        Assert.Throws<ArgumentException>(() => EditorOptions.Parse(["--nope"]));
        Assert.Throws<ArgumentException>(() => EditorOptions.Parse(["--exec"]));
    }
}
