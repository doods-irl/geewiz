using System.Numerics;

namespace Geewiz;

/// <summary>
/// A light the camera's lens makes a flare of (see <see cref="Light.LensFlare"/>). How bright it is, is measured from the frame by the renderer, so whatever hides the
/// light (a hill, a wall, cloud) hides its flare too.
/// </summary>
/// <param name="Directional">A sun or moon: <paramref name="Vector"/> is the direction towards it. Otherwise a lamp: <paramref name="Vector"/> is where it is.</param>
/// <param name="Color">The light's colour times its intensity (a lamp's flare is this bright; a sun's brightness is read from its disc in the frame).</param>
/// <param name="Radius">A sun's angular radius (radians), or a lamp's bulb radius (metres): how big a patch is measured.</param>
/// <param name="Range">A lamp's reach, metres (its flare fades with distance over it).</param>
public readonly record struct FlareSource(bool Directional, Vector3 Vector, Vector3 Color, float Radius, float Range, float Strength, float Ghosts, float Halo, float Starburst, float Veil);

/// <summary>The sums behind the camera's lens effects, shared by the renderer's shaders (which do the same) and the editor's previews and tests.</summary>
public static class LensEffects
{
    /// <summary>The most lights that flare at once.</summary>
    public const int MaxFlares = 8;

    /// <summary>The lights in a scene whose flare shows, brightest first (at most <see cref="MaxFlares"/>).</summary>
    public static FlareSource[] Flares(Scene scene)
    {
        List<FlareSource>? found = null;
        Atmosphere? atmosphere = null;
        foreach (var light in scene.Active<ILightSource>())
        {
            if (!light.Enabled || !(light.LensFlare > 0) || light.Entity is not { } entity) continue;
            var color = new Vector3(light.Color.X, light.Color.Y, light.Color.Z) * MathF.Max(0, light.Intensity);
            if (color.LengthSquared() <= 0) continue;
            FlareSource source;
            if (light.Kind == LightType.Directional)
            {
                var towards = -entity.Transform.Forward();
                if (scene.Environment.Sky == SkyMode.Physical)
                {
                    atmosphere ??= Atmosphere.From(scene.Environment);
                    towards = atmosphere.Apparent(towards);     // where its disc is drawn
                }
                var radius = float.DegreesToRadians(Math.Clamp(light.AngularDiameter, 0.05f, 60f) / 2);
                source = new FlareSource(true, towards, color, radius, 0, 0, 0, 0, 0, 0);
            }
            else if (light.Kind == LightType.Laser) continue;   // (its light goes one way: it is not a lamp seen from every side)
            else source = new FlareSource(false, entity.Transform.WorldPosition(), color, MathF.Max(light.Radius, 0.02f), MathF.Max(light.Range, 0.1f), 0, 0, 0, 0, 0);
            (found ??= []).Add(source with
            {
                Strength = MathF.Min(light.LensFlare, 20), Ghosts = Math.Clamp(light.FlareGhosts, 0, 4), Halo = Math.Clamp(light.FlareHalo, 0, 4),
                Starburst = Math.Clamp(light.FlareStarburst, 0, 4), Veil = Math.Clamp(light.FlareVeilingGlare, 0, 4),
            });
        }
        if (found is null) return [];
        return found.OrderByDescending(f => f.Strength * Vector3.Dot(f.Color, new Vector3(0.2126f, 0.7152f, 0.0722f))).Take(MaxFlares).ToArray();
    }

    /// <summary>The starburst's spikes for an aperture of <paramref name="blades"/> blades: each blade edge sends a spike both ways, so an even count makes as many spikes as blades and an odd count twice as many. A round aperture (0) gives a soft six.</summary>
    public static int StarburstPoints(int blades) => blades < 3 ? 6 : blades % 2 == 0 ? blades : blades * 2;

