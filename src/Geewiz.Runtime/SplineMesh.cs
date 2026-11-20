using System.Numerics;
using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>How the ends of a tube are closed.</summary>
public enum TubeCaps { None, Flat, Round }

/// <summary>
/// Draws the <see cref="Spline"/> on the same object as a tube: a rubber limb, a cable, a pipe, a rope or a vine. The tube
/// is an ordinary mesh drawn by the object's MeshRenderer, so its shader, shadows, outline and picking all work. Move
/// the spline's points (in the Scene view or from a script) and the tube follows. Texture coordinates run around the tube
/// (U, 0..1) and along it (V), for stripes, stretch effects or scrolling.
/// </summary>
public sealed class SplineMesh : Component
{
    /// <summary>The tube's radius, in metres, where <see cref="Profile"/> is 1.</summary>
    public float Radius { get; set; } = 0.25f;

    /// <summary>Scales <see cref="Radius"/> along the tube, from its start (0) to its end (1): thick shoulders, thin wrists, a bulging knuckle.</summary>
    public Curve Profile { get; set; } = Curve.Constant(1);

    /// <summary>How many sides the tube has round it (3 is a triangular prism; 12 looks round).</summary>
    public int Sides { get; set; } = 12;

    /// <summary>How finely each curved piece between two control points is cut, along the tube.</summary>
    public int DetailPerSpan { get; set; } = 8;

    /// <summary>How the two ends look. Closed splines have no ends.</summary>
    public TubeCaps Caps { get; set; } = TubeCaps.Round;

    /// <summary>Turns the tube about its length, in degrees from end to end: twists stripes into a spiral.</summary>
    public float Twist { get; set; }

    /// <summary>How many times a texture repeats per metre along the tube. 0: once along the whole tube.</summary>
    public float TextureRepeat { get; set; }

    [JsonIgnore, Hide] Mesh? _mesh;
    [JsonIgnore, Hide] Vector2[]? _uvs;
    [JsonIgnore, Hide] int _signature;
    [JsonIgnore, Hide] int _vertexCount = -1, _indexCount = -1;

    /// <summary>The tube as a mesh in the object's own space. Rebuilt when the spline or the settings have changed since it was last asked for.</summary>
    [JsonIgnore, Hide]
    public Mesh Mesh
    {
        get
        {
            var spline = Entity?.Get<Spline>();
            var signature = SignatureWith(spline);
            if (_mesh is not null && signature == _signature) return _mesh;
            _signature = signature;
            Rebuild(spline);
            return _mesh!;
        }
    }

    int SignatureWith(Spline? spline)
    {
        var hash = new HashCode();
        hash.Add(spline?.Signature() ?? 0);
        hash.Add(Radius); hash.Add(Sides); hash.Add(DetailPerSpan); hash.Add(Caps); hash.Add(Twist); hash.Add(TextureRepeat);
        foreach (var key in Profile.Keys) hash.Add(key);
        return hash.ToHashCode();
    }

    void Rebuild(Spline? spline)
    {
        var built = spline is null ? Tube.Empty : Tube.Build(spline.Points, spline.Closed, new TubeOptions(Radius, Profile, Sides, DetailPerSpan, Caps, Twist, TextureRepeat));
        if (_mesh is not null && built.Positions.Length == _vertexCount && built.Indices.Length == _indexCount && _uvs is not null && SameIndices(built.Indices))
        {
            // Same shape of mesh, new positions: rewrite in place so the GPU copy only needs a refresh (as an animated mesh does).
            var (positions, normals) = _mesh.Buffers;
            built.Positions.CopyTo(positions, 0);
            built.Normals.CopyTo(normals, 0);
            built.UVs.CopyTo(_uvs, 0);
            _mesh.VerticesChanged();
            return;
        }
        _uvs = built.UVs;
        _mesh = new Mesh("Spline Mesh", built.Positions, built.Normals, built.Indices, _uvs);
        (_vertexCount, _indexCount) = (built.Positions.Length, built.Indices.Length);
        _lastIndices = built.Indices;
    }

