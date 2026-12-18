using System.Numerics;
using Xunit.Abstractions;

namespace Geewiz.Editor.Tests;

/// <summary>Growing trees: the shapes the presets make, the same seed giving the same tree, simpler levels of detail, and the .tree files.</summary>
[Collection("Prefabs")] // Textures.ProjectRoot is shared
public class TreeGeneratorTests(ITestOutputHelper output)
{
    public static IEnumerable<object[]> Presets => Trees.BuiltInNames.Select(n => new object[] { n });

    [Theory]
    [MemberData(nameof(Presets))]
    public void EveryPreset_GrowsATreeOfTheRightSize_WithSensibleMeshes(string name)
    {
        var definition = Trees.BuiltIn(name)!;
        var tree = TreeGenerator.Generate(definition, 1);
        output.WriteLine($"{name}: lods {string.Join(" / ", tree.Lods.Select(l => $"{l.Bark.TriangleCount}+{l.Leaves?.TriangleCount ?? 0}"))} height {tree.Bounds.Max.Y:0.0} width {tree.Bounds.Size.X:0.0}");
        Assert.Equal(TreeGenerator.LodCount, tree.Lods.Length);
        Assert.InRange(tree.Bounds.Min.Y, -0.5f, 0.5f);                                          // it stands on the ground
        Assert.InRange(tree.Bounds.Max.Y, definition.Height * 0.5f, definition.Height * 2.2f);   // and is about as tall as asked
        foreach (var lod in tree.Lods)
        {
            Assert.True(lod.Bark.TriangleCount > 8);
            Assert.All(lod.Bark.Normals, n => Assert.InRange(n.Length(), 0.98f, 1.02f));
            Assert.All(lod.Bark.Positions, p => Assert.False(float.IsNaN(p.X + p.Y + p.Z)));
            if (lod.Leaves is { } leaves)
            {
                Assert.All(leaves.Normals, n => Assert.InRange(n.Length(), 0.98f, 1.02f));
                Assert.All(leaves.Positions, p => Assert.False(float.IsNaN(p.X + p.Y + p.Z)));
            }
        }
        Assert.Equal(definition.Leaves != LeafKind.None, tree.Lods[0].Leaves is not null);
    }

    [Theory]
    [MemberData(nameof(Presets))]
    public void TheSimplerLevels_HaveFewerTriangles(string name)
    {
        var tree = TreeGenerator.Generate(Trees.BuiltIn(name)!, 3);
        var counts = tree.Lods.Select(l => l.Triangles).ToArray();
        output.WriteLine($"{name}: {string.Join(" > ", counts)}");
        Assert.True(counts[0] > counts[1] && counts[1] >= counts[2], string.Join(", ", counts));
        Assert.True(counts[2] < counts[0] * 0.5f || name is "Palm", $"{counts[2]} of {counts[0]}");        // a palm is mostly fronds, which stay
    }

    [Fact]
    public void TheSameSeed_GrowsTheSameTree_AndAnotherSeedAnotherOne()
    {
        var oak = Trees.BuiltIn("Oak")!;
        var a = TreeGenerator.Generate(oak, 5);
        var b = TreeGenerator.Generate(oak, 5);
        var c = TreeGenerator.Generate(oak, 6);
        Assert.Equal(a.Lods[0].Bark.Positions, b.Lods[0].Bark.Positions);
        Assert.Equal(a.Lods[0].Leaves!.Positions, b.Lods[0].Leaves!.Positions);
        Assert.NotEqual(a.Lods[0].Bark.Positions, c.Lods[0].Bark.Positions);
    }

    [Fact]
    public void ASimplerLevel_KeepsTheTrunkAndMainBranchesOfTheFullTree()
    {
        var pine = TreeGenerator.Generate(Trees.BuiltIn("Pine")!, 2);
        // Every vertex of the coarse bark that lies on the trunk's axis (the trunk is the same tube) is as high as the full one's.
        Assert.InRange(pine.Lods[1].Bark.Bounds.Max.Y, pine.Lods[0].Bark.Bounds.Max.Y * 0.9f, pine.Lods[0].Bark.Bounds.Max.Y * 1.1f);
        Assert.InRange(pine.Lods[2].Bark.Bounds.Size.X, pine.Lods[0].Bark.Bounds.Size.X * 0.5f, pine.Lods[0].Bark.Bounds.Size.X * 1.2f);
    }

