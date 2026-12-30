namespace Geewiz;

/// <summary>What a cell of a made-up map is.</summary>
public enum GridPart { Floor, Corridor, Door, Wall }

/// <summary>How <see cref="GridMaps.Dungeon"/> lays out rooms.</summary>
public sealed record GridDungeonPlan
{
    /// <summary>The most rooms there are; fewer when there is no more space.</summary>
    public int Rooms { get; init; } = 12;

    /// <summary>The least and the most cells a room is across, and deep.</summary>
    public int SmallestRoom { get; init; } = 3;
    public int LargestRoom { get; init; } = 8;

    /// <summary>How many ways round there are, besides the ones that join every room to the rest: 0 none (every room but the ends is on the only way), 1 many.</summary>
    public float Loops { get; init; } = 0.2f;

    /// <summary>How much corridors wander: 0 straight there, 1 like an old mine.</summary>
    public float Winding { get; init; } = 0.3f;

    public bool Doors { get; init; } = true;
}

/// <summary>A room of a dungeon: its cells, and the one in its middle.</summary>
public sealed record GridRoom(IReadOnlyList<GridCell> Cells, GridCell Middle);

/// <summary>A dungeon or a cave that was made up: what each of its cells is. Nothing is in the scene until <see cref="Place"/>.</summary>
public sealed class GridMap
{
    /// <summary>Its cells: floors, corridors, doors, and the walls round them. What isn't here is solid rock that nobody sees.</summary>
    public Dictionary<GridCell, GridPart> Cells { get; } = [];

    /// <summary>A dungeon's rooms (a cave has none).</summary>
    public List<GridRoom> Rooms { get; } = [];

    /// <summary>A good place to begin, and the one furthest from it on foot: the way out, the treasure.</summary>
    public GridCell Start { get; internal set; }
    public GridCell End { get; internal set; }

    /// <summary>Every cell one can stand in.</summary>
    public IEnumerable<GridCell> Open => Cells.Where(c => c.Value != GridPart.Wall).Select(c => c.Key);

    public bool IsOpen(GridCell cell) => Cells.TryGetValue(cell, out var part) && part != GridPart.Wall;

    /// <summary>
    /// Puts it into a grid while a game runs, each part with a brush of the grid's palette (by number; -1 leaves those cells empty). A corridor without a brush of its own gets the floor's, as a door does.
    /// </summary>
    public void Place(Grid grid, int floor = 0, int wall = 1, int corridor = -1, int door = -1)
    {
        foreach (var (cell, part) in Cells)
            if (BrushFor(part, floor, wall, corridor, door) is >= 0 and var brush) grid.Place(cell, brush);
    }

    public static int BrushFor(GridPart part, int floor, int wall, int corridor, int door) => part switch
    {
        GridPart.Wall => wall,
        GridPart.Corridor when corridor >= 0 => corridor,
        GridPart.Door when door >= 0 => door,
        _ => floor,
    };
}

