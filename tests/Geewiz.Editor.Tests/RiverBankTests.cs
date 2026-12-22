using System.Numerics;
using Geewiz.Editor.Builtins;
using Xunit;

namespace Geewiz.Editor.Tests;

/// <summary>The banks a Living Land's rivers shape, and the quiet water between them.</summary>
public class RiverBankTests
{
    // A valley side one in two, met by the water at edge 0 with its level at 50 m.
    static float Slope(float edge) => 50 + edge * .5f;

    static float Shaped(float edge, float bar, float x) => LivingLandBanks.Shape(Slope(edge), 50, edge, 1, bar, x, 3.3f);

    [Fact]
    public void ABarIsLowAndFlat_AndABankTheRiverCutsStaysSteep()
    {
        // Averaged along the river, since both are uneven.
        float Mean(float edge, float bar) => Enumerable.Range(0, 200).Average(i => Shaped(edge, bar, i * 1.7f));
        Assert.True(Mean(3, 1) < 50.9f, $"{Mean(3, 1)}");
        Assert.InRange(Mean(3, 0), 51.2f, 51.8f);
        Assert.InRange(Mean(3, 1) - Mean(-1, 1), .1f, 1.1f);
    }

    [Fact]
    public void TheMiddleOfTheBedAndTheLandBeyondAreLeftAlone()
    {
        foreach (var bar in new[] { 0f, .5f, 1f })
        {
            Assert.Equal(48.2f, LivingLandBanks.Shape(48.2f, 50, -12, 1, bar, 5, 9), 4);
            Assert.Equal(61, LivingLandBanks.Shape(61, 50, 20, 0, bar, 5, 9), 4);
            Assert.Equal(Slope(16), Shaped(16, bar, 5), 3);
        }
    }

    [Fact]
    public void TheWaterlineWanders()
    {
        // Where the water meets the ground, walking along a straight river.
        float Waterline(float bar, float x)
        {
            for (var edge = -4f; edge < 8; edge += .05f) if (Shaped(edge, bar, x) > 50) return edge;
            return 8;
        }
        foreach (var bar in new[] { 0f, 1f })
        {
            var line = Enumerable.Range(0, 120).Select(i => Waterline(bar, i * 1.3f)).ToArray();
            Assert.True(line.Max() - line.Min() > .5f, $"bar {bar}: {line.Min()} to {line.Max()}");
        }
    }

    [Fact]
    public void ARiverIsQuietUnlessAskedForMore()
    {
        var river = new River();
        Assert.Equal(0, river.FoamAmount);
        Assert.Equal(0, river.FloatingLeaves);
        var material = river.Material(false);
        Assert.Equal(0f, material["FoamAmount"][0]);
        Assert.Equal(river.Shelter, material["Shelter"][0]);
        river.FloatingLeaves = .4f;
        Assert.Equal(.4f, river.Material(false)["Leaves"][0]);
    }
}
