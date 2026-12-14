using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;

namespace Geewiz.Editor.Tests;

/// <summary>More than one directional light: the first is the main one (shadows, sky tint); the next few add their light without shadows.</summary>
public class ExtraSunTests
{
    static Entity AddSun(Scene scene, string name, Vector3 rotation, Vector4? color = null, float intensity = 1, bool enabled = true, Entity? parent = null)
    {
        var entity = new Entity { Name = name };
        entity.Transform.Rotation = rotation;
        entity.Add(new Light { Kind = LightType.Directional, Color = color ?? Vector4.One, Intensity = intensity, Enabled = enabled });
        scene.Attach(entity, parent);
        return entity;
    }

    static Scene Empty() => new() { Name = "Sky" };

    // ---------------------------------------------------------------- what the scene gives the renderer

    [Fact]
    public void ASingleDirectionalLight_HasNoExtras()
    {
        var scene = Empty();
        AddSun(scene, "Sun", new Vector3(-50, 20, 0));
        Assert.Empty(Lighting.From(scene).Suns);
    }

    [Fact]
    public void TheFirstDirectionalLight_IsTheMainOne_AndTheOthersAreExtras()
    {
        var scene = Empty();
        var sun = AddSun(scene, "Sun", new Vector3(-50, 20, 0), new Vector4(1, 0.9f, 0.7f, 1), 2);
        var moon = AddSun(scene, "Moon", new Vector3(-30, 160, 0), new Vector4(0.3f, 0.4f, 1, 1), 0.5f);
        var fill = AddSun(scene, "Fill", new Vector3(-80, 0, 0), new Vector4(1, 0, 0, 1), 3);

        var lighting = Lighting.From(scene);

        Assert.Equal(sun.Transform.Forward(), lighting.Direction);
        Assert.Equal(new Vector3(2, 1.8f, 1.4f), lighting.Color);
        Assert.Equal(2, lighting.Suns.Length);
        Assert.Equal(moon.Transform.Forward(), lighting.Suns[0].Direction);
        Assert.Equal(new Vector3(0.15f, 0.2f, 0.5f), lighting.Suns[0].Color);          // colour × intensity
        Assert.Equal(fill.Transform.Forward(), lighting.Suns[1].Direction);
        Assert.Equal(new Vector3(3, 0, 0), lighting.Suns[1].Color);
    }

    [Fact]
    public void LightsThatAreOffOrInInactiveObjects_AreLeftOut()
    {
        var scene = Empty();
        AddSun(scene, "Sun", new Vector3(-50, 0, 0));
        AddSun(scene, "Off", new Vector3(-10, 0, 0), enabled: false);
        var hidden = AddSun(scene, "Hidden", new Vector3(-20, 0, 0));
        hidden.Active = false;
        var kept = AddSun(scene, "Kept", new Vector3(-30, 0, 0));

        var lighting = Lighting.From(scene);

        Assert.Single(lighting.Suns);
        Assert.Equal(kept.Transform.Forward(), lighting.Suns[0].Direction);
    }

    [Fact]
    public void WhenTheMainLightIsRemoved_TheNextBecomesIt()
    {
        var scene = Empty();
        var first = AddSun(scene, "A", new Vector3(-50, 0, 0));
        var second = AddSun(scene, "B", new Vector3(-20, 90, 0));
        first.Get<Light>()!.Enabled = false;

        var lighting = Lighting.From(scene);
        Assert.Equal(second.Transform.Forward(), lighting.Direction);
        Assert.Empty(lighting.Suns);
    }

    [Fact]
    public void OnlyThreeExtrasAreUsed_ButEveryLightIsListedForTheEditor()
    {
        var scene = Empty();
        for (var i = 0; i < 7; i++) AddSun(scene, $"Sun {i}", new Vector3(-30, i * 40, 0));

        Assert.Equal(Lighting.MaxExtraSuns, Lighting.From(scene).Suns.Length);
        Assert.Equal(3, Lighting.MaxExtraSuns);
        Assert.Equal(7, Lighting.DirectionalLights(scene).Count);
        Assert.Equal("Sun 0", Lighting.DirectionalLights(scene)[0].Entity!.Name);
    }

    [Fact]
    public void OrderFollowsTheScene_ChildrenAfterTheirParents()
    {
        var scene = Empty();
        var parent = AddSun(scene, "Parent", Vector3.Zero);
        var child = AddSun(scene, "Child", new Vector3(0, 90, 0), parent: parent);
        var sibling = AddSun(scene, "Sibling", new Vector3(0, 180, 0));

        var order = Lighting.DirectionalLights(scene).Select(l => l.Entity!.Name).ToList();
        Assert.Equal(["Parent", "Child", "Sibling"], order);
        var expected = Vector3.Transform(-Vector3.UnitZ, child.Transform.WorldRotation());
        Assert.True(Vector3.Distance(expected, Lighting.From(scene).Suns[0].Direction) < 1e-4f);
    }

