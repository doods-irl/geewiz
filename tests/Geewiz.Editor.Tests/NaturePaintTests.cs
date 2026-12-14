using System.Numerics;
using Geewiz.Editor.Builtins;

namespace Geewiz.Editor.Tests;

/// <summary>The data behind the nature painter: the scatter file, brush rules, painting, erasing, filling, undo, and drawing what was painted.</summary>
[Collection("Prefabs")] // Textures.ProjectRoot is shared
public class NaturePaintTests
{
    static Entity Add(Scene scene, string name, Vector3 position, params Component[] components)
    {
        var entity = new Entity { Name = name };
        entity.Transform.Position = position;
        foreach (var c in components) entity.Add(c);
        scene.Attach(entity, null);
        return entity;
    }

    static (Scene Scene, PaintedInstances Layer) Layer(Action<PaintedInstances>? setup = null)
    {
        var scene = new Scene { Name = "Paint" };
        var layer = new PaintedInstances { Palette = [new ScatterBrush { Name = "Rock", Spacing = 1, MinScale = 1, MaxScale = 1 }] };
        setup?.Invoke(layer);
        Add(scene, "Painted", Vector3.Zero, layer);
        return (scene, layer);
    }

    static GroundQuery Flat => (x, z, near) => (0, Vector3.UnitY);

    // ---------------------------------------------------------------- the file

    [Fact]
    public void TheScatterFile_RoundTripsEverything()
    {
        var data = new ScatterData();
        data.Add(new ScatterInstance(0, new Vector3(1, 2, 3), Quaternion.CreateFromYawPitchRoll(0.3f, 0.1f, 0), 1.5f));
        data.Add(new ScatterInstance(2, new Vector3(-40, 0.5f, 77), Quaternion.Identity, 0.25f));
        var back = ScatterData.FromBytes(data.ToBytes(), out var problem);
        Assert.Null(problem);
        Assert.Equal(data.Items, back.Items);
        Assert.Equal(16 + 2 * 36 - 4, data.ToBytes().Length);        // a header (12 bytes) and 36 a thing
    }

    [Fact]
    public void ABadOrCutShortFile_GivesNothing_AndSaysWhy()
    {
        var data = new ScatterData();
        for (var i = 0; i < 10; i++) data.Add(new ScatterInstance(0, new Vector3(i, 0, 0), Quaternion.Identity, 1));
        var bytes = data.ToBytes();
        var cut = ScatterData.FromBytes(bytes[..(bytes.Length - 20)], out var cutProblem);
        Assert.Empty(cut.Items);
        Assert.Contains("cut short", cutProblem);
        Assert.Empty(ScatterData.FromBytes([1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12], out var foreign).Items);
        Assert.Contains("Not a scatter file", foreign);
    }

