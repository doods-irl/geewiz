using System.Numerics;

namespace Geewiz;

/// <summary>
/// Two whole numbers: a cell of a grid, a tile, a pixel, a size in cells. Like <see cref="Vector2"/> it is a plain struct with public fields (so a scene saves
/// it as <c>{ "x": 3, "y": 4 }</c>), and it turns into a <see cref="Vector2"/> wherever one is wanted.
/// </summary>
public struct Vector2Int : IEquatable<Vector2Int>
{
    public int X, Y;

    public Vector2Int(int x, int y) => (X, Y) = (x, y);

    public static Vector2Int Zero => default;
    public static Vector2Int One => new(1, 1);
    public static Vector2Int UnitX => new(1, 0);
    public static Vector2Int UnitY => new(0, 1);
    public static Vector2Int Up => new(0, 1);
    public static Vector2Int Down => new(0, -1);
    public static Vector2Int Left => new(-1, 0);
    public static Vector2Int Right => new(1, 0);

    /// <summary>The four cells sharing an edge with a cell, as offsets: right, up, left, down.</summary>
    public static IReadOnlyList<Vector2Int> Directions4 { get; } = [Right, Up, Left, Down];

    /// <summary>The eight cells around a cell, as offsets, going round from the right.</summary>
    public static IReadOnlyList<Vector2Int> Directions8 { get; } = [new(1, 0), new(1, 1), new(0, 1), new(-1, 1), new(-1, 0), new(-1, -1), new(0, -1), new(1, -1)];

    /// <summary>A component by number: 0 is X, 1 is Y.</summary>
    public int this[int index]
    {
        readonly get => index switch { 0 => X, 1 => Y, _ => throw new ArgumentOutOfRangeException(nameof(index)) };
        set { if (index == 0) X = value; else if (index == 1) Y = value; else throw new ArgumentOutOfRangeException(nameof(index)); }
    }

    public readonly int LengthSquared() => X * X + Y * Y;
    public readonly float Length() => MathF.Sqrt(LengthSquared());
    /// <summary>Steps along the grid's lines (no diagonals): |X| + |Y|.</summary>
    public readonly int ManhattanLength() => Math.Abs(X) + Math.Abs(Y);
    /// <summary>Steps when diagonals count as one: the larger of |X| and |Y|.</summary>
    public readonly int ChebyshevLength() => Math.Max(Math.Abs(X), Math.Abs(Y));

    public static float Distance(Vector2Int a, Vector2Int b) => (a - b).Length();
    public static int ManhattanDistance(Vector2Int a, Vector2Int b) => (a - b).ManhattanLength();
    public static int ChebyshevDistance(Vector2Int a, Vector2Int b) => (a - b).ChebyshevLength();
    public static int Dot(Vector2Int a, Vector2Int b) => a.X * b.X + a.Y * b.Y;
    public static Vector2Int Min(Vector2Int a, Vector2Int b) => new(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y));
    public static Vector2Int Max(Vector2Int a, Vector2Int b) => new(Math.Max(a.X, b.X), Math.Max(a.Y, b.Y));
    public static Vector2Int Abs(Vector2Int v) => new(Math.Abs(v.X), Math.Abs(v.Y));
    public static Vector2Int Clamp(Vector2Int v, Vector2Int min, Vector2Int max) => Max(min, Min(max, v));

    /// <summary>The cell a point is in, for cells of <paramref name="cellSize"/> starting at zero (rounds down, so -0.5 is cell -1).</summary>
    public static Vector2Int Floor(Vector2 v, float cellSize = 1) => new((int)MathF.Floor(v.X / cellSize), (int)MathF.Floor(v.Y / cellSize));
    public static Vector2Int Round(Vector2 v) => new((int)MathF.Round(v.X), (int)MathF.Round(v.Y));
    public static Vector2Int Ceiling(Vector2 v) => new((int)MathF.Ceiling(v.X), (int)MathF.Ceiling(v.Y));

    /// <summary>Every cell from <paramref name="min"/> up to but not including <paramref name="max"/>, row by row.</summary>
    public static IEnumerable<Vector2Int> Range(Vector2Int min, Vector2Int max)
    {
        for (var y = min.Y; y < max.Y; y++)
            for (var x = min.X; x < max.X; x++)
                yield return new(x, y);
    }

    public static Vector2Int operator +(Vector2Int a, Vector2Int b) => new(a.X + b.X, a.Y + b.Y);
    public static Vector2Int operator -(Vector2Int a, Vector2Int b) => new(a.X - b.X, a.Y - b.Y);
    public static Vector2Int operator -(Vector2Int v) => new(-v.X, -v.Y);
    public static Vector2Int operator *(Vector2Int a, Vector2Int b) => new(a.X * b.X, a.Y * b.Y);
    public static Vector2Int operator *(Vector2Int v, int s) => new(v.X * s, v.Y * s);
    public static Vector2Int operator *(int s, Vector2Int v) => v * s;
    public static Vector2 operator *(Vector2Int v, float s) => new(v.X * s, v.Y * s);
    public static Vector2 operator *(float s, Vector2Int v) => v * s;
    /// <summary>Whole-number division (towards zero, as C#'s): use <see cref="Floor(Vector2, float)"/> to find a cell.</summary>
    public static Vector2Int operator /(Vector2Int v, int s) => new(v.X / s, v.Y / s);
    public static bool operator ==(Vector2Int a, Vector2Int b) => a.X == b.X && a.Y == b.Y;
    public static bool operator !=(Vector2Int a, Vector2Int b) => !(a == b);

    public static implicit operator Vector2(Vector2Int v) => new(v.X, v.Y);
    public static explicit operator Vector2Int(Vector3Int v) => new(v.X, v.Y);

    public readonly void Deconstruct(out int x, out int y) => (x, y) = (X, Y);
    public readonly bool Equals(Vector2Int other) => this == other;
    public override readonly bool Equals(object? obj) => obj is Vector2Int other && this == other;
    public override readonly int GetHashCode() => HashCode.Combine(X, Y);
    public override readonly string ToString() => $"({X}, {Y})";
}

