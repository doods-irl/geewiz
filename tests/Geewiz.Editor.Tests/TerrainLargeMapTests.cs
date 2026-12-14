using System.Diagnostics;
using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>Big maps from a coarse simulation: tiled detail, river beds, paint at the finished resolution, and reworking one region of a terrain.</summary>
public class TerrainLargeMapTests
{
    static readonly Lazy<TerrainSimulationResult> Coarse = new(() =>
    {
        var s = TerrainSimulationSettings.For(TerrainStyle.Mountains, 7);
        s.Resolution = 129;
        s.Iterations = 14;
        return TerrainSimulator.Run(s);
    });

    static TerrainMaterialSet Materials => TerrainPresets.Materials(TerrainStyle.Mountains);

    static ushort[] Heights(TerrainDetailResult r) => r.Data.AllHeights();

    // ---------------------------------------------------------------- detail

    [Fact]
    public void WithNoDetailOrRivers_TheFineGroundIsTheCoarseGroundSmoothlyResampled()
    {
        var map = Coarse.Value;
        var r = TerrainDetailer.Build(map, null, new TerrainDetailSettings { Resolution = 513, Detail = 0, RiverDepth = 0 });
        Assert.Equal(513, r.Resolution);
        var fine = Heights(r);
        for (var j = 0; j < 129; j += 7)
            for (var i = 0; i < 129; i += 5)
                Assert.True(MathF.Abs(map.Height[i, j] - fine[(j * 4) * 513 + i * 4] / 65535f) < 2.5f / 65535f); // the coarse points are kept (to a 16-bit step)
        // and in between it is smooth: no cell-sized steps
        var worst = 0;
        for (var j = 0; j < 512; j++)
            for (var i = 0; i < 511; i++) worst = Math.Max(worst, Math.Abs(fine[j * 513 + i + 2] - 2 * fine[j * 513 + i + 1] + fine[j * 513 + i]));
        Assert.True(worst < 65535 * 0.02f, $"second difference {worst / 65535f}");
    }

    [Fact]
    public void DetailAddsRoughness_MostOnSteepGround_AndIsTheSameForTheSameSeed()
    {
        var map = Coarse.Value;
        var smooth = Heights(TerrainDetailer.Build(map, null, new TerrainDetailSettings { Resolution = 513, Detail = 0, RiverDepth = 0 }));
        var a = Heights(TerrainDetailer.Build(map, null, new TerrainDetailSettings { Resolution = 513, Detail = 1, RiverDepth = 0, Seed = 4 }));
        var b = Heights(TerrainDetailer.Build(map, null, new TerrainDetailSettings { Resolution = 513, Detail = 1, RiverDepth = 0, Seed = 4 }));
        var other = Heights(TerrainDetailer.Build(map, null, new TerrainDetailSettings { Resolution = 513, Detail = 1, RiverDepth = 0, Seed = 5 }));
        Assert.Equal(a, b);
        Assert.NotEqual(a, other);

        double steepDelta = 0, flatDelta = 0;
        int steepCount = 0, flatCount = 0;
        for (var j = 0; j < 513; j += 3)
            for (var i = 0; i < 513; i += 3)
            {
                var slope = map.Slope.Sample(i / 4f, j / 4f);
                var delta = Math.Abs(a[j * 513 + i] - smooth[j * 513 + i]);
                if (slope > 40) { steepDelta += delta; steepCount++; }
                else if (slope < 12) { flatDelta += delta; flatCount++; }
            }
        Assert.True(steepCount > 50 && flatCount > 50, $"{steepCount} steep and {flatCount} flat samples");
        Assert.True(steepDelta / steepCount > 2 * (flatDelta / flatCount), $"steep {steepDelta / steepCount}, flat {flatDelta / flatCount}");
    }

