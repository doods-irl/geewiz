using System.Numerics;
using Geewiz.Editor;

namespace Geewiz.Editor.Tests;

/// <summary>A user-written light: it says what it is with the attribute and implements the interface the renderer reads.</summary>
[ComponentFamily("Light", ComponentTier.Custom, Summary = "Test light that pulses.")]
public sealed class PulsingTestLight : Component, ILightSource
{
    public float Base { get; set; } = 2;
    public LightType Kind => LightType.Point;
    public Vector4 Color => new(1, 0.5f, 0.2f, 1);
    public float Intensity => Base * 3;      // worked out, not stored
}

/// <summary>Components that do the same job in different tiers: listing them, changing between them, and the renderer treating them alike.</summary>
public class ComponentFamilyTests
{
    static (Scene Scene, Entity Entity) WithLight(Component light)
    {
        var scene = new Scene();
        var entity = new Entity { Name = "Lamp" };
        entity.Add(light);
        scene.Attach(entity, null);
        return (scene, entity);
    }

    [Fact]
    public void TheLightFamily_ListsItsTiersSimplestFirst_IncludingAnyoneElsesCustomOnes()
    {
        ComponentFamilies.Refresh();
        Assert.Contains("Light", ComponentFamilies.Families);
        var members = ComponentFamilies.Members("light");
        Assert.Equal([ComponentTier.Simple, ComponentTier.Standard, ComponentTier.Custom], members.Select(m => m.Tier).ToArray());
        Assert.Equal(typeof(SimpleLight), members[0].Type);
        Assert.Equal(typeof(Light), members[1].Type);
        Assert.Equal(typeof(PulsingTestLight), members[2].Type);
        Assert.Equal(ComponentTier.Standard, ComponentFamilies.Of(typeof(Light))!.Tier);
        Assert.Null(ComponentFamilies.Of(typeof(Camera)));
        Assert.Equal(2, ComponentFamilies.Alternatives(typeof(Light)).Count);
    }

    [Fact]
    public void ChangingTier_CarriesTheSharedSettings_KeepsTheSpot_AndNamesWhatWasLeftBehind()
    {
        var light = new Light { Kind = LightType.Spot, Color = new Vector4(1, 0, 0, 1), Intensity = 4, Range = 20, SpotAngle = 60, Shadows = ShadowMode.None, ShadowBlur = 3 };
        var (_, entity) = WithLight(light);
        entity.Add(new Rigidbody());
        light.Enabled = false;

        var conversion = ComponentFamilies.Convert(entity, light, typeof(SimpleLight));
        var simple = Assert.IsType<SimpleLight>(conversion.Result);
        Assert.Same(simple, entity.Components[0]);                 // the same place in the list
        Assert.Equal(2, entity.Components.Count);
        Assert.Equal(LightType.Spot, simple.Kind);
        Assert.Equal(4f, simple.Intensity);
        Assert.Equal(60f, simple.SpotAngle);
        Assert.Equal(20f, simple.Range);
        Assert.False(simple.Enabled);
        Assert.Same(entity, simple.Entity);
        Assert.Null(light.Entity);
        Assert.Contains("Kind", conversion.Carried);
        Assert.Contains("ShadowBlur", conversion.Dropped);         // a simple light has no such setting
        Assert.DoesNotContain("Kind", conversion.Dropped);

        // And back up: what the simple light has comes back, the rest is the standard light's default.
        var up = Assert.IsType<Light>(ComponentFamilies.Convert(entity, simple, typeof(Light)).Result);
        Assert.Equal(4f, up.Intensity);
        Assert.Equal(1f, up.ShadowBlur);
    }

    [Fact]
    public void ChangingTier_RefusesAnotherFamily_ANonFamilyComponent_AndATierTheObjectAlreadyHas()
    {
        var light = new Light();
        var (_, entity) = WithLight(light);
        Assert.Throws<InvalidOperationException>(() => ComponentFamilies.Convert(entity, light, typeof(Camera)));
        var body = new Rigidbody();
        entity.Add(body);
        Assert.Throws<InvalidOperationException>(() => ComponentFamilies.Convert(entity, body, typeof(SimpleLight)));
        entity.Add(new SimpleLight());
        Assert.Throws<InvalidOperationException>(() => ComponentFamilies.Convert(entity, light, typeof(SimpleLight)));
        Assert.Same(light, entity.Components[0]);                  // nothing was changed by the failures
    }

    [Fact]
    public void TheRenderer_LightsWithAnyTier_SoASimpleAndACustomLightWorkLikeALight()
    {
        var (scene, _) = WithLight(new SimpleLight { Kind = LightType.Directional, Color = new Vector4(1, 0.9f, 0.7f, 1), Intensity = 2, CastShadows = true });
        Assert.Single(Lighting.DirectionalLights(scene));
        Assert.NotNull(Lighting.ShadowCaster(scene));

        var (dimScene, _) = WithLight(new SimpleLight { Kind = LightType.Directional, CastShadows = false });
        Assert.Null(Lighting.ShadowCaster(dimScene));

        var (pointScene, _) = WithLight(new PulsingTestLight { Base = 2 });
        var lights = Lighting.From(pointScene);
        Assert.Single(lights.Locals);
        Assert.Equal(6f, lights.Locals[0].Color.X, 0.01f);   // intensity 2 × 3, red channel 1
    }

    [Fact]
    public void ASimpleLight_SavesAndLoadsLikeAnyComponent()
    {
        var (scene, entity) = WithLight(new SimpleLight { Kind = LightType.Spot, Intensity = 3.5f, CastShadows = false });
        var loaded = SceneFile.Deserialize(SceneFile.Serialize(scene));
        var light = Assert.IsType<SimpleLight>(loaded.All().First(e => e.Name == "Lamp").Components[0]);
        Assert.Equal(LightType.Spot, light.Kind);
        Assert.Equal(3.5f, light.Intensity);
        Assert.False(light.CastShadows);
    }
}