/// <summary>
/// Three whole numbers: a voxel, a cell of a 3D grid, a chunk's coordinates. Like <see cref="Vector3"/> it is a plain struct with public fields, and it turns
/// into a <see cref="Vector3"/> wherever one is wanted. Forward is -Z, as for <see cref="Quaternions.Forward"/>.
/// </summary>
public struct Vector3Int : IEquatable<Vector3Int>
{
    public int X, Y, Z;

    public Vector3Int(int x, int y, int z) => (X, Y, Z) = (x, y, z);
    public Vector3Int(Vector2Int xy, int z) => (X, Y, Z) = (xy.X, xy.Y, z);

    public static Vector3Int Zero => default;
    public static Vector3Int One => new(1, 1, 1);
    public static Vector3Int UnitX => new(1, 0, 0);
    public static Vector3Int UnitY => new(0, 1, 0);
    public static Vector3Int UnitZ => new(0, 0, 1);
    public static Vector3Int Up => new(0, 1, 0);
    public static Vector3Int Down => new(0, -1, 0);
    public static Vector3Int Left => new(-1, 0, 0);
    public static Vector3Int Right => new(1, 0, 0);
    public static Vector3Int Forward => new(0, 0, -1);
    public static Vector3Int Back => new(0, 0, 1);

    /// <summary>The six cells sharing a face with a cell, as offsets.</summary>
    public static IReadOnlyList<Vector3Int> Directions6 { get; } = [Right, Left, Up, Down, Back, Forward];

    /// <summary>A component by number: 0 is X, 1 is Y, 2 is Z.</summary>
    public int this[int index]
    {
        readonly get => index switch { 0 => X, 1 => Y, 2 => Z, _ => throw new ArgumentOutOfRangeException(nameof(index)) };
        set
        {
            switch (index)
            {
                case 0: X = value; break;
                case 1: Y = value; break;
                case 2: Z = value; break;
                default: throw new ArgumentOutOfRangeException(nameof(index));
            }
        }
    }

    /// <summary>X and Y (dropping Z).</summary>
    public readonly Vector2Int XY => new(X, Y);
    /// <summary>X and Z, the cell on the ground under it.</summary>
    public readonly Vector2Int XZ => new(X, Z);

    public readonly int LengthSquared() => X * X + Y * Y + Z * Z;
    public readonly float Length() => MathF.Sqrt(LengthSquared());
    public readonly int ManhattanLength() => Math.Abs(X) + Math.Abs(Y) + Math.Abs(Z);
    public readonly int ChebyshevLength() => Math.Max(Math.Abs(X), Math.Max(Math.Abs(Y), Math.Abs(Z)));

