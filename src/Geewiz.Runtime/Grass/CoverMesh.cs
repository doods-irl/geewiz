using System.Numerics;

namespace Geewiz;

/// <summary>
/// The meshes ground cover is drawn with, in three levels of detail each: a fern (fronds arching out from one place, each a card cut out of the fern picture) and fallen leaves
/// (flat cards lying on the ground). Texture coordinates as for blades and leaf cards: U across the card, V is the card's number plus <c>0.01 + 0.97</c> of how far along it is
/// (see <see cref="GrassMesh.Blade"/> and <see cref="GrassMesh.Along"/>).
/// </summary>
public static class CoverMesh
{
    /// <summary>A fern <paramref name="size"/> metres across: seven fronds (with a bend in each) up close, five, then three.</summary>
    public static Mesh[] Ferns(float size, int seed = 1) =>
    [
        Fern("Fern", size, seed, fronds: 7, segments: 2),
        Fern("Fern (mid)", size, seed, fronds: 5, segments: 1),
        Fern("Fern (far)", size * 1.1f, seed, fronds: 3, segments: 1),
    ];

    public static Mesh[] Tussocks(float size)
    {
        Mesh Fans(int count,int rows)
        {
            var builder=new MeshBuilder();
            for(int k=0;k<count;k++)
            {
                float a=k*MathF.PI/count;
                Vector3 side=new(MathF.Cos(a),0,MathF.Sin(a)), lean=new(-side.Z,0,side.X);
                var last=(0,0);
                for(int i=0;i<=rows;i++)
                {
                    float t=(float)i/rows;
                    var centre=size*(Vector3.UnitY*(t*.48f-.044f)+lean*(.18f*t*t));
                    var normal=Vector3.Normalize(Vector3.UnitY+lean*.42f);
                    int Edge(float u) => builder.AddVertex(centre+side*(size*(u-.5f)),normal,new(u,k+.01f+.97f*t));
                    var pair=(Edge(0),Edge(1));
                    if (i>0)
                    {
                        builder.AddTriangle(last.Item1,last.Item2,pair.Item2);
                        builder.AddTriangle(last.Item1,pair.Item2,pair.Item1);
                    }
                    last=pair;
                }
            }
            return builder.ToMesh("Tussocks");
        }
        return [Fans(3,2),Fans(2,1),Fans(1,1)];
    }

    /// <summary>Fallen leaves on a patch <paramref name="size"/> metres square: two cards laid over each other up close, then one.</summary>
    public static Mesh[] Litter(float size, int seed = 1) =>
    [
        FlatCards("Litter", size, seed, cards: 2),
        FlatCards("Litter (mid)", size, seed, cards: 1),
        FlatCards("Litter (far)", size * 1.1f, seed, cards: 1),
    ];

    /// <summary>Triangles in a fern made with these settings (see <see cref="Ferns"/>: 28, 10 and 6).</summary>
    public static int FernTriangles(int fronds, int segments) => fronds * segments * 2;

    static Mesh Fern(string name, float size, int seed, int fronds, int segments)
    {
        var builder = new MeshBuilder();
        var random = new RandomStream((ulong)(uint)seed * 31 + 5);
        for (var f = 0; f < fronds; f++)
        {
            var azimuth = MathF.Tau * (f + random.Range(-0.25f, 0.25f)) / fronds;
            var outward = new Vector3(MathF.Cos(azimuth), 0, MathF.Sin(azimuth));
            var side = new Vector3(-outward.Z, 0, outward.X);
            var length = size * random.Range(0.5f, 0.62f);
            var width = length * random.Range(0.55f, 0.7f);
            var rise = random.Range(0.45f, 0.8f);                                     // how steeply it leaves the ground
            Vector3 At(float t) => outward * (length * (0.12f + 0.88f * t) * 0.85f) + Vector3.UnitY * (length * (rise * t - rise * 0.85f * t * t) + 0.01f);
            var rows = new (int Left, int Right)[segments + 1];
            for (var i = 0; i <= segments; i++)
            {
                var t = (float)i / segments;
                var centre = At(t);
                var normal = Vector3.Normalize(Vector3.UnitY * 0.8f + outward * 0.35f);
                var v = f + 0.01f + 0.97f * t;
                rows[i] = (builder.AddVertex(centre - side * (width * 0.5f), normal, new Vector2(0, v)), builder.AddVertex(centre + side * (width * 0.5f), normal, new Vector2(1, v)));
            }
            for (var i = 0; i < segments; i++)
            {
                builder.AddTriangle(rows[i].Left, rows[i].Right, rows[i + 1].Right);
                builder.AddTriangle(rows[i].Left, rows[i + 1].Right, rows[i + 1].Left);
            }
        }
        return builder.ToMesh(name);
    }

