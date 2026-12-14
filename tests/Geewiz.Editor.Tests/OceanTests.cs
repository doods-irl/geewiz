using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>The spectral sea: its numbers are deterministic, scaled to the height asked for, travel with the speed of deep water, bunch up into sharp crests with foam, and are what a boat and the shader both read.</summary>
[Collection("Sea")] // Water.ClockOverride is shared
public class OceanTests
{
    static readonly WaveSettings Sea = new(1.2f, 18, 0.6f, 1, 0);

    static float[] HeightsAt(Ocean ocean, int count = 40, float span = 280)
    {
        var heights = new List<float>();
        for (var j = 0; j < count; j++)
            for (var i = 0; i < count; i++) heights.Add(ocean.SurfaceAt(i * span / count - 100, j * span / count + 30).Height);
        return [.. heights];
    }

    static (float Mean, float Deviation, float Skew) Stats(float[] values)
    {
        var mean = values.Average();
        var deviation = MathF.Sqrt(values.Sum(v => (v - mean) * (v - mean)) / values.Length);
        var skew = values.Sum(v => MathF.Pow(v - mean, 3)) / values.Length / MathF.Pow(deviation, 3);
        return (mean, deviation, skew);
    }

    [Fact]
    public void TheSameSettingsSeedAndTime_AlwaysMakeTheSameSea_AndAnotherSeedMakesAnother()
    {
        var a = new Ocean(Sea, 7);
        var b = new Ocean(Sea, 7);
        var c = new Ocean(Sea, 8);
        foreach (var o in new[] { a, b, c }) o.Update(12.5f);
        foreach (var (x, z) in new[] { (3f, 4f), (-120f, 80f), (500f, -300f) })
        {
            Assert.Equal(a.SurfaceAt(x, z).Height, b.SurfaceAt(x, z).Height);
            Assert.NotEqual(a.SurfaceAt(x, z).Height, c.SurfaceAt(x, z).Height);
        }
    }

    [Fact]
    public void TheSpectrum_IsScaledSoTheTallestWavesAreTheHeightAsked_AndTheSeaIsLevelOnAverage()
    {
        foreach (var height in new[] { 0.4f, 1.2f, 3f })
        {
            var ocean = new Ocean(Sea with { Amplitude = height, Choppiness = 0 }, 3);   // (a sideways push shifts the mean a little: the crests are narrower)
            var deviations = new List<float>();
            var tallest = 0f;
            for (var t = 0; t < 6; t++)
            {
                ocean.Update(t * 9.7f);
                var heights = HeightsAt(ocean, 64, 288);
                var (mean, deviation, _) = Stats(heights);
                Assert.True(MathF.Abs(mean) < ocean.HeightDeviation * 0.2f, $"mean {mean} for {height}");
                deviations.Add(deviation);
                tallest = MathF.Max(tallest, heights.Max(MathF.Abs));
            }
            var average = deviations.Average();
            Assert.InRange(average, ocean.HeightDeviation * 0.6f, ocean.HeightDeviation * 1.45f);
            Assert.InRange(tallest, height * 0.5f, height * 2f);
        }
    }

    [Fact]
    public void TheSeaMoves_AtTheSpeedItsSettingsSay_AndStandsStillAtSpeedZero_AndOnlyChangesInSteps()
    {
        var moving = new Ocean(Sea, 1);
        moving.Update(5);
        var before = moving.SurfaceAt(10, 10).Height;
        moving.Update(5 + 0.004f);                                     // inside the same 1/60 s step
        Assert.Equal(before, moving.SurfaceAt(10, 10).Height);
        moving.Update(7.3f);
        Assert.NotEqual(before, moving.SurfaceAt(10, 10).Height);
        var frozen = new Ocean(Sea with { Speed = 0 }, 1);
        frozen.Update(5);
        var still = frozen.SurfaceAt(10, 10).Height;
        frozen.Update(500);
        Assert.Equal(still, frozen.SurfaceAt(10, 10).Height, 4);
        Assert.Equal(7.3f, moving.Time, 1);
    }

