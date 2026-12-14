using System.Numerics;

namespace Geewiz.Editor.Tests;

public class WeatherCoastTests
{
    [Fact]
    public void StormLeavesWetGroundBehindAndDryingDoesNotInvalidateTheSky()
    {
        var field = new StormField(7) { WettingRate = 1, DryingRate = 0.1f };
        field.Add(new(2000, 2000), 1000, 1, 500, 0.5f);
        float Wet(int x) => field.Texture.Floats![(16 * StormField.Size + x) * 4 + 3];
        field.Step(1, default, Vector2.Zero, 0);
        float first = Wet(16);
        Assert.InRange(first, 0.5f, 1);
        Assert.Equal(0, Wet(48));
        int version = field.SkyVersion;
        field.Step(1, default, Vector2.Zero, 0);
        Assert.Equal(version, field.SkyVersion);
        Assert.True(Wet(16) > first);
        float peak = Wet(16);
        field.Step(1, default, new Vector2(4000, 0), 0);
        Assert.NotEqual(version, field.SkyVersion);
        Assert.InRange(Wet(16), 0.1f, peak - 0.001f);
        Assert.True(Wet(48) > 0.5f);
        Assert.True(field.HasWetGround);
    }

    [Fact]
    public void ForcingANewMapDoesNotSkipAheadInGroundTime()
    {
        var field = new StormField(3) { InitialWetness = 0.5f, DryingRate = 0.1f };
        field.Step(0, default, Vector2.Zero);
        Assert.Equal(0.5f, field.Texture.Floats![3], 5);
        field.Add(new(3000, 3000), 500, 1, 500, 0.5f);
        field.Step(0.1f, default, Vector2.Zero);
        Assert.Equal(0.5f * MathF.Exp(-0.01f), field.Texture.Floats![3], 5);
    }

    [Fact]
    public void LocalWettingIsIndependentOfMapRefreshInterval()
    {
        var a = new StormField(1) { SteadyRain = 0.7f };
        var b = new StormField(1) { SteadyRain = 0.7f };
        a.Step(10, default, Vector2.Zero);
        for (int i = 0; i < 50; i++) b.Step(0.2f, default, Vector2.Zero);
        Assert.Equal(a.Texture.Floats![3], b.Texture.Floats![3], 4);
    }

    static CoastalWash Beach()
    {
        var coast = new CoastalWash();
        float[] depths = new float[32 * 32];
        for (int i = 0; i < depths.Length; i++) depths[i] = (16 - i % 32) * 0.2f;
        coast.Build(depths, 32, new(0, 0, 32, 32), 0);
        return coast;
    }

    static readonly WaveSettings Swell = new(1, 16, 0.4f, 1, 0);
    static void Tick(CoastalWash wash, float time, bool calm = false) =>
        wash.Update(time, calm ? Swell with { Amplitude = 0 } : Swell, 1, 2, 15);

    [Fact]
    public void SurfPersistsAndWetSandOutlastsTheFoam()
    {
        var coast = Beach();
        for (int i = 0; i <= 60; i++) Tick(coast, i / 12f);
        int Sample(int x, int channel) => coast.Map.Pixels[(16 * 32 + x) * 4 + channel];
        Assert.True(Sample(16, 0) > 0);
        Assert.True(Sample(18, 1) > 0);
        Assert.Equal(0, Sample(30, 1));
        Assert.Equal(0, Sample(2, 0));
        int foam = Sample(16, 0);
        Tick(coast, 6, true);
        Assert.InRange(Sample(16, 0), 1, foam - 1);
        Tick(coast, 20, true);
        Assert.Equal(0, Sample(16, 0));
        Assert.InRange(Sample(18, 1), 1, 150);
        Tick(coast, 1, true);
        Assert.Equal(0, Sample(18, 1));
    }

    [Fact]
    public void ExtraViewsDoNotAdvanceTheFieldAndDeepOceanNeedsNoMap()
    {
        var coast = Beach();
        Tick(coast, 0);
        int version = coast.Map.Version;
        Tick(coast, 0);
        Tick(coast, 0.02f);
        Assert.Equal(version, coast.Map.Version);
        coast.Build(Enumerable.Repeat(20f, 32 * 32).ToArray(), 32, new(0, 0, 32, 32), 0);
        Assert.False(coast.Active);
    }
}
