using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;

namespace Geewiz.Editor.Tests;

/// <summary>Living Land: rock, water, soil, wind and plants simulated together, and the Inspector section that runs it.</summary>
[Collection("Prefabs")]
public class LivingLandTests
{
    static LivingLandSettings Small(LivingLandStart start, int seed = 3)
    {
        var s = LivingLandSettings.For(start, seed);
        (s.Resolution, s.Rounds, s.Width) = (129, 40, 1200);
        return s;
    }

    [Theory]
    [InlineData(LivingLandStart.Ranges)]
    [InlineData(LivingLandStart.Hills)]
    [InlineData(LivingLandStart.Island)]
    [InlineData(LivingLandStart.Drylands)]
    public void EveryStart_GivesFiniteLand_AndLosesNoGround(LivingLandStart start)
    {
        var land = LivingLand.Run(Small(start));
        Assert.All(Enum.GetValues<TerrainMask>(), m => Assert.All(land.Map.Mask(m).Data, v => Assert.True(float.IsFinite(v), m.ToString())));
        Assert.True(land.Map.Height.Data.Max() > .5f);
        // Everything cut is laid down again or leaves the map.
        Assert.InRange(land.Balance.Error, -1e-3, 1e-3);
        Assert.True(land.Balance.Exported > 0);
        Assert.NotEmpty(land.Rivers);
    }

    /// <summary>Enough drops to meet the rare ones: on the line between two points, rounding once carried a drop two points in a step, off the end of its recorded path.</summary>
    [Fact]
    public void AFinerGrid_KeepsEveryDropOnItsPath()
    {
        foreach (var seed in new[] { 1, 2 })
        {
            var s = LivingLandSettings.For(LivingLandStart.Ranges, seed);
            (s.Resolution, s.Rounds) = (257, 60);
            Assert.InRange(LivingLand.Run(s).Balance.Error, -1e-3, 1e-3);
        }
    }

    [Fact]
    public void SameSettings_SameLand_WhateverTheCores()
    {
        var a = LivingLand.Run(Small(LivingLandStart.Hills));
        var b = LivingLand.Run(Small(LivingLandStart.Hills));
        Assert.Equal(a.Map.Height.Data, b.Map.Height.Data);
        Assert.Equal(a.Trees, b.Trees);
        for (var k = 0; k < 3; k++) Assert.Equal(a.Discharge, LivingLand.Run(Small(LivingLandStart.Hills)).Discharge);
        var other = LivingLand.Run(Small(LivingLandStart.Hills, 4));
        Assert.NotEqual(a.Map.Height.Data, other.Map.Height.Data);
    }

    [Fact]
    public void Rivers_RunDownhill_AndGrow()
    {
        var land = LivingLand.Run(Small(LivingLandStart.Ranges));
        foreach (var river in land.Rivers)
        {
            for (var i = 1; i < river.Points.Count; i++) Assert.True(river.Points[i].Y <= river.Points[i - 1].Y + 1e-3f);
            Assert.True(river.Widths[^1] >= river.Widths[0]);
        }
    }

    [Fact]
    public void Columns_AddUpToTheGroundReported()
    {
        var land = LivingLand.Run(Small(LivingLandStart.Hills));
        var n = land.Map.Resolution;
        for (var z = 4; z < n; z += 20)
            for (var x = 4; x < n; x += 20)
            {
                var column = land.ColumnAt(x, z);
                var totals = new float[4];
                foreach (var layer in column) totals[(int)layer.Kind] += layer.Thickness;
                for (var k = 0; k < 4; k++) Assert.Equal(land.Ground[(z * n + x) * 4 + k], totals[k], 3);
            }
        Assert.Contains(Enumerable.Range(0, n * n), i => land.ColumnAt(i % n, i / n).Length >= 3);
    }

    [Fact]
    public void Roots_HoldTheSoil()
    {
        var green = Small(LivingLandStart.Hills);
        var bare = Small(LivingLandStart.Hills);
        bare.Plants = false;
        var (a, b) = (LivingLand.Run(green), LivingLand.Run(bare));
        Assert.True(a.Balance.Exported < b.Balance.Exported, $"{a.Balance.Exported} with plants, {b.Balance.Exported} without");
        Assert.Empty(b.Trees);
        Assert.NotEmpty(a.Trees);
    }

    [Fact]
    public void Trees_StandOnDryLand_AndClimatePicksThem()
    {
        var cold = Small(LivingLandStart.Hills);
        cold.Temperature = 4;
        var warm = Small(LivingLandStart.Hills);
        warm.Temperature = 14;
        int Kind(LivingLandResult r, string name) => r.Trees.Count(t => LivingLand.Species[t.Species].Name == name);
        var (a, b) = (LivingLand.Run(cold), LivingLand.Run(warm));
        Assert.True(Kind(a, "Pine") > Kind(a, "Oak"));
        Assert.True(Kind(b, "Oak") > Kind(b, "Pine"));
        var island = LivingLand.Run(Small(LivingLandStart.Island));
        var n = island.Map.Resolution;
        Assert.All(island.Trees, t => Assert.True(island.Map.Height.Sample((t.X / 1200 + .5f) * (n - 1), (t.Z / 1200 + .5f) * (n - 1)) * island.Map.Size.Y > island.SeaLevel - .5f));
    }

