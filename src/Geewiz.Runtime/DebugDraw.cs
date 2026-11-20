using System.Diagnostics;
using System.Numerics;

namespace Geewiz;

/// <summary>A line drawn by <see cref="Debug"/>.</summary>
public readonly record struct DebugLine(Vector3 From, Vector3 To, Vector4 Color, bool DepthTest);

/// <summary>A piece of text drawn at a point in the world by <see cref="Debug"/>.</summary>
public readonly record struct DebugLabel(Vector3 Position, string Text, Vector4 Color);

/// <summary>
/// Drawing for seeing what code is doing: lines, rays, arrows, boxes, spheres, capsules, cones, circles, paths and text in the world, for one frame or for a
/// number of seconds. They show in the editor's Scene view and Game view while playing (there's a Debug toggle in each) and not in a built game.
/// <code>
/// Debug.DrawRay(WorldPosition, Forward * 3, Color.Red);          // where it's looking
/// Debug.DrawSphere(target, 0.5f, Color.Green, duration: 2);      // where it decided to go, for two seconds
/// Debug.DrawText(WorldPosition + Up * 2, $"HP {health}");        // a label above it
/// </code>
/// </summary>
public static class Debug
{
    /// <summary>The most lines kept at once (a loop that draws without end can't use up the memory).</summary>
    public const int MaxLines = 200_000;

    /// <summary>The most labels kept at once.</summary>
    public const int MaxLabels = 2_000;

    sealed class State
    {
        public readonly List<DebugLine> Lines = [];
        public readonly List<float> LineExpiry = [];
        public readonly List<DebugLabel> Labels = [];
        public readonly List<float> LabelExpiry = [];
        public bool Enabled = true, Warned;
    }

    [ThreadStatic] static State? _state;

    static State S => _state ??= new State();

    static readonly long Start = Stopwatch.GetTimestamp();

    /// <summary>Off, the drawing calls do nothing (and cost nothing).</summary>
    public static bool Enabled { get => S.Enabled; set => S.Enabled = value; }

    /// <summary>What is being drawn now: for whatever draws it.</summary>
    public static IReadOnlyList<DebugLine> Lines => S.Lines;

    public static IReadOnlyList<DebugLabel> Labels => S.Labels;

    // ---------------------------------------------------------------- messages and checks

    public static void Log(object? message) => Core.Log.Info(message?.ToString() ?? "null");
    public static void Warning(object? message) => Core.Log.Warning(message?.ToString() ?? "null");
    public static void Error(object? message) => Core.Log.Error(message?.ToString() ?? "null");

    /// <summary>Logs an error when a development assumption is false. It does not stop a built game.</summary>
    public static void Assert(bool condition, string message = "Debug assertion failed")
    {
        if (!condition) Core.Log.Error(message);
    }

    // Playing, time is the game's (it stops when paused, runs slow in slow motion); otherwise the wall clock's.
    static float Now() => ScriptRunner.ActiveScene is not null ? Time.Elapsed : (float)Stopwatch.GetElapsedTime(Start).TotalSeconds;

    /// <summary>Forgets everything drawn.</summary>
    public static void Clear()
    {
        S.Lines.Clear();
        S.LineExpiry.Clear();
        S.Labels.Clear();
        S.LabelExpiry.Clear();
    }

    /// <summary>
    /// Takes away what has run its time: things drawn for a frame go at the start of the next one. The game loop calls this at the start of each frame.
    /// </summary>
    public static void Advance()
    {
        var s = S;
        var now = Now();
        Compact(s.Lines, s.LineExpiry, now);
        Compact(s.Labels, s.LabelExpiry, now);
    }

    static void Compact<T>(List<T> items, List<float> expiry, float now)
    {
        var keep = 0;
        for (var i = 0; i < items.Count; i++)
        {
            if (expiry[i] <= now) continue; // one-frame things have an expiry of 0 or less
            items[keep] = items[i];
            expiry[keep] = expiry[i];
            keep++;
        }
        items.RemoveRange(keep, items.Count - keep);
        expiry.RemoveRange(keep, expiry.Count - keep);
    }

    static float Expiry(float duration) => duration > 0 ? Now() + duration : -1;

    static Vector4 Colour(Color? color) => color ?? Color.White;

    static void Add(Vector3 from, Vector3 to, Vector4 color, float expiry, bool depthTest)
    {
        var s = S;
        if (s.Lines.Count >= MaxLines)
        {
            if (!s.Warned)
            {
                s.Warned = true;
                Core.Log.Warning($"Debug drawing stopped at {MaxLines:N0} lines: something draws without end (give them a short duration, or draw less).");
            }
            return;
        }
        s.Lines.Add(new DebugLine(from, to, color, depthTest));
        s.LineExpiry.Add(expiry);
    }

    // ---------------------------------------------------------------- lines

