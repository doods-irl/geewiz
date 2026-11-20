using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>Square and hexagonal grids: where cells are, who their neighbours are, what's in them, and generating fills.</summary>
public class GridTests
{
    static Grid Make(GridShape shape = GridShape.Square, HexOrientation orientation = HexOrientation.PointyTop, GridPlane plane = GridPlane.XZ, float size = 1, bool diagonals = false) =>
        new() { Shape = shape, Orientation = orientation, Plane = plane, CellSize = size, Diagonals = diagonals };

    static (Scene Scene, Entity Entity, Grid Grid) InScene(Grid? grid = null)
    {
        var scene = new Scene();
        var entity = new Entity { Name = "Board" };
        grid ??= Make();
        entity.Add(grid);
        scene.Attach(entity, null);
        return (scene, entity, grid);
    }

    // ---------------------------------------------------------------- where cells are

    [Fact]
    public void SquareCells_AreCentredOnWholeNumbers_ScaledByTheCellSize()
    {
        var grid = Make(size: 2);
        Assert.Equal(Vector3.Zero, grid.CellToLocal(new GridCell(0, 0)));
        Assert.Equal(new Vector3(4, 0, 6), grid.CellToLocal(new GridCell(2, 3)));
        Assert.Equal(new GridCell(2, 3), grid.LocalToCell(new Vector3(4.9f, 5, 5.2f)));  // how high it is doesn't matter
        Assert.Equal(new GridCell(0, 0), grid.LocalToCell(new Vector3(0.99f, 0, -0.99f)));
        Assert.Equal(new GridCell(1, -1), grid.LocalToCell(new Vector3(1.01f, 0, -1.01f)));
        Assert.Equal(new GridCell(-2, 0), grid.LocalToCell(new Vector3(-4, 0, 0)));
    }

    public static IEnumerable<object[]> Layouts() =>
    [
        [GridShape.Square, HexOrientation.PointyTop, GridPlane.XZ],
        [GridShape.Square, HexOrientation.PointyTop, GridPlane.XY],
        [GridShape.Square, HexOrientation.PointyTop, GridPlane.YZ],
        [GridShape.Hex, HexOrientation.PointyTop, GridPlane.XZ],
        [GridShape.Hex, HexOrientation.FlatTop, GridPlane.XZ],
        [GridShape.Hex, HexOrientation.PointyTop, GridPlane.XY],
        [GridShape.Hex, HexOrientation.FlatTop, GridPlane.YZ],
    ];

    [Theory]
    [MemberData(nameof(Layouts))]
    public void ACellsCentre_IsInThatCell_AndSoAreNearbyPoints(GridShape shape, HexOrientation orientation, GridPlane plane)
    {
        var grid = Make(shape, orientation, plane, size: 1.5f);
        var inPlane = grid.Axes;
        foreach (var cell in grid.Range(new GridCell(0, 0), 5))
        {
            var centre = grid.CellToLocal(cell);
            Assert.Equal(cell, grid.LocalToCell(centre));
            Assert.Equal(0, Vector3.Dot(centre, inPlane.Normal), 4);                     // it lies in the grid's plane
            var nudged = centre + (inPlane.U * 0.2f + inPlane.V * -0.15f) * 1.5f;       // well inside any cell
            Assert.Equal(cell, grid.LocalToCell(nudged + inPlane.Normal * 3));
        }
    }

    [Fact]
    public void HexNeighbours_AreOneCellSizeAway_ForEitherOrientation()
    {
        foreach (var orientation in new[] { HexOrientation.PointyTop, HexOrientation.FlatTop })
        {
            var grid = Make(GridShape.Hex, orientation, size: 2);
            var centre = new GridCell(1, -2);
            var neighbours = grid.Neighbors(centre).ToList();
            Assert.Equal(6, neighbours.Count);
            Assert.All(neighbours, n => Assert.Equal(2, Vector3.Distance(grid.CellToLocal(centre), grid.CellToLocal(n)), 3));
        }
    }

    [Fact]
    public void PointyHexRows_SitSideBySide_FlatHexColumnsDo()
    {
        var pointy = Make(GridShape.Hex, HexOrientation.PointyTop);
        Assert.Equal(pointy.CellToLocal(new GridCell(0, 0)).Z, pointy.CellToLocal(new GridCell(3, 0)).Z, 4);   // along a row
        Assert.Equal(1, pointy.CellToLocal(new GridCell(1, 0)).X, 4);
        var flat = Make(GridShape.Hex, HexOrientation.FlatTop);
        Assert.Equal(flat.CellToLocal(new GridCell(0, 0)).X, flat.CellToLocal(new GridCell(0, 3)).X, 4);       // down a column
        Assert.Equal(1, flat.CellToLocal(new GridCell(0, 1)).Z, 4);
    }

