using System.Globalization;
using System.Numerics;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Geewiz;

/// <summary>What may be typed into a <see cref="UITextBox"/>.</summary>
public enum TextBoxKind
{
    Anything,
    /// <summary>Digits, with a minus in front if wanted.</summary>
    WholeNumber,
    /// <summary>Digits, a minus and a decimal point.</summary>
    Number,
    /// <summary>Letters, digits, spaces and - _ ': a player's or a save's name.</summary>
    Name,
    /// <summary>Anything, shown as dots.</summary>
    Password,
}

/// <summary>When a <see cref="UITextBox"/> shows a keyboard on the screen, for players without one.</summary>
public enum ScreenKeyboardUse { WithGamepad, Always, Never }

/// <summary>
/// A box the player types in: a name, a chat message, a seed, a password. Click it (or press A or Enter on it in a menu) and type; Enter submits, Escape puts back what was there, Tab goes on
/// to the next control. Scripts read <see cref="Text"/>, and <see cref="Changed"/> and <see cref="Submitted"/> say when something happened. While it's being typed in, the game doesn't see
/// the keyboard, so typing "w" doesn't walk. With a gamepad a keyboard opens on the screen.
/// </summary>
public sealed class UITextBox : UIElement
{
    string _text = "";
    public string Text { get => _text; set => _text = value ?? ""; }

    /// <summary>Shown faintly while it's empty.</summary>
    public string Placeholder { get; set; } = "Type here";
    public TextBoxKind Kind { get; set; }

    /// <summary>The most characters it takes (0: any number).</summary>
    public int MaxLength { get; set; }

    /// <summary>Several lines: Enter starts a new one, and long ones wrap.</summary>
    public bool MultiLine { get; set; }
    public float FontSize { get; set; } = 30;

    /// <summary>A .ttf or .otf in the project; none for the canvas's font.</summary>
    public string? Font { get; set; }
    public Vector4 Color { get; set; } = new(0.08f, 0.1f, 0.14f, 0.92f);
    public Vector4 BorderColor { get; set; } = new(1, 1, 1, 0.18f);
    /// <summary>The border while it's being typed in.</summary>
    public Vector4 FocusColor { get; set; } = new(0.3f, 0.6f, 1, 1);
    public Vector4 TextColor { get; set; } = new(1, 1, 1, 1);
    public Vector4 SelectionColor { get; set; } = new(0.25f, 0.5f, 0.95f, 0.55f);
    public float CornerRadius { get; set; } = 8;
    public bool Interactable { get; set; } = true;
    public ScreenKeyboardUse ScreenKeyboard { get; set; }

    /// <summary>Keep typing after Enter (a chat box). Otherwise Enter finishes.</summary>
    public bool StayAfterSubmit { get; set; }

    /// <summary>A method called on Enter: on a script of this object or the nearest above it that has it, taking nothing or the UITextBox.</summary>
    public string Method { get; set; } = "";

    /// <summary>Typed in since scripts last ran.</summary>
    [JsonIgnore, Hide] public bool Changed { get; internal set; }

    /// <summary>Enter was pressed in it since scripts last ran.</summary>
    [JsonIgnore, Hide] public bool Submitted { get; internal set; }

    /// <summary>It's being typed in now.</summary>
    [JsonIgnore, Hide] public bool IsFocused => TextTyping.Box == this;

