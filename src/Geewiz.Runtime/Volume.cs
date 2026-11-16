using System.Numerics;

namespace Geewiz;

/// <summary>How bright scene light is squeezed into what a screen can show.</summary>
public enum Tonemapping
{
    /// <summary>No curve: light brighter than white just clips.</summary>
    None,
    /// <summary>A gentle curve that keeps colours as they are and rolls off the highlights.</summary>
    Neutral,
    /// <summary>The filmic curve films and most games use: rich contrast, highlights fade towards white.</summary>
    ACES,
}

public enum ExposureMode
{
    /// <summary>A set exposure.</summary>
    Fixed,
    /// <summary>Like an eye or a camera: adapts to how bright the view is, over time.</summary>
    Automatic,
}

public enum Antialiasing
{
    None,
    /// <summary>Fast approximate anti-aliasing: smooths jagged edges after the frame is drawn.</summary>
    FXAA,
}

/// <summary>One effect's settings on a <see cref="Volume"/>; they only count while <see cref="Active"/>.</summary>
public abstract class VolumeOverride
{
    public bool Active { get; set; }
}

public sealed class ExposureOverride : VolumeOverride
{
    public ExposureMode Mode { get; set; } = ExposureMode.Fixed;

    /// <summary>Stops brighter (+) or darker (−): +1 doubles the light. With Automatic, added on top of what it settles on.</summary>
    public float Compensation { get; set; }

    /// <summary>Automatic: the darkest and brightest it will adapt to, in stops.</summary>
    public float Minimum { get; set; } = -3f;
    public float Maximum { get; set; } = 3f;

    /// <summary>Automatic: how quickly it adapts (higher is faster).</summary>
    public float Speed { get; set; } = 2f;
}

public sealed class TonemappingOverride : VolumeOverride
{
    public Tonemapping Mode { get; set; } = Tonemapping.ACES;
}

/// <summary>A soft glow around bright things: lights, the sun, emissive surfaces, sharp highlights.</summary>
public sealed class BloomOverride : VolumeOverride
{
    public float Intensity { get; set; } = 0.2f;

    /// <summary>Only light brighter than this glows (1 is white).</summary>
    public float Threshold { get; set; } = 1f;

    /// <summary>How far the glow spreads, 0..1.</summary>
    public float Scatter { get; set; } = 0.7f;

    public Vector4 Tint { get; set; } = Vector4.One;
}

public sealed class ColorAdjustmentsOverride : VolumeOverride
{
    /// <summary>Stops brighter or darker, after everything else.</summary>
    public float PostExposure { get; set; }

    /// <summary>−100..100.</summary>
    public float Contrast { get; set; }

    /// <summary>−100 is black and white, 100 is vivid.</summary>
    public float Saturation { get; set; }

    /// <summary>Tints the whole picture.</summary>
    public Vector4 ColorFilter { get; set; } = Vector4.One;
}

public sealed class WhiteBalanceOverride : VolumeOverride
{
    /// <summary>−100 cooler (blue) .. 100 warmer (orange).</summary>
    public float Temperature { get; set; }

    /// <summary>−100 green .. 100 magenta.</summary>
    public float Tint { get; set; }
}

/// <summary>Darkens the corners of the picture.</summary>
public sealed class VignetteOverride : VolumeOverride
{
    public float Intensity { get; set; } = 0.3f;
    public float Smoothness { get; set; } = 0.4f;
    public Vector4 Color { get; set; } = new(0, 0, 0, 1);
}

public sealed class FilmGrainOverride : VolumeOverride
{
    public float Intensity { get; set; } = 0.2f;
}

/// <summary>Darkens creases, corners and where things meet, as real ambient light does.</summary>
public sealed class AmbientOcclusionOverride : VolumeOverride
{
    public float Intensity { get; set; } = 1f;

    /// <summary>How far away things can darken a spot, in metres.</summary>
    public float Radius { get; set; } = 0.6f;
}

/// <summary>
/// Blurs what's nearer or farther than the focus, like a camera lens: a portrait with a soft background, a close-up where only
/// one thing is sharp. Scripts can move the focus at run time (<c>FocusDistance</c>) to pull focus between things.
/// </summary>
public sealed class DepthOfFieldOverride : VolumeOverride
{
    /// <summary>How far from the camera things are sharpest, in metres.</summary>
    public float FocusDistance { get; set; } = 10f;

    /// <summary>How much depth around the focus stays sharp, in metres: small for a shallow, cinematic look.</summary>
    public float FocusRange { get; set; } = 2f;