    [Fact]
    public void LongWavesOutrunShortOnes_BecauseEveryWaveTravelsAtTheSpeedOfItsLength()
    {
        // Follow the crests of the big tile and the small one along the wind (towards −Z): the long waves' pattern moves further in the same time.
        var ocean = new Ocean(Sea with { Choppiness = 0 }, 5);
        float Shift(int cascade)
        {
            ocean.Update(10);
            var tile = ocean.TileSize(cascade);
            var n = ocean.Resolution;
            var first = Row(cascade);
            ocean.Update(10.5f);
            var second = Row(cascade);
            // The shift (in grid points, along the row at constant x) that best lines the two up.
            var best = 0; var bestScore = float.MinValue;
            for (var s = -n / 4; s <= n / 4; s++)
            {
                var score = 0f;
                for (var i = 0; i < n; i++) score += first[i] * second[((i + s) % n + n) % n];
                if (score > bestScore) (best, bestScore) = (s, score);
            }
            return MathF.Abs(best * tile / n);

            float[] Row(int c) => [.. Enumerable.Range(0, n).Select(i => ocean.Displacement(c).Floats![(i * n + 7) * 4 + 1])];
        }
        var big = Shift(0);
        var small = Shift(1);
        Assert.True(big > small * 1.5f || small < 0.2f, $"long waves moved {big} m, short {small} m in half a second");
        Assert.True(big > 0.5f, $"{big}");
    }

    [Fact]
    public void ChoppinessPilesTheWaterIntoSharpCrests_AndBreakingCrestsMakeFoam()
    {
        var round = new Ocean(Sea with { Choppiness = 0 }, 2);
        var sharp = new Ocean(Sea with { Choppiness = 1 }, 2);
        round.Update(20); sharp.Update(20);
        var (_, _, roundSkew) = Stats(HeightsAt(round, 64, 288));
        var (_, _, sharpSkew) = Stats(HeightsAt(sharp, 64, 288));
        Assert.True(sharpSkew > roundSkew + 0.04f, $"skew {roundSkew} to {sharpSkew}");              // crests peaked, troughs wide
        // Without the push nothing moves sideways, and there is no foam.
        Assert.All(Enumerable.Range(0, 128 * 128), i => Assert.InRange(round.Displacement(0).Floats![i * 4], -1e-5f, 1e-5f));   // (the push shares an FFT with the height: rounding leaks a little)
        Assert.Equal(0f, Enumerable.Range(0, 128 * 128).Max(i => round.Displacement(0).Floats![i * 4 + 3]));
        // With it, there is.
        var foam = Enumerable.Range(0, 128 * 128).Count(i => sharp.Displacement(0).Floats![i * 4 + 3] > 0.05f) + Enumerable.Range(0, 128 * 128).Count(i => sharp.Displacement(1).Floats![i * 4 + 3] > 0.05f);
        Assert.True(foam > 20, $"{foam} foamy points");
        var calm = new Ocean(Sea with { Amplitude = 0.05f, Choppiness = 0.3f }, 2);
        calm.Update(20);
        Assert.Equal(0, Enumerable.Range(0, 128 * 128).Count(i => calm.Displacement(0).Floats![i * 4 + 3] > 0.05f));
    }

    [Fact]
    public void FoamLingersAndFades_NotBlinking()
    {
        var sea = new Ocean(Sea with { Amplitude = 3, Choppiness = 1 }, 4);
        sea.Update(10);
        var total = (Ocean o) => Enumerable.Range(0, 128 * 128).Sum(i => o.Displacement(0).Floats![i * 4 + 3]);
        var now = total(sea);
        Assert.True(now > 1, $"{now}");
        sea.Update(10 + 1f / 60);
        Assert.InRange(total(sea), now * 0.6f, now * 1.6f);            // a step later it is still there
    }

    [Fact]
    public void TheWindDecidesWhichWayTheWavesRun_TheirSlopesAreSteeperAlongIt()
    {
        foreach (var (direction, along) in new[] { (0f, 1), (90f, 0) })        // 0 runs towards −Z, 90 towards +X
        {
            var ocean = new Ocean(Sea with { Direction = direction, Choppiness = 0 }, 6);
            ocean.Update(3);
            double x2 = 0, z2 = 0;
            var slopes = ocean.Slopes(0).Floats!;
            for (var i = 0; i < 128 * 128; i++) { x2 += slopes[i * 4] * slopes[i * 4]; z2 += slopes[i * 4 + 1] * slopes[i * 4 + 1]; }
            // Crests run across the wind, so the surface rises and falls along it.
            Assert.True(along == 1 ? z2 > x2 * 1.8 : x2 > z2 * 1.8, $"wind {direction}: x² {x2}, z² {z2}");
        }
    }

