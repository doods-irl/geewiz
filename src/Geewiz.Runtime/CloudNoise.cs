using System.Numerics;

namespace Geewiz;

/// <summary>
/// The 3D noise volumetric clouds are made from: a cube of values that tiles in every direction, built once
/// (a fraction of a second) and kept. Its channels:
/// <list type="bullet">
/// <item>R, shape: billowy cells (inverted Worley noise) mixed with smooth Perlin noise: cloud puffs.</item>
/// <item>G, weather: large, smooth Perlin noise: where clouds gather and where the sky is clear.</item>
/// <item>B, detail: small Worley cells, to eat wispy edges into the puffs.</item>
/// </list>
/// The sky shader and the cloud shadows on the scene read the same texture, so shadows match the clouds.
/// </summary>
public static class CloudNoise
{
    public const int Size = 64;

    static readonly Lazy<byte[]> Cached = new(() => Generate(Size));

    /// <summary>RGBA bytes, x fastest, then y, then z.</summary>
    public static byte[] Texture => Cached.Value;

    public static byte[] Generate(int size)
    {
        var data = new byte[size * size * size * 4];
        Parallel.For(0, size, z =>
        {
            for (var y = 0; y < size; y++)
                for (var x = 0; x < size; x++)
                {
                    var p = new Vector3(x, y, z) / size; // 0..1, tiling
                    var (r, g, b) = Sample(p);
                    var i = ((z * size + y) * size + x) * 4;
                    data[i] = ToByte(r);
                    data[i + 1] = ToByte(g);
                    data[i + 2] = ToByte(b);
                    data[i + 3] = 255;
                }
        });
        return data;
    }

    static byte ToByte(float v) => (byte)Math.Clamp((int)MathF.Round(v * 255), 0, 255);

    /// <summary>The three channels at a point in the tile (0..1 on each axis).</summary>
    public static (float Shape, float Weather, float Detail) Sample(Vector3 p)
    {
        var w4 = Worley(p, 4);
        var w8 = Worley(p, 8);
        var w16 = Worley(p, 16);
        var billows = w4 * 0.625f + w8 * 0.25f + w16 * 0.125f;
        var perlin = Fbm(p, 4, 3);
        var shape = Math.Clamp(billows * 0.75f + perlin * 0.45f - 0.12f, 0, 1);
        var weather = Math.Clamp(Fbm(p, 2, 3) * 1.2f - 0.1f, 0, 1);
        var detail = Math.Clamp(w8 * 0.5f + w16 * 0.3f + Worley(p, 32) * 0.2f, 0, 1);
        return (shape, weather, detail);
    }

    // ---------------------------------------------------------------- noise that tiles

    static uint Hash(int x, int y, int z, uint seed)
    {
        var h = (uint)x * 0x8da6b343u ^ (uint)y * 0xd8163841u ^ (uint)z * 0xcb1ab31fu ^ seed * 0x165667b1u;
        h ^= h >> 13;
        h *= 0x5bd1e995u;
        h ^= h >> 15;
        return h;
    }

    static float Random01(int x, int y, int z, uint seed) => (Hash(x, y, z, seed) & 0xffffff) / (float)0xffffff;

    static int Wrap(int i, int period) => ((i % period) + period) % period;

    /// <summary>Inverted Worley noise: 1 at the middle of each cell's random point, falling to 0 between them.</summary>
    static float Worley(Vector3 p, int cells)
    {
        var q = p * cells;
        var (cx, cy, cz) = ((int)MathF.Floor(q.X), (int)MathF.Floor(q.Y), (int)MathF.Floor(q.Z));
        var nearest = float.MaxValue;
        for (var dz = -1; dz <= 1; dz++)
            for (var dy = -1; dy <= 1; dy++)
                for (var dx = -1; dx <= 1; dx++)
                {
                    var (x, y, z) = (cx + dx, cy + dy, cz + dz);
                    var (wx, wy, wz) = (Wrap(x, cells), Wrap(y, cells), Wrap(z, cells));
                    var point = new Vector3(x + Random01(wx, wy, wz, 1), y + Random01(wx, wy, wz, 2), z + Random01(wx, wy, wz, 3));
                    nearest = MathF.Min(nearest, Vector3.DistanceSquared(point, q));
                }
        return Math.Clamp(1 - MathF.Sqrt(nearest), 0, 1);
    }

    static Vector3 Gradient(int x, int y, int z, int period)
    {
        var h = Hash(Wrap(x, period), Wrap(y, period), Wrap(z, period), 7);
        var theta = (h & 0xffff) / 65535f * MathF.Tau;
        var u = ((h >> 16) & 0xffff) / 65535f * 2 - 1;
        var s = MathF.Sqrt(1 - u * u);
        return new Vector3(s * MathF.Cos(theta), s * MathF.Sin(theta), u);
    }

    static float Fade(float t) => t * t * t * (t * (t * 6 - 15) + 10);

    /// <summary>Perlin noise repeating every <paramref name="period"/> cells, about −1..1.</summary>
    static float Perlin(Vector3 q, int period)
    {
        var (x0, y0, z0) = ((int)MathF.Floor(q.X), (int)MathF.Floor(q.Y), (int)MathF.Floor(q.Z));
        var f = q - new Vector3(x0, y0, z0);
        var (u, v, w) = (Fade(f.X), Fade(f.Y), Fade(f.Z));
        float Corner(int dx, int dy, int dz) => Vector3.Dot(Gradient(x0 + dx, y0 + dy, z0 + dz, period), f - new Vector3(dx, dy, dz));
        var x00 = float.Lerp(Corner(0, 0, 0), Corner(1, 0, 0), u);
        var x10 = float.Lerp(Corner(0, 1, 0), Corner(1, 1, 0), u);
        var x01 = float.Lerp(Corner(0, 0, 1), Corner(1, 0, 1), u);
        var x11 = float.Lerp(Corner(0, 1, 1), Corner(1, 1, 1), u);
        return float.Lerp(float.Lerp(x00, x10, v), float.Lerp(x01, x11, v), w);
    }

    /// <summary>Several octaves of tiling Perlin noise, 0..1.</summary>
    static float Fbm(Vector3 p, int frequency, int octaves)
    {
        float sum = 0, amplitude = 0.5f, total = 0;
        for (var o = 0; o < octaves; o++)
        {
            sum += Perlin(p * frequency, frequency) * amplitude;
            total += amplitude;
            frequency *= 2;
            amplitude *= 0.5f;
        }
        return Math.Clamp(sum / total * 0.9f + 0.5f, 0, 1);
    }
}
