using System.Numerics;

namespace Geewiz.Editor.Tests;

public class CloudTests
{
    static CloudView Clouds(float coverage = 0.5f, float time = 0, float shadow = 0.8f, Vector3? sun = null)
    {
        var environment = new EnvironmentSettings { Clouds = true, CloudCoverage = coverage, CloudShadowStrength = shadow, WindSpeed = 10, WindDirection = 0 };
        var lighting = new Lighting(-(sun ?? Vector3.UnitY), Vector3.One, Vector3.One * 0.2f) { SunLight = Vector3.One };
        return CloudView.From(environment, lighting, time, new GraphicsSettings())!.Value;
    }

    [Fact]
    public void Noise_FillsTheRange_AndIsTheSameEveryTime()
    {
        var noise = CloudNoise.Texture;
        Assert.Equal(CloudNoise.Size * CloudNoise.Size * CloudNoise.Size * 4, noise.Length);
        for (var channel = 0; channel < 3; channel++)
        {
            var values = Enumerable.Range(0, noise.Length / 4).Select(i => noise[i * 4 + channel]).ToArray();
            Assert.True(values.Max() - values.Min() > 120, $"channel {channel} spans {values.Min()}..{values.Max()}");
        }
        Assert.Equal(CloudNoise.Sample(new Vector3(0.3f, 0.6f, 0.1f)), CloudNoise.Sample(new Vector3(0.3f, 0.6f, 0.1f)));
        // It tiles: the far edge matches the near one.
        var (a, _, _) = CloudNoise.Sample(new Vector3(0, 0.5f, 0.5f));
        var (b, _, _) = CloudNoise.Sample(new Vector3(1, 0.5f, 0.5f));
        Assert.Equal(a, b, 3);
    }

    [Fact]
    public void Clouds_AreOffUnlessTurnedOn()
    {
        var lighting = Lighting.Default with { SunLight = Vector3.One };
        Assert.Null(CloudView.From(new EnvironmentSettings(), lighting, 0, new GraphicsSettings()));
        Assert.Equal(96, Clouds().Steps);
        Assert.Equal(48, CloudView.From(new EnvironmentSettings { Clouds = true }, lighting, 0, new GraphicsSettings { CloudQuality = CloudQuality.Low })!.Value.Steps);
    }

    [Fact]
    public void Density_OnlyInsideTheLayer_AndFollowsCoverage()
    {
        var mid = 1500 + 1500 * 0.4f;
        var points = Enumerable.Range(0, 400).Select(i => new Vector2(i * 137.3f, i * 91.7f)).ToArray();
        float Covered(CloudView c) => points.Count(p => c.DensityAt(p, mid) > 0) / (float)points.Length;

        Assert.Equal(0, Covered(Clouds(coverage: 0)));
        var half = Covered(Clouds(coverage: 0.5f));
        var most = Covered(Clouds(coverage: 0.9f));
        Assert.InRange(half, 0.1f, 0.8f);
        Assert.True(most > half);
        Assert.All(points, p => Assert.Equal(0, Clouds(0.9f).DensityAt(p, 1000)));  // below the base
        Assert.All(points, p => Assert.Equal(0, Clouds(0.9f).DensityAt(p, 3100)));  // above the top
    }

    [Fact]
    public void Wind_CarriesTheClouds()
    {
        // Wind towards −Z at 10 m/s: after 20 s, what was at z is at z − 200.
        var before = Clouds(time: 0);
        var after = Clouds(time: 20);
        foreach (var x in new[] { 100f, 1300f, 4200f })
            // The broad shape moves as one; the fine detail runs a little ahead of it, so clouds change as they go.
            Assert.Equal(before.DensityAt(new Vector2(x, 500), 2100, withDetail: false), after.DensityAt(new Vector2(x, 300), 2100, withDetail: false), 4);
    }

    [Fact]
    public void Shadows_FallUnderClouds()
    {
        var overcast = Clouds(coverage: 1);
        var clear = Clouds(coverage: 0);
        Assert.Equal(1,overcast.ShadowAt(new Vector3(0,overcast.Base+overcast.Thickness+1,0)));
        var points = Enumerable.Range(0, 50).Select(i => new Vector3(i * 211f, 0, i * 97f)).ToArray();
        Assert.All(points, p => Assert.Equal(1, clear.ShadowAt(p)));
        Assert.True(points.Average(p => overcast.ShadowAt(p)) < 0.5f);
        Assert.All(points, p => Assert.InRange(overcast.ShadowAt(p), 1 - 0.8f - 1e-4f, 1)); // never darker than the strength allows
        Assert.All(points, p => Assert.Equal(1, Clouds(coverage: 1, shadow: 0).ShadowAt(p)));
        Assert.All(points, p => Assert.Equal(1, Clouds(coverage: 1, sun: Vector3.Normalize(new Vector3(1, -0.2f, 0))).ShadowAt(p))); // sun down
    }

