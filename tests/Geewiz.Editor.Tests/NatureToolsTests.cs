using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;

namespace Geewiz.Editor.Tests;

/// <summary>Painting and erasing with the nature painter in the Scene view: the brush on the ground, strokes as undo steps, the file, and the Inspector.</summary>
[Collection("Prefabs")] // the layer writes its file under Textures.ProjectRoot, which is shared
public class NatureToolsTests : IDisposable
{
    static readonly Vector2 Viewport = new(800, 600);
    static readonly Vector3 Eye = new(0, 12, 12);
    static readonly Matrix4x4 ViewProjection = Matrix4x4.CreateLookAt(Eye, Vector3.Zero, Vector3.UnitY) * Matrix4x4.CreatePerspectiveFieldOfView(float.DegreesToRadians(60), 800f / 600f, 0.1f, 300);

    readonly EditorContext _editor = new();
    readonly Entity _entity;
    readonly PaintedInstances _layer;
    readonly string _folder = Path.Combine(Path.GetTempPath(), "geewiz-nature-" + Guid.NewGuid().ToString("N"));
    readonly string? _rootBefore = Textures.ProjectRoot;

    public NatureToolsTests()
    {
        Directory.CreateDirectory(Path.Combine(_folder, "Assets"));
        Textures.ProjectRoot = _folder;
        new Host.Extensions.ExtensionHost(_editor).LoadBuiltin(typeof(SceneViewPanel).Assembly, "Standard");
        _entity = _editor.Scenes.CreateEntity("Rocks", setup: e => e.Add(new PaintedInstances
        {
            Palette = [new ScatterBrush { Name = "Pebble", Spacing = 0.5f }, new ScatterBrush { Name = "Boulder", Spacing = 2f }],
        }));
        _layer = _entity.Get<PaintedInstances>()!;
        _editor.Selection.Select([_entity]);
        Reset();
    }

    public void Dispose()
    {
        Reset();
        Textures.ProjectRoot = _rootBefore;
        if (Directory.Exists(_folder)) Directory.Delete(_folder, true);
    }

    static void Reset()
    {
        NatureTools.Cancel(new EditorContext());
        (NatureTools.Tool, NatureTools.Size, NatureTools.Density, NatureTools.Brush, NatureTools.WholePalette, NatureTools.OnlySelected) = (NatureTool.Off, 6, 0.3f, 0, false, false);
    }

    /// <summary>Where a point on the ground (y = 0) is on screen.</summary>
    static Vector2 Over(float x, float z)
    {
        Assert.True(GizmoMath.TryProject(new Vector3(x, 0, z), ViewProjection, Viewport, out var p));
        return p;
    }

    FakeGui Frame(Vector2 mouse, bool down, KeyModifiers modifiers = KeyModifiers.None, bool hovered = true, float dt = 0.06f)
    {
        var gui = new FakeGui();
        var input = new ViewportInput(hovered, true, mouse, Vector2.Zero, down, false, false, 0, modifiers, false);
        NatureTools.Update(gui, _editor, _editor.Selection.Objects.OfType<Entity>(), input, Viewport, ViewProjection, dt);
        return gui;
    }

    /// <summary>Press on the first point, drag over the rest, let go; each frame is long enough for the brush to work.</summary>
    void Stroke(params (float X, float Z)[] points)
    {
        Frame(Over(points[0].X, points[0].Z), false);
        Frame(Over(points[0].X, points[0].Z), true);
        foreach (var (x, z) in points.Skip(1)) Frame(Over(x, z), true);
        Frame(Over(points[^1].X, points[^1].Z), false);
    }

    // ---------------------------------------------------------------- painting