    [JsonIgnore, Hide] uint[]? _lastIndices;
    bool SameIndices(uint[] indices) => _lastIndices is not null && _lastIndices.AsSpan().SequenceEqual(indices);
}

/// <summary>What a tube is made of.</summary>
public readonly record struct TubeOptions(float Radius, Curve Profile, int Sides, int DetailPerSpan, TubeCaps Caps, float TwistDegrees, float TextureRepeat);

/// <summary>The arrays of a mesh built along a path.</summary>
public sealed record TubeGeometry(Vector3[] Positions, Vector3[] Normals, Vector2[] UVs, uint[] Indices);

/// <summary>Builds a tube mesh along a spline's control points: rings of vertices carried along the curve without twisting.</summary>
public static class Tube
{
    /// <summary>A single hidden triangle, for when there is nothing to draw.</summary>
    public static TubeGeometry Empty => new([Vector3.Zero, Vector3.Zero, Vector3.Zero], [Vector3.UnitY, Vector3.UnitY, Vector3.UnitY],
        [Vector2.Zero, Vector2.Zero, Vector2.Zero], [0, 1, 2]);

    /// <summary>
    /// The tube around the Catmull–Rom curve through <paramref name="points"/>. Every call with the same options and point
    /// count gives the same arrangement of triangles, so a moving tube can reuse its mesh.
    /// </summary>
    public static TubeGeometry Build(IReadOnlyList<Vector3> points, bool closed, TubeOptions options)
    {
        if (points.Count < 2) return Empty;
        var sides = Math.Clamp(options.Sides, 3, 64);
        var detail = Math.Clamp(options.DetailPerSpan, 1, 64);
        var spans = closed ? points.Count : points.Count - 1;
        var samples = spans * detail + 1; // for a loop the last repeats the first, so the texture can finish

        // The path: where the rings go.
        var centres = new Vector3[samples];
        for (var i = 0; i < samples; i++) centres[i] = Catmull(points, closed, i / (float)(samples - 1));
        var length = new float[samples];
        for (var i = 1; i < samples; i++) length[i] = length[i - 1] + Vector3.Distance(centres[i], centres[i - 1]);
        var total = length[^1];
        if (total < 1e-6f) return Empty;

        var tangents = Tangents(centres, closed);
        var (normalsAlong, binormals) = Frames(centres, tangents, closed, options.TwistDegrees * MathF.PI / 180f, length, total);

        // One ring per sample, with round caps adding rings that curl over the end.
        var capRings = options.Caps == TubeCaps.Round && !closed ? Math.Max(2, sides / 4) : 0;
        var rings = new List<Ring>(samples + capRings * 2);
        var radii = new float[samples];
        for (var i = 0; i < samples; i++) radii[i] = MathF.Max(0, options.Radius * options.Profile.Evaluate(total > 0 ? length[i] / total : 0));

        // Round caps: hemispheres, from the pole (radius 0) out to the tube's own radius.
        for (var c = capRings; c >= 1 && capRings > 0; c--)
        {
            var phi = c / (float)capRings * MathF.PI / 2; // 90° at the pole, towards 0° at the tube
            var r = radii[0];
            rings.Add(new Ring(centres[0] - tangents[0] * (r * MathF.Sin(phi)), r * MathF.Cos(phi), normalsAlong[0], binormals[0], tangents[0], -MathF.Sin(phi), -r * phi));
        }
        for (var i = 0; i < samples; i++)
        {
            // A fatter tube further on leans the surface's normal back along the tube.
            var slope = Slope(radii, length, i);
            var lean = slope / MathF.Sqrt(1 + slope * slope);
            rings.Add(new Ring(centres[i], radii[i], normalsAlong[i], binormals[i], tangents[i], -lean, length[i]));
        }
        for (var c = 1; c <= capRings && capRings > 0; c++)
        {
            var phi = c / (float)capRings * MathF.PI / 2;
            var r = radii[^1];
            rings.Add(new Ring(centres[^1] + tangents[^1] * (r * MathF.Sin(phi)), r * MathF.Cos(phi), normalsAlong[^1], binormals[^1], tangents[^1], MathF.Sin(phi), length[^1] + r * phi));
        }

        var positions = new List<Vector3>();
        var normals = new List<Vector3>();
        var uvs = new List<Vector2>();
        var indices = new List<uint>();
        var first = rings[0].Distance;
        var span = MathF.Max(1e-6f, rings[^1].Distance - first);

        foreach (var ring in rings)
        {
            var v = options.TextureRepeat > 0 ? (ring.Distance - first) * options.TextureRepeat : (ring.Distance - first) / span;
            for (var k = 0; k <= sides; k++)
            {
                var angle = k / (float)sides * MathF.Tau;
                var radial = ring.N * MathF.Cos(angle) + ring.B * MathF.Sin(angle);
                positions.Add(ring.Centre + radial * ring.Radius);
                // The normal is the radial direction tipped along the tube by the cap's curve or the radius's slope.
                var tilt = ring.Tilt;
                var normal = radial * MathF.Sqrt(MathF.Max(0, 1 - tilt * tilt)) + ring.T * tilt;
                normals.Add(Vector3.Normalize(normal));
                uvs.Add(new Vector2(k / (float)sides, v));
            }
        }
        var stride = sides + 1;
        for (var r = 0; r < rings.Count - 1; r++)
            for (var k = 0; k < sides; k++)
            {
                var a = (uint)(r * stride + k);
                var b = a + 1;
                var c = a + (uint)stride;
                var d = c + 1;
                indices.AddRange([a, b, c, b, d, c]);
            }

        if (options.Caps == TubeCaps.Flat && !closed) FlatCap(rings[0], -1, sides, options.TextureRepeat, positions, normals, uvs, indices);
        if (options.Caps == TubeCaps.Flat && !closed) FlatCap(rings[^1], 1, sides, options.TextureRepeat, positions, normals, uvs, indices);
        return new TubeGeometry([.. positions], [.. normals], [.. uvs], [.. indices]);
    }

