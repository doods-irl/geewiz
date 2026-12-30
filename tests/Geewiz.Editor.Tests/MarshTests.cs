using System.Numerics;
using Geewiz.Editor.Builtins;

namespace Geewiz.Editor.Tests;

/// <summary>Big rivers, and the marsh that grows beside water.</summary>
public class MarshTests(Xunit.Abstractions.ITestOutputHelper output)
{
    const int N = 257;

    static Entity New(Scene scene, string name) { var e = new Entity { Name = name }; scene.Attach(e, null); return e; }

    static float[] Valley()
    {
        var noise = new NoiseSource(5);
        var h = new float[N * N];
        for (var i = 0; i < h.Length; i++)
        {
            float x = i % N, z = i / N, side = MathF.Abs(x - N / 2 - 18 * MathF.Sin(z / 30f)) / (N / 2f);
            h[i] = 30 - 26 * z / (N - 1f) + side * side * 45 + noise.Fbm(x / 40f, z / 40f, 0, 4) * 3;
        }
        return h;
    }

    static RiverFlowResult River(float wide) => RiverFlow.Form(Valley(), N, 4, null, new RiverFlowSettings { SmallestCatchment = 4, Runoff = 6, Sea = 6, MainWidth = wide });

    [Fact]
    public void AMainRiver_IsAsWideAsAsked_AndDeep_WhileItsHeadStaysAStream()
    {
        var (small, big) = (River(0), River(30));
        (float Wide, float Deep) At(RiverFlowResult water, int z)
        {
            var row = Enumerable.Range(z * N, N).Where(i => !water.Marine[i] && water.Depth[i] > .1f).ToList();
            return (row.Count * water.Cell, row.Count == 0 ? 0 : row.Max(i => water.Depth[i]));
        }
        (float Wide, float Deep) Middle(RiverFlowResult w, int from, int to)
        {
            var rows = Enumerable.Range(from, to - from).Select(z => At(w, z)).ToList();
            return (rows.Average(r => r.Wide), rows.Average(r => r.Deep));
        }
        var (was, now) = (Middle(small, 170, 215), Middle(big, 170, 215));
        output.WriteLine($"was {was.Wide:0.0} m wide {was.Deep:0.00} deep, now {now.Wide:0.0} wide {now.Deep:0.00} deep; in {big.Inflow:0.0} out {big.Outflow:0.0}");
        Assert.InRange(now.Wide, 20, 75);
        Assert.True(now.Deep > 2 && now.Deep > was.Deep * 1.8f, $"{now.Deep} m deep, was {was.Deep}");
        Assert.True(big.Courses[0].Widths[0] < 9, $"{big.Courses[0].Widths[0]} m at its head");
        Assert.InRange(big.Courses[0].Widths.Max(), 25, 31);
        Assert.InRange(big.Outflow / big.Inflow, .85f, 1.15f);
        Assert.All(big.Depth, d => Assert.True(float.IsFinite(d) && d >= 0));
        // Nowhere that is open to the sea does it stand lower than the sea, or the sea would show along its banks.
        var lowest = Enumerable.Range(0, N * N).Where(i => !big.Marine[i] && big.Depth[i] > .1f).Min(big.Level);
        Assert.True(lowest >= 5.99f, $"{lowest}");
    }

    [Fact]
    public void MarshPlants_KeepToWetGroundBesideTheRiver_AndEachToItsOwnDepth()
    {
        var formed = River(30);
        var scene = new Scene { Name = "Marsh" };
        Entity Add(string name, Component c) { var e = New(scene, name); e.Add(c); return e; }
        var terrain = new Terrain { Resolution = N, Size = new Vector3((N - 1) * 4, 120, (N - 1) * 4) };
        for (var i = 0; i < N * N; i++) terrain.Data.SetHeight(i % N, i / N, (ushort)Math.Clamp(formed.Ground[i] / 120 * 65535, 0, 65535));
        Add("Land", terrain);
        var water = new FlowingWater();
        Add("Water", water);
        water.Set(formed);
        var marsh = TerrainUnderstory.Marsh(terrain);
        Add("Marsh Plants", marsh);

        var (counts, high) = (new int[marsh.Layers.Count], 0);
        for (var layer = 0; layer < marsh.Layers.Count; layer++)
            for (var cx = -32; cx < 32; cx++)
                for (var cz = 4; cz < 26; cz++)
                    foreach (var thing in marsh.MakeChunk(layer, cx, cz).Items)
                    {
                        counts[layer]++;
                        var at = thing.Translation;
                        var deep = water.DepthAt(at) > 0 ? MathF.Min(water.DepthAt(at), water.HeightAt(at) - terrain.HeightAtLocal(at.X, at.Z)) : 0;
                        var kind = marsh.Layers[layer];
                        if (kind.Kind == CoverKind.WaterLilies)
                        {
                            Assert.InRange(deep, .1f, 2.4f);
                            Assert.Equal(water.HeightAt(at), at.Y, 2);
                        }
                        // (The terrain keeps heights in steps, and is a little off the grid between its points.)
                        else Assert.True(deep <= MathF.Max(kind.Wading, .04f) + .12f, $"{kind.Kind} in {deep} m of water");
                        // Water is near, and not far below.
                        var near = Enumerable.Range(0, 400).Select(k => at + new Vector3(MathF.Cos(k * 2.4f), 0, MathF.Sin(k * 2.4f)) * (42 * MathF.Sqrt(k / 400f))).Where(p => water.DepthAt(p) > .03f).Select(p => water.HeightAt(p)).ToList();
                        Assert.NotEmpty(near);
                        if (at.Y - near.Max() > 1.6f) high++;
                    }
        output.WriteLine(string.Join(", ", marsh.Layers.Select((l, i) => $"{l.Kind} {counts[i]}")));
        Assert.All(counts, c => Assert.True(c > 5, string.Join(" ", counts)));

        // (A few stand by a trickle on the slope above that this looks past.)
        Assert.True(high < counts.Sum() * .02f, $"{high} of {counts.Sum()} stand high above the water");

        // Without water there is no marsh.
        water.Entity!.Remove(water);
        Assert.Empty(marsh.MakeChunk(0, 0, 10).Items);
    }

    [Fact]
    public void ALake_HasAMarshRoundIt_AndTheSeaHasNone()
    {
        foreach (var sea in new[] { false, true })
        {
            var scene = new Scene { Name = "Lake" };
            var land = New(scene, "Land");
            var terrain = new Terrain { Resolution = 129, Size = new Vector3(128, 20, 128) };
            for (var x = 0; x < 129; x++) for (var z = 0; z < 129; z++) terrain.Data.SetHeight(x, z, (ushort)(x / 128f * .4f * 65535));
            land.Add(terrain);
            var lake = New(scene, "Lake");
            lake.Transform.Position = new Vector3(0, 4, 0);
            lake.Add(new Water { Infinite = sea, Size = new Vector2(128, 128) });
            var marsh = TerrainUnderstory.Marsh(terrain);
            land.Add(marsh);
            var found = Enumerable.Range(-4, 8).SelectMany(x => Enumerable.Range(-4, 8).SelectMany(z => marsh.MakeChunk(2, x, z).Items)).Select(m => m.Translation.Y).ToList();
            if (sea) Assert.Empty(found);
            else { Assert.NotEmpty(found); Assert.All(found, y => Assert.InRange(y, 3.7f, 5.3f)); }
        }
    }
}
