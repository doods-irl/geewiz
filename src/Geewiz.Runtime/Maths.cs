using System.Numerics;

namespace Geewiz;

/// <summary>
/// Everyday game maths in one place: interpolation, clamping, smoothing, angles, randomness.
/// Works with floats and System.Numerics vectors.
/// </summary>
public static class Maths
{
    public const float Pi = MathF.PI;
    public const float Tau = MathF.Tau;

    // ---------------------------------------------------------------- interpolation

    /// <summary>a → b by t (0..1, clamped).</summary>
    public static float Lerp(float a, float b, float t) => a + (b - a) * Clamp01(t);
    public static Vector2 Lerp(Vector2 a, Vector2 b, float t) => Vector2.Lerp(a, b, Clamp01(t));
    public static Vector3 Lerp(Vector3 a, Vector3 b, float t) => Vector3.Lerp(a, b, Clamp01(t));
    public static Color Lerp(Color a, Color b, float t) => Color.Lerp(a, b, t);

    /// <summary>a → b by t without clamping (t can overshoot).</summary>
    public static float LerpUnclamped(float a, float b, float t) => a + (b - a) * t;

    /// <summary>Where <paramref name="value"/> sits between a and b, as 0..1.</summary>
    public static float InverseLerp(float a, float b, float value) => a == b ? 0 : Clamp01((value - a) / (b - a));

    /// <summary>Maps a value from one range to another: Remap(5, 0, 10, 100, 200) = 150.</summary>
    public static float Remap(float value, float fromMin, float fromMax, float toMin, float toMax) =>
        Lerp(toMin, toMax, InverseLerp(fromMin, fromMax, value));

    /// <summary>Maps between ranges without clamping, so values outside the source range extrapolate.</summary>
    public static float RemapUnclamped(float value, float fromMin, float fromMax, float toMin, float toMax) =>
        fromMin == fromMax ? toMin : toMin + (value - fromMin) / (fromMax - fromMin) * (toMax - toMin);

    /// <summary>Smooth 0..1 ramp between two edges (Hermite).</summary>
    public static float SmoothStep(float from, float to, float value)
    {
        var t = InverseLerp(from, to, value);
        return t * t * (3 - 2 * t);
    }

    // ---------------------------------------------------------------- limits

    public static float Clamp(float value, float min, float max) => Math.Clamp(value, min, max);
    public static int Clamp(int value, int min, int max) => Math.Clamp(value, min, max);
    public static float Clamp01(float value) => Math.Clamp(value, 0f, 1f);

    /// <summary>Wraps into [0, length): Repeat(7, 5) = 2, Repeat(-1, 5) = 4.</summary>
    public static float Repeat(float value, float length) => value - MathF.Floor(value / length) * length;

    /// <summary>Bounces between 0 and length: 0, 1, 2, 1, 0, 1...</summary>
    public static float PingPong(float value, float length)
    {
        var t = Repeat(value, length * 2);
        return length - MathF.Abs(t - length);
    }

    public static bool Approximately(float a, float b, float epsilon = 1e-5f) => MathF.Abs(a - b) <= epsilon * MathF.Max(1, MathF.Max(MathF.Abs(a), MathF.Abs(b)));

    // ---------------------------------------------------------------- moving towards

    /// <summary>Steps <paramref name="current"/> towards target by at most maxStep (never overshoots).</summary>
    public static float MoveTowards(float current, float target, float maxStep) =>
        MathF.Abs(target - current) <= maxStep ? target : current + MathF.Sign(target - current) * maxStep;

    public static Vector3 MoveTowards(Vector3 current, Vector3 target, float maxStep)
    {
        var toTarget = target - current;
        var distance = toTarget.Length();
        return distance <= maxStep || distance == 0 ? target : current + toTarget / distance * maxStep;
    }

