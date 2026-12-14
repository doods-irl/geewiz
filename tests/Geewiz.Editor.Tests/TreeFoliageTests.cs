using System.Numerics;
using Geewiz.Editor.Builtins;

namespace Geewiz.Editor.Tests;

/// <summary>What makes foliage look like foliage: cards cut out of a drawn picture of leaves (and their shadows), leaves with a tone each, the crown's light, autumn.</summary>
public class TreeFoliageTests
{
    static Entity Add(Scene scene, string name, Vector3 position, params Component[] components)
    {
        var entity = new Entity { Name = name };
        entity.Transform.Position = position;
        foreach (var c in components) entity.Add(c);
        scene.Attach(entity, null);
        return entity;
    }

    // ---------------------------------------------------------------- the pictures

    [Theory]
    [InlineData(LeafKind.Cluster, 0.25f, 0.7f)]
    [InlineData(LeafKind.Spray, 0.08f, 0.5f)]
    public void ThePictureOfALeafCard_IsLeavesOnATransparentBackground_WithTheTwigAtTheTop(LeafKind kind, float least, float most)
    {
        var key = LeafTextures.Ensure(kind);
        var texture = Textures.Load(key)!;
        Assert.NotNull(texture);
        Assert.True(texture.HasAlpha);
        int Alpha(int x, int y) => texture.Pixels[(y * texture.Width + x) * 4 + 3];
        var covered = Enumerable.Range(0, texture.Width * texture.Height).Count(i => texture.Pixels[i * 4 + 3] > 127) / (float)(texture.Width * texture.Height);
        Assert.InRange(covered, least, most);                                            // neither empty nor a solid card
        Assert.Equal(0, Alpha(2, 2));                                                    // the corners are sky
        Assert.Equal(0, Alpha(texture.Width - 3, 2));
        Assert.Equal(255, Alpha(texture.Width / 2, 12));                                 // the twig leaves the top edge's middle (V = 0 is the top row)
        // Brightness is about 1 on average: the colour setting stays the colour.
        var opaque = Enumerable.Range(0, texture.Width * texture.Height).Where(i => texture.Pixels[i * 4 + 3] > 127).Select(i => texture.Pixels[i * 4] / 255f).ToList();
        Assert.InRange(opaque.Average(), 0.6f, 1f);
        Assert.Equal(key, LeafTextures.Ensure(kind));                                    // and asking again finds it (drawing it again only if the textures were cleared)
    }

    [Fact]
    public void ThePicturesComeBack_WhenTheTextureCacheIsCleared()
    {
        var key = LeafTextures.Ensure(LeafKind.Cluster);
        Textures.Clear();
        Assert.Null(Textures.Load(key));
        Assert.Equal(key, LeafTextures.Ensure(LeafKind.Cluster));
        Assert.NotNull(Textures.Load(key));
    }

    // ---------------------------------------------------------------- the cards

    [Fact]
    public void ACardTree_HasACardOfTwoTrianglesForEachLeafCluster_WithTheCardsNumberInV()
    {
        var oak = Trees.BuiltIn("Oak")!;
        Assert.Equal(LeafKind.Cluster, oak.Leaves);
        var leaves = TreeGenerator.Generate(oak, 2).Lods[0].Leaves!;
        Assert.Equal(0, leaves.Positions.Count % 4);
        Assert.Equal(leaves.Positions.Count / 2, leaves.TriangleCount);                    // four corners, two triangles each
        var cards = leaves.UVs!.Select(uv => GrassMesh.Blade(uv.Y)).Distinct().Count();
        Assert.Equal(Math.Min(leaves.Positions.Count / 4, 4000), cards);                   // every card its own number (they wrap at 4,000)
        Assert.All(leaves.UVs!, uv => { Assert.InRange(uv.X, 0, 1); Assert.InRange(GrassMesh.Along(uv.Y), 0, 1); });
        // Of a card the twig end is at V's 0 and the far end at 1, with the far end further from the twig.
        Assert.Contains(leaves.UVs!, uv => GrassMesh.Along(uv.Y) > 0.99f);
        Assert.Contains(leaves.UVs!, uv => GrassMesh.Along(uv.Y) < 0.01f);
    }

    [Fact]
    public void FarCardTrees_HaveFewerBiggerCards()
    {
        var tree = TreeGenerator.Generate(Trees.BuiltIn("Oak")!, 2);
        var counts = tree.Lods.Select(l => l.Leaves!.Positions.Count / 4).ToList();
        Assert.True(counts[0] > counts[1] && counts[1] > counts[2], string.Join(", ", counts));
        Assert.True(tree.Lods[2].Triangles < tree.Lods[0].Triangles / 2);
    }

    [Fact]
    public void TheLeafMaterial_IsToldWhereTheCrownIs_AndWhichPictureCutsTheCards()
    {
        var pine = TreeGenerator.Generate(Trees.BuiltIn("Pine")!, 1);
        Assert.Equal(LeafTextures.SprayKey, pine.LeafMaterial.Textures["Cutout"]);
        var oak = TreeGenerator.Generate(Trees.BuiltIn("Oak")!, 1);
        Assert.Equal(LeafTextures.ClusterKey, oak.LeafMaterial.Textures["Cutout"]);
        var (centre, size) = (oak.LeafMaterial.Properties["Crown"], oak.LeafMaterial.Properties["CrownSize"]);
        var box = oak.Lods[0].Leaves!.Bounds;
        Assert.Equal(box.Center.Y, centre[1], 3);
        Assert.Equal(box.Size.Y / 2, size[1], 3);
        Assert.True(size[0] > 1 && size[2] > 1);                                          // a crown metres wide
        Assert.False(oak.BarkMaterial.Textures.ContainsKey("Cutout"));
    }