    [Fact]
    public void TheCrownsDifferInShape_ConicalIsFullerLowDown_UmbrellaFullerUp_AndColumnarIsNarrow()
    {
        float WidthAt(Mesh leaves, float low, float high) => leaves.Positions.Where(p => p.Y >= low && p.Y <= high).Select(p => MathF.Sqrt(p.X * p.X + p.Z * p.Z)).DefaultIfEmpty(0).Average();
        Mesh Crown(TreeCrown crown)
        {
            var oak = Trees.BuiltIn("Oak")!;
            oak.Method = TreeMethod.Recipe;   // (these are the recipe's numbers)
            oak.Crown = crown;
            oak.Branches = 16;
            return TreeGenerator.Generate(oak, 4).Lods[0].Leaves!;
        }
        var (cone, umbrella, column, round) = (Crown(TreeCrown.Conical), Crown(TreeCrown.Umbrella), Crown(TreeCrown.Columnar), Crown(TreeCrown.Round));
        Assert.True(WidthAt(cone, 2, 5) > WidthAt(umbrella, 2, 5), $"{WidthAt(cone, 2, 5)} vs {WidthAt(umbrella, 2, 5)}");             // low down
        Assert.True(WidthAt(umbrella, 8, 12) > WidthAt(cone, 8, 12), $"{WidthAt(umbrella, 8, 12)} vs {WidthAt(cone, 8, 12)}");         // high up
        Assert.True(column.Bounds.Size.X < round.Bounds.Size.X * 0.85f, $"{column.Bounds.Size.X} vs {round.Bounds.Size.X}");
    }

    [Fact]
    public void MoreLevelsOfBranches_MeansMoreOfThem()
    {
        var plain = Trees.BuiltIn("Oak")!;
        plain.Levels = 1;
        plain.Method = TreeMethod.Recipe;
        var twiggy = Trees.BuiltIn("Oak")!;
        twiggy.Levels = 3;
        twiggy.Method = TreeMethod.Recipe;
        Assert.True(TreeGenerator.Generate(twiggy, 1).Lods[0].Bark.TriangleCount > TreeGenerator.Generate(plain, 1).Lods[0].Bark.TriangleCount * 2);
    }

    [Fact]
    public void ANoLeafTree_HasOnlyBark_AndAPalmsCrownIsAtItsTop()
    {
        var dead = TreeGenerator.Generate(Trees.BuiltIn("Dead Tree")!, 1);
        Assert.All(dead.Lods, l => Assert.Null(l.Leaves));
        var palm = TreeGenerator.Generate(Trees.BuiltIn("Palm")!, 1);
        Assert.True(palm.Lods[0].Leaves!.Positions.Min(p => p.Y) > palm.Bounds.Max.Y * 0.4f);       // fronds only up at the top
    }

    [Fact]
    public void TheMaterials_CarryTheTreesHeight_SoTheTopsSwayMost()
    {
        var tree = TreeGenerator.Generate(Trees.BuiltIn("Pine")!, 1);
        Assert.Equal(14f, tree.LeafMaterial.Properties["Height"][0]);
        Assert.Equal(14f, tree.BarkMaterial.Properties["Height"][0]);
        Assert.Equal(0f, tree.LeafMaterial.Properties["Pivot"][0]);
        Assert.Equal("Leaves", tree.LeafMaterial.Shader);
    }

    // ---------------------------------------------------------------- the library and files

