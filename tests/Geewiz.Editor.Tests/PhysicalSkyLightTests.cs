using System.Numerics;
using Geewiz.Editor.Host.Graphics;

namespace Geewiz.Editor.Tests;

/// <summary>
/// The sky's light in the sun's own units (EnvironmentSettings.PhysicalSkyLight): sunlit and shadowed sides stand apart as much as the atmosphere says, more in
/// clean air than in hazy; cloud turns sunlight into a grey glow from the dome; scenes without it light as they did.
/// </summary>
public class PhysicalSkyLightTests
{
    static float Lum(Vector3 c) => 0.2126f * c.X + 0.7152f * c.Y + 0.0722f * c.Z;

    static Lighting Light(bool physical, float haze = 1, float hour = 12, float clouds = 0)
    {
        var scene = Scene.CreateDefault("Sky");
        var e = scene.Environment;
        (e.Sky, e.Ambient, e.SunFromTimeOfDay, e.TimeOfDay, e.Haze, e.PhysicalSkyLight, e.AmbientIntensity) = (SkyMode.Physical, AmbientMode.Sky, true, hour, haze, physical, 1);
        (e.Clouds, e.CloudCoverage) = (clouds > 0, clouds);
        Atmosphere.ApplySun(scene);
        return Lighting.From(scene);
    }

    /// <summary>The sun's light on level ground against the sky's.</summary>
    static float SunToSky(Lighting l) => Lum(l.Color) * MathF.Max(-l.Direction.Y, 0) / Lum(l.Ambient);

    [Fact]
    public void AtMidday_TheSunOutshinesTheSky_AsOutdoors()
    {
        var ratio = SunToSky(Light(physical: true));
        // Clear daylight: about 100,000 lux of sun against 10,000 to 20,000 of sky, more in very clean air.
        Assert.InRange(ratio, 4, 20);
        Assert.True(ratio > SunToSky(Light(physical: false)) * 1.5f, $"physical {ratio}, older {SunToSky(Light(physical: false))}");
    }

    [Fact]
    public void HazyAir_SoftensTheContrast_LowSunToo()
    {
        Assert.True(SunToSky(Light(true, haze: 4)) < SunToSky(Light(true, haze: 0.5f)));
        Assert.True(SunToSky(Light(true, hour: 7)) < SunToSky(Light(true, hour: 12)));
    }

    [Fact]
    public void ACloudDeck_LightsTheShadowsGrey_FromTheSunItHides()
    {
        var clear = Light(true);
        var overcast = Light(true, clouds: 0.95f);
        Assert.True(Lum(overcast.Ambient) > Lum(clear.Ambient) * 1.5f, $"{overcast.Ambient} vs {clear.Ambient}");
        // Greyer than the blue sky's light.
        float Blueness(Vector3 c) => c.Z / MathF.Max(c.X, 1e-4f);
        Assert.True(Blueness(overcast.Ambient) < Blueness(clear.Ambient));
    }

    [Fact]
    public void ThePhysicalSky_IsDrawnInTheSameUnitsAsTheLightItGives()
    {
        var env = new EnvironmentSettings { Sky = SkyMode.Physical, Haze = 1.5f, PhysicalSkyLight = true };
        var atmosphere = Atmosphere.From(env);
        // A white floor under the sky alone gives back the sky's cosine-weighted average radiance, so in the engine's units the ambient on level ground equals
        // that average drawn on the sky's scale.
        var sun = Vector3.Normalize(new Vector3(0, 0.8f, 0.6f));
        var (ambient, _) = atmosphere.AmbientLight(sun, Vector3.One);
        var apparent = atmosphere.Apparent(sun);
        var mean = atmosphere.Radiance(Vector3.UnitY, apparent) * 0.25f;
        for (var i = 0; i < 6; i++)
            mean += atmosphere.Radiance(new Vector3(MathF.Cos(i * MathF.PI / 3) * 0.8f, 0.6f, MathF.Sin(i * MathF.PI / 3) * 0.8f), apparent) * 0.125f;
        var drawn = mean * atmosphere.SkyScale + atmosphere.NightLight * MathF.PI * 2;   // (with the starlight the ambient adds)
        Assert.Equal(ambient.X, drawn.X, 4); Assert.Equal(ambient.Y, drawn.Y, 4); Assert.Equal(ambient.Z, drawn.Z, 4);
        // Without it the sky keeps its display constant.
        Assert.Equal(new Vector3(Atmosphere.SkyBrightness), Atmosphere.From(new EnvironmentSettings { Sky = SkyMode.Physical, Haze = 1.5f }).SkyScale);
    }

    [Fact]
    public void WithoutIt_SceneLightIsUnchanged_CloudsOrNot()
    {
        Assert.Equal(Light(false).Ambient, Light(false, clouds: 0.95f).Ambient);
    }
}