    [Fact]
    public void Shaders_GetCloudShadows()
    {
        var glsl = Shaders.FragmentSource(Shaders.Find("Lit")!);
        Assert.Contains("float CloudDensityAt(vec2 xz, float height, bool withDetail)", glsl);
        Assert.Contains("Shadow = ComputeShadow() * CloudShadow();", glsl);
        Assert.NotNull(Shaders.Parse("properties { float CloudShadow = 1 }\nsurface { return vec4(1); }", "X").Error); // reserved
    }
}

public class SkyBodyTests
{
    static (Scene Scene, Light Light) SceneWithSun(float elevation, SkyMode sky = SkyMode.Gradient)
    {
        var scene = new Scene();
        scene.Environment.Sky = sky;
        var entity = new Entity { Name = "Sun" };
        entity.Transform.Rotation = new Vector3(-elevation, 0, 0);
        var light = new Light();
        entity.Add(light);
        scene.Attach(entity, null);
        return (scene, light);
    }

    [Fact]
    public void Discs_TakeTheirSizeAndLookFromTheLight()
    {
        var (scene, light) = SceneWithSun(40);
        (light.AngularDiameter, light.LimbDarkening, light.FlareStrength, light.SurfaceTint) = (10, 0.25f, 0, new Vector4(1, 0, 0, 1));
        var body = SkyView.From(scene, Lighting.From(scene)).Bodies.Single();
        Assert.Equal(MathF.Cos(float.DegreesToRadians(5)), body.CosRadius, 5);
        Assert.Equal(0.25f, body.LimbDarkening);
        Assert.Equal(Vector3.Zero, body.FlareColor);
        Assert.Equal(0, body.DiscColor.Y); // tinted red
        Assert.True(body.DiscColor.X > 0);
    }

    [Fact]
    public void SeveralDirectionalLights_ShowAsSunsAndMoons()
    {
        var (scene, _) = SceneWithSun(40);
        for (var i = 0; i < 5; i++)
        {
            var moon = new Entity { Name = $"Moon {i}" };
            moon.Transform.Rotation = new Vector3(-20, i * 40, 0);
            moon.Add(new Light { Intensity = 0.1f });
            scene.Attach(moon, null);
        }
        var point = new Entity { Name = "Lamp" };
        point.Add(new Light { Kind = LightType.Point });
        scene.Attach(point, null);
        Assert.Equal(SkyView.MaxBodies, SkyView.From(scene, Lighting.From(scene)).Bodies.Length);
    }

    [Fact]
    public void InAPhysicalSky_LowSunsAreDimmerRedderAndSquashed()
    {
        var (high, _) = SceneWithSun(50, SkyMode.Physical);
        var (low, _) = SceneWithSun(1, SkyMode.Physical);
        var up = SkyView.From(high, Lighting.From(high)).Bodies.Single();
        var down = SkyView.From(low, Lighting.From(low)).Bodies.Single();
        Assert.True(down.DiscColor.Length() < up.DiscColor.Length());
        Assert.True(down.DiscColor.X / down.DiscColor.Z > up.DiscColor.X / up.DiscColor.Z);
        Assert.True(down.Flattening < 0.95f);
        Assert.Equal(1, up.Flattening, 2);
    }

    [Fact]
    public void SkySettings_SaveWithTheLight()
    {
        var (scene, light) = SceneWithSun(30);
        (light.AngularDiameter, light.FlareTint, light.ShowInSky) = (0.53f, new Vector4(1, 0.5f, 0.2f, 1), false);
        scene.Environment.Clouds = true;
        scene.Environment.CloudCoverage = 0.7f;
        var loaded = SceneFile.Deserialize(SceneFile.Serialize(scene));
        var copy = loaded.All().SelectMany(e => e.Components.OfType<Light>()).Single();
        Assert.Equal((0.53f, new Vector4(1, 0.5f, 0.2f, 1), false), (copy.AngularDiameter, copy.FlareTint, copy.ShowInSky));
        Assert.Equal((true, 0.7f), (loaded.Environment.Clouds, loaded.Environment.CloudCoverage));
    }
}