    /// <summary>
    /// Springs smoothly towards a target, critically damped (no wobble). Keep <paramref name="velocity"/> in a
    /// field between frames; <paramref name="smoothTime"/> is roughly the seconds to get there.
    /// </summary>
    public static float SmoothDamp(float current, float target, ref float velocity, float smoothTime, float deltaTime)
    {
        smoothTime = MathF.Max(0.0001f, smoothTime);
        var omega = 2f / smoothTime;
        var x = omega * deltaTime;
        var exp = 1f / (1f + x + 0.48f * x * x + 0.235f * x * x * x);
        var change = current - target;
        var temp = (velocity + omega * change) * deltaTime;
        velocity = (velocity - omega * temp) * exp;
        var result = target + (change + temp) * exp;
        // Don't overshoot.
        if (target - current > 0 == result > target)
        {
            result = target;
            velocity = 0;
        }
        return result;
    }

    public static Vector3 SmoothDamp(Vector3 current, Vector3 target, ref Vector3 velocity, float smoothTime, float deltaTime)
    {
        float vx = velocity.X, vy = velocity.Y, vz = velocity.Z;
        var result = new Vector3(
            SmoothDamp(current.X, target.X, ref vx, smoothTime, deltaTime),
            SmoothDamp(current.Y, target.Y, ref vy, smoothTime, deltaTime),
            SmoothDamp(current.Z, target.Z, ref vz, smoothTime, deltaTime));
        velocity = new Vector3(vx, vy, vz);
        return result;
    }

    /// <summary>Frame-rate independent smoothing: Damp(current, target, 5, Time.Delta) closes most of the gap in ~1/5 s.</summary>
    public static float Damp(float current, float target, float speed, float deltaTime) => Lerp(target, current, MathF.Exp(-speed * deltaTime));
    public static Vector3 Damp(Vector3 current, Vector3 target, float speed, float deltaTime) => Vector3.Lerp(target, current, MathF.Exp(-speed * deltaTime));

    // ---------------------------------------------------------------- angles (degrees)

    public static float Radians(float degrees) => degrees * (MathF.PI / 180f);
    public static float Degrees(float radians) => radians * (180f / MathF.PI);

    /// <summary>Shortest signed difference between two angles, in (-180, 180].</summary>
    public static float DeltaAngle(float from, float to)
    {
        var delta = Repeat(to - from, 360f);
        return delta > 180f ? delta - 360f : delta;
    }

    public static float LerpAngle(float a, float b, float t) => a + DeltaAngle(a, b) * Clamp01(t);

    // ---------------------------------------------------------------- vectors

    public static float Distance(Vector3 a, Vector3 b) => Vector3.Distance(a, b);

    /// <summary>Unit vector from a towards b (zero if they're the same point).</summary>
    public static Vector3 Direction(Vector3 from, Vector3 to)
    {
        var d = to - from;
        return d.LengthSquared() < 1e-12f ? Vector3.Zero : Vector3.Normalize(d);
    }

    /// <summary>Angle between two directions, in degrees.</summary>
    public static float Angle(Vector3 a, Vector3 b)
    {
        var denominator = MathF.Sqrt(a.LengthSquared() * b.LengthSquared());
        return denominator < 1e-12f ? 0 : Degrees(MathF.Acos(Clamp(Vector3.Dot(a, b) / denominator, -1, 1)));
    }

    public static Vector3 ClampLength(Vector3 v, float maxLength) =>
        v.LengthSquared() > maxLength * maxLength ? Vector3.Normalize(v) * maxLength : v;

    /// <summary>The part of <paramref name="v"/> along <paramref name="onto"/>.</summary>
    public static Vector3 Project(Vector3 v, Vector3 onto)
    {
        var lengthSquared = onto.LengthSquared();
        return lengthSquared < 1e-12f ? Vector3.Zero : onto * (Vector3.Dot(v, onto) / lengthSquared);
    }

    /// <summary><paramref name="v"/> flattened onto a surface with this normal (sliding along a wall, moving on a slope).</summary>
    public static Vector3 ProjectOnPlane(Vector3 v, Vector3 normal) => v - Project(v, normal);

