using System.Numerics;

namespace Geewiz;

/// <summary>The built-in <see cref="DecalPicture"/>s, drawn once when first used, with bumps for those that have some.</summary>
public static class DecalPictures
{
    const int Size = 256;
    static readonly Dictionary<DecalPicture, (Texture Picture, Texture? Normals)> Made = [];

    public static (Texture Picture, Texture? Normals) Of(DecalPicture picture)
    {
        lock (Made)
        {
            if (Made.TryGetValue(picture, out var made)) return made;
            return Made[picture] = Draw(picture);
        }
    }

    static (Texture, Texture?) Draw(DecalPicture picture)
    {
        var pixels = new byte[Size * Size * 4];
        var heights = picture is DecalPicture.BulletHole or DecalPicture.Cracks ? new float[Size * Size] : null;
        var cracks = picture == DecalPicture.Cracks ? Cracks() : [];
        for (var y = 0; y < Size; y++)
            for (var x = 0; x < Size; x++)
            {
                var p = new Vector2((x + 0.5f) / Size * 2 - 1, (y + 0.5f) / Size * 2 - 1);
                var (grey, alpha, height) = At(picture, p, cracks);
                var i = y * Size + x;
                if (heights is not null) heights[i] = height;
                pixels[i * 4] = pixels[i * 4 + 1] = pixels[i * 4 + 2] = (byte)(Math.Clamp(grey, 0, 1) * 255 + 0.5f);
                pixels[i * 4 + 3] = (byte)(Math.Clamp(alpha, 0, 1) * 255 + 0.5f);
            }
        return (new Texture($"Decal {picture}", Size, Size, pixels), heights is null ? null : Normals($"Decal {picture} normals", heights));
    }

    static float Step(float from, float to, float x)
    {
        var t = Math.Clamp((x - from) / (to - from), 0, 1);
        return t * t * (3 - 2 * t);
    }

    static float Hash(int x, int y)
    {
        var h = unchecked((uint)(x * 374761393 + y * 668265263));
        h = unchecked((h ^ h >> 13) * 1274126177);
        return ((h ^ h >> 16) & 0xFFFFFF) / (float)0xFFFFFF;
    }

    static float Noise(Vector2 p)
    {
        var (ix, iy) = ((int)MathF.Floor(p.X), (int)MathF.Floor(p.Y));
        var (fx, fy) = (p.X - ix, p.Y - iy);
        (fx, fy) = (fx * fx * (3 - 2 * fx), fy * fy * (3 - 2 * fy));
        return float.Lerp(float.Lerp(Hash(ix, iy), Hash(ix + 1, iy), fx), float.Lerp(Hash(ix, iy + 1), Hash(ix + 1, iy + 1), fx), fy);
    }

    static float Rough(Vector2 p) => Noise(p) * 0.55f + Noise(p * 2.1f + new Vector2(7.3f, 1.9f)) * 0.3f + Noise(p * 4.3f + new Vector2(3.1f, 9.7f)) * 0.15f;