    /// <summary>A ring of the tube: where it is, how big, which way round is which, and how its surface leans along the tube.</summary>
    readonly record struct Ring(Vector3 Centre, float Radius, Vector3 N, Vector3 B, Vector3 T, float Tilt, float Distance);

    static void FlatCap(Ring ring, int side, int sides, float repeat, List<Vector3> positions, List<Vector3> normals, List<Vector2> uvs, List<uint> indices)
    {
        var facing = ring.T * side;
        var centre = (uint)positions.Count;
        positions.Add(ring.Centre);
        normals.Add(facing);
        uvs.Add(new Vector2(0.5f, repeat > 0 ? 0 : side < 0 ? 0 : 1));
        for (var k = 0; k <= sides; k++)
        {
            var angle = k / (float)sides * MathF.Tau;
            positions.Add(ring.Centre + (ring.N * MathF.Cos(angle) + ring.B * MathF.Sin(angle)) * ring.Radius);
            normals.Add(facing);
            uvs.Add(new Vector2(k / (float)sides, side < 0 ? 0 : 1));
        }
        for (var k = 0; k < sides; k++)
        {
            var a = centre + 1 + (uint)k;
            // Counter-clockwise seen from the way the cap faces.
            if (side < 0) indices.AddRange([centre, a + 1, a]); else indices.AddRange([centre, a, a + 1]);
        }
    }

    // ---------------------------------------------------------------- the path

