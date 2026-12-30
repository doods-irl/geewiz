using System.Collections;
using System.Numerics;

namespace Geewiz;

/// <summary>What a search over a <see cref="Grid"/> goes by, besides its tiles. Leave out what doesn't matter.</summary>
public sealed record GridWalk
{
    /// <summary>When there is no way to the cell (it is shut, or someone stands there), go to the cell nearest to it that can be reached.</summary>
    public bool OrNearest { get; init; }

    /// <summary>The most a path may cost.</summary>
    public float MaxCost { get; init; } = float.PositiveInfinity;

    /// <summary>Who walks: it isn't in its own way.</summary>
    public GridMover? For { get; init; }

    /// <summary>Goes through cells where others (<see cref="GridMover"/>) stand.</summary>
    public bool ThroughOthers { get; init; }

    /// <summary>Cells it won't enter, besides those that are shut: <c>cell =&gt; onFire.Contains(cell)</c>.</summary>
    public Func<GridCell, bool>? Avoid { get; init; }

    /// <summary>What a cell costs on top of its tile (0 or more): danger, a trap that is known, an enemy's reach.</summary>
    public Func<GridCell, float>? Extra { get; init; }
}

/// <summary>A way over a grid: its cells from the first to the last, both included.</summary>
public sealed class GridPath(IReadOnlyList<GridCell> cells, float cost, bool reaches) : IReadOnlyList<GridCell>
{
    /// <summary>What its steps cost together (<see cref="GridBrush.MoveCost"/>).</summary>
    public float Cost => cost;

    /// <summary>Whether it ends where it was meant to, or only as near as could be (<see cref="GridWalk.OrNearest"/>).</summary>
    public bool Reaches => reaches;

    /// <summary>How many steps it takes.</summary>
    public int Steps => cells.Count - 1;

    public GridCell End => cells[^1];
    public int Count => cells.Count;
    public GridCell this[int index] => cells[index];
    public IEnumerator<GridCell> GetEnumerator() => cells.GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>Every cell that can be reached from one for a cost, with the way to each. Goes through a <c>foreach</c> as its cells, the first one included.</summary>
public sealed class GridReach : IReadOnlyCollection<GridCell>
{
    internal readonly Dictionary<GridCell, float> Costs = [];
    internal readonly Dictionary<GridCell, GridCell> From = [];

    public bool Contains(GridCell cell) => Costs.ContainsKey(cell);

    /// <summary>What it costs to get to a cell, or infinity if it is out of reach.</summary>
    public float CostTo(GridCell cell) => Costs.GetValueOrDefault(cell, float.PositiveInfinity);

    /// <summary>The cheapest way to a cell, or null if it is out of reach.</summary>
    public GridPath? PathTo(GridCell cell) => Costs.TryGetValue(cell, out var cost) ? Trace(cell, cost, true) : null;

    internal GridPath Trace(GridCell cell, float cost, bool reaches)
    {
        List<GridCell> cells = [cell];
        while (From.TryGetValue(cell, out var before)) cells.Add(cell = before);
        cells.Reverse();
        return new(cells, cost, reaches);
    }

    public int Count => Costs.Count;
    public IEnumerator<GridCell> GetEnumerator() => Costs.Keys.GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

// Finding the way over the tiles, and seeing over them.
public sealed partial class Grid
{
    const float LeastCost = 0.01f; // (a step that cost nothing would let a path wander)

    GridBrush? BrushOf(GridTile tile) => tile.Brush >= 0 && tile.Brush < Palette.Count ? Palette[tile.Brush] : null;

    /// <summary>Whether a cell can be walked on: its tile's brush is <see cref="GridBrush.Walkable"/> and it isn't <see cref="GridTile.Blocked"/>. Who stands there doesn't matter.</summary>
    public bool IsOpen(GridCell cell)
    {
        if (TileAt(cell) is { } tile) return !tile.Blocked && BrushOf(tile) is not { Walkable: false };
        if (!EmptyIsOpen) return false;
        var (column, row) = ToOffset(cell);
        return column >= 0 && row >= 0 && column < Columns && row < Rows;
    }

    /// <summary>What a step between two neighbouring cells costs, or infinity if it can't be made.</summary>
    public float StepCost(GridCell from, GridCell to)
    {
        if (!IsOpen(to)) return float.PositiveInfinity;
        var cost = TileAt(to) is { } tile && BrushOf(tile) is { } brush ? Sane(brush.MoveCost) : 1;
        if (!Slanted(from, to)) return cost;
        if (!CutCorners && !(IsOpen(new(from.X, to.Y)) && IsOpen(new(to.X, from.Y)))) return float.PositiveInfinity;
        return cost * Slant;
    }

    bool Slanted(GridCell from, GridCell to) => !IsHex && from.X != to.X && from.Y != to.Y;
    float Slant => float.IsFinite(DiagonalCost) ? MathF.Max(DiagonalCost, LeastCost) : 1;
    static float Sane(float cost) => float.IsFinite(cost) ? MathF.Max(cost, LeastCost) : cost > 0 ? float.PositiveInfinity : 1;

