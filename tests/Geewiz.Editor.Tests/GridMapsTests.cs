using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;

namespace Geewiz.Editor.Tests;

/// <summary>Dungeons and caves made up on a grid: the same for a seed, walled in, and in one piece.</summary>
public sealed class GridMapsTests
{
    static Grid New(GridShape shape, Scene? scene = null)
    {
        var grid = (scene ?? new Scene()).Create("Grid").Add<Grid>();
        (grid.Shape, grid.Columns, grid.Rows) = (shape, 40, 30);
        foreach (var name in new[] { "Floor", "Wall", "Door" }) grid.Palette.Add(new GridBrush { Name = name });
        return grid;
    }

    static IEnumerable<GridCell> Beside(Grid grid, GridCell cell) => grid.Shape == GridShape.Hex
        ? new GridCell[] { new(1, 0), new(1, -1), new(0, -1), new(-1, 0), new(-1, 1), new(0, 1) }.Select(s => cell + s)
        : new GridCell[] { new(1, 0), new(0, 1), new(-1, 0), new(0, -1) }.Select(s => cell + s);

    static void HoldsTogether(Grid grid, GridMap map, int columns, int rows)
    {
        var open = map.Open.ToHashSet();
        Assert.NotEmpty(open);
        var (seen, next) = (new HashSet<GridCell> { map.Start }, new Queue<GridCell>([map.Start]));
        while (next.TryDequeue(out var cell))
            foreach (var n in Beside(grid, cell)) if (open.Contains(n) && seen.Add(n)) next.Enqueue(n);
        Assert.Equal(open.Count, seen.Count);
        Assert.Contains(map.End, open);
        foreach (var cell in open) foreach (var n in Beside(grid, cell)) Assert.True(map.Cells.ContainsKey(n));      // no way out into nothing
        foreach (var cell in map.Cells.Keys)
        {
            var (column, row) = grid.ToOffset(cell);
            Assert.InRange(column, 0, columns - 1);
            Assert.InRange(row, 0, rows - 1);
        }
    }

    [Theory, InlineData(GridShape.Square), InlineData(GridShape.Hex)]
    public void ADungeon_IsInOnePiece_WhateverTheSeedAndSettings(GridShape shape)
    {
        var grid = New(shape);
        for (var seed = 0; seed < 25; seed++)
        {
            var plan = new GridDungeonPlan { Rooms = 1 + seed, LargestRoom = 4 + seed % 6, Loops = seed % 3 / 2f, Winding = seed % 5 / 4f };
            var map = GridMaps.Dungeon(grid, 40, 30, seed, plan);
            HoldsTogether(grid, map, 40, 30);
            Assert.InRange(map.Rooms.Count, 1, plan.Rooms);
            foreach (var door in map.Cells.Where(c => c.Value == GridPart.Door)) Assert.Equal(2, Beside(grid, door.Key).Count(map.IsOpen));
            Assert.Equal(map.Cells, GridMaps.Dungeon(grid, 40, 30, seed, plan).Cells);
        }
        Assert.Contains(GridPart.Door, GridMaps.Dungeon(grid, 40, 30, 3).Cells.Values);
        Assert.DoesNotContain(GridPart.Door, GridMaps.Dungeon(grid, 40, 30, 3, new() { Doors = false }).Cells.Values);
        HoldsTogether(grid, GridMaps.Dungeon(grid, 5, 5, 1), 5, 5);
    }

    [Theory, InlineData(GridShape.Square), InlineData(GridShape.Hex)]
    public void ACave_IsInOnePiece_AndAsOpenAsAsked(GridShape shape)
    {
        var grid = New(shape);
        var sizes = new int[3];
        for (var seed = 0; seed < 15; seed++)
            for (var i = 0; i < 3; i++)
            {
                var map = GridMaps.Cave(grid, 40, 30, seed, i / 2f);
                HoldsTogether(grid, map, 40, 30);
                sizes[i] += map.Open.Count();
            }
        Assert.True(sizes[0] < sizes[1] && sizes[1] < sizes[2], string.Join(" ", sizes));
    }

    [Fact]
    public void AMap_IsPlacedInAGame_AndLaidInTheEditorWithOneUndo()
    {
        var grid = New(GridShape.Square);
        var map = GridMaps.Dungeon(grid, 40, 30, 7);
        map.Place(grid, floor: 0, wall: 1, door: 2);
        Assert.Equal(map.Cells.Count, grid.Tiles.Count());
        Assert.All(map.Cells, c => Assert.NotNull(grid.TileAt(c.Key)));

        grid.Clear();
        Assert.All(map.Cells, c => Assert.Null(grid.Get(c.Key)));
        grid.Place(new(1, 1), 0);                                             // (before those on their way out are gone)
        Assert.NotNull(grid.Get(new(1, 1)));

        var editor = new EditorContext(graphics: null);
        var edited = New(GridShape.Square, editor.Scenes.Active);
        GridEdit.Lay(editor, edited, map, 0, -1, -1, 2);
        Assert.Equal(map.Open.Count(), edited.Tiles.Count());
        Assert.Equal("Generate Dungeon", editor.Undo.NextUndoName);
        editor.Undo.Undo();
        Assert.Empty(edited.Tiles);
    }
}