    /// <summary>Bounces a direction off a surface with this normal.</summary>
    public static Vector3 Reflect(Vector3 direction, Vector3 normal) => Vector3.Reflect(direction, Vector3.Normalize(normal));

    /// <summary>Turns a direction towards another by at most <paramref name="maxDegrees"/>, keeping its length.</summary>
    public static Vector3 RotateTowards(Vector3 current, Vector3 target, float maxDegrees)
    {
        var angle = Angle(current, target);
        if (angle < 1e-4f) return current;
        var t = MathF.Min(1, maxDegrees / angle);
        return Slerp(current, target, t);
    }

    /// <summary>Swings between two directions along a circle (rather than a straight line), blending their lengths.</summary>
    public static Vector3 Slerp(Vector3 a, Vector3 b, float t)
    {
        var (la, lb) = (a.Length(), b.Length());
        if (la < 1e-6f || lb < 1e-6f) return Vector3.Lerp(a, b, t);
        var (na, nb) = (a / la, b / lb);
        var dot = Math.Clamp(Vector3.Dot(na, nb), -1, 1);
        var theta = MathF.Acos(dot) * t;
        var other = nb - na * dot;
        other = other.LengthSquared() < 1e-12f ? Perpendicular(na) : Vector3.Normalize(other);
        return (na * MathF.Cos(theta) + other * MathF.Sin(theta)) * (la + (lb - la) * t);
    }

    /// <summary>Some direction at right angles to <paramref name="v"/>.</summary>
    public static Vector3 Perpendicular(Vector3 v) =>
        Vector3.Normalize(MathF.Abs(v.X) < 0.9f ? Vector3.Cross(v, Vector3.UnitX) : Vector3.Cross(v, Vector3.UnitY));

    /// <summary>The nearest point on the line segment from <paramref name="a"/> to <paramref name="b"/>.</summary>
    public static Vector3 ClosestPointOnSegment(Vector3 point, Vector3 a, Vector3 b)
    {
        var ab = b - a;
        var lengthSquared = ab.LengthSquared();
        return lengthSquared < 1e-12f ? a : a + ab * Clamp01(Vector3.Dot(point - a, ab) / lengthSquared);
    }

    /// <summary>Rounds each part to the nearest multiple of <paramref name="step"/> (grid snapping).</summary>
    public static Vector3 Snap(Vector3 v, float step) =>
        step <= 0 ? v : new Vector3(MathF.Round(v.X / step) * step, MathF.Round(v.Y / step) * step, MathF.Round(v.Z / step) * step);

    public static float Snap(float value, float step) => step <= 0 ? value : MathF.Round(value / step) * step;

    public static bool Approximately(Vector3 a, Vector3 b, float epsilon = 1e-4f) => Vector3.DistanceSquared(a, b) <= epsilon * epsilon;

    /// <summary>A unit vector, or zero when the input is too small to normalize safely.</summary>
    public static Vector3 Normalize(Vector3 value)
    {
        var lengthSquared = value.LengthSquared();
        return lengthSquared < 1e-12f ? Vector3.Zero : value / MathF.Sqrt(lengthSquared);
    }

    /// <summary>Signed degrees from <paramref name="from"/> to <paramref name="to"/> around an axis.</summary>
    public static float SignedAngle(Vector3 from, Vector3 to, Vector3 axis)
    {
        var angle = Angle(from, to);
        return angle * MathF.Sign(Vector3.Dot(axis, Vector3.Cross(from, to)));
    }

    // ---------------------------------------------------------------- rotations

    /// <summary>A rotation from Euler degrees (X pitch, Y yaw, Z roll), as transforms use.</summary>
    public static Quaternion Euler(Vector3 degrees) =>
        Quaternion.CreateFromYawPitchRoll(Radians(degrees.Y), Radians(degrees.X), Radians(degrees.Z));

    public static Quaternion Euler(float x, float y, float z) => Euler(new Vector3(x, y, z));

    /// <summary>Euler degrees for a rotation (what <see cref="Transform.Rotation"/> takes).</summary>
    public static Vector3 ToEuler(Quaternion rotation) => Transform.ToEulerDegrees(rotation);