    /// <summary>How blurry the most out-of-focus things get, as a share of the picture's height (0.02 is a soft blur, 0.05 is very blurry).</summary>
    public float BlurSize { get; set; } = 0.02f;
}

/// <summary>
/// Air you can see: fog that fills the space in front of the camera and is lit by the sun (with shafts of light where objects
/// cast shadows) and by point and spot lights (glowing halos). Unlike the environment's fog, which fades surfaces into a colour,
/// this is light scattering through the air itself.
/// </summary>
public sealed class VolumetricFogOverride : VolumeOverride
{
    /// <summary>How thick the air is: the share of light lost per metre (0.01 is a light haze, 0.05 is fog, 0.1 is thick).</summary>
    public float Density { get; set; } = 0.012f;

    /// <summary>-1..1: how light bends as it scatters. Above 0 it favours going on the way it was heading, so looking towards a light glows (0.6 is typical).</summary>
    public float Anisotropy { get; set; } = 0.6f;

    /// <summary>Brightness of the lit fog (the lights' own brightness times this).</summary>
    public float Intensity { get; set; } = 1f;

    /// <summary>The fog stops this far from the camera, in metres (beyond it, things are seen through clear air).</summary>
    public float MaxDistance { get; set; } = 120f;

    /// <summary>Height (world Y) below which the fog is at full density.</summary>
    public float BaseHeight { get; set; }

    /// <summary>How fast it thins above the base height, per metre (0: the same at every height; 0.2: gone in a few metres).</summary>
    public float HeightFalloff { get; set; }

    /// <summary>How much the ambient (sky) light lights the fog: fog in shade is dim without it.</summary>
    public float Ambient { get; set; } = 0.4f;

    /// <summary>Colours the fog.</summary>
    public Vector4 Tint { get; set; } = Vector4.One;

    /// <summary>Point, spot, area and mesh lights light the fog too (halos around lamps).</summary>
    public bool LocalLights { get; set; } = true;
}

/// <summary>
/// Glossy surfaces reflect what's on screen around them (the floor shows the things standing on it). Where the
/// screen has no answer (off-screen, or hidden behind something), reflection probes and the sky fill in.
/// </summary>
public sealed class ScreenSpaceReflectionsOverride : VolumeOverride
{
    /// <summary>0..1: how strongly they replace the probes' reflections.</summary>
    public float Intensity { get; set; } = 1f;

    /// <summary>How far a reflection can reach, in metres.</summary>
    public float MaxDistance { get; set; } = 25f;
}

/// <summary>
/// Post-processing for the camera, like HDRP's volumes. A global volume applies everywhere; a local one applies
/// while the camera is inside its box, fading in over <see cref="BlendDistance"/> outside it. Each effect counts
/// only if its override is active. With several volumes, higher <see cref="Priority"/> wins, blended by
/// <see cref="Weight"/> and how far inside the camera is.
/// </summary>
public sealed class Volume : Component
{
    public bool IsGlobal { get; set; } = true;

    /// <summary>Local volumes: the box's size, in the object's own space (it moves, turns and scales with the object).</summary>
    public Vector3 Size { get; set; } = new(10, 10, 10);

    /// <summary>Local volumes: metres outside the box over which it fades in.</summary>
    public float BlendDistance { get; set; } = 2f;

    /// <summary>Higher priority volumes are applied over lower ones.</summary>
    public float Priority { get; set; }

    /// <summary>0..1: how strongly it applies.</summary>
    public float Weight { get; set; } = 1f;

    public ExposureOverride Exposure { get; set; } = new();
    public TonemappingOverride Tonemapping { get; set; } = new();
    public BloomOverride Bloom { get; set; } = new();
    public ColorAdjustmentsOverride ColorAdjustments { get; set; } = new();
    public WhiteBalanceOverride WhiteBalance { get; set; } = new();
    public VignetteOverride Vignette { get; set; } = new();
    public FilmGrainOverride FilmGrain { get; set; } = new();
    public AmbientOcclusionOverride AmbientOcclusion { get; set; } = new();
    public ScreenSpaceReflectionsOverride ScreenSpaceReflections { get; set; } = new();
    public VolumetricFogOverride VolumetricFog { get; set; } = new();
    public DepthOfFieldOverride DepthOfField { get; set; } = new();

