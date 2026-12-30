using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;
using Geewiz.Editor.Host.Extensions;
using Geewiz.Scripting;

namespace Geewiz.Editor.Tests;

/// <summary>What a built game is made of, and what can be left out of it.</summary>
public sealed class BuildReportTests : IDisposable
{
    readonly TempDir _project = new(), _out = new(), _engine = new(), _copy = new();

    public BuildReportTests()
    {
        _project.Write("project.json", "{\"name\":\"Small\"}");
        _project.Write("Assets/Used.png", new string('u', 5000));
        _project.Write("Assets/Twin.png", new string('u', 5000));
        _project.Write("Assets/Old/Lost.wav", new string('l', 9000));
        _project.Write("Assets/Old/Lost.wav.meta", "{}");
        _project.Write("Assets/Older.txt", "stays");
        _project.Write("Assets/Main.scene", "{\"texture\":\"Assets/Used.png\", \"other\":\"Assets/Twin.png\"}");
        _engine.Write("Geewiz.Editor.dll", "x");
        _engine.Write("Geewiz.Editor.xml", "docs");
        _engine.Write("settings.xml", "kept: it documents nothing");
        _engine.Write("glslangValidator", "x"); _engine.Write("glslangValidator.exe", "x"); _engine.Write("glslc", "x"); _engine.Write("glslc.exe", "x");
        _engine.Write("fr/Compiler.resources.dll", "x");
        foreach (var system in new[] { "linux-x64", "linux-arm64", "win-x64", "win-arm64", "osx", "osx-arm64", "osx-x64", "ios" }) _engine.Write($"runtimes/{system}/native/lib.bin", "x");
        foreach (var name in new[] { "libthing.so", "libthing.so.1", "libthing.so.1.2" }) _engine.Write(name, new string('s', 3000));
        _engine.Write("libthing.so.old", new string('o', 3000));
        // The same with the odd one first both by name and by when it was written: the order a disk lists them in must not matter.
        _engine.Write("libzed.so.0ld", new string('o', 3000));
        foreach (var name in new[] { "libzed.so.1.2", "libzed.so.1", "libzed.so" }) _engine.Write(name, new string('z', 3000));
    }

    public void Dispose() { _project.Dispose(); _out.Dispose(); _engine.Dispose(); _copy.Dispose(); }

    string Build(bool own = true) => GameBuilder.Build(_project.Path, "Small", null, _out.Path, _engine.Path, own);

    [Fact]
    public void ABuildWithItsOwnRuntime_CarriesOnlyWhatThisSystemUses()
    {
        var engine = Path.Combine(Build(), "Engine");
        var systems = Directory.GetDirectories(Path.Combine(engine, "runtimes")).Select(Path.GetFileName).ToList();
        Assert.DoesNotContain("ios", systems);
        Assert.InRange(systems.Count, 1, 2);
        Assert.False(File.Exists(Path.Combine(engine, "Geewiz.Editor.xml")));
        Assert.True(File.Exists(Path.Combine(engine, "settings.xml")));
        Assert.False(Directory.Exists(Path.Combine(engine, "fr")));
        if (OperatingSystem.IsLinux())
        {
            Assert.Equal("libthing.so.1.2", new FileInfo(Path.Combine(engine, "libthing.so")).LinkTarget);
            Assert.Equal(new string('s', 3000), File.ReadAllText(Path.Combine(engine, "libthing.so.1")));
            Assert.Null(new FileInfo(Path.Combine(engine, "libthing.so.old")).LinkTarget);      // as long, but not the same
            Assert.Equal("libzed.so.1.2", new FileInfo(Path.Combine(engine, "libzed.so")).LinkTarget);
            Assert.Null(new FileInfo(Path.Combine(engine, "libzed.so.0ld")).LinkTarget);
        }
        // One that uses the player's .NET can be taken to another system: everything stays.
        Assert.Equal(8, Directory.GetDirectories(Path.Combine(Build(own: false), "Engine", "runtimes")).Length);
    }

