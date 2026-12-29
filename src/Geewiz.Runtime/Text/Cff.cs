using System.Numerics;

namespace Geewiz;

/// <summary>The letter shapes of an .otf font with PostScript curves (a CFF table): finds each letter's little drawing program and runs it.</summary>
sealed class Cff
{
    readonly ReadOnlyMemory<byte> _data;
    readonly (int Offset, int Length)[] _shapes, _shared;
    readonly (int Offset, int Length)[][] _own;   // each part's subroutines (a CID font, such as a Chinese or Japanese one, has several parts)
    readonly Func<int, int> _partOf;

    public Cff(ReadOnlyMemory<byte> data)
    {
        _data = data;
        var at = (int)B(2);
        Index(ref at);                              // names
        var tops = Index(ref at);
        Index(ref at);                              // strings
        _shared = Index(ref at);
        if (tops.Length == 0) throw new InvalidDataException("The font's shapes can't be read.");
        var top = Dictionary(tops[0]);
        if (!top.TryGetValue(17, out var shapes)) throw new InvalidDataException("The font has no letter shapes.");
        var shapesAt = (int)shapes[0];
        _shapes = Index(ref shapesAt);
        if (top.TryGetValue(1236, out var parts))
        {
            var partsAt = (int)parts[0];
            _own = [.. Index(ref partsAt).Select(p => Subroutines(Dictionary(p)))];
            _partOf = top.TryGetValue(1237, out var select) ? PartReader((int)select[0]) : _ => 0;
        }
        else (_own, _partOf) = ([Subroutines(top)], _ => 0);
    }

    byte B(int at) => at >= 0 && at < _data.Length ? _data.Span[at] : (byte)0;
    int U16(int at) => B(at) << 8 | B(at + 1);

    /// <summary>A list of byte ranges; <paramref name="at"/> moves past it.</summary>
    (int Offset, int Length)[] Index(ref int at)
    {
        var count = U16(at);
        if (count == 0) { at += 2; return []; }
        var size = B(at + 2);
        var offsets = at + 3;
        var start = offsets + (count + 1) * size - 1;
        int Read(int i) { var v = 0; for (var k = 0; k < size; k++) v = v << 8 | B(offsets + i * size + k); return v; }
        var items = new (int, int)[count];
        var from = Read(0);
        for (var i = 0; i < count; i++) { var to = Read(i + 1); items[i] = (start + from, Math.Max(0, to - from)); from = to; }
        at = start + from;
        return items;
    }