    static (float Grey, float Alpha, float Height) At(DecalPicture picture, Vector2 p, List<(Vector2 A, Vector2 B, float Width)> cracks)
    {
        var r = p.Length();
        var way = r > 1e-5f ? p / r : Vector2.UnitX;
        switch (picture)
        {
            case DecalPicture.Round: return (1, 1 - Step(0.9f, 0.985f, r), 0);
            case DecalPicture.Ring: return (1, Step(0.78f, 0.81f, r) * (1 - Step(0.94f, 0.97f, r)), 0);
            case DecalPicture.BulletHole:
            {
                var ragged = r * (1 + (Noise(way * 3.5f + new Vector2(20)) - 0.5f) * 0.7f + (Noise(way * 11 + new Vector2(40)) - 0.5f) * 0.25f);
                var hole = 1 - Step(0.2f, 0.28f, ragged);
                var chipped = 1 - Step(0.52f, 0.62f, ragged);
                var dust = MathF.Pow(1 - Step(0.3f, 0.95f, r), 2) * 0.45f;
                var grey = float.Lerp(0.42f + 0.25f * Rough(p * 14), 0.025f, hole);
                var alpha = MathF.Max(chipped * 0.95f, dust);
                return (chipped > 0.02f ? grey : 0.22f, alpha, -0.05f * chipped * (0.7f + 0.6f * Rough(p * 10)) - 0.16f * hole + 0.02f * Step(0.5f, 0.6f, ragged) * (1 - Step(0.62f, 0.78f, ragged)));
            }
            case DecalPicture.Scorch:
            {
                var streaks = Noise(way * 9 + new Vector2(30)) * 0.6f + Noise(way * 23 + new Vector2(60)) * 0.4f;
                var reach = 0.45f + 0.5f * streaks;
                var soot = 1 - Step(0.1f, 1, r / reach);
                return (0.015f + 0.06f * Rough(p * 9) + 0.10f * Step(0, 0.25f, 0.25f - r), soot * (0.78f + 0.35f * Rough(p * 12)) * (1 - Step(0.88f, 1, r)), 0);
            }
            case DecalPicture.Splat:
            {
                var edge = 0.36f + 0.34f * MathF.Pow(Noise(way * 4.2f + new Vector2(11)), 2) + 0.24f * MathF.Pow(Noise(way * 9 + new Vector2(5)), 3);
                var body = 1 - Step(edge - 0.015f, edge + 0.015f, r);
                for (var i = 0; i < 22; i++)
                {
                    var angle = Hash(i, 3) * MathF.Tau;
                    var far = 0.5f + 0.42f * Hash(i, 4);
                    var at = new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * far;
                    var size = 0.012f + 0.05f * MathF.Pow(Hash(i, 5), 2);
                    // Drops are drawn out along the way they flew.
                    var d = p - at;
                    var out_ = Vector2.Normalize(at);
                    var along = Vector2.Dot(d, out_) / 1.7f;
                    var across = d.X * out_.Y - d.Y * out_.X;
                    body = MathF.Max(body, 1 - Step(size - 0.01f, size + 0.01f, MathF.Sqrt(along * along + across * across)));
                }
                return (0.86f + 0.14f * Rough(p * 5), body, 0);
            }
            case DecalPicture.Puddle:
            {
                var edge = r + (Rough(p * 2.2f + new Vector2(13)) - 0.5f) * 0.75f;
                return (1, (1 - Step(0.6f, 0.64f, edge)) * (1 - Step(0.9f, 1, r)), 0);
            }
            case DecalPicture.Cracks:
            {
                var deep = 0f;
                foreach (var (a, b, width) in cracks)
                {
                    var ab = b - a;
                    var t = Math.Clamp(Vector2.Dot(p - a, ab) / ab.LengthSquared(), 0, 1);
                    var d = Vector2.Distance(p, a + ab * t);
                    deep = MathF.Max(deep, 1 - Step(width * 0.35f, width, d));
                }
                return (0.05f + 0.1f * Rough(p * 12), deep * 0.92f, -0.05f * deep);
            }
            default: return (1, 1, 0);
        }
    }

    /// <summary>Cracks: a few that wander out from the middle, forking and thinning.</summary>
    static List<(Vector2, Vector2, float)> Cracks()
    {
        var random = new RandomStream(41);
        var lines = new List<(Vector2, Vector2, float)>();
        void Run(Vector2 at, float angle, float width, int depth)
        {
            for (var i = 0; i < 9 && width > 0.004f; i++)
            {
                angle += random.Range(-0.5f, 0.5f);
                var to = at + new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * random.Range(0.06f, 0.14f);
                if (to.Length() > 0.94f) return;
                lines.Add((at, to, width));
                if (depth < 2 && random.Chance(0.3f)) Run(to, angle + random.Sign() * random.Range(0.5f, 1.1f), width * 0.65f, depth + 1);
                (at, width) = (to, width * 0.87f);
            }
        }
        for (var i = 0; i < 7; i++) Run(Vector2.Zero, i * MathF.Tau / 7 + random.Range(-0.3f, 0.3f), random.Range(0.022f, 0.034f), 0);
        return lines;
    }

    /// <summary>A normal map (green up) of a height field whose picture is 2 across.</summary>
    static Texture Normals(string name, float[] heights)
    {
        var pixels = new byte[Size * Size * 4];
        float H(int x, int y) => heights[Math.Clamp(y, 0, Size - 1) * Size + Math.Clamp(x, 0, Size - 1)];
        for (var y = 0; y < Size; y++)
            for (var x = 0; x < Size; x++)
            {
                const float span = 4f / Size;
                var n = Vector3.Normalize(new Vector3((H(x - 1, y) - H(x + 1, y)) / span, (H(x, y + 1) - H(x, y - 1)) / span, 1));
                var i = (y * Size + x) * 4;
                pixels[i] = (byte)((n.X * 0.5f + 0.5f) * 255 + 0.5f);
                pixels[i + 1] = (byte)((n.Y * 0.5f + 0.5f) * 255 + 0.5f);
                pixels[i + 2] = (byte)((n.Z * 0.5f + 0.5f) * 255 + 0.5f);
                pixels[i + 3] = 255;
            }
        return new Texture(name, Size, Size, pixels);
    }
}