    /// <summary>A line from one point to another. <paramref name="duration"/> is how long it stays, in seconds (0: this frame only); <paramref name="depthTest"/> false draws it over everything.</summary>
    public static void DrawLine(Vector3 from, Vector3 to, Color? color = null, float duration = 0, bool depthTest = true)
    {
        if (!Enabled) return;
        Add(from, to, Colour(color), Expiry(duration), depthTest);
    }

    /// <summary>A line from a point in a direction (its length is the ray's length).</summary>
    public static void DrawRay(Vector3 origin, Vector3 direction, Color? color = null, float duration = 0, bool depthTest = true) =>
        DrawLine(origin, origin + direction, color, duration, depthTest);

    /// <summary>A line with an arrowhead at its end.</summary>
    public static void DrawArrow(Vector3 from, Vector3 to, Color? color = null, float duration = 0, bool depthTest = true, float headSize = 0)
    {
        if (!Enabled) return;
        var (c, e) = (Colour(color), Expiry(duration));
        var line = to - from;
        var length = line.Length();
        Add(from, to, c, e, depthTest);
        if (length < 1e-6f) return;
        var direction = line / length;
        var head = headSize > 0 ? headSize : Math.Clamp(length * 0.2f, 0.05f, 0.5f);
        var (u, v) = Basis(direction);
        foreach (var side in new[] { u, -u, v, -v })
            Add(to, to - direction * head + side * head * 0.4f, c, e, depthTest);
    }

    /// <summary>A small cross at a point (three lines along the axes).</summary>
    public static void DrawPoint(Vector3 position, float size = 0.2f, Color? color = null, float duration = 0, bool depthTest = true)
    {
        if (!Enabled) return;
        var (c, e, h) = (Colour(color), Expiry(duration), size / 2);
        foreach (var axis in new[] { Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ }) Add(position - axis * h, position + axis * h, c, e, depthTest);
    }

    /// <summary>Lines joining points in order (and back to the first, when <paramref name="closed"/>).</summary>
    public static void DrawPath(IEnumerable<Vector3> points, Color? color = null, float duration = 0, bool depthTest = true, bool closed = false)
    {
        if (!Enabled) return;
        var (c, e) = (Colour(color), Expiry(duration));
        Vector3? first = null, previous = null;
        foreach (var point in points)
        {
            first ??= point;
            if (previous is { } p) Add(p, point, c, e, depthTest);
            previous = point;
        }
        if (closed && first is { } f && previous is { } l && f != l) Add(l, f, c, e, depthTest);
    }

    // ---------------------------------------------------------------- shapes

    /// <summary>The edges of a box (optionally turned).</summary>
    public static void DrawBox(Vector3 center, Vector3 size, Color? color = null, float duration = 0, bool depthTest = true, Quaternion? rotation = null)
    {
        if (!Enabled) return;
        var (c, e, r, h) = (Colour(color), Expiry(duration), rotation ?? Quaternion.Identity, size / 2);
        var corners = new Vector3[8];
        for (var i = 0; i < 8; i++)
            corners[i] = center + Vector3.Transform(new Vector3((i & 1) == 0 ? -h.X : h.X, (i & 2) == 0 ? -h.Y : h.Y, (i & 4) == 0 ? -h.Z : h.Z), r);
        for (var i = 0; i < 8; i++)
            for (var bit = 1; bit < 8; bit <<= 1)
                if ((i & bit) == 0) Add(corners[i], corners[i | bit], c, e, depthTest);
    }

    public static void DrawBounds(BoundingBox bounds, Color? color = null, float duration = 0, bool depthTest = true) =>
        DrawBox(bounds.Center, bounds.Size, color, duration, depthTest);

    /// <summary>A ring round an axis (<paramref name="normal"/>: which way it faces).</summary>
    public static void DrawCircle(Vector3 center, float radius, Color? color = null, float duration = 0, bool depthTest = true, Vector3? normal = null, int segments = 32)
    {
        if (!Enabled) return;
        Ring(center, radius, normal ?? Vector3.UnitY, Colour(color), Expiry(duration), depthTest, segments);
    }

    /// <summary>A ball: three rings, one round each axis.</summary>
    public static void DrawSphere(Vector3 center, float radius, Color? color = null, float duration = 0, bool depthTest = true, int segments = 24)
    {
        if (!Enabled) return;
        var (c, e) = (Colour(color), Expiry(duration));
        foreach (var axis in new[] { Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ }) Ring(center, radius, axis, c, e, depthTest, segments);
    }

    /// <summary>A capsule standing along Y (like a Collider's), <paramref name="height"/> tall tip to tip, optionally turned.</summary>
    public static void DrawCapsule(Vector3 center, float radius, float height, Color? color = null, float duration = 0, bool depthTest = true, Quaternion? rotation = null)
    {
        var half = MathF.Max(height / 2 - radius, 0);
        var axis = Vector3.Transform(Vector3.UnitY, rotation ?? Quaternion.Identity);
        DrawCapsule(center - axis * half, center + axis * half, radius, color, duration, depthTest);
    }

