using System.Numerics;
using Geewiz.Vulkan;

namespace Geewiz.Editor.Tests;

public class VulkanPassTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OccluderDarkensReceiverOnlyWhenShadowsAreEnabled(bool lamp)
    {
        using var gpu = TestVulkan.Device(out var why);
        if (gpu == null) { Console.WriteLine(why); return; }
        using var renderer = new VkSceneRenderer(gpu);
        using var target = renderer.CreateTarget(48, 48);
        var cube = Primitives.Get(PrimitiveShape.Cube);
        var lit = Shaders.Find("Lit")!;
        var eye = new Vector3(0,0,4);
        var camera = Matrix4x4.CreateLookAt(eye, Vector3.Zero, Vector3.UnitY);
        var shadow = new ShadowView([new(camera * Matrix4x4.CreateOrthographic(4,4,.01f,10),10,.01f,.001f)],64,1,false,FadeStart:8);
        var light = new Lighting(-Vector3.UnitZ, lamp ? Vector3.Zero : Vector3.One, new Vector3(.01f))
        {
            Locals = lamp ? [new LocalLight(eye, new Vector3(5), 12, -Vector3.UnitZ, -1,-1) { ShadowIndex = 0, ShadowStrength = 1 }] : []
        };
        var view = new RenderView(camera * Matrix4x4.CreatePerspectiveFieldOfView(1,1,.1f,20),eye,light,0,lamp ? null : shadow);
        int Centre(bool receive, bool cast)
        {
            var c = new VulkanContext(48,48,renderer);
            Matrix4x4[] worlds = [Matrix4x4.CreateTranslation(0,0,2), Matrix4x4.Identity];
            ShadowCaster[] blockers = cast ? [new(cube,Matrix4x4.Identity,worlds,1)] : [];
            if (lamp) c.RenderLocalShadows([eye],[12],[64],[blockers]);
            else c.RenderShadowMap(shadow,blockers);
            worlds[0] = Matrix4x4.CreateTranslation(20,0,2);
            c.DrawMesh(cube,Matrix4x4.Identity,lit,lit.Properties.Select(p=>p.Default).ToArray(),view,receive);
            renderer.Draw(target,c.Frame());
            return renderer.ReadBack(target)[(24*48+24)*4];
        }
        int blocked = Centre(true,true), disabled = Centre(false,true), clear = Centre(true,false);
        Assert.True(clear > blocked+30 && Math.Abs(clear-disabled)<3, $"blocked {blocked}, disabled {disabled}, clear {clear}");
    }

    [Fact]
    public void HdrSurvivesUntilGradeAndTargetsResize()
    {
        using var gpu = TestVulkan.Device(out var why);
        if (gpu == null) { Console.WriteLine(why); return; }
        using var renderer = new VkSceneRenderer(gpu);
        var post = new PostSettings { PostExposure = -2 };
        var frame = new VkFrame([], Matrix4x4.Identity, -Vector3.UnitY, Vector3.One, Vector3.Zero, Vector3.Zero, new Vector4(2,.25f,0,1)) { Post = post };
        byte[] Render(int size)
        {
            using var target = renderer.CreateTarget(size, size);
            renderer.Draw(target,frame);
            return renderer.ReadBack(target);
        }
        var basic = Render(17);
        Assert.InRange((int)basic[0],184,188);
        post.BloomIntensity = 1;
        post.Antialiasing = Antialiasing.FXAA;
        var glow = Render(23);
        Assert.True(glow[0] > basic[0]+10);
        post.Tonemapping = Tonemapping.ACES;
        Assert.NotEqual(glow[0],Render(23)[0]);
        post.BloomIntensity = 0;
        post.Tonemapping = Tonemapping.None;
        Assert.InRange(Math.Abs(Render(17)[0]-basic[0]),0,1);
    }

    [Fact]
    public void ThePastEighthLight_StillLights_ThroughTheClusters()
    {
        using var gpu = TestVulkan.Device(out var why);
        if (gpu == null) { Console.WriteLine(why); return; }
        using var renderer = new VkSceneRenderer(gpu);
        using var target = renderer.CreateTarget(32, 32);
        var cube = Primitives.Get(PrimitiveShape.Cube);
        var lit = Shaders.Find("Lit")!;
        var eye = new Vector3(0, 0, 4);
        var camera = Matrix4x4.CreateLookAt(eye, Vector3.Zero, Vector3.UnitY);
        // 39 lights far off to the side (none reaches the cube), then the one that does: the 40th.
        var far = Enumerable.Range(0, 39).Select(i => new LocalLight(new Vector3(60 + i * 3, 0, 0), new Vector3(5), 4, Vector3.Zero, -1, -1)).ToArray();
        int Centre(bool withIt)
        {
            LocalLight[] locals = withIt ? [.. far, new LocalLight(new Vector3(0, 0, 2), new Vector3(8), 6, Vector3.Zero, -1, -1)] : far;
            var light = new Lighting(-Vector3.UnitZ, Vector3.Zero, new Vector3(.01f)) { Locals = locals };
            var view = new RenderView(camera * Matrix4x4.CreatePerspectiveFieldOfView(1, 1, .1f, 20), eye, light, 0);
            var c = new VulkanContext(32, 32, renderer);
            c.DrawMesh(cube, Matrix4x4.Identity, lit, lit.Properties.Select(p => p.Default).ToArray(), view, false);
            renderer.Draw(target, c.Frame());
            return renderer.ReadBack(target)[(16 * 32 + 16) * 4];
        }
        int dark = Centre(false), lit40 = Centre(true);
        Assert.True(lit40 > dark + 40, $"without the 40th light {dark}, with it {lit40}");
    }
}
