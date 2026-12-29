using System.Numerics;

namespace Geewiz;

/// <summary>
/// A keyboard on the screen for typing in a <see cref="UITextBox"/> with a gamepad (or a mouse or finger). The D-pad or left stick moves; A types, X deletes, Y is a space, the shoulder buttons
/// move the cursor, the left trigger is shift, Start is Done and B closes it.
/// </summary>
static class ScreenKeyboard
{
    enum Act { Type, Shift, Page, Space, Delete, Line, Done }
    readonly record struct Button(string Label, Act Act, float Width = 1);

    [ThreadStatic] static UITextBox? _box;
    [ThreadStatic] static bool _shift, _symbols;
    [ThreadStatic] static int _row, _column;
    [ThreadStatic] static int _pressed; // 1 + the button the mouse went down on

    public static bool IsOpen => _box is not null;

    public static void Open(UITextBox box)
    {
        (_box, _symbols, _row, _column, _pressed) = (box, false, 1, 0, 0);
        _shift = box.Kind == TextBoxKind.Name && box.Text.Length == 0; // names start with a capital
        if (Digits) _row = 0;
        TextTyping.MoveTo(box.Text.Length);
    }

    public static void Close() => _box = null;

    static bool Digits => _box!.Kind is TextBoxKind.Number or TextBoxKind.WholeNumber;

    static List<Button[]> Rows()
    {
        static Button[] Keys(string letters) => [.. letters.Select(c => new Button(c.ToString(), Act.Type))];
        var done = new Button("Done", Act.Done, 2);
        if (Digits)
            return
            [
                Keys("123"), Keys("456"), Keys("789"),
                [new Button("-", Act.Type), new Button("0", Act.Type), new Button(_box!.Kind == TextBoxKind.Number ? "." : "", Act.Type)],
                [new Button("Delete", Act.Delete, 1.5f), new Button("Done", Act.Done, 1.5f)],
            ];
        string[] rows = _symbols ? ["1234567890", "!@#$%^&*()", "-_=+[]{}\\|", ";:'\"<>?/~`"]
            : _shift ? ["1234567890", "QWERTYUIOP", "ASDFGHJKL'", "ZXCVBNM,.-"] : ["1234567890", "qwertyuiop", "asdfghjkl'", "zxcvbnm,.-"];
        List<Button> last = [new("Shift", Act.Shift, 1.5f), new(_symbols ? "abc" : "#+=", Act.Page, 1.5f), new("Space", Act.Space, _box!.MultiLine ? 2 : 3.5f), new("Delete", Act.Delete, 1.5f)];
        if (_box.MultiLine) last.Add(new("Line", Act.Line, 1.5f));
        last.Add(done);
        return [.. rows.Select(Keys), [.. last]];
    }

    /// <summary>Every button with its rectangle, and the whole keyboard's (the text shows along its top).</summary>
    static (List<(Button Button, int Row, int Column, Vector2 Min, Vector2 Max)> Buttons, Vector2 Min, Vector2 Max, float Unit) Place(Vector2 screen)
    {
        var rows = Rows();
        var across = rows.Max(r => r.Sum(b => b.Width));
        var unit = MathF.Min(screen.Y / 1080 * 84, screen.X * 0.94f / (across + 0.4f));
        var size = new Vector2(across + 0.4f, rows.Count + 1.3f) * unit;
        var min = new Vector2((screen.X - size.X) / 2, screen.Y - size.Y - unit * 0.3f);
        var buttons = new List<(Button, int, int, Vector2, Vector2)>();
        for (var r = 0; r < rows.Count; r++)
        {
            var x = min.X + unit * 0.2f + (across - rows[r].Sum(b => b.Width)) * unit / 2;
            for (var c = 0; c < rows[r].Length; c++)
            {
                var from = new Vector2(x, min.Y + (r + 1.1f) * unit);
                x += rows[r][c].Width * unit;
                buttons.Add((rows[r][c], r, c, from + new Vector2(unit * 0.05f), new Vector2(x, from.Y + unit) - new Vector2(unit * 0.05f)));
            }
        }
        return (buttons, min, min + size, unit);
    }

    static void Press(Button button)
    {
        switch (button.Act)
        {
            case Act.Type:
                if (button.Label.Length == 0) break;
                TextTyping.Type(button.Label);
                if (_shift && !_symbols) _shift = false; // one capital, as on a phone
                break;
            case Act.Shift: _shift = !_shift; _symbols = false; break;
            case Act.Page: _symbols = !_symbols; break;
            case Act.Space: TextTyping.Type(" "); break;
            case Act.Delete: TextTyping.Backspace(); break;
            case Act.Line: TextTyping.Type("\n"); break;
            case Act.Done: Finish(); break;
        }
    }

    static void Finish()
    {
        var box = _box!;
        Close();
        TextTyping.Submit();
        if (!box.StayAfterSubmit) UINavigation.Show(box);
    }

