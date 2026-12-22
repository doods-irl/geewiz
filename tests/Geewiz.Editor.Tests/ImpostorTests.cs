using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>Far trees as one card that is right from every side (<see cref="TreeImpostor"/>).</summary>
[Collection("Prefabs")]
public class ImpostorTests
{
    static GeneratedTree Oak(int views = 4, int pixels = 48)
    {
        var oak = Trees.BuiltIn("Oak")!;
        (oak.BillboardViews, oak.BillboardPixels) = (views, pixels);
        return TreeGenerator.Generate(oak, 4);
    }

    [Theory]
    [InlineData(6)]
    [InlineData(8)]
    public void TheGrid_GoesBothWays_FromHorizonToZenith(int n)
    {
        for (var k = 0; k < n * n; k++)
        {
            var direction = TreeImpostor.Direction(k % n, k / n, n);
            Assert.True(direction.Y >= 0);
            var back = TreeImpostor.Place(direction, n);
            Assert.InRange(Vector2.Distance(back, new(k % n, k / n)), 0, 1e-3f);
            var (right, up) = TreeImpostor.Sides(direction);
            Assert.InRange(MathF.Abs(Vector3.Dot(right, up)) + MathF.Abs(Vector3.Dot(right, direction)), 0, 1e-4f);
            Assert.InRange(Vector3.Distance(Vector3.Cross(right, up), direction), 0, 1e-4f);
        }
    }

    [Fact]
    public void EveryTreeIsOne_AndTheCrossedCardsAreOnlyItsShadow()
    {
        foreach (var name in Trees.BuiltInNames) Assert.True(Trees.BuiltIn(name)!.BillboardViews >= 6, name);
        // A recipe saved before there were any says nothing about them.
        Assert.Equal(8, TreeDefinition.FromJson("{ \"name\": \"Old\", \"billboardDistance\": 78 }", out _)!.BillboardViews);
        // One that asked for the crossed cards there used to be gets it too.
        Assert.Equal(8, TreeDefinition.FromJson("{ \"name\": \"Older\", \"billboardViews\": 0 }", out _)!.BillboardViews);

        var billboard = Oak().Billboard!;
        Assert.Equal("Impostor", billboard.Material.Shader);
        Assert.Null(Shaders.Find("Impostor")!.Error);
        Assert.True(Shaders.CutoutPrepass(Shaders.Find("Impostor")!));
        Assert.All(billboard.Material.Properties.Keys.Concat(billboard.Material.Textures.Keys), k => Assert.NotNull(Shaders.Find("Impostor")!.Find(k)));
        // Drawn as it stands (which is how shadows are), the new card has no size at all.
        var mesh = billboard.Mesh;
        Assert.All(Enumerable.Range(12, mesh.Positions.Count - 12), i => { Assert.Equal(Vector3.Zero, mesh.Positions[i]); Assert.True(mesh.UVs![i].X >= 10); });
        Textures.Clear();
        billboard.Ensure();
        Assert.All(billboard.Material.Textures.Values, k => Assert.NotNull(Textures.Load(k)));
    }

    [Fact]
    public void EverySide_ShowsTheTree_AndTheCardIsCutToIt()
    {
        var drawn = TreeImpostor.Draw(Oak(), 4, 48);
        Assert.Equal((4 * 48, 4 * 24), (drawn.Colour.Width, drawn.Shape.Width));
        for (var view = 0; view < 16; view++)
        {
            int left = view % 4 * 48, top = view / 4 * 48;
            var cover = 0.0;
            for (var y = 0; y < 48; y++)
                for (var x = 0; x < 48; x++)
                {
                    var a = drawn.Colour.Pixels[((top + y) * drawn.Colour.Width + left + x) * 4 + 3];
                    cover += a / 255.0 / (48 * 48);
                    if (a == 0) continue;
                    // Everything drawn is on the card.
                    var (from, to) = drawn.Outline[Math.Min(7, (47 - y) * 8 / 48)];
                    Assert.InRange((x + .5f) / 24 - 1, from, to);
                    Assert.False(x is 0 or 47 || y is 0 or 47, "it reaches the edge, where the next view begins");
                }
            Assert.InRange(cover, .12, .8);
        }
        // The foot of a trunk is far narrower than the square.
        Assert.True(drawn.Outline[0].Right - drawn.Outline[0].Left < 1.7f);
    }

    [Fact]
    public void ItIsKept_AndDrawnAgainWhenTheTreeChanges()
    {
        var root = Directory.CreateTempSubdirectory("geewiz").FullName;
        var old = Textures.ProjectRoot;
        try
        {
            Textures.ProjectRoot = root;
            var first = TreeImpostor.Get(Oak(), 4, 48);
            var folder = Path.Combine(root, "Library", "Impostors");
            var file = Assert.Single(Directory.GetFiles(folder));
            var again = TreeImpostor.Get(Oak(), 4, 48);
            Assert.Equal(first.Colour.Pixels, again.Colour.Pixels);
            Assert.Equal(first.Shape.Pixels, again.Shape.Pixels);
            Assert.Equal((first.Centre, first.Radius), (again.Centre, again.Radius));
            Assert.Equal(first.Outline, again.Outline);

            var other = Trees.BuiltIn("Oak")!;
            other.Leaf.Properties["Color"] = [.8f, .2f, .1f, 1];
            TreeImpostor.Get(TreeGenerator.Generate(other, 4), 4, 48);
            Assert.Equal(2, Directory.GetFiles(folder).Length);

            File.WriteAllBytes(file, [1, 2, 3]);                       // spoilt: drawn again, not an error
            Assert.Equal(first.Colour.Pixels, TreeImpostor.Get(Oak(), 4, 48).Colour.Pixels);
        }
        finally { Textures.ProjectRoot = old; Directory.Delete(root, true); }
    }
}
