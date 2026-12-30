using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;

namespace Geewiz.Editor.Tests;

/// <summary>Painting, erasing and generating on a grid in the Scene view, and the Grid's Inspector.</summary>
public class GridToolsTests : IDisposable
{
    static readonly Vector2 Viewport = new(800, 600);
    static readonly Vector3 Eye = new(0, 9, 5);
    static readonly Matrix4x4 ViewProjection = Matrix4x4.CreateLookAt(Eye, new Vector3(0, 0, 1), Vector3.UnitY) * Matrix4x4.CreatePerspectiveFieldOfView(float.DegreesToRadians(60), 800f / 600f, 0.1f, 200);

    readonly EditorContext _editor = new();
    readonly Entity _entity;
    readonly Grid _grid;

    public GridToolsTests()
    {
        new Host.Extensions.ExtensionHost(_editor).LoadBuiltin(typeof(SceneViewPanel).Assembly, "Standard");
        _entity = _editor.Scenes.CreateEntity("Board", setup: e => e.Add(new Grid
        {
            Palette = [new GridBrush { Name = "Grass" }, new GridBrush { Name = "Stone" }],
        }));
        _grid = _entity.Get<Grid>()!;
        _editor.Selection.Select([_entity]);
        Reset();
    }

    public void Dispose() => Reset();

    static void Reset()
    {
        GridTools.Cancel(new EditorContext());
        (GridTools.Tool, GridTools.Brush, GridTools.Rotation, GridTools.RandomBrush, GridTools.RandomRotation) = (GridTool.Off, 0, 0, false, false);
    }

    Vector2 Over(GridCell cell)
    {
        Assert.True(GizmoMath.TryProject(_grid.CellToWorld(cell), ViewProjection, Viewport, out var p));
        return p;
    }

    FakeGui Frame(Vector2 mouse, bool down, KeyModifiers modifiers = KeyModifiers.None, bool hovered = true, params string[] keys)
    {
        var gui = new FakeGui();
        foreach (var key in keys) gui.Keys.Add(key);
        var input = new ViewportInput(hovered, true, mouse, Vector2.Zero, down, false, false, 0, modifiers, false);
        GridTools.Update(gui, _editor, _editor.Selection.Objects.OfType<Entity>(), input, Viewport, ViewProjection);
        return gui;
    }

    /// <summary>Press on the first cell, drag over the rest, let go.</summary>
    void Stroke(params GridCell[] cells)
    {
        Frame(Over(cells[0]), false);
        Frame(Over(cells[0]), true);
        foreach (var cell in cells.Skip(1)) Frame(Over(cell), true);
        Frame(Over(cells[^1]), false);
    }

    static readonly GridCell A = new(0, 0), B = new(1, 0), C = new(2, 0), D = new(2, 1);

    // ---------------------------------------------------------------- painting

    [Fact]
    public void Painting_FillsTheCellsDraggedOver_AndLeavesTheGridSelected()
    {
        GridTools.Tool = GridTool.Paint;
        Stroke(A, B, C, D);

        Assert.All(new[] { A, B, C, D }, c => Assert.True(_grid.IsOccupied(c)));
        Assert.Equal(4, _grid.Tiles.Count());
        Assert.Contains(_entity, _editor.Selection.Objects.OfType<Entity>());        // still the grid, so painting can go on
        Assert.Equal(1, _editor.Selection.Objects.Count());
        Assert.Equal("Grass", _grid.TileAt(A)!.Entity!.Name.Split(' ')[0]);
    }

    [Fact]
    public void AWholeStroke_IsOneUndoStep()
    {
        GridTools.Tool = GridTool.Paint;
        Stroke(A, B, C);
        Assert.Equal(3, _grid.Tiles.Count());

        _editor.Undo.Undo();
        Assert.Empty(_grid.Tiles);
        Assert.Empty(_entity.Children);

        _editor.Undo.Redo();
        Assert.Equal(3, _grid.Tiles.Count());
        Assert.True(_grid.IsOccupied(C));
    }

