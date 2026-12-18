using Geewiz.Editor.Builtins;
using Geewiz.Editor.Text;

namespace Geewiz.Editor.Tests;

public sealed class FindInFilesTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "geewiz-find-" + Guid.NewGuid().ToString("N"));

    public FindInFilesTests()
    {
        Write("Assets/Scripts/Player.cs", "float speed = 3;\nvoid Update() { position += speed; }\n");
        Write("Assets/Scripts/Enemy.cs", "float Speed = 2;\n");
        Write("Assets/Scripts/Enemy.cs.meta", "speed speed speed");
        Write("Assets/Layouts/Common.layout", "speed slider\n");
        Write("Assets/Textures/Grass.png", "speed\0binary");
        Write("Library/Cache.json", "speed");
        Write("obj/Generated.cs", "speed");
    }

    void Write(string relative, string text)
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    public void Dispose()
    {
        CodeDocuments.SaveAndClear();
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    string[] Relative(IEnumerable<string> files) => [.. files.Select(f => Path.GetRelativePath(_root, f).Replace('\\', '/'))];

    [Fact]
    public void Files_AreTheProjectsTextFiles_WithoutMetaBuildOrCacheFolders()
    {
        Assert.Equal(["Assets/Layouts/Common.layout", "Assets/Scripts/Enemy.cs", "Assets/Scripts/Player.cs"], Relative(ProjectSearch.Files(_root)));
        Assert.Equal(["Assets/Scripts/Enemy.cs", "Assets/Scripts/Player.cs"], Relative(ProjectSearch.Files(_root, "*.cs")));
        Assert.Equal(["Assets/Layouts/Common.layout"], Relative(ProjectSearch.Files(_root, "Assets/Layouts/**")));
        Assert.Equal(["Assets/Textures/Grass.png"], Relative(ProjectSearch.Files(_root, "*.png")));
    }

    [Theory]
    [InlineData("Assets/Scripts/Player.cs", "*.cs", true)]
    [InlineData("Assets/Scripts/Player.cs", "P*", true)]
    [InlineData("Assets/Scripts/Player.cs", "Assets/*.cs", false)]
    [InlineData("Assets/Scripts/Player.cs", "Assets/**/*.cs", true)]
    [InlineData("Assets/Player.cs", "Assets/**/*.cs", true)]
    [InlineData("Assets/Scripts/Player.cs", "Assets/Scripts/Pl?yer.cs", true)]
    [InlineData("Assets/Scripts/Player.cs", "*.CS", true)]
    [InlineData("Assets/Scripts/Player.cs", "*.layout", false)]
    public void Glob_Matches(string path, string pattern, bool expected) => Assert.Equal(expected, ProjectSearch.Glob(path, pattern));

    [Fact]
    public void Run_FindsEveryMatch_WithLineColumnAndPreview()
    {
        var result = ProjectSearch.Run(_root, ProjectSearch.Files(_root), "speed", default);
        Assert.Equal(4, result.Total);
        Assert.Equal(3, result.Files.Count);
        var player = result.Files.Single(f => f.File.EndsWith("Player.cs"));
        Assert.Equal([(1, 7), (2, 29)], player.Hits.Select(h => (h.Line, h.Column)));
        Assert.Equal("void Update() { position += speed; }", player.Hits[1].Preview);
        Assert.Equal(28, player.Hits[1].PreviewStart);

        var exact = ProjectSearch.Run(_root, ProjectSearch.Files(_root), "Speed", new FindOptions(MatchCase: true));
        Assert.Equal("Enemy.cs", Path.GetFileName(Assert.Single(exact.Files).File));
        Assert.Equal(0, ProjectSearch.Run(_root, ProjectSearch.Files(_root), "(", new FindOptions(Regex: true)).Total);
    }

    [Fact]
    public void Run_SearchesUnsavedEdits_InsteadOfTheDisk()
    {
        var player = Path.Combine(_root, "Assets/Scripts/Player.cs");
        var open = new Dictionary<string, string> { [player] = "nothing here" };
        var result = ProjectSearch.Run(_root, ProjectSearch.Files(_root), "speed", default, open);
        Assert.DoesNotContain(result.Files, f => f.File == player);
    }

    [Fact]
    public void Run_StopsWhenCancelled()
    {
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        Assert.Equal(0, ProjectSearch.Run(_root, ProjectSearch.Files(_root), "speed", default, cancel: cancel.Token).Total);
    }

    [Fact]
    public void LongLines_AreCutDownAroundTheMatch()
    {
        Write("Assets/long.txt", new string('x', 300) + "needle" + new string('y', 300));
        var hit = ProjectSearch.Run(_root, [Path.Combine(_root, "Assets/long.txt")], "needle", default).Files[0].Hits[0];
        Assert.StartsWith("…", hit.Preview);
        Assert.Equal("needle", hit.Preview.Substring(hit.PreviewStart, 6));
        Assert.True(hit.Preview.Length < 200);
    }

    [Fact]
    public void ReplaceAll_ChangesTheDocuments_WithoutSaving()
    {
        var files = ProjectSearch.Files(_root, "*.cs");
        var (changed, count) = ProjectSearch.ReplaceAll(files, "speed", "pace", new FindOptions(WholeWord: true));
        Assert.Equal(3, count);
        Assert.Equal(2, changed.Count);
        Assert.All(changed, d => Assert.True(d.IsDirty));
        Assert.Contains("float speed", File.ReadAllText(files[1]));
        Assert.Contains("float pace", changed.Single(d => d.Path!.EndsWith("Player.cs")).Text);
        changed[0].Undo();
        Assert.False(changed[0].IsDirty);
    }
}