    static Mesh FlatCards(string name, float size, int seed, int cards)
    {
        var builder = new MeshBuilder();
        var random = new RandomStream((ulong)(uint)seed * 17 + 3);
        for (var c = 0; c < cards; c++)
        {
            var turn = random.Range(0, MathF.Tau);
            var (cos, sin) = (MathF.Cos(turn), MathF.Sin(turn));
            var half = size * 0.5f * (1 - 0.18f * c);
            var y = 0.012f + 0.012f * c;                                              // each card a little above the one beneath
            int Corner(float x, float z, float u, float t) =>
                builder.AddVertex(new Vector3(x * cos - z * sin, y, x * sin + z * cos), Vector3.UnitY, new Vector2(u, c + 0.01f + 0.97f * t));
            var (a, b, d, e) = (Corner(-half, -half, 0, 0), Corner(half, -half, 1, 0), Corner(half, half, 1, 1), Corner(-half, half, 0, 1));
            builder.AddTriangle(a, b, d);
            builder.AddTriangle(a, d, e);
        }
        return builder.ToMesh(name);
    }

    // ---------------------------------------------------------------- low weeds

    /// <summary>Clover and low weeds: flat cards (two laid over each other up close, then one) cut out of a picture of three-lobed leaves.</summary>
    public static Mesh[] Clover(float size, int seed = 1) =>
    [
        FlatCards("Clover", size, seed, cards: 2),
        FlatCards("Clover (mid)", size, seed, cards: 1),
        FlatCards("Clover (far)", size * 1.1f, seed, cards: 1),
    ];

    // ---------------------------------------------------------------- solid things

    /// <summary>Mushrooms: a little group of three (stem, cap, gills underneath; V's whole part is 0, 1 and 2), the biggest about <paramref name="size"/> × 10 cm high. Up close 9 sides to the caps, then 6, then 4.</summary>
    public static Mesh[] Mushrooms(float size, int seed = 1) =>
    [
        MushroomGroup("Mushrooms", size, seed, sides: 9, rings: 3),
        MushroomGroup("Mushrooms (mid)", size, seed, sides: 6, rings: 2),
        MushroomGroup("Mushrooms (far)", size * 1.2f, seed, sides: 4, rings: 1),
    ];

    /// <summary>Pebbles: five stones of quite different sizes and proportions, rough in outline, half buried; the biggest about <paramref name="size"/> × 14 cm across.</summary>
    public static Mesh[] Pebbles(float size, int seed = 1) =>
    [
        PebbleGroup("Pebbles", size, seed, sides: 8, rings: 4, stones: 5),
        PebbleGroup("Pebbles (mid)", size, seed, sides: 6, rings: 3, stones: 4),
        PebbleGroup("Pebbles (far)", size, seed, sides: 5, rings: 2, stones: 3),
    ];

    /// <summary>A fallen branch about <paramref name="size"/> metres long, bent, with twigs: round in section, thinning to its end.</summary>
    public static Mesh[] Branches(float size, int seed = 1) =>
    [
        Branch("Branch", size, seed, steps: 6, sides: 6, twigs: 2),
        Branch("Branch (mid)", size, seed, steps: 3, sides: 4, twigs: 1),
        Branch("Branch (far)", size, seed, steps: 2, sides: 3, twigs: 0),
    ];

    /// <summary>Cattails <paramref name="height"/> metres tall: a sheaf of long blades (V's whole part 0) with brown heads on stalks standing out of it (part 1).</summary>
    public static Mesh[] Cattails(float height, int seed = 1) =>
    [
        Sheaf("Cattails", height, seed, blades: 13, rows: 4, heads: 2, wide: .010f, spread: .16f, lean: .2f),
        Sheaf("Cattails (mid)", height, seed, blades: 8, rows: 2, heads: 1, wide: .016f, spread: .16f, lean: .2f),
        Sheaf("Cattails (far)", height, seed, blades: 5, rows: 2, heads: 0, wide: .034f, spread: .16f, lean: .2f),
    ];

    /// <summary>Rushes <paramref name="height"/> metres tall: a dense tuft of thin round stems, nearly upright in the middle.</summary>
    public static Mesh[] Rushes(float height, int seed = 1) =>
    [
        Sheaf("Rushes", height, seed, blades: 22, rows: 2, heads: 0, wide: .0085f, spread: .13f, lean: .42f),
        Sheaf("Rushes (mid)", height, seed, blades: 11, rows: 1, heads: 0, wide: .016f, spread: .13f, lean: .42f),
        Sheaf("Rushes (far)", height, seed, blades: 5, rows: 1, heads: 0, wide: .036f, spread: .13f, lean: .42f),
    ];

