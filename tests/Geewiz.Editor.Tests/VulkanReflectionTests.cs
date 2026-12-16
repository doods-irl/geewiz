using System.Numerics;
using Geewiz.Vulkan;

namespace Geewiz.Editor.Tests;

public class VulkanReflectionTests
{
    static readonly RenderView View = new(Matrix4x4.CreateLookAt(new(0,0,4), Vector3.Zero, Vector3.UnitY)
        * Matrix4x4.CreateOrthographic(6,2,.1f,10), new(0,0,4), Lighting.Default, 0);
    static readonly Mesh Box = Primitives.Get(PrimitiveShape.Cube);

    [Fact]
    public void AllFacesAndRoughMipSurviveAcrossFramesAndResize()
    {
        using var gpu = TestVulkan.Device(out var why);
        if (gpu == null) { Console.WriteLine(why); return; }
        using var renderer = new VkSceneRenderer(gpu);
        using var target = renderer.CreateTarget(96, 32);
        var sample = Shaders.Parse("""
            surface {
                int i = int(floor(WorldPosition.x + 3.0));
                vec3 d = i < 2 ? vec3(1,0,0) : i < 4 ? vec3(0,1,0) : vec3(0,0,1);
                if ((i % 2) != 0) d = -d;
                return vec4(SkyReflection(d, WorldPosition.y > 0.0 ? 1.0 : 0.0), 1.0);
            }
            """, "SixDirections");
        Vector3[] colours = [Vector3.UnitX,Vector3.UnitY,Vector3.UnitZ,new(1,1,0),new(0,1,1),new(1,0,1)];
        foreach (int size in new[] { 16, 0, 32 })
        {
            var context = new VulkanContext(96,32,renderer);
            if (size != 0)
            {
                int i = 0;
                context.CaptureProbe(1,Vector3.Zero,size,20,face =>
                {
                    Assert.Equal(size, context.Width);
                    context.Clear(new Vector4(colours[i++],1));
                });
                Assert.Equal(6,i);
            }
            context.UseProbe(new ProbeUse(false,1,1));
            context.DrawMesh(Box,Matrix4x4.CreateScale(6,2,1),sample,[],View);
            renderer.Draw(target,context.Frame());
            var pixels = renderer.ReadBack(target);
            for (int i = 0; i < 6; ++i)
                foreach (int y in new[] { 8,24 })
                    for (int k = 0; k < 3; ++k)
                        Assert.InRange(Math.Abs(pixels[(y*96+i*16+8)*4+k]-255*colours[i][k]),0,2);
        }
    }

    [Fact]
    public void SkyOrientationAndLocalProbeSelectionAreIndependentPerDraw()
    {
        using var gpu = TestVulkan.Device(out var why);
        if (gpu == null) { Console.WriteLine(why); return; }
        using var renderer = new VkSceneRenderer(gpu);
        using var target = renderer.CreateTarget(96, 32);
        var sky = new SkyView(true,Vector3.UnitX,Vector3.Zero,Vector3.UnitZ,Vector3.Zero,1,[]);
        var sample = Shaders.Parse("""
            surface {
                return vec4(SkyReflection(normalize(vec3(0,WorldPosition.y,1)), 0.0), 1.0);
            }
            """, "SkyDirection");
        var context = new VulkanContext(96,32,renderer);
        context.CaptureProbe(0,Vector3.Zero,64,20,face => context.DrawSky(sky,face));
        context.CaptureProbe(1,Vector3.Zero,32,20,face => context.Clear(new(0,1,0,1)));
        context.UseProbe(new ProbeUse(true,1,1));
        context.DrawMesh(Box,Matrix4x4.CreateScale(3,2,1)*Matrix4x4.CreateTranslation(-1.5f,0,0),sample,[],View);
        context.UseProbe(new ProbeUse(true));
        context.DrawMesh(Box,Matrix4x4.CreateScale(3,2,1)*Matrix4x4.CreateTranslation(1.5f,0,0),sample,[],View);
        renderer.Draw(target,context.Frame());
        var pixels = renderer.ReadBack(target);
        int left = (16*96+24)*4, top = (5*96+72)*4, bottom = (26*96+72)*4;
        Assert.True(pixels[left+1] > 240);
        Assert.True(pixels[top] > pixels[top+2]+40);
        Assert.True(pixels[bottom+2] > pixels[bottom]+40);
    }
}