    [Fact]
    public void ADragOverTheSameCellTwice_PaintsItOnce()
    {
        GridTools.Tool = GridTool.Paint;
        Stroke(A, B, A, B, A);
        Assert.Equal(2, _grid.Tiles.Count());
    }

    [Fact]
    public void PaintingTheSelectedBrush_AndItsTurn()
    {
        GridTools.Tool = GridTool.Paint;
        GridTools.Brush = 1;
        GridTools.Rotation = 2;
        Stroke(A);

        var tile = _grid.TileAt(A)!;
        Assert.Equal(1, tile.Brush);
        Assert.Equal(2, tile.Rotation);
        Assert.StartsWith("Stone", tile.Entity!.Name);
        Assert.Equal(180, MathF.Abs(tile.Entity.Transform.Rotation.Y), 1);
    }

    [Fact]
    public void PaintingOverATile_ReplacesIt_AndUndoBringsTheOldOneBack()
    {
        GridTools.Tool = GridTool.Paint;
        Stroke(A);
        var first = _grid.Get(A)!;
        GridTools.Brush = 1;
        Stroke(A);
        var second = _grid.Get(A)!;
        Assert.NotSame(first, second);
        Assert.Single(_grid.Tiles);

        _editor.Undo.Undo();
        Assert.Same(first, _grid.Get(A));
        Assert.Single(_grid.Tiles);
    }

    [Fact]
    public void PaintingTheSameThingAgain_ChangesNothing()
    {
        GridTools.Tool = GridTool.Paint;
        Stroke(A);
        var before = _editor.Undo.UndoEntries.Count;
        var tile = _grid.Get(A);
        Stroke(A);
        Assert.Same(tile, _grid.Get(A));
        Assert.Equal(before, _editor.Undo.UndoEntries.Count);       // nothing to undo, so no step
    }

    [Fact]
    public void RandomBrush_UsesTheWholePalette()
    {
        GridTools.Tool = GridTool.Paint;
        GridTools.RandomBrush = true;
        GridTools.NewSeed();
        Frame(Over(A), false);
        Frame(Over(A), true);
        for (var row = 0; row < 6; row++)
            for (var column = 0; column < 8; column++) Frame(Over(new GridCell(column, row)), true);
        Frame(Over(A), false);

        Assert.True(_grid.Tiles.Count() > 30);
        Assert.Equal(2, _grid.Tiles.Select(t => t.Brush).Distinct().Count());
    }

    [Fact]
    public void RandomRotation_TurnsTilesDifferently()
    {
        GridTools.Tool = GridTool.Paint;
        GridTools.RandomRotation = true;
        Frame(Over(A), false);
        Frame(Over(A), true);
        for (var row = 0; row < 6; row++)
            for (var column = 0; column < 8; column++) Frame(Over(new GridCell(column, row)), true);
        Frame(Over(A), false);
        Assert.True(_grid.Tiles.Select(t => t.Rotation).Distinct().Count() >= 3);
    }

    [Fact]
    public void R_TurnsTheBrush_ThroughAFullCircle()
    {
        GridTools.Tool = GridTool.Paint;
        Frame(Over(A), false, keys: "R");
        Assert.Equal(1, GridTools.Rotation);
        for (var i = 0; i < 3; i++) Frame(Over(A), false, keys: "R");
        Assert.Equal(0, GridTools.Rotation);                          // four quarter turns: back round
    }

    [Fact]
    public void WithTheToolOff_OrShiftHeld_OrOutsideTheView_NothingIsPainted()
    {
        Stroke(A, B);
        Assert.Empty(_grid.Tiles);

        GridTools.Tool = GridTool.Paint;
        Frame(Over(A), false, KeyModifiers.Shift);
        Frame(Over(A), true, KeyModifiers.Shift);
        Frame(Over(B), true, KeyModifiers.Shift);
        Frame(Over(B), false, KeyModifiers.Shift);
        Assert.Empty(_grid.Tiles);

        Frame(Over(A), false, hovered: false);
        Frame(Over(A), true, hovered: false);
        Frame(Over(A), false, hovered: false);
        Assert.Empty(_grid.Tiles);
    }

