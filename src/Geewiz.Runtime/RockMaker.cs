using System.Globalization;
using System.Numerics;
using System.Text;

namespace Geewiz;

/// <summary>What sort of stone <see cref="RockMaker"/> makes.</summary>
public enum RockKind
{
    /// <summary>Broken from a cliff: flat faces and worn edges.</summary>
    Boulder,
    /// <summary>Freshly broken: sharp and angular, as under a crag.</summary>
    Shard,
    /// <summary>Lying in beds: a flat stone, layered along its sides.</summary>
    Slab,
    /// <summary>Rolled by a river until it is round.</summary>
    Cobble,
    /// <summary>Bedrock coming through the ground: several masses together, bedded and cracked.</summary>
    Outcrop,
}

/// <summary>
/// Makes rocks, no two alike. The order is that of the open-source rock add-ons for Blender (masses, then flat cuts, then worn edges, then layers, cracks and grain); the method is this
/// engine's own: a rock is what is left of space behind a set of planes, seen from its middle, so a change of seed is a different rock and not the same lump with other dents.
/// </summary>
public static class RockMaker
{
    sealed record Look(int Masses, float Spread, int Cuts, float Nearest, float Edge, Vector3 Shape, float Lumps, float Grain, float Beds, float BedStep, float Cracks);

    static Look Of(RockKind kind) => kind switch
    {
        RockKind.Shard => new(1, 0, 11, .5f, 30, new(1, .85f, .8f), .05f, .02f, 0, 0, .02f),
        RockKind.Slab => new(2, .3f, 9, .66f, 22, new(1.15f, .38f, .9f), .05f, .02f, 9, .07f, .02f),
        RockKind.Cobble => new(1, 0, 14, .8f, 5, new(1.1f, .68f, .86f), .05f, .006f, 0, 0, 0),
        RockKind.Outcrop => new(4, .5f, 10, .52f, 20, new(1.25f, .8f, .95f), .08f, .025f, 5, .08f, .05f),
        _ => new(2, .24f, 13, .58f, 13, new(1.05f, .82f, .92f), .08f, .022f, 3, .022f, .022f),
    };

    /// <summary>A rock about a metre from its middle to its sides, standing on its foot a little below y = 0. <paramref name="detail"/> 3 is 1,280 triangles; each step more is four times that.</summary>
    public static Mesh Make(RockKind kind, int seed, int detail = 4)
    {
        var look = Of(kind);
        var random = new RandomStream((ulong)seed * 7919 + (ulong)kind * 131 + 17);
        var masses = new (Vector3 Normal, float Far)[look.Masses][];
        var tilt = Quaternion.CreateFromYawPitchRoll(random.Range(0, 6.28f), random.Range(-.3f, .3f), random.Range(-.3f, .3f));
        var stretch = look.Shape * new Vector3(random.Range(.85f, 1.2f), random.Range(.85f, 1.2f), random.Range(.85f, 1.2f));
        for (var m = 0; m < masses.Length; m++)
        {
            var size = m == 0 ? 1 : random.Range(.5f, .85f);
            var middle = m == 0 ? Vector3.Zero : new Vector3(random.Range(-1, 1), random.Range(-.35f, .35f), random.Range(-1, 1)) * look.Spread;
            var planes = new List<(Vector3, float)>();
            void Cut(Vector3 normal, float far)
            {
                // From the rock's own middle, which every mass must hold or a side of it would face inwards.
                planes.Add((normal, MathF.Max(.16f, far * size + Vector3.Dot(normal, middle))));
            }
            foreach (var axis in new[] { Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ }) { Cut(axis, 1); Cut(-axis, 1); }
            for (var c = 0; c < look.Cuts; c++)
            {
                var z = random.Range(-1, 1);
                var turn = random.Range(0, MathF.Tau);
                var r = MathF.Sqrt(1 - z * z);
                Cut(new Vector3(r * MathF.Cos(turn), z, r * MathF.Sin(turn)), random.Range(look.Nearest, 1.05f));
            }
            masses[m] = [.. planes];
        }

        var (corners, faces) = Ball(Math.Clamp(detail, 1, 6));
        var points = new Vector3[corners.Length];
        var drift = new Vector3(random.Range(0, 60), random.Range(0, 60), random.Range(0, 60));
        var bedding = Vector3.Normalize(new Vector3(random.Range(-.25f, .25f), 1, random.Range(-.25f, .25f)));
        Jobs.ParallelFor(0, corners.Length, i =>
        {
            var d = corners[i];
            var reach = 0f;
            foreach (var mass in masses)
            {
                // How far along this way until the planes are met. Met softly: a high power keeps the edges sharp, a low one wears them round.
                var sum = 0f;
                foreach (var (normal, far) in mass)
                    if (Vector3.Dot(normal, d) is > 0 and var toward) sum += MathF.Pow(toward / far, look.Edge);
                reach = MathF.Max(reach, MathF.Pow(sum, -1 / look.Edge));
            }
            var p = d * reach;
            var q = p * 1.4f + drift;
            var push = look.Lumps * (Rough(q) + .5f * Rough(q * 2.1f + new Vector3(7)));
            push += look.Grain * (Rough(q * 5.3f) + .6f * Rough(q * 11));
            if (look.Beds > 0)
            {
                // Beds of rock, each worn back by its own amount, on the sides and hardly at all on top.
                var bed = Vector3.Dot(p, bedding) * look.Beds + .7f * Rough(q * .8f) + 40;
                var (whole, part) = (MathF.Floor(bed), bed - MathF.Floor(bed));
                float Worn(float b) => Hashing.Hash01((int)b, seed, 3, 11) - .5f;
                var step = Worn(whole) + (Worn(whole + 1) - Worn(whole)) * Maths.SmoothStep(.78f, 1, part);
                push += look.BedStep * step * 2 * (1 - MathF.Abs(Vector3.Dot(d, bedding)));
            }
            if (look.Cracks > 0) push -= look.Cracks * (1 - Maths.SmoothStep(.02f, .13f, Edges(q * 1.15f))) * 2;
            points[i] = Vector3.Transform(p * (1 + push), tilt) * stretch;
        });

        // On its foot: what is below that is flat and out of sight.
        var low = points.Min(p => p.Y);
        var foot = low * (kind == RockKind.Outcrop ? .35f : .62f);
        for (var i = 0; i < points.Length; i++)
        {
            if (points[i].Y < foot) points[i].Y = foot + (points[i].Y - foot) * .25f;
            points[i].Y -= foot;
        }
        return new Mesh($"{kind} {seed}", points, Normals(points, faces), faces);
    }

