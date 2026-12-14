using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host.Graphics;

namespace Geewiz.Editor.Tests;

public class TemporalTests
{
    static readonly Matrix4x4 Projection = Matrix4x4.CreatePerspectiveFieldOfView(1, 1.6f, 0.1f, 5000);

    [Fact]
    public void JitterIsBoundedAndCentredOverEightSamples()
    {
        var history = new TemporalHistory();
        var samples = new HashSet<Vector2>();
        var sum = Vector2.Zero;
        for (int i = 0; i < 8; ++i)
        {
            history.Begin();
            var sample = history.Next(Guid.Empty);
            Assert.True(samples.Add(sample));
            Assert.InRange(sample.X, -.5f, .5f);
            Assert.InRange(sample.Y, -.5f, .5f);
            sum += sample;
            history.Valid = history.Drawn = true;
        }
        Assert.True(sum.Length() < 1e-6f);
    }

    [Fact]
    public void HistoryRejectsCutsPausesCameraChangesAndSkippedFrames()
    {
        var h = new TemporalHistory { VP = Projection, Valid = true, Drawn = true, Time = 100 };
        h.Begin();
        h.Next(Guid.Empty);
        Assert.True(h.Accept(Projection, Vector3.One, 116));
        Assert.False(h.Accept(Projection, Vector3.One, 351));
        Assert.False(h.Accept(Projection, new(11, 0, 0), 116));
        Assert.False(h.Accept(Matrix4x4.CreateRotationY(.58f) * Projection, default, 116));
        Assert.False(h.Accept(Matrix4x4.CreatePerspectiveFieldOfView(.5f, 1.6f, .1f, 5000), default, 116));
        h.Next(Guid.NewGuid());
        Assert.False(h.Valid);
        h.Valid = h.Drawn = true;
        h.Begin();
        h.Begin();
        Assert.False(h.Valid);
    }

    [Theory]
    [InlineData(Antialiasing.FXAA, false, false)]
    [InlineData(Antialiasing.TAA, true, false)]
    [InlineData(Antialiasing.TAA, false, true)]
    public void OnlyTemporalPerspectiveViewsShiftBothProjections(Antialiasing aa, bool ortho, bool shifts)
    {
        var context = new RecordingContext { Jitter = new(.25f, -.25f) };
        var projection = ortho ? Matrix4x4.CreateOrthographic(100, 100, .1f, 5000) : Projection;
        var eye = new Vector3(4096, 0, 0);
        var view = SceneView.From(eye, Matrix4x4.Identity, projection, Vector4.Zero, sky: false, antialiasing: aa);
        SceneRenderer.Render(context, new Scene(), view);
        var offset = shifts ? Matrix4x4.CreateTranslation(.5f / 800, -.5f / 600, 0) : Matrix4x4.Identity;
        Assert.Equal(view.ViewProjection * offset, context.PostView.ViewProjection);
        Assert.Equal(projection * offset, context.PostView.RelativeVP);
    }
}
