using System.Numerics;

namespace Geewiz;

public readonly record struct LineSegment(Vector3 A, Vector3 B)
{
    public Vector3 Direction => B - A;
    public float Length => Vector3.Distance(A, B);
    public Vector3 Point(float t) => Vector3.Lerp(A, B, t);
    public Vector3 Closest(Vector3 point) => Maths.ClosestPointOnSegment(point, A, B);
}

public readonly record struct Triangle(Vector3 A, Vector3 B, Vector3 C)
{
    public Vector3 Normal => Maths.Normalize(Vector3.Cross(B - A, C - A));
    public float Area => Vector3.Cross(B - A, C - A).Length() * .5f;
    public Vector3 Point(Vector3 barycentric) => A * barycentric.X + B * barycentric.Y + C * barycentric.Z;
}

public static class Geometry
{
    public static Vector3 Barycentric(Vector3 point, Triangle triangle)
    {
        var v0 = triangle.B - triangle.A; var v1 = triangle.C - triangle.A; var v2 = point - triangle.A;
        var d00 = Vector3.Dot(v0, v0); var d01 = Vector3.Dot(v0, v1); var d11 = Vector3.Dot(v1, v1);
        var d20 = Vector3.Dot(v2, v0); var d21 = Vector3.Dot(v2, v1); var denominator = d00 * d11 - d01 * d01;
        if (MathF.Abs(denominator) < 1e-12f) return new(1, 0, 0);
        var v = (d11 * d20 - d01 * d21) / denominator; var w = (d00 * d21 - d01 * d20) / denominator;
        return new(1 - v - w, v, w);
    }

    public static bool Contains(Triangle triangle, Vector3 point, float tolerance = 1e-5f)
    {
        var b = Barycentric(point, triangle);
        return b.X >= -tolerance && b.Y >= -tolerance && b.Z >= -tolerance;
    }

    public static bool RayPlane(Ray ray, Vector3 planePoint, Vector3 planeNormal, out float distance)
    {
        var denominator = Vector3.Dot(ray.Direction, planeNormal);
        if (MathF.Abs(denominator) < 1e-7f) { distance = 0; return false; }
        distance = Vector3.Dot(planePoint - ray.Origin, planeNormal) / denominator;
        return distance >= 0;
    }

    public static bool RaySphere(Ray ray, Vector3 center, float radius, out float distance)
    {
        var directionLength = ray.Direction.Length();
        if (directionLength < 1e-8f) { distance = 0; return false; }
        var d = ray.Direction / directionLength; var offset = ray.Origin - center;
        var b = Vector3.Dot(offset, d); var c = offset.LengthSquared() - radius * radius; var discriminant = b * b - c;
        if (discriminant < 0) { distance = 0; return false; }
        var t = -b - MathF.Sqrt(discriminant); if (t < 0) t = -b + MathF.Sqrt(discriminant);
        distance = t / directionLength; return distance >= 0;
    }

    public static float DistanceToLine(Vector3 point, LineSegment segment) => Vector3.Distance(point, segment.Closest(point));
    public static bool Overlap(BoundingBox a, BoundingBox b) => a.Min.X <= b.Max.X && a.Max.X >= b.Min.X && a.Min.Y <= b.Max.Y && a.Max.Y >= b.Min.Y && a.Min.Z <= b.Max.Z && a.Max.Z >= b.Min.Z;
    public static bool Contains(BoundingBox bounds, Vector3 point) => point.X >= bounds.Min.X && point.X <= bounds.Max.X && point.Y >= bounds.Min.Y && point.Y <= bounds.Max.Y && point.Z >= bounds.Min.Z && point.Z <= bounds.Max.Z;
}

/// <summary>A uniform-grid lookup for nearby objects. Update an item when it moves, then query without scanning everything.</summary>
public sealed class SpatialHash<T>(float cellSize) where T : notnull
{
    readonly float _cellSize = MathF.Max(.0001f, cellSize);
    readonly Dictionary<(int X, int Y, int Z), HashSet<T>> _cells = [];
    readonly Dictionary<T, (int X, int Y, int Z)> _items = [];
    (int, int, int) Cell(Vector3 p) => ((int)MathF.Floor(p.X / _cellSize), (int)MathF.Floor(p.Y / _cellSize), (int)MathF.Floor(p.Z / _cellSize));
    public void Set(T item, Vector3 position)
    {
        var cell = Cell(position); if (_items.TryGetValue(item, out var old) && old == cell) return;
        Remove(item); _items[item] = cell;
        if (!_cells.TryGetValue(cell, out var bucket)) _cells[cell] = bucket = [];
        bucket.Add(item);
    }
    public bool Remove(T item)
    {
        if (!_items.Remove(item, out var cell)) return false;
        if (_cells.TryGetValue(cell, out var bucket)) { bucket.Remove(item); if (bucket.Count == 0) _cells.Remove(cell); }
        return true;
    }
    public IEnumerable<T> Near(Vector3 position, float radius)
    {
        var min = Cell(position - new Vector3(radius)); var max = Cell(position + new Vector3(radius));
        for (var x = min.Item1; x <= max.Item1; x++) for (var y = min.Item2; y <= max.Item2; y++) for (var z = min.Item3; z <= max.Item3; z++)
            if (_cells.TryGetValue((x, y, z), out var bucket)) foreach (var item in bucket) yield return item;
    }
    public void Clear() { _cells.Clear(); _items.Clear(); }
}
