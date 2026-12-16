namespace Geewiz.Editor.Tests;

/// <summary>The AgX-style and Khronos PBR Neutral curves: middle grey kept, rising smoothly, highlights rolled off short of white, deep shadows kept.</summary>
public class ToneMappingTests
{
    [Theory]
    [InlineData(Tonemapping.AgX)]
    [InlineData(Tonemapping.PbrNeutral)]
    public void TheCurve_RisesSmoothly_AndRollsOffTheHighlights(Tonemapping mode)
    {
        var last = -1f;
        for (var stop = -10f; stop <= 8; stop += 0.25f)
        {
            var y = PostSettings.Tonemap(mode, 0.18f * MathF.Pow(2, stop));
            Assert.True(y >= last - 1e-6f, $"{mode} falls at {stop} stops");
            Assert.InRange(y, 0, 1);
            last = y;
        }
        Assert.True(PostSettings.Tonemap(mode, 4) < 1, $"{mode} clips at 4");
    }

    [Fact]
    public void AgX_KeepsMiddleGrey_AndOpensTheHighlights()
    {
        Assert.Equal(0.18f, PostSettings.Tonemap(Tonemapping.AgX, 0.18f), 3);
        // White comes out well below white: room for brighter light.
        Assert.InRange(PostSettings.Tonemap(Tonemapping.AgX, 1), 0.45f, 0.7f);
        Assert.True(PostSettings.Tonemap(Tonemapping.AgX, 16) > 0.95f);
    }

    [Fact]
    public void PbrNeutral_LeavesMidTonesAsTheyAre()
    {
        Assert.Equal(0.5f - 0.04f, PostSettings.Tonemap(Tonemapping.PbrNeutral, 0.5f), 4);
        Assert.True(PostSettings.Tonemap(Tonemapping.PbrNeutral, 3) > 0.9f);
    }
}
