using System.Globalization;
using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;
using Geewiz.Editor.Host.Graphics;
using Geewiz.Vulkan;

namespace Geewiz.Editor.Tests;

/// <summary>
/// Sun and shade in the Living Land that <see cref="LivingLandScene"/> made, exposed for what the sun lights. Runs only when GEEWIZ_LIVING_LAND names its folder and
/// GEEWIZ_LIVING_LAND_LIGHT says what to make: "scout" for a sheet of places to stand.
/// </summary>
[Collection("Prefabs")]
public partial class LivingLandLight
{
    static string? Root => Environment.GetEnvironmentVariable("GEEWIZ_LIVING_LAND");
    static string? Wanted => Environment.GetEnvironmentVariable("GEEWIZ_LIVING_LAND_LIGHT");

    static float Stops => float.TryParse(Environment.GetEnvironmentVariable("GEEWIZ_STOPS"), NumberStyles.Float, CultureInfo.InvariantCulture, out var s) ? s : .2f;

    static Scene Load(string root)
    {
        (Shaders.ProjectRoot, Textures.ProjectRoot, Models.ProjectRoot) = (root, root, root);
        return SceneFile.Load(Path.Combine(root, "Assets/Scenes", Asked("GEEWIZ_SCENE", "Living Land") + ".scene"));
    }

    // A fixed exposure (nothing brightens the shade back up), and still air, so that two pictures show the same leaves.
    static void Expose(Scene scene, float stops)
    {
        foreach (var v in scene.Active<Volume>())
        {
            v.Exposure = new ExposureOverride { Active = true, Mode = ExposureMode.Fixed, Compensation = stops };
            v.Bloom.Active = false;
        }
        (scene.Environment.WindStrength, scene.Environment.WindGustiness) = (0, 0);
        scene.Environment.CloudShadows = false;     // full sun
    }

    static SceneView ViewFrom(Vector3 eye, Vector3 look, float aspect, float fov, Matrix4x4? jitter = null, Antialiasing aa = Antialiasing.TAA) =>
        SceneView.From(eye, Matrix4x4.CreateLookAt(Vector3.Zero, look - eye, Vector3.UnitY), Matrix4x4.CreatePerspectiveFieldOfView(fov, aspect, .08f, 40000) * (jitter ?? Matrix4x4.Identity),
            new(.48f, .66f, .87f, 1), antialiasing: aa);

    static byte[] Raster(VkSceneRenderer renderer, VkTarget target, Scene scene, SceneView view, int wide, int high, int frames)
    {
        var (temporal, clouds, screen, reflections, motion, objects) = (new TemporalHistory(), new CloudFrameState(), new ScreenLightState(), new ReflectionState(), new MotionState(), new ObjectMotion());
        for (var frame = 0; frame < frames; frame++)
        {
            temporal.Begin();
            using var scratch = new VulkanContext.InstanceScratch();
            var context = new VulkanContext(wide, high, renderer, clouds, temporal, screen, reflections, motion, objects) { Scratch = scratch };
            SceneRenderer.Render(context, scene, view with { ShaderTime = frame / 60f });
            renderer.Draw(target, context.Frame());
        }
        return renderer.ReadBack(target);
    }

