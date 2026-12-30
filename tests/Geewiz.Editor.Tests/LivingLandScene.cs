using System.Globalization;
using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;
using Geewiz.Editor.Host.Graphics;
using Geewiz.Vulkan;

namespace Geewiz.Editor.Tests;

/// <summary>
/// Living Land as a player would see it, for judging by eye and by the clock. Only runs with GEEWIZ_LIVING_LAND=folder: makes a land there the first time (a project that opens in the
/// editor), then writes a still of each view and the graphics card's time for it. GEEWIZ_LIVING_LAND_VIEWS=river,wood picks views; GEEWIZ_LIVING_LAND_START=Hills picks the land.
/// Each view is a few dozen frames, so a run is short.
/// </summary>
[Collection("Prefabs")]
public class LivingLandScene
{
    const int Wide = 1920, High = 1080, Settle = 40, Timed = 24;

    [Fact]
    public void Stills()
    {
        if (Environment.GetEnvironmentVariable("GEEWIZ_LIVING_LAND") is not { Length: > 0 } root) return;
        root = Path.GetFullPath(root);
        var file = Path.Combine(root, "Assets/Scenes/Living Land.scene");
        var (textures, models, shaders) = (Textures.ProjectRoot, Models.ProjectRoot, Shaders.ProjectRoot);
        try
        {
            Textures.ProjectRoot = Models.ProjectRoot = Shaders.ProjectRoot = root;
            if (!File.Exists(file)) Make(root, file);
            Shoot(root, SceneFile.Load(file));
        }
        finally { (Textures.ProjectRoot, Models.ProjectRoot, Shaders.ProjectRoot) = (textures, models, shaders); }
    }

