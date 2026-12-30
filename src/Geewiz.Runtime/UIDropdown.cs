using System.Numerics;
using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>
/// A box showing one choice of several: click it (or press A or Enter on it) and the list opens over everything, upwards if there's no room below. Scripts fill <see cref="Options"/>,
/// read <see cref="Selected"/> or <see cref="Value"/>, and check <see cref="Changed"/>.
/// </summary>
public sealed class UIDropdown : UIElement
{
    public List<string> Options { get; set; } = ["Low", "Medium", "High"];

    /// <summary>Which option is chosen, from 0; -1 for none.</summary>
    public int Selected { get; set; }

    /// <summary>Shown while nothing is chosen.</summary>
    public string Placeholder { get; set; } = "Choose…";
    public float FontSize { get; set; } = 28;

    /// <summary>A .ttf or .otf in the project; none for the canvas's font.</summary>
    public string? Font { get; set; }
    public Vector4 Color { get; set; } = new(0.13f, 0.16f, 0.22f, 0.95f);
    public Vector4 HoverColor { get; set; } = new(0.2f, 0.25f, 0.34f, 1);
    public Vector4 TextColor { get; set; } = new(1, 1, 1, 1);
    /// <summary>Behind the open list.</summary>
    public Vector4 ListColor { get; set; } = new(0.09f, 0.11f, 0.15f, 1);
    /// <summary>The option pointed at.</summary>
    public Vector4 HighlightColor { get; set; } = new(0.22f, 0.45f, 0.85f, 1);
    public float CornerRadius { get; set; } = 8;

    /// <summary>A longer list scrolls.</summary>
    public int MostShown { get; set; } = 7;
    public bool Interactable { get; set; } = true;

    /// <summary>A method called when another option is chosen: on a script of this object or the nearest above it that has it, taking nothing or the UIDropdown.</summary>
    public string Method { get; set; } = "";

    /// <summary>The chosen option's words, or empty. Setting it chooses the option that says that (or none).</summary>
    [JsonIgnore, Hide]
    public string Value { get => Selected >= 0 && Selected < Options.Count ? Options[Selected] : ""; set => Selected = Options.IndexOf(value); }

    /// <summary>Another option was chosen since scripts last ran.</summary>
    [JsonIgnore, Hide] public bool Changed { get; internal set; }

    [JsonIgnore, Hide] public bool IsOpen => DropdownList.Owner == this;

    internal override bool Interactive => Interactable;
}

/// <summary>The open list of a <see cref="UIDropdown"/>, over everything else (one at a time), and how a closed one is drawn.</summary>
static class DropdownList
{
    [ThreadStatic] static UIDropdown? _owner;
    [ThreadStatic] static int _pointed;
    [ThreadStatic] static float _scroll; // rows
    [ThreadStatic] static bool _pressed, _bar;

    public static UIDropdown? Owner => _owner;
    public static int Pointed => _pointed;

    public static void Open(UIDropdown dropdown)
    {
        if (dropdown.Options.Count == 0) return;
        (_owner, _pointed, _pressed, _bar) = (dropdown, Math.Clamp(dropdown.Selected, 0, dropdown.Options.Count - 1), false, false);
        _scroll = _pointed - Shown(dropdown) / 2;
        Clamp();
    }

    public static void Close() => _owner = null;

    static int Shown(UIDropdown d) => Math.Clamp(d.Options.Count, 1, Math.Max(1, d.MostShown));
    static void Clamp() => _scroll = Math.Clamp(_scroll, 0, Math.Max(0, _owner!.Options.Count - Shown(_owner)));

    static void Reveal()
    {
        _scroll = Math.Clamp(_scroll, _pointed - Shown(_owner!) + 1, _pointed);
        Clamp();
    }

    /// <summary>Where the list is: under its box, or over it if there's more room there.</summary>
    internal static (Vector2 Min, Vector2 Max, float Row) Place(Vector2 screen)
    {
        var d = _owner!;
        var gap = 4 * d.ScreenScale;
        var row = MathF.Max(d.FontSize * 1.5f * d.ScreenScale, 1);
        row = MathF.Min(row, MathF.Max(1, screen.Y * 0.9f / Shown(d)));
        var height = row * Shown(d);
        var (below, above) = (d.ScreenPosition.Y + d.ScreenSize.Y + gap, d.ScreenPosition.Y - gap - height);
        var y = below + height <= screen.Y || above < 0 && screen.Y - below >= d.ScreenPosition.Y ? below : above;
        y = Math.Clamp(y, 0, MathF.Max(0, screen.Y - height));
        return (new(d.ScreenPosition.X, y), new(d.ScreenPosition.X + d.ScreenSize.X, y + height), row);
    }

    static void Choose(int option)
    {
        if (_owner is not { } d) return;
        Close();
        if (option < 0 || option >= d.Options.Count || option == d.Selected) return;
        (d.Selected, d.Changed) = (option, true);
        UISystem.CallUp(d, d.Method);
    }