    /// <summary>What it says as a number, or null if it isn't one.</summary>
    [JsonIgnore, Hide]
    public float? Number => float.TryParse(Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && float.IsFinite(value) ? value : null;

    /// <summary>Starts typing in it, with everything selected (a chat box opened with a key).</summary>
    public void Focus() => TextTyping.Begin(this);

    /// <summary>Stops typing in it, keeping what was typed.</summary>
    public void Unfocus() { if (IsFocused) TextTyping.End(); }

    /// <summary>Whether <paramref name="text"/> could be (the start of) something this box takes.</summary>
    public bool Allows(string text) => (MaxLength <= 0 || text.Length <= MaxLength) && (MultiLine || !text.Contains('\n')) && Kind switch
    {
        TextBoxKind.WholeNumber => Regex.IsMatch(text, "^-?[0-9]*$"),
        TextBoxKind.Number => Regex.IsMatch(text, @"^-?[0-9]*(\.[0-9]*)?$"),
        TextBoxKind.Name => text.All(c => char.IsLetterOrDigit(c) || char.IsSurrogate(c) || char.GetUnicodeCategory(c) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark || c is ' ' or '-' or '_' or '\'' or '’'),
        _ => true,
    };

    internal override bool Interactive => Interactable;

    /// <summary>A line as last drawn: which characters, and how far along each one starts (one more than there are characters).</summary>
    internal readonly record struct Line(int From, int To, float[] X);
    internal List<Line> Lines = [];
    internal object? LinesFor;
    internal Vector2 Scroll, TextAt;
    internal float LineHeight = 1;
}

/// <summary>The clipboard, for copying to and from other programs.</summary>
public static class Clipboard
{
    internal static Func<string>? Reader;
    internal static Action<string>? Writer;
    [ThreadStatic] static string? _own;

    public static string Text
    {
        get => Reader?.Invoke() ?? _own ?? "";
        set { if (Writer is { } write) write(value ?? ""); else _own = value; }
    }
}

/// <summary>The text box being typed in: its cursor, selection and undo, and how a text box is drawn.</summary>
static class TextTyping
{
    [ThreadStatic] static UITextBox? _box;
    [ThreadStatic] static string? _before, _seen;
    [ThreadStatic] static int _caret, _anchor;
    [ThreadStatic] static double _moved;     // when the cursor last moved (it doesn't blink just after)
    [ThreadStatic] static bool _dragging;
    [ThreadStatic] static double _clickedAt;
    [ThreadStatic] static int _clicks;
    [ThreadStatic] static Vector2 _clickedWhere;
    [ThreadStatic] static string? _heldKey;
    [ThreadStatic] static float _heldFor;
    [ThreadStatic] static List<(string Text, int Caret)>? _undo, _redo;
    [ThreadStatic] static double _lastTyped;

    public static UITextBox? Box => _box;
    public static int Caret => _caret;
    public static (int From, int To) Selection => (Math.Min(_caret, _anchor), Math.Max(_caret, _anchor));

    static List<(string Text, int Caret)> Undos => _undo ??= [];
    static List<(string Text, int Caret)> Redos => _redo ??= [];

    public static void Begin(UITextBox box)
    {
        if (_box == box) return;
        if (_box is not null) End();
        _box = box;
        _before = _seen = box.Text;
        (_anchor, _caret) = (0, box.Text.Length);
        (_moved, _lastTyped, _heldKey, _dragging) = (RichText.Now, 0, null, false);
        Undos.Clear();
        Redos.Clear();
        Input.BeginTyping();
    }

    public static void End()
    {
        if (_box is null) return;
        _box.Scroll = default;
        (_box, _dragging) = (null, false);
        ScreenKeyboard.Close();
        Input.EndTyping();
    }

    public static void Reset()
    {
        (_box, _dragging, _heldKey, _clicks) = (null, false, null, 0);
        Input.ResetTyping();
    }

    // ---------------------------------------------------------------- editing

    /// <summary>A script may have set the text meanwhile: the cursor stays inside it.</summary>
    static void Follow()
    {
        if (_box!.Text == _seen) return;
        _seen = _box.Text;
        _caret = _anchor = _seen.Length;
        Undos.Clear();
        Redos.Clear();
    }

    static bool Replace(int from, int to, string with, bool typing = false)
    {
        Follow();
        var text = _box!.Text;
        if (from == to && with.Length == 0) return false;
        if (_box.Kind == TextBoxKind.Number) with = with.Replace(',', '.');
        if (!_box.MultiLine) with = with.Replace("\r", "").Replace('\n', ' ');
        else with = with.Replace("\r", "");
        var room = _box.MaxLength > 0 ? _box.MaxLength - (text.Length - (to - from)) : int.MaxValue;
        if (with.Length > room) with = with[..Math.Max(0, room > 0 && char.IsHighSurrogate(with[room - 1]) ? room - 1 : room)];
        var made = text[..from] + with + text[to..];
        if (!_box.Allows(made) || made == text) return false;
        // Letters typed one after another are undone together.
        if (!typing || RichText.Now - _lastTyped > 1 || Undos.Count == 0) Undos.Add((text, _caret));
        _lastTyped = typing ? RichText.Now : 0;
        Redos.Clear();
        Take(made, from + with.Length);
        return true;
    }