    [Fact]
    public void ACellsCorners_FormItsOutline()
    {
        var square = Make(size: 2);
        Assert.Equal([new Vector3(-1, 0, -1), new(1, 0, -1), new(1, 0, 1), new(-1, 0, 1)], square.CornersLocal(new GridCell(0, 0)));

        var hex = Make(GridShape.Hex, size: 2);
        var corners = hex.CornersLocal(new GridCell(0, 0));
        Assert.Equal(6, corners.Length);
        Assert.All(corners, c => Assert.Equal(2 / MathF.Sqrt(3), c.Length(), 3));
        // Neighbours share an edge: two corners the same.
        var next = hex.CornersLocal(new GridCell(1, 0));
        Assert.Equal(2, corners.Count(c => next.Any(n => Vector3.Distance(c, n) < 1e-3f)));
        // Pointy: a corner straight up the grid's V axis (Z); flat: one straight along U (X).
        Assert.Contains(corners, c => MathF.Abs(c.X) < 1e-4f && MathF.Abs(c.Z) > 1);
        var flat = Make(GridShape.Hex, HexOrientation.FlatTop, size: 2).CornersLocal(new GridCell(0, 0));
        Assert.Contains(flat, c => MathF.Abs(c.Z) < 1e-4f && MathF.Abs(c.X) > 1);
    }

    [Fact]
    public void TheGridsTransform_CarriesCellsIntoTheWorld_AndBack()
    {
        var (_, entity, grid) = InScene(Make(size: 2));
        entity.Transform.Position = new Vector3(10, 1, -4);
        entity.Transform.Rotation = new Vector3(0, 90, 0);

        var world = grid.CellToWorld(new GridCell(1, 0));
        Assert.Equal(2, Vector3.Distance(world, grid.CellToWorld(new GridCell(0, 0))), 3);
        Assert.Equal(new GridCell(1, 0), grid.WorldToCell(world + new Vector3(0, 5, 0)));
        Assert.Equal(new GridCell(-3, 2), grid.WorldToCell(grid.CellToWorld(new GridCell(-3, 2))));
    }

    [Fact]
    public void ARayThroughTheGridsPlane_FindsTheCellItHits()
    {
        var (_, entity, grid) = InScene(Make(size: 1));
        entity.Transform.Position = new Vector3(0, 2, 0);
        var ray = new Ray(new Vector3(3.2f, 8, -1.9f), -Vector3.UnitY);
        Assert.Equal(new GridCell(3, -2), grid.RayToCell(ray));
        Assert.Null(grid.RayToCell(new Ray(new Vector3(0, 8, 0), Vector3.UnitX)));      // parallel to the grid
        Assert.Null(grid.RayToCell(new Ray(new Vector3(0, -8, 0), -Vector3.UnitY)));    // pointing away from it
    }

    // ---------------------------------------------------------------- neighbours and shapes

    [Fact]
    public void SquareNeighbours_AreFour_OrEightWithDiagonals()
    {
        Assert.Equal(4, Make().Neighbors(new GridCell(0, 0)).Count());
        var diagonals = Make(diagonals: true);
        Assert.Equal(8, diagonals.Neighbors(new GridCell(0, 0)).Distinct().Count());
        Assert.Contains(new GridCell(1, 1), diagonals.Neighbors(new GridCell(0, 0)));
    }

    [Fact]
    public void Distance_CountsSteps()
    {
        var square = Make();
        Assert.Equal(7, square.Distance(new GridCell(0, 0), new GridCell(3, -4)));
        Assert.Equal(4, Make(diagonals: true).Distance(new GridCell(0, 0), new GridCell(3, -4)));
        var hex = Make(GridShape.Hex);
        Assert.Equal(1, hex.Distance(new GridCell(0, 0), new GridCell(1, -1)));
        Assert.Equal(2, hex.Distance(new GridCell(0, 0), new GridCell(1, 1)));
        Assert.Equal(hex.Distance(new GridCell(2, -3), new GridCell(-1, 4)), hex.Distance(new GridCell(-1, 4), new GridCell(2, -3)));
    }