    /// <summary>
    /// The ghosts: each one's place along the line from the light through the middle of the picture (0 at the light, 1 at the middle, 2 mirrored to the other side),
    /// its size (a share of the picture's height), how bright it is, and its tint (each surface of glass reflects some colours more than others).
    /// </summary>
    public static readonly (float Along, float Size, float Brightness, Vector3 Tint)[] Ghosts =
    [
        (0.45f, 0.035f, 1.0f, new Vector3(1.0f, 0.75f, 0.45f)),
        (0.75f, 0.06f, 0.55f, new Vector3(0.55f, 0.85f, 1.0f)),
        (1.25f, 0.025f, 1.2f, new Vector3(0.6f, 1.0f, 0.65f)),
        (1.45f, 0.11f, 0.35f, new Vector3(0.75f, 0.6f, 1.0f)),
        (1.7f, 0.05f, 0.7f, new Vector3(1.0f, 0.55f, 0.5f)),
        (2.1f, 0.16f, 0.25f, new Vector3(0.5f, 0.75f, 1.0f)),
    ];

    /// <summary>Where a ghost sits for a light at <paramref name="source"/> (in −1..1 picture coordinates, the middle at 0): on the line through the middle.</summary>
    public static Vector2 GhostPosition(Vector2 source, float along) => source * (1 - along);

    /// <summary>
    /// How much light reaches a point of the picture through a lens (1 in the middle). <paramref name="ndc"/> is the point in −1..1 coordinates; the rest describe the lens.
    /// Two causes: light reaching the sensor at a slant is spread thinner (the cosine-fourth law: wide lenses darken their corners more), and wide open the lens's own
    /// barrel cuts off light towards the edges (it goes as the aperture closes past about f/5.6).
    /// </summary>
    public static float Vignette(Vector2 ndc, float aspect, float verticalFovDegrees, float aperture, float strength)
    {
        if (strength <= 0) return 1;
        var halfTan = MathF.Tan(float.DegreesToRadians(Math.Clamp(verticalFovDegrees, 1, 179)) / 2);
        var slant = new Vector2(ndc.X * aspect, ndc.Y) * halfTan;           // tan of the angle off the axis
        var cos2 = 1 / (1 + slant.LengthSquared());
        var natural = cos2 * cos2;
        var r = MathF.Min(new Vector2(ndc.X * aspect, ndc.Y).Length() / MathF.Sqrt(aspect * aspect + 1), 1);   // 0 middle, 1 corner
        var open = Math.Clamp((5.6f - aperture) / 4.6f, 0, 1);
        var edge = Math.Clamp((r - 0.35f) / 0.65f, 0, 1);
        var optical = 1 - 0.55f * open * edge * edge * (3 - 2 * edge);
        return 1 + (natural * optical - 1) * strength;
    }

    /// <summary>How much of a frame's motion a shutter open for <paramref name="shutterSeconds"/> sees, with frames <paramref name="frameSeconds"/> apart: the length of the blur, in frames of motion.</summary>
    public static float MotionBlurShare(float shutterSeconds, float frameSeconds) =>
        frameSeconds > 0 ? Math.Clamp(shutterSeconds / frameSeconds, 0, 2) : 0;

    /// <summary>A colour as a tint, its brightness taken out (white is 1, 1, 1); kept within 0..2 a channel so a strong colour stays a nudge.</summary>
    public static Vector3 Tint(Vector4 color)
    {
        var rgb = new Vector3(color.X, color.Y, color.Z);
        var luma = Vector3.Dot(rgb, new Vector3(0.2126f, 0.7152f, 0.0722f));
        return luma <= 1e-4f ? Vector3.One : Vector3.Clamp(rgb / luma, Vector3.Zero, new Vector3(2));
    }

