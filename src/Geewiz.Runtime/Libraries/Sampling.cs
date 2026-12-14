using System.Numerics;

namespace Geewiz;

/// <summary>
/// Choosing points well: evenly spread but natural-looking (trees, rocks, spawn points, stars), low-discrepancy sequences for sampling, and
/// points on spheres and discs. For plain random points see <see cref="RandomStream"/>.
/// </summary>
public static class Sampling
{
    /// <summary>
    /// Poisson-disc sampling (Bridson): random points no closer than <paramref name="minDistance"/>, as many as fit. Looks natural, never clumps and never makes a grid.
    /// </summary>
    public static List<Vector2> PoissonDisc(float width, float height, float minDistance, int seed = 0, int attempts = 30) =>
        PoissonDisc(width, height, _ => minDistance, minDistance, minDistance, seed, attempts);

    /// <summary>
    /// Poisson-disc sampling with a spacing that changes over the area: <paramref name="radiusAt"/> gives the wanted distance between points near a place
    /// (small: dense, large: sparse), between <paramref name="minRadius"/> and <paramref name="maxRadius"/>. A density painted on terrain becomes a forest that thins out.
    /// </summary>
    public static List<Vector2> PoissonDisc(float width, float height, Func<Vector2, float> radiusAt, float minRadius, float maxRadius, int seed = 0, int attempts = 30)
    {
        var points = new List<Vector2>();
        if (width <= 0 || height <= 0 || minRadius <= 0) return points;
        maxRadius = MathF.Max(maxRadius, minRadius);
        var random = new RandomStream((ulong)(uint)seed + 1);
        var cell = minRadius / MathF.Sqrt(2);
        int columns = (int)MathF.Ceiling(width / cell) + 1, rows = (int)MathF.Ceiling(height / cell) + 1;
        var grid = new int[columns * rows];
        Array.Fill(grid, -1);
        var radii = new List<float>();
        var active = new List<int>();
        var reach = (int)MathF.Ceiling(maxRadius / cell) + 1;

        float RadiusAt(Vector2 p) => Math.Clamp(radiusAt(p), minRadius, maxRadius);
        bool Fits(Vector2 p, float radius)
        {
            if (p.X < 0 || p.Y < 0 || p.X >= width || p.Y >= height) return false;
            int cx = (int)(p.X / cell), cy = (int)(p.Y / cell);
            for (var y = Math.Max(0, cy - reach); y <= Math.Min(rows - 1, cy + reach); y++)
                for (var x = Math.Max(0, cx - reach); x <= Math.Min(columns - 1, cx + reach); x++)
                {
                    var index = grid[y * columns + x];
                    if (index < 0) continue;
                    var wanted = (radius + radii[index]) * .5f;
                    if (Vector2.DistanceSquared(points[index], p) < wanted * wanted) return false;
                }
            return true;
        }
        void Add(Vector2 p, float radius)
        {
            grid[(int)(p.Y / cell) * columns + (int)(p.X / cell)] = points.Count;
            active.Add(points.Count);
            points.Add(p);
            radii.Add(radius);
        }

        var first = new Vector2(random.Range(0, width), random.Range(0, height));
        Add(first, RadiusAt(first));
        while (active.Count > 0)
        {
            var slot = random.Int(active.Count);
            var parent = points[active[slot]];
            var radius = radii[active[slot]];
            var placed = false;
            for (var i = 0; i < attempts && !placed; i++)
            {
                var angle = random.Range(0, MathF.Tau);
                var distance = radius * (1 + random.Value());
                var candidate = parent + new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * distance;
                var candidateRadius = candidate.X >= 0 && candidate.Y >= 0 && candidate.X < width && candidate.Y < height ? RadiusAt(candidate) : minRadius;
                if (!Fits(candidate, candidateRadius)) continue;
                Add(candidate, candidateRadius);
                placed = true;
            }
            if (!placed) { active[slot] = active[^1]; active.RemoveAt(active.Count - 1); }
        }
        return points;
    }

    /// <summary>A grid of cells with one point in each, moved by up to <paramref name="jitter"/> (0: a plain grid, 1: anywhere in its cell). Even coverage that is cheap and deterministic per cell.</summary>
    public static IEnumerable<Vector2> JitteredGrid(float width, float height, float cellSize, int seed = 0, float jitter = 1)
    {
        for (var y = 0; y * cellSize < height; y++)
            for (var x = 0; x * cellSize < width; x++)
            {
                var offset = new Vector2(Hashing.Hash01(x, y, 0, (uint)seed), Hashing.Hash01(x, y, 1, (uint)seed));
                var p = (new Vector2(x, y) + new Vector2(.5f) + (offset - new Vector2(.5f)) * Math.Clamp(jitter, 0, 1)) * cellSize;
                if (p.X < width && p.Y < height) yield return p;
            }
    }

    /// <summary>The Halton sequence: a number in [0, 1) that fills the interval evenly as the index grows. Use different prime bases for different axes (2, 3, 5...).</summary>
    public static float Halton(int index, int radix)
    {
        float result = 0, fraction = 1f / radix;
        for (var i = Math.Max(0, index) + 1; i > 0; i /= radix, fraction /= radix) result += fraction * (i % radix);
        return result;
    }

    /// <summary>The <paramref name="index"/>th of <paramref name="count"/> points spread evenly over a disc (a sunflower spiral), radius 1.</summary>
    public static Vector2 SunflowerDisc(int index, int count)
    {
        var angle = index * 2.3999632f; // the golden angle
        var radius = MathF.Sqrt((index + .5f) / Math.Max(1, count));
        return new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * radius;
    }

    /// <summary>The <paramref name="index"/>th of <paramref name="count"/> points spread evenly over a sphere (Fibonacci lattice), radius 1.</summary>
    public static Vector3 FibonacciSphere(int index, int count)
    {
        var y = 1 - (index + .5f) * 2 / Math.Max(1, count);
        var ring = MathF.Sqrt(MathF.Max(0, 1 - y * y));
        var angle = index * 2.3999632f;
        return new Vector3(MathF.Cos(angle) * ring, y, MathF.Sin(angle) * ring);
    }
}
