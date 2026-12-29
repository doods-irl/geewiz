using System.Numerics;
using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>Which key of an action a <see cref="UIKeyBinding"/> is for: all of it, one way of a direction, or one end of an axis.</summary>
public enum BindingPart { Whole, Up, Down, Left, Right, Minus, Plus }

/// <summary>Whose controls a <see cref="UIKeyBinding"/> shows.</summary>
public enum BindingDevice
{
    Keyboard, Gamepad,
    /// <summary>Whichever the player touched last: for a prompt on the screen.</summary>
    LastUsed,
}

/// <summary>
/// A box showing the key an action is on. Click it (or press A or Enter on it), press another key, and the action is on that one; a right click, Delete or a gamepad's Y empties it. Made
/// for controls menus (<see cref="ControlsMenu"/> fills itself with these); not <see cref="Interactable"/>, it is a prompt that is always right.
/// </summary>
public sealed class UIKeyBinding : UIElement
{
    /// <summary>The action's name, as in Project Settings &gt; Input.</summary>
    public string Action { get; set; } = "Jump";
    public BindingPart Part { get; set; }
    public BindingDevice Device { get; set; }

    /// <summary>0 for the action's first key on that device, 1 for its second.</summary>
    public int Which { get; set; }

    /// <summary>When the key picked already does something else.</summary>
    public ClashRule WhenTaken { get; set; }

    /// <summary>Two at once can be picked too, such as Shift+F.</summary>
    public bool Combinations { get; set; }

    public float FontSize { get; set; } = 26;
    /// <summary>A .ttf or .otf in the project; none for the canvas's font.</summary>
    public string? Font { get; set; }
    public Vector4 Color { get; set; } = new(0.16f, 0.19f, 0.26f, 1);
    public Vector4 HoverColor { get; set; } = new(0.24f, 0.3f, 0.4f, 1);
    /// <summary>While it waits for a key.</summary>
    public Vector4 WaitingColor { get; set; } = new(0.22f, 0.45f, 0.85f, 1);
    public Vector4 TextColor { get; set; } = new(1, 1, 1, 1);
    /// <summary>The words when there is no key.</summary>
    public Vector4 EmptyColor { get; set; } = new(1, 0.55f, 0.4f, 1);
    public float CornerRadius { get; set; } = 8;
    public bool Interactable { get; set; } = true;

    /// <summary>A method called when another key was picked: on a script of this object or the nearest above it that has it, taking nothing or the UIKeyBinding.</summary>
    public string Method { get; set; } = "";

    /// <summary>Another key was picked since scripts last ran.</summary>
    [JsonIgnore, Hide] public bool Changed { get; internal set; }

    /// <summary>The place in the action's bindings it stands for.</summary>
    [JsonIgnore, Hide]
    public BindingSlot Slot => new(Action, Device == BindingDevice.Gamepad || Device == BindingDevice.LastUsed && Input.LastDevice == InputDevice.Gamepad ? InputDevice.Gamepad : InputDevice.KeyboardMouse,
        Part switch { BindingPart.Up or BindingPart.Minus => 0, BindingPart.Down or BindingPart.Plus => 1, BindingPart.Left => 2, BindingPart.Right => 3, _ => -1 }, Math.Max(0, Which));

    [JsonIgnore, Hide] public bool IsWaiting => Controls.ListeningFor is { } slot && slot == Slot;

    internal override bool Interactive => Interactable && Controls.CanChange(Slot);

    /// <summary>Waits for a key, as a click does.</summary>
    public void Listen() => Controls.Listen(Slot, WhenTaken, Combinations, done: result =>
    {
        if (!result.Bound) return;
        Changed = true;
        UISystem.CallUp(this, Method);
    });

    /// <summary>Leaves the action without this key.</summary>
    public void Clear()
    {
        if (!Interactive || Controls.Get(Slot).Length == 0) return;
        Controls.Clear(Slot);
        Changed = true;
        UISystem.CallUp(this, Method);
    }

