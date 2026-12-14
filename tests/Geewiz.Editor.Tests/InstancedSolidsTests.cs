using System.Numerics;
using Geewiz.Editor.Builtins;

namespace Geewiz.Editor.Tests;

/// <summary>Trees and rocks are solid to fog, ambient occlusion and depth of field (they are handed to the post-processing pass with the scene's other solids); grass and flowers are not.</summary>
public class InstancedSolidsTests
{
    static Entity Add(Scene scene, string name, Vector3 position, params Component[] components)
    {
        var entity = new Entity { Name = name };
        entity.Transform.Position = position;
        foreach (var c in components) entity.Add(c);
        scene.Attach(entity, null);
        return entity;
    }

    static Scene Meadow(out Tree tree, out Grass grass)
    {
        var scene = new Scene { Name = "Solids" };
        Add(scene, "Sun", Vector3.Zero, new Light());
        Add(scene, "Volume", Vector3.Zero, new Volume { IsGlobal = true, Bloom = new BloomOverride { Active = true }, VolumetricFog = new VolumetricFogOverride { Active = true } });
        tree = new Tree { Seed = 2 };
        tree.Use("Oak");
        Add(scene, "Oak", new Vector3(0, 0, 12), tree);
        grass = new Grass { Area = new Vector2(48, 48), Density = 2, PatchStrength = 0 };
        Add(scene, "Grass", new Vector3(0, 0, 0), grass);
        grass.Warm(new Vector3(0, 1.7f, 0));
        return scene;
    }

    static RecordingContext Render(Scene scene)
    {
        var context = new RecordingContext();
        var view = Matrix4x4.CreateLookAt(new Vector3(0, 1.7f, 0), new Vector3(0, 3, 12), Vector3.UnitY) * Matrix4x4.CreatePerspectiveFieldOfView(1.1f, 1.6f, 0.1f, 300);
        SceneRenderer.Render(context, scene, new SceneView(view, Vector4.One));
        return context;
    }

    [Fact]
    public void ATreesBarkAndLeaves_AreSolidsForThePostPass_TheLeavesCutOutByTheirPicture()
    {
        var scene = Meadow(out var tree, out _);
        var context = Render(scene);
        Assert.NotNull(context.Post);                                                        // post-processing ran
        var solids = context.PostView.InstancedSolids;
        Assert.NotNull(solids);
        var bark = tree.Grown.Lods.Select(l => l.Bark);
        Assert.Contains(solids!, s => bark.Any(b => ReferenceEquals(b, s.Mesh)) && s.Mask is null && s.Count == 1);
        Assert.Contains(solids!, s => tree.Grown.Lods.Any(l => ReferenceEquals(l.Leaves, s.Mesh)) && s.Mask == LeafTextures.ClusterKey);
        Assert.All(solids!, s => Assert.True(s.Count > 0 && s.Worlds.Length >= s.Count));
    }

    [Fact]
    public void GrassAndFlowers_AreNotSolids_AndABillboardIsNot()
    {
        var scene = Meadow(out var tree, out var grass);
        var context = Render(scene);
        var solids = context.PostView.InstancedSolids!;
        Assert.True(grass.DrawnLast > 0, "the grass was drawn");
        Assert.DoesNotContain(solids, s => grass.Meshes.Any(m => ReferenceEquals(m, s.Mesh)));
        Assert.DoesNotContain(solids, s => ReferenceEquals(s.Mesh, tree.Grown.Billboard?.Mesh));
    }

    [Fact]
    public void WithOnlyGrass_ThereAreNoInstancedSolids()
    {
        var scene = new Scene { Name = "Grassy" };
        Add(scene, "Sun", Vector3.Zero, new Light());
        Add(scene, "Volume", Vector3.Zero, new Volume { IsGlobal = true, Bloom = new BloomOverride { Active = true } });
        var grass = new Grass { Area = new Vector2(48, 48), Density = 2 };
        Add(scene, "Grass", Vector3.Zero, grass);
        grass.Warm(new Vector3(0, 1.7f, 0));
        var context = Render(scene);
        Assert.Null(context.PostView.InstancedSolids);
    }

    [Fact]
    public void PaintedRocksThatCastShadows_AreSolids_AndOnesThatDoNotAreNot()
    {
        var scene = new Scene { Name = "Rocks" };
        Add(scene, "Sun", Vector3.Zero, new Light());
        Add(scene, "Volume", Vector3.Zero, new Volume { IsGlobal = true, Bloom = new BloomOverride { Active = true } });
        var painted = new PaintedInstances { Palette = [new ScatterBrush { Name = "Shadowy", Shape = PrimitiveShape.Cube, CastShadows = true }, new ScatterBrush { Name = "Flat", Shape = PrimitiveShape.Sphere, CastShadows = false }] };
        painted.Items.Add(new ScatterInstance(0, new Vector3(0, 0, 10), Quaternion.Identity, 1));
        painted.Items.Add(new ScatterInstance(1, new Vector3(2, 0, 10), Quaternion.Identity, 1));
        Add(scene, "Rocks", Vector3.Zero, painted);
        var context = Render(scene);
        var solids = context.PostView.InstancedSolids!;
        Assert.Contains(solids, s => ReferenceEquals(s.Mesh, Primitives.Get(PrimitiveShape.Cube)));
        Assert.DoesNotContain(solids, s => ReferenceEquals(s.Mesh, Primitives.Get(PrimitiveShape.Sphere)));
    }

    [Fact]
    public void TheSolidsAreWhereTheTreesAreInTheWorld_EvenFarFromTheOrigin_WhereTheFrameIsDrawnRelativeToAnotherPoint()
    {
        // Far from the world's centre the frame is drawn relative to a nearby origin; the passes subtract it themselves, so the solids must hold world positions (they once held
        // them relative to the origin and were drawn that far off, so fog and focus saw trees hundreds of metres from where they were).
        var scene = new Scene { Name = "Far" };
        Add(scene, "Sun", Vector3.Zero, new Light());
        Add(scene, "Volume", Vector3.Zero, new Volume { IsGlobal = true, Bloom = new BloomOverride { Active = true }, VolumetricFog = new VolumetricFogOverride { Active = true } });
        var tree = new Tree { Seed = 2 };
        tree.Use("Oak");
        var at = new Vector3(5000, 3, 3012);
        Add(scene, "Oak", at, tree);
        var context = new RecordingContext();
        var eye = new Vector3(5000, 4.7f, 3000);
        var view = Matrix4x4.CreateLookAt(eye, at + Vector3.UnitY * 2, Vector3.UnitY) * Matrix4x4.CreatePerspectiveFieldOfView(1.1f, 1.6f, 0.1f, 300);
        SceneRenderer.Render(context, scene, new SceneView(view, Vector4.One));

        Assert.NotEqual(Vector3.Zero, context.PostView.Origin);                               // the frame really is drawn relative to somewhere else
        var solids = context.PostView.InstancedSolids!;
        var bark = Assert.Single(solids, s => tree.Grown.Lods.Any(l => ReferenceEquals(l.Bark, s.Mesh)));
        Assert.Equal(at, bark.Worlds[0].Translation);                                          // where the tree stands
    }
}
