using System.Numerics;

namespace Geewiz.Editor.Tests;

public class NoiseAndHashingTests
{
    [Fact]
    public void Hashing_IsStable_AndSpreadsNeighbours()
    {
        Assert.Equal(Hashing.Hash(3, 4, 5, 9), Hashing.Hash(3, 4, 5, 9));
        Assert.NotEqual(Hashing.Hash(3, 4, 5, 9), Hashing.Hash(3, 4, 5, 10));
        Assert.NotEqual(Hashing.Hash(3, 4, 5), Hashing.Hash(4, 4, 5));
        Assert.Equal(Hashing.Stable("level-3"), Hashing.Stable("level-3")); // never changes between runs: FNV-1a of this text
        Assert.Equal(0xaf63dc4c8601ec8cUL, Hashing.Stable("a"));            // the published FNV-1a 64 value
        var values = Enumerable.Range(0, 5000).Select(i => Hashing.Hash01(i)).ToArray();
        Assert.All(values, v => Assert.InRange(v, 0f, 1f));
        Assert.InRange(values.Average(), .47, .53);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(42)]
    public void Noise_IsDeterministicPerSeed_AndSeedsDiffer(int seed)
    {
        var a = new NoiseSource(seed);
        var b = new NoiseSource(seed);
        var other = new NoiseSource(seed + 1);
        var same = 0;
        for (var i = 0; i < 200; i++)
        {
            float x = i * .37f + .1f, y = i * .21f + .3f, z = i * .11f;
            Assert.Equal(a.Perlin(x, y, z), b.Perlin(x, y, z));
            Assert.Equal(a.Simplex(x, y), b.Simplex(x, y));
            if (MathF.Abs(a.Perlin(x, y, z) - other.Perlin(x, y, z)) < 1e-6f) same++;
        }
        Assert.True(same < 20, "a different seed should give a different field");
    }

    [Fact]
    public void Noise_StaysInRange_HasNoBias_AndIsContinuous()
    {
        var noise = new NoiseSource(7);
        var perlin = new List<float>();
        var simplex = new List<float>();
        var worstJump = 0f;
        for (var i = 0; i < 4000; i++)
        {
            float x = i * .0173f, y = i * .0091f + 3, z = i * .0057f;
            var p = noise.Perlin(x, y, z);
            perlin.Add(p);
            simplex.Add(noise.Simplex(x, y));
            Assert.InRange(noise.Value(x, y, z), -1.001f, 1.001f);
            Assert.InRange(noise.Simplex(x, y, z), -1.05f, 1.05f);
            worstJump = MathF.Max(worstJump, MathF.Abs(p - noise.Perlin(x + .001f, y, z)));
        }
        Assert.All(perlin, v => Assert.InRange(v, -1.01f, 1.01f));
        Assert.All(simplex, v => Assert.InRange(v, -1.05f, 1.05f));
        Assert.InRange(perlin.Average(), -.08, .08);
        Assert.InRange(perlin.Max() - perlin.Min(), 1.0, 2.1);  // it does use the range
        Assert.True(worstJump < .02f, $"noise jumped by {worstJump} over a thousandth of a cell");
    }

    [Fact]
    public void TiledNoise_RepeatsExactly()
    {
        var noise = new NoiseSource(3);
        for (var i = 0; i < 50; i++)
        {
            float x = i * .31f, y = i * .17f, z = i * .23f;
            Assert.Equal(noise.PerlinTiled(x, y, z, 8), noise.PerlinTiled(x + 8, y, z, 8), 4);
            Assert.Equal(noise.PerlinTiled(x, y, z, 8), noise.PerlinTiled(x, y + 8, z + 16, 8), 4);
        }
    }

    [Fact]
    public void Cellular_GivesDistances_AndEdges()
    {
        var noise = new NoiseSource(1);
        for (var i = 0; i < 200; i++)
        {
            var sample = noise.Cellular(i * .13f, i * .29f, 0);
            Assert.True(sample.F1 >= 0 && sample.F2 >= sample.F1);
            Assert.True(sample.F1 < 1.5f);
            Assert.True(sample.Edge >= 0);
        }
        Assert.Equal(noise.Cellular(2.5f, 3.5f, 0).Cell, noise.Cellular(2.5f, 3.5f, 0).Cell);
    }