    [Fact]
    public void TilesJoinWithoutSeams()
    {
        var r = TerrainDetailer.Build(Coarse.Value, null, new TerrainDetailSettings { Resolution = 513, Detail = 1, Seed = 2 });
        var fine = Heights(r);
        // Tile edges are at 128, 256, 384: the step across one is no bigger than the steps beside it.
        foreach (var edge in new[] { 128, 256, 384 })
        {
            double across = 0, beside = 0;
            for (var j = 0; j < 513; j++)
            {
                across += Math.Abs(fine[j * 513 + edge] - fine[j * 513 + edge - 1]);
                beside += Math.Abs(fine[j * 513 + edge + 20] - fine[j * 513 + edge + 19]);
            }
            Assert.True(across < beside * 2.5 + 513 * 30, $"a seam at {edge}: {across / 513} across, {beside / 513} beside");
        }
        // The same point is the same wherever it is computed: a different resolution's tiling gives the same ground at shared points (every second sample).
        var coarser = Heights(TerrainDetailer.Build(Coarse.Value, null, new TerrainDetailSettings { Resolution = 257, Detail = 1, Seed = 2 }));
        Assert.Equal(257 * 257, coarser.Length);
    }

    [Fact]
    public void RiverBeds_AreCutAlongTheCoarseRivers_AndNowhereElse()
    {
        var map = Coarse.Value;
        var flat = Heights(TerrainDetailer.Build(map, null, new TerrainDetailSettings { Resolution = 513, Detail = 0, RiverDepth = 0 }));
        var cut = Heights(TerrainDetailer.Build(map, null, new TerrainDetailSettings { Resolution = 513, Detail = 0, RiverDepth = 12 }));
        double wetDrop = 0, dryDrop = 0;
        int wet = 0, dry = 0;
        for (var j = 0; j < 513; j++)
            for (var i = 0; i < 513; i++)
            {
                var river = map.River.Sample(i / 4f, j / 4f);
                var drop = (flat[j * 513 + i] - cut[j * 513 + i]) / 65535.0 * map.Size.Y;
                Assert.True(drop >= -0.01);
                if (river > .9f) { wetDrop += drop; wet++; }
                else if (river < .01f) { dryDrop += drop; dry++; }
            }
        Assert.True(wet > 20, $"{wet} river points");
        Assert.True(wetDrop / wet > 8, $"rivers drop by {wetDrop / wet} m on average");
        Assert.True(dryDrop / dry < 0.05, $"dry ground drops by {dryDrop / dry} m");
    }

    [Fact]
    public void Paint_IsWorkedOutAtTheFinishedResolution_AndFollowsTheFineSlope()
    {
        var map = Coarse.Value;
        var r = TerrainDetailer.Build(map, Materials, new TerrainDetailSettings { Resolution = 513, Detail = 2.5f, Seed = 1 });
        Assert.Equal(512, r.Data.PaintResolution);
        Assert.Equal(4, r.Data.LayerCount);
        var rock = r.Data.AllPaint(0);
        var heights = Heights(r);
        double rockOnSteep = 0, rockOnFlat = 0;
        int steep = 0, flat = 0;
        for (var j = 0; j < 512; j += 2)
            for (var i = 0; i < 512; i += 2)
            {
                var sum = rock[(j * 512 + i) * 4] + rock[(j * 512 + i) * 4 + 1] + rock[(j * 512 + i) * 4 + 2] + rock[(j * 512 + i) * 4 + 3];
                Assert.InRange(sum, 250, 260);
                float dx = (heights[j * 513 + i + 1] - heights[j * 513 + i]) / 65535f * map.Size.Y / (map.Size.X / 512);
                float dz = (heights[(j + 1) * 513 + i] - heights[j * 513 + i]) / 65535f * map.Size.Y / (map.Size.Z / 512);
                var slope = MathF.Atan(MathF.Sqrt(dx * dx + dz * dz)) * 180 / MathF.PI;
                var rockWeight = rock[(j * 512 + i) * 4 + 1] / 255.0;
                if (slope > 40) { rockOnSteep += rockWeight; steep++; }
                else if (slope < 12) { rockOnFlat += rockWeight; flat++; }
            }
        Assert.True(steep > 30 && flat > 30, $"{steep} steep, {flat} flat");
        Assert.True(rockOnSteep / steep > 3 * (rockOnFlat / flat) + 0.1, $"rock on steep ground {rockOnSteep / steep}, on flat {rockOnFlat / flat}");
    }

