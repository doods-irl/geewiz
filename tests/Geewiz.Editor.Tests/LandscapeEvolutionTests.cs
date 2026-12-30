using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>Erosion over years: water gathers into networks, soil is accounted for, rivers run downhill in the channels they cut. Set GEEWIZ_EROSION_DUMP=folder for pictures.</summary>
public class LandscapeEvolutionTests
{
    static readonly Vector3 Size = new(1500, 150, 1500);

    /// <summary>A rough slope falling towards +z.</summary>
    static float[] Slope(int n, int seed = 3)
    {
        var noise = new NoiseSource(seed);
        var h = new float[n * n];
        for (var y = 0; y < n; y++)
            for (var x = 0; x < n; x++)
            {
                float u = x / (float)(n - 1), v = y / (float)(n - 1);
                h[y * n + x] = 15 + (1 - v) * 70 + noise.Fbm(u * 4, v * 4, 0, 5) * 22 + MathF.Abs(u - .5f) * 30;
            }
        return h;
    }

    static ErosionSettings Settings(float years = 6000, int seed = 1) => new() { Seed = seed, Years = years, Resolution = 129 };

    static ErosionResult Run(ErosionSettings s, int n = 129) => LandscapeEvolution.Run(Slope(n), n, Size, s);

    [Fact]
    public void TheSameSeedGivesTheSameLand()
    {
        var a = Run(Settings());
        var b = Run(Settings());
        Assert.Equal(a.Heights, b.Heights);
        Assert.Equal(a.Rivers.SelectMany(r => r.Points), b.Rivers.SelectMany(r => r.Points));
        Assert.NotEqual(a.Heights, Run(Settings(seed: 2)).Heights);
    }

    [Fact]
    public void NoYearsLeavesTheHillsAlone()
    {
        var result = Run(new ErosionSettings { Years = 0, Resolution = 129, MaxRivers = 0 });
        var before = Slope(129);
        for (var y = 8; y < 121; y++)
            for (var x = 8; x < 121; x++) Assert.Equal(before[y * 129 + x], result.Heights[y * 129 + x], .6f);
    }

    [Fact]
    public void WaterWearsTheLandAndDropsSomeOfItAgain()
    {
        var result = Run(Settings());
        Assert.True(result.Eroded > 10_000, $"eroded {result.Eroded}");
        Assert.True(result.Deposited > 1_000 && result.Deposited < result.Eroded + result.Uplifted, $"deposited {result.Deposited}");
        Assert.True(result.Exported > 0);
        Assert.All(result.Heights, h => Assert.True(float.IsFinite(h) && h >= 0));
        Assert.True(Run(new ErosionSettings { Years = 6000, Resolution = 129, Deposition = 0 }).Deposited == 0);
    }

    [Fact]
    public void MoreYearsCutMore()
    {
        Assert.True(Run(Settings(12_000)).Eroded > Run(Settings(2_000)).Eroded * 1.5);
    }

    [Fact]
    public void DrainageGathersIntoNetworks()
    {
        var result = Run(Settings(12_000));
        Assert.True(result.Rivers.Count(r => !r.Oxbow) >= 3, $"{result.Rivers.Count} rivers");
        // Most of the ground drains through little; a few channels carry a great deal.
        var sorted = result.Drainage.Order().ToArray();
        Assert.True(sorted[^30] > sorted[sorted.Length / 2] * 100);
    }

    [Fact]
    public void RiversRunDownhillInTheValleysTheyCarved()
    {
        var n = 129;
        var result = Run(Settings(12_000), n);
        foreach (var river in result.Rivers.Where(r => !r.Oxbow))
        {
            Assert.Equal(river.Points.Count, river.Widths.Count);
            for (var i = 1; i < river.Points.Count; i++) Assert.True(river.Points[i].Y <= river.Points[i - 1].Y + 1e-3f);
            float Ground(float x, float z) => LandscapeEvolution.Bilinear(result.Heights, n, (x / Size.X + .5f) * (n - 1), (z / Size.Z + .5f) * (n - 1));
            var low = 0;
            foreach (var p in river.Points)
                if (Ground(p.X, p.Z) < p.Y + .5f && (Ground(p.X - 60, p.Z) + Ground(p.X + 60, p.Z) + Ground(p.X, p.Z - 60) + Ground(p.X, p.Z + 60)) / 4 > Ground(p.X, p.Z)) low++;
            Assert.True(low >= river.Points.Count * .6f, $"{low} of {river.Points.Count} points are in a valley");
        }
    }