    static void Take(string text, int caret)
    {
        _box!.Text = _seen = text;
        _box.Changed = true;
        _caret = _anchor = Math.Clamp(caret, 0, text.Length);
        _moved = RichText.Now;
    }

    public static void Type(string text) { var (from, to) = Selection; Replace(from, to, text, typing: true); }

    public static void Backspace(bool word = false)
    {
        var (from, to) = Selection;
        Replace(from == to ? word ? WordBefore(from) : Before(from) : from, to, "");
    }

    static void Delete(bool word)
    {
        var (from, to) = Selection;
        Replace(from, from == to ? word ? WordAfter(to) : After(to) : to, "");
    }

    static void StepBack(List<(string Text, int Caret)> from, List<(string Text, int Caret)> to)
    {
        if (from.Count == 0) return;
        to.Add((_box!.Text, _caret));
        var (text, caret) = from[^1];
        from.RemoveAt(from.Count - 1);
        Take(text, caret);
    }

    /// <summary>Moves by whole letters as a reader sees them (an accent put on a letter, or a joined emoji, is one).</summary>
    static int After(int at)
    {
        var text = _box!.Text;
        return at >= text.Length ? text.Length : at + StringInfo.GetNextTextElementLength(text, at);
    }

    static int Before(int at)
    {
        var text = _box!.Text;
        if (at <= 0) return 0;
        var start = at - 1;
        if (start > 0 && char.IsLowSurrogate(text[start])) start--;
        // Try from a little further back, in case it joins with what's before it.
        for (var from = Math.Max(0, at - 12); from < start; from += StringInfo.GetNextTextElementLength(text, from))
            if (!char.IsLowSurrogate(text[from]) && from + StringInfo.GetNextTextElementLength(text, from) >= at) return from;
        return start;
    }

    static int WordBefore(int at)
    {
        var text = _box!.Text;
        while (at > 0 && !char.IsLetterOrDigit(text[at - 1])) at--;
        while (at > 0 && char.IsLetterOrDigit(text[at - 1])) at--;
        return at;
    }

    static int WordAfter(int at)
    {
        var text = _box!.Text;
        while (at < text.Length && char.IsLetterOrDigit(text[at])) at++;
        while (at < text.Length && !char.IsLetterOrDigit(text[at])) at++;
        return at;
    }

    public static void MoveTo(int at, bool select = false)
    {
        _caret = Math.Clamp(at, 0, _box!.Text.Length);
        if (!select) _anchor = _caret;
        _moved = RichText.Now;
    }

    /// <summary>One letter left or right (for the on-screen keyboard).</summary>
    public static void Nudge(int by) => MoveTo(by < 0 ? Before(_caret) : After(_caret));

    static void MoveLine(int by, bool select)
    {
        var lines = _box!.Lines;
        var at = LineOf(lines, _caret);
        if (at < 0) return;
        var next = at + by;
        if (next < 0) { MoveTo(0, select); return; }
        if (next >= lines.Count) { MoveTo(_box.Text.Length, select); return; }
        MoveTo(Nearest(lines[next], lines[at].X[Math.Clamp(_caret - lines[at].From, 0, lines[at].X.Length - 1)]), select);
    }

    static int LineOf(List<UITextBox.Line> lines, int at) => lines.FindLastIndex(l => at >= l.From);

    static int Nearest(UITextBox.Line line, float x)
    {
        var best = 0;
        for (var i = 1; i < line.X.Length; i++) if (MathF.Abs(line.X[i] - x) < MathF.Abs(line.X[best] - x)) best = i;
        return line.From + best;
    }

