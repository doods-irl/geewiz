using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;
using Geewiz.Editor.Host.Graphics;
using Geewiz.Vulkan;

namespace Geewiz.Editor.Tests;

/// <summary>
/// Stills of any project's scene from any place, and how long each part of opening it takes. Only runs with GEEWIZ_SHOTS=folder of the project and GEEWIZ_SHOTS_SCENE=its path in it; the views are
/// lines of "name eyeX eyeY eyeZ lookX lookY lookZ" in shots.txt beside project.json. With no such file the trees are looked at from above, near, middling and far.
/// </summary>
[Collection("Prefabs")]
public class ProjectShots
{
    [Fact]
    public void Stills()
    {
        if (Environment.GetEnvironmentVariable("GEEWIZ_SHOTS") is not { Length: > 0 } root) return;
        var relative = Environment.GetEnvironmentVariable("GEEWIZ_SHOTS_SCENE")!;
        const int wide = 1920, high = 1080;
        var (textures, models, shaders) = (Textures.ProjectRoot, Models.ProjectRoot, Shaders.ProjectRoot);
        var log = new List<string>();
        var waits = TerrainShadows.Background;
        TerrainShadows.Background = Environment.GetEnvironmentVariable("GEEWIZ_SHOTS_PREPARE") == "1";   // (as the editor has it)
        try
        {
            Textures.ProjectRoot = Models.ProjectRoot = Shaders.ProjectRoot = root;
            var clock = Stopwatch.StartNew();
            var scene = SceneFile.Load(Path.Combine(root, relative));
            log.Add($"{relative}: read {clock.Elapsed.TotalMilliseconds:0} ms");
            clock.Restart();
            var stages = "";
            if (Environment.GetEnvironmentVariable("GEEWIZ_SHOTS_PREPARE") == "1")
            {
                ScenePreparation.Run(scene, (done, what) => { lock (log) if (what != stages) log.Add($"    {clock.Elapsed.TotalMilliseconds:0} ms {done * 100:0}% {stages = what}"); });
                log.Add($"made ready in {clock.Elapsed.TotalMilliseconds:0} ms");
            }
            var file = Path.Combine(root, "shots.txt");
            var views = File.Exists(file) ? File.ReadAllLines(file).Where(l => l.Length > 0).ToList() : [];
            if (views.Count == 0 && scene.Active<PaintedInstances>().FirstOrDefault() is { } wood)
            {
                clock.Restart();
                var trees = wood.Items.Items.Select(i => i.World.Translation).ToList();
                log.Add($"{trees.Count} painted things, listed in {clock.Elapsed.TotalMilliseconds:0} ms");
                var middle = trees.Aggregate(Vector3.Zero, (a, b) => a + b) / trees.Count;
                var at = trees.MinBy(t => MathF.Abs(Vector3.Distance(t, middle) - 300));
                foreach (var (name, up, back) in new[] { ("near", 45f, 55f), ("mid", 130f, 150f), ("far", 330f, 420f) })
                    views.Add(string.Join(' ', new object[] { name, at.X, at.Y + up, at.Z + back, at.X, at.Y, at.Z }.Select(v => Convert.ToString(v, CultureInfo.InvariantCulture))));
            }
            using var gpu = TestVulkan.Device(out var why);
            Assert.True(gpu is not null, why);
            using var renderer = new VkSceneRenderer(gpu!);
            using var target = renderer.CreateTarget(wide, high);
            foreach (var line in views)
            {
                var name = line.Split(' ')[0];
                var v = line.Split(' ').Skip(1).Select(t => float.Parse(t, CultureInfo.InvariantCulture)).ToArray();
                Vector3 eye = new(v[0], v[1], v[2]), look = new(v[3], v[4], v[5]);
                var view = SceneView.From(eye, Matrix4x4.CreateLookAt(Vector3.Zero, look - eye, Vector3.UnitY), Matrix4x4.CreatePerspectiveFieldOfView(1.05f, (float)wide / high, .3f, 60000), new(.3f, .4f, .5f, 1));
                var (temporal, clouds, screen, reflections, motion, objects) = (new TemporalHistory(), new CloudFrameState(), new ScreenLightState(), new ReflectionState(), new MotionState(), new ObjectMotion());
                for (var frame = 0; frame < 30; frame++)
                {
                    Profiler.BeginFrame(1 / 60.0);
                    clock.Restart();
                    temporal.Begin();
                    using var scratch = new VulkanContext.InstanceScratch();
                    var context = new VulkanContext(wide, high, renderer, clouds, temporal, screen, reflections, motion, objects) { Scratch = scratch };
                    SceneRenderer.Render(context, scene, view with { ShaderTime = frame / 60f });
                    var made = clock.Elapsed.TotalMilliseconds;
                    renderer.Draw(target, context.Frame());
                    Profiler.EndFrame();
                    if (frame == 0) log.Add("    " + string.Join(", ", Profiler.Frames.Last().Flat().GroupBy(t => t.Name).Select(g => (g.Key, Ms: g.Sum(t => t.SelfMs))).OrderByDescending(t => t.Ms).Take(10).Select(t => $"{t.Key} {t.Ms:0}")));
                    if (frame is 0 or 1 or >= 27) log.Add($"{name} frame {frame}: prepared {made:0} ms, drawn {clock.Elapsed.TotalMilliseconds - made:0} ms");
                }
                GroundImages.SavePng(new Texture(name, wide, high, renderer.ReadBack(target)), Path.Combine(root, name + ".png"));
            }
        }
        finally
        {
            TerrainShadows.Background = waits;
            (Textures.ProjectRoot, Models.ProjectRoot, Shaders.ProjectRoot) = (textures, models, shaders);
            File.WriteAllLines(Path.Combine(root, "shots.log"), log);
        }
    }
}