    [Fact]
    public void GentleRiversMeander()
    {
        static float Sinuosity(ErosionResult r)
        {
            var main = r.Rivers[0].Points;
            var length = 0f;
            for (var i = 1; i < main.Count; i++) length += Vector3.Distance(main[i - 1], main[i]);
            return length / Vector3.Distance(main[0], main[^1]);
        }
        // A gentle plain with a shallow trough down it.
        var plain = new float[129 * 129];
        for (var y = 0; y < 129; y++)
            for (var x = 0; x < 129; x++) plain[y * 129 + x] = 5 + (128 - y) * .1f + MathF.Abs(x - 64) * .15f;
        ErosionResult On(float meander) => LandscapeEvolution.Run(plain, 129, Size, new ErosionSettings { Years = 15_000, Resolution = 129, Meander = meander, MaxRivers = 1 });
        var (straight, winding) = (On(0), On(1.5f));
        Assert.True(Sinuosity(winding) > Sinuosity(straight) * 1.03f, $"{Sinuosity(winding)} against {Sinuosity(straight)}");
    }

    [Fact]
    public void ProminenceControlsTheNetworkWithoutChangingTheRain()
    {
        var s = Settings(0);
        s.RiverProminence = 0;
        var off = Run(s);
        Assert.Empty(off.Rivers);
        s.RiverProminence = .75f;
        var sparse = Run(s);
        s.RiverProminence = 1.6f;
        var bold = Run(s);
        Assert.Equal(off.Drainage, bold.Drainage);
        Assert.NotEmpty(sparse.Rivers);
        Assert.True(bold.Rivers.Count >= sparse.Rivers.Count);
        Assert.True(bold.Rivers.Max(r => r.Widths.Max()) > sparse.Rivers.Max(r => r.Widths.Max()));
    }

    [Fact]
    public void CoastalBarsNeedSedimentAndDrift()
    {
        var s = Settings(12000);
        s.SeaLevel = 25;
        s.CoastalDrift = 1;
        var right = Run(s);
        Assert.InRange(right.CoastalDeposit, .01, right.Deposited);
        s.CoastalDrift = -1;
        var left = Run(s);
        Assert.True(left.CoastalDeposit > 0);
        Assert.NotEqual(right.Heights, left.Heights);
        s.CoastalDrift = 0;
        Assert.Equal(0, Run(s).CoastalDeposit);
        s.CoastalDrift = 1;
        s.Deposition = 0;
        Assert.Equal(0, Run(s).CoastalDeposit);
    }

    [Fact]
    public void SeaMouthsRemainConnectedAfterTheBanksAreCarved()
    {
        const int n = 129;
        var s = Settings(15000);
        s.SeaLevel = 25;
        var land = Run(s);
        var reached = new HashSet<int>();
        var queue = new Queue<int>();
        void Visit(int index)
        {
            if (land.Heights[index] < s.SeaLevel && reached.Add(index)) queue.Enqueue(index);
        }
        for (int i = 0; i < n*n; i++)
            if (i%n == 0 || i%n == n-1 || i < n || i >= n*(n-1)) Visit(i);
        while (queue.TryDequeue(out int i))
        {
            if (i%n > 0) Visit(i-1);
            if (i%n < n-1) Visit(i+1);
            if (i >= n) Visit(i-n);
            if (i < n*(n-1)) Visit(i+n);
        }
        var mouths = land.Rivers.Where(r => !r.Oxbow && r.Points[^1].Y == s.SeaLevel).ToList();
        Assert.NotEmpty(mouths);
        foreach (var river in mouths)
        {
            var p = river.Points[^1];
            int x = (int)MathF.Round((p.X/Size.X + .5f)*(n-1));
            int z = (int)MathF.Round((p.Z/Size.Z + .5f)*(n-1));
            Assert.Contains(z*n+x, reached);
        }
    }