    [Fact]
    public void FractalLayers_StayNormalised_AndRidgedIsPositive()
    {
        var noise = new NoiseSource(5);
        for (var i = 0; i < 500; i++)
        {
            float x = i * .07f, y = i * .05f;
            Assert.InRange(noise.Fbm(x, y), -1.01f, 1.01f);
            Assert.InRange(noise.Ridged(x, y), 0f, 1.01f);
            Assert.InRange(noise.Billow(x, y), 0f, 1.01f);
            Assert.True(float.IsFinite(noise.Warped(x, y)));
        }
        var curl = noise.Curl(1.3f, 2.7f);
        Assert.True(float.IsFinite(curl.X) && float.IsFinite(curl.Y));
    }
}

public class SamplingTests
{
    [Fact]
    public void PoissonDisc_KeepsItsDistance_AndFillsTheArea()
    {
        var points = Sampling.PoissonDisc(50, 40, 2, seed: 3);
        Assert.True(points.Count > 150, $"{points.Count} points");
        Assert.All(points, p => Assert.True(p.X >= 0 && p.X < 50 && p.Y >= 0 && p.Y < 40));
        var closest = float.MaxValue;
        for (var i = 0; i < points.Count; i++)
            for (var j = i + 1; j < points.Count; j++) closest = MathF.Min(closest, Vector2.Distance(points[i], points[j]));
        Assert.True(closest >= 2 - 1e-4f, $"two points were {closest} apart");
        Assert.Equal(points, Sampling.PoissonDisc(50, 40, 2, seed: 3)); // repeatable
        Assert.NotEqual(points, Sampling.PoissonDisc(50, 40, 2, seed: 4));
    }

    [Fact]
    public void PoissonDisc_CanThinOut_WhereTheRadiusGrows()
    {
        var points = Sampling.PoissonDisc(100, 20, p => 1 + p.X / 20, 1, 6, seed: 2); // radius 1 at the left, 6 at the right
        var left = points.Count(p => p.X < 25);
        var right = points.Count(p => p.X >= 75);
        Assert.True(left > right * 4, $"left {left} vs right {right}");
    }

    [Fact]
    public void LowDiscrepancySequences_CoverEvenly()
    {
        Assert.Equal(.5f, Sampling.Halton(0, 2));
        Assert.Equal(.25f, Sampling.Halton(1, 2));
        Assert.Equal(1f / 3, Sampling.Halton(0, 3), 4);
        var halves = Enumerable.Range(0, 1000).Count(i => Sampling.Halton(i, 2) < .5f);
        Assert.InRange(halves, 499, 501);
        Assert.All(Enumerable.Range(0, 100), i => Assert.InRange(Sampling.SunflowerDisc(i, 100).Length(), 0f, 1f));
        Assert.All(Enumerable.Range(0, 100), i => Assert.Equal(1f, Sampling.FibonacciSphere(i, 100).Length(), 4));
        var jittered = Sampling.JitteredGrid(10, 10, 2, 1).ToList();
        Assert.Equal(25, jittered.Count);
        Assert.All(Enumerable.Range(0, 5), x => Assert.Contains(jittered, p => p.X >= x * 2 && p.X < x * 2 + 2));
    }
}

[Collection("MainThread")]
public class JobTests
{
    [Fact]
    public void ParallelFor_VisitsEveryIndexOnce()
    {
        var counts = new int[1000];
        Jobs.ParallelFor(0, counts.Length, i => Interlocked.Increment(ref counts[i]));
        Assert.All(counts, c => Assert.Equal(1, c));
        var cells = new int[30 * 20];
        Jobs.ParallelFor2D(30, 20, (x, y) => cells[y * 30 + x] = x + y * 1000);
        Assert.Equal(29 + 19 * 1000, cells[^1]);
    }

    // The game loop pumps the one shared queue, so a test running a game session at the same moment may run these callbacks for us: wait for the result, pumping as we go.
    static bool PumpUntil(Func<bool> done, int milliseconds = 3000) => SpinWait.SpinUntil(() => { MainThread.Pump(); return done(); }, milliseconds);