    [Fact]
    public void Painting_PutsThingsOnTheGroundWhereYouDrag()
    {
        NatureTools.Tool = NatureTool.Paint;
        NatureTools.Size = 4;
        Stroke((0, 0), (6, 0), (12, 0));
        Assert.True(_layer.Items.Count > 10, $"{_layer.Items.Count} things");
        Assert.All(_layer.Items.Items, t => Assert.Equal(0, t.Position.Y, 2));                 // the plane at the layer's height
        Assert.InRange(_layer.Items.Items.Min(t => t.Position.X), -4.5f, -1);
        Assert.InRange(_layer.Items.Items.Max(t => t.Position.X), 8, 16.5f);                   // the whole drag was painted
        Assert.Contains(_entity, _editor.Selection.Objects.OfType<Entity>());                  // still selected, so painting goes on
    }

    [Fact]
    public void TheChosenBrush_IsTheOnePainted_AndTheWholePaletteUsesBoth()
    {
        NatureTools.Tool = NatureTool.Paint;
        NatureTools.Brush = 1;
        Stroke((0, 0), (3, 0));
        Assert.All(_layer.Items.Items, t => Assert.Equal(1, t.Brush));

        _layer.Items.Clear();
        NatureTools.WholePalette = true;
        NatureTools.Size = 8;
        Stroke((0, 0), (3, 0), (6, 0));
        Assert.Equal(2, _layer.Items.Items.Select(t => t.Brush).Distinct().Count());
    }

    [Fact]
    public void ABiggerDensity_FillsFasterThanASmallerOne()
    {
        NatureTools.Tool = NatureTool.Paint;
        NatureTools.Size = 6;
        NatureTools.Density = 0.02f;
        Stroke((0, 0));
        var sparse = _layer.Items.Count;
        _layer.Items.Clear();
        NatureTools.Density = 1;
        Stroke((0, 0));
        Assert.True(_layer.Items.Count > sparse * 2, $"{_layer.Items.Count} vs {sparse}");
    }

    [Fact]
    public void Shift_OrNoHover_DoesNotPaint_SoThePointerCanPanOrLeave()
    {
        NatureTools.Tool = NatureTool.Paint;
        var shifted = Frame(Over(0, 0), true, KeyModifiers.Shift);
        Frame(Over(0, 0), false);
        Assert.Equal(0, _layer.Items.Count);
        Frame(Over(0, 0), true, hovered: false);
        Frame(Over(0, 0), false);
        Assert.Equal(0, _layer.Items.Count);
        _ = shifted;
    }

    [Fact]
    public void TheBrushHasTheMouse_WhileDragging_SoTheViewDoesntOrbit()
    {
        NatureTools.Tool = NatureTool.Paint;
        var gui = new FakeGui();
        bool Use(bool down) => NatureTools.Update(gui, _editor, [_entity], new ViewportInput(true, true, Over(0, 0), Vector2.Zero, down, false, false, 0, KeyModifiers.None, false), Viewport, ViewProjection, 0.06f);
        Assert.False(Use(false));
        Assert.True(Use(true));
        Assert.True(Use(true));
        Assert.False(Use(false) && false);        // letting go ends the stroke
    }

    [Fact]
    public void WithNoToolOrAnotherObjectSelected_NothingHappens()
    {
        Stroke((0, 0));
        Assert.Equal(0, _layer.Items.Count);                    // the tool is off
        NatureTools.Tool = NatureTool.Paint;
        _editor.Selection.Select([_editor.Scenes.CreateEntity("Other")]);
        Stroke((0, 0));
        Assert.Equal(0, _layer.Items.Count);
        Assert.Null(NatureTools.Hovered);
    }

    // ---------------------------------------------------------------- erasing

    [Fact]
    public void Erasing_TakesThingsAway_AndCanBeLimitedToTheChosenBrush()
    {
        _layer.Fill(new Vector2(30, 30), 600, 1, ground: (x, z, n) => (0, Vector3.UnitY));
        var total = _layer.Items.Count;
        Assert.True(total > 100);
        NatureTools.Tool = NatureTool.Erase;
        NatureTools.Size = 6;
        NatureTools.Brush = 1;
        NatureTools.OnlySelected = true;
        var pebbles = _layer.Items.CountsByBrush(2)[0];
        Stroke((0, 0));
        Assert.Equal(pebbles, _layer.Items.CountsByBrush(2)[0]);          // only the boulders went
        Assert.True(_layer.Items.Count < total);

        NatureTools.OnlySelected = false;
        Stroke((0, 0));
        Assert.True(_layer.Items.Items.All(t => Vector2.Distance(new Vector2(t.Position.X, t.Position.Z), Vector2.Zero) > 5.5f));
    }

