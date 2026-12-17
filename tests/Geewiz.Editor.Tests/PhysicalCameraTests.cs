using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>The camera as a real camera: EV, the lens's field of view, blur, metering, and what it does to a scene's post-processing.</summary>
public class PhysicalCameraTests
{
    [Fact]
    public void Sunny16_IsAboutEV15_AndEachStopHalvesTheLight()
    {
        Assert.Equal(14.6f, PhysicalCamera.Ev100(16, 1 / 100f, 100), 0.1f);
        var wide = PhysicalCamera.Ev100(8, 1 / 125f, 100);
        Assert.Equal(1f, PhysicalCamera.Ev100(11.3137f, 1 / 125f, 100) - wide, 0.01f);   // a stop closed down
        Assert.Equal(-1f, PhysicalCamera.Ev100(8, 1 / 125f, 200) - wide, 0.01f);          // twice the ISO: a stop more light
        Assert.Equal(1f, PhysicalCamera.Ev100(8, 1 / 250f, 100) - wide, 0.01f);            // half the time: a stop less light
        Assert.Equal(1f, PhysicalCamera.Stops(wide - 1) - PhysicalCamera.Stops(wide), 1e-4f);
    }

    [Fact]
    public void ASunlitScene_IsRightlyExposedAtSunny16_AndTheMeterAgrees()
    {
        // A white wall in full sun is about 1.9 in engine units; at EV 15 it should come out just under the top of the sensor's range, and a meter looking at a grey card 18% of that should land close to EV 15.
        var exposure = MathF.Pow(2, PhysicalCamera.Stops(15f));
        Assert.InRange(1.9f * exposure, 0.5f, 1.0f);
        Assert.InRange(PhysicalCamera.MeteredEv100(0.18f * 1.9f), 13.5f, 15.5f);
    }

    [Fact]
    public void FieldOfView_FollowsTheLens()
    {
        Assert.Equal(27f, PhysicalCamera.FieldOfView(50, 24), 0.2f);        // a normal lens, full frame (top to bottom)
        Assert.True(PhysicalCamera.FieldOfView(24, 24) > PhysicalCamera.FieldOfView(85, 24) * 2);
        Assert.True(PhysicalCamera.FieldOfView(50, 15.6f) < PhysicalCamera.FieldOfView(50, 24));   // a smaller sensor crops
    }

    [Fact]
    public void Blur_IsLeastAtTheFocus_AndGrowsWithAWiderApertureAndALongerLens()
    {
        float Blur(float f, float n, float focus, float d) => PhysicalCamera.BlurRadius(f, 24, n, focus, d);
        Assert.Equal(0, Blur(50, 1.8f, 3, 3), 1e-6f);
        Assert.True(Blur(50, 1.8f, 3, 12) > Blur(50, 8f, 3, 12) * 3);
        Assert.True(Blur(85, 2f, 3, 12) > Blur(35, 2f, 3, 12));
        Assert.True(Blur(50, 1.8f, 3, 3000) > Blur(50, 1.8f, 3, 30));
        Assert.True(Blur(50, 1.8f, 3, 6) < 0.06f);
    }

    [Fact]
    public void TheMeter_WeighsTheMiddleAndTheDarkAboveASmallBrightSky()
    {
        // 8×4 pixels: bright sky across the top row, dim ground below.
        var pixels = new float[8 * 4 * 4];
        for (var y = 0; y < 4; y++)
            for (var x = 0; x < 8; x++)
            {
                var v = y == 0 ? 20f : 0.1f;
                var i = (y * 8 + x) * 4;
                (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]) = (v, v, v, 1);
            }
        var average = PhysicalCamera.AverageLuminance(pixels, 8, 4);
        Assert.InRange(average, 0.1f, 0.6f);               // a plain mean would be 5
    }

    [Fact]
    public void APhysicalCamera_SetsTheFieldOfViewAndThePostSettings()
    {
        var scene = new Scene();
        var entity = new Entity { Name = "Cam" };
        var camera = new Camera { PhysicalLens = true, FocalLength = 50, SensorHeight = 24, Aperture = 2.8f, Shutter = 250, Iso = 400, DepthOfField = true, FocusDistance = 4 };
        entity.Add(camera);
        scene.Attach(entity, null);
        Assert.Equal(27f, camera.VerticalFieldOfView, 0.2f);
        var post = PostSettings.Blend(scene, Vector3.Zero);
        Assert.NotNull(post.Lens);
        Assert.False(post.IsNeutral);
        Assert.Equal(Tonemapping.ACES, post.Tonemapping);
        Assert.Equal(4f, post.FocusDistance, 1e-3f);
        Assert.True(post.BlurSize > 0);
        Assert.True(post.GrainIntensity > 0);              // ISO 400 is a little grainy
        camera.PhysicalLens = false;
        Assert.Null(PostSettings.Blend(scene, Vector3.Zero).Lens);
        Assert.Equal(60f, camera.VerticalFieldOfView);
    }
}