    [Fact]
    public void TheSeaCollectsADelta()
    {
        var s = Settings(15_000);
        s.SeaLevel = 25;
        var result = Run(s);
        var before = Slope(129);
        var built = 0;
        for (var i = 0; i < before.Length; i++)
            if (before[i] < 22 && result.Heights[i] > before[i] + 1) built++;
        Assert.True(built > 10, $"{built} points of sea floor built up");
    }

    [Fact]
    public void CliffsCollapseToTheAngleTheyCanStand()
    {
        var n = 65;
        var h = new float[n * n];
        for (var y = 0; y < n; y++)
            for (var x = n / 2; x < n; x++) h[y * n + x] = 100;
        var result = LandscapeEvolution.Run(h, n, new Vector3(320, 100, 320), new ErosionSettings { Years = 4000, Talus = 30, Resolution = n, MaxRivers = 0 });
        var steepest = 0f;
        for (var y = 8; y < n - 8; y++)
            for (var x = 8; x < n - 8; x++) steepest = Math.Max(steepest, MathF.Abs(result.Heights[y * n + x + 1] - result.Heights[y * n + x]) / 5);
        Assert.True(steepest < 1, $"steepest {steepest} metres per metre");
    }

    [Fact]
    public void CancellingStopsIt()
    {
        var source = new CancellationTokenSource();
        Assert.ThrowsAny<OperationCanceledException>(() => LandscapeEvolution.Run(Slope(65), 65, Size, Settings(), (_, _) => source.Cancel(), source.Token));
    }

    [Fact]
    public void AFinerTerrainKeepsItsSizeAndTakesThePaint()
    {
        var terrain = new Terrain { Resolution = 257, Size = Size };
        new Entity { Name = "Ground" }.Add(terrain);
        var from = Slope(257);
        for (var z = 0; z < 257; z++)
            for (var x = 0; x < 257; x++) terrain.SetHeightAtGrid(x, z, from[z * 257 + x]);
        var before = terrain.Capture();
        var result = LandscapeEvolution.Run(terrain.HeightsInMetres(), 257, terrain.Size, Settings());
        terrain.ApplyErosion(result, TerrainPresets.Materials(TerrainStyle.Hills));
        Assert.Equal(257, terrain.Resolution);
        Assert.Equal(result.Heights[100 * 257 + 100], terrain.HeightAtGrid(100, 100), .05f);
        terrain.Restore(before);
        Assert.Equal(from[100 * 257 + 100], terrain.HeightAtGrid(100, 100), .05f);
    }

    [Fact]
    public void Pictures()
    {
        if (Environment.GetEnvironmentVariable("GEEWIZ_EROSION_DUMP") is not { Length: > 0 } folder) return;
        Directory.CreateDirectory(folder);
        foreach (var (resolution, years) in new[] { (257, 20_000f), (513, 5_000f), (513, 20_000f), (513, 60_000f) })
        {
            var from = Slope(513);
            var s = new ErosionSettings { Years = years, Resolution = resolution, SeaLevel = 18 };
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var result = LandscapeEvolution.Run(from, 513, new Vector3(2000, 150, 2000), s);
            Console.WriteLine($"EROSION {resolution} {years} years: {clock.Elapsed.TotalSeconds:0.0} s, {result.Rivers.Count} rivers, {result.Cutoffs} cutoffs, eroded {result.Eroded:0} deposited {result.Deposited:0} exported {result.Exported:0}");
            float Ground(float x, float z) => LandscapeEvolution.Bilinear(result.Heights, 513, (x / 2000 + .5f) * 512, (z / 2000 + .5f) * 512);
            var depths = result.Rivers.Where(r => !r.Oxbow).SelectMany(r => r.Points.Skip(1).Select((p, i) =>
            {
                var way = Vector2.Normalize(new Vector2(p.X - r.Points[i].X, p.Z - r.Points[i].Z));
                return (Ground(p.X - way.Y * 120, p.Z + way.X * 120) + Ground(p.X + way.Y * 120, p.Z - way.X * 120)) / 2 - p.Y;
            })).Order().ToArray();
            Console.WriteLine($"EROSION valley depth 120 m either side: median {depths[depths.Length / 2]:0.0} m, upper tenth {depths[depths.Length * 9 / 10]:0.0} m");
            Picture(Path.Combine(folder, $"after-{resolution}-{years:0}.bmp"), result.Heights, 513, 2000, s.SeaLevel, result.Rivers);
            Picture(Path.Combine(folder, "before.bmp"), from, 513, 2000, s.SeaLevel, []);
        }
    }