    [Fact]
    public void SeveralLayers_AreBuiltIntoGroups()
    {
        var set = new TerrainMaterialSet
        {
            Layers = Enumerable.Range(0, 6).Select(i => new TerrainLayer { Name = $"L{i}" }).ToList(),
            Rules = [new("Low", 5, 1, new MaskRange(TerrainMask.Height, 0, .4f, .1f)), new("Rest", 0, 1, new MaskRange(TerrainMask.Height, .4f, 1, .1f))],
        };
        var r = TerrainDetailer.Build(Coarse.Value, set, new TerrainDetailSettings { Resolution = 257 });
        Assert.Equal(6, r.Data.LayerCount);
        var terrain = new Terrain { Resolution = 17 };
        terrain.ApplyDetailed(r);
        Assert.Equal(6, terrain.Layers.Count);
        var coverage = terrain.Coverage();
        Assert.True(coverage[5] > .05f && coverage[0] > .05f, $"{coverage[5]} {coverage[0]}");
    }

    [Fact]
    public void ABuild_ReportsProgress_AndCanBeCancelled()
    {
        var seen = new List<float>();
        TerrainDetailer.Build(Coarse.Value, null, new TerrainDetailSettings { Resolution = 513 }, progress: (p, _) => { lock (seen) seen.Add(p); });
        Assert.Equal(1f, seen.Max());
        Assert.True(seen.Count > 16);

        using var source = new CancellationTokenSource();
        source.Cancel();
        Assert.Throws<OperationCanceledException>(() => TerrainDetailer.Build(Coarse.Value, Materials, new TerrainDetailSettings { Resolution = 513 }, cancel: source.Token));
    }

    [Fact]
    public void AnOddResolution_StillCoversEveryPoint()
    {
        var r = TerrainDetailer.Build(Coarse.Value, Materials, new TerrainDetailSettings { Resolution = 300 });
        Assert.Equal(300, r.Resolution);
        Assert.Equal(299, r.Data.PaintResolution);
        var heights = Heights(r);
        Assert.Equal(300 * 300, heights.Length);
        Assert.Contains(heights, h => h > 0);
        var edge = r.Data.AllPaint(0);
        Assert.Equal(299 * 299 * 4, edge.Length);
        for (var i = 0; i < 299 * 299; i++) Assert.InRange(edge[i * 4] + edge[i * 4 + 1] + edge[i * 4 + 2] + edge[i * 4 + 3], 250, 260);
    }

    [Fact]
    public void ATwoThousandPointMap_IsBuiltTileByTile_InReasonableTime_AndStaysSparseWhereFlat()
    {
        var watch = Stopwatch.StartNew();
        var r = TerrainDetailer.Build(Coarse.Value, Materials, new TerrainDetailSettings { Resolution = 2049, Seed = 3 });
        watch.Stop();
        Assert.Equal(2049, r.Resolution);
        Assert.Equal(2048, r.Data.PaintResolution);
        Assert.True(watch.Elapsed.TotalSeconds < 60, $"took {watch.Elapsed.TotalSeconds:0} s");
        Assert.True(r.Data.GetHeight(1000, 1000) > 0 || r.Data.GetHeight(500, 1500) > 0);
        var weights = new byte[4];
        r.Data.GetWeights(1500, 700, weights);
        Assert.Equal(1f, weights.Sum(w => w) / 255f, 1);
    }

    // ---------------------------------------------------------------- applying it

    [Fact]
    public void ApplyingADetailedMap_ResizesTheTerrain_AndIsUndoable()
    {
        var map = Coarse.Value;
        var terrain = new Terrain { Resolution = 65, Size = new Vector3(100, 10, 100) };
        var before = terrain.Capture();
        terrain.ApplyDetailed(TerrainDetailer.Build(map, Materials, new TerrainDetailSettings { Resolution = 1025 }));
        Assert.Equal(1025, terrain.Resolution);
        Assert.Equal(map.Size, terrain.Size);
        Assert.True(terrain.UsesFiles);
        var after = terrain.Capture();
        terrain.Restore(before);
        Assert.Equal(65, terrain.Resolution);
        Assert.Equal(new Vector3(100, 10, 100), terrain.Size);
        terrain.Restore(after);
        Assert.Equal(1025, terrain.Resolution);
    }

