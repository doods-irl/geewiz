using System.Numerics;

namespace Geewiz;

/// <summary>The nearest cell points of Worley (cellular) noise: distances to the closest and second-closest, and which cell was closest.</summary>
public readonly record struct CellularSample(float F1, float F2, uint Cell)
{
    /// <summary>Cell edges (F2 − F1: 0 on the borders between cells), good for cracks, scales and stone.</summary>
    public float Edge => F2 - F1;
}

/// <summary>
/// Seeded coherent noise: smooth random fields for terrain, clouds, wind, wobble and textures. Different seeds give different worlds; the same seed
/// gives the same one everywhere. Everything is thread-safe (no shared state), so heights and masks can be generated in parallel with <see cref="Jobs"/>.
/// Values are about −1..1 unless noted. For the simple unseeded version see <see cref="Noise"/>.
/// </summary>
public sealed class NoiseSource(int seed = 0)
{
    public int Seed { get; } = seed;
    readonly uint _seed = Hashing.Mix((uint)seed + 0x6a09e667U);

    static float Fade(float t) => t * t * t * (t * (t * 6 - 15) + 10);
    static float Lerp(float a, float b, float t) => a + (b - a) * t;

    // The twelve edge directions of a cube (Perlin's improved gradients).
    static float Grad(uint hash, float x, float y, float z)
    {
        switch (hash % 12)
        {
            case 0: return x + y;
            case 1: return -x + y;
            case 2: return x - y;
            case 3: return -x - y;
            case 4: return x + z;
            case 5: return -x + z;
            case 6: return x - z;
            case 7: return -x - z;
            case 8: return y + z;
            case 9: return -y + z;
            case 10: return y - z;
            default: return -y - z;
        }
    }

    // ---------------------------------------------------------------- basis noises

    /// <summary>Smooth value noise: random values on a grid, blended. Softer and blobbier than gradient noise.</summary>
    public float Value(float x, float y = 0, float z = 0)
    {
        int xi = (int)MathF.Floor(x), yi = (int)MathF.Floor(y), zi = (int)MathF.Floor(z);
        float u = Fade(x - xi), v = Fade(y - yi), w = Fade(z - zi);
        float V(int dx, int dy, int dz) => Hashing.Signed(xi + dx, yi + dy, zi + dz, _seed);
        return Lerp(Lerp(Lerp(V(0, 0, 0), V(1, 0, 0), u), Lerp(V(0, 1, 0), V(1, 1, 0), u), v),
                    Lerp(Lerp(V(0, 0, 1), V(1, 0, 1), u), Lerp(V(0, 1, 1), V(1, 1, 1), u), v), w);
    }

    /// <summary>Classic gradient (Perlin) noise.</summary>
    public float Perlin(float x, float y = 0, float z = 0) => PerlinCore(x, y, z, 0);

    /// <summary>Perlin noise that repeats exactly every <paramref name="period"/> cells in x, y and z, for seamless textures and wrapping worlds.</summary>
    public float PerlinTiled(float x, float y, float z, int period) => PerlinCore(x, y, z, Math.Max(1, period));

    float PerlinCore(float x, float y, float z, int period)
    {
        int xi = (int)MathF.Floor(x), yi = (int)MathF.Floor(y), zi = (int)MathF.Floor(z);
        float fx = x - xi, fy = y - yi, fz = z - zi;
        float u = Fade(fx), v = Fade(fy), w = Fade(fz);
        int Wrap(int c) => period == 0 ? c : ((c % period) + period) % period;
        float G(int dx, int dy, int dz) => Grad(Hashing.Hash(Wrap(xi + dx), Wrap(yi + dy), Wrap(zi + dz), _seed), fx - dx, fy - dy, fz - dz);
        return Lerp(Lerp(Lerp(G(0, 0, 0), G(1, 0, 0), u), Lerp(G(0, 1, 0), G(1, 1, 0), u), v),
                    Lerp(Lerp(G(0, 0, 1), G(1, 0, 1), u), Lerp(G(0, 1, 1), G(1, 1, 1), u), v), w);
    }