    /// <summary>A turn of <paramref name="degrees"/> around an axis.</summary>
    public static Quaternion AngleAxis(float degrees, Vector3 axis) => Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), Radians(degrees));

    /// <summary>The rotation that faces <paramref name="forward"/> (Geewiz looks along −Z), with <paramref name="up"/> as up where possible.</summary>
    public static Quaternion LookRotation(Vector3 forward, Vector3? up = null)
    {
        if (forward.LengthSquared() < 1e-12f) return Quaternion.Identity;
        var f = Vector3.Normalize(forward);
        var u = up ?? Vector3.UnitY;
        if (MathF.Abs(Vector3.Dot(f, Vector3.Normalize(u))) > 0.999f) u = MathF.Abs(f.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitZ;
        var view = Matrix4x4.CreateLookAt(Vector3.Zero, f, u);
        Matrix4x4.Invert(view, out var world);
        return Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(world));
    }

    /// <summary>The rotation that turns direction <paramref name="from"/> onto <paramref name="to"/>.</summary>
    public static Quaternion FromToRotation(Vector3 from, Vector3 to)
    {
        var (a, b) = (Vector3.Normalize(from), Vector3.Normalize(to));
        var dot = Vector3.Dot(a, b);
        if (dot > 0.99999f) return Quaternion.Identity;
        if (dot < -0.99999f) return Quaternion.CreateFromAxisAngle(Perpendicular(a), MathF.PI);
        return Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.Normalize(Vector3.Cross(a, b)), MathF.Acos(dot)));
    }

    /// <summary>Turns a rotation towards another by at most <paramref name="maxDegrees"/>.</summary>
    public static Quaternion RotateTowards(Quaternion current, Quaternion target, float maxDegrees)
    {
        var angle = Angle(current, target);
        return angle < 1e-4f ? target : Quaternion.Slerp(current, target, MathF.Min(1, maxDegrees / angle));
    }

    /// <summary>Degrees between two rotations.</summary>
    public static float Angle(Quaternion a, Quaternion b) =>
        Degrees(2 * MathF.Acos(Math.Clamp(MathF.Abs(Quaternion.Dot(Quaternion.Normalize(a), Quaternion.Normalize(b))), 0, 1)));

    // ---------------------------------------------------------------- curves

    /// <summary>A point on a curve from <paramref name="a"/> to <paramref name="c"/>, bent towards <paramref name="b"/>.</summary>
    public static Vector3 Bezier(Vector3 a, Vector3 b, Vector3 c, float t)
    {
        var u = 1 - t;
        return u * u * a + 2 * u * t * b + t * t * c;
    }

    /// <summary>A point on a curve from <paramref name="a"/> to <paramref name="d"/>, shaped by <paramref name="b"/> and <paramref name="c"/>.</summary>
    public static Vector3 Bezier(Vector3 a, Vector3 b, Vector3 c, Vector3 d, float t)
    {
        var u = 1 - t;
        return u * u * u * a + 3 * u * u * t * b + 3 * u * t * t * c + t * t * t * d;
    }

    /// <summary>A smooth curve that passes through <paramref name="p1"/> (t = 0) and <paramref name="p2"/> (t = 1), shaped by their neighbours.</summary>
    public static Vector3 CatmullRom(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, float t)
    {
        var (t2, t3) = (t * t, t * t * t);
        return 0.5f * (2 * p1 + (p2 - p0) * t + (2 * p0 - 5 * p1 + 4 * p2 - p3) * t2 + (3 * p1 - p0 - 3 * p2 + p3) * t3);
    }

    public static float CatmullRom(float p0, float p1, float p2, float p3, float t)
    {
        var (t2, t3) = (t * t, t * t * t);
        return 0.5f * (2 * p1 + (p2 - p0) * t + (2 * p0 - 5 * p1 + 4 * p2 - p3) * t2 + (3 * p1 - p0 - 3 * p2 + p3) * t3);
    }

    /// <summary>A point along a smooth path through all <paramref name="points"/>: t = 0 is the first, 1 the last.</summary>
    public static Vector3 Path(IReadOnlyList<Vector3> points, float t)
    {
        if (points.Count == 0) return Vector3.Zero;
        if (points.Count == 1) return points[0];
        var x = Clamp01(t) * (points.Count - 1);
        var i = Math.Min((int)x, points.Count - 2);
        return CatmullRom(points[Math.Max(i - 1, 0)], points[i], points[i + 1], points[Math.Min(i + 2, points.Count - 1)], x - i);
    }

    // ---------------------------------------------------------------- springs

    /// <summary>
    /// A springy follow: moves <paramref name="current"/> towards <paramref name="target"/> with a bounce, keeping its
    /// <paramref name="velocity"/> between frames. <paramref name="frequency"/>: wobbles per second; <paramref name="damping"/>:
    /// 0 wobbles forever, 1 settles without overshooting.
    /// </summary>
    public static float Spring(float current, float target, ref float velocity, float frequency, float damping, float deltaTime)
    {
        var omega = 2 * MathF.PI * MathF.Max(frequency, 0.01f);
        var (k, c, dt) = (omega * omega, 2 * MathF.Max(damping, 0) * omega, MathF.Max(deltaTime, 0));
        // Implicit (backward) Euler: stable for any step, however stiff the spring.
        velocity = (velocity - dt * k * (current - target)) / (1 + dt * c + dt * dt * k);
        return current + velocity * dt;
    }

    public static Vector3 Spring(Vector3 current, Vector3 target, ref Vector3 velocity, float frequency, float damping, float deltaTime)
    {
        var (vx, vy, vz) = (velocity.X, velocity.Y, velocity.Z);
        var result = new Vector3(
            Spring(current.X, target.X, ref vx, frequency, damping, deltaTime),
            Spring(current.Y, target.Y, ref vy, frequency, damping, deltaTime),
            Spring(current.Z, target.Z, ref vz, frequency, damping, deltaTime));
        velocity = new Vector3(vx, vy, vz);
        return result;
    }

    // ---------------------------------------------------------------- randomness

    // Per thread: System.Random isn't safe to share, and the game loop is one thread.
    [ThreadStatic] static Random? _randomForThread;
    static Random _random
    {
        get => _randomForThread ??= new Random();
        set => _randomForThread = value;
    }

    /// <summary>Makes Random(...) repeatable (same seed, same sequence).</summary>
    public static void Seed(int seed) => _random = new Random(seed);

    /// <summary>A random float in [min, max).</summary>
    public static float Random(float min = 0, float max = 1) => min + (float)_random.NextDouble() * (max - min);

    /// <summary>A random int in [min, max] (both ends included).</summary>
    public static int RandomInt(int min, int max) => _random.Next(min, max + 1);

    /// <summary>True with the given probability (0..1).</summary>
    public static bool Chance(float probability) => _random.NextDouble() < probability;

    /// <summary>A random direction (length 1): the same as <see cref="RandomDirection"/>.</summary>
    public static Vector3 OnUnitSphere() => RandomDirection();

    /// <summary>A random point inside a ball of radius 1 (evenly spread): the same as <see cref="RandomInSphere"/>.</summary>
    public static Vector3 InsideUnitSphere() => RandomInSphere();

    /// <summary>A random point inside a circle of radius 1 (evenly spread).</summary>
    public static Vector2 InsideUnitCircle()
    {
        var angle = Random(0, MathF.Tau);
        return new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * MathF.Sqrt(Random());
    }

    /// <summary>A random point in a box between two corners.</summary>
    public static Vector3 Random(Vector3 min, Vector3 max) => new(Random(min.X, max.X), Random(min.Y, max.Y), Random(min.Z, max.Z));

    /// <summary>A random item from a list.</summary>
    public static T Pick<T>(IReadOnlyList<T> items) =>
        items.Count == 0 ? throw new ArgumentException("Can't pick from an empty list.", nameof(items)) : items[_random.Next(items.Count)];

    /// <summary>A random item, more likely the heavier its weight: <c>PickWeighted(("common", 10), ("rare", 1))</c>.</summary>
    public static T PickWeighted<T>(params (T Item, float Weight)[] items)
    {
        var total = items.Sum(i => MathF.Max(0, i.Weight));
        var roll = Random(0, total);
        foreach (var (item, weight) in items)
        {
            roll -= MathF.Max(0, weight);
            if (roll <= 0) return item;
        }
        return items[^1].Item;
    }

    /// <summary>Shuffles a list in place.</summary>
    public static void Shuffle<T>(IList<T> items)
    {
        for (var i = items.Count - 1; i > 0; i--)
        {
            var j = _random.Next(i + 1);
            (items[i], items[j]) = (items[j], items[i]);
        }
    }

    /// <summary>A random direction (unit vector), evenly spread over the sphere.</summary>
    public static Vector3 RandomDirection()
    {
        var z = Random(-1, 1);
        var angle = Random(0, Tau);
        var r = MathF.Sqrt(1 - z * z);
        return new Vector3(r * MathF.Cos(angle), r * MathF.Sin(angle), z);
    }

    /// <summary>A random point inside a sphere of the given radius.</summary>
    public static Vector3 RandomInSphere(float radius = 1) => RandomDirection() * radius * MathF.Cbrt(Random());
}