    [Fact]
    public void OldRecipes_WithKiteLeavesAndTheFoliageShader_StillGrow_WithBetterShapedLeaves()
    {
        var old = Trees.BuiltIn("Oak")!;
        old.Leaves = LeafKind.Kite;
        old.Leaf = new ShaderLayer { Shader = "Foliage", Properties = new() { ["Color"] = [0.3f, 0.5f, 0.2f, 1f] } };
        var tree = TreeGenerator.Generate(old, 2);
        Assert.Equal("Foliage", tree.LeafMaterial.Shader);
        Assert.False(tree.LeafMaterial.Textures.ContainsKey("Cutout"));                      // nothing is cut out
        Assert.False(tree.LeafMaterial.Properties.ContainsKey("Crown"));
        // Up close a leaf has six points and four triangles (it curves and droops); further away the old flat diamond of two.
        var near = tree.Lods[0].Leaves!;
        Assert.Equal(near.Positions.Count / 6 * 4, near.TriangleCount);
        var far = tree.Lods[1].Leaves!;
        Assert.Equal(far.Positions.Count / 4 * 2, far.TriangleCount);
    }

    [Fact]
    public void EveryPreset_UsesTheLeavesShader_ExceptNoneAtAll()
    {
        foreach (var name in Trees.BuiltInNames)
        {
            var tree = Trees.BuiltIn(name)!;
            if (tree.Leaves == LeafKind.None) continue;
            Assert.Equal("Leaves", tree.Leaf.Shader);
            Assert.NotNull(Shaders.Find(tree.Leaf.Shader)!.Find("Translucency"));
            Assert.All(tree.Leaf.Properties.Keys, key => Assert.NotNull(Shaders.Find("Leaves")!.Find(key)));
        }
        Assert.Equal(LeafKind.Spray, Trees.BuiltIn("Pine")!.Leaves);
        Assert.Equal(LeafKind.Frond, Trees.BuiltIn("Palm")!.Leaves);
    }

    // ---------------------------------------------------------------- the shader

    [Fact]
    public void TheLeavesShader_HasTonesCrownAutumnAndTheCutOut()
    {
        var shader = Shaders.Find("Leaves")!;
        Assert.Null(shader.Error);
        Assert.Equal(ShaderCull.Off, shader.Cull);
        foreach (var property in new[] { "Color", "AutumnColor", "Autumn", "Variation", "CanopyShade", "Softness", "Translucency", "Sway", "Flutter", "Height", "Pivot", "Crown", "CrownSize", "Cutout" })
            Assert.NotNull(shader.Find(property));
        Assert.Equal(ShaderPropertyKind.Texture, shader.Find("Cutout")!.Kind);
        Assert.Contains("discard", shader.Surface);
        Assert.Contains("WindGust(", shader.Vertex);
        Assert.Contains("vec4 Sample_Cutout(vec2 uv)", Shaders.FragmentSource(shader));
    }

    // ---------------------------------------------------------------- the shadows

    [Fact]
    public void TheSunsShadow_OfACardTree_IsCutOutByThePicture_AndTheBarksIsNot()
    {
        var scene = new Scene { Name = "Shade" };
        Add(scene, "Sun", Vector3.Zero, new Light { Shadows = ShadowMode.Soft }).Transform.Rotation = new Vector3(-50, 30, 0);
        var tree = new Tree { Seed = 3 };
        tree.Use("Oak");
        Add(scene, "Oak", new Vector3(0, 0, 8), tree);
        var context = new RecordingContext();
        var view = Matrix4x4.CreateLookAt(new Vector3(0, 2, 0), new Vector3(0, 3, 8), Vector3.UnitY) * Matrix4x4.CreatePerspectiveFieldOfView(1, 1.6f, 0.1f, 300);
        SceneRenderer.Render(context, scene, new SceneView(view, Vector4.One));
        var masked = context.ShadowCasters.Where(c => c.Mask is not null).ToList();
        Assert.NotEmpty(masked);
        Assert.All(masked, c => Assert.Equal(LeafTextures.ClusterKey, c.Mask));
        Assert.Contains(context.ShadowCasters, c => c.Mask is null && c.Instances is not null);   // the trunk and branches: the whole mesh
        Assert.Equal(LeafTextures.ClusterKey, masked[0].Mask);
    }

    [Fact]
    public void AutumnAndTheOtherLeafSettings_AreSavedWithTheTree()
    {
        var scene = new Scene { Name = "Fall" };
        var tree = new Tree { Seed = 5 };
        tree.Use("Birch");
        tree.Definition.Leaf.Properties["Autumn"] = [0.6f];
        Add(scene, "Birch", Vector3.Zero, tree);
        var loaded = SceneFile.Deserialize(SceneFile.Serialize(scene)).All().Select(e => e.Get<Tree>()).OfType<Tree>().Single();
        Assert.Equal("Leaves", loaded.Definition.Leaf.Shader);
        Assert.Equal(0.6f, loaded.Definition.Leaf.Properties["Autumn"][0]);
        Assert.Equal(LeafKind.Cluster, loaded.Definition.Leaves);
        var layers = loaded.InstanceLayers();
        Assert.Equal(0.6f, layers[1].Settings.Properties["Autumn"][0]);
        Assert.Equal(LeafTextures.ClusterKey, layers[1].Settings.Textures["Cutout"]);
    }
}
