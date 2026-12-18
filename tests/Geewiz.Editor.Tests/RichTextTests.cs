using System.Numerics;
using System.Text.Json;

namespace Geewiz.Editor.Tests;

/// <summary>Draws what it's asked to, with where and how: for checking rich text's letters.</summary>
sealed class PlacingPainter : IUIPainter
{
    public readonly List<(Vector2 Position, string Text, float Size, Vector4 Color)> Texts = [];
    public readonly List<(Vector2 Min, Vector2 Max, Vector4 Color)> Rects = [];
    public void Rect(Vector2 min, Vector2 max, Vector4 color, float cornerRadius) => Rects.Add((min, max, color));
    public void RectOutline(Vector2 min, Vector2 max, Vector4 color, float cornerRadius, float thickness) { }
    public void Text(Vector2 position, string text, float size, Vector4 color) => Texts.Add((position, text, size, color));
    public Vector2 Measure(string text, float size) => new(text.Length * size * 0.5f, size);
    public string All => string.Concat(Texts.Select(t => t.Text));
}

/// <summary>Rich text tags (TextMesh Pro's), letters that move by themselves, and text that types itself out.</summary>
public sealed class RichTextTests : IDisposable
{
    public RichTextTests() => RichText.SetTestTime(100);
    public void Dispose() => RichText.SetTestTime(null);

    static readonly Vector4 White = new(1, 1, 1, 1);

    [Fact]
    public void Tags_StyleTheLettersBetweenThem_AndAreNotShown()
    {
        var rich = RichText.Parse("Hi <b>bold</b> <color=#ff0000>red</color> <u><s>both</s></u>");
        Assert.Equal("Hi bold red both", rich.Plain);
        Assert.True(rich.HasTags);
        Assert.False(rich.Styles[0].Bold);
        Assert.True(rich.Styles[3].Bold);
        Assert.Equal(new Vector4(1, 0, 0, 1), rich.Styles[8].Color);
        Assert.Null(rich.Styles[11].Color);
        Assert.True(rich.Styles[12].Underline && rich.Styles[12].Strike);
    }

    [Fact]
    public void UnknownTags_AndLoneAngleBrackets_StayAsWritten()
    {
        foreach (var text in new[] { "if a < b and b > c", "<foo>not a tag</foo>", "<b=3>no", "</b> closes nothing" })
        {
            var rich = RichText.Parse(text);
            Assert.Equal(text, rich.Plain);
            Assert.False(rich.HasTags);
        }
        Assert.Equal("<b>shown</b>", RichText.Strip("<noparse><b>shown</b></noparse>"));
    }

    [Fact]
    public void ClosingAnOuterTag_KeepsTheInnerOneOpen()
    {
        var rich = RichText.Parse("<b>a<color=red>b</b>c</color>d");
        Assert.Equal("abcd", rich.Plain);
        Assert.True(rich.Styles[1].Bold);
        Assert.False(rich.Styles[2].Bold);
        Assert.NotNull(rich.Styles[2].Color);
        Assert.Null(rich.Styles[3].Color);
    }

    [Fact]
    public void Colours_ByHexOrName_AndAlpha()
    {
        Assert.Equal(new Vector4(1, 1, 0, 1), RichText.ParseColor("#ff0"));
        Assert.Equal(new Vector4(0, 0, 0, 0.5f), RichText.ParseColor("#00000080")!.Value with { W = MathF.Round(RichText.ParseColor("#00000080")!.Value.W, 1) });
        Assert.NotNull(RichText.ParseColor("Orange"));
        Assert.Null(RichText.ParseColor("#12"));
        Assert.Equal(0.5f, RichText.Parse("<alpha=50%>x").Styles[0].Alpha);
    }

    static PlacingPainter Draw(string text, float size = 20, float width = 1000, bool wrap = true, TextAlign align = TextAlign.Left)
    {
        var painter = new PlacingPainter();
        UISystem.DrawText(painter, text, size, White, Vector2.Zero, new Vector2(width, 400), align, VerticalAlign.Top, wrap);
        return painter;
    }

