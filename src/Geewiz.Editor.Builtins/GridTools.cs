using System.Numerics;

namespace Geewiz.Editor.Builtins;

/// <summary>The brushes for working a grid in the Scene view.</summary>
public enum GridTool { Off, Paint, Erase, Box, Route }

/// <summary>
/// Changes to a grid's tiles that can be undone together: put a brush in a cell, take what's in a cell away. Changes show at once; <see cref="Commit"/>
/// records them as one undo step. Selection is left alone, so a stroke can go on painting.
/// </summary>
public sealed class GridEdit(IEditorContext editor, Grid grid)
{
    sealed record Change(Entity? Removed, int RemovedIndex, Entity? Added, int AddedIndex);

    readonly List<Change> _changes = [];

    /// <summary>How many tiles were added or removed so far.</summary>
    public int Count => _changes.Count;

    Scene? Scene => grid.Entity?.Scene;

    /// <summary>Puts a palette brush in a cell. With <paramref name="replace"/> off, a cell with something in it is left. Returns whether anything changed.</summary>
    public bool Put(GridCell cell, int brush, int rotation = 0, bool replace = true)
    {
        if (Scene is not { } scene || grid.Entity is not { } parent) return false;
        var existing = grid.Get(cell);
        if (existing is not null)
        {
            if (!replace) return false;
            if (existing.Get<GridTile>() is { } tile && tile.Brush == brush && tile.Rotation == rotation) return false; // already just so
        }
        var made = grid.CreateTile(cell, brush, rotation);
        var removedIndex = -1;
        if (existing is not null) removedIndex = scene.Detach(existing).Index;
        var addedIndex = removedIndex >= 0 ? removedIndex : parent.Children.Count;
        scene.Attach(made, parent, addedIndex);
        _changes.Add(new Change(existing, removedIndex, made, addedIndex));
        grid.Refresh();
        return true;
    }

    /// <summary>Takes away what's in a cell. Returns whether there was anything.</summary>
    public bool Remove(GridCell cell)
    {
        if (Scene is not { } scene || grid.Get(cell) is not { } existing) return false;
        _changes.Add(new Change(existing, scene.Detach(existing).Index, null, -1));
        grid.Refresh();
        return true;
    }

    /// <summary>Makes the changes look fully in place: lets prefab instances find the objects they point at. Call once after a batch.</summary>
    public void Settle()
    {
        if (Scene is { } scene) ComponentConverter.ResolveEntityReferences(scene);
    }

    /// <summary>Records everything done so far as one undo step called <paramref name="name"/> (nothing, if nothing changed).</summary>
    public void Commit(string name)
    {
        if (_changes.Count == 0) return;
        Settle();
        var changes = _changes.ToList();
        _changes.Clear();
        editor.Undo.Record(new UndoableAction(name, () => Replay(changes), () => Rewind(changes)));
        editor.Undo.BreakMerge();
        editor.Scenes.MarkDirty();
    }

    void Replay(List<Change> changes)
    {
        if (Scene is not { } scene || grid.Entity is not { } parent) return;
        foreach (var change in changes)
        {
            if (change.Removed is { } removed && removed.Scene == scene) scene.Detach(removed);
            if (change.Added is { } added && added.Scene is null) scene.Attach(added, parent, change.AddedIndex);
        }
        grid.Refresh();
        ComponentConverter.ResolveEntityReferences(scene);
        editor.Scenes.MarkDirty();
    }

    void Rewind(List<Change> changes)
    {
        if (Scene is not { } scene || grid.Entity is not { } parent) return;
        for (var i = changes.Count - 1; i >= 0; i--)
        {
            var change = changes[i];
            if (change.Added is { } added && added.Scene == scene) scene.Detach(added);
            if (change.Removed is { } removed && removed.Scene is null) scene.Attach(removed, parent, change.RemovedIndex);
        }
        grid.Refresh();
        ComponentConverter.ResolveEntityReferences(scene);
        editor.Scenes.MarkDirty();
    }

    // ---------------------------------------------------------------- whole-area operations

    /// <summary>The most tiles one fill makes: a guard against a typo asking for a million.</summary>
    public const int MaxTiles = 20_000;

