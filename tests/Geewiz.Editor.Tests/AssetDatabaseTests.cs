using Geewiz.Core;

namespace Geewiz.Editor.Tests;

public class AssetDatabaseTests
{
    [Fact]
    public void Refresh_CreatesStableIds_AndIndexesDependenciesBothWays()
    {
        using var dir = new TempDir();
        dir.Write("Assets/Textures/Stone.png", "pixels");
        dir.Write("Assets/Scenes/Main.scene", "{\"texture\":\"Assets/Textures/Stone.png\"}");

        var first = new AssetDatabase(dir.Path);
        first.Refresh();
        var texture = first.Find("Assets/Textures/Stone.png")!;
        var scene = first.Find("Assets/Scenes/Main.scene")!;

        Assert.True(File.Exists(Path.Combine(dir.Path, "Assets/Textures/Stone.png.meta")));
        Assert.Equal([texture.Id], scene.Dependencies);
        Assert.Equal([scene.Id], first.UsedBy(texture.Id).Select(a => a.Id));

        var reopened = new AssetDatabase(dir.Path);
        reopened.Refresh();
        Assert.Equal(texture.Id, reopened.IdOf("Assets/Textures/Stone.png"));
    }

    [Fact]
    public void ATerrainTileFolder_IsOneThing_NotAnAssetPerTile()
    {
        using var dir = new TempDir();
        dir.Write("Assets/Terrain/Hills-1234.terrain/terrain.json", "{}");
        dir.Write("Assets/Terrain/Hills-1234.terrain/h_0_0.1.bin", "tile");
        dir.Write("Assets/Textures/Stone.png", "pixels");

        var database = new AssetDatabase(dir.Path);
        database.Refresh();
        Assert.NotNull(database.Find("Assets/Textures/Stone.png"));
        Assert.Null(database.Find("Assets/Terrain/Hills-1234.terrain/h_0_0.1.bin"));
        Assert.Null(database.Find("Assets/Terrain/Hills-1234.terrain/terrain.json"));
        Assert.Empty(Directory.GetFiles(Path.Combine(dir.Path, "Assets/Terrain/Hills-1234.terrain"), "*.meta"));
    }

    [Fact]
    public void SidecarMove_PreservesIdentity_WhileDuplicateGetsANewOne()
    {
        using var dir = new TempDir();
        var original = dir.Write("Assets/Old.shader", "shader Old");
        var database = new AssetDatabase(dir.Path);
        database.Refresh();
        var id = database.IdOf("Assets/Old.shader");

        var moved = Path.Combine(dir.Path, "Assets", "New.shader");
        File.Move(original, moved);
        AssetDatabase.MoveSidecar(original, moved);
        File.Copy(moved, Path.Combine(dir.Path, "Assets", "Copy.shader"));

        database.Refresh();
        Assert.Equal(id, database.IdOf("Assets/New.shader"));
        Assert.NotEqual(id, database.IdOf("Assets/Copy.shader"));
    }

    [Fact]
    public void DuplicateIds_AreRepaired()
    {
        using var dir = new TempDir();
        var a = dir.Write("Assets/A.txt", "a");
        var b = dir.Write("Assets/B.txt", "b");
        var database = new AssetDatabase(dir.Path);
        database.Refresh();
        File.Copy(AssetDatabase.MetaPath(a), AssetDatabase.MetaPath(b), overwrite: true);

        database.Refresh();

        Assert.NotEqual(database.IdOf("Assets/A.txt"), database.IdOf("Assets/B.txt"));
    }

    [Fact]
    public void Dependencies_AreWholePathsOrIds_AndNotPartsOfLongerNames()
    {
        using var dir = new TempDir();
        dir.Write("Assets/A.png", "a");
        dir.Write("Assets/A.png.bak", "not this one");
        dir.Write("Assets/Two Words.png", "b");
        dir.Write("Assets/C.png", "c");
        dir.Write("Assets/D.png", "d");
        var database = new AssetDatabase(dir.Path);
        database.Refresh();
        var c = database.IdOf("Assets/C.png")!.Value;
        var d = database.IdOf("Assets/D.png")!.Value;
        dir.Write("Assets/Uses.json", $$"""
            {"a": "Assets/A.png", "spaced": "Assets/Two Words.png", "longer": "Assets/A.png.bak2", "inside": "xAssets/D.png",
             "byId": "{{c:N}}", "dashed": "{{d:D}}"}
            """);
        database.Refresh();
        var uses = database.Find("Assets/Uses.json")!;
        var expected = new[] { "Assets/A.png", "Assets/Two Words.png", "Assets/C.png", "Assets/D.png" }.Select(p => database.IdOf(p)!.Value).Order();
        Assert.Equal(expected, uses.Dependencies);
    }

    [Fact]
    public void Ids_AreFoundInEitherForm_EvenInsideLongerRuns()
    {
        var id = Guid.NewGuid();
        Assert.Contains(id, AssetDatabase.GuidsIn($"x{id:N}y"));
        Assert.Contains(id, AssetDatabase.GuidsIn($"\"{id:D}\""));
        Assert.Contains(id, AssetDatabase.GuidsIn($"abcd{id:N}ef"));     // a longer run of hex digits
        Assert.Contains(id, AssetDatabase.GuidsIn($"{id:N}".ToUpperInvariant()));
        Assert.Empty(AssetDatabase.GuidsIn("1234-5678 not an id ----------------------------------------"));
    }
}