    [Theory]
    [InlineData(GridShape.Hex, false, 1, 7)]
    [InlineData(GridShape.Hex, false, 2, 19)]
    [InlineData(GridShape.Hex, false, 3, 37)]
    [InlineData(GridShape.Square, false, 2, 13)]   // a diamond
    [InlineData(GridShape.Square, true, 2, 25)]    // a square
    public void Range_IsTheCellsWithinSteps(GridShape shape, bool diagonals, int steps, int expected)
    {
        var grid = Make(shape, diagonals: diagonals);
        Assert.Equal(expected, grid.Range(new GridCell(3, -2), steps).Count());
    }

    [Fact]
    public void Ring_IsTheCellsExactlyThatFarAway()
    {
        var hex = Make(GridShape.Hex);
        Assert.Equal(6, hex.Ring(new GridCell(0, 0), 1).Count());
        Assert.Equal(18, hex.Ring(new GridCell(0, 0), 3).Count());
        Assert.Equal([new GridCell(2, 2)], hex.Ring(new GridCell(2, 2), 0));
        Assert.All(hex.Ring(new GridCell(1, 1), 4), c => Assert.Equal(4, hex.Distance(new GridCell(1, 1), c)));
    }

    [Theory]
    [InlineData(GridShape.Square, false)]
    [InlineData(GridShape.Square, true)]
    [InlineData(GridShape.Hex, false)]
    public void ALine_StepsFromOneCellToTheOther_OneNeighbourAtATime(GridShape shape, bool diagonals)
    {
        var grid = Make(shape, diagonals: diagonals);
        foreach (var (a, b) in new[] { (new GridCell(0, 0), new GridCell(5, 2)), (new GridCell(3, -4), new GridCell(-2, 3)), (new GridCell(0, 0), new GridCell(0, 6)) })
        {
            var line = grid.Line(a, b);
            Assert.Equal(a, line[0]);
            Assert.Equal(b, line[^1]);
            Assert.Equal(grid.Distance(a, b) + 1, line.Count);
            for (var i = 1; i < line.Count; i++) Assert.Equal(1, grid.Distance(line[i - 1], line[i]));
        }
    }

    [Theory]
    [InlineData(GridShape.Square, HexOrientation.PointyTop)]
    [InlineData(GridShape.Hex, HexOrientation.PointyTop)]
    [InlineData(GridShape.Hex, HexOrientation.FlatTop)]
    public void Rectangles_LookLikeRectangles_AndConvertBothWays(GridShape shape, HexOrientation orientation)
    {
        var grid = Make(shape, orientation);
        var cells = grid.Rectangle(5, 4).ToList();
        Assert.Equal(20, cells.Count);
        Assert.Equal(20, cells.Distinct().Count());
        for (var row = 0; row < 4; row++)
            for (var column = 0; column < 5; column++)
            {
                var cell = grid.FromOffset(column, row);
                Assert.Equal((column, row), grid.ToOffset(cell));
            }
        // As a block it is as wide and tall as 5 by 4 cells (give or take a half cell on a hex grid), whatever the axial numbers.
        var positions = cells.Select(grid.CellToLocal).ToList();
        var width = positions.Max(p => p.X) - positions.Min(p => p.X);
        var depth = positions.Max(p => p.Z) - positions.Min(p => p.Z);
        if (shape == GridShape.Square) Assert.Equal((4f, 3f), (width, depth));
        else if (orientation == HexOrientation.PointyTop) Assert.True(width is >= 4 and <= 4.5f && MathF.Abs(depth - 3 * 0.866f) < 0.01f);
        else Assert.True(depth is >= 3 and <= 3.5f && MathF.Abs(width - 4 * 0.866f) < 0.01f);
    }

    // ---------------------------------------------------------------- what is in the cells

