using System.Numerics;
using Geewiz.Vulkan;

namespace Geewiz.Editor.Tests;

/// <summary>Bent air: only what is behind it moves, and a shockwave runs once.</summary>
public class DistortionTests
{
    [Fact]
    public void ABall_BendsWhatIsBehindIt_AndNothingElse()
    {
        const int size = 256;
        using var gpu = TestVulkan.Device(out _);
        if (gpu == null) return;
        using var renderer = new VkSceneRenderer(gpu);
        using var target = renderer.CreateTarget(size, size);
        byte[] Draw(float? ball)
        {
            var context = new VulkanContext(size, size, renderer);
            var view = new RenderView(Matrix4x4.CreateOrthographic(4, 4, .1f, 100), Vector3.Zero, new Lighting(-Vector3.UnitY, Vector3.One, Vector3.One), 0, Hdr: true);
            context.Clear(Vector4.Zero);
            var white = Shaders.Parse("surface { return vec4(1); }", "DistortionWhite");
            context.DrawMesh(Primitives.Get(PrimitiveShape.Cube), Matrix4x4.CreateScale(.8f) * Matrix4x4.CreateTranslation(0, 0, -8), white, [], view);
            context.PostProcess(new PostSettings { PostExposure = .0001f, Distortions = ball is { } z ? [new(DistortionKind.Ball, new(0, 0, z), 1, 1, 1, 0, 0)] : [] }, view, []);
            renderer.Draw(target, context.Frame());
            return renderer.ReadBack(target);
        }
        static int Lit(byte[] picture) => Enumerable.Range(0, size * size).Count(i => picture[i * 4] > 128);
        var (plain, bent, behind) = (Lit(Draw(null)), Lit(Draw(-4)), Lit(Draw(-20)));
        Assert.InRange(plain, 2000, 3500);
        Assert.True(Math.Abs(bent - plain) > plain / 5, $"{plain} {bent}");
        Assert.InRange(behind, plain - 100, plain + 100);       // (its edge may blur by half a pixel)
    }

    [Fact]
    public void AShockwave_RunsOnceAndGoes_AndItIsSaved()
    {
        var scene = new Scene();
        var wave = (Distortion)scene.Create("Wave").Add(new Distortion { Kind = DistortionKind.Shockwave, Seconds = .3f, Radius = 5, Vanishes = true });
        Assert.Equal(5, SceneFile.Deserialize(SceneFile.Serialize(scene)).Active<Distortion>().Single().Radius);
        Assert.Empty(Distortion.Near(scene, Vector3.Zero));
        using var session = new GameSession(scene);
        for (var i = 0; i < 6; i++) session.Tick(1 / 60f);
        var early = Assert.Single(Distortion.Near(session.Scene, Vector3.Zero)).HalfWidth;
        for (var i = 0; i < 8; i++) session.Tick(1 / 60f);
        Assert.InRange(Assert.Single(Distortion.Near(session.Scene, Vector3.Zero)).HalfWidth, early + .1f, 5);
        for (var i = 0; i < 20; i++) session.Tick(1 / 60f);
        Assert.Empty(session.Scene.Active<Distortion>());
    }
}