    /// <summary>Water lilies: round notched leaves (part 0) lying on the water over a patch about <paramref name="size"/> metres across, and a flower among them (part 1).</summary>
    public static Mesh[] Lilies(float size, int seed = 1) => [Pads("Lilies", size, seed, 9, 12, true), Pads("Lilies (mid)", size, seed, 8, 7, true), Pads("Lilies (far)", size, seed, 6, 5, false)];

    static Mesh Sheaf(string name, float height, int seed, int blades, int rows, int heads, float wide, float spread, float lean)
    {
        var builder = new MeshBuilder();
        var random = new RandomStream((ulong)(uint)seed * 43 + 19);
        for (var b = 0; b < blades + heads; b++)
        {
            var head = b >= blades;
            var angle = b * 2.39996f + random.Range(-.3f, .3f);
            var outward = new Vector3(MathF.Cos(angle), 0, MathF.Sin(angle));
            var foot = outward * (spread * MathF.Sqrt((b % blades + .5f) / blades) * (head ? .5f : 1));
            // The outer ones lean, and bend further over towards their tips.
            var (tall, over) = head ? (height * random.Range(.82f, .98f), lean * .18f) : (height * random.Range(.62f, 1f), lean * random.Range(.25f, 1f) * (.35f + foot.Length() / spread));
            var facing = angle + random.Range(-1.2f, 1.2f);
            var side = new Vector3(-MathF.Sin(facing), 0, MathF.Cos(facing));
            Vector3 At(float t) => foot + outward * (tall * over * t * t) + Vector3.UnitY * (tall * (t - .12f * over * t * t) - .04f);
            var count = head ? Math.Max(1, rows / 2) : rows;
            var last = (0, 0);
            for (var i = 0; i <= count; i++)
            {
                var t = i / (float)count;
                var half = (head ? wide * .35f : wide * (1 - .85f * t * t)) * MathF.Max(height, .6f) * .5f * (head ? 1 : random.Range(.9f, 1.1f));
                var normal = Vector3.Normalize(Vector3.UnitY * .7f + outward * .6f);
                var v = .01f + .97f * t;
                var pair = (builder.AddVertex(At(t) - side * half, normal, new(0, v)), builder.AddVertex(At(t) + side * half, normal, new(1, v)));
                if (i > 0) { builder.AddTriangle(last.Item1, last.Item2, pair.Item2); builder.AddTriangle(last.Item1, pair.Item2, pair.Item1); }
                last = pair;
            }
            if (!head) continue;
            var (top, length, thick) = (At(.93f), height * .075f, height * .0052f);
            Lathe(builder, [(0, top.Y - length), (thick, top.Y - length * .93f), (thick, top.Y - length * .07f), (0, top.Y)], rows > 2 ? 6 : 3, 1, top.X, top.Z);
        }
        return builder.ToMesh(name);
    }

    static Mesh Pads(string name, float size, int seed, int pads, int sides, bool flower)
    {
        var builder = new MeshBuilder();
        var random = new RandomStream((ulong)(uint)seed * 61 + 7);
        for (var p = 0; p < pads; p++)
        {
            var (turn, away) = (p * 2.39996f + random.Range(-.3f, .3f), size * .5f * MathF.Sqrt((p + .3f) / 9));
            var (ox, oz, radius) = (MathF.Cos(turn) * away, MathF.Sin(turn) * away, size * random.Range(.08f, .135f));
            var (open, y) = (random.Range(0, MathF.Tau), .012f + .004f * (p % 3));
            var middle = builder.AddVertex(new Vector3(ox, y, oz), Vector3.UnitY, new Vector2(.5f, .02f));
            var before = -1;
            // All the way round but for the notch; the rim a little up.
            for (var i = 0; i <= sides; i++)
            {
                var (sin, cos) = MathF.SinCos(open + .2f + (MathF.Tau - .4f) * i / sides);
                var rim = builder.AddVertex(new Vector3(ox + cos * radius, y + .006f, oz + sin * radius), Vector3.Normalize(new Vector3(-cos * .12f, 1, -sin * .12f)), new Vector2(i / (float)sides, .6f));
                if (before >= 0) builder.AddTriangle(middle, rim, before);
                before = rim;
            }
        }
        if (flower)
            for (var ring = 0; ring < 2; ring++)
                for (var k = 0; k < 7; k++)
                {
                    var (sin, cos) = MathF.SinCos((k + ring * .5f) * MathF.Tau / 7);
                    var (reach, up) = ring == 0 ? (.075f, .035f) : (.045f, .06f);
                    Vector3 outward = new(cos, 0, sin), side = new(-sin, 0, cos), at = new(size * .11f, .015f, size * .06f);
                    var normal = Vector3.Normalize(Vector3.UnitY + outward * -.4f);
                    builder.AddTriangle(builder.AddVertex(at, normal, new(.5f, 1.02f)), builder.AddVertex(at + outward * reach * .6f + side * .018f + Vector3.UnitY * up * .5f, normal, new(1, 1.5f)), builder.AddVertex(at + outward * reach + Vector3.UnitY * up, normal, new(.5f, 1.95f)));
                    builder.AddTriangle(builder.AddVertex(at, normal, new(.5f, 1.02f)), builder.AddVertex(at + outward * reach + Vector3.UnitY * up, normal, new(.5f, 1.95f)), builder.AddVertex(at + outward * reach * .6f - side * .018f + Vector3.UnitY * up * .5f, normal, new(0, 1.5f)));
                }
        return builder.ToMesh(name);
    }

