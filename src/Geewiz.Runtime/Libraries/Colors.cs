using System.Numerics;

namespace Geewiz;

/// <summary>
/// Colour maths beyond RGB: hue/saturation/value, linear light, and OKLab (where equal numeric steps look like equal steps to the eye, so blends and ramps come out even
/// instead of muddy). <see cref="Color"/> values are display (sRGB) colours.
/// </summary>
public static class Colors
{
    /// <summary>A colour from hue (degrees, 0..360), saturation and value (both 0..1).</summary>
    public static Color FromHsv(float hue, float saturation, float value, float alpha = 1)
    {
        hue = Maths.Repeat(hue, 360) / 60;
        var chroma = value * saturation;
        var x = chroma * (1 - MathF.Abs(hue % 2 - 1));
        var (r, g, b) = (int)hue switch
        {
            0 => (chroma, x, 0f), 1 => (x, chroma, 0f), 2 => (0f, chroma, x),
            3 => (0f, x, chroma), 4 => (x, 0f, chroma), _ => (chroma, 0f, x),
        };
        var m = value - chroma;
        return new Color(r + m, g + m, b + m, alpha);
    }

    /// <summary>Hue (degrees), saturation and value of a colour.</summary>
    public static (float Hue, float Saturation, float Value) ToHsv(Color color)
    {
        float max = MathF.Max(color.R, MathF.Max(color.G, color.B)), min = MathF.Min(color.R, MathF.Min(color.G, color.B)), delta = max - min;
        var hue = delta < 1e-6f ? 0 : max == color.R ? 60 * (((color.G - color.B) / delta) % 6) : max == color.G ? 60 * ((color.B - color.R) / delta + 2) : 60 * ((color.R - color.G) / delta + 4);
        return (Maths.Repeat(hue, 360), max < 1e-6f ? 0 : delta / max, max);
    }

    /// <summary>Turns the hue by <paramref name="degrees"/>, keeping everything else.</summary>
    public static Color ShiftHue(Color color, float degrees)
    {
        var (h, s, v) = ToHsv(color);
        return FromHsv(h + degrees, s, v, color.A);
    }

    static float ToLinear(float c) => c <= .04045f ? c / 12.92f : MathF.Pow((c + .055f) / 1.055f, 2.4f);
    static float ToSrgb(float c) => c <= .0031308f ? c * 12.92f : 1.055f * MathF.Pow(c, 1 / 2.4f) - .055f;

    /// <summary>Display (sRGB) to linear light, which is what lighting maths and blending should use.</summary>
    public static Color ToLinear(Color c) => new(ToLinear(c.R), ToLinear(c.G), ToLinear(c.B), c.A);

    /// <summary>Linear light to display (sRGB).</summary>
    public static Color FromLinear(Color c) => new(ToSrgb(Math.Max(0, c.R)), ToSrgb(Math.Max(0, c.G)), ToSrgb(Math.Max(0, c.B)), c.A);

    /// <summary>The colour in OKLab: lightness (0..1) and two colour-opponent axes.</summary>
    public static Vector3 ToOklab(Color color)
    {
        float r = ToLinear(color.R), g = ToLinear(color.G), b = ToLinear(color.B);
        var l = MathF.Cbrt(.4122214708f * r + .5363325363f * g + .0514459929f * b);
        var m = MathF.Cbrt(.2119034982f * r + .6806995451f * g + .1073969566f * b);
        var s = MathF.Cbrt(.0883024619f * r + .2817188376f * g + .6299787005f * b);
        return new Vector3(.2104542553f * l + .7936177850f * m - .0040720468f * s, 1.9779984951f * l - 2.4285922050f * m + .4505937099f * s, .0259040371f * l + .7827717662f * m - .8086757660f * s);
    }

    public static Color FromOklab(Vector3 lab, float alpha = 1)
    {
        var l = lab.X + .3963377774f * lab.Y + .2158037573f * lab.Z;
        var m = lab.X - .1055613458f * lab.Y - .0638541728f * lab.Z;
        var s = lab.X - .0894841775f * lab.Y - 1.2914855480f * lab.Z;
        l = l * l * l; m = m * m * m; s = s * s * s;
        var r = 4.0767416621f * l - 3.3077115913f * m + .2309699292f * s;
        var g = -1.2684380046f * l + 2.6097574011f * m - .3413193965f * s;
        var b = -.0041960863f * l - .7034186147f * m + 1.7076147010f * s;
        return new Color(Math.Clamp(ToSrgb(Math.Max(0, r)), 0, 1), Math.Clamp(ToSrgb(Math.Max(0, g)), 0, 1), Math.Clamp(ToSrgb(Math.Max(0, b)), 0, 1), alpha);
    }

    /// <summary>A blend that looks even: mixes in OKLab, so red to green passes through a clean yellow-brown rather than a dark mud.</summary>
    public static Color Mix(Color a, Color b, float t) =>
        FromOklab(Vector3.Lerp(ToOklab(a), ToOklab(b), Math.Clamp(t, 0, 1)), a.A + (b.A - a.A) * Math.Clamp(t, 0, 1));

    /// <summary>How bright a colour looks (0..1), by relative luminance.</summary>
    public static float Luminance(Color c)
    {
        var l = ToLinear(c);
        return .2126f * l.R + .7152f * l.G + .0722f * l.B;
    }

    /// <summary>WCAG contrast ratio between two colours (1 to 21; text wants 4.5 or more).</summary>
    public static float Contrast(Color a, Color b)
    {
        float la = Luminance(a), lb = Luminance(b);
        return (MathF.Max(la, lb) + .05f) / (MathF.Min(la, lb) + .05f);
    }

    /// <summary>
    /// A smooth procedural palette (Inigo Quilez): colour = a + b·cos(2π(c·t + d)). Pick four colours' worth of numbers and get an endless, harmonious ramp
    /// for terrain heights, team colours, heat maps or particle life.
    /// </summary>
    public static Color Palette(float t, Vector3 a, Vector3 b, Vector3 c, Vector3 d)
    {
        var rgb = a + b * new Vector3(MathF.Cos(MathF.Tau * (c.X * t + d.X)), MathF.Cos(MathF.Tau * (c.Y * t + d.Y)), MathF.Cos(MathF.Tau * (c.Z * t + d.Z)));
        return new Color(Math.Clamp(rgb.X, 0, 1), Math.Clamp(rgb.Y, 0, 1), Math.Clamp(rgb.Z, 0, 1));
    }
}
