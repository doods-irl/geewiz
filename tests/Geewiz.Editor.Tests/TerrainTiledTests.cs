using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>A terrain on tiled data: big maps, saved as a folder of tiles that load when read, copies that share until edited, and undo that stays cheap.</summary>
[Collection("Prefabs")] // Textures.ProjectRoot is shared with the tests that read project files
public class TerrainTiledTests : IDisposable
{
    readonly string _project = Path.Combine(Path.GetTempPath(), "geewiz-tiled-" + Guid.NewGuid().ToString("N"));
    readonly string? _oldRoot = Textures.ProjectRoot;

    public TerrainTiledTests()
    {
        Directory.CreateDirectory(Path.Combine(_project, "Assets", "Scenes"));
        Textures.ProjectRoot = _project;
    }

    public void Dispose()
    {
        Textures.ProjectRoot = _oldRoot;
        if (Directory.Exists(_project)) Directory.Delete(_project, recursive: true);
        GC.SuppressFinalize(this);
    }

    string ScenePath => Path.Combine(_project, "Assets", "Scenes", "Big.scene");

    static (Scene Scene, Entity Entity, Terrain Terrain) Make(int resolution, Vector3? size = null)
    {
        var scene = new Scene { Name = "Big" };
        var entity = new Entity { Name = "Terrain" };
        var terrain = new Terrain { Resolution = resolution, Size = size ?? new Vector3(1000, 100, 1000) };
        entity.Add(terrain);
        scene.Attach(entity, null);
        return (scene, entity, terrain);
    }

    static void Hill(Terrain t, int cx, int cz, int radius, float height)
    {
        for (var z = cz - radius; z <= cz + radius; z++)
            for (var x = cx - radius; x <= cx + radius; x++)
            {
                var d = MathF.Sqrt((x - cx) * (x - cx) + (z - cz) * (z - cz)) / radius;
                if (d < 1) t.SetHeightAtGrid(x, z, height * (1 - d));
            }
        t.Refresh();
    }

    // ---------------------------------------------------------------- big maps

    [Fact]
    public void ABigFlatTerrain_CostsNothing_UntilItIsWrittenTo()
    {
        var (_, _, terrain) = Make(2049);
        Assert.Equal(2049, terrain.Resolution);
        Assert.Equal(0, terrain.Data.LoadedTiles);
        Assert.Equal(0f, terrain.HeightAtLocal(123, -456));
        Assert.Equal(0, terrain.Data.LoadedTiles);
        Assert.True(terrain.UsesFiles);
    }

    [Fact]
    public void Resolution_ChangesKeepTheShape_AtEveryScale()
    {
        var (_, _, terrain) = Make(129, new Vector3(128, 20, 128));
        Hill(terrain, 64, 64, 30, 20);
        var before = terrain.HeightAtLocal(0, 0);
        Assert.Equal(20f, before, 1);
        terrain.Resolution = 513;
        Assert.Equal(before, terrain.HeightAtLocal(0, 0), 1);
        terrain.Resolution = 2049;
        Assert.Equal(2049, terrain.Resolution);
        Assert.Equal(before, terrain.HeightAtLocal(0, 0), 1);
        Assert.Equal(0f, terrain.HeightAtLocal(60, 60), 1);
        terrain.Resolution = 65;
        Assert.Equal(before, terrain.HeightAtLocal(0, 0), 0);
    }

    [Fact]
    public void Brushes_WorkAcrossATileEdge()
    {
        var (_, entity, terrain) = Make(513, new Vector3(512, 40, 512));
        // The edge between tiles is at point 128: x = (128 - 256) = -128 m from the middle.
        var at = new Vector3(-128, 0, 0);
        terrain.Brush(TerrainTool.Raise, at, 20, 1, 0.5f, 1f);
        var left = terrain.HeightAt(new Vector3(-134, 0, 0));
        var right = terrain.HeightAt(new Vector3(-122, 0, 0));
        Assert.True(left > 0.5f && right > 0.5f, $"{left} {right}");
        Assert.Equal(left, right, 1);

        terrain.Brush(TerrainTool.Smooth, at, 20, 1, 0.5f, 1f);       // reads neighbours across the edge
        terrain.Brush(TerrainTool.Flatten, at, 20, 1, 0.5f, 1f, target: 10);
        Assert.True(MathF.Abs(terrain.HeightAt(new Vector3(-128, 0, 0)) - 10) < 2);
        Assert.Equal(1, entity.Get<Terrain>()!.Data.LoadedTiles >= 1 ? 1 : 0);
    }

