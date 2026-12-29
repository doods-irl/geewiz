using System.Numerics;
using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>The shape of a grid's cells.</summary>
public enum GridShape { Square, Hex }

/// <summary>Which way a hex grid's cells point: a corner at the top (rows sit side by side) or a flat edge at the top (columns do).</summary>
public enum HexOrientation { PointyTop, FlatTop }

/// <summary>Which way the grid lies: XZ is the ground, XY a wall facing forward or back, YZ a wall facing sideways.</summary>
public enum GridPlane { XZ, XY, YZ }

/// <summary>
/// A cell of a grid, by two whole numbers. On a square grid, X is the column and Y the row. On a hex grid, they are axial
/// coordinates (q and r), where a cell's six neighbours are one step along each of three lines; use <see cref="Grid.FromOffset"/>
/// to think in rows and columns instead.
/// </summary>
public readonly record struct GridCell(int X, int Y)
{
    public static GridCell operator +(GridCell a, GridCell b) => new(a.X + b.X, a.Y + b.Y);
    public static GridCell operator -(GridCell a, GridCell b) => new(a.X - b.X, a.Y - b.Y);
    public override string ToString() => $"({X}, {Y})";
}

/// <summary>One thing that can be painted into a grid: a prefab, or a plain shape. A grid's palette is a list of these.</summary>
public sealed class GridBrush
{
    public string Name { get; set; } = "Tile";

    /// <summary>A prefab (e.g. "Assets/Prefabs/Tree.prefab") or 3D model file in the project to place in each cell. Empty: a plain <see cref="Shape"/>.</summary>
    public string Prefab { get; set; } = "";

    /// <summary>What to draw when there's no prefab: a block that fits the cell (a hexagonal block on a hex grid, with <see cref="PrimitiveShape.Cube"/>).</summary>
    public PrimitiveShape Shape { get; set; } = PrimitiveShape.Cube;

    /// <summary>The colour of a plain shape.</summary>
    public Vector4 Color { get; set; } = new(0.55f, 0.75f, 0.45f, 1);

    /// <summary>How thick a plain block is, in metres.</summary>
    public float Thickness { get; set; } = 0.2f;

    /// <summary>How likely this one is picked when painting randomly or filling, against the others.</summary>
    public float Weight { get; set; } = 1;

    /// <summary>Whether a <see cref="GridMover"/> can stand on it, and a path (<see cref="Grid.FindPath"/>) go over it. Off for walls, water, chasms.</summary>
    public bool Walkable { get; set; } = true;

    /// <summary>What a step onto it costs: 1 as usual, 0.5 for a road that is quick, 3 for mud. Paths go the cheapest way.</summary>
    public float MoveCost { get; set; } = 1;

    /// <summary>Nobody sees past it (<see cref="Grid.CanSee"/>).</summary>
    public bool BlocksSight { get; set; }

    /// <summary>How high above the cell's middle things stand on it, for a prefab or a model. (A plain block's top is known.)</summary>
    public float StandHeight { get; set; }
}

/// <summary>
/// Marks an object as sitting in a cell of the <see cref="Grid"/> it is a child of. Painting puts one on each tile; the grid finds its
/// tiles by them, so tiles can also be made, moved or deleted by hand like any other object.
/// </summary>
public sealed class GridTile : Component
{
    public int X { get; set; }
    public int Y { get; set; }

    /// <summary>Which of the grid's palette brushes made it, or -1 for a tile that was added by hand.</summary>
    public int Brush { get; set; } = -1;

    /// <summary>How many steps it is turned, each a quarter turn on a square grid and a sixth on a hex grid.</summary>
    public int Rotation { get; set; }

    /// <summary>Shut, whatever its brush says: a closed door, a tile that is on fire. Scripts can turn it on and off while the game runs.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool Blocked { get; set; }

    [JsonIgnore, Hide] public GridCell Cell { get => new(X, Y); set => (X, Y) = (value.X, value.Y); }
}

/// <summary>
/// A grid of square or hexagonal cells that other objects are placed in: tiles, units, plants, rooms. Paint into it in the Scene view
/// or generate fills and patterns; each tile is a child object with a <see cref="GridTile"/>, so it is a normal prefab instance you
/// can select and change. Scripts look things up by cell: <c>grid.Get(grid.WorldToCell(point))</c>, <c>grid.Neighbors(cell)</c>,
/// <c>grid.Distance(a, b)</c>. Cells are centred on whole-number positions, so cell (0, 0) is at the grid's origin.
/// </summary>
public sealed partial class Grid : Component
{
    public GridShape Shape { get; set; } = GridShape.Square;
    public HexOrientation Orientation { get; set; } = HexOrientation.PointyTop;
    public GridPlane Plane { get; set; } = GridPlane.XZ;

