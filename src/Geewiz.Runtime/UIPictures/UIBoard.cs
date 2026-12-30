using System.Numerics;
using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>
/// A part of the screen that paints itself and has places in it to click: a deck builder, a map, a list. The mouse, a finger, arrow keys and a gamepad all work it. The ones that come
/// with Geewiz are made with it; it isn't added to objects itself.
/// </summary>
public abstract class UIBoard : UIElement
{
    public Vector4 BackColor { get; set; } = new(.07f, .08f, .11f, .96f);
    public Vector4 TextColor { get; set; } = Vector4.One;
    public Vector4 AccentColor { get; set; } = new(1, .78f, .36f, 1);
    public float CornerRadius { get; set; } = 14;
    [Min(4)] public float FontSize { get; set; } = 22;

    internal sealed record Spot(string Id, Vector2 Min, Vector2 Max, Action? Go, Action? Other, Action<Vector2>? About);

    List<Spot> _spots = [], _making = [];
    string? _over, _held, _focus;
    readonly Dictionary<string, (float At, float Most, Vector2 Min, Vector2 Max)> _areas = [];

    internal IReadOnlyList<Spot> Spots => _spots;
    internal override bool Interactive => true;

    internal abstract void Paint(BoardBrush brush);

    internal void Draw(IUIPainter painter, float scale, Vector2 min, Vector2 max)
    {
        _making = [];
        if (UINavigation.Focused != this) _focus = null;
        else if (_focus is null || _spots.All(s => s.Id != _focus)) _focus = _spots.FirstOrDefault()?.Id;
        var brush = new BoardBrush(this, painter, scale, min, max);
        Paint(brush);
        _spots = _making;
        // What is pointed at has something to say: over the rest.
        if (_spots.Find(s => s.Id == (_focus ?? _over)) is { About: { } about } spot) about(new(spot.Max.X, spot.Min.Y));
    }

    internal bool IsOver(string id) => _focus is not null ? _focus == id : _over == id;
    internal bool IsHeld(string id) => _held == id && _over == id;
    internal void Add(Spot spot) => _making.Add(spot);

    internal float Area(string id, Vector2 min, Vector2 max, float height)
    {
        var most = MathF.Max(0, height - (max.Y - min.Y));
        var at = Math.Clamp(_areas.TryGetValue(id, out var had) ? had.At : 0, 0, most);
        _areas[id] = (at, most, min, max);
        return at;
    }

    /// <summary>Puts a part that scrolls at a place, the next time it is painted.</summary>
    protected void ScrollTo(string id, float at) => _areas[id] = (_areas.TryGetValue(id, out var had) ? had : default) with { At = MathF.Max(0, at) };

    static bool In(Vector2 p, Vector2 min, Vector2 max) => p.X >= min.X && p.Y >= min.Y && p.X < max.X && p.Y < max.Y;

    internal static void Pointer(IEnumerable<UIElement> elements, UIElement? hit, Vector2? pointer, bool down, bool wasDown, float scroll)
    {
        foreach (var board in elements.OfType<UIBoard>())
        {
            board._over = board == hit && pointer is { } p ? board._spots.LastOrDefault(s => In(p, s.Min, s.Max))?.Id : null;
            if (down && !wasDown) board._held = board._over;
            if (board != hit || pointer is not { } at) continue;
            if (scroll != 0)
                foreach (var (id, area) in board._areas)
                    if (In(at, area.Min, area.Max)) { board._areas[id] = area with { At = Math.Clamp(area.At - scroll * 90 * board.ScreenScale, 0, area.Most) }; break; }
            if (Input.MousePressed(1) && board._over is { } over) board._spots.Find(s => s.Id == over)?.Other?.Invoke();
        }
    }

    /// <summary>A click let go, or A on a gamepad.</summary>
    internal void Press()
    {
        var id = UINavigation.Focused == this ? _focus : _held == _over ? _over : null;
        if (id is not null) _spots.Find(s => s.Id == id)?.Go?.Invoke();
    }

    /// <summary>X on a gamepad does what the right mouse button does.</summary>
    internal void PressOther() { if (_focus is { } id) _spots.Find(s => s.Id == id)?.Other?.Invoke(); }

