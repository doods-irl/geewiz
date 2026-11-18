using System.Runtime.CompilerServices;
using Geewiz.Core;
using Geewiz.Editor.Host;
using Geewiz.Editor.Host.Extensions;
using Geewiz.Editor.Host.Scripting;
using Geewiz.Scripting;

namespace Geewiz.Editor.Tests;

public sealed class TempDir : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "geewiz-" + Guid.NewGuid().ToString("N"));

    public TempDir() => Directory.CreateDirectory(Path);

    public string Write(string relative, string contents)
    {
        var file = System.IO.Path.Combine(Path, relative);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
        File.WriteAllText(file, contents);
        return file;
    }

    public void Dispose()
    {
        if (Directory.Exists(Path)) Directory.Delete(Path, recursive: true);
    }
}

public class ScriptCompilerTests
{
    internal static ScriptCompiler Compiler() =>
        new([typeof(Log).Assembly.Location, typeof(Scene).Assembly.Location, typeof(EditorPanel).Assembly.Location, typeof(Builtins.MemberEditor).Assembly.Location]);

    [Fact]
    public void CompilesScriptsAgainstTheEditorApi_WithImplicitUsings()
    {
        using var dir = new TempDir();
        var file = dir.Write("Panel.cs", """
            [Panel("From Script")]
            public sealed class ScriptPanel : EditorPanel
            {
                [Persist] List<string> _items = [];
                protected override void OnGui(Gui gui) => gui.Text($"{_items.Count} items, {Vector2.One}");
            }
            """);

        var result = Compiler().Compile("Scripts.Test", [file]);

        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        Assert.NotNull(result.Image);
        Assert.NotNull(result.Pdb);
    }

    [Fact]
    public void ReportsErrors_WithFileLineAndColumn()
    {
        using var dir = new TempDir();
        var file = dir.Write("Broken.cs", "public class Broken\n{\n    int x = \"text\";\n}\n");

        var result = Compiler().Compile("Scripts.Test", [file]);

        Assert.False(result.Success);
        Assert.Null(result.Image);
        var error = Assert.Single(result.Diagnostics, d => d.Severity == ScriptSeverity.Error);
        Assert.Equal("CS0029", error.Id);
        Assert.Equal(file, error.File);
        Assert.Equal(3, error.Line);
        Assert.Equal(13, error.Column);
        Assert.StartsWith("Broken.cs(3,13): error CS0029:", error.ToString());
    }

    [Fact]
    public void ScriptsCannotReachEditorInternals()
    {
        using var dir = new TempDir();
        var file = dir.Write("Sneaky.cs", "public class Sneaky { object o = typeof(ImGuiNET.ImGui); object p = typeof(Geewiz.Editor.Host.EditorShell); }");

        var result = Compiler().Compile("Scripts.Test", [file]);

        Assert.False(result.Success);
        Assert.Equal(2, result.ErrorCount);
    }

    [Fact]
    public void UnreadableFiles_AreErrors()
    {
        var result = Compiler().Compile("Scripts.Test", ["/nonexistent/Missing.cs"]);
        Assert.False(result.Success);
        Assert.Contains(result.Diagnostics, d => d.Id == "GW0001");
    }
}

/// <summary>
/// Drives the real script host headlessly: compile, load, hot reload with [Persist] state, errors keeping
/// the last good build, per-folder isolation, file watching, and memory release of replaced builds.
/// </summary>
[Collection("Prefabs")] // loading a game build sets the shared ScriptTypes and ScriptDebugger
public class ScriptHostTests
{
    const string CounterV1 = """
        [Panel("Counter", Id = "test.counter")]
        public sealed class Counter : EditorPanel
        {
            [Persist] int _count;
            protected override void OnGui(Gui gui)
            {
                gui.Text("version 1");
                if (gui.Button($"Count {_count}")) _count++;
            }
        }
        """;

    static string CounterV2 => CounterV1.Replace("version 1", "version 2");

    sealed class Harness : IDisposable
    {
        public readonly TempDir Dir = new();
        public readonly EditorContext Editor = new();
        public readonly ExtensionHost Extensions;
        public readonly ScriptHost Scripts;

        public Harness()
        {
            ScriptHost.Debounce = TimeSpan.FromMilliseconds(30);
            Extensions = new ExtensionHost(Editor);
            Scripts = new ScriptHost(Extensions, ScriptCompilerTests.Compiler());
        }

        public string Write(string relative, string contents) => Dir.Write(Path.Combine("Assets", "Editor", relative), contents);

        /// <summary>Ticks like the editor's frame loop until nothing is compiling (or the condition holds).</summary>
        public void Settle(Func<bool>? until = null, int timeoutMs = 30_000)
        {
            var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (DateTime.UtcNow < deadline)
            {
                Scripts.Tick();
                Extensions.Tick();
                if (until is null ? !Scripts.IsBusy : until()) return;
                Thread.Sleep(15);
            }
            Assert.Fail("Timed out waiting for scripts.");
        }

        public ScriptUnit Unit(string name) => Scripts.Units.Single(u => u.Name == name);

