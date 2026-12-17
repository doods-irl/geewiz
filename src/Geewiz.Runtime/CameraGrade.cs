using System.Globalization;
using System.Numerics;

namespace Geewiz;

/// <summary>
/// How the camera writes its picture. Standard shapes the light with the tone curve for the screen. A log profile records it flat, the way a cinema camera does:
/// every stop of light gets the same share of the signal, so shadows and highlights both keep their detail for grading, and a LUT made for that camera's log turns
/// it into a finished picture.
/// </summary>
public enum PictureProfile
{
    /// <summary>The tone curve (the volume's Tonemapping) makes the picture for the screen.</summary>
    Standard,
    /// <summary>ARRI LogC3 (EI 800) in ARRI Wide Gamut 3: for LUTs made for ALEXA footage.</summary>
    LogC3,
    /// <summary>Sony S-Log3 in S-Gamut3.Cine: for LUTs made for Sony footage.</summary>
    SLog3,
    /// <summary>ACEScct in ACES AP1: for LUTs made for ACES pipelines.</summary>
    AcesCct,
}

/// <summary>
/// A camera's picture profile, LUT and grade, as the renderer needs them (see <see cref="Camera"/>). The grade works on the scene's light before the profile and LUT,
/// as a colourist grades log footage before the LUT turns it into a picture: white balance, contrast and saturation, and shadows and highlights raised or sunk in
/// stops and tinted.
/// </summary>
public sealed record CameraGrade
{
    public PictureProfile Profile { get; init; }
    /// <summary>A .cube file (or a lookup strip image), by project path.</summary>
    public string? Lut { get; init; }
    public float LutAmount { get; init; } = 1;
    /// <summary>−100 cooler .. 100 warmer; −100 green .. 100 magenta.</summary>
    public float Temperature { get; init; }
    public float Tint { get; init; }
    /// <summary>−1..1: how far each stop moves away from (+) or towards (−) middle grey.</summary>
    public float Contrast { get; init; }
    /// <summary>−1 grey .. 1 twice as vivid.</summary>
    public float Saturation { get; init; }
    /// <summary>Stops: what is darker than middle grey sinks (−) or lifts (+); what is brighter than it, the same for highlights.</summary>
    public float Shadows { get; init; }
    public float Highlights { get; init; }
    /// <summary>Colours laid over the shadows and the highlights (white: none); their brightness is kept out, so they tint without darkening.</summary>
    public Vector4 ShadowColor { get; init; } = Vector4.One;
    public Vector4 HighlightColor { get; init; } = Vector4.One;

    /// <summary>Changes nothing.</summary>
    public bool IsNeutral => Profile == PictureProfile.Standard && (string.IsNullOrEmpty(Lut) || LutAmount <= 0) && Temperature == 0 && Tint == 0 && Contrast == 0
        && Saturation == 0 && Shadows == 0 && Highlights == 0 && ShadowColor == Vector4.One && HighlightColor == Vector4.One;

    /// <summary>White balance as a multiplier per colour (as <see cref="PostSettings.WhiteBalance"/>).</summary>
    public Vector3 Balance
    {
        get
        {
            var (t, g) = (Math.Clamp(Temperature, -100, 100) / 100f, Math.Clamp(Tint, -100, 100) / 100f);
            return new Vector3(1 + 0.25f * t + 0.1f * g, 1 - 0.15f * g, 1 - 0.25f * t + 0.1f * g);
        }
    }

    /// <summary>A tint colour with its brightness taken out (white for black), so it shifts hue without darkening.</summary>
    public static Vector3 Hue(Vector4 colour)
    {
        var c = new Vector3(colour.X, colour.Y, colour.Z);
        var y = Vector3.Dot(c, new Vector3(0.2126f, 0.7152f, 0.0722f));
        return y > 1e-4f ? c / y : Vector3.One;
    }

    /// <summary>The grade applied to one colour of scene light (linear, exposed), as the shader does it: for tests and the inspector.</summary>
    public Vector3 Apply(Vector3 c)
    {
        var luma = new Vector3(0.2126f, 0.7152f, 0.0722f);
        c *= Balance;
        var ev = MathF.Log2(MathF.Max(Vector3.Dot(c, luma), 1e-6f) / 0.18f);
        var (shadow, highlight) = (ShadowWeight(ev), HighlightWeight(ev));
        c *= MathF.Pow(2, Shadows * shadow + Highlights * highlight);
        c *= Vector3.Lerp(Vector3.One, Hue(ShadowColor), shadow) * Vector3.Lerp(Vector3.One, Hue(HighlightColor), highlight);
        var y = MathF.Max(Vector3.Dot(c, luma), 1e-6f);
        c *= MathF.Pow(y / 0.18f, Contrast);
        y = Vector3.Dot(c, luma);
        return Vector3.Max(Vector3.Lerp(new Vector3(y), c, 1 + Saturation), Vector3.Zero);
    }

