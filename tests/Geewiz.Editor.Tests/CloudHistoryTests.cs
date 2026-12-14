using System.Numerics;
using Geewiz.Editor.Host.Graphics;

namespace Geewiz.Editor.Tests;

public class CloudHistoryTests
{
    static readonly Matrix4x4 Projection = Matrix4x4.CreatePerspectiveFieldOfView(1, 1.6f, 0.1f, 10000);
    static readonly CloudView Sky = CloudView.From(new EnvironmentSettings { Clouds = true },
        Lighting.Default with { SunLight = Vector3.One }, 0, new GraphicsSettings())!.Value;

    static CloudFrameState Previous() => new() { Valid = true, Drawn = true, VP = Projection, Clouds = Sky, Time = 100 };

    [Fact]
    public void SmallMotionReprojectsButCutsAndSkippedFramesReset()
    {
        var h = Previous();
        h.Begin();
        Assert.True(h.Accept(Matrix4x4.CreateRotationY(0.04f) * Projection, Vector3.UnitX, Sky with { Wind = new(1, 1) }, 116));
        Assert.False(h.Accept(Matrix4x4.CreateRotationY(1) * Projection, Vector3.Zero, Sky, 116));
        Assert.False(h.Accept(Matrix4x4.CreateRotationZ(1) * Projection, Vector3.Zero, Sky, 116));
        Assert.False(h.Accept(Projection, new(0, 0, 500), Sky, 116));
        Assert.False(h.Accept(Projection, Vector3.Zero, Sky, 400));
        h.Begin();
        Assert.False(h.Accept(Projection, Vector3.Zero, Sky, 132));
    }

    [Fact]
    public void ChangingWeatherOrQualityRejectsHistoryAndViewsStayIndependent()
    {
        var h = Previous();
        var other = Previous();
        h.Begin();
        Assert.False(h.Accept(Projection, Vector3.Zero, Sky with { Wind = new(300, 0) }, 120));
        Assert.False(h.Accept(Projection, Vector3.Zero, Sky with { Thickness = Sky.Thickness + 500 }, 120));
        Assert.False(h.Accept(Projection, Vector3.Zero, Sky with { Steps = Sky.Steps + 1 }, 120));
        Assert.False(h.Accept(Projection, Vector3.Zero, Sky with { Storms = new StormField(5) }, 120));
        h.Valid = false;
        other.Begin();
        Assert.True(other.Accept(Projection, Vector3.Zero, Sky, 120));
    }

    [Fact]
    public void StaticCacheNeedsAFullCycleAndInvalidatesOnStormEditsOrCameraMovement()
    {
        var h = Previous();
        var field = new StormField(3);
        var clouds = Sky with { Storms = field };
        h.Clouds = clouds;
        for (int i = 0; i < 16; i++)
            Assert.False(h.Advance(i != 0, Projection, clouds, 6371));
        Assert.True(h.Advance(true, Projection, clouds, 6371));
        field.Step(1, new WeatherState(0, 0, 0, 0, 1), Vector2.Zero);
        Assert.False(h.Advance(true, Projection, clouds, 6371));
        for (int i = 0; i < 16; i++) h.Advance(true, Projection, clouds, 6371);
        Assert.True(h.Advance(true, Projection, clouds, 6371));
        Assert.False(h.Advance(true, Matrix4x4.CreateRotationY(0.01f) * Projection, clouds, 6371));
    }

    [Fact]
    public void ProjectSettingsPreserveHistoryAndPlanarResolutionChoices()
    {
        var copy = new GraphicsSettings();
        Assert.True(copy.TemporalClouds);
        Assert.False(copy.LowResolutionReflections);
        copy.CopyFrom(new GraphicsSettings { TemporalClouds = false, LowResolutionReflections = true }.Clone());
        Assert.False(copy.TemporalClouds);
        Assert.True(copy.LowResolutionReflections);
    }
}
