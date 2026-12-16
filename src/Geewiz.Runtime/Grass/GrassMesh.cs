using System.Numerics;

namespace Geewiz;

/// <summary>
/// The meshes grass is drawn with: a clump of blades, each a strip that tapers to a point and curves over, in three levels of detail (a full clump, a thinner one, and a couple
/// of crossed blades for far away). The mesh's own height is the grass's height, so every copy is only scaled evenly (a little taller or shorter).
/// <para>
/// Texture coordinates: U runs across the blade (0 left edge, 1 right). V is <c>blade + 0.01 + 0.97 * t</c>: the whole part is which blade of the clump this is (so the shader can
/// give each blade its own colour and sway), <c>t</c> runs from 0 at the foot to 1 at the tip. Decode it with <see cref="Blade"/> and <see cref="Along"/>.
/// </para>
/// </summary>
public static class GrassMesh
{
    /// <summary>How many levels of detail <see cref="Clumps"/> makes.</summary>
    public const int LodCount = 3;

    /// <summary>The whole part of V: which blade of its clump a vertex is on.</summary>
    public static int Blade(float v) => (int)MathF.Floor(v);

    /// <summary>The fractional part of V as 0 at the foot to 1 at the tip.</summary>
    public static float Along(float v) => Math.Clamp((v - MathF.Floor(v) - 0.01f) / 0.97f, 0, 1);

    /// <summary>
    /// The three meshes: <paramref name="blades"/> blades each in four segments, then about half the blades in two segments, then two blades in one. Every blade is
    /// <paramref name="height"/> metres tall and <paramref name="width"/> wide at the foot, rooted within <paramref name="radius"/> of the clump's middle.
    /// </summary>
    public static Mesh[] Clumps(int blades, float height, float width, float radius, int seed = 1, float farWidth = 1)
    {
        blades = Math.Clamp(blades, 2, 16);
        return
        [
            Clump("Grass clump", blades, 4, height, width, radius, seed),
            Clump("Grass clump (mid)", Math.Max(2, (blades + 1) / 2), 2, height, width * 1.4f, radius, seed),
            Clump("Grass clump (far)", 2, 1, height, width * 2.4f * Math.Clamp(farWidth, 0.5f, 4f), radius * 0.5f, seed),
        ];
    }

    /// <summary>Triangles in a clump of <paramref name="blades"/> blades of <paramref name="segments"/> segments: a blade ends in a point (one triangle) when it has more than one.</summary>
    public static int Triangles(int blades, int segments) => blades * (segments == 1 ? 2 : 2 * segments - 1);

