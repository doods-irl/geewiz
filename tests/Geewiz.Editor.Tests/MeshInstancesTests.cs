using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;

namespace Geewiz.Editor.Tests;

/// <summary>Drawing many copies of a mesh in one call: the view frustum, the scatter, culling by cell, and how the scene renderer uses them.</summary>
public class MeshInstancesTests
{
    static Entity Add(Scene scene, string name, Vector3 position, params Component[] components)
    {
        var entity = new Entity { Name = name };
        entity.Transform.Position = position;
        foreach (var c in components) entity.Add(c);
        scene.Attach(entity, null);
        return entity;
    }

    static readonly Matrix4x4 Looking = Matrix4x4.CreateLookAt(new Vector3(0, 5, 0), new Vector3(0, 5, -10), Vector3.UnitY) * Matrix4x4.CreatePerspectiveFieldOfView(1, 1.5f, 0.1f, 200);

    static Matrix4x4[] AllOf(MeshInstances field) => [.. field.NearCopy(Vector3.Zero, 1e9f, Vector3.Zero).SelectMany(d => d.Worlds.Take(d.Count))];

    /// <summary>How many copies a call asked to be drawn, over all levels.</summary>
    static int Seen(MeshInstances field, in Frustum frustum, Vector3 camera, Vector3 origin = default) => field.Visible(frustum, camera, origin).ToArray().Sum(d => d.Count);

    static (Scene Scene, Entity Field, MeshInstances Instances) Field(Action<MeshInstances>? setup = null, Vector3? at = null)
    {
        var scene = new Scene { Name = "Field" };
        var instances = new MeshInstances { Count = 500, Area = new Vector2(100, 100) };
        setup?.Invoke(instances);
        var entity = Add(scene, "Rocks", at ?? Vector3.Zero, new MeshRenderer { Shape = PrimitiveShape.Cube }, instances);
        return (scene, entity, instances);
    }

    // ---------------------------------------------------------------- the frustum

    [Fact]
    public void ASphereInFront_IsSeen_AndOneBehindOrFarToTheSideIsNot()
    {
        var frustum = new Frustum(Looking);
        Assert.True(frustum.Intersects(new Vector3(0, 5, -20), 1));
        Assert.False(frustum.Intersects(new Vector3(0, 5, 20), 1));            // behind
        Assert.False(frustum.Intersects(new Vector3(500, 5, -20), 1));         // far right
        Assert.False(frustum.Intersects(new Vector3(0, 5, -300), 1));          // past the far plane
        Assert.True(frustum.Intersects(new Vector3(30, 5, -20), 12));          // its edge reaches in
    }

    [Fact]
    public void ABoxThatStraddlesTheEdge_IsSeen_AndOneEntirelyOutsideIsNot()
    {
        var frustum = new Frustum(Looking);
        Assert.True(frustum.Intersects(new Vector3(-200, 0, -50), new Vector3(200, 10, -40)));    // wider than the view
        Assert.False(frustum.Intersects(new Vector3(100, 0, -50), new Vector3(120, 10, -40)));
        Assert.False(frustum.Intersects(new Vector3(-5, 0, 10), new Vector3(5, 10, 30)));         // behind
    }

    [Fact]
    public void AnOrthographicView_HasAFrustumToo()
    {
        var view = Matrix4x4.CreateLookAt(new Vector3(0, 50, 0), Vector3.Zero, -Vector3.UnitZ) * Matrix4x4.CreateOrthographic(20, 20, 0.1f, 100);
        var frustum = new Frustum(view);
        Assert.True(frustum.Intersects(new Vector3(0, 0, 0), 1));
        Assert.True(frustum.Intersects(new Vector3(8, 0, 8), 1));
        Assert.False(frustum.Intersects(new Vector3(40, 0, 0), 1));
    }

    [Fact]
    public void AMeshsBox_IsPlacedByItsWorldMatrix_ForTheTest()
    {
        var frustum = new Frustum(Looking);
        var unit = new BoundingBox(new Vector3(-0.5f), new Vector3(0.5f));
        Assert.True(frustum.Intersects(unit, Matrix4x4.CreateTranslation(0, 5, -10)));
        Assert.False(frustum.Intersects(unit, Matrix4x4.CreateTranslation(0, 5, 10)));
        Assert.True(frustum.Intersects(unit, Matrix4x4.CreateScale(40) * Matrix4x4.CreateTranslation(0, 5, 20)));   // a big thing whose edge reaches the view
    }

    // ---------------------------------------------------------------- scattering

    [Fact]
    public void TheScatter_MakesTheCountAskedFor_InsideTheArea_WithinTheScaleRange()
    {
        var (_, _, field) = Field(f => { f.MinScale = 0.5f; f.MaxScale = 2; });
        Assert.Equal(500, field.InstanceCount);
        foreach (var m in AllOf(field))
        {
            Assert.InRange(m.M41, -50, 50);
            Assert.InRange(m.M43, -50, 50);
            Assert.InRange(new Vector3(m.M11, m.M12, m.M13).Length(), 0.499f, 2.001f);
        }
    }