/// <summary>Smooth, repeatable noise (Perlin) for terrain, wobble and organic motion. Results are about -1..1. Always the same world: for seeds, simplex, cellular, tiling and ridged or billowy layers use <see cref="NoiseSource"/>.</summary>
public static class Noise
{
    static readonly int[] P = BuildPermutation();

    static int[] BuildPermutation()
    {
        var p = new int[512];
        var random = new Random(1337);
        var basis = Enumerable.Range(0, 256).OrderBy(_ => random.Next()).ToArray();
        for (var i = 0; i < 512; i++) p[i] = basis[i & 255];
        return p;
    }

    static float Fade(float t) => t * t * t * (t * (t * 6 - 15) + 10);
    static float Lerp(float a, float b, float t) => a + (b - a) * t;

    static float Gradient(int hash, float x, float y, float z)
    {
        var h = hash & 15;
        var u = h < 8 ? x : y;
        var v = h < 4 ? y : h is 12 or 14 ? x : z;
        return ((h & 1) == 0 ? u : -u) + ((h & 2) == 0 ? v : -v);
    }

    public static float Perlin(float x) => Perlin(x, 0, 0);
    public static float Perlin(float x, float y) => Perlin(x, y, 0);

    public static float Perlin(float x, float y, float z)
    {
        int xi = (int)MathF.Floor(x) & 255, yi = (int)MathF.Floor(y) & 255, zi = (int)MathF.Floor(z) & 255;
        x -= MathF.Floor(x);
        y -= MathF.Floor(y);
        z -= MathF.Floor(z);
        float u = Fade(x), v = Fade(y), w = Fade(z);
        int a = P[xi] + yi, aa = P[a] + zi, ab = P[a + 1] + zi, b = P[xi + 1] + yi, ba = P[b] + zi, bb = P[b + 1] + zi;
        return Lerp(
            Lerp(Lerp(Gradient(P[aa], x, y, z), Gradient(P[ba], x - 1, y, z), u),
                 Lerp(Gradient(P[ab], x, y - 1, z), Gradient(P[bb], x - 1, y - 1, z), u), v),
            Lerp(Lerp(Gradient(P[aa + 1], x, y, z - 1), Gradient(P[ba + 1], x - 1, y, z - 1), u),
                 Lerp(Gradient(P[ab + 1], x, y - 1, z - 1), Gradient(P[bb + 1], x - 1, y - 1, z - 1), u), v), w);
    }

