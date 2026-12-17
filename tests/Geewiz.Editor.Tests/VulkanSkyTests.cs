using System.Numerics;
using Geewiz.Editor.Host.Graphics;
using Geewiz.Vulkan;

namespace Geewiz.Editor.Tests;

public class VulkanSkyTests
{
    static readonly Matrix4x4 Projection = Matrix4x4.CreatePerspectiveFieldOfView(1.2f, 64f/48, .1f, 10000);
    static readonly SkyView Gradient = new(true, Vector3.UnitX, Vector3.Zero, Vector3.UnitZ, Vector3.Zero, 1, []);

    [Fact]
    public void SkyFogUsesFarDistanceAndDrawsBehindGeometry()
    {
        using var gpu = TestVulkan.Device(out var why);
        if (gpu == null) { Console.WriteLine(why); return; }
        using var renderer = new VkSceneRenderer(gpu);
        using var target = renderer.CreateTarget(64, 48);
        var view = new RenderView(Projection, Vector3.Zero, Lighting.Default, 0);
        var red = Shaders.Parse("surface { return vec4(1,0,0,1); }", "FogForeground");
        byte[] Render(float start)
        {
            var context = new VulkanContext(64,48,renderer);
            context.DrawSky(Gradient, Projection);
            context.DrawSkyFog(new FogView(FogMode.Linear,Vector3.UnitY,start,start+10,0), view);
            context.DrawMesh(Primitives.Get(PrimitiveShape.Cube),Matrix4x4.CreateTranslation(0,0,-3),red,[],view);
            renderer.Draw(target,context.Frame());
            return renderer.ReadBack(target);
        }
        var fogged = Render(10);
        Assert.True(fogged[1] > 240 && fogged[0] < 10);
        Assert.True(fogged[(24*64+32)*4] > 240);
        Assert.True(Render(20000)[1] < 10);
    }

    [Fact]
    public void SkyCompositeKeepsGroundBelowHorizon()
    {
        using var gpu = TestVulkan.Device(out var why);
        if (gpu == null) { Console.WriteLine(why); return; }
        using var renderer = new VkSceneRenderer(gpu);
        using var target = renderer.CreateTarget(64, 48);
        var context = new VulkanContext(64,48,renderer);
        context.DrawSky(Gradient,Projection);
        renderer.Draw(target,context.Frame());
        var pixels = renderer.ReadBack(target);
        int bottom = 47*64*4;
        Assert.True(pixels[0] > pixels[2] + 20);
        Assert.True(pixels[bottom+2] > pixels[bottom] + 20);
    }

    [Fact]
    public void CloudsAccumulateThenInvalidateAfterSkippedSky()
    {
        using var gpu = TestVulkan.Device(out var why);
        if (gpu == null) { Console.WriteLine(why); return; }
        using var renderer = new VkSceneRenderer(gpu);
        using var target = renderer.CreateTarget(64, 48);
        var history = new CloudFrameState();
        var vp = Matrix4x4.CreateLookAt(new(0,2,0),new(0,3,-1),Vector3.UnitY)*Projection;
        var cloud = CloudView.From(new EnvironmentSettings { Clouds = true },
            Lighting.Default with { SunLight = Vector3.One }, 0, new GraphicsSettings())!.Value;
        var cloudy = Gradient with { Clouds = cloud with { Coverage = .95f, Steps = 12 } };
        VkSky? Render(SkyView? sky)
        {
            history.Time = Environment.TickCount64; // Ignore pipeline compilation time on slow devices.
            var context = new VulkanContext(64,48,renderer,history);
            if (sky.HasValue) context.DrawSky(sky.Value,vp);
            var frame = context.Frame();
            renderer.Draw(target,frame);
            return frame.Sky;
        }
        Render(Gradient);
        var clear = renderer.ReadBack(target);
        var first = Render(cloudy)!;
        Assert.False(first.Reuse);
        Assert.False(clear.SequenceEqual(renderer.ReadBack(target)));
        if (!first.Temporal) return;
        for (int i = 1; i < 16; i++) Assert.False(Render(cloudy)!.Cached);
        var resolved = renderer.ReadBack(target);
        Assert.True(Render(cloudy)!.Cached);
        var cached = renderer.ReadBack(target);
        Assert.True(resolved.Zip(cached, (a,b) => Math.Abs(a-b)).Average() < 1);
        Render(null);
        Assert.False(Render(cloudy)!.Reuse);
    }
}