    /// <summary>How much the volume applies for a camera at <paramref name="position"/>: 0 none, 1 fully (before <see cref="Weight"/>).</summary>
    public float InfluenceAt(Vector3 position)
    {
        if (IsGlobal) return 1;
        if (Entity is not { } entity || !Matrix4x4.Invert(entity.Transform.WorldMatrix(), out var inverse)) return 0;
        Matrix4x4.Decompose(entity.Transform.WorldMatrix(), out var scale, out _, out _);
        var local = Vector3.Transform(position, inverse);
        // How far outside the box, per axis, back in world metres.
        var outside = Vector3.Max(Vector3.Abs(local) - Vector3.Abs(Size) / 2, Vector3.Zero) * Vector3.Abs(scale);
        var distance = outside.Length();
        return BlendDistance <= 1e-4f ? (distance <= 0 ? 1 : 0) : Math.Clamp(1 - distance / BlendDistance, 0, 1);
    }
}

/// <summary>
/// The post-processing a camera ends up with, after blending every <see cref="Volume"/> that reaches it. The
/// defaults do nothing: the picture is shown as drawn.
/// </summary>
public sealed class PostSettings
{
    public ExposureMode ExposureMode = ExposureMode.Fixed;
    public float ExposureCompensation, ExposureMinimum = -3, ExposureMaximum = 3, ExposureSpeed = 2;
    public Tonemapping Tonemapping = Tonemapping.None;
    public float BloomIntensity, BloomThreshold = 1, BloomScatter = 0.7f;
    public Vector4 BloomTint = Vector4.One;
    public float PostExposure, Contrast, Saturation;
    public Vector4 ColorFilter = Vector4.One;
    public float Temperature, Tint;
    public float VignetteIntensity, VignetteSmoothness = 0.4f;
    public Vector4 VignetteColor = new(0, 0, 0, 1);
    public float GrainIntensity;
    public float AmbientOcclusion, AmbientOcclusionRadius = 0.6f;
    public float Reflections, ReflectionDistance = 25f;
    public float FogDensity, FogAnisotropy = 0.6f, FogIntensity = 1f, FogMaxDistance = 120f, FogBaseHeight, FogHeightFalloff, FogAmbient = 0.4f;
    public float FocusDistance = 10f, FocusRange = 2f, BlurSize;
    public Vector4 FogTint = Vector4.One;
    public bool FogLocalLights = true;
    public Antialiasing Antialiasing = Antialiasing.None;

    /// <summary>Nothing to do: the frame can be drawn straight to the screen, as without post-processing.</summary>
    public bool IsNeutral =>
        ExposureMode == ExposureMode.Fixed && ExposureCompensation == 0 && Tonemapping == Tonemapping.None && BloomIntensity <= 0
        && PostExposure == 0 && Contrast == 0 && Saturation == 0 && ColorFilter == Vector4.One && Temperature == 0 && Tint == 0
        && VignetteIntensity <= 0 && GrainIntensity <= 0 && AmbientOcclusion <= 0 && Reflections <= 0 && FogDensity <= 0 && BlurSize <= 0 && Antialiasing == Antialiasing.None;

    /// <summary>The sky and lights are drawn as raw light for the tonemapper to shape (rather than shaping the sky on its own).</summary>
    public bool TonemapsSky => Tonemapping != Tonemapping.None;

    /// <summary>White balance as a multiplier per colour: warmer adds red and takes blue; tint trades green for magenta.</summary>
    public Vector3 WhiteBalance
    {
        get
        {
            var (t, g) = (Math.Clamp(Temperature, -100, 100) / 100f, Math.Clamp(Tint, -100, 100) / 100f);
            return new Vector3(1 + 0.25f * t + 0.1f * g, 1 - 0.15f * g, 1 - 0.25f * t + 0.1f * g);
        }
    }

    /// <summary>Blends the scene's volumes for a camera at <paramref name="cameraPosition"/>, lowest priority first.</summary>
    public static PostSettings Blend(Scene scene, Vector3 cameraPosition, Antialiasing antialiasing = Antialiasing.None)
    {
        var result = new PostSettings { Antialiasing = antialiasing };
        var volumes = scene.All().Where(e => e.IsActiveInHierarchy()).SelectMany(e => e.Components.OfType<Volume>()).Where(v => v.Enabled)
            .OrderBy(v => v.Priority).ToList();
        foreach (var volume in volumes)
        {
            var k = Math.Clamp(volume.Weight, 0, 1) * volume.InfluenceAt(cameraPosition);
            if (k <= 0) continue;
            result.Apply(volume, k);
        }
        return result;
    }

    /// <summary>What one volume alone does, at full strength wherever you stand: for previews of its effects.</summary>
    public static PostSettings FromVolume(Volume volume)
    {
        var result = new PostSettings();
        result.Apply(volume, 1);
        return result;
    }

