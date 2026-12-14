using System.Diagnostics;
using System.Numerics;
using Geewiz.Editor.Builtins;
using Xunit.Abstractions;

namespace Geewiz.Editor.Tests;

/// <summary>
/// Stress tests that time the engine on big scenes (a road network with thousands of props, many floating bodies, tens of thousands of entities). They only run when
/// GEEWIZ_PERF=1 is set (and are best run in Release), and print what they measured. See docs/performance.md.
/// </summary>
public class PerfBenchmarks(ITestOutputHelper output)
{
    static bool Enabled => Environment.GetEnvironmentVariable("GEEWIZ_PERF") == "1";

    static Entity Add(Scene scene, string name, Vector3 position, Entity? parent = null, params Component[] components)
    {
        var entity = new Entity { Name = name };
        entity.Transform.Position = position;
        foreach (var c in components) entity.Add(c);
        scene.Attach(entity, parent);
        return entity;
    }

    double Time(string name, Action action, int iterations = 10, int warmups = 1)
    {
        for (var i = 0; i < warmups; i++) action();
        GC.Collect();
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        var watch = Stopwatch.StartNew();
        for (var i = 0; i < iterations; i++) action();
        watch.Stop();
        allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
        var ms = watch.Elapsed.TotalMilliseconds / iterations;
        output.WriteLine($"{name,-58} {ms,10:0.000} ms   {allocated / iterations / 1024.0,10:0.0} KB/call");
        return ms;
    }

    /// <summary>Renders one frame under the profiler and prints where the time and allocation went (the scopes of the scene renderer).</summary>
    void Breakdown(string name, Scene scene, SceneView view)
    {
        SceneRenderer.Render(new RecordingContext(), scene, view);                                // warm up
        GC.Collect();
        Profiler.Enabled = true; Profiler.Recording = true;
        Profiler.BeginFrame(0);
        SceneRenderer.Render(new RecordingContext(), scene, view);
        Profiler.EndFrame();
        var frame = Profiler.Latest!;
        output.WriteLine($"{name}: {frame.CpuMs:0.0} ms, {frame.AllocBytes / 1024.0 / 1024:0.0} MB allocated");
        void Walk(ProfilerNode node, int depth)
        {
            if (depth > 0 && (node.TotalMs >= 0.2 || node.AllocBytes > 256 * 1024))
                output.WriteLine($"   {new string(' ', depth * 2)}{node.Name,-30} {node.TotalMs,8:0.00} ms (self {node.SelfMs:0.00})  {node.AllocBytes / 1024.0 / 1024,7:0.00} MB");
            foreach (var child in node.Children) Walk(child, depth + 1);
        }
        Walk(frame.Tree(), 0);
    }

    static Matrix4x4 Camera(Vector3 eye, Vector3 target) => Matrix4x4.CreateLookAt(eye, target, Vector3.UnitY) * Matrix4x4.CreatePerspectiveFieldOfView(1.0f, 1.6f, 0.1f, 600);

    static Terrain Land(Scene scene, int resolution, float size)
    {
        var terrain = new Terrain { Resolution = resolution, Size = new Vector3(size, 40, size) };
        for (var z = 0; z < resolution; z++)
            for (var x = 0; x < resolution; x++)
            {
                float wx = (x / (float)(resolution - 1) - 0.5f) * size, wz = (z / (float)(resolution - 1) - 0.5f) * size;
                terrain.SetHeightAtGrid(x, z, 12 + 4 * MathF.Sin(wx * 0.004f) * MathF.Cos(wz * 0.0035f) + 0.6f * MathF.Sin(wx * 0.05f + wz * 0.04f));
            }
        terrain.Refresh();
        Add(scene, "Terrain", Vector3.Zero, null, terrain);
        return terrain;
    }