    static Mesh Clump(string name, int blades, int segments, float height, float width, float radius, int seed)
    {
        var builder = new MeshBuilder();
        var random = new RandomStream((ulong)(uint)seed);
        for (var b = 0; b < blades; b++)
        {
            // Roots spread over the clump (the first blade is in the middle), each turned its own way and leaning outwards a little.
            var yaw = MathF.Tau * (b + random.Range(-0.2f, 0.2f)) / blades;
            var root = b == 0 ? Vector2.Zero : random.InsideCircle() * radius;
            var side = new Vector3(MathF.Cos(yaw), 0, MathF.Sin(yaw));
            var forward = new Vector3(-side.Z, 0, side.X);
            // Blades of one clump are not of a length: a few short ones at its foot, most near full height, each bending its own amount and broader or finer than the next.
            var bladeHeight = height * (random.Value() < 0.28f ? random.Range(0.35f, 0.65f) : random.Range(0.75f, 1.12f));
            var curve = bladeHeight * random.Range(0.14f, 0.89f);        // how far the tip leans from the foot
            var wide = width * random.Range(0.7f, 1.3f);
            var outward = new Vector3(root.X, 0, root.Y);
            var lean = outward.LengthSquared() > 1e-6f ? Vector3.Normalize(outward) * 0.35f + forward * 0.65f : forward;
            lean += new Vector3(random.Range(-0.6f, 0.6f), 0, random.Range(-0.6f, 0.6f));
            lean = Vector3.Normalize(lean);
            var soft = Vector3.Normalize(Vector3.UnitY * 0.75f + lean * 0.35f + new Vector3(root.X, 0, root.Y) * 0.6f);
            // Quadratic control point, with the outer blades bowing away from the tuft.
            var bend = curve / Math.Max(.001f,bladeHeight);
            var control = Vector3.UnitY * (bladeHeight*.64f) + lean * (curve*.06f);
            var end = Vector3.UnitY * (bladeHeight*(1-.59f*bend*bend)) + lean*curve;
            var twist = random.Range(-.81f,.81f);
            var pointed = segments > 1;

            int Vertex(int i, float edge)   // edge: -1 left, 0 the middle (the tip), +1 right
            {
                var t = (float)i / segments;
                var half = wide * 0.5f * (1 - (pointed ? 0.85f : 0.8f) * MathF.Pow(t, 1.5f));
                var centre = outward + 2*t*(1-t)*control + t*t*end;
                var tangent = Vector3.Normalize((1-2*t)*control + t*end);
                var across = Vector3.Transform(side,Quaternion.CreateFromAxisAngle(tangent,twist*t));
                var normal = Vector3.Normalize(soft + across*(.34f*edge) - lean*(.36f*tangent.Y));
                var v = b + 0.01f + 0.97f * t;
                return builder.AddVertex(centre + across * (half * edge), normal, new Vector2(0.5f + 0.5f * edge, v));
            }

            var rows = new (int Left, int Right)[segments + 1];
            for (var i = 0; i <= segments; i++)
            {
                if (pointed && i == segments) { rows[i] = (Vertex(i, 0), -1); break; }
                rows[i] = (Vertex(i, -1), Vertex(i, 1));
            }
            for (var i = 0; i < segments; i++)
            {
                if (pointed && i == segments - 1) { builder.AddTriangle(rows[i].Left, rows[i].Right, rows[i + 1].Left); continue; }
                builder.AddTriangle(rows[i].Left, rows[i].Right, rows[i + 1].Right);
                builder.AddTriangle(rows[i].Left, rows[i + 1].Right, rows[i + 1].Left);
            }
        }
        return builder.ToMesh(name);
    }

    // ---------------------------------------------------------------- flowers

    /// <summary>The three parts of a flower, the whole part of V: the stem, the petals and the middle. The rest of V is how far along the part (see <see cref="Along"/>).</summary>
    public const int Stem = 0, Petals = 1, Middle = 2;

    /// <summary>
    /// The three meshes of a flower: <paramref name="height"/> metres of stem curving over a little, and a head <paramref name="size"/> metres across (its radius) with petals round a
    /// middle, turned up and out. Texture coordinates as for blades: U across (or round the petal), V is the part (<see cref="Stem"/>, <see cref="Petals"/>, <see cref="Middle"/>)
    /// plus <c>0.01 + 0.97 * t</c> (t: up the stem; out from the middle along a petal; out from the centre of the middle).
    /// </summary>
    public static Mesh[] Flowers(float height, float size, int seed = 1) =>
    [
        Flower("Flower", height, size, seed, stemSegments: 3, petals: 6, kites: true, middleSides: 6),
        Flower("Flower (mid)", height, size * 1.1f, seed, stemSegments: 1, petals: 5, kites: false, middleSides: 4),
        Flower("Flower (far)", height, size * 1.6f, seed, stemSegments: 1, petals: 4, kites: false, middleSides: 0),
    ];

    /// <summary>Triangles in a flower made with these settings (see <see cref="Flowers"/>: 24, 11 and 6).</summary>
    public static int FlowerTriangles(int stemSegments, int petals, bool kites, int middleSides) => stemSegments * 2 + petals * (kites ? 2 : 1) + middleSides;