    /// <summary>Enter, or Done on the on-screen keyboard.</summary>
    public static void Submit()
    {
        if (_box is not { } box) return;
        if (!box.StayAfterSubmit) End();
        box.Submitted = true;
        UISystem.CallUp(box, box.Method);
        if (_box == box) Follow();
    }

    // ---------------------------------------------------------------- keys and mouse

    /// <summary>This frame's typing. Always true while a box is being typed in.</summary>
    public static bool HandleKeys(Scene scene, List<UIElement> elements, float dt)
    {
        if (_box is not { } box) return false;
        Follow();
        var shift = Input.TypingDown(Key.Shift);
        var command = Input.TypingCommand;
        var typed = string.Concat(Input.TypedRaw.Where(c => !char.IsControl(c)));
        if (typed.Length > 0 && !(command && !Input.TypingDown(Key.Alt))) Type(typed); // (AltGr, for letters such as € and @, is Ctrl and Alt)

        if (Input.TypingPressed(Key.Escape))
        {
            if (box.Text != _before) Take(_before!, _before!.Length);
            End();
            return true;
        }
        if (Input.TypingPressed(Key.Enter))
        {
            if (box.MultiLine && !command) Type("\n");
            else { Submit(); return true; }
        }
        if (Input.TypingPressed(Key.Tab))
        {
            End();
            var order = elements.Where(e => e.Interactive).ToList();
            var next = order[(order.IndexOf(box) + (shift ? order.Count - 1 : 1)) % order.Count];
            if (next is UITextBox another) Begin(another); else UINavigation.Show(next);
            UISystem.Reveal(next);
            return true;
        }
        if (command)
        {
            var (from, to) = Selection;
            var secret = box.Kind == TextBoxKind.Password;
            if (Input.TypingPressed(Key.A)) (_anchor, _caret) = (0, box.Text.Length);
            if (Input.TypingPressed(Key.C) && from < to && !secret) Clipboard.Text = box.Text[from..to];
            if (Input.TypingPressed(Key.X) && from < to && !secret) { Clipboard.Text = box.Text[from..to]; Replace(from, to, ""); }
            if (Input.TypingPressed(Key.V)) Paste();
            if (Input.TypingPressed(Key.Z)) { if (shift) StepBack(Redos, Undos); else StepBack(Undos, Redos); }
            if (Input.TypingPressed(Key.Y)) StepBack(Redos, Undos);
        }
        if (Repeats(Key.Backspace, dt)) Backspace(command);
        if (Repeats(Key.Delete, dt)) Delete(command);
        if (Repeats(Key.Left, dt)) MoveTo(!shift && _caret != _anchor ? Selection.From : command ? WordBefore(_caret) : Before(_caret), shift);
        if (Repeats(Key.Right, dt)) MoveTo(!shift && _caret != _anchor ? Selection.To : command ? WordAfter(_caret) : After(_caret), shift);
        if (Repeats(Key.Up, dt)) MoveLine(-1, shift);
        if (Repeats(Key.Down, dt)) MoveLine(1, shift);
        var line = LineOf(box.Lines, _caret);
        if (Input.TypingPressed(Key.Home)) MoveTo(command || line < 0 ? 0 : box.Lines[line].From, shift);
        if (Input.TypingPressed(Key.End)) MoveTo(command || line < 0 ? box.Text.Length : box.Lines[line].To, shift);
        return true;
    }

    /// <summary>What's on the clipboard, without the letters this box doesn't take.</summary>
    static void Paste()
    {
        var (from, to) = Selection;
        var pasted = Clipboard.Text;
        if (pasted.Length == 0 || Replace(from, to, pasted)) return;
        var kept = "";
        var text = _box!.Text;
        foreach (var c in pasted) if (_box.Allows(text[..from] + kept + c + text[to..])) kept += c;
        if (kept.Length > 0) Replace(from, to, kept);
    }

