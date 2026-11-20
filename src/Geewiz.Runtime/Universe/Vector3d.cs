using System.Numerics;
using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>
/// A position or direction in double precision. A float holds seven digits; the solar system needs more (the Sun is 150 million km
/// away, and a metre on a planet's surface must still be a metre), so every astronomical position is a double, in kilometres.
/// </summary>
public readonly record struct Vector3d(double X, double Y, double Z)
{
    public static readonly Vector3d Zero = new(0, 0, 0);
    public static readonly Vector3d UnitX = new(1, 0, 0), UnitY = new(0, 1, 0), UnitZ = new(0, 0, 1);

    public static Vector3d operator +(Vector3d a, Vector3d b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static Vector3d operator -(Vector3d a, Vector3d b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static Vector3d operator -(Vector3d a) => new(-a.X, -a.Y, -a.Z);
    public static Vector3d operator *(Vector3d a, double s) => new(a.X * s, a.Y * s, a.Z * s);
    public static Vector3d operator *(double s, Vector3d a) => a * s;
    public static Vector3d operator /(Vector3d a, double s) => new(a.X / s, a.Y / s, a.Z / s);

    [JsonIgnore] public double LengthSquared => X * X + Y * Y + Z * Z;
    [JsonIgnore] public double Length => Math.Sqrt(LengthSquared);

    /// <summary>The same direction with length 1 (zero stays zero).</summary>
    [JsonIgnore] public Vector3d Normalized { get { var l = Length; return l > 0 ? this / l : Zero; } }

    public static double Dot(Vector3d a, Vector3d b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
    public static Vector3d Cross(Vector3d a, Vector3d b) => new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
    public static double Distance(Vector3d a, Vector3d b) => (a - b).Length;

    /// <summary>The angle between two directions, radians.</summary>
    public static double Angle(Vector3d a, Vector3d b)
    {
        var d = Dot(a.Normalized, b.Normalized);
        return Math.Acos(Math.Clamp(d, -1, 1));
    }

    /// <summary>Turns about the Z axis (counter-clockwise looking down it), radians.</summary>
    public Vector3d RotateZ(double angle)
    {
        double c = Math.Cos(angle), s = Math.Sin(angle);
        return new(X * c - Y * s, X * s + Y * c, Z);
    }

    /// <summary>Turns about the X axis, radians.</summary>
    public Vector3d RotateX(double angle)
    {
        double c = Math.Cos(angle), s = Math.Sin(angle);
        return new(X, Y * c - Z * s, Y * s + Z * c);
    }

    public Vector3 ToVector3() => new((float)X, (float)Y, (float)Z);
    public static Vector3d From(Vector3 v) => new(v.X, v.Y, v.Z);
}

/// <summary>A body's own axes in the world: where its x (towards its prime meridian on the equator), y and z (its north pole) point.</summary>
public readonly record struct Frame(Vector3d X, Vector3d Y, Vector3d Z)
{
    /// <summary>A body-fixed vector into the world.</summary>
    public Vector3d ToWorld(Vector3d local) => X * local.X + Y * local.Y + Z * local.Z;

    /// <summary>A world vector into the body's axes.</summary>
    public Vector3d ToLocal(Vector3d world) => new(Vector3d.Dot(X, world), Vector3d.Dot(Y, world), Vector3d.Dot(Z, world));

    /// <summary>
    /// The axes the IAU defines from a body's pole (right ascension and declination, degrees) and the angle of its prime meridian from the
    /// ascending node of its equator (W, degrees): R = Rz(α + 90°) · Rx(90° − δ) · Rz(W).
    /// </summary>
    public static Frame FromPole(double rightAscension, double declination, double w)
    {
        Vector3d Turn(Vector3d v) => v.RotateZ(w * Astro.DegToRad).RotateX((90 - declination) * Astro.DegToRad).RotateZ((rightAscension + 90) * Astro.DegToRad);
        return new(Turn(Vector3d.UnitX), Turn(Vector3d.UnitY), Turn(Vector3d.UnitZ));
    }
}