    [Fact]
    public void PlainText_DrawsAsBefore_ALineAtATime()
    {
        var painter = Draw("one two\nthree");
        Assert.Equal(["one two", "three"], painter.Texts.Select(t => t.Text));
    }

    [Fact]
    public void StillRuns_AreDrawnWhole_AndBoldTwice()
    {
        var painter = Draw("<color=red>Red</color> and <b>bold</b>");
        Assert.Contains(painter.Texts, t => t.Text == "Red" && t.Color.X > 0.9f && t.Color.Y < 0.5f);
        Assert.Contains(painter.Texts, t => t.Text == " and ");
        Assert.Equal(2, painter.Texts.Count(t => t.Text == "bold"));
        // The letters follow on as plain text would: "Red and " is 8 letters of 10 pixels.
        var bold = painter.Texts.First(t => t.Text == "bold");
        Assert.Equal(80, bold.Position.X, 1);
    }

    [Fact]
    public void Sizes_Relative_Absolute_AndAdded_SitOnOneBaseline()
    {
        var painter = Draw("a<size=200%>b</size><size=30>c</size><size=+5>d");
        float SizeOf(string s) => painter.Texts.Single(t => t.Text == s).Size;
        Assert.Equal(20, SizeOf("a"));
        Assert.Equal(40, SizeOf("b"));
        Assert.Equal(30, SizeOf("c"));
        Assert.Equal(25, SizeOf("d"));
        // Bottoms line up (top + 0.8 of the size is the baseline).
        var baselines = painter.Texts.Select(t => t.Position.Y + 0.8f * t.Size).ToArray();
        Assert.All(baselines, b => Assert.Equal(baselines[0], b, 3));
    }

    [Fact]
    public void Wrapping_WithTags_BreaksWherePlainTextBreaks()
    {
        // 10 pixels a letter, 100 wide: "aaaa bbbb" fits, "cccc" goes on the next line.
        var plain = Draw("aaaa bbbb cccc dd", width: 100);
        var rich = Draw("aaaa <b>bbbb</b> <color=red>cccc</color> dd", width: 100);
        Assert.Equal(["aaaa bbbb", "cccc dd"], plain.Texts.Select(t => t.Text));
        // (Bold is drawn twice, a pixel apart: count it once.)
        var lines = rich.Texts.GroupBy(t => t.Position.Y)
            .Select(g => string.Concat(g.Where((t, k) => k == 0 || g.ElementAt(k - 1).Text != t.Text).Select(t => t.Text)).Trim()).ToArray();
        Assert.Equal(["aaaa bbbb", "cccc dd"], lines);
    }

    [Fact]
    public void UnderlineStrikeAndMark_DrawBarsAndHighlights()
    {
        var painter = Draw("<u>under</u> <s>gone</s> <mark=#ffff0080>hi</mark>");
        Assert.Equal(5 + 4, painter.Rects.Count(r => r.Max.Y - r.Min.Y < 3));   // a thin bar under or through each letter
        Assert.Equal(2, painter.Rects.Count(r => r.Color.W is > 0.4f and < 0.6f));
    }

    [Fact]
    public void MovingLetters_MoveWithTime_StillOnesDont()
    {
        (Vector2[] Wave, Vector2 Still) At(double time)
        {
            RichText.SetTestTime(time);
            var painter = Draw("<wave>wavy</wave> still");
            return (painter.Texts.Where(t => t.Text.Length == 1).Select(t => t.Position).ToArray(), painter.Texts.Single(t => t.Text == " still").Position);
        }
        var (wave1, still1) = At(100);
        var (wave2, still2) = At(100.2);
        Assert.Equal(4, wave1.Length);
        Assert.NotEqual(wave1[0].Y, wave2[0].Y);
        Assert.Equal(wave1[0].X, wave2[0].X);
        Assert.Equal(still1, still2);
        Assert.True(RichText.Parse("<shake=2>x").Moves);
        Assert.Equal(2, RichText.Parse("<shake=2>x").Styles[0].Strength);
        RichText.SetTestTime(100);
        var colours = Draw("<rainbow>abc</rainbow>").Texts.Select(t => t.Color).Distinct().Count();
        Assert.Equal(3, colours);
    }

