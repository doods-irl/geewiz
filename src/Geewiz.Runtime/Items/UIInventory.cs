using System.Numerics;
using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>
/// Shows an <see cref="Inventory"/> as a grid of slots. The player drags items between slots, and between this and any other inventory on the screen: a chest, a belt, an equipment slot.
/// Ctrl takes half of a stack, Shift and a click sends it across to the other inventory that is open, and the right button uses it. On a gamepad A picks up and puts down, X takes half and Y uses.
/// </summary>
public sealed class UIInventory : UIElement
{
    public UIInventory() => Size = new(560, 460);

    float Scale => ScreenScale;

    /// <summary>The object whose inventory it shows; none: the player's.</summary>
    [JsonIgnore]
    public Entity? Of
    {
        get => OfId is { } id ? Entity?.Scene?.Find(id) : null;
        set => OfId = value?.Id;
    }

    [Hide, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public Guid? OfId { get; set; }

    [Min(1)] public int Columns { get; set; } = 5;

    /// <summary>Shows only some of it, for a belt: from this slot (counted from 0)…</summary>
    [Min(0)] public int First { get; set; }
    /// <summary>…and this many (0: the rest).</summary>
    [Min(0)] public int Most { get; set; }

    public float Gap { get; set; } = 8;

    /// <summary>The player can move things. Off: only to look at, or to choose from.</summary>
    public bool CanMove { get; set; } = true;

    /// <summary>The right mouse button, or Y, uses an item.</summary>
    public bool CanUse { get; set; } = true;

    /// <summary>For a belt: the number keys choose a slot and the mouse wheel goes through them (<see cref="Selected"/>).</summary>
    public bool NumberKeys { get; set; }

    /// <summary>What an item is called and is about, beside the pointer.</summary>
    public bool ShowAbout { get; set; } = true;

    public Vector4 SlotColor { get; set; } = new(.17f, .2f, .26f, .8f);
    public Vector4 HoverColor { get; set; } = new(.3f, .37f, .48f, .9f);
    public Vector4 SelectedColor { get; set; } = new(1, .85f, .45f, 1);
    public Vector4 TextColor { get; set; } = Vector4.One;
    public float CornerRadius { get; set; } = 8;
    public float FontSize { get; set; } = 18;

    /// <summary>The slot that is chosen (counted from 0 in the inventory), shown with a frame.</summary>
    [JsonIgnore, Hide] public int Selected { get; set; } = -1;

    [JsonIgnore, Hide] public Inventory? Inventory => Of is { } of ? of.Get<Inventory>() : Entity?.Scene is { } scene ? Items.OfPlayer(scene) : null;

    /// <summary>What is in the chosen slot: the tool in the player's hand.</summary>
    [JsonIgnore, Hide] public ItemSlot Chosen => Inventory?.At(Selected) ?? default;

    internal override bool Interactive => CanMove || CanUse;

    (int First, int Count) Shown(int slots)
    {
        var first = Math.Clamp(First, 0, slots);
        return (first, Most > 0 ? Math.Min(Most, slots - first) : slots - first);
    }

    /// <summary>How large a slot is, on a grid that fits in the element.</summary>
    static (float Cell, float Step) Grid(Vector2 size, int count, int columns, float gap)
    {
        columns = Math.Max(1, columns);
        var rows = Math.Max(1, (count + columns - 1) / columns);
        var cell = MathF.Max(1, MathF.Min((size.X - gap * (columns - 1)) / columns, (size.Y - gap * (rows - 1)) / rows));
        return (cell, cell + gap);
    }

    (Vector2 Min, Vector2 Max) Cell(int n, int count, Vector2 min, Vector2 size, float scale)
    {
        var (cell, step) = Grid(size, count, Columns, Gap * scale);
        var at = min + new Vector2(n % Math.Max(1, Columns), n / Math.Max(1, Columns)) * step;
        return (at, at + new Vector2(cell));
    }

    /// <summary>The slot at a place on the screen, or -1.</summary>
    internal int SlotAt(Vector2 at)
    {
        if (Inventory is not { } inventory || !Contains(at)) return -1;
        var (first, count) = Shown(inventory.Shown.Count);
        for (var n = 0; n < count; n++)
        {
            var (min, max) = Cell(n, count, ScreenPosition, ScreenSize, Scale);
            if (at.X >= min.X && at.Y >= min.Y && at.X < max.X && at.Y < max.Y) return first + n;
        }
        return -1;
    }

    /// <summary>One step with the arrow keys or a gamepad; false at the edge, where the highlight goes on to the next control.</summary>
    internal bool Step(int direction)
    {
        if (Inventory is not { } inventory) return false;
        var (first, count) = Shown(inventory.Contents.Count);
        if (count == 0) return false;
        var n = Selected - first;
        if (n < 0 || n >= count) { Selected = first; return true; }
        var columns = Math.Max(1, Columns);
        var to = direction switch { 1 => n - columns, 2 => n + columns, 3 => n % columns == 0 ? -1 : n - 1, _ => n % columns == columns - 1 ? -1 : n + 1 };
        if (to < 0 || to >= count) return false;
        Selected = first + to;
        return true;
    }

    // ---------------------------------------------------------------- moving things

    // What is being carried: it stays in its slot until it is put down, so nothing is lost if the menu closes meanwhile.
    [ThreadStatic] static (UIInventory From, int Slot, int Count, GameItem Item)? _carried;
    [ThreadStatic] static bool _byButton, _wasDown, _moved;
    [ThreadStatic] static Vector2 _pressedAt, _pointer;
    [ThreadStatic] static Vector2? _over;

    /// <summary>What the player has picked up to move.</summary>
    public static ItemSlot Carried => _carried is { } c ? new(c.Item, c.Count) : default;

    internal static void Release() => (_carried, _byButton, _wasDown, _over) = (null, false, false, null);

    bool Carry(int slot, bool half)
    {
        if (!CanMove || Inventory?.At(slot) is not { IsEmpty: false } there) return false;
        _carried = (this, slot, half ? (there.Count + 1) / 2 : there.Count, there.Item!);
        return true;
    }

    /// <summary>Puts down what is carried; what doesn't go there stays where it was.</summary>
    bool PutDown(int slot)
    {
        if (_carried is not { } carried) return false;
        _carried = null;
        // (It may have changed meanwhile.)
        if (!CanMove || slot < 0 || Inventory is not { } inventory || carried.From.Inventory is not { } from || from.At(carried.Slot) is var there && (there.Item != carried.Item || there.Count < carried.Count)) return false;
        if (!from.Move(carried.Slot, inventory, slot, carried.Count)) return false;
        if (carried.From.Selected == carried.Slot) carried.From.Selected = -1;
        Selected = slot;
        return true;
    }

    bool SendAcross(int slot, IEnumerable<UIInventory> others) =>
        CanMove && Inventory is { } from && others.Any(o => o != this && o.CanMove && o.Inventory is { } to && to != from && from.Send(slot, to));

    /// <summary>The mouse, or a finger: over which grid it is, if any is on top there.</summary>
    internal static void Pointer(List<UIElement> elements, UIElement? hit, Vector2? pointer, bool down)
    {
        var grids = elements.OfType<UIInventory>().ToList();
        if (_carried is { } gone && !grids.Contains(gone.From)) _carried = null;
        _over = pointer;
        var pressed = down && !_wasDown;
        var released = !down && _wasDown;
        _wasDown = down;
        if (pointer is not { } at)
        {
            if (released && !_byButton) _carried = null;
            return;
        }
        if (at != _pointer) { if (_byButton && Vector2.Distance(at, _pointer) > 2) _byButton = false; _pointer = at; }
        var grid = hit as UIInventory;
        var slot = grid?.SlotAt(at) ?? -1;
        if (pressed && slot >= 0)
        {
            (_pressedAt, _moved) = (at, false);
            if (_carried is not null) { grid!.PutDown(slot); _moved = true; }
            else if (Input.Raw("Shift") >= .5f && grid!.SendAcross(slot, grids)) _moved = true;
            else { grid!.Selected = slot; grid.Carry(slot, Input.Raw("Control") >= .5f); }
        }
        else if (pressed && _carried is not null) _carried = null;
        if (down && Vector2.Distance(at, _pressedAt) > 6) _moved = true;
        // Let go somewhere else: put down there. Let go where it was picked up: it is carried until the next click.
        if (released && _carried is { } carried)
        {
            if (slot >= 0 && !(grid == carried.From && slot == carried.Slot)) grid!.PutDown(slot);
            else if (_moved || carried.From.Inventory is null) _carried = null;
        }
        if (slot >= 0 && !down && _carried is null && grid!.CanUse && Input.MousePressed(1)) grid.Inventory!.Use(slot);
    }

    /// <summary>The A, X and Y buttons, on the slot that is highlighted.</summary>
    internal void Button(bool half, bool use)
    {
        if (Selected < 0) { Step(4); return; }
        if (use) { if (CanUse && _carried is null) Inventory?.Use(Selected); return; }
        if (_carried is { } carried)
        {
            if (carried.From == this && carried.Slot == Selected) _carried = null;
            else PutDown(Selected);
        }
        else _byButton = Carry(Selected, half);
    }

    /// <summary>The number keys and the wheel, for a belt.</summary>
    internal static void Keys(Scene scene)
    {
        if (TextTyping.Box is not null) return;
        foreach (var grid in scene.Active<UIInventory>())
        {
            if (!grid.Enabled || !grid.NumberKeys || grid.Inventory is not { } inventory) continue;
            var (first, count) = grid.Shown(inventory.Contents.Count);
            if (count == 0) continue;
            if (grid.Selected < first || grid.Selected >= first + count) grid.Selected = first;
            for (var n = 0; n < Math.Min(count, 10); n++) if (Input.RawPressed(((n + 1) % 10).ToString(System.Globalization.CultureInfo.InvariantCulture))) grid.Selected = first + n;
            if (Input.Scroll is var wheel && MathF.Abs(wheel) > .01f && !UISystem.PointerOverUI) grid.Selected = first + ((grid.Selected - first - MathF.Sign(wheel)) % count + count) % count;
        }
    }

    // ---------------------------------------------------------------- drawing

    internal static void DrawItem(IUIPainter painter, GameItem item, Vector2 min, Vector2 max, float scale, float alpha)
    {
        var inset = (max - min) * .12f;
        var color = item.Color with { W = item.Color.W * alpha };
        new UIImage { Picture = string.IsNullOrWhiteSpace(item.Picture) ? null : item.Picture, Color = color, CornerRadius = string.IsNullOrWhiteSpace(item.Picture) ? 6 : 0 }.Draw(painter, scale, min + inset, max - inset);
    }

    void DrawCount(IUIPainter painter, int count, Vector2 min, Vector2 max, float scale)
    {
        if (count < 2) return;
        var inset = new Vector2(5, 3) * scale;
        UISystem.DrawText(painter, count.ToString(System.Globalization.CultureInfo.CurrentCulture), FontSize * scale, TextColor, min + inset, max - inset, TextAlign.Right, VerticalAlign.Bottom, false, scale,
            new TextLook { Bold = true, Font = CanvasFont, Outline = 2 * scale, OutlineColor = new(0, 0, 0, .8f) });
    }

    internal void Draw(IUIPainter painter, float scale, Vector2 min, Vector2 max)
    {
        if (Inventory is not { } inventory) return;
        var slots = inventory.Shown;
        var (first, count) = Shown(slots.Count);
        var over = _over is { } at && Hovered ? SlotAt(at) : -1;
        for (var n = 0; n < count; n++)
        {
            var slot = first + n;
            var (a, b) = Cell(n, count, min, max - min, scale);
            painter.Rect(a, b, slot == over ? HoverColor : SlotColor, CornerRadius * scale);
            var there = slots[slot];
            // What is being carried is no longer here, to look at.
            var here = _carried is { } carried && carried.From.Inventory == inventory && carried.Slot == slot ? there.Count - carried.Count : there.Count;
            if (there.Item is { } item && there.Count > 0)
            {
                DrawItem(painter, item, a, b, scale, here > 0 ? 1 : .3f);
                DrawCount(painter, here, a, b, scale);
            }
            if (slot == Selected && (NumberKeys || UINavigation.Focused == this)) painter.RectOutline(a, b, SelectedColor, CornerRadius * scale, MathF.Max(1, 2.5f * scale));
        }
    }

    /// <summary>What is carried, and what the item under the pointer is: over everything else.</summary>
    internal static void DrawOver(IUIPainter painter, Scene scene, Vector2 screen)
    {
        var focused = UINavigation.Focused as UIInventory;
        if (_carried is { } carried && carried.From.Entity?.Scene == scene && carried.From.Inventory is { } from)
        {
            var (first, count) = carried.From.Shown(from.Contents.Count);
            var cell = Grid(carried.From.ScreenSize, count, carried.From.Columns, carried.From.Gap * carried.From.Scale).Cell;
            var middle = _over ?? screen / 2;
            if (_byButton && focused is { Selected: >= 0 } on && on.Inventory is { } its)
            {
                var (start, many) = on.Shown(its.Contents.Count);
                if (on.Selected >= start && on.Selected < start + many) middle = on.Cell(on.Selected - start, many, on.ScreenPosition, on.ScreenSize, on.Scale).Max;
            }
            var (a, b) = (middle - new Vector2(cell / 2), middle + new Vector2(cell / 2));
            DrawItem(painter, carried.Item, a, b, carried.From.Scale, 1);
            carried.From.DrawCount(painter, carried.Count, a, b, carried.From.Scale);
            return;
        }
        // The one the pointer is over, or the highlight is on.
        var grid = focused ?? (_over is null ? null : scene.Active<UIInventory>().FirstOrDefault(g => g.Hovered));
        if (grid is not { ShowAbout: true, Inventory: { } inventory }) return;
        var slot = focused is not null ? grid.Selected : grid.SlotAt(_over!.Value);
        if (inventory.At(slot) is not { IsEmpty: false, Item: { } item }) return;
        var scale = grid.Scale;
        var (begin, all) = grid.Shown(inventory.Contents.Count);
        if (slot < begin || slot >= begin + all) return;
        var beside = grid.Cell(slot - begin, all, grid.ScreenPosition, grid.ScreenSize, scale);
        var (width, pad, big, small) = (300 * scale, 12 * scale, grid.FontSize * 1.15f * scale, grid.FontSize * .95f * scale);
        var look = new TextLook { Font = grid.CanvasFont };
        float High(string text, float size) => text.Length == 0 ? 0 : UISystem.Lines(painter, text, size, width - 2 * pad, look).Count * size * 1.2f;
        var under = item.Kind;
        var (title, kind, about) = (High(item.Title, big), High(under, small), High(item.About, small));
        var height = title + kind + about + pad * 2 + (about > 0 ? pad * .5f : 0);
        // To the right of the slot, or to its left where there is no room; and on the screen.
        var x = beside.Max.X + pad + width <= screen.X ? beside.Max.X + pad : MathF.Max(0, beside.Min.X - pad - width);
        var top = new Vector2(x, Math.Clamp(beside.Min.Y, 0, MathF.Max(0, screen.Y - height)));
        painter.Rect(top, top + new Vector2(width, height), new Vector4(.03f, .04f, .06f, .95f), 8 * scale);
        painter.RectOutline(top, top + new Vector2(width, height), new Vector4(1, 1, 1, .15f), 8 * scale, MathF.Max(1, scale));
        var line = top + new Vector2(pad);
        void Write(string text, float size, Vector4 color, bool bold, float high)
        {
            if (high > 0) UISystem.DrawText(painter, text, size, color, line, line + new Vector2(width - 2 * pad, high), TextAlign.Left, VerticalAlign.Top, true, scale, look with { Bold = bold });
            line.Y += high;
        }
        Write(item.Title, big, grid.SelectedColor, true, title);
        Write(under, small, grid.TextColor with { W = .6f }, false, kind);
        line.Y += about > 0 ? pad * .5f : 0;
        Write(item.About, small, grid.TextColor with { W = .9f }, false, about);
    }
}
