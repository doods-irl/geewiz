using System.Numerics;
using Geewiz.Vulkan;

namespace Geewiz.Editor.Tests;

public class VulkanPlanarTests
{
    [Fact]
    public void MirrorFlipsAboveWaterGeometryAndClipsSubmergedHalf()
    {
        using var gpu = TestVulkan.Device(out var why);
        if (gpu == null) { Console.WriteLine(why); return; }
        using var renderer = new VkSceneRenderer(gpu);
        var cube = Primitives.Get(PrimitiveShape.Cube);
        var red = Shaders.Parse("surface { return vec4(1,0,0,1); }", "MirrorRed");
        var sample = Shaders.Parse("surface { return vec4(PlanarReflection(vec2(0)).rgb, 1); }", "MirrorRead");
        var eye = new Vector3(0,0,4);
        var vp = Matrix4x4.CreateLookAt(eye,Vector3.Zero,Vector3.UnitY) * Matrix4x4.CreateOrthographic(4,4,.1f,10);
        var view = new RenderView(vp,eye,Lighting.Default,0);
        var reflected = view with { ViewProjection = Matrix4x4.CreateScale(1,-1,1)*vp, Hdr = true };
        var world = Matrix4x4.CreateScale(3,3,1);
        foreach (int size in new[] { 64, 288 })
        {
            using var target = renderer.CreateTarget(size, size);
            var context = new VulkanContext(size,size,renderer);
            Assert.True(context.CapturePlanar(0, () =>
            {
                Assert.False(context.CapturePlanar(0, () => throw new Exception()));
                context.Clear(new Vector4(0,0,1,1));
                context.DrawMesh(cube,world,red,[],reflected);
            }));
            Assert.Equal(size, context.Width);
            context.UsePlanar(true);
            context.DrawMesh(cube,world,sample,[],view);
            context.UsePlanar(false);
            renderer.Draw(target,context.Frame());
            var pixels = renderer.ReadBack(target);
            int top = (size/4*size+size/2)*4, bottom = (size*3/4*size+size/2)*4;
            Assert.True(pixels[top+2] > 200 && pixels[top] < 10);
            Assert.True(pixels[bottom] > 200 && pixels[bottom+2] < 10);

            var off = new VulkanContext(size,size,renderer);
            off.UsePlanar(true);
            off.DrawMesh(cube,world,sample,[],view);
            renderer.Draw(target,off.Frame());
            Assert.Equal(0,renderer.ReadBack(target)[bottom]);
        }
    }
}