    static readonly (float X, float Y)[] Gradients2 =
    [
        (1, 1), (-1, 1), (1, -1), (-1, -1), (1, 0), (-1, 0), (0, 1), (0, -1),
    ];

    /// <summary>2D simplex noise: like Perlin but without its grid-aligned look, and cheaper at high dimensions.</summary>
    public float Simplex(float x, float y)
    {
        const float F2 = 0.3660254f, G2 = 0.21132487f;
        var s = (x + y) * F2;
        int i = (int)MathF.Floor(x + s), j = (int)MathF.Floor(y + s);
        var t = (i + j) * G2;
        float x0 = x - (i - t), y0 = y - (j - t);
        int i1 = x0 > y0 ? 1 : 0, j1 = x0 > y0 ? 0 : 1;
        float x1 = x0 - i1 + G2, y1 = y0 - j1 + G2, x2 = x0 - 1 + 2 * G2, y2 = y0 - 1 + 2 * G2;
        float Corner(int ci, int cj, float dx, float dy)
        {
            var falloff = 0.5f - dx * dx - dy * dy;
            if (falloff < 0) return 0;
            var (gx, gy) = Gradients2[Hashing.Hash(ci, cj, 0, _seed) & 7];
            falloff *= falloff;
            return falloff * falloff * (gx * dx + gy * dy);
        }
        return 70.0f * (Corner(i, j, x0, y0) + Corner(i + i1, j + j1, x1, y1) + Corner(i + 1, j + 1, x2, y2));
    }

    /// <summary>3D simplex noise.</summary>
    public float Simplex(float x, float y, float z)
    {
        const float F3 = 1f / 3f, G3 = 1f / 6f;
        var s = (x + y + z) * F3;
        int i = (int)MathF.Floor(x + s), j = (int)MathF.Floor(y + s), k = (int)MathF.Floor(z + s);
        var t = (i + j + k) * G3;
        float x0 = x - (i - t), y0 = y - (j - t), z0 = z - (k - t);
        int i1, j1, k1, i2, j2, k2;
        if (x0 >= y0)
        {
            if (y0 >= z0) (i1, j1, k1, i2, j2, k2) = (1, 0, 0, 1, 1, 0);
            else if (x0 >= z0) (i1, j1, k1, i2, j2, k2) = (1, 0, 0, 1, 0, 1);
            else (i1, j1, k1, i2, j2, k2) = (0, 0, 1, 1, 0, 1);
        }
        else
        {
            if (y0 < z0) (i1, j1, k1, i2, j2, k2) = (0, 0, 1, 0, 1, 1);
            else if (x0 < z0) (i1, j1, k1, i2, j2, k2) = (0, 1, 0, 0, 1, 1);
            else (i1, j1, k1, i2, j2, k2) = (0, 1, 0, 1, 1, 0);
        }
        float Corner(int ci, int cj, int ck, float dx, float dy, float dz)
        {
            var falloff = 0.6f - dx * dx - dy * dy - dz * dz;
            if (falloff < 0) return 0;
            falloff *= falloff;
            return falloff * falloff * Grad(Hashing.Hash(ci, cj, ck, _seed), dx, dy, dz);
        }
        return 32.0f * (Corner(i, j, k, x0, y0, z0) + Corner(i + i1, j + j1, k + k1, x0 - i1 + G3, y0 - j1 + G3, z0 - k1 + G3)
            + Corner(i + i2, j + j2, k + k2, x0 - i2 + 2 * G3, y0 - j2 + 2 * G3, z0 - k2 + 2 * G3)
            + Corner(i + 1, j + 1, k + 1, x0 - 1 + 3 * G3, y0 - 1 + 3 * G3, z0 - 1 + 3 * G3));
    }