    public static float Distance(Vector3Int a, Vector3Int b) => (a - b).Length();
    public static int ManhattanDistance(Vector3Int a, Vector3Int b) => (a - b).ManhattanLength();
    public static int ChebyshevDistance(Vector3Int a, Vector3Int b) => (a - b).ChebyshevLength();
    public static int Dot(Vector3Int a, Vector3Int b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
    public static Vector3Int Cross(Vector3Int a, Vector3Int b) => new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
    public static Vector3Int Min(Vector3Int a, Vector3Int b) => new(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Min(a.Z, b.Z));
    public static Vector3Int Max(Vector3Int a, Vector3Int b) => new(Math.Max(a.X, b.X), Math.Max(a.Y, b.Y), Math.Max(a.Z, b.Z));
    public static Vector3Int Abs(Vector3Int v) => new(Math.Abs(v.X), Math.Abs(v.Y), Math.Abs(v.Z));
    public static Vector3Int Clamp(Vector3Int v, Vector3Int min, Vector3Int max) => Max(min, Min(max, v));

    /// <summary>The cell a point is in, for cells of <paramref name="cellSize"/> starting at zero (rounds down, so -0.5 is cell -1).</summary>
    public static Vector3Int Floor(Vector3 v, float cellSize = 1) =>
        new((int)MathF.Floor(v.X / cellSize), (int)MathF.Floor(v.Y / cellSize), (int)MathF.Floor(v.Z / cellSize));
    public static Vector3Int Round(Vector3 v) => new((int)MathF.Round(v.X), (int)MathF.Round(v.Y), (int)MathF.Round(v.Z));
    public static Vector3Int Ceiling(Vector3 v) => new((int)MathF.Ceiling(v.X), (int)MathF.Ceiling(v.Y), (int)MathF.Ceiling(v.Z));

    /// <summary>Every cell from <paramref name="min"/> up to but not including <paramref name="max"/>, X fastest, then Y, then Z.</summary>
    public static IEnumerable<Vector3Int> Range(Vector3Int min, Vector3Int max)
    {
        for (var z = min.Z; z < max.Z; z++)
            for (var y = min.Y; y < max.Y; y++)
                for (var x = min.X; x < max.X; x++)
                    yield return new(x, y, z);
    }

    public static Vector3Int operator +(Vector3Int a, Vector3Int b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static Vector3Int operator -(Vector3Int a, Vector3Int b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static Vector3Int operator -(Vector3Int v) => new(-v.X, -v.Y, -v.Z);
    public static Vector3Int operator *(Vector3Int a, Vector3Int b) => new(a.X * b.X, a.Y * b.Y, a.Z * b.Z);
    public static Vector3Int operator *(Vector3Int v, int s) => new(v.X * s, v.Y * s, v.Z * s);
    public static Vector3Int operator *(int s, Vector3Int v) => v * s;
    public static Vector3 operator *(Vector3Int v, float s) => new(v.X * s, v.Y * s, v.Z * s);
    public static Vector3 operator *(float s, Vector3Int v) => v * s;
    /// <summary>Whole-number division (towards zero, as C#'s): use <see cref="Floor(Vector3, float)"/> to find a cell.</summary>
    public static Vector3Int operator /(Vector3Int v, int s) => new(v.X / s, v.Y / s, v.Z / s);
    public static bool operator ==(Vector3Int a, Vector3Int b) => a.X == b.X && a.Y == b.Y && a.Z == b.Z;
    public static bool operator !=(Vector3Int a, Vector3Int b) => !(a == b);

    public static implicit operator Vector3(Vector3Int v) => new(v.X, v.Y, v.Z);
    public static implicit operator Vector3Int(Vector2Int v) => new(v.X, v.Y, 0);

    public readonly void Deconstruct(out int x, out int y, out int z) => (x, y, z) = (X, Y, Z);
    public readonly bool Equals(Vector3Int other) => this == other;
    public override readonly bool Equals(object? obj) => obj is Vector3Int other && this == other;
    public override readonly int GetHashCode() => HashCode.Combine(X, Y, Z);
    public override readonly string ToString() => $"({X}, {Y}, {Z})";
}