    /// <summary>
    /// The cheapest way from one cell to another over the open tiles (A*), or null if there is none. Goes round cells where a <see cref="GridMover"/> stands. The first
    /// cell needn't be open. <paramref name="walk"/> says more: how much it may cost, what to avoid, whether to go as near as it can.
    /// <code>if (grid.FindPath(here, there) is { } path) grid.Mark("path", path, color);</code>
    /// </summary>
    public GridPath? FindPath(GridCell from, GridCell to, GridWalk? walk = null)
    {
        walk ??= new();
        var search = new GridReach();
        if (from == to) return new([from], 0, true);
        if (!walk.OrNearest && (!IsOpen(to) || walk.Avoid?.Invoke(to) == true)) return null;    // (without looking through the whole map for it)

        // The guess of what is left never says too much: every step at the price of the cheapest tile there is.
        var least = MathF.Min(1, Palette.Where(b => b.Walkable).Select(b => Sane(b.MoveCost)).DefaultIfEmpty(1).Min());
        float Left(GridCell cell)
        {
            int x = Math.Abs(to.X - cell.X), y = Math.Abs(to.Y - cell.Y);
            return least * (IsHex || !Diagonals ? Distance(cell, to) : MathF.Min(Slant, 2) * Math.Min(x, y) + MathF.Min(Slant, 1) * Math.Abs(x - y));
        }

        var (goal, near) = (to, from);
        var nearest = float.PositiveInfinity;
        var middle = CellToLocal(to);
        var reached = Search(from, walk, search, Left, cell =>
        {
            if (cell == goal) return true;
            // Nearest as the crow flies, and of those as near, the cheapest to get to (they come in no strict order).
            var away = Vector3.Distance(CellToLocal(cell), middle);
            if (away < nearest - 1e-3f * Size || away < nearest + 1e-3f * Size && search.Costs[cell] < search.Costs[near]) (nearest, near) = (away, cell);
            return false;
        }, to);
        if (reached) return search.Trace(to, search.Costs[to], true);
        return walk.OrNearest ? search.Trace(near, search.Costs[near], false) : null;
    }

    /// <summary>
    /// Every cell that can be reached from one for at most <paramref name="budget"/>, with what it costs and the way there: where a piece can move this turn.
    /// Unlike <see cref="Range"/> it goes round walls and pays for mud.
    /// </summary>
    public GridReach Reachable(GridCell from, float budget, GridWalk? walk = null)
    {
        var reach = new GridReach();
        walk ??= new();
        Search(from, walk with { MaxCost = MathF.Min(budget, walk.MaxCost) }, reach, null, null, null);
        return reach;
    }

    /// <summary>
    /// A* from a cell, or without a guess (<paramref name="left"/>) everything within the cost, cheapest first. <paramref name="done"/> is asked of each cell once the best way to it is
    /// known. Of ways that cost the same it takes the one nearest the straight line, so a path over open ground doesn't go along two sides of a square.
    /// </summary>
    bool Search(GridCell from, GridWalk walk, GridReach found, Func<GridCell, float>? left, Func<GridCell, bool>? done, GridCell? to)
    {
        var taken = walk.ThroughOthers || Entity?.Scene is not { } scene ? null : new HashSet<GridCell>();
        if (taken is not null)
            foreach (var mover in Entity!.Scene!.Active<GridMover>())
                if (mover != walk.For && mover is { Enabled: true, InTheWay: true } && mover.Grid == this) taken.Add(mover.Cell);

        var (start, along) = (CellToLocal(from), to is { } end ? CellToLocal(end) - CellToLocal(from) : default);
        if (along != default) along = Vector3.Normalize(along);
        float Aside(GridCell cell) => left is null ? 0 : Vector3.Cross(CellToLocal(cell) - start, along).Length();

        var open = new PriorityQueue<GridCell, (float, float)>();
        var closed = new HashSet<GridCell>();
        found.Costs[from] = 0;
        open.Enqueue(from, (0, 0));
        while (open.TryDequeue(out var cell, out _))
        {
            if (!closed.Add(cell)) continue;
            if (done?.Invoke(cell) == true) return true;
            foreach (var step in Directions)
            {
                var next = cell + step;
                if (closed.Contains(next)) continue;
                var cost = StepCost(cell, next);
                if (!float.IsFinite(cost) || taken?.Contains(next) == true || walk.Avoid?.Invoke(next) == true) continue;
                if (walk.Extra is { } extra) cost += MathF.Max(0, extra(next));
                var total = found.Costs[cell] + cost;
                if (!float.IsFinite(total) || total > walk.MaxCost + 1e-3f || found.Costs.TryGetValue(next, out var known) && known <= total) continue;
                (found.Costs[next], found.From[next]) = (total, cell);
                // (Rounded, so that sums that should be equal are, and the second number decides.)
                open.Enqueue(next, (MathF.Round((total + (left?.Invoke(next) ?? 0)) * 1024) / 1024, Aside(next)));
            }
        }
        return false;
    }