    static Vector3[] Normals(Vector3[] points, uint[] faces)
    {
        var normals = new Vector3[points.Length];
        for (var t = 0; t < faces.Length; t += 3)
        {
            var (a, b, c) = (faces[t], faces[t + 1], faces[t + 2]);
            var n = Vector3.Cross(points[b] - points[a], points[c] - points[a]);
            normals[a] += n; normals[b] += n; normals[c] += n;
        }
        for (var i = 0; i < normals.Length; i++) normals[i] = Maths.Normalize(normals[i]);
        return normals;
    }

    /// <summary>A ball of even triangles.</summary>
    static (Vector3[] Points, uint[] Faces) Ball(int splits)
    {
        var t = (1 + MathF.Sqrt(5)) / 2;
        var points = new List<Vector3> { new(-1, t, 0), new(1, t, 0), new(-1, -t, 0), new(1, -t, 0), new(0, -1, t), new(0, 1, t), new(0, -1, -t), new(0, 1, -t), new(t, 0, -1), new(t, 0, 1), new(-t, 0, -1), new(-t, 0, 1) };
        for (var i = 0; i < points.Count; i++) points[i] = Vector3.Normalize(points[i]);
        List<uint> faces = [0, 11, 5, 0, 5, 1, 0, 1, 7, 0, 7, 10, 0, 10, 11, 1, 5, 9, 5, 11, 4, 11, 10, 2, 10, 7, 6, 7, 1, 8, 3, 9, 4, 3, 4, 2, 3, 2, 6, 3, 6, 8, 3, 8, 9, 4, 9, 5, 2, 4, 11, 6, 2, 10, 8, 6, 7, 9, 8, 1];
        for (var s = 0; s < splits; s++)
        {
            var middles = new Dictionary<(uint, uint), uint>();
            uint Middle(uint a, uint b)
            {
                var key = (Math.Min(a, b), Math.Max(a, b));
                if (middles.TryGetValue(key, out var m)) return m;
                points.Add(Vector3.Normalize(points[(int)a] + points[(int)b]));
                return middles[key] = (uint)points.Count - 1;
            }
            var next = new List<uint>(faces.Count * 4);
            for (var f = 0; f < faces.Count; f += 3)
            {
                uint a = faces[f], b = faces[f + 1], c = faces[f + 2], ab = Middle(a, b), bc = Middle(b, c), ca = Middle(c, a);
                next.AddRange([a, ab, ca, b, bc, ab, c, ca, bc, ab, bc, ca]);
            }
            faces = next;
        }
        return ([.. points], [.. faces]);
    }

