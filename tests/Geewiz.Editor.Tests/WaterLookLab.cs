using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host.Graphics;
using Geewiz.Vulkan;

namespace Geewiz.Editor.Tests;

/// <summary>The sea close to, from above and from below, for judging by eye. Only runs with GEEWIZ_WATER_LOOK=folder; writes a picture of each view there.</summary>
[Collection("Prefabs")]
public class WaterLookLab
{
    [Fact]
    public void Stills()
    {
        if (Environment.GetEnvironmentVariable("GEEWIZ_WATER_LOOK") is not { Length: > 0 } root) return;
        Directory.CreateDirectory(root);
        var scene = new Scene();
        Entity Add(string name, Vector3 at, Component part, Vector3 turn = default)
        {
            var e = new Entity { Name = name };
            (e.Transform.Position, e.Transform.Rotation) = (at, turn);
            e.Add(part);
            scene.Attach(e, null);
            return e;
        }
        Add("Sun", default, new Light { Kind = LightType.Directional, Intensity = 1.4f }, new(-38, 75, 0));
        var terrain = new Terrain { Resolution = 129, Size = new(400, 40, 400) };
        Add("Land", new(0, -14, 0), terrain);
        var noise = new NoiseSource(3);
        for (var z = 0; z < 129; z++)
            for (var x = 0; x < 129; x++) terrain.SetHeightAtGrid(x, z, Math.Clamp(3 + x * .16f + noise.Fbm(x / 14f, z / 14f, 0, 4) * 4, 0, 40));
        terrain.Refresh();
        Add("Ocean", default, new Water { Infinite = true });
        using var gpu = TestVulkan.Device(out var why);
        Assert.True(gpu is not null, why);
        using var renderer = new VkSceneRenderer(gpu!);
        using var target = renderer.CreateTarget(1280, 720);
        foreach (var (name, eye, look) in new[]
        {
            ("close", new Vector3(-60, 1.6f, 0), new Vector3(-66, 0, 3)), ("shore", new(-700, 1.7f, 20), new(-706, 0, 23)), ("far", new(-60, 12, 0), new(-300, 0, 60)),
            ("up", new(-60, -4, 0), new(-59, 3, 0.4f)), ("under", new(-60, -3, 0), new(-40, -1.2f, 8)), ("window", new(-60, -6, 0), new(-56, 0, 2)),
        })
        {
            var view = SceneView.From(eye, Matrix4x4.CreateLookAt(Vector3.Zero, look - eye, Vector3.UnitY), Matrix4x4.CreatePerspectiveFieldOfView(1.15f, 16 / 9f, .05f, 5000), new(.48f, .66f, .87f, 1), antialiasing: Antialiasing.TAA);
            var (temporal, clouds, screen, reflections, motion, objects) = (new TemporalHistory(), new CloudFrameState(), new ScreenLightState(), new ReflectionState(), new MotionState(), new ObjectMotion());
            try
            {
                for (var frame = 0; frame < 16; frame++)
                {
                    Water.ClockOverride = 40 + frame / 120f;
                    temporal.Begin();
                    using var scratch = new VulkanContext.InstanceScratch();
                    var context = new VulkanContext(1280, 720, renderer, clouds, temporal, screen, reflections, motion, objects) { Scratch = scratch };
                    SceneRenderer.Render(context, scene, view with { ShaderTime = 3 + frame / 120f });
                    renderer.Draw(target, context.Frame());
                }
            }
            finally { Water.ClockOverride = null; }
            GroundImages.SavePng(new Texture(name, 1280, 720, renderer.ReadBack(target)), Path.Combine(root, name + ".png"));
        }
    }
}
