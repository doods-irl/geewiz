namespace Geewiz.Editor.Tests;

/// <summary>Drawing fewer pixels when a game can't keep up, and more again when it can.</summary>
public class ResolutionScalerTests
{
    /// <summary>Plays <paramref name="seconds"/> of frames whose time is <paramref name="cost"/>(scale), and returns the scale at the end.</summary>
    static float Run(ResolutionScaler scaler, Func<float, float> cost, float seconds)
    {
        for (var t = 0f; t < seconds;)
        {
            var frame = cost(scaler.Scale);
            scaler.Frame(frame);
            t += frame;
        }
        return scaler.Scale;
    }

    // A screen that holds 60 fps: a frame lasts at least a sixteenth of a second, or as long as the drawing takes.
    static float Frame(float perPixelSeconds, float scale) => MathF.Max(1f / 60, perPixelSeconds * scale * scale);

    [Fact]
    public void AFastGame_StaysAtFullSize()
    {
        var scaler = new ResolutionScaler();
        Assert.Equal(1f, Run(scaler, s => Frame(0.010f, s), 5));
    }

    [Fact]
    public void ASlowGame_DrawsFewerPixels_UntilItKeepsUp()
    {
        var scaler = new ResolutionScaler();
        var scale = Run(scaler, s => Frame(0.050f, s), 10); // 50 ms at full size: needs about 58% to reach 60 fps
        Assert.InRange(scale, 0.5f, 0.66f);
        Assert.True(Frame(0.050f, scale) < 1f / 60 * 1.15f);
    }

    [Fact]
    public void AnImpossibleGame_StopsAtTheMinimum()
    {
        var scaler = new ResolutionScaler();
        Assert.Equal(ResolutionScaler.DefaultMinimum, Run(scaler, s => Frame(0.2f, s), 10));
        var custom = new ResolutionScaler(0.6f, 0.9f);
        Assert.Equal(0.6f, Run(custom, s => Frame(0.2f, s), 10));
        Assert.Equal(0.9f, new ResolutionScaler(0.6f, 0.9f).Scale);   // starts at the largest it may be
    }

    [Fact]
    public void WhenTheSceneGetsEasier_ThePictureGrowsBackSlowly()
    {
        var scaler = new ResolutionScaler();
        Run(scaler, s => Frame(0.060f, s), 10);
        var low = scaler.Scale;
        Assert.True(low < 0.7f);
        Assert.Equal(low, Run(scaler, s => Frame(0.004f, s), 0.4f));          // not at once
        Assert.True(Run(scaler, s => Frame(0.004f, s), 30) > low + 0.15f);    // but it does
    }

    [Fact]
    public void AfterARiseMakesItLate_ItWaitsLongerBeforeTryingAgain()
    {
        var scaler = new ResolutionScaler();
        // Right at the limit: 0.8 keeps up, anything bigger doesn't.
        float Cost(float s) => s <= 0.801f ? 1f / 60 : 0.030f;
        var lateSeconds = new float[3];
        for (var t = 0f; t < 90;)
        {
            var frame = Cost(scaler.Scale);
            scaler.Frame(frame);
            if (frame > 0.02f) lateSeconds[Math.Min(2, (int)(t / 30))] += frame;
            t += frame;
        }
        Assert.True(lateSeconds[0] > 0);                                           // it does try the bigger picture
        Assert.True(lateSeconds[2] < lateSeconds[0]);                              // but spends less and less time too big
        Assert.True(scaler.Scale is > 0.55f and <= 0.86f);
    }

    [Fact]
    public void ASingleHitchDoesNotLowerResolutionButRepeatedHitchesDo()
    {
        var scaler = new ResolutionScaler();
        scaler.Frame(.18f);
        for (int i = 0; i < 21; ++i) scaler.Frame(1f / 60);
        Assert.Equal(1f, scaler.Scale);
        for (int i = 0; i < 60; ++i) scaler.Frame(i % 5 == 0 ? .1f : 1f / 60);
        Assert.True(scaler.Scale < 1);
    }

    [Fact]
    public void BelowTargetDoesNotPeriodicallyGrowAndDiscardHistory()
    {
        var scaler = new ResolutionScaler();
        for (int i = 0; i < 21; i++) scaler.Frame(.024f); // One complete 504 ms measurement window.
        var reduced = scaler.Scale;
        Assert.True(reduced < 1f);
        Assert.Equal(reduced, Run(scaler, _ => .0175f, 20));
    }

    [Fact]
    public void LongPauses_AreNotWhatThePictureCosts()
    {
        var scaler = new ResolutionScaler();
        for (var i = 0; i < 20; i++) scaler.Frame(3f);   // loading, or the window dragged
        Assert.Equal(1f, scaler.Scale);
    }

    [Fact]
    public void Reset_GoesBackToFullSize()
    {
        var scaler = new ResolutionScaler();
        Run(scaler, s => Frame(0.05f, s), 5);
        Assert.True(scaler.Scale < 1);
        scaler.Reset();
        Assert.Equal(1f, scaler.Scale);
    }

    // ---------------------------------------------------------------- the settings

    [Fact]
    public void TheSettings_SaveAndCopy_AndDefaultToFullSizeWithAdaptiveOn()
    {
        var defaults = new GraphicsSettings();
        Assert.Equal((1f, true), (defaults.RenderScale, defaults.AdaptiveResolution));

        var custom = new GraphicsSettings { RenderScale = 0.6f, AdaptiveResolution = false };
        var copy = new GraphicsSettings();
        copy.CopyFrom(custom);
        Assert.Equal((0.6f, false), (copy.RenderScale, copy.AdaptiveResolution));
        var loaded = custom.Clone();
        Assert.Equal((0.6f, false), (loaded.RenderScale, loaded.AdaptiveResolution));
        Assert.Contains("renderScale", custom.ToJson());

        // An older Graphics.json without them keeps the defaults.
        var old = System.Text.Json.JsonSerializer.Deserialize<GraphicsSettings>("{\"shadowCascades\": 2}", new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase });
        Assert.Equal((1f, true), (old!.RenderScale, old.AdaptiveResolution));
    }
}