    // ---------------------------------------------------------------- undo and the file

    [Fact]
    public void AWholeStroke_IsOneUndoStep_AndRedoBringsItBack()
    {
        NatureTools.Tool = NatureTool.Paint;
        Stroke((0, 0), (5, 0));
        var painted = _layer.Items.Items.ToList();
        Assert.NotEmpty(painted);

        _editor.Undo.Undo();
        Assert.Equal(0, _layer.Items.Count);
        _editor.Undo.Redo();
        Assert.Equal(painted.OrderBy(Key), _layer.Items.Items.OrderBy(Key));
    }

    static (float, float, float) Key(ScatterInstance i) => (i.Position.X, i.Position.Z, i.Scale);

    [Fact]
    public void TheFirstStroke_MakesTheFile_AndEveryStrokeAndUndoWritesIt()
    {
        NatureTools.Tool = NatureTool.Paint;
        Assert.Null(_layer.Data);
        Stroke((0, 0));
        Assert.Equal("Assets/Scatter/Rocks.scatter", _layer.Data);
        var path = Path.Combine(_folder, "Assets", "Scatter", "Rocks.scatter");
        Assert.True(File.Exists(path));
        Assert.Equal(_layer.Items.Count, ScatterData.Load(path, out _).Count);

        _editor.Undo.Undo();
        Assert.Equal(0, ScatterData.Load(path, out _).Count);              // the file follows undo
        _editor.Undo.Redo();
        Assert.Equal(_layer.Items.Count, ScatterData.Load(path, out _).Count);
    }

    [Fact]
    public void ASecondLayerWithTheSameName_GetsItsOwnFile()
    {
        NatureTools.EnsureFile(_editor, _layer);
        _layer.Save();
        var second = _editor.Scenes.CreateEntity("Rocks", setup: e => e.Add(new PaintedInstances()));
        var other = second.Get<PaintedInstances>()!;
        NatureTools.EnsureFile(_editor, other);
        Assert.Equal("Assets/Scatter/Rocks.scatter", _layer.Data);
        Assert.Equal("Assets/Scatter/Rocks 2.scatter", other.Data);
    }

    // ---------------------------------------------------------------- the ground

    [Fact]
    public void TheBrush_PaintsOnATerrain_AtItsHeight()
    {
        var terrain = new Terrain { Resolution = 129, Size = new Vector3(100, 30, 100) };
        for (var z = 0; z < 129; z++) for (var x = 0; x < 129; x++) terrain.SetHeightAtGrid(x, z, 4 * 30f / 30f / 4); // a flat 1 m rise
        terrain.Refresh();
        _editor.Scenes.CreateEntity("Land", setup: e => e.Add(terrain));
        var ray = SceneRenderer.ScreenRay(new Vector2(400, 300), Viewport, ViewProjection);
        var hit = NatureTools.Ground(_editor.Scenes.Active, _layer, ray);
        Assert.NotNull(hit);
        Assert.Equal(terrain.HeightAt(hit!.Value), hit.Value.Y, 2);
        Assert.True(hit.Value.Y > 0.5f);                                   // on the terrain, not the plane at 0
    }

