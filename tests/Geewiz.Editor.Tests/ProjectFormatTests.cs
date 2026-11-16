using System.IO.Compression;
using Geewiz.Projects;

namespace Geewiz.Editor.Tests;

public class ProjectArchiveTests
{
    static TempDir MakeProject()
    {
        var dir = new TempDir();
        new ProjectManifest { Name = "Demo", Id = "abc" }.Save(dir.Path);
        dir.Write("Editor/Tool.cs", "class Tool {}");
        dir.Write("Assets/Textures/a.txt", "pixels");
        dir.Write(".gitignore", "Library/\n");
        dir.Write(".git/HEAD", "ref: refs/heads/main");
        dir.Write("Library/cache.bin", "derived");
        dir.Write("Editor/bin/Debug/x.dll", "build output");
        dir.Write(".DS_Store", "finder");
        Directory.CreateDirectory(Path.Combine(dir.Path, "Assets", "Empty"));
        return dir;
    }

    [Fact]
    public void Enumerate_KeepsContent_SkipsVersionControlCacheAndClutter()
    {
        using var project = MakeProject();
        Assert.Equal([".gitignore", "Assets/Textures/a.txt", "Editor/Tool.cs", "project.json"], ProjectFiles.Enumerate(project.Path));
        Assert.Equal(["Assets/Empty/"], ProjectFiles.EmptyFolders(project.Path));
    }

    [Fact]
    public void Pack_IsDeterministic_RegardlessOfTimestamps()
    {
        using var project = MakeProject();
        using var output = new TempDir();
        var first = Path.Combine(output.Path, "a.geewiz");
        var second = Path.Combine(output.Path, "b.geewiz");

        var hash1 = ProjectArchive.Pack(project.Path, first);
        File.SetLastWriteTimeUtc(Path.Combine(project.Path, "Editor", "Tool.cs"), DateTime.UtcNow.AddDays(-3));
        var hash2 = ProjectArchive.Pack(project.Path, second);

        Assert.Equal(hash1, hash2);
        Assert.Equal(File.ReadAllBytes(first), File.ReadAllBytes(second));

        using var zip = ZipFile.OpenRead(first);
        Assert.Equal("project.json", zip.Entries[0].FullName); // the manifest leads, so tools can sniff the type
        Assert.DoesNotContain(zip.Entries, e => e.FullName.Contains("Library") || e.FullName.Contains(".git/"));
    }

    [Fact]
    public void PackThenUnpack_RoundTripsContentAndEmptyFolders()
    {
        using var project = MakeProject();
        using var output = new TempDir();
        var archive = Path.Combine(output.Path, "Demo.geewiz");
        ProjectArchive.Pack(project.Path, archive);

        var unpacked = Path.Combine(output.Path, "Unpacked");
        ProjectArchive.Unpack(archive, unpacked);

        Assert.Equal(ProjectFiles.ContentHash(project.Path), ProjectFiles.ContentHash(unpacked));
        Assert.True(Directory.Exists(Path.Combine(unpacked, "Assets", "Empty")));
        Assert.Equal("Demo", ProjectManifest.TryLoad(unpacked)!.Name);
    }

    [Fact]
    public void Unpack_RejectsPathsThatEscapeTheFolder()
    {
        using var output = new TempDir();
        var evil = Path.Combine(output.Path, "evil.geewiz");
        using (var zip = ZipFile.Open(evil, ZipArchiveMode.Create))
        {
            using (var w = new StreamWriter(zip.CreateEntry("project.json").Open())) w.Write("""{"name":"x"}""");
            using (var w = new StreamWriter(zip.CreateEntry("../outside.txt").Open())) w.Write("gotcha");
        }

        Assert.Throws<InvalidDataException>(() => ProjectArchive.Unpack(evil, Path.Combine(output.Path, "dest")));
        Assert.False(File.Exists(Path.Combine(output.Path, "outside.txt")));
    }

    [Theory]
    [InlineData("Assets/a.txt", true)]
    [InlineData("../a.txt", false)]
    [InlineData("/etc/passwd", false)]
    [InlineData("C:/x", false)]
    [InlineData("Assets/../../a", false)]
    [InlineData("Assets\\a.txt", false)]
    public void SafeCombine_OnlyAllowsPathsInsideTheRoot(string relative, bool allowed) =>
        Assert.Equal(allowed, ProjectFiles.SafeCombine("/project", relative) is not null);