    [Fact]
    public void Placing_PutsAnObjectInTheCell_AsAChildOfTheGrid()
    {
        var (_, entity, grid) = InScene(Make(size: 2));
        grid.Palette = [new GridBrush { Name = "Grass" }, new GridBrush { Name = "Stone", Color = new Vector4(0.5f, 0.5f, 0.5f, 1) }];

        var tile = grid.Place(new GridCell(2, 3), 1, rotation: 1)!;

        Assert.Same(entity, tile.Parent);
        Assert.Equal(new Vector3(4, 0, 6), tile.Transform.Position);
        Assert.Equal(new GridCell(2, 3), tile.Get<GridTile>()!.Cell);
        Assert.Equal(1, tile.Get<GridTile>()!.Brush);
        Assert.Equal(1, tile.Get<GridTile>()!.Rotation);
        Assert.Equal(90, tile.Transform.Rotation.Y, 1);                                  // a quarter turn, about up
        Assert.Contains("Stone", tile.Name);
        Assert.Same(tile, grid.Get(new GridCell(2, 3)));
        Assert.True(grid.IsOccupied(new GridCell(2, 3)));
        Assert.False(grid.IsOccupied(new GridCell(0, 0)));
        Assert.Equal(new Vector4(0.5f, 0.5f, 0.5f, 1), tile.Get<MeshRenderer>()!.Color);
    }

    [Fact]
    public void APlainBlock_FitsItsCell_WithAThinGap()
    {
        var (_, _, grid) = InScene(Make(size: 3));
        var tile = grid.Place(new GridCell(0, 0), 0)!;
        Assert.Equal(3 * 0.96f, tile.Transform.Scale.X, 3);
        Assert.Equal(0.2f, tile.Transform.Scale.Y, 3);
        Assert.Equal(PrimitiveShape.Cube, tile.Get<MeshRenderer>()!.Shape);
    }

    [Fact]
    public void OnAHexGrid_PlainBlocksAreHexagons_TurnedForFlatTops()
    {
        var (_, _, pointy) = InScene(Make(GridShape.Hex));
        Assert.Equal(PrimitiveShape.Hexagon, pointy.Place(new GridCell(0, 0), 0)!.Get<MeshRenderer>()!.Shape);
        Assert.Equal(0, pointy.Get(new GridCell(0, 0))!.Transform.Rotation.Y, 1);

        var (_, _, flat) = InScene(Make(GridShape.Hex, HexOrientation.FlatTop));
        Assert.Equal(30, flat.Place(new GridCell(0, 0), 0)!.Transform.Rotation.Y, 1);
    }

    [Fact]
    public void Placing_ReplacesWhatWasThere()
    {
        var (scene, entity, grid) = InScene();
        var first = grid.Place(new GridCell(1, 1), 0)!;
        var second = grid.Place(new GridCell(1, 1), 0)!;

        Assert.NotSame(first, second);
        Assert.Same(second, grid.Get(new GridCell(1, 1)));
        Assert.Single(grid.Tiles.Where(t => t.Cell == new GridCell(1, 1)));
    }

    [Fact]
    public void Clearing_EmptiesTheCell()
    {
        var (_, _, grid) = InScene();
        grid.Place(new GridCell(1, 1), 0);
        grid.Clear(new GridCell(1, 1));
        Assert.Null(grid.Get(new GridCell(1, 1)));
        Assert.Empty(grid.Tiles);
    }

    [Fact]
    public void TilesMadeByHand_AreFoundToo_AndLookupsFollowTheirChanges()
    {
        var (scene, entity, grid) = InScene();
        var hand = new Entity { Name = "Chest" };
        hand.Add(new GridTile { X = 4, Y = -1 });
        hand.Add(new Collider());
        scene.Attach(hand, entity);

        Assert.Same(hand, grid.Get(new GridCell(4, -1)));
        Assert.NotNull(grid.Get<Collider>(new GridCell(4, -1)));
        Assert.Null(grid.Get<Rigidbody>(new GridCell(4, -1)));

        hand.Get<GridTile>()!.Cell = new GridCell(0, 0);   // moved: the old cell is empty and the new one isn't
        Assert.Null(grid.Get(new GridCell(4, -1)));
        Assert.Same(hand, grid.Get(new GridCell(0, 0)));
    }

    [Fact]
    public void ABrushWithAMissingPrefab_FallsBackToABlock()
    {
        var (_, _, grid) = InScene();
        grid.Palette = [new GridBrush { Name = "Tree", Prefab = "Assets/Nowhere/Tree.prefab" }];
        var tile = grid.Place(new GridCell(0, 0), 0);
        Assert.NotNull(tile?.Get<MeshRenderer>());
    }