    /// <summary>Fills cells by a pattern (see <see cref="GridGenerator"/>) as one undo step. Returns how many tiles it made.</summary>
    public static int Generate(IEditorContext editor, Grid grid, IEnumerable<GridCell> area, GridPattern pattern, int brush, int seed, float density, bool randomRotation, bool replace)
    {
        var placements = GridGenerator.Generate(grid, area.Take(MaxTiles), pattern, brush, seed, density, randomRotation);
        var edit = new GridEdit(editor, grid);
        var made = placements.Count(p => edit.Put(p.Cell, p.Brush, p.Rotation, replace));
        edit.Commit(pattern == GridPattern.Border ? "Draw Border" : "Generate Grid");
        return made;
    }

    /// <summary>Puts a made-up map into the grid in place of all its tiles, as one undo step. Returns how many tiles it made.</summary>
    public static int Lay(IEditorContext editor, Grid grid, GridMap map, int floor, int wall, int corridor, int door)
    {
        var edit = new GridEdit(editor, grid);
        var kept = map.Cells.Take(MaxTiles).Select(c => (c.Key, Brush: GridMap.BrushFor(c.Value, floor, wall, corridor, door))).Where(c => c.Brush >= 0).ToDictionary(c => c.Key, c => c.Brush);
        foreach (var cell in grid.Tiles.Select(t => t.Cell).Where(c => !kept.ContainsKey(c)).ToList()) edit.Remove(cell);
        foreach (var (cell, brush) in kept) edit.Put(cell, brush);
        edit.Commit(map.Rooms.Count > 0 ? "Generate Dungeon" : "Generate Cave");
        return kept.Count;
    }

    /// <summary>Removes every tile, or the ones in the cells given, as one undo step. Returns how many.</summary>
    public static int Clear(IEditorContext editor, Grid grid, IEnumerable<GridCell>? cells = null)
    {
        var edit = new GridEdit(editor, grid);
        var targets = cells ?? grid.Tiles.Select(t => t.Cell).ToList();
        var removed = targets.Count(edit.Remove);
        edit.Commit("Clear Grid");
        return removed;
    }
}

/// <summary>
/// Painting into a grid in the Scene view. With a tool on (in the grid's Inspector), the cell under the mouse lights up: Paint puts the chosen
/// brush in each cell you drag over, Erase takes tiles away, Box fills the rectangle between where you pressed and let go. R turns the brush.
/// A whole stroke is one undo step. Right-drag still orbits, Shift pans. Route changes nothing: drag from one cell to another to see the way between them.
/// </summary>
public static class GridTools
{
    // Per thread: the editor draws on one thread, and tests on many at once.
    [ThreadStatic] static GridTool _tool;
    [ThreadStatic] static int _brush, _rotation;
    [ThreadStatic] static bool _randomBrush, _randomRotation;
    [ThreadStatic] static GridEdit? _stroke;
    [ThreadStatic] static HashSet<GridCell>? _touched;
    [ThreadStatic] static GridCell? _anchor;
    [ThreadStatic] static bool _wasDown;
    [ThreadStatic] static int _seed;

    public static GridTool Tool { get => _tool; set => _tool = value; }

    /// <summary>The palette brush being painted.</summary>
    public static int Brush { get => _brush; set => _brush = Math.Max(0, value); }

    /// <summary>How many steps the painted tiles are turned.</summary>
    public static int Rotation { get => _rotation; set => _rotation = Math.Max(0, value); }

    /// <summary>Paint with a random brush from the palette for each cell (by weight) instead of the chosen one.</summary>
    public static bool RandomBrush { get => _randomBrush; set => _randomBrush = value; }

    /// <summary>Turn each painted tile a random number of steps.</summary>
    public static bool RandomRotation { get => _randomRotation; set => _randomRotation = value; }

    /// <summary>The cell under the mouse as of the last frame (so the Inspector can say where you are).</summary>
    public static GridCell? Hovered { get; private set; }

    static readonly Vector4 PaintTint = new(0.45f, 0.95f, 0.5f, 1), EraseTint = new(1f, 0.4f, 0.35f, 1), BoxTint = new(0.5f, 0.75f, 1f, 1);