    /// <summary>Clicks a place by its name, as a player would.</summary>
    internal bool Click(string id, bool other = false)
    {
        if (_spots.Find(s => s.Id == id) is not { } spot) return false;
        (other ? spot.Other : spot.Go)?.Invoke();
        return true;
    }

    /// <summary>One step with the arrow keys or a gamepad. False at the edge.</summary>
    internal bool Step(int direction)
    {
        if (_spots.Count == 0) return false;
        if (_spots.Find(s => s.Id == _focus) is not { } from) { _focus = _spots[0].Id; return true; }
        var way = direction switch { 1 => new Vector2(0, -1), 2 => new Vector2(0, 1), 3 => new Vector2(-1, 0), _ => new Vector2(1, 0) };
        var origin = (from.Min + from.Max) / 2;
        var (best, least) = ((Spot?)null, float.MaxValue);
        foreach (var spot in _spots)
        {
            var off = (spot.Min + spot.Max) / 2 - origin;
            var along = Vector2.Dot(off, way);
            if (spot == from || along <= 1) continue;
            var score = along + 2 * MathF.Abs(off.X * way.Y - off.Y * way.X);
            if (score < least) (best, least) = (spot, score);
        }
        if (best is null) return false;
        _focus = best.Id;
        // Brought into view, if it is in a list that scrolls.
        foreach (var (id, area) in _areas)
            if (area.Most > 0 && origin.X >= area.Min.X && best.Min.X >= area.Min.X && best.Max.X <= area.Max.X)
                _areas[id] = area with { At = Math.Clamp(best.Min.Y < area.Min.Y ? area.At + best.Min.Y - area.Min.Y - 8 : best.Max.Y > area.Max.Y ? area.At + best.Max.Y - area.Max.Y + 8 : area.At, 0, area.Most) };
        return true;
    }

    protected void Tell(string method, object? about = null) { if (Entity is { } e) ScriptRunner.Send(e, method, about); }
}

/// <summary>Small pictures drawn in one colour, for moves, stops on a map, and anything without a picture of its own.</summary>
public enum BoardIcon { None, Sword, Swords, Shield, Heart, Up, Down, Skull, Crown, Flame, Coin, Chest, Question, Star, Drop, Bolt, Lock, Tick }

/// <summary>What a <see cref="UIBoard"/> paints with. Sizes given to it are in the canvas's own units; places are screen pixels.</summary>
internal sealed class BoardBrush(UIBoard board, IUIPainter painter, float scale, Vector2 min, Vector2 max)
{
    public IUIPainter Painter => painter;
    public float Scale => scale;
    public Vector2 Min => min;
    public Vector2 Max => max;
    TextLook Look => new() { Font = board.CanvasFont };

    public void Box(Vector2 a, Vector2 b, Vector4 color, float round = 8) => painter.Rect(a, b, color, round * scale);
    public void Frame(Vector2 a, Vector2 b, Vector4 color, float round = 8, float thick = 2) => painter.RectOutline(a, b, color, round * scale, MathF.Max(1, thick * scale));

    public void Write(string text, Vector2 a, Vector2 b, float size, Vector4 color, TextAlign align = TextAlign.Left, VerticalAlign vertical = VerticalAlign.Middle, bool bold = false, bool wrap = false, bool outlined = false)
    {
        var look = Look with { Bold = bold, Outline = outlined ? 2 * scale : 0, OutlineColor = new(0, 0, 0, .85f * color.W) };
        if (!wrap && !text.Contains('<')) text = UISystem.Fit(painter, text, size * scale, b.X - a.X + 1, look);
        UISystem.DrawText(painter, text, size * scale, color, a, b, align, vertical, wrap, scale, look);
    }

    public float WidthOf(string text, float size) => painter.Measure(text, size * scale, Look).X;
    public float HeightOf(string text, float size, float width) => text.Length == 0 ? 0 : UISystem.Lines(painter, Plain(text), size * scale, width, Look).Count * size * scale * 1.2f;
    static string Plain(string text) => text.Contains('<') ? System.Text.RegularExpressions.Regex.Replace(text, "<[^>]*>", "") : text;