    [Fact]
    public void BackgroundJobs_FinishOffThread_AndHandTheResultBackThroughTheQueue()
    {
        int? workThread = null, resultThread = null, result = null;
        var job = Jobs.Run(_ => { workThread = Environment.CurrentManagedThreadId; return 6 * 7; }).Then(value => { resultThread = Environment.CurrentManagedThreadId; result = value; });
        SpinWait.SpinUntil(() => job.IsDone, 2000); // (waiting on Result straight away can run the work inline on this thread)
        Assert.Equal(42, job.Result);
        Assert.True(PumpUntil(() => result is not null));
        Assert.Equal(42, result);
        Assert.NotEqual(workThread, resultThread);   // the finishing step ran on a pumping thread, never on the worker
    }

    [Fact]
    public void FailedJobs_ReportTheirError_AndNeverCallThen()
    {
        var thenRan = false;
        Exception? error = null;
        var job = Jobs.Run<int>(_ => throw new InvalidOperationException("boom")).Then(_ => thenRan = true).OnError(e => error = e);
        Assert.True(PumpUntil(() => error is not null));
        Assert.True(job.IsFaulted);
        Assert.False(thenRan);
        Assert.Equal("boom", error?.Message);
    }

    [Fact]
    public void Pump_StopsWithinItsBudget_AndKeepsTheRest()
    {
        var queue = new WorkQueue(); // its own queue, so nothing else can run these
        var ran = 0;
        for (var i = 0; i < 20; i++) queue.Post(() => { ran++; Thread.Sleep(5); });
        var first = queue.Pump(budgetMilliseconds: 12);
        Assert.InRange(first, 1, 10);
        Assert.True(queue.Pending > 0);
        queue.Pump(budgetMilliseconds: 1000);
        Assert.Equal(20, ran);
    }
}

public class FftTests
{
    [Fact]
    public void Forward_FindsASineWave_AndInverseGivesItBack()
    {
        const int n = 64;
        var signal = Enumerable.Range(0, n).Select(i => new System.Numerics.Complex(Math.Sin(2 * Math.PI * 5 * i / n), 0)).ToArray();
        var original = signal.ToArray();
        Fft.Forward(signal);
        Assert.Equal(n / 2.0, signal[5].Magnitude, 6);                 // all the energy is at frequency 5 (and its mirror)
        Assert.Equal(n / 2.0, signal[n - 5].Magnitude, 6);
        Assert.True(signal.Where((_, i) => i != 5 && i != n - 5).All(c => c.Magnitude < 1e-9));
        Fft.Inverse(signal);
        for (var i = 0; i < n; i++) Assert.Equal(original[i].Real, signal[i].Real, 9);
    }

    [Fact]
    public void TwoDimensions_RoundTrip_AndRejectBadSizes()
    {
        var random = new Random(1);
        var grid = Enumerable.Range(0, 16 * 8).Select(_ => new System.Numerics.Complex(random.NextDouble(), 0)).ToArray();
        var copy = grid.ToArray();
        Fft.Forward2D(grid, 16, 8);
        Fft.Inverse2D(grid, 16, 8);
        for (var i = 0; i < grid.Length; i++) Assert.Equal(copy[i].Real, grid[i].Real, 9);
        Assert.Throws<ArgumentException>(() => Fft.Forward(new System.Numerics.Complex[12]));
        Assert.Equal(16, Fft.NextPowerOfTwo(9));
    }
}

public class MeshingTests
{
    static readonly Vector2[] Square = [new(0, 0), new(4, 0), new(4, 4), new(0, 4)];
    static readonly Vector2[] LShape = [new(0, 0), new(4, 0), new(4, 2), new(2, 2), new(2, 4), new(0, 4)];

