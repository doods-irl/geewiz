using System.Globalization;
using System.Numerics;
using System.Text;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;
using Geewiz.Editor.Host.Graphics;
using Geewiz.Vulkan;

namespace Geewiz.Editor.Tests;

/// <summary>
/// Trees on the bench. Only runs with GEEWIZ_TREE_LAB=folder of a land that <see cref="LivingLandScene"/> made. GEEWIZ_TREE_LAB_DO=cost,sheet,walk says what to do: what each part of a wood
/// costs to draw, a sheet of every kind close to and from further off, or a walk that shows whether shadows change as one goes. Pictures and numbers go to GEEWIZ_TREE_LAB_OUT.
/// </summary>
[Collection("Prefabs")]
public class TreeLab
{
    [Fact]
    public void Bench()
    {
        if (Environment.GetEnvironmentVariable("GEEWIZ_TREE_LAB") is not { Length: > 0 } root) return;
        root = Path.GetFullPath(root);
        var into = Environment.GetEnvironmentVariable("GEEWIZ_TREE_LAB_OUT") ?? root;
        Directory.CreateDirectory(into);
        var todo = (Environment.GetEnvironmentVariable("GEEWIZ_TREE_LAB_DO") ?? "cost").Split(',');
        var (textures, models, shaders) = (Textures.ProjectRoot, Models.ProjectRoot, Shaders.ProjectRoot);
        try
        {
            Textures.ProjectRoot = Models.ProjectRoot = Shaders.ProjectRoot = root;
            using var gpu = TestVulkan.Device(out var why);
            Assert.True(gpu is not null, why);
            using var renderer = new VkSceneRenderer(gpu!);
            if (todo.Contains("cost")) Cost(renderer, root, into);
            if (todo.Contains("sheet")) Sheet(renderer, root, into);
            if (todo.Contains("walk")) Walk(renderer, root, into);
        }
        finally { (Textures.ProjectRoot, Models.ProjectRoot, Shaders.ProjectRoot) = (textures, models, shaders); }
    }

    sealed class Eye(VkSceneRenderer renderer, int wide, int high)
    {
        readonly TemporalHistory _temporal = new();
        readonly CloudFrameState _clouds = new();
        readonly ScreenLightState _screen = new();
        readonly ReflectionState _reflections = new();
        readonly MotionState _motion = new();
        readonly ObjectMotion _objects = new();
        int _frame;

        public void Draw(VkTarget target, Scene scene, Vector3 eye, Vector3 look, float fov = 1.05f)
        {
            var view = SceneView.From(eye, Matrix4x4.CreateLookAt(Vector3.Zero, look - eye, MathF.Abs(Vector3.Normalize(look - eye).Y) > .99f ? Vector3.UnitZ : Vector3.UnitY),
                Matrix4x4.CreatePerspectiveFieldOfView(fov, (float)wide / high, .08f, 40000), new(.48f, .66f, .87f, 1), antialiasing: Antialiasing.TAA);
            _temporal.Begin();
            using var scratch = new VulkanContext.InstanceScratch();
            var context = new VulkanContext(wide, high, renderer, _clouds, _temporal, _screen, _reflections, _motion, _objects) { Scratch = scratch };
            SceneRenderer.Render(context, scene, view with { ShaderTime = _frame++ / 60f });
            renderer.Draw(target, context.Frame());
        }
    }