    [Fact]
    public void Paint_Brush_Works_WithMoreThanFourLayers()
    {
        var (_, _, terrain) = Make(129, new Vector3(100, 10, 100));
        terrain.Data.SetLayerCount(8);
        Assert.True(terrain.UsesFiles);                                // more than four layers can't live in the scene file
        terrain.Brush(TerrainTool.Paint, Vector3.Zero, 20, 1, 1, 2f, layer: 6);
        var weights = new byte[8];
        terrain.Data.GetWeights(terrain.SplatResolution / 2, terrain.SplatResolution / 2, weights);
        Assert.True(weights[6] > 200, $"layer 6 has {weights[6]}");
        Assert.InRange(weights.Sum(w => w), 250, 256);                 // still adds up to everything
        Assert.Equal(255, terrain.Data.GetWeight(0, 0, 0));            // far from the brush: the first layer
    }

    [Fact]
    public void CollisionAndNavigation_SeeABigTerrainThroughAFewerPoints()
    {
        var (_, _, terrain) = Make(2049, new Vector3(2000, 100, 2000));
        Hill(terrain, 1024, 1024, 200, 100);
        var triangles = terrain.CollisionTriangles();
        Assert.InRange(triangles.Length, 400_000, 600_000);            // about 512 × 512 cells, not 2048 × 2048
        var top = triangles.Max(t => MathF.Max(t.A.Y, MathF.Max(t.B.Y, t.C.Y)));
        Assert.InRange(top, 90, 100.01f);
        // Small terrains still collide with every point.
        Assert.Equal(64 * 64 * 2, Make(65).Terrain.CollisionTriangles().Length);
    }

    [Fact]
    public void ThePaintPicture_IsBoundedAndFollowsPainting()
    {
        var (_, _, terrain) = Make(2049, new Vector3(2000, 100, 2000));
        Assert.Equal(2048, terrain.SplatResolution);
        var key = terrain.PaintTexture;
        var picture = Textures.Load(key)!;
        Assert.Equal(Terrain.PaintPictureLimit, picture.Width);
        Assert.Equal(255, picture.Pixels[0]);                           // first layer everywhere
        terrain.Brush(TerrainTool.Paint, new Vector3(-980, 0, -980), 60, 1, 1, 3f, layer: 1);
        var after = Textures.Load(terrain.PaintTexture)!;
        Assert.Equal(key, terrain.PaintTexture);
        Assert.True(after.Pixels[1] > 100, "the corner shows the new paint");
    }

    // ---------------------------------------------------------------- saving and loading

    [Fact]
    public void ABigTerrain_IsSavedAsATileFolder_AndTheSceneHoldsOnlyItsPath()
    {
        var (scene, entity, terrain) = Make(1025);
        Hill(terrain, 700, 300, 60, 80);
        terrain.Brush(TerrainTool.Paint, new Vector3(100, 0, -200), 50, 1, 1, 2f, layer: 2);
        SceneFile.Save(scene, ScenePath);

        var text = File.ReadAllText(ScenePath);
        Assert.Contains("\"dataPath\": \"Assets/Terrain/Terrain-", text);
        Assert.DoesNotContain("AAAA", text);                           // no inline data (base64 deflate would be in here)
        Assert.True(new FileInfo(ScenePath).Length < 8000, $"{new FileInfo(ScenePath).Length} bytes");   // the layers and settings, not the ground
        var folder = Path.Combine(_project, terrain.DataPath!);
        Assert.True(TerrainData.Exists(folder));
        Assert.Contains(Directory.GetFiles(folder), f => Path.GetFileName(f).StartsWith("h_"));

        var loaded = SceneFile.Load(ScenePath).Find(entity.Id)!.Get<Terrain>()!;
        Assert.Equal(1025, loaded.Resolution);
        Assert.Equal(terrain.DataPath, loaded.DataPath);
        Assert.Equal(0, loaded.Data.LoadedTiles);                      // nothing read at load
        Assert.Equal(terrain.HeightAtGrid(700, 300), loaded.HeightAtGrid(700, 300), 3);
        Assert.Equal(terrain.HeightAtGrid(0, 0), loaded.HeightAtGrid(0, 0), 3);
        Assert.True(loaded.Data.LoadedTiles <= 2);                     // just those two tiles
        Assert.Equal(terrain.LayerWeightsAtLocal(100, -200), loaded.LayerWeightsAtLocal(100, -200));
        Assert.Equal(terrain.Size, loaded.Size);
    }

