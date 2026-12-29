using System.Diagnostics;
using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;
using Geewiz.Editor.Host.Graphics;
using Geewiz.Vulkan;

namespace Geewiz.Editor.Tests;

/// <summary>Trees that can be chopped, shot and driven down. With GEEWIZ_TREE_LOOK=folder a fall is pictured there.</summary>
[Collection("Prefabs")]
public class FellableTreesTests(Xunit.Abstractions.ITestOutputHelper output)
{
    const float Dt = 1 / 60f;

    static Entity Add(Scene scene, string name, Vector3 at, params Component[] parts)
    {
        var e = new Entity { Name = name };
        e.Transform.Position = at;
        foreach (var part in parts) e.Add(part);
        scene.Attach(e, null);
        return e;
    }

    static (Scene Scene, PaintedInstances Layer, FellableTrees Trees) Forest(params Vector3[] at)
    {
        var scene = new Scene();
        var floor = Collider.Box(new(200, 1, 200));
        floor.Center = new(0, -.5f, 0);
        Add(scene, "Floor", default, floor);
        var layer = new PaintedInstances { Palette = [new ScatterBrush { Tree = "Pine", TreeVariants = 3 }] };
        layer.Items.AddRange(at.Select(p => new ScatterInstance(0, p, Quaternion.Identity, 1)));
        var trees = new FellableTrees();
        Add(scene, "Forest", default, layer, trees);
        return (scene, layer, trees);
    }

