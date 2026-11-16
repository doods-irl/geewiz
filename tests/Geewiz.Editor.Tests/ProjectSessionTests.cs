using Geewiz.Editor.Host;
using Geewiz.Projects;

namespace Geewiz.Editor.Tests;

public class ProjectSessionTests
{
    [Fact]
    public void Create_MakesAProjectInEitherForm_ThatOpens()
    {
        using var dir = new TempDir();
        var cache = Path.Combine(dir.Path, "cache");

        var folder = ProjectSession.Create("Folder Game", dir.Path, asArchive: false);
        var archive = ProjectSession.Create("Zip Game", dir.Path, asArchive: true);
        Assert.True(Directory.Exists(Path.Combine(folder, "Assets", "Editor")));
        Assert.True(Directory.Exists(Path.Combine(folder, "ProjectSettings")));
        Assert.True(File.Exists(Path.Combine(folder, ".gitignore")));
        Assert.EndsWith(".geewiz", archive);
        Assert.False(Directory.Exists(Path.Combine(dir.Path, "Zip Game"))); // no stray folder next to the file

        using var a = ProjectSession.Open(folder, cache);
        using var b = ProjectSession.Open(archive, cache);
        Assert.Equal(("Folder Game", false), (a.Name, a.IsArchive));
        Assert.Equal(("Zip Game", true), (b.Name, b.IsArchive));
        Assert.NotEqual(archive, b.Root); // edited in a working copy
        Assert.Throws<IOException>(() => ProjectSession.Create("Folder Game", dir.Path, asArchive: false));
    }

    [Fact]
    public void OpeningAnOldProject_UpgradesItsLayout()
    {
        using var dir = new TempDir();
        dir.Write("Editor/Old.cs", "class Old {}");

        using var session = ProjectSession.Open(dir.Path, Path.Combine(dir.Path, "..", "cache-" + Guid.NewGuid()));
        Assert.Equal(Path.GetFileName(dir.Path), session.Name);
        Assert.NotNull(ProjectManifest.TryLoad(dir.Path));
        Assert.True(File.Exists(Path.Combine(dir.Path, "Assets", "Editor", "Old.cs"))); // moved into Assets/
        Assert.False(Directory.Exists(Path.Combine(dir.Path, "Editor")));
        Assert.True(Directory.Exists(Path.Combine(dir.Path, "ProjectSettings")));
    }

    [Fact]
    public void ArchiveProjects_TrackUnsavedChanges_AndSaveOnClose()
    {
        using var dir = new TempDir();
        var cache = Path.Combine(dir.Path, "cache");
        var archive = ProjectSession.Create("Game", dir.Path, asArchive: true);

        var session = ProjectSession.Open(archive, cache);
        File.WriteAllText(Path.Combine(session.Root, "Assets", "Editor", "New.cs"), "class New {}");

        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!session.HasUnsavedChanges && DateTime.UtcNow < deadline)
        {
            session.Tick();
            Thread.Sleep(50);
        }
        Assert.True(session.HasUnsavedChanges); // noticed by the file watcher

        session.Close(); // saves into the .geewiz and removes the working copy
        Assert.False(Directory.Exists(session.Root));
        Assert.Contains(ProjectArchive.List(archive), l => l.StartsWith("Assets/Editor/New.cs"));
    }

    [Fact]
    public void Open_RejectsMissingFolders_AndNonProjectFiles()
    {
        using var dir = new TempDir();
        var cache = Path.Combine(dir.Path, "cache");
        Assert.Throws<DirectoryNotFoundException>(() => ProjectSession.Open(Path.Combine(dir.Path, "nope"), cache));

        var notAProject = Path.Combine(dir.Path, "x.geewiz");
        System.IO.Compression.ZipFile.CreateFromDirectory(dir.Write("stuff/a.txt", "a")[..^"/a.txt".Length], notAProject);
        Assert.Throws<InvalidDataException>(() => ProjectSession.Open(notAProject, cache));
    }
}