    [Fact]
    public void Polygons_MeasureAndTest()
    {
        Assert.Equal(16, Polygon2D.Area(Square));
        Assert.Equal(12, Polygon2D.Area(LShape));
        Assert.True(Polygon2D.IsCounterClockwise(Square));
        Assert.False(Polygon2D.IsCounterClockwise(Square.Reverse().ToArray()));
        Assert.Equal(new Vector2(2, 2), Polygon2D.Centroid(Square));
        Assert.True(Polygon2D.Contains(LShape, new Vector2(1, 3)));
        Assert.False(Polygon2D.Contains(LShape, new Vector2(3, 3))); // in the notch
        Assert.True(Polygon2D.IsConvex(Square));
        Assert.False(Polygon2D.IsConvex(LShape));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void EarClipping_CoversAConcaveShapeExactly(int shape)
    {
        var polygon = shape == 0 ? LShape : LShape.Reverse().ToArray(); // either winding
        var triangles = Triangulation.EarClip(polygon);
        Assert.Equal((polygon.Length - 2) * 3, triangles.Length);
        float area = 0;
        for (var i = 0; i < triangles.Length; i += 3)
        {
            var corners = new[] { polygon[triangles[i]], polygon[triangles[i + 1]], polygon[triangles[i + 2]] };
            Assert.True(Polygon2D.SignedArea(corners) > 0, "triangles are counter-clockwise");
            area += Polygon2D.Area(corners);
        }
        Assert.Equal(12, area, 4);
    }

    [Fact]
    public void ConvexHull_DropsInteriorPoints()
    {
        var hull = ConvexHull.Compute([new(0, 0), new(4, 0), new(4, 4), new(0, 4), new(2, 2), new(1, 3), new(2, 0)]);
        Assert.Equal(4, hull.Count);
        Assert.True(Polygon2D.IsCounterClockwise(hull));
        Assert.Equal(16, Polygon2D.Area(hull));
    }

    [Fact]
    public void PathFrames_DoNotSpin_WhereAPathGoesVertical()
    {
        // A path that rises straight up: "always point up" would be undefined here; the frames just carry on.
        var up = Enumerable.Range(0, 20).Select(i => new Vector3(0, i, 0)).ToList();
        var frames = PathFrames.Build(up, Vector3.UnitX);
        Assert.All(frames, f =>
        {
            Assert.Equal(1f, f.Normal.Length(), 4);
            Assert.True(MathF.Abs(Vector3.Dot(f.Normal, f.Tangent)) < 1e-4f);
            Assert.True(Vector3.Dot(f.Normal, Vector3.UnitX) > .99f, "the normal keeps its side");
        });
        Assert.Equal(19, frames[^1].Distance, 3);

        // A loop: the frames close up without a sudden twist at the seam.
        var circle = Enumerable.Range(0, 48).Select(i => new Vector3(MathF.Cos(i * MathF.Tau / 48) * 5, 0, MathF.Sin(i * MathF.Tau / 48) * 5)).ToList();
        var loop = PathFrames.Build(circle, closed: true);
        var seam = MathF.Acos(Math.Clamp(Vector3.Dot(loop[^1].Normal, loop[0].Normal), -1, 1)) * 180 / MathF.PI;
        Assert.True(seam < 15, $"{seam}° of twist at the seam");
    }

    [Fact]
    public void MeshBuilder_BuildsBoxesCylindersAndSweeps()
    {
        var box = new MeshBuilder();
        box.AddBox(Vector3.Zero, new Vector3(2, 2, 2));
        var boxMesh = box.ToMesh("Box");
        Assert.Equal(12, boxMesh.TriangleCount);
        Assert.Equal(new Vector3(-1, -1, -1), boxMesh.Bounds.Min);
        Assert.Equal(new Vector3(1, 1, 1), boxMesh.Bounds.Max);

        var cylinder = new MeshBuilder();
        cylinder.AddCylinder(1, 2, 16);
        Assert.Equal(2, cylinder.ToMesh().Bounds.Max.Y);

        var pipe = new MeshBuilder();
        var circle = Enumerable.Range(0, 12).Select(i => new Vector2(MathF.Cos(i * MathF.Tau / 12), MathF.Sin(i * MathF.Tau / 12)) * .5f).ToList();
        pipe.Sweep(circle, PathFrames.Build([new Vector3(0, 0, 0), new Vector3(0, 0, -5), new Vector3(0, 0, -10)]), closedProfile: true, caps: true);
        var pipeMesh = pipe.ToMesh();
        Assert.True(pipeMesh.TriangleCount >= 2 * 12 * 2 + 24);
        Assert.InRange(pipeMesh.Bounds.Min.X, -.51f, -.49f);
        Assert.InRange(pipeMesh.Bounds.Min.Z, -10.01f, -9.99f);
        Assert.All(pipeMesh.Normals, n => Assert.InRange(n.Length(), .99f, 1.01f));

        var floor = new MeshBuilder();
        floor.AddPolygonXZ(LShape, 1);
        var floorMesh = floor.ToMesh();
        Assert.Equal(4, floorMesh.TriangleCount);
        for (var i = 0; i < floorMesh.Indices.Count; i += 3)
        {
            var normal = new Triangle(floorMesh.Positions[(int)floorMesh.Indices[i]], floorMesh.Positions[(int)floorMesh.Indices[i + 1]], floorMesh.Positions[(int)floorMesh.Indices[i + 2]]).Normal;
            Assert.True(normal.Y > .99f, "the floor faces up");
        }

        var merged = new MeshBuilder();
        merged.Append(boxMesh, Matrix4x4.CreateTranslation(10, 0, 0));
        merged.Append(boxMesh, Matrix4x4.CreateTranslation(-10, 0, 0));
        Assert.Equal(24, merged.TriangleCount);
        Assert.Equal(new Vector3(-11, -1, -1), merged.ToMesh().Bounds.Min);
    }

    [Fact]
    public void RecalculatedNormals_PointOutOfASmoothShape()
    {
        var builder = new MeshBuilder();
        builder.AddCylinder(1, 2, 12, caps: false);
        builder.RecalculateNormals();
        var mesh = builder.ToMesh();
        for (var i = 0; i < mesh.Positions.Count; i++)
        {
            var radial = new Vector3(mesh.Positions[i].X, 0, mesh.Positions[i].Z);
            if (radial.Length() > .5f) Assert.True(Vector3.Dot(mesh.Normals[i], Vector3.Normalize(radial)) > .9f);
        }
    }
}

public class SpatialAndSearchTests
{
    static BoundingBox Box(float x, float y, float z, float half = .5f) => new(new Vector3(x - half, y - half, z - half), new Vector3(x + half, y + half, z + half));