    // The land as the editor shows it, from each eye in GEEWIZ_EYES ("name x y z x y z;…"), with what the frame costs.
    [Fact]
    public void Look()
    {
        if (Root is not { } root || Wanted != "look") return;
        var scene = Load(root);
        using var gpu = TestVulkan.Device(out var why);
        Assert.True(gpu is not null, why);
        using var renderer = new VkSceneRenderer(gpu!);
        using var target = renderer.CreateTarget(1600, 900);
        var notes = new List<string>();
        foreach (var asked in Asked("GEEWIZ_EYES", "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = asked.Split(' ');
            var n = parts.Skip(1).Select(v => float.Parse(v, CultureInfo.InvariantCulture)).ToArray();
            var (eye, look) = (new Vector3(n[0], n[1], n[2]), new Vector3(n[3], n[4], n[5]));
            foreach (var g in scene.Active<Grass>()) g.Warm(eye);
            foreach (var c in scene.Active<GroundCover>()) c.Warm(eye);
            var times = new Dictionary<string, List<double>>();
            renderer.GpuTimed = (pass, ms) => { if (!times.TryGetValue(pass, out var l)) times[pass] = l = []; l.Add(ms); };
            var picture = Raster(renderer, target, scene, ViewFrom(eye, look, 16 / 9f, 1.05f), 1600, 900, 60);
            renderer.GpuTimed = null;
            GroundImages.SavePng(new Texture("look", 1600, 900, picture), Path.Combine(root, $"look-{Asked("GEEWIZ_NAME", "x")}-{parts[0]}.png"));
            notes.Add($"{parts[0]} under water: {Underwater.Is(scene, eye)}  " + string.Join("  ", times.Where(t => t.Key is "Scene" or "Shadows" or "Objects").Select(t => $"{t.Key} {t.Value.Order().ElementAt(t.Value.Count / 4):0.0} ms")));
        }
        File.WriteAllLines(Path.Combine(root, $"look-{Asked("GEEWIZ_NAME", "x")}.txt"), notes);
    }

    // Every place over a river, a hand above the water that is drawn there: nobody is under water. (And how often the river's level in its middle would have said so.)
    [Fact]
    public void Dry()
    {
        if (Root is not { } root || Wanted != "dry") return;
        var scene = Load(root);
        var (wet, wrong) = (0, 0);
        var worst = "";
        var rivers = scene.Active<River>().ToArray();
        var all = new Frustum(Matrix4x4.CreateOrthographic(1e5f, 1e5f, -1e5f, 1e5f));
        foreach (var river in rivers)
            foreach (var mesh in river.InstanceLayers()[0].Field.Visible(all, Vector3.Zero, 0).ToArray().SelectMany(d => d.Worlds.Take(d.Count).Select(w => (d.Mesh, World: w))))
                foreach (var v in mesh.Mesh.Positions)
                {
                    var at = Vector3.Transform(v, mesh.World) + new Vector3(.01f, 0, .01f);
                    if (!river.Contains(at)) continue;
                    wet++;
                    var level = river.HeightAt(at);
                    if (MathF.Abs(level - at.Y) > .1f) { wrong++; worst = $"{at} says {level}"; }
                }
        File.WriteAllText(Path.Combine(root, "dry.txt"), $"{rivers.Length} rivers, {wet} places, {wrong} where the asked and the drawn surface differ. {worst}");
    }

    [Fact]
    public void Scout()
    {
        if (Root is not { } root || Wanted != "scout") return;
        var scene = Load(root);
        Expose(scene, Stops);
        var terrain = scene.Active<Terrain>().First();
        var sun = -scene.Active<Light>().First(l => l.Kind == LightType.Directional).Entity!.Transform.Forward();
        var trees = scene.Active<PaintedInstances>().SelectMany(p => p.Items.Items.Where(i => i.Brush >= 0 && i.Brush < p.Palette.Count && !string.IsNullOrEmpty(p.Palette[i.Brush].Tree)
            && (Trees.Find(p.Palette[i.Brush].Tree)?.Height ?? 0) * i.Scale > 6).Select(i => i.Position)).ToList();
        var rivers = scene.Active<River>().ToArray();
        var grid = trees.GroupBy(t => ((int)MathF.Floor(t.X / 10), (int)MathF.Floor(t.Z / 10))).ToDictionary(g => g.Key, g => g.ToList());
        int Around(Vector3 p, float r) { int n = 0, k = (int)MathF.Ceiling(r / 10); var (cx, cz) = ((int)MathF.Floor(p.X / 10), (int)MathF.Floor(p.Z / 10));
            for (var a = -k; a <= k; a++) for (var b = -k; b <= k; b++) if (grid.TryGetValue((cx + a, cz + b), out var l)) n += l.Count(t => (t.X - p.X) * (t.X - p.X) + (t.Z - p.Z) * (t.Z - p.Z) < r * r); return n; }
        var random = new Random(11);
        var half = terrain.Size.X * .42f;
        var places = new List<(float Score, Vector3 Eye, Vector3 Look)>();
        for (var k = 0; k < 30000; k++)
        {
            var p = new Vector3((random.NextSingle() * 2 - 1) * half, 0, (random.NextSingle() * 2 - 1) * half);
            p.Y = terrain.HeightAt(p);
            if (terrain.NormalAt(p).Y < .95f || Around(p, 2.5f) > 0) continue;
            var turn = random.NextSingle() * MathF.Tau;
            var way = new Vector3(MathF.Cos(turn), 0, MathF.Sin(turn));
            // Woods round about, a gap ahead for the sun to come into, and the sun ahead and to one side.
            int close = Around(p, 9), ahead = Around(p + way * 14, 7), beyond = Around(p + way * 34, 14);
            var facing = Vector3.Dot(way, Vector3.Normalize(sun with { Y = 0 }));
            if (close > 7 || ahead > 2 || beyond < 4 || facing < -.5f || facing > .85f) continue;
            if (rivers.Any(r => r.Wading(p) > 0 || r.Wading(p + way * 12) > 0 || r.Wading(p + way * 25) > 0)) continue;
            var end = p + way * 20; end.Y = terrain.HeightAt(end);
            if (MathF.Abs(end.Y - p.Y) > 4) continue;
            places.Add((beyond * .3f + close - ahead * 2 + facing * 3, p + Vector3.UnitY * 1.6f, end + Vector3.UnitY * 2.6f));
        }
        var chosen = new List<(float Score, Vector3 Eye, Vector3 Look)>();
        foreach (var p in places.OrderByDescending(p => p.Score)) if (chosen.Count < 220 && chosen.All(c => Vector3.Distance(c.Eye, p.Eye) > 12)) chosen.Add(p);
        const int W = 640, H = 360, Across = 4;
        using var gpu = TestVulkan.Device(out var why);
        Assert.True(gpu is not null, why);
        using var renderer = new VkSceneRenderer(gpu!);
        using var target = renderer.CreateTarget(W, H);
        // The sun's shadow and the distance at each pixel (the capture view) say how broken the light is on what stands before the camera.
        const int w = 192, h = 108;
        using (var small = renderer.CreateTarget(w, h))
            chosen = [.. chosen.Select(c =>
            {
                foreach (var g in scene.Active<Grass>()) g.Warm(c.Eye, 40);
                byte[] seen;
                using (DebugViews.Use((DebugView)42)) seen = Raster(renderer, small, scene, ViewFrom(c.Eye, c.Look, (float)w / h, 1.05f), w, h, 1);
                int lit = 0, all = 0, blocked = 0, sky = 0, edges = 0;
                bool Lit(int i) => seen[i * 4 + 2] > 128;
                for (var i = 0; i < w * h; i++)
                {
                    var range = (seen[i * 4] * 256 + seen[i * 4 + 1]) / 512f;
                    if (seen[i * 4] == 0 && seen[i * 4 + 1] == 0) { sky++; continue; }
                    if (range < 2.2f && i < w * h * 3 / 4) blocked++;
                    if (range > 45 || i < w * h / 3) continue;
                    all++;
                    if (Lit(i)) lit++;
                    if (i % w > 6 && Lit(i) != Lit(i - 6)) edges++;
                }
                var share = lit / (float)Math.Max(all, 1);
                return (Score: 1 - MathF.Abs(share - .42f) * 3 + 2 * edges / (float)Math.Max(all, 1) - 6f * blocked / (w * h) - 3 * MathF.Abs(sky / (float)(w * h) - .08f) - (all < w * h * .4f ? 1 : 0), c.Eye, c.Look);
            }).OrderByDescending(c => c.Score).Take(16)];
        var rows = (chosen.Count + Across - 1) / Across;
        var sheet = new byte[W * Across * H * rows * 4];
        for (var i = 0; i < chosen.Count; i++)
        {
            foreach (var g in scene.Active<Grass>()) g.Warm(chosen[i].Eye);
            foreach (var c in scene.Active<GroundCover>()) c.Warm(chosen[i].Eye);
            var picture = Raster(renderer, target, scene, ViewFrom(chosen[i].Eye, chosen[i].Look, (float)W / H, 1.05f), W, H, 14);
            for (var y = 0; y < H; y++) Array.Copy(picture, y * W * 4, sheet, ((i / Across * H + y) * W * Across + i % Across * W) * 4, W * 4);
        }
        GroundImages.SavePng(new Texture("scout", W * Across, H * rows, sheet), Path.Combine(root, "scout.png"));
        File.WriteAllLines(Path.Combine(root, "scout.txt"), chosen.Select((c, i) => string.Create(CultureInfo.InvariantCulture, $"{i} {c.Eye.X} {c.Eye.Y} {c.Eye.Z} {c.Look.X} {c.Look.Y} {c.Look.Z}")));
    }
}
