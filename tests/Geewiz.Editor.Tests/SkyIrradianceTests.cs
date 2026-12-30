using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;
using Geewiz.Editor.Host.Extensions;

namespace Geewiz.Editor.Tests;

/// <summary>Sky ambient by the way a surface faces: the maths of the nine coefficients, what the physical and gradient skies make of them, and what the shaders and settings do with them.</summary>
public class SkyIrradianceTests
{
    static float Luminance(Vector3 c) => 0.3f * c.X + 0.59f * c.Y + 0.11f * c.Z;

    [Fact]
    public void AUniformSky_GivesTheSameAmbientToEverySurface_AndTheAnchorIsExact()
    {
        var up = new Vector3(0.4f, 0.5f, 0.6f);
        var coefficients = SkyIrradiance.Project(_ => new Vector3(2, 3, 4), up);
        foreach (var n in new[] { Vector3.UnitY, -Vector3.UnitY, Vector3.UnitX, Vector3.Normalize(new Vector3(1, 1, -1)) })
        {
            var a = SkyIrradiance.Evaluate(coefficients, n);
            Assert.Equal(Luminance(up), Luminance(a), 1);                                         // nothing varies (a hundred samples: within a percent): one colour everywhere, as bright as asked
        }
        Assert.Equal(Luminance(up), Luminance(SkyIrradiance.Evaluate(coefficients, Vector3.UnitY)), 4);
        // Black sky or zero ambient: no light, and no NaN.
        Assert.Equal(Vector3.Zero, SkyIrradiance.Evaluate(SkyIrradiance.Project(_ => Vector3.One, Vector3.Zero), Vector3.UnitX));
        Assert.All(SkyIrradiance.Project(_ => Vector3.Zero, Vector3.One), c => Assert.False(float.IsNaN(c.X)));
    }

    [Fact]
    public void ALightOnOneSide_LightsThatSideMore_AndSmoothly()
    {
        // Light only from the +X half of the sky: surfaces facing +X get more than ones facing −X, with the other directions in between.
        var coefficients = SkyIrradiance.Project(d => d.X > 0 ? new Vector3(1, 0.8f, 0.6f) * (1 + d.X) : new Vector3(0.1f), Vector3.One);
        var toward = Luminance(SkyIrradiance.Evaluate(coefficients, Vector3.UnitX));
        var across = Luminance(SkyIrradiance.Evaluate(coefficients, Vector3.UnitZ));
        var away = Luminance(SkyIrradiance.Evaluate(coefficients, -Vector3.UnitX));
        Assert.True(toward > across && across > away, $"{toward} > {across} > {away}");
        var previous = float.MaxValue;
        for (var degrees = 0; degrees <= 180; degrees += 15)
        {
            var a = float.DegreesToRadians(degrees);
            var l = Luminance(SkyIrradiance.Evaluate(coefficients, new Vector3(MathF.Cos(a), 0, MathF.Sin(a))));
            Assert.True(l <= previous + 0.02f, $"{degrees}°: {l} after {previous}");           // turning away from the light dims (a hair of ringing at the far side is the price of nine numbers)
            previous = l;
        }
    }

    [Fact]
    public void ABrightSkyAboveAndADarkGroundBelow_LightsTopsMoreThanUndersides()
    {
        var coefficients = SkyIrradiance.Project(d => d.Y > 0 ? new Vector3(1, 1, 1.2f) : new Vector3(0.15f), new Vector3(0.5f));
        Assert.True(Luminance(SkyIrradiance.Evaluate(coefficients, Vector3.UnitY)) > Luminance(SkyIrradiance.Evaluate(coefficients, Vector3.UnitX)) * 1.05f);
        Assert.True(Luminance(SkyIrradiance.Evaluate(coefficients, Vector3.UnitX)) > Luminance(SkyIrradiance.Evaluate(coefficients, -Vector3.UnitY)));
        // The sum is never negative, whatever the lobes do.
        var lopsided = SkyIrradiance.Project(d => d.Y > 0.9f ? new Vector3(50) : Vector3.Zero, Vector3.One);
        for (var i = 0; i < 200; i++)
        {
            var n = Vector3.Normalize(new Vector3(MathF.Sin(i * 1.7f), MathF.Cos(i * 0.9f), MathF.Sin(i * 0.31f) + 0.01f));
            var a = SkyIrradiance.Evaluate(lopsided, n);
            Assert.True(a.X >= 0 && a.Y >= 0 && a.Z >= 0);
        }
    }