    [Fact]
    public void LeftOutFiles_StayInTheProject_ButNotInTheBuild()
    {
        var editor = new EditorContext();
        LeftOut.Set(editor, _project.Path, ["Assets/Old/Lost.wav"], true);
        FlowFiles.SaveStart(_project.Path, "Assets/Main.scene");
        Assert.Equal(["Assets/Old/Lost.wav"], LeftOut.Load(_project.Path));     // settings beside it are kept, both ways round
        var game = Path.Combine(Build(own: false), "Game", "Assets");
        Assert.False(File.Exists(Path.Combine(game, "Old", "Lost.wav")));
        Assert.False(File.Exists(Path.Combine(game, "Old", "Lost.wav.meta")));
        Assert.True(File.Exists(Path.Combine(game, "Older.txt")));
        Assert.True(File.Exists(Path.Combine(_project.Path, "Assets", "Old", "Lost.wav")));
        Assert.Equal("Assets/Main.scene", FlowFiles.LoadStart(_project.Path));
        editor.Undo.Undo();
        Assert.Empty(LeftOut.Load(_project.Path));

        Assert.True(LeftOut.Covers(["Assets/Old"], "Assets/Old/Lost.wav"));
        Assert.False(LeftOut.Covers(["Assets/Old"], "Assets/Older.txt"));
    }

    [Fact]
    public void TheReport_CountsKinds_FindsTwins_AndComparesBuilds()
    {
        var first = BuildReport.Of(Build(), "Small");
        Assert.Equal(first.Files.Sum(f => f.Size), first.Total);
        Assert.Equal(10_000, first.ByKind().Single(k => k.Kind == "Textures").Size);
        Assert.Contains(first.ByKind(), k => k.Kind == ".NET runtime");
        Assert.Equal(["Assets/Twin.png", "Assets/Used.png"], BuildReport.Duplicates(_project.Path, first.Files).Single().Paths);

        first.Made = first.Made.AddSeconds(-5);
        first.Save(_project.Path);
        _project.Write("Assets/Used.png", new string('u', 7000));
        _project.Write("Assets/New.png", new string('n', 100));
        File.Delete(Path.Combine(_project.Path, "Assets", "Old", "Lost.wav"));
        var second = BuildReport.Of(Build(), "Small");
        second.Save(_project.Path);
        var saved = BuildReport.Saved(_project.Path);
        Assert.Equal(2, saved.Count);
        var changes = BuildReport.Load(saved[0])!.Since(BuildReport.Load(saved[1])!);
        Assert.Equal([("Assets/Old/Lost.wav", 9000, 0), ("Assets/Used.png", 5000, 7000), ("Assets/New.png", 0, 100)], changes.Where(c => c.Path.StartsWith("Assets/")));
        Assert.Equal(("999 B", "1 KB", "1.5 MB", "-2.0 MB", "1.20 GB"), (BuildReport.Size(999), BuildReport.Size(1000), BuildReport.Size(1_500_000), BuildReport.Size(-2_000_000), BuildReport.Size(1_200_000_000)));

        for (var i = 0; i < 25; i++) new BuildReport { Made = DateTime.Now.AddMinutes(i + 1) }.Save(_project.Path);
        Assert.Equal(20, BuildReport.Saved(_project.Path).Count);
    }

    [Fact]
    public void ThePanel_ShowsTheLastBuild_AndLeavesUnusedFilesOut()
    {
        var editor = new EditorContext();
        editor.Project.Session = ProjectSession.Open(_project.Path, _copy.Path);
        new ExtensionHost(editor).LoadBuiltin(typeof(HierarchyPanel).Assembly, "Standard");
        var panel = editor.Panels.Open("geewiz.buildReport");
        FakeGui Draw(int page, params string[] clicks)
        {
            var gui = new FakeGui { SelectTab = page };
            foreach (var click in clicks) gui.Click.Add(click);
            panel.OnGui(gui);
            return gui;
        }
        Assert.Contains(Draw(0).Drawn, t => t.Contains("File > Build Game"));
        BuildReport.Of(Build(), "Small", 2).Save(_project.Path);
        editor.Panels.Close(panel);
        panel = editor.Panels.Open("geewiz.buildReport");
        Assert.Contains(Draw(0).Drawn, t => t.StartsWith("Textures: 10 KB"));
        Draw(3);
        Assert.Contains(Draw(3).Drawn, t => t.Contains("Lost.wav"));
        Draw(3, "Leave Out");
        Assert.Equal(["Assets/Old/Lost.wav"], LeftOut.Load(_project.Path));
        Draw(3, "Put Back");
        Assert.Empty(LeftOut.Load(_project.Path));
    }
}