    [Fact]
    public void AskingWhereTheSurfaceIs_FindsThePointThePushPutThere_AndTheNormalFollowsTheSlope()
    {
        var ocean = new Ocean(Sea with { Choppiness = 0.4f }, 9);          // (where a crest folds over, no single point ends up here: the push is milder)
        ocean.Update(8);
        var checkedPoints = 0;
        for (var i = 0; i < 30; i++)
        {
            float x = i * 7.3f - 60, z = i * 3.1f + 20;
            var (height, normal) = ocean.SurfaceAt(x, z);
            // Where did this height come from: the point whose push ends here.
            float px = x, pz = z;
            for (var k = 0; k < 14; k++) { var (dx, _, dz) = ocean.PushAt(px, pz); px = x - dx; pz = z - dz; }
            var (ex, eh, ez) = ocean.PushAt(px, pz);
            Assert.InRange(MathF.Abs(px + ex - x) + MathF.Abs(pz + ez - z), 0, 0.15f);
            Assert.InRange(MathF.Abs(eh - height), 0, 0.02f);
            Assert.InRange(normal.Y, 0.2f, 1.0001f);
            Assert.Equal(1f, normal.Length(), 3);
            checkedPoints++;
        }
        Assert.Equal(30, checkedPoints);
        // With no push, the normal is the height's own slope (checked against a difference of heights, loosely: the grid is bilinear).
        var plain = new Ocean(Sea with { Choppiness = 0 }, 9);
        plain.Update(8);
        List<float> fromNormal = [], fromHeights = [];
        for (var i = 0; i < 300; i++)
        {
            float x = i * 5.7f % 250, z = i * 2.9f % 190 - 40;
            var (_, n) = plain.SurfaceAt(x, z);
            const float e = 0.3f;
            fromNormal.Add(-n.X / n.Y);
            fromHeights.Add((plain.SurfaceAt(x + e, z).Height - plain.SurfaceAt(x - e, z).Height) / (2 * e));
        }
        Assert.True(Correlation(fromNormal, fromHeights) > 0.85f, $"correlation {Correlation(fromNormal, fromHeights)}");
    }

    static float Correlation(List<float> a, List<float> b)
    {
        float ma = a.Average(), mb = b.Average();
        var cov = a.Zip(b).Sum(p => (p.First - ma) * (p.Second - mb));
        return cov / MathF.Sqrt(a.Sum(v => (v - ma) * (v - ma)) * b.Sum(v => (v - mb) * (v - mb)));
    }

    [Fact]
    public void TheShadersTexturesAreFloatTextures_RegisteredByName_AndTheTilesAreEightTimesFiner()
    {
        var ocean = new Ocean(Sea, 1, 64);
        Assert.Equal(64, ocean.Resolution);
        Assert.Equal(ocean.TileSize(0) / 8, ocean.TileSize(1), 3);
        foreach (var c in new[] { 0, 1 })
        {
            Assert.Same(ocean.Displacement(c), Textures.Load(ocean.DisplacementKey(c)));
            Assert.Same(ocean.Slopes(c), Textures.Load(ocean.SlopeKey(c)));
            Assert.Equal(64 * 64 * 4, ocean.Displacement(c).Floats!.Length);
            Assert.Empty(ocean.Displacement(c).Pixels);
            Assert.False(ocean.Displacement(c).HasAlpha);
        }
        ocean.Update(1);
        var version = ocean.Displacement(0).Version;
        ocean.Update(2);
        Assert.True(ocean.Displacement(0).Version > version);          // the GPU copy is refreshed
    }

    [Fact]
    public void TheSharedSeaIsWorkedOutOnceForEveryoneWhoAsks()
    {
        var a = Ocean.For(Sea with { Length = 21.5f }, 4, 64);
        var b = Ocean.For(Sea with { Length = 21.5f }, 4, 64);
        Assert.Same(a, b);
        Assert.NotSame(a, Ocean.For(Sea with { Length = 21.5f }, 5, 64));
    }

    [Fact]
    public void ADeepSeaOfBigWaves_StaysInsideItsLimits()
    {
        // The worst case: a gale. Nothing should be NaN, and the surface should not fold into itself at the points the boats read (the up direction stays up).
        var ocean = new Ocean(new WaveSettings(8, 60, 1, 1, 30), 11);
        foreach (var t in new[] { 0f, 13.7f, 400f })
        {
            ocean.Update(t);
            for (var i = 0; i < 200; i++)
            {
                var (h, n) = ocean.SurfaceAt(i * 13.1f - 500, i * 7.7f);
                Assert.False(float.IsNaN(h) || float.IsNaN(n.X));
                Assert.InRange(h, -20, 20);
                Assert.True(n.Y > 0.05f);
            }
        }
    }

    // ---------------------------------------------------------------- the Water component

    static Water Pool(Action<Water>? setup = null)
    {
        var water = new Water { Infinite = true, WaveHeight = 1, WaveLength = 20, UseWind = false };
        setup?.Invoke(water);
        var entity = new Entity { Name = "Sea" };
        entity.Transform.Position = new Vector3(0, 3, 0);
        entity.Add(water);
        new Scene { Name = "Sea" }.Attach(entity, null);
        return water;
    }