/// <summary>
/// Every decal picture in use, side by side in one texture, so a pixel can read any of them. Each has a 512-pixel square with an 8-pixel border repeating its edge (so blurred, far-off reads
/// don't pick up a neighbour). Colours are stored already multiplied by their opacity, so edges don't darken as they blur. It grows from 4 squares to 64; after that the longest
/// unused make way.
/// </summary>
public sealed class DecalSheet
{
    public const int Cell = 512, Border = 8, Inner = Cell - Border * 2, MostAcross = 8;

    readonly record struct Key(object Source, bool Normals);
    sealed class Slot { public required Key Key; public int Index, Version; public long Used; }

    readonly Dictionary<Key, Slot> _slots = [];
    int _across = 2;
    long _clock;

    /// <summary>The sheet as it stands. A new object when it grows; otherwise changed in place.</summary>
    public Texture Picture { get; private set; } = new("Decals", Cell * 2, Cell * 2, new byte[Cell * Cell * 4 * 4]);

    /// <summary>Starts a view's worth of <see cref="Place"/> calls: what they ask for won't be thrown out by one another.</summary>
    public void Begin() => _clock++;

    /// <summary>Where a picture is, putting it in if need be: its corner and size as shares of the sheet, or null when 64 others are in use.</summary>
    public Vector4? Place(Texture picture, bool normals)
    {
        if (picture.Pixels.Length == 0) return null;
        var key = new Key(picture, normals);
        if (!_slots.TryGetValue(key, out var slot))
        {
            if (_slots.Count == _across * _across && _across < MostAcross) Grow();
            int index;
            if (_slots.Count < _across * _across) index = Enumerable.Range(0, _across * _across).Except(_slots.Values.Select(s => s.Index)).First();
            else
            {
                var oldest = _slots.Values.MinBy(s => s.Used)!;
                if (oldest.Used == _clock) return null;
                _slots.Remove(oldest.Key);
                index = oldest.Index;
            }
            _slots[key] = slot = new Slot { Key = key, Index = index, Version = picture.Version };
            Paint(slot);
            Picture.Touch();
        }
        else if (slot.Version != picture.Version)
        {
            slot.Version = picture.Version;
            Paint(slot);
            Picture.Touch();
        }
        slot.Used = _clock;
        var side = (float)(Cell * _across);
        return new((slot.Index % _across * Cell + Border) / side, (slot.Index / _across * Cell + Border) / side, Inner / side, Inner / side);
    }

    void Grow()
    {
        _across *= 2;
        Picture = new Texture("Decals", Cell * _across, Cell * _across, new byte[Cell * Cell * _across * _across * 4]);
        foreach (var slot in _slots.Values) Paint(slot);
    }

    void Paint(Slot slot)
    {
        var source = (Texture)slot.Key.Source;
        var to = Picture.Pixels;
        var stride = Cell * _across;
        var (left, top) = (slot.Index % _across * Cell, slot.Index / _across * Cell);
        var (w, h) = (source.Width, source.Height);
        var pixels = source.Pixels;
        Parallel.For(0, Cell, row =>
        {
            // Each pixel of the square is the average of what it covers in the picture (or, enlarging, blended between its nearest).
            static (int From, int To, float Between) Span(int at, int count)
            {
                var place = Math.Clamp(at - Border, 0, Inner - 1);
                if (count <= Inner)
                {
                    var c = Math.Clamp((place + 0.5f) * count / Inner - 0.5f, 0, count - 1);
                    return ((int)c, Math.Min((int)c + 1, count - 1), c - (int)c);
                }
                var from = (int)((long)place * count / Inner);
                return (from, Math.Max((int)((long)(place + 1) * count / Inner) - 1, from), -1);
            }
            var (y0, y1, fy) = Span(row, h);
            for (var column = 0; column < Cell; column++)
            {
                var (x0, x1, fx) = Span(column, w);
                Vector4 sum = default;
                float weight = 0;
                for (var y = y0; y <= y1; y++)
                {
                    var wy = fy < 0 ? 1 : y0 == y1 ? 1 : y == y0 ? 1 - fy : fy;
                    for (var x = x0; x <= x1; x++)
                    {
                        var share = wy * (fx < 0 ? 1 : x0 == x1 ? 1 : x == x0 ? 1 - fx : fx);
                        var i = (y * w + x) * 4;
                        var a = slot.Key.Normals ? 1 : pixels[i + 3] / 255f;
                        sum += new Vector4(pixels[i] * a, pixels[i + 1] * a, pixels[i + 2] * a, a * 255) * share;
                        weight += share;
                    }
                }
                sum /= MathF.Max(weight, 1e-6f);
                var o = ((top + row) * stride + left + column) * 4;
                to[o] = (byte)(sum.X + 0.5f);
                to[o + 1] = (byte)(sum.Y + 0.5f);
                to[o + 2] = (byte)(sum.Z + 0.5f);
                to[o + 3] = (byte)(sum.W + 0.5f);
            }
        });
    }
}
