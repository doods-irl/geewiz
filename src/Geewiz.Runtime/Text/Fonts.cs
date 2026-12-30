using System.Numerics;
using System.Text;

namespace Geewiz;

/// <summary>How a piece of text is drawn, apart from its size and colour: which font, and what is around the letters. Distances are in screen pixels.</summary>
public readonly record struct TextLook
{
    /// <summary>A font file in the project ("Assets/Fonts/Title.ttf"), "builtin:Regular", "builtin:SemiBold", or null for the usual one.</summary>
    public string? Font { get; init; }
    public bool Bold { get; init; }
    public bool Italic { get; init; }
    /// <summary>Added between letters.</summary>
    public float Spacing { get; init; }
    /// <summary>How wide a line round each letter is (0: none).</summary>
    public float Outline { get; init; }
    public Vector4 OutlineColor { get; init; }
    /// <summary>A copy behind the text: moved by this, blurred over <see cref="ShadowSoftness"/>, in this colour (see-through: none).</summary>
    public Vector2 ShadowOffset { get; init; }
    public float ShadowSoftness { get; init; }
    public Vector4 ShadowColor { get; init; }
    /// <summary>The text is on the move or changing size: it isn't lined up with whole pixels, so it glides instead of stepping.</summary>
    public bool Moving { get; init; }

    public TextLook Scaled(float by) => this with { Spacing = Spacing * by, Outline = Outline * by, ShadowOffset = ShadowOffset * by, ShadowSoftness = ShadowSoftness * by };
}

/// <summary>
/// The fonts a game's text is drawn with. Any .ttf, .otf or .ttc in the project can be used; without one, text is in the font Geewiz comes with (Figtree).
/// A letter the font doesn't have is taken from <see cref="Fallbacks"/>, then from Geewiz's own font, then from the computer's fonts.
/// </summary>
public static class Fonts
{
    public static readonly string[] Extensions = [".ttf", ".otf", ".ttc"];
    public const string Regular = "builtin:Regular", SemiBold = "builtin:SemiBold";

    /// <summary>The open project's folder: font paths are relative to it.</summary>
    public static string? ProjectRoot { get; set; }

    /// <summary>Fonts to look in, in order, for letters a text's own font doesn't have: ship these for the languages your game is in.</summary>
    public static List<string> Fallbacks { get; } = [];

    static readonly object Lock = new();
    static readonly Dictionary<string, (DateTime Written, FontFace? Face, string? Error)> Cache = new(StringComparer.Ordinal);
    static readonly Dictionary<(int Face, int Character), (FontFace Face, int Glyph)> Found = [];
    static readonly HashSet<string> Warned = new(StringComparer.Ordinal);
    static long _checked;
    static int _changes;

    /// <summary>Goes up when a font file changed on disk.</summary>
    internal static int Changes => _changes;

    public static bool IsFont(string path) => Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>The font in a file, or null if it can't be read (<see cref="ErrorOf"/> says why). Remembered until the file changes.</summary>
    public static FontFace? Load(string path)
    {
        lock (Lock) return Entry(path).Face;
    }

    /// <summary>What's wrong with a font file, or null.</summary>
    public static string? ErrorOf(string path)
    {
        lock (Lock) return Entry(path).Error;
    }

    static (DateTime Written, FontFace? Face, string? Error) Entry(string path)
    {
        // Files are looked at again about once a second, not for every word drawn.
        var now = Environment.TickCount64;
        if (now - _checked > 1000)
        {
            _checked = now;
            foreach (var (name, entry) in Cache.ToList())
                if (Written(FullPath(name)) != entry.Written) { Cache.Remove(name); Found.Clear(); _changes++; }
        }
        if (Cache.TryGetValue(path, out var known)) return known;
        var full = FullPath(path);
        var written = Written(full);
        (DateTime, FontFace?, string?) made;
        try { made = written == default ? (written, null, "There's no file there.") : (written, new FontFace(Path.GetFileNameWithoutExtension(full), File.ReadAllBytes(full)), null); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or IndexOutOfRangeException or ArgumentException)
        {
            made = (written, null, e.Message);
        }
        return Cache[path] = made;
    }

    static DateTime Written(string full) => File.Exists(full) ? File.GetLastWriteTimeUtc(full) : default;

    static string FullPath(string path) =>
        path.StartsWith("builtin:", StringComparison.Ordinal) ? Path.Combine(AppContext.BaseDirectory, "Assets", "Fonts", $"Figtree-{path["builtin:".Length..]}.ttf")
        : ProjectRoot is { } root && !Path.IsPathRooted(path) ? Path.Combine(root, path.Replace('/', Path.DirectorySeparatorChar)) : path;