    [Fact]
    public void OnlyTheMainLight_CastsShadows_AndGetsTheSkyTint()
    {
        var scene = Empty();
        var sun = AddSun(scene, "Sun", new Vector3(-30, 0, 0));
        var moon = AddSun(scene, "Moon", new Vector3(-30, 180, 0));
        sun.Get<Light>()!.Shadows = ShadowMode.None;
        moon.Get<Light>()!.Shadows = ShadowMode.Hard;
        Assert.Null(Lighting.ShadowCaster(scene));                                      // the first one decides, as before

        sun.Get<Light>()!.Shadows = ShadowMode.Hard;
        Assert.Same(sun.Get<Light>(), Lighting.ShadowCaster(scene));

        scene.Environment.Sky = SkyMode.Physical;
        scene.Environment.SunFromTimeOfDay = false;
        var lighting = Lighting.From(scene);
        Assert.Equal(Vector3.One, lighting.Suns[0].Color);                               // extras aren't tinted by the atmosphere
    }

    [Fact]
    public void ThePlanesLightAlsoCountsExtraLights_WithNoLightsAtAll_ThereAreNone()
    {
        Assert.Empty(Lighting.From(Empty()).Suns);
        Assert.Empty(Lighting.From(null).Suns);
        Assert.Empty(Lighting.DirectionalLights(null));
    }

    // ---------------------------------------------------------------- the shaders

    [Fact]
    public void EveryShaderCanSeeTheExtraLights_AndTheBuiltInOnesUseThem()
    {
        var glsl = Shaders.FragmentSource(Shaders.Find("Lit")!);
        Assert.Contains($"uniform vec3 uSunDirection[{Shaders.MaxExtraSuns}]", glsl);
        Assert.Contains($"uniform vec3 uSunColor[{Shaders.MaxExtraSuns}]", glsl);
        Assert.Contains("vec3 OtherSuns()", glsl);
        Assert.Contains("vec3 SunSpecular(float smoothness)", glsl);
        Assert.Contains("Ambient + LightColor * Diffuse() * Caustics() + OtherSuns() + OtherLights()", glsl);   // Lit() adds them
        Assert.Contains("for (int i = 0; i < uSunCount; i++)", glsl);

        foreach (var name in new[] { "Lit", "Terrain", "Standard" })
            if (Shaders.Find(name) is { } shader) Assert.Contains("SunSpecular(", shader.Surface);   // highlights from every light
    }

    [Fact]
    public void PhysicallyBasedShading_LoopsOverThemToo()
    {
        var glsl = Shaders.FragmentSource(Shaders.Find("Lit")!);
        var pbr = glsl[glsl.IndexOf("vec3 PBR(", StringComparison.Ordinal)..];
        var body = pbr[..pbr.IndexOf("SkyReflection(mirror", StringComparison.Ordinal)];
        Assert.Contains("uSunColor[i]", body);
        Assert.Contains("GgxHighlight(toSun", body);
    }

    [Fact]
    public void TheNewHelpers_AreReservedNames()
    {
        var text = """
            shader "Clash"
            properties { float OtherSuns = 1 }
            surface { return vec4(1.0); }
            """;
        var parsed = Shaders.Parse(text, "Clash");
        Assert.Contains("already used by the shader system", parsed.Error);
    }

    // ---------------------------------------------------------------- the Inspector

    (Light Light, EditorContext Editor, FakeGui Gui) Inspect(int lights, int which)
    {
        var editor = new EditorContext();
        var scene = editor.Scenes.Active;
        foreach (var existing in scene.All().Where(e => e.Get<Light>() is not null).ToList()) scene.Detach(existing); // a new scene starts with a light of its own
        var entities = Enumerable.Range(0, lights).Select(i => AddSun(scene, $"Sun {i}", new Vector3(-30, i * 20, 0))).ToList();
        var light = entities[which].Get<Light>()!;
        var gui = new FakeGui();
        LightInspector.Draw(gui, editor, light, new MemberEditor());
        return (light, editor, gui);
    }

    [Fact]
    public void TheMainLight_SaysItIsTheMainOne_WhenThereAreOthers()
    {
        var (_, _, gui) = Inspect(3, 0);
        Assert.Contains(gui.Drawn, t => t.StartsWith("The main directional light") && t.Contains("2 other directional lights add to it"));
    }

    [Fact]
    public void ALoneDirectionalLight_SaysNothingAboutRoles()
    {
        var (_, _, gui) = Inspect(1, 0);
        Assert.DoesNotContain(gui.Drawn, t => t.Contains("main directional light") || t.Contains("extra directional light"));
    }

    [Fact]
    public void AnExtraLight_ExplainsWhatItDoes()
    {
        var (_, _, gui) = Inspect(3, 1);
        Assert.Contains(gui.Drawn, t => t.StartsWith("An extra directional light") && t.Contains("casts no shadows"));
    }

    [Fact]
    public void ALightBeyondTheLimit_IsWarnedAboutAsLeftOut()
    {
        var (_, _, gui) = Inspect(6, 5);
        Assert.Contains(gui.Drawn, t => t.Contains("Only 4 directional lights light the scene") && t.Contains("this one is left out"));
        var (_, _, last) = Inspect(5, 4);
        Assert.Contains(last.Drawn, t => t.Contains("left out"));
        var (_, _, fourth) = Inspect(5, 3);
        Assert.Contains(fourth.Drawn, t => t.StartsWith("An extra directional light"));      // the fourth still counts
    }
}
