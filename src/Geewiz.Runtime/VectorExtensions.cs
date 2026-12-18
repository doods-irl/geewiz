using System.Numerics;

namespace Geewiz;

/// <summary>
/// Game-flavoured members on .NET's own vector and rotation types (C# extension members): <c>v.Normalized</c>, <c>v.WithY(0)</c>, <c>Vector3.Up</c>,
/// <c>rotation.Forward</c>. The values stay <see cref="Vector3"/>, <see cref="Quaternion"/> and so on, which the engine, physics and the GPU use as they are;
/// these only read and make them. The directions follow the engine's: up is +Y, right is +X and forward is -Z.
/// </summary>
public static class Vector2Extensions
{
    extension(Vector2)
    {
        public static Vector2 Up => Vector2.UnitY;
        public static Vector2 Down => -Vector2.UnitY;
        public static Vector2 Left => -Vector2.UnitX;
        public static Vector2 Right => Vector2.UnitX;
    }

    extension(Vector2 v)
    {
        /// <summary>The same direction, one long; zero stays zero (where <see cref="Vector2.Normalize(Vector2)"/> would give NaN).</summary>
        public Vector2 Normalized => v.LengthSquared() < 1e-12f ? Vector2.Zero : v / MathF.Sqrt(v.LengthSquared());
        public Vector2 WithX(float x) => new(x, v.Y);
        public Vector2 WithY(float y) => new(v.X, y);
        /// <summary>Turned a quarter anticlockwise: (-Y, X).</summary>
        public Vector2 Perpendicular => new(-v.Y, v.X);
        /// <summary>The direction (degrees, anticlockwise from +X).</summary>
        public float Angle => Maths.Degrees(MathF.Atan2(v.Y, v.X));
        /// <summary>A point on the map laid on the ground: X stays X, Y becomes Z, at height <paramref name="y"/>.</summary>
        public Vector3 OnGround(float y = 0) => new(v.X, y, v.Y);
        public Vector2 ClampLength(float maxLength) => v.LengthSquared() > maxLength * maxLength ? v.Normalized * maxLength : v;
        public float DistanceTo(Vector2 other) => Vector2.Distance(v, other);
        public Vector2Int RoundToInt() => Vector2Int.Round(v);
        public Vector2Int FloorToInt() => Vector2Int.Floor(v);
        public Vector2Int CeilToInt() => Vector2Int.Ceiling(v);
    }
}

/// <summary>Game-flavoured members on <see cref="Vector3"/> (see <see cref="Vector2Extensions"/>).</summary>
public static class Vector3Extensions
{
    extension(Vector3)
    {
        public static Vector3 Up => Vector3.UnitY;
        public static Vector3 Down => -Vector3.UnitY;
        public static Vector3 Left => -Vector3.UnitX;
        public static Vector3 Right => Vector3.UnitX;
        public static Vector3 Forward => -Vector3.UnitZ;
        public static Vector3 Back => Vector3.UnitZ;
    }

    extension(Vector3 v)
    {
        /// <summary>The same direction, one long; zero stays zero (where <see cref="Vector3.Normalize(Vector3)"/> would give NaN).</summary>
        public Vector3 Normalized => Maths.Normalize(v);
        public Vector3 WithX(float x) => new(x, v.Y, v.Z);
        public Vector3 WithY(float y) => new(v.X, y, v.Z);
        public Vector3 WithZ(float z) => new(v.X, v.Y, z);
        /// <summary>Flattened onto the ground (Y zero): for walking directions and distances along the ground.</summary>
        public Vector3 Flat => new(v.X, 0, v.Z);
        /// <summary>Where it is on a map of the ground: (X, Z).</summary>
        public Vector2 XZ => new(v.X, v.Z);
        public Vector2 XY => new(v.X, v.Y);
        public Vector3 ClampLength(float maxLength) => Maths.ClampLength(v, maxLength);
        public Vector3 ProjectOnPlane(Vector3 normal) => Maths.ProjectOnPlane(v, normal);
        public float DistanceTo(Vector3 other) => Vector3.Distance(v, other);
        /// <summary>The way from here to <paramref name="target"/>, one long (zero if they're the same point).</summary>
        public Vector3 DirectionTo(Vector3 target) => Maths.Direction(v, target);
        public Vector3Int RoundToInt() => Vector3Int.Round(v);
        public Vector3Int FloorToInt() => Vector3Int.Floor(v);
        public Vector3Int CeilToInt() => Vector3Int.Ceiling(v);
    }
}

/// <summary>Game-flavoured members on <see cref="Vector4"/> (see <see cref="Vector2Extensions"/>).</summary>
public static class Vector4Extensions
{
    extension(Vector4 v)
    {
        public Vector3 XYZ => new(v.X, v.Y, v.Z);
    }
}

/// <summary>Game-flavoured members on <see cref="Quaternion"/>, as <see cref="Quaternions"/> (see <see cref="Vector2Extensions"/>).</summary>
public static class QuaternionExtensions
{
    extension(Quaternion)
    {
        /// <summary>A rotation from angles in degrees, as <see cref="Maths.Euler(float, float, float)"/>.</summary>
        public static Quaternion Euler(float x, float y, float z) => Maths.Euler(x, y, z);
        public static Quaternion Euler(Vector3 degrees) => Maths.Euler(degrees);
        public static Quaternion LookRotation(Vector3 forward, Vector3? up = null) => Maths.LookRotation(forward, up);
        public static Quaternion AngleAxis(float degrees, Vector3 axis) => Quaternions.AngleAxis(degrees, axis);
    }

    extension(Quaternion q)
    {
        /// <summary>The way something turned by this faces (-Z turned).</summary>
        public Vector3 Forward => Quaternions.Forward(q);
        public Vector3 Right => Quaternions.Right(q);
        public Vector3 Up => Quaternions.Up(q);
        /// <summary>The angles in degrees, as the Inspector shows them.</summary>
        public Vector3 EulerAngles => Maths.ToEuler(q);
        public Quaternion Inverted => Quaternion.Inverse(q);
    }
}