    /// <summary>Several octaves of Perlin noise layered for natural detail (terrain, clouds).</summary>
    public static float Fractal(float x, float y, int octaves = 4, float lacunarity = 2f, float gain = 0.5f)
    {
        float sum = 0, amplitude = 1, frequency = 1, total = 0;
        for (var i = 0; i < octaves; i++)
        {
            sum += Perlin(x * frequency, y * frequency) * amplitude;
            total += amplitude;
            amplitude *= gain;
            frequency *= lacunarity;
        }
        return sum / total;
    }
}

/// <summary>Easing curves for animation: take t in 0..1, return the eased 0..1.</summary>
public static class Ease
{
    public static float Linear(float t) => t;
    public static float InQuad(float t) => t * t;
    public static float OutQuad(float t) => 1 - (1 - t) * (1 - t);
    public static float InOutQuad(float t) => t < 0.5f ? 2 * t * t : 1 - MathF.Pow(-2 * t + 2, 2) / 2;
    public static float InCubic(float t) => t * t * t;
    public static float OutCubic(float t) => 1 - MathF.Pow(1 - t, 3);
    public static float InOutCubic(float t) => t < 0.5f ? 4 * t * t * t : 1 - MathF.Pow(-2 * t + 2, 3) / 2;
    public static float InSine(float t) => 1 - MathF.Cos(t * MathF.PI / 2);
    public static float OutSine(float t) => MathF.Sin(t * MathF.PI / 2);
    public static float InOutSine(float t) => -(MathF.Cos(MathF.PI * t) - 1) / 2;
    public static float OutBack(float t) => 1 + 2.70158f * MathF.Pow(t - 1, 3) + 1.70158f * MathF.Pow(t - 1, 2);