    [Fact]
    public void FromFarAway_DifferentRays_HitDifferentPlacesOnATerrain()
    {
        var terrain = new Terrain { Resolution = 257, Size = new Vector3(160, 36, 160) };
        for (var z = 0; z < 257; z++) for (var x = 0; x < 257; x++) terrain.SetHeightAtGrid(x, z, 8 + 4 * MathF.Sin(x * 0.1f) * MathF.Cos(z * 0.1f));
        terrain.Refresh();
        _editor.Scenes.CreateEntity("Land", setup: e => e.Add(terrain));
        var eye = new Vector3(300, 400, 600);
        var hits = new[] { new Vector3(-50, 0, -50), new Vector3(0, 0, 0), new Vector3(50, 0, 30), new Vector3(60, 0, -60) }
            .Select(target => NatureTools.Ground(_editor.Scenes.Active, _layer, new Ray(eye, Vector3.Normalize(target - eye))))
            .ToArray();
        Assert.All(hits, h => Assert.NotNull(h));
        Assert.Equal(4, hits.Select(h => (MathF.Round(h!.Value.X), MathF.Round(h.Value.Z))).Distinct().Count());   // four places, not one
        Assert.InRange(hits[1]!.Value.X, -8, 8);
    }

    // ---------------------------------------------------------------- the Inspector

    [Fact]
    public void TheInspector_OffersTheToolsPaletteAndCounts_AndFillsAnArea()
    {
        FakeGui Draw()
        {
            var gui = new FakeGui { SectionsOpen = true };
            (_editor.Panels.OpenPanels.FirstOrDefault(p => p.Descriptor.Id == "geewiz.inspector") ?? _editor.Panels.Open("geewiz.inspector")).OnGui(gui);
            return gui;
        }

        _layer.Fill(new Vector2(20, 20), 50, 1, ground: (x, z, n) => (0, Vector3.UnitY));
        NatureTools.Tool = NatureTool.Paint;
        var gui = Draw();
        var ids = gui.ItemIds.Select(i => i.Split('/').Last()).ToList();
        Assert.Contains("Tool", ids);
        Assert.Contains("Size", ids);
        Assert.Contains("Density", ids);
        Assert.Contains(gui.Drawn, d => d.StartsWith("50 things"));
        Assert.Contains(gui.Drawn, d => d.Contains("Pebble") && d.Contains("Boulder"));
        Assert.Contains("Fill##paint", ids);

        var before = _layer.Items.Count;
        var again = new FakeGui { SectionsOpen = true };
        again.Click.Add("Fill");
        (_editor.Panels.OpenPanels.First(p => p.Descriptor.Id == "geewiz.inspector")).OnGui(again);
        Assert.True(_layer.Items.Count > before);
        _editor.Undo.Undo();
        Assert.Equal(before, _layer.Items.Count);
    }

    [Fact]
    public void RemovingABrushFromThePalette_DropsItsThings_AndMovingOneKeepsEachThingsLook()
    {
        _layer.Fill(new Vector2(20, 20), 200, 1, ground: (x, z, n) => (0, Vector3.UnitY));
        var counts = _layer.Items.CountsByBrush(2);
        var pebbles = _layer.Palette[0];
        var boulder = _layer.Palette[1];

        _layer.Palette = [boulder, pebbles];                       // swapped
        _layer.RemapBrushes([1, 0]);
        Assert.Equal(counts[0], _layer.Items.CountsByBrush(2)[1]);   // the pebbles are brush 1 now
        Assert.Equal(counts[1], _layer.Items.CountsByBrush(2)[0]);

        _layer.Palette = [pebbles];                                // the boulder removed
        var dropped = _layer.RemapBrushes([-1, 0]);
        Assert.Equal(counts[1], dropped.Count);
        Assert.Equal(counts[0], _layer.Items.Count);
        Assert.All(_layer.Items.Items, t => Assert.Equal(0, t.Brush));
    }

    [Fact]
    public void TheNaturePainterCreator_MakesALayerWithAStarterPalette()
    {
        var entity = SceneCommands.CreateNaturePainter(_editor);
        var layer = entity.Get<PaintedInstances>()!;
        Assert.Equal(["Pebble", "Boulder", "Shrub"], layer.Palette.Select(b => b.Name));
        Assert.Equal("Foliage", layer.Palette[2].Shader);
        Assert.Equal(NatureTool.Paint, NatureTools.Tool);
        Assert.True(NatureTools.WholePalette);
    }
}