    [Fact]
    public void ContentHash_ChangesWithContent_NotWithTimestamps()
    {
        using var project = MakeProject();
        var before = ProjectFiles.ContentHash(project.Path);
        File.SetLastWriteTimeUtc(Path.Combine(project.Path, "project.json"), DateTime.UtcNow.AddYears(-1));
        Assert.Equal(before, ProjectFiles.ContentHash(project.Path));

        project.Write("Editor/Tool.cs", "class Tool { int x; }");
        Assert.NotEqual(before, ProjectFiles.ContentHash(project.Path));
    }

    [Fact]
    public void List_ShowsEntriesForGitDiffs()
    {
        using var project = MakeProject();
        using var output = new TempDir();
        var archive = Path.Combine(output.Path, "Demo.geewiz");
        ProjectArchive.Pack(project.Path, archive);

        var lines = ProjectArchive.List(archive).ToList();
        Assert.Contains(lines, l => l.StartsWith("Editor/Tool.cs  13 bytes  "));
        Assert.Contains("Assets/Empty/", lines);
    }
}

public class WorkingCopyTests
{
    static (TempDir Dir, string Archive, string Cache) Setup()
    {
        var dir = new TempDir();
        var project = Path.Combine(dir.Path, "src");
        Directory.CreateDirectory(project);
        new ProjectManifest { Name = "Demo" }.Save(project);
        File.WriteAllText(Path.Combine(project, "notes.txt"), "v1");
        var archive = Path.Combine(dir.Path, "Demo.geewiz");
        ProjectArchive.Pack(project, archive);
        return (dir, archive, Path.Combine(dir.Path, "cache"));
    }

    [Fact]
    public void EditThenSave_UpdatesTheArchive_AndCloseCleansUp()
    {
        var (dir, archive, cache) = Setup();
        using var _ = dir;

        var copy = WorkingCopy.Open(archive, cache);
        Assert.False(copy.HasUnsavedChanges());
        Assert.False(copy.Save()); // nothing to save: the archive isn't rewritten

        File.WriteAllText(Path.Combine(copy.Directory, "notes.txt"), "v2");
        Assert.True(copy.HasUnsavedChanges());
        Assert.True(copy.Save());
        Assert.False(copy.HasUnsavedChanges());

        copy.Close();
        Assert.False(Directory.Exists(copy.Directory));

        using var reopened = WorkingCopy.Open(archive, cache);
        Assert.Equal("v2", File.ReadAllText(Path.Combine(reopened.Directory, "notes.txt")));
    }

    [Fact]
    public void UnsavedChanges_AreRecoveredAfterACrash()
    {
        var (dir, archive, cache) = Setup();
        using var _ = dir;

        var copy = WorkingCopy.Open(archive, cache);
        File.WriteAllText(Path.Combine(copy.Directory, "notes.txt"), "unsaved");
        copy.Dispose(); // the editor stopped without saving or closing

        using var reopened = WorkingCopy.Open(archive, cache);
        Assert.True(reopened.Recovered);
        Assert.True(reopened.HasUnsavedChanges());
        Assert.Equal("unsaved", File.ReadAllText(Path.Combine(reopened.Directory, "notes.txt")));
    }

    [Fact]
    public void IfTheArchiveChangedToo_UnsavedChangesAreSetAside_NotLost()
    {
        var (dir, archive, cache) = Setup();
        using var _ = dir;

        var copy = WorkingCopy.Open(archive, cache);
        File.WriteAllText(Path.Combine(copy.Directory, "notes.txt"), "mine");
        copy.Dispose();

        // Someone else updates the .geewiz (e.g. it was synced or copied over).
        var other = Path.Combine(dir.Path, "other");
        ProjectArchive.Unpack(archive, other);
        File.WriteAllText(Path.Combine(other, "notes.txt"), "theirs");
        ProjectArchive.Pack(other, archive);

        using var reopened = WorkingCopy.Open(archive, cache);
        Assert.False(reopened.Recovered);
        Assert.Equal("theirs", File.ReadAllText(Path.Combine(reopened.Directory, "notes.txt")));
        Assert.NotNull(reopened.SetAsidePath);
        Assert.Equal("mine", File.ReadAllText(Path.Combine(reopened.SetAsidePath!, "notes.txt")));
    }
}

