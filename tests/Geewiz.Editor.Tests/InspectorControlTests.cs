using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;

namespace Geewiz.Editor.Tests;

/// <summary>The Inspector's colour wheel, sliders with ends of their own, two-handled sliders and falloffs; and fog that uses one.</summary>
public class InspectorControlTests
{
    sealed class Things
    {
        public float slowest = 1, fastest = 10;
        [SliderBetween(nameof(slowest), nameof(fastest))] public float speed = 4;
        [MinMaxSlider(0, 100)] public Vector2 damage = new(10, 25);
        [ColorWheel] public Color tint = Color.White;
        [ColorWheel(alpha: false)] public Vector3 glow = Vector3.One;
        [ColorRgb] public Vector3 dust = Vector3.One;
        [Falloff(5, 50, "m")] public Curve reach = Curve.Linear(1, 0);
    }

    static (FakeGui Gui, Things Things, EditorContext Editor) Draw(Things things, EditorContext editor, MemberEditor members, Action<FakeGui>? with = null)
    {
        var gui = new FakeGui();
        with?.Invoke(gui);
        members.DrawMembers(gui, editor, things, [.. ReflectionInspector.Members(typeof(Things)).Select(m => m.WithAttributes())]);
        return (gui, things, editor);
    }

    [Fact]
    public void ASlider_HasItsOwnEnds_ShownOnce_AndTheyCanBeChanged()
    {
        var (things, editor, members) = (new Things(), new EditorContext(), new MemberEditor());
        var (gui, _, _) = Draw(things, editor, members);
        Assert.Equal((1f, 10f), (gui.Sliders["##between"].Min, gui.Sliders["##between"].Max));
        Assert.Single(gui.ItemIds, d => d.EndsWith("##lowest"));
        Assert.DoesNotContain(gui.Drawn, d => d.Contains("slowest") || d.Contains("Slowest"));
        things.fastest = 40;
        (gui, _, _) = Draw(things, editor, members);
        Assert.Equal(40, gui.Sliders["##between"].Max);
    }

    [Fact]
    public void TwoHandles_AWheel_AndAFalloff_EditTheirFields()
    {
        var (things, editor, members) = (new Things(), new EditorContext(), new MemberEditor());
        var (gui, _, _) = Draw(things, editor, members, g =>
        {
            g.Wheels["Tint"] = new(1, .5f, 0, 1);
            g.Wheels["Glow"] = new(0, .5f, 1, 1);
            g.CurveEdits["Reach"] = c => c.AddKey(.5f, .9f);
        });
        Assert.Contains("Damage", gui.Drawn);
        Assert.Equal(new Color(1, .5f, 0, 1), things.tint);
        Assert.Equal(new Vector3(0, .5f, 1), things.glow);
        Assert.Equal((5f, 50f, "m"), gui.Falloffs["Reach"]);
        Assert.Equal(3, things.reach.Keys.Count);
    }

    [Fact]
    public void FalloffFog_FollowsItsStops_BetweenItsTwoDistances()
    {
        var environment = new EnvironmentSettings { Fog = FogMode.Falloff, FogStart = 100, FogEnd = 400, FogFalloff = new Curve([new(0, 0, true), new(.8f, .1f, true), new(1, .7f, true)]) };
        var fog = FogView.From(environment)!.Value;
        Assert.Equal(0, fog.Amount(50));
        Assert.Equal(.05f, fog.Amount(220), .01f);
        Assert.Equal(.7f, fog.Amount(400), .001f);
        Assert.Equal(.7f, fog.Amount(4000), .001f);
        var scene = new Scene { Environment = environment };
        var back = SceneFile.Deserialize(SceneFile.Serialize(scene)).Environment;
        Assert.Equal(environment.FogFalloff, back.FogFalloff);
        Assert.Equal(FogMode.Falloff, back.Fog);
    }
}