    [Fact]
    public void TheSameSeed_GivesTheSameField_AndAnotherSeedAnotherOne()
    {
        var (_, _, a) = Field(f => f.Seed = 7);
        var (_, _, b) = Field(f => f.Seed = 7);
        var (_, _, c) = Field(f => f.Seed = 8);
        Assert.Equal(AllOf(a), AllOf(b));
        Assert.NotEqual(AllOf(a), AllOf(c));
    }

    [Fact]
    public void ChangingTheCount_OnlyAddsOrDropsTheEnd_SoTheRestOfTheFieldStays()
    {
        var (_, _, field) = Field(f => f.Count = 100);
        var before = AllOf(field).Select(m => m.Translation).ToHashSet();
        field.Count = 150;
        var after = AllOf(field).Select(m => m.Translation).ToHashSet();
        Assert.Equal(150, after.Count);
        Assert.True(before.IsSubsetOf(after));
    }

    [Fact]
    public void MovingTheObject_MovesTheField_AndSettingsRebuildItAtOnce()
    {
        var (_, entity, field) = Field(at: Vector3.Zero);
        var first = AllOf(field).Average(m => m.M41);
        entity.Transform.Position = new Vector3(1000, 0, 0);
        Assert.InRange(AllOf(field).Average(m => m.M41), first + 990, first + 1010);
        field.Count = 20;
        Assert.Equal(20, field.InstanceCount);
    }

    [Fact]
    public void OnATerrain_TheCopiesStandOnTheGround_AndSkipTheSteepPlaces()
    {
        var scene = new Scene { Name = "Hill" };
        var terrain = new Terrain { Resolution = 129, Size = new Vector3(100, 30, 100) };
        for (var z = 0; z < 129; z++)
            for (var x = 0; x < 129; x++) terrain.SetHeightAtGrid(x, z, x < 64 ? 0 : (x - 64) * 0.4f); // flat, then a ramp of about 27 degrees
        terrain.Refresh();
        Add(scene, "Land", Vector3.Zero, terrain);
        var rocks = new MeshInstances { Count = 300, Area = new Vector2(100, 100), MaxSlope = 45 };
        Add(scene, "Rocks", Vector3.Zero, new MeshRenderer(), rocks);

        var placed = AllOf(rocks);
        Assert.Equal(300, placed.Length);
        foreach (var m in placed) Assert.Equal(terrain.HeightAt(m.Translation), m.M42, 3);
        Assert.Contains(placed, m => m.M42 > 5);   // some on the ramp

        rocks.MaxSlope = 10;                      // the ramp is too steep now: everything is on the flat
        Assert.All(AllOf(rocks), m => Assert.True(m.M41 < 1.5f, $"{m.M41}"));
    }

    [Fact]
    public void AlignToSlope_TipsTheCopiesToTheGround()
    {
        var scene = new Scene { Name = "Slope" };
        var terrain = new Terrain { Resolution = 65, Size = new Vector3(60, 30, 60) };
        for (var z = 0; z < 65; z++)
            for (var x = 0; x < 65; x++) terrain.SetHeightAtGrid(x, z, x * 0.5f);
        terrain.Refresh();
        Add(scene, "Land", Vector3.Zero, terrain);
        var rocks = new MeshInstances { Count = 40, Area = new Vector2(40, 40), AlignToSlope = true, MinScale = 1, MaxScale = 1, RandomYaw = false };
        Add(scene, "Rocks", Vector3.Zero, new MeshRenderer(), rocks);
        var up = Vector3.TransformNormal(Vector3.UnitY, AllOf(rocks)[0]);
        Assert.True(up.Y < 0.999f && up.Y > 0.5f, $"{up}");       // leaning, not upside down
        Assert.True(Vector3.Dot(up, terrain.NormalAt(AllOf(rocks)[0].Translation)) > 0.99f);
    }

    [Fact]
    public void ScriptsCanAddCopies_WithOrWithoutTheScatter()
    {
        var (_, _, field) = Field(f => f.Scatter = false);
        Assert.Equal(0, field.InstanceCount);
        field.Add(new Vector3(3, 0, 4), scale: 2, yawDegrees: 90);
        field.Add(Matrix4x4.CreateTranslation(10, 0, 0));
        Assert.Equal(2, field.InstanceCount);
        Assert.Contains(AllOf(field), m => m.Translation == new Vector3(3, 0, 4));
        field.ClearAdded();
        Assert.Equal(0, field.InstanceCount);
    }

