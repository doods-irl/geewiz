using System.Numerics;

namespace Geewiz;

/// <summary>
/// Moving around game menus without a mouse. While a <see cref="UIMenu"/> that is <see cref="UIMenu.Navigable"/> is
/// showing, the D-pad, the left stick or the arrow keys move a highlight between its buttons, sliders and toggles
/// (to the nearest one in that direction); A or Enter presses it, left and right nudge a slider, and B or Escape goes
/// back to the menu's <see cref="UIMenu.BackMenu"/>. Moving the mouse hands control back to it. Everything on screen
/// that can be pressed is reached, in or out of a menu, except inside a menu that isn't navigable.
/// </summary>
/// <summary>A way to move between controls with a D-pad, the left stick or the arrow keys.</summary>
public enum NavigationDirection { Up, Down, Left, Right }

public static class UINavigation
{
    /// <summary>How long a direction is held before it starts repeating, and how often it repeats after that.</summary>
    const float RepeatDelay = 0.4f, RepeatInterval = 0.12f;

    /// <summary>How far a stick has to be pushed to count as a direction.</summary>
    const float StickThreshold = 0.6f;

    /// <summary>How much of a slider's range one left or right nudge moves.</summary>
    const float SliderStep = 0.05f;

    [ThreadStatic] static UIElement? _focused;
    [ThreadStatic] static List<UIMenu>? _showing;
    [ThreadStatic] static bool _visible;
    [ThreadStatic] static int _heldDirection; // 0 none, else 1 up, 2 down, 3 left, 4 right
    [ThreadStatic] static float _heldFor;

    /// <summary>The highlighted element, or null when nothing is (the mouse is in charge, or nothing has been pressed yet).</summary>
    public static UIElement? Focused => _visible ? _focused : null;

    /// <summary>Highlights an element (a menu's default button, say). It shows once the player uses a gamepad or the keyboard.</summary>
    public static void Focus(UIElement? element) => _focused = element;

    /// <summary>Highlights an element at once.</summary>
    internal static void Show(UIElement element) => (_focused, _visible) = (element, true);

    /// <summary>Whether a menu that can be navigated is showing.</summary>
    public static bool IsActive(Scene scene) => NavigableMenus(scene).Count > 0;

    internal static void Reset() => (_focused, _visible, _heldDirection, _heldFor, _showing) = (null, false, 0, 0, null);

    /// <summary>
    /// Once per frame while playing, after <see cref="UISystem.HandlePointer"/>: reads the gamepad and keyboard
    /// (through <see cref="Input"/>) and moves, nudges or presses what is highlighted.
    /// </summary>
    public static void Update(Scene scene, Vector2 screen, float? deltaSeconds = null)
    {
        var dt = deltaSeconds ?? Time.UnscaledDelta;
        if (UISystem.HandleKeys(scene, screen, dt)) return; // typing, an open list or the on-screen keyboard
        UIInventory.Keys(scene);
        var menus = NavigableMenus(scene);
        if (menus.Count == 0) { Reset(); _showing = menus; return; }

        var candidates = UISystem.Layout(scene, screen).SelectMany(c => c.Elements)
            .Where(e => e.Interactive && !InsideLeftAlone(scene, e.Entity)).ToList();
        if (_focused is not null && !candidates.Contains(_focused))
        {
            // What was highlighted went away (another menu opened): carry on at the new menu's first control.
            _focused = _visible ? candidates.FirstOrDefault() : null;
        }

        var direction = HeldDirection();
        var submit = Input.RawPressed("Gamepad A") || Input.RawPressed("Enter");
        // (Not the press that opened this menu: a game's Pause is often on Escape too.)
        var cancel = (Input.RawPressed("Gamepad B") || Input.RawPressed("Escape")) && (_showing is null || menus.Any(_showing.Contains));
        _showing = menus;
        var tab = Input.RawPressed("Tab") ? (Input.Raw("Shift") >= 0.5f ? -1 : 1) : 0;
        var steps = direction == 0 ? 0 : RepeatedStep(direction, dt);
        if (direction == 0) (_heldDirection, _heldFor) = (0, 0);

        var empty = _focused is UIKeyBinding && (Input.RawPressed("Gamepad Y") || Input.RawPressed("Delete") || Input.RawPressed("Backspace"));

        var (half, use) = _focused is UIInventory or UIBoard ? (Input.RawPressed("Gamepad X"), Input.RawPressed("Gamepad Y") || Input.RawPressed("U")) : (false, false);
        var used = half || use || steps > 0 || submit || cancel || empty || tab != 0;
        var mouse = Input.MousePressed(0) || Input.MouseDelta.LengthSquared() > 0.25f;
        if (mouse && !used) _visible = false;

        if (used)
        {
            if (!_visible)
            {
                // The first press only shows where you are (or picks the first control), without also moving.
                _visible = true;
                _focused ??= candidates.FirstOrDefault();
                steps = 0;
                submit = empty = half = use = false;
                tab = 0;
            }
            else
            {
                if (steps > 0) Step(candidates, direction);
                if (tab != 0) Tab(candidates, tab);
                if (submit && _focused is not null) UISystem.Activate(scene, _focused);
                if (half || use) { (_focused as UIInventory)?.Button(half, use); (_focused as UIBoard)?.PressOther(); }
                if (empty) ((UIKeyBinding)_focused!).Clear();
            }
            if (_focused!=null) UISystem.Reveal(_focused);
            if (cancel) GoBack(scene, menus);
        }

        // The right stick scrolls the list the highlight is in.
        var push = Input.RawVector("Gamepad Right Stick");
        if (_visible && _focused is not null && push.Length() > 0.2f)
            for (var parent = _focused.Entity?.Parent; parent is not null; parent = parent.Parent)
                if (parent.Get<UILayoutGroup>() is { Enabled: true, MaxScroll: > 0 } list) { list.Move((list.Horizontal ? push.X : -push.Y) * 1400 * dt); break; }

        if (_visible && _focused is not null) _focused.Hovered = true; // looks hovered
    }