    static void Cost(VkSceneRenderer renderer, string root, string into)
    {
        var scene = SceneFile.Load(Path.Combine(root, "Assets/Scenes/Living Land.scene"));
        var place = Environment.GetEnvironmentVariable("GEEWIZ_TREE_LAB_VIEW") ?? "wood";
        var v = File.ReadAllLines(Path.Combine(root, "views.txt")).First(l => l.StartsWith(place + " ", StringComparison.Ordinal)).Split(' ').Skip(1).Select(t => float.Parse(t, CultureInfo.InvariantCulture)).ToArray();
        Vector3 eye = new(v[0], v[1], v[2]), look = new(v[3], v[4], v[5]);
        foreach (var g in scene.Active<Grass>()) g.Warm(eye);
        foreach (var c in scene.Active<GroundCover>()) c.Warm(eye);
        var report = new StringBuilder();
        void Time(string name, int wide = 1920, int high = 1080)
        {
            using var target = renderer.CreateTarget(wide, high);
            var seen = new Eye(renderer, wide, high);
            var times = new Dictionary<string, List<double>>();
            var clock = new List<double>();
            for (var frame = 0; frame < 44; frame++)
            {
                if (frame == 14) renderer.GpuTimed = (pass, ms) => { if (!times.TryGetValue(pass, out var l)) times[pass] = l = []; l.Add(ms); };
                var watch = System.Diagnostics.Stopwatch.StartNew();
                seen.Draw(target, scene, eye, look);
                if (frame >= 14) clock.Add(watch.Elapsed.TotalMilliseconds);
            }
            renderer.GpuTimed = null;
            static double Middle(List<double> l) => l.Order().ElementAt(l.Count / 10);     // (near the fastest: whatever else is using the card only ever adds)
            report.AppendLine($"{name,-22} frame {Middle(clock),6:0.0}  " + string.Join("  ", times.Where(t => Environment.GetEnvironmentVariable("GEEWIZ_TREE_LAB_ALL") is not null || t.Key is "Scene" or "Shadows" or "Planar reflections" or "Objects").Select(t => $"{t.Key} {Middle(t.Value):0.00}")));
        }
        void Without(string name, Func<Component, bool> which)
        {
            var off = scene.All().SelectMany(e => e.Components).Where(which).Select(c => c.Entity!).Distinct().Where(e => e.Active).ToList();
            foreach (var e in off) e.Active = false;
            Time(name);
            foreach (var e in off) e.Active = true;
        }
        Time("warm up");
        Time("all of it");
        Time("all, a quarter pixels", 960, 540);
        bool Named(Component c, string name) => c is PaintedInstances && c.Entity!.Name == name;
        Without("no trees", c => Named(c, "Living Land Trees"));
        if (Environment.GetEnvironmentVariable("GEEWIZ_TREE_LAB_BRIEF") is null) {
        Without("no shrubs", c => Named(c, "Living Land Shrubs"));
        Without("no rocks or logs", c => c is PaintedInstances && c.Entity!.Name is "Living Land Rocks" or "Living Land Rubble" or "Living Land Deadwood");
        Without("no grass", c => c is Grass);
        Without("no ground cover", c => c is GroundCover);
        Without("no water", c => c is Water or FlowingWater);
        Without("nothing that grows", c => c is Grass or GroundCover or PaintedInstances);
        }
        var forest = scene.Active<PaintedInstances>().First(p => p.Entity!.Name == "Living Land Trees");
        var part = new Part { Of = forest };
        var stand = new Entity { Name = "Part of the trees" };
        stand.Add(part);
        scene.Attach(stand, null);
        forest.Enabled = false;
        foreach (var (name, shown, cast) in new[] { ("no trees at all", "", false), ("bark alone", "Bark", false), ("leaves alone", "Leaves", false), ("far cards alone", "Impostor", false), ("all, casting nothing", "Bark Leaves Impostor", false), ("bark, casting", "Bark", true), ("leaves, casting", "Leaves", true), ("far cards, casting", "Impostor", true) })
        {
            (part.Shown, part.Cast) = (shown, cast);
            Time(name);
        }
        stand.Active = false;
        forest.Enabled = true;
        Time("all of it again");
        // How much there is of each, at which level.
        foreach (var layer in scene.Active<PaintedInstances>())
        {
            var by = new long[8];
            var many = new int[8];
            foreach (var l in layer.InstanceLayers())
                for (var k = 0; k < l.Field.DrawnByLevel.Length; k++)
                {
                    many[k] += l.Field.DrawnByLevel[k];
                    by[k] += (long)l.Field.DrawnByLevel[k] * l.Field.LevelMeshes[k].TriangleCount;
                }
            report.AppendLine($"{layer.Entity!.Name,-22} " + string.Join("  ", by.Select((t, k) => many[k] > 0 ? $"level {k}: {many[k]:N0} copies, {t / 1e6:0.00} M triangles" : "").Where(t => t.Length > 0)));
        }
        File.WriteAllText(Path.Combine(into, "cost-" + place + ".txt"), report.ToString());
    }

    /// <summary>Only some of what another component draws.</summary>
    sealed class Part : Component, IInstanceLayers
    {
        public required PaintedInstances Of;
        public string Shown = "";
        public bool Cast;
        public IReadOnlyList<InstanceLayer> InstanceLayers() => [.. Of.InstanceLayers().Where(l => Shown.Contains(l.Settings.Shader, StringComparison.Ordinal)).Select(l => l with { CastShadows = Cast })];
    }

    static (Scene Scene, List<string> Kinds) Orchard(string root, float apart)
    {
        var scene = new Scene();
        scene.Environment.Sky = SkyMode.Physical;
        T Add<T>(string name, T part) where T : Component { var e = new Entity { Name = name }; e.Add(part); scene.Attach(e, null); return part; }
        var sun = Add("Sun", new Light { Kind = LightType.Directional, Intensity = 2.84f, Color = new(1, .905f, .765f, 1), Shadows = ShadowMode.Soft, ShadowStrength = .95f, ShadowResolution = ShadowResolution.VeryHigh, ShadowDistance = 420 });
        sun.Entity!.Transform.Rotation = new Vector3(-42, 150, 0);
        var floor = Add("Floor", new MeshRenderer { Shape = PrimitiveShape.Plane, Shader = "Lit" });
        floor.Entity!.Transform.Scale = new Vector3(400, 1, 400);
        floor.Properties["Color"] = [.36f, .34f, .26f, 1];
        var only = Environment.GetEnvironmentVariable("GEEWIZ_TREE_LAB_KINDS")?.Split(',');
        var kinds = Trees.ProjectTrees().Select(p => Path.GetFileNameWithoutExtension(p)).Where(k => only is null || only.Contains(k)).ToList();
        var painted = Add("Trees", new PaintedInstances());
        painted.Palette.Clear();
        foreach (var path in Trees.ProjectTrees().Where(p => kinds.Contains(Path.GetFileNameWithoutExtension(p)))) painted.Palette.Add(new ScatterBrush { Name = Path.GetFileNameWithoutExtension(path), Tree = path, TreeVariants = 1, MinScale = 1, MaxScale = 1 });
        for (var k = 0; k < kinds.Count; k++) painted.Items.AddRange([new ScatterInstance(k, new Vector3(k * apart, 0, 0), Quaternion.Identity, 1)]);
        return (scene, kinds);
    }

