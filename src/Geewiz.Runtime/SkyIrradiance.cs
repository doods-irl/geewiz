using System.Numerics;

namespace Geewiz;

/// <summary>
/// The light the sky sheds on a surface depending on which way it faces, as nine spherical-harmonic coefficients (a smooth function over the sphere: the sky's light from every direction,
/// projected onto the first three bands and turned into irradiance). A wall facing the sunset gets warm light and one facing away gets cool, a floor gets the ground's bounce, and a surface
/// tilted between them gets the blend: not one flat colour for everything above and one for below. This is the sky's own light only: no occlusion (that is ambient occlusion's job) and no
/// light bounced off the scene (that needs baked probes or lightmaps).
/// </summary>
public static class SkyIrradiance
{
    public const int Count = 9;

    // The real spherical harmonics up to band 2, with their constants (x, y, z of a unit direction).
    static readonly float[] BasisScale = [0.282095f, 0.488603f, 0.488603f, 0.488603f, 1.092548f, 1.092548f, 0.315392f, 1.092548f, 0.546274f];

    /// <summary>The constants of the first two: the one that is the same every way, and the one that grows with the height.</summary>
    internal static float Flat => BasisScale[0];
    internal static float Upwards => BasisScale[1];

    /// <summary>The nine basis functions at a unit direction.</summary>
    public static void Basis(Vector3 n, Span<float> y)
    {
        y[0] = BasisScale[0];
        y[1] = BasisScale[1] * n.Y;
        y[2] = BasisScale[2] * n.Z;
        y[3] = BasisScale[3] * n.X;
        y[4] = BasisScale[4] * n.X * n.Y;
        y[5] = BasisScale[5] * n.Y * n.Z;
        y[6] = BasisScale[6] * (3 * n.Z * n.Z - 1);
        y[7] = BasisScale[7] * n.X * n.Z;
        y[8] = BasisScale[8] * (n.X * n.X - n.Y * n.Y);
    }

    /// <summary>
    /// The ambient light for every direction a surface can face, from the light the sky sends from each direction (<paramref name="radiance"/>): sampled over the sphere (8 around by 12 up
    /// and down, equal areas), convolved with the cosine lobe a surface sees, and returned as coefficients that <see cref="Evaluate"/> turns into a colour. The result is scaled so that a
    /// surface facing straight up gets exactly <paramref name="up"/> (what the flat ambient gave it): the sky decides the variation, the settings decide the amount.
    /// </summary>
    public static Vector3[] Project(Func<Vector3, Vector3> radiance, Vector3 up)
    {
        const int around = 8, bands = 12;
        var directions = new Vector3[around * bands];
        var light = new Vector3[around * bands];
        for (var b = 0; b < bands; b++)
        {
            var cosine = 1 - (b + 0.5f) * 2 / bands;                 // equal areas: even steps of the height
            var sine = MathF.Sqrt(MathF.Max(1 - cosine * cosine, 0));
            for (var a = 0; a < around; a++)
            {
                var angle = (a + 0.5f + (b & 1) * 0.5f) * MathF.Tau / around;
                directions[b * around + a] = new Vector3(sine * MathF.Cos(angle), cosine, sine * MathF.Sin(angle));
                light[b * around + a] = radiance(directions[b * around + a]);
            }
        }
        var coefficients = ProjectSamples(directions, light);
        Scale(coefficients, AnchorScale(coefficients, up));
        return coefficients;
    }

    /// <summary>
    /// Raw coefficients from light seen along directions that cover the sphere evenly (<paramref name="directions"/> are unit vectors, each standing for an equal share of it): the light projected
    /// onto the nine functions and convolved with the cosine lobe (pi, 2pi/3, pi/4; halved for the flat model's convention that an overhead sky counts for about pi/2 of its radiance).
    /// </summary>
    public static Vector3[] ProjectSamples(ReadOnlySpan<Vector3> directions, ReadOnlySpan<Vector3> radiance)
    {
        var coefficients = new Vector3[Count];
        Span<float> y = stackalloc float[Count];
        var weight = 4 * MathF.PI / Math.Max(directions.Length, 1);
        for (var s = 0; s < directions.Length; s++)
        {
            Basis(directions[s], y);
            for (var i = 0; i < Count; i++) coefficients[i] += radiance[s] * (y[i] * weight);
        }
        for (var i = 0; i < Count; i++) coefficients[i] *= Band[i] / 2;
        return coefficients;
    }