/// <summary>Opening a view must not flash: nothing drawn yet, then a scene filling in.</summary>
public class ExposureAdaptationTests
{
    [Fact]
    public void HistogramHandlesOutliersAndPartialBins()
    {
        var settings = new PostSettings();
        var pixels = Enumerable.Repeat(.18f, 400).ToArray();
        Array.Fill(pixels, 63000, 0, 40);
        Array.Fill(pixels, 0, 380, 20);
        pixels[120] = float.NaN;
        Assert.Equal(.18f, PhysicalCamera.HistogramLuminance(pixels, 10, 10, settings), 4);
        Array.Fill(pixels, .36f);
        Assert.Equal(.36f, PhysicalCamera.HistogramLuminance(pixels, 10, 10, settings), 4);
        Array.Fill(pixels, float.NaN);
        Assert.Equal(.18f, PhysicalCamera.HistogramLuminance(pixels, 10, 10, settings));
    }

    [Fact]
    public void HistogramMeterRegionAndRatesSurviveVolumeBlend()
    {
        var volume = new Volume { Exposure = new ExposureOverride
        {
            Active = true, Mode = ExposureMode.Histogram, MeterCenterY = .75f, MeterRadius = .1f,
            DarkeningSpeed = 6, Speed = 1
        }};
        var post = PostSettings.FromVolume(volume);
        Assert.Equal(ExposureMode.Histogram, post.ExposureMode);
        Assert.Equal(6, post.ExposureDarkeningSpeed);
        var pixels = Enumerable.Repeat(2f, 400).ToArray();
        Array.Fill(pixels, .02f, 200, 200);
        Assert.Equal(.02f, PhysicalCamera.HistogramLuminance(pixels, 10, 10, post), 4);
        post.MeterCenterY = .25f;
        Assert.Equal(2, PhysicalCamera.HistogramLuminance(pixels, 10, 10, post), 4);
        float Response(float target)
        {
            var meter = new ExposureAdaptation();
            for (int i = 0; i < ExposureAdaptation.SettlingFrames; i++) meter.Step(.18f, 0, false, 0, .1f, 1);
            return meter.Step(.18f, target, false, 0, .1f, post.ExposureSpeed, post.ExposureDarkeningSpeed);
        }
        Assert.True(-Response(-1) > Response(1) * 3);
    }

    [Fact]
    public void WhileStarting_ItNeverBrightens_AndIgnoresFramesWithNothingInThem()
    {
        var adaptation = new ExposureAdaptation();
        // A black first frame asks for the brightest exposure there is: not taken.
        Assert.Equal(12f, adaptation.Step(0f, 2f, higherIsDarker: true, fallback: 12f, 0.016f, 2));
        Assert.Equal(14f, adaptation.Step(1f, 14f, true, 12f, 0.016f, 2));      // the first real reading is used at once
        Assert.Equal(14f, adaptation.Step(0.05f, 8f, true, 12f, 0.016f, 2));    // a dim, half-built frame doesn't brighten it
        Assert.Equal(15f, adaptation.Step(2f, 15f, true, 12f, 0.016f, 2));      // a brighter one darkens at once
        Assert.False(adaptation.Settled);

        var stops = new ExposureAdaptation();                                    // the other sense (stops of brightening): the lower is the darker
        stops.Step(1f, 1f, higherIsDarker: false, 0, 0.016f, 2);
        Assert.Equal(1f, stops.Step(0.01f, 5f, false, 0, 0.016f, 2));
        Assert.Equal(-1f, stops.Step(3f, -1f, false, 0, 0.016f, 2));
    }

    [Fact]
    public void OnceSettled_ItEasesLikeAnEye_AndAResetStartsOver()
    {
        var adaptation = new ExposureAdaptation();
        for (var i = 0; i < ExposureAdaptation.SettlingFrames; i++) adaptation.Step(1f, 14f, true, 12f, 0.016f, 2);
        Assert.True(adaptation.Settled);
        var next = adaptation.Step(0.05f, 8f, true, 12f, 0.1f, 2);
        Assert.InRange(next, 12.5f, 13.5f);                                      // part of the way, not all
        Assert.True(adaptation.Step(0.05f, 8f, true, 12f, 0.1f, 2) < next);
        adaptation.Reset();
        Assert.False(adaptation.Settled);
        Assert.Equal(9f, adaptation.Step(1f, 9f, true, 12f, 0.016f, 2));
    }
}