    [Fact]
    public void TheBrush_HasTheMouseWhilePainting_ButNotOtherwise()
    {
        GridTools.Tool = GridTool.Paint;
        var gui = new FakeGui();
        bool Used(bool down, Vector2 mouse) =>
            GridTools.Update(gui, _editor, [_entity], new ViewportInput(true, true, mouse, Vector2.Zero, down, false, false, 0, KeyModifiers.None, false), Viewport, ViewProjection);

        Assert.False(Used(false, Over(A)));
        Assert.True(Used(true, Over(A)));         // pressed: the view shouldn't orbit
        Assert.True(Used(true, Over(B)));
        Assert.True(Used(false, Over(B)));        // letting go commits
        Assert.False(Used(false, Over(B)));
    }

    [Fact]
    public void TheCellUnderTheMouse_LightsUp()
    {
        GridTools.Tool = GridTool.Paint;
        var gui = Frame(Over(C), false);
        Assert.Equal(C, GridTools.Hovered);
        Assert.True(gui.OverlayShapes >= 2);       // its fill and outline
        GridTools.Tool = GridTool.Off;
        Assert.Equal(0, Frame(Over(C), false).OverlayShapes);
    }

    [Fact]
    public void TheRouteTool_ShowsTheWay_AndChangesNothing()
    {
        for (var x = 0; x < 3; x++) for (var y = 0; y < 2; y++) _grid.Place(new(x, y), x == 1 && y == 0 ? 1 : 0);
        _grid.Palette[1].Walkable = false;
        GridTools.Tool = GridTool.Route;
        var before = _editor.Undo.UndoEntries.Count;
        Assert.Null(GridTools.RouteText);
        Stroke(new(0, 0), new(2, 0));
        Assert.Equal([new(0, 0), new(0, 1), new(1, 1), new(2, 1), new(2, 0)], GridTools.RoutePath!);
        Assert.Contains("4 steps, cost 4", GridTools.RouteText);
        Assert.Equal(["4"], Frame(Vector2.Zero, false).OverlayLabels);
        Stroke(new(0, 0), new(1, 0));
        Assert.Equal("No way there.", GridTools.RouteText);
        Assert.Equal(6, _grid.Tiles.Count());
        Assert.Equal(before, _editor.Undo.UndoEntries.Count);
        GridTools.Tool = GridTool.Off;
        Frame(Vector2.Zero, false);
        Assert.Null(GridTools.RoutePath);
    }

    [Fact]
    public void DeselectingTheGrid_StopsTheTool_AndKeepsWhatWasPainted()
    {
        GridTools.Tool = GridTool.Paint;
        Frame(Over(A), false);
        Frame(Over(A), true);
        Frame(Over(B), true);
        _editor.Selection.Clear();
        Frame(Over(B), true);                       // a frame later, nothing selected: the stroke is committed
        Assert.Equal(2, _grid.Tiles.Count());
        _editor.Undo.Undo();
        Assert.Empty(_grid.Tiles);
    }

    // ---------------------------------------------------------------- erasing and boxes

    [Fact]
    public void Erasing_RemovesTheTilesDraggedOver_AndUndoRestoresThose()
    {
        GridTools.Tool = GridTool.Paint;
        Stroke(A, B, C, D);
        var kept = _grid.Get(D)!;
        var erased = _grid.Get(B)!;

        GridTools.Tool = GridTool.Erase;
        Stroke(A, B, C);
        Assert.Equal([D], _grid.Tiles.Select(t => t.Cell));
        Assert.Same(kept, _grid.Get(D));

        _editor.Undo.Undo();
        Assert.Same(erased, _grid.Get(B));
        Assert.Equal(4, _grid.Tiles.Count());
    }

    [Fact]
    public void ABox_FillsTheRectangleBetweenWhereYouPressedAndLetGo()
    {
        GridTools.Tool = GridTool.Box;
        var from = new GridCell(1, 1);
        var to = new GridCell(4, 3);
        Frame(Over(from), false);
        Frame(Over(from), true);
        Frame(Over(new GridCell(3, 2)), true);
        Assert.Empty(_grid.Tiles);                      // nothing until you let go
        Frame(Over(to), true);
        Frame(Over(to), false);

        Assert.Equal(4 * 3, _grid.Tiles.Count());
        Assert.True(_grid.IsOccupied(new GridCell(4, 1)));
        Assert.False(_grid.IsOccupied(new GridCell(5, 1)));
        _editor.Undo.Undo();
        Assert.Empty(_grid.Tiles);
    }