/// <summary>
/// Makes up dungeons and caves on a <see cref="Grid"/>, square or hexagonal. The same seed gives the same map. Every open cell can be reached from every other, whatever the settings.
/// <code>
/// var map = GridMaps.Dungeon(grid, 40, 30, seed: 7);
/// map.Place(grid, floor: 0, wall: 1);
/// hero.Warp(map.Start);
/// </code>
/// </summary>
public static class GridMaps
{
    /// <summary>
    /// Rooms joined by corridors, in a block of <paramref name="columns"/> by <paramref name="rows"/> cells from (0, 0). The rooms are scattered, the shortest corridors that join them all are dug, and then some more
    /// (<see cref="GridDungeonPlan.Loops"/>) so that there is more than one way round.
    /// </summary>
    public static GridMap Dungeon(Grid grid, int columns, int rows, int seed = 1, GridDungeonPlan? plan = null)
    {
        plan ??= new();
        (columns, rows) = (Math.Clamp(columns, 5, 500), Math.Clamp(rows, 5, 500));
        var random = new RandomStream(unchecked((uint)seed));
        var map = new GridMap();

        // Rooms, with at least two cells of rock between them, so that each keeps a wall of its own.
        var boxes = new List<(int X, int Y, int W, int H)>();
        var least = Math.Clamp(plan.SmallestRoom, 2, Math.Min(columns, rows) - 2);
        var most = Math.Max(least, plan.LargestRoom);
        for (var tries = 0; tries < plan.Rooms * 40 && boxes.Count < plan.Rooms; tries++)
        {
            var (w, h) = (Math.Min(random.Int(least, most + 1), columns - 2), Math.Min(random.Int(least, most + 1), rows - 2));
            var (x, y) = (random.Int(1, columns - w), random.Int(1, rows - h));
            if (!boxes.Any(b => x < b.X + b.W + 2 && b.X < x + w + 2 && y < b.Y + b.H + 2 && b.Y < y + h + 2)) boxes.Add((x, y, w, h));
        }
        if (boxes.Count == 0) boxes.Add((1, 1, least, least));
        var inRoom = new Dictionary<GridCell, int>();
        foreach (var (x, y, w, h) in boxes)
        {
            var cells = new List<GridCell>();
            for (var row = y; row < y + h; row++) for (var column = x; column < x + w; column++) cells.Add(grid.FromOffset(column, row));
            foreach (var cell in cells) (map.Cells[cell], inRoom[cell]) = (GridPart.Floor, map.Rooms.Count);
            map.Rooms.Add(new(cells, grid.FromOffset(x + w / 2, y + h / 2)));
        }

        // The shortest corridors that join all of them (a spanning tree), then some of the short ones that are left.
        float Between(int a, int b) => System.Numerics.Vector3.Distance(grid.CellToLocal(map.Rooms[a].Middle), grid.CellToLocal(map.Rooms[b].Middle));
        var pairs = Enumerable.Range(0, boxes.Count).SelectMany(a => Enumerable.Range(a + 1, boxes.Count - a - 1).Select(b => (A: a, B: b))).OrderBy(p => Between(p.A, p.B)).ToList();
        var group = Enumerable.Range(0, boxes.Count).ToArray();
        int GroupOf(int room) { while (group[room] != room) room = group[room]; return room; }
        var (joins, spare) = (new List<(int A, int B)>(), new List<(int A, int B)>());
        foreach (var pair in pairs)
        {
            var (a, b) = (GroupOf(pair.A), GroupOf(pair.B));
            if (a == b) { spare.Add(pair); continue; }
            group[a] = b;
            joins.Add(pair);
        }
        joins.AddRange(spare.Take(boxes.Count * 2).Where(_ => random.Chance(Math.Clamp(plan.Loops, 0, 1))));

        // Each is dug the cheapest way: along what is dug already, round other rooms, and through rock of uneven hardness when it is to wander.
        var doors = new List<GridCell>();
        foreach (var (a, b) in joins)
        {
            float Hardness(GridCell from, GridCell to)
            {
                if (inRoom.TryGetValue(to, out var room)) return room == a || room == b ? 0.6f : 8;
                if (map.Cells.ContainsKey(to)) return 0.5f;
                return 1 + Math.Clamp(plan.Winding, 0, 1) * 5 * GridGenerator.Hash(seed, to, 11);
            }
            var way = Dig(grid, columns, rows, map.Rooms[a].Middle, map.Rooms[b].Middle, Hardness);
            for (var i = 0; i < way.Count; i++)
            {
                map.Cells.TryAdd(way[i], GridPart.Corridor);
                if (inRoom.ContainsKey(way[i])) continue;
                if (i > 0 && inRoom.ContainsKey(way[i - 1]) || i + 1 < way.Count && inRoom.ContainsKey(way[i + 1])) doors.Add(way[i]);
            }
        }

        // A door only where it fills its opening: exactly one way in and one way out, across from each other.
        if (plan.Doors)
            foreach (var cell in doors)
            {
                var open = Steps(grid).Where(s => map.IsOpen(cell + s)).ToList();
                if (open.Count == 2 && open[0] + open[1] == default && !Steps(grid).Any(s => map.Cells.GetValueOrDefault(cell + s) == GridPart.Door)) map.Cells[cell] = GridPart.Door;
            }

        Finish(grid, map, map.Rooms.Select(r => r.Middle).ToList());
        return map;
    }