    // ---------------------------------------------------------------- the scene's sky

    static Scene Sunset(Action<EnvironmentSettings>? setup = null)
    {
        var scene = Scene.CreateDefault("Sky");
        (scene.Environment.Sky, scene.Environment.SunFromTimeOfDay, scene.Environment.TimeOfDay) = (SkyMode.Physical, true, 19.3f);
        setup?.Invoke(scene.Environment);
        Atmosphere.ApplySun(scene);
        return scene;
    }

    [Fact]
    public void ThePhysicalSky_IsWarmerOnTheSideOfTheSetSun_AndCoolerOnTheOther()
    {
        var scene = Sunset(e => e.DirectionalAmbient = 1);
        var lighting = Lighting.From(scene);
        Assert.NotNull(lighting.AmbientSh);
        Assert.Equal(SkyIrradiance.Count, lighting.AmbientSh!.Length);
        var toSun = -lighting.Direction;
        var flat = Vector3.Normalize(new Vector3(toSun.X, 0, toSun.Z));
        var warm = lighting.AmbientFor(flat);
        var cool = lighting.AmbientFor(-flat);
        Assert.True(warm.X / warm.Z > cool.X / cool.Z * 1.05f, $"{warm} facing the sun, {cool} facing away");   // the redder side
        Assert.True(Luminance(warm) > Luminance(cool));
        // Facing up it is the flat ambient the scene had (the amount is the setting's, the variation the sky's).
        Assert.Equal(Luminance(lighting.Ambient), Luminance(lighting.AmbientFor(Vector3.UnitY)), 3);
        // Up is brighter than down, and nothing is black by day.
        Assert.True(Luminance(lighting.AmbientFor(Vector3.UnitY)) > Luminance(lighting.AmbientFor(-Vector3.UnitY)));
        Assert.True(Luminance(cool) > 0.01f);
    }

    [Fact]
    public void ThePhysicalSkysAmbient_FollowsTheSun_AndIsWorkedOutOncePerSettings()
    {
        var noon = Lighting.From(Sunset(e => e.TimeOfDay = 12));
        var dusk = Lighting.From(Sunset());
        Assert.NotNull(noon.AmbientSh);
        Assert.NotEqual(noon.AmbientSh![0], dusk.AmbientSh![0]);
        Assert.Same(dusk.AmbientSh, Lighting.From(Sunset()).AmbientSh);                            // the same sky: the same coefficients, not worked out again
        Assert.NotSame(dusk.AmbientSh, Lighting.From(Sunset(e => e.Haze = 2.5f)).AmbientSh);
    }

    [Fact]
    public void AGradientSky_GivesItsColoursToTheirDirections_AndOtherAmbientsStayFlat()
    {
        var scene = Scene.CreateDefault("Gradient");
        (scene.Environment.Sky, scene.Environment.SkyTop, scene.Environment.SkyHorizon, scene.Environment.SkyGround) =
            (SkyMode.Gradient, new Vector4(0.1f, 0.3f, 1, 1), new Vector4(0.9f, 0.8f, 0.7f, 1), new Vector4(0.2f, 0.12f, 0.05f, 1));
        var lighting = Lighting.From(scene);
        Assert.NotNull(lighting.AmbientSh);
        Assert.True(lighting.AmbientFor(Vector3.UnitY).Z / lighting.AmbientFor(Vector3.UnitY).X > lighting.AmbientFor(-Vector3.UnitY).Z / lighting.AmbientFor(-Vector3.UnitY).X);   // bluer up, browner down

        scene.Environment.DirectionalAmbient = 0;
        var flat = Lighting.From(scene);
        Assert.Null(flat.AmbientSh);
        Assert.True(Vector3.Distance(Vector3.Lerp(flat.AmbientBelow ?? flat.Ambient * 0.4f, flat.Ambient, 0.75f), flat.AmbientFor(new Vector3(0.8660254f, 0.5f, 0))) < 1e-3f);
        scene.Environment.DirectionalAmbient = 1;
        scene.Environment.Ambient = AmbientMode.Color;
        Assert.Null(Lighting.From(scene).AmbientSh);                                               // a chosen colour fills every side
        scene.Environment.Ambient = AmbientMode.Sky;
        scene.Environment.Sky = SkyMode.Color;
        Assert.Null(Lighting.From(scene).AmbientSh);                                               // one flat colour of sky has nothing to vary
    }

