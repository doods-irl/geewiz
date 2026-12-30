using System.Collections.Concurrent;
using System.Numerics;

namespace Geewiz;

/// <summary>Cells with neighbours, for water to run over: a sphere's, or a patch that repeats.</summary>
class CellMesh(int count, int[] near, float[] far, float area)
{
    /// <summary>How many neighbours a cell has.</summary>
    public const int Sides = 8;
    public readonly int Count = count;

    /// <summary>The neighbours of cell <c>c</c> are <c>Near[c * Sides ..]</c>, that far away.</summary>
    public readonly int[] Near = near;
    public readonly float[] Far = far;

    /// <summary>One cell's share of the sphere (steradians).</summary>
    public readonly float Area = area;

    /// <summary>Each value moved towards the mean of its neighbours, <paramref name="times"/> over.</summary>
    public float[] Smooth(float[] field, int times, float share = 1)
    {
        var from = field;
        for (var t = 0; t < times; t++)
        {
            var (old, fresh) = (from, new float[Count]);
            Parallel.ForEach(Partitioner.Create(0, Count), range =>
            {
                for (var c = range.Item1; c < range.Item2; c++)
                {
                    var sum = 0f;
                    for (var k = 0; k < Sides; k++) sum += old[Near[c * Sides + k]];
                    fresh[c] = old[c] + (sum / Sides - old[c]) * share;
                }
            });
            from = fresh;
        }
        return from;
    }

    /// <summary>A square patch of <paramref name="side"/> × <paramref name="side"/> cells whose edges meet, <paramref name="width"/> across.</summary>
    public static CellMesh Patch(int side, float width)
    {
        var near = new int[side * side * Sides];
        var far = new float[near.Length];
        var step = width / side;
        for (var y = 0; y < side; y++)
            for (var x = 0; x < side; x++)
                for (var k = 0; k < Sides; k++)
                {
                    var (dx, dy) = SurfaceGrid.Around[k];
                    near[(y * side + x) * Sides + k] = (y + dy + side) % side * side + (x + dx + side) % side;
                    far[(y * side + x) * Sides + k] = step * (dx != 0 && dy != 0 ? MathF.Sqrt(2) : 1);
                }
        return new CellMesh(side * side, near, far, step * step);
    }
}

/// <summary>A sphere cut into six square faces of <paramref name="n"/> × <paramref name="n"/> cells of nearly the same size.</summary>
sealed class SurfaceGrid : CellMesh
{
    internal static readonly (int X, int Y)[] Around = [(1, 0), (-1, 0), (0, 1), (0, -1), (1, 1), (-1, 1), (1, -1), (-1, -1)];
    static readonly ConcurrentDictionary<int, SurfaceGrid> Made = new();

    /// <summary>The grid of this fineness (made once and kept: planets share them).</summary>
    public static SurfaceGrid Of(int n) => Made.GetOrAdd(n, Make);

    public readonly int N;
    public readonly Vector3[] Way;

    SurfaceGrid(int n, Vector3[] way, int[] near, float[] far) : base(6 * n * n, near, far, 4 * MathF.PI / (6 * n * n)) => (N, Way) = (n, way);

    static SurfaceGrid Make(int n)
    {
        var way = new Vector3[6 * n * n];
        var near = new int[way.Length * Sides];
        var far = new float[near.Length];
        Parallel.For(0, 6 * n, row =>
        {
            for (var x = 0; x < n; x++) way[row * n + x] = Direction(row / n, x, row % n, n);
        });
        Parallel.For(0, 6 * n, row =>
        {
            var (face, y) = (row / n, row % n);
            for (var x = 0; x < n; x++)
            {
                var c = row * n + x;
                for (var k = 0; k < Sides; k++)
                {
                    var (i, j) = (x + Around[k].X, y + Around[k].Y);
                    var other = i >= 0 && j >= 0 && i < n && j < n ? face * n * n + j * n + i : CellAt(Direction(face, i, j, n), n);
                    if (other == c) other = face * n * n + Math.Clamp(j, 0, n - 1) * n + Math.Clamp(i, 0, n - 1);      // a corner of the cube, where only three cells meet
                    if (other == c) other = face * n * n + y * n + (x > 0 ? x - 1 : x + 1);
                    near[c * Sides + k] = other;
                    far[c * Sides + k] = MathF.Max(Vector3.Distance(way[c], way[other]), 1e-5f);
                }
            }
        });
        return new SurfaceGrid(n, way, near, far);
    }