    /// <summary>Blends one volume's active effects in with strength <paramref name="k"/> (0..1).</summary>
    void Apply(Volume volume, float k)
    {
        var result = this;
        {
            static float Mix(float a, float b, float t) => a + (b - a) * t;
            if (volume.Exposure is { Active: true } exposure)
            {
                result.ExposureMode = exposure.Mode; // switches (modes and curves don't blend), like HDRP's
                result.ExposureCompensation = Mix(result.ExposureCompensation, exposure.Compensation, k);
                result.ExposureMinimum = Mix(result.ExposureMinimum, exposure.Minimum, k);
                result.ExposureMaximum = Mix(result.ExposureMaximum, exposure.Maximum, k);
                result.ExposureSpeed = Mix(result.ExposureSpeed, exposure.Speed, k);
            }
            if (volume.Tonemapping is { Active: true } tonemapping) result.Tonemapping = tonemapping.Mode;
            if (volume.Bloom is { Active: true } bloom)
            {
                result.BloomIntensity = Mix(result.BloomIntensity, MathF.Max(0, bloom.Intensity), k);
                result.BloomThreshold = Mix(result.BloomThreshold, MathF.Max(0, bloom.Threshold), k);
                result.BloomScatter = Mix(result.BloomScatter, Math.Clamp(bloom.Scatter, 0, 1), k);
                result.BloomTint = Vector4.Lerp(result.BloomTint, bloom.Tint, k);
            }
            if (volume.ColorAdjustments is { Active: true } color)
            {
                result.PostExposure = Mix(result.PostExposure, color.PostExposure, k);
                result.Contrast = Mix(result.Contrast, color.Contrast, k);
                result.Saturation = Mix(result.Saturation, color.Saturation, k);
                result.ColorFilter = Vector4.Lerp(result.ColorFilter, color.ColorFilter, k);
            }
            if (volume.WhiteBalance is { Active: true } balance)
            {
                result.Temperature = Mix(result.Temperature, balance.Temperature, k);
                result.Tint = Mix(result.Tint, balance.Tint, k);
            }
            if (volume.Vignette is { Active: true } vignette)
            {
                result.VignetteIntensity = Mix(result.VignetteIntensity, Math.Clamp(vignette.Intensity, 0, 1), k);
                result.VignetteSmoothness = Mix(result.VignetteSmoothness, Math.Clamp(vignette.Smoothness, 0.01f, 1), k);
                result.VignetteColor = Vector4.Lerp(result.VignetteColor, vignette.Color, k);
            }
            if (volume.FilmGrain is { Active: true } grain) result.GrainIntensity = Mix(result.GrainIntensity, Math.Clamp(grain.Intensity, 0, 1), k);
            if (volume.AmbientOcclusion is { Active: true } occlusion)
            {
                result.AmbientOcclusion = Mix(result.AmbientOcclusion, Math.Clamp(occlusion.Intensity, 0, 4), k);
                result.AmbientOcclusionRadius = Mix(result.AmbientOcclusionRadius, Math.Clamp(occlusion.Radius, 0.05f, 5), k);
            }
            if (volume.ScreenSpaceReflections is { Active: true } reflections)
            {
                result.Reflections = Mix(result.Reflections, Math.Clamp(reflections.Intensity, 0, 1), k);
                result.ReflectionDistance = Mix(result.ReflectionDistance, Math.Clamp(reflections.MaxDistance, 1, 500), k);
            }
            if (volume.DepthOfField is { Active: true } focus)
            {
                result.FocusDistance = Mix(result.FocusDistance, MathF.Max(focus.FocusDistance, 0.1f), k);
                result.FocusRange = Mix(result.FocusRange, MathF.Max(focus.FocusRange, 0), k);
                result.BlurSize = Mix(result.BlurSize, Math.Clamp(focus.BlurSize, 0, 0.2f), k);
            }
            if (volume.VolumetricFog is { Active: true } fog)
            {
                result.FogDensity = Mix(result.FogDensity, Math.Clamp(fog.Density, 0, 2), k);
                result.FogAnisotropy = Mix(result.FogAnisotropy, Math.Clamp(fog.Anisotropy, -0.95f, 0.95f), k);
                result.FogIntensity = Mix(result.FogIntensity, MathF.Max(0, fog.Intensity), k);
                result.FogMaxDistance = Mix(result.FogMaxDistance, Math.Clamp(fog.MaxDistance, 1, 2000), k);
                result.FogBaseHeight = Mix(result.FogBaseHeight, fog.BaseHeight, k);
                result.FogHeightFalloff = Mix(result.FogHeightFalloff, Math.Clamp(fog.HeightFalloff, 0, 5), k);
                result.FogAmbient = Mix(result.FogAmbient, Math.Clamp(fog.Ambient, 0, 4), k);
                result.FogTint = Vector4.Lerp(result.FogTint, fog.Tint, k);
                result.FogLocalLights = fog.LocalLights;
            }
        }
    }