    internal static void Clear()
    {
        lock (Lock) { Cache.Clear(); Found.Clear(); Warned.Clear(); _changes++; }
    }

    /// <summary>The font a text's own letters come from (Geewiz's own if it names none, or one that can't be read), or null if there is none at all.</summary>
    internal static FontFace? Primary(string? font)
    {
        lock (Lock)
        {
            if (!string.IsNullOrWhiteSpace(font))
            {
                if (Entry(font) is { Face: { } own }) return own;
                if (Warned.Add(font)) Core.Log.Warning($"The font {font} couldn't be read, so text is in the usual one. {Entry(font).Error}");
            }
            return Entry(SemiBold).Face;
        }
    }

    /// <summary>Which font and shape draw a character. One that no font has gives the first font's "missing" box.</summary>
    internal static (FontFace Face, int Glyph) Find(FontFace primary, int character)
    {
        var glyph = 0;
        lock (Lock)
        {
            if (Found.TryGetValue((primary.Id, character), out var known)) return known;
            glyph = primary.GlyphOf(character);
            var face = primary;
            if (glyph == 0 && !Rune.IsValid(character)) return (primary, 0);
            if (glyph == 0)
                foreach (var other in Fallbacks.Append(SemiBold).Select(f => Entry(f).Face).OfType<FontFace>().Concat(SystemFonts()))
                    if (other.GlyphOf(character) is > 0 and var found)
                    {
                        (face, glyph) = (other, found);
                        if (Computer.Contains(other) && Warned.Add($"system {other.Name}"))
                            Core.Log.Warning($"\"{new Rune(character)}\" isn't in {primary.Name}, so this computer's {other.Name} is standing in. Other players may not have it: put a font with those letters in the project and use it, or add it to Fonts.Fallbacks.");
                        break;
                    }
            return Found[(primary.Id, character)] = (face, glyph);
        }
    }

    // ---------------------------------------------------------------- the computer's own fonts

    static readonly HashSet<FontFace> Computer = [];
    static List<Lazy<FontFace?>>? _system;

    static IEnumerable<FontFace> SystemFonts()
    {
        _system ??= [.. SystemFiles().Where(File.Exists).Select(f => new Lazy<FontFace?>(() =>
        {
            try
            {
                var face = new FontFace(Path.GetFileNameWithoutExtension(f), File.ReadAllBytes(f));
                Computer.Add(face);
                return face;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or IndexOutOfRangeException or ArgumentException) { return null; }
        }))];
        return _system.Select(f => f.Value).OfType<FontFace>();
    }

    static IEnumerable<string> SystemFiles()
    {
        if (OperatingSystem.IsWindows())
        {
            var folder = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
            return new[] { "segoeui.ttf", "seguisym.ttf", "YuGothM.ttc", "msgothic.ttc", "msyh.ttc", "malgun.ttf", "LeelawUI.ttf", "Nirmala.ttf" }.Select(f => Path.Combine(folder, f));
        }
        if (OperatingSystem.IsMacOS())
            return new[] { "Supplemental/Arial Unicode.ttf", "Hiragino Sans GB.ttc", "AppleSDGothicNeo.ttc", "Apple Symbols.ttf" }.Select(f => "/System/Library/Fonts/" + f);
        return new[]
        {
            "noto/NotoSans-Regular.ttf", "truetype/noto/NotoSans-Regular.ttf", "TTF/DejaVuSans.ttf", "truetype/dejavu/DejaVuSans.ttf",
            "noto-cjk/NotoSansCJK-Regular.ttc", "opentype/noto/NotoSansCJK-Regular.ttc", "google-noto-cjk/NotoSansCJK-Regular.ttc",
            "noto/NotoSansThai-Regular.ttf", "truetype/noto/NotoSansThai-Regular.ttf", "noto/NotoSansHebrew-Regular.ttf", "truetype/noto/NotoSansHebrew-Regular.ttf",
            "noto/NotoSansSymbols2-Regular.ttf", "truetype/noto/NotoSansSymbols2-Regular.ttf",
        }.Select(f => "/usr/share/fonts/" + f);
    }
}

/// <summary>A drawn letter to put on screen: where, which part of which texture, and its colour. All in screen pixels.</summary>
public readonly record struct GlyphQuad(Texture Page, Vector2 Min, Vector2 Max, Vector2 UvMin, Vector2 UvMax, Vector4 Color);

