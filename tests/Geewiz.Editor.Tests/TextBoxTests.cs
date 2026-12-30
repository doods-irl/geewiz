using System.Numerics;

namespace Geewiz.Editor.Tests;

public sealed class FormScript : Script
{
    public string Sent = "";
    public int Chosen = -1;
    public void Send(UITextBox box) { Sent = box.Text; box.Text = ""; }
    public void Pick(UIDropdown dropdown) => Chosen = dropdown.Selected;
}

/// <summary>Typing in text boxes, choosing from dropdowns, the on-screen keyboard and dragging lists.</summary>
public class TextBoxTests : IDisposable
{
    static readonly Vector2 Screen = new(1000, 1000);
    readonly Scene _scene = new();
    readonly Entity _canvas = new() { Name = "Canvas" };
    readonly RecordingPainter _painter = new();
    readonly FormScript _script = new();

    public TextBoxTests()
    {
        _canvas.Add(new Canvas { ReferenceHeight = 1000 });
        _canvas.Add(_script);
        _scene.Attach(_canvas, null);
        UISystem.Reset();
        RichText.SetTestTime(100);
        Input.Update(new InputFrame());
        Input.Update(new InputFrame());
    }

    public void Dispose()
    {
        UISystem.Reset();
        RichText.SetTestTime(null);
        Input.Update(new InputFrame());
        Input.Update(new InputFrame());
    }

    T Add<T>(T element, float y, Entity? parent = null) where T : UIElement
    {
        (element.Anchor, element.Offset, element.Size) = (UIAnchor.TopLeft, new Vector2(100, y), new Vector2(400, 60));
        var entity = new Entity { Name = typeof(T).Name };
        entity.Add(element);
        _scene.Attach(entity, parent ?? _canvas);
        return element;
    }

    void Frame(string typed = "", params string[] held)
    {
        var frame = new InputFrame { Typed = typed, Command = held.Contains("Control") };
        foreach (var control in held) frame.Values[control] = 1;
        Input.Update(frame);
        UINavigation.Update(_scene, Screen, 1 / 60f);
        UISystem.Draw(_scene, Screen, _painter);
    }

    void Tap(params string[] keys) { Frame("", keys); Frame("", keys[..^1]); }
    void Mouse(float x, float y, bool down) => UISystem.HandlePointer(_scene, Screen, new Vector2(x, y), down);
    void Click(float x, float y) { UISystem.Draw(_scene, Screen, _painter); Mouse(x, y, false); Mouse(x, y, true); Mouse(x, y, false); }

    [Fact]
    public void ClickingAndTyping_ChangesTheText_AndHidesTheKeysFromTheGame()
    {
        var box = Add(new UITextBox(), 100);
        Assert.False(box.IsFocused);
        Click(300, 130);
        Assert.True(box.IsFocused);
        Frame("w", "W");
        Assert.False(Input.Down(Key.W));
        Assert.Equal("", Input.Typed);
        Assert.True(box.Changed);
        Frame("é€");
        Assert.Equal("wé€", box.Text);
        Tap("Backspace");
        Assert.Equal("wé", box.Text);
        Click(300, 700); // elsewhere
        Assert.False(box.IsFocused);
        Frame("w", "W");
        Assert.Equal("w", Input.Typed);
        Assert.True(Input.Down(Key.W));
    }

    [Fact]
    public void Enter_Submits_AndIsntPassedOn_UntilLetGo()
    {
        var box = Add(new UITextBox { Method = "Send", StayAfterSubmit = true }, 100);
        box.Focus();
        Frame("Hello");
        Frame("", "Enter");
        Assert.Equal(("Hello", ""), (_script.Sent, box.Text));
        Assert.True(box.Submitted && box.IsFocused);
        Frame();
        box.StayAfterSubmit = false;
        Frame("Bye");
        Frame("", "Enter");
        Assert.False(box.IsFocused);
        Assert.Equal("Bye", _script.Sent);
        Frame("", "Enter");
        Assert.False(Input.Down(Key.Enter)); // still the same press
        Frame();
        Frame("", "Enter");
        Assert.True(Input.Pressed(Key.Enter));
    }