    /// <summary>How much of a colour, this many stops from middle grey, counts as shadow: all of it from 4 stops under, none from grey up.</summary>
    public static float ShadowWeight(float ev) => 1 - Maths.SmoothStep(-4, 0, ev);
    /// <summary>How much counts as highlight: none at grey, all from 3 stops over.</summary>
    public static float HighlightWeight(float ev) => Maths.SmoothStep(0, 3, ev);
}

/// <summary>The log encodings and colour gamuts of <see cref="PictureProfile"/>, from their makers' published formulas and primaries.</summary>
public static class LogProfiles
{
    /// <summary>Linear light (scene-referred, 0.18 middle grey) to the profile's log signal (0..1).</summary>
    public static float Encode(PictureProfile profile, float x) => profile switch
    {
        PictureProfile.LogC3 => x > 0.010591f ? 0.247190f * MathF.Log10(5.555556f * x + 0.052272f) + 0.385537f : 5.367655f * x + 0.092809f,
        PictureProfile.SLog3 => x >= 0.01125f ? (420f + MathF.Log10((x + 0.01f) / 0.19f) * 261.5f) / 1023f : (x * (171.2102946929f - 95f) / 0.01125f + 95f) / 1023f,
        PictureProfile.AcesCct => x <= 0.0078125f ? 10.5402377416545f * x + 0.0729055341958355f : (MathF.Log2(x) + 9.72f) / 17.52f,
        _ => x,
    };

    /// <summary>The profile's code in the shader (0 for Standard).</summary>
    public static int Code(PictureProfile profile) => (int)profile;

    /// <summary>Rec. 709 / sRGB linear to the profile's gamut, as rows (Bradford-adapted to the gamut's white where it differs from D65).</summary>
    public static Matrix4x4 FromRec709(PictureProfile profile)
    {
        var d65 = new Vector2(0.3127f, 0.3290f);
        var (r, g, b, white) = profile switch
        {
            PictureProfile.LogC3 => (new Vector2(0.6840f, 0.3130f), new Vector2(0.2210f, 0.8480f), new Vector2(0.0861f, -0.1020f), d65),
            PictureProfile.SLog3 => (new Vector2(0.766f, 0.275f), new Vector2(0.225f, 0.800f), new Vector2(0.089f, -0.087f), d65),
            PictureProfile.AcesCct => (new Vector2(0.713f, 0.293f), new Vector2(0.165f, 0.830f), new Vector2(0.128f, 0.044f), new Vector2(0.32168f, 0.33767f)),
            _ => (default, default, default, d65),
        };
        if (profile == PictureProfile.Standard) return Matrix4x4.Identity;
        var toXyz = Primaries(new(0.64f, 0.33f), new(0.30f, 0.60f), new(0.15f, 0.06f), d65);
        Matrix4x4.Invert(Primaries(r, g, b, white), out var fromXyz);
        // Column vectors: target = fromXyz · adapt · toXyz.
        return Multiply(Multiply(fromXyz, Bradford(d65, white)), toXyz);
    }

    // 3×3 matrices kept in Matrix4x4 as rows, applied to column vectors (M · v).
    static Matrix4x4 Multiply(Matrix4x4 a, Matrix4x4 b) => Matrix4x4.Transpose(Matrix4x4.Transpose(b) * Matrix4x4.Transpose(a));
    static Vector3 Apply(Matrix4x4 m, Vector3 v) => new(m.M11 * v.X + m.M12 * v.Y + m.M13 * v.Z, m.M21 * v.X + m.M22 * v.Y + m.M23 * v.Z, m.M31 * v.X + m.M32 * v.Y + m.M33 * v.Z);
    static Vector3 Xyz(Vector2 xy) => new(xy.X / xy.Y, 1, (1 - xy.X - xy.Y) / xy.Y);

    /// <summary>RGB to XYZ for these primaries and white (rows, for column vectors).</summary>
    static Matrix4x4 Primaries(Vector2 r, Vector2 g, Vector2 b, Vector2 white)
    {
        var (R, G, B) = (Xyz(r), Xyz(g), Xyz(b));
        var m = new Matrix4x4(R.X, G.X, B.X, 0, R.Y, G.Y, B.Y, 0, R.Z, G.Z, B.Z, 0, 0, 0, 0, 1);
        Matrix4x4.Invert(m, out var inverse);
        var s = Apply(inverse, Xyz(white));
        return new Matrix4x4(R.X * s.X, G.X * s.Y, B.X * s.Z, 0, R.Y * s.X, G.Y * s.Y, B.Y * s.Z, 0, R.Z * s.X, G.Z * s.Y, B.Z * s.Z, 0, 0, 0, 0, 1);
    }

