using System.Numerics;

namespace Geewiz;

/// <summary>
/// The fast Fourier transform: turns a signal into its frequencies and back. Used for ocean waves, filtering and blurring height fields,
/// convolution, and synthesising noise with a chosen spectrum. Sizes must be powers of two (see <see cref="NextPowerOfTwo"/>).
/// </summary>
public static class Fft
{
    public static bool IsPowerOfTwo(int n) => n > 0 && (n & (n - 1)) == 0;

    public static int NextPowerOfTwo(int n)
    {
        var p = 1;
        while (p < n) p <<= 1;
        return p;
    }

    /// <summary>In-place forward transform (time to frequency).</summary>
    public static void Forward(Span<Complex> data) => Transform(data, inverse: false);

    /// <summary>In-place inverse transform (frequency to time), scaled so that Inverse(Forward(x)) = x.</summary>
    public static void Inverse(Span<Complex> data)
    {
        Transform(data, inverse: true);
        var scale = 1.0 / data.Length;
        for (var i = 0; i < data.Length; i++) data[i] *= scale;
    }

    static void Transform(Span<Complex> data, bool inverse)
    {
        var n = data.Length;
        if (n <= 1) return;
        if (!IsPowerOfTwo(n)) throw new ArgumentException("An FFT needs a power-of-two length.", nameof(data));
        for (int i = 1, j = 0; i < n; i++)
        {
            var bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j) (data[i], data[j]) = (data[j], data[i]);
        }
        for (var length = 2; length <= n; length <<= 1)
        {
            var angle = 2 * Math.PI / length * (inverse ? 1 : -1);
            var step = new Complex(Math.Cos(angle), Math.Sin(angle));
            for (var start = 0; start < n; start += length)
            {
                var w = Complex.One;
                for (var k = 0; k < length / 2; k++)
                {
                    var even = data[start + k];
                    var odd = data[start + k + length / 2] * w;
                    data[start + k] = even + odd;
                    data[start + k + length / 2] = even - odd;
                    w *= step;
                }
            }
        }
    }

    /// <summary>In-place 2D forward transform of a row-major width × height grid (both powers of two).</summary>
    public static void Forward2D(Complex[] data, int width, int height) => Transform2D(data, width, height, inverse: false);

    /// <summary>In-place 2D inverse transform (scaled).</summary>
    public static void Inverse2D(Complex[] data, int width, int height) => Transform2D(data, width, height, inverse: true);

    static void Transform2D(Complex[] data, int width, int height, bool inverse)
    {
        if (data.Length != width * height) throw new ArgumentException("The grid doesn't match its size.", nameof(data));
        for (var y = 0; y < height; y++) Run(data.AsSpan(y * width, width), inverse);
        var column = new Complex[height];
        for (var x = 0; x < width; x++)
        {
            for (var y = 0; y < height; y++) column[y] = data[y * width + x];
            Run(column, inverse);
            for (var y = 0; y < height; y++) data[y * width + x] = column[y];
        }

        static void Run(Span<Complex> line, bool inverse) { if (inverse) Inverse(line); else Forward(line); }
    }
}