    [Fact]
    public void RandomPicks_FollowTheBrushWeights()
    {
        var grid = Make();
        grid.Palette = [new GridBrush { Weight = 1 }, new GridBrush { Weight = 3 }, new GridBrush { Weight = 0 }];
        Assert.Equal(0, grid.PickBrush(0.1f));
        Assert.Equal(1, grid.PickBrush(0.3f));
        Assert.Equal(1, grid.PickBrush(0.99f));
        Assert.All(Enumerable.Range(0, 100), i => Assert.NotEqual(2, grid.PickBrush(i / 100f)));   // never the zero-weight one
    }

    [Fact]
    public void AGridAndItsTiles_SurviveSaving()
    {
        var (scene, _, grid) = InScene(Make(GridShape.Hex, HexOrientation.FlatTop, GridPlane.XZ, size: 2.5f));
        grid.Columns = 7;
        grid.Palette = [new GridBrush { Name = "Sand", Color = new Vector4(1, 0.9f, 0.5f, 1), Weight = 2, Thickness = 0.4f }];
        grid.Place(new GridCell(2, -1), 0, 3);

        var copy = SceneFile.Copy(scene);
        var again = copy.All().First(e => e.Name == "Board").Get<Grid>()!;

        Assert.Equal(GridShape.Hex, again.Shape);
        Assert.Equal(HexOrientation.FlatTop, again.Orientation);
        Assert.Equal(2.5f, again.CellSize);
        Assert.Equal(7, again.Columns);
        Assert.Equal("Sand", again.Palette[0].Name);
        Assert.Equal(2, again.Palette[0].Weight);
        Assert.Equal(0.4f, again.Palette[0].Thickness);
        Assert.NotNull(again.Get(new GridCell(2, -1)));
        Assert.Equal(3, again.TileAt(new GridCell(2, -1))!.Rotation);
    }

    // ---------------------------------------------------------------- the hexagon block

    [Fact]
    public void TheHexagonBlock_IsOneUnitAcrossItsFlatSides_AndFacesOutward()
    {
        var mesh = Primitives.Get(PrimitiveShape.Hexagon);
        Assert.Equal(0.5f, mesh.Bounds.Max.X, 3);
        Assert.Equal(-0.5f, mesh.Bounds.Min.X, 3);
        Assert.Equal(0.5f, mesh.Bounds.Max.Y, 3);
        Assert.Equal(1 / MathF.Sqrt(3), mesh.Bounds.Max.Z, 3);                              // corners point along Z
        for (var i = 0; i < mesh.Indices.Count; i += 3)
        {
            var (a, b, c) = (mesh.Positions[(int)mesh.Indices[i]], mesh.Positions[(int)mesh.Indices[i + 1]], mesh.Positions[(int)mesh.Indices[i + 2]]);
            var normal = mesh.Normals[(int)mesh.Indices[i]];
            Assert.True(Vector3.Dot(Vector3.Cross(b - a, c - a), normal) > 0, $"triangle {i / 3} faces inwards");
        }
        Assert.Equal(6 * 2 + 2 * 6, mesh.TriangleCount);
    }

    // ---------------------------------------------------------------- generating

    static Grid WithBrushes(int count, GridShape shape = GridShape.Square)
    {
        var grid = Make(shape);
        grid.Palette = [.. Enumerable.Range(0, count).Select(i => new GridBrush { Name = $"B{i}" })];
        return grid;
    }

    [Fact]
    public void Solid_GivesEveryCellTheBrush()
    {
        var grid = WithBrushes(3);
        var result = GridGenerator.Generate(grid, grid.Rectangle(4, 3), GridPattern.Solid, brush: 2);
        Assert.Equal(12, result.Count);
        Assert.All(result, p => Assert.Equal(2, p.Brush));
    }

    [Fact]
    public void Random_IsRepeatable_AndUsesTheWholePalette()
    {
        var grid = WithBrushes(3);
        var a = GridGenerator.Generate(grid, grid.Rectangle(10, 10), GridPattern.Random, seed: 7);
        var b = GridGenerator.Generate(grid, grid.Rectangle(10, 10), GridPattern.Random, seed: 7);
        var c = GridGenerator.Generate(grid, grid.Rectangle(10, 10), GridPattern.Random, seed: 8);

        Assert.Equal(a, b);
        Assert.NotEqual(a, c);
        Assert.Equal(3, a.Select(p => p.Brush).Distinct().Count());
        Assert.All(new[] { 0, 1, 2 }, i => Assert.InRange(a.Count(p => p.Brush == i), 15, 55));     // roughly a third each
    }