    [Fact]
    public void Octree_FindsOverlaps_LikeABruteForceScan()
    {
        var tree = new Octree<int>(new BoundingBox(new Vector3(-50), new Vector3(50)), capacity: 4);
        var random = new RandomStream(11);
        var boxes = new Dictionary<int, BoundingBox>();
        for (var i = 0; i < 500; i++)
        {
            var box = Box(random.Range(-60, 60), random.Range(-60, 60), random.Range(-60, 60), random.Range(.2f, 3));
            boxes[i] = box;
            tree.Insert(i, box);
        }
        Assert.Equal(500, tree.Count);
        for (var q = 0; q < 30; q++)
        {
            var area = Box(random.Range(-50, 50), random.Range(-50, 50), random.Range(-50, 50), random.Range(2, 15));
            var expected = boxes.Where(b => Geometry.Overlap(b.Value, area)).Select(b => b.Key).OrderBy(i => i).ToList();
            Assert.Equal(expected, tree.Query(area).OrderBy(i => i).ToList());
        }
    }

    [Fact]
    public void Octree_MovesRemovesAndRaycasts()
    {
        var tree = new Octree<string>(new BoundingBox(new Vector3(-10), new Vector3(10)));
        tree.Insert("near", Box(0, 0, -3));
        tree.Insert("far", Box(0, 0, -8));
        tree.Insert("aside", Box(5, 0, -3));
        var hits = tree.Raycast(new Ray(Vector3.Zero, -Vector3.UnitZ)).ToList();
        Assert.Equal(["near", "far"], hits.Select(h => h.Item));
        Assert.Equal(2.5f, hits[0].Distance, 3);
        Assert.Single(tree.Raycast(new Ray(Vector3.Zero, -Vector3.UnitZ), 5));
        tree.Move("aside", Box(0, 0, -5));
        Assert.Equal(["near", "aside", "far"], tree.Raycast(new Ray(Vector3.Zero, -Vector3.UnitZ)).Select(h => h.Item));
        Assert.True(tree.Remove("near"));
        Assert.False(tree.Remove("near"));
        Assert.Equal(2, tree.Count);
        Assert.Empty(tree.Query(Box(0, 0, -3, .1f)));
    }