    /// <summary>
    /// Turns a profile (radius and height pairs, in order up its outside) round the vertical axis at (<paramref name="ox"/>, <paramref name="oz"/>). Normals are the profile's own, so a dome
    /// is smooth. V is <paramref name="part"/> plus 0.01 + 0.97 of how far along the profile a ring is; U goes round. <paramref name="rough"/> scales a vertex's radius (for stones).
    /// </summary>
    static void Lathe(MeshBuilder builder, (float Radius, float Y)[] profile, int sides, int part, float ox, float oz, Func<int, int, float>? rough = null)
    {
        var rings = new int[profile.Length][];
        for (var i = 0; i < profile.Length; i++)
        {
            var (before, after) = (profile[Math.Max(i - 1, 0)], profile[Math.Min(i + 1, profile.Length - 1)]);
            var (dr, dy) = (after.Radius - before.Radius, after.Y - before.Y);
            var tangent = new Vector2(dy, -dr);
            tangent = tangent.LengthSquared() < 1e-12f ? Vector2.UnitY : Vector2.Normalize(tangent);
            rings[i] = new int[sides + 1];
            for (var j = 0; j <= sides; j++)
            {
                var angle = MathF.Tau * (j % sides) / sides;
                var (cos, sin) = (MathF.Cos(angle), MathF.Sin(angle));
                var radius = profile[i].Radius * (rough?.Invoke(i, j % sides) ?? 1);
                var normal = Vector3.Normalize(new Vector3(cos * tangent.X, tangent.Y, sin * tangent.X));
                var t = profile.Length > 1 ? i / (float)(profile.Length - 1) : 0;
                rings[i][j] = builder.AddVertex(new Vector3(ox + cos * radius, profile[i].Y, oz + sin * radius), normal, new Vector2(j / (float)sides, part + 0.01f + 0.97f * t));
            }
        }
        for (var i = 0; i + 1 < profile.Length; i++)
            for (var j = 0; j < sides; j++)
            {
                if (profile[i].Radius < 1e-6f) builder.AddTriangle(rings[i][j], rings[i + 1][j + 1], rings[i + 1][j]);
                else if (profile[i + 1].Radius < 1e-6f) builder.AddTriangle(rings[i][j], rings[i][j + 1], rings[i + 1][j]);
                else { builder.AddTriangle(rings[i][j], rings[i][j + 1], rings[i + 1][j + 1]); builder.AddTriangle(rings[i][j], rings[i + 1][j + 1], rings[i + 1][j]); }
            }
    }

    static Mesh MushroomGroup(string name, float size, int seed, int sides, int rings)
    {
        var builder = new MeshBuilder();
        var random = new RandomStream((ulong)(uint)seed * 53 + 11);
        float[] scales = [1f, 0.72f, 0.5f];
        for (var m = 0; m < scales.Length; m++)
        {
            var s = size * scales[m] * random.Range(0.9f, 1.1f);
            var (ox, oz) = (m == 0 ? 0f : random.Range(0.4f, 0.8f) * size * 0.12f * MathF.Cos(m * 2.4f + 1), m == 0 ? 0f : random.Range(0.4f, 0.8f) * size * 0.12f * MathF.Sin(m * 2.4f + 1));
            var height = 0.1f * s;
            var stemTop = height * 0.7f;
            var capRadius = 0.05f * s;
            // The stem, a little wider at the foot, in 6 sides.
            Lathe(builder, [(0.011f * s, 0), (0.0085f * s, stemTop * 0.5f), (0.0095f * s, stemTop)], Math.Min(sides, 6), 0, ox, oz);
            // The cap: a dome, widest at its rim, with the rim turned under a little.
            var cap = new List<(float, float)> { (capRadius * 0.92f, stemTop - height * 0.03f), (capRadius, stemTop + height * 0.02f) };
            for (var k = 1; k <= rings; k++)
            {
                var a = MathF.PI / 2 * k / rings;
                cap.Add((capRadius * MathF.Cos(a) * 0.98f, stemTop + height * 0.02f + height * 0.38f * MathF.Sin(a)));
            }
            cap[^1] = (0, cap[^1].Item2);
            Lathe(builder, [.. cap], sides, 1, ox, oz);
            // The gills under it, a ring of the cap's underside.
            if (rings > 1) Lathe(builder, [(0.0095f * s, stemTop - height * 0.01f), (capRadius * 0.93f, stemTop - height * 0.03f)], sides, 2, ox, oz);
        }
        return builder.ToMesh(name);
    }