    [Fact]
    public void NoMeshRenderer_MeansNoCopies()
    {
        var scene = new Scene { Name = "Empty" };
        var field = new MeshInstances();
        Add(scene, "Nothing", Vector3.Zero, field);
        Assert.Equal(0, field.InstanceCount);
    }

    // ---------------------------------------------------------------- what is visible

    [Fact]
    public void OnlyTheCellsInView_AreGathered()
    {
        var (_, _, field) = Field(f => { f.Count = 5000; f.Area = new Vector2(2000, 2000); });
        Assert.True(field.CellCount > 100);
        var frustum = new Frustum(Looking);
        var seen = Seen(field, frustum, new Vector3(0, 5, 0));
        Assert.InRange(seen, 1, 2500);                    // the cone ahead of the camera (and a margin of whole cells), not the 5,000
        Assert.Equal(seen, field.DrawnLast);

        var away = new Frustum(Matrix4x4.CreateLookAt(new Vector3(0, 5, 0), new Vector3(0, 5, 10), Vector3.UnitY) * Matrix4x4.CreatePerspectiveFieldOfView(1, 1.5f, 0.1f, 200));
        var behind = Seen(field, away, new Vector3(0, 5, 0));
        Assert.InRange(behind, 1, 2500);
        Assert.InRange(seen + behind, 1, 5000);           // the two halves are mostly different copies
    }

    [Fact]
    public void EverythingInView_IsGathered_WhenTheFrustumHoldsTheWholeField()
    {
        var (_, _, field) = Field(f => f.Count = 800);
        var all = new Frustum(Matrix4x4.CreateLookAt(new Vector3(0, 200, 0), Vector3.Zero, -Vector3.UnitZ) * Matrix4x4.CreatePerspectiveFieldOfView(1.5f, 1, 1, 1000));
        Assert.Equal(800, Seen(field, all, new Vector3(0, 200, 0)));
    }

    [Fact]
    public void DrawDistance_DropsFarCells()
    {
        var (_, _, field) = Field(f => { f.Count = 4000; f.Area = new Vector2(1000, 1000); });
        var camera = new Vector3(0, 200, 0);
        var all = new Frustum(Matrix4x4.CreateLookAt(camera, Vector3.Zero, -Vector3.UnitZ) * Matrix4x4.CreatePerspectiveFieldOfView(2.2f, 1, 1, 5000));
        var unlimited = Seen(field, all, camera);
        field.DrawDistance = 220;
        var limited = Seen(field, all, camera);
        Assert.True(limited < unlimited / 2, $"{limited} of {unlimited}");
        Assert.True(limited > 0);
    }

    [Fact]
    public void TheCopiesNear_AreRelativeToTheOrigin_ForTheShadowPass()
    {
        var (_, _, field) = Field(f => { f.Count = 50; f.Area = new Vector2(10, 10); }, at: new Vector3(1000, 0, 0));
        var near = field.Near(new Vector3(1000, 0, 0), 100, new Vector3(1000, 0, 0)).ToArray();
        Assert.Equal(50, near.Sum(d => d.Count));
        Assert.All(near.SelectMany(d => d.Worlds.Take(d.Count)), m => Assert.InRange(m.M41, -6, 6));
        Assert.Equal(0, field.Near(new Vector3(-5000, 0, 0), 100, Vector3.Zero).Length);
    }

    // ---------------------------------------------------------------- the scene renderer

    static RecordingContext Render(Scene scene, Vector3 eye, Vector3 target, Entity? light = null)
    {
        var context = new RecordingContext();
        var view = Matrix4x4.CreateLookAt(eye, target, Vector3.UnitY) * Matrix4x4.CreatePerspectiveFieldOfView(1, 1.5f, 0.1f, 300);
        SceneRenderer.Render(context, scene, new SceneView(view, new Vector4(0, 0, 0, 1)));
        return context;
    }

    [Fact]
    public void TheCopies_AreOneInstancedDraw_NotOneDrawEach()
    {
        var (scene, _, field) = Field(f => { f.Count = 400; f.Area = new Vector2(40, 40); }, at: new Vector3(0, 0, -30));
        var context = Render(scene, new Vector3(0, 10, 10), new Vector3(0, 0, -30));
        Assert.Equal(0, context.Meshes);                    // the object's own mesh isn't drawn
        var draw = Assert.Single(context.Instanced);
        Assert.Equal(400, draw.Count);
        Assert.Equal(400, field.DrawnLast);
    }

    [Fact]
    public void ACameraLookingAway_DrawsNoCopies()
    {
        var (scene, _, field) = Field(f => { f.Count = 400; f.Area = new Vector2(40, 40); }, at: new Vector3(0, 0, -30));
        var context = Render(scene, new Vector3(0, 10, 10), new Vector3(0, 10, 100));
        Assert.Empty(context.Instanced);
        Assert.Equal(0, field.DrawnLast);
    }