    /// <summary>Worley (cellular) noise: distances to scattered feature points, one per cell. <c>F1</c> makes bubbles and craters; <c>Edge</c> makes cracks and scales.</summary>
    public CellularSample Cellular(float x, float y = 0, float z = 0, float jitter = 1)
    {
        int xi = (int)MathF.Floor(x), yi = (int)MathF.Floor(y), zi = (int)MathF.Floor(z);
        float best = float.MaxValue, second = float.MaxValue;
        uint cell = 0;
        for (var dz = -1; dz <= 1; dz++)
            for (var dy = -1; dy <= 1; dy++)
                for (var dx = -1; dx <= 1; dx++)
                {
                    int cx = xi + dx, cy = yi + dy, cz = zi + dz;
                    var h = Hashing.Hash(cx, cy, cz, _seed);
                    var point = new Vector3(cx + .5f + (Hashing.Unit(Hashing.Mix(h + 1)) - .5f) * jitter, cy + .5f + (Hashing.Unit(Hashing.Mix(h + 2)) - .5f) * jitter,
                        cz + .5f + (Hashing.Unit(Hashing.Mix(h + 3)) - .5f) * jitter);
                    var d = Vector3.Distance(point, new Vector3(x, y, z));
                    if (d < best) { second = best; best = d; cell = h; }
                    else if (d < second) second = d;
                }
        return new CellularSample(best, second, cell);
    }

    // ---------------------------------------------------------------- layering

    /// <summary>Layers of a noise at rising frequency and falling strength: natural detail at every scale. The result is normalised to about −1..1.</summary>
    public float Fractal(Func<float, float, float, float> basis, float x, float y, float z, int octaves, float lacunarity, float gain)
    {
        float sum = 0, amplitude = 1, frequency = 1, total = 0;
        for (var i = 0; i < Math.Clamp(octaves, 1, 16); i++)
        {
            sum += basis(x * frequency, y * frequency, z * frequency) * amplitude;
            total += amplitude;
            amplitude *= gain;
            frequency *= lacunarity;
        }
        return sum / total;
    }

    /// <summary>Fractal Brownian motion: layered Perlin noise (hills, clouds).</summary>
    public float Fbm(float x, float y = 0, float z = 0, int octaves = 5, float lacunarity = 2, float gain = .5f) =>
        Fractal(Perlin, x, y, z, octaves, lacunarity, gain);

    /// <summary>Layered noise folded into sharp ridges (mountain ranges, veins, lightning), 0..1.</summary>
    public float Ridged(float x, float y = 0, float z = 0, int octaves = 5, float lacunarity = 2, float gain = .5f)
    {
        float sum = 0, amplitude = 1, frequency = 1, total = 0, weight = 1;
        for (var i = 0; i < Math.Clamp(octaves, 1, 16); i++)
        {
            var signal = 1 - MathF.Abs(Perlin(x * frequency, y * frequency, z * frequency));
            signal *= signal * weight;
            weight = Math.Clamp(signal * 2, 0, 1); // detail piles up on the ridges and stays out of the valleys
            sum += signal * amplitude;
            total += amplitude;
            amplitude *= gain;
            frequency *= lacunarity;
        }
        return sum / total;
    }

    /// <summary>Layered noise with soft creases (billowy clouds, rolling dunes), 0..1.</summary>
    public float Billow(float x, float y = 0, float z = 0, int octaves = 5, float lacunarity = 2, float gain = .5f) =>
        Fractal((a, b, c) => MathF.Abs(Perlin(a, b, c)) * 2 - 1, x, y, z, octaves, lacunarity, gain) * .5f + .5f;

    /// <summary>Fbm sampled through a second noise that bends the coordinates: swirling, marbled, eroded-looking shapes. <paramref name="strength"/> is how far it bends, in noise cells.</summary>
    public float Warped(float x, float y, float strength = 1.5f, int octaves = 4)
    {
        var qx = Fbm(x, y, 0, octaves);
        var qy = Fbm(x + 5.2f, y + 1.3f, 0, octaves);
        return Fbm(x + strength * qx, y + strength * qy, 0, octaves);
    }

    /// <summary>A smooth random direction field, for wind and flow: the x and y of this are two uncorrelated noises.</summary>
    public Vector2 Curl(float x, float y, float epsilon = .01f)
    {
        var dx = (Perlin(x, y + epsilon) - Perlin(x, y - epsilon)) / (2 * epsilon);
        var dy = (Perlin(x + epsilon, y) - Perlin(x - epsilon, y)) / (2 * epsilon);
        return new Vector2(dx, -dy); // divergence-free: swirls without sources or sinks
    }
}