    public static float OutBounce(float t)
    {
        const float n = 7.5625f, d = 2.75f;
        if (t < 1 / d) return n * t * t;
        if (t < 2 / d) return n * (t -= 1.5f / d) * t + 0.75f;
        if (t < 2.5 / d) return n * (t -= 2.25f / d) * t + 0.9375f;
        return n * (t -= 2.625f / d) * t + 0.984375f;
    }

    public static float OutElastic(float t) =>
        t is 0 or 1 ? t : MathF.Pow(2, -10 * t) * MathF.Sin((t * 10 - 0.75f) * (2 * MathF.PI / 3)) + 1;

    public static float InQuart(float t) => t * t * t * t;
    public static float OutQuart(float t) => 1 - MathF.Pow(1 - t, 4);
    public static float InOutQuart(float t) => t < 0.5f ? 8 * t * t * t * t : 1 - MathF.Pow(-2 * t + 2, 4) / 2;
    public static float InQuint(float t) => t * t * t * t * t;
    public static float OutQuint(float t) => 1 - MathF.Pow(1 - t, 5);
    public static float InOutQuint(float t) => t < 0.5f ? 16 * t * t * t * t * t : 1 - MathF.Pow(-2 * t + 2, 5) / 2;
    public static float InExpo(float t) => t == 0 ? 0 : MathF.Pow(2, 10 * t - 10);
    public static float OutExpo(float t) => t == 1 ? 1 : 1 - MathF.Pow(2, -10 * t);
    public static float InOutExpo(float t) => t is 0 or 1 ? t : t < 0.5f ? MathF.Pow(2, 20 * t - 10) / 2 : (2 - MathF.Pow(2, -20 * t + 10)) / 2;
    public static float InCirc(float t) => 1 - MathF.Sqrt(1 - MathF.Min(t * t, 1));
    public static float OutCirc(float t) => MathF.Sqrt(MathF.Max(0, 1 - (t - 1) * (t - 1)));
    public static float InOutCirc(float t) => t < 0.5f ? (1 - MathF.Sqrt(1 - MathF.Min(4 * t * t, 1))) / 2 : (MathF.Sqrt(MathF.Max(0, 1 - MathF.Pow(-2 * t + 2, 2))) + 1) / 2;
    public static float InBack(float t) => 2.70158f * t * t * t - 1.70158f * t * t;
    public static float InOutBack(float t)
    {
        const float c = 1.70158f * 1.525f;
        return t < 0.5f ? MathF.Pow(2 * t, 2) * ((c + 1) * 2 * t - c) / 2 : (MathF.Pow(2 * t - 2, 2) * ((c + 1) * (t * 2 - 2) + c) + 2) / 2;
    }
    public static float InBounce(float t) => 1 - OutBounce(1 - t);
    public static float InOutBounce(float t) => t < 0.5f ? (1 - OutBounce(1 - 2 * t)) / 2 : (1 + OutBounce(2 * t - 1)) / 2;
    public static float InElastic(float t) =>
        t is 0 or 1 ? t : -MathF.Pow(2, 10 * t - 10) * MathF.Sin((t * 10 - 10.75f) * (2 * MathF.PI / 3));
    public static float InOutElastic(float t)
    {
        const float c = 2 * MathF.PI / 4.5f;
        return t is 0 or 1 ? t : t < 0.5f
            ? -(MathF.Pow(2, 20 * t - 10) * MathF.Sin((20 * t - 11.125f) * c)) / 2
            : MathF.Pow(2, -20 * t + 10) * MathF.Sin((20 * t - 11.125f) * c) / 2 + 1;
    }