    static IEnumerable<(int X, int Y)> Around((int X, int Y) c) => new[] { (1, 0), (-1, 0), (0, 1), (0, -1) }.Select(d => (c.X + d.Item1, c.Y + d.Item2)).Where(p => p.Item1 is >= 0 and < 10 && p.Item2 is >= 0 and < 10);

    [Fact]
    public void AStar_FindsTheCheapestRouteAroundWalls_AndReportsNoRoute()
    {
        var walls = Enumerable.Range(0, 9).Select(y => (X: 5, Y: y)).ToHashSet(); // a wall across column 5 with a gap at y = 9
        float Cost((int X, int Y) a, (int X, int Y) b) => walls.Contains(b) ? float.PositiveInfinity : 1;
        float Heuristic((int X, int Y) a, (int X, int Y) b) => Math.Abs(a.X - b.X) + Math.Abs(a.Y - b.Y);

        var path = Pathfinding.AStar<(int X, int Y)>((0, 0), (9, 0), Around, Cost, Heuristic)!;
        Assert.Equal((0, 0), path[0]);
        Assert.Equal((9, 0), path[^1]);
        Assert.Equal(9 + 9 + 9 + 1, path.Count); // down to the gap, across, and back up
        Assert.DoesNotContain(path, walls.Contains);

        var sealed_ = Enumerable.Range(0, 10).Select(y => (X: 5, Y: y)).ToHashSet();
        Assert.Null(Pathfinding.AStar<(int X, int Y)>((0, 0), (9, 0), Around, (a, b) => sealed_.Contains(b) ? float.PositiveInfinity : 1, Heuristic));
        Assert.Null(Pathfinding.AStar<(int X, int Y)>((0, 0), (9, 9), Around, (a, b) => 1, Heuristic, maxExpansions: 5));
    }

    [Fact]
    public void CostMap_AndFlood_CoverTheReachableCells()
    {
        var map = Pathfinding.CostMap<(int X, int Y)>([(0, 0)], Around, (a, b) => 1, maxCost: 4);
        Assert.Equal(0, map[(0, 0)]);
        Assert.Equal(3, map[(1, 2)]);
        Assert.False(map.ContainsKey((5, 0))); // beyond the limit
        var both = Pathfinding.CostMap<(int X, int Y)>([(0, 0), (9, 9)], Around, (a, b) => 1);
        Assert.Equal(100, both.Count);
        Assert.Equal(9, both[(9, 0)]); // from the nearer of the two sources

        var room = Pathfinding.Flood<(int X, int Y)>((0, 0), Around, p => p.X < 3);
        Assert.Equal(30, room.Count);
        Assert.Empty(Pathfinding.Flood<(int X, int Y)>((7, 7), Around, p => p.X < 3));
    }

    [Fact]
    public void LevelOfDetail_ResistsFlicker()
    {
        float[] thresholds = [10, 30, 80];
        Assert.Equal(0, LevelOfDetail.Select(5, 0, thresholds));
        Assert.Equal(2, LevelOfDetail.Select(40, 0, thresholds));
        Assert.Equal(0, LevelOfDetail.Select(10.5f, 0, thresholds));  // inside the 10% band: stays at level 0
        Assert.Equal(1, LevelOfDetail.Select(11.5f, 0, thresholds));  // past it: moves on
        Assert.Equal(1, LevelOfDetail.Select(9.5f, 1, thresholds));   // and stays put coming back
        Assert.Equal(0, LevelOfDetail.Select(8, 1, thresholds));
        Assert.True(LevelOfDetail.ScreenCoverage(1, 10, 60) > LevelOfDetail.ScreenCoverage(1, 40, 60));
        Assert.Equal(.5f, LevelOfDetail.Fade(95, 100, 10), 3);
    }
}
