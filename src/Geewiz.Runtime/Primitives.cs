using System.Numerics;

namespace Geewiz;

public enum PrimitiveShape { Cube, Sphere, Cylinder, Capsule, Plane, Quad, Hexagon }

/// <summary>
/// Built-in meshes, sized like Unity's: a 1-unit cube, 1-unit-diameter sphere, 2-unit-tall cylinder and
/// capsule, a 10×10 plane facing up, a 1×1 quad facing +Z, and a 1-unit-tall hexagonal block. Generated once and shared.
/// </summary>
public static class Primitives
{
    static readonly Dictionary<PrimitiveShape, Mesh> Cache = [];
    static readonly Lock Gate = new();

    public static Mesh Get(PrimitiveShape shape)
    {
        lock (Gate)
        {
            if (!Cache.TryGetValue(shape, out var mesh))
            {
                mesh = shape switch
                {
                    PrimitiveShape.Cube => Cube(),
                    PrimitiveShape.Sphere => Sphere(),
                    PrimitiveShape.Cylinder => Cylinder(),
                    PrimitiveShape.Capsule => Capsule(),
                    PrimitiveShape.Plane => Plane(),
                    PrimitiveShape.Quad => Quad(),
                    PrimitiveShape.Hexagon => Hexagon(),
                    _ => throw new ArgumentOutOfRangeException(nameof(shape)),
                };
                Cache[shape] = mesh;
            }
            return mesh;
        }
    }

    sealed class Builder
    {
        public readonly List<Vector3> Positions = [];
        public readonly List<Vector3> Normals = [];
        public readonly List<uint> Indices = [];
        public readonly List<Vector2> UVs = [];

        /// <summary>A vertex with its texture coordinate (0,0 is a texture's top-left).</summary>
        public uint Vertex(Vector3 position, Vector3 normal, Vector2 uv = default)
        {
            Positions.Add(position);
            Normals.Add(Vector3.Normalize(normal));
            UVs.Add(uv);
            return (uint)(Positions.Count - 1);
        }

        public void Triangle(uint a, uint b, uint c) => Indices.AddRange([a, b, c]);

        public Mesh Build(string name) => new(name, [.. Positions], [.. Normals], [.. Indices], [.. UVs]);
    }

    static Mesh Cube()
    {
        var b = new Builder();
        // Each face: normal n with in-plane axes u, v where u × v = n, so (−u−v, +u−v, +u+v, −u+v) is counter-clockwise.
        (Vector3 N, Vector3 U, Vector3 V)[] faces =
        [
            (Vector3.UnitX, -Vector3.UnitZ, Vector3.UnitY), (-Vector3.UnitX, Vector3.UnitZ, Vector3.UnitY),
            (Vector3.UnitY, Vector3.UnitX, -Vector3.UnitZ), (-Vector3.UnitY, Vector3.UnitX, Vector3.UnitZ),
            (Vector3.UnitZ, Vector3.UnitX, Vector3.UnitY), (-Vector3.UnitZ, -Vector3.UnitX, Vector3.UnitY),
        ];
        foreach (var (n, u, v) in faces)
        {
            var center = n * 0.5f;
            // The whole texture on each face, upright.
            var i0 = b.Vertex(center - u * 0.5f - v * 0.5f, n, new Vector2(0, 1));
            var i1 = b.Vertex(center + u * 0.5f - v * 0.5f, n, new Vector2(1, 1));
            var i2 = b.Vertex(center + u * 0.5f + v * 0.5f, n, new Vector2(1, 0));
            var i3 = b.Vertex(center - u * 0.5f + v * 0.5f, n, new Vector2(0, 0));
            b.Triangle(i0, i1, i2);
            b.Triangle(i0, i2, i3);
        }
        return b.Build("Cube");
    }