    /// <summary>Smooth noise in space, −1 to 1.</summary>
    static float Rough(Vector3 p)
    {
        int x = (int)MathF.Floor(p.X), y = (int)MathF.Floor(p.Y), z = (int)MathF.Floor(p.Z);
        float fx = p.X - x, fy = p.Y - y, fz = p.Z - z;
        (fx, fy, fz) = (fx * fx * (3 - 2 * fx), fy * fy * (3 - 2 * fy), fz * fz * (3 - 2 * fz));
        float At(int i, int j, int k) => Hashing.Hash01(x + i, y + j, z + k, 977);
        float Row(int j, int k) => At(0, j, k) + (At(1, j, k) - At(0, j, k)) * fx;
        float Sheet(int k) => Row(0, k) + (Row(1, k) - Row(0, k)) * fy;
        return (Sheet(0) + (Sheet(1) - Sheet(0)) * fz) * 2 - 1;
    }

    /// <summary>How far from the border between two cells of a broken-up space: 0 on it.</summary>
    static float Edges(Vector3 p)
    {
        int x = (int)MathF.Floor(p.X), y = (int)MathF.Floor(p.Y), z = (int)MathF.Floor(p.Z);
        float first = 9, second = 9;
        for (var k = -1; k <= 1; k++)
            for (var j = -1; j <= 1; j++)
                for (var i = -1; i <= 1; i++)
                {
                    var at = new Vector3(x + i + Hashing.Hash01(x + i, y + j, z + k, 1), y + j + Hashing.Hash01(x + i, y + j, z + k, 2), z + k + Hashing.Hash01(x + i, y + j, z + k, 3));
                    var d = Vector3.Distance(at, p);
                    if (d < first) (first, second) = (d, first);
                    else if (d < second) second = d;
                }
        return second - first;
    }

    /// <summary>
    /// A fallen trunk lying along X, two metres long and about a quarter of one thick at its butt: bent, tapering, broken at the ends, with the stubs of branches. Or, for
    /// <paramref name="stump"/>, what is left standing: flared at the foot and torn at the top, a metre tall. Mapped for a bark picture.
    /// </summary>
    public static Mesh Timber(int seed, bool stump)
    {
        var random = new RandomStream((ulong)seed * 104729 + (stump ? 1ul : 2ul));
        var (points, uvs, faces) = (new List<Vector3>(), new List<Vector2>(), new List<uint>());
        const int round = 14;
        void Limb(Func<float, Vector3> along, Func<float, float> thick, int rows, float torn, float repeats)
        {
            var first = (uint)points.Count;
            var offset = random.Range(0, 50);
            for (var r = 0; r <= rows; r++)
                for (var a = 0; a <= round; a++)
                {
                    var t = r / (float)rows;
                    var angle = a % round / (float)round * MathF.Tau;
                    // Torn, not sawn: each side of the end stops where it broke.
                    var end = Rough(new Vector3(MathF.Cos(angle) * 1.7f, MathF.Sin(angle) * 1.7f, offset)) * torn;
                    var at = Math.Clamp(t + (t > .5f ? end * (t - .5f) * 2 : -end * (.5f - t) * (stump ? 0 : 2)), 0, 1.12f);
                    Vector3 middle = along(at), ahead = Vector3.Normalize(along(at + .01f) - along(at - .01f));
                    var side = Vector3.Normalize(Vector3.Cross(ahead, MathF.Abs(ahead.Y) > .9f ? Vector3.UnitX : Vector3.UnitY));
                    var up = Vector3.Cross(side, ahead);
                    var wide = thick(at) * (1 + .1f * Rough(new Vector3(MathF.Cos(angle) * 1.4f, MathF.Sin(angle) * 1.4f, at * 5 + offset)));
                    points.Add(middle + (side * MathF.Cos(angle) + up * MathF.Sin(angle)) * wide);
                    uvs.Add(new Vector2(a / (float)round * 2, t * repeats));
                }
            for (uint r = 0; r < rows; r++)
                for (uint a = 0; a < round; a++)
                {
                    uint i = first + r * (round + 1) + a, j = i + round + 1;
                    faces.AddRange([i, j, i + 1, i + 1, j, j + 1]);
                }
            // The ends, sunk a little: rotten in the middle.
            foreach (var (row, outward) in new[] { (0, -1f), (rows, 1f) })
            {
                var hub = (uint)points.Count;
                points.Add(along(row / (float)rows) - Vector3.Normalize(along(.51f) - along(.49f)) * outward * .05f);
                uvs.Add(new Vector2(.5f, .5f));
                for (uint a = 0; a < round; a++)
                {
                    var i = first + (uint)(row * (round + 1)) + a;
                    faces.AddRange(outward < 0 ? [hub, i, i + 1] : [hub, i + 1, i]);
                }
            }
        }
        if (stump) Limb(t => new Vector3(.05f * t, t * 1f - .15f, .03f * t), t => .27f + .22f * MathF.Pow(1 - t, 3), 9, .3f, 1.4f);
        else
        {
            var (bend, sway) = (random.Range(-.12f, .12f), random.Range(-.1f, .1f));
            Vector3 Along(float t) => new((t - .5f) * 2, .13f + bend * MathF.Sin(t * 3.1f) * .6f, sway * MathF.Sin(t * 4.4f + 1));
            Limb(Along, t => .15f - .075f * t, 16, .1f, 5);
            for (var k = 0; k < 4; k++)
            {
                var (at, turn, reach) = (random.Range(.3f, .92f), random.Range(-.4f, 3.5f), random.Range(.12f, .42f));
                var (root, away) = (Along(at), Vector3.Normalize(new Vector3(.55f, MathF.Sin(turn), MathF.Cos(turn))));
                Limb(t => root + away * (t * reach), t => .035f * (1 - .6f * t), 3, .3f, 1);
            }
        }
        var (p, f) = (points.ToArray(), faces.ToArray());
        return new Mesh(stump ? $"Stump {seed}" : $"Log {seed}", p, Normals(p, f), f, uvs.ToArray());
    }