    static Mesh PebbleGroup(string name, float size, int seed, int sides, int rings, int stones)
    {
        var builder = new MeshBuilder();
        var random = new RandomStream((ulong)(uint)seed * 71 + 5);
        float[] scales = [1f, 0.55f, 0.36f, 0.62f, 0.26f];
        for (var p = 0; p < stones; p++)
        {
            var s = size * scales[p] * random.Range(0.85f, 1.15f);
            var (width, height) = (0.07f * s, 0.045f * s * random.Range(0.7f, 1.2f));
            var angle = random.Range(0, MathF.Tau);
            var away = 0.1f * size * random.Range(0.75f, 2.3f);
            var (ox, oz) = p == 0 ? (0f, 0f) : (MathF.Cos(angle) * away, MathF.Sin(angle) * away);
            // Longer one way than the other, as river stones are.
            var (stretch, lie) = (random.Range(0.08f, 0.3f), random.Range(0, MathF.Tau));
            var jitter = new float[(rings + 1) * sides];
            for (var k = 0; k < jitter.Length; k++) jitter[k] = random.Range(0.78f, 1.18f);
            var profile = new (float, float)[rings + 1];
            for (var k = 0; k <= rings; k++)
            {
                var a = MathF.PI * 0.55f * k / rings;                        // from a little past the equator up to the top: the rest is under the ground (upwards, or its slopes would face in)
                profile[rings - k] = (width * MathF.Sin(a), height * (MathF.Cos(a) * 0.9f + 0.35f));
            }
            Lathe(builder, profile, sides, 0, ox, oz, (ring, side) => jitter[ring * sides + side] * (1 + stretch * MathF.Cos(2 * MathF.Tau * side / sides + lie)));
        }
        return builder.ToMesh(name);
    }

    static Mesh Branch(string name, float length, int seed, int steps, int sides, int twigs)
    {
        var builder = new MeshBuilder();
        var random = new RandomStream((ulong)(uint)seed * 97 + 29);
        var circle = Enumerable.Range(0, sides).Select(i => new Vector2(MathF.Cos(MathF.Tau * i / sides), MathF.Sin(MathF.Tau * i / sides))).ToArray();
        var heading = random.Range(0, MathF.Tau);
        Vector3[] Path(Vector3 start, float yaw, float reach, int count, float bend)
        {
            var points = new Vector3[count + 1];
            points[0] = start;
            var direction = yaw;
            for (var i = 1; i <= count; i++)
            {
                direction += random.Range(-bend, bend);
                var lift = 0.012f * MathF.Sin(i * 1.7f + yaw);
                points[i] = points[i - 1] + new Vector3(MathF.Cos(direction), 0, MathF.Sin(direction)) * (reach / count) + Vector3.UnitY * lift;
            }
            return points;
        }
        var main = Path(new Vector3(0, 0.03f * length, 0), heading, length, steps, 0.28f);
        // Thick at the break, thin at the end, and not much more than a finger.
        builder.Sweep(circle, PathFrames.Build(main), closedProfile: true, metresPerV: 1e6f, scale: t => (0.028f - 0.018f * t) * length);
        for (var k = 0; k < twigs; k++)
        {
            var at = main[Math.Clamp(2 + k * 2, 1, steps)];
            var twig = Path(at, heading + (k % 2 == 0 ? 0.9f : -0.8f) + random.Range(-0.2f, 0.2f), length * random.Range(0.25f, 0.38f), Math.Max(2, steps / 2), 0.35f);
            builder.Sweep(circle, PathFrames.Build(twig), closedProfile: true, metresPerV: 1e6f, scale: t => (0.011f - 0.007f * t) * length);
        }
        return builder.ToMesh(name);
    }
}
