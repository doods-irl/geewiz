using System.Numerics;
using Geewiz.Editor.Builtins;

namespace Geewiz.Editor.Tests;

/// <summary>Coarser meshes for far-away copies: the simplifier, the levels of a MeshInstances, and how copies are sorted into them by distance.</summary>
public class MeshLodTests
{
    static Entity Add(Scene scene, string name, Vector3 position, params Component[] components)
    {
        var entity = new Entity { Name = name };
        entity.Transform.Position = position;
        foreach (var c in components) entity.Add(c);
        scene.Attach(entity, null);
        return entity;
    }

    static readonly Mesh Sphere = Primitives.Get(PrimitiveShape.Sphere);

    // ---------------------------------------------------------------- the simplifier

    [Fact]
    public void EdgeCollapse_KeepsTheSphereRounder_ThanTheGrid()
    {
        // Half-edge collapse keeps corners where they were, so every corner stays on the sphere; the middles of its triangles sag less than the grid's.
        static float Sag(Mesh m)
        {
            var radius = Sphere.Positions.Max(p => p.Length());
            var total = 0f;
            for (var i = 0; i < m.Indices.Count; i += 3)
                total += radius - ((m.Positions[(int)m.Indices[i]] + m.Positions[(int)m.Indices[i + 1]] + m.Positions[(int)m.Indices[i + 2]]) / 3).Length();
            return total / m.TriangleCount;
        }
        var target = (int)(Sphere.TriangleCount * 0.25f);
        var collapsed = EdgeCollapse.Reduce(Sphere, target)!;
        Assert.InRange(collapsed.TriangleCount, target - 2, target);
        Assert.All(collapsed.Positions, p => Assert.InRange(p.Length(), Sphere.Positions.Min(q => q.Length()) - 1e-4f, Sphere.Positions.Max(q => q.Length()) + 1e-4f));
        var grid = MeshSimplifierGrid(target);
        Assert.True(Sag(collapsed) < Sag(grid), $"collapse sags {Sag(collapsed)}, grid {Sag(grid)}");
    }

