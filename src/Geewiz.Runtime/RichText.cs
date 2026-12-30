using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Text;

namespace Geewiz;

/// <summary>Ways letters move on their own (rich text tags <c>&lt;wave&gt;</c>, <c>&lt;shake&gt;</c>, <c>&lt;rainbow&gt;</c>, <c>&lt;pulse&gt;</c>). They combine.</summary>
[Flags]
public enum TextMotion { None = 0, Wave = 1, Shake = 2, Rainbow = 4, Pulse = 8 }

/// <summary>How each letter arrives while a text is revealed letter by letter (<see cref="UIText.RevealSpeed"/>).</summary>
public enum TextReveal
{
    /// <summary>Each letter is simply there.</summary>
    Appear,
    /// <summary>Each letter fades in.</summary>
    Fade,
    /// <summary>Each letter fades in while rising into place.</summary>
    Rise,
    /// <summary>Each letter grows in with a little overshoot.</summary>
    Pop,
}

/// <summary>How one letter of rich text looks: what its tags set.</summary>
public readonly record struct RichStyle
{
    public Vector4? Color { get; init; }
    public float Alpha { get; init; }
    /// <summary>A multiple of the size it would have had (<c>&lt;size=150%&gt;</c>).</summary>
    public float SizeFactor { get; init; }
    /// <summary>A size of its own, in the element's units (<c>&lt;size=48&gt;</c>), or 0 for the element's.</summary>
    public float Size { get; init; }
    /// <summary>Added to the size, in the element's units (<c>&lt;size=+8&gt;</c>).</summary>
    public float SizeAdded { get; init; }
    public bool Bold { get; init; }
    public bool Italic { get; init; }
    public bool Underline { get; init; }
    public bool Strike { get; init; }
    /// <summary>A highlight behind it (<c>&lt;mark=#ffff0066&gt;</c>).</summary>
    public Vector4? Mark { get; init; }
    public TextMotion Motion { get; init; }
    /// <summary>How strongly it moves (<c>&lt;wave=2&gt;</c>: twice as much).</summary>
    public float Strength { get; init; }
    /// <summary>A multiple of the reveal speed (<c>&lt;speed=0.5&gt;</c>: half as fast).</summary>
    public float Speed { get; init; }

    public static RichStyle Plain => new() { Alpha = 1, SizeFactor = 1, Strength = 1, Speed = 1 };
}

/// <summary>
/// Text with tags, as TextMesh Pro writes them: <c>&lt;b&gt;</c>, <c>&lt;i&gt;</c>, <c>&lt;u&gt;</c>, <c>&lt;s&gt;</c>, <c>&lt;color=#ff8800&gt;</c> (or a name), <c>&lt;alpha=50%&gt;</c>,
/// <c>&lt;size=150%&gt;</c> / <c>&lt;size=48&gt;</c> / <c>&lt;size=+8&gt;</c>, <c>&lt;mark=#ffff0066&gt;</c>, the moving <c>&lt;wave&gt;</c>, <c>&lt;shake&gt;</c>, <c>&lt;rainbow&gt;</c> and
/// <c>&lt;pulse&gt;</c> (each with an optional strength, <c>&lt;wave=2&gt;</c>), and for letter-by-letter reveals <c>&lt;pause=0.5&gt;</c> and <c>&lt;speed=2&gt;</c>.
/// Each is closed with <c>&lt;/name&gt;</c>. A tag it doesn't know is left in the text as written; <c>&lt;noparse&gt;...&lt;/noparse&gt;</c> keeps tags as text.
/// </summary>
public sealed class RichText
{
    /// <summary>The letters, one string each (a surrogate pair stays whole).</summary>
    public IReadOnlyList<string> Units => _units;
    /// <summary>Each letter's look.</summary>
    public IReadOnlyList<RichStyle> Styles => _styles;
    /// <summary>The text without its tags.</summary>
    public string Plain { get; }
    /// <summary>Whether any tag was found (if not, it draws as plain text).</summary>
    public bool HasTags { get; }
    /// <summary>Whether some letters move by themselves (and so the text must be drawn every frame).</summary>
    public bool Moves { get; }

    readonly string[] _units;
    readonly RichStyle[] _styles;
    readonly float[] _pauses;   // seconds to wait before each letter appears (<pause>)