    // ---------------------------------------------------------------- the shaders' sums, for previews

    /// <summary>What the frame's final step makes of one colour of scene light: <paramref name="uv"/> is where on the picture (0..1) it is, for the vignette. Leaves out bloom, occlusion and grain.</summary>
    public Vector3 Grade(Vector3 light, Vector2 uv)
    {
        var c = Vector3.Max(light, Vector3.Zero) * MathF.Pow(2, Math.Clamp(ExposureCompensation, -16, 16));
        if (VignetteIntensity > 0)
        {
            var d = new Vector2(MathF.Abs(uv.X - 0.5f), MathF.Abs(uv.Y - 0.5f)) * VignetteIntensity * 3f;
            var keep = MathF.Pow(Math.Clamp(1 - Vector2.Dot(d, d), 0, 1), VignetteSmoothness * 5f);
            c *= Vector3.Lerp(new Vector3(VignetteColor.X, VignetteColor.Y, VignetteColor.Z), Vector3.One, keep);
        }
        c *= WhiteBalance * new Vector3(ColorFilter.X, ColorFilter.Y, ColorFilter.Z) * MathF.Pow(2, Math.Clamp(PostExposure, -16, 16));
        var contrast = MathF.Max(0.01f, 1 + Contrast / 100f);
        c = new Vector3(MathF.Pow(c.X / 0.18f, contrast), MathF.Pow(c.Y / 0.18f, contrast), MathF.Pow(c.Z / 0.18f, contrast)) * 0.18f;
        var grey = Vector3.Dot(c, new Vector3(0.2126f, 0.7152f, 0.0722f));
        c = Vector3.Max(Vector3.Lerp(new Vector3(grey), c, MathF.Max(0, 1 + Saturation / 100f)), Vector3.Zero);
        c = new Vector3(Tonemap(Tonemapping, c.X), Tonemap(Tonemapping, c.Y), Tonemap(Tonemapping, c.Z));
        const float gamma = 1 / 2.2f;
        return new Vector3(MathF.Pow(Math.Clamp(c.X, 0, 1), gamma), MathF.Pow(Math.Clamp(c.Y, 0, 1), gamma), MathF.Pow(Math.Clamp(c.Z, 0, 1), gamma));
    }

    /// <summary>The share of a pixel's light that feeds the bloom, for a pixel whose brightest colour is <paramref name="brightness"/> (the shader's soft knee).</summary>
    public static float BloomFeed(float brightness, float threshold)
    {
        var knee = threshold * 0.5f + 1e-4f;
        var soft = Math.Clamp(brightness - threshold + knee, 0, 2 * knee);
        soft = soft * soft / (4 * knee);
        return Math.Clamp(MathF.Max(soft, brightness - threshold) / MathF.Max(brightness, 1e-4f), 0, 1);
    }

    /// <summary>The blur (0..1 of <paramref name="blurSize"/>) a surface <paramref name="depth"/> metres away gets, as the depth-of-field pass works it out.</summary>
    public static float FocusBlur(float depth, float focusDistance, float focusRange)
    {
        var x = MathF.Max(MathF.Abs(depth - focusDistance) - focusRange, 0) / MathF.Max(focusDistance * 0.5f, 1);
        return 1 - MathF.Exp(-x * 2);
    }

    /// <summary>The share of the picture that is fog by <paramref name="distance"/> metres (looking level at <paramref name="height"/>), as the fog thickens along the way.</summary>
    public float FogCover(float distance, float height = 0)
    {
        var sigma = FogDensity * MathF.Exp(-MathF.Max(height - FogBaseHeight, 0) * FogHeightFalloff);
        return 1 - MathF.Exp(-sigma * MathF.Min(distance, FogMaxDistance));
    }

    /// <summary>The curve the frame's tonemapper applies to one channel of light (the shaders do the same sums).</summary>
    public static float Tonemap(Tonemapping mode, float x) => mode switch
    {
        Tonemapping.ACES => Math.Clamp(x * (2.51f * x + 0.03f) / (x * (2.43f * x + 0.59f) + 0.14f), 0, 1),
        Tonemapping.Neutral => x <= 0.6f ? MathF.Max(x, 0) : 0.6f + 0.4f * (1 - MathF.Exp(-(x - 0.6f) / 0.4f)),
        _ => Math.Clamp(x, 0, 1),
    };
}
