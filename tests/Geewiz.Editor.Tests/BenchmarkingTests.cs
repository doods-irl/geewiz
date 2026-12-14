using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>The rendering benchmark's camera path and its sums.</summary>
public class BenchmarkingTests
{
    [Fact]
    public void ThePath_IsStillThroughTheWarmUp_ThenTheSameEveryRun_EndingWhereItBegan()
    {
        Assert.Equal(default, Benchmarking.Pose(0));
        Assert.Equal(default, Benchmarking.Pose(Benchmarking.WarmupFrames - 1));
        Assert.Equal(Benchmarking.Pose(500), Benchmarking.Pose(500));
        var end = Benchmarking.Pose(Benchmarking.WarmupFrames + Benchmarking.MeasuredFrames);
        Assert.Equal(360, end.Yaw, 3);                            // a full turn
        Assert.True(end.Offset.Length() < 1e-3f);                 // back where it started
        var furthest = Enumerable.Range(Benchmarking.WarmupFrames, Benchmarking.MeasuredFrames).Max(f => Benchmarking.Pose(f).Offset.Length());
        Assert.InRange(furthest, 8, 13);                          // moves about, but stays near the scene's own view
    }

    [Fact]
    public void Summaries_GiveTheUsualPercentiles()
    {
        var stats = Benchmarking.Summarise([.. Enumerable.Range(1, 100).Select(i => (double)i)]);
        Assert.Equal((50.5, 50.0, 95.0, 99.0, 100.0), (stats.Mean, stats.Median, stats.P95, stats.P99, stats.Max));
        Assert.Equal(new Benchmarking.Stats(0, 0, 0, 0, 0), Benchmarking.Summarise([]));
    }

    [Fact]
    public void ARunWithAnotherEngineAlongside_IsMarkedNotClean()
    {
        var s = new Benchmarking.Stats(1, 1, 1, 1, 1);
        var clean = new Benchmarking.Result("A", "", "", 2560, 1440, 900, 10, 0, 0, s, s, s, 0, []);
        Assert.True(clean.Clean);
        Assert.DoesNotContain("NOT CLEAN", Benchmarking.Line(clean));
        var shared = clean with { OtherEnginesMost = 1 };
        Assert.False(shared.Clean);
        Assert.Contains("NOT CLEAN", Benchmarking.Line(shared));
    }
}