    [Fact]
    public void ASmallTerrain_StillLivesInsideTheScene()
    {
        var (scene, entity, terrain) = Make(129, new Vector3(100, 20, 100));
        Hill(terrain, 64, 64, 30, 20);
        SceneFile.Save(scene, ScenePath);
        var text = File.ReadAllText(ScenePath);
        Assert.Contains("\"heightData\": \"", text);
        Assert.DoesNotContain("dataPath", text);
        Assert.False(Directory.Exists(Path.Combine(_project, "Assets", "Terrain")));
        var loaded = SceneFile.Load(ScenePath).Find(entity.Id)!.Get<Terrain>()!;
        Assert.Equal(terrain.HeightAtGrid(64, 64), loaded.HeightAtGrid(64, 64), 3);
        Assert.False(loaded.UsesFiles);
    }

    [Fact]
    public void SavingAgain_WritesOnlyTheTilesThatChanged()
    {
        var (scene, entity, terrain) = Make(1025);
        Hill(terrain, 300, 300, 60, 50);
        Hill(terrain, 800, 800, 60, 50);
        SceneFile.Save(scene, ScenePath);
        var folder = Path.Combine(_project, terrain.DataPath!);
        var before = Directory.GetFiles(folder, "*.bin").ToHashSet();

        var loaded = SceneFile.Load(ScenePath).Find(entity.Id)!.Get<Terrain>()!;
        loaded.Brush(TerrainTool.Raise, new Vector3(-207, 0, -207), 10, 1, 1, 1f);   // one spot, on the first hill
        Assert.True(loaded.Data.IsDirty);
        var scene2 = loaded.Entity!.Scene!;
        SceneFile.Save(scene2, ScenePath);
        var added = Directory.GetFiles(folder, "*.bin").Where(f => !before.Contains(f)).ToArray();
        Assert.InRange(added.Length, 1, 4);                                           // the tiles under the brush, not everything
        Assert.False(loaded.Data.IsDirty);

        Assert.True(loaded.Data.DeleteOldRevisions() >= 1);
        var again = SceneFile.Load(ScenePath).Find(entity.Id)!.Get<Terrain>()!;
        Assert.Equal(loaded.HeightAt(new Vector3(-207, 0, -207)), again.HeightAt(new Vector3(-207, 0, -207)), 3);
        Assert.Equal(terrain.HeightAtGrid(800, 800), again.HeightAtGrid(800, 800), 3);
    }

    [Fact]
    public void AMissingTileFolder_StartsFlat_WithAWarning()
    {
        var (scene, entity, terrain) = Make(300);
        Hill(terrain, 150, 150, 40, 30);
        SceneFile.Save(scene, ScenePath);
        Assert.False(terrain.UsesFiles);                               // 300 points: inline; make a tiled one instead
        var (scene2, entity2, big) = Make(1025);
        Hill(big, 500, 500, 50, 30);
        SceneFile.Save(scene2, ScenePath);
        Directory.Delete(Path.Combine(_project, big.DataPath!), recursive: true);
        var loaded = SceneFile.Load(ScenePath).Find(entity2.Id)!.Get<Terrain>()!;
        Assert.Equal(0f, loaded.HeightAtGrid(500, 500));
        Assert.NotNull(entity);
    }

    // ---------------------------------------------------------------- copies and undo

    [Fact]
    public void PlayModeCopy_CarriesUnsavedEdits_AndChangesStayApart()
    {
        var (scene, entity, terrain) = Make(1025);
        Hill(terrain, 400, 400, 50, 60);                               // never saved
        var play = SceneFile.Copy(scene).Find(entity.Id)!.Get<Terrain>()!;
        Assert.Equal(terrain.HeightAtGrid(400, 400), play.HeightAtGrid(400, 400), 3);
        Assert.Equal(60f, play.HeightAtGrid(400, 400), 1);

        play.SetHeightAtGrid(400, 400, 5);                             // the game digs a hole
        play.Refresh();
        Assert.Equal(5f, play.HeightAtGrid(400, 400), 1);
        Assert.Equal(60f, terrain.HeightAtGrid(400, 400), 1);          // the edit scene is untouched
        terrain.SetHeightAtGrid(10, 10, 9);
        Assert.Equal(0f, play.HeightAtGrid(10, 10), 1);
    }

