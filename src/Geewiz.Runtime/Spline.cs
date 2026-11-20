using System.Numerics;

namespace Geewiz;

/// <summary>
/// A smooth path through 3D control points (in the object's own space): rails, roads, camera dollies, patrol routes, and
/// with a <see cref="SplineMesh"/> a tube to draw, such as a rubber limb. Edit the points in the Scene view.
/// </summary>
public sealed class Spline : Component
{
    public List<Vector3> Points { get; set; } = [Vector3.Zero, new(0, 0, -5), new(5, 0, -10)];
    public bool Closed { get; set; }

    /// <summary>How many curved pieces there are between control points (a closed loop has one more than an open path).</summary>
    [System.Text.Json.Serialization.JsonIgnore, Hide]
    public int Spans => Points.Count < 2 ? 0 : Closed ? Points.Count : Points.Count - 1;

    /// <summary>The control point in world space.</summary>
    public Vector3 WorldPoint(int index) => Entity is null ? Points[index] : Vector3.Transform(Points[index], Entity.Transform.WorldMatrix());

    /// <summary>Moves a control point to a world position.</summary>
    public void SetWorldPoint(int index, Vector3 world)
    {
        if (Entity is not null && Matrix4x4.Invert(Entity.Transform.WorldMatrix(), out var inverse)) world = Vector3.Transform(world, inverse);
        Points[index] = world;
    }

    /// <summary>Adds a control point on the curve at <paramref name="t"/> (0..1), between its neighbours, and returns its index. The curve keeps its shape closely.</summary>
    public int InsertAt(float t)
    {
        if (Points.Count < 2) { Points.Add(Points.Count == 0 ? Vector3.Zero : Points[0] + Vector3.UnitZ); return Points.Count - 1; }
        t = Closed ? t - MathF.Floor(t) : Math.Clamp(t, 0, 1);
        var index = Math.Min((int)(t * Spans), Spans - 1) + 1;
        Points.Insert(index, EvaluateLocal(t));
        return index;
    }

    /// <summary>The path run backwards: the first point becomes the last.</summary>
    public void Reverse() => Points.Reverse();

    /// <summary>Changes whenever the shape does (points, closed), so anything built from it knows to rebuild.</summary>
    public int Signature()
    {
        var hash = new HashCode();
        hash.Add(Closed);
        foreach (var point in Points) hash.Add(point);
        return hash.ToHashCode();
    }

    /// <summary>A position on the path, where t is 0..1. Returned in world space.</summary>
    public Vector3 Evaluate(float t) => Entity is null ? EvaluateLocal(t) : Vector3.Transform(EvaluateLocal(t), Entity.Transform.WorldMatrix());

    /// <summary>The path's world-space direction at t.</summary>
    public Vector3 Tangent(float t)
    {
        const float step = 0.0005f;
        var a = Evaluate(Math.Clamp(t - step, 0, 1));
        var b = Evaluate(Math.Clamp(t + step, 0, 1));
        return Vector3.Normalize(b - a is var d && d.LengthSquared() > 1e-10f ? d : -Vector3.UnitZ);
    }

    public float Length(int samples = 64)
    {
        samples = Math.Max(2, samples);
        var length = 0f;
        var before = Evaluate(0);
        for (var i = 1; i <= samples; i++) { var point = Evaluate(i / (float)samples); length += Vector3.Distance(before, point); before = point; }
        return length;
    }

    /// <summary>Approximate closest place on the path to a world point, returned as 0..1.</summary>
    public float Closest(Vector3 world, int samples = 128)
    {
        samples = Math.Max(2, samples);
        var best = 0f;
        var distance = float.PositiveInfinity;
        for (var i = 0; i <= samples; i++)
        {
            var t = i / (float)samples;
            var d = Vector3.DistanceSquared(world, Evaluate(t));
            if (d < distance) (distance, best) = (d, t);
        }
        return best;
    }

    public void Place(Entity target, float t, bool faceForward = false)
    {
        target.Transform.SetWorldPosition(Evaluate(t));
        if (faceForward) target.Transform.SetWorldRotation(Look(Tangent(t)));
    }

    /// <summary>A position on the path (in the object's own space), where t is 0..1.</summary>
    public Vector3 EvaluateLocal(float t)
    {
        if (Points.Count == 0) return Vector3.Zero;
        if (Points.Count == 1) return Points[0];
        t = Closed ? t - MathF.Floor(t) : Math.Clamp(t, 0, 1);
        var segments = Closed ? Points.Count : Points.Count - 1;
        var scaled = t * segments;
        var segment = Math.Min((int)scaled, segments - 1);
        var u = scaled - segment;
        Vector3 At(int i) => Closed ? Points[(i % Points.Count + Points.Count) % Points.Count] : Points[Math.Clamp(i, 0, Points.Count - 1)];
        var p0 = At(segment - 1); var p1 = At(segment); var p2 = At(segment + 1); var p3 = At(segment + 2);
        return 0.5f * ((2 * p1) + (-p0 + p2) * u + (2 * p0 - 5 * p1 + 4 * p2 - p3) * u * u + (-p0 + 3 * p1 - 3 * p2 + p3) * u * u * u);
    }

    static Quaternion Look(Vector3 forward)
    {
        forward = Vector3.Normalize(forward);
        var right = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, forward));
        if (right.LengthSquared() < 1e-6f) right = Vector3.UnitX;
        var up = Vector3.Cross(forward, right);
        return Quaternion.CreateFromRotationMatrix(new Matrix4x4(right.X, right.Y, right.Z, 0, up.X, up.Y, up.Z, 0, -forward.X, -forward.Y, -forward.Z, 0, 0, 0, 0, 1));
    }
}