    /// <summary>
    /// Every frame: lights up the cell under the mouse and works the brush. Returns true while the brush has the mouse (so the view doesn't
    /// also orbit or pick).
    /// </summary>
    public static bool Update(Gui gui, IEditorContext editor, IEnumerable<Entity> selected, ViewportInput input, Vector2 size, Matrix4x4 viewProjection)
    {
        var grid = selected.Select(e => e.Get<Grid>()).FirstOrDefault(g => g is { Enabled: true });
        if (grid is null || _tool == GridTool.Off || editor.PlayMode.State != PlayState.Editing)
        {
            Cancel(editor);
            Hovered = null;
            (_routeFrom, _routeTo, _path) = (null, null, null);
            return false;
        }
        if (_routeGrid != grid) (_routeGrid, _routeFrom, _routeTo, _path) = (grid, null, null, null);

        var shift = input.Modifiers.HasFlag(KeyModifiers.Shift);
        var cell = input.Hovered ? grid.RayToCell(SceneRenderer.ScreenRay(input.MousePosition, size, viewProjection)) : null;
        Hovered = cell;
        var pressed = input.LeftDown && !_wasDown;
        _wasDown = input.LeftDown;
        if (input.Hovered && gui.KeyPressed("R")) _rotation = (_rotation + 1) % grid.RotationSteps;

        if (_tool == GridTool.Route) return Route(gui, grid, input, size, viewProjection, cell, pressed && !shift);

        var used = _stroke is not null;
        if (pressed && cell is { } start && !shift)
        {
            _stroke = new GridEdit(editor, grid);
            NewSeed();
            _touched = [];
            _anchor = start;
            used = true;
        }
        if (_stroke is { } stroke && grid.Entity is not null)
        {
            if (input.LeftDown)
            {
                if (_tool != GridTool.Box && cell is { } over && _touched!.Add(over)) Work(grid, stroke, over);
                used = true;
            }
            else
            {
                if (_tool == GridTool.Box && _anchor is { } anchor && (cell ?? _lastBoxEnd) is { } end)
                    foreach (var inBox in Box(grid, anchor, end)) Work(grid, stroke, inBox);
                stroke.Settle();
                stroke.Commit(_tool switch { GridTool.Erase => "Erase Tiles", GridTool.Box => "Fill Tiles", _ => "Paint Tiles" });
                _stroke = null;
                _touched = null;
                _anchor = null;
            }
            if (input.LeftDown && cell is { } held) _lastBoxEnd = held;
        }

        Draw(gui, grid, size, viewProjection, cell, input.LeftDown);
        return used;
    }

    [ThreadStatic] static GridCell? _lastBoxEnd;

    // ---------------------------------------------------------------- trying routes

    [ThreadStatic] static Grid? _routeGrid;
    [ThreadStatic] static GridCell? _routeFrom, _routeTo;
    [ThreadStatic] static GridPath? _path;
    [ThreadStatic] static bool _routing, _sees;
    [ThreadStatic] static long _routeAt;

    /// <summary>What the Route tool found, in words, or null before it is used.</summary>
    public static string? RouteText => _routeFrom is null ? null
        : _path is null ? "No way there."
        : $"{_path.Steps} step{(_path.Steps == 1 ? "" : "s")}, cost {_path.Cost:0.##}. In sight: {(_sees ? "yes" : "no")}.";

    /// <summary>The way between the two cells last dragged between.</summary>
    public static GridPath? RoutePath => _path;

    static readonly Vector4 RouteTint = new(1f, 0.85f, 0.3f, 1), ShutTint = new(1f, 0.3f, 0.25f, 1);

    static bool Route(Gui gui, Grid grid, ViewportInput input, Vector2 size, Matrix4x4 viewProjection, GridCell? cell, bool pressed)
    {
        if (pressed && cell is { } start) (_routing, _routeFrom, _routeTo, _routeAt) = (true, start, start, 0);
        var used = _routing;
        if (!input.LeftDown) _routing = false;
        if (_routing && cell is { } over && over != _routeTo) (_routeTo, _routeAt) = (over, 0);
        if (_routeFrom is { } from && _routeTo is { } to)
        {
            // Tiles can change while it is shown (an undo, a brush made impassable), so it is worked out again now and then.
            if (_routeAt == 0 || Environment.TickCount64 - _routeAt > 400)
                (_path, _sees, _routeAt) = (grid.FindPath(from, to), grid.CanSee(from, to), Environment.TickCount64);
            DrawRoute(gui, grid, from, to, size, viewProjection);
        }
        else if (cell is { } hover) Outline(gui, grid, hover, size, viewProjection, RouteTint, fill: 0.2f);
        return used;
    }