    /// <summary>A key that repeats while held: at once, after a pause, then quickly.</summary>
    static bool Repeats(Key key, float dt)
    {
        var name = key.ToString();
        if (Input.TypingPressed(key)) { (_heldKey, _heldFor) = (name, 0); return true; }
        if (_heldKey != name) return false;
        if (!Input.TypingDown(key)) { _heldKey = null; return false; }
        _heldFor += dt;
        if (_heldFor < 0.4f) return false;
        _heldFor -= 0.035f;
        return true;
    }

    /// <summary>The mouse is held on a box: puts the cursor there, selects by dragging, a word with two clicks and everything with three.</summary>
    public static void Pointer(UITextBox box, Vector2 pointer, bool down, bool started)
    {
        if (!down) { _dragging = false; return; }
        if (started)
        {
            var shift = _box == box && Input.TypingDown(Key.Shift);
            Begin(box);
            _clicks = RichText.Now - _clickedAt < 0.4 && Vector2.Distance(pointer, _clickedWhere) < 8 ? _clicks % 3 + 1 : 1;
            (_clickedAt, _clickedWhere, _dragging) = (RichText.Now, pointer, true);
            MoveTo(IndexAt(box, pointer), shift);
            if (_clicks == 2)
            {
                var (at, text) = (_caret, box.Text);
                var (from, to) = (at, at);
                while (from > 0 && char.IsLetterOrDigit(text[from - 1])) from--;
                while (to < text.Length && char.IsLetterOrDigit(text[to])) to++;
                (_anchor, _caret) = (from, to);
            }
            if (_clicks == 3) (_anchor, _caret) = (0, box.Text.Length);
        }
        else if (_dragging && _box == box && _clicks == 1) MoveTo(IndexAt(box, pointer), select: true);
    }

    static int IndexAt(UITextBox box, Vector2 pointer)
    {
        if (box.Lines.Count == 0) return box.Text.Length;
        var line = Math.Clamp((int)MathF.Floor((pointer.Y - box.TextAt.Y) / box.LineHeight), 0, box.Lines.Count - 1);
        return Math.Clamp(Nearest(box.Lines[line], pointer.X - box.TextAt.X), 0, box.Text.Length);
    }

    // ---------------------------------------------------------------- drawing