    static void Sheet(VkSceneRenderer renderer, string root, string into)
    {
        const int wide = 960, high = 960;
        var (scene, kinds) = Orchard(root, 60);
        using var target = renderer.CreateTarget(wide, high);
        var recipes = Trees.ProjectTrees().ToDictionary(p => Path.GetFileNameWithoutExtension(p), p => Trees.Find(p)!);
        var facts = new StringBuilder();
        for (var k = 0; k < kinds.Count; k++)
        {
            var tall = recipes[kinds[k]].Height;
            var foot = new Vector3(k * 60, 0, 0);
            var tree = Trees.Grow(recipes[kinds[k]], 1000);
            facts.AppendLine($"{kinds[k],-12} {tall,5:0.0} m  " + string.Join("  ", tree.Lods.Select(l => $"bark {l.Bark.TriangleCount:N0} leaves {l.Leaves?.TriangleCount ?? 0:N0}")));
            var far = tall * 1.35f + 1;
            var shots = new[]
            {
                (Name: "whole", Eye: foot + new Vector3(far * .5f, tall * .5f, far * .87f), Look: foot + new Vector3(0, tall * .48f, 0)),
                (Name: "close", Eye: foot + new Vector3(MathF.Min(3.2f, tall * .8f), MathF.Min(1.7f, tall * .6f), MathF.Min(4.2f, tall)), Look: foot + new Vector3(0, MathF.Min(tall * .5f, 4.6f), 0)),
            };
            foreach (var shot in shots)
            {
                var seen = new Eye(renderer, wide, high);
                for (var frame = 0; frame < 10; frame++) seen.Draw(target, scene, shot.Eye, shot.Look);
                GroundImages.SavePng(new Texture(shot.Name, wide, high, renderer.ReadBack(target)), Path.Combine(into, $"{kinds[k].Replace(' ', '-')}-{shot.Name}.png"));
            }
        }
        File.WriteAllText(Path.Combine(into, "sheet.txt"), facts.ToString());
    }

    // The same trees and their shadows from nearer and further, the view narrowed so that they are always as big in the picture: the shadows should be the same picture each time.
    static void Walk(VkSceneRenderer renderer, string root, string into)
    {
        const int wide = 960, high = 540;
        var (scene, kinds) = Orchard(root, 60);
        using var target = renderer.CreateTarget(wide, high);
        var middle = new Vector3((kinds.Count - 1) * 30f, 0, -6);
        var facts = new StringBuilder();
        // (Each kind on its own just before and just after it becomes a card, its crown filling the picture: the two should have the same colour.)
        for (var k = 0; k < kinds.Count; k++)
        {
            var recipe = Trees.Find(Trees.ProjectTrees().First(p => Path.GetFileNameWithoutExtension(p) == kinds[k]))!;
            foreach (var (name, far) in new[] { ("mesh", recipe.BillboardDistance - recipe.BillboardFade * .6f), ("card", recipe.BillboardDistance + recipe.BillboardFade * .6f) })
                foreach (var (turn, side) in new[] { ("a", new Vector3(0, .35f, 1)), ("b", new Vector3(0, .35f, -1)) })
                {
                    var seen = new Eye(renderer, 480, 480);
                    using var small = renderer.CreateTarget(480, 480);
                    var look = new Vector3(k * 60, recipe.Height * .62f, 0);
                    for (var frame = 0; frame < 10; frame++) seen.Draw(small, scene, look + Vector3.Normalize(side) * far, look, 2 * MathF.Atan(recipe.Height * .5f / far));
                    GroundImages.SavePng(new Texture("pair", 480, 480, renderer.ReadBack(small)), Path.Combine(into, $"pair-{kinds[k].Replace(' ', '-')}-{turn}-{name}.png"));
                }
        }
        foreach (var far in new[] { 25f, 50, 75, 110, 160, 230, 320, 400 })
        {
            var seen = new Eye(renderer, wide, high);
            var eye = middle + Vector3.Normalize(new Vector3(0, .8f, 1)) * far;
            for (var frame = 0; frame < 12; frame++) seen.Draw(target, scene, eye, middle, 2 * MathF.Atan(13 / far));
            var pixels = renderer.ReadBack(target);
            GroundImages.SavePng(new Texture("walk", wide, high, pixels), Path.Combine(into, $"walk-{far:000}.png"));
        }
    }
}