    /// <summary>Settings by number (two-byte ones as 1200 + the second byte), each with its values.</summary>
    Dictionary<int, double[]> Dictionary((int Offset, int Length) range)
    {
        var result = new Dictionary<int, double[]>();
        var values = new List<double>();
        for (int at = range.Offset, end = range.Offset + range.Length; at < end;)
        {
            int b = B(at++);
            if (b <= 21)
            {
                result[b == 12 ? 1200 + B(at++) : b] = [.. values];
                values.Clear();
            }
            else if (b == 28) { values.Add((short)U16(at)); at += 2; }
            else if (b == 29) { values.Add(U16(at) << 16 | U16(at + 2)); at += 4; }
            else if (b == 30)
            {
                var text = new System.Text.StringBuilder();
                for (var done = false; !done && at < end;)
                {
                    var pair = B(at++);
                    foreach (var half in (int[])[pair >> 4, pair & 15])
                    {
                        if (half == 15) { done = true; break; }
                        text.Append(half switch { <= 9 => half.ToString(), 10 => ".", 11 => "E", 12 => "E-", 14 => "-", _ => "" });
                    }
                }
                values.Add(double.TryParse(text.ToString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : 0);
            }
            else if (b is >= 32 and <= 246) values.Add(b - 139);
            else if (b is >= 247 and <= 250) values.Add((b - 247) * 256 + B(at++) + 108);
            else if (b is >= 251 and <= 254) values.Add(-(b - 251) * 256 - B(at++) - 108);
        }
        return result;
    }

    (int, int)[] Subroutines(Dictionary<int, double[]> settings)
    {
        if (!settings.TryGetValue(18, out var own) || own.Length < 2) return [];
        var (size, offset) = ((int)own[0], (int)own[1]);
        if (!Dictionary((offset, size)).TryGetValue(19, out var subs)) return [];
        var at = offset + (int)subs[0];
        return Index(ref at);
    }

    Func<int, int> PartReader(int at)
    {
        if (B(at) == 0) return glyph => B(at + 1 + glyph);
        var count = U16(at + 1);
        return glyph =>
        {
            int low = 0, high = count - 1;
            while (low < high)
            {
                var middle = (low + high + 1) / 2;
                if (U16(at + 3 + middle * 3) <= glyph) low = middle; else high = middle - 1;
            }
            return B(at + 5 + low * 3);
        };
    }

    public void Draw(int glyph, FontFace.Pen pen)
    {
        if (glyph < 0 || glyph >= _shapes.Length) return;
        var part = _partOf(glyph);
        new Program(this, pen, part < _own.Length ? _own[part] : []).Run(_shapes[glyph], 0);
    }

    /// <summary>A letter's drawing program (Type 2 charstring).</summary>
    sealed class Program(Cff font, FontFace.Pen pen, (int Offset, int Length)[] own)
    {
        readonly List<float> _stack = [];
        Vector2 _at;
        int _hints;
        bool _widthRead, _ended;

        void Move(float x, float y) => pen.MoveTo(_at += new Vector2(x, y));
        void Line(float x, float y) => pen.LineTo(_at += new Vector2(x, y));
        void Curve(float a, float b, float c, float d, float e, float f)
        {
            var one = _at + new Vector2(a, b);
            var two = one + new Vector2(c, d);
            pen.CubicTo(one, two, _at = two + new Vector2(e, f));
        }

        /// <summary>The first command that clears the numbers may have one extra in front: the letter's width.</summary>
        void SkipWidth(bool extra) { if (!_widthRead && extra) _stack.RemoveAt(0); _widthRead = true; }

        public void Run((int Offset, int Length) range, int depth)
        {
            if (depth > 10) return;
            var s = _stack;
            for (int at = range.Offset, end = range.Offset + range.Length; at < end && !_ended;)
            {
                int b = font.B(at++);
                if (b >= 32 || b == 28)
                {
                    if (b == 28) { s.Add((short)font.U16(at)); at += 2; }
                    else if (b <= 246) s.Add(b - 139);
                    else if (b <= 250) s.Add((b - 247) * 256 + font.B(at++) + 108);
                    else if (b <= 254) s.Add(-(b - 251) * 256 - font.B(at++) - 108);
                    else { s.Add((font.U16(at) << 16 | font.U16(at + 2)) / 65536f); at += 4; }
                    continue;
                }
                switch (b)
                {
                    case 1 or 3 or 18 or 23: SkipWidth(s.Count % 2 == 1); _hints += s.Count / 2; s.Clear(); break;
                    case 19 or 20: SkipWidth(s.Count % 2 == 1); _hints += s.Count / 2; s.Clear(); at += (_hints + 7) / 8; break;
                    case 21: SkipWidth(s.Count > 2); if (s.Count >= 2) Move(s[0], s[1]); s.Clear(); break;
                    case 22: SkipWidth(s.Count > 1); if (s.Count >= 1) Move(s[0], 0); s.Clear(); break;
                    case 4: SkipWidth(s.Count > 1); if (s.Count >= 1) Move(0, s[0]); s.Clear(); break;
                    case 5: for (var i = 0; i + 1 < s.Count; i += 2) Line(s[i], s[i + 1]); s.Clear(); break;
                    case 6 or 7:
                        for (var i = 0; i < s.Count; i++) if ((b == 6) == (i % 2 == 0)) Line(s[i], 0); else Line(0, s[i]);
                        s.Clear();
                        break;
                    case 8 or 24:
                    {
                        var i = 0;
                        for (; i + 5 < s.Count; i += 6) Curve(s[i], s[i + 1], s[i + 2], s[i + 3], s[i + 4], s[i + 5]);
                        if (b == 24 && i + 1 < s.Count) Line(s[i], s[i + 1]);
                        s.Clear();
                        break;
                    }
                    case 25:
                    {
                        var i = 0;
                        for (; i + 7 < s.Count; i += 2) Line(s[i], s[i + 1]);
                        if (i + 5 < s.Count) Curve(s[i], s[i + 1], s[i + 2], s[i + 3], s[i + 4], s[i + 5]);
                        s.Clear();
                        break;
                    }
                    case 26 or 27:
                    {
                        var i = s.Count % 4 != 0 ? 1 : 0;
                        var extra = i == 1 ? s[0] : 0;
                        for (; i + 3 < s.Count; i += 4, extra = 0)
                            if (b == 26) Curve(extra, s[i], s[i + 1], s[i + 2], 0, s[i + 3]);
                            else Curve(s[i], extra, s[i + 1], s[i + 2], s[i + 3], 0);
                        s.Clear();
                        break;
                    }
                    case 30 or 31:
                    {
                        var across = b == 31;
                        for (var i = 0; i + 3 < s.Count; i += 4, across = !across)
                        {
                            var last = s.Count - i == 5 ? s[i + 4] : 0;
                            if (across) Curve(s[i], 0, s[i + 1], s[i + 2], last, s[i + 3]);
                            else Curve(0, s[i], s[i + 1], s[i + 2], s[i + 3], last);
                        }
                        s.Clear();
                        break;
                    }
                    case 10 or 29:
                    {
                        if (s.Count == 0) return;
                        var list = b == 10 ? own : font._shared;
                        var index = (int)s[^1] + (list.Length < 1240 ? 107 : list.Length < 33900 ? 1131 : 32768);
                        s.RemoveAt(s.Count - 1);
                        if (index >= 0 && index < list.Length) Run(list[index], depth + 1);
                        break;
                    }
                    case 11: return;
                    case 14: _ended = true; return;
                    case 12:
                        switch (font.B(at++))
                        {
                            case 34 when s.Count >= 7: Curve(s[0], 0, s[1], s[2], s[3], 0); Curve(s[4], 0, s[5], -s[2], s[6], 0); break;
                            case 35 when s.Count >= 12: Curve(s[0], s[1], s[2], s[3], s[4], s[5]); Curve(s[6], s[7], s[8], s[9], s[10], s[11]); break;
                            case 36 when s.Count >= 9: Curve(s[0], s[1], s[2], s[3], s[4], 0); Curve(s[5], 0, s[6], s[7], s[8], -(s[1] + s[3] + s[7])); break;
                            case 37 when s.Count >= 11:
                            {
                                var (dx, dy) = (s[0] + s[2] + s[4] + s[6] + s[8], s[1] + s[3] + s[5] + s[7] + s[9]);
                                var wide = MathF.Abs(dx) > MathF.Abs(dy);
                                Curve(s[0], s[1], s[2], s[3], s[4], s[5]);
                                Curve(s[6], s[7], s[8], s[9], wide ? s[10] : -dx, wide ? -dy : s[10]);
                                break;
                            }
                        }
                        s.Clear();
                        break;
                    default: s.Clear(); break;
                }
            }
        }
    }
}