    // ---------------------------------------------------------------- shaders, the setting

    [Fact]
    public void TheShadersEvaluateTheSameSum_FromTheUniforms()
    {
        var glsl = Shaders.FragmentSource(Shaders.Find("Lit")!);
        Assert.Contains("uniform vec3 uAmbientSh[9];", glsl);
        Assert.Contains("vec3 AmbientAt(vec3 n)", glsl);
        Assert.Contains("uAmbientSh[6] * (3.0 * n.z * n.z - 1.0)", glsl);
        Assert.Contains("Ambient = AmbientAt(Normal);", glsl);
        Assert.DoesNotContain("Ambient = mix(uAmbientBelow, uAmbient, Normal.y * 0.5 + 0.5)", glsl);
        // The shader's sum and the code's are one: folded coefficients, plain products.
        var coefficients = SkyIrradiance.Project(d => new Vector3(1 + d.X, 1 + d.Y, 1 + d.Z), new Vector3(0.5f));
        var lighting = new Lighting(-Vector3.UnitY, Vector3.One, Vector3.One) { AmbientSh = SkyIrradiance.ForShader(coefficients) };
        foreach (var n in new[] { Vector3.UnitX, new Vector3(0.3f, 0.8f, -0.5f), -Vector3.UnitY })
        {
            var unit = Vector3.Normalize(n);
            Assert.True(Vector3.Distance(SkyIrradiance.Evaluate(coefficients, unit), lighting.AmbientFor(unit)) < 1e-3f);
        }
    }

    [Fact]
    public void TheSettingIsSaved_AndThePanelOffersIt()
    {
        var scene = Scene.CreateDefault("Save");
        Assert.Equal(0.6f, scene.Environment.DirectionalAmbient);                                 // on by default, partly
        scene.Environment.DirectionalAmbient = 0.25f;
        var loaded = SceneFile.Deserialize(SceneFile.Serialize(scene));
        Assert.Equal(0.25f, loaded.Environment.DirectionalAmbient);

        var editor = new EditorContext();
        new ExtensionHost(editor).LoadBuiltin(typeof(EnvironmentPanel).Assembly, "Standard");
        var gui = new FakeGui { Pages = { ["environment"] = "Ambient Light" } };
        editor.Panels.Open("geewiz.environment").OnGui(gui);
        Assert.Contains("DirectionalAmbient", gui.Drawn.Select(d => d.Replace(" ", "")));
    }

    [Fact]
    public void TheStrengthBlendsFromTheFlatAmbient_AndUpIsTheSameAtEverySetting()
    {
        var noon = (Action<EnvironmentSettings>)(e => e.TimeOfDay = 12);
        Lighting At(float strength) => Lighting.From(Sunset(e => { noon(e); e.DirectionalAmbient = strength; }));
        var (none, half, full) = (At(0), At(0.5f), At(1));
        Assert.Null(none.AmbientSh);
        var side = Vector3.UnitX;
        float Side(Lighting l) => Luminance(l.AmbientFor(side));
        // By day the side of a wall gets more from the whole sky than from the flat model, and half the strength is half way.
        Assert.True(Side(full) > Side(none) * 1.5f, $"{Side(none)} -> {Side(full)}");
        Assert.InRange(Side(half), Side(none) * 1.1f, Side(full));
        foreach (var l in new[] { none, half, full }) Assert.Equal(Luminance(none.Ambient), Luminance(l.AmbientFor(Vector3.UnitY)), 3);
        // At strength 0 the code's blend is the shaders' (mix of below and above by height), and so is the coefficient form of it at any strength.
        var tilted = Vector3.Normalize(new Vector3(0.5f, 0.7f, 0.2f));
        Assert.True(Vector3.Distance(none.AmbientFor(tilted), Vector3.Lerp(none.AmbientBelow!.Value, none.Ambient, tilted.Y * 0.5f + 0.5f)) < 1e-4f);
    }
}