    // ---------------------------------------------------------------- seeing

    /// <summary>Whether what is in a cell can't be seen past: its tile's brush <see cref="GridBrush.BlocksSight"/>.</summary>
    public bool HidesWhatIsBehind(GridCell cell) => TileAt(cell) is { } tile && BrushOf(tile) is { BlocksSight: true };

    /// <summary>
    /// Whether a straight line from one cell to another is clear of tiles that block sight. The two cells themselves don't count (a wall can be seen, not what is behind it).
    /// The same both ways. A line exactly along an edge or a corner is clear when either side of it is.
    /// </summary>
    public bool CanSee(GridCell from, GridCell to)
    {
        // On a square grid cell by cell even where slanted steps are allowed: otherwise one could look between two walls that touch at a corner.
        var count = IsHex ? Distance(from, to) : Math.Abs(to.X - from.X) + Math.Abs(to.Y - from.Y);
        if (count < 2) return true;
        bool Clear(float aside) => Line(from, to, count, aside).All(cell => cell == from || cell == to || !HidesWhatIsBehind(cell));
        return Clear(1e-4f) || Clear(-1e-4f);
    }

    /// <summary>The cells within <paramref name="steps"/> steps that can be seen from one, itself included: what a guard watches, a lamp lights, a map has shown.</summary>
    public IEnumerable<GridCell> VisibleFrom(GridCell from, int steps) => Range(from, steps).Where(cell => CanSee(from, cell));

    // ---------------------------------------------------------------- standing on it

    /// <summary>How high above the grid's plane things stand in a cell: the top of its tile (0 without one). In the grid's own space, tiles moved up or down by hand included.</summary>
    public float HeightAt(GridCell cell)
    {
        if (Get(cell) is not { } entity) return 0;
        var height = Vector3.Dot(entity.Transform.Position, Axes.Normal);
        if (BrushOf(entity.Get<GridTile>()!) is not { } brush) return height;
        if (!string.IsNullOrWhiteSpace(brush.Prefab)) return height + brush.StandHeight;
        return height + entity.Transform.Scale.Y * (entity.Get<MeshRenderer>() is { } look ? look.Mesh().Bounds.Max.Y : 0.5f);
    }

    /// <summary>Where to stand in a cell, in the world: the middle of its tile's top.</summary>
    public Vector3 StandPoint(GridCell cell)
    {
        var local = CellToLocal(cell) + Axes.Normal * HeightAt(cell);
        return Entity is null ? local : Vector3.Transform(local, Entity.Transform.WorldMatrix());
    }

    /// <summary>The <see cref="GridMover"/> in a cell, or null.</summary>
    public GridMover? MoverAt(GridCell cell) => Entity?.Scene?.Active<GridMover>().FirstOrDefault(m => m.Enabled && m.Grid == this && m.Cell == cell);

    /// <summary>The cell under the mouse as the main camera sees it, or null: the mouse isn't over the game, or not over the grid's plane. The height of the tiles counts.</summary>
    public GridCell? CellUnderMouse() =>
        Input.MouseOverGame && Camera.Main is { } camera ? CellAlong(camera.ScreenPointToRay(Input.MousePosition)) : null;

    /// <summary>The cell whose tile a ray comes to first, its top or its side. Like <see cref="RayToCell"/>, which only knows the flat grid.</summary>
    public GridCell? CellAlong(Ray ray)
    {
        if (!Matrix4x4.Invert(Entity?.Transform.WorldMatrix() ?? Matrix4x4.Identity, out var inverse)) return null;
        var local = ray.Transform(inverse);
        var (height, falls) = (Vector3.Dot(local.Origin, Axes.Normal), Vector3.Dot(local.Direction, Axes.Normal));
        var ground = RayToCell(ray);
        if (height <= 0 || falls >= -1e-6f) return ground;

        // From where it comes under the highest tile a palette makes (or two cells up, for ones moved by hand) down to the plane, a tenth of a cell at a time.
        var top = Palette.Select(b => string.IsNullOrWhiteSpace(b.Prefab) ? b.Thickness : b.StandHeight).Append(Size * 2).Max();
        var (from, to) = (MathF.Max(0, (height - top) / -falls), height / -falls);
        var steps = Math.Clamp((int)MathF.Ceiling((to - from) * local.Direction.Length() / (Size * 0.1f)), 1, 400);
        for (var i = 0; i < steps; i++)
        {
            var point = local.At(from + (to - from) * i / steps);
            var cell = LocalToCell(point);
            if (IsOccupied(cell) && Vector3.Dot(point, Axes.Normal) <= HeightAt(cell)) return cell;
        }
        return ground;
    }
}