    [Fact]
    public void ABoxOnAHexGrid_LooksLikeARectangle()
    {
        _grid.Shape = GridShape.Hex;
        GridTools.Tool = GridTool.Box;
        var from = _grid.FromOffset(0, 0);
        var to = _grid.FromOffset(3, 2);
        Frame(Over(from), false);
        Frame(Over(from), true);
        Frame(Over(to), true);
        Frame(Over(to), false);
        Assert.Equal(4 * 3, _grid.Tiles.Count());
        Assert.Equal(12, GridTools.Box(_grid, from, to).Distinct().Count());
    }

    // ---------------------------------------------------------------- generating and clearing

    [Fact]
    public void Generating_FillsTheAreaInOneUndoStep_AndKeepsTheSelection()
    {
        var made = GridEdit.Generate(_editor, _grid, _grid.Rectangle(5, 4), GridPattern.Random, 0, seed: 4, density: 1, randomRotation: false, replace: true);
        Assert.Equal(20, made);
        Assert.Equal(20, _grid.Tiles.Count());
        Assert.Contains(_entity, _editor.Selection.Objects.OfType<Entity>());

        _editor.Undo.Undo();
        Assert.Empty(_grid.Tiles);
        _editor.Undo.Redo();
        Assert.Equal(20, _grid.Tiles.Count());
    }

    [Fact]
    public void WithReplaceOff_ExistingTilesAreLeft()
    {
        GridTools.Tool = GridTool.Paint;
        Stroke(A);
        var existing = _grid.Get(A);

        var made = GridEdit.Generate(_editor, _grid, _grid.Rectangle(2, 1), GridPattern.Solid, 1, 1, 1, false, replace: false);

        Assert.Equal(1, made);
        Assert.Same(existing, _grid.Get(A));
        Assert.Equal(2, _grid.Tiles.Count());
    }

    [Fact]
    public void Clearing_RemovesTilesAndCanBeUndone()
    {
        GridEdit.Generate(_editor, _grid, _grid.Rectangle(3, 3), GridPattern.Solid, 0, 1, 1, false, true);
        Assert.Equal(2, GridEdit.Clear(_editor, _grid, [A, B, new GridCell(9, 9)]));
        Assert.Equal(7, _grid.Tiles.Count());
        Assert.Equal(7, GridEdit.Clear(_editor, _grid));
        Assert.Empty(_grid.Tiles);
        _editor.Undo.Undo();
        Assert.Equal(7, _grid.Tiles.Count());
        _editor.Undo.Undo();
        Assert.Equal(9, _grid.Tiles.Count());
    }

    [Fact]
    public void HandMadeChildren_AreLeftAloneByClearAll_ExceptTiles()
    {
        var scenery = _editor.Scenes.CreateEntity("Sign", _entity);
        GridEdit.Generate(_editor, _grid, _grid.Rectangle(2, 2), GridPattern.Solid, 0, 1, 1, false, true);
        GridEdit.Clear(_editor, _grid);
        Assert.Same(scenery, Assert.Single(_entity.Children));
    }

    // ---------------------------------------------------------------- the Inspectors

    FakeGui Inspect(Action<FakeGui>? setup = null)
    {
        _editor.Selection.Select([_entity]);
        var gui = new FakeGui { SectionsOpen = true };
        setup?.Invoke(gui);
        var panel = _editor.Panels.OpenPanels.FirstOrDefault(p => p.Descriptor.Id == "geewiz.inspector") ?? _editor.Panels.Open("geewiz.inspector");
        panel.OnGui(gui);
        return gui;
    }

    [Fact]
    public void ThePaintChoice_TurnsTheToolOnAndOff()
    {
        Inspect(g => g.Segments["Paint"] = (int)GridTool.Erase);
        Assert.Equal(GridTool.Erase, GridTools.Tool);
        Inspect(g => g.Segments["Paint"] = (int)GridTool.Off);
        Assert.Equal(GridTool.Off, GridTools.Tool);
    }