    /// <summary>Bradford chromatic adaptation from one white to another (identity when they match).</summary>
    static Matrix4x4 Bradford(Vector2 from, Vector2 to)
    {
        if (from == to) return Matrix4x4.Identity;
        var cone = new Matrix4x4(0.8951f, 0.2664f, -0.1614f, 0, -0.7502f, 1.7135f, 0.0367f, 0, 0.0389f, -0.0685f, 1.0296f, 0, 0, 0, 0, 1);
        Matrix4x4.Invert(cone, out var back);
        var (a, b) = (Apply(cone, Xyz(from)), Apply(cone, Xyz(to)));
        var scale = Matrix4x4.Identity;
        (scale.M11, scale.M22, scale.M33) = (b.X / a.X, b.Y / a.Y, b.Z / a.Z);
        return Multiply(Multiply(back, scale), cone);
    }

    /// <summary>Linear Rec. 709 light to the profile's log signal, gamut included.</summary>
    public static Vector3 Encode(PictureProfile profile, Vector3 linear)
    {
        var c = Vector3.Max(Apply(FromRec709(profile), linear), Vector3.Zero);
        return new Vector3(Encode(profile, c.X), Encode(profile, c.Y), Encode(profile, c.Z));
    }
}

/// <summary>
/// Reads .cube files (the 3D LUT format colour tools and cameras share) into the engine's lookup strip: N squares of N × N side by side (see
/// <see cref="LensEffects.LookupSize"/>), so they work wherever a lookup image does. Tables larger than 64 are resampled to 64.
/// </summary>
public static class CubeLut
{
    public static Texture Decode(string name, string text)
    {
        int size = 0;
        var (min, max) = (Vector3.Zero, Vector3.One);
        var values = new List<Vector3>();
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            switch (parts[0].ToUpperInvariant())
            {
                case "TITLE": continue;
                case "LUT_1D_SIZE": throw new NotSupportedException("This is a 1D LUT (a curve per channel); only 3D LUTs (LUT_3D_SIZE) are supported.");
                case "LUT_3D_SIZE": size = int.Parse(parts[1], CultureInfo.InvariantCulture); continue;
                case "DOMAIN_MIN": min = Read(parts); continue;
                case "DOMAIN_MAX": max = Read(parts); continue;
                case "LUT_3D_INPUT_RANGE": (min, max) = (new(float.Parse(parts[1], CultureInfo.InvariantCulture)), new(float.Parse(parts[2], CultureInfo.InvariantCulture))); continue;
            }
            if (parts.Length >= 3 && float.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out _)) values.Add(Read(parts, 0));   // (other keywords are skipped)
        }
        if (size < 2 || size > 256) throw new InvalidOperationException("No LUT_3D_SIZE (2 to 256) in the file.");
        if (values.Count != size * size * size) throw new InvalidOperationException($"A {size}³ LUT needs {size * size * size} entries; the file has {values.Count}.");
        if (min != Vector3.Zero || max != Vector3.One) throw new NotSupportedException("Only LUTs with an input range of 0 to 1 are supported (this one has DOMAIN_MIN/MAX set).");
        // .cube entries run red fastest, then green, then blue.
        Vector3 At(int r, int g, int b) => values[(b * size + g) * size + r];
        Vector3 Sample(Vector3 c)
        {
            var p = Vector3.Clamp(c, Vector3.Zero, Vector3.One) * (size - 1);
            var i = Vector3.Min(new Vector3(MathF.Floor(p.X), MathF.Floor(p.Y), MathF.Floor(p.Z)), new Vector3(size - 2));
            var f = p - i;
            var (r, g, b) = ((int)i.X, (int)i.Y, (int)i.Z);
            Vector3 L(Vector3 a, Vector3 c2, float t) => a + (c2 - a) * t;
            var c00 = L(At(r, g, b), At(r + 1, g, b), f.X);
            var c10 = L(At(r, g + 1, b), At(r + 1, g + 1, b), f.X);
            var c01 = L(At(r, g, b + 1), At(r + 1, g, b + 1), f.X);
            var c11 = L(At(r, g + 1, b + 1), At(r + 1, g + 1, b + 1), f.X);
            return L(L(c00, c10, f.Y), L(c01, c11, f.Y), f.Z);
        }
        var side = Math.Min(size, 64);
        var pixels = side == size ? LensEffects.Lookup(side, c => At((int)MathF.Round(c.X * (size - 1)), (int)MathF.Round(c.Y * (size - 1)), (int)MathF.Round(c.Z * (size - 1))))
                                  : LensEffects.Lookup(side, Sample);
        return new Texture(name, side * side, side, pixels);
    }

    static Vector3 Read(string[] parts, int from = 1) =>
        new(float.Parse(parts[from], CultureInfo.InvariantCulture), float.Parse(parts[from + 1], CultureInfo.InvariantCulture), float.Parse(parts[from + 2], CultureInfo.InvariantCulture));
}