    /// <summary>The distance between the centres of two neighbouring cells, in metres.</summary>
    public float CellSize { get; set; } = 1;

    /// <summary>On a square grid, whether the corner cells count as neighbours (eight instead of four) and a diagonal step is one move.</summary>
    public bool Diagonals { get; set; }

    /// <summary>On a square grid with <see cref="Diagonals"/>, how much more a slanted step costs than a straight one: about 1.41 is how much longer it is, 1 for board games that count it as one.</summary>
    public float DiagonalCost { get; set; } = 1.4142f;

    /// <summary>Slanted steps may squeeze past the corner of something shut. Off: both cells beside the step must be open.</summary>
    public bool CutCorners { get; set; }

    /// <summary>Cells with no tile are open ground, as far as the grid's <see cref="Columns"/> and <see cref="Rows"/>. Off: only tiles can be walked on.</summary>
    public bool EmptyIsOpen { get; set; }

    /// <summary>How many columns the grid shows and fills when generating (cells 0..Columns-1 across).</summary>
    public int Columns { get; set; } = 10;

    /// <summary>How many rows the grid shows and fills when generating.</summary>
    public int Rows { get; set; } = 10;

    /// <summary>Draws the cells' outlines in the Scene view while the grid is selected.</summary>
    public bool ShowGrid { get; set; } = true;

    /// <summary>What can be painted.</summary>
    public List<GridBrush> Palette { get; set; } = [new GridBrush { Name = "Grass" }];

    // ---------------------------------------------------------------- where cells are

    const float Sqrt3 = 1.7320508f;

    /// <summary>Which way is across and up the grid, and which way is out of it.</summary>
    public (Vector3 U, Vector3 V, Vector3 Normal) Axes => Plane switch
    {
        GridPlane.XY => (Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ),
        GridPlane.YZ => (Vector3.UnitZ, Vector3.UnitY, Vector3.UnitX),
        _ => (Vector3.UnitX, Vector3.UnitZ, Vector3.UnitY),
    };

    bool IsHex => Shape == GridShape.Hex;
    bool Pointy => Orientation == HexOrientation.PointyTop;
    float Size => MathF.Max(1e-4f, CellSize);

    /// <summary>The centre of a cell in the grid's own space.</summary>
    public Vector3 CellToLocal(GridCell cell)
    {
        var (u, v) = IsHex
            ? Pointy ? (Size * (cell.X + cell.Y / 2f), Size * Sqrt3 / 2 * cell.Y)
                     : (Size * Sqrt3 / 2 * cell.X, Size * (cell.Y + cell.X / 2f))
            : (Size * cell.X, Size * cell.Y);
        var axes = Axes;
        return axes.U * u + axes.V * v;
    }

    /// <summary>The centre of a cell in the world.</summary>
    public Vector3 CellToWorld(GridCell cell) => Entity is null ? CellToLocal(cell) : Vector3.Transform(CellToLocal(cell), Entity.Transform.WorldMatrix());

    /// <summary>The cell a point in the grid's own space is in (its height off the grid doesn't matter).</summary>
    public GridCell LocalToCell(Vector3 local)
    {
        var axes = Axes;
        var (u, v) = (Vector3.Dot(local, axes.U), Vector3.Dot(local, axes.V));
        if (!IsHex) return new GridCell((int)MathF.Floor(u / Size + 0.5f), (int)MathF.Floor(v / Size + 0.5f));
        float q, r;
        if (Pointy) { r = v / (Size * Sqrt3 / 2); q = u / Size - r / 2; }
        else { q = u / (Size * Sqrt3 / 2); r = v / Size - q / 2; }
        return RoundHex(q, r);
    }

    /// <summary>The cell a world point is in.</summary>
    public GridCell WorldToCell(Vector3 world)
    {
        if (Entity is not null && Matrix4x4.Invert(Entity.Transform.WorldMatrix(), out var inverse)) world = Vector3.Transform(world, inverse);
        return LocalToCell(world);
    }

    /// <summary>The cell a ray crosses the grid's plane in, or null if it never does (it's parallel, or the plane is behind it).</summary>
    public GridCell? RayToCell(Ray ray)
    {
        var world = Entity?.Transform.WorldMatrix() ?? Matrix4x4.Identity;
        var normal = Vector3.Normalize(Vector3.TransformNormal(Axes.Normal, world));
        var origin = world.Translation;
        var denominator = Vector3.Dot(ray.Direction, normal);
        if (MathF.Abs(denominator) < 1e-6f) return null;
        var t = Vector3.Dot(origin - ray.Origin, normal) / denominator;
        return t < 0 ? null : WorldToCell(ray.Origin + ray.Direction * t);
    }