    [Fact]
    public void ACellGetsTheSameAnswer_WhateverAreaItIsGeneratedIn()
    {
        var grid = WithBrushes(4);
        var small = GridGenerator.Generate(grid, grid.Rectangle(3, 3), GridPattern.Random, seed: 3).ToDictionary(p => p.Cell, p => p.Brush);
        var big = GridGenerator.Generate(grid, grid.Rectangle(8, 8), GridPattern.Random, seed: 3).ToDictionary(p => p.Cell, p => p.Brush);
        Assert.All(small, kv => Assert.Equal(kv.Value, big[kv.Key]));
    }

    [Fact]
    public void RandomChoices_RespectWeights()
    {
        var grid = WithBrushes(2);
        grid.Palette[0].Weight = 0;
        var result = GridGenerator.Generate(grid, grid.Rectangle(10, 10), GridPattern.Random);
        Assert.All(result, p => Assert.Equal(1, p.Brush));
    }

    [Fact]
    public void Scatter_FillsAShareOfTheCells()
    {
        var grid = WithBrushes(2);
        var area = grid.Rectangle(30, 30).ToList();
        var sparse = GridGenerator.Generate(grid, area, GridPattern.Scatter, density: 0.1f);
        var dense = GridGenerator.Generate(grid, area, GridPattern.Scatter, density: 0.6f);

        Assert.InRange(sparse.Count, 50, 140);       // about 90 of 900
        Assert.InRange(dense.Count, 470, 610);
        Assert.Empty(GridGenerator.Generate(grid, area, GridPattern.Scatter, density: 0));
        Assert.Equal(900, GridGenerator.Generate(grid, area, GridPattern.Scatter, density: 1).Count);
    }

    [Fact]
    public void Checker_AlternatesBrushes_SoNoNeighboursMatch()
    {
        var square = WithBrushes(2);
        var result = GridGenerator.Generate(square, square.Rectangle(6, 6), GridPattern.Checker, brush: 0).ToDictionary(p => p.Cell, p => p.Brush);
        Assert.All(result, kv => Assert.All(square.Neighbors(kv.Key).Where(result.ContainsKey), n => Assert.NotEqual(kv.Value, result[n])));

        var hex = WithBrushes(3, GridShape.Hex);
        var hexResult = GridGenerator.Generate(hex, hex.Rectangle(7, 7), GridPattern.Checker, brush: 0).ToDictionary(p => p.Cell, p => p.Brush);
        Assert.All(hexResult, kv => Assert.All(hex.Neighbors(kv.Key).Where(hexResult.ContainsKey), n => Assert.NotEqual(kv.Value, hexResult[n])));
        Assert.Equal(3, hexResult.Values.Distinct().Count());
    }

    [Fact]
    public void Border_IsOnlyTheEdgeOfTheArea()
    {
        var grid = WithBrushes(1);
        var result = GridGenerator.Generate(grid, grid.Rectangle(5, 4), GridPattern.Border);
        Assert.Equal(14, result.Count);                                                          // 20 cells, the 6 in the middle left out
        Assert.DoesNotContain(result, p => p.Cell is { X: >= 1 and <= 3, Y: >= 1 and <= 2 });

        var hex = WithBrushes(1, GridShape.Hex);
        var ring = GridGenerator.Generate(hex, hex.Range(new GridCell(0, 0), 3), GridPattern.Border);
        Assert.Equal(18, ring.Count);
    }

    [Fact]
    public void RandomRotation_IsWithinTheStepsOfTheGrid()
    {
        var square = WithBrushes(1);
        var squareResult = GridGenerator.Generate(square, square.Rectangle(20, 20), GridPattern.Solid, randomRotation: true);
        Assert.Equal([0, 1, 2, 3], squareResult.Select(p => p.Rotation).Distinct().Order());
        var hex = WithBrushes(1, GridShape.Hex);
        Assert.Equal(6, GridGenerator.Generate(hex, hex.Rectangle(20, 20), GridPattern.Solid, randomRotation: true).Select(p => p.Rotation).Distinct().Count());
        Assert.All(GridGenerator.Generate(square, square.Rectangle(5, 5), GridPattern.Solid), p => Assert.Equal(0, p.Rotation));
    }

    [Fact]
    public void AnEmptyPalette_GeneratesNothing()
    {
        var grid = Make();
        grid.Palette = [];
        Assert.Empty(GridGenerator.Generate(grid, grid.Rectangle(3, 3), GridPattern.Solid));
    }
}