    /// <summary>The direction that moves one step now (1 up, 2 down, 3 left, 4 right), or 0: at once when pushed, then repeating.</summary>
    internal static int Stepped(float dt)
    {
        var direction = HeldDirection();
        if (direction == 0) { (_heldDirection, _heldFor) = (0, 0); return 0; }
        return RepeatedStep(direction, dt) > 0 ? direction : 0;
    }

    // ---------------------------------------------------------------- input

    /// <summary>The way being pushed this frame (D-pad, stick or arrow keys), as 1 up, 2 down, 3 left, 4 right, or 0.</summary>
    static int HeldDirection()
    {
        var x = Input.Raw("Gamepad DPad Right") - Input.Raw("Gamepad DPad Left") + Input.Raw("Right") - Input.Raw("Left");
        var y = Input.Raw("Gamepad DPad Up") - Input.Raw("Gamepad DPad Down") + Input.Raw("Up") - Input.Raw("Down");
        var stick = Input.RawVector("Gamepad Left Stick");
        if (MathF.Max(MathF.Abs(x), MathF.Abs(y)) < 0.5f && stick.Length() >= StickThreshold) (x, y) = (stick.X, stick.Y);
        if (MathF.Max(MathF.Abs(x), MathF.Abs(y)) < 0.5f) return 0;
        return MathF.Abs(x) > MathF.Abs(y) ? (x > 0 ? 4 : 3) : (y > 0 ? 1 : 2);
    }

    /// <summary>Whether the held direction moves one step now: at once on first push, then after a pause, then steadily.</summary>
    static int RepeatedStep(int direction, float dt)
    {
        if (direction != _heldDirection)
        {
            (_heldDirection, _heldFor) = (direction, 0);
            return 1;
        }
        _heldFor += dt;
        if (_heldFor < RepeatDelay) return 0;
        _heldFor -= RepeatInterval;
        return 1;
    }

    // ---------------------------------------------------------------- moving

    static void Step(List<UIElement> candidates, int direction)
    {
        if (_focused is null) { _focused = candidates.FirstOrDefault(); return; }
        if (_focused is UISlider { Interactable: true } slider && direction is 3 or 4)
        {
            UISystem.SetSlider(slider, slider.Value + (direction == 4 ? 1 : -1) * (slider.Max - slider.Min) * SliderStep);
            return;
        }
        if (_focused is UIInventory slots && slots.Step(direction)) return;
        if (_focused is UITrade lines && lines.Step(direction)) return;
        if (_focused is UIBoard board && board.Step(direction)) return;
        var way = direction switch { 1 => new Vector2(0, -1), 2 => new Vector2(0, 1), 3 => new Vector2(-1, 0), _ => new Vector2(1, 0) }; // screen Y runs down
        if (Nearest(candidates, _focused, way) is { } next) _focused = next;
    }