    [Fact]
    public void SavingAndLoading_UsesAFile_AndAMissingOneIsEmpty()
    {
        var folder = Path.Combine(Path.GetTempPath(), "geewiz-scatter-" + Guid.NewGuid().ToString("N"));
        try
        {
            var path = Path.Combine(folder, "Assets", "Scatter", "Forest.scatter");
            var data = new ScatterData();
            data.Add(new ScatterInstance(1, new Vector3(5, 6, 7), Quaternion.Identity, 2));
            data.Save(path);                                              // makes the folders
            Assert.Equal(data.Items, ScatterData.Load(path, out _).Items);
            Assert.Empty(ScatterData.Load(Path.Combine(folder, "nothing.scatter"), out var problem).Items);
            Assert.Null(problem);
            Assert.False(File.Exists(path + ".tmp"));
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }

    [Fact]
    public void FindingThingsByPlace_SurvivesAddingAndRemoving()
    {
        var data = new ScatterData();
        for (var i = 0; i < 200; i++) data.Add(new ScatterInstance(i % 2, new Vector3(i % 20, 0, i / 20), Quaternion.Identity, 1));
        var near = data.Near(new Vector3(5, 0, 5), 2).Where(i => Vector3.Distance(data.Items[i].Position, new Vector3(5, 0, 5)) <= 2).Count();
        Assert.Equal(13, near);                                           // the lattice points in a circle of radius 2

        var removed = data.RemoveNear(new Vector3(5, 0, 5), 2, brush: 0);
        Assert.All(removed, r => Assert.Equal(0, r.Brush));
        Assert.Equal(200 - removed.Count, data.Count);
        data.Add(new ScatterInstance(0, new Vector3(5, 0, 5), Quaternion.Identity, 1));                   // the grid is rebuilt and kept up to date after removal
        Assert.Contains(data.Near(new Vector3(5, 0, 5), 0.5f), i => data.Items[i].Position == new Vector3(5, 0, 5));
        Assert.Equal(new[] { 100 - removed.Count + 1, 100 }, data.CountsByBrush(2));
    }

    [Fact]
    public void EachBrush_HasItsOwnRevision()
    {
        var data = new ScatterData();
        data.Add(new ScatterInstance(0, Vector3.Zero, Quaternion.Identity, 1));
        var (zero, one) = (data.BrushRevision(0), data.BrushRevision(1));
        data.Add(new ScatterInstance(1, Vector3.One, Quaternion.Identity, 1));
        Assert.Equal(zero, data.BrushRevision(0));
        Assert.NotEqual(one, data.BrushRevision(1));
        data.RemoveWhere(i => i.Brush == 0);
        Assert.NotEqual(zero, data.BrushRevision(0));
    }

    // ---------------------------------------------------------------- brush rules

    [Fact]
    public void ABrush_PlacesThingsSizedTurnedAndSunkAsItSays()
    {
        var brush = new ScatterBrush { MinScale = 0.5f, MaxScale = 2, Sink = 0.25f, RandomYaw = false, Tilt = 0 };
        var random = new RandomStream(5);
        for (var i = 0; i < 50; i++)
        {
            var thing = brush.Place(3, new Vector3(10, 4, 10), Vector3.UnitY, random);
            Assert.Equal(3, thing.Brush);
            Assert.InRange(thing.Scale, 0.5f, 2f);
            Assert.Equal(4 - 0.25f * thing.Scale, thing.Position.Y, 4);                   // sunk more for the bigger ones
            Assert.Equal(Quaternion.Identity.W, thing.Rotation.W, 3);                     // not turned
        }
        var a = brush.Place(0, Vector3.Zero, Vector3.UnitY, new RandomStream(9));
        var b = brush.Place(0, Vector3.Zero, Vector3.UnitY, new RandomStream(9));
        Assert.Equal(a, b);                                                               // the same numbers, the same thing
    }

    [Fact]
    public void AlignToSlope_TipsTheThingToTheGround()
    {
        var normal = Vector3.Normalize(new Vector3(0.5f, 1, 0));
        var brush = new ScatterBrush { RandomYaw = false, AlignToSlope = true, Sink = 0 };
        var thing = brush.Place(0, Vector3.Zero, normal, new RandomStream(1));
        var up = Vector3.Transform(Vector3.UnitY, thing.Rotation);
        Assert.True(Vector3.Dot(up, normal) > 0.999f, $"{up} vs {normal}");
    }

    [Fact]
    public void TheRules_LimitSlopeAndHeight()
    {
        var brush = new ScatterBrush { MinSlope = 10, MaxSlope = 40, MinHeight = 5, MaxHeight = 20 };
        Vector3 Slope(float degrees) => new(MathF.Sin(degrees * MathF.PI / 180), MathF.Cos(degrees * MathF.PI / 180), 0);
        Assert.True(brush.Fits(10, Slope(25)));
        Assert.False(brush.Fits(10, Slope(5)));        // too flat
        Assert.False(brush.Fits(10, Slope(60)));       // too steep
        Assert.False(brush.Fits(2, Slope(25)));        // too low
        Assert.False(brush.Fits(30, Slope(25)));       // too high
    }

    // ---------------------------------------------------------------- painting

    [Fact]
    public void ADab_PutsThingsInsideTheCircle_OnTheGround()
    {
        var (_, layer) = Layer();
        var added = layer.Paint(new Vector3(10, 0, 20), 5, 40, 0, new RandomStream(2), Flat);
        Assert.NotEmpty(added);
        Assert.Equal(added.Count, layer.Items.Count);
        Assert.All(added, t => Assert.InRange(Vector2.Distance(new Vector2(t.Position.X, t.Position.Z), new Vector2(10, 20)), 0, 5.001f));
        Assert.All(added, t => Assert.Equal(0, t.Position.Y, 3));
    }

    [Fact]
    public void Spacing_KeepsThingsApart_HoweverMuchIsPainted()
    {
        var (_, layer) = Layer(l => l.Palette[0].Spacing = 2);
        var random = new RandomStream(3);
        for (var dab = 0; dab < 40; dab++) layer.Paint(new Vector3(0, 0, 0), 6, 30, 0, random, Flat);
        var items = layer.Items.Items;
        Assert.True(items.Count > 10);
        for (var i = 0; i < items.Count; i++)
            for (var j = i + 1; j < items.Count; j++)
                Assert.True(Vector3.Distance(items[i].Position, items[j].Position) >= 2 - 1e-3f, $"{i} and {j}");
        Assert.InRange(items.Count, 10, 80);                             // a circle of radius 6 holds about 36 to 40 with a 2 m gap
    }

    [Fact]
    public void ThePalette_IsUsedByWeight()
    {
        var (_, layer) = Layer(l => l.Palette =
        [
            new ScatterBrush { Name = "Pebble", Weight = 3, Spacing = 0.2f, MinScale = 1, MaxScale = 1 },
            new ScatterBrush { Name = "Boulder", Weight = 1, Spacing = 0.2f, MinScale = 1, MaxScale = 1 },
        ]);
        layer.Paint(Vector3.Zero, 30, 4000, -1, new RandomStream(11), Flat);
        var counts = layer.Items.CountsByBrush(2);
        Assert.True(counts[0] + counts[1] > 1500);
        Assert.InRange(counts[0] / (float)counts[1], 2.4f, 3.7f);        // three to one
    }

    [Fact]
    public void ABrushWithARule_OnlyStandsWhereItSuits()
    {
        var (_, layer) = Layer(l => l.Palette = [new ScatterBrush { MaxSlope = 10, MinHeight = 0, Spacing = 0.1f }]);
        // Ground that is flat for x < 0 and a 45 degree ramp (also rising above height 0) for x >= 0.
        GroundQuery ramp = (x, z, near) => x < 0 ? (0, Vector3.UnitY) : (x, Vector3.Normalize(new Vector3(-1, 1, 0)));
        layer.Paint(Vector3.Zero, 20, 400, 0, new RandomStream(4), ramp);
        Assert.NotEmpty(layer.Items.Items);
        Assert.All(layer.Items.Items, t => Assert.True(t.Position.X < 0));
    }

    [Fact]
    public void WherethereIsNoGround_NothingIsPlaced()
    {
        var (_, layer) = Layer();
        Assert.Empty(layer.Paint(Vector3.Zero, 10, 50, 0, new RandomStream(1), (x, z, n) => null));
    }

    [Fact]
    public void OnATerrain_ThingsStandOnIt_ByDefault()
    {
        var scene = new Scene { Name = "Hill" };
        var terrain = new Terrain { Resolution = 129, Size = new Vector3(100, 30, 100) };
        for (var z = 0; z < 129; z++) for (var x = 0; x < 129; x++) terrain.SetHeightAtGrid(x, z, x * 0.2f);
        terrain.Refresh();
        Add(scene, "Land", Vector3.Zero, terrain);
        var layer = new PaintedInstances { Palette = [new ScatterBrush { Spacing = 0.5f }] };
        Add(scene, "Painted", Vector3.Zero, layer);
        layer.Paint(new Vector3(10, 5, 0), 8, 100, 0, new RandomStream(1));
        Assert.NotEmpty(layer.Items.Items);
        Assert.All(layer.Items.Items, t => Assert.Equal(terrain.HeightAt(new Vector3(t.Position.X, 0, t.Position.Z)), t.Position.Y, 2));
    }

    [Fact]
    public void Erasing_TakesThingsWithinTheCircle_AndCanBeLimitedToOneBrush()
    {
        var (_, layer) = Layer(l => l.Palette = [new ScatterBrush { Spacing = 0.3f }, new ScatterBrush { Spacing = 0.3f }]);
        layer.Paint(Vector3.Zero, 10, 400, 0, new RandomStream(1), Flat);
        layer.Paint(Vector3.Zero, 10, 400, 1, new RandomStream(2), Flat);
        var before = layer.Items.CountsByBrush(2);

        var removed = layer.Erase(Vector3.Zero, 4, brush: 1);
        Assert.All(removed, r => Assert.Equal(1, r.Brush));
        Assert.Equal(before[0], layer.Items.CountsByBrush(2)[0]);        // the other brush stayed
        Assert.All(layer.Items.Items.Where(i => i.Brush == 1), i => Assert.True(Vector2.Distance(new Vector2(i.Position.X, i.Position.Z), Vector2.Zero) > 4 - 1e-3f));

        var all = layer.Erase(Vector3.Zero, 4);
        Assert.All(layer.Items.Items, i => Assert.True(Vector2.Distance(new Vector2(i.Position.X, i.Position.Z), Vector2.Zero) > 4 - 1e-3f));
        Assert.NotEmpty(all);
    }

    [Fact]
    public void Filling_MakesTheCountAskedFor_InsideTheArea_AndTheSameSeedGivesTheSameResult()
    {
        var (_, a) = Layer(l => l.Palette[0].Spacing = 0.5f);
        var (_, b) = Layer(l => l.Palette[0].Spacing = 0.5f);
        var first = a.Fill(new Vector2(60, 40), 300, seed: 7, ground: Flat);
        var second = b.Fill(new Vector2(60, 40), 300, seed: 7, ground: Flat);
        Assert.Equal(300, first.Count);
        Assert.Equal(first, second);
        Assert.All(first, t => { Assert.InRange(t.Position.X, -30, 30); Assert.InRange(t.Position.Z, -20, 20); });
        Assert.NotEqual(first, Layer(l => l.Palette[0].Spacing = 0.5f).Layer.Fill(new Vector2(60, 40), 300, seed: 8, ground: Flat));
    }

    [Fact]
    public void AStrokeCanBeUndoneAndRedone_ExactlyWithApply()
    {
        var (_, layer) = Layer();
        layer.Paint(Vector3.Zero, 10, 60, 0, new RandomStream(1), Flat);
        var baseline = layer.Items.Items.ToList();
        var added = layer.Paint(new Vector3(30, 0, 0), 10, 60, 0, new RandomStream(2), Flat);
        var erased = layer.Erase(Vector3.Zero, 5);
        Assert.NotEmpty(added);
        Assert.NotEmpty(erased);

        layer.Apply(erased, added);                       // undo both: put the erased back, take the added out
        Assert.Equal(baseline.OrderBy(Key), layer.Items.Items.OrderBy(Key));
        layer.Apply(added, erased);                       // redo
        Assert.Equal(baseline.Count + added.Count - erased.Count, layer.Items.Count);
    }

    static (float, float, float) Key(ScatterInstance i) => (i.Position.X, i.Position.Z, i.Scale);

    // ---------------------------------------------------------------- saving

    [Fact]
    public void TheThings_AreKeptInTheFileNamedByData_AndTheSceneHoldsOnlySettings()
    {
        var folder = Path.Combine(Path.GetTempPath(), "geewiz-paint-" + Guid.NewGuid().ToString("N"));
        var before = Textures.ProjectRoot;
        try
        {
            Textures.ProjectRoot = folder;
            var (scene, layer) = Layer(l => l.Data = "Assets/Scatter/Rocks.scatter");
            layer.Fill(new Vector2(40, 40), 120, 1, ground: Flat);
            Assert.True(layer.Save());
            Assert.True(File.Exists(Path.Combine(folder, "Assets", "Scatter", "Rocks.scatter")));

            var json = SceneFile.Serialize(scene);
            Assert.Contains("Rocks.scatter", json);
            Assert.DoesNotContain("position", json.Replace("\"position\": {", ""), StringComparison.Ordinal);  // no per-thing data in the scene
            var loaded = SceneFile.Deserialize(json).All().Single().Get<PaintedInstances>()!;
            Assert.Equal(layer.Items.Items, loaded.Items.Items);               // read back from the file
            Assert.Equal("Rock", loaded.Palette[0].Name);
        }
        finally
        {
            Textures.ProjectRoot = before;
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void WithNoFile_SavingSaysSo_AndTheThingsStayInMemory()
    {
        var (_, layer) = Layer();
        layer.Fill(new Vector2(10, 10), 10, 1, ground: Flat);
        Assert.False(layer.Save());
        Assert.Equal(10, layer.Items.Count);
    }

    [Fact]
    public void ACopy_StartsWithItsOwnCopyOfTheThings()
    {
        var (scene, layer) = Layer();
        layer.Fill(new Vector2(20, 20), 30, 1, ground: Flat);
        var copy = SceneFile.Deserialize(SceneFile.Serialize(scene)).All().Single().Get<PaintedInstances>()!;
        copy.GetType().GetMethod("CopiedFrom", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(copy, [layer]);
        Assert.Equal(layer.Items.Items, copy.Items.Items);
        copy.Erase(Vector3.Zero, 100);
        Assert.Equal(30, layer.Items.Count);                  // the original is untouched
    }

    // ---------------------------------------------------------------- drawing

    static RecordingContext Render(Scene scene)
    {
        var context = new RecordingContext();
        var view = Matrix4x4.CreateLookAt(new Vector3(0, 12, 14), new Vector3(0, 0, 0), Vector3.UnitY) * Matrix4x4.CreatePerspectiveFieldOfView(1, 1.5f, 0.1f, 400);
        SceneRenderer.Render(context, scene, new SceneView(view, new Vector4(0, 0, 0, 1)));
        return context;
    }

    [Fact]
    public void EachBrushWithThings_IsDrawnInOneInstancedCall()
    {
        var (scene, layer) = Layer(l => l.Palette =
        [
            new ScatterBrush { Shape = PrimitiveShape.Cube, Spacing = 0.3f },
            new ScatterBrush { Shape = PrimitiveShape.Cylinder, Spacing = 0.3f },
            new ScatterBrush { Shape = PrimitiveShape.Capsule, Spacing = 0.3f },   // none painted: not drawn
        ]);
        layer.Paint(Vector3.Zero, 10, 300, 0, new RandomStream(1), Flat);
        layer.Paint(Vector3.Zero, 10, 300, 1, new RandomStream(2), Flat);
        var context = Render(scene);
        Assert.Equal(0, context.Meshes);
        Assert.Equal(2, context.Instanced.Count);
        Assert.Equal(layer.Items.Count, context.Instanced.Sum(d => d.Count));
        Assert.Equal(layer.Items.Count, layer.DrawnLast);
    }

    [Fact]
    public void PaintingMore_ShowsAtOnce_AndOnlyTheChangedBrushIsBuiltAgain()
    {
        var (scene, layer) = Layer(l => l.Palette = [new ScatterBrush { Spacing = 0.3f }, new ScatterBrush { Shape = PrimitiveShape.Cube, Spacing = 0.3f }]);
        layer.Paint(Vector3.Zero, 10, 200, 0, new RandomStream(1), Flat);
        layer.Paint(Vector3.Zero, 10, 200, 1, new RandomStream(2), Flat);
        var first = layer.Layers();
        var (zeroCount, oneCount) = (first[0].Field.Count, first[1].Field.Count);
        layer.Paint(new Vector3(20, 0, 0), 5, 100, 0, new RandomStream(3), Flat);
        var second = layer.Layers();
        Assert.True(second[0].Field.Count > zeroCount);                  // brush 0 grew
        Assert.Equal(oneCount, second[1].Field.Count);                   // brush 1 is as it was
        Assert.Equal(layer.Items.CountsByBrush(2).ToList(), new List<int> { second[0].Field.Count, second[1].Field.Count });
    }

    [Fact]
    public void PaintedThings_CastShadows_UnlessTheBrushDoesntCast()
    {
        var (scene, layer) = Layer(l => l.Palette = [new ScatterBrush { Spacing = 0.3f }, new ScatterBrush { Spacing = 0.3f, CastShadows = false }]);
        Add(scene, "Sun", Vector3.Zero, new Light { Shadows = ShadowMode.Hard }).Transform.Rotation = new Vector3(-50, 30, 0);
        layer.Paint(new Vector3(0, 0, 0), 10, 300, 0, new RandomStream(1), Flat);
        layer.Paint(new Vector3(0, 0, 0), 10, 300, 1, new RandomStream(2), Flat);
        var context = Render(scene);
        var casting = context.ShadowCasters.Where(c => c.Instances is not null).Sum(c => c.InstanceCount);
        Assert.Equal(layer.Items.CountsByBrush(2)[0], casting);
        Assert.Equal(2, context.Instanced.Count);                        // both are drawn
    }
}