public class CliTests
{
    static (int Code, string Out, string Err) Run(params string[] args)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        var code = Cli.Run(args, output, error);
        return (code, output.ToString(), error.ToString());
    }

    [Fact]
    public void PackUnpackList_RoundTrip()
    {
        using var dir = new TempDir();
        var project = ProjectSession.Create("Game", dir.Path, asArchive: false);
        File.WriteAllText(Path.Combine(project, "Assets", "Editor", "Tool.cs"), "class Tool {}");
        var archive = Path.Combine(dir.Path, "Game.geewiz");

        Assert.Equal(0, Run("pack", project, archive).Code);
        var listing = Run("list", archive);
        Assert.Equal(0, listing.Code);
        Assert.Contains("Assets/Editor/Tool.cs  13 bytes", listing.Out);

        var unpacked = Path.Combine(dir.Path, "Unpacked");
        Assert.Equal(0, Run("unpack", archive, unpacked).Code);
        Assert.Equal(ProjectFiles.ContentHash(project), ProjectFiles.ContentHash(unpacked));
    }

    [Fact]
    public void Packages_ExportAndImport_RespectingOverwrite()
    {
        using var dir = new TempDir();
        var source = ProjectSession.Create("Source", dir.Path, asArchive: false);
        var target = ProjectSession.Create("Target", dir.Path, asArchive: false);
        File.WriteAllText(Path.Combine(source, "Assets", "Editor", "Tool.cs"), "new tool");
        File.WriteAllText(Path.Combine(target, "Assets", "Editor", "Tool.cs"), "old tool");
        File.WriteAllText(Path.Combine(source, "Assets", "a.txt"), "asset");
        var package = Path.Combine(dir.Path, "Tools.gwpkg");

        Assert.Equal(0, Run("export-package", source, package, "Assets").Code);

        var first = Run("import-package", package, target);
        Assert.Equal(0, first.Code);
        Assert.Contains("skipped (differs; use --overwrite): Assets/Editor/Tool.cs", first.Err);
        Assert.Equal("old tool", File.ReadAllText(Path.Combine(target, "Assets", "Editor", "Tool.cs")));
        Assert.Equal("asset", File.ReadAllText(Path.Combine(target, "Assets", "a.txt")));

        Assert.Equal(0, Run("import-package", package, target, "--overwrite").Code);
        Assert.Equal("new tool", File.ReadAllText(Path.Combine(target, "Assets", "Editor", "Tool.cs")));
    }

    [Fact]
    public void BadArguments_PrintUsage_AndErrorsAreReported()
    {
        Assert.Equal(2, Run("pack").Code);
        var missing = Run("unpack", "/nonexistent.geewiz", "/tmp/x");
        Assert.Equal(1, missing.Code);
        Assert.StartsWith("error:", missing.Err);
        Assert.True(Cli.IsCommand(["list", "x"]));
        Assert.False(Cli.IsCommand(["--project", "x"]));
    }

    [Fact]
    public void APlainPathArgument_OpensThatProject()
    {
        Assert.Equal("/tmp/Game.geewiz", EditorOptions.Parse(["/tmp/Game.geewiz"]).ProjectPath);
    }
}

public class PackagePanelTests
{
    [Fact]
    public void ImportPanel_PreviewsAPackage_AndImportsTheCheckedFiles()
    {
        using var dir = new TempDir();
        var source = ProjectSession.Create("Source", dir.Path, asArchive: false);
        var target = ProjectSession.Create("Target", dir.Path, asArchive: false);
        File.WriteAllText(Path.Combine(source, "Assets", "Editor", "Tool.cs"), "class Tool {}");
        var package = Path.Combine(dir.Path, "Tool.gwpkg");
        Package.Export(source, Package.ResolveSelection(source, ["Assets/Editor"]), package, "Tool");

        var editor = new EditorContext();
        editor.Project.Session = ProjectSession.Open(target, Path.Combine(dir.Path, "cache"));
        PackagePanels.Register(editor, action => action());
        PackagePanels.OpenImport(editor)(package);
        var panel = editor.Panels.OpenPanels.Single(p => p.InstanceId == PackagePanels.ImportId);

        var preview = new FakeGui();
        panel.OnGui(preview);
        Assert.Contains("Tool", preview.Drawn);
        Assert.Contains("1 new, 0 changed, 0 already in the project", preview.Drawn);
        Assert.Contains(preview.Drawn, d => d.Contains("Only import packages you trust"));

        panel.OnGui(new FakeGui { Click = { "Import 1 file" } });
        Assert.Equal("class Tool {}", File.ReadAllText(Path.Combine(target, "Assets", "Editor", "Tool.cs")));
    }
}