    /// <summary>A capsule round the segment between two points (the middle of each end).</summary>
    public static void DrawCapsule(Vector3 a, Vector3 b, float radius, Color? color = null, float duration = 0, bool depthTest = true)
    {
        if (!Enabled) return;
        var (c, e) = (Colour(color), Expiry(duration));
        var line = b - a;
        var axis = line.LengthSquared() > 1e-10f ? Vector3.Normalize(line) : Vector3.UnitY;
        var (u, v) = Basis(axis);
        Ring(a, radius, axis, c, e, depthTest, 24);
        Ring(b, radius, axis, c, e, depthTest, 24);
        foreach (var side in new[] { u, -u, v, -v }) Add(a + side * radius, b + side * radius, c, e, depthTest);
        foreach (var plane in new[] { u, v })
        {
            Arc(b, plane, axis, radius, 0, MathF.PI, c, e, depthTest);   // the cap at b bulges along +axis
            Arc(a, plane, -axis, radius, 0, MathF.PI, c, e, depthTest);  // and at a along −axis
        }
    }

    /// <summary>A cone: its tip, the way it opens, its half-angle (degrees) and how far it reaches.</summary>
    public static void DrawCone(Vector3 apex, Vector3 direction, float angle, float length, Color? color = null, float duration = 0, bool depthTest = true)
    {
        if (!Enabled || direction.LengthSquared() < 1e-10f) return;
        var (c, e) = (Colour(color), Expiry(duration));
        var d = Vector3.Normalize(direction);
        var centre = apex + d * length;
        var radius = MathF.Tan(float.DegreesToRadians(Math.Clamp(angle, 0, 89.9f))) * length;
        var (u, v) = Basis(d);
        Ring(centre, radius, d, c, e, depthTest, 32);
        foreach (var side in new[] { u, -u, v, -v }) Add(apex, centre + side * radius, c, e, depthTest);
    }

    /// <summary>A square in a plane through a point, with an arrow for its normal.</summary>
    public static void DrawPlane(Vector3 point, Vector3 normal, float size = 2, Color? color = null, float duration = 0, bool depthTest = true)
    {
        if (!Enabled || normal.LengthSquared() < 1e-10f) return;
        var n = Vector3.Normalize(normal);
        var (u, v) = Basis(n);
        var h = size / 2;
        DrawPath([point + (u + v) * h, point + (u - v) * h, point + (-u - v) * h, point + (-u + v) * h], color, duration, depthTest, closed: true);
        DrawArrow(point, point + n * size * 0.4f, color, duration, depthTest);
    }

    /// <summary>What a raycast hit: a cross where, and an arrow along the surface's normal.</summary>
    public static void DrawHit(RayHit hit, Color? color = null, float duration = 0, bool depthTest = false)
    {
        DrawPoint(hit.Point, 0.25f, color ?? Color.Red, duration, depthTest);
        DrawArrow(hit.Point, hit.Point + hit.Normal * 0.6f, color ?? Color.Red, duration, depthTest);
    }

    // ---------------------------------------------------------------- text

    /// <summary>A label at a point in the world, facing the screen.</summary>
    public static void DrawText(Vector3 position, string text, Color? color = null, float duration = 0)
    {
        if (!Enabled || string.IsNullOrEmpty(text)) return;
        var s = S;
        if (s.Labels.Count >= MaxLabels) return;
        s.Labels.Add(new DebugLabel(position, text, Colour(color)));
        s.LabelExpiry.Add(Expiry(duration));
    }

    // ---------------------------------------------------------------- geometry

    /// <summary>Two directions at right angles to <paramref name="axis"/> and to each other.</summary>
    static (Vector3 U, Vector3 V) Basis(Vector3 axis)
    {
        var helper = MathF.Abs(axis.Y) < 0.99f ? Vector3.UnitY : Vector3.UnitX;
        var u = Vector3.Normalize(Vector3.Cross(axis, helper));
        return (u, Vector3.Cross(axis, u));
    }

    static void Ring(Vector3 center, float radius, Vector3 normal, Vector4 color, float expiry, bool depthTest, int segments)
    {
        if (normal.LengthSquared() < 1e-10f) return;
        var (u, v) = Basis(Vector3.Normalize(normal));
        Arc(center, u, v, radius, 0, MathF.Tau, color, expiry, depthTest, segments);
    }

    /// <summary>Points on a circle in the plane of two directions, from one angle to another.</summary>
    static void Arc(Vector3 center, Vector3 u, Vector3 v, float radius, float from, float to, Vector4 color, float expiry, bool depthTest, int segments = 12)
    {
        var previous = center + (u * MathF.Cos(from) + v * MathF.Sin(from)) * radius;
        for (var i = 1; i <= segments; i++)
        {
            var a = from + (to - from) * i / segments;
            var point = center + (u * MathF.Cos(a) + v * MathF.Sin(a)) * radius;
            Add(previous, point, color, expiry, depthTest);
            previous = point;
        }
    }
}