    [Fact]
    public void DuplicatingATerrainObject_CopiesItsGround()
    {
        var (_, entity, terrain) = Make(1025);
        Hill(terrain, 400, 400, 50, 60);
        var clone = SceneFile.Clone(entity).Get<Terrain>()!;
        Assert.Equal(60f, clone.HeightAtGrid(400, 400), 1);
        clone.SetHeightAtGrid(400, 400, 1);
        Assert.Equal(60f, terrain.HeightAtGrid(400, 400), 1);
    }

    [Fact]
    public void Undo_OfABigStroke_IsCheap_AndRestoresEverything()
    {
        var (_, _, terrain) = Make(2049, new Vector3(2000, 100, 2000));
        Hill(terrain, 1000, 1000, 300, 80);
        var peak = terrain.HeightAtGrid(1000, 1000);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var before = terrain.Capture();
        terrain.Brush(TerrainTool.Lower, new Vector3(0, 0, 0), 200, 1, 1, 3f);
        var after = terrain.Capture();
        watch.Stop();
        Assert.True(watch.ElapsedMilliseconds < 1500, $"{watch.ElapsedMilliseconds} ms");
        Assert.True(terrain.HeightAtGrid(1000, 1000) < peak - 5);

        terrain.Restore(before);
        Assert.Equal(peak, terrain.HeightAtGrid(1000, 1000), 3);
        terrain.Restore(after);
        Assert.True(terrain.HeightAtGrid(1000, 1000) < peak - 5);
        terrain.Restore(before);                                        // undo again: the saved states were never written into
        Assert.Equal(peak, terrain.HeightAtGrid(1000, 1000), 3);
    }

    [Fact]
    public void Undo_StillWorks_AfterTheTerrainWasSaved()
    {
        var (scene, entity, terrain) = Make(1025);
        Hill(terrain, 500, 500, 80, 40);
        SceneFile.Save(scene, ScenePath);
        var peak = terrain.HeightAtGrid(500, 500);
        var before = terrain.Capture();
        terrain.Brush(TerrainTool.Flatten, new Vector3(0, 0, 0), 300, 1, 1, 3f, target: 0);
        SceneFile.Save(scene, ScenePath);                               // saved again with the change
        Assert.True(terrain.HeightAtGrid(500, 500) < peak - 5);
        terrain.Data.Trim(); // nothing to drop with the default budget, but must not break anything
        terrain.Data.TrimTo(0);                                          // drop every saved tile: the undo state must reload its own old revisions
        terrain.Restore(before);
        Assert.Equal(peak, terrain.HeightAtGrid(500, 500), 3);
        Assert.NotNull(entity);
    }

    // ---------------------------------------------------------------- older scenes

    [Fact]
    public void AnOldInlineScene_LoadsAndSavesJustAsBefore()
    {
        var sample = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../samples/SampleProject/Assets/Scenes/Terrain Demo.scene"));
        var scene = SceneFile.Load(sample);
        var terrain = scene.All().SelectMany(e => e.Components.OfType<Terrain>()).Single();
        Assert.Equal(257, terrain.Resolution);
        Assert.False(terrain.UsesFiles);
        Assert.Null(terrain.DataPath);
        Assert.True(Enumerable.Range(0, 257).Any(i => terrain.HeightAtGrid(i, 128) > 1));
        Assert.Equal(1, terrain.Coverage().Sum(), 3);
        Assert.Equal(66049, terrain.Resolution * terrain.Resolution);

        SceneFile.Save(scene, ScenePath);
        var text = File.ReadAllText(ScenePath);
        Assert.DoesNotContain("dataPath", text);
        var again = SceneFile.Load(ScenePath).All().SelectMany(e => e.Components.OfType<Terrain>()).Single();
        Assert.Equal(terrain.HeightAtGrid(100, 100), again.HeightAtGrid(100, 100), 3);
        Assert.Equal(terrain.Coverage(), again.Coverage());
    }
}
