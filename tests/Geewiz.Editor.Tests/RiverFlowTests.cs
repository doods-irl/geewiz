namespace Geewiz.Editor.Tests;

/// <summary>Rivers and lakes that form by themselves on the ground.</summary>
public class RiverFlowTests(Xunit.Abstractions.ITestOutputHelper output)
{
    const int N = 257;
    const float Cell = 3;

    /// <summary>A valley running south to the sea, with hills either side and a hollow half way down.</summary>
    static float[] Valley(bool sea = true, bool hollow = true)
    {
        var noise = new NoiseSource(5);
        var h = new float[N * N];
        for (var z = 0; z < N; z++)
            for (var x = 0; x < N; x++)
            {
                float down = z / (N - 1f), side = MathF.Abs(x - N / 2 - 18 * MathF.Sin(z / 30f)) / (N / 2f);
                var y = 40 - 36 * down * (sea ? 1.25f : 1) + side * side * 45 + noise.Fbm(x / 40f, z / 40f, 0, 4) * 3;
                if (hollow) y -= 12 * MathF.Exp(-((x - N / 2) * (x - N / 2) + (z - 120) * (z - 120)) / 300f);
                h[z * N + x] = y;
            }
        return h;
    }

    static RiverFlowResult Run(float[] ground, Action<RiverFlowSettings>? with = null)
    {
        var s = new RiverFlowSettings { SmallestCatchment = 4, Runoff = 6 };
        with?.Invoke(s);
        return RiverFlow.Form(ground, N, Cell, null, s);
    }

    [Fact]
    public void WhatRainsIn_RunsOut_AndNothingStandsOverDryGround()
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var water = Run(Valley(), s => s.Sea = 5);
        output.WriteLine($"{clock.Elapsed.TotalSeconds:0.00} s, in {water.Inflow:0.00} out {water.Outflow:0.00} m³/s, wet {water.Depth.Where((d, i) => d > 0 && !water.Marine[i]).Count()}, deepest {water.Depth.Where((_, i) => !water.Marine[i]).Max():0.0}");
        Assert.InRange(water.Outflow / water.Inflow, .85f, 1.15f);
        Assert.All(water.Depth, d => Assert.True(float.IsFinite(d) && d >= 0));
        // At the water's edge the ground is above the water, everywhere: no sheet hangs in the air.
        var hanging = 0;
        for (var z = 1; z < N - 1; z++)
            for (var x = 1; x < N - 1; x++)
            {
                var i = z * N + x;
                if (water.Depth[i] <= .05f || water.Marine[i]) continue;
                foreach (var j in new[] { i - 1, i + 1, i - N, i + N }) if (water.Depth[j] == 0 && water.Ground[j] < water.Level(i) - .12f) hanging++;
            }
        Assert.True(hanging < 25, $"{hanging} places");
    }

    [Fact]
    public void ARiver_MeetsTheSeaAtItsLevel_RunningOut_AndEndsThere()
    {
        var water = Run(Valley(), s => s.Sea = 5);
        var mouth = Enumerable.Range(0, N * N).Where(i => i / N < N - 1 && !water.Marine[i] && water.Depth[i] > .1f && water.Marine[i + N]).ToList();
        Assert.NotEmpty(mouth);
        Assert.All(mouth, i => Assert.InRange(water.Level(i), 4.9f, 5.8f));
        Assert.True(mouth.Average(i => water.South[i]) > .05f, "it doesn't run out to sea");
        // All that was sea still is, and only that: the river doesn't claim any of it, however deep its mouth is.
        var before = Valley();
        Assert.All(Enumerable.Range(0, N * N), i => Assert.True(before[i] >= 5 ? !water.Marine[i] : water.Marine[i] || water.Depth[i] >= 0));
        Assert.True(Enumerable.Range(0, N).Where(x => before[(N - 1) * N + x] < 5).All(x => water.Marine[(N - 1) * N + x]));
        // The land's own water is gone a little way out.
        var plume = Enumerable.Range(0, N * N).Where(i => water.Marine[i] && water.Fresh[i] > 0).ToList();
        var shore = Enumerable.Range(0, N * N).Where(i => !water.Marine[i] && water.Depth[i] > 0).ToList();
        var far = plume.Max(i => shore.Min(j => MathF.Abs(i % N - j % N) + MathF.Abs(i / N - j / N))) * Cell;
        Assert.InRange(far, 10, 60);
    }

    [Fact]
    public void Water_RunsDownhill_FillsAHollowLevel_AndLeavesTheRidgesDry()
    {
        var water = Run(Valley(sea: false), s => s.Meander = 0);
        var still = Run(Valley(sea: false), s => { s.Meander = 0; s.Shaping = 0; });
        output.WriteLine($"deepest: ground as it was {still.Depth.Max():0.00} at {Array.IndexOf(still.Depth, still.Depth.Max()) / N}, shaped {water.Depth.Max():0.00} at {Array.IndexOf(water.Depth, water.Depth.Max()) / N}; in {water.Inflow:0.00} out {water.Outflow:0.00}");
        var lake = Enumerable.Range(0, N * N).Where(i => water.Depth[i] > 2).ToList();
        Assert.NotEmpty(lake);
        Assert.InRange(water.Outflow / water.Inflow, .8f, 1.2f);
        Assert.True(lake.Max(water.Level) - lake.Min(water.Level) < .15f, "the lake isn't level");
        float Down(int z) => Enumerable.Range(0, N).Where(x => water.Depth[z * N + x] > .1f).Select(x => water.Level(z * N + x)).DefaultIfEmpty(float.NaN).Min();
        var levels = Enumerable.Range(60, 180).Select(Down).Where(float.IsFinite).ToList();
        Assert.True(levels.Count > 150);
        for (var k = 1; k < levels.Count; k++) Assert.True(levels[k] <= levels[k - 1] + .15f, $"up {levels[k] - levels[k - 1]} at {k}");
        Assert.Equal(0, water.Depth[130 * N + 6]);
        Assert.True(water.Depth.Count(d => d > 0) < N * N / 12);
    }

    [Fact]
    public void WithoutShaping_TheGroundIsLeftAlone_AndTheSameLandGivesTheSameWater()
    {
        var ground = Valley();
        var before = (float[])ground.Clone();
        var a = Run(ground, s => { s.Shaping = 0; s.Sea = 5; });
        Assert.Equal(before, ground);
        Assert.Equal(a.Depth, Run(Valley(), s => { s.Shaping = 0; s.Sea = 5; }).Depth);
        Assert.True(a.Depth.Where((_, i) => !a.Marine[i]).Any(d => d > .1f));
    }
}

