using System.Numerics;

namespace Geewiz;

/// <summary>
/// How a new scene is lit and photographed: a sun and sky of the same air at their real strengths, haze between the hills, clouds with shadows, light bounced off the ground, shade in the
/// corners, and a camera that sets its own exposure. Living Land's natural light is this too.
/// </summary>
public static class NaturalLook
{
    /// <summary>The object holding the camera effects in a new scene.</summary>
    public const string VolumeName = "Natural Look";

    /// <summary>The sun an hour or two before evening, in clear air.</summary>
    static readonly Vector4 SunColour = new(1, .905f, .765f, 1);

    public static void Sky(EnvironmentSettings env)
    {
        (env.Sky, env.SunFromTimeOfDay, env.Exposure, env.Haze, env.AirColor) = (SkyMode.Physical, false, 0, 1.6f, new(.285f, .525f, 1, 1));
        (env.Fog, env.AtmosphereFogScale, env.AerialPerspectiveLut, env.SkyViewLut) = (FogMode.Atmosphere, 2.4f, true, true);
        (env.Ambient, env.PhysicalSkyLight, env.LandscapeBounce, env.CanopyShade, env.AmbientIntensity) = (AmbientMode.Sky, true, 1, 1, 1);
        // (what the land below sends back up: soil and leaves reflect about an eighth, a third of what the sky's own bare planet does, and that lit every trunk and overhang from beneath)
        env.GroundColor = new(.13f, .13f, .085f, 1);
        (env.WindStrength, env.WindGustiness) = (.2f, .36f);
        (env.Clouds, env.CloudCoverage, env.CloudShadows, env.CloudShadowStrength) = (true, .42f, true, .55f);
        (env.CloudBase, env.CloudThickness, env.CloudHigh, env.MultipleScattering) = (2050, 1100, .55f, .8f);
    }

    public static void Sun(Light sun) => (sun.Color, sun.Intensity, sun.Shadows, sun.ShadowStrength, sun.ShadowDistance, sun.ShadowResolution) =
        (SunColour, PhysicalCamera.SunIntensity(120_000, SunColour), ShadowMode.Soft, .95f, 420, ShadowResolution.VeryHigh);

    // (it may open up three stops: the floor of a wood gets a twentieth of the light of a meadow, and an eye that walks in from one gets used to it)
    public static Volume Effects() => new()
    {
        IsGlobal = true,
        Exposure = new ExposureOverride { Active = true, Mode = ExposureMode.Automatic, Minimum = -1.5f, Maximum = 3.4f, Compensation = -.3f },
        Tonemapping = new TonemappingOverride { Active = true, Mode = Tonemapping.ACES },
        VolumetricFog = new VolumetricFogOverride { Active = true, Density = .0011f, HeightFalloff = .02f, Ambient = .2f, MaxDistance = 240, Intensity = 1, Anisotropy = .55f, Distant = .02f },
        ScreenLighting = new ScreenLightingOverride { Active = true, Bounce = .75f, Radius = 3.4f, ContactShadows = true, ContactLength = .74f },
        AmbientOcclusion = new AmbientOcclusionOverride { Active = true, IndirectOnly = true, HorizonSampling = true, Intensity = .8f, Radius = 1.8f },
        Bloom = new BloomOverride { Active = true, Intensity = .12f, Threshold = 1.2f, Scatter = .65f },
    };
}