    static readonly float[] Band = [MathF.PI, 2 * MathF.PI / 3, 2 * MathF.PI / 3, 2 * MathF.PI / 3, MathF.PI / 4, MathF.PI / 4, MathF.PI / 4, MathF.PI / 4, MathF.PI / 4];

    /// <summary>What to multiply raw coefficients by so that a surface facing straight up gets (in brightness) <paramref name="up"/>.</summary>
    public static float AnchorScale(ReadOnlySpan<Vector3> coefficients, Vector3 up)
    {
        var raw = Evaluate(coefficients, Vector3.UnitY);
        static float Luminance(Vector3 c) => 0.3f * c.X + 0.59f * c.Y + 0.11f * c.Z;
        return Luminance(raw) > 1e-6f ? Luminance(up) / Luminance(raw) : 1;
    }

    public static void Scale(Span<Vector3> coefficients, float factor)
    {
        for (var i = 0; i < coefficients.Length; i++) coefficients[i] *= factor;
    }

    /// <summary><paramref name="count"/> unit directions spread evenly over the sphere (a Fibonacci spiral): each stands for an equal share of it.</summary>
    public static Vector3[] EvenDirections(int count)
    {
        var directions = new Vector3[Math.Max(count, 1)];
        var golden = MathF.PI * (3 - MathF.Sqrt(5));
        for (var i = 0; i < directions.Length; i++)
        {
            var y = 1 - 2 * (i + 0.5f) / directions.Length;
            var r = MathF.Sqrt(MathF.Max(1 - y * y, 0));
            directions[i] = new Vector3(r * MathF.Cos(i * golden), y, r * MathF.Sin(i * golden));
        }
        return directions;
    }

    /// <summary>The ambient light on a surface facing <paramref name="normal"/> (a unit vector), never below zero.</summary>
    public static Vector3 Evaluate(ReadOnlySpan<Vector3> coefficients, Vector3 normal)
    {
        Span<float> y = stackalloc float[Count];
        Basis(normal, y);
        var sum = Vector3.Zero;
        for (var i = 0; i < Count; i++) sum += coefficients[i] * y[i];
        return Vector3.Max(sum, Vector3.Zero);
    }

    /// <summary>
    /// The coefficients with the basis constants folded in, so the shader can evaluate them with plain products of the normal's parts:
    /// <c>k0 + k1 y + k2 z + k3 x + k4 x y + k5 y z + k6 (3 z² − 1) + k7 x z + k8 (x² − y²)</c>.
    /// </summary>
    public static Vector3[] ForShader(ReadOnlySpan<Vector3> coefficients)
    {
        var k = new Vector3[Count];
        for (var i = 0; i < Count; i++) k[i] = coefficients[i] * BasisScale[i];
        return k;
    }

    /// <summary>The ambient light on a surface facing <paramref name="normal"/> (a unit vector) from coefficients with the basis constants folded in (<see cref="ForShader"/>), never below zero.</summary>
    public static Vector3 EvaluateFolded(ReadOnlySpan<Vector3> k, Vector3 n) =>
        Vector3.Max(k[0] + k[1] * n.Y + k[2] * n.Z + k[3] * n.X + k[4] * (n.X * n.Y) + k[5] * (n.Y * n.Z) + k[6] * (3 * n.Z * n.Z - 1) + k[7] * (n.X * n.Z) + k[8] * (n.X * n.X - n.Y * n.Y), Vector3.Zero);
}
