using Geewiz.Core;

namespace Geewiz.Editor.Tests;

public class AssetPipelineTests
{
    [Fact]
    public void Import_IsIncremental_AndProducesAnArtifactInLibrary()
    {
        using var dir = new TempDir();
        dir.Write("Assets/Textures/Stone.png", "first");
        var database = new AssetDatabase(dir.Path);
        var pipeline = new AssetPipeline(database);

        var first = Assert.Single(pipeline.ImportAll());
        var second = Assert.Single(pipeline.ImportAll());

        Assert.Equal(AssetImportStatus.Imported, first.Status);
        Assert.Equal(AssetImportStatus.UpToDate, second.Status);
        Assert.StartsWith("Library/Artifacts/", Assert.Single(first.Artifacts));
        Assert.Equal("first", File.ReadAllText(Path.Combine(dir.Path, first.Artifacts[0])));
    }

    [Fact]
    public void SourceAndSettingsChanges_Reimport_ButForcedReimportAlwaysRuns()
    {
        using var dir = new TempDir();
        var source = dir.Write("Assets/Sound.wav", "one");
        var database = new AssetDatabase(dir.Path);
        var pipeline = new AssetPipeline(database);
        var first = Assert.Single(pipeline.ImportAll());

        File.WriteAllText(source, "two");
        Assert.Equal(AssetImportStatus.Imported, Assert.Single(pipeline.ImportAll()).Status);
        Assert.Equal(AssetImportStatus.Imported, pipeline.Import(first.Id, force: true).Status);

        database.Refresh();
        Assert.True(database.SetSettings(first.Id, new Dictionary<string, string> { ["stream"] = "true" }));
        Assert.Equal(AssetImportStatus.Imported, pipeline.Import(first.Id).Status);
    }

    [Fact]
    public void PipelineStateAndArtifacts_AreRebuildableAndExcludedFromProjectContent()
    {
        using var dir = new TempDir();
        dir.Write("Assets/Data.txt", "data");
        var database = new AssetDatabase(dir.Path);
        new AssetPipeline(database).ImportAll();

        Assert.DoesNotContain(Geewiz.Projects.ProjectFiles.Enumerate(dir.Path), path => path.StartsWith("Library/", StringComparison.Ordinal));
    }

    [Fact]
    public void RemovedAssets_PruneTheirCachedArtifacts()
    {
        using var dir = new TempDir();
        var source = dir.Write("Assets/Old.txt", "old");
        var database = new AssetDatabase(dir.Path);
        var pipeline = new AssetPipeline(database);
        var imported = Assert.Single(pipeline.ImportAll());
        var artifact = Path.Combine(dir.Path, Assert.Single(imported.Artifacts));
        Assert.True(File.Exists(artifact));

        File.Delete(source);
        File.Delete(AssetDatabase.MetaPath(source));
        Assert.Empty(pipeline.ImportAll());

        Assert.False(File.Exists(artifact));
        Assert.Null(pipeline.ArtifactOf(imported.Id));
    }
}