    [Fact]
    public void Escape_PutsBackWhatWasThere_AndTabGoesOn()
    {
        var (first, second) = (Add(new UITextBox { Text = "Old" }, 100), Add(new UITextBox(), 200));
        first.Focus();
        Frame("New");
        Assert.Equal("New", first.Text); // it was all selected
        Tap("Tab");
        Assert.True(second.IsFocused);
        Tap("Shift", "Tab");
        Frame();
        Assert.True(first.IsFocused);
        Frame("er");
        Tap("Escape");
        Assert.Equal("New", first.Text);
        Assert.False(first.IsFocused);
    }

    [Fact]
    public void Cursor_Words_Selection_Clipboard_AndUndo()
    {
        var box = Add(new UITextBox { Text = "one two three" }, 100);
        box.Focus();
        Tap("End");
        Tap("Control", "Left");
        Assert.Equal(8, TextTyping.Caret);
        Tap("Control", "Shift", "Left");
        Assert.Equal((4, 8), TextTyping.Selection);
        Tap("Control", "X");
        Assert.Equal("one three", box.Text);
        Tap("Home");
        Tap("Control", "V");
        Assert.Equal("two one three", box.Text);
        Tap("Control", "Z");
        Tap("Control", "Z");
        Assert.Equal("one two three", box.Text);
        Tap("Control", "Y");
        Assert.Equal("one three", box.Text);
        // An accent added to a letter goes with it, and so does an emoji made of several parts.
        box.Text = "ae\u0301👩‍🚀";
        Frame();
        Tap("End");
        Tap("Backspace");
        Assert.Equal("ae\u0301", box.Text);
        Tap("Backspace");
        Assert.Equal("a", box.Text);
    }

    [Fact]
    public void HoldingBackspace_Repeats_AfterAPause()
    {
        var box = Add(new UITextBox { Text = new string('x', 50) }, 100);
        box.Focus();
        Tap("End");
        Frame("", "Backspace");
        for (var i = 0; i < 20; i++) Frame("", "Backspace");
        Assert.Equal(49, box.Text.Length);
        for (var i = 0; i < 60; i++) Frame("", "Backspace");
        Assert.InRange(box.Text.Length, 5, 35);
    }

    [Theory]
    [InlineData(TextBoxKind.WholeNumber, "-1a2.5", "-125")]
    [InlineData(TextBoxKind.Number, "1,5x.2", "1.52")]
    [InlineData(TextBoxKind.Name, "Zoë <b>7", "Zoë b7")]
    public void ABox_TakesOnlyItsKind_TypedOrPasted(TextBoxKind kind, string typed, string expected)
    {
        var box = Add(new UITextBox { Kind = kind }, 100);
        box.Focus();
        foreach (var c in typed) Frame(c.ToString());
        Assert.Equal(expected, box.Text);
        box.Text = "";
        Clipboard.Text = typed.Replace(',', '.');
        Tap("Control", "V");
        Assert.Equal(expected, box.Text);
    }

    [Fact]
    public void Length_IsLimited_AndAPasswordIsDots()
    {
        var box = Add(new UITextBox { MaxLength = 5, Kind = TextBoxKind.Password }, 100);
        box.Focus();
        Clipboard.Text = "secret stuff";
        Tap("Control", "V");
        Assert.Equal("secre", box.Text);
        _painter.Texts.Clear();
        Frame();
        Assert.Contains("•••••", _painter.Texts);
        Assert.DoesNotContain(_painter.Texts, t => t.Contains("secre"));
        Tap("Control", "A");
        Tap("Control", "C");
        Assert.Equal("secret stuff", Clipboard.Text);
    }