    static void Picture(string path, float[] h, int n, float size, float sea, IReadOnlyList<ErosionRiver> rivers)
    {
        var rgb = new byte[n * n * 3];
        var cell = size / (n - 1);
        var light = Vector3.Normalize(new Vector3(-1, 1.2f, -1));
        for (var y = 0; y < n; y++)
            for (var x = 0; x < n; x++)
            {
                float At(int px, int py) => h[Math.Clamp(py, 0, n - 1) * n + Math.Clamp(px, 0, n - 1)];
                var normal = Vector3.Normalize(new Vector3((At(x - 1, y) - At(x + 1, y)) / (2 * cell) * 2.5f, 1, (At(x, y - 1) - At(x, y + 1)) / (2 * cell) * 2.5f));
                var t = Math.Clamp(At(x, y) / 120, 0, 1);
                var c = Vector3.Lerp(new Vector3(95, 125, 70), new Vector3(190, 165, 120), t);
                if (At(x, y) <= sea) c = new Vector3(60, 100, 140);
                c *= Math.Clamp(.35f + Vector3.Dot(normal, light) * .85f, 0, 1.2f);
                for (var k = 0; k < 3; k++) rgb[(y * n + x) * 3 + k] = (byte)Math.Clamp(k == 0 ? c.X : k == 1 ? c.Y : c.Z, 0, 255);
            }
        foreach (var river in rivers)
        {
            var spline = new Spline { Points = [.. river.Points] };
            for (var k = 0; k <= 4000; k++)
            {
                var p = spline.EvaluateLocal(k / 4000f);
                var r = Math.Max((int)(river.Widths[(int)(k / 4000f * (river.Widths.Count - 1))] / cell / 2), 0);
                for (var dy = -r; dy <= r; dy++)
                    for (var dx = -r; dx <= r; dx++)
                    {
                        int x = (int)MathF.Round((p.X / size + .5f) * (n - 1)) + dx, y = (int)MathF.Round((p.Z / size + .5f) * (n - 1)) + dy;
                        if (x < 0 || y < 0 || x >= n || y >= n) continue;
                        var i = (y * n + x) * 3;
                        (rgb[i], rgb[i + 1], rgb[i + 2]) = river.Oxbow ? ((byte)80, (byte)170, (byte)200) : ((byte)40, (byte)110, (byte)230);
                    }
            }
        }
        var row = (n * 3 + 3) / 4 * 4;
        using var w = new BinaryWriter(File.Create(path));
        w.Write((byte)'B'); w.Write((byte)'M'); w.Write(54 + row * n); w.Write(0); w.Write(54); w.Write(40); w.Write(n); w.Write(-n);
        w.Write((short)1); w.Write((short)24); w.Write(new byte[24]);
        var line = new byte[row];
        for (var y = 0; y < n; y++)
        {
            for (var x = 0; x < n; x++) (line[x * 3], line[x * 3 + 1], line[x * 3 + 2]) = (rgb[(y * n + x) * 3 + 2], rgb[(y * n + x) * 3 + 1], rgb[(y * n + x) * 3]);
            w.Write(line);
        }
    }

    // ---------------------------------------------------------------- hydraulic geometry