    /// <summary>
    /// A cave in a block of <paramref name="columns"/> by <paramref name="rows"/> cells from (0, 0): rock scattered at random, then worn smooth a few times by its neighbours. Small hollows are filled, and
    /// those that are left are joined.
    /// </summary>
    /// <param name="openness">How much of it is hollow: 0.3 cramped, 0.7 a great hall.</param>
    public static GridMap Cave(Grid grid, int columns, int rows, int seed = 1, float openness = 0.5f)
    {
        (columns, rows) = (Math.Clamp(columns, 5, 500), Math.Clamp(rows, 5, 500));
        openness = float.IsFinite(openness) ? Math.Clamp(openness, 0, 1) : 0.5f;
        var round = Around(grid);
        var hollow = new HashSet<GridCell>();
        bool Inside(GridCell cell) => IsInside(grid, columns, rows, cell);
        var inside = grid.Rectangle(columns, rows).Where(Inside).ToList();
        // (A cell stays as it is when its neighbours are evenly split, so what is scattered at first leans the same way as what is asked for.)
        foreach (var cell in inside) if (GridGenerator.Hash(seed, cell, 21) < 0.3f + openness * 0.5f) hollow.Add(cell);
        for (var pass = 0; pass < 5; pass++)
        {
            var next = new HashSet<GridCell>();
            foreach (var cell in inside)
            {
                var open = round.Count(s => hollow.Contains(cell + s));
                if (open * 2 > round.Length || open * 2 == round.Length && hollow.Contains(cell)) next.Add(cell);
            }
            hollow = next;
        }

        // The separate hollows, biggest first; the least are filled in again.
        var parts = new List<List<GridCell>>();
        var left = new HashSet<GridCell>(hollow);
        foreach (var cell in inside)
        {
            if (!left.Contains(cell)) continue;
            var part = Pathfinding.Flood(cell, c => Steps(grid).Select(s => c + s), left.Contains, int.MaxValue);
            left.ExceptWith(part);
            parts.Add(part);
        }
        parts = [.. parts.OrderByDescending(p => p.Count)];
        if (parts.Count == 0) parts.Add([grid.FromOffset(columns / 2, rows / 2)]);
        parts = [.. parts.Where((p, i) => i == 0 || p.Count >= Math.Max(6, parts[0].Count / 40))];

        var map = new GridMap();
        foreach (var cell in parts[0]) map.Cells[cell] = GridPart.Floor;
        var main = MiddleOf(grid, parts[0]);
        foreach (var part in parts.Skip(1))
        {
            var mine = part.ToHashSet();
            foreach (var cell in Dig(grid, columns, rows, MiddleOf(grid, part), main, (_, to) => map.Cells.ContainsKey(to) || mine.Contains(to) ? 0.2f : 1 + 2 * GridGenerator.Hash(seed, to, 22))) map.Cells.TryAdd(cell, GridPart.Corridor);
            foreach (var cell in part) map.Cells[cell] = GridPart.Floor;
        }
        Finish(grid, map, null);
        return map;
    }

    // ---------------------------------------------------------------- what they share

    /// <summary>Steps one can always walk: never slanted ones, so that a map holds together whatever the grid's Diagonals say.</summary>
    static GridCell[] Steps(Grid grid) => grid.Shape == GridShape.Hex ? Six : Four;
    static readonly GridCell[] Four = [new(1, 0), new(0, 1), new(-1, 0), new(0, -1)];
    static readonly GridCell[] Six = [new(1, 0), new(1, -1), new(0, -1), new(-1, 0), new(-1, 1), new(0, 1)];
    static readonly GridCell[] Eight = [new(1, 0), new(1, 1), new(0, 1), new(-1, 1), new(-1, 0), new(-1, -1), new(0, -1), new(1, -1)];

    /// <summary>All the cells that touch one, corners included: where its walls go.</summary>
    internal static GridCell[] Around(Grid grid) => grid.Shape == GridShape.Hex ? Six : Eight;

    /// <summary>In the block and not on its edge, which stays rock.</summary>
    static bool IsInside(Grid grid, int columns, int rows, GridCell cell)
    {
        var (column, row) = grid.ToOffset(cell);
        return column > 0 && row > 0 && column < columns - 1 && row < rows - 1;
    }

    static List<GridCell> Dig(Grid grid, int columns, int rows, GridCell from, GridCell to, Func<GridCell, GridCell, float> hardness) =>
        Pathfinding.AStar(from, to, c => Steps(grid).Select(s => c + s).Where(n => IsInside(grid, columns, rows, n)), hardness, (_, _) => 0, int.MaxValue) ?? [];

    /// <summary>The cell of a hollow nearest its middle.</summary>
    static GridCell MiddleOf(Grid grid, List<GridCell> cells)
    {
        var middle = cells.Aggregate(System.Numerics.Vector3.Zero, (sum, c) => sum + grid.CellToLocal(c)) / cells.Count;
        return cells.MinBy(c => System.Numerics.Vector3.DistanceSquared(grid.CellToLocal(c), middle));
    }

    /// <summary>Walls round everything open, and the two ends of the longest way through it (between <paramref name="places"/>, if given).</summary>
    static void Finish(Grid grid, GridMap map, List<GridCell>? places)
    {
        var open = map.Open.ToList();
        foreach (var cell in open) foreach (var step in Around(grid)) map.Cells.TryAdd(cell + step, GridPart.Wall);
        GridCell Furthest(GridCell from)
        {
            var far = Pathfinding.CostMap([from], c => Steps(grid).Select(s => c + s).Where(map.IsOpen), (_, _) => 1);
            return (places ?? open).MaxBy(c => far.GetValueOrDefault(c, -1));
        }
        map.Start = Furthest((places ?? open)[0]);
        map.End = Furthest(map.Start);
    }
}
