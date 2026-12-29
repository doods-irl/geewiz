using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>Fog volumes, screen-space bounce and contact shadows, and the soft shadows of big lights: what the scene and post-processing hand the renderer, and the shaders that use it.</summary>
public class ShortRangeLightingTests
{
    static Entity Add(Scene scene, string name, Vector3 position, params Component[] components)
    {
        var entity = new Entity { Name = name };
        entity.Transform.Position = position;
        foreach (var c in components) entity.Add(c);
        scene.Attach(entity, null);
        return entity;
    }

    [Fact]
    public void AFogVolume_IsThickInside_SoftAtItsEdges_AndThinsWithHeight()
    {
        var scene = new Scene();
        Add(scene, "Mist", new Vector3(10, 2, 0), new FogVolume { Size = new Vector3(10, 4, 10), Density = 0.2f, EdgeSoftness = 1, HeightFalloff = 0.5f });
        var view = Assert.Single(FogVolume.Near(scene, Vector3.Zero));
        Assert.Equal(new Vector3(5, 2, 5), view.HalfSize);
        // 1.5 m above its bottom, well in from every face: the full density, thinned by height (exp(−0.5 × 1.5)). Its bottom face is an edge too: nothing there.
        Assert.Equal(0.2f * MathF.Exp(-0.5f * 1.5f), view.DensityAt(new Vector3(10, 1.5f, 0)), 3);
        Assert.True(view.DensityAt(new Vector3(10, 0.01f, 0)) < 0.01f);
        Assert.Equal(0f, view.DensityAt(new Vector3(20, 2, 0)));                        // outside
        Assert.InRange(view.DensityAt(new Vector3(14.75f, 1.5f, 0)), 0.001f, 0.2f * MathF.Exp(-0.75f) * 0.5f);   // a quarter metre in from the side: fading
    }

    [Fact]
    public void FogVolumes_ReachTheFogPass_NearestFirst_EvenWithoutTheScenesFog()
    {
        var scene = new Scene();
        Add(scene, "Far", new Vector3(100, 0, 0), new FogVolume());
        Add(scene, "Near", new Vector3(10, 0, 0), new FogVolume { Shape = FogVolumeShape.Sphere });
        Add(scene, "Off", new Vector3(5, 0, 0), new FogVolume { Density = 0 });
        var post = PostSettings.Blend(scene, Vector3.Zero);
        Assert.Equal(2, post.FogVolumes.Length);
        Assert.True(post.FogVolumes[0].Sphere);
        Assert.Equal(0f, post.FogDensity);
        Assert.False(post.IsNeutral);

        // The component is a scene file's too.
        var again = SceneFile.Deserialize(SceneFile.Serialize(scene));
        Assert.Equal(3, again.Active<FogVolume>().Count());
    }

    [Fact]
    public void ScreenLighting_IsAVolumeEffect_ThatBlendsLikeTheOthers()
    {
        var scene = new Scene();
        Add(scene, "Look", Vector3.Zero, new Volume { IsGlobal = true, ScreenLighting = new ScreenLightingOverride { Active = true, Bounce = 0.8f, Radius = 4, ContactShadows = true, ContactLength = 1 } });
        var post = PostSettings.Blend(scene, Vector3.Zero);
        Assert.Equal(0.8f, post.ScreenBounce, 3);
        Assert.Equal(4f, post.ScreenBounceRadius, 3);
        Assert.Equal(1f, post.ContactShadows, 3);
        Assert.Equal(1f, post.ContactLength, 3);
        Assert.False(post.IsNeutral);
        Assert.True(PostSettings.Blend(new Scene(), Vector3.Zero).IsNeutral);
    }

    [Fact]
    public void TheSurfaceShaders_ReadLastFramesScreenLight_AndBigLightsFindTheirShadowsCasters()
    {
        var glsl = Shaders.FragmentSource(Shaders.Find("Lit")!);
        Assert.Contains("uniform sampler2D uSsGi;", glsl);
        Assert.Contains("texture(uSsContact, ssUv)", glsl);
        Assert.Contains("localVisibility = min(ao, mix(1.0, ssGi.a, ssBounce))", glsl);
        Assert.Contains("Ambient = Ambient * localVisibility + localBounce", glsl);
        Assert.Contains("(AmbientAt(normalize(Normal + skyBend)) * localVisibility * canopySky + localBounce) * skyFilter", glsl);
        Assert.Contains("float LocalDepth(int index, vec3 direction)", glsl);
        Assert.Contains("float penumbra = s.z * max(distance - blocker, 0.0) / max(blocker, 0.05);", glsl);
    }
}

/// <summary>The bounce's own reading of depth: open ground with nothing near it is not darkened by itself.</summary>
public class ScreenBounceGroundTests
{
    [Theory]
    [InlineData(320, 180)]
    [InlineData(321, 181)]
    public void OpenGround_IsNotInItsOwnWay(int width, int height)
    {
        using var gpu = TestVulkan.Device(out _);
        if (gpu == null) return;
        using var renderer = new Geewiz.Vulkan.VkSceneRenderer(gpu);
        using var target = renderer.CreateTarget(width, height);
        var history = new ScreenLightState();
        var eye = new Vector3(0, 2.4f, 7);
        var view = Matrix4x4.CreateLookAt(eye, new Vector3(0, .9f, 0), Vector3.UnitY) * Matrix4x4.CreatePerspectiveFieldOfView(1, width / (float)height, .1f, 500);
        byte[] picture = [];
        byte[] Draw(float bounce)
        {
            for (var i = 0; i < 6; i++)
            {
                var context = new VulkanContext(width, height, renderer, screenLight: history);
                var seen = new RenderView(view, eye, new Lighting(-Vector3.UnitY, Vector3.Zero, Vector3.One), 0, Hdr: true);
                context.Clear(Vector4.Zero);
                context.DrawMesh(Primitives.Get(PrimitiveShape.Cube), Matrix4x4.CreateScale(80, 1, 80) * Matrix4x4.CreateTranslation(0, -.5f, 0), Shaders.Find("Lit")!, [], seen);
                context.PostProcess(new PostSettings { PostExposure = .0001f, ScreenBounce = bounce, ScreenBounceRadius = 3.4f }, seen, []);
                renderer.Draw(target, context.Frame());
            }
            return renderer.ReadBack(target);
        }
        var (plain, lit) = (Draw(0), Draw(1));
        var worst = 0;
        for (var y = height * 6 / 10; y < height - 4; y++) worst = Math.Max(worst, plain[(y * width + width / 3) * 4 + 1] - lit[(y * width + width / 3) * 4 + 1]);
        Assert.True(plain[((height - 10) * width + width / 3) * 4 + 1] > 40);
        Assert.True(worst <= 3, $"a row of the ground came out {worst} levels darker");
    }
}