    static GridCell RoundHex(float q, float r)
    {
        // Cube rounding: round all three coordinates, then fix the one that rounded furthest.
        var s = -q - r;
        float rq = MathF.Round(q), rr = MathF.Round(r), rs = MathF.Round(s);
        float dq = MathF.Abs(rq - q), dr = MathF.Abs(rr - r), ds = MathF.Abs(rs - s);
        if (dq > dr && dq > ds) rq = -rr - rs;
        else if (dr > ds) rr = -rq - rs;
        return new GridCell((int)rq, (int)rr);
    }

    /// <summary>The corners of a cell, in order round it, in the grid's own space.</summary>
    public Vector3[] CornersLocal(GridCell cell)
    {
        var centre = CellToLocal(cell);
        var axes = Axes;
        if (!IsHex)
        {
            var h = Size / 2;
            return [centre + axes.U * -h + axes.V * -h, centre + axes.U * h + axes.V * -h, centre + axes.U * h + axes.V * h, centre + axes.U * -h + axes.V * h];
        }
        var radius = Size / Sqrt3;
        var corners = new Vector3[6];
        for (var k = 0; k < 6; k++)
        {
            var angle = float.DegreesToRadians((Pointy ? 30 : 0) + 60 * k);
            corners[k] = centre + axes.U * (radius * MathF.Cos(angle)) + axes.V * (radius * MathF.Sin(angle));
        }
        return corners;
    }

    /// <summary>The corners of a cell in the world.</summary>
    public Vector3[] CornersWorld(GridCell cell)
    {
        var corners = CornersLocal(cell);
        if (Entity is null) return corners;
        var world = Entity.Transform.WorldMatrix();
        return [.. corners.Select(c => Vector3.Transform(c, world))];
    }

    // ---------------------------------------------------------------- neighbours, distance, shapes

    static readonly GridCell[] HexSteps = [new(1, 0), new(1, -1), new(0, -1), new(-1, 0), new(-1, 1), new(0, 1)];
    static readonly GridCell[] SquareSteps = [new(1, 0), new(0, 1), new(-1, 0), new(0, -1)];
    static readonly GridCell[] SquareStepsWithDiagonals = [new(1, 0), new(1, 1), new(0, 1), new(-1, 1), new(-1, 0), new(-1, -1), new(0, -1), new(1, -1)];

    /// <summary>The steps from a cell to its neighbours: 4 or 8 on a square grid, 6 on a hex grid, going round.</summary>
    public IReadOnlyList<GridCell> Directions => IsHex ? HexSteps : Diagonals ? SquareStepsWithDiagonals : SquareSteps;

    /// <summary>The cells next to a cell, going round it.</summary>
    public IEnumerable<GridCell> Neighbors(GridCell cell) => Directions.Select(d => cell + d);

    /// <summary>How many steps it takes to get from one cell to another (diagonals count as one step when <see cref="Diagonals"/> is on).</summary>
    public int Distance(GridCell a, GridCell b)
    {
        int dx = b.X - a.X, dy = b.Y - a.Y;
        if (IsHex) return (Math.Abs(dx) + Math.Abs(dy) + Math.Abs(dx + dy)) / 2;
        return Diagonals ? Math.Max(Math.Abs(dx), Math.Abs(dy)) : Math.Abs(dx) + Math.Abs(dy);
    }

    /// <summary>Every cell within <paramref name="steps"/> steps of a cell, itself included: a hexagon, a diamond, or a square with diagonals.</summary>
    public IEnumerable<GridCell> Range(GridCell centre, int steps)
    {
        for (var x = -steps; x <= steps; x++)
            for (var y = -steps; y <= steps; y++)
            {
                var cell = new GridCell(centre.X + x, centre.Y + y);
                if (Distance(centre, cell) <= steps) yield return cell;
            }
    }

    /// <summary>The cells exactly <paramref name="steps"/> steps from a cell: a ring round it.</summary>
    public IEnumerable<GridCell> Ring(GridCell centre, int steps) => steps <= 0 ? [centre] : Range(centre, steps).Where(c => Distance(centre, c) == steps);

    /// <summary>The cells on the way from one to another, both included, in a straight line.</summary>
    public IReadOnlyList<GridCell> Line(GridCell from, GridCell to)
    {
        var count = Math.Max(1, Distance(from, to));
        return Line(from, to, count, 1e-4f);
    }

