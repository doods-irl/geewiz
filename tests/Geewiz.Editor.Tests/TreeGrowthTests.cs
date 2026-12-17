using System.Numerics;
using Xunit.Abstractions;

namespace Geewiz.Editor.Tests;

/// <summary>Trees grown from the ground up: buds competing for light, shaded branches shed, pipe-model thickness, sway data, and the same seed giving the same tree.</summary>
[Collection("Prefabs")]
public class TreeGrowthTests(ITestOutputHelper output)
{
    static TreeDefinition Grown(string preset)
    {
        var d = Trees.BuiltIn(preset)!;
        d.Method = TreeMethod.Growth;
        return d;
    }

    [Theory]
    [InlineData("Oak", 1)]
    [InlineData("Oak", 2)]
    [InlineData("Pine", 1)]
    [InlineData("Birch", 3)]
    [InlineData("Bush", 1)]
    public void Growing_MakesATallBranchyTree_AboutTheAskedHeight(string preset, int seed)
    {
        var d = Grown(preset);
        var skeleton = TreeGrowth.Grow(d, seed);
        var live = skeleton.Nodes.Where(n => !n.Removed).ToList();
        output.WriteLine($"{preset} {seed}: {live.Count} nodes, {skeleton.Tips} tips, tallest {live.Max(n => n.Position.Y):0.0} of {d.Height}, widest {live.Max(n => MathF.Sqrt(n.Position.X * n.Position.X + n.Position.Z * n.Position.Z)):0.0}, orders {live.Max(n => n.Order)}");
        Assert.InRange(live.Count, 60, 9000);
        Assert.InRange(live.Max(n => n.Position.Y), d.Height * 0.55f, d.Height * 1.05f);
        Assert.True(live.Max(n => n.Order) >= 2, "branches carry branches");
        Assert.All(live, n => Assert.False(float.IsNaN(n.Position.X + n.Position.Y + n.Position.Z)));
        Assert.Equal(d.TrunkRadius, live[0].Radius, 0.01f);
        // A branch is never thicker than the one it grew from (the pipe model).
        Assert.All(live.Where(n => n.Parent >= 0), n => Assert.True(n.Radius <= skeleton.Nodes[n.Parent].Radius * 1.001f + 0.031f));
    }

    [Fact]
    public void SecondaryForkAngleChangesTheGrownCrown()
    {
        var d=Grown("Oak");
        d.ChildAngle=28;
        var upright=TreeGrowth.Grow(d,5);
        d.ChildAngle=74;
        var wide=TreeGrowth.Grow(d,5);
        Assert.NotEqual(upright.Nodes.Where(n=>n.Order==2).Select(n=>n.Direction).ToArray(),
            wide.Nodes.Where(n=>n.Order==2).Select(n=>n.Direction).ToArray());
    }

    [Fact]
    public void TheSameSeed_GrowsTheSameTree_AndAnotherSeedAnotherOne()
    {
        var a = TreeGrowth.Grow(Grown("Oak"), 5);
        var b = TreeGrowth.Grow(Grown("Oak"), 5);
        var c = TreeGrowth.Grow(Grown("Oak"), 6);
        Assert.Equal(a.Nodes.Count, b.Nodes.Count);
        Assert.Equal(a.Nodes.Select(n => n.Position), b.Nodes.Select(n => n.Position));
        Assert.NotEqual(a.Nodes.Count, c.Nodes.Count);
    }

    [Fact]
    public void ShadedInsides_AreBare_AndLowBranchesAreShedFromTheTrunk()
    {
        var d = Grown("Oak");
        var skeleton = TreeGrowth.Grow(d, 4);
        var low = skeleton.Nodes.Where(n => !n.Removed && n.Order >= 1 && n.Position.Y < d.Height * d.BranchStart * 0.5f);
        Assert.Empty(low);
    }

    [Fact]
    public void AGrownTree_MakesMeshesWithSwayData_AndSimplerLevelsHaveFewerTriangles()
    {
        var tree = TreeGenerator.Generate(Grown("Oak"), 2);
        output.WriteLine(string.Join(" / ", tree.Lods.Select(l => $"{l.Bark.TriangleCount}+{l.Leaves?.TriangleCount ?? 0}")));
        Assert.NotNull(tree.Lods[0].Bark.Dynamics);
        Assert.Contains(tree.Lods[0].Bark.Dynamics!, v => v.X == 1);                    // the trunk...
        Assert.Contains(tree.Lods[0].Bark.Dynamics!, v => v.X == 2);                    // ...its branches...
        Assert.Contains(tree.Lods[0].Bark.Dynamics!, v => v.X == 3);                    // ...and their twigs
        Assert.NotNull(tree.Lods[0].Bark.Anchors);
        Assert.NotNull(tree.Lods[0].Leaves!.Dynamics);
        Assert.True(tree.Lods[1].Triangles < tree.Lods[0].Triangles);
        Assert.True(tree.Lods[2].Triangles < tree.Lods[1].Triangles);
        Assert.InRange(tree.Bounds.Max.Y, 5, 12);
    }

    [Fact]
    public void RecipeTrees_CarrySwayDataToo_SoTheySwayAsOne()
    {
        var recipe = Trees.BuiltIn("Oak")!;
        recipe.Method = TreeMethod.Recipe;
        var tree = TreeGenerator.Generate(recipe, 2);
        Assert.NotNull(tree.Lods[0].Bark.Dynamics);
        Assert.NotNull(tree.Lods[0].Bark.Anchors);
        Assert.All(tree.Lods[0].Bark.Dynamics!, v => Assert.InRange(v.X, 1, 3));
    }
}