    /// <summary>The Catmull–Rom curve through the points at t (0..1), the same as <see cref="Spline"/>.</summary>
    static Vector3 Catmull(IReadOnlyList<Vector3> points, bool closed, float t)
    {
        var count = points.Count;
        var segments = closed ? count : count - 1;
        t = Math.Clamp(t, 0, 1);
        var scaled = t * segments;
        var segment = Math.Min((int)scaled, segments - 1);
        var u = scaled - segment;
        Vector3 At(int i) => closed ? points[(i % count + count) % count] : points[Math.Clamp(i, 0, count - 1)];
        var p0 = At(segment - 1); var p1 = At(segment); var p2 = At(segment + 1); var p3 = At(segment + 2);
        return 0.5f * ((2 * p1) + (-p0 + p2) * u + (2 * p0 - 5 * p1 + 4 * p2 - p3) * u * u + (-p0 + 3 * p1 - 3 * p2 + p3) * u * u * u);
    }

    static Vector3[] Tangents(Vector3[] centres, bool closed)
    {
        var tangents = new Vector3[centres.Length];
        for (var i = 0; i < centres.Length; i++)
        {
            int before = i - 1, after = i + 1;
            if (closed) { before = i == 0 ? centres.Length - 2 : before; after = i == centres.Length - 1 ? 1 : after; } // the last point is the first again
            before = Math.Max(before, 0);
            after = Math.Min(after, centres.Length - 1);
            var d = centres[after] - centres[before];
            tangents[i] = d.LengthSquared() > 1e-12f ? Vector3.Normalize(d) : i > 0 ? tangents[i - 1] : Vector3.UnitZ;
        }
        return tangents;
    }

    /// <summary>
    /// Two directions across the tube at every ring, carried along without twisting (each turned the least that keeps it
    /// across the tube), so a tube never pinches where it bends. A loop spreads its leftover turn evenly so it closes.
    /// </summary>
    static (Vector3[] N, Vector3[] B) Frames(Vector3[] centres, Vector3[] tangents, bool closed, float twist, float[] length, float total)
    {
        var n = new Vector3[centres.Length];
        var b = new Vector3[centres.Length];
        var reference = MathF.Abs(tangents[0].Y) < 0.95f ? Vector3.UnitY : Vector3.UnitZ;
        n[0] = Vector3.Normalize(reference - tangents[0] * Vector3.Dot(reference, tangents[0]));
        for (var i = 1; i < centres.Length; i++)
        {
            var carried = n[i - 1] - tangents[i] * Vector3.Dot(n[i - 1], tangents[i]);
            n[i] = carried.LengthSquared() > 1e-10f ? Vector3.Normalize(carried) : n[i - 1];
        }
        var leftover = 0f;
        if (closed)
        {
            // How far round the first frame is from where the last has arrived.
            var arrived = n[^1] - tangents[0] * Vector3.Dot(n[^1], tangents[0]);
            if (arrived.LengthSquared() > 1e-10f)
            {
                arrived = Vector3.Normalize(arrived);
                leftover = MathF.Atan2(Vector3.Dot(Vector3.Cross(arrived, n[0]), tangents[0]), Vector3.Dot(arrived, n[0]));
            }
        }
        for (var i = 0; i < centres.Length; i++)
        {
            var fraction = total > 0 ? length[i] / total : 0;
            var turn = leftover * fraction + twist * fraction;
            if (turn != 0) n[i] = Vector3.Transform(n[i], Quaternion.CreateFromAxisAngle(tangents[i], turn));
            b[i] = Vector3.Normalize(Vector3.Cross(tangents[i], n[i]));
        }
        return (n, b);
    }

    /// <summary>How fast the radius changes with distance along the tube at a ring.</summary>
    static float Slope(float[] radii, float[] length, int i)
    {
        int a = Math.Max(0, i - 1), b = Math.Min(radii.Length - 1, i + 1);
        var run = length[b] - length[a];
        return run > 1e-6f ? (radii[b] - radii[a]) / run : 0;
    }
}
