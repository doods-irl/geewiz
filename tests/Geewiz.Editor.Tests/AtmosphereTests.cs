using System.Numerics;
using Geewiz.Editor.Builtins;

namespace Geewiz.Editor.Tests;

public class AtmosphereTests
{
    static readonly Atmosphere Earth = new();

    static Vector3 SunAt(float elevationDegrees, float azimuthDegrees = 0)
    {
        var (e, a) = (float.DegreesToRadians(elevationDegrees), float.DegreesToRadians(azimuthDegrees));
        return new Vector3(MathF.Sin(a) * MathF.Cos(e), MathF.Sin(e), -MathF.Cos(a) * MathF.Cos(e));
    }

    [Fact]
    public void TheDaySky_IsBlueOverhead()
    {
        var zenith = Earth.Radiance(Vector3.UnitY, SunAt(60));
        Assert.True(zenith.Z > zenith.Y && zenith.Y > zenith.X, zenith.ToString());
    }

    [Fact]
    public void Sunlight_TurnsGoldThenRed_TowardsTheHorizon_AndGoesAtNight()
    {
        var noon = Earth.SunTint(SunAt(80));
        Assert.Equal(1, noon.X, 1);
        Assert.Equal(1, noon.Z, 1);

        var golden = Earth.SunTint(SunAt(4));
        Assert.True(golden.X > golden.Y && golden.Y > golden.Z, golden.ToString()); // warm
        Assert.True(golden.Z < 0.5f);

        var low = Earth.SunTint(SunAt(0.5f));
        Assert.True(low.X / MathF.Max(low.Z, 1e-6f) > golden.X / golden.Z); // redder still

        Assert.Equal(Vector3.Zero, Earth.SunTint(SunAt(-10))); // below the horizon: the planet's in the way
    }

    [Fact]
    public void Ozone_KeepsTwilightBlue()
    {
        var sun = SunAt(-3);
        var with = Earth.Radiance(Vector3.UnitY, sun);
        var without = new Atmosphere { Ozone = Vector3.Zero }.Radiance(Vector3.UnitY, sun);
        Assert.True(with.Z / with.X > without.Z / without.X, $"{with} vs {without}");
    }

    [Fact]
    public void Haze_BrightensTheSkyAroundTheSun()
    {
        var sun = SunAt(30);
        var near = Vector3.Normalize(sun + new Vector3(0.05f, 0, 0));
        var clear = new Atmosphere { MieScattering = 0, MieExtinction = 0 }.Radiance(near, sun);
        var hazy = Earth.Radiance(near, sun);
        Assert.True(hazy.X > clear.X * 1.5f, $"{hazy} vs {clear}");
    }

    [Fact]
    public void Looking_Down_SeesTheLitGround()
    {
        var down = Earth.Radiance(-Vector3.UnitY, SunAt(45));
        Assert.True(down.Length() > 0);
        Assert.Equal(Vector3.Zero, new Atmosphere { GroundAlbedo = Vector3.Zero, Rayleigh = Vector3.Zero, MieScattering = 0, MieExtinction = 0 }
            .Radiance(-Vector3.UnitY, SunAt(45)));
    }

    [Fact]
    public void Refraction_LiftsAndFlattensTheSun_NearTheHorizon()
    {
        Assert.InRange(Atmosphere.RefractionDegrees(0), 0.45f, 0.62f); // about half a degree, as on Earth
        Assert.InRange(Atmosphere.RefractionDegrees(85), 0f, 0.01f);
        var setting = SunAt(-0.3f);
        Assert.True(Atmosphere.ApparentSun(setting).Y > 0); // still visible after it has set
        Assert.True(Atmosphere.SunFlattening(SunAt(0)) < 0.9f);
        Assert.Equal(1, Atmosphere.SunFlattening(SunAt(60)), 2);
        Assert.Equal(setting, new Atmosphere { Refraction = false }.Apparent(setting));
    }

    [Fact]
    public void SunDirection_FollowsTheTimeOfDay()
    {
        // Midsummer at 45° north: 68.4° high at noon, in the south (+Z when north is −Z).
        var noon = Atmosphere.SunDirection(12, 45, 172);
        Assert.Equal(68.4f, float.RadiansToDegrees(MathF.Asin(noon.Y)), 0);
        Assert.True(noon.Z > 0);
        Assert.True(Atmosphere.SunDirection(8, 45, 172).X > 0);   // morning: east (+X)
        Assert.True(Atmosphere.SunDirection(18, 45, 172).X < 0);  // evening: west
        Assert.True(Atmosphere.SunDirection(0, 45, 172).Y < 0);   // midnight: below the horizon
        Assert.InRange(float.RadiansToDegrees(MathF.Asin(Atmosphere.SunDirection(12, 0, 80).Y)), 89f, 90f); // equinox, equator: overhead
        var turned = Atmosphere.SunDirection(12, 45, 172, northHeading: 90);
        Assert.True(turned.X < -0.3f, turned.ToString()); // north turned to +X puts the noon sun at −X
    }

