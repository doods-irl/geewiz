using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>Fog, sky and clouds agreeing: fog under cloud is dim, fog with a height thins upwards, and the director's mist lies on the sea.</summary>
public class SharedAtmosphereTests
{
    static CloudView Clouds(float coverage, float density = 1) =>
        new(coverage, density, 600, 800, 5000, 0.5f, Vector2.Zero, 0, 0.6f, Vector3.UnitY, Vector3.One, Vector3.One, 64);

    [Fact]
    public void UnderAThickSheet_TheFogIsDimmerAndGreyer_AndUnderOpenSkyItIsAsItWas()
    {
        var fog = new FogView(FogMode.Exponential, new Vector3(0.9f, 0.9f, 0.9f), 0, 1, 0.01f, SunColor: new Vector3(1, 0.9f, 0.7f));
        Assert.Equal(fog, fog.UnderClouds(Clouds(0.1f), new Vector3(0, 10, 0)));      // fair weather: no change
        var dull = fog.UnderClouds(Clouds(1), new Vector3(0, 10, 0));
        Assert.True(dull.Color.X < 0.7f && dull.Color.Z > dull.Color.X);               // darker, and a cooler grey
        Assert.Equal(dull.Color, dull.SunColor);                                       // no glow towards a sun the cloud hides
        Assert.Equal(fog, fog.UnderClouds(null, Vector3.Zero));
        Assert.Equal(0, Clouds(1).SkyShadeAt(new Vector3(0, 5000, 0)));                // above the clouds: open sky
    }

    [Fact]
    public void FogWithAHeight_ThinsUpwards_FromItsFloor()
    {
        var environment = new EnvironmentSettings { Fog = FogMode.Exponential, FogDensity = 0.02f, FogHeight = 60, FogFloor = 10 };
        var fog = FogView.From(environment)!.Value;
        Assert.Equal(20, fog.ScaleHeight);
        Assert.Equal(10, fog.Floor);
        var level = fog.Amount(200, 10, 10);                    // along the floor: as thick as ever
        Assert.Equal(1 - MathF.Exp(-0.02f * 200), level, 4);
        Assert.True(fog.Amount(200, 10, 190) < level * 0.5f);  // the same distance, climbing out of it
        environment.FogHeight = 0;
        Assert.Equal(0, FogView.From(environment)!.Value.ScaleHeight);   // no height: the same all the way up
    }

    [Fact]
    public void TheShadersFogTheSkyLikeTheFarthestLand()
    {
        var glsl = Shaders.FragmentSource(Shaders.Find("Lit")!);
        Assert.Contains("uniform float uFogFloor;", glsl);
        Assert.Contains("return 1.0 - exp(-uFogDensity * distance * FogHeightFactor());", glsl);
    }

    [Fact]
    public void TheDirectorsMist_LiesOnTheSea()
    {
        var scene = new Scene();
        var sea = new Entity { Name = "Sea" };
        sea.Transform.Position = new Vector3(0, 4, 0);
        sea.Add(new Water { Infinite = true, UseWind = false, WaveHeight = 0 });
        scene.Attach(sea, null);
        EnvironmentPreset.Find("Coastal Mist")!.ApplyTo(scene);
        Assert.Equal(FogMode.Exponential, scene.Environment.Fog);
        Assert.Equal(60, scene.Environment.FogHeight);
        Assert.Equal(4, scene.Environment.FogFloor);
    }
}