    /// <summary>The lift (added in the shadows), gamma (the power on the midtones) and gain (multiplied in the highlights) the shader is given for these settings.</summary>
    public static (Vector3 Lift, Vector3 Gamma, Vector3 Gain) LiftGammaGain(Vector4 liftColor, float lift, Vector4 gammaColor, float gamma, Vector4 gainColor, float gain)
    {
        var l = (Tint(liftColor) - Vector3.One) * 0.1f + new Vector3(Math.Clamp(lift, -1, 1) * 0.25f);
        var g = (Tint(gammaColor) - Vector3.One) * 0.3f + new Vector3(Math.Clamp(gamma, -1, 1));
        var power = new Vector3(MathF.Pow(2, -g.X), MathF.Pow(2, -g.Y), MathF.Pow(2, -g.Z));
        var k = Tint(gainColor) * MathF.Pow(2, Math.Clamp(gain, -1, 1));
        return (l, power, k);
    }

    /// <summary>Lift, gamma and gain on a colour of the finished picture (0..1, before it is encoded for the screen).</summary>
    public static Vector3 ApplyLiftGammaGain(Vector3 c, (Vector3 Lift, Vector3 Gamma, Vector3 Gain) lgg)
    {
        c = Vector3.Max(c * lgg.Gain + lgg.Lift * (Vector3.One - Vector3.Min(c, Vector3.One)), Vector3.Zero);
        return new Vector3(MathF.Pow(c.X, lgg.Gamma.X), MathF.Pow(c.Y, lgg.Gamma.Y), MathF.Pow(c.Z, lgg.Gamma.Z));
    }

    // ---------------------------------------------------------------- colour lookup tables

    /// <summary>
    /// A colour lookup table's size from its image, or 0 if the image isn't one. The layout is the common strip: N squares of N × N side by side, blue rising square by
    /// square, red rising to the right within a square and green rising upwards (so 256 × 16 or 1024 × 32).
    /// </summary>
    public static int LookupSize(int width, int height) => height >= 2 && height <= 64 && width == height * height ? height : 0;

    /// <summary>A lookup table that changes nothing, <paramref name="size"/> to a side, as RGBA pixels with rows from the top (to start a grade from).</summary>
    public static byte[] NeutralLookup(int size) => Lookup(size, c => c);

    /// <summary>A lookup table of <paramref name="grade"/> (colours 0..1 in and out, as the screen shows them).</summary>
    public static byte[] Lookup(int size, Func<Vector3, Vector3> grade)
    {
        var pixels = new byte[size * size * size * 4];
        for (var b = 0; b < size; b++)
            for (var g = 0; g < size; g++)
                for (var r = 0; r < size; r++)
                {
                    var c = Vector3.Clamp(grade(new Vector3(r, g, b) / (size - 1)), Vector3.Zero, Vector3.One);
                    var (x, y) = (b * size + r, size - 1 - g);     // green rises upwards
                    var i = (y * size * size + x) * 4;
                    (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]) = ((byte)MathF.Round(c.X * 255), (byte)MathF.Round(c.Y * 255), (byte)MathF.Round(c.Z * 255), 255);
                }
        return pixels;
    }

    /// <summary>Looks a colour up in a table (<paramref name="pixels"/> as <see cref="Lookup"/> lays it out), blending between its entries, as the shader does.</summary>
    public static Vector3 SampleLookup(byte[] pixels, int size, Vector3 c)
    {
        Vector3 At(int r, int g, int b)
        {
            var i = (((size - 1 - g) * size * size) + b * size + r) * 4;
            return new Vector3(pixels[i], pixels[i + 1], pixels[i + 2]) / 255f;
        }
        var p = Vector3.Clamp(c, Vector3.Zero, Vector3.One) * (size - 1);
        var (r0, g0, b0) = ((int)p.X, (int)p.Y, (int)p.Z);
        var (r1, g1, b1) = (Math.Min(r0 + 1, size - 1), Math.Min(g0 + 1, size - 1), Math.Min(b0 + 1, size - 1));
        var f = p - new Vector3(r0, g0, b0);
        Vector3 Slice(int b) => Vector3.Lerp(Vector3.Lerp(At(r0, g0, b), At(r1, g0, b), f.X), Vector3.Lerp(At(r0, g1, b), At(r1, g1, b), f.X), f.Y);
        return Vector3.Lerp(Slice(b0), Slice(b1), f.Z);
    }
}