    /// <summary>A grid of roads (n east-west and n north-south, each `length` metres long, split at every crossing's middle by their own ends), with junctions at the crossings and props on every road.</summary>
    Scene RoadNetwork(int n, float spacing, bool props, bool terrain)
    {
        var scene = new Scene { Name = "Roads" };
        Add(scene, "Sun", Vector3.Zero, null, new Light()).Transform.Rotation = new Vector3(-45, 30, 0);
        var size = n * spacing + 200;
        if (terrain) Land(scene, 513, size);
        var half = (n - 1) * spacing / 2;
        Road New(string name, Vector3 a, Vector3 b)
        {
            var road = new Road { Width = 7, Shoulder = 1, Detail = 1 };
            var spline = new Spline { Points = [a, (a + b) / 2, b] };
            var entity = Add(scene, name, Vector3.Zero, null, spline, road);
            if (props) entity.Add(new RoadProps { Layers = [RoadPropLayer.Preset(RoadPropKind.LampPost), RoadPropLayer.Preset(RoadPropKind.GuardRail)] });
            return road;
        }
        // Each road runs from one crossing to the next (so every crossing has four road ends: a junction).
        for (var i = 0; i < n; i++)
            for (var j = 0; j < n; j++)
            {
                var p = new Vector3(-half + i * spacing, 0, -half + j * spacing);
                if (i + 1 < n) New($"EW {i},{j}", p, p + new Vector3(spacing, 0, 0));
                if (j + 1 < n) New($"NS {i},{j}", p, p + new Vector3(0, 0, spacing));
                if (i > 0 && j > 0) Add(scene, $"J {i},{j}", p, null, new RoadJunction { Reach = 6 });
            }
        return scene;
    }

    // ---------------------------------------------------------------- entities

    [Fact]
    public void ManyEntities_TheSceneWalkAndTheRender()
    {
        if (!Enabled) return;
        foreach (var count in new[] { 2_000, 10_000, 40_000 })
        {
            var scene = new Scene { Name = "Many" };
            Add(scene, "Sun", Vector3.Zero, null, new Light()).Transform.Rotation = new Vector3(-45, 30, 0);
            var side = (int)MathF.Ceiling(MathF.Sqrt(count));
            for (var i = 0; i < count; i++) Add(scene, "Cube", new Vector3(i % side * 3f, 0.5f, i / side * 3f), null, new MeshRenderer { Shape = PrimitiveShape.Cube });
            output.WriteLine($"--- {count:N0} cubes");
            Time("scene.All().Count()", () => scene.All().Count(), 20);
            Time("scene.All().Count(e => e.Get<MeshRenderer>() is not null)", () => scene.All().Count(e => e.Get<MeshRenderer>() is not null), 20);
            var eye = new Vector3(side * 1.5f, 40, -20);
            var view = new SceneView(Camera(eye, new Vector3(side * 1.5f, 0, side * 1.5f)), new Vector4(0, 0, 0, 1));
            Time("SceneRenderer.Render (recording context)", () => SceneRenderer.Render(new RecordingContext(), scene, view), 5);
            Breakdown("a frame", scene, view);
        }
    }

    [Fact]
    public void Nesting_DeepHierarchies_AndTheSceneWalk()
    {
        if (!Enabled) return;
        var scene = new Scene { Name = "Deep" };
        Entity? parent = null;
        for (var i = 0; i < 200; i++) parent = Add(scene, "Level " + i, Vector3.Zero, parent);
        for (var i = 0; i < 2000; i++) Add(scene, "Leaf", Vector3.Zero, parent, new MeshRenderer());
        output.WriteLine("--- 200 levels deep with 2,000 leaves at the bottom");
        Time("scene.All().Count()", () => scene.All().Count(), 20);
    }

    // ---------------------------------------------------------------- roads