    /// <summary>A picture by its file or its name, fitted in a box without being stretched. False when there is none.</summary>
    public bool Picture(string? name, Vector2 a, Vector2 b, Vector4? tint = null)
    {
        if (string.IsNullOrWhiteSpace(name) || Textures.Load(name) is not { } picture) return false;
        var fit = MathF.Min((b.X - a.X) / picture.Width, (b.Y - a.Y) / picture.Height);
        var half = new Vector2(picture.Width, picture.Height) * fit / 2;
        var middle = (a + b) / 2;
        var shape = new UIShape();
        shape.Quad(middle - half, middle + half, Vector2.Zero, Vector2.One, tint ?? Vector4.One);
        painter.Shape(new UISource(picture, null, null, default), shape.Triangles);
        return true;
    }

    public void Fill(ReadOnlySpan<Vector2> points, Vector4 color) => painter.Shape(default, UIShape.Convex(points, color, 1.2f).Triangles);

    public void Line(Vector2 a, Vector2 b, float thick, Vector4 color)
    {
        if (Vector2.DistanceSquared(a, b) < .01f) return;
        var side = Vector2.Normalize(new(a.Y - b.Y, b.X - a.X)) * thick * scale / 2;
        Fill([a + side, b + side, b - side, a - side], color);
    }

    /// <summary>A place to click. Says whether it is pointed at.</summary>
    public bool Spot(string id, Vector2 a, Vector2 b, Action? go, Action? other = null, Action<Vector2>? about = null)
    {
        if (_clip is { } c) { if (b.Y <= c.Min.Y || a.Y >= c.Max.Y) return board.IsOver(id) && Out(id, a, b, go, other); (a, b) = (Vector2.Max(a, c.Min), Vector2.Min(b, c.Max)); }
        board.Add(new(id, a, b, go, other, about));
        return board.IsOver(id);
    }

    // Scrolled out of sight: a gamepad can still go to it, and the mouse can't reach it there.
    bool Out(string id, Vector2 a, Vector2 b, Action? go, Action? other) { board.Add(new(id, a, b, go, other, null)); return true; }

    public bool Button(string id, string text, Vector2 a, Vector2 b, Action go, bool on = false, bool enabled = true, float size = 0)
    {
        var over = Spot(id, a, b, enabled ? go : null);
        var color = on ? board.AccentColor : new Vector4(.24f, .28f, .37f, 1);
        if (over && enabled) color = Vector4.Lerp(color, Vector4.One, board.IsHeld(id) ? .05f : .16f);
        Box(a, b, color with { W = enabled ? 1 : .35f }, 8);
        Write(text, a, b, size > 0 ? size : board.FontSize * .9f, on ? new(.1f, .08f, .05f, 1) : board.TextColor with { W = enabled ? 1 : .45f }, TextAlign.Center, bold: on);
        return over;
    }

    (Vector2 Min, Vector2 Max)? _clip;

    /// <summary>A part that scrolls when what is in it is taller: paints it, given how far down it is.</summary>
    public void Scrolled(string id, Vector2 a, Vector2 b, float height, Action<float> paint)
    {
        var at = board.Area(id, a, b, height);
        painter.PushClip(a, b);
        _clip = (a, b);
        try { paint(at); }
        finally { _clip = null; painter.PopClip(); }
        if (height <= b.Y - a.Y + 1) return;
        var (tall, wide) = (b.Y - a.Y, 5 * scale);
        var thumb = MathF.Max(24 * scale, tall * tall / height);
        var top = a.Y + (tall - thumb) * at / (height - tall);
        Box(new(b.X - wide, top), new(b.X, top + thumb), new(1, 1, 1, .3f), 3);
    }

