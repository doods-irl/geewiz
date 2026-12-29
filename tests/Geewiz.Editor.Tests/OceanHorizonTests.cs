using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Vulkan;

namespace Geewiz.Editor.Tests;

/// <summary>An infinite ocean reaches the horizon however far the camera's far clip is and however high the camera flies.</summary>
public class OceanHorizonTests
{
    [Theory]
    [InlineData(40, 1000)]
    [InlineData(600, 1000)]
    [InlineData(3000, 2000)]
    public void AnInfiniteOcean_ReachesTheHorizon(float height, float farClip)
    {
        using var gpu = TestVulkan.Device(out var why);
        if (gpu == null) { Console.WriteLine(why); return; }
        const int width = 320, tall = 240;
        var scene = new Scene { Name = "Sea" };
        scene.Environment.Fog = FogMode.Off;
        var entity = new Entity { Name = "Sea" };
        entity.Add(new Water { Infinite = true, UseWind = false, WaveHeight = .4f, Model = WaveModel.Gerstner, Reflection = 0, Glitter = 0 });
        scene.Attach(entity, null);

        using var renderer = new VkSceneRenderer(gpu);
        using var target = renderer.CreateTarget(width, tall);
        var context = new VulkanContext(width, tall, renderer);
        var eye = new Vector3(0, height, 0);
        // Level, so the horizon is the middle row; magenta where nothing is drawn.
        var camera = Matrix4x4.CreateLookAt(eye, eye - Vector3.UnitZ, Vector3.UnitY) * Matrix4x4.CreatePerspectiveFieldOfView(1, width / (float)tall, .1f, farClip);
        context.Clear(new Vector4(1, 0, 1, 1));
        SceneRenderer.Render(context, scene, new SceneView(camera, new Vector4(1, 0, 1, 1), Sky: false));
        renderer.Draw(target, context.Frame());
        var pixels = renderer.ReadBack(target);

        bool Empty(int x, int y) { var i = (y * width + x) * 4; return pixels[i] > 200 && pixels[i + 1] < 40 && pixels[i + 2] > 200; }
        for (var x = 4; x < width; x += 26)
        {
            for (var y = tall / 2 + 3; y < tall; y += 4) Assert.False(Empty(x, y), $"no sea at {x}, {y} from {height} m");
            Assert.True(Empty(x, tall / 2 - 4), $"sea above the horizon at {x}");
        }
    }
}
