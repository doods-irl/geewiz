using System.Numerics;

namespace Geewiz;

/// <summary>
/// The numbers of a real camera, and what they do to the picture. The scene's light is in the engine's own units; this fixes how those relate to the light a camera
/// sees, so the aperture, shutter and ISO of a <see cref="Camera"/> expose the frame as they would a photograph: a sunlit scene wants about EV 15 (f/16, 1/100 s, ISO 100,
/// the "sunny 16" rule), an overcast day about EV 12, a street at night about EV 4, and every stop closed down (or faster, or lower ISO) halves the light.
/// </summary>
public static class PhysicalCamera
{
    /// <summary>How bright a surface of engine value 1 is, in candelas per square metre: an 80% diffuse white wall under 110 000 lux comes to about 1.9, or 28 000 nits.</summary>
    public const float NitsPerUnit = 14700f;

    // The diffuse shader folds 1/pi into its light units. These are normal-incidence
    // illuminances at the reference overhead sun, before weather and elevation tint.
    static float LuxPerUnit(Vector4 color) => MathF.PI * NitsPerUnit *
        Math.Max(0, .2126f*color.X + .7152f*color.Y + .0722f*color.Z);

    public static float SunLux(float intensity, Vector4 color) => Math.Max(0,intensity)*LuxPerUnit(color);
    public static float SunIntensity(float lux, Vector4 color)
    {
        float scale = LuxPerUnit(color);
        return scale > 1e-6f ? Math.Max(0,lux)/scale : 0;
    }
    public static float GreyCardEv100(float lux) => MeteredEv100(.18f*Math.Max(0,lux)/(MathF.PI*NitsPerUnit));

    /// <summary>The exposure value at ISO 100 that a setting of aperture (f-number), shutter time (seconds) and ISO is equal to: higher lets in less light.</summary>
    public static float Ev100(float aperture, float shutterSeconds, float iso) =>
        MathF.Log2(MathF.Max(aperture, 0.5f) * MathF.Max(aperture, 0.5f) / MathF.Max(shutterSeconds, 1e-6f)) - MathF.Log2(MathF.Max(iso, 1f) / 100f);

    /// <summary>The exposure of the frame in stops (what the engine multiplies its light by, as a power of two) for a camera at <paramref name="ev100"/>: the light that would just fill the sensor is 1.2 × 2^EV nits.</summary>
    public static float Stops(float ev100) => MathF.Log2(NitsPerUnit / 1.2f) - ev100;

    /// <summary>The EV100 a meter would pick for a scene whose average light is <paramref name="luminance"/> (engine units): middle grey comes out at 18% of the sensor's range.</summary>
    public static float MeteredEv100(float luminance) => MathF.Log2(MathF.Max(luminance, 1e-6f) * NitsPerUnit / (1.2f * 0.18f));

    /// <summary>How tall the picture's view is, top to bottom, in degrees, for a lens of this focal length on a sensor of this height (both in millimetres).</summary>
    public static float FieldOfView(float focalLengthMm, float sensorHeightMm) =>
        2 * MathF.Atan(MathF.Max(sensorHeightMm, 1f) / (2 * MathF.Max(focalLengthMm, 1f))) * 180 / MathF.PI;

    /// <summary>
    /// How blurred a point at <paramref name="distance"/> metres is when the lens is focused at <paramref name="focus"/> metres, as the radius of its blur circle
    /// in picture heights (the thin lens equation: a wide aperture, a long lens, something near and something far all blur more).
    /// </summary>
    public static float BlurRadius(float focalLengthMm, float sensorHeightMm, float aperture, float focus, float distance)
    {
        var f = focalLengthMm / 1000f;
        var s = MathF.Max(focus, f * 1.01f);
        var d = MathF.Max(distance, 0.01f);
        var diameter = f * f / (MathF.Max(aperture, 0.5f) * (s - f)) * MathF.Abs(d - s) / d;     // on the sensor, in metres
        return Math.Min(0.5f * diameter / (sensorHeightMm / 1000f), 0.06f);
    }

