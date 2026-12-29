using System.IO.Compression;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Geewiz;

/// <summary>
/// A tree seen from far away as one card that looks right from every side: the grown tree is drawn from a grid of directions over the upper half of a sphere (a hemi-octahedron laid flat, as
/// Ryan Brucks does it: https://shaderbits.com/blog/octahedral-impostors), and the Impostor shader blends the three pictures nearest the way it is seen, each put back on the plane it was
/// drawn on and nudged by its depth so they line up. Colour, the way the leaves face and depth are kept rather than light, so it is lit by the same sums as the leaves near by.
/// The card is cut to the tree's outline in bands, so little empty air is drawn.
/// </summary>
public static class TreeImpostor
{
    /// <summary>How many bands the card is cut into, and how many samples each way a pixel of a picture is made from.</summary>
    const int Bands = 8, Samples = 2;

    /// <summary>The direction (towards the eye) a picture of an n by n grid is drawn from. The middle of the grid is straight above, its edge the horizon.</summary>
    public static Vector3 Direction(int x, int y, int n)
    {
        float u = x / (n - 1f) * 2 - 1, v = y / (n - 1f) * 2 - 1;
        float a = (u + v) / 2, b = (u - v) / 2;
        return Vector3.Normalize(new Vector3(a, MathF.Max(0, 1 - MathF.Abs(a) - MathF.Abs(b)), b));
    }

    /// <summary>Where a direction falls on the grid, 0 to n − 1 each way (the other way round from <see cref="Direction"/>).</summary>
    public static Vector2 Place(Vector3 direction, int n)
    {
        direction.Y = MathF.Max(direction.Y, 0);
        direction /= MathF.Abs(direction.X) + direction.Y + MathF.Abs(direction.Z);
        return new Vector2(direction.X + direction.Z + 1, direction.X - direction.Z + 1) * (.5f * (n - 1));
    }

    /// <summary>The sides of a picture's plane: right and up as the eye sees them.</summary>
    public static (Vector3 Right, Vector3 Up) Sides(Vector3 direction)
    {
        var right = Vector3.Cross(Vector3.UnitY, direction);
        right = right.LengthSquared() < 1e-6f ? Vector3.UnitX : Vector3.Normalize(right);
        return (right, Vector3.Cross(direction, right));
    }

    /// <summary>The pictures: colour with cover in alpha, and (half as fine) the way it faces with depth in blue and leaf (1) or bark (0) in alpha.</summary>
    public sealed record Pictures(Texture Colour, Texture Shape, Vector3 Centre, float Radius, (float Left, float Right)[] Outline);

    static Vector3 Colour(ShaderLayer material, Vector3 fallback) =>
        material.Properties.TryGetValue("Color", out var c) && c.Length >= 3 ? new Vector3(c[0], c[1], c[2]) : fallback;

    static float Value(ShaderLayer material, string name, float fallback) => material.Properties.TryGetValue(name, out var v) && v.Length > 0 ? v[0] : fallback;

    static float Fract(float v) => v - MathF.Floor(v);

    /// <summary>Everything a triangle needs to be drawn in any view.</summary>
    sealed class Part(Mesh mesh, bool leaf)
    {
        public readonly Vector3[] Points = [.. mesh.Positions], Normals = [.. mesh.Normals];
        public readonly int[] Corners = [.. mesh.Indices.Select(i => (int)i)];
        public readonly Vector2[]? Pictured = mesh.UVs is { } uv ? [.. uv] : null;
        public readonly bool Leaf = leaf;
    }

    // ---------------------------------------------------------------- kept on disk

    /// <summary>Raise it when the pictures would come out different, so ones kept from before are not used.</summary>
    const int Version = 2;