    [Fact]
    public void TheCopies_AreNotSolidsForInkAndOcclusion()
    {
        var (scene, _, _) = Field(f => f.Count = 100, at: new Vector3(0, 0, -30));
        Add(scene, "Wall", new Vector3(0, 0, -10), new MeshRenderer(), new Outline());
        var context = Render(scene, new Vector3(0, 10, 10), new Vector3(0, 0, -30));
        var solids = Assert.Single(context.Outlines);
        Assert.Single(solids);                              // the wall alone
    }

    [Fact]
    public void ObjectsOffScreen_AreNotDrawn_ButOnesPartlyInViewAre()
    {
        var scene = new Scene { Name = "Culling" };
        Add(scene, "Ahead", new Vector3(0, 0, -10), new MeshRenderer());
        Add(scene, "Behind", new Vector3(0, 0, 30), new MeshRenderer());
        Add(scene, "Far left", new Vector3(-400, 0, -10), new MeshRenderer());
        var floor = Add(scene, "Floor", new Vector3(0, -2, 0), new MeshRenderer { Shape = PrimitiveShape.Plane });
        floor.Transform.Scale = new Vector3(500, 1, 500);   // huge: only part of it is in view, and its middle isn't
        var context = Render(scene, new Vector3(0, 3, 5), new Vector3(0, 0, -10));
        Assert.Equal(2, context.Meshes);                    // the cube ahead and the floor
    }

    [Fact]
    public void TheSunsShadow_GetsTheCopiesNearTheCamera_AsOneInstancedCaster()
    {
        var (scene, _, _) = Field(f => { f.Count = 300; f.Area = new Vector2(60, 60); }, at: new Vector3(0, 0, -20));
        Add(scene, "Sun", Vector3.Zero, new Light { Shadows = ShadowMode.Hard }).Transform.Rotation = new Vector3(-50, 30, 0);
        var context = Render(scene, new Vector3(0, 8, 8), new Vector3(0, 0, -20));
        Assert.Equal(300, context.ShadowCasters.Where(c => c.Instances is not null).Sum(c => c.InstanceCount));
    }

    [Fact]
    public void ACopyFieldThatDoesntCastShadows_IsNotInTheShadowMap()
    {
        var scene = new Scene { Name = "NoShadow" };
        Add(scene, "Rocks", new Vector3(0, 0, -20), new MeshRenderer { CastShadows = false }, new MeshInstances { Count = 50, Area = new Vector2(20, 20) });
        Add(scene, "Sun", Vector3.Zero, new Light { Shadows = ShadowMode.Hard }).Transform.Rotation = new Vector3(-50, 30, 0);
        var context = Render(scene, new Vector3(0, 8, 8), new Vector3(0, 0, -20));
        Assert.DoesNotContain(context.ShadowCasters, c => c.Instances is not null);
        Assert.Single(context.Instanced);
    }

    // ---------------------------------------------------------------- saving and the Inspector

    [Fact]
    public void TheSettings_SurviveSavingTheScene()
    {
        var (scene, _, _) = Field(f => { f.Count = 321; f.Seed = 9; f.Area = new Vector2(70, 30); f.MaxSlope = 33; f.DrawDistance = 150; f.AlignToSlope = true; });
        var loaded = SceneFile.Deserialize(SceneFile.Serialize(scene)).All().Single().Get<MeshInstances>()!;
        Assert.Equal((321, 9, new Vector2(70, 30), 33f, 150f, true), (loaded.Count, loaded.Seed, loaded.Area, loaded.MaxSlope, loaded.DrawDistance, loaded.AlignToSlope));
        Assert.DoesNotContain("matrix", SceneFile.Serialize(scene), StringComparison.OrdinalIgnoreCase);   // the copies are made from the settings, not stored
    }

    [Fact]
    public void TheInspector_SaysHowManyCopiesThereAre()
    {
        var editor = new EditorContext();
        new Host.Extensions.ExtensionHost(editor).LoadBuiltin(typeof(SceneViewPanel).Assembly, "Geewiz Standard Panels");
        var entity = editor.Scenes.CreateEntity("Rocks", null, e =>
        {
            e.Add(new MeshRenderer());
            e.Add(new MeshInstances { Count = 250, Area = new Vector2(40, 40) });
        });
        editor.Selection.Select(entity);
        var gui = new FakeGui { SectionsOpen = true };
        (editor.Panels.OpenPanels.FirstOrDefault(p => p.Descriptor.Id == "geewiz.inspector") ?? editor.Panels.Open("geewiz.inspector")).OnGui(gui);
        Assert.Contains(gui.Drawn, d => d.StartsWith("250 copies in "));
        Assert.Contains("Count", gui.ItemIds.Select(i => i.Split('/').Last()));
    }
}