    static void Make(string root, string file)
    {
        Directory.CreateDirectory(Path.Combine(root, "Assets/Scenes"));
        Directory.CreateDirectory(Path.Combine(root, "ProjectSettings"));
        File.WriteAllText(Path.Combine(root, "project.json"), """{"format":1,"name":"Living Land","id":"5e0d8a5a0ba64cf0a4a3b1a4c8a5d7f1"}""");
        File.WriteAllText(Path.Combine(root, "ProjectSettings/Build.json"), """{"startScene":"Assets/Scenes/Living Land.scene"}""");
        var editor = new EditorContext();
        new Host.Extensions.ExtensionHost(editor).LoadBuiltin(typeof(SceneViewPanel).Assembly, "Standard");
        foreach (var e in editor.Scenes.Active.All().Where(e => e.Get<MeshRenderer>() is not null).ToList()) editor.Scenes.Delete([e]);
        var terrain = editor.Scenes.CreateEntity("Land", setup: e => e.Add(new Terrain { Resolution = 129, Size = new Vector3(2000, 700, 2000) })).Get<Terrain>()!;
        var state = LivingLandInspector.StateOf(terrain);
        var start = Enum.TryParse<LivingLandStart>(Environment.GetEnvironmentVariable("GEEWIZ_LIVING_LAND_START"), true, out var s) ? s : LivingLandStart.Ranges;
        state.Settings = LivingLandSettings.For(start);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        LivingLandInspector.Start(terrain, state, root);
        while (state.Job is { IsDone: false }) Thread.Sleep(50);
        LivingLandInspector.Collect(terrain, state);
        Assert.True(state.Result is not null, state.Report);
        var made = clock.Elapsed.TotalSeconds;
        LivingLandInspector.Apply(editor, terrain, state);
        LivingLandDressing.Light(editor);
        SceneFile.Save(editor.Scenes.Active, file);

        // Places worth standing in, found from the land itself.
        var land = state.Result!;
        var site = new LivingLandSite(land, state.Settings.Seed, false);
        var views = new List<string>();
        void View(string name, Vector3 eye, Vector3 look) =>
            views.Add(string.Join(' ', new[] { name }.Concat(new[] { eye.X, eye.Y, eye.Z, look.X, look.Y, look.Z }.Select(v => v.ToString("R", CultureInfo.InvariantCulture)))));
        float Ground(float x, float z) => terrain.HeightAtLocal(x, z);
        var half = land.Map.Size.X / 2;
        if (land.Rivers.Count > 0)
        {
            var river = land.Rivers.Where(r => !r.Oxbow).MaxBy(r => r.Widths.Max() * MathF.Sqrt(r.Points.Count))!;
            foreach (var (name, share, side, back) in new[] { ("river", .6f, 1f, 12), ("bank", .75f, -1f, 6) })
            {
                var k = Math.Clamp((int)(river.Points.Count * share), back + 1, river.Points.Count - back - 2);
                Vector3 at = river.Points[k], on = river.Points[k - back];
                var along = Vector3.Normalize((on - at) with { Y = 0 });
                var p = at + new Vector3(-along.Z, 0, along.X) * side * (river.Widths[k] * .5f + 1.5f);
                View(name, new(p.X, MathF.Max(Ground(p.X, p.Z), at.Y) + 1.65f, p.Z), on + new Vector3(0, .8f, 0));
            }
        }
        if (land.Water is { } map)
        {
            // From above: the ground shaded, its water by depth, white where it is quick, and the sea.
            var side = map.Side;
            var pixels = new byte[side * side * 4];
            for (var i = 0; i < side * side; i++)
            {
                var (x, z) = (Math.Clamp(i % side, 1, side - 2), Math.Clamp(i / side, 1, side - 2));
                var c = z * side + x;
                var light = Math.Clamp(.62f + (map.Ground[c + 1] - map.Ground[c - 1] + map.Ground[c + side] - map.Ground[c - side]) / map.Cell * .22f, .1f, 1);
                var speed = MathF.Sqrt(map.East[i] * map.East[i] + map.South[i] * map.South[i]);
                var colour = map.Marine[i] ? new Vector3(.1f, .25f + .3f * map.Fresh[i], .5f) : map.Depth[i] > .02f ? Vector3.Lerp(new(.35f, .75f, 1), new(0, .1f, .6f), Math.Clamp(map.Depth[i] / 2, 0, 1)) + new Vector3(speed * .25f) : new Vector3(.75f, .7f, .55f) * light;
                (pixels[i * 4], pixels[i * 4 + 1], pixels[i * 4 + 2], pixels[i * 4 + 3]) = ((byte)Math.Clamp(colour.X * 255, 0, 255), (byte)Math.Clamp(colour.Y * 255, 0, 255), (byte)Math.Clamp(colour.Z * 255, 0, 255), 255);
            }
            GroundImages.SavePng(new Texture("map", side, side, pixels), Path.Combine(root, "map.png"));
        }
        // The widest stretch of marsh: from its edge at eye height, and from above.
        {
            const int n = LivingLandSite.Fine, step = 16;
            // (How much there is, and how much of it lies inland, along the rivers rather than at their mouths.)
            var hectares = land.Map.Size.X / n * land.Map.Size.X / n / 1e4f;
            var inland = Enumerable.Range(0, n * n).Where(i => site.Edge[i] > 0 && site.Level[i] > land.SeaLevel + 1).ToList();
            File.WriteAllText(Path.Combine(root, "marsh.txt"), $"{site.Marsh.Sum() * hectares:0.0} ha of marsh, {inland.Sum(i => site.Marsh[i]) * hectares:0.0} inland; inland within 12 m of water {inland.Count(i => site.Edge[i] < 12) * hectares:0.0} ha, low {inland.Count(i => site.Edge[i] < 12 && site.Height((i % n + .5f) * land.Map.Size.X / n - half, (i / n + .5f) * land.Map.Size.X / n - half) - site.Level[i] < 1.2f) * hectares:0.0} ha");
            foreach (var ashore in new[] { false, true })
            {
            var (best, at) = (0f, 0);
            for (var z = step; z < n - step; z += 4)
                for (var x = step; x < n - step; x += 4)
                {
                    if (ashore && site.Level[z * n + x] < land.SeaLevel + 1) continue;
                    var sum = 0f;
                    for (var dz = -step; dz <= step; dz += 4) for (var dx = -step; dx <= step; dx += 4) sum += site.Marsh[(z + dz) * n + x + dx];
                    if (sum > best) (best, at) = (sum, z * n + x);
                }
            var cell = land.Map.Size.X / n;
            var middle = new Vector3(at % n * cell - half, 0, at / n * cell - half);
            middle.Y = Ground(middle.X, middle.Z);
            var k = 0;
            foreach (var off in new Vector2[] { new(17, 12), new(-16, 14), new(-12, -17) })
                View((ashore ? "inland" : "marsh") + ++k, new(middle.X + off.X, MathF.Max(Ground(middle.X + off.X, middle.Z + off.Y), middle.Y) + 1.8f, middle.Z + off.Y), middle + new Vector3(0, .9f, 0));
            View(ashore ? "inlandair" : "marshair", middle + new Vector3(55, 42, 55), middle);
            }
        }
        // Where the biggest river that reaches the sea does so: from the bank, looking out, and from the air. And the biggest lake.
        if (land.Water is { } water)
        {
            var mouths = land.Rivers.Where(r => land.SeaLevel > 0 && r.Points[^1].Y < land.SeaLevel + .6f && r.Points.Count > 30).ToList();
            if (mouths.MaxBy(r => r.Widths.Max()) is { } last)
            {
                Vector3 end = last.Points[^1], back = last.Points[^25];
                var along = Vector3.Normalize((end - back) with { Y = 0 });
                var side = new Vector3(-along.Z, 0, along.X);
                var stand = back + side * (last.Widths[^25] * .5f + 3);
                View("mouth", new(stand.X, MathF.Max(Ground(stand.X, stand.Z), land.SeaLevel) + 2.2f, stand.Z), end + along * 12);
                View("estuary", end - along * 70 + new Vector3(0, 55, 0), end + along * 15);
                View("fromsea", end + along * 45 + new Vector3(0, 6, 0), end - along * 30);
            }
            var deepest = Enumerable.Range(0, water.Depth.Length).Where(i => !water.Marine[i]).MaxBy(i => water.Depth[i]);
            var lake = new Vector3(deepest % water.Side * water.Cell - half, water.Level(deepest), deepest / water.Side * water.Cell - half);
            View("lake", lake + new Vector3(45, 30, 45), lake);
            var wide = land.Rivers.MaxBy(r => r.Widths.Max() * r.Points.Count)!;
            var middle = wide.Points[wide.Points.Count / 2];
            View("course", middle + new Vector3(60, 90, 60), middle);
        }
        // The thickest wood on ground one could stand on, and the same wood from outside it.
        var cells = land.Trees.Where(t => MathF.Max(MathF.Abs(t.X), MathF.Abs(t.Z)) < half * .8f && site.Slope(t.X, t.Z) < 18)
            .GroupBy(t => ((int)MathF.Floor(t.X / 60), (int)MathF.Floor(t.Z / 60))).OrderByDescending(g => g.Count()).ToList();
        if (cells.Count > 0)
        {
            var (cx, cz) = (cells[0].Average(t => t.X), cells[0].Average(t => t.Z));
            View("wood", new(cx, Ground(cx, cz) + 1.65f, cz), new(cx + 20, Ground(cx + 20, cz + 14) + 1.2f, cz + 14));
            var best = Enumerable.Range(0, 24).Select(i => (X: cx + 260 * MathF.Cos(i * MathF.Tau / 24), Z: cz + 260 * MathF.Sin(i * MathF.Tau / 24)))
                .Where(p => MathF.Max(MathF.Abs(p.X), MathF.Abs(p.Z)) < half * .95f).MaxBy(p => Ground(p.X, p.Z));
            View("canopy", new(best.X, Ground(best.X, best.Z) + 22, best.Z), new(cx, Ground(cx, cz) + 5, cz));
        }
        // An open meadow, and a high place looking over the middle of the land.
        var random = new Random(5);
        var places = Enumerable.Range(0, 4000).Select(_ => (X: (random.NextSingle() - .5f) * half * 1.7f, Z: (random.NextSingle() - .5f) * half * 1.7f)).ToList();
        var open = places.Where(p => site.Slope(p.X, p.Z) < 14 && site.Soil(p.X, p.Z) > .3f && site.Deep(p.X, p.Z) < .01f)
            .OrderBy(p => land.Trees.Count(t => MathF.Abs(t.X - p.X) < 18 && MathF.Abs(t.Z - p.Z) < 18)).FirstOrDefault();
        View("meadow", new(open.X, Ground(open.X, open.Z) + 1.65f, open.Z), new(open.X * .6f, Ground(open.X * .6f, open.Z * .6f) + 4, open.Z * .6f));
        var high = places.MaxBy(p => Ground(p.X, p.Z));
        View("overlook", new(high.X, Ground(high.X, high.Z) + 6, high.Z), new(0, Ground(0, 0), 0));
        var cliff = places.OrderByDescending(p => site.Slope(p.X, p.Z)).First();
        var foot = Enumerable.Range(0, 24).Select(i => (X: cliff.X + 45 * MathF.Cos(i * MathF.Tau / 24), Z: cliff.Z + 45 * MathF.Sin(i * MathF.Tau / 24))).MinBy(p => Ground(p.X, p.Z));
        View("cliff", new(foot.X, Ground(foot.X, foot.Z) + 1.65f, foot.Z), new(cliff.X, Ground(cliff.X, cliff.Z), cliff.Z));
        // Where most has fallen, from the open side of it; and the biggest crag, from below.
        void Below(string name, Vector2 at, float far)
        {
            var from = Enumerable.Range(0, 24).Select(i => at + far * new Vector2(MathF.Cos(i * MathF.Tau / 24), MathF.Sin(i * MathF.Tau / 24))).MinBy(p => Ground(p.X, p.Y));
            View(name, new(from.X, Ground(from.X, from.Y) + 5, from.Y), new(at.X, Ground(at.X, at.Y) + 1.5f, at.Y));
        }
        var inside = land.Rocks.Where(r => MathF.Max(MathF.Abs(r.X), MathF.Abs(r.Z)) < half * .85f).ToList();
        if (inside.Where(r => r.Travelled > 0).GroupBy(r => ((int)MathF.Floor(r.X / 30), (int)MathF.Floor(r.Z / 30))).MaxBy(g => g.Sum(r => r.Size)) is { } heap) Below("fallen", new(heap.Average(r => r.X), heap.Average(r => r.Z)), 38);
        if (inside.Where(r => r.Kind == RockKind.Outcrop).OrderByDescending(r => r.Size).Skip(20).Select(r => (LivingRock?)r).FirstOrDefault() is { } crag) Below("crag", new(crag.X, crag.Z), 26);
        File.WriteAllLines(Path.Combine(root, "views.txt"), views);
        File.WriteAllText(Path.Combine(root, "made.txt"), $"Water in {land.Water?.Inflow:0.00} out {land.Water?.Outflow:0.00} m³/s, {land.Water?.Side} points of {land.Water?.Cell:0.00} m. Simulated and dressed in {made:0.0} s, applied in {clock.Elapsed.TotalSeconds - made:0.0} s. {state.Report}\n"
            + string.Join("\n", editor.Scenes.Active.All().Select(e => (e.Name, e.Get<PaintedInstances>()?.Items.Count)).Where(e => e.Count is not null).Select(e => $"{e.Name}: {e.Count:N0}")));
    }

