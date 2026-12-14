namespace Geewiz.Editor.Tests;

/// <summary>The tiled ground store: sparse tiles, copy-on-write forks, files that load when first read, and memory that can be given back.</summary>
public class TerrainDataTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "geewiz-terrain-" + Guid.NewGuid().ToString("N"));

    string Folder(string name = "t") => Path.Combine(_root, name);

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        GC.SuppressFinalize(this);
    }

    [Fact]
    public void ANewMap_IsFlatAndPaintedWithTheFirstLayer_AndCostsNothing()
    {
        var data = TerrainData.Create(2049, 2048, 4);
        Assert.Equal(0, data.LoadedTiles);
        Assert.Equal(0, data.GetHeight(1000, 1000));
        Assert.Equal(255, data.GetWeight(0, 5, 5));
        Assert.Equal(0, data.GetWeight(1, 5, 5));
        Assert.Equal(0, data.LoadedTiles);                 // reading a gap allocates nothing
        Assert.Equal(0, data.ResidentBytes);
        Assert.False(data.IsDirty);
    }

    [Fact]
    public void Heights_RoundTripAcrossTileBoundaries()
    {
        var data = TerrainData.Create(300);
        foreach (var (x, z) in new[] { (0, 0), (127, 127), (128, 127), (127, 128), (128, 128), (299, 299), (255, 256) })
            data.SetHeight(x, z, (ushort)(x * 7 + z));
        foreach (var (x, z) in new[] { (0, 0), (127, 127), (128, 127), (127, 128), (128, 128), (299, 299), (255, 256) })
            Assert.Equal((ushort)(x * 7 + z), data.GetHeight(x, z));
        Assert.Equal(data.GetHeight(299, 299), data.GetHeight(500, 900));   // past the edge reads as the edge
        Assert.Equal(data.GetHeight(0, 0), data.GetHeight(-4, -9));
        Assert.True(data.IsDirty);
        data.SetHeight(-1, 5, 9);                                           // outside is ignored
        Assert.Equal(data.GetHeight(0, 5), data.GetHeight(-1, 5));
    }

    [Fact]
    public void Rectangles_ReadAndWriteWholeBlocks_IncludingPastTheEdge()
    {
        var data = TerrainData.Create(200);
        var block = new ushort[40 * 30];
        for (var i = 0; i < block.Length; i++) block[i] = (ushort)(i + 1);
        data.WriteHeights(110, 90, 40, 30, block);          // crosses the tile edge at x = 128
        var back = new ushort[40 * 30];
        data.ReadHeights(110, 90, 40, 30, back);
        Assert.Equal(block, back);
        Assert.Equal(block[0], data.GetHeight(110, 90));
        Assert.Equal(block[^1], data.GetHeight(149, 119));
        var over = new ushort[4 * 4];
        data.ReadHeights(198, 198, 4, 4, over);              // hangs over the corner
        Assert.All(over, v => Assert.Equal(data.GetHeight(199, 199), v));
        data.WriteHeights(190, 190, 40, 40, new ushort[1600].Select(_ => (ushort)5).ToArray()); // only the part inside lands
        Assert.Equal(5, data.GetHeight(199, 199));
    }

    [Fact]
    public void SetAllHeights_KeepsFlatTilesOut()
    {
        var data = TerrainData.Create(513);
        var all = new ushort[513 * 513];
        all[300 * 513 + 400] = 1234;                          // one point in one tile
        data.SetAllHeights(513, all);
        Assert.Equal(1, data.LoadedTiles);
        Assert.Equal(1234, data.GetHeight(400, 300));
        Assert.Equal(all, data.AllHeights());
        data.SetAllHeights(65, new ushort[65 * 65]);
        Assert.Equal(65, data.Resolution);
        Assert.Equal(0, data.LoadedTiles);
        Assert.Throws<ArgumentException>(() => data.SetAllHeights(65, new ushort[10]));
    }

    [Fact]
    public void Fork_SharesUntilWritten_ThenEachSideIsItsOwn()
    {
        var data = TerrainData.Create(300);
        data.SetHeight(10, 10, 100);
        data.SetHeight(200, 200, 200);
        var fork = data.Fork();
        Assert.Equal(100, fork.GetHeight(10, 10));

        fork.SetHeight(10, 10, 111);
        data.SetHeight(200, 200, 222);
        Assert.Equal(100, data.GetHeight(10, 10));            // the parent didn't see the fork's write
        Assert.Equal(111, fork.GetHeight(10, 10));
        Assert.Equal(200, fork.GetHeight(200, 200));           // nor the fork the parent's
        Assert.Equal(222, data.GetHeight(200, 200));

        var paintFork = data.Fork();
        paintFork.SetWeights(3, 3, [0, 255, 0, 0]);
        Assert.Equal(255, data.GetWeight(0, 3, 3));
        Assert.Equal(255, paintFork.GetWeight(1, 3, 3));
    }

    [Fact]
    public void Fork_OfABigMap_IsCheap()
    {
        var data = TerrainData.Create(4097, 4096, 8);
        for (var i = 0; i < 4097; i += 64) data.SetHeight(i, i, (ushort)(i + 1));    // touches the diagonal tiles
        var watch = System.Diagnostics.Stopwatch.StartNew();
        for (var i = 0; i < 50; i++) data.Fork();
        Assert.True(watch.ElapsedMilliseconds < 500, $"50 forks took {watch.ElapsedMilliseconds} ms");
    }

    [Fact]
    public void SavedMap_OpensLazily_AndReadsWhatWasWritten()
    {
        var data = TerrainData.Create(1025, 512, 4);
        data.SetHeight(900, 100, 4242);
        data.SetHeight(5, 5, 7);
        data.SetWeights(300, 300, [10, 20, 30, 40]);
        data.Save(Folder());

        Assert.True(TerrainData.Exists(Folder()));
        Assert.False(data.IsDirty);
        var opened = TerrainData.Open(Folder());
        Assert.Equal(1025, opened.Resolution);
        Assert.Equal(512, opened.PaintResolution);
        Assert.Equal(0, opened.LoadedTiles);                  // nothing read yet
        Assert.Equal(4242, opened.GetHeight(900, 100));
        Assert.Equal(1, opened.LoadedTiles);                   // just the tile that was asked for
        Assert.Equal(7, opened.GetHeight(5, 5));
        Assert.Equal(2, opened.LoadedTiles);
        var weights = new byte[4];
        opened.GetWeights(300, 300, weights);
        Assert.Equal([10, 20, 30, 40], weights);
        Assert.Equal(255, opened.GetWeight(0, 0, 0));          // a tile that was never written still reads as the default
        Assert.False(opened.IsDirty);

        var files = Directory.GetFiles(Folder(), "*.bin");
        Assert.True(files.Length is >= 3 and <= 6, $"{files.Length} tile files");   // only the tiles that exist
    }

    [Fact]
    public void ASnapshot_StillReadsOldContent_AfterTheMapIsSavedAgain()
    {
        var data = TerrainData.Create(300);
        data.SetHeight(50, 50, 500);
        data.SetHeight(250, 250, 2500);
        data.Save(Folder());
        var live = TerrainData.Open(Folder());
        var snapshot = live.Fork();                           // like an undo state: nothing has been loaded yet

        live.SetHeight(50, 50, 501);
        live.SetHeight(250, 250, 2501);
        live.Save(Folder());                                  // the same folder: changed tiles get new revisions
        Assert.Equal(501, TerrainData.Open(Folder()).GetHeight(50, 50));
        Assert.Equal(500, snapshot.GetHeight(50, 50));        // loaded from the old revision, still on disk
        Assert.Equal(2500, snapshot.GetHeight(250, 250));

        var before = Directory.GetFiles(Folder(), "*.bin").Length;
        Assert.True(live.DeleteOldRevisions() >= 2);
        Assert.True(Directory.GetFiles(Folder(), "*.bin").Length < before);
        Assert.Equal(501, TerrainData.Open(Folder()).GetHeight(50, 50));
    }

    [Fact]
    public void SavingElsewhere_CopiesTilesThatWereNeverLoaded()
    {
        var data = TerrainData.Create(600);
        data.SetHeight(500, 500, 999);
        data.SetHeight(10, 10, 11);
        data.Save(Folder("a"));
        var opened = TerrainData.Open(Folder("a"));
        Assert.Equal(11, opened.GetHeight(10, 10));            // one tile loaded, one not
        opened.Save(Folder("b"));
        Assert.Equal(Folder("b"), opened.Folder);
        var copy = TerrainData.Open(Folder("b"));
        Assert.Equal(999, copy.GetHeight(500, 500));
        Assert.Equal(11, copy.GetHeight(10, 10));
        Directory.Delete(Folder("a"), recursive: true);        // the copy stands alone
        Assert.Equal(999, TerrainData.Open(Folder("b")).GetHeight(500, 500));
    }

    [Fact]
    public void Trim_GivesBackSavedTiles_ButNeverUnsavedOnes()
    {
        var data = TerrainData.Create(700);
        for (var z = 0; z < 700; z += 100)
            for (var x = 0; x < 700; x += 100) data.SetHeight(x, z, (ushort)(x + z + 1));
        Assert.True(data.LoadedTiles >= 20);
        Assert.Equal(0, data.TrimTo(0));                       // all unsaved: nothing may go
        data.Save(Folder());
        var loaded = data.LoadedTiles;
        data.SetHeight(650, 650, 4);                           // a new, unsaved tile

        var dropped = data.TrimTo(0);
        Assert.Equal(loaded, dropped);
        Assert.Equal(1, data.LoadedTiles);                     // only the dirty tile stayed
        Assert.Equal(4, data.GetHeight(650, 650));
        Assert.Equal(1 + 0 + 0, data.GetHeight(0, 0));         // a trimmed tile loads back on demand
        Assert.Equal(201, data.GetHeight(100, 100));
    }

    [Fact]
    public void MaxResidentBytes_LimitsMemory_WhenTrimmed()
    {
        var data = TerrainData.Create(1025);
        for (var z = 0; z < 1025; z += 128)
            for (var x = 0; x < 1025; x += 128) data.SetHeight(x, z, 1);
        data.Save(Folder());
        data.MaxResidentBytes = 3 * 128 * 128 * 2;             // room for three height tiles
        Assert.True(data.Trim() > 0);
        Assert.True(data.ResidentBytes <= data.MaxResidentBytes, $"{data.ResidentBytes} bytes resident");
        Assert.Equal(1, data.GetHeight(1024, 1024));           // everything is still readable
    }

    [Fact]
    public async Task Prefetch_LoadsTilesInTheBackground()
    {
        var data = TerrainData.Create(1025);
        data.SetHeight(600, 600, 60);
        data.SetHeight(20, 20, 2);
        data.Save(Folder());
        var opened = TerrainData.Open(Folder());
        var job = opened.Prefetch(500, 500, 700, 700);
        await Task.Run(() => { while (!job.IsDone) Thread.Sleep(5); });
        Assert.Equal(1, opened.LoadedTiles);                   // the one tile under the rectangle that exists
        Assert.Equal(60, opened.GetHeight(600, 600));
    }

    [Fact]
    public void ACorruptOrMissingTile_ReadsAsFlat_InsteadOfFailing()
    {
        var data = TerrainData.Create(300);
        data.SetHeight(10, 10, 77);
        data.SetHeight(200, 200, 88);
        data.Save(Folder());
        var files = Directory.GetFiles(Folder(), "h_*.bin").Order().ToArray();
        File.WriteAllBytes(files[0], [1, 2, 3, 4]);            // garbage
        File.Delete(files[1]);                                 // gone
        var opened = TerrainData.Open(Folder());
        Assert.Equal(0, opened.GetHeight(10, 10));
        Assert.Equal(0, opened.GetHeight(200, 200));
    }

    [Fact]
    public void OpeningAnUnknownFormat_IsRefused()
    {
        Directory.CreateDirectory(Folder());
        File.WriteAllText(Path.Combine(Folder(), TerrainData.ManifestName), "{\"format\":9,\"tileSize\":128,\"resolution\":129,\"paintResolution\":128,\"layers\":4}");
        Assert.Throws<InvalidDataException>(() => TerrainData.Open(Folder()));
        File.WriteAllText(Path.Combine(Folder(), TerrainData.ManifestName), "{\"format\":1,\"tileSize\":64,\"resolution\":129,\"paintResolution\":128,\"layers\":4}");
        Assert.Throws<InvalidDataException>(() => TerrainData.Open(Folder()));
        File.WriteAllText(Path.Combine(Folder(), TerrainData.ManifestName), "{\"format\":1,\"tileSize\":128,\"resolution\":999999,\"paintResolution\":128,\"layers\":4}");
        Assert.Throws<InvalidDataException>(() => TerrainData.Open(Folder()));
    }

    [Fact]
    public void SixteenLayers_LiveInFourGroups_AndCanBeChanged()
    {
        var data = TerrainData.Create(129, 128, 16);
        Assert.Equal(4, data.PaintGroups);
        var weights = Enumerable.Range(0, 16).Select(i => (byte)(i * 10)).ToArray();
        data.SetWeights(20, 30, weights);
        var back = new byte[16];
        data.GetWeights(20, 30, back);
        Assert.Equal(weights, back);
        Assert.Equal(130, data.GetWeight(13, 20, 30));

        data.SetLayerCount(6);                                  // layers 6 and up are dropped, 0..5 stay
        Assert.Equal(2, data.PaintGroups);
        data.GetWeights(20, 30, back);
        Assert.Equal([0, 10, 20, 30, 40, 50, 0, 0], back[..8]);
        data.SetLayerCount(8);
        Assert.Equal(0, data.GetWeight(7, 20, 30));
        data.Save(Folder());
        var opened = TerrainData.Open(Folder());
        Assert.Equal(8, opened.LayerCount);
        Assert.Equal(50, opened.GetWeight(5, 20, 30));
    }

    [Fact]
    public void ResizingThePaint_KeepsWhatWasPainted()
    {
        var data = TerrainData.Create(129, 64, 4);
        data.SetWeights(0, 0, [0, 255, 0, 0]);
        data.SetWeights(63, 63, [0, 0, 255, 0]);
        data.ResizePaint(256);
        Assert.Equal(256, data.PaintResolution);
        Assert.Equal(255, data.GetWeight(1, 2, 2));             // the first texel became a 4 × 4 block
        Assert.Equal(255, data.GetWeight(2, 255, 255));
        Assert.Equal(255, data.GetWeight(0, 100, 100));         // everything else is still the first layer
        var rgba = new byte[256 * 256 * 4];
        data.ReadPaint(0, 0, 0, 256, 256, rgba);
        Assert.Equal(255, rgba[(2 * 256 + 2) * 4 + 1]);
    }

    [Fact]
    public void ABigMap_FarCornersAreIndependentTiles()
    {
        var data = TerrainData.Create(4097, 4096, 16);
        data.SetHeight(0, 0, 1);
        data.SetHeight(4096, 4096, 2);
        data.SetWeights(4095, 4095, Enumerable.Repeat((byte)9, 16).ToArray());
        Assert.Equal(2, data.GetHeight(4096, 4096));
        Assert.True(data.LoadedTiles < 12);
        data.Save(Folder());
        var opened = TerrainData.Open(Folder());
        Assert.Equal(1, opened.GetHeight(0, 0));
        Assert.Equal(2, opened.GetHeight(4096, 4096));
        Assert.Equal(9, opened.GetWeight(15, 4095, 4095));
        Assert.True(Directory.GetFiles(Folder(), "*.bin").Length < 16);
    }
}