    [Fact]
    public void ThisTerrain_CarriesOnFromTheGroundGiven()
    {
        var first = LivingLand.Run(Small(LivingLandStart.Hills));
        var s = Small(LivingLandStart.ThisTerrain);
        s.Heights = [.. first.Map.Height.Data.Select(h => h * first.Map.Size.Y)];
        (s.Rounds, s.Years) = (4, 500);
        var land = LivingLand.Run(s);
        var moved = land.Map.Height.Data.Select((h, i) => MathF.Abs(h * land.Map.Size.Y - s.Heights[i])).Average();
        Assert.InRange(moved, 1e-4f, 4);
    }

    [Fact]
    public void Cancel_Stops()
    {
        using var stop = new CancellationTokenSource();
        Assert.Throws<OperationCanceledException>(() => LivingLand.Run(Small(LivingLandStart.Hills), (p, _) => { if (p > .3f) stop.Cancel(); }, stop.Token));
    }

    // ---------------------------------------------------------------- the Inspector section

    static (Terrain Terrain, EditorContext Editor) Make()
    {
        var editor = new EditorContext();
        new Host.Extensions.ExtensionHost(editor).LoadBuiltin(typeof(SceneViewPanel).Assembly, "Standard");
        var entity = editor.Scenes.CreateEntity("Land", setup: e => e.Add(new Terrain { Resolution = 129, Size = new Vector3(1200, 120, 1200) }));
        var terrain = entity.Get<Terrain>()!;
        for (var z = 0; z < 129; z++)
            for (var x = 0; x < 129; x++) terrain.SetHeightAtGrid(x, z, 30 + 10 * MathF.Sin(x * .1f));
        terrain.Refresh();
        return (terrain, editor);
    }

    static FakeGui Frame(EditorContext editor, Terrain terrain, string? click = null)
    {
        var gui = new FakeGui { SectionsOpen = true };
        if (click is not null) gui.Click.Add(click);
        LivingLandInspector.Draw(gui, editor, terrain);
        return gui;
    }

    static LivingLandInspector.State RunIt(EditorContext editor, Terrain terrain)
    {
        var state = LivingLandInspector.StateOf(terrain);
        state.Settings = Small(LivingLandStart.Island);
        state.Dress = false;       // the land itself; RichGroundTests has its images, undergrowth and filled-in woods
        Frame(editor, terrain, "Make Living Land");
        var until = DateTime.UtcNow.AddSeconds(90);
        while (state.Job is not null && DateTime.UtcNow < until) { Thread.Sleep(20); Frame(editor, terrain); }
        Assert.NotNull(state.Result);
        return state;
    }

    static int Count<T>(EditorContext editor) where T : Component => editor.Scenes.Active.All().Count(e => e.Get<T>() is not null);

    [Fact]
    public void Run_OnlyPreviews_ThenApplyIsOneUndoStep()
    {
        var (terrain, editor) = Make();
        var before = terrain.HeightsInMetres();
        var state = RunIt(editor, terrain);
        Assert.Equal(before, terrain.HeightsInMetres());       // nothing changes until asked

        var steps = editor.Undo.UndoEntries.Count;
        Frame(editor, terrain, "Apply Here");
        Assert.Equal(steps + 1, editor.Undo.UndoEntries.Count);
        Assert.NotEqual(before, terrain.HeightsInMetres());
        Assert.Equal(1, Count<FlowingWater>(editor));
        Assert.Equal(0, Count<River>(editor));
        Assert.Equal(1, Count<Water>(editor));
        Assert.Equal(state.Result.Trees.Count, editor.Scenes.Active.All().Select(e => e.Get<PaintedInstances>()).OfType<PaintedInstances>().Single().Items.Count);

        // Again: replaced, not piled up.
        Frame(editor, terrain, "Apply Here");
        Assert.Equal(1, Count<FlowingWater>(editor));
        Assert.Equal(1, Count<PaintedInstances>(editor));

        editor.Undo.Undo();
        editor.Undo.Undo();
        Assert.Equal(before, terrain.HeightsInMetres());
        Assert.Equal(0, Count<FlowingWater>(editor) + Count<River>(editor));
        Assert.Equal(0, Count<PaintedInstances>(editor));
    }

    [Fact]
    public void AddAsNewTerrain_LeavesTheOldOneAlone()
    {
        var (terrain, editor) = Make();
        var before = terrain.HeightsInMetres();
        RunIt(editor, terrain);
        Frame(editor, terrain, "Add as New Terrain");
        Assert.Equal(before, terrain.HeightsInMetres());
        Assert.Equal(2, Count<Terrain>(editor));
        editor.Undo.Undo();
        Assert.Equal(1, Count<Terrain>(editor));
    }
}