    [Fact]
    public void TheMainLight_TurnsToTheSun_WhenTheTimeOfDayDrivesIt()
    {
        var scene = Scene.CreateDefault("Sky");
        var light = scene.All().SelectMany(e => e.Components.OfType<Light>()).First(l => l.Kind == LightType.Directional);
        scene.Environment.SunFromTimeOfDay = true;
        scene.Environment.TimeOfDay = 17;
        Atmosphere.ApplySun(scene);

        var sun = Atmosphere.SunDirection(17, scene.Environment.Latitude, scene.Environment.DayOfYear);
        Assert.Equal(0, Vector3.Distance(light.Entity!.Transform.Forward(), -sun), 3); // light travels away from the sun

        using var runner = new ScriptRunner(scene); // scripts animating TimeOfDay move it while playing
        scene.Environment.TimeOfDay = 9;
        runner.Tick(1 / 60f);
        Assert.Equal(0, Vector3.Distance(light.Entity.Transform.Forward(), -Atmosphere.SunDirection(9, 45, 172)), 3);
    }

    [Fact]
    public void PhysicalSky_TintsTheSceneLight_AndAmbient()
    {
        var scene = Scene.CreateDefault("Sky");
        scene.Environment.Sky = SkyMode.Physical;
        scene.Environment.SunFromTimeOfDay = true;
        scene.Environment.TimeOfDay = 12;
        Atmosphere.ApplySun(scene);
        var noon = Lighting.From(scene);
        scene.Environment.TimeOfDay = 19.4f;
        Atmosphere.ApplySun(scene);
        var golden = Lighting.From(scene);

        Assert.True(golden.Color.X > golden.Color.Z * 2, golden.Color.ToString());
        Assert.True(golden.Color.Length() < noon.Color.Length());
        Assert.True(noon.Ambient.Z > noon.Ambient.X); // a blue sky's light
        Assert.Equal(noon.SunLight, golden.SunLight); // the light itself is unchanged

        var sky = SkyView.From(scene, golden);
        Assert.NotNull(sky.Physical);
        Assert.True(sky.Physical!.SunDirection.Y > -golden.Direction.Y); // refraction lifts it
    }

    [Fact]
    public void AtmosphereFog_DimsBlueFirst_AndIsBrighterTowardsTheSun()
    {
        var scene = Scene.CreateDefault("Sky");
        (scene.Environment.Sky, scene.Environment.Fog, scene.Environment.SunFromTimeOfDay, scene.Environment.TimeOfDay) =
            (SkyMode.Physical, FogMode.Atmosphere, true, 19.3f);
        Atmosphere.ApplySun(scene);
        var fog = FogView.From(scene.Environment, Lighting.From(scene))!.Value;

        Assert.True(fog.Extinction.Z > fog.Extinction.X);
        Assert.True(fog.Amount(500) > fog.Amount(50));
        Assert.True(fog.SunColor.X + fog.SunColor.Y + fog.SunColor.Z > fog.Color.X + fog.Color.Y + fog.Color.Z, $"{fog.SunColor} vs {fog.Color}"); // brighter towards the sun
        Assert.True(fog.Color.X > fog.Color.Z); // a golden-hour horizon

        var glsl = Shaders.FragmentSource(Shaders.Find("Lit")!);
        Assert.Contains("FogAmount3(", glsl);
        Assert.Contains("uniform vec3 uFogExtinction;", glsl);
    }

    [Fact]
    public void PhysicalSettings_SaveWithTheScene()
    {
        var scene = new Scene();
        (scene.Environment.Sky, scene.Environment.Haze, scene.Environment.TimeOfDay, scene.Environment.SunFromTimeOfDay) = (SkyMode.Physical, 3, 18.5f, true);
        var loaded = SceneFile.Deserialize(SceneFile.Serialize(scene)).Environment;
        Assert.Equal((SkyMode.Physical, 3f, 18.5f, true), (loaded.Sky, loaded.Haze, loaded.TimeOfDay, loaded.SunFromTimeOfDay));
    }

    [Fact]
    public void ToDisplay_MapsBrightLightIntoRange()
    {
        Assert.Equal(Vector3.Zero, Atmosphere.ToDisplay(Vector3.Zero, 1));
        var bright = Atmosphere.ToDisplay(new Vector3(100), 1);
        Assert.InRange(bright.X, 0.95f, 1f);
        Assert.True(Atmosphere.ToDisplay(new Vector3(0.2f), 2).X > Atmosphere.ToDisplay(new Vector3(0.2f), 1).X); // exposure
    }
}