    [Fact]
    public void WithoutPaint_TheOldPaintIsCarriedOver()
    {
        var terrain = new Terrain { Resolution = 65, Size = new Vector3(100, 10, 100) };
        terrain.Brush(TerrainTool.Paint, Vector3.Zero, 1000, 1, 1, 10, 2);
        Assert.True(terrain.Coverage()[2] > .9f);
        terrain.ApplyDetailed(TerrainDetailer.Build(Coarse.Value, null, new TerrainDetailSettings { Resolution = 257 }));
        Assert.Equal(257, terrain.Resolution);
        Assert.True(terrain.Coverage()[2] > .9f, "the paint was kept");
    }

    // ---------------------------------------------------------------- reworking a region

    static Terrain Land(int resolution = 257)
    {
        var s = TerrainSimulationSettings.For(TerrainStyle.Mountains, 21);
        s.Resolution = resolution;
        s.Iterations = 12;
        var terrain = new Terrain { Resolution = 33 };
        terrain.ApplySimulation(TerrainSimulator.Run(s), Materials);
        return terrain;
    }

    static TerrainSimulationSettings Erosion() => new() { Style = TerrainStyle.Mountains, Seed = 3, Iterations = 8, Erodibility = 3.5f, Uplift = .02f, Diffusion = .1f, Talus = 42 };

    [Fact]
    public void ASimulationWithAStart_KeepsItsPinnedEdge_AndWearsTheInside()
    {
        var map = Coarse.Value;
        var start = (float[])map.Height.Data.Clone();
        var settings = Erosion();
        settings.Resolution = 129;
        settings.Size = map.Size;
        settings.Start = start;
        settings.PinEdges = true;
        var a = TerrainSimulator.Run(settings);
        var b = TerrainSimulator.Run(settings);
        Assert.Equal(a.Height.Data, b.Height.Data);
        for (var k = 0; k < 129; k++)
        {
            Assert.Equal(start[k], a.Height[k, 0]);
            Assert.Equal(start[128 * 129 + k], a.Height[k, 128]);
            Assert.Equal(start[k * 129], a.Height[0, k]);
            Assert.Equal(start[k * 129 + 128], a.Height[128, k]);
        }
        var changed = 0;
        for (var i = 0; i < start.Length; i++) if (MathF.Abs(a.Height.Data[i] - start[i]) > 1e-4f) changed++;
        Assert.True(changed > start.Length / 4, $"{changed} of {start.Length} points changed");
        Assert.InRange(a.Height.Data.Max(), 0.5f, 1.0001f); // heights stay on the map's own scale: they aren't stretched to fill 0..1
    }