/// <summary>Sets text in its font: how wide it is, and where each of its letters goes. Letters are drawn once, at the size they're seen at, and kept in textures.</summary>
public static class TextSetter
{
    /// <summary>Whether text can be drawn this way (Geewiz's own font files are there).</summary>
    public static bool Available => Fonts.Primary(null) is not null;

    /// <summary>Before a frame's text is set, and after it's all set but before it's drawn.</summary>
    public static void BeginFrame() => GlyphAtlas.BeginFrame();
    public static void EndFrame() => GlyphAtlas.EndFrame();

    readonly record struct Letter(FontFace Face, int Glyph, float X, float Scale);

    [ThreadStatic] static List<Letter>? _letters;

    /// <summary>Places a line's letters from 0, with kerning. Returns how wide it is.</summary>
    static float Place(string text, float size, in TextLook look, List<Letter>? into)
    {
        if (Fonts.Primary(look.Font) is not { } primary) return 0;
        var perEm = size / (primary.Ascent - primary.Descent) * primary.UnitsPerEm; // a font size is the whole height of a line's letters
        float x = 0;
        (FontFace Face, int Glyph) before = (primary, 0);
        for (var i = 0; i < text.Length; i++)
        {
            int character = text[i];
            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1])) character = char.ConvertToUtf32(text[i], text[++i]);
            if (character == '\t') character = ' ';
            if (character < ' ' || character is 0x200B or 0xFE0F or 0xFEFF) continue;
            var (face, glyph) = Fonts.Find(primary, character);
            var scale = perEm / face.UnitsPerEm;
            if (before.Face == face) x += face.Kern(before.Glyph, glyph) * scale;
            into?.Add(new Letter(face, glyph, x, scale));
            x += face.Advance(glyph) * scale + look.Spacing;
            before = (face, glyph);
        }
        return x;
    }

    public static Vector2 Measure(string text, float size, in TextLook look) => new(Place(text, size, look, null), size);

    /// <summary>The pictures that make up a line of text with its top left at <paramref name="position"/>: shadows first, then outlines, then the letters.</summary>
    public static void Set(Vector2 position, string text, float size, Vector4 color, in TextLook look, List<GlyphQuad> into)
    {
        if (size < 1 || color.W <= 0 || Fonts.Primary(look.Font) is not { } primary) return;
        var letters = _letters ??= [];
        letters.Clear();
        Place(text, size, look, letters);
        var baseline = position.Y + size * primary.Ascent / (primary.Ascent - primary.Descent);
        var at = new Vector2(position.X, look.Moving ? baseline : MathF.Round(baseline));
        var bold = look.Bold ? MathF.Max(0.3f, size * 0.0175f) : 0;
        at.X += bold;
        if (look.ShadowColor.W > 0 && (look.ShadowOffset != Vector2.Zero || look.ShadowSoftness > 0))
            Add(at + look.ShadowOffset, bold + look.Outline, look.ShadowSoftness, look.ShadowColor with { W = look.ShadowColor.W * color.W }, look);
        if (look.Outline > 0 && look.OutlineColor.W > 0) Add(at, bold + look.Outline, 0, look.OutlineColor with { W = look.OutlineColor.W * color.W }, look);
        Add(at, bold, 0, color, look);

        void Add(Vector2 pen, float grow, float soft, Vector4 tint, in TextLook look)
        {
            foreach (var letter in letters)
            {
                var place = pen + new Vector2(letter.X, 0);
                if (GlyphAtlas.Get(letter.Face, letter.Glyph, letter.Scale, size, look.Moving ? 0 : place.X - MathF.Floor(place.X), grow, soft, look.Italic, look.Moving) is not { } drawn) continue;
                if (!look.Moving) place.X = MathF.Floor(place.X + drawn.Carry);
                var min = place + drawn.Offset * drawn.Stretch;
                into.Add(new GlyphQuad(drawn.Page, min, min + drawn.Size * drawn.Stretch, drawn.UvMin, drawn.UvMax, tint));
            }
        }
    }
}

/// <summary>Letters already drawn, packed into textures. Thread-safe; emptied when it grows large (<see cref="BeginFrame"/>).</summary>
static class GlyphAtlas
{
    public const int PageSize = 1024;
    const int MostPages = 6;
    /// <summary>Letters taller than this are drawn at this size and stretched.</summary>
    const float Largest = 400;

    public readonly record struct Drawn(Texture Page, Vector2 Offset, Vector2 Size, Vector2 UvMin, Vector2 UvMax, float Stretch, float Carry);
    readonly record struct Key(int Face, int Glyph, int Scale, int Shift, int Grow, int Soft, bool Italic);