    public static void Draw(UITextBox box, IUIPainter painter, float scale, Vector2 min, Vector2 max, bool hovered)
    {
        var focused = _box == box;
        if (focused) Follow();
        var fade = box.Interactable ? 1 : 0.5f;
        painter.Rect(min, max, box.Color with { W = box.Color.W * fade }, box.CornerRadius * scale);
        var border = focused ? box.FocusColor : hovered ? Vector4.Lerp(box.BorderColor, box.FocusColor, 0.5f) : box.BorderColor;
        if (border.W > 0) painter.RectOutline(min, max, border, box.CornerRadius * scale, (focused ? 2.5f : 1.5f) * scale);

        var size = box.FontSize * scale;
        var padding = new Vector2(MathF.Max(12 * scale, box.CornerRadius * scale * 0.6f), 8 * scale);
        var look = UISystem.LookOf(box, box.Font);
        box.LineHeight = MathF.Max(1, size * 1.2f);
        var (roomMin, roomMax) = (min + padding, max - padding);
        if (!box.MultiLine) (roomMin.Y, roomMax.Y) = (min.Y, max.Y);
        var room = Vector2.Max(roomMax - roomMin, Vector2.One);
        var shown = box.Kind == TextBoxKind.Password ? new string('•', box.Text.Length) : box.Text;
        var known = (shown, size, look, box.MultiLine ? room.X : 0f, Fonts.Changes);
        if (!known.Equals(box.LinesFor)) (box.LinesFor, box.Lines) = (known, Break(painter, shown, size, look, box.MultiLine ? room.X : float.MaxValue));

        // Kept scrolled so the cursor can be seen.
        var line = focused ? Math.Max(0, LineOf(box.Lines, _caret)) : 0;
        var caretX = focused ? box.Lines[line].X[Math.Clamp(_caret - box.Lines[line].From, 0, box.Lines[line].X.Length - 1)] : 0;
        var top = box.MultiLine ? 0 : (max.Y - min.Y - box.LineHeight) / 2;
        if (focused)
        {
            var width = box.Lines.Max(l => l.X[^1]);
            var x = Math.Clamp(box.Scroll.X, caretX - room.X + 2 * scale, caretX);
            var y = line * box.LineHeight;
            box.Scroll = new Vector2(box.MultiLine ? 0 : Math.Clamp(x, 0, MathF.Max(0, width - room.X + 2 * scale)),
                box.MultiLine ? Math.Clamp(Math.Clamp(box.Scroll.Y, y + box.LineHeight - room.Y, MathF.Max(y, 0)), 0, MathF.Max(0, box.Lines.Count * box.LineHeight - room.Y)) : 0);
        }
        else box.Scroll = default;
        box.TextAt = new Vector2(roomMin.X, roomMin.Y + top) - box.Scroll;

        painter.PushClip(roomMin - new Vector2(2 * scale, 0), roomMax + new Vector2(2 * scale, 0));
        try
        {
            if (box.Text.Length == 0 && !string.IsNullOrEmpty(box.Placeholder))
                painter.Text(box.TextAt + new Vector2(0, (box.LineHeight - size) / 2), box.Placeholder, size, box.TextColor with { W = box.TextColor.W * 0.4f * fade }, look);
            var (from, to) = Selection;
            for (var i = 0; i < box.Lines.Count; i++)
            {
                var l = box.Lines[i];
                var at = box.TextAt + new Vector2(0, i * box.LineHeight);
                if (at.Y + box.LineHeight < roomMin.Y || at.Y > roomMax.Y) continue;
                if (focused && to > l.From && from <= l.To && from < to)
                {
                    var (a, b) = (Math.Clamp(from - l.From, 0, l.X.Length - 1), Math.Clamp(to - l.From, 0, l.X.Length - 1));
                    var end = l.X[b] + (to > l.To && i < box.Lines.Count - 1 ? size * 0.25f : 0); // the line's end is selected too
                    if (end > l.X[a]) painter.Rect(at + new Vector2(l.X[a], 0), at + new Vector2(end, box.LineHeight), box.SelectionColor, 2 * scale);
                }
                if (l.To > l.From) painter.Text(at + new Vector2(0, (box.LineHeight - size) / 2), shown[l.From..l.To], size, box.TextColor with { W = box.TextColor.W * fade }, look);
            }
            if (focused && (RichText.Now - _moved) % 1.06 < 0.53)
            {
                var at = box.TextAt + new Vector2(caretX, line * box.LineHeight + box.LineHeight * 0.08f);
                painter.Rect(at, at + new Vector2(MathF.Max(1, 2 * scale), box.LineHeight * 0.84f), box.TextColor, 0);
            }
        }
        finally { painter.PopClip(); }
    }

    /// <summary>The lines of a text, broken at new lines and, where wider than <paramref name="width"/>, after a space (or inside a word that is too long by itself).</summary>
    static List<UITextBox.Line> Break(IUIPainter painter, string text, float size, in TextLook look, float width)
    {
        var lines = new List<UITextBox.Line>();
        var from = 0;
        while (true)
        {
            var x = new List<float> { 0 };
            int at = from, space = -1;
            var ended = false;
            while (at < text.Length)
            {
                if (text[at] == '\n') { ended = true; break; }
                var next = at + (char.IsHighSurrogate(text[at]) && at + 1 < text.Length ? 2 : 1);
                var end = painter.Measure(text[from..next], size, look).X;
                if (end > width && at > from && text[at] != ' ')
                {
                    if (space > from) { at = space; x.RemoveRange(at - from + 1, x.Count - (at - from + 1)); }
                    break;
                }
                for (var i = at; i < next; i++) x.Add(end);
                if (text[at] == ' ' || at + 1 < text.Length && TextBreaks.Between(text[at].ToString(), text[at + 1].ToString())) space = next;
                at = next;
            }
            lines.Add(new UITextBox.Line(from, at, [.. x]));
            if (at >= text.Length && !ended) return lines;
            from = ended ? at + 1 : at;
        }
    }
}
