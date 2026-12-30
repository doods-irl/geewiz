using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host.Graphics;
using Geewiz.Vulkan;

namespace Geewiz.Editor.Tests;

/// <summary>The clouds stay where the camera's movement puts them, from one frame to the next.</summary>
[Collection("Prefabs")]
public class CloudMotionTests
{
    const int Wide = 640, High = 360;

    static Scene Sky()
    {
        var scene = new Scene();
        scene.Environment.Sky = SkyMode.Physical;
        scene.Environment.Clouds = true;
        scene.Environment.CloudCoverage = 0.5f;
        scene.Environment.CloudBase = 2000;
        scene.Environment.CloudThickness = 1100;
        scene.Environment.CloudSize = 5000;
        scene.Environment.CloudDrift = Vector2.Zero;   // no wind: only the camera moves them
        var sun = scene.Create("Sun");
        sun.Transform.Rotation = new Vector3(-45, 30, 0);
        sun.Add<Light>().Kind = LightType.Directional;
        scene.Create("Volume").Add<Volume>();
        return scene;
    }

    sealed class Histories
    {
        public readonly TemporalHistory Temporal = new();
        public readonly CloudFrameState Clouds = new();
    }

    static byte[] Draw(VkSceneRenderer renderer, VkTarget target, Scene scene, OrbitCamera camera, Antialiasing smooth, Histories? kept)
    {
        kept?.Temporal.Begin();
        using var scratch = new VulkanContext.InstanceScratch();
        var context = new VulkanContext(Wide, High, renderer, kept?.Clouds, kept?.Temporal) { Scratch = scratch };
        SceneRenderer.Render(context, scene, camera.ViewOf((float)Wide / High, new Vector4(0, 0, 0, 1), true, smooth));
        renderer.Draw(target, context.Frame());
        return renderer.ReadBack(target);
    }

    static double Apart(byte[] a, byte[] b)
    {
        var sum = 0.0;
        for (var i = 0; i < a.Length; i += 4) sum += Math.Abs(a[i] - b[i]);
        return sum / (a.Length / 4);
    }

    [Fact]
    public void SmoothingEdgesDoesNotShakeTheClouds()
    {
        using var gpu = TestVulkan.Device(out var why);
        if (gpu is null) { Assert.NotNull(why); return; }
        using var renderer = new VkSceneRenderer(gpu);
        using var target = renderer.CreateTarget(Wide, High);
        var scene = Sky();
        var camera = new OrbitCamera(new Vector3(0, 100, 0), 40, -25, 10);
        var kept = new Histories();
        var last = Draw(renderer, target, scene, camera, Antialiasing.TAA, kept);
        for (var i = 0; i < 24; i++) last = Draw(renderer, target, scene, camera, Antialiasing.TAA, kept);   // (the clouds themselves settle in 16)
        var shake = 0.0;
        for (var i = 0; i < 4; i++)
        {
            var next = Draw(renderer, target, scene, camera, Antialiasing.TAA, kept);
            shake = Math.Max(shake, Apart(last, next));
            last = next;
        }
        Assert.True(shake < 0.02, $"The sky changes by {shake:0.000} from one frame to the next with nothing moving.");
    }

    [Fact]
    public void CloudsAreWhereTheyBelongWhenAFlightStops()
    {
        using var gpu = TestVulkan.Device(out var why);
        if (gpu is null) { Assert.NotNull(why); return; }
        using var renderer = new VkSceneRenderer(gpu);
        using var target = renderer.CreateTarget(Wide, High);
        var scene = Sky();
        // Flying fast just under the clouds, where they pass quickest.
        OrbitCamera At(int step) => new(new Vector3(20, 1700, -20) * new Vector3(step, 1, step), 40, -10, 14);
        var kept = new Histories();
        for (var i = 0; i < 12; i++) Draw(renderer, target, scene, At(i), Antialiasing.None, kept);
        var stopped = Draw(renderer, target, scene, At(12), Antialiasing.None, kept);
        var settled = stopped;
        for (var i = 0; i < 24; i++) settled = Draw(renderer, target, scene, At(12), Antialiasing.None, kept);
        var movement = Apart(Draw(renderer, target, scene, At(11), Antialiasing.None, null), Draw(renderer, target, scene, At(12), Antialiasing.None, null));
        var off = Apart(stopped, settled);
        Assert.True(movement > 0.5, $"The clouds hardly move ({movement:0.000}): this measures nothing.");
        Assert.True(off < movement * 0.25, $"The clouds are {off:0.000} from where they settle, {off / movement:0.00} of what a frame's flight changes.");
    }
}