        public void Dispose()
        {
            Scripts.Dispose();
            Dir.Dispose();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static List<string> DrawPanel(EditorContext editor, string id, params string[] click)
    {
        var gui = new FakeGui();
        foreach (var label in click) gui.Click.Add(label);
        var panel = editor.Panels.OpenPanels.SingleOrDefault(p => p.InstanceId == id) ?? editor.Panels.Open(id);
        panel.OnGui(gui);
        return gui.Drawn;
    }

    [Fact]
    public void EditingAScript_HotReloadsItsPanel_KeepingState_AndReleasingTheOldBuild()
    {
        using var h = new Harness();
        h.Write("Counter.cs", CounterV1);
        h.Scripts.OpenProject(h.Dir.Path);
        h.Settle();

        Assert.Equal(ScriptUnitState.Ready, h.Unit("Editor").State);
        DrawPanel(h.Editor, "test.counter", "Count 0");
        DrawPanel(h.Editor, "test.counter", "Count 1");
        var firstBuild = h.Unit("Editor").Extension!;

        h.Write("Counter.cs", CounterV2);
        h.Scripts.RecompileAll();
        h.Settle();

        var drawn = DrawPanel(h.Editor, "test.counter");
        Assert.Contains("version 2", drawn);
        Assert.Contains("Count 2", drawn); // [Persist] survived the reload

        h.Settle(until: () => firstBuild.State != ExtensionState.Unloading);
        Assert.Equal(ExtensionState.Unloaded, firstBuild.State); // not Leaked
    }

    [Fact]
    public void CompileErrors_KeepTheLastGoodBuildRunning()
    {
        using var h = new Harness();
        h.Write("Counter.cs", CounterV1);
        h.Scripts.OpenProject(h.Dir.Path);
        h.Settle();

        var file = h.Write("Counter.cs", CounterV1.Replace("_count++;", "_count++")); // missing semicolon
        h.Scripts.RecompileAll();
        h.Settle();

        var unit = h.Unit("Editor");
        Assert.Equal(ScriptUnitState.Failed, unit.State);
        var error = Assert.Single(unit.Diagnostics, d => d.Severity == ScriptSeverity.Error);
        Assert.Equal(file, error.File);
        Assert.Equal(ExtensionState.Loaded, unit.Extension!.State);
        Assert.Contains("version 1", DrawPanel(h.Editor, "test.counter"));
        Assert.Equal(1, h.Scripts.ErrorCount);

        h.Write("Counter.cs", CounterV2);
        h.Scripts.RecompileAll();
        h.Settle();
        Assert.Equal(ScriptUnitState.Ready, h.Unit("Editor").State);
        Assert.Contains("version 2", DrawPanel(h.Editor, "test.counter"));
    }

    [Fact]
    public void Subfolders_CompileSeparately_SoOneBrokenFolderDoesntBlockOthers()
    {
        using var h = new Harness();
        h.Write("Good/Good.cs", "public static class Good { [MenuItem(\"Tools/Good\")] static void Run() { } }");
        h.Write("Bad/Bad.cs", "public static class Bad { oops }");
        h.Scripts.OpenProject(h.Dir.Path);
        h.Settle();

        Assert.Equal(ScriptUnitState.Ready, h.Unit("Editor.Good").State);
        Assert.Equal(ScriptUnitState.Failed, h.Unit("Editor.Bad").State);
        Assert.NotNull(h.Editor.Commands.Find("Good.Run"));
        Assert.Empty(h.Unit("Editor").Files); // the root unit has no files of its own
    }

    [Fact]
    public void DeletingAScript_RemovesWhatItContributed()
    {
        using var h = new Harness();
        var file = h.Write("Counter.cs", CounterV1);
        h.Scripts.OpenProject(h.Dir.Path);
        h.Settle();
        Assert.Contains(h.Editor.Panels.Descriptors, d => d.Id == "test.counter");

        File.Delete(file);
        h.Scripts.RecompileAll();
        h.Settle();

        Assert.DoesNotContain(h.Editor.Panels.Descriptors, d => d.Id == "test.counter");
        Assert.Null(h.Unit("Editor").Extension);
    }

    [Fact]
    public void SavingAFile_IsPickedUpByTheWatcher()
    {
        using var h = new Harness();
        h.Scripts.OpenProject(h.Dir.Path);
        h.Settle();
        Assert.DoesNotContain(h.Editor.Panels.Descriptors, d => d.Id == "test.counter");

        h.Write("Counter.cs", CounterV1); // no RecompileAll: the file watcher has to notice
        h.Settle(until: () => h.Editor.Panels.Descriptors.Any(d => d.Id == "test.counter"), timeoutMs: 15_000);
    }

    [Fact]
    public void SampleProject_Compiles()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Geewiz.sln"))) root = root.Parent;
        var sampleEditor = Path.Combine(root!.FullName, "samples", "SampleProject", "Assets", "Editor");

        foreach (var folder in new[] { sampleEditor, Path.Combine(sampleEditor, "Tools") })
        {
            var files = Directory.GetFiles(folder, "*.cs");
            var result = ScriptCompilerTests.Compiler().Compile("Scripts.Sample", files);
            Assert.True(result.Success, string.Join("\n", result.Diagnostics));
            Assert.Empty(result.Diagnostics);
        }
    }
}
