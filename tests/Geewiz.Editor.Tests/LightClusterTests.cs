using System.Numerics;
using Geewiz.Editor;
using Xunit;

namespace Geewiz.Editor.Tests;

public class LightClusterTests
{
    static LocalLight Point(Vector3 at, float range = 6) => new(at, Vector3.One, range, Vector3.Zero, -1, -1);

    /// <summary>Whether a point light can reach <paramref name="p"/> (the shader's test: within range of its centre, or of its shape).</summary>
    static bool Reaches(LocalLight l, Vector3 p) => Vector3.Distance(l.Position, p) < l.Range + l.Extents.Length();

    [Fact]
    public void EveryLightThatReachesAPoint_IsInItsList_AndFarOnesAreNot()
    {
        var random = new Random(7);
        var lights = Enumerable.Range(0, 200).Select(_ => Point(new Vector3(random.NextSingle() * 300 - 150, random.NextSingle() * 20, random.NextSingle() * 300 - 150), 3 + random.NextSingle() * 12)).ToArray();
        var origin = new Vector3(5, 0, -3);
        var camera = new Vector3(10, 2, 4);
        var data = LightClusters.Build(lights, origin, camera);
        for (var n = 0; n < 2000; n++)
        {
            var p = new Vector3(random.NextSingle() * 400 - 200, random.NextSingle() * 30 - 5, random.NextSingle() * 400 - 200);
            var listed = LightClusters.LightsAt(data, p - origin).ToHashSet();
            for (var i = 0; i < lights.Length; i++)
                if (Reaches(lights[i], p)) Assert.Contains(i, listed);
            Assert.True(listed.Count < 40, $"a cell listed {listed.Count} lights");    // lists stay local, not everything
        }
    }

    [Fact]
    public void FarPastTheCascades_NoLightsAreLooked_At()
    {
        var data = LightClusters.Build([Point(Vector3.Zero)], Vector3.Zero, Vector3.Zero);
        Assert.Empty(LightClusters.LightsAt(data, new Vector3(5000, 0, 0)));
        Assert.Equal([0], LightClusters.LightsAt(data, new Vector3(1, 0, 0)));
    }

    [Fact]
    public void AHugeLight_GoesInTheEverywhereList_NotIntoThousandsOfCells()
    {
        var lights = new[] { Point(Vector3.Zero, 400), Point(new Vector3(20, 0, 0), 5) };
        var data = LightClusters.Build(lights, Vector3.Zero, Vector3.Zero);
        Assert.True((data[20] & 255) == 1, "the big light is listed for the whole finest cascade");
        Assert.Equal([0, 1], LightClusters.LightsAt(data, new Vector3(21, 0, 0)).Order());
        Assert.Equal([0], LightClusters.LightsAt(data, new Vector3(-30, 0, 0)));
    }

    [Fact]
    public void TheLights_AreWrittenRelativeToTheOrigin_WithTheirShadowSlot()
    {
        var light = Point(new Vector3(100, 5, 0)) with { ShadowIndex = 2, ShadowStrength = 0.7f };
        var data = LightClusters.Build([light], new Vector3(90, 0, 0), new Vector3(95, 0, 0), _ => 3);
        float F(int entry, int lane) => BitConverter.UInt32BitsToSingle(data[entry * 4 + lane]);
        var at = (int)data[16];
        Assert.Equal(new Vector3(10, 5, 0), new Vector3(F(at, 0), F(at, 1), F(at, 2)));
        Assert.Equal(6, F(at, 3));
        Assert.Equal(3, F(at + 8, 0));
        Assert.Equal(0.7f, F(at + 8, 1));
    }

    [Fact]
    public void TheBuffer_IsAlwaysTheSameSize()
    {
        Assert.Equal(LightClusters.Entries * 4, LightClusters.Build([], Vector3.Zero, Vector3.Zero).Length);
        var many = Enumerable.Range(0, 600).Select(i => Point(new Vector3(i, 0, 0))).ToArray();
        var data = LightClusters.Build(many, Vector3.Zero, Vector3.Zero);
        Assert.Equal(LightClusters.Entries * 4, data.Length);
        Assert.Equal((uint)LightClusters.MaxLights, data[0]);
    }
}