    public static bool HandlePointer(Scene scene, Vector2 screen, Vector2? pointer, bool down, bool wasDown)
    {
        if (_box is null) return false;
        if (TextTyping.Box != _box) { Close(); return false; }
        if (pointer is not { } p) return true;
        var (buttons, min, max, _) = Place(screen);
        var at = buttons.FindIndex(b => p.X >= b.Min.X && p.Y >= b.Min.Y && p.X < b.Max.X && p.Y < b.Max.Y);
        var inside = p.X >= min.X && p.Y >= min.Y && p.X < max.X && p.Y < max.Y;
        if (at >= 0 && (down || Input.MouseDelta.LengthSquared() > 0.25f)) (_row, _column) = (buttons[at].Row, buttons[at].Column);
        if (down && !wasDown)
        {
            _pressed = at + 1;
            if (!inside) { Close(); TextTyping.End(); return true; }
        }
        else if (!down && _pressed > 0)
        {
            if (_pressed == at + 1) Press(buttons[at].Button);
            _pressed = 0;
        }
        return true;
    }

    /// <summary>True if the gamepad did something here (a real keyboard's keys go on to the text box).</summary>
    public static bool HandleKeys(Scene scene, float dt)
    {
        if (_box is null) return false;
        if (TextTyping.Box != _box) { Close(); return false; }
        var rows = Rows();
        _row = Math.Clamp(_row, 0, rows.Count - 1);
        _column = Math.Clamp(_column, 0, rows[_row].Length - 1);
        var step = UINavigation.Stepped(dt);
        if (step is 3 or 4) _column = (_column + (step == 3 ? -1 : 1) + rows[_row].Length) % rows[_row].Length;
        if (step is 1 or 2)
        {
            // To the button above or below the middle of this one.
            float Start(int row, int column) => (rows.Max(r => r.Sum(b => b.Width)) - rows[row].Sum(b => b.Width)) / 2 + rows[row].Take(column).Sum(b => b.Width);
            var middle = Start(_row, _column) + rows[_row][_column].Width / 2;
            _row = (_row + (step == 1 ? -1 : 1) + rows.Count) % rows.Count;
            _column = Enumerable.Range(0, rows[_row].Length).MinBy(c => MathF.Abs(Start(_row, c) + rows[_row][c].Width / 2 - middle));
        }
        if (Input.RawPressed("Gamepad A")) { Press(rows[_row][_column]); return true; }
        if (Input.RawPressed("Gamepad X")) { TextTyping.Backspace(); return true; }
        if (Input.RawPressed("Gamepad Y")) { TextTyping.Type(" "); return true; }
        if (Input.RawPressed("Gamepad Left Shoulder")) { TextTyping.Nudge(-1); return true; }
        if (Input.RawPressed("Gamepad Right Shoulder")) { TextTyping.Nudge(1); return true; }
        if (Input.RawPressed("Gamepad Left Trigger")) { _shift = !_shift; _symbols = false; return true; }
        if (Input.RawPressed("Gamepad Start")) { Finish(); return true; }
        if (Input.RawPressed("Gamepad B"))
        {
            var box = _box;
            TextTyping.End(); // (closes this too)
            UINavigation.Show(box);
            return true;
        }
        return step != 0;
    }

    public static void Draw(IUIPainter painter, Vector2 screen)
    {
        if (_box is not { } box || TextTyping.Box != box) return;
        var (buttons, min, max, unit) = Place(screen);
        var look = UISystem.LookOf(box, box.Font);
        painter.Rect(min, max, new Vector4(0.06f, 0.07f, 0.1f, 1), unit * 0.15f);
        // The end of what's typed, as the box itself may be behind the keyboard.
        var size = unit * 0.45f;
        var shown = box.Kind == TextBoxKind.Password ? new string('•', TextTyping.Caret) : box.Text[..TextTyping.Caret];
        shown = shown[(shown.LastIndexOf('\n') + 1)..];
        var rest = box.Kind == TextBoxKind.Password ? new string('•', box.Text.Length - TextTyping.Caret) : box.Text[TextTyping.Caret..].Split('\n')[0];
        var (from, to) = (min + new Vector2(unit * 0.35f, unit * 0.2f), new Vector2(max.X - unit * 0.35f, min.Y + unit));
        var width = painter.Measure(shown, size, look).X;
        var x = from.X + MathF.Min(0, to.X - from.X - width - unit * 0.6f);
        painter.PushClip(from, to);
        painter.Text(new(x, from.Y + unit * 0.12f), shown, size, Vector4.One, look);
        painter.Rect(new(x + width, from.Y + unit * 0.1f), new(x + width + MathF.Max(1, unit * 0.03f), from.Y + unit * 0.62f), box.FocusColor, 0);
        if (rest.Length > 0) painter.Text(new(x + width, from.Y + unit * 0.12f), rest, size, new Vector4(1, 1, 1, 0.6f), look);
        painter.PopClip();
        foreach (var (button, row, column, a, b) in buttons)
        {
            if (button.Label.Length == 0) continue;
            var here = row == _row && column == _column;
            var lit = here || button.Act == Act.Shift && _shift;
            painter.Rect(a, b, here ? box.FocusColor : lit ? new Vector4(0.3f, 0.36f, 0.48f, 1) : button.Act == Act.Type ? new Vector4(0.16f, 0.19f, 0.25f, 1) : new Vector4(0.11f, 0.13f, 0.18f, 1), unit * 0.1f);
            UISystem.DrawText(painter, button.Label.Replace("<", "<noparse><</noparse>"), button.Act == Act.Type ? unit * 0.45f : unit * 0.32f, Vector4.One, a, b, TextAlign.Center, VerticalAlign.Middle, false, 1, look);
        }
    }
}
