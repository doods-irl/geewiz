using System.Globalization;
using System.Numerics;
using System.Text.Json.Serialization;

namespace Geewiz;

public enum TradeSide
{
    /// <summary>What the shop sells.</summary>
    Buy,
    /// <summary>What the player has that the shop wants.</summary>
    Sell,
    /// <summary>What a station makes; or, without one, what the player makes by hand.</summary>
    Make,
}

/// <summary>
/// A list of what a <see cref="Shop"/> sells or buys, or a <see cref="CraftStation"/> makes: a click (or A) on a line does it, with Shift five times. What the player can't afford is faint.
/// </summary>
public sealed class UITrade : UIElement
{
    public UITrade() => Size = new(620, 480);

    public TradeSide Side { get; set; } = TradeSide.Buy;

    /// <summary>The shop or station. None: the one the player used last.</summary>
    [JsonIgnore]
    public Entity? Of
    {
        get => OfId is { } id ? Entity?.Scene?.Find(id) : null;
        set => OfId = value?.Id;
    }

    [Hide, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public Guid? OfId { get; set; }

    [Min(20)] public float RowHeight { get; set; } = 64;
    public float Gap { get; set; } = 6;
    public float FontSize { get; set; } = 22;
    /// <summary>What it says when there is nothing in the list.</summary>
    public string WhenEmpty { get; set; } = "Nothing here";
    public Vector4 RowColor { get; set; } = new(.17f, .2f, .26f, .8f);
    public Vector4 HoverColor { get; set; } = new(.3f, .37f, .48f, .9f);
    public Vector4 SelectedColor { get; set; } = new(1, .85f, .45f, 1);
    public Vector4 TextColor { get; set; } = Vector4.One;
    public Vector4 MissingColor { get; set; } = new(1, .5f, .42f, 1);
    public float CornerRadius { get; set; } = 8;

    /// <summary>The line that is highlighted.</summary>
    [JsonIgnore, Hide] public int Selected { get; set; } = -1;

    [ThreadStatic] static Entity? _used;
    int _top;
    float _wheel;

    /// <summary>The shop or station the player used last.</summary>
    public static Entity? Last { get => _used is { Scene: not null } used ? used : null; set => _used = value; }

    internal static void Reset() => _used = null;

    /// <summary>The player walked up to a shop or a station and used it.</summary>
    internal static void Open(Entity entity, string menu)
    {
        Last = entity;
        foreach (var list in entity.Scene?.All().Select(e => e.Get<UITrade>()).OfType<UITrade>() ?? []) (list.Selected, list._top) = (-1, 0);
        if (menu.Trim().Length > 0) UIMenu.Show(entity.Scene, menu.Trim());
    }

    internal override bool Interactive => true;

    /// <summary>One line: what it is of, what it costs (and how much of that there is), what comes of it, and whether it can be done.</summary>
    internal sealed record Row(GameItem? Item, string Title, string Note, IReadOnlyList<(GameItem Item, int Count, int Has)> Cost, (GameItem Item, int Count)? Gain, bool Can, Func<int, bool> Do, float Progress = 0);

    internal List<Row> Rows()
    {
        var rows = new List<Row>();
        if (Entity?.Scene is not { } scene) return rows;
        var bag = Items.OfPlayer(scene);
        var with = Of ?? Last;
        if (Side == TradeSide.Make)
        {
            var station = with?.Get<CraftStation>();
            if (OfId is not null && station is null) return rows;
            foreach (var recipe in station?.Recipes() ?? Crafting.All.Where(r => r.Station.Trim().Length == 0 && Crafting.Knows(r)))
            {
                var makes = Recipe.Sum(recipe.Makes).ToList();
                if (makes.Count == 0) continue;
                var waiting = station?.Orders.Count(o => o == recipe) ?? 0;
                var first = station?.Orders.FirstOrDefault() == recipe;
                var note = first && station!.IsStuck ? "No room for it" : waiting > 1 ? $"{waiting} to make" : recipe.About;
                rows.Add(new(makes[0].Item, makes[0].Count > 1 ? $"{recipe.Called} ×{makes[0].Count}" : recipe.Called, note, [.. Recipe.Sum(recipe.Needs).Select(n => (n.Item, n.Count, bag?.Count(n.Item) ?? 0))], null,
                    bag is not null && Crafting.HasFor(bag, recipe) && (station is null || station.Orders.Count < Math.Max(1, station.Queue)),
                    times => bag is not null && Repeat(times, () => station?.Make(recipe, bag) ?? Crafting.Make(bag, recipe)), first ? station!.Progress : 0));
            }
            return rows;
        }
        if (with?.Get<Shop>() is not { } shop) return rows;
        var money = shop.Money is { } coin ? bag?.Count(coin) ?? 0 : 0;
        if (Side == TradeSide.Buy)
            foreach (var item in shop.Sells.Select(s => s?.Item).OfType<GameItem>().Distinct())
            {
                var (price, left) = (shop.Price(item), shop.Left(item));
                rows.Add(new(item, item.Title, left == 0 ? "Sold out" : left > 0 ? $"{left} left" : item.Kind, shop.Money is { } coins && price > 0 ? [(coins, price, money)] : [], null,
                    left != 0 && money >= price && bag?.Room(item) > 0, times => bag is not null && Repeat(times, () => shop.Buy(bag, item))));
            }
        else if (bag is not null)
            foreach (var item in bag.Shown.Where(s => !s.IsEmpty).Select(s => s.Item!).Distinct())
                if (shop.PaysFor(item) is > 0 and var pays && shop.Money is { } coins)
                    rows.Add(new(item, bag.Count(item) is > 1 and var many ? $"{item.Title} ×{many}" : item.Title, item.Kind, [], (coins, pays), true, times => Repeat(times, () => shop.Sell(bag, item))));
        return rows;
    }

    static bool Repeat(int times, Func<bool> once)
    {
        var any = false;
        for (var i = 0; i < times && once(); i++) any = true;
        return any;
    }

    (float Row, float Step, int Fit) Lines(float scale, float height)
    {
        var (row, step) = (MathF.Max(RowHeight, 20) * scale, (MathF.Max(RowHeight, 20) + MathF.Max(Gap, 0)) * scale);
        return (row, step, Math.Max(1, (int)((height + step - row) / step)));
    }

    /// <summary>The line at a place on the screen, or -1.</summary>
    internal int RowAt(Vector2 at)
    {
        if (!Contains(at)) return -1;
        var (row, step, fit) = Lines(ScreenScale, ScreenSize.Y);
        var n = (int)((at.Y - ScreenPosition.Y) / step);
        return n < 0 || n >= fit || at.Y - ScreenPosition.Y - n * step > row || _top + n >= Rows().Count ? -1 : _top + n;
    }

    internal static void Pointer(UIElement? hit, Vector2? pointer)
    {
        if (hit is not UITrade list || pointer is not { } at) return;
        list._wheel -= Input.Scroll;
        var by = (int)list._wheel;
        list._wheel -= by;
        var fit = Lines(list).Fit;
        list._top = Math.Clamp(list._top + by, 0, Math.Max(0, list.Rows().Count - fit));
        list.Selected = list.RowAt(at);

        static (float Row, float Step, int Fit) Lines(UITrade l) => l.Lines(l.ScreenScale, l.ScreenSize.Y);
    }

    /// <summary>Up or down a line with the arrow keys or a gamepad; false at the end, where the highlight goes on to the next control.</summary>
    internal bool Step(int direction)
    {
        var count = Rows().Count;
        if (direction is not (1 or 2) || count == 0) return false;
        var to = Selected < 0 ? 0 : Selected + (direction == 2 ? 1 : -1);
        if (to < 0 || to >= count) return false;
        Selected = to;
        var fit = Lines(ScreenScale, ScreenSize.Y).Fit;
        _top = Math.Clamp(_top, Math.Max(0, to - fit + 1), to);
        return true;
    }

    /// <summary>Does what the highlighted line says: buys it, sells it, makes it. False if it can't be done.</summary>
    public bool Go(int times = 1)
    {
        var rows = Rows();
        if (Selected < 0 && rows.Count > 0 && UINavigation.Focused == this) { Selected = 0; return false; }
        return Selected >= 0 && Selected < rows.Count && rows[Selected] is { Can: true } row && row.Do(Math.Max(1, times));
    }

    internal void Draw(IUIPainter painter, float scale, Vector2 min, Vector2 max)
    {
        var rows = Rows();
        var look = new TextLook { Font = CanvasFont };
        var size = FontSize * scale;
        if (rows.Count == 0)
        {
            UISystem.DrawText(painter, WhenEmpty, size, TextColor with { W = TextColor.W * .6f }, min, max, TextAlign.Center, VerticalAlign.Middle, true, scale, look);
            return;
        }
        var (high, step, fit) = Lines(scale, max.Y - min.Y);
        _top = Math.Clamp(_top, 0, Math.Max(0, rows.Count - fit));
        var bar = rows.Count > fit ? 10 * scale : 0;
        var pad = 10 * scale;
        for (var n = 0; n < Math.Min(fit, rows.Count - _top); n++)
        {
            var row = rows[_top + n];
            var a = min + new Vector2(0, n * step);
            var b = new Vector2(max.X - bar, a.Y + high);
            var here = _top + n == Selected && (Hovered || UINavigation.Focused == this);
            var alpha = row.Can ? 1 : .5f;
            painter.Rect(a, b, here ? HoverColor : RowColor, CornerRadius * scale);
            if (row.Progress > 0) painter.Rect(new(a.X, b.Y - 5 * scale), new(a.X + (b.X - a.X) * row.Progress, b.Y), SelectedColor, 2 * scale);
            if (here && UINavigation.Focused == this) painter.RectOutline(a, b, SelectedColor, CornerRadius * scale, MathF.Max(1, 2.5f * scale));
            var x = a.X + pad;
            if (row.Item is { } item) { UIInventory.DrawItem(painter, item, new(x, a.Y), new(x + high, b.Y), scale, alpha); x += high + pad; }
            // What it costs, or brings, from the right.
            var right = b.X - pad;
            var icon = MathF.Min(high * .62f, size * 1.7f);
            void Amount(GameItem of, string text, Vector4 color)
            {
                var wide = painter.Measure(text, size, look).X + 1;
                UISystem.DrawText(painter, text, size, color with { W = color.W * (row.Can ? 1 : .8f) }, new(right - wide, a.Y), new(right, b.Y), TextAlign.Right, VerticalAlign.Middle, false, scale, look);
                right -= wide + 2 * scale;
                UIInventory.DrawItem(painter, of, new(right - icon, (a.Y + b.Y - icon) / 2), new(right, (a.Y + b.Y + icon) / 2), scale, alpha);
                right -= icon + pad;
            }
            if (row.Gain is { } gain) Amount(gain.Item, $"+{gain.Count.ToString(CultureInfo.CurrentCulture)}", SelectedColor);
            for (var i = row.Cost.Count - 1; i >= 0; i--)
            {
                var (of, count, has) = row.Cost[i];
                Amount(of, Side == TradeSide.Make ? $"{Math.Min(has, 999)}/{count}" : count.ToString(CultureInfo.CurrentCulture), has >= count ? TextColor : MissingColor);
            }
            var noted = row.Note.Trim().Length > 0 && right - x > 0;
            var middle = noted ? a.Y + high * .54f : b.Y;
            if (right <= x) continue;
            UISystem.DrawText(painter, UISystem.Fit(painter, row.Title, size, right - x, look), size, TextColor with { W = TextColor.W * alpha }, new(x, a.Y), new(right, middle), TextAlign.Left, noted ? VerticalAlign.Bottom : VerticalAlign.Middle, false, scale, look);
            if (noted) UISystem.DrawText(painter, UISystem.Fit(painter, row.Note, size * .72f, right - x, look), size * .72f, TextColor with { W = TextColor.W * alpha * .65f }, new(x, middle), new(right, b.Y), TextAlign.Left, VerticalAlign.Top, false, scale, look);
        }
        if (bar <= 0) return;
        var all = fit * step - (step - high);
        painter.Rect(new(max.X - 5 * scale, min.Y), new(max.X, min.Y + all), RowColor, 2.5f * scale);
        painter.Rect(new(max.X - 5 * scale, min.Y + all * _top / rows.Count), new(max.X, min.Y + all * (_top + fit) / rows.Count), HoverColor, 2.5f * scale);
    }
}
