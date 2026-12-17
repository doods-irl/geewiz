using System.Numerics;

namespace Geewiz.Editor.Tests;

public class StandCanopyTests
{
    static ScatterInstance Oak(float x, float z) => new(0, new(x, 0, z), Quaternion.Identity, 1);
    static ScatterBrush Brush() => new() { Tree = "Oak", TreeVariants = 3 };

    [Fact]
    public void NeighboursDetermineFormIndependentlyOfInsertionOrder()
    {
        var source = new ScatterData();
        source.Add(Oak(0, 0));
        for (int i = 0; i < 8; i++)
            source.Add(Oak(4 * MathF.Cos(i * MathF.PI / 4), 4 * MathF.Sin(i * MathF.PI / 4)));
        source.Add(Oak(40, 0));
        source.Add(Oak(80, 0));
        source.Add(Oak(84, 0));
        var result = StandCanopy.Bake(source, [Brush()]);
        Assert.Equal(CrownForm.Interior, result.Items[0].Form);
        Assert.Equal(CrownForm.Open, result.Items[9].Form);
        Assert.True(result.Items[9].CrownRadius > result.Items[0].CrownRadius);
        Assert.Equal(CrownForm.Edge, result.Items[10].Form);
        Assert.True(StandCanopy.Centre(result.Items[10]).X < 80);
        var reverse = new ScatterData();
        reverse.AddRange(source.Items.Reverse());
        Assert.Equal(result.Items, StandCanopy.Bake(reverse, [Brush()]).Items.Reverse());
        Assert.All(source.Items, t => Assert.Equal(0, t.CrownRadius));
    }

    [Fact]
    public void SavesLegacyAndGeneratedStandsAndRejectsDamagedCrowns()
    {
        var source = new ScatterData();
        source.Add(Oak(1, 2));
        var legacy = source.ToBytes();
        Assert.Equal(48, legacy.Length);
        Assert.Equal(legacy, ScatterData.FromBytes(legacy, out _).ToBytes());
        source.Add(Oak(3, 4) with { ForestGenerated = true });
        var baked = StandCanopy.Bake(source, [Brush()]);
        var bytes = baked.ToBytes();
        Assert.Equal(baked.Items.ToArray(), ScatterData.FromBytes(bytes, out _).Items.ToArray());
        Assert.Empty(ScatterData.FromBytes(bytes[..^1], out _).Items);
        BitConverter.GetBytes(float.NaN).CopyTo(bytes, bytes.Length - 4);
        Assert.Empty(ScatterData.FromBytes(bytes, out _).Items);
    }

    [Fact]
    public void AdjacentChunksShareLightAndMultipleCrownsDarkenTheFloor()
    {
        var a = new StandCanopy.Field(0, 0);
        var b = new StandCanopy.Field(16, 0);
        var t = Oak(15, 8) with { CrownRadius = 4 };
        a.Stamp(t);
        b.Stamp(t);
        float single = a.At(16, 8.1f);
        Assert.Equal(single, b.At(16, 8.1f));
        Assert.Equal(0, b.At(21, 8));
        b.Stamp(t);
        Assert.InRange(b.At(16, 8.1f), single + .01f, 1);
    }

    [Fact]
    public void ProfileOverridesSurviveBrushRename()
    {
        var brush = Brush();
        brush.Ecology = new() { Moisture = .12f, Maturity = 7, MatureRadius = 3, ShadeTolerance = .72f };
        brush.Name = "Wet Willow";
        var species = PlantSpecies.For(brush);
        Assert.Equal(.12f, species.Moisture);
        Assert.Equal(7, species.Matures);
        Assert.Equal(.72f, species.Shade);
        var source = new ScatterData();
        source.Add(Oak(0, 0));
        Assert.Equal(3.3f, StandCanopy.Bake(source, [brush]).Items[0].CrownRadius, 4);
    }
}