    /// <summary>
    /// The light the frame holds, as one number for a meter to expose by: the average of the logarithm of each pixel's brightness (so a bright sky does not dominate the way it
    /// would in a plain average), weighted towards the middle of the picture. <paramref name="rgba"/> is a small copy of the frame (width × height, four floats a pixel).
    /// </summary>
    public static float AverageLuminance(ReadOnlySpan<float> rgba, int width, int height)
    {
        double sum = 0, weights = 0;
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var i = (y * width + x) * 4;
                var luminance = 0.2126f * rgba[i] + 0.7152f * rgba[i + 1] + 0.0722f * rgba[i + 2];
                if (!float.IsFinite(luminance)) continue;
                var (dx, dy) = ((x + 0.5f) / width * 2 - 1, (y + 0.5f) / height * 2 - 1);
                var weight = MathF.Exp(-(dx * dx + dy * dy) * 1.6f);
                sum += MathF.Log2(Math.Clamp(luminance, 1e-4f, 64f)) * weight;
                weights += weight;
            }
        return weights > 0 ? MathF.Pow(2, (float)(sum / weights)) : 0.18f;
    }

    /// <summary>Weighted trimmed log mean of a small linear HDR image. Coordinates start at the upper left.</summary>
    public static float HistogramLuminance(ReadOnlySpan<float> rgba, int width, int height, PostSettings settings)
    {
        const int bins = 128;
        Span<float> weights = stackalloc float[bins];
        Span<float> sums = stackalloc float[bins];
        weights.Clear();
        sums.Clear();
        float radius = Math.Clamp(settings.MeterRadius, .05f, 1);
        float total = 0;
        for (int y = 0; y < height; y++)
        {
            float dy = ((y + .5f) / height - settings.MeterCenterY) / radius;
            for (int x = 0; x < width; x++)
            {
                int i = 4 * (y * width + x);
                float lum = .2126f * rgba[i] + .7152f * rgba[i+1] + .0722f * rgba[i+2];
                if (!float.IsFinite(lum)) continue;
                float dx = ((x + .5f) / width - settings.MeterCenterX) / radius;
                float weight = MathF.Exp(-.5f * (dx*dx + dy*dy));
                float log = MathF.Log2(Math.Clamp(lum, 1f/65536, 65536));
                int bin = Math.Clamp((int)((log + 16) * 4), 0, bins - 1);
                weights[bin] += weight;
                sums[bin] += weight * log;
                total += weight;
            }
        }
        if (total <= 0) return .18f;
        float low = Math.Clamp(settings.LowPercentile, 0, 99);
        float high = Math.Clamp(settings.HighPercentile, low + 1, 100);
        float from = total * low * .01f, to = total * high * .01f;
        float cursor = 0, included = 0, sum = 0;
        for (int b = 0; b < bins && cursor < to; b++)
        {
            if (weights[b] <= 0) continue;
            float next = cursor + weights[b];
            float used = Math.Max(0, Math.Min(next, to) - Math.Max(cursor, from));
            sum += used * (sums[b] / weights[b]);
            included += used;
            cursor = next;
        }
        return included > 0 ? MathF.Pow(2, sum / included) : .18f;
    }
}

/// <summary>
/// How an automatic exposure follows the meter over time. Once settled it eases towards each new reading as an eye does. While a view is starting (a scene just opened: shaders
/// still compiling, grass and trees not all grown, a black frame or two) it does not ease at all and never brightens, only darkens, so opening a scene never flashes.
/// </summary>
public sealed class ExposureAdaptation
{
    /// <summary>How many readings a view takes to start.</summary>
    public const int SettlingFrames = 45;

    /// <summary>A frame darker than this on average is taken for one with nothing drawn in it yet, not a reading.</summary>
    public const float NothingThere = 3e-4f;

    int _frames;
    float _value = float.NaN;

    /// <summary>Forgets everything: a different view starts.</summary>
    public void Reset() => (_frames, _value) = (0, float.NaN);

    public bool Settled => _frames >= SettlingFrames;

    /// <param name="luminance">The frame's metered light.</param>
    /// <param name="wanted">The exposure that reading asks for.</param>
    /// <param name="higherIsDarker">The values are EVs (higher gives a darker picture) rather than stops of brightening.</param>
    /// <param name="fallback">What to use before there has been any reading.</param>
    /// <param name="seconds">Time since the last call.</param>
    /// <param name="speed">How fast it eases once settled.</param>
    /// <param name="darkeningSpeed">Optional separate response when the picture needs to darken.</param>
    public float Step(float luminance, float wanted, bool higherIsDarker, float fallback, float seconds, float speed, float? darkeningSpeed = null)
    {
        if (!float.IsFinite(wanted) || !(luminance > NothingThere) && !Settled) return float.IsNaN(_value) ? fallback : _value;
        if (!Settled)
        {
            // Starting: hold whichever reading so far gives the darker picture.
            _value = float.IsNaN(_value) ? wanted : higherIsDarker ? MathF.Max(_value, wanted) : MathF.Min(_value, wanted);
            _frames++;
            return _value;
        }
        if (darkeningSpeed.HasValue && (higherIsDarker ? wanted > _value : wanted < _value)) speed = darkeningSpeed.Value;
        _value = seconds > 2 ? wanted : _value + (wanted - _value) * (1 - MathF.Exp(-seconds * MathF.Max(speed, 0.01f)));   // (back after a while: no fade from long ago)
        return _value;
    }
}

/// <summary>A camera's lens and exposure as the renderer needs them (see <see cref="Camera"/>).</summary>
public sealed record LensSettings(float Aperture, float ShutterSeconds, float Iso, float FocalLengthMm, float SensorHeightMm, bool Auto, float MinEv, float MaxEv, float Speed,
    float Compensation, bool DepthOfField, float FocusDistance)
{
    /// <summary>What the aperture, shutter and ISO add up to (when they are set by hand).</summary>
    public float Ev100 => PhysicalCamera.Ev100(Aperture, ShutterSeconds, Iso);

    /// <summary>Aperture blades (0: round).</summary>
    public int Blades { get; init; }

    /// <summary>The blades' turn, degrees.</summary>
    public float BladeRotation { get; init; }

    /// <summary>Blur motion over the time the shutter is open.</summary>
    public bool MotionBlur { get; init; }

    /// <summary>0..1, see <see cref="Camera.Vignetting"/>.</summary>
    public float Vignetting { get; init; }

    /// <summary>0..1, see <see cref="Camera.ChromaticAberration"/>.</summary>
    public float ChromaticAberration { get; init; }
}

/// <summary>Dirt, rain drops and frost on a camera's lens (each 0..1), and how strongly bright light lights them.</summary>
public sealed record LensOverlay(float Dirt, float Rain, float Frost, float Glow)
{
    /// <summary>The camera's own pictures on the lens (at most <see cref="CameraOverlay.Most"/>).</summary>
    public CameraOverlay[] Own { get; init; } = [];
}