    [Fact]
    public void Punctuation_AndPauseTags_SlowTheTyping()
    {
        var even = RichText.Parse("abcd efgh").RevealDuration(10);
        var sentence = RichText.Parse("abcd. efgh").RevealDuration(10);
        var paused = RichText.Parse("abcd <pause=1>efgh").RevealDuration(10);
        var slow = RichText.Parse("abcd <speed=0.5>efgh</speed>").RevealDuration(10);
        Assert.Equal(0.8f, even, 3);
        Assert.True(sentence > even + 0.6f);
        Assert.Equal(even + 1, paused, 3);
        Assert.Equal(even + 0.3f, slow, 3);   // e, f and g take twice as long before h appears
        Assert.Equal(0.5f, RichText.Parse("3.14 x").RevealDuration(10), 3);   // a dot inside a number is no full stop
    }

    static (Scene, UIText) TextOnScreen(string text, float speed)
    {
        var scene = new Scene();
        var canvas = new Entity { Name = "Canvas" };
        canvas.Add(new Canvas { ReferenceHeight = 400 });
        scene.Attach(canvas, null);
        var entity = new Entity { Name = "Line" };
        var ui = new UIText { RevealSpeed = speed, RevealEffect = TextReveal.Appear, Size = new(1000, 100), FontSize = 20 };
        entity.Add(ui);
        scene.Attach(entity, canvas);
        ui.Text = text;
        return (scene, ui);
    }

    static string Shown(Scene scene)
    {
        var painter = new PlacingPainter();
        UISystem.Draw(scene, new Vector2(1000, 400), painter);
        return painter.All;
    }

    [Fact]
    public void ARevealingText_TypesItselfOut_AndCanBeSkipped()
    {
        var (scene, ui) = TextOnScreen("Hello there", 10);
        Assert.True(ui.IsRevealing);
        Assert.Equal("H", Shown(scene));                       // the first letter at once
        RichText.SetTestTime(100.45);
        Assert.Equal("Hello", Shown(scene));
        Assert.InRange(ui.RevealProgress, 0.3f, 0.5f);
        ui.FinishReveal();
        Assert.Equal("Hello there", Shown(scene));
        Assert.False(ui.IsRevealing);
        Assert.Equal(1, ui.RevealProgress);

        ui.Text = "<b>New</b> line";                           // a new line starts again
        Assert.True(ui.IsRevealing);
        Assert.Equal("NN", Shown(scene));                      // (bold: drawn twice)
        Assert.Equal("New line", ui.PlainText);
        RichText.SetTestTime(200);
        Assert.False(ui.IsRevealing);
        ui.RestartReveal();
        Assert.True(ui.IsRevealing);
    }

    [Fact]
    public void TextThatDoesntReveal_IsAllThereAtOnce()
    {
        var (scene, ui) = TextOnScreen("All here", 0);
        Assert.False(ui.IsRevealing);
        Assert.Equal("All here", Shown(scene));
    }

    [Fact]
    public void RevealSettingsAreSaved_ButNotItsProgress()
    {
        var (scene, _) = TextOnScreen("<wave>Hi</wave>", 25);
        var json = SceneFile.Serialize(scene);
        Assert.Contains("\"revealSpeed\": 25", json);
        Assert.DoesNotContain("isRevealing", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("plainText", json, StringComparison.OrdinalIgnoreCase);
        var loaded = SceneFile.Deserialize(json).All().SelectMany(e => e.Components).OfType<UIText>().Single();
        Assert.Equal("<wave>Hi</wave>", loaded.Text);
        Assert.Equal(25, loaded.RevealSpeed);
    }
}