    [Fact]
    public void TheMouse_PlacesTheCursor_Drags_AndDoubleClicksAWord()
    {
        // The test painter's letters are half the font size wide: 15.
        var box = Add(new UITextBox { Text = "hello big world" }, 100);
        Click(100 + 12 + 15 * 5, 130);
        Assert.Equal(5, TextTyping.Caret);
        Mouse(100 + 12 + 15 * 2, 130, false);
        RichText.SetTestTime(102);
        Mouse(100 + 12 + 15 * 2, 130, true);
        Mouse(100 + 12 + 15 * 7, 130, true);
        Assert.Equal((2, 7), TextTyping.Selection);
        Mouse(100 + 12 + 15 * 7, 130, false);
        RichText.SetTestTime(104);
        Click(100 + 12 + 15 * 7, 130);
        Click(100 + 12 + 15 * 7, 130);
        Assert.Equal((6, 9), TextTyping.Selection);
        Click(100 + 12 + 15 * 7, 130);
        Assert.Equal((0, 15), TextTyping.Selection);
        Assert.Equal(0, _painter.Depth);
    }

    [Fact]
    public void ALongText_ScrollsWithTheCursor_AndSeveralLinesWrap()
    {
        var box = Add(new UITextBox { Text = new string('a', 60) }, 100);
        box.Focus();
        Tap("End");
        Assert.InRange(box.Scroll.X, 60 * 15 - 376 - 5, 60 * 15 - 376 + 5);
        Tap("Home");
        Assert.Equal(0, box.Scroll.X);

        var notes = Add(new UITextBox { MultiLine = true, Text = "one two three four five six seven" }, 300);
        notes.Focus();
        Frame();
        Assert.Equal(2, notes.Lines.Count); // 25 letters across
        Assert.Equal("one two three four five ", notes.Text[..notes.Lines[1].From]);
        Tap("Home");
        Tap("Control", "Home");
        Tap("Down");
        Assert.Equal(notes.Lines[1].From, TextTyping.Caret);
        Tap("Enter"); // the line broke here anyway
        Assert.Equal(2, notes.Lines.Count);
        Tap("Enter");
        Assert.Equal(3, notes.Lines.Count);
        Assert.Contains("\n", notes.Text);
        Assert.True(notes.IsFocused);
    }

    [Fact]
    public void WithAGamepad_AKeyboardOpens_AndTypes()
    {
        var menu = new Entity { Name = "Menu" };
        menu.Add(new UIMenu { Id = "Main", StartVisible = true });
        _scene.Attach(menu, _canvas);
        var box = Add(new UITextBox { Kind = TextBoxKind.Name, Method = "Send" }, 100, menu);
        Tap("Gamepad DPad Down"); // shows the highlight
        Tap("Gamepad A");
        Assert.True(box.IsFocused && ScreenKeyboard.IsOpen);
        Tap("Gamepad A");          // Q: a capital first
        Tap("Gamepad DPad Right");
        Tap("Gamepad A");          // then w
        Tap("Gamepad Y");
        Tap("Gamepad DPad Up");
        Tap("Gamepad A");          // 2 is over w
        Assert.Equal("Qw 2", box.Text);
        Tap("Gamepad X");
        Frame("", "Gamepad Start");
        Assert.Equal("Qw ", _script.Sent);
        Assert.False(ScreenKeyboard.IsOpen || box.IsFocused);
        Frame();
        Assert.Same(box, UINavigation.Focused);
    }

    [Fact]
    public void ADropdown_OpensOverEverything_AndIsChosenByMouse()
    {
        var dropdown = Add(new UIDropdown { Options = ["Low", "Medium", "High"], Selected = 0, Method = "Pick", FontSize = 40 }, 100);
        var under = Add(new UIButton(), 170);
        Click(300, 130);
        Assert.True(dropdown.IsOpen);
        Click(300, 164 + 60 * 1 + 30); // the second row, over the button
        Assert.False(dropdown.IsOpen || under.Clicked);
        Assert.Equal((1, "Medium", true, 1), (dropdown.Selected, dropdown.Value, dropdown.Changed, _script.Chosen));
        Click(300, 130);
        Click(800, 900); // elsewhere: closed, nothing chosen
        Assert.False(dropdown.IsOpen);
        Assert.Equal(1, dropdown.Selected);
        Assert.Equal(0, _painter.Depth);
    }

