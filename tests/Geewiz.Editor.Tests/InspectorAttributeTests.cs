using Geewiz.Core;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;
using Geewiz.Scripting;

namespace Geewiz.Editor.Tests;

public sealed class InspectorAttributeTests
{
    public sealed class Sample
    {
        [Header("Movement")] [Range(0, 10)] [Tooltip("Metres per second")] public float Speed = 5;
        [Space] [Min(1)] public int Lives = 3;
        [ReadOnly] public float Health = 100;
        [Multiline(4)] public string Notes = "";
        [InspectorName("Hit Points")] public float Hp = 1;
        public float Plain = 2;
    }

    static (FakeGui Gui, Sample Target) Draw(Action<FakeGui>? setup = null)
    {
        var gui = new FakeGui();
        setup?.Invoke(gui);
        var target = new Sample();
        new MemberEditor().DrawAll(gui, new EditorContext(), target);
        return (gui, target);
    }

    [Fact]
    public void Attributes_are_read_into_the_member()
    {
        var members = ReflectionInspector.Members(typeof(Sample)).ToDictionary(m => m.Name);

        Assert.Equal((0f, 10f), (members["Speed"].SliderMin!.Value, members["Speed"].SliderMax!.Value));
        Assert.Equal("Metres per second", members["Speed"].Tooltip);
        Assert.Equal("Movement", members["Speed"].Header);
        Assert.Equal(8f, members["Lives"].SpaceAbove);
        Assert.Equal(1f, members["Lives"].AtLeast);
        Assert.True(members["Health"].ReadOnly);
        Assert.Equal(4, members["Notes"].Lines);
        Assert.Equal("Hit Points", members["Hp"].Label);
        Assert.Null(members["Plain"].Tooltip);
        Assert.False(members["Plain"].ReadOnly);
    }

    [Fact]
    public void Range_makes_a_slider_and_the_rest_draws_as_before()
    {
        var (gui, _) = Draw();

        Assert.Equal((0f, 10f), gui.Sliders["Speed"]);
        Assert.DoesNotContain("Plain", gui.Sliders.Keys);
        Assert.Contains("Plain", gui.Drawn);
    }

    [Fact]
    public void Header_space_and_tooltip_are_drawn()
    {
        var (gui, _) = Draw();

        Assert.Contains("Movement", gui.Drawn);
        Assert.True(gui.Drawn.IndexOf("Movement") < gui.Drawn.IndexOf("Speed")); // above its field
        Assert.True(gui.Spaces >= 2); // the heading's gap, and [Space]
        Assert.Equal(["Metres per second"], gui.Tooltips);
    }

    [Fact]
    public void ReadOnly_fields_are_drawn_disabled_and_others_are_not()
    {
        var (gui, _) = Draw();

        Assert.Equal(["Health"], gui.DisabledItems);
    }

    [Fact]
    public void Min_and_range_keep_edited_values_inside()
    {
        var (_, target) = Draw(g => { g.NumberEdits["Lives"] = -4; g.NumberEdits["Speed"] = 99; });

        Assert.Equal(1, target.Lives);
        Assert.Equal(10f, target.Speed);
    }

    [Fact]
    public void Plain_fields_are_not_clamped()
    {
        var (_, target) = Draw(g => g.NumberEdits["Plain"] = -50);
        Assert.Equal(-50f, target.Plain);
    }

    [Fact]
    public void Multiline_text_gets_a_taller_box()
    {
        var (gui, _) = Draw();
        Assert.True(gui.TextAreas["Notes"] > 22f * 3);
    }

    [Fact]
    public void A_layouts_own_range_wins()
    {
        var gui = new FakeGui();
        var members = ReflectionInspector.Members(typeof(Sample)).ToDictionary(m => m.Name);
        new MemberEditor().Draw(gui, new EditorContext(), new Sample(), members["Speed"], min: 1, max: 2);
        Assert.Equal((1f, 2f), gui.Sliders["Speed"]);
    }

    [Fact]
    public void Game_scripts_can_use_them_without_any_using()
    {
        using var dir = new TempDir();
        var file = dir.Write("Mover.cs", """
            [Header("Motion")] [Range(0, 5)] [Tooltip("How fast")] float speed = 2;
            [Min(0)] float delay;
            [ReadOnly] int frames;
            [Multiline(3)] string note = "";
            [InspectorName("HP")] [Space(16)] float health = 10;
            """);

        var result = new ScriptCompiler([typeof(Log).Assembly.Location, typeof(Scene).Assembly.Location], ScriptKind.Game).Compile("Game", [file]);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));

        var type = System.Reflection.Assembly.Load(result.Image!).GetType("Mover")!;
        var members = ReflectionInspector.Members(type).ToDictionary(m => m.Name);
        Assert.Equal(5f, members["speed"].SliderMax);
        Assert.Equal("Motion", members["speed"].Header);
        Assert.Equal(0f, members["delay"].AtLeast);
        Assert.True(members["frames"].ReadOnly);
        Assert.Equal(3, members["note"].Lines);
        Assert.Equal("HP", members["health"].Label);
        Assert.Equal(16f, members["health"].SpaceAbove);
    }
}