    RichText(List<string> units, List<RichStyle> styles, List<float> pauses, bool tags)
    {
        (_units, _styles, _pauses) = ([.. units], [.. styles], [.. pauses]);
        Plain = string.Concat(_units);
        HasTags = tags;
        Moves = _styles.Any(s => s.Motion != TextMotion.None);
    }

    // ---------------------------------------------------------------- parsing

    [ThreadStatic] static Dictionary<string, RichText>? _cache;

    /// <summary>The text's letters and their looks. Remembered, so text drawn every frame is read once.</summary>
    public static RichText Parse(string markup)
    {
        _cache ??= new(StringComparer.Ordinal);
        if (_cache.TryGetValue(markup, out var known)) return known;
        if (_cache.Count >= 512) _cache.Clear();
        return _cache[markup] = Read(markup);
    }

    /// <summary>The text without its tags: what a reader sees (for counting letters, or for a screen reader).</summary>
    public static string Strip(string markup) => Parse(markup).Plain;

    static RichText Read(string markup)
    {
        var units = new List<string>(markup.Length);
        var styles = new List<RichStyle>(markup.Length);
        var pauses = new List<float>(markup.Length);
        var stack = new List<(string Name, string Tag, RichStyle Before)>();
        var style = RichStyle.Plain;
        float pause = 0;
        bool tags = false, verbatim = false;
        for (int i = 0; i < markup.Length; i++)
        {
            var c = markup[i];
            if (c == '<' && markup.IndexOf('>', i + 1) is var end and > 0 && end - i <= 64)
            {
                var tag = markup.AsSpan(i + 1, end - i - 1).Trim().ToString();
                if (verbatim)
                {
                    if (tag.Equals("/noparse", StringComparison.OrdinalIgnoreCase)) { verbatim = false; i = end; continue; }
                }
                else if (tag.Equals("noparse", StringComparison.OrdinalIgnoreCase)) { verbatim = tags = true; i = end; continue; }
                else if (tag.StartsWith('/'))
                {
                    var name = tag[1..].ToLowerInvariant();
                    var at = stack.FindLastIndex(t => t.Name == name);
                    if (at >= 0)
                    {
                        style = stack[at].Before;
                        // Tags opened after it stay open (as in TextMesh Pro): put their effects back on top.
                        var reopened = stack.Skip(at + 1).ToList();
                        stack.RemoveRange(at, stack.Count - at);
                        foreach (var (_, inner, _) in reopened)
                            if (Apply(style, inner, out var again, out var restyled, out _)) { stack.Add((again, inner, style)); style = restyled; }
                        tags = true;
                        i = end;
                        continue;
                    }
                }
                else if (Apply(style, tag, out var name, out var next, out var wait))
                {
                    tags = true;
                    if (wait is { } seconds) pause += seconds;
                    else { stack.Add((name, tag, style)); style = next; }
                    i = end;
                    continue;
                }
            }
            var unit = char.IsHighSurrogate(c) && i + 1 < markup.Length && char.IsLowSurrogate(markup[i + 1]) ? markup.Substring(i++, 2) : c.ToString();
            units.Add(unit);
            styles.Add(style);
            pauses.Add(pause);
            pause = 0;
        }
        return new RichText(units, styles, pauses, tags);
    }

