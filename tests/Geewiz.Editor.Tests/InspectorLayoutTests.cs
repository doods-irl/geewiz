using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;

namespace Geewiz.Editor.Tests;

/// <summary>A script defined in the tests (no compiling needed) for drawing layouts.</summary>
public sealed class StatsScript : Script
{
#pragma warning disable CS0414, CS0169, CS0649 // set by reflection
    int strength = 1, dexterity = 2, constitution = 3, wisdom = 4, intellect = 5, charisma = 6;
    float speed = 3;
    [Hide] float secret = 9;
    public int Resets;
    void Reset() => strength = dexterity = 0;
#pragma warning restore CS0414, CS0169, CS0649
}

public class InspectorLayoutTests
{
    static InspectorLayout Parse(string text, int firstLine = 1)
    {
        var layout = LayoutParser.Parse(text, "/p/Stats.cs", firstLine);
        Assert.True(layout.Error is null, $"line {layout.ErrorLine}: {layout.Error}");
        return layout;
    }

    static IReadOnlyList<LayoutItem> Expand(string text, string templates = "")
    {
        var library = LayoutParser.Parse(templates, "/p/Lib.layout").Templates.ToDictionary(t => t.Name);
        return LayoutParser.Expand(Parse(text).Items, library);
    }

    [Fact]
    public void ReadsEveryKindOfItem()
    {
        var layout = Parse("""
            hide unlisted
            group "Movement" {
                speed slider 0..20 tooltip "m/s" readonly
                "Jump" jumpHeight
                Rigidbody.mass
            }
            row { health, armour }
            tabs { tab "A" { label "hi" } tab "B" { space separator } }
            button "Reset" -> Reset()
            """);

        Assert.True(layout.HideUnlisted);
        var group = Assert.IsType<LayoutGroup>(layout.Items[0]);
        Assert.Equal("Movement", group.Title);
        Assert.Equal(new LayoutField(3, "speed", null, 0, 20, "m/s", true), group.Items[0]);
        Assert.Equal(new LayoutField(4, "jumpHeight", "Jump"), group.Items[1]);
        Assert.Equal("Rigidbody.mass", ((LayoutField)group.Items[2]).Path);
        Assert.Equal(2, Assert.IsType<LayoutRow>(layout.Items[1]).Items.Count);
        Assert.Equal(["A", "B"], Assert.IsType<LayoutTabs>(layout.Items[2]).Tabs.Select(t => t.Title));
        Assert.Equal(new LayoutButton(9, "Reset", "Reset"), layout.Items[3]);
    }

    [Theory]
    [InlineData("group Movement { }", 1, "title in quotes")]
    [InlineData("speed\nspeed slider 5", 2, "min..max")]
    [InlineData("group \"A\" {\n  speed\n", 3, "closing")]
    [InlineData("\"Speed\"", 1, "followed by the field")]
    [InlineData("hide everything", 1, "hide unlisted")]
    [InlineData("speed }", 1, "extra")]
    [InlineData("speed slider 5..1", 1, "empty")]
    public void SyntaxErrors_SayWhatAndWhichLine(string text, int line, string message)
    {
        var layout = LayoutParser.Parse(text, "/p/Stats.cs");
        Assert.NotNull(layout.Error);
        Assert.Contains(message, layout.Error);
        Assert.Equal(line, layout.ErrorLine);
    }

    [Fact]
    public void LineNumbers_CountFromWhereTheBlockStarts() =>
        Assert.Equal(12, LayoutParser.Parse("\n\n  speed slider", "/p/S.cs", firstLine: 10).ErrorLine);

    [Fact]
    public void Table_FillsRowByRow_WithOptionalLabels()
    {
        var table = Assert.IsType<LayoutTable>(Assert.Single(Expand("""table2x3("Stat1" var1, "Stat2" var2, "Stat3" var3, var4, var5, var6)""")));

        Assert.Equal((2, 3), (table.Columns, table.Rows));
        var cells = table.Cells.Cast<LayoutField>().Select(c => $"{c.Label}|{c.Path}");
        Assert.Equal(["Stat1|var1", "Stat2|var2", "Stat3|var3", "|var4", "|var5", "|var6"], cells);
    }

    [Fact]
    public void Table_TooManyCells_IsAProblem_NotACrash() =>
        Assert.IsType<LayoutProblem>(Assert.Single(Expand("table1x1(a, b)")));

    [Fact]
    public void Table_EmptyCells_WithUnderscore()
    {
        var table = (LayoutTable)Expand("table2x1(_, b)").Single();
        Assert.Null(table.Cells[0]);
        Assert.Equal("b", ((LayoutField)table.Cells[1]!).Path);
    }

    [Fact]
    public void Templates_SubstituteArguments_KeepingLabelsAndModifiers()
    {
        var items = Expand("""statBlock("Strength" str, dex)""", """
            // shared layouts
            template statBlock(a, b) {
                group "Stats" { a slider 0..20  "Dexterity" b }
            }
            """);

        var group = Assert.IsType<LayoutGroup>(Assert.Single(items));
        Assert.Equal(new LayoutField(1, "str", "Strength", 0, 20), group.Items[0]);
        Assert.Equal(new LayoutField(1, "dex", "Dexterity"), group.Items[1]);
    }