    /// <summary>Snaps in <paramref name="steps"/> jumps instead of moving smoothly (a ticking clock).</summary>
    public static Func<float, float> Steps(int steps) => t => t >= 1 ? 1 : MathF.Floor(t * Math.Max(1, steps)) / Math.Max(1, steps);

    /// <summary>Goes there and comes back within one tween (a nod, a blink).</summary>
    public static Func<float, float> ThereAndBack(Func<float, float> ease) => t => ease(t < 0.5f ? t * 2 : 2 - t * 2);

    /// <summary>A curve through your own points, evenly spaced from t = 0 to 1 (e.g. 0, 1.2, 0.9, 1 for an overshoot).</summary>
    public static Func<float, float> Curve(params float[] points) => t =>
    {
        if (points.Length == 0) return t;
        if (points.Length == 1) return points[0];
        var x = Math.Clamp(t, 0, 1) * (points.Length - 1);
        var i = Math.Min((int)x, points.Length - 2);
        return Maths.CatmullRom(points[Math.Max(i - 1, 0)], points[i], points[i + 1], points[Math.Min(i + 2, points.Length - 1)], x - i);
    };
}

/// <summary>An RGBA colour, each channel 0..1. Converts to and from Vector4.</summary>
public readonly record struct Color(float R, float G, float B, float A = 1f)
{
    public static Color White => new(1, 1, 1);
    public static Color Black => new(0, 0, 0);
    public static Color Grey => new(0.5f, 0.5f, 0.5f);
    public static Color Red => new(0.9f, 0.25f, 0.2f);
    public static Color Green => new(0.3f, 0.8f, 0.35f);
    public static Color Blue => new(0.25f, 0.5f, 0.95f);
    public static Color Yellow => new(0.98f, 0.85f, 0.25f);
    public static Color Orange => new(1f, 0.6f, 0.15f);
    public static Color Purple => new(0.65f, 0.4f, 0.9f);
    public static Color Clear => new(0, 0, 0, 0);

    /// <summary>"#RRGGBB" or "#RRGGBBAA".</summary>
    public static Color Hex(string hex)
    {
        hex = hex.TrimStart('#');
        var value = Convert.ToUInt32(hex, 16);
        return hex.Length == 8
            ? new Color(((value >> 24) & 255) / 255f, ((value >> 16) & 255) / 255f, ((value >> 8) & 255) / 255f, (value & 255) / 255f)
            : new Color(((value >> 16) & 255) / 255f, ((value >> 8) & 255) / 255f, (value & 255) / 255f);
    }

    public static Color Lerp(Color a, Color b, float t) => (Color)Vector4.Lerp(a, b, Math.Clamp(t, 0f, 1f));

    public Color WithAlpha(float alpha) => this with { A = alpha };

    public static implicit operator Vector4(Color c) => new(c.R, c.G, c.B, c.A);
    public static explicit operator Color(Vector4 v) => new(v.X, v.Y, v.Z, v.W);
}