    /// <summary>What an opening tag does to the style, or false if it isn't one (it then stays in the text). A pause gives <paramref name="wait"/> instead.</summary>
    static bool Apply(RichStyle style, string tag, out string name, out RichStyle next, out float? wait)
    {
        (next, wait) = (style, null);
        var eq = tag.IndexOf('=');
        name = (eq < 0 ? tag : tag[..eq]).Trim().ToLowerInvariant();
        var value = eq < 0 ? null : tag[(eq + 1)..].Trim().Trim('"', '\'');
        switch (name)
        {
            case "b": next = style with { Bold = true }; return value == null;
            case "i": next = style with { Italic = true }; return value == null;
            case "u": next = style with { Underline = true }; return value == null;
            case "s": next = style with { Strike = true }; return value == null;
            case "color" when value != null && ParseColor(value) is { } color: next = style with { Color = color }; return true;
            case "mark" when value != null && ParseColor(value) is { } mark: next = style with { Mark = mark }; return true;
            case "alpha" when value != null && Number(value, out var alpha, out var percent):
                next = style with { Alpha = Math.Clamp(percent ? alpha / 100 : alpha, 0, 1) };
                return true;
            case "size" when value != null && Number(value.TrimStart('+'), out var size, out var relative):
                if (relative) next = style with { SizeFactor = style.SizeFactor * size / 100 };
                else if (value.StartsWith('+') || value.StartsWith('-')) next = style with { SizeAdded = style.SizeAdded + size };
                else next = style with { Size = MathF.Max(1, size), SizeFactor = 1, SizeAdded = 0 };
                return true;
            case "wave" or "shake" or "rainbow" or "pulse":
                var strength = 1f;
                if (value != null && !Number(value, out strength, out _)) return false;
                var motion = name switch { "wave" => TextMotion.Wave, "shake" => TextMotion.Shake, "rainbow" => TextMotion.Rainbow, _ => TextMotion.Pulse };
                next = style with { Motion = style.Motion | motion, Strength = strength };
                return true;
            case "speed" when value != null && Number(value, out var speed, out _) && speed > 0:
                next = style with { Speed = speed };
                return true;
            case "pause" when value != null && Number(value, out var seconds, out _) && seconds >= 0:
                wait = seconds;
                return true;
        }
        return false;
    }

    static bool Number(string text, out float value, out bool percent)
    {
        percent = text.EndsWith('%');
        return float.TryParse(percent ? text[..^1] : text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }

    static readonly Dictionary<string, Vector4> Named = new(StringComparer.OrdinalIgnoreCase)
    {
        ["white"] = new(1, 1, 1, 1), ["black"] = new(0, 0, 0, 1), ["red"] = new(1, .23f, .19f, 1), ["green"] = new(.2f, .8f, .3f, 1),
        ["blue"] = new(.25f, .5f, 1, 1), ["yellow"] = new(1, .85f, .2f, 1), ["orange"] = new(1, .58f, .1f, 1), ["purple"] = new(.66f, .36f, .95f, 1),
        ["cyan"] = new(.2f, .85f, .95f, 1), ["magenta"] = new(.95f, .3f, .8f, 1), ["grey"] = new(.6f, .6f, .6f, 1), ["gray"] = new(.6f, .6f, .6f, 1),
    };

    /// <summary>#rgb, #rgba, #rrggbb, #rrggbbaa or a name (red, orange, yellow, green, cyan, blue, purple, magenta, white, grey, black).</summary>
    public static Vector4? ParseColor(string text)
    {
        if (Named.TryGetValue(text, out var named)) return named;
        if (!text.StartsWith('#')) return null;
        var hex = text[1..];
        if (hex.Length is 3 or 4) hex = string.Concat(hex.Select(c => new string(c, 2)));
        if (hex.Length == 6) hex += "ff";
        if (hex.Length != 8 || !uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgba)) return null;
        return new Vector4((rgba >> 24) / 255f, (rgba >> 16 & 255) / 255f, (rgba >> 8 & 255) / 255f, (rgba & 255) / 255f);
    }

    // ---------------------------------------------------------------- revealing

    /// <summary>How long after the reveal starts each letter appears (seconds), at <paramref name="lettersPerSecond"/>.</summary>
    public float[] AppearTimes(float lettersPerSecond, bool pauseAtPunctuation = true)
    {
        var times = new float[_units.Length];
        if (lettersPerSecond <= 0) return times;
        float t = 0;
        for (int i = 0; i < _units.Length; i++)
        {
            t += _pauses[i];
            times[i] = t;
            var step = 1 / (lettersPerSecond * _styles[i].Speed);
            // A breath after the end of a sentence or clause (not inside "3.14" or "..." until its last dot).
            if (pauseAtPunctuation && (i + 1 >= _units.Length || _units[i + 1] is " " or "\n"))
                step *= _units[i] switch { "." or "!" or "?" or "…" => 8, "," or ";" or ":" => 3, _ => 1 };
            t += step;
        }
        return times;
    }

    /// <summary>When the last letter has appeared (seconds after the reveal starts).</summary>
    public float RevealDuration(float lettersPerSecond, bool pauseAtPunctuation = true) =>
        _units.Length == 0 || lettersPerSecond <= 0 ? 0 : AppearTimes(lettersPerSecond, pauseAtPunctuation)[^1];