    [Fact]
    public void RoadNetwork_BuildAndFrame()
    {
        if (!Enabled) return;
        var watch = Stopwatch.StartNew();
        var scene = RoadNetwork(n: 6, spacing: 400, props: true, terrain: true);
        output.WriteLine($"--- 6x6 road grid, 400 m apart (about {2 * 5 * 6 * 400 / 1000.0:0.0} km of road), 25 junctions, lamps and rails on every road");
        output.WriteLine($"scene built in {watch.ElapsedMilliseconds} ms ({scene.All().Count():N0} entities)");

        watch.Restart();
        var roads = scene.All().Select(e => e.Get<Road>()).OfType<Road>().ToList();
        var rows = roads.Sum(r => r.RowCount);
        output.WriteLine($"first build of every road: {watch.ElapsedMilliseconds} ms ({roads.Count} roads, {rows:N0} rows, {roads.Sum(r => r.Triangles):N0} triangles)");
        watch.Restart();
        var props = scene.All().Select(e => e.Get<RoadProps>()).OfType<RoadProps>().ToList();
        var total = props.Sum(p => p.Total);
        output.WriteLine($"first build of every road's props: {watch.ElapsedMilliseconds} ms ({total:N0} props)");
        watch.Restart();
        var junctions = scene.All().Select(e => e.Get<RoadJunction>()).OfType<RoadJunction>().ToList();
        output.WriteLine($"first build of every junction: {watch.ElapsedMilliseconds} ms ({junctions.Count(j => j.IsBuilt)} built)");

        var half = 5 * 400 / 2f;
        var eye = new Vector3(-half + 400 * 2 + 30, 25, -half + 400 * 2 + 30);
        var view = new SceneView(Camera(eye, eye + new Vector3(60, -8, 60)), new Vector4(0, 0, 0, 1));
        output.WriteLine("--- a frame, steady state (everything built)");
        Time("SceneRenderer.Render (recording context)", () => SceneRenderer.Render(new RecordingContext(), scene, view), 10);
        Time("Lighting.From(scene, camera) night-less (day)", () => Lighting.From(scene, false, eye), 20);
        Time("Underwater.At(scene, camera)", () => Underwater.At(scene, eye), 50);
        Time("WaterSurface.At(scene, point)", () => WaterSurface.At(scene, eye), 50);
        Time("Road.At(scene, point)", () => Road.At(scene, eye), 20);
        Time("RoadJunction.At(scene, point)", () => RoadJunction.At(scene, eye), 50);
        output.WriteLine("--- queries");
        var one = roads[0];
        Time("Road.Locate (one 400 m road)", () => one.Locate(eye), 2000);
        Time("RoadGraph.Build (60 roads)", () => RoadGraph.Build(scene), 10);
        var graph = RoadGraph.Build(scene);
        Time("graph.Route corner to corner", () => graph.Route(new Vector3(-half, 12, -half + 100), new Vector3(half, 12, half - 100), 10), 5);
        output.WriteLine("--- the lights (night), lamps everywhere");
        scene.Environment.Ambient = AmbientMode.Color;
        scene.Environment.AmbientIntensity = 0.05f;
        scene.All().Select(e => e.Get<Light>()).OfType<Light>().First().Intensity = 0.01f;
        Time("Lighting.From at night (collect every lamp)", () => Lighting.From(scene, false, eye), 20);
        Time("SceneRenderer.Render at night", () => SceneRenderer.Render(new RecordingContext(), scene, view), 10);
    }