    static void DrawRoute(Gui gui, Grid grid, GridCell from, GridCell to, Vector2 size, Matrix4x4 viewProjection)
    {
        // Shut cells round about, so one sees why it goes the way it does.
        var around = Math.Clamp(grid.Distance(from, to) + 2, 4, 14);
        foreach (var cell in grid.Range(from, around))
            if (grid.IsOccupied(cell) && !grid.IsOpen(cell)) Outline(gui, grid, cell, size, viewProjection, ShutTint with { W = 0.6f }, fill: 0.16f);

        Outline(gui, grid, from, size, viewProjection, RouteTint, fill: 0.3f);
        Outline(gui, grid, to, size, viewProjection, _path is null ? ShutTint : RouteTint, fill: 0.3f);
        if (_path is { Count: > 1 } path)
            for (var i = 1; i < path.Count; i++)
                if (GizmoMath.TryProject(grid.StandPoint(path[i - 1]), viewProjection, size, out var a) && GizmoMath.TryProject(grid.StandPoint(path[i]), viewProjection, size, out var b))
                    gui.OverlayPolyline([a, b], RouteTint, thickness: 4);
        if (GizmoMath.TryProject(grid.StandPoint(to), viewProjection, size, out var label))
            gui.OverlayText(label + new Vector2(10, -24), _path is null ? "No way" : $"{_path.Cost:0.##}", Vector4.One);
    }

    /// <summary>Applies the current tool to one cell.</summary>
    static void Work(Grid grid, GridEdit edit, GridCell cell)
    {
        if (_tool == GridTool.Erase) { edit.Remove(cell); return; }
        var brush = Math.Clamp(_randomBrush ? grid.PickBrush(GridGenerator.Hash(_seed, cell, 0)) : _brush, 0, Math.Max(0, grid.Palette.Count - 1));
        if (grid.Palette.Count == 0) return;
        var rotation = _randomRotation ? Math.Min(grid.RotationSteps - 1, (int)(GridGenerator.Hash(_seed, cell, 1) * grid.RotationSteps)) : _rotation % grid.RotationSteps;
        edit.Put(cell, brush, rotation);
    }

    /// <summary>Each time a stroke begins it gets its own seed, so random painting differs from stroke to stroke but not from frame to frame.</summary>
    public static void NewSeed() => _seed = Environment.TickCount;

    /// <summary>The cells in the box between two cells, counted in rows and columns so it looks like a rectangle on a hex grid too.</summary>
    public static IEnumerable<GridCell> Box(Grid grid, GridCell a, GridCell b)
    {
        var (ac, ar) = grid.ToOffset(a);
        var (bc, br) = grid.ToOffset(b);
        for (var row = Math.Min(ar, br); row <= Math.Max(ar, br); row++)
            for (var column = Math.Min(ac, bc); column <= Math.Max(ac, bc); column++) yield return grid.FromOffset(column, row);
    }

    /// <summary>Lets go of a stroke in progress (the grid was deselected, or the tool turned off).</summary>
    public static void Cancel(IEditorContext editor)
    {
        if (_stroke is { } stroke) { stroke.Settle(); stroke.Commit("Paint Tiles"); }
        (_stroke, _touched, _anchor, _wasDown) = (null, null, null, false);
    }

    // ---------------------------------------------------------------- drawing

    static void Draw(Gui gui, Grid grid, Vector2 size, Matrix4x4 viewProjection, GridCell? hover, bool down)
    {
        var tint = _tool switch { GridTool.Erase => EraseTint, GridTool.Box => BoxTint, _ => PaintTint };
        if (_tool == GridTool.Box && _anchor is { } anchor && down && (hover ?? _lastBoxEnd) is { } end)
        {
            foreach (var cell in Box(grid, anchor, end)) Outline(gui, grid, cell, size, viewProjection, tint, fill: 0.18f);
            return;
        }
        if (hover is { } over) Outline(gui, grid, over, size, viewProjection, tint, fill: 0.28f);
    }

    static void Outline(Gui gui, Grid grid, GridCell cell, Vector2 size, Matrix4x4 viewProjection, Vector4 tint, float fill)
    {
        var corners = grid.CornersWorld(cell);
        var points = new Vector2[corners.Length];
        for (var i = 0; i < corners.Length; i++)
            if (!GizmoMath.TryProject(corners[i], viewProjection, size, out points[i])) return;
        gui.OverlayPolygon(points, tint with { W = fill });
        gui.OverlayPolyline(points, tint, closed: true, thickness: 2);
    }
}