    /// <summary>
    /// Rings from top to bottom, each a circle of <paramref name="slices"/>+1 vertices. Ring r's points are
    /// (radius·cosθ, y, radius·sinθ), with normals given. Neighbouring rings are joined with outward-facing quads.
    /// </summary>
    static void Rings(Builder b, IReadOnlyList<(float Y, float Radius, Func<float, Vector3> Normal)> rings, int slices)
    {
        var first = (uint)b.Positions.Count;
        for (var r = 0; r < rings.Count; r++)
        {
            var (y, radius, normal) = rings[r];
            for (var j = 0; j <= slices; j++)
            {
                // Wrapped around (u) from top to bottom (v).
                var theta = MathF.Tau * j / slices;
                b.Vertex(new Vector3(radius * MathF.Cos(theta), y, radius * MathF.Sin(theta)), normal(theta), new Vector2(1 - j / (float)slices, r / (float)(rings.Count - 1)));
            }
        }

        var stride = (uint)(slices + 1);
        for (var r = 0; r < rings.Count - 1; r++)
        {
            for (var j = 0; j < slices; j++)
            {
                var a = first + (uint)r * stride + (uint)j;
                var below = a + stride;
                if (rings[r].Radius > 0) b.Triangle(a, a + 1, below);           // skip the degenerate triangles at poles
                if (rings[r + 1].Radius > 0) b.Triangle(a + 1, below + 1, below);
            }
        }
    }

    static Mesh Sphere(int slices = 32, int stacks = 16)
    {
        var b = new Builder();
        var rings = new List<(float, float, Func<float, Vector3>)>();
        for (var i = 0; i <= stacks; i++)
        {
            var phi = MathF.PI * i / stacks; // 0 at the top
            float s = MathF.Sin(phi), c = MathF.Cos(phi);
            rings.Add((0.5f * c, 0.5f * s, theta => new Vector3(s * MathF.Cos(theta), c, s * MathF.Sin(theta))));
        }
        Rings(b, rings, slices);
        return b.Build("Sphere");
    }

    static Mesh Capsule(int slices = 32, int stacks = 16)
    {
        // A sphere split at the equator, the halves pushed 0.5 apart; the duplicated equator ring forms the side.
        var b = new Builder();
        var rings = new List<(float, float, Func<float, Vector3>)>();
        for (var i = 0; i <= stacks; i++)
        {
            var phi = MathF.PI * i / stacks;
            float s = MathF.Sin(phi), c = MathF.Cos(phi);
            Func<float, Vector3> normal = theta => new Vector3(s * MathF.Cos(theta), c, s * MathF.Sin(theta));
            if (i <= stacks / 2) rings.Add((0.5f * c + 0.5f, 0.5f * s, normal));
            if (i >= stacks / 2) rings.Add((0.5f * c - 0.5f, 0.5f * s, normal));
        }
        Rings(b, rings, slices);
        return b.Build("Capsule");
    }

    static Mesh Cylinder(int slices = 32)
    {
        var b = new Builder();
        Func<float, Vector3> side = theta => new Vector3(MathF.Cos(theta), 0, MathF.Sin(theta));
        Rings(b, [(1f, 0.5f, side), (-1f, 0.5f, side)], slices);
        Cap(b, 1f, Vector3.UnitY, slices);
        Cap(b, -1f, -Vector3.UnitY, slices);
        return b.Build("Cylinder");
    }

