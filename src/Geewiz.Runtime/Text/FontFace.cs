using System.Buffers.Binary;
using System.Numerics;

namespace Geewiz;

/// <summary>
/// One font read from a .ttf, .otf or .ttc file: which shape each letter has (TrueType or CFF curves), how wide it is, and which pairs sit closer together
/// (kerning, from GPOS or the older kern table). Shapes come as lines ready to be filled (<see cref="Outline"/>), in the font's own units with up positive.
/// </summary>
public sealed class FontFace
{
    readonly byte[] _data;
    readonly Dictionary<string, (int Offset, int Length)> _tables = new(StringComparer.Ordinal);
    readonly int _glyphCount, _longMetrics, _hmtx, _cmap, _cmapFormat;
    readonly bool _longLoca;
    readonly Cff? _cff;
    readonly List<int> _pairLookups = [];
    readonly Dictionary<(int, int), float> _kern = [];
    readonly Dictionary<int, List<Vector2[]>> _outlines = [];

    public string Name { get; }
    public float UnitsPerEm { get; }
    /// <summary>How far letters reach above the baseline, in font units.</summary>
    public float Ascent { get; }
    /// <summary>How far they reach below it (negative).</summary>
    public float Descent { get; }

    /// <summary>Which face this is among all loaded in this run (for keeping drawn letters apart).</summary>
    internal int Id { get; } = Interlocked.Increment(ref _ids);
    static int _ids;

    public FontFace(string name, byte[] data, int index = 0)
    {
        (Name, _data) = (name, data);
        var start = 0;
        if (Tag(0) == "ttcf")
        {
            if (index < 0 || index >= U32(8)) throw new InvalidDataException("The font collection has no font with that number.");
            start = U32(12 + index * 4);
        }
        if (Tag(start) is not ("OTTO" or "true") && U32(start) != 0x00010000)
            throw new InvalidDataException("This isn't a TrueType or OpenType font (.ttf, .otf or .ttc).");
        for (int i = 0, n = U16(start + 4); i < n; i++)
        {
            var at = start + 12 + i * 16;
            _tables[Tag(at)] = (U32(at + 8), U32(at + 12));
        }
        var head = Table("head") ?? throw new InvalidDataException("The font has no head table.");
        var hhea = Table("hhea") ?? throw new InvalidDataException("The font has no hhea table.");
        _hmtx = Table("hmtx") ?? throw new InvalidDataException("The font has no letter widths.");
        UnitsPerEm = Math.Max(1, U16(head + 18));
        _longLoca = I16(head + 50) != 0;
        (Ascent, Descent) = (I16(hhea + 4), I16(hhea + 6));
        if (Ascent - Descent <= 0) (Ascent, Descent) = (UnitsPerEm * 0.8f, UnitsPerEm * -0.2f);
        _longMetrics = Math.Max(1, U16(hhea + 34));
        _glyphCount = Table("maxp") is { } maxp ? U16(maxp + 4) : 0;
        if (Table("CFF ") is { } cff) _cff = new Cff(data.AsMemory(cff, _tables["CFF "].Length));
        else if (Table("glyf") is null || Table("loca") is null) throw new InvalidDataException("The font has no letter shapes that can be read (bitmap-only fonts aren't supported).");
        (_cmap, _cmapFormat) = FindCmap();
        FindKerning();
    }

    // ---------------------------------------------------------------- reading