    static void Shoot(string root, Scene scene)
    {
        using var gpu = TestVulkan.Device(out var why);
        Assert.True(gpu is not null, why);
        using var renderer = new VkSceneRenderer(gpu!);
        using var target = renderer.CreateTarget(Wide, High);
        var log = Path.Combine(root, "timings.txt");
        File.WriteAllText(log, $"{gpu!.DeviceName}, {Wide}x{High}\n");
        var only = Environment.GetEnvironmentVariable("GEEWIZ_LIVING_LAND_VIEWS")?.Split(',', StringSplitOptions.RemoveEmptyEntries);
        foreach (var line in File.ReadAllLines(Path.Combine(root, "views.txt")))
        {
            var name = line.Split(' ')[0];
            if (only is { Length: > 0 } && !only.Contains(name)) continue;
            var v = line.Split(' ').Skip(1).Select(t => float.Parse(t, CultureInfo.InvariantCulture)).ToArray();
            Vector3 eye = new(v[0], v[1], v[2]), look = new(v[3], v[4], v[5]);
            foreach (var g in scene.Active<Grass>()) g.Warm(eye);
            foreach (var c in scene.Active<GroundCover>()) c.Warm(eye);
            var view = SceneView.From(eye, Matrix4x4.CreateLookAt(Vector3.Zero, look - eye, Vector3.UnitY), Matrix4x4.CreatePerspectiveFieldOfView(1.05f, (float)Wide / High, .08f, 40000),
                new(.48f, .66f, .87f, 1), antialiasing: Antialiasing.TAA);
            var (temporal, clouds, screen, reflections, motion, objects) = (new TemporalHistory(), new CloudFrameState(), new ScreenLightState(), new ReflectionState(), new MotionState(), new ObjectMotion());
            var gpuTimes = new Dictionary<string, List<double>>();

            // What moves can't be judged from a still: 30 pictures a second of the water's own time, as bare RGBA for a video encoder.
            void Film(float length)
            {
                using var film = File.Create(Path.Combine(root, name + ".rgba"));
                try
                {
                    for (var frame = 0; frame < length * 30; frame++)
                    {
                        Water.ClockOverride = 100 + frame / 30f;
                        temporal.Begin();
                        using var scratch = new VulkanContext.InstanceScratch();
                        var context = new VulkanContext(Wide, High, renderer, clouds, temporal, screen, reflections, motion, objects) { Scratch = scratch };
                        SceneRenderer.Render(context, scene, view with { ShaderTime = 3 + frame / 30f });
                        renderer.Draw(target, context.Frame());
                        film.Write(renderer.ReadBack(target));
                    }
                }
                finally { Water.ClockOverride = null; }
            }

            var cpu = new List<double>();
            for (var frame = 0; frame < Settle + Timed; frame++)
            {
                if (frame == Settle) renderer.GpuTimed = (pass, ms) => { if (!gpuTimes.TryGetValue(pass, out var l)) gpuTimes[pass] = l = []; l.Add(ms); };
                var clock = System.Diagnostics.Stopwatch.StartNew();
                Profiler.BeginFrame(1 / 60.0);
                temporal.Begin();
                using var scratch = new VulkanContext.InstanceScratch();
                var context = new VulkanContext(Wide, High, renderer, clouds, temporal, screen, reflections, motion, objects) { Scratch = scratch };
                SceneRenderer.Render(context, scene, view with { ShaderTime = frame / 60f });
                var built = context.Frame();
                renderer.Draw(target, built);
                Profiler.EndFrame();
                if (frame >= Settle) cpu.Add(clock.Elapsed.TotalMilliseconds);
            }
            renderer.GpuTimed = null;
            if (Environment.GetEnvironmentVariable("GEEWIZ_LIVING_LAND_FILM") is { Length: > 0 } seconds) Film(float.Parse(seconds, CultureInfo.InvariantCulture));
            var pixels = renderer.ReadBack(target);
            GroundImages.SavePng(new Texture(name, Wide, High, pixels), Path.Combine(root, name + ".png"));
            static double Middle(List<double> l) => l.Order().ElementAt(l.Count / 2);
            File.AppendAllText(log, $"{name}: loop {Middle(cpu):0.0} ms; GPU " + string.Join(", ", gpuTimes.Select(p => $"{p.Key} {Middle(p.Value):0.00}")) + $"; video memory {gpu.MemoryStats.UsedBytes / 1e6:0} MB\n");
            var worked = Profiler.Frames.TakeLast(Timed).SelectMany(f => f.Flat()).GroupBy(t => t.Name).Select(g => (g.Key, Ms: g.Sum(t => t.SelfMs) / Timed)).OrderByDescending(t => t.Ms);
            File.AppendAllText(log, "    CPU: " + string.Join(", ", worked.Take(9).Select(t => $"{t.Key} {t.Ms:0.0}")) + "\n");
        }
    }
}
