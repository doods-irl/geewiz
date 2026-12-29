using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>Reading fonts, drawing their letters and setting text with them.</summary>
public class FontTests
{
    static FontFace Figtree() => new("Figtree", File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Assets", "Fonts", "Figtree-SemiBold.ttf")));

    static float Area(IReadOnlyList<Vector2[]> outline) => MathF.Abs(outline.Sum(c => c.Select((p, i) => { var q = c[(i + 1) % c.Length]; return (p.X * q.Y - q.X * p.Y) / 2; }).Sum()));

    [Fact]
    public void AFont_KnowsItsLetters_TheirWidthsAndPairs()
    {
        var font = Figtree();
        Assert.True(font.UnitsPerEm > 0 && font.Ascent > 0 && font.Descent < 0);
        Assert.All("Aaz09é€•…", c => Assert.NotEqual(0, font.GlyphOf(c)));
        Assert.Equal(0, font.GlyphOf('漢'));
        Assert.True(font.Advance(font.GlyphOf('W')) > 2 * font.Advance(font.GlyphOf('i')));
        Assert.True(font.Kern(font.GlyphOf('A'), font.GlyphOf('V')) < 0); // tucked together
        Assert.Equal(0, font.Kern(font.GlyphOf('H'), font.GlyphOf('H')));
        // é is an e with an accent put on it.
        Assert.True(Area(font.Outline(font.GlyphOf('é'))) > Area(font.Outline(font.GlyphOf('e'))));
        Assert.Empty(font.Outline(font.GlyphOf(' ')));
    }

    [Theory]
    [InlineData('O', 14)]
    [InlineData('g', 32)]
    [InlineData('W', 200)]
    public void ALetter_CoversAsMuchAsItsOutline(char letter, float pixels)
    {
        var font = Figtree();
        var outline = font.Outline(font.GlyphOf(letter));
        var scale = pixels / font.UnitsPerEm;
        var image = GlyphRaster.Draw(outline, scale, shift: 0.25f);
        var covered = image.Coverage.Sum(b => b / 255f);
        Assert.Equal(Area(outline) * scale * scale, covered, covered * 0.02f + 0.3f);
        // Thicker covers more, and a soft copy reaches further.
        var thick = GlyphRaster.Draw(outline, scale, grow: 2);
        Assert.True(thick.Coverage.Sum(b => b / 255f) > covered);
        Assert.True(GlyphRaster.Draw(outline, scale, soft: 6).Width >= image.Width + 11);
    }

    [Fact]
    public void AnOpenTypeFontWithPostScriptCurves_IsRead_IfThisComputerHasOne()
    {
        var file = new[] { "/usr/share/fonts/noto-cjk/NotoSansCJK-Regular.ttc", "/usr/share/fonts/opentype/noto/NotoSansCJK-Regular.ttc" }.FirstOrDefault(File.Exists);
        if (file is null) return;
        var font = new FontFace("CJK", File.ReadAllBytes(file));
        foreach (var c in "漢字あW8")
        {
            var glyph = font.GlyphOf(c);
            Assert.NotEqual(0, glyph);
            var area = Area(font.Outline(glyph)) / (font.UnitsPerEm * font.UnitsPerEm);
            Assert.InRange(area, 0.05f, 0.6f);
            Assert.All(font.Outline(glyph).SelectMany(p => p), p => Assert.InRange(p.X, -0.2f * font.UnitsPerEm, 1.2f * font.UnitsPerEm));
        }
    }

    [Fact]
    public void AFileThatIsNoFont_SaysSo_AndTextIsStillDrawn()
    {
        using var dir = new TempDir();
        var bad = Path.Combine(dir.Path, "Bad.ttf");
        File.WriteAllText(bad, "hello, this is not a font at all");
        Assert.Null(Fonts.Load(bad));
        Assert.Contains("font", Fonts.ErrorOf(bad));
        Assert.Contains("no file", Fonts.ErrorOf(Path.Combine(dir.Path, "Gone.ttf")));
        Assert.Equal(TextSetter.Measure("Hello", 40, default), TextSetter.Measure("Hello", 40, new TextLook { Font = bad }));
    }

    [Fact]
    public void ADamagedFont_NeverThrowsAnythingElse()
    {
        var good = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Assets", "Fonts", "Figtree-Regular.ttf"));
        var random = new Random(5);
        for (var i = 0; i < 60; i++)
        {
            var bytes = good.ToArray();
            for (var k = 0; k < 40; k++) bytes[random.Next(bytes.Length)] = (byte)random.Next(256);
            FontFace font;
            try { font = new FontFace("Damaged", bytes); }
            catch (Exception e) when (e is InvalidDataException or ArgumentException or IndexOutOfRangeException) { continue; }
            foreach (var c in "Aég€")
            {
                var glyph = font.GlyphOf(c);
                font.Kern(glyph, font.GlyphOf('V'));
                font.Outline(glyph);
            }
        }
    }

    [Fact]
    public void Text_IsSetOnWholePixels_WithShadowAndOutlineBehind()
    {
        var quads = new List<GlyphQuad>();
        TextSetter.Set(new Vector2(10.3f, 20.6f), "Hi you", 32, Vector4.One, default, quads);
        Assert.Equal(5, quads.Count); // the space has nothing to draw
        Assert.All(quads, q => Assert.Equal((MathF.Round(q.Min.X), MathF.Round(q.Min.Y)), (q.Min.X, q.Min.Y)));
        Assert.All(quads, q => Assert.Equal(q.Max - q.Min, (q.UvMax - q.UvMin) * GlyphAtlas.PageSize)); // pixel for pixel
        var width = TextSetter.Measure("Hi you", 32, default).X;
        Assert.InRange(quads[^1].Max.X, 10.3f + width * 0.9f, 10.3f + width + 1);

        quads.Clear();
        var red = new Vector4(1, 0, 0, 1);
        TextSetter.Set(default, "Hi", 32, Vector4.One with { W = 0.5f }, new TextLook { Outline = 2, OutlineColor = red, ShadowColor = new(0, 0, 0, 1), ShadowOffset = new(3, 3) }, quads);
        Assert.Equal(6, quads.Count);
        Assert.Equal(new Vector4(0, 0, 0, 0.5f), quads[0].Color); // all fade together
        Assert.Equal(red with { W = 0.5f }, quads[2].Color);
        Assert.Equal(Vector4.One with { W = 0.5f }, quads[4].Color);
        Assert.True(quads[2].Max.X - quads[2].Min.X > quads[4].Max.X - quads[4].Min.X);
    }

    [Fact]
    public void AGrowingLetter_IsDrawnAtAFewSizes_NotEveryOne()
    {
        var seen = new HashSet<(Vector2, Vector2)>();
        for (var size = 40f; size < 48; size += 0.1f)
        {
            var quads = new List<GlyphQuad>();
            TextSetter.Set(default, "G", size, Vector4.One, new TextLook { Moving = true }, quads);
            seen.Add((quads[0].UvMin, quads[0].UvMax));
            Assert.Equal(size * 0.55f, quads[0].Max.Y - quads[0].Min.Y, size * 0.12f);
        }
        Assert.InRange(seen.Count, 1, 3);
    }

    [Fact]
    public void ChineseAndJapanese_BreakBetweenCharacters_NotBeforeAFullStop()
    {
        Assert.Equal(["漢", "字。", "ok", "go"], TextBreaks.Pieces("漢字。ok go").Select(p => p.Piece));
        Assert.Equal([false, false, false, true], TextBreaks.Pieces("漢字。ok go").Select(p => p.Space));
    }
}