    [Fact]
    public void ReachWidthFollowsSlopeBanksAndBraidingThresholds()
    {
        const float km2 = 1e6f;
        // Steeper is narrower at the same discharge (Finnegan et al. 2005), gentle is wider.
        Assert.True(LandscapeEvolution.Reach(.05f, km2, 0, 0).Factor < LandscapeEvolution.Reach(.002f, km2, 0, 0).Factor);
        // Rooted banks hold a channel narrower (Hey and Thorne 1986).
        Assert.True(LandscapeEvolution.Reach(.005f, km2, 0, .5f).Factor < .6f * LandscapeEvolution.Reach(.005f, km2, 0, 0).Factor);
        // Alluvial reaches well above Leopold and Wolman's threshold braid; bedrock or gentle ones do not.
        float threshold = .012f * MathF.Pow(LandscapeEvolution.Bankfull(20 * km2), -.44f);
        Assert.True(LandscapeEvolution.Reach(threshold * 2.5f, 20 * km2, 1, 0).Braid > .9f);
        Assert.Equal(0, LandscapeEvolution.Reach(threshold * 2.5f, 20 * km2, 0, 0).Braid);
        Assert.Equal(0, LandscapeEvolution.Reach(threshold * .5f, 20 * km2, 1, 0).Braid);
        // Braided beds are wide and shallow, steep bedrock narrow and deep.
        Assert.True(LandscapeEvolution.Aspect(.005f, 1) > 30 && LandscapeEvolution.Aspect(.08f, 0) < 8);
        Assert.InRange(LandscapeEvolution.Bankfull(km2), .99f, 1.01f);
    }

    [Fact]
    public void RiversWidenWithDischargeAndVaryAlongTheirLength()
    {
        var s = Settings(15_000);
        s.MaxRivers = 6;
        var land = Run(s);
        var stats = land.RiverStats;
        Assert.True(stats.Channels > 0);
        // Downstream hydraulic geometry: real rivers give b of about 0.4 to 0.6.
        Assert.InRange(stats.WidthExponent, .35f, .7f);
        // Pools, riffles and changing reaches, not an even ribbon.
        Assert.InRange(stats.WidthVariation, .04f, .3f);
        foreach (var river in land.Rivers.Where(r => !r.Oxbow))
        {
            Assert.NotNull(river.Depths);
            Assert.Equal(river.Points.Count, river.Depths!.Count);
            Assert.Equal(river.Points.Count, river.Discharge!.Count);
            int narrower = 0;
            for (int i = 1; i < river.Widths.Count; i++) if (river.Widths[i] < river.Widths[i - 1] * .97f) narrower++;
            Assert.True(narrower > 0, "a river never narrows downstream");
            Assert.True(river.Depths.Max() > river.Depths.Min() * 1.2f);
        }
    }

    [Fact]
    public void ARiseInTheBed_DoesNotLeaveARiverDry()
    {
        var (dry, all) = (0, 0);
        for (int seed = 1; seed <= 4; seed++)
        {
            var s = Settings(15_000, seed);
            s.MaxRivers = 6;
            foreach (var river in Run(s).Rivers.Where(r => !r.Oxbow))
            {
                all += river.Widths.Count;
                dry += river.Widths.Count(w => w < .5f);
                for (int i = 1; i < river.Points.Count; i++) Assert.True(river.Points[i].Y <= river.Points[i - 1].Y + 1e-3f, "water runs uphill");
            }
        }
        // (40 of 1216 before the bed was worn through; a few springs remain narrow)
        Assert.True(dry <= all / 100, $"{dry} of {all} places dry");
    }

    [Fact]
    public void RiverMetricsRecoverKnownGeometry()
    {
        // A straight river whose width is exactly 3 √Q: b = 0.5 and sinuosity 1.
        var points = Enumerable.Range(0, 40).Select(i => new Vector3(0, 0, -i * 10f)).ToList();
        var q = Enumerable.Range(0, 40).Select(i => 1 + i * .5f).ToList();
        var river = new ErosionRiver(points, [.. q.Select(v => 3 * MathF.Sqrt(v))], 1, Depths: [.. q.Select(_ => 1f)], Discharge: q, Braiding: [.. q.Select(_ => 0f)]);
        var stats = RiverMetrics.Measure([river]);
        Assert.InRange(stats.WidthExponent, .49f, .51f);
        Assert.InRange(stats.Sinuosity, .99f, 1.01f);
        Assert.Equal(0, stats.BraidedShare);
        // Oxbows and rivers without discharge are left out.
        Assert.Equal(0, RiverMetrics.Measure([river with { Oxbow = true }]).Channels);
    }
}