    static Mesh Flower(string name, float height, float size, int seed, int stemSegments, int petals, bool kites, int middleSides)
    {
        var builder = new MeshBuilder();
        var random = new RandomStream((ulong)(uint)seed * 7919 + 13);
        // The stem leans a little and curves over towards the head, which looks out the same way.
        var yaw = random.Range(0, MathF.Tau);
        var lean = new Vector3(MathF.Cos(yaw), 0, MathF.Sin(yaw));
        var side = new Vector3(-lean.Z, 0, lean.X);
        var curve = height * 0.22f;
        Vector3 StemAt(float t) => new(lean.X * curve * t * t, height * (t - 0.08f * t * t), lean.Z * curve * t * t);
        var stemWidth = MathF.Min(size * 0.28f, 0.02f);
        var stemNormal = Vector3.Normalize(Vector3.UnitY * 0.6f + lean * 0.5f);
        var rows = new (int Left, int Right)[stemSegments + 1];
        for (var i = 0; i <= stemSegments; i++)
        {
            var t = (float)i / stemSegments;
            var half = stemWidth * 0.5f * (1 - 0.35f * t);
            var v = Stem + 0.01f + 0.97f * t;
            rows[i] = (builder.AddVertex(StemAt(t) - side * half, Vector3.Normalize(stemNormal - side * 0.4f), new Vector2(0, v)),
                       builder.AddVertex(StemAt(t) + side * half, Vector3.Normalize(stemNormal + side * 0.4f), new Vector2(1, v)));
        }
        for (var i = 0; i < stemSegments; i++)
        {
            builder.AddTriangle(rows[i].Left, rows[i].Right, rows[i + 1].Right);
            builder.AddTriangle(rows[i].Left, rows[i + 1].Right, rows[i + 1].Left);
        }

        // The head: a disc facing up and out, at the top of the stem.
        var top = StemAt(1);
        var face = Vector3.Normalize(Vector3.UnitY * 0.8f + lean * 0.55f);
        var e1 = Vector3.Normalize(Vector3.Cross(face, side));
        var e2 = Vector3.Normalize(Vector3.Cross(face, e1));
        Vector3 Point(float angle, float radius, float lift) => top + (e1 * MathF.Cos(angle) + e2 * MathF.Sin(angle)) * (size * radius) + face * (size * lift);
        Vector3 Outward(float angle) => e1 * MathF.Cos(angle) + e2 * MathF.Sin(angle);
        int Petal(Vector3 position, float angle, float radial, float across, float cup) =>
            builder.AddVertex(position, Vector3.Normalize(face * 0.85f + Outward(angle) * cup), new Vector2(across, Petals + 0.01f + 0.97f * radial));
        var step = MathF.Tau / petals;
        var first = random.Range(0, step);
        for (var k = 0; k < petals; k++)
        {
            var angle = first + k * step;
            var half = step * 0.5f;                      // (wide enough that neighbours overlap a little)
            if (kites)
            {
                var inner = Petal(Point(angle, 0.14f, 0.02f), angle, 0.1f, 0.5f, 0.1f);
                var left = Petal(Point(angle - half, 0.7f, 0.1f), angle, 0.55f, 0f, 0.25f);
                var right = Petal(Point(angle + half, 0.7f, 0.1f), angle, 0.55f, 1f, 0.25f);
                var tip = Petal(Point(angle, 1f, 0.2f), angle, 1f, 0.5f, 0.45f);
                builder.AddTriangle(inner, right, tip);
                builder.AddTriangle(inner, tip, left);
            }
            else
            {
                // A petal in one triangle: wide near the middle, to a point.
                var left = Petal(Point(angle - half * 1.15f, 0.5f, 0.06f), angle, 0.45f, 0f, 0.2f);
                var right = Petal(Point(angle + half * 1.15f, 0.5f, 0.06f), angle, 0.45f, 1f, 0.2f);
                var tip = Petal(Point(angle, 1f, 0.16f), angle, 1f, 0.5f, 0.4f);
                builder.AddTriangle(left, right, tip);
            }
        }
        if (middleSides > 0)
        {
            // The middle: a shallow cone of its own colour, a little proud of the petals.
            var centre = builder.AddVertex(Point(0, 0, 0.24f), face, new Vector2(0.5f, Middle + 0.01f));
            var ring = new int[middleSides];
            for (var k = 0; k < middleSides; k++)
            {
                var angle = MathF.Tau * k / middleSides;
                ring[k] = builder.AddVertex(Point(angle, 0.24f, 0.08f), Vector3.Normalize(face + Outward(angle) * 0.5f), new Vector2(k / (float)middleSides, Middle + 0.01f + 0.97f));
            }
            for (var k = 0; k < middleSides; k++) builder.AddTriangle(centre, ring[k], ring[(k + 1) % middleSides]);
        }
        return builder.ToMesh(name);
    }
}