    /// <summary>The mouse while a list is open. True: it's the list's, whatever is under it.</summary>
    public static bool HandlePointer(List<UIElement> elements, Vector2 screen, Vector2? pointer, bool down, bool wasDown, float wheel)
    {
        if (_owner is not { } d) return false;
        if (!elements.Contains(d)) { Close(); return false; }
        if (pointer is not { } p) return true;
        var (min, max, row) = Place(screen);
        var inside = p.X >= min.X && p.X < max.X && p.Y >= min.Y && p.Y < max.Y;
        var longer = d.Options.Count > Shown(d);
        if (wheel != 0 && inside) { _scroll = MathF.Round(_scroll - wheel); Clamp(); }
        if (down && !wasDown)
        {
            if (!inside) { Close(); return true; }
            _bar = longer && p.X > max.X - 16 * d.ScreenScale;
            _pressed = !_bar;
        }
        if (!down) _bar = false;
        if (_bar) { _scroll = MathF.Round(((p.Y - min.Y) / (max.Y - min.Y)) * d.Options.Count - Shown(d) * 0.5f); Clamp(); return true; }
        if (!inside) { if (!down) _pressed = false; return true; }
        var at = Math.Clamp((int)((p.Y - min.Y) / row + _scroll), 0, d.Options.Count - 1);
        if (down || Input.MouseDelta.LengthSquared() > 0.25f || wheel != 0) _pointed = at; // a still mouse leaves the keys' choice alone
        if (!down && _pressed) { _pressed = false; Choose(at); }
        return true;
    }

    public static bool HandleKeys(float dt)
    {
        if (_owner is not { } d) return false;
        if (Input.RawPressed("Gamepad B") || Input.RawPressed("Escape")) { Close(); return true; }
        if (Input.RawPressed("Gamepad A") || Input.RawPressed("Enter")) { Choose(_pointed); return true; }
        if (Input.RawPressed("Tab")) { Close(); return true; }
        var step = UINavigation.Stepped(dt);
        if (step is 1 or 2) { _pointed = Math.Clamp(_pointed + (step == 1 ? -1 : 1), 0, d.Options.Count - 1); Reveal(); }
        if (Input.RawPressed("Home")) { _pointed = 0; Reveal(); }
        if (Input.RawPressed("End")) { _pointed = d.Options.Count - 1; Reveal(); }
        // A letter goes to the next option that starts with it.
        if (Input.Typed is { Length: > 0 } typed)
            for (var i = 1; i <= d.Options.Count; i++)
            {
                var option = (_pointed + i) % d.Options.Count;
                if (!RichText.Strip(d.Options[option]).StartsWith(typed, StringComparison.CurrentCultureIgnoreCase)) continue;
                _pointed = option;
                Reveal();
                break;
            }
        return true;
    }

    public static void DrawBox(UIDropdown d, IUIPainter painter, float scale, Vector2 min, Vector2 max, bool hovered)
    {
        var fade = d.Interactable ? 1 : 0.5f;
        painter.Rect(min, max, hovered || _owner == d ? d.HoverColor : d.Color with { W = d.Color.W * fade }, d.CornerRadius * scale);
        var chosen = d.Selected >= 0 && d.Selected < d.Options.Count;
        var color = d.TextColor with { W = d.TextColor.W * fade * (chosen ? 1 : 0.5f) };
        var arrow = MathF.Min(max.Y - min.Y, d.FontSize * 1.2f * scale);
        var end = new Vector2(max.X - arrow, max.Y);
        painter.PushClip(min, end);
        UISystem.DrawText(painter, chosen ? d.Value : d.Placeholder, d.FontSize * scale, color, min + new Vector2(14 * scale, 0), end, TextAlign.Left, VerticalAlign.Middle, false, scale, UISystem.LookOf(d, d.Font));
        painter.PopClip();
        var middle = new Vector2(max.X - arrow * 0.6f, (min.Y + max.Y) / 2);
        var (w, h) = (arrow * 0.2f, arrow * (_owner == d ? -0.12f : 0.12f));
        painter.Triangle(middle + new Vector2(-w, -h), middle + new Vector2(w, -h), middle + new Vector2(0, h), color);
    }

    public static void Draw(IUIPainter painter, Vector2 screen)
    {
        if (_owner is not { } d) return;
        var (min, max, row) = Place(screen);
        var scale = d.ScreenScale;
        var size = MathF.Min(d.FontSize * scale, row * 0.75f);
        painter.Rect(min - new Vector2(1, 1) * scale, max + new Vector2(1, 3) * scale, new Vector4(0, 0, 0, 0.35f), d.CornerRadius * scale);
        painter.Rect(min, max, d.ListColor, d.CornerRadius * scale);
        var longer = d.Options.Count > Shown(d);
        var right = max.X - (longer ? 16 * scale : 0);
        painter.PushClip(min, max);
        for (var i = (int)_scroll; i < d.Options.Count && i <= _scroll + Shown(d); i++)
        {
            var y = min.Y + (i - _scroll) * row;
            if (i == _pointed) painter.Rect(new(min.X, y), new(right, y + row), d.HighlightColor, d.CornerRadius * scale);
            if (i == d.Selected) painter.Rect(new(min.X + 5 * scale, y + row * 0.28f), new(min.X + 8 * scale, y + row * 0.72f), d.TextColor, 1.5f * scale);
            UISystem.DrawText(painter, d.Options[i], size, d.TextColor, new(min.X + 18 * scale, y), new(right, y + row), TextAlign.Left, VerticalAlign.Middle, false, scale, UISystem.LookOf(d, d.Font));
        }
        if (longer)
        {
            var (length, part) = (max.Y - min.Y, Shown(d) / (float)d.Options.Count);
            var from = min.Y + length * _scroll / d.Options.Count;
            painter.Rect(new(max.X - 11 * scale, from + 3 * scale), new(max.X - 5 * scale, from + length * part - 3 * scale), d.TextColor with { W = 0.4f }, 3 * scale);
        }
        painter.PopClip();
    }
}