    [Fact]
    public void BrushSettings_AreShownOnlyWhilePainting()
    {
        var off = Inspect();
        Assert.DoesNotContain("Random brush", off.Drawn);
        GridTools.Tool = GridTool.Paint;
        var on = Inspect();
        Assert.Contains("Random brush", on.Drawn);
        Assert.Contains("Random rotation", on.Drawn);
    }

    [Fact]
    public void TheCards_ChooseTheBrush()
    {
        var gui = Inspect(g => g.CanvasClicks.Add("brush1"));
        Assert.Equal(1, GridTools.Brush);
        Assert.Equal(GridTool.Paint, GridTools.Tool);               // choosing one to paint with turns painting on
        Assert.Contains("Stone", gui.Drawn.Concat(gui.OverlayLabels));
    }

    [Fact]
    public void ABrushCanBeAddedAndRemoved_Undoably()
    {
        Inspect(g => g.Click.Add("Add Brush"));
        Assert.Equal(3, _grid.Palette.Count);
        Assert.Equal(2, GridTools.Brush);                           // the new one is chosen
        _editor.Undo.Undo();
        Assert.Equal(2, _grid.Palette.Count);

        GridTools.Brush = 0;
        Inspect(g => g.Click.Add("Remove Brush"));
        Assert.Equal(["Stone"], _grid.Palette.Select(b => b.Name));
        _editor.Undo.Undo();
        Assert.Equal(["Grass", "Stone"], _grid.Palette.Select(b => b.Name));
    }

    [Fact]
    public void TheGenerateButton_UsesThePatternAndAreaChosen()
    {
        Inspect(g => g.Click.Add("Generate"));
        Assert.Equal(_grid.Columns * _grid.Rows, _grid.Tiles.Count());

        var gui = Inspect(g => g.Click.Add("Clear All"));
        Assert.Empty(_grid.Tiles);
        Assert.Contains(gui.Drawn, t => t.StartsWith("Removed"));
    }

    [Fact]
    public void TheInspector_ShowsWhatDependsOnTheShape()
    {
        var square = Inspect();
        Assert.Contains("Diagonals", square.Drawn);
        Assert.DoesNotContain("Orientation", square.Drawn);

        _grid.Shape = GridShape.Hex;
        var hex = Inspect();
        Assert.Contains("Orientation", hex.Drawn);
        Assert.DoesNotContain("Diagonals", hex.Drawn);
        Assert.Contains(hex.Drawn, t => t.Contains("tile"));
    }

    [Fact]
    public void ATilesInspector_NamesItsCell_AndPutsItBack()
    {
        GridEdit.Generate(_editor, _grid, [A], GridPattern.Solid, 1, 1, 1, false, true);
        var tile = _grid.Get(A)!;
        tile.Transform.Position = new Vector3(5, 0, 5);
        _editor.Selection.Select([tile]);
        var panel = _editor.Panels.OpenPanels.FirstOrDefault(p => p.Descriptor.Id == "geewiz.inspector") ?? _editor.Panels.Open("geewiz.inspector");

        var gui = new FakeGui { SectionsOpen = true };
        gui.Click.Add("Move to Its Cell");
        panel.OnGui(gui);

        Assert.Contains(gui.Drawn, t => t.Contains("Cell (0, 0)") && t.Contains("Stone"));
        Assert.Equal(Vector3.Zero, tile.Transform.Position);
        _editor.Undo.Undo();
        Assert.Equal(new Vector3(5, 0, 5), tile.Transform.Position);
    }

    [Theory]
    [InlineData(GridShape.Square)]
    [InlineData(GridShape.Hex)]
    public void TheMenuItems_MakeAGridReadyToPaint(GridShape shape)
    {
        var entity = SceneCommands.CreateGrid(_editor, shape);
        var grid = entity.Get<Grid>()!;
        Assert.Equal(shape, grid.Shape);
        Assert.Equal(2, grid.Palette.Count);
        Assert.Equal(GridTool.Paint, GridTools.Tool);
    }
}