    [Fact]
    public void LongProps_OneRoadWithTwentyThousandProps()
    {
        if (!Enabled) return;
        var scene = new Scene { Name = "Long" };
        var layer = RoadPropLayer.Preset(RoadPropKind.Bollard);
        layer.Spacing = 1; layer.StartMargin = 0; layer.EndMargin = 0;
        var props = new RoadProps { Layers = [layer] };
        var road = new Road { Width = 7, Shoulder = 1, Detail = 1 };
        Add(scene, "Road", Vector3.Zero, null, new Spline { Points = [Vector3.Zero, new Vector3(0, 0, -5000), new Vector3(0, 0, -10000)] }, road, props);
        output.WriteLine("--- one 10 km road with bollards every metre on both sides");
        var watch = Stopwatch.StartNew();
        _ = props.Total;
        output.WriteLine($"build: {watch.ElapsedMilliseconds} ms ({props.Total:N0} props, {road.RowCount:N0} rows)");
        Time("props rebuild after a setting changed", () => { layer.Seed++; props.Rebuild(); _ = props.Total; }, 3);
        Time("road rebuild after the width changed", () => { road.Width += 0.001f; road.Rebuild(); _ = road.Triangles; }, 3);
        var view = new SceneView(Camera(new Vector3(8, 6, -5000), new Vector3(0, 0, -5100)), new Vector4(0, 0, 0, 1));
        Time("SceneRenderer.Render", () => SceneRenderer.Render(new RecordingContext(), scene, view), 10);
        Time("Road.Locate on 10,000 rows", () => road.Locate(new Vector3(2, 0, -5000)), 500);
    }

    // ---------------------------------------------------------------- water

    [Fact]
    public void Grass_GrowingAndDrawing_ADenseMeadow()
    {
        if (!Enabled) return;
        foreach (var (density, blades) in new[] { (8f, 8), (12f, 10) })
        {
            var scene = new Scene { Name = "Meadow" };
            Add(scene, "Sun", Vector3.Zero, null, new Light()).Transform.Rotation = new Vector3(-45, 30, 0);
            var terrain = Land(scene, 257, 400);
            var grass = new Grass { Area = new Vector2(400, 400), Density = density, Blades = blades, Distance = 80, FlowerDensity = 2 };
            Add(scene, "Grass", Vector3.Zero, null, grass);
            var eye = new Vector3(0, terrain.HeightAt(Vector3.Zero) + 1.7f, 0);
            output.WriteLine($"--- {density} clumps/m2 of {blades} blades, 80 m");
            var grown = 0;
            var ms = Time("grow every chunk within 80 m", () => grown = grass.Warm(eye), 1, 0);
            output.WriteLine($"    {grown} chunks, {grass.ClumpsLoaded:N0} clumps ({ms / Math.Max(grown, 1):0.00} ms per chunk)");
            var view = new SceneView(Camera(eye, eye + new Vector3(30, -2, 30)), new Vector4(0, 0, 0, 1));
            var context = new RecordingContext();
            Time("SceneRenderer.Render (recording context)", () => SceneRenderer.Render(context, scene, view), 5);
            output.WriteLine($"    drawn {grass.DrawnLast:N0} clumps, {grass.TrianglesLast:N0} triangles (levels {string.Join("/", grass.Meshes.Select(m => m.TriangleCount))} per clump); {grass.FlowersLoaded:N0} flowers grown, {grass.FlowersDrawn:N0} drawn (levels {string.Join("/", grass.FlowerMeshes.Select(m => m.TriangleCount))})");
        }
    }