    int U8(int at) => at >= 0 && at < _data.Length ? _data[at] : 0;
    int U16(int at) => at >= 0 && at + 2 <= _data.Length ? BinaryPrimitives.ReadUInt16BigEndian(_data.AsSpan(at)) : 0;
    int I16(int at) => (short)U16(at);
    int U32(int at) => at >= 0 && at + 4 <= _data.Length ? (int)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(_data.AsSpan(at)), int.MaxValue) : 0;
    string Tag(int at) => at + 4 <= _data.Length ? System.Text.Encoding.Latin1.GetString(_data, at, 4) : "";
    int? Table(string tag) => _tables.TryGetValue(tag, out var t) && t.Offset < _data.Length ? t.Offset : null;

    // ---------------------------------------------------------------- characters

    (int, int) FindCmap()
    {
        if (Table("cmap") is not { } cmap) return (0, 0);
        var best = (At: 0, Format: 0, Score: 0);
        for (int i = 0, n = U16(cmap + 2); i < n; i++)
        {
            var (platform, encoding, at) = (U16(cmap + 4 + i * 8), U16(cmap + 6 + i * 8), cmap + U32(cmap + 8 + i * 8));
            var format = U16(at);
            var score = (platform, format) switch
            {
                (3 or 0, 12) => 4,
                (3, 4) when encoding == 1 => 3,
                (0, 4) => 2,
                (3, 4) => 1, // a symbol font
                _ => 0,
            };
            if (score > best.Score) best = (at, format, score);
        }
        return (best.At, best.Format);
    }

    /// <summary>The number of the shape for a character, or 0 if the font doesn't have it.</summary>
    public int GlyphOf(int character)
    {
        if (_cmapFormat == 12)
        {
            int low = 0, high = U32(_cmap + 12) - 1;
            while (low <= high)
            {
                var middle = (low + high) / 2;
                var at = _cmap + 16 + middle * 12;
                if (character < U32(at)) high = middle - 1;
                else if (character > U32(at + 4)) low = middle + 1;
                else return U32(at + 8) + character - U32(at);
            }
            return 0;
        }
        if (_cmapFormat != 4 || character > 0xFFFF) return 0;
        var segments = U16(_cmap + 6) / 2;
        int first = 0, last = segments - 1;
        while (first < last)
        {
            var middle = (first + last) / 2;
            if (U16(_cmap + 14 + middle * 2) < character) first = middle + 1; else last = middle;
        }
        var starts = _cmap + 16 + segments * 2;
        var from = U16(starts + first * 2);
        if (segments == 0 || character < from || character > U16(_cmap + 14 + first * 2)) return 0;
        var delta = U16(starts + segments * 2 + first * 2);
        var rangeAt = starts + segments * 4 + first * 2;
        var range = U16(rangeAt);
        if (range == 0) return character + delta & 0xFFFF;
        var glyph = U16(rangeAt + range + (character - from) * 2);
        return glyph == 0 ? 0 : glyph + delta & 0xFFFF;
    }

    /// <summary>How far a shape moves the pen on, in font units.</summary>
    public float Advance(int glyph) => U16(_hmtx + Math.Min(glyph, _longMetrics - 1) * 4);

    // ---------------------------------------------------------------- kerning

    void FindKerning()
    {
        if (Table("GPOS") is not { } gpos) return;
        var features = gpos + U16(gpos + 6);
        var lookups = gpos + U16(gpos + 8);
        var wanted = new SortedSet<int>();
        for (int i = 0, n = U16(features); i < n; i++)
            if (Tag(features + 2 + i * 6) == "kern")
            {
                var feature = features + U16(features + 6 + i * 6);
                for (int k = 0, m = U16(feature + 2); k < m; k++) wanted.Add(U16(feature + 4 + k * 2));
            }
        foreach (var index in wanted)
        {
            var lookup = lookups + U16(lookups + 2 + index * 2);
            var type = U16(lookup);
            for (int s = 0, n = U16(lookup + 4); s < n; s++)
            {
                var sub = lookup + U16(lookup + 6 + s * 2);
                if (type == 9 && U16(sub + 2) == 2) sub += U32(sub + 4); // an extension: the real one is further off
                else if (type != 2) continue;
                _pairLookups.Add(sub);
            }
        }
    }

    /// <summary>How much closer (negative) or further apart two shapes next to each other sit, in font units.</summary>
    public float Kern(int left, int right)
    {
        if (left == 0 || right == 0) return 0;
        lock (_kern)
        {
            if (_kern.TryGetValue((left, right), out var known)) return known;
            return _kern[(left, right)] = FindPair(left, right);
        }
    }

    float FindPair(int left, int right)
    {
        foreach (var sub in _pairLookups)
        {
            var covered = Covered(sub + U16(sub + 2), left);
            if (covered < 0) continue;
            var (format1, format2) = (U16(sub + 4), U16(sub + 6));
            var (size1, size2) = (BitOperations.PopCount((uint)format1) * 2, BitOperations.PopCount((uint)format2) * 2);
            var advanceAt = BitOperations.PopCount((uint)format1 & 3) * 2; // after any placement
            if (U16(sub) == 1)
            {
                var set = sub + U16(sub + 10 + covered * 2);
                var record = 2 + size1 + size2;
                int low = 0, high = U16(set) - 1;
                while (low <= high)
                {
                    var middle = (low + high) / 2;
                    var at = set + 2 + middle * record;
                    var second = U16(at);
                    if (second == right) return (format1 & 4) != 0 ? I16(at + 2 + advanceAt) : 0;
                    if (second < right) low = middle + 1; else high = middle - 1;
                }
            }
            else if (U16(sub) == 2)
            {
                var (class1, class2) = (ClassOf(sub + U16(sub + 8), left), ClassOf(sub + U16(sub + 10), right));
                var (count1, count2) = (U16(sub + 12), U16(sub + 14));
                if (class1 >= count1 || class2 >= count2) continue;
                return (format1 & 4) != 0 ? I16(sub + 16 + (class1 * count2 + class2) * (size1 + size2) + advanceAt) : 0;
            }
        }
        if (_pairLookups.Count > 0 || Table("kern") is not { } kern || U16(kern) != 0) return 0;
        // The older table: one sorted list of pairs.
        var table = kern + 4;
        if ((U16(table + 4) & 0xFF01) != 1) return 0;
        var key = (long)left << 16 | (long)right;
        int from = 0, to = U16(table + 6) - 1;
        while (from <= to)
        {
            var middle = (from + to) / 2;
            var at = table + 14 + middle * 6;
            var pair = (long)U16(at) << 16 | (long)U16(at + 2);
            if (pair == key) return I16(at + 4);
            if (pair < key) from = middle + 1; else to = middle - 1;
        }
        return 0;
    }

    int Covered(int coverage, int glyph)
    {
        var ranges = U16(coverage) == 2;
        int low = 0, high = U16(coverage + 2) - 1;
        while (low <= high)
        {
            var middle = (low + high) / 2;
            var at = coverage + 4 + middle * (ranges ? 6 : 2);
            var (from, to) = (U16(at), ranges ? U16(at + 2) : U16(at));
            if (glyph < from) high = middle - 1;
            else if (glyph > to) low = middle + 1;
            else return ranges ? U16(at + 4) + glyph - from : middle;
        }
        return -1;
    }

    int ClassOf(int table, int glyph)
    {
        if (U16(table) == 1)
        {
            var index = glyph - U16(table + 2);
            return index >= 0 && index < U16(table + 4) ? U16(table + 6 + index * 2) : 0;
        }
        int low = 0, high = U16(table + 2) - 1;
        while (low <= high)
        {
            var middle = (low + high) / 2;
            var at = table + 4 + middle * 6;
            if (glyph < U16(at)) high = middle - 1;
            else if (glyph > U16(at + 2)) low = middle + 1;
            else return U16(at + 4);
        }
        return 0;
    }

    // ---------------------------------------------------------------- shapes

    /// <summary>A shape's closed outlines as points (curves already cut into short lines, fine enough for letters several hundred pixels tall).</summary>
    public IReadOnlyList<Vector2[]> Outline(int glyph)
    {
        lock (_outlines)
        {
            if (_outlines.TryGetValue(glyph, out var known)) return known;
            var pen = new Pen(UnitsPerEm);
            try
            {
                if (_cff is not null) _cff.Draw(glyph, pen);
                else Draw(glyph, pen, Matrix3x2.Identity, 0);
            }
            catch (Exception e) when (e is IndexOutOfRangeException or ArgumentOutOfRangeException or InvalidDataException) { pen = new Pen(UnitsPerEm); } // a damaged letter is left blank
            return _outlines[glyph] = pen.Finish();
        }
    }

    void Draw(int glyph, Pen pen, Matrix3x2 place, int depth)
    {
        if (glyph < 0 || glyph >= _glyphCount || depth > 6) return;
        var (loca, glyf) = (_tables["loca"].Offset, _tables["glyf"].Offset);
        var (from, to) = _longLoca ? (U32(loca + glyph * 4), U32(loca + glyph * 4 + 4)) : (U16(loca + glyph * 2) * 2, U16(loca + glyph * 2 + 2) * 2);
        if (to <= from) return; // nothing to draw (a space)
        var at = glyf + from;
        var contours = I16(at);
        at += 10;
        if (contours < 0) { DrawParts(at, pen, place, depth); return; }
        var ends = new int[contours];
        for (var i = 0; i < contours; i++) ends[i] = U16(at + i * 2);
        var count = contours == 0 ? 0 : ends[^1] + 1;
        at += contours * 2;
        at += 2 + U16(at); // the hinting program
        var flags = new byte[count];
        for (var i = 0; i < count;)
        {
            var flag = (byte)U8(at++);
            var repeat = (flag & 8) != 0 ? U8(at++) : 0;
            for (var r = 0; r <= repeat && i < count; r++) flags[i++] = flag;
        }
        var points = new Vector2[count];
        for (var axis = 0; axis < 2; axis++)
        {
            var (small, same) = axis == 0 ? (2, 16) : (4, 32);
            var value = 0;
            for (var i = 0; i < count; i++)
            {
                if ((flags[i] & small) != 0) value += (flags[i] & same) != 0 ? U8(at++) : -U8(at++);
                else if ((flags[i] & same) == 0) { value += I16(at); at += 2; }
                if (axis == 0) points[i].X = value; else points[i].Y = value;
            }
        }
        for (var i = 0; i < count; i++) points[i] = Vector2.Transform(points[i], place);
        var start = 0;
        foreach (var end in ends)
        {
            Contour(points.AsSpan(start, end - start + 1), flags.AsSpan(start, end - start + 1), pen);
            start = end + 1;
        }
    }

    /// <summary>One TrueType outline: points on the curve, and between them control points (two in a row have a point on the curve halfway).</summary>
    static void Contour(ReadOnlySpan<Vector2> points, ReadOnlySpan<byte> flags, Pen pen)
    {
        var n = points.Length;
        if (n < 2) return;
        var first = 0;
        while (first < n && (flags[first] & 1) == 0) first++;
        Vector2 start;
        if (first == n) { first = 0; start = (points[n - 1] + points[0]) / 2; first = -1; }
        else start = points[first];
        pen.MoveTo(start);
        Vector2? control = null;
        for (var k = 1; k <= n; k++)
        {
            var i = (first + k) % n;
            var p = points[i];
            if (first >= 0 && k == n) break; // back at the start
            if ((flags[i] & 1) != 0)
            {
                if (control is { } c) pen.QuadTo(c, p); else pen.LineTo(p);
                control = null;
            }
            else
            {
                if (control is { } c) pen.QuadTo(c, (c + p) / 2);
                control = p;
            }
        }
        if (control is { } last) pen.QuadTo(last, start);
    }

    /// <summary>A letter made of others (é: an e and an accent), each moved and perhaps scaled.</summary>
    void DrawParts(int at, Pen pen, Matrix3x2 place, int depth)
    {
        int flags;
        do
        {
            flags = U16(at);
            var glyph = U16(at + 2);
            at += 4;
            var move = Vector2.Zero;
            if ((flags & 1) != 0) { if ((flags & 2) != 0) move = new(I16(at), I16(at + 2)); at += 4; }
            else { if ((flags & 2) != 0) move = new((sbyte)U8(at), (sbyte)U8(at + 1)); at += 2; }
            var m = Matrix3x2.Identity;
            float F() { var v = I16(at) / 16384f; at += 2; return v; }
            if ((flags & 8) != 0) m.M11 = m.M22 = F();
            else if ((flags & 0x40) != 0) { m.M11 = F(); m.M22 = F(); }
            else if ((flags & 0x80) != 0) { m.M11 = F(); m.M12 = F(); m.M21 = F(); m.M22 = F(); }
            m.Translation = move;
            Draw(glyph, pen, m * place, depth + 1);
        }
        while ((flags & 0x20) != 0);
    }

    /// <summary>Collects outlines, cutting curves into lines within a thousandth of the letter's size.</summary>
    internal sealed class Pen(float unitsPerEm)
    {
        readonly float _tolerance = unitsPerEm / 1500f;
        readonly List<Vector2[]> _done = [];
        List<Vector2> _points = [];
        public Vector2 At { get; private set; }

        public void MoveTo(Vector2 p) { Close(); _points.Add(At = p); }
        public void LineTo(Vector2 p) { if (p != At) _points.Add(p); At = p; }

        public void QuadTo(Vector2 c, Vector2 p)
        {
            var from = At;
            var n = Steps((from - 2 * c + p).Length() * 0.25f);
            for (var i = 1; i < n; i++)
            {
                var t = i / (float)n;
                _points.Add((1 - t) * (1 - t) * from + 2 * t * (1 - t) * c + t * t * p);
            }
            LineTo(p);
        }

        public void CubicTo(Vector2 a, Vector2 b, Vector2 p)
        {
            var from = At;
            var n = Steps(MathF.Max((from - 2 * a + b).Length(), (a - 2 * b + p).Length()) * 0.75f);
            for (var i = 1; i < n; i++)
            {
                var (t, u) = (i / (float)n, 1 - i / (float)n);
                _points.Add(u * u * u * from + 3 * u * u * t * a + 3 * u * t * t * b + t * t * t * p);
            }
            LineTo(p);
        }

        int Steps(float bend) => Math.Clamp((int)MathF.Ceiling(MathF.Sqrt(bend / _tolerance)), 1, 32);

        void Close()
        {
            if (_points.Count > 2) _done.Add([.. _points]);
            _points = [];
        }

        public List<Vector2[]> Finish() { Close(); return _done; }
    }
}