    internal void Draw(IUIPainter painter, float scale, Vector2 min, Vector2 max, bool hovered)
    {
        var waiting = IsWaiting;
        var fixedKey = Interactable && !Interactive;
        var fill = waiting ? WaitingColor * new Vector4(1, 1, 1, 0.75f + 0.25f * MathF.Sin((float)RichText.Now * 6)) : hovered ? HoverColor : Color;
        painter.Rect(min, max, fixedKey ? fill with { W = fill.W * 0.4f } : fill, CornerRadius * scale);
        var label = waiting ? Device == BindingDevice.Gamepad ? "Press a button…" : "Press a key…" : Controls.Label(Slot);
        var color = fixedKey ? TextColor with { W = TextColor.W * 0.6f } : label.Length == 0 ? EmptyColor : TextColor;
        if (label.Length == 0) label = "—";
        var look = UISystem.LookOf(this, Font);
        var size = FontSize * scale;
        var room = max.X - min.X - 16 * scale;
        var width = painter.Measure(label, size, look).X;
        if (width > room && room > 0) size *= MathF.Max(room / width, 0.4f);
        UISystem.DrawText(painter, label, size, color, min, max, TextAlign.Center, VerticalAlign.Middle, false, scale, look);
    }
}

/// <summary>
/// Makes the menu it is on a controls menu. As the game starts, the first list in it (<see cref="UILayoutGroup"/>) gets a line for every action in Project Settings &gt; Input that isn't in
/// it yet, each with its <see cref="UIKeyBinding"/> boxes, under a heading for each group. A text called "Message" says what happened ("Jump is F. Interact is Space now.").
/// </summary>
public sealed class ControlsMenu : Component
{
    /// <summary>Adds lines for actions the list doesn't have. Off: only the lines made by hand.</summary>
    public bool FillByItself { get; set; } = true;
    /// <summary>A box for a second key.</summary>
    public bool SecondKey { get; set; }
    public bool Gamepad { get; set; } = true;
    public ClashRule WhenTaken { get; set; }
    public bool Combinations { get; set; }

    public float RowHeight { get; set; } = 52;
    public float BoxWidth { get; set; } = 210;
    public float FontSize { get; set; } = 26;
    public Vector4 RowColor { get; set; } = new(1, 1, 1, 0.04f);
    public Vector4 HeadingColor { get; set; } = new(0.55f, 0.75f, 1, 1);

    UIText? _text;
    int _said = -1;

    /// <summary>The list the lines go in.</summary>
    [JsonIgnore, Hide] public UILayoutGroup? List => Entity?.SelfAndDescendants().Select(e => e.Get<UILayoutGroup>()).FirstOrDefault(g => g is not null);

    /// <summary>The actions with nothing in the list yet.</summary>
    public IReadOnlyList<InputAction> Missing()
    {
        var there = List?.Entity!.SelfAndDescendants().Select(e => e.Get<UIKeyBinding>()).OfType<UIKeyBinding>().Select(b => b.Action).ToHashSet(StringComparer.OrdinalIgnoreCase) ?? [];
        return [.. Input.Settings.Actions.Where(a => a.CanRebind && a.Name.Length > 0 && !there.Contains(a.Name))];
    }

    /// <summary>The lines (and headings) for these actions, for whoever puts them in the list.</summary>
    public IEnumerable<Entity> Lines(IReadOnlyList<InputAction> actions)
    {
        foreach (var group in actions.GroupBy(a => a.Group, StringComparer.OrdinalIgnoreCase))
        {
            if (group.Key.Length > 0)
            {
                var heading = new Entity { Name = group.Key };
                heading.Add(new UIText { Text = group.Key, Size = new(200, RowHeight), FontSize = FontSize, Color = HeadingColor, Align = TextAlign.Left, VerticalAlign = VerticalAlign.Bottom });
                yield return heading;
            }
            foreach (var action in group)
            {
                BindingPart[] parts = !action.Bindings.Any(b => b.Contains('|')) ? [BindingPart.Whole]
                    : action.Type == InputActionType.Vector ? [BindingPart.Up, BindingPart.Down, BindingPart.Left, BindingPart.Right] : [BindingPart.Minus, BindingPart.Plus];
                var padKeys = action.Bindings.FirstOrDefault(b => b.StartsWith("Gamepad ", StringComparison.Ordinal))?.Contains('|') == true;
                foreach (var part in parts) yield return Line(action, part, first: part == parts[0], padKeys);
            }
        }
    }