    List<GridCell> Line(GridCell from, GridCell to, int count, float aside)
    {
        var cells = new List<GridCell>(count + 1);
        // A hair off-centre, so a line straight between two cells doesn't tie on an edge. On a square grid it is off to the line's side, not along it: along it, both
        // coordinates would turn over at once, and a grid without diagonals would get a slanted step.
        var asideY = !IsHex && (long)(to.X - from.X) * (to.Y - from.Y) > 0 ? -aside : aside;
        for (var i = 0; i <= count; i++)
        {
            var t = i / (float)count;
            float x = from.X + (to.X - from.X) * t + aside, y = from.Y + (to.Y - from.Y) * t + asideY;
            cells.Add(IsHex ? RoundHex(x, y) : new GridCell((int)MathF.Round(x), (int)MathF.Round(y)));
        }
        return cells;
    }

    /// <summary>
    /// The cells of a block <paramref name="columns"/> across and <paramref name="rows"/> down, starting at (0, 0) and looking like a
    /// rectangle on either kind of grid (on a hex grid, alternate rows or columns are shifted half a cell).
    /// </summary>
    public IEnumerable<GridCell> Rectangle(int columns, int rows)
    {
        for (var row = 0; row < rows; row++)
            for (var column = 0; column < columns; column++) yield return FromOffset(column, row);
    }

    /// <summary>The grid's own block: <see cref="Columns"/> by <see cref="Rows"/>.</summary>
    public IEnumerable<GridCell> Area => Rectangle(Columns, Rows);

    /// <summary>The cell at a column and row counted like a rectangle (the same as the cell on a square grid).</summary>
    public GridCell FromOffset(int column, int row) => !IsHex ? new GridCell(column, row)
        : Pointy ? new GridCell(column - (row - (row & 1)) / 2, row)
                 : new GridCell(column, row - (column - (column & 1)) / 2);

    /// <summary>The column and row of a cell counted like a rectangle.</summary>
    public (int Column, int Row) ToOffset(GridCell cell) => !IsHex ? (cell.X, cell.Y)
        : Pointy ? (cell.X + (cell.Y - (cell.Y & 1)) / 2, cell.Y)
                 : (cell.X, cell.Y + (cell.X - (cell.X & 1)) / 2);

    /// <summary>One quarter turn on a square grid, one sixth on a hex grid: how far a tile turns for each step of rotation.</summary>
    public float RotationStepDegrees => IsHex ? 60 : 90;

    public int RotationSteps => IsHex ? 6 : 4;

    // ---------------------------------------------------------------- what is in the cells

    [JsonIgnore, Hide] Dictionary<GridCell, Entity>? _index;
    [JsonIgnore, Hide] int _indexedChildren = -1;

    /// <summary>Every tile: the child objects that have a <see cref="GridTile"/>.</summary>
    public IEnumerable<GridTile> Tiles => Entity is null ? [] : Entity.Children.Select(c => c.Get<GridTile>()).OfType<GridTile>();

    /// <summary>The object in a cell, or null if it's empty.</summary>
    public Entity? Get(GridCell cell)
    {
        var index = Index();
        if (index.TryGetValue(cell, out var entity))
        {
            if (entity.Parent == Entity && entity.Get<GridTile>() is { } tile && tile.Cell == cell) return entity;
            _index = null; // changed behind our back: look again
            return Index().GetValueOrDefault(cell);
        }
        return null;
    }

    /// <summary>The tile in a cell, or null.</summary>
    public GridTile? TileAt(GridCell cell) => Get(cell)?.Get<GridTile>();

    /// <summary>The component of type <typeparamref name="T"/> on what is in a cell, or null.</summary>
    public T? Get<T>(GridCell cell) where T : Component => Get(cell)?.Get<T>();

    public bool IsOccupied(GridCell cell) => Get(cell) is not null;

    /// <summary>Notes that tiles were added, moved or removed by something other than this grid, so cells are looked up afresh.</summary>
    public void Refresh() => _index = null;

    Dictionary<GridCell, Entity> Index()
    {
        var children = Entity?.Children.Count ?? 0;
        if (_index is null || _indexedChildren != children)
        {
            _index = [];
            if (Entity is not null)
                foreach (var child in Entity.Children)
                    if (child.Get<GridTile>() is { } tile) _index[tile.Cell] = child; // if two share a cell, the later wins
            _indexedChildren = children;
        }
        return _index;
    }