    [Fact]
    public void Templates_CanUseTablesAndOtherTemplates()
    {
        var items = Expand("sheet(a, b, c, d)", """
            template pair(x, y) { table2x1(x, y) }
            template sheet(a, b, c, d) { pair(a, b) pair(c, d) }
            """);
        Assert.Equal(2, items.Count);
        Assert.All(items, i => Assert.IsType<LayoutTable>(i));
    }

    [Fact]
    public void UnknownTemplates_AndSelfReference_AreProblems()
    {
        Assert.Contains("No template", ((LayoutProblem)Expand("nope(a)").Single()).Message);
        Assert.Contains("nest", ((LayoutProblem)Expand("loop(a)", "template loop(x) { loop(x) }").Single()).Message);
    }

    // ---------------------------------------------------------------- drawing

    static (FakeGui Gui, Entity Entity, StatsScript Script) Draw(string layout, string templates = "", params string[] click)
    {
        var editor = new EditorContext();
        var entity = editor.Scenes.CreateEntity("Hero", setup: e => e.Add<MeshRenderer>());
        var script = new StatsScript();
        entity.Add(script);
        var parsed = LayoutParser.Parse(layout, "/p/Stats.cs");
        var library = LayoutParser.Parse(templates, "/p/Lib.layout").Templates.ToDictionary(t => t.Name);
        var resolved = new ResolvedLayout(parsed, parsed.Error is null ? LayoutParser.Expand(parsed.Items, library) : []);
        var gui = new FakeGui();
        foreach (var label in click) gui.Click.Add(label);
        LayoutRenderer.Draw(gui, editor, entity, script, resolved, new MemberEditor());
        return (gui, entity, script);
    }

    [Fact]
    public void Draw_ShowsListedFields_ThenTheRest()
    {
        var (gui, _, _) = Draw("""group "Main" { "Power" strength speed slider 0..10 }""");

        Assert.Equal(["Main", "Power", "Speed"], gui.Drawn.Take(3));
        Assert.Contains("Charisma", gui.Drawn);           // unlisted fields follow
        Assert.Equal(1, gui.Drawn.Count(d => d == "Power"));
        Assert.DoesNotContain("Strength", gui.Drawn);     // not shown twice
        Assert.DoesNotContain("Secret", gui.Drawn);       // [Hide]
    }

    [Fact]
    public void Draw_HideUnlisted_ShowsOnlyTheLayout()
    {
        var (gui, _, _) = Draw("hide unlisted\nspeed");
        Assert.Equal(["Speed"], gui.Drawn);
    }

    [Fact]
    public void Draw_Table_LabelsCells_AndFillsEveryCell()
    {
        var (gui, _, _) = Draw("""hide unlisted  table2x3("Stat1" strength, "Stat2" dexterity, "Stat3" constitution, wisdom, intellect)""");

        Assert.Equal(["##table1:2"], gui.Tables);
        Assert.Equal(6, gui.Cells);
        Assert.Equal(["Stat1", "", "Stat2", "", "Stat3", "", "", ""], gui.Drawn); // label text, then the unlabelled field
    }

    [Fact]
    public void Draw_OtherComponentsFields_AndHiddenFieldsOnPurpose()
    {
        var (gui, _, _) = Draw("hide unlisted\nMeshRenderer.color\nTransform.position\nsecret");
        Assert.Equal(["Color", "Position", "Secret"], gui.Drawn);
    }

    [Fact]
    public void Draw_UnknownFields_ShowAProblemInPlace()
    {
        var (gui, _, _) = Draw("hide unlisted\nspeed\nnope\nRigidbody.mass\nspeed.x");
        Assert.Equal("Speed", gui.Drawn[0]);
        Assert.Contains("no field called \"nope\"", gui.Drawn[1]);
        Assert.Contains("no Rigidbody component", gui.Drawn[2]);
        Assert.Contains("parts of a field", gui.Drawn[3]);
        Assert.All(gui.Drawn.Skip(1), d => Assert.StartsWith("Stats.cs line", d));
    }

    [Fact]
    public void Draw_SyntaxError_FallsBackToTheDefaultDisplay()
    {
        var (gui, _, _) = Draw("group {");
        Assert.Contains("Layout error, Stats.cs line 1", gui.Drawn[0]);
        Assert.Contains("Strength", gui.Drawn);
    }

    [Fact]
    public void Draw_Buttons_CallTheScriptsMethod()
    {
        var (_, entity, script) = Draw("hide unlisted\nbutton \"Reset\" -> Reset()", click: "Reset");
        Assert.Equal(0, typeof(StatsScript).GetField("strength", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(script));
        _ = entity;
    }

    [Fact]
    public void Draw_Tabs_ShowOnlyTheOpenTab()
    {
        var (gui, _, _) = Draw("""hide unlisted  tabs { tab "A" { strength } tab "B" { speed } }""");
        Assert.Contains("Strength", gui.Drawn);
        Assert.DoesNotContain("Speed", gui.Drawn);
    }
}