    Entity Line(InputAction action, BindingPart part, bool first, bool padKeys)
    {
        var slot = new UIKeyBinding { Action = action.Name, Part = part }.Slot;
        var row = new Entity { Name = Controls.Name(slot) };
        row.Add(new UIPanel { Size = new(200, RowHeight), Color = RowColor, CornerRadius = 6 });
        void Child(Entity child) { child.Parent = row; row.Children.Add(child); }
        var name = new Entity { Name = "Name" };
        name.Add(new UIText { Text = Controls.Name(slot), Anchor = UIAnchor.Left, Offset = new(18, 0), Size = new(340, RowHeight), FontSize = FontSize, Align = TextAlign.Left, ShrinkToFit = true, Wrap = false });
        Child(name);
        var columns = 1 + (SecondKey ? 1 : 0) + (Gamepad ? 1 : 0);
        var column = 0;
        void Box(string called, BindingDevice device, BindingPart which, int nth)
        {
            var at = columns - 1 - column++;
            if (called.Length == 0) return;
            var box = new Entity { Name = called };
            box.Add(new UIKeyBinding
            {
                Action = action.Name, Part = which, Device = device, Which = nth, WhenTaken = WhenTaken, Combinations = Combinations, FontSize = FontSize * 0.92f,
                Anchor = UIAnchor.Right, Offset = new(-6 - at * (BoxWidth + 8), 0), Size = new(BoxWidth, RowHeight - 8),
            });
            Child(box);
        }
        Box("Key", BindingDevice.Keyboard, part, 0);
        if (SecondKey) Box(part == BindingPart.Whole && action.Type == InputActionType.Vector ? "" : "Second Key", BindingDevice.Keyboard, part, 1);
        // A stick is all four ways at once: one box, on the first line.
        if (Gamepad) Box(padKeys || first ? "Gamepad" : "", BindingDevice.Gamepad, padKeys ? part : BindingPart.Whole, 0);
        return row;
    }

    internal static void StartAll(Scene scene)
    {
        foreach (var menu in scene.All().Select(e => e.Get<ControlsMenu>()).OfType<ControlsMenu>().Where(m => m is { Enabled: true, FillByItself: true }).ToList())
            if (menu.List?.Entity is { } list)
                foreach (var line in menu.Lines(menu.Missing()).ToList()) scene.Attach(line, list);
    }

    internal static void UpdateAll(Scene scene)
    {
        foreach (var menu in scene.Active<ControlsMenu>()) menu.Say();
    }

    void Say()
    {
        if (!Enabled) return;
        _text ??= Entity?.SelfAndDescendants().FirstOrDefault(e => e.Name == "Message")?.Get<UIText>();
        if (_text is null) return;
        if (Controls.ListeningFor is { } slot)
        {
            _said = -1;
            _text.Text = $"Press {(slot.Device == InputDevice.Gamepad ? "a button" : "a key")} for {Controls.Name(slot)}   ({(Controls.EscapeCancels ? "Escape leaves it, " : "")}{MathF.Ceiling(Controls.ListeningLeft):0})";
        }
        else if (_said != Controls.Version) (_said, _text.Text) = (Controls.Version, Controls.Message);
    }
}

/// <summary>On a button: a click puts the controls back as the project has them.</summary>
public sealed class ResetControls : Component
{
    /// <summary>Only this action; empty: every key.</summary>
    public string Action { get; set; } = "";
    /// <summary>The sensitivities, inverted looking and shaking too.</summary>
    public bool SettingsToo { get; set; }

    public void Do()
    {
        if (Action.Length > 0) Controls.Reset(Action);
        else if (SettingsToo) Controls.ResetAll();
        else Controls.ResetBindings();
    }

    internal static void ButtonClicked(Entity button)
    {
        if (button.Get<ResetControls>() is { Enabled: true } reset) reset.Do();
    }
}