    static void Run(ScriptRunner runner, int steps) { for (var i = 0; i < steps; i++) runner.Tick(Dt); }
    static Entity? Named(Scene scene, string part) => scene.All().FirstOrDefault(e => e.Name.Contains(part));
    static float Lean(Entity e) => float.RadiansToDegrees(MathF.Acos(Math.Clamp(Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitY, e.Transform.WorldMatrix())).Y, -1, 1)));

    [Fact]
    public void Chopping_WearsATreeDown_ThenItFallsAwayFromTheBlow_AndLeavesAStump()
    {
        var (scene, layer, trees) = Forest(new(0, 0, 0), new(30, 0, 0));
        using var runner = new ScriptRunner(scene);
        Run(runner, 5);
        var radius = Trees.Find("Pine")!.TrunkRadius;
        var needed = trees.Strength * radius * radius / (.15f * .15f);
        Assert.True(Physics.Raycast(new(-5, 1, 0), Vector3.UnitX, out var hit, 10));        // its trunk is solid
        Assert.InRange(hit.Point.X, -radius - .1f, 0);
        Assert.Null(FellableTrees.Chop(new(10, 1, 0), Vector3.UnitX, 1e6f));                // nothing there
        var first = FellableTrees.Chop(hit.Point, Vector3.UnitX, needed * .6f)!;
        Assert.InRange(first.Left, .39f, .41f);
        Assert.Null(first.Fallen);
        Assert.Equal(.4f, FellableTrees.StrengthAt(hit.Point)!.Value, .01f);
        Assert.Equal(2, layer.Items.Count);
        var second = FellableTrees.Chop(hit.Point, Vector3.UnitX, needed * .6f)!;
        Assert.Equal(0, second.Left);
        Assert.Single(layer.Items.Items);
        Assert.NotNull(second.Stump);
        Run(runner, 60 * 8);
        Assert.InRange(Lean(second.Fallen!), 65, 115);                                      // it lies down
        var top = Vector3.Transform(new(0, 5, 0), second.Fallen!.Transform.WorldMatrix());
        Assert.True(top.X > 3, $"it fell to {top}");                                          // the way it was struck
        Assert.True(second.Fallen.Transform.Position.Y > -.5f, "it lies on the ground, not under it");
        Assert.True(Physics.Raycast(new(-5, trees.StumpHeight / 2, 0), Vector3.UnitX, out var stump, 10));
        Assert.Same(second.Stump, stump.Entity);
        output.WriteLine($"fell to {top}, leaning {Lean(second.Fallen):0} degrees");
    }

    [Fact]
    public void ACar_KnocksOverATree_WhenItIsFastEnough_AndKeepsGoing()
    {
        foreach (var (speed, falls) in new[] { (2f, false), (25f, true) })
        {
            var (scene, layer, trees) = Forest(new Vector3(0, 0, 0));
            trees.BreakingMomentum = 3000;
            var body = new Rigidbody { Mass = 1200, Velocity = new(speed, 0, 0) };
            var car = Add(scene, "Car", new(-4, .8f, 0), Collider.Box(new(3, 1, 1.6f)), body);
            using var runner = new ScriptRunner(scene);
            Run(runner, 120);
            Assert.Equal(falls ? 0 : 1, layer.Items.Count);
            Assert.Equal(falls, Named(scene, "Fallen") is not null);
            if (falls) Assert.True(car.Transform.Position.X > 1, $"the car stopped at {car.Transform.Position}");
            else Assert.True(car.Transform.Position.X < 0);
        }
    }

    [Fact]
    public void Bullets_AndSingleTrees_AndClearingUp()
    {
        var scene = new Scene();
        var floor = Collider.Box(new(100, 1, 100));
        floor.Center = new(0, -.5f, 0);
        Add(scene, "Floor", default, floor);
        var tree = new Tree { StickToGround = false };
        tree.Use("Birch");
        var owner = Add(scene, "Birch", default, tree, new FellableTrees { Strength = .5f, FallenFor = 1, LeaveStump = false });
        var bullet = new Bullet { Damage = 50, Speed = 60 };
        var shot = Add(scene, "Bullet", new(0, 1.2f, 6), bullet);
        using var runner = new ScriptRunner(scene);
        Run(runner, 3);
        bullet.Fire(-Vector3.UnitZ);
        Run(runner, 20);
        Assert.False(owner.Active);
        Assert.NotNull(Named(scene, "Fallen"));
        Assert.Null(Named(scene, "Stump"));
        Run(runner, 70);
        Assert.Null(Named(scene, "Fallen"));
    }

    [Fact]
    public void WithoutTheComponent_TreesStandAsBefore()
    {
        var (scene, layer, trees) = Forest(new Vector3(0, 0, 0));
        trees.Enabled = false;
        using var runner = new ScriptRunner(scene);
        Run(runner, 5);
        Assert.False(Physics.Raycast(new(-5, 1, 0), Vector3.UnitX, out _, 10));
        Assert.Null(FellableTrees.Chop(new(0, 1, 0), Vector3.UnitX, 1e6f));
        layer.Palette[0].Collide = true;                                                     // but their trunks can be solid on their own
        Run(runner, 5);
        Assert.True(Physics.Raycast(new(-5, 1, 0), Vector3.UnitX, out _, 10));
        var back = SceneFile.Deserialize(SceneFile.Serialize(scene)).Active<FellableTrees>().ToList();
        Assert.True(back.Count == 1 && !back[0].Enabled);
    }

    [Fact]
    public void ACutTree_IsTheSameTree_InTwoPieces()
    {
        var grown = Trees.Grow(Trees.Find("Pine")!, 1000);
        var bark = grown.Lods[0].Bark;
        var above = CutTree.Clip(bark, .4f, true, [])!;
        var below = CutTree.Clip(bark, .4f, false, [])!;
        Assert.InRange(above.Bounds.Min.Y, -.001f, .001f);
        Assert.Equal(bark.Bounds.Max.Y - .4f, above.Bounds.Max.Y, .001f);
        Assert.InRange(below.Bounds.Max.Y, .399f, .401f);
        static float Area(Mesh m)
        {
            var sum = 0f;
            for (var i = 0; i < m.Indices.Count; i += 3)
                sum += Vector3.Cross(m.Positions[(int)m.Indices[i + 1]] - m.Positions[(int)m.Indices[i]], m.Positions[(int)m.Indices[i + 2]] - m.Positions[(int)m.Indices[i]]).Length() / 2;
            return sum;
        }
        Assert.Equal(Area(bark), Area(above) + Area(below), Area(bark) * .001f);
        var (top, foot) = CutTree.Cut(grown, .4f, Trees.Find("Pine")!.TrunkRadius);
        Assert.Contains(top.Meshes, m => m.Name == "Sawn");
        Assert.Contains(foot.Meshes, m => m.Name == "Sawn");
    }

    [Fact]
    public void Inspector_TurnsItOn_AndSaysWhatItMeans()
    {
        var editor = new EditorContext();
        var tree = editor.Scenes.CreateEntity("Oak", setup: e => e.Add(new Tree()));
        var gui = new FakeGui();
        gui.FlipToggles.Add("Can Be Felled");
        TreeInspector.Draw(gui, editor, tree.Get<Tree>()!, new MemberEditor());
        Assert.NotNull(tree.Get<FellableTrees>());
        gui = new FakeGui();
        FellableTreesInspector.Draw(gui, editor, tree.Get<FellableTrees>()!, new MemberEditor());
        Assert.Contains(gui.Drawn, d => d.StartsWith("1 tree can be felled"));
        editor.Undo.Undo();
        Assert.Null(tree.Get<FellableTrees>());
    }

    [Fact]
    public void FellingOneOfThousands_IsQuick()
    {
        var random = new Random(4);
        var (scene, layer, _) = Forest([.. Enumerable.Range(0, 12000).Select(_ => new Vector3(random.NextSingle() * 1500, 0, random.NextSingle() * 1500))]);
        using var runner = new ScriptRunner(scene);
        layer.InstanceLayers();
        Run(runner, 3);
        var slow = new List<(double Fell, double Step, double Draw)>();
        for (var i = 0; i < 5; i++)
        {
            var at = layer.Items.Items[i * 100].Position + new Vector3(0, 1, 0);
            var clock = Stopwatch.StartNew();
            Assert.NotNull(FellableTrees.Chop(at, Vector3.UnitX, 1e6f)!.Fallen);
            var fell = clock.Elapsed.TotalMilliseconds;
            clock.Restart();
            Run(runner, 1);
            var step = clock.Elapsed.TotalMilliseconds;
            clock.Restart();
            layer.InstanceLayers();
            slow.Add((fell, step, clock.Elapsed.TotalMilliseconds));
        }
        foreach (var s in slow) output.WriteLine($"fell {s.Fell:0.0} ms, step {s.Step:0.0} ms, layers {s.Draw:0.0} ms");
        Assert.True(slow.Min(s => s.Fell + s.Step + s.Draw) < 60);
    }

    [Fact]
    public void Pictures()
    {
        if (Environment.GetEnvironmentVariable("GEEWIZ_TREE_LOOK") is not { Length: > 0 } root) return;
        Directory.CreateDirectory(root);
        var (scene, _, _) = Forest(new(0, 0, 0), new(-7, 0, -6), new(8, 0, -9), new(-14, 0, 3));
        Add(scene, "Sun", default, new Light { Kind = LightType.Directional, Intensity = 1.3f }).Transform.Rotation = new(-45, 40, 0);
        var ground = Add(scene, "Ground", new(0, -.05f, 0), new MeshRenderer { Shape = PrimitiveShape.Cube });
        ground.Transform.Scale = new(200, .1f, 200);
        ground.Get<MeshRenderer>()!.Properties["Color"] = [.3f, .36f, .2f, 1];
        using var runner = new ScriptRunner(scene);
        Run(runner, 3);
        using var gpu = TestVulkan.Device(out var why);
        Assert.True(gpu is not null, why);
        using var renderer = new VkSceneRenderer(gpu!);
        using var target = renderer.CreateTarget(960, 540);
        void Draw(string name, Vector3 eye, Vector3 at)
        {
            var view = SceneView.From(eye, Matrix4x4.CreateLookAt(Vector3.Zero, at - eye, Vector3.UnitY), Matrix4x4.CreatePerspectiveFieldOfView(.9f, 16 / 9f, .05f, 1000), new(.5f, .65f, .85f, 1));
            var (temporal, clouds, screen, reflections, motion, objects) = (new TemporalHistory(), new CloudFrameState(), new ScreenLightState(), new ReflectionState(), new MotionState(), new ObjectMotion());
            for (var frame = 0; frame < 3; frame++)
            {
                using var scratch = new VulkanContext.InstanceScratch();
                var context = new VulkanContext(960, 540, renderer, clouds, temporal, screen, reflections, motion, objects) { Scratch = scratch };
                SceneRenderer.Render(context, scene, view);
                renderer.Draw(target, context.Frame());
            }
            GroundImages.SavePng(new Texture(name, 960, 540, renderer.ReadBack(target)), Path.Combine(root, name + ".png"));
        }
        Vector3 eye = new(4, 3, 16), at = new(2, 3, 0);
        Draw("1", eye, at);
        FellableTrees.Chop(new(0, 1, 0), Vector3.UnitX, 1e6f);
        Run(runner, 60);
        Draw("2", eye, at);
        Run(runner, 50);
        Draw("3", eye, at);
        Run(runner, 400);
        Draw("4", eye, at);
        Draw("5", new(-1.6f, 1.6f, 2.4f), new(.5f, .2f, 0));
    }
}