    /// <summary>
    /// The pictures of a tree: the ones kept in the project's Library folder if this very tree has been drawn before, or drawn now and kept. Without a project, or where it can't be written
    /// to, they are only drawn.
    /// </summary>
    public static Pictures Get(GeneratedTree tree, int n, int side)
    {
        string? file = null;
        try
        {
            if (Textures.ProjectRoot is { } root && Directory.Exists(root)) file = Path.Combine(root, "Library", "Impostors", Name(tree, n, side) + ".bin");
            if (file is not null && File.Exists(file) && Read(file) is { } kept) return kept;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { }
        var drawn = Draw(tree, n, side);
        if (file is not null)
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                // Written beside and then moved, so one half written is never read.
                var part = $"{file}.{Guid.NewGuid():N}";
                Write(part, drawn);
                File.Move(part, file, overwrite: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return drawn;
    }

    /// <summary>A name made from everything that shows in the pictures: the meshes, the leaf picture and the colours. Any change to the tree gives another name.</summary>
    static string Name(GeneratedTree tree, int n, int side)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        void Add<T>(ReadOnlySpan<T> values) where T : unmanaged => hash.AppendData(MemoryMarshal.AsBytes(values));
        Add<int>([Version, n, side, Samples, Bands]);
        foreach (var mesh in new[] { tree.Lods[0].Bark, tree.Lods[0].Leaves })
        {
            if (mesh is null) continue;
            Add<Vector3>(mesh.Positions.ToArray());
            Add<Vector3>(mesh.Normals.ToArray());
            if (mesh.UVs is { } uvs) Add<Vector2>(uvs.ToArray());
            Add<uint>(mesh.Indices.Select(i => (uint)i).ToArray());
        }
        var (bark, leaf) = (Colour(tree.BarkMaterial, default), Colour(tree.LeafMaterial, default));
        Add<float>([bark.X, bark.Y, bark.Z, leaf.X, leaf.Y, leaf.Z, Value(tree.LeafMaterial, "Variation", .4f)]);
        if (tree.LeafMaterial.Textures.TryGetValue("Cutout", out var key) && Textures.Load(key) is { } cutout) hash.AppendData(cutout.Pixels);
        return Convert.ToHexString(hash.GetHashAndReset().AsSpan(0, 12));
    }

    static void Write(string file, Pictures made)
    {
        using var stream = File.Create(file);
        using var packed = new DeflateStream(stream, CompressionLevel.Fastest);
        using var to = new BinaryWriter(packed);
        to.Write(Version);
        to.Write(made.Centre.X); to.Write(made.Centre.Y); to.Write(made.Centre.Z); to.Write(made.Radius);
        to.Write(made.Outline.Length);
        foreach (var (left, right) in made.Outline) { to.Write(left); to.Write(right); }
        foreach (var picture in new[] { made.Colour, made.Shape }) { to.Write(picture.Width); to.Write(picture.Pixels); }
    }

    static Pictures? Read(string file)
    {
        using var stream = File.OpenRead(file);
        using var packed = new DeflateStream(stream, CompressionMode.Decompress);
        using var from = new BinaryReader(packed);
        if (from.ReadInt32() != Version) return null;
        var centre = new Vector3(from.ReadSingle(), from.ReadSingle(), from.ReadSingle());
        var radius = from.ReadSingle();
        var count = from.ReadInt32();
        if (count != Bands) return null;
        var outline = new (float, float)[count];
        for (var i = 0; i < count; i++) outline[i] = (from.ReadSingle(), from.ReadSingle());
        Texture? Picture(string name)
        {
            var width = from.ReadInt32();
            if (width is < 8 or > 8192) return null;
            var pixels = from.ReadBytes(width * width * 4);
            return pixels.Length == width * width * 4 ? new Texture(name, width, width, pixels) : null;
        }
        return Picture("tree impostor") is { } colour && Picture("tree impostor shape") is { } shape ? new Pictures(colour, shape, centre, radius, outline) : null;
    }

    // ---------------------------------------------------------------- drawing

    /// <summary>Draws the tree from <paramref name="n"/> by <paramref name="n"/> directions, each <paramref name="side"/> pixels square.</summary>
    public static Pictures Draw(GeneratedTree tree, int n, int side)
    {
        (n, side) = (Math.Clamp(n, 2, 16), Math.Clamp(side & ~7, 16, 512));
        var lod = tree.Lods[0];
        var parts = new List<Part> { new(lod.Bark, false) };
        if (lod.Leaves is { } leaves) parts.Add(new Part(leaves, true));

        // The middle of the whole tree, and how far it reaches from there in the widest of the views.
        var bounds = tree.Bounds;
        var centre = new Vector3(0, (bounds.Min.Y + bounds.Max.Y) / 2, 0);
        var radius = .1f;
        for (var k = 0; k < n * n; k++)
        {
            var (right, up) = Sides(Direction(k % n, k / n, n));
            foreach (var part in parts)
                foreach (var p in part.Points)
                    radius = MathF.Max(radius, MathF.Max(MathF.Abs(Vector3.Dot(p - centre, right)), MathF.Abs(Vector3.Dot(p - centre, up))));
        }
        radius *= 1.05f;

        var barkColour = Colour(tree.BarkMaterial, new Vector3(.4f, .3f, .22f)) * .85f;
        // Where the bark is a photograph, its average.
        if (Value(tree.BarkMaterial, "BarkStrength", 0) is > 0 and var photo && tree.BarkMaterial.Textures.TryGetValue("BarkMap", out var barkKey) && Textures.Load(barkKey) is { Pixels.Length: > 0 } scan)
        {
            var sum = Vector3.Zero;
            var step = Math.Max(1, scan.Pixels.Length / 4 / 20_000) * 4;
            var many = 0;
            for (var i = 0; i + 3 < scan.Pixels.Length; i += step, many++) sum += new Vector3(scan.Pixels[i], scan.Pixels[i + 1], scan.Pixels[i + 2]);
            var tint = tree.BarkMaterial.Properties.TryGetValue("BarkTint", out var c) && c.Length >= 3 ? new Vector3(c[0], c[1], c[2]) : Vector3.One;
            barkColour = Vector3.Lerp(barkColour, sum / MathF.Max(1, many) / 255 * tint, Math.Clamp(photo, 0, 1));
        }
        var leafColour = Colour(tree.LeafMaterial, new Vector3(.3f, .5f, .2f));
        var variation = Value(tree.LeafMaterial, "Variation", .4f);
        var cutout = tree.LeafMaterial.Textures.TryGetValue("Cutout", out var key) ? Textures.Load(key) : null;
        if (cutout is not null) cutout = Reduced(cutout, parts, side * Samples / (2 * radius));

        var width = n * side;
        var colour = new byte[width * width * 4];
        var half = side / 2;
        var shape = new byte[width / 2 * (width / 2) * 4];
        var outline = new (float Left, float Right)[n * n, Bands];
        Jobs.ParallelFor(0, n * n, k =>
        {
            var toward = Direction(k % n, k / n, n);
            var (right, up) = Sides(toward);
            var fine = side * Samples;
            var (rgb, facing, depth) = (new Vector3[fine * fine], new Vector4[fine * fine], new float[fine * fine]);
            Array.Fill(depth, float.MinValue);
            foreach (var part in parts)
            {
                var screen = new Vector3[part.Points.Length];
                for (var i = 0; i < screen.Length; i++)
                {
                    var p = part.Points[i] - centre;
                    screen[i] = new((Vector3.Dot(p, right) / radius * .5f + .5f) * fine, (.5f - Vector3.Dot(p, up) / radius * .5f) * fine, Vector3.Dot(p, toward) / radius);
                }
                for (var t = 0; t + 2 < part.Corners.Length; t += 3)
                {
                    int a = part.Corners[t], b = part.Corners[t + 1], c = part.Corners[t + 2];
                    Vector3 pa = screen[a], pb = screen[b], pc = screen[c];
                    var area = (pb.X - pa.X) * (pc.Y - pa.Y) - (pb.Y - pa.Y) * (pc.X - pa.X);
                    if (MathF.Abs(area) < 1e-5f) continue;
                    int x0 = Math.Max(0, (int)MathF.Min(pa.X, MathF.Min(pb.X, pc.X))), x1 = Math.Min(fine - 1, (int)MathF.Max(pa.X, MathF.Max(pb.X, pc.X)));
                    int y0 = Math.Max(0, (int)MathF.Min(pa.Y, MathF.Min(pb.Y, pc.Y))), y1 = Math.Min(fine - 1, (int)MathF.Max(pa.Y, MathF.Max(pb.Y, pc.Y)));
                    var each = 1 / area;
                    // A leaf's own tone, by its number, as the Leaves shader gives it.
                    var tone = Vector3.One;
                    if (part.Leaf && part.Pictured is { } numbers)
                    {
                        var own = Fract(MathF.Sin((MathF.Floor(numbers[a].Y) + 1) * 12.9898f) * 43758.5453f);
                        tone *= 1 + (own - .5f) * variation;
                        tone = Vector3.Lerp(tone, tone * new Vector3(1.18f, 1.02f, .66f), Math.Clamp((Fract(own * 5.7f) - .45f) * variation * 2.5f, 0, 1));
                    }
                    // How the shares of the three corners change from one pixel to the next, so a row is only added up along.
                    float stepA = (pb.Y - pc.Y) * each, stepB = (pc.Y - pa.Y) * each;
                    for (var y = y0; y <= y1; y++)
                    {
                        float px = x0 + .5f, py = y + .5f;
                        float wa = ((pb.X - px) * (pc.Y - py) - (pb.Y - py) * (pc.X - px)) * each - stepA, wb = ((pc.X - px) * (pa.Y - py) - (pc.Y - py) * (pa.X - px)) * each - stepB;
                        var inside = false;
                        for (var x = x0; x <= x1; x++)
                        {
                            wa += stepA; wb += stepB;
                            var wc = 1 - wa - wb;
                            if (wa < 0 || wb < 0 || wc < 0) { if (inside) break; continue; }
                            inside = true;
                            var z = pa.Z * wa + pb.Z * wb + pc.Z * wc;
                            var at = y * fine + x;
                            if (z <= depth[at]) continue;
                            Vector3 seen;
                            if (part.Leaf)
                            {
                                seen = leafColour * tone;
                                if (cutout is not null && part.Pictured is { } uvs)
                                {
                                    var along = GrassMesh.Along(uvs[a].Y * wa + uvs[b].Y * wb + uvs[c].Y * wc);
                                    int tx = Math.Clamp((int)((uvs[a].X * wa + uvs[b].X * wb + uvs[c].X * wc) * cutout.Width), 0, cutout.Width - 1), ty = Math.Clamp((int)(along * cutout.Height), 0, cutout.Height - 1);
                                    var i = (ty * cutout.Width + tx) * 4;
                                    if (cutout.Pixels[i + 3] < 118) continue;
                                    seen *= new Vector3(cutout.Pixels[i], cutout.Pixels[i + 1], cutout.Pixels[i + 2]) / 255f * (.8f + .3f * along);
                                }
                            }
                            else seen = barkColour;
                            depth[at] = z;
                            rgb[at] = seen;
                            facing[at] = new(part.Normals[a] * wa + part.Normals[b] * wb + part.Normals[c] * wc, part.Leaf ? 1 : 0);
                        }
                    }
                }
            }

            int left = k % n * side, top = k / n * side;
            for (var band = 0; band < Bands; band++) outline[k, band] = (1, -1);
            for (var y = 0; y < side; y++)
                for (var x = 0; x < side; x++)
                {
                    var (sum, count) = (Vector3.Zero, 0);
                    for (var j = 0; j < Samples; j++)
                        for (var i = 0; i < Samples; i++)
                            if ((y * Samples + j) * fine + x * Samples + i is var at && depth[at] > float.MinValue) { sum += rgb[at]; count++; }
                    var o = ((top + y) * width + left + x) * 4;
                    if (count == 0) continue;
                    sum /= count;
                    (colour[o], colour[o + 1], colour[o + 2], colour[o + 3]) = (Byte(sum.X), Byte(sum.Y), Byte(sum.Z), (byte)(255 * count / (Samples * Samples)));
                    ref var edge = ref outline[k, Math.Min(Bands - 1, (side - 1 - y) * Bands / side)];
                    edge = (MathF.Min(edge.Left, x * 2f / side - 1), MathF.Max(edge.Right, (x + 1) * 2f / side - 1));
                }
            Spread(colour, width, left, top, side);

            // The shape, half as fine: depth is only ever a nudge, and a smooth one sits better than a leaf by leaf one.
            var block = Samples * 2;
            for (var y = 0; y < half; y++)
                for (var x = 0; x < half; x++)
                {
                    var (sum, far, count) = (Vector4.Zero, 0f, 0);
                    for (var j = 0; j < block; j++)
                        for (var i = 0; i < block; i++)
                            if ((y * block + j) * fine + x * block + i is var at && depth[at] > float.MinValue) { sum += facing[at]; far += depth[at]; count++; }
                    if (count == 0) continue;
                    var normal = new Vector3(sum.X, sum.Y, sum.Z);
                    normal = normal.LengthSquared() < 1e-8f ? toward : Vector3.Normalize(normal);
                    normal /= MathF.Abs(normal.X) + MathF.Abs(normal.Y) + MathF.Abs(normal.Z);
                    // An octahedron unfolded: the whole of a direction in two numbers.
                    var (a, b) = normal.Y >= 0 ? (normal.X, normal.Z) : ((1 - MathF.Abs(normal.Z)) * (normal.X < 0 ? -1 : 1), (1 - MathF.Abs(normal.X)) * (normal.Z < 0 ? -1 : 1));
                    var o = ((top / 2 + y) * (width / 2) + left / 2 + x) * 4;
                    (shape[o], shape[o + 1], shape[o + 2], shape[o + 3]) = (Byte(a * .5f + .5f), Byte(b * .5f + .5f), Byte(far / count * .5f + .5f), Math.Max((byte)1, Byte(sum.W / count)));
                }
            Spread(shape, width / 2, left / 2, top / 2, half);
        });

        // One outline for every view, as any pixel of the card may come from any of them.
        var all = new (float Left, float Right)[Bands];
        for (var band = 0; band < Bands; band++)
        {
            all[band] = (1, -1);
            for (var k = 0; k < n * n; k++) all[band] = (MathF.Min(all[band].Left, outline[k, band].Left), MathF.Max(all[band].Right, outline[k, band].Right));
            // Between views the depth nudge moves things a little past where any one view has them.
            all[band] = all[band].Left > all[band].Right ? (0, 0) : (MathF.Max(-1, all[band].Left - .07f), MathF.Min(1, all[band].Right + .07f));
        }
        return new Pictures(new Texture("tree impostor", width, width, colour), new Texture("tree impostor shape", width / 2, width / 2, shape), centre, radius, all);
    }

    /// <summary>The leaf picture at about the size it is drawn, so a pixel of the impostor is the average of the leaves in it and not one of them by chance.</summary>
    static Texture Reduced(Texture picture, List<Part> parts, float pixelsPerMetre)
    {
        var card = 0f;
        foreach (var part in parts)
            if (part.Leaf)
                for (var t = 0; t + 2 < Math.Min(part.Corners.Length, 600); t += 3)
                    card = MathF.Max(card, Vector3.Distance(part.Points[part.Corners[t]], part.Points[part.Corners[t + 2]]));
        while (picture.Width > 16 && picture.Height > 16 && picture.Width > card * pixelsPerMetre * 1.5f)
        {
            int w = picture.Width / 2, h = picture.Height / 2;
            var to = new byte[w * h * 4];
            for (var y = 0; y < h; y++)
                for (var x = 0; x < w; x++)
                {
                    int r = 0, g = 0, b = 0, a = 0;
                    for (var k = 0; k < 4; k++)
                    {
                        var i = ((y * 2 + (k >> 1)) * picture.Width + x * 2 + (k & 1)) * 4;
                        int cover = picture.Pixels[i + 3];
                        r += picture.Pixels[i] * cover; g += picture.Pixels[i + 1] * cover; b += picture.Pixels[i + 2] * cover; a += cover;
                    }
                    var o = (y * w + x) * 4;
                    if (a > 0) (to[o], to[o + 1], to[o + 2]) = ((byte)(r / a), (byte)(g / a), (byte)(b / a));
                    to[o + 3] = (byte)(a / 4);
                }
            picture = new Texture(picture.Name, w, h, to);
        }
        return picture;
    }

    /// <summary>Carries the picture's edge out into the empty part of its square (alpha stays 0), then its average colour into the rest, so smoothing and smaller sizes never mix in black.</summary>
    static void Spread(byte[] pixels, int width, int left, int top, int side)
    {
        long r = 0, g = 0, b = 0, count = 0;
        var done = new bool[side * side];
        for (var y = 0; y < side; y++)
            for (var x = 0; x < side; x++)
            {
                var i = ((top + y) * width + left + x) * 4;
                if (pixels[i + 3] == 0) continue;
                done[y * side + x] = true;
                r += pixels[i]; g += pixels[i + 1]; b += pixels[i + 2]; count++;
            }
        if (count == 0) return;
        for (var round = 0; round < 4; round++)
        {
            var before = (bool[])done.Clone();
            for (var y = 0; y < side; y++)
                for (var x = 0; x < side; x++)
                {
                    if (before[y * side + x]) continue;
                    int sr = 0, sg = 0, sb = 0, near = 0;
                    for (var j = Math.Max(0, y - 1); j <= Math.Min(side - 1, y + 1); j++)
                        for (var q = Math.Max(0, x - 1); q <= Math.Min(side - 1, x + 1); q++)
                        {
                            if (!before[j * side + q]) continue;
                            var from = ((top + j) * width + left + q) * 4;
                            sr += pixels[from]; sg += pixels[from + 1]; sb += pixels[from + 2]; near++;
                        }
                    if (near == 0) continue;
                    var i = ((top + y) * width + left + x) * 4;
                    (pixels[i], pixels[i + 1], pixels[i + 2]) = ((byte)(sr / near), (byte)(sg / near), (byte)(sb / near));
                    done[y * side + x] = true;
                }
        }
        for (var y = 0; y < side; y++)
            for (var x = 0; x < side; x++)
                if (!done[y * side + x])
                {
                    var i = ((top + y) * width + left + x) * 4;
                    (pixels[i], pixels[i + 1], pixels[i + 2]) = ((byte)(r / count), (byte)(g / count), (byte)(b / count));
                }
    }

    static byte Byte(float v) => (byte)Math.Clamp((int)(v * 255 + .5f), 0, 255);

    /// <summary>
    /// Adds the card to a mesh that has a billboard's crossed cards in it. The crossed cards stay for shadows, which are drawn from the mesh as it stands; the shader folds them away in the
    /// picture and unfolds this card, whose corners all lie at one point (so it casts none) and say where they belong in their UVs, from 10 to 12 each way.
    /// </summary>
    internal static void AddCard(MeshBuilder builder, (float Left, float Right)[] outline)
    {
        for (var band = 0; band < outline.Length; band++)
        {
            var (left, right) = outline[band];
            if (left >= right) continue;
            int Corner(float x, float y) => builder.AddVertex(Vector3.Zero, Vector3.UnitY, new Vector2(x + 11, y + 11));
            float low = band * 2f / outline.Length - 1, high = (band + 1) * 2f / outline.Length - 1;
            var (bl, br, tr, tl) = (Corner(left, low), Corner(right, low), Corner(right, high), Corner(left, high));
            builder.AddTriangle(bl, br, tr);
            builder.AddTriangle(bl, tr, tl);
        }
    }

    /// <summary>The shader the card is drawn with.</summary>
    internal static readonly (string Name, string Text) Source = ("Impostor", """
                shader "Impostor"
                description "A tree far away as one card that is right from every side: three pictures of it, from the directions nearest the eye's, blended and lit as its leaves are. The tree makes the pictures."
                properties {
                    texture Cutout = white  tooltip "The tree on crossed cards: only its shadow is drawn from these"
                    texture Views = clear  tooltip "The tree from every side, with cover in alpha (the tree sets it)"
                    texture Shape = #8080ff  tooltip "The way each part faces, its depth, and leaf or bark (the tree sets it)"
                    float Grid = 8  range 2..16  tooltip "Pictures each way (the tree sets it)"
                    float Pixels = 160  range 16..512  tooltip "How wide a picture is (the tree sets it)"
                    vector Middle = (0, 5, 0, 5)  tooltip "The middle of the tree and how far it reaches (the tree sets it)"
                    vector Crown = (0, 2, 0, 0)  tooltip "As the leaves'"
                    vector CrownSize = (2, 2, 2, 0)
                    float Variation = 0.4  range 0..1
                    float CanopyShade = 0.55  range 0..1
                    float Softness = 0.4  range 0..1
                    float Translucency = 0.8  range 0..2
                    float Brightness = 1  range 0..3  tooltip "Trims it against the leaves near by"
                    float Sway = 0.4  range 0..3
                    float Height = 3  range 0.1..200
                    float FadeFrom = 0  range 0..5000
                    float FadeTo = 0  range 0..5000
                }
                options { cull off  normals fixed }
                vertex {
                    if (UV.x < 5.0) Position = Placed - uRenderOrigin;        // the crossed cards: for shadows only
                    else {
                        vec2 corner = UV - 11.0;
                        vec3 middle = Placed - uRenderOrigin + Model3 * Middle.xyz;
                        vec3 toEye = uCameraRelative - middle;
                        // The eye in the tree's own directions, never from below the horizon: no picture was made from there.
                        vec3 own = transpose(Model3) * toEye;
                        own.y = max(own.y, 0.0);
                        own = normalize(own + vec3(1e-5, 0.0, 0.0));
                        vec3 right = normalize(cross(vec3(0.0, 1.0, 0.0), own) + vec3(0.0, 0.0, 1e-6));
                        vec3 up = cross(own, right);
                        Position = middle + Model3 * ((right * corner.x + up * corner.y) * Middle.w);
                        float bend = clamp((Middle.y + up.y * corner.y * Middle.w) / Height, 0.0, 1.0);
                        Position += Wind(Placed, bend) * Sway * Scale * 0.6;
                        InstanceData = own;
                    }
                    Normal = Model3 * vec3(1.0, 0.0, 0.0);                                  // the tree's own X, to turn its directions back into the world's, as long as the tree is large
                }
                surface {
                    vec3 eye = InstanceData;
                    vec2 corner = UV - 11.0;
                    vec3 side = normalize(cross(vec3(0.0, 1.0, 0.0), eye) + vec3(0.0, 0.0, 1e-6));
                    vec3 rise = cross(eye, side);
                    vec3 point = side * corner.x + rise * corner.y;                                    // on the card, 1 the tree's reach
                    float sheet = Grid * Pixels;
                    vec2 gx = dFdx(corner) * 0.5 / Grid, gy = dFdy(corner) * 0.5 / Grid;
                    // (Not so small a picture that the next one's tree leaks into it.)
                    float span = max(length(gx), length(gy)) * sheet;
                    float most = Pixels / 12.0;
                    float keep = min(1.0, most / max(span, 1e-5));
                    gx *= keep * 0.55; gy *= keep * 0.55;

                    // The square of the grid the eye looks through, and which half of it: three corners, their weights adding to one and each falling to nothing where it is let go.
                    vec3 flatEye = eye / (abs(eye.x) + abs(eye.y) + abs(eye.z));
                    vec2 at = clamp(vec2(flatEye.x + flatEye.z, flatEye.x - flatEye.z) * 0.5 + 0.5, 0.0, 1.0) * (Grid - 1.0);
                    vec2 cell = min(floor(at), vec2(Grid - 2.0));
                    vec2 part = at - cell;
                    bool lower = part.x > part.y;
                    vec2 corners[3] = vec2[3](cell, cell + (lower ? vec2(1.0, 0.0) : vec2(0.0, 1.0)), cell + vec2(1.0));
                    vec3 share = lower ? vec3(1.0 - part.x, part.x - part.y, part.y) : vec3(1.0 - part.y, part.y - part.x, part.x);
                    share *= share * share;
                    share /= share.x + share.y + share.z;

                    vec4 sum = vec4(0.0);
                    vec3 facing = vec3(0.0), place = vec3(0.0);
                    float leafy = 0.0, solid = 0.0;
                    for (int k = 0; k < 3; k++)
                    {
                        if (share[k] < 0.004) continue;
                        vec2 g = corners[k] / (Grid - 1.0) * 2.0 - 1.0;
                        vec2 q = vec2(g.x + g.y, g.x - g.y) * 0.5;
                        vec3 toward = normalize(vec3(q.x, max(0.0, 1.0 - abs(q.x) - abs(q.y)), q.y));
                        vec3 across = cross(vec3(0.0, 1.0, 0.0), toward);
                        across = dot(across, across) < 1e-6 ? vec3(1.0, 0.0, 0.0) : normalize(across);
                        vec3 over = cross(toward, across);
                        // Along the line of sight to the plane that picture was drawn on, then on or back to the depth it has there.
                        float slant = max(dot(eye, toward), 0.2);
                        float off = dot(point, toward);
                        vec3 hit = point - eye * (off / slant);
                        vec2 uv = vec2(dot(hit, across), -dot(hit, over)) * 0.5 + 0.5;
                        float depth = textureGrad(t_Shape, (corners[k] + clamp(uv, 0.01, 0.99)) / Grid, gx * 2.0, gy * 2.0).b * 2.0 - 1.0;
                        hit = point + eye * ((depth - off) / slant);
                        uv = vec2(dot(hit, across), -dot(hit, over)) * 0.5 + 0.5;
                        if (uv.x < 0.005 || uv.y < 0.005 || uv.x > 0.995 || uv.y > 0.995) continue;
                        vec2 where = (corners[k] + uv) / Grid;
                        vec4 seen = textureGrad(t_Views, where, gx, gy);
                        float much = seen.a * share[k];
                        if (much < 0.002) continue;
                        vec4 form = textureGrad(t_Shape, where, gx, gy);
                        vec2 o = form.rg * 2.0 - 1.0;
                        vec3 n = vec3(o.x, 1.0 - abs(o.x) - abs(o.y), o.y);
                        if (n.y < 0.0) n.xz = (1.0 - abs(n.zx)) * vec2(n.x < 0.0 ? -1.0 : 1.0, n.z < 0.0 ? -1.0 : 1.0);
                        sum += vec4(seen.rgb * much, much);
                        facing += normalize(n) * much;
                        place += hit * much;
                        leafy += form.a * much;
                    }
                    // Cover is averaged away as the picture shrinks; ask for less of it so that a far wood is as thick as a near one. The rest is left to chance, pixel by pixel.
                    float shrink = max(log2(max(span * keep, 1.0)), 0.0);
                    float need = 0.5 / (1.0 + 0.18 * shrink);
                    if (sum.a < need * (0.75 + 0.5 * fract(Dither() * 7.0 + 0.37))) discard;
                    ShadeAfterCutout();
                    if (FadeTo > FadeFrom && Dither() >= smoothstep(FadeFrom, (FadeFrom + FadeTo) * 0.5, distance(vRelativePosition, uCameraRelative))) discard;   // all there by the middle of the band, and only then do the meshes go: sharing the pixels out left thin crowns full of holes
                    vec3 rgb = sum.rgb / sum.a * Brightness;
                    leafy /= sum.a;
                    place /= sum.a;
                    vec3 stands = place - point;                                                      // from the card to where that part of the tree really is
                    place = place * Middle.w + Middle.xyz;
                    float tree = fract(Phase * 7.13 + 0.3);
                    rgb *= 1.0 + (tree - 0.5) * Variation * 0.5 * leafy;

                    // The tree's directions turned back into the world's.
                    vec3 ownX = normalize(Normal), ownZ = normalize(cross(ownX, vec3(0.0, 1.0, 0.0))), ownY = cross(ownZ, ownX);
                    facing = normalize(facing);
                    Normal = normalize(ownX * facing.x + ownY * facing.y + ownZ * facing.z);
                    vec3 sun = vec3(dot(LightDirection, ownX), dot(LightDirection, ownY), dot(LightDirection, ownZ));

                    // Shadow from what stands between this place and the sun beyond the tree itself, whose own cards would lay a hard line down it. (The lookup steps off along Normal.)
                    float large = length(vNormal) * Middle.w;
                    vec3 lit = Normal;
                    float ahead = dot(vRelativePosition - uCameraRelative, uCameraForward);
                    int cascade = 0;
                    for (int i = 0; i < 3; i++) if (cascade < uCascadeCount - 1 && ahead > uCascadeEnd[cascade]) cascade++;
                    Normal = (LightDirection * 1.15 + ownX * stands.x + ownY * stands.y + ownZ * stands.z) * (large / max(uCascadeTexel[cascade] * 1.5, 1e-4));
                    Shadow = ComputeShadow() * CloudShadow();
                    Normal = lit;

                    // From here on, what the Leaves shader does.
                    vec3 fromMiddle = (place - Crown.xyz) / max(CrownSize.xyz, vec3(0.1));
                    float outer = clamp(length(fromMiddle), 0.0, 1.0);
                    float ao = mix(1.0, mix(1.0 - CanopyShade, 1.0, smoothstep(0.2, 0.95, outer)) * (0.8 + 0.2 * clamp(fromMiddle.y, -1.0, 1.0)), max(leafy, 0.5));
                    // A near crown shades itself, leaf on leaf; here that is how much crown lies between this place and the sun.
                    vec3 ray = sun / max(CrownSize.xyz, vec3(0.1));
                    float reach = length(ray);
                    ray /= reach;
                    float b = dot(fromMiddle, ray), c = dot(fromMiddle, fromMiddle) - 1.0;
                    float through = max(0.0, -b + sqrt(max(b * b - c, 0.0)));
                    float own = mix(0.07, 1.0, exp(-3.0 * max(0.0, through - 0.1)));
                    float shade = Shadow * own;
                    float wrapped = clamp((dot(Normal, LightDirection) + Softness) / (1.0 + Softness), 0.0, 1.0) * shade;
                    vec3 light = Ambient * ao * 0.82 + LightColor * wrapped * mix(1.0, ao, 0.6) + OtherSuns() + OtherLights();
                    vec3 leafFilter = ToLinear(rgb * vec3(1.1, 1.05, 0.55));
                    float glow = pow(clamp(-dot(ViewDirection, LightDirection), 0.0, 1.0), 3.0);
                    float passed = 0.5 * (0.3 + 0.35 * glow) * 2.4 * mix(0.35, 1.0, outer);
                    vec3 transmitted = leafFilter * LightColor * passed * Translucency * 0.9 * (shade + (1.0 - shade) * 0.3 * ao * leafFilter) * leafy;
                    // The leaves' waxy skin, as many leaves turned every way show it together: a little sky and a little sun, without colour of its own.
                    vec3 sheen = (Ambient * 0.021 * ao * ao + LightColor * shade * 0.009) * leafy;
                    dbgAlbedo = rgb; dbgMaterial = 1.0; dbgOcclusion = ao;
                    dbgTransmission = transmitted;
                    vec3 linear = (ToLinear(rgb) * light + dbgTransmission) * (1.0 - 0.4 * Wetness()) + sheen;
                    return vec4(ToSrgb(linear * WaterLight(WorldPosition.y)), 1.0);
                }
                """);
}