    static Vector3 Direction(int face, float x, float y, int n)
    {
        // Equal angles rather than equal lengths across a face keep the cells within a few tens of percent of one size.
        var a = MathF.Tan(((x + .5f) / n * 2 - 1) * MathF.PI / 4);
        var b = MathF.Tan(((y + .5f) / n * 2 - 1) * MathF.PI / 4);
        return Vector3.Normalize(face switch
        {
            0 => new(1, a, b), 1 => new(-1, a, b), 2 => new(a, 1, b), 3 => new(a, -1, b), 4 => new(a, b, 1), _ => new(a, b, -1),
        });
    }

    static (int Face, float X, float Y) Place(Vector3 d, int n)
    {
        var a = Vector3.Abs(d);
        var (face, u, v) = a.X >= a.Y && a.X >= a.Z ? (d.X > 0 ? 0 : 1, d.Y / a.X, d.Z / a.X) : a.Y >= a.Z ? (d.Y > 0 ? 2 : 3, d.X / a.Y, d.Z / a.Y) : (d.Z > 0 ? 4 : 5, d.X / a.Z, d.Y / a.Z);
        return (face, (MathF.Atan(u) * (4 / MathF.PI) + 1) * .5f * n, (MathF.Atan(v) * (4 / MathF.PI) + 1) * .5f * n);
    }

    static int CellAt(Vector3 d, int n)
    {
        var (face, x, y) = Place(d, n);
        return face * n * n + Math.Clamp((int)y, 0, n - 1) * n + Math.Clamp((int)x, 0, n - 1);
    }

    /// <summary>The cell a direction falls in.</summary>
    public int CellAt(Vector3 d) => CellAt(d, N);

    int Cell(int face, int x, int y) => x >= 0 && y >= 0 && x < N && y < N ? face * N * N + y * N + x : CellAt(Direction(face, x, y, N), N);

    /// <summary>The four cells round a direction and how much each counts there.</summary>
    public (int A, int B, int C, int D, float X, float Y) Corners(Vector3 d)
    {
        var (face, x, y) = Place(d, N);
        x -= .5f;
        y -= .5f;
        var (i, j) = ((int)MathF.Floor(x), (int)MathF.Floor(y));
        return (Cell(face, i, j), Cell(face, i + 1, j), Cell(face, i, j + 1), Cell(face, i + 1, j + 1), x - i, y - j);
    }

    public static float Mix(float[] f, in (int A, int B, int C, int D, float X, float Y) p) =>
        (f[p.A] * (1 - p.X) + f[p.B] * p.X) * (1 - p.Y) + (f[p.C] * (1 - p.X) + f[p.D] * p.X) * p.Y;

    public static Vector3 Mix(Vector3[] f, in (int A, int B, int C, int D, float X, float Y) p) =>
        (f[p.A] * (1 - p.X) + f[p.B] * p.X) * (1 - p.Y) + (f[p.C] * (1 - p.X) + f[p.D] * p.X) * p.Y;

    public float Sample(float[] f, Vector3 d) => Mix(f, Corners(d));