    [Fact]
    public void TheDefinition_RoundTripsThroughJson_AndAFileMayLeaveThingsOut()
    {
        var oak = Trees.BuiltIn("Oak")!;
        oak.Crown = TreeCrown.Umbrella;
        oak.Leaves = LeafKind.Tuft;
        var back = TreeDefinition.FromJson(oak.ToJson(), out var problem)!;
        Assert.Null(problem);
        Assert.Equal(oak.ToJson(), back.ToJson());
        Assert.Contains("\"crown\": \"umbrella\"", oak.ToJson());

        var small = TreeDefinition.FromJson("{ \"height\": 20 }", out _)!;
        Assert.Equal(20, small.Height);
        Assert.Equal(new TreeDefinition().Branches, small.Branches);
        Assert.Null(TreeDefinition.FromJson("not json", out var bad));
        Assert.NotNull(bad);
    }

    [Fact]
    public void CopyFrom_TakesAnotherTreesValues_ButKeepsItsName()
    {
        var mine = new TreeDefinition { Name = "My Tree" };
        mine.CopyFrom(Trees.BuiltIn("Pine")!);
        Assert.Equal("My Tree", mine.Name);
        Assert.Equal(14, mine.Height);
        Assert.Equal(TreeCrown.Conical, mine.Crown);
        Assert.Equal(LeafKind.Spray, mine.Leaves);
        Assert.Equal("Leaves", mine.Leaf.Shader);
    }

    [Fact]
    public void FindingATree_ByPresetNameOrFile_GivesACopyEachTime()
    {
        Assert.NotNull(Trees.Find("pine"));
        Assert.Null(Trees.Find("Nothing"));
        Assert.Null(Trees.Find(null));
        var a = Trees.Find("Oak")!;
        a.Height = 99;
        Assert.Equal(9, Trees.Find("Oak")!.Height);

        var folder = Path.Combine(Path.GetTempPath(), "geewiz-trees-" + Guid.NewGuid().ToString("N"));
        var before = Textures.ProjectRoot;
        try
        {
            Textures.ProjectRoot = folder;
            var mine = Trees.BuiltIn("Birch")!;
            mine.Name = "Tall Birch";
            mine.Height = 17;
            Trees.Save(mine, "Assets/Trees/Tall Birch.tree");
            Assert.Contains("Assets/Trees/Tall Birch.tree", Trees.ProjectTrees());
            var found = Trees.Find("Assets/Trees/Tall Birch.tree")!;
            Assert.Equal((17f, "Tall Birch"), (found.Height, found.Name));

            Thread.Sleep(600);                                    // the library looks at the file again at most twice a second
            mine.Height = 4;
            Trees.Save(mine, "Assets/Trees/Tall Birch.tree");
            Assert.Equal(4, Trees.Find("Assets/Trees/Tall Birch.tree")!.Height);

            File.WriteAllText(Path.Combine(folder, "Assets", "Trees", "Broken.tree"), "{ not a tree");
            Assert.Null(Trees.Find("Assets/Trees/Broken.tree"));
        }
        finally
        {
            Textures.ProjectRoot = before;
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void GrowingTheSameThingTwice_ReturnsTheSameObject_UntilTheDefinitionChanges()
    {
        var oak = Trees.BuiltIn("Oak")!;
        Assert.Same(Trees.Grow(oak, 9), Trees.Grow(oak, 9));
        Assert.NotSame(Trees.Grow(oak, 9), Trees.Grow(oak, 10));
        var before = Trees.Grow(oak, 9);
        oak.Height = 12;
        Assert.NotSame(before, Trees.Grow(oak, 9));
    }

    [Fact]
    public void TreesGrowSideBySide_AndOneAskedForTwiceAtOnceGrowsOnce()
    {
        var oak = Trees.Find("Oak")!;
        var seeds = Enumerable.Range(0, 6).Select(i => 777_000 + i).ToArray();
        var grown = new GeneratedTree[seeds.Length * 2];
        Parallel.For(0, grown.Length, i => grown[i] = Trees.Grow(oak, seeds[i % seeds.Length]));
        for (var i = 0; i < seeds.Length; i++) Assert.Same(grown[i], grown[i + seeds.Length]); // the same tree, not two
        Assert.Equal(seeds.Length, grown.Distinct().Count());
        Assert.Equal(TreeGenerator.Generate(oak, seeds[0]).Lods[0].Bark.Positions, grown[0].Lods[0].Bark.Positions); // as grown alone
    }
}