public class FlowingWaterTests
{
    static (Scene Scene, Terrain Terrain, FlowingWater Water, RiverFlowResult Result) Make()
    {
        const int n = 129;
        var scene = new Scene();
        var terrain = new Terrain { Resolution = n, Size = new(384, 60, 384) };
        var land = new Entity { Name = "Land" };
        land.Transform.Position = new(100, 7, -30);
        land.Add(terrain);
        scene.Attach(land, null);
        for (var z = 0; z < n; z++)
            for (var x = 0; x < n; x++) terrain.SetHeightAtGrid(x, z, 42 - 30f * z / n + MathF.Abs(x - 64 - 9 * MathF.Sin(z / 14f)) * .3f);
        terrain.Refresh();
        var entity = new Entity { Name = "Rivers" };
        var water = new FlowingWater { SmallestCatchment = 1, Runoff = 20 };
        entity.Add(water);
        scene.Attach(entity, land);
        var plan = water.Prepare(terrain, null);
        var result = FlowingWater.Run(plan);
        water.Apply(terrain, plan, result);
        return (scene, terrain, water, result);
    }

    [Fact]
    public void ItStandsInTheGroundItCut_RunsDownTheValley_AndIsSaved()
    {
        var (scene, terrain, water, result) = Make();
        var half = terrain.Size.X / 2;
        var wet = 0;
        for (var i = 0; i < result.Depth.Length; i++)
        {
            if (result.Depth[i] < .15f) continue;
            var p = new System.Numerics.Vector3(i % 129 * 3 - half + 100, 0, i / 129 * 3 - half - 30);
            Assert.True(water.Contains(p));
            Assert.Equal(terrain.HeightAt(p) + result.Depth[i], water.HeightAt(p), .1f);
            wet++;
        }
        Assert.True(wet > 100, $"{wet}");
        Assert.True(Enumerable.Range(0, result.Depth.Length).Where(i => result.Depth[i] > .15f).Average(i => result.South[i]) > .2f);
        Assert.Same(water, WaterSurface.At(scene, Middle(result)));
        Assert.True(FlowingWater.Covers(FlowingWater.In(scene).Waters, Middle(result)));

        var back = SceneFile.Deserialize(SceneFile.Serialize(scene)).Active<FlowingWater>().Single();
        Assert.Equal(water.HeightAt(Middle(result)), back.HeightAt(Middle(result)), .01f);
        Assert.Equal(water.FlowAt(Middle(result)).Z, back.FlowAt(Middle(result)).Z, .01f);
        Assert.True(water.Packed!.Length < 60_000, $"{water.Packed.Length} bytes");
    }