    /// <summary>The grid simplifier alone, at about the same count, to compare with.</summary>
    static Mesh MeshSimplifierGrid(int target)
    {
        var cluster = typeof(MeshSimplifier).GetMethod("Cluster", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        Mesh? best = null;
        for (var cells = 2; cells < 64; cells++)
            if (cluster.Invoke(null, [Sphere, cells]) is Mesh m && m.TriangleCount <= target) best = m;
        return best!;
    }

    [Fact]
    public void ASingleObject_DrawsCoarserLevels_FurtherAway_HoldsALevelNearItsEdge_AndIsCulledFarOff()
    {
        var scene = new Scene();
        var renderer = new MeshRenderer { Shape = PrimitiveShape.Sphere, LevelsOfDetail = true, CullDistance = 300 };
        Add(scene, "Ball", Vector3.Zero, renderer);
        foreach (var lod in renderer.Lods) MeshLevels.Start(Sphere, lod.Detail).Wait();

        Assert.Same(Sphere, renderer.MeshFor(new Vector3(0, 0, 10)));
        Assert.Equal(0, renderer.ShownLevel);
        var middle = renderer.MeshFor(new Vector3(0, 0, 100))!;
        Assert.Equal(2, renderer.ShownLevel);
        Assert.True(middle.TriangleCount < Sphere.TriangleCount * 0.25f);
        Assert.Equal(2, renderer.Lods.Count(l => l.Distance <= 100));
        // Coming back just inside 80 m it stays at the coarser level; well inside, it goes back.
        renderer.MeshFor(new Vector3(0, 0, 77));
        Assert.Equal(2, renderer.ShownLevel);
        renderer.MeshFor(new Vector3(0, 0, 70));
        Assert.Equal(1, renderer.ShownLevel);
        Assert.Null(renderer.MeshFor(new Vector3(0, 0, 400)));
        Assert.Equal(-1, renderer.ShownLevel);

        renderer.LevelsOfDetail = false;
        Assert.Same(Sphere, renderer.MeshFor(new Vector3(0, 0, 400)));
    }

    [Theory]
    [InlineData(0.5f)]
    [InlineData(0.25f)]
    [InlineData(0.1f)]
    public void ASimplifiedMesh_HasAboutThatShareOfTheTriangles_AndKeepsItsShape(float detail)
    {
        var reduced = MeshSimplifier.Reduce(Sphere, detail);
        Assert.NotSame(Sphere, reduced);
        Assert.InRange(reduced.TriangleCount, MeshSimplifier.MinimumTriangles, (int)(Sphere.TriangleCount * detail) + 1);
        Assert.InRange(reduced.TriangleCount, (int)(Sphere.TriangleCount * detail * 0.3f), (int)(Sphere.TriangleCount * detail) + 1);   // it uses most of what it is allowed
        // About the same size (the corners are rounded off a little).
        Assert.InRange(reduced.Bounds.Size.X, Sphere.Bounds.Size.X * 0.6f, Sphere.Bounds.Size.X * 1.01f);
        Assert.InRange(reduced.Bounds.Size.Y, Sphere.Bounds.Size.Y * 0.6f, Sphere.Bounds.Size.Y * 1.01f);
        Assert.All(reduced.Normals, n => Assert.InRange(n.Length(), 0.99f, 1.01f));
        Assert.All(reduced.Indices, i => Assert.True(i < reduced.Positions.Count));
    }

    [Fact]
    public void ASimplifiedSphere_StillFacesOutward()
    {
        var reduced = MeshSimplifier.Reduce(Sphere, 0.15f);
        var outward = 0;
        for (var i = 0; i < reduced.Indices.Count; i += 3)
        {
            Vector3 a = reduced.Positions[(int)reduced.Indices[i]], b = reduced.Positions[(int)reduced.Indices[i + 1]], c = reduced.Positions[(int)reduced.Indices[i + 2]];
            if (Vector3.Dot(Vector3.Cross(b - a, c - a), (a + b + c) / 3) > 0) outward++;   // the sphere is centred on the origin
        }
        Assert.True(outward >= reduced.TriangleCount * 0.95, $"{outward} of {reduced.TriangleCount}");
    }

    [Fact]
    public void FewerTrianglesAskedFor_MeansFewerTriangles()
    {
        var counts = new[] { 0.6f, 0.3f, 0.1f, 0.03f }.Select(d => MeshSimplifier.Reduce(Sphere, d).TriangleCount).ToArray();
        Assert.Equal(counts.OrderByDescending(c => c), counts);
        Assert.True(counts[0] > counts[3]);
    }

    [Fact]
    public void NothingToGain_ReturnsTheSameMesh()
    {
        Assert.Same(Sphere, MeshSimplifier.Reduce(Sphere, 1));
        Assert.Same(Sphere, MeshSimplifier.Reduce(Sphere, 2));
        var cube = Primitives.Get(PrimitiveShape.Cube);
        Assert.Same(cube, MeshSimplifier.Reduce(cube, 0.1f));    // already tiny
    }

    [Fact]
    public void TextureCoordinates_AreKept_WhenTheMeshHasThem()
    {
        Assert.NotNull(Sphere.UVs);
        var reduced = MeshSimplifier.Reduce(Sphere, 0.2f);
        Assert.NotNull(reduced.UVs);
        Assert.Equal(reduced.Positions.Count, reduced.UVs!.Count);
    }

    // ---------------------------------------------------------------- levels on a field

    static (Scene Scene, MeshInstances Field) Field(PrimitiveShape shape, Action<MeshInstances>? setup = null)
    {
        var scene = new Scene { Name = "Lod" };
        var field = new MeshInstances { Count = 3000, Area = new Vector2(600, 600), RandomYaw = false };
        setup?.Invoke(field);
        Add(scene, "Rocks", Vector3.Zero, new MeshRenderer { Shape = shape }, field);
        return (scene, field);
    }

    static readonly Frustum Everything = new(Matrix4x4.CreateLookAt(new Vector3(0, 400, 0), Vector3.Zero, -Vector3.UnitZ) * Matrix4x4.CreatePerspectiveFieldOfView(2.2f, 1, 1, 5000));

    [Fact]
    public void ADetailedMesh_GetsCoarserLevels_AndASimpleOneDoesnt()
    {
        var (_, rocks) = Field(PrimitiveShape.Sphere);
        var meshes = rocks.LevelMeshes;
        Assert.Equal(3, meshes.Count);
        Assert.Same(Sphere, meshes[0]);
        Assert.True(meshes[0].TriangleCount > meshes[1].TriangleCount && meshes[1].TriangleCount > meshes[2].TriangleCount);

        var (_, boxes) = Field(PrimitiveShape.Cube);
        Assert.Single(boxes.LevelMeshes);                       // 12 triangles can't be fewer: one level, one draw
    }

    [Fact]
    public void EachCopy_UsesTheLevelOfItsDistance()
    {
        var (_, rocks) = Field(PrimitiveShape.Sphere);          // levels from 40 m and 120 m
        var camera = new Vector3(0, 5, 0);
        var draws = rocks.Visible(Everything, camera).ToArray();
        Assert.True(draws.Length >= 3, $"{draws.Length} draws");
        foreach (var draw in draws)
        {
            var distances = draw.Worlds.Take(draw.Count).Select(m => Vector3.Distance(m.Translation, camera)).ToArray();
            var (low, high) = draw.Level switch { 0 => (0f, 40f), 1 => (40f, 120f), _ => (120f, float.MaxValue) };
            Assert.All(distances, d => Assert.InRange(d, low - 0.01f, high + 0.01f));
        }
        Assert.Equal(3000, draws.Sum(d => d.Count));
        Assert.Equal(3000, rocks.DrawnLast);
        Assert.Equal(draws.Select(d => d.Count), rocks.DrawnByLevel.Where(c => c > 0));
    }

    [Fact]
    public void TheLevels_SaveTriangles()
    {
        var (_, withLevels) = Field(PrimitiveShape.Sphere);
        withLevels.Visible(Everything, new Vector3(0, 5, 0));
        var (_, without) = Field(PrimitiveShape.Sphere, f => f.Levels = []);
        without.Visible(Everything, new Vector3(0, 5, 0));
        Assert.Equal(3000L * Sphere.TriangleCount, without.TrianglesLast);
        Assert.True(withLevels.TrianglesLast < without.TrianglesLast / 4, $"{withLevels.TrianglesLast} vs {without.TrianglesLast}");
        Assert.Single(without.Visible(Everything, new Vector3(0, 5, 0)).ToArray());
    }

    [Fact]
    public void MovingTheCamera_MovesTheLevels()
    {
        var (_, rocks) = Field(PrimitiveShape.Sphere);
        rocks.Visible(Everything, new Vector3(250, 5, 250));
        var nearCorner = rocks.DrawnByLevel.ToArray();
        rocks.Visible(Everything, new Vector3(-250, 5, -250));
        Assert.NotEqual(nearCorner, rocks.DrawnByLevel);        // different copies are close now
        Assert.Equal(3000, rocks.DrawnByLevel.Sum());
    }

    [Fact]
    public void ALevelThatsTooCoarseToDiffer_IsLeftOut()
    {
        var (_, rocks) = Field(PrimitiveShape.Sphere, f => f.Levels = [new InstanceLod { Distance = 30, Detail = 0.2f }, new InstanceLod { Distance = 60, Detail = 0.2f }, new InstanceLod { Distance = 90, Detail = 2 }]);
        // The second 0.2 comes to the same triangles as the first, and 2 (more than the mesh) leaves it as it is: neither is a coarser level, so the first carries on.
        Assert.Equal(2, rocks.LevelMeshes.Count);
        Assert.All(rocks.LevelMeshes.Skip(1), m => Assert.True(m.TriangleCount < Sphere.TriangleCount));
    }

    [Fact]
    public void ShadowCasters_UseTheLevelsToo()
    {
        var (_, rocks) = Field(PrimitiveShape.Sphere);
        var near = rocks.Near(new Vector3(0, 5, 0), 500, Vector3.Zero).ToArray();
        Assert.True(near.Length >= 3);
        Assert.Equal(near.Select(d => d.Mesh.TriangleCount).OrderByDescending(t => t), near.Select(d => d.Mesh.TriangleCount));
        var kept = rocks.NearCopy(new Vector3(0, 5, 0), 500, Vector3.Zero);
        Assert.Equal(near.Sum(d => d.Count), kept.Sum(d => d.Count));
    }

    [Fact]
    public void TheLevels_SurviveSavingTheScene()
    {
        var (scene, _) = Field(PrimitiveShape.Sphere, f => f.Levels = [new InstanceLod { Distance = 25, Detail = 0.4f }, new InstanceLod { Distance = 80, Model = "Assets/Rock Low.fbx" }]);
        var loaded = SceneFile.Deserialize(SceneFile.Serialize(scene)).All().Single().Get<MeshInstances>()!;
        Assert.Equal(2, loaded.Levels.Count);
        Assert.Equal((25f, 0.4f, (string?)null), (loaded.Levels[0].Distance, loaded.Levels[0].Detail, loaded.Levels[0].Model));
        Assert.Equal((80f, "Assets/Rock Low.fbx"), (loaded.Levels[1].Distance, loaded.Levels[1].Model));
    }

    [Fact]
    public void TheSceneRenderer_DrawsEachLevelWithItsOwnMesh()
    {
        var (scene, rocks) = Field(PrimitiveShape.Sphere, f => { f.Count = 600; f.Area = new Vector2(300, 300); });
        rocks.Entity!.Transform.Position = new Vector3(0, 0, -120);
        var context = new RecordingContext();
        var view = Matrix4x4.CreateLookAt(new Vector3(0, 40, 30), new Vector3(0, 0, -120), Vector3.UnitY) * Matrix4x4.CreatePerspectiveFieldOfView(1.3f, 1.5f, 0.1f, 600);
        SceneRenderer.Render(context, scene, new SceneView(view, new Vector4(0, 0, 0, 1)));
        Assert.True(context.Instanced.Count >= 2, $"{context.Instanced.Count} draws");
        Assert.Equal(context.Instanced.Count, context.Instanced.Select(d => d.Mesh).Distinct().Count()); // a different mesh each
        Assert.Equal(rocks.DrawnLast, context.Instanced.Sum(d => d.Count));
    }
}
