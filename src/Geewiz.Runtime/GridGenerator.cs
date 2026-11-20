namespace Geewiz;

/// <summary>How a generated area is filled in.</summary>
public enum GridPattern
{
    /// <summary>Every cell gets the chosen brush.</summary>
    Solid,

    /// <summary>Every cell gets a brush picked at random from the palette, by their weights.</summary>
    Random,

    /// <summary>Some cells (a share of them, the density) get a random brush, and the rest stay empty: trees, rocks, scraps.</summary>
    Scatter,

    /// <summary>Alternating brushes starting at the chosen one: two on a square grid, three on a hex grid (so no two neighbours match).</summary>
    Checker,

    /// <summary>Only the cells round the edge of the area get the chosen brush.</summary>
    Border,
}

/// <summary>One cell's result: which brush goes in it and how far it is turned.</summary>
public readonly record struct GridPlacement(GridCell Cell, int Brush, int Rotation);

/// <summary>
/// Works out what to paint into an area of a <see cref="Grid"/> for a pattern. The same seed gives the same result, and a cell gets the
/// same answer whatever else is in the area, so generating again over a bigger area keeps what was there.
/// </summary>
public static class GridGenerator
{
    /// <summary>What goes where, for each cell of <paramref name="area"/> that gets something.</summary>
    public static IReadOnlyList<GridPlacement> Generate(Grid grid, IEnumerable<GridCell> area, GridPattern pattern, int brush = 0, int seed = 1, float density = 0.3f, bool randomRotation = false)
    {
        var cells = area.ToList();
        var result = new List<GridPlacement>(cells.Count);
        if (grid.Palette.Count == 0) return result;
        brush = Math.Clamp(brush, 0, grid.Palette.Count - 1);
        var inside = pattern == GridPattern.Border ? cells.ToHashSet() : null;
        var hex = grid.Shape == GridShape.Hex;

        foreach (var cell in cells)
        {
            int? chosen = pattern switch
            {
                GridPattern.Solid => brush,
                GridPattern.Random => grid.PickBrush(Hash(seed, cell, 0)),
                GridPattern.Scatter => Hash(seed, cell, 2) < density ? grid.PickBrush(Hash(seed, cell, 0)) : null,
                GridPattern.Checker => (brush + (hex ? ((cell.X - cell.Y) % 3 + 3) % 3 : (cell.X + cell.Y) & 1)) % grid.Palette.Count,
                GridPattern.Border => grid.Neighbors(cell).Any(n => !inside!.Contains(n)) ? brush : null,
                _ => null,
            };
            if (chosen is not { } index) continue;
            var rotation = randomRotation ? Math.Min(grid.RotationSteps - 1, (int)(Hash(seed, cell, 1) * grid.RotationSteps)) : 0;
            result.Add(new GridPlacement(cell, index, rotation));
        }
        return result;
    }

    /// <summary>A number from 0 up to (not including) 1 for a cell, the same each time for the same seed, cell and purpose.</summary>
    public static float Hash(int seed, GridCell cell, int purpose)
    {
        unchecked
        {
            var h = (uint)seed * 374761393u + (uint)cell.X * 668265263u + (uint)cell.Y * 2246822519u + (uint)purpose * 3266489917u;
            h = (h ^ (h >> 13)) * 1274126177u;
            h ^= h >> 16;
            return (h & 0xFFFFFF) / (float)0x1000000;
        }
    }
}