    [Fact]
    public void TheWaterAsksTheSpectralSea_ForItsHeight_AndGivesTheShaderItsTextures()
    {
        Water.ClockOverride = 4.2f;
        try
        {
            var water = Pool(w => w.Seed = 12);
            Assert.Equal(WaveModel.Spectral, water.Model);
            var expected = Ocean.For(water.Waves, 12, 128);
            expected.Update(4.2f);
            Assert.Equal(3 + expected.SurfaceAt(10, -5).Height, water.HeightAt(new Vector3(10, 0, -5)));
            Assert.Equal(expected.SurfaceAt(10, -5).Normal, water.NormalAt(new Vector3(10, 0, -5)));

            var layer = water.InstanceLayers().Single().Settings;
            Assert.Equal(1f, layer.Properties["Spectral"][0]);
            Assert.Equal(expected.TileSize(0), layer.Properties["Tile0"][0]);
            Assert.Equal(128f, layer.Properties["Texels"][0]);
            Assert.Equal(expected.DisplacementKey(0), layer.Textures["Push0"]);
            Assert.Equal(expected.SlopeKey(0), layer.Textures["Slope0"]);
            Assert.False(layer.Textures.ContainsKey("Slope1"));         // the short waves' slopes ride in Slope0
            Assert.True(layer.Textures.ContainsKey("DepthMap"));
            Assert.Equal(4, layer.Textures.Count);                       // the fifth slot is for wakes

            water.Model = WaveModel.Gerstner;
            var old = water.InstanceLayers().Single().Settings;
            Assert.Equal(0f, old.Properties["Spectral"][0]);
            Assert.False(old.Textures.ContainsKey("Push0"));
            Assert.Equal(3 + WaterWaves.SurfaceAt(10, -5, 4.2f, water.Waves).Height, water.HeightAt(new Vector3(10, 0, -5)), 4);
        }
        finally { Water.ClockOverride = null; }
    }

    [Fact]
    public void AnotherSeed_IsAnotherSea_AndTheModelAndSeedAreSaved()
    {
        Water.ClockOverride = 2;
        try
        {
            var a = Pool(w => w.Seed = 1);
            var b = Pool(w => w.Seed = 2);
            Assert.NotEqual(a.HeightAt(new Vector3(20, 0, 20)), b.HeightAt(new Vector3(20, 0, 20)));
            var scene = new Scene { Name = "Sea" };
            var entity = new Entity { Name = "Sea" };
            entity.Add(new Water { Infinite = true, Seed = 99, Model = WaveModel.Gerstner });
            scene.Attach(entity, null);
            var loaded = SceneFile.Deserialize(SceneFile.Serialize(scene)).All().Single().Get<Water>()!;
            Assert.Equal((99, WaveModel.Gerstner), (loaded.Seed, loaded.Model));
        }
        finally { Water.ClockOverride = null; }
    }

    [Fact]
    public void ABoatRidesTheSpectralWaves_ItsFloatsRiseAndFallWithTheSurface()
    {
        Water.ClockOverride = 0;
        try
        {
            var water = Pool(w => { w.WaveHeight = 2; w.WaveLength = 30; });
            var at = new Vector3(40, 0, 40);
            var heights = new List<float>();
            for (var t = 0f; t < 20; t += 0.5f)
            {
                Water.ClockOverride = t;
                heights.Add(water.HeightAt(at));
            }
            Assert.True(heights.Max() - heights.Min() > 0.5f, $"{heights.Max() - heights.Min()} m of travel");
        }
        finally { Water.ClockOverride = null; }
    }

    [Fact]
    public void TheWaterShader_ReadsTheSpectralTexturesInTheVertexCode_AndTheirSlopesAndFoamPerPixel()
    {
        var shader = Shaders.Find("Water")!;
        Assert.Null(shader.Error);
        Assert.All(new[] { "Spectral", "Tile0", "Tile1", "Texels", "Cells", "Push0", "Slope0", "Push1", "WakeMap", "WakeRect", "DepthMap" }, p => Assert.NotNull(shader.Find(p)));
        Assert.Equal(5, shader.Properties.Count(p => p.Kind == ShaderPropertyKind.Texture));          // all the texture units a shader has
        var vertex = Shaders.VertexSourceFor(shader);
        Assert.Contains("SampleLod_Push0(", vertex);
        Assert.Contains("SampleLod_Push1(", vertex);
        Assert.Contains("Sample_Slope0(", Shaders.FragmentSource(shader));
        Assert.Contains("float WLen[5]", vertex);                                                      // the old waves are still there for the Gerstner model
    }
}