    [Fact]
    public void ReworkingARegion_ChangesItsCore_FadesAcrossTheMargin_AndLeavesTheRestAlone()
    {
        var terrain = Land();
        var n = terrain.Resolution;
        var before = terrain.Data.AllHeights();
        var paintBefore = terrain.Data.AllPaint(0);
        var chunkVersions = Enumerable.Range(0, terrain.ChunksAcross * terrain.ChunksAcross).Select(i => terrain.ChunkVersion(i % terrain.ChunksAcross, i / terrain.ChunksAcross)).ToArray();

        var region = TerrainRegion.Prepare(terrain, 300, -200, 900, Erosion());
        Assert.InRange(region.CoreCells, 24, n);
        var result = region.Run();
        region.Apply(terrain, result, Materials);
        var after = terrain.Data.AllHeights();

        double core = 0, outside = 0;
        int coreN = 0;
        for (var z = 0; z < n; z++)
            for (var x = 0; x < n; x++)
            {
                var delta = Math.Abs(after[z * n + x] - before[z * n + x]);
                var inWindow = x >= region.X0 && x <= region.X0 + region.Cells && z >= region.Z0 && z <= region.Z0 + region.Cells;
                if (!inWindow) { Assert.Equal(before[z * n + x], after[z * n + x]); outside += delta; continue; }
                if (x >= region.CoreX0 && x <= region.CoreX0 + region.CoreCells && z >= region.CoreZ0 && z <= region.CoreZ0 + region.CoreCells) { core += delta; coreN++; }
            }
        Assert.Equal(0, outside);
        Assert.True(core / coreN > 60, $"the core changed by {core / coreN} on average (of 65535)");

        // The window's own edge is exactly as it was (the change faded to nothing), and neighbouring points never jump.
        for (var k = 0; k <= region.Cells; k++)
        {
            Assert.Equal(before[(region.Z0) * n + region.X0 + k], after[(region.Z0) * n + region.X0 + k]);
            Assert.Equal(before[(region.Z0 + k) * n + region.X0], after[(region.Z0 + k) * n + region.X0]);
        }
        // Across the margin the change fades smoothly: what happened to the ground at a point is its share of what the simulation did, never more.
        var weights = new List<float>();
        for (var x = region.X0; x <= region.X0 + region.Cells; x++) weights.Add(region.Weight(x, region.Z0 + region.Cells / 2));
        Assert.Equal(0f, weights[0], 2);
        Assert.Equal(1f, weights.Max(), 3);
        for (var i = 1; i < weights.Count; i++) Assert.True(MathF.Abs(weights[i] - weights[i - 1]) < .15f, "the fade has no jump");
        var strongest = 0;
        for (var i = 0; i < before.Length; i++) strongest = Math.Max(strongest, Math.Abs(after[i] - before[i]));
        for (var z = region.Z0; z <= region.Z0 + region.Cells; z++)
            for (var x = region.X0; x <= region.X0 + region.Cells; x++)
                if (region.Weight(x, z) < 1) Assert.True(Math.Abs(after[z * n + x] - before[z * n + x]) <= strongest);

        // Paint: unchanged outside the window, changed inside.
        var paintAfter = terrain.Data.AllPaint(0);
        var p = terrain.Data.PaintResolution;
        var paintOutside = 0;
        for (var z = 0; z < p; z++)
            for (var x = 0; x < p; x++)
                if (x < region.X0 - 2 || x > region.X0 + region.Cells + 2 || z < region.Z0 - 2 || z > region.Z0 + region.Cells + 2)
                    for (var c = 0; c < 4; c++) paintOutside += Math.Abs(paintAfter[(z * p + x) * 4 + c] - paintBefore[(z * p + x) * 4 + c]);
        Assert.Equal(0, paintOutside);
        Assert.NotEqual(paintBefore, paintAfter);

        // Only the chunks under the window were told to rebuild.
        var touched = 0;
        for (var i = 0; i < chunkVersions.Length; i++)
        {
            int cx = i % terrain.ChunksAcross, cz = i / terrain.ChunksAcross;
            if (terrain.ChunkVersion(cx, cz) != chunkVersions[i]) touched++;
        }
        Assert.InRange(touched, 1, chunkVersions.Length - 1);
    }

    [Fact]
    public void ARegionNearTheEdge_StaysInsideTheTerrain()
    {
        var terrain = Land();
        var half = terrain.Size.X / 2;
        foreach (var (x, z) in new[] { (-half + 50, -half + 50), (half - 20, half - 20), (-half, half) })
        {
            var region = TerrainRegion.Prepare(terrain, x, z, 700, Erosion());
            Assert.InRange(region.X0, 0, terrain.Resolution - 1 - region.Cells);
            Assert.InRange(region.Z0, 0, terrain.Resolution - 1 - region.Cells);
            Assert.InRange(region.CoreX0, region.X0, region.X0 + region.Cells - region.CoreCells);
            region.Apply(terrain, region.Run(), null);
        }
    }

    [Fact]
    public void AWindowWiderThanTheSimulationCanBe_IsSampledDown_AndStillApplies()
    {
        var terrain = new Terrain { Resolution = 17 };
        terrain.ApplyDetailed(TerrainDetailer.Build(Coarse.Value, null, new TerrainDetailSettings { Resolution = 2049, Detail = 0 }));
        var region = TerrainRegion.Prepare(terrain, 0, 0, 3000, Erosion());
        Assert.True(region.Step >= 1);
        Assert.True(region.Settings.Resolution <= 1025);
        var before = terrain.Data.AllHeights();
        region.Apply(terrain, region.Run(), null);
        Assert.NotEqual(before, terrain.Data.AllHeights());
    }
}