    /// <summary>How long a letter takes to arrive once it starts (<see cref="TextReveal"/>).</summary>
    public const float ArriveSeconds = 0.14f;

    static readonly Stopwatch Clock = Stopwatch.StartNew();
    [ThreadStatic] static double? _testTime;

    /// <summary>Seconds on the clock text moves and reveals by: real time, running in the editor too (so the Game view shows it while editing).</summary>
    public static double Now => _testTime ?? Clock.Elapsed.TotalSeconds;

    /// <summary>For tests: the clock reads <paramref name="seconds"/> on this thread until set back to null.</summary>
    internal static void SetTestTime(double? seconds) => _testTime = seconds;

    // ---------------------------------------------------------------- laying out and drawing

    /// <summary>One letter placed: where its box starts (top left), how big it's drawn, its colour, and which letter.</summary>
    internal readonly record struct Placed(int Index, Vector2 Position, float Size, Vector4 Color, float Width);

    /// <summary>
    /// Draws the text in a box: aligned, wrapped (if <paramref name="wrap"/>) at spaces, each letter in its own style. <paramref name="size"/> and <paramref name="scale"/> are the
    /// element's font size and the canvas's scale (a <c>&lt;size=48&gt;</c> is 48 of the element's units). <paramref name="revealed"/> is how long its reveal has been going
    /// (null: all shown), at <paramref name="lettersPerSecond"/>.
    /// </summary>
    internal void Draw(IUIPainter painter, float size, float scale, Vector4 color, Vector2 min, Vector2 max, TextAlign align, VerticalAlign vertical, bool wrap,
        double now, double? revealed = null, float lettersPerSecond = 0, TextReveal arrive = TextReveal.Fade, bool pauseAtPunctuation = true,
        TextLook look = default, float lineSpacing = 1)
    {
        var n = _units.Length;
        if (n == 0 || size <= 0) return;
        var appear = revealed != null && lettersPerSecond > 0 ? AppearTimes(lettersPerSecond, pauseAtPunctuation) : null;

        var (sizes, widths, lines) = LayOut(painter, size, scale, wrap ? max.X - min.X : float.MaxValue, look);
        var heights = lines.Select(l => LineSize(l, sizes, size) * 1.2f * lineSpacing).ToArray();
        var total = heights.Sum();
        var y = vertical switch { VerticalAlign.Top => min.Y, VerticalAlign.Bottom => max.Y - total, _ => (min.Y + max.Y - total) / 2 };
        var t = (float)(now % 3600);

        var placed = new List<Placed>(n);
        for (int l = 0; l < lines.Count; l++)
        {
            var (from, to) = lines[l];
            var big = LineSize(lines[l], sizes, size);
            var width = 0f;
            for (int i = from; i < to; i++) width += widths[i];
            var x = align switch { TextAlign.Left => min.X, TextAlign.Right => max.X - width, _ => (min.X + max.X - width) / 2 };
            for (int i = from; i < to; i++)
            {
                var s = _styles[i];
                var letter = sizes[i];
                // Smaller letters sit on the line's baseline (about 0.8 of a size below the top of a letter).
                var top = y + (heights[l] - big) / 2 + 0.8f * (big - letter);
                // A tag's colour replaces the element's; the element's own alpha (a fade) still applies.
                var tint = (s.Color ?? color) with { W = (s.Color?.W ?? 1) * color.W * s.Alpha };
                var at = new Vector2(x, top);
                var drawnSize = letter;
                if (s.Motion != TextMotion.None) (at, drawnSize, tint) = Move(s, i, t, at, letter, widths[i], tint);
                if (appear != null)
                {
                    var p = Math.Clamp((float)((revealed!.Value - appear[i]) / ArriveSeconds), 0, 1);
                    if (revealed.Value < appear[i]) { x += widths[i]; continue; }
                    (at, drawnSize, tint) = Arrive(arrive, p, at, drawnSize, widths[i], tint);
                }
                placed.Add(new Placed(i, at, drawnSize, tint, widths[i]));
                x += widths[i];
            }
            y += heights[l];
        }

        // Highlights behind, then the letters (runs that don't move or arrive drawn as one), then the lines through and under them.
        foreach (var p in placed)
            if (_styles[p.Index].Mark is { } mark && _units[p.Index] != "\n")
                painter.Rect(p.Position - new Vector2(0, p.Size * 0.05f), p.Position + new Vector2(p.Width, p.Size * 1.1f), mark, 0);
        for (int k = 0; k < placed.Count;)
        {
            var first = placed[k];
            var still = _styles[first.Index].Motion == TextMotion.None && appear == null;
            var run = new StringBuilder(_units[first.Index]);
            var j = k + 1;
            if (still)
                while (j < placed.Count && placed[j].Index == placed[j - 1].Index + 1 && _styles[placed[j].Index] == _styles[first.Index]
                       && placed[j].Position.Y == first.Position.Y && placed[j].Color == first.Color && placed[j].Size == first.Size)
                    run.Append(_units[placed[j++].Index]);
            var text = run.ToString();
            if (text.Trim().Length > 0 && first.Color.W > 0)
            {
                var style = _styles[first.Index];
                var moving = (style.Motion & ~TextMotion.Rainbow) != TextMotion.None || appear != null && arrive is TextReveal.Rise or TextReveal.Pop;
                painter.Text(first.Position, text, first.Size, first.Color, LookOf(first.Index, look) with { Moving = look.Moving || moving });
            }
            k = j;
        }
        foreach (var p in placed)
        {
            var s = _styles[p.Index];
            if (!s.Underline && !s.Strike) continue;
            var thick = MathF.Max(1, p.Size * 0.06f);
            if (s.Underline) painter.Rect(p.Position + new Vector2(0, p.Size * 0.95f), p.Position + new Vector2(p.Width, p.Size * 0.95f + thick), p.Color, 0);
            if (s.Strike) painter.Rect(p.Position + new Vector2(0, p.Size * 0.52f), p.Position + new Vector2(p.Width, p.Size * 0.52f + thick), p.Color, 0);
        }
    }