public class PackageTests
{
    static TempDir MakeSource()
    {
        var dir = new TempDir();
        new ProjectManifest { Name = "Source" }.Save(dir.Path);
        dir.Write("Assets/Sprites/hero.txt", "hero");
        dir.Write("Assets/Sprites/enemy.txt", "enemy");
        dir.Write("Assets/Music/theme.txt", "la la");
        dir.Write("Editor/SpriteTool.cs", "class SpriteTool {}");
        return dir;
    }

    [Fact]
    public void ResolveSelection_ExpandsFolders_AndNeverIncludesProjectJson()
    {
        using var source = MakeSource();
        Assert.Equal(
            ["Assets/Sprites/enemy.txt", "Assets/Sprites/hero.txt", "Editor/SpriteTool.cs"],
            Package.ResolveSelection(source.Path, ["Assets/Sprites", "Editor/SpriteTool.cs", "Assets/Sprites/hero.txt"]));
        Assert.DoesNotContain("project.json", Package.ResolveSelection(source.Path, [""]));
    }

    [Fact]
    public void ExportThenImport_PlansAndWritesOnlyTheChosenFiles()
    {
        using var source = MakeSource();
        using var target = new TempDir();
        new ProjectManifest { Name = "Target" }.Save(target.Path);
        target.Write("Assets/Sprites/hero.txt", "hero");         // identical
        target.Write("Assets/Sprites/enemy.txt", "old enemy");   // will be changed

        var package = Path.Combine(target.Path, "..", Guid.NewGuid() + ".gwpkg");
        try
        {
            var files = Package.ResolveSelection(source.Path, ["Assets/Sprites", "Editor"]);
            var manifest = Package.Export(source.Path, files, package, "Sprites");
            Assert.Equal("Source", manifest.SourceProject);

            var plan = Package.PlanImport(package, target.Path).ToDictionary(i => i.File.Path);
            Assert.Equal(ImportStatus.Identical, plan["Assets/Sprites/hero.txt"].Status);
            Assert.Equal(ImportStatus.Changed, plan["Assets/Sprites/enemy.txt"].Status);
            Assert.Equal(ImportStatus.New, plan["Editor/SpriteTool.cs"].Status);
            Assert.True(plan["Editor/SpriteTool.cs"].IsEditorScript);

            var written = Package.Import(package, target.Path, new HashSet<string> { "Editor/SpriteTool.cs" });
            Assert.Equal(1, written);
            Assert.Equal("class SpriteTool {}", File.ReadAllText(Path.Combine(target.Path, "Editor", "SpriteTool.cs")));
            Assert.Equal("old enemy", File.ReadAllText(Path.Combine(target.Path, "Assets", "Sprites", "enemy.txt"))); // not chosen
        }
        finally
        {
            File.Delete(package);
        }
    }

    [Fact]
    public void Export_IsDeterministic()
    {
        using var source = MakeSource();
        using var output = new TempDir();
        var files = Package.ResolveSelection(source.Path, ["Assets"]);
        Package.Export(source.Path, files, Path.Combine(output.Path, "a.gwpkg"), "A");
        Package.Export(source.Path, files, Path.Combine(output.Path, "b.gwpkg"), "A");
        Assert.Equal(File.ReadAllBytes(Path.Combine(output.Path, "a.gwpkg")), File.ReadAllBytes(Path.Combine(output.Path, "b.gwpkg")));
    }

    [Fact]
    public void Packages_WithUnsafePaths_AreRejected()
    {
        using var output = new TempDir();
        var evil = Path.Combine(output.Path, "evil.gwpkg");
        using (var zip = ZipFile.Open(evil, ZipArchiveMode.Create))
        {
            using (var w = new StreamWriter(zip.CreateEntry("package.json").Open()))
                w.Write("""{"name":"evil","files":[{"path":"../../.zshrc","size":1,"sha256":"00"}]}""");
            using (var w = new StreamWriter(zip.CreateEntry("files/../../.zshrc").Open())) w.Write("x");
        }

        Assert.Throws<InvalidDataException>(() => Package.PlanImport(evil, output.Path));
    }
}