    /// <summary>Which way a field rises at each cell, along the ground, per radian.</summary>
    public Vector3[] Slopes(float[] f)
    {
        var slope = new Vector3[Count];
        Parallel.ForEach(Partitioner.Create(0, Count), range =>
        {
            for (var c = range.Item1; c < range.Item2; c++)
            {
                // The flat patch that fits the neighbours best: they are not evenly placed near the cube's edges.
                var right = Vector3.Normalize(MathF.Abs(Way[c].Z) < .9f ? new Vector3(-Way[c].Y, Way[c].X, 0) : new Vector3(0, -Way[c].Z, Way[c].Y));
                var up = Vector3.Cross(Way[c], right);
                float xx = 0, xy = 0, yy = 0, xf = 0, yf = 0;
                for (var k = 0; k < Sides; k++)
                {
                    var o = Near[c * Sides + k];
                    var away = Way[o] - Way[c];
                    var (x, y, rise, w) = (Vector3.Dot(away, right), Vector3.Dot(away, up), f[o] - f[c], 1 / away.LengthSquared());
                    (xx, xy, yy, xf, yf) = (xx + x * x * w, xy + x * y * w, yy + y * y * w, xf + x * rise * w, yf + y * rise * w);
                }
                var solve = 1 / MathF.Max(xx * yy - xy * xy, 1e-6f);
                slope[c] = right * ((yy * xf - xy * yf) * solve) + up * ((xx * yf - xy * xf) * solve);
            }
        });
        return slope;
    }
}

/// <summary>Noise for making surfaces, the same on every computer: smooth lattice noise in three dimensions, with optional repeating.</summary>
static class SurfaceNoise
{
    static uint Hash(int x, int y, int z, int seed)
    {
        var h = unchecked((uint)(x * 374761393 + y * 668265263 + z * 1274126177 + seed * 974711));
        h = (h ^ (h >> 13)) * 1274126177u;
        h = (h ^ (h >> 16)) * 2246822519u;
        return h ^ (h >> 15);
    }

    static float Corner(int x, int y, int z, int seed, float dx, float dy, float dz)
    {
        // One of the twelve directions to a cube's edges.
        return (Hash(x, y, z, seed) % 12) switch
        {
            0 => dx + dy, 1 => dx - dy, 2 => -dx + dy, 3 => -dx - dy, 4 => dx + dz, 5 => dx - dz, 6 => -dx + dz, 7 => -dx - dz, 8 => dy + dz, 9 => dy - dz, 10 => -dy + dz, _ => -dy - dz,
        };
    }

    /// <summary>About −1 to 1. With <paramref name="wrap"/> it repeats every that many units in x and y.</summary>
    public static float At(Vector3 p, int seed, int wrap = 0)
    {
        var (x, y, z) = ((int)MathF.Floor(p.X), (int)MathF.Floor(p.Y), (int)MathF.Floor(p.Z));
        var (dx, dy, dz) = (p.X - x, p.Y - y, p.Z - z);
        var (u, v, w) = (dx * dx * dx * (dx * (dx * 6 - 15) + 10), dy * dy * dy * (dy * (dy * 6 - 15) + 10), dz * dz * dz * (dz * (dz * 6 - 15) + 10));
        var (x1, y1) = (x + 1, y + 1);
        if (wrap > 0) (x, y, x1, y1) = (Mod(x), Mod(y), Mod(x1), Mod(y1));
        float Row(int yy, float ddy, int zz, float ddz) => float.Lerp(Corner(x, yy, zz, seed, dx, ddy, ddz), Corner(x1, yy, zz, seed, dx - 1, ddy, ddz), u);
        return float.Lerp(float.Lerp(Row(y, dy, z, dz), Row(y1, dy - 1, z, dz), v), float.Lerp(Row(y, dy, z + 1, dz - 1), Row(y1, dy - 1, z + 1, dz - 1), v), w);

        int Mod(int i) => (i % wrap + wrap) % wrap;
    }

    /// <summary>Layers of it, each twice as fine and <paramref name="gain"/> as strong.</summary>
    public static float Layers(Vector3 p, int seed, int octaves, float gain = .5f, int wrap = 0)
    {
        float sum = 0, strength = 1;
        for (var o = 0; o < octaves; o++)
        {
            sum += At(p, seed + o * 31, wrap) * strength;
            p = p * 2;
            if (wrap == 0) p += new Vector3(1.7f, 9.2f, 4.1f);
            wrap *= 2;
            strength *= gain;
        }
        return sum;
    }
}