    sealed class Sheet
    {
        public readonly Texture Texture = new("Game text", PageSize, PageSize, NewPixels());
        public int X = 1, Y = 1, RowHeight;
        // White everywhere, see-through where there's no letter: edges don't darken when it is sampled between pixels.
        static byte[] NewPixels() { var p = new byte[PageSize * PageSize * 4]; System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(p.AsSpan()).Fill(0x00FFFFFF); return p; }
    }

    static readonly object Lock = new();
    static readonly List<Sheet> Sheets = [];
    static readonly Dictionary<Key, Drawn?> Known = [];
    static readonly HashSet<Texture> Changed = [];
    static int _fontChanges;

    internal static int Pages { get { lock (Lock) return Sheets.Count; } }

    /// <summary>Before a frame's text: starts afresh if a font changed or many sizes have piled up.</summary>
    public static void BeginFrame()
    {
        lock (Lock)
        {
            if (Sheets.Count <= MostPages && _fontChanges == Fonts.Changes) return;
            _fontChanges = Fonts.Changes;
            Sheets.Clear();
            Known.Clear();
            Changed.Clear();
        }
    }

    /// <summary>After a frame's text is set and before it's drawn: marks the textures that got new letters, once each.</summary>
    public static void EndFrame()
    {
        lock (Lock)
        {
            foreach (var page in Changed) page.Touch();
            Changed.Clear();
        }
    }

    public static Drawn? Get(FontFace face, int glyph, float scale, float size, float shift, float grow, float soft, bool italic, bool moving)
    {
        // Text on the move is drawn at the next of a few sizes and shrunk to fit, so a letter growing doesn't fill the textures with every size on the way.
        var drawnSize = MathF.Min(size, Largest);
        if (moving) drawnSize = MathF.Min(Largest, MathF.Pow(1.12f, MathF.Ceiling(MathF.Log(size, 1.12f) - 0.001f)));
        var stretch = size / drawnSize;
        (scale, grow, soft) = (scale / stretch, grow / stretch, soft / stretch);
        // Small text is told apart to a quarter of a pixel sideways, so its letters stay evenly spaced.
        var quarters = moving ? 0 : size < 48 ? (int)MathF.Round(shift * 4) : (int)MathF.Round(shift) * 4;
        var carry = quarters == 4 ? 1f : 0;
        quarters %= 4;
        var key = new Key(face.Id, glyph, (int)MathF.Round(scale * face.UnitsPerEm * 16), quarters, (int)MathF.Round(grow * 8), (int)MathF.Round(soft * 4), italic);
        lock (Lock)
        {
            if (!Known.TryGetValue(key, out var drawn))
                Known[key] = drawn = Draw(GlyphRaster.Draw(face.Outline(glyph), scale, quarters / 4f, key.Grow / 8f, key.Soft / 4f, italic ? 0.21f : 0));
            return drawn is { } d ? d with { Stretch = stretch, Carry = carry } : null;
        }
    }

    static Drawn? Draw(GlyphRaster.Image image)
    {
        if (image.Width == 0 || image.Width + 2 > PageSize || image.Height + 2 > PageSize) return null;
        Sheet? into = null;
        foreach (var sheet in Sheets) if (Fits(sheet)) { into = sheet; break; }
        if (into is null) { Sheets.Add(into = new Sheet()); Fits(into); }
        var (x, y) = (into.X, into.Y);
        into.X += image.Width + 1;
        into.RowHeight = Math.Max(into.RowHeight, image.Height + 1);
        var pixels = into.Texture.Pixels;
        for (var row = 0; row < image.Height; row++)
            for (var column = 0; column < image.Width; column++)
                pixels[((y + row) * PageSize + x + column) * 4 + 3] = image.Coverage[row * image.Width + column];
        Changed.Add(into.Texture);
        var size = new Vector2(image.Width, image.Height);
        return new Drawn(into.Texture, new Vector2(image.Left, image.Top), size, new Vector2(x, y) / PageSize, (new Vector2(x, y) + size) / PageSize, 1, 0);

        bool Fits(Sheet sheet)
        {
            if (sheet.X + image.Width + 1 > PageSize)
            {
                if (sheet.Y + sheet.RowHeight + image.Height + 1 > PageSize) return false;
                (sheet.X, sheet.Y, sheet.RowHeight) = (1, sheet.Y + sheet.RowHeight, 0);
            }
            return sheet.Y + image.Height + 1 <= PageSize;
        }
    }
}