    /// <summary>Which palette brush to use for a random pick, from a number from 0 to 1 (by the brushes' weights).</summary>
    public int PickBrush(float random)
    {
        var total = Palette.Sum(b => MathF.Max(0, b.Weight));
        if (Palette.Count == 0) return -1;
        if (total <= 0) return Math.Min(Palette.Count - 1, (int)(random * Palette.Count));
        var target = random * total;
        for (var i = 0; i < Palette.Count; i++)
        {
            target -= MathF.Max(0, Palette[i].Weight);
            if (target < 0) return i;
        }
        return Palette.Count - 1;
    }

    /// <summary>
    /// Makes the object for a cell from a palette brush (a prefab instance, or a plain block that fits the cell), set in place with the
    /// rotation, but not yet in the scene. Placing it there (under this grid's object) is up to the caller: <see cref="Place"/>
    /// does it for a running game, and the editor does it undoably.
    /// </summary>
    public Entity CreateTile(GridCell cell, int brushIndex, int rotation = 0)
    {
        var brush = brushIndex >= 0 && brushIndex < Palette.Count ? Palette[brushIndex] : new GridBrush();
        Entity entity;
        float turn = 0;
        if (!string.IsNullOrWhiteSpace(brush.Prefab) && Prefabs.Instantiate(brush.Prefab) is { } instance) entity = instance;
        else if (!string.IsNullOrWhiteSpace(brush.Prefab) && Models.IsModel(brush.Prefab))
        {
            entity = new Entity { Name = brush.Name }; // a 3D model file: drawn as it is
            entity.Add(new MeshRenderer { Model = brush.Prefab });
        }
        else
        {
            entity = new Entity { Name = brush.Name };
            var shape = IsHex && brush.Shape == PrimitiveShape.Cube ? PrimitiveShape.Hexagon : brush.Shape;
            var renderer = new MeshRenderer { Shape = shape, Color = brush.Color };
            entity.Add(renderer);
            var thickness = MathF.Max(0.001f, brush.Thickness);
            var fit = Size * 0.96f; // a thin gap between neighbours shows the cells
            entity.Transform.Scale = new Vector3(fit, thickness, fit);
            if (shape == PrimitiveShape.Hexagon && !Pointy) turn = 30; // the hexagon block is built pointy-topped
        }
        entity.Name = $"{brush.Name} {cell}";
        Position(entity, cell, rotation, turn);
        var tile = entity.Get<GridTile>();
        if (tile is null) { tile = new GridTile(); entity.Add(tile); }
        tile.Cell = cell;
        tile.Brush = brushIndex;
        tile.Rotation = rotation;
        return entity;
    }

    /// <summary>Moves and turns an object to sit in a cell (in this grid's space): turned <paramref name="rotation"/> steps, and a further <paramref name="extraDegrees"/>.</summary>
    public void Position(Entity entity, GridCell cell, int rotation = 0, float extraDegrees = 0)
    {
        var axes = Axes;
        var spin = Quaternion.CreateFromAxisAngle(axes.Normal, float.DegreesToRadians(rotation * RotationStepDegrees + extraDegrees));
        // Shapes are built standing on the ground (up is Y), so on a wall they're turned to stand out of it.
        var stand = Plane switch
        {
            GridPlane.XY => Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2),
            GridPlane.YZ => Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -MathF.PI / 2),
            _ => Quaternion.Identity,
        };
        entity.Transform.Position = CellToLocal(cell);
        entity.Transform.Rotation = Transform.ToEulerDegrees(spin * stand);
    }

    /// <summary>
    /// For a game that's running: puts a palette brush's object in a cell, replacing what is there. Returns it. (The editor paints with
    /// the Scene view tools, which can be undone.)
    /// </summary>
    public Entity? Place(GridCell cell, int brushIndex, int rotation = 0)
    {
        if (Entity?.Scene is not { } scene) { Core.Log.Warning("The grid isn't in a scene, so nothing can be placed in it."); return null; }
        Clear(cell);
        var entity = CreateTile(cell, brushIndex, rotation);
        scene.Attach(entity, Entity);
        // (Noted here rather than looked up afresh, which would go through every tile for each one placed.)
        if (_index is not null && _indexedChildren == Entity.Children.Count - 1) (_index[cell], _indexedChildren) = (entity, Entity.Children.Count);
        else Refresh();
        return entity;
    }

    /// <summary>Empties the whole grid, while a game runs.</summary>
    public void Clear() { foreach (var tile in Tiles.ToList()) Clear(tile.Cell); }

    /// <summary>For a game that's running: removes what is in a cell.</summary>
    public void Clear(GridCell cell)
    {
        if (Get(cell) is not { } entity) return;
        if (entity.Get<GridTile>() is { } tile) entity.Remove(tile); // gone from lookups at once; the object is destroyed at the end of the frame
        ScriptRunner.QueueDestroy(entity);
        _index?.Remove(cell);
    }
}
