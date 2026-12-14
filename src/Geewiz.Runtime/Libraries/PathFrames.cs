using System.Numerics;

namespace Geewiz;

/// <summary>A point along a path with a stable set of axes: where it is, which way the path goes, and two sideways directions.</summary>
/// <param name="Distance">How far along the path this is.</param>
public readonly record struct PathFrame(Vector3 Position, Vector3 Tangent, Vector3 Normal, Vector3 Binormal, float Distance)
{
    /// <summary>Turns a point in the frame's own plane (x along <see cref="Normal"/>, y along <see cref="Binormal"/>) into the world.</summary>
    public Vector3 Place(Vector2 profilePoint) => Position + Normal * profilePoint.X + Binormal * profilePoint.Y;
}

/// <summary>
/// Axes along a curve that do not spin. The obvious way (always point "up") twists wildly where a path goes vertical and flips at loops; these frames carry
/// the previous frame forward with as little turning as possible (the double-reflection method), which is what roads, rails, ropes, tubes, trails and camera rails want.
/// </summary>
public static class PathFrames
{
    /// <summary>Frames at each of <paramref name="points"/>. <paramref name="up"/> says roughly which way the first frame's normal should lean (default: world up).</summary>
    /// <param name="closed">The path is a loop: the last frame's twist is spread back so the end meets the start.</param>
    public static PathFrame[] Build(IReadOnlyList<Vector3> points, Vector3? up = null, bool closed = false)
    {
        var n = points.Count;
        if (n == 0) return [];
        if (n == 1) return [new PathFrame(points[0], -Vector3.UnitZ, Vector3.UnitX, Vector3.UnitY, 0)];

        var tangents = new Vector3[n];
        for (var i = 0; i < n; i++)
        {
            var from = closed ? points[(i + n - 1) % n] : points[Math.Max(i - 1, 0)];
            var to = closed ? points[(i + 1) % n] : points[Math.Min(i + 1, n - 1)];
            tangents[i] = Maths.Normalize(to - from);
            if (tangents[i] == Vector3.Zero) tangents[i] = i > 0 ? tangents[i - 1] : -Vector3.UnitZ;
        }

        var hint = up ?? Vector3.UnitY;
        if (MathF.Abs(Vector3.Dot(hint, tangents[0])) > .99f) hint = MathF.Abs(tangents[0].X) < .9f ? Vector3.UnitX : Vector3.UnitZ;
        var normals = new Vector3[n];
        normals[0] = Vector3.Normalize(hint - tangents[0] * Vector3.Dot(hint, tangents[0]));

        for (var i = 0; i < n - 1; i++)
        {
            var v1 = points[i + 1] - points[i];
            var c1 = Vector3.Dot(v1, v1);
            if (c1 < 1e-12f) { normals[i + 1] = normals[i]; continue; }
            var reflectedNormal = normals[i] - 2 / c1 * Vector3.Dot(v1, normals[i]) * v1;
            var reflectedTangent = tangents[i] - 2 / c1 * Vector3.Dot(v1, tangents[i]) * v1;
            var v2 = tangents[i + 1] - reflectedTangent;
            var c2 = Vector3.Dot(v2, v2);
            normals[i + 1] = c2 < 1e-12f ? reflectedNormal : reflectedNormal - 2 / c2 * Vector3.Dot(v2, reflectedNormal) * v2;
        }

        if (closed && n > 2)
        {
            // Walk once more round to the start and see how far the normal has been twisted; share that out along the path.
            var v1 = points[0] - points[n - 1];
            var c1 = Vector3.Dot(v1, v1);
            var endNormal = normals[n - 1];
            if (c1 > 1e-12f)
            {
                var reflectedNormal = normals[n - 1] - 2 / c1 * Vector3.Dot(v1, normals[n - 1]) * v1;
                var reflectedTangent = tangents[n - 1] - 2 / c1 * Vector3.Dot(v1, tangents[n - 1]) * v1;
                var v2 = tangents[0] - reflectedTangent;
                var c2 = Vector3.Dot(v2, v2);
                endNormal = c2 < 1e-12f ? reflectedNormal : reflectedNormal - 2 / c2 * Vector3.Dot(v2, reflectedNormal) * v2;
            }
            var twist = MathF.Atan2(Vector3.Dot(Vector3.Cross(endNormal, normals[0]), tangents[0]), Vector3.Dot(endNormal, normals[0]));
            for (var i = 1; i < n; i++) normals[i] = Vector3.Transform(normals[i], Quaternion.CreateFromAxisAngle(tangents[i], twist * i / n));
        }

        var frames = new PathFrame[n];
        float distance = 0;
        for (var i = 0; i < n; i++)
        {
            if (i > 0) distance += Vector3.Distance(points[i], points[i - 1]);
            var normal = Vector3.Normalize(normals[i] - tangents[i] * Vector3.Dot(normals[i], tangents[i]));
            frames[i] = new PathFrame(points[i], tangents[i], normal, Vector3.Cross(tangents[i], normal), distance);
        }
        return frames;
    }
}