    [Fact]
    public void ADropdown_AtTheBottom_OpensUpwards_AndWorksWithKeys()
    {
        var dropdown = Add(new UIDropdown { Options = [.. Enumerable.Range(1, 20).Select(i => $"Item {i}")], Selected = 2 }, 900);
        UISystem.Draw(_scene, Screen, _painter);
        DropdownList.Open(dropdown);
        var (min, max, row) = DropdownList.Place(Screen);
        Assert.True(max.Y <= 900 && min.Y >= 0);
        Assert.Equal(7 * row, max.Y - min.Y, 0.1f);
        Tap("Down");
        Tap("Gamepad DPad Down");
        Assert.Equal(4, DropdownList.Pointed);
        Tap("End");
        Tap("Enter");
        Assert.Equal(19, dropdown.Selected);
        DropdownList.Open(dropdown);
        Tap("Up");
        Tap("Escape");
        Assert.Equal(19, dropdown.Selected);
        Assert.False(dropdown.IsOpen);
    }

    [Fact]
    public void DraggingAList_ScrollsIt_WithoutClickingTheRow()
    {
        var list = Add(new UILayoutGroup { Scrollable = true, DragToScroll = true, Padding = 0, Spacing = 0 }, 100);
        list.Size = new Vector2(400, 200);
        var rows = Enumerable.Range(0, 10).Select(_ => Add(new UIButton(), 0, list.Entity)).ToList();
        Mouse(200, 250, false);
        Mouse(200, 250, true);
        Mouse(200, 245, true);
        Assert.Equal(0, list.ScrollOffset);
        Mouse(200, 170, true);
        Assert.Equal(80, list.ScrollOffset, 0.1f);
        Mouse(200, 170, false);
        Assert.DoesNotContain(rows, r => r.Clicked);
        for (var i = 0; i < 400; i++) Mouse(200, 170, false); // glides and stops
        Mouse(200, 170, true);
        Mouse(200, 170, false);
        Assert.Single(rows, r => r.Clicked);
    }

    [Fact]
    public void NewElements_AreSavedAndCopied()
    {
        Add(new UITextBox { Text = "Seed 7", Kind = TextBoxKind.Name, MultiLine = true, Font = "Assets/Fonts/A.ttf" }, 100);
        Add(new UIDropdown { Options = ["A", "B"], Selected = 1 }, 200);
        var back = SceneFile.Deserialize(SceneFile.Serialize(_scene));
        var box = back.All().Select(e => e.Get<UITextBox>()).OfType<UITextBox>().Single();
        Assert.Equal(("Seed 7", TextBoxKind.Name, true, "Assets/Fonts/A.ttf"), (box.Text, box.Kind, box.MultiLine, box.Font));
        var dropdown = back.All().Select(e => e.Get<UIDropdown>()).OfType<UIDropdown>().Single();
        Assert.Equal(["A", "B"], dropdown.Options); // not added to the usual three
        Assert.Equal("B", dropdown.Value);
    }

    [Fact]
    public void ShrinkToFit_DrawsSmaller_OnlyWhenItMust()
    {
        var text = Add(new UIText { Text = "short", FontSize = 40, ShrinkToFit = true, Wrap = false }, 100);
        var painter = new PlacingPainter();
        UISystem.Draw(_scene, Screen, painter);
        Assert.Equal(40, painter.Texts.Single().Size);
        text.Text = "something much longer than the box";
        painter.Texts.Clear();
        UISystem.Draw(_scene, Screen, painter);
        var drawn = painter.Texts.Single();
        Assert.InRange(drawn.Size, 20, 24);
        Assert.True(drawn.Text.Length * drawn.Size * 0.5f <= 400.5f);
    }
}