    /// <summary>
    /// A hexagonal block, 1 unit tall and 1 unit across its flat sides, with a corner pointing along ±Z: hexagons made of it fit side by
    /// side at a spacing of 1 (turn it 30° for flat-topped hexagon grids).
    /// </summary>
    static Mesh Hexagon()
    {
        var b = new Builder();
        var radius = 1f / MathF.Sqrt(3); // corner to centre, so flat sides are 1 apart
        Vector3 Corner(int k, float y)
        {
            var angle = float.DegreesToRadians(30 + 60 * k);
            return new Vector3(radius * MathF.Cos(angle), y, radius * MathF.Sin(angle));
        }
        void Face(uint a, uint c, uint d, Vector3 normal)
        {
            // Wound counter-clockwise seen from the way it faces.
            var cross = Vector3.Cross(b.Positions[(int)c] - b.Positions[(int)a], b.Positions[(int)d] - b.Positions[(int)a]);
            if (Vector3.Dot(cross, normal) >= 0) b.Triangle(a, c, d); else b.Triangle(a, d, c);
        }
        for (var k = 0; k < 6; k++)
        {
            var (p0, p1) = (Corner(k, 0.5f), Corner(k + 1, 0.5f));
            var normal = Vector3.Normalize(new Vector3(p0.X + p1.X, 0, p0.Z + p1.Z));
            var (q0, q1) = (Corner(k, -0.5f), Corner(k + 1, -0.5f));
            var (a, c, d, e) = (b.Vertex(p0, normal, new Vector2(0, 0)), b.Vertex(p1, normal, new Vector2(1, 0)), b.Vertex(q1, normal, new Vector2(1, 1)), b.Vertex(q0, normal, new Vector2(0, 1)));
            Face(a, c, d, normal);
            Face(a, d, e, normal);
        }
        foreach (var (y, normal) in new[] { (0.5f, Vector3.UnitY), (-0.5f, -Vector3.UnitY) })
        {
            var centre = b.Vertex(new Vector3(0, y, 0), normal, new Vector2(0.5f));
            var ring = Enumerable.Range(0, 6).Select(k => b.Vertex(Corner(k, y), normal, new Vector2(0.5f + 0.5f * MathF.Cos(float.DegreesToRadians(30 + 60 * k)), 0.5f + 0.5f * MathF.Sin(float.DegreesToRadians(30 + 60 * k))))).ToArray();
            for (var k = 0; k < 6; k++) Face(centre, ring[k], ring[(k + 1) % 6], normal);
        }
        return b.Build("Hexagon");
    }

    static void Cap(Builder b, float y, Vector3 normal, int slices)
    {
        var center = b.Vertex(new Vector3(0, y, 0), normal, new Vector2(0.5f));
        var first = (uint)b.Positions.Count;
        for (var j = 0; j <= slices; j++)
        {
            var theta = MathF.Tau * j / slices;
            b.Vertex(new Vector3(0.5f * MathF.Cos(theta), y, 0.5f * MathF.Sin(theta)), normal, new Vector2(0.5f + 0.5f * MathF.Cos(theta), 0.5f + 0.5f * MathF.Sin(theta)));
        }
        for (var j = 0u; j < slices; j++)
        {
            if (normal.Y > 0) b.Triangle(center, first + j + 1, first + j);
            else b.Triangle(center, first + j, first + j + 1);
        }
    }

    static Mesh Plane(int divisions = 10, float size = 10)
    {
        var b = new Builder();
        for (var i = 0; i <= divisions; i++)
            for (var j = 0; j <= divisions; j++)
                b.Vertex(new Vector3(size * (j / (float)divisions - 0.5f), 0, size * (i / (float)divisions - 0.5f)), Vector3.UnitY, new Vector2(j / (float)divisions, i / (float)divisions));

        var stride = (uint)(divisions + 1);
        for (var i = 0u; i < divisions; i++)
        {
            for (var j = 0u; j < divisions; j++)
            {
                var a = i * stride + j;
                var below = a + stride;
                b.Triangle(a, below, a + 1);
                b.Triangle(a + 1, below, below + 1);
            }
        }
        return b.Build("Plane");
    }

    static Mesh Quad()
    {
        var b = new Builder();
        var n = Vector3.UnitZ;
        var i0 = b.Vertex(new Vector3(-0.5f, -0.5f, 0), n, new Vector2(0, 1));
        var i1 = b.Vertex(new Vector3(0.5f, -0.5f, 0), n, new Vector2(1, 1));
        var i2 = b.Vertex(new Vector3(0.5f, 0.5f, 0), n, new Vector2(1, 0));
        var i3 = b.Vertex(new Vector3(-0.5f, 0.5f, 0), n, new Vector2(0, 0));
        b.Triangle(i0, i1, i2);
        b.Triangle(i0, i2, i3);
        return b.Build("Quad");
    }
}