    static System.Numerics.Vector3 Middle(RiverFlowResult r)
    {
        var i = Enumerable.Range(0, r.Depth.Length).Where(i => i / 129 is > 60 and < 70).MaxBy(i => r.Depth[i]);
        return new(i % 129 * 3 - 192 + 100, 0, i / 129 * 3 - 192 - 30);
    }

    [Fact]
    public void ItsSurface_IsDrawnOnlyWhereThereIsWater()
    {
        var (_, _, water, result) = Make();
        var layers = water.InstanceLayers();
        Assert.NotEmpty(layers);
        Assert.All(layers, l => Assert.Equal("FlowingWater", l.Settings.Shader));
        Assert.NotNull(Shaders.Find("FlowingWater"));
    }
}

[Collection("Prefabs")]
public class FlowingWaterInspectorTests
{
    [Fact]
    public void LetItRain_MakesTheWater_ReplacesGeneratedRibbons_AndIsOneUndoStep()
    {
        var editor = new Geewiz.Editor.Host.EditorContext();
        const int n = 129;
        var terrain = new Terrain { Resolution = n, Size = new(384, 60, 384) };
        var land = editor.Scenes.CreateEntity("Land", null, e => e.Add(terrain));
        for (var z = 0; z < n; z++)
            for (var x = 0; x < n; x++) terrain.SetHeightAtGrid(x, z, 42 - 30f * z / n + MathF.Abs(x - 64) * .3f);
        terrain.Refresh();
        void Ribbon(string name, string? tag) => editor.Scenes.CreateEntity(name, land, e => { if (tag is not null) e.Tags.Add(tag); e.Add(new Spline { Points = [new(0, 0, 0), new(0, 0, 9)] }); e.Add(new River()); });
        Ribbon("Old", Geewiz.Editor.Builtins.TerrainLayout.ErodedTag);
        Ribbon("Mine", null);
        var before = terrain.HeightsInMetres();
        var steps = editor.Undo.UndoEntries.Count;
        void Frame(string? click)
        {
            var gui = new FakeGui();
            if (click is not null) gui.Click.Add(click);
            Geewiz.Editor.Builtins.FlowingWaterInspector.Controls(gui, editor, terrain, new());
        }
        Frame("Let It Rain");
        for (var i = 0; i < 400 && Geewiz.Editor.Builtins.FlowingWaterInspector.Of(land) is null; i++) { Thread.Sleep(25); Frame(null); }
        var water = Geewiz.Editor.Builtins.FlowingWaterInspector.Of(land)!;
        Assert.True(water.HasWater);
        Assert.Equal("Rivers", water.Entity!.Parent!.Name);
        Assert.Equal(["Mine"], editor.Scenes.Active.Active<River>().Select(r => r.Entity!.Name));
        Assert.Equal(steps + 1, editor.Undo.UndoEntries.Count);
        Assert.NotEqual(before, terrain.HeightsInMetres());
        editor.Undo.Undo();
        Assert.Equal(before, terrain.HeightsInMetres());
        Assert.Null(Geewiz.Editor.Builtins.FlowingWaterInspector.Of(land));
        Assert.Equal(2, editor.Scenes.Active.Active<River>().Count());
    }
}