    /// <summary>A small box of words beside something, kept on the screen.</summary>
    public void Note(string title, string text, Vector2 beside)
    {
        var (size, pad, width) = (board.FontSize * .85f, 12 * scale, 300 * scale);
        var (high, low) = (HeightOf(title, size * 1.15f, width), HeightOf(text, size, width));
        var tall = high + low + pad * 2;
        var screen = board.WholeScreen;
        var at = new Vector2(beside.X + 8 * scale, beside.Y);
        if (screen.X > 0) at = new(at.X + width + 2 * pad > screen.X ? MathF.Max(0, beside.X - width - 60 * scale - 2 * pad) : at.X, Math.Clamp(at.Y, 0, MathF.Max(0, screen.Y - tall)));
        Box(at, at + new Vector2(width + 2 * pad, tall), new(.03f, .04f, .06f, .96f), 8);
        Frame(at, at + new Vector2(width + 2 * pad, tall), new(1, 1, 1, .16f), 8, 1);
        Write(title, at + new Vector2(pad), at + new Vector2(pad + width, pad + high), size * 1.15f, board.AccentColor, vertical: VerticalAlign.Top, bold: true, wrap: true);
        Write(text, at + new Vector2(pad, pad + high), at + new Vector2(pad + width, tall - pad), size, board.TextColor with { W = .9f }, vertical: VerticalAlign.Top, wrap: true);
    }