    TextLook LookOf(int i, in TextLook look) => look with { Bold = look.Bold || _styles[i].Bold, Italic = look.Italic || _styles[i].Italic };

    /// <summary>Each letter's size and width, and the lines they break into at spaces.</summary>
    (float[] Sizes, float[] Widths, List<(int From, int To)> Lines) LayOut(IUIPainter painter, float size, float scale, float width, in TextLook look)
    {
        var n = _units.Length;
        var sizes = new float[n];
        var widths = new float[n];
        for (int i = 0; i < n; i++)
        {
            var s = _styles[i];
            sizes[i] = MathF.Max(1, (s.Size > 0 ? s.Size * scale : size) * s.SizeFactor + s.SizeAdded * scale);
        }
        for (int i = 0; i < n; i++)
        {
            if (_units[i] == "\n") continue;
            var own = LookOf(i, look);
            // With kerning, a letter's width depends on the one after it (in the same style, so drawn in one go with it).
            if (painter.Kerns && i + 1 < n && _units[i + 1] != "\n" && _styles[i + 1] == _styles[i])
                widths[i] = painter.Measure(_units[i] + _units[i + 1], sizes[i], own).X - painter.Measure(_units[i + 1], sizes[i], own).X;
            else widths[i] = painter.Measure(_units[i], sizes[i], own).X;
        }
        // The last bold letter of a run is a little wider (the others overlap their neighbours).
        for (int i = 0; i < n; i++)
            if (_styles[i].Bold && (i + 1 >= n || !_styles[i + 1].Bold)) widths[i] += Embolden(sizes[i]);
        return (sizes, widths, Lines(widths, width));
    }

    /// <summary>How much room the text takes when wrapped at <paramref name="width"/>.</summary>
    internal Vector2 Measure(IUIPainter painter, float size, float scale, float width, in TextLook look, float lineSpacing)
    {
        var (sizes, widths, lines) = LayOut(painter, size, scale, width, look);
        var most = 0f;
        var height = 0f;
        foreach (var line in lines)
        {
            var sum = 0f;
            for (var i = line.From; i < line.To; i++) sum += widths[i];
            most = MathF.Max(most, sum);
            height += LineSize(line, sizes, size) * 1.2f * lineSpacing;
        }
        return new(most, height);
    }

    /// <summary>How much further bold letters reach than plain ones.</summary>
    internal static float Embolden(float size) => MathF.Max(1, size * 0.035f);

    static float LineSize((int From, int To) line, float[] sizes, float fallback)
    {
        var big = 0f;
        for (int i = line.From; i < line.To; i++) big = MathF.Max(big, sizes[i]);
        return big > 0 ? big : fallback;
    }

