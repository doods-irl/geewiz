using System.Numerics;
using Geewiz.Vulkan;

namespace Geewiz.Editor.Tests;

public class VulkanFogTests
{
    static readonly Matrix4x4 Projection = Matrix4x4.CreatePerspectiveFieldOfView(1, 1, .1f, 100);

    static byte[] Draw(VkSceneRenderer renderer, VkTarget target, PostSettings post, Lighting light, bool occlude = false, ProbeGridView? grid = null)
    {
        var context = new VulkanContext(target.Width, target.Height, renderer);
        var view = new RenderView(Projection, Vector3.Zero, light, 0, Hdr: true, Probes: grid);
        context.Clear(Vector4.Zero);
        if (occlude)
        {
            var black = Shaders.Parse("surface { return vec4(0,0,0,1); }", "FogOccluder");
            context.DrawMesh(Primitives.Get(PrimitiveShape.Cube), Matrix4x4.CreateTranslation(0,0,-2), black, [], view);
        }
        context.PostProcess(post, view, []);
        var frame = context.Frame();
        Assert.Equal(post.FogDensity > 0 || post.FogVolumes.Length > 0, frame.Fog != null);
        renderer.Draw(target, frame);
        return renderer.ReadBack(target);
    }

    [Fact]
    public void ComputeProbeRelightingMatchesCpuAcrossSunChanges()
    {
        using var gpu = TestVulkan.Device(out _);
        if (gpu == null) return;
        using var renderer = new VkSceneRenderer(gpu);
        using var target = renderer.CreateTarget(64, 64);
        var data = new ProbeData(3, 3, 3, 5, new Vector3(-5,-5,-10));
        if (!renderer.SupportsProbeRelight(data)) return;
        var grid = new ProbeGridView(data,1,0);
        var post = new PostSettings { FogDensity = .5f, FogMaxDistance = 5, FogAmbient = 1 };
        var sky = new Vector3[9];
        sky[0] = new Vector3(0.3f,0.4f,0.2f);
        sky[2] = new Vector3(0.1f);
        var light = new Lighting(-Vector3.UnitY, Vector3.One, sky[0]) { ProbeSkySh = sky };
        var random = new Random(8);
        for (int i = 0; i < data.Coefficients.Length; i++)
        {
            data.Coefficients[i] = random.NextSingle() * .2f;
            data.Added[i] = random.NextSingle() * .05f;
        }
        byte[]? previous = null;
        foreach (var power in new[] { 0f, 0.8f })
        {
            var bounce = new float[data.Count * 12];
            for (int i = 0; i < data.Count; ++i) bounce[i*12] = power;
            data.SetSunBounce(bounce, Vector3.UnitY);
            var compute = Draw(renderer,target,post,light,grid: grid with { GpuRelight = true });
            if (previous == null) Assert.Null(data.Combined);
            else Assert.True(compute[32*64*4+128] > previous[32*64*4+128]+5);
            Assert.Equal(compute, Draw(renderer,target,post,light,grid: grid with { GpuRelight = true }));
            data.SetCombined(data.Combine(sky, light.Color), sky, light.Color);
            var cpu = Draw(renderer,target,post,light,grid: grid);
            Assert.InRange(cpu.Zip(compute, (x,y) => Math.Abs(x-y)).Max(), 0, 2);
            previous = compute;
        }
    }

    [Fact]
    public void FogTracksRecombinedLightAndClearsWhenGridIsRemoved()
    {
        using var gpu = TestVulkan.Device(out var why);
        if (gpu == null) { Console.WriteLine(why); return; }
        using var renderer = new VkSceneRenderer(gpu);
        using var target = renderer.CreateTarget(64, 64);
        var light = new Lighting(-Vector3.UnitY,Vector3.Zero,Vector3.Zero);
        var data = new ProbeData(3,3,3,5,new Vector3(-5,-5,-10));
        data.Distances = new float[data.Count * ProbeData.DistanceTexels * ProbeData.DistanceTexels * 2];
        var grid = new ProbeGridView(data,1,0);
        var post = new PostSettings { FogDensity = .5f, FogMaxDistance = 5, FogAmbient = 1 };
        const int centre = (32*64+32)*4;
        for (int channel = 0; channel < 3; channel++)
        {
            int slab = 4*data.Nx*data.Ny*(data.Nz+1);
            var values = new float[slab*ProbeData.CombinedTexels];
            for (int i = channel; i < slab; i += 4) values[i] = 1;
            data.SetCombined(values, [], Vector3.Zero);
            var pixels = Draw(renderer,target,post,light,grid: grid);
            Assert.True(pixels[centre+channel] > 70);
            Assert.True(pixels[centre+(channel+2)%3] < 5);
        }
        Assert.True(Draw(renderer,target,post,light)[centre+2] < 5);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LocalFogStopsAtVisibleGeometryAndStaysInsideVolume(bool sphere)
    {
        using var gpu = TestVulkan.Device(out var why);
        if (gpu == null) { Console.WriteLine(why); return; }
        using var renderer = new VkSceneRenderer(gpu);
        using var target = renderer.CreateTarget(64, 64);
        var light = new Lighting(-Vector3.UnitY, Vector3.Zero, Vector3.One);
        var post = new PostSettings
        {
            FogAmbient = 1,
            FogVolumes = [new(Matrix4x4.CreateTranslation(0,0,6),new Vector3(1),sphere,2,Vector3.UnitX,0,0)]
        };
        const int centre = (32*64+32)*4;
        var clear = Draw(renderer,target,post,light);
        Assert.True(clear[centre] > 70 && clear[centre+1] < 5);
        Assert.True(clear[0] < 5);
        Assert.True(Draw(renderer,target,post,light,true)[centre] < 5);
        Assert.True(Draw(renderer,target,new PostSettings(),light)[centre] < 5);
    }

    [Fact]
    public void LocalLightToggleAndDistantHazeChangeScattering()
    {
        using var gpu = TestVulkan.Device(out var why);
        if (gpu == null) { Console.WriteLine(why); return; }
        using var renderer = new VkSceneRenderer(gpu);
        using var target = renderer.CreateTarget(65, 65);
        var light = new Lighting(-Vector3.UnitY,Vector3.Zero,Vector3.Zero)
        {
            Locals = [new LocalLight(new(0,0,-3), Vector3.UnitY*20, 5, -Vector3.UnitZ, -1,-1)]
        };
        const int centre = (32*65+32)*4;
        var post = new PostSettings { FogDensity = .2f, FogMaxDistance = 6, FogAnisotropy = 0 };
        Assert.True(Draw(renderer,target,post,light)[centre+1] > 100);
        post.FogLocalLights = false;
        Assert.True(Draw(renderer,target,post,light)[centre+1] < 5);
        post.FogMaxDistance = 1;
        post.FogAmbient = 1;
        light = light with { Ambient = Vector3.UnitZ };
        var near = Draw(renderer,target,post,light)[centre+2];
        post.FogDistant = 1;
        Assert.True(Draw(renderer,target,post,light)[centre+2] > near+30);
    }
}