    [Fact]
    public void GroundCover_UnderAForest()
    {
        if (!Enabled) return;
        var scene = new Scene { Name = "Forest cover" };
        Add(scene, "Sun", Vector3.Zero, null, new Light()).Transform.Rotation = new Vector3(-45, 30, 0);
        var terrain = Land(scene, 257, 400);
        var painted = new PaintedInstances { Palette = [new ScatterBrush { Name = "Oaks", Tree = "Oak" }] };
        var random = new RandomStream(5);
        for (var i = 0; i < 600; i++) painted.Items.Add(new ScatterInstance(0, new Vector3(random.Range(-100, 100), 12, random.Range(-100, 100)), Quaternion.Identity, 1));
        Add(scene, "Forest", Vector3.Zero, null, painted);
        var cover = new GroundCover { Area = new Vector2(400, 400) };
        Add(scene, "Cover", Vector3.Zero, null, cover);
        var eye = new Vector3(0, terrain.HeightAt(Vector3.Zero) + 1.7f, 0);
        output.WriteLine("--- ferns and fallen leaves under 600 painted trees");
        var grown = 0;
        var ms = Time("grow every chunk within 40 m (both layers)", () => grown = cover.Warm(eye), 1, 0);
        output.WriteLine($"    {grown} chunks, {cover.Loaded:N0} pieces ({ms / Math.Max(grown, 1):0.00} ms per chunk)");
        Time("tree sites for one chunk", () => cover.TreesNear(12, 12), 20);
        var view = new SceneView(Camera(eye, eye + new Vector3(30, -2, 30)), new Vector4(0, 0, 0, 1));
        var context = new RecordingContext();
        Time("SceneRenderer.Render (recording context)", () => SceneRenderer.Render(context, scene, view), 5);
        output.WriteLine($"    drawn {cover.DrawnLast:N0} pieces, {cover.TrianglesLast:N0} triangles");
    }

    [Fact]
    public void TreeBillboards_BakeCost()
    {
        if (!Enabled) return;
        output.WriteLine("--- drawing a grown tree from three sides on the CPU");
        foreach (var name in Trees.BuiltInNames)
        {
            var definition = Trees.BuiltIn(name)!;
            var tree = TreeGenerator.Generate(definition, 5);
            var triangles = tree.Lods[0].Triangles;
            Time($"{name} ({triangles:N0} triangles)", () => TreeBillboard.Bake(tree), 5);
        }
        var grow = Trees.BuiltIn("Oak")!;
        Time("growing an Oak (all three levels, for comparison)", () => TreeGenerator.Generate(grow, 9), 5);
    }

    [Fact]
    public void FloatingBodies_ManyOnWater()
    {
        if (!Enabled) return;
        var scene = new Scene { Name = "Sea" };
        Add(scene, "Sea", Vector3.Zero, null, new Water { Infinite = true });
        for (var i = 0; i < 12; i++) Add(scene, "Lake " + i, new Vector3(i * 150, 1, 3000), null, new Water { Size = new Vector2(100, 100) });
        for (var i = 0; i < 300; i++)
        {
            var box = Add(scene, "Box " + i, new Vector3(i % 20 * 6, 0.5f, i / 20 * 6), null, new Rigidbody { Mass = 300 }, Collider.Box(new Vector3(2, 0.6f, 1.2f)));
            box.Add(new Buoyant());
        }
        output.WriteLine($"--- 300 floating bodies, 13 water bodies ({scene.All().Count()} entities)");
        Time("Vehicles.Step (buoyancy of 300 bodies, 4 points each)", () => Vehicles.Step(scene, 1f / 60), 20);
        Time("WaterSurface.At (13 waters)", () => WaterSurface.At(scene, new Vector3(5, 0, 5)), 2000);
    }

    [Fact]
    public void SpectralSea_TheFftsOfAStep_AndAskingWhereTheSurfaceIs()
    {
        if (!Enabled) return;
        foreach (var resolution in new[] { 64, 128, 256 })
        {
            var ocean = new Ocean(new WaveSettings(1.3f, 26, 0.65f, 1, 0), 1, resolution);
            var t = 0f;
            output.WriteLine($"--- spectral sea, two {resolution}x{resolution} tiles");
            Time($"Ocean.Update ({resolution}: 3 inverse FFTs a tile, foam, texture refresh)", () => ocean.Update(t += 1f / 30), 60);
            Time("Ocean.SurfaceAt (six rounds of the push, then the height and the slope)", () => ocean.SurfaceAt(t * 3, 40), 20000);
        }
        output.WriteLine("--- building one: spectrum of both tiles");
        Time("new Ocean(128)", () => new Ocean(new WaveSettings(1.3f, 26, 0.65f, 1, 0), 3, 128), 20);
    }
}