    /// <summary>Writes a mesh as an OBJ file, which the engine and any modelling program can read.</summary>
    public static void SaveObj(Mesh mesh, string file)
    {
        var text = new StringBuilder("# Made by Geewiz\no ").Append(mesh.Name.Replace(' ', '_')).Append('\n');
        string N(float v) => v.ToString("0.####", CultureInfo.InvariantCulture);
        foreach (var p in mesh.Positions) text.Append("v ").Append(N(p.X)).Append(' ').Append(N(p.Y)).Append(' ').Append(N(p.Z)).Append('\n');
        foreach (var n in mesh.Normals) text.Append("vn ").Append(N(n.X)).Append(' ').Append(N(n.Y)).Append(' ').Append(N(n.Z)).Append('\n');
        var mapped = mesh.UVs is { Count: > 0 };
        if (mapped) foreach (var uv in mesh.UVs!) text.Append("vt ").Append(N(uv.X)).Append(' ').Append(N(uv.Y)).Append('\n');
        string C(int i) => mapped ? $"{i + 1}/{i + 1}/{i + 1}" : $"{i + 1}//{i + 1}";
        for (var t = 0; t + 2 < mesh.Indices.Count; t += 3) text.Append("f ").Append(C((int)mesh.Indices[t])).Append(' ').Append(C((int)mesh.Indices[t + 1])).Append(' ').Append(C((int)mesh.Indices[t + 2])).Append('\n');
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text.ToString());
    }

    /// <summary>The shader rocks and dead wood are drawn with.</summary>
    internal static readonly (string Name, string Text) Source = ("Rock", """
                shader "Rock"
                description "Stone without a map of its own: a scan is laid on it from three sides at its true size, however big the rock, with moss where rain lies and lichen in patches. Dead wood too, wrapped in a picture of bark."
                properties {
                    color Color = #ffffff
                    texture Stone = #7d7a74  tooltip "What it is made of"
                    texture Relief = #8080ff  tooltip "Its normal map (OpenGL)"
                    texture Packed = #ffb300  tooltip "Shade in red and roughness in green (ARM)"
                    texture Moss = #46502a  tooltip "What grows on it"
                    color MossTint = #ffffff  tooltip "Multiplies that picture"
                    float Size = 2.4  range 0.1..20  tooltip "Metres one repeat of the picture covers"
                    float Mossy = 0.4  range 0..1  tooltip "How much of the top is grown over"
                    float Lichen = 0.35  range 0..1  tooltip "Pale and rusty blotches"
                    float Variation = 0.3  range 0..1  tooltip "How much one rock differs from the next"
                    toggle Wrapped = off  tooltip "Lay the picture by the mesh's own UVs: for trunks"
                }
                surface {
                    UnderCanopy();
                    vec3 up = normalize(Normal);
                    vec3 c, shading;
                    float away = distance(vRelativePosition, uCameraRelative);
                    if (Wrapped > 0.5) {
                        c = Stone.rgb;
                        shading = Packed.rgb;
                        ApplyNormalMap(Relief, 1.0);
                    } else {
                        vec3 a = abs(up); a *= a; a *= a; a /= a.x + a.y + a.z;
                        // Further off the picture is laid larger, so a crag across the valley is not a pattern of small repeats.
                        float grow = exp2(floor(max(log2(away / 45.0), 0.0) * 0.5 + 0.5));
                        vec3 p = (WorldPosition + Phase * 17.0) / (Size * grow);
                        // From the place itself, not from p, which jumps where the size does; and never without end, or a filter may not finish.
                        vec3 dx = clamp(dFdx(vRelativePosition) / (Size * grow), vec3(-0.2), vec3(0.2)), dy = clamp(dFdy(vRelativePosition) / (Size * grow), vec3(-0.2), vec3(0.2));
                        c = textureGrad(t_Stone, p.zy, dx.zy, dy.zy).rgb * a.x + textureGrad(t_Stone, p.xz, dx.xz, dy.xz).rgb * a.y + textureGrad(t_Stone, p.xy, dx.xy, dy.xy).rgb * a.z;
                        shading = textureGrad(t_Packed, p.zy, dx.zy, dy.zy).rgb * a.x + textureGrad(t_Packed, p.xz, dx.xz, dy.xz).rgb * a.y + textureGrad(t_Packed, p.xy, dx.xy, dy.xy).rgb * a.z;
                        vec3 nx = textureGrad(t_Relief, p.zy, dx.zy, dy.zy).xyz * 2.0 - 1.0, ny = textureGrad(t_Relief, p.xz, dx.xz, dy.xz).xyz * 2.0 - 1.0, nz = textureGrad(t_Relief, p.xy, dx.xy, dy.xy).xyz * 2.0 - 1.0;
                        vec3 lean = vec3(0.0, nx.y, nx.x) * a.x + vec3(ny.x, 0.0, ny.y) * a.y + vec3(nz.x, nz.y, 0.0) * a.z;
                        Normal = normalize(up + (lean - up * dot(lean, up)) * 1.15);
                    }
                    c *= Color.rgb * (1.0 + (Phase - 0.5) * Variation);
                    float tone = dot(c, vec3(0.3, 0.59, 0.11));
                    vec2 flat2 = WorldPosition.xz + WorldPosition.y * vec2(0.7, 0.4);
                    float blot = Noise2(flat2 * 2.3 + Phase * 40.0) * 0.6 + Noise2(flat2 * 7.1) * 0.4;
                    vec3 crust = mix(vec3(0.55, 0.56, 0.47), vec3(0.5, 0.33, 0.13), step(0.62, Noise2(flat2 * 1.1 + 9.0)));
                    c = mix(c, crust * (0.6 + tone), Lichen * smoothstep(0.6, 0.72, blot) * 0.6);
                    // Moss lies where rain does, first in the hollows.
                    float grown = smoothstep(0.52, 0.8, up.y * 0.62 + (blot - 0.5) * 0.9 + (0.6 - shading.r) * 0.3 + Mossy * 0.55 - 0.1) * smoothstep(0.02, 0.2, Mossy);
                    vec3 green = texture(t_Moss, flat2 / 1.7).rgb * MossTint.rgb;
                    c = mix(c, green * mix(vec3(0.9), vec3(1.05, 1.1, 0.8), blot), grown * 0.92);
                    Normal = normalize(mix(Normal, up, grown * 0.5));
                    // Where a rock goes into the ground no light gets under it.
                    float under = mix(0.45, 1.0, smoothstep(-0.75, 0.1, up.y));
                    Ambient *= shading.r * under;
                    float shine = mix(clamp(1.0 - shading.g, 0.04, 0.5), 0.08, grown);
                    return vec4(PBR(c, 0.0, shine, vec3(0.0)), 1.0);
                }
                """);
}
