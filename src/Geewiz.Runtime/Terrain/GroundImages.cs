using System.IO.Compression;
using System.Numerics;

namespace Geewiz;

/// <summary>
/// Ground worked out rather than photographed: sand, silt and snow, with stand-ins for the rest where there are no scans. Each is a colour and a normal map that repeat without a seam,
/// and <see cref="SavePng"/> puts them in a project as ordinary images to edit or replace.
/// </summary>
public static class GroundImages
{
    public enum Kind { Sand, Silt, Snow, Grass, Rock, Gravel, Litter }

    /// <summary>Makes a kind of ground, <paramref name="side"/> pixels square.</summary>
    public static (Texture Colour, Texture Normal) Make(Kind kind, int side = 1024, int seed = 1)
    {
        var noise = new NoiseSource(seed * 31 + (int)kind);
        var height = new float[side * side];
        var tone = new float[side * side];

        // Noise that repeats over the picture: cells is how many lumps fit across it.
        float Lumps(float u, float v, int cells, float z) => noise.PerlinTiled(u * cells, v * cells, z, cells);
        float Many(float u, float v, int cells, float z, int octaves, float gain = .5f)
        {
            var (sum, strength) = (0f, 1f);
            for (var o = 0; o < octaves; o++, cells *= 2, strength *= gain) sum += Lumps(u, v, cells, z + o * 7.3f) * strength;
            return sum;
        }
        // Scattered points, one to a cell: the distance to the nearest and the next, and the nearest's own number. Wraps with the picture.
        (float Near, float Next, float Own) Scatter(float u, float v, int cells, uint salt)
        {
            float x = u * cells, y = v * cells;
            int cx = (int)MathF.Floor(x), cy = (int)MathF.Floor(y);
            var (near, next, own) = (9f, 9f, 0f);
            for (var j = -1; j <= 1; j++)
                for (var i = -1; i <= 1; i++)
                {
                    int wx = ((cx + i) % cells + cells) % cells, wy = ((cy + j) % cells + cells) % cells;
                    float px = cx + i + .15f + .7f * Hashing.Hash01(wx, wy, 1, salt) - x, py = cy + j + .15f + .7f * Hashing.Hash01(wx, wy, 2, salt) - y;
                    var d = MathF.Sqrt(px * px + py * py);
                    if (d < near) { next = near; near = d; own = Hashing.Hash01(wx, wy, 3, salt); }
                    else if (d < next) next = d;
                }
            return (near, next, own);
        }

        Jobs.ParallelFor(0, side, y =>
        {
            for (var x = 0; x < side; x++)
            {
                float u = x / (float)side, v = y / (float)side, h, t;
                switch (kind)
                {
                    case Kind.Sand:
                    {
                        // Wind ripples that wander and fork, and grains.
                        var bend = Many(u, v, 3, 0, 3) * 1.5f;
                        var phase = (v * 17 + bend) * MathF.Tau;
                        var ripple = .5f + .5f * MathF.Sin(phase + .55f * MathF.Sin(phase));
                        var strength = .35f + .5f * Maths.SmoothStep(-.3f, .3f, Many(u, v, 2, 40, 2));
                        var grain = Lumps(u, v, 512, 9) + .7f * Lumps(u, v, 256, 11);
                        h = ripple * strength * .8f + grain * .12f + Many(u, v, 6, 21, 4) * .4f;
                        t = grain * .5f + Many(u, v, 5, 60, 3) * .35f + ripple * .12f;
                        break;
                    }
                    case Kind.Silt:
                    {
                        // Mud that has dried a little: smooth plates with hairline cracks in the drier patches, and crumbs.
                        var warp = Many(u, v, 8, 3, 3) * .035f;
                        var plate = Scatter(u + warp, v - warp, 13, 5);
                        var crack = 1 - Maths.SmoothStep(.01f, .07f, plate.Next - plate.Near);
                        var parched = Maths.SmoothStep(-.05f, .3f, Many(u, v, 3, 50, 3));
                        var crumb = Scatter(u, v, 70, 6);
                        h = Many(u, v, 5, 12, 5) * .7f - crack * parched * .75f + (1 - Maths.SmoothStep(.1f, .42f, crumb.Near)) * (crumb.Own > .72f ? .3f : 0) + Lumps(u, v, 400, 4) * .06f;
                        t = Many(u, v, 4, 70, 4) * .7f - crack * parched * .5f + (plate.Own - .5f) * .18f * parched;
                        break;
                    }
                    case Kind.Snow:
                        h = Many(u, v, 3, 0, 5, .45f) * .9f + Lumps(u, v, 380, 3) * .07f;
                        t = Many(u, v, 4, 9, 3) * .3f + Lumps(u, v, 480, 6) * .25f;
                        break;
                    case Kind.Rock:
                    {
                        var big = Scatter(u + Many(u, v, 6, 1, 3) * .06f, v + Many(u, v, 6, 2, 3) * .06f, 6, 8);
                        h = MathF.Min(1, (big.Next - big.Near) * 2.4f) * .7f + Many(u, v, 6, 3, 7, .6f) * .9f + big.Own * .3f;
                        t = Many(u, v, 5, 20, 6, .6f) + (big.Own - .5f) * .3f;
                        break;
                    }
                    case Kind.Gravel:
                    {
                        // Stones of three sizes, the larger lying on the smaller.
                        h = Lumps(u, v, 300, 2) * .08f;
                        t = 0;
                        foreach (var (cells, size, salt) in ((int, float, uint)[])[(64, .3f, 11), (34, .55f, 12), (17, 1f, 13)])
                        {
                            var stone = Scatter(u + Lumps(u, v, cells, 4) * .2f / cells, v + Lumps(u, v, cells, 6) * .2f / cells, cells, salt);
                            var dome = 1 - stone.Near / (.3f + .2f * stone.Own);
                            if (dome <= 0 || cells == 17 && stone.Own < .45f) continue;
                            var top = MathF.Sqrt(dome) * size;
                            if (top > h) (h, t) = (top, (stone.Own - .5f) * 1.3f + Lumps(u, v, 128, 9) * .3f);
                        }
                        break;
                    }
                    default:
                        // Tufts and scraps.
                        h = Many(u, v, 20, 0, 5, .7f) + .4f * Lumps(u, v, 300, 8);
                        t = Many(u, v, 14, 30, 5, .7f);
                        break;
                }
                (height[y * side + x], tone[y * side + x]) = (h, t);
            }
        });

        var (low, high, depth) = kind switch
        {
            Kind.Sand => (new Vector3(.56f, .47f, .33f), new Vector3(.83f, .74f, .56f), 2.2f),
            Kind.Silt => (new Vector3(.2f, .155f, .11f), new Vector3(.47f, .39f, .29f), 5f),
            Kind.Snow => (new Vector3(.8f, .85f, .92f), new Vector3(.97f, .98f, 1f), 3.5f),
            Kind.Rock => (new Vector3(.2f, .19f, .18f), new Vector3(.6f, .57f, .53f), 7f),
            Kind.Gravel => (new Vector3(.2f, .19f, .17f), new Vector3(.66f, .63f, .57f), 9f),
            Kind.Litter => (new Vector3(.1f, .08f, .05f), new Vector3(.4f, .3f, .17f), 5f),
            _ => (new Vector3(.1f, .14f, .05f), new Vector3(.38f, .45f, .2f), 5f),
        };
        var (colour, normal) = (new byte[side * side * 4], new byte[side * side * 4]);
        Jobs.ParallelFor(0, side, y =>
        {
            float At(int px, int py) => height[(py + side) % side * side + (px + side) % side];
            for (var x = 0; x < side; x++)
            {
                var i = y * side + x;
                // Hollows are darker than what stands up out of them.
                var c = Vector3.Lerp(low, high, Math.Clamp(.5f + tone[i] * .55f + height[i] * .28f, 0, 1));
                var n = Vector3.Normalize(new((At(x - 1, y) - At(x + 1, y)) * depth, (At(x, y + 1) - At(x, y - 1)) * depth, 1));
                Put(colour, i, c);
                Put(normal, i, n * .5f + new Vector3(.5f));
            }
        });
        static void Put(byte[] pixels, int i, Vector3 c)
        {
            for (var k = 0; k < 3; k++) pixels[i * 4 + k] = (byte)Math.Clamp(MathF.Round(c[k] * 255), 0, 255);
            pixels[i * 4 + 3] = 255;
        }
        return (new Texture(kind.ToString(), side, side, colour), new Texture(kind + " Normal", side, side, normal));
    }

