using System.Numerics;

namespace Geewiz.Editor.Builtins;

/// <summary>
/// The Grid's Inspector: its layout (square or hex, size, how many cells), the painting tools, the palette of brushes as cards, and
/// Generate (fill an area by a pattern, or clear it). Painting itself happens in the Scene view; see <see cref="GridTools"/>.
/// </summary>
public static class GridInspector
{
    static readonly string[] ToolNames = Enum.GetNames<GridTool>();
    static readonly string[] PatternNames = ["Solid", "Random", "Scatter", "Checker", "Border", "Dungeon", "Cave"];
    static readonly string[] AreaNames = ["Grid block", "Radius"];
    static readonly string[] ShapeNames = Enum.GetNames<PrimitiveShape>();

    static int _area, _radius = 4, _seed = 1;
    static GridPattern _pattern = GridPattern.Random;
    static float _density = 0.3f, _openness = 0.5f, _loops = 0.2f, _winding = 0.3f;
    static int _made, _rooms = 12, _largest = 8, _floor, _wall = 1, _corridor = -1, _door = -1;
    static bool _replace = true, _rotateTiles;
    static string? _status;

    [ComponentInspector(typeof(Grid))]
    public static void Draw(Gui gui, IEditorContext editor, Grid grid, MemberEditor members)
    {
        var all = ReflectionInspector.Members(typeof(Grid)).ToDictionary(m => m.Name);
        void Field(string name, float? min = null, float? max = null) => members.Draw(gui, editor, grid, all[name], min: min, max: max);

        Field(nameof(Grid.Shape));
        if (grid.Shape == GridShape.Hex) Field(nameof(Grid.Orientation));
        else
        {
            Field(nameof(Grid.Diagonals));
            gui.Tooltip("Whether the corner cells count as neighbours (for distance, ranges and neighbour lookups)");
        }
        Field(nameof(Grid.Plane));
        gui.Tooltip("XZ is the ground; XY and YZ are walls");
        Field(nameof(Grid.CellSize), 0.01f, null);
        gui.Tooltip("The distance between the centres of neighbouring cells, in metres");
        Field(nameof(Grid.Columns), 1, 100);
        Field(nameof(Grid.Rows), 1, 100);
        gui.Tooltip("The block of cells that is drawn and that Generate fills (cells go from 0,0 across and down)");
        Field(nameof(Grid.ShowGrid));

        gui.Separator();
        DrawTools(gui, grid);
        DrawPalette(gui, editor, grid, members);
        if (gui.Section("Walking", defaultOpen: false))
        {
            Field(nameof(Grid.EmptyIsOpen));
            gui.Tooltip("Cells with no tile are open ground, as far as Columns and Rows. Off: only tiles can be walked on");
            if (grid is { Shape: GridShape.Square, Diagonals: true })
            {
                Field(nameof(Grid.DiagonalCost), 0.1f, 2);
                gui.Tooltip("How much more a slanted step costs than a straight one: 1.41 is how much longer it is, 1 counts it as one step");
                Field(nameof(Grid.CutCorners));
                gui.Tooltip("Slanted steps may squeeze past the corner of something shut");
            }
            var shut = grid.Palette.Count(b => !b.Walkable);
            gui.Paragraph($"{(shut == 0 ? "Every brush can" : $"{shut} of {grid.Palette.Count} brushes can't")} be walked on: see Walkable and Move Cost in the palette. Give a character a Grid Mover to walk here, and try routes with the Route tool.", TextTone.Muted);
        }
        DrawGenerate(gui, editor, grid);

        var tiles = grid.Tiles.Count();
        gui.Text($"{tiles:N0} tile{(tiles == 1 ? "" : "s")}" + (GridTools.Hovered is { } over ? $" · mouse over {over}" : ""), TextTone.Muted);
    }

    // ---------------------------------------------------------------- painting

    static void DrawTools(Gui gui, Grid grid)
    {
        var tool = (int)GridTools.Tool;
        if (gui.Segmented("Paint", ref tool, ToolNames))
        {
            GridTools.Tool = (GridTool)tool;
            _status = null;
        }
        gui.Tooltip("Off: leave the grid alone · Paint: drag over cells to fill them · Erase: drag to clear them · Box: drag a rectangle to fill it · Route: drag from one cell to another to see the way between them");
        if (GridTools.Tool == GridTool.Off) return;
        if (GridTools.Tool == GridTool.Route)
        {
            gui.Text(GridTools.RouteText ?? "Drag from one cell to another.", TextTone.Muted);
            gui.Paragraph("The cheapest way over the tiles, with what it costs. Red tiles are shut. Nothing is changed.", TextTone.Muted);
            return;
        }

        var random = GridTools.RandomBrush;
        if (gui.Toggle("Random brush", ref random)) GridTools.RandomBrush = random;
        gui.Tooltip("Picks a brush from the palette for each cell, by their weights, instead of the selected one");
        var turn = GridTools.RandomRotation;
        if (gui.Toggle("Random rotation", ref turn)) GridTools.RandomRotation = turn;
        if (!turn)
        {
            gui.Text($"Turned {GridTools.Rotation % grid.RotationSteps * grid.RotationStepDegrees:0}° (R turns it)", TextTone.Muted);
            gui.SameLine();
            if (gui.Button("Turn##grid")) GridTools.Rotation = (GridTools.Rotation + 1) % grid.RotationSteps;
        }
        gui.Paragraph(GridTools.Tool switch
        {
            GridTool.Erase => "Drag over tiles to remove them. Shift+drag pans.",
            GridTool.Box => "Press on one cell, drag, and let go on another to fill the rectangle between them.",
            _ => "Click or drag over cells to paint them with the selected brush; painting over a tile replaces it. Shift+drag pans.",
        }, TextTone.Muted);
    }

    // ---------------------------------------------------------------- the palette

    static void DrawPalette(Gui gui, IEditorContext editor, Grid grid, MemberEditor members)
    {
        if (!gui.Section("Palette")) return;
        if (grid.Palette.Count == 0)
            gui.Callout("The palette is empty. Add a brush to paint with.", TextTone.Warning);
        GridTools.Brush = Math.Clamp(GridTools.Brush, 0, Math.Max(0, grid.Palette.Count - 1));

        var totalWeight = grid.Palette.Sum(b => MathF.Max(0, b.Weight));
        for (var i = 0; i < grid.Palette.Count; i++)
        {
            var brush = grid.Palette[i];
            using var id = gui.Id($"brush{i}");
            var selected = GridTools.Brush == i;
            if (gui.CanvasButton($"brush{i}", 40, selected))
            {
                GridTools.Brush = i;
                if (GridTools.Tool == GridTool.Off) GridTools.Tool = GridTool.Paint;
            }
            DrawCard(gui, brush, totalWeight > 0 ? MathF.Max(0, brush.Weight) / totalWeight : 0);
        }

        if (grid.Palette.Count > 0)
        {
            var chosen = grid.Palette[GridTools.Brush];
            using var id = gui.Id($"edit{GridTools.Brush}");
            var brushMembers = ReflectionInspector.Members(typeof(GridBrush)).ToDictionary(m => m.Name);
            gui.Separator();
            members.Draw(gui, editor, chosen, brushMembers[nameof(GridBrush.Name)]);
            DrawSource(gui, editor, grid, chosen);
            if (string.IsNullOrWhiteSpace(chosen.Prefab))
            {
                members.Draw(gui, editor, chosen, brushMembers[nameof(GridBrush.Shape)]);
                members.Draw(gui, editor, chosen, brushMembers[nameof(GridBrush.Color)]);
                members.Draw(gui, editor, chosen, brushMembers[nameof(GridBrush.Thickness)], min: 0.01f, max: 5);
            }
            members.Draw(gui, editor, chosen, brushMembers[nameof(GridBrush.Weight)], min: 0, max: 10);
            gui.Tooltip("How likely this brush is picked when painting or filling at random, against the others");
            members.Draw(gui, editor, chosen, brushMembers[nameof(GridBrush.Walkable)]);
            gui.Tooltip("Whether characters can stand on it. Off for walls and water. Tiles already painted follow at once");
            if (chosen.Walkable)
            {
                members.Draw(gui, editor, chosen, brushMembers[nameof(GridBrush.MoveCost)], min: 0.1f, max: 10);
                gui.Tooltip("What a step onto it costs: 1 as usual, 0.5 for a quick road, 3 for mud. Paths go the cheapest way");
            }
            members.Draw(gui, editor, chosen, brushMembers[nameof(GridBrush.BlocksSight)]);
            gui.Tooltip("Nobody sees past it (Grid.CanSee)");
            if (!string.IsNullOrWhiteSpace(chosen.Prefab))
            {
                members.Draw(gui, editor, chosen, brushMembers[nameof(GridBrush.StandHeight)]);
                gui.Tooltip("How high above the middle of the cell characters stand on this prefab, in metres");
            }
        }

        gui.Space();
        if (gui.Button("Add Brush##grid")) ChangePalette(editor, grid, "Add Brush", p => p.Add(new GridBrush { Name = $"Brush {p.Count + 1}", Color = Hue(p.Count) }), select: true);
        if (grid.Palette.Count > 0)
        {
            gui.SameLine();
            if (gui.Button("Remove Brush##grid")) ChangePalette(editor, grid, "Remove Brush", p => p.RemoveAt(GridTools.Brush));
        }
    }

    /// <summary>The brush's picture, name, what it is and its share of random picks.</summary>
    static void DrawCard(Gui gui, GridBrush brush, float share)
    {
        var tint = new Vector4(brush.Color.X, brush.Color.Y, brush.Color.Z, 1);
        gui.OverlayRect(new Vector2(5, 5), new Vector2(35, 35), string.IsNullOrWhiteSpace(brush.Prefab) ? tint : new Vector4(0.3f, 0.34f, 0.42f, 1), 3);
        if (!string.IsNullOrWhiteSpace(brush.Prefab)) gui.OverlayText(new Vector2(12, 10), "P", new Vector4(1, 1, 1, 0.9f));
        gui.OverlayRect(new Vector2(5, 5), new Vector2(35, 35), new Vector4(0, 0, 0, 0.5f), 3, 1);
        gui.OverlayText(new Vector2(44, 4), brush.Name, new Vector4(1, 1, 1, 0.92f));
        var what = string.IsNullOrWhiteSpace(brush.Prefab) ? brush.Shape.ToString() : Path.GetFileNameWithoutExtension(brush.Prefab);
        gui.OverlayText(new Vector2(44, 21), $"{what} · {share:P0} of random picks{(brush.Walkable ? brush.MoveCost == 1 ? "" : $" · cost {brush.MoveCost:0.##}" : " · shut")}", new Vector4(1, 1, 1, 0.5f));
    }

    /// <summary>The prefab or model a brush places (or nothing, for a plain block).</summary>
    static void DrawSource(Gui gui, IEditorContext editor, Grid grid, GridBrush brush)
    {
        var result = gui.Slot("Prefab", string.IsNullOrWhiteSpace(brush.Prefab) ? null : Path.GetFileName(brush.Prefab), AssetSlots.PrefabOrModel(editor, brush.Prefab));
        if (result.Chosen is { } file) SetPrefab(editor, brush, file);
        else if (result.Cleared) SetPrefab(editor, brush, "");
        if (result.Reveal) AssetSlots.Reveal(editor, brush.Prefab);
        if (string.IsNullOrWhiteSpace(brush.Prefab)) gui.Text("A plain block that fits the cell.", TextTone.Muted);
    }

    static void SetPrefab(IEditorContext editor, GridBrush brush, string value)
    {
        var before = brush.Prefab;
        editor.Undo.Execute("Set Brush Prefab", () => { brush.Prefab = value; editor.Scenes.MarkDirty(); }, () => { brush.Prefab = before; editor.Scenes.MarkDirty(); });
    }

    static Vector4 Hue(int index)
    {
        Vector4[] colors = [new(0.45f, 0.72f, 0.38f, 1), new(0.6f, 0.6f, 0.64f, 1), new(0.85f, 0.72f, 0.45f, 1), new(0.4f, 0.6f, 0.85f, 1), new(0.8f, 0.45f, 0.4f, 1), new(0.6f, 0.45f, 0.8f, 1)];
        return colors[index % colors.Length];
    }

    static void ChangePalette(IEditorContext editor, Grid grid, string name, Action<List<GridBrush>> change, bool select = false)
    {
        var before = grid.Palette.ToList();
        var after = before.ToList();
        change(after);
        var (selectedBefore, selectedAfter) = (GridTools.Brush, select ? after.Count - 1 : Math.Clamp(GridTools.Brush, 0, Math.Max(0, after.Count - 1)));
        editor.Undo.Execute(name,
            () => { grid.Palette = [.. after]; GridTools.Brush = selectedAfter; editor.Scenes.MarkDirty(); },
            () => { grid.Palette = [.. before]; GridTools.Brush = selectedBefore; editor.Scenes.MarkDirty(); });
    }

    // ---------------------------------------------------------------- generating

    static void DrawGenerate(Gui gui, IEditorContext editor, Grid grid)
    {
        if (!gui.Section("Generate", defaultOpen: false)) return;
        gui.Paragraph("Fills cells with tiles from the palette by a pattern. The same seed gives the same result.", TextTone.Muted);

        var pattern = _made > 0 ? (int)GridPattern.Border + _made : (int)_pattern;
        if (gui.Segmented("Pattern", ref pattern, PatternNames))
        {
            _made = Math.Max(0, pattern - (int)GridPattern.Border);
            if (_made == 0) _pattern = (GridPattern)pattern;
        }
        if (_made > 0) { DrawMaps(gui, editor, grid); return; }
        gui.Tooltip(_pattern switch
        {
            GridPattern.Solid => "Every cell gets the selected brush",
            GridPattern.Random => "Every cell gets a brush picked at random by weight",
            GridPattern.Scatter => "A share of the cells (the density) get a random brush; the rest stay empty",
            GridPattern.Checker => "Alternating brushes from the selected one: two on a square grid, three on a hex grid",
            _ => "Only the cells round the edge of the area get the selected brush",
        });
        gui.Segmented("Area", ref _area, AreaNames);
        if (_area == 1) gui.Slider("Radius (cells)", ref _radius, 0, 30);
        if (_pattern == GridPattern.Scatter) gui.Slider("Density", ref _density, 0, 1);
        if (_pattern is GridPattern.Random or GridPattern.Scatter) gui.IntField("Seed", ref _seed);
        gui.Toggle("Turn tiles at random", ref _rotateTiles);
        gui.Toggle("Replace what's there", ref _replace);
        gui.Tooltip("Off: cells that already have a tile are left as they are");

        var cells = _area == 1 ? grid.Range(new GridCell(0, 0), _radius) : grid.Area;
        if (gui.Button("Generate##grid")) _status = Generate(editor, grid, cells);
        gui.SameLine();
        if (gui.Button("Clear Area##grid")) _status = $"Removed {GridEdit.Clear(editor, grid, cells):N0} tiles.";
        gui.SameLine();
        if (gui.Button("Clear All##grid")) _status = $"Removed {GridEdit.Clear(editor, grid):N0} tiles.";
        if (_status is not null) gui.Text(_status, TextTone.Muted);
    }

    /// <summary>A dungeon or a cave over the grid's block, with a brush for each of its parts.</summary>
    static void DrawMaps(Gui gui, IEditorContext editor, Grid grid)
    {
        gui.Tooltip(_made == 1 ? "Rooms joined by corridors" : "Hollows worn out of rock");
        if (_made == 1)
        {
            gui.Slider("Rooms", ref _rooms, 1, 60);
            gui.Slider("Largest room", ref _largest, 3, 20);
            gui.Slider("Loops", ref _loops, 0, 1);
            gui.Tooltip("How many ways round there are, besides those that join every room to the rest");
            gui.Slider("Winding", ref _winding, 0, 1);
            gui.Tooltip("0: corridors go straight there. 1: like an old mine");
        }
        else gui.Slider("Openness", ref _openness, 0, 1);
        gui.IntField("Seed", ref _seed);
        gui.SameLine();
        if (gui.Button("Next##gridseed")) { _seed++; _status = MakeMap(editor, grid); }
        gui.Tooltip("Makes another one, with the next seed");

        var brushes = grid.Palette.Select(b => b.Name).ToArray();
        void Brush(string label, ref int brush, string? none)
        {
            string[] names = none is null ? brushes : [none, .. brushes];
            var shift = none is null ? 0 : 1;
            var chosen = Math.Clamp(brush, -shift, brushes.Length - 1) + shift;
            if (gui.Dropdown(label, ref chosen, names)) brush = chosen - shift;
        }
        if (brushes.Length > 0)
        {
            Brush("Floor", ref _floor, null);
            Brush("Walls", ref _wall, "Leave empty");
            Brush("Corridors", ref _corridor, "As the floor");
            if (_made == 1) Brush("Doors", ref _door, "None");
        }
        if (gui.Button("Generate##grid")) _status = MakeMap(editor, grid);
        gui.SameLine();
        if (gui.Button("Clear All##grid")) _status = $"Removed {GridEdit.Clear(editor, grid):N0} tiles.";
        gui.Text(_status ?? $"Fills {grid.Columns} × {grid.Rows} cells, instead of what is there.", TextTone.Muted);
    }

    static string MakeMap(IEditorContext editor, Grid grid)
    {
        if (grid.Palette.Count == 0) return "Add a brush to the palette first.";
        var map = _made == 1 ? GridMaps.Dungeon(grid, grid.Columns, grid.Rows, _seed, new() { Rooms = _rooms, LargestRoom = _largest, Loops = _loops, Winding = _winding, Doors = _door >= 0 })
            : GridMaps.Cave(grid, grid.Columns, grid.Rows, _seed, _openness);
        var last = grid.Palette.Count - 1;
        var made = GridEdit.Lay(editor, grid, map, Math.Min(_floor, last), Math.Min(_wall, last), Math.Min(_corridor, last), Math.Min(_door, last));
        return $"Made {made:N0} tiles" + (map.Rooms.Count > 0 ? $", {map.Rooms.Count} rooms." : ".");
    }

    static string Generate(IEditorContext editor, Grid grid, IEnumerable<GridCell> area)
    {
        if (grid.Palette.Count == 0) return "Add a brush to the palette first.";
        var made = GridEdit.Generate(editor, grid, area, _pattern, GridTools.Brush, _seed, _density, _rotateTiles, _replace);
        return made == 0 ? "Nothing to make there." : $"Made {made:N0} tiles.";
    }
}

/// <summary>The Grid Tile's Inspector: which cell it is in, and a button that puts it back in the middle of its cell.</summary>
public static class GridTileInspector
{
    [ComponentInspector(typeof(GridTile))]
    public static void Draw(Gui gui, IEditorContext editor, GridTile tile, MemberEditor members)
    {
        var grid = tile.Entity?.Parent?.Get<Grid>();
        if (grid is null)
        {
            gui.Callout("A tile belongs to a Grid: put this object under one.", TextTone.Warning);
            return;
        }
        gui.Text($"Cell {tile.Cell} on {tile.Entity!.Parent!.Name}" + (tile.Brush >= 0 && tile.Brush < grid.Palette.Count ? $" · {grid.Palette[tile.Brush].Name}" : " · placed by hand"), TextTone.Muted);

        var all = ReflectionInspector.Members(typeof(GridTile)).ToDictionary(m => m.Name);
        members.Draw(gui, editor, tile, all[nameof(GridTile.X)]);
        members.Draw(gui, editor, tile, all[nameof(GridTile.Y)]);
        members.Draw(gui, editor, tile, all[nameof(GridTile.Rotation)], min: 0, max: grid.RotationSteps - 1);
        members.Draw(gui, editor, tile, all[nameof(GridTile.Blocked)]);
        gui.Tooltip("Shut, whatever its brush says: a closed door. Scripts can change it while the game runs");

        var entity = tile.Entity!;
        var (position, rotation) = (entity.Transform.Position, entity.Transform.Rotation);
        var centre = grid.CellToLocal(tile.Cell);
        var offCentre = Vector3.Distance(position, centre) > 1e-3f;
        if (offCentre && gui.Button("Move to Its Cell##tile"))
        {
            editor.Undo.Execute("Move to Cell",
                () => { grid.Position(entity, tile.Cell, tile.Rotation); editor.Scenes.MarkDirty(); },
                () => { (entity.Transform.Position, entity.Transform.Rotation) = (position, rotation); editor.Scenes.MarkDirty(); });
        }
        gui.Tooltip("Puts it in the middle of the cell it's marked as, turned as many steps as it says");
    }
}