    /// <summary>One of the small pictures, <paramref name="size"/> screen pixels across.</summary>
    public void Icon(BoardIcon icon, Vector2 middle, float size, Vector4 color)
    {
        var dark = new Vector4(color.X * .45f, color.Y * .45f, color.Z * .45f, color.W);
        Vector2 At(float x, float y) => middle + new Vector2(x, y) * size / 2;
        void Poly(Vector4 with, params ReadOnlySpan<(float X, float Y)> points)
        {
            Span<Vector2> at = stackalloc Vector2[points.Length];
            for (var i = 0; i < points.Length; i++) at[i] = At(points[i].X, points[i].Y);
            Fill(at, with);
        }
        void Round(float x, float y, float rx, float ry, Vector4 with)
        {
            Span<Vector2> at = stackalloc Vector2[20];
            for (var i = 0; i < 20; i++) at[i] = At(x + rx * MathF.Cos(i * MathF.Tau / 20), y + ry * MathF.Sin(i * MathF.Tau / 20));
            Fill(at, with);
        }
        void Blade(float way)
        {
            // A sword along a diagonal: its blade, guard and grip.
            Vector2 a = new(way * .8f, -.85f), b = new(way * -.35f, .3f), along = Vector2.Normalize(a - b), side = new(-along.Y, along.X);
            void Bar(Vector2 from, Vector2 to, float half, Vector4 with) { var (p, q, r, s) = (from + side * half, to + side * half, to - side * half, from - side * half); Poly(with, (p.X, p.Y), (q.X, q.Y), (r.X, r.Y), (s.X, s.Y)); }
            Bar(b, a - along * .25f, .17f, color);
            var (l, r2, tip) = (a - along * .26f + side * .17f, a - along * .26f - side * .17f, a + along * .08f);
            Poly(color, (l.X, l.Y), (tip.X, tip.Y), (r2.X, r2.Y));
            var g = b + along * .02f;
            Poly(dark, (g.X + side.X * .34f, g.Y + side.Y * .34f), (g.X + side.X * .34f + along.X * .13f, g.Y + side.Y * .34f + along.Y * .13f), (g.X - side.X * .34f + along.X * .13f, g.Y - side.Y * .34f + along.Y * .13f), (g.X - side.X * .34f, g.Y - side.Y * .34f));
            Bar(b - along * .45f, b, .11f, dark);
        }
        switch (icon)
        {
            case BoardIcon.Sword: Blade(1); break;
            case BoardIcon.Swords: Blade(-1); Blade(1); break;
            case BoardIcon.Shield: Poly(dark, (-.75f, -.7f), (0, -.92f), (.75f, -.7f), (.7f, .1f), (.4f, .62f), (0, .95f), (-.4f, .62f), (-.7f, .1f)); Poly(color, (-.56f, -.53f), (0, -.71f), (.56f, -.53f), (.52f, .06f), (.3f, .47f), (0, .73f), (-.3f, .47f), (-.52f, .06f)); break;
            case BoardIcon.Heart: Round(-.38f, -.28f, .45f, .45f, color); Round(.38f, -.28f, .45f, .45f, color); Poly(color, (-.79f, -.08f), (0, -.35f), (.79f, -.08f), (0, .85f)); break;
            case BoardIcon.Up: Poly(color, (0, -.85f), (.75f, 0), (-.75f, 0)); Poly(color, (-.28f, -.02f), (.28f, -.02f), (.28f, .8f), (-.28f, .8f)); break;
            case BoardIcon.Down: Poly(color, (0, .85f), (-.75f, 0), (.75f, 0)); Poly(color, (-.28f, -.8f), (.28f, -.8f), (.28f, .02f), (-.28f, .02f)); break;
            case BoardIcon.Skull:
                Round(0, -.2f, .72f, .66f, color);
                Poly(color, (-.4f, .3f), (.4f, .3f), (.34f, .82f), (-.34f, .82f));
                Round(-.3f, -.14f, .19f, .21f, new(.05f, .04f, .06f, color.W));
                Round(.3f, -.14f, .19f, .21f, new(.05f, .04f, .06f, color.W));
                Poly(new(.05f, .04f, .06f, color.W), (0, .1f), (.1f, .3f), (-.1f, .3f));
                break;
            case BoardIcon.Crown: Poly(color, (-.8f, -.5f), (-.35f, .1f), (-.55f, .55f), (-.65f, .55f)); Poly(color, (.8f, -.5f), (.65f, .55f), (.55f, .55f), (.35f, .1f)); Poly(color, (0, -.75f), (.45f, .55f), (-.45f, .55f)); Poly(color, (-.66f, .3f), (.66f, .3f), (.62f, .7f), (-.62f, .7f)); break;
            case BoardIcon.Flame: Poly(color, (.05f, -.95f), (.5f, -.2f), (.62f, .35f), (.35f, .82f), (-.35f, .82f), (-.62f, .35f), (-.45f, -.1f)); Poly(new(1, .92f, .6f, color.W), (0, -.1f), (.3f, .4f), (.16f, .76f), (-.16f, .76f), (-.3f, .4f)); break;
            case BoardIcon.Coin: Round(0, 0, .8f, .8f, dark); Round(0, 0, .64f, .64f, color); Poly(dark, (-.1f, -.36f), (.1f, -.36f), (.1f, .36f), (-.1f, .36f)); break;
            case BoardIcon.Chest: Poly(color, (-.8f, -.15f), (-.62f, -.6f), (.62f, -.6f), (.8f, -.15f)); Poly(dark, (-.8f, -.1f), (.8f, -.1f), (.8f, .65f), (-.8f, .65f)); Poly(color, (-.16f, -.22f), (.16f, -.22f), (.16f, .2f), (-.16f, .2f)); break;
            case BoardIcon.Star: for (var i = 0; i < 5; i++) { float a = i * MathF.Tau / 5 - MathF.PI / 2, d = MathF.Tau / 10; Poly(color, (0, 0), (.4f * MathF.Cos(a - d), .4f * MathF.Sin(a - d)), (.95f * MathF.Cos(a), .95f * MathF.Sin(a)), (.4f * MathF.Cos(a + d), .4f * MathF.Sin(a + d))); } break;
            case BoardIcon.Drop: Round(0, .25f, .55f, .55f, color); Poly(color, (0, -.9f), (.5f, .05f), (-.5f, .05f)); break;
            case BoardIcon.Bolt: Poly(color, (.25f, -.95f), (.1f, -.1f), (-.55f, .12f)); Poly(color, (-.25f, .95f), (-.1f, .1f), (.55f, -.12f)); break;
            case BoardIcon.Lock: Round(0, -.25f, .45f, .5f, dark); Round(0, -.25f, .26f, .32f, board.BackColor with { W = color.W }); Poly(color, (-.62f, -.12f), (.62f, -.12f), (.62f, .75f), (-.62f, .75f)); break;
            case BoardIcon.Tick: Line(At(-.65f, .05f), At(-.15f, .55f), size * .2f / scale, color); Line(At(-.2f, .55f), At(.7f, -.5f), size * .2f / scale, color); break;
            case BoardIcon.Question: Write("?", middle - new Vector2(size), middle + new Vector2(size), size * 1.05f / scale, color, TextAlign.Center, bold: true); break;
        }
    }
}
