using System.Numerics;

namespace Geewiz;

/// <summary>
/// What the renderer needs from anything that lights a scene: a <see cref="Light"/>, a <see cref="SimpleLight"/>, or a light component you write yourself (give it
/// <c>[ComponentFamily("Light", ComponentTier.Custom)]</c> and implement this). Only the first five are required; the rest have the values an ordinary light has, so a custom light
/// says only what it does differently. Values are read every frame, so a light may work them out (flicker, a day and night cycle) rather than store them.
/// </summary>
public interface ILightSource
{
    Entity? Entity { get; }
    bool Enabled { get; }

    /// <summary>Directional, point, spot, area or mesh.</summary>
    LightType Kind { get; }

    /// <summary>RGBA, 0..1 (alpha is ignored).</summary>
    Vector4 Color { get; }
    float Intensity { get; }

    /// <summary>Point, spot, area and mesh lights: how far the light reaches, in metres.</summary>
    float Range => 10f;

    /// <summary>Spot lights: the cone's full angle, in degrees.</summary>
    float SpotAngle => 45f;

    /// <summary>Point and spot lights: the size of the bulb, in metres (bigger softens shadows).</summary>
    float Radius => 0.1f;

    /// <summary>Area lights: width and height in metres.</summary>
    Vector2 AreaSize => new(2f, 1f);

    ShadowMode Shadows => ShadowMode.Soft;
    float ShadowStrength => 0.85f;
    ShadowResolution ShadowResolution => ShadowResolution.High;
    float ShadowDistance => 40f;
    float ShadowBias => 0.05f;
    float ShadowBlur => 1f;

    // The disc and glow a directional light draws in the sky.
    bool ShowInSky => true;
    float AngularDiameter => 1.5f;
    Vector4 SurfaceTint => Vector4.One;
    float SurfaceBrightness => 1f;
    float LimbDarkening => 0.6f;
    float FlareSize => 8f;
    float FlareFalloff => 4f;
    Vector4 FlareTint => Vector4.One;
    float FlareStrength => 0.3f;

    // The flare the camera's lens makes of the light (0: none) and its parts.
    float LensFlare => 0f;
    float FlareGhosts => 1f;
    float FlareHalo => 0.5f;
    float FlareStarburst => 1f;
    float FlareVeilingGlare => 0.5f;
}

/// <summary>
/// A light with only what most lights need: a kind, a colour, how bright, how far, and whether it casts shadows. Everything else (soft shadow settings, the sun's disc in the sky)
/// is left at the usual values. Change it to a <see cref="Light"/> from its tier menu when you want more.
/// </summary>
[ComponentFamily("Light", ComponentTier.Simple, Summary = "A colour, a brightness, a reach and shadows on or off.")]
public sealed class SimpleLight : Component, ILightSource
{
    /// <summary>Directional (like the sun), point (a bulb) or spot (a cone).</summary>
    public LightType Kind { get; set; } = LightType.Point;

    public Vector4 Color { get; set; } = new(1f, 0.96f, 0.9f, 1f);
    public float Intensity { get; set; } = 1f;

    /// <summary>Point and spot lights: how far the light reaches, in metres.</summary>
    public float Range { get; set; } = 10f;

    /// <summary>Spot lights: the cone's full angle, in degrees.</summary>
    public float SpotAngle { get; set; } = 45f;

    /// <summary>Whether the light casts shadows (soft ones, at the usual strength).</summary>
    public bool CastShadows { get; set; } = true;

    ShadowMode ILightSource.Shadows => CastShadows ? ShadowMode.Soft : ShadowMode.None;
}