    /// <summary>Lines as letter ranges: broken at newlines, and before a word that would go past <paramref name="width"/> (spaces at the break are dropped).</summary>
    List<(int From, int To)> Lines(float[] widths, float width)
    {
        var lines = new List<(int, int)>();
        int start = 0, n = _units.Length;
        float used = 0;
        int i = 0;
        while (i < n)
        {
            if (_units[i] == "\n") { lines.Add((start, i)); start = i + 1; used = 0; i++; continue; }
            if (_units[i] == " ") { used += widths[i]; i++; continue; }
            // A word: up to the next space or newline.
            int end = i;
            float word = 0;
            do word += widths[end++];
            while (end < n && _units[end] is not (" " or "\n") && !TextBreaks.Between(_units[end - 1], _units[end]));
            if (used > 0 && used + word > width && LastWordEnd(start, i) is var last and > 0)
            {
                lines.Add((start, last));
                start = i;
                used = 0;
            }
            used += word;
            i = end;
        }
        lines.Add((start, n));
        // Trailing spaces don't count towards a line's width (so it centres as plain text does).
        for (int l = 0; l < lines.Count; l++)
        {
            var (from, to) = lines[l];
            while (to > from && _units[to - 1] == " ") to--;
            lines[l] = (from, to);
        }
        return lines;

        int LastWordEnd(int from, int before)
        {
            var e = before;
            while (e > from && _units[e - 1] == " ") e--;
            return e > from ? e : -1;
        }
    }

    static (Vector2, float, Vector4) Move(RichStyle s, int i, float t, Vector2 at, float size, float width, Vector4 tint)
    {
        var k = s.Strength;
        if (s.Motion.HasFlag(TextMotion.Wave)) at.Y -= MathF.Sin(t * 6 + i * 0.55f) * size * 0.12f * k;
        if (s.Motion.HasFlag(TextMotion.Shake))
        {
            var step = (int)(t * 24);
            at += new Vector2(Jitter(i, step, 1), Jitter(i, step, 2)) * size * 0.045f * k;
        }
        if (s.Motion.HasFlag(TextMotion.Pulse))
        {
            var grow = 1 + 0.14f * k * MathF.Sin(t * 5 + i * 0.4f);
            at -= new Vector2(width * (grow - 1) / 2, size * (grow - 1) * 0.6f);
            size *= grow;
        }
        if (s.Motion.HasFlag(TextMotion.Rainbow))
        {
            var hue = (t * 0.35f * k + i * 0.06f) % 1f;
            var rgb = Hue(hue);
            tint = new Vector4(rgb, tint.W);
        }
        return (at, size, tint);
    }

    static (Vector2, float, Vector4) Arrive(TextReveal arrive, float p, Vector2 at, float size, float width, Vector4 tint)
    {
        switch (arrive)
        {
            case TextReveal.Fade:
                tint.W *= p;
                break;
            case TextReveal.Rise:
                tint.W *= p;
                at.Y += (1 - p) * (1 - p) * size * 0.35f;
                break;
            case TextReveal.Pop:
                var c = 1.70158f;
                var grow = Math.Max(0.01f, 1 + (c + 1) * MathF.Pow(p - 1, 3) + c * MathF.Pow(p - 1, 2));   // out-back: a little past full size, then back
                at += new Vector2(width * (1 - grow) / 2, size * (1 - grow) * 0.6f);
                size *= grow;
                tint.W *= MathF.Min(1, p * 3);
                break;
        }
        return (at, size, tint);
    }

    static float Jitter(int i, int step, int axis)
    {
        var h = (uint)(i * 73856093) ^ (uint)(step * 19349663) ^ (uint)(axis * 83492791);
        h ^= h >> 13; h *= 0x5bd1e995; h ^= h >> 15;
        return (h & 0xffff) / 32767.5f - 1;
    }

    static Vector3 Hue(float h)
    {
        var r = Math.Clamp(MathF.Abs(h * 6 - 3) - 1, 0, 1);
        var g = Math.Clamp(2 - MathF.Abs(h * 6 - 2), 0, 1);
        var b = Math.Clamp(2 - MathF.Abs(h * 6 - 4), 0, 1);
        return new Vector3(r, g, b) * 0.85f + new Vector3(0.15f);
    }
}