    /// <summary>The control closest in a direction: mostly ahead of this one, preferring those straight on.</summary>
    static UIElement? Nearest(List<UIElement> candidates, UIElement from, Vector2 way)
    {
        var origin = Centre(from);
        UIElement? best = null;
        var bestScore = float.MaxValue;
        foreach (var other in candidates)
        {
            if (other == from) continue;
            var offset = Centre(other) - origin;
            var along = Vector2.Dot(offset, way);
            if (along <= 0.01f) continue;
            var across = MathF.Abs(offset.X * way.Y - offset.Y * way.X);
            var score = along + across * (across > along * 2.5f ? 4 : 2); // way off to the side counts for more
            if (score < bestScore) (best, bestScore) = (other, score);
        }
        return best;
    }

    static Vector2 Centre(UIElement element) => element.ScreenPosition + element.ScreenSize / 2;

    /// <summary>Where one press of a direction goes from a control: <see cref="To"/> null is a dead end; a slider's left and right nudge it instead (<see cref="Nudges"/>).</summary>
    public sealed record Link(UIElement From, NavigationDirection Direction, UIElement? To, bool Nudges);

    /// <summary>A menu's controller navigation laid out: the control that is highlighted first, every move from every control, and the controls a gamepad can't reach from the first.</summary>
    public sealed record NavigationMap(UIElement? First, IReadOnlyList<Link> Links, IReadOnlyList<UIElement> Unreachable);

    /// <summary>
    /// The navigation a player would get in the menus showing now, worked out the way <see cref="Update"/> moves (nearest control in each direction), for an
    /// editor to draw: which way leads where, where it leads nowhere, and what can't be reached with the D-pad at all (Tab still cycles through everything).
    /// </summary>
    public static NavigationMap Map(Scene scene, Vector2 screen)
    {
        if (NavigableMenus(scene).Count == 0) return new(null, [], []);
        var candidates = UISystem.Layout(scene, screen).SelectMany(c => c.Elements).Where(e => e.Interactive && !InsideLeftAlone(scene, e.Entity)).ToList();
        var links = new List<Link>();
        foreach (var from in candidates)
            foreach (var direction in (NavigationDirection[])[NavigationDirection.Up, NavigationDirection.Down, NavigationDirection.Left, NavigationDirection.Right])
            {
                if (from is UISlider { Interactable: true } && direction is NavigationDirection.Left or NavigationDirection.Right)
                {
                    links.Add(new Link(from, direction, from, true));
                    continue;
                }
                var way = direction switch { NavigationDirection.Up => new Vector2(0, -1), NavigationDirection.Down => new Vector2(0, 1), NavigationDirection.Left => new Vector2(-1, 0), _ => new Vector2(1, 0) };
                links.Add(new Link(from, direction, Nearest(candidates, from, way), false));
            }
        var first = candidates.FirstOrDefault();
        var reached = new HashSet<UIElement>();
        var queue = new Queue<UIElement>();
        if (first is not null) { reached.Add(first); queue.Enqueue(first); }
        while (queue.Count > 0)
        {
            var at = queue.Dequeue();
            foreach (var link in links)
                if (link.From == at && link.To is { } to && reached.Add(to)) queue.Enqueue(to);
        }
        return new(first, links, [.. candidates.Where(c => !reached.Contains(c))]);
    }

    /// <summary>Tab goes to the next control in the order they were made, Shift+Tab the one before; it wraps round.</summary>
    static void Tab(List<UIElement> candidates, int by)
    {
        if (candidates.Count == 0) return;
        var index = _focused is null ? -1 : candidates.IndexOf(_focused);
        _focused = candidates[((index < 0 ? (by > 0 ? -1 : 0) : index) + by + candidates.Count) % candidates.Count];
    }

    static void GoBack(Scene scene, List<UIMenu> menus)
    {
        var back = menus.Select(m => m.BackMenu).FirstOrDefault(b => !string.IsNullOrWhiteSpace(b));
        if (back is not null) UIMenu.Show(scene, back);
    }

    // ---------------------------------------------------------------- which menus

    static List<UIMenu> NavigableMenus(Scene scene) =>
        [.. scene.Active<UIMenu>().Where(m => m.Navigable && m.Enabled)];

    /// <summary>Inside a showing menu that has navigation turned off (so a gamepad doesn't wander into it).</summary>
    static bool InsideLeftAlone(Scene scene, Entity? entity) =>
        scene.Active<UIMenu>().Any(m => m.Enabled && !m.Navigable && IsWithin(entity, m.Entity));

    static bool IsWithin(Entity? entity, Entity? ancestor)
    {
        for (var current = entity; current is not null; current = current.Parent)
            if (current == ancestor) return true;
        return false;
    }
}