    /// <summary>Writes an image as a PNG, with its alpha if any of it is see-through.</summary>
    public static void SavePng(Texture image, string path)
    {
        var channels = image.HasAlpha ? 4 : 3;
        var raw = new byte[image.Height * (1 + image.Width * channels)];
        for (var y = 0; y < image.Height; y++)
        {
            // Each byte as its difference from the pixel to the left, which packs much smaller.
            var row = y * (1 + image.Width * channels);
            raw[row] = 1;
            for (var x = 0; x < image.Width; x++)
                for (var c = 0; c < channels; c++)
                {
                    var at = (y * image.Width + x) * 4 + c;
                    raw[row + 1 + x * channels + c] = (byte)(image.Pixels[at] - (x > 0 ? image.Pixels[at - 4] : 0));
                }
        }
        using var packed = new MemoryStream();
        using (var z = new ZLibStream(packed, CompressionLevel.Optimal, leaveOpen: true)) z.Write(raw);
        using var file = File.Create(path);
        file.Write([0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10]);
        void Chunk(string kind, ReadOnlySpan<byte> data)
        {
            Span<byte> four = stackalloc byte[4];
            System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(four, data.Length);
            file.Write(four);
            var body = new byte[4 + data.Length];
            System.Text.Encoding.ASCII.GetBytes(kind, body);
            data.CopyTo(body.AsSpan(4));
            file.Write(body);
            var crc = 0xffffffffu;
            foreach (var b in body)
            {
                crc ^= b;
                for (var k = 0; k < 8; k++) crc = (crc & 1) != 0 ? crc >> 1 ^ 0xedb88320u : crc >> 1;
            }
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(four, ~crc);
            file.Write(four);
        }
        var header = new byte[13];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(header, image.Width);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), image.Height);
        (header[8], header[9]) = (8, (byte)(channels == 4 ? 6 : 2));
        Chunk("IHDR", header);
        Chunk("IDAT", packed.ToArray());
        Chunk("IEND", []);
    }
}
