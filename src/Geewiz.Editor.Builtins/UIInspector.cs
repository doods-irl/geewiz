using System.Numerics;
using System.Reflection;

namespace Geewiz.Editor.Builtins;

/// <summary>A rectangle in UI pixels (at the reference size), top-left and size.</summary>
public readonly record struct UIRect(Vector2 Min, Vector2 Size)
{
    public Vector2 Max => Min + Size;
}

/// <summary>Where an element sits in its parent, worked out the way the game lays it out (<see cref="UISystem.Place"/>), for the Inspector's drawing.</summary>
public sealed record UILayoutPreview(Vector2 Screen, UIRect Parent, UIRect Own, IReadOnlyList<UIRect> Siblings, IReadOnlyList<UIRect> Children);

/// <summary>The pure parts of the UI Inspectors: layouts, anchor changes, the grids, the button's methods, the canvas scale. Kept apart from the drawing so they can be tested.</summary>
public static class UIDiagrams
{
    /// <summary>The 3×3 pivot of an anchor: (0, 0) top-left to (1, 1) bottom-right. Stretch has none (the middle).</summary>
    public static Vector2 Pivot(UIAnchor anchor) =>
        anchor == UIAnchor.Stretch ? new Vector2(0.5f) : new Vector2((int)anchor % 3 * 0.5f, (int)anchor / 3 * 0.5f);

    /// <summary>The nine anchors by row then column (Stretch isn't one of them).</summary>
    public static readonly UIAnchor[] Grid = [UIAnchor.TopLeft, UIAnchor.Top, UIAnchor.TopRight, UIAnchor.Left, UIAnchor.Center, UIAnchor.Right, UIAnchor.BottomLeft, UIAnchor.Bottom, UIAnchor.BottomRight];

    /// <summary>The screen the drawing is laid out for: the canvas's reference size (or 1080 high when sizes are plain pixels), 16:9.</summary>
    public static Vector2 ReferenceScreen(Canvas canvas)
    {
        var height = canvas.Scale == UIScaleMode.ScaleWithScreen ? MathF.Max(1, canvas.ReferenceHeight) : 1080;
        return new Vector2(height * 16 / 9, height);
    }

    /// <summary>
    /// The element, its parent's rectangle, its siblings and its children, laid out on the reference screen. Null when it isn't
    /// under a Canvas (then the game doesn't draw it). Changes nothing.
    /// </summary>
    public static UILayoutPreview? Preview(UIElement element)
    {
        if (element.Entity is not { } entity) return null;
        var chain = new List<Entity>();
        Canvas? canvas = null;
        for (var e = entity; e is not null; e = e.Parent)
        {
            if (e.Get<Canvas>() is { } found) { canvas = found; break; }
            chain.Add(e);
        }
        if (canvas is null) return null;
        chain.Reverse(); // from just under the canvas down to the element's own object

        static (Vector2,Vector2) Rect(UIElement child,Vector2 p,Vector2 s)
        {
            if (child.Entity?.Parent?.Components.OfType<UIElement>().FirstOrDefault(c=>c.Enabled) is UILayoutGroup group)
                foreach (var slot in group.Arrange(p,s,1,preview:true))
                    if (slot.Child.Entity==child.Entity) return (slot.Position,slot.Size);
            return UISystem.Place(child,p,s,1);
        }
        var screen = ReferenceScreen(canvas);
        var (position, size) = (Vector2.Zero, screen);
        for (var i = 0; i < chain.Count - 1; i++)
            if (chain[i].Components.OfType<UIElement>().FirstOrDefault(c => c.Enabled) is { } up)
                (position, size) = Rect(up, position, size);
        var parent = new UIRect(position, size);

        var (ownPosition, ownSize) = Rect(element, position, size);
        var own = new UIRect(ownPosition, ownSize);

        var siblings = new List<UIRect>();
        foreach (var sibling in entity.Parent?.Children ?? [])
            if (sibling != entity && sibling.Active)
                foreach (var other in sibling.Components.OfType<UIElement>().Where(c => c.Enabled))
                {
                    var (p, s) = Rect(other, position, size);
                    siblings.Add(new UIRect(p, s));
                }

        var children = new List<UIRect>();
        foreach (var child in entity.Children)
            if (child.Active)
                foreach (var other in child.Components.OfType<UIElement>().Where(c => c.Enabled))
                {
                    var (p, s) = Rect(other, ownPosition, ownSize);
                    children.Add(new UIRect(p, s));
                }
        return new UILayoutPreview(screen, parent, own, siblings, children);
    }

    /// <summary>Where <paramref name="inner"/> goes inside a box of <paramref name="box"/> pixels, as large as fits in the parent's proportions, centred, with a margin.</summary>
    public static (Vector2 Min, float Scale) Fit(Vector2 box, Vector2 content, float margin)
    {
        var room = new Vector2(MathF.Max(1, box.X - margin * 2), MathF.Max(1, box.Y - margin * 2));
        var scale = MathF.Min(room.X / MathF.Max(content.X, 1e-3f), room.Y / MathF.Max(content.Y, 1e-3f));
        return ((box - content * scale) / 2, scale);
    }

    /// <summary>The anchor whose dot is nearest <paramref name="point"/> and within <paramref name="reach"/> pixels (dots at the parent's corners, edge middles and centre, drawn at <paramref name="min"/> with <paramref name="scale"/>).</summary>
    public static UIAnchor? AnchorAt(Vector2 point, Vector2 min, Vector2 parentSize, float scale, float reach)
    {
        UIAnchor? best = null;
        var bestDistance = reach;
        foreach (var anchor in Grid)
        {
            var dot = min + parentSize * Pivot(anchor) * scale;
            var distance = Vector2.Distance(dot, point);
            if (distance <= bestDistance) (best, bestDistance) = (anchor, distance);
        }
        return best;
    }

    /// <summary>
    /// What an element's anchor and offset become when it's anchored to <paramref name="anchor"/>: at the anchor itself (offset 0), or,
    /// with <paramref name="keepPlace"/>, kept where it is on screen (the offset takes up the difference).
    /// </summary>
    public static (UIAnchor Anchor, Vector2 Offset) Reanchor(UIElement element, UIAnchor anchor, bool keepPlace, Vector2 parentSize)
    {
        if (!keepPlace) return (anchor, Vector2.Zero);
        var (position, size) = UISystem.Place(element, Vector2.Zero, parentSize, 1);
        var pivot = Pivot(anchor);
        return (anchor, position - parentSize * pivot + size * pivot);
    }

    /// <summary>The cell (column, row; each 0..2) of a 3×3 grid of <paramref name="cell"/>-pixel squares at <paramref name="origin"/> that <paramref name="point"/> is in, or null.</summary>
    public static (int Column, int Row)? CellAt(Vector2 point, Vector2 origin, float cell)
    {
        var local = (point - origin) / cell;
        int column = (int)MathF.Floor(local.X), row = (int)MathF.Floor(local.Y);
        return column is >= 0 and < 3 && row is >= 0 and < 3 ? (column, row) : null;
    }

    /// <summary>The anchor's name in words: "Top right", "Stretch".</summary>
    public static string Describe(UIAnchor anchor) => anchor switch
    {
        UIAnchor.Center => "Middle",
        UIAnchor.Stretch => "Stretched",
        _ => System.Text.RegularExpressions.Regex.Replace(anchor.ToString(), "(?<=.)([A-Z])", m => " " + m.Value.ToLowerInvariant()),
    };

    /// <summary>A line saying where the element is on the reference screen.</summary>
    public static string Place(UILayoutPreview preview, UIElement element) =>
        element.Anchor == UIAnchor.Stretch
            ? $"Fills its parent, {element.Margin:0.#} px in. At {preview.Screen.X:0} × {preview.Screen.Y:0}: {preview.Own.Size.X:0} × {preview.Own.Size.Y:0} px"
            : $"{Describe(element.Anchor)}. At {preview.Screen.X:0} × {preview.Screen.Y:0}: x {preview.Own.Min.X:0}, y {preview.Own.Min.Y:0}, {preview.Own.Size.X:0} × {preview.Own.Size.Y:0} px";

    /// <summary>
    /// The methods a button could call: on the scripts of its target (or its own object) that take nothing or the button, apart from
    /// the engine's own callbacks (Update, Start, ...). Sorted by name.
    /// </summary>
    public static IReadOnlyList<string> ButtonMethods(UIButton button)
    {
        var target = button.Target ?? button.Entity;
        if (target is null) return [];
        var names = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var script in target.Components.OfType<Script>())
            for (var type = script.GetType(); type is not null && type != typeof(Script); type = type.BaseType)
                foreach (var method in type.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    if (method.IsSpecialName || method.IsGenericMethod || method.IsAbstract || IsCallback(method.Name)) continue;
                    var parameters = method.GetParameters();
                    if (parameters.Length == 0 || (parameters.Length == 1 && parameters[0].ParameterType == typeof(UIButton))) names.Add(method.Name);
                }
        return [.. names];
    }

    static bool IsCallback(string name) =>
        name is "Awake" or "Start" or "Update" or "LateUpdate" or "FixedUpdate" or "OnEnable" or "OnDisable" or "OnDestroy" or "OnGUI"
        || name.StartsWith("OnCollision", StringComparison.Ordinal) || name.StartsWith("OnTrigger", StringComparison.Ordinal) || name is "ToString" or "GetHashCode" or "Equals" or "Finalize" or "MemberwiseClone";

}

/// <summary>
/// The Inspectors of game UI: Canvas and the elements (Panel, Text, Button, Slider, Toggle). Each element shows a drawing of where it sits
/// in its parent (click a dot to anchor it there), a live picture of how it looks, and its settings. Text gets an alignment grid, a Button a
/// picker for the method it calls, and a Canvas shows what its scale mode does on common screens.
/// </summary>
public static class UIInspector
{
    static readonly string[] FitNames = ["Anchored", "Stretch"];
    static readonly string[] ScaleNames = ["Scale With Screen", "Constant Pixel Size"];

    static readonly Vector4 Accent = new(0.3f, 0.65f, 1f, 1);
    static readonly Vector4 Faint = new(1, 1, 1, 0.22f);

    // ---------------------------------------------------------------- elements

    [ComponentInspector(typeof(UIElement))]
    public static void Draw(Gui gui, IEditorContext editor, UIElement element, MemberEditor members)
    {
        var all = ReflectionInspector.Members(element.GetType()).ToDictionary(m => m.Name);
        void Field(string name, float? min = null, float? max = null, string? label = null, FieldStyle style = FieldStyle.Auto) =>
            members.Draw(gui, editor, element, all[name], label, min, max, style);

        DrawLayout(gui, editor, element, Field);
        gui.Separator();

        switch (element)
        {
            case UILayoutGroup group:
                Field(nameof(UILayoutGroup.Mode), style: FieldStyle.Segmented);
                Field(nameof(UILayoutGroup.Padding),0,500);
                Field(nameof(UILayoutGroup.Spacing),0,500);
                if (group.Mode==UILayoutMode.Grid)
                {
                    Field(nameof(UILayoutGroup.Columns),1,64);
                    Field(nameof(UILayoutGroup.RowHeight),1,1000);
                }
                else if (group.Scrollable && group.Virtualize)
                    Field(nameof(UILayoutGroup.RowHeight),1,1000);
                else
                {
                    Field(nameof(UILayoutGroup.Alignment));
                    Field(nameof(UILayoutGroup.EqualSize));
                }
                Field(nameof(UILayoutGroup.Scrollable));
                if (group.Scrollable)
                {
                    Field(nameof(UILayoutGroup.WheelStep),1,500);
                    Field(nameof(UILayoutGroup.Virtualize));
                    if (group.Virtualize) gui.Text("Fixed slots by child index. Row Height sets slot length.");
                    else if (group.EqualSize && group.Mode!=UILayoutMode.Grid)
                        gui.Text("Turn off Equal Size to let rows overflow.");
                }
                else Field(nameof(UILayoutGroup.ClipChildren));
                gui.Text("Child order follows the hierarchy.");
                break;
            case UIPanel panel:
                Field(nameof(UIPanel.Color));
                Field(nameof(UIPanel.CornerRadius), 0, MathF.Max(1, MathF.Min(element.Size.X, element.Size.Y) / 2));
                Field(nameof(UIPanel.BorderColor));
                Field(nameof(UIPanel.BorderWidth), 0, 20);
                break;
            case UIText text:
                Field(nameof(UIText.Text));
                Field(nameof(UIText.FontSize), 4, 200);
                Field(nameof(UIText.Color));
                DrawAlignment(gui, editor, text);
                Field(nameof(UIText.Wrap));
                gui.Text("Tags: <b> <u> <s> <color=red> <size=150%> <mark=#ff06> <wave> <shake> <rainbow> <pulse>");
                Field(nameof(UIText.RevealSpeed), 0, 120, "Reveal (letters/s)");
                if (text.RevealSpeed > 0)
                {
                    Field(nameof(UIText.RevealEffect), style: FieldStyle.Segmented);
                    Field(nameof(UIText.PauseAtPunctuation));
                    gui.Text("Types out when the text changes. <pause=0.5> waits, <speed=2> hurries.");
                    if (gui.Button("Replay")) text.RestartReveal();
                }
                break;
            case UIButton button:
                Field(nameof(UIButton.Text));
                Field(nameof(UIButton.FontSize), 4, 200);
                Field(nameof(UIButton.Color));
                Field(nameof(UIButton.HoverColor));
                Field(nameof(UIButton.PressedColor));
                Field(nameof(UIButton.TextColor));
                Field(nameof(UIButton.CornerRadius), 0, MathF.Max(1, MathF.Min(element.Size.X, element.Size.Y) / 2));
                Field(nameof(UIButton.Interactable));
                DrawOnClick(gui, editor, button, members, all);
                break;
            case UISlider slider:
                Field(nameof(UISlider.Value), slider.Min, slider.Max);
                Field(nameof(UISlider.Min));
                Field(nameof(UISlider.Max));
                Field(nameof(UISlider.BackgroundColor));
                Field(nameof(UISlider.FillColor));
                Field(nameof(UISlider.HandleColor));
                Field(nameof(UISlider.Interactable));
                if (slider.Max <= slider.Min) gui.Callout("Max is not above Min, so the slider is always empty.", TextTone.Warning);
                break;
            case UIToggle toggle:
                Field(nameof(UIToggle.IsOn));
                Field(nameof(UIToggle.Label));
                Field(nameof(UIToggle.FontSize), 4, 200);
                Field(nameof(UIToggle.BoxColor));
                Field(nameof(UIToggle.CheckColor));
                Field(nameof(UIToggle.TextColor));
                Field(nameof(UIToggle.Interactable));
                break;
            default:
                members.DrawAll(gui, editor, element, m => m.Member.DeclaringType != typeof(Component) && m.Member.DeclaringType != typeof(UIElement));
                break;
        }
    }

    // ---------------------------------------------------------------- layout

    delegate void FieldDrawer(string name, float? min = null, float? max = null, string? label = null, FieldStyle style = FieldStyle.Auto);

    static void DrawLayout(Gui gui, IEditorContext editor, UIElement element, FieldDrawer field)
    {
        var preview = UIDiagrams.Preview(element);
        if (preview is null)
            gui.Callout("This isn't under a Canvas, so the game doesn't draw it. Make it a child of an object with a Canvas.", TextTone.Warning);

        var fit = element.Anchor == UIAnchor.Stretch ? 1 : 0;
        if (gui.Segmented("Fit", ref fit, FitNames))
            SetLayout(editor, element, fit == 1 ? "Stretch UI Element" : "Anchor UI Element",
                fit == 1 ? UIAnchor.Stretch : UIAnchor.Center, Vector2.Zero);
        gui.Tooltip("Anchored: a size, placed at a point of its parent. Stretch: fills its parent, a margin in from the edges");

        if (preview is not null) DrawLayoutPreview(gui, editor, element, preview);

        if (element.Anchor == UIAnchor.Stretch) field(nameof(UIElement.Margin), 0, 500);
        else
        {
            field(nameof(UIElement.Offset));
            field(nameof(UIElement.Size));
        }
    }

    /// <summary>Sets an element's anchor and offset together, as one undo step.</summary>
    public static void SetLayout(IEditorContext editor, UIElement element, string name, UIAnchor anchor, Vector2 offset)
    {
        var (beforeAnchor, beforeOffset) = (element.Anchor, element.Offset);
        if (beforeAnchor == anchor && beforeOffset == offset) return;
        editor.Undo.Execute(name,
            () => { element.Anchor = anchor; element.Offset = offset; editor.Scenes.MarkDirty(); },
            () => { element.Anchor = beforeAnchor; element.Offset = beforeOffset; editor.Scenes.MarkDirty(); });
    }

    /// <summary>The parent as a box with a dot at each anchor point; the element in it; its siblings and children faint. Click a dot to anchor there (Shift: keep it where it is).</summary>
    static void DrawLayoutPreview(Gui gui, IEditorContext editor, UIElement element, UILayoutPreview preview)
    {
        const float height = 150, margin = 16;
        var width = gui.AvailableWidth;
        var clicked = gui.CanvasButton("##uiLayout", height, false);
        var box = new Vector2(width, height);
        var (min, scale) = UIDiagrams.Fit(box, preview.Parent.Size, margin);
        Vector2 ToBox(Vector2 p) => min + (p - preview.Parent.Min) * scale;

        var parentMin = min;
        var parentMax = min + preview.Parent.Size * scale;
        gui.OverlayRect(parentMin, parentMax, new Vector4(0.2f, 0.22f, 0.27f, 1), 2);
        gui.OverlayRect(parentMin, parentMax, Faint, 2, 1);
        foreach (var sibling in preview.Siblings) gui.OverlayRect(ToBox(sibling.Min), ToBox(sibling.Max), new Vector4(1, 1, 1, 0.14f), 0, 1);
        foreach (var child in preview.Children) gui.OverlayRect(ToBox(child.Min), ToBox(child.Max), new Vector4(1, 1, 1, 0.3f), 0, 1);

        var ownMin = ToBox(preview.Own.Min);
        var ownMax = ToBox(preview.Own.Max);
        gui.OverlayRect(ownMin, ownMax, Accent * new Vector4(1, 1, 1, 0.3f), 0);
        gui.OverlayRect(ownMin, ownMax, Accent, 0, 1.5f);

        var pointer = gui.CanvasPointer;
        var hover = pointer is { } p ? UIDiagrams.AnchorAt(p, min, preview.Parent.Size, scale, 14) : null;
        var stretched = element.Anchor == UIAnchor.Stretch;
        foreach (var anchor in UIDiagrams.Grid)
        {
            var dot = min + preview.Parent.Size * UIDiagrams.Pivot(anchor) * scale;
            var current = !stretched && anchor == element.Anchor;
            if (current)
            {
                // A line from the anchor to the same point of the element: the offset.
                var held = ownMin + (ownMax - ownMin) * UIDiagrams.Pivot(anchor);
                gui.OverlayLine(dot, held, Accent, 1.2f);
                gui.OverlayCircle(held, 2.5f, Accent, filled: true);
            }
            gui.OverlayCircle(dot, current ? 5f : hover == anchor ? 5f : 3.5f, current || hover == anchor ? Accent : new Vector4(1, 1, 1, stretched ? 0.35f : 0.6f), filled: current || hover == anchor);
        }

        if (clicked && hover is { } chosen)
        {
            var keep = (gui.Modifiers & KeyModifiers.Shift) != 0;
            var (anchor, offset) = UIDiagrams.Reanchor(element, chosen, keep, preview.Parent.Size);
            SetLayout(editor, element, "Anchor UI Element", anchor, offset);
        }
        gui.Text(UIDiagrams.Place(preview, element), TextTone.Muted);
        gui.Tooltip("Click a dot to anchor here. Shift+click keeps it where it is");
    }

    // ---------------------------------------------------------------- text alignment

    static readonly TextAlign[] Horizontal = [TextAlign.Left, TextAlign.Center, TextAlign.Right];
    static readonly VerticalAlign[] Vertical = [VerticalAlign.Top, VerticalAlign.Middle, VerticalAlign.Bottom];

    /// <summary>A 3×3 grid of where text sits in its box; click a square.</summary>
    static void DrawAlignment(Gui gui, IEditorContext editor, UIText text)
    {
        const float cell = 22, height = 74;
        var clicked = gui.CanvasButton("##uiAlign", height, false);
        var origin = new Vector2(10, (height - cell * 3) / 2);
        var pointer = gui.CanvasPointer;
        var hover = pointer is { } p ? UIDiagrams.CellAt(p, origin, cell) : null;
        int column = Array.IndexOf(Horizontal, text.Align), row = Array.IndexOf(Vertical, text.VerticalAlign);
        for (var r = 0; r < 3; r++)
            for (var c = 0; c < 3; c++)
            {
                var min = origin + new Vector2(c * cell, r * cell);
                var selected = c == column && r == row;
                gui.OverlayRect(min + new Vector2(1), min + new Vector2(cell - 1), selected ? Accent : hover == (c, r) ? new Vector4(1, 1, 1, 0.22f) : new Vector4(1, 1, 1, 0.09f), 3);
            }
        gui.OverlayText(new Vector2(origin.X + cell * 3 + 14, height / 2 - 14), "Text alignment", new Vector4(1, 1, 1, 0.8f));
        gui.OverlayText(new Vector2(origin.X + cell * 3 + 14, height / 2 + 4), $"{text.VerticalAlign} · {text.Align}", new Vector4(1, 1, 1, 0.5f), 12);
        if (clicked && hover is { } cellHit)
        {
            var (align, vertical) = (Horizontal[cellHit.Column], Vertical[cellHit.Row]);
            var (beforeAlign, beforeVertical) = (text.Align, text.VerticalAlign);
            if ((align, vertical) != (beforeAlign, beforeVertical))
                editor.Undo.Execute("Align UI Text",
                    () => { text.Align = align; text.VerticalAlign = vertical; editor.Scenes.MarkDirty(); },
                    () => { text.Align = beforeAlign; text.VerticalAlign = beforeVertical; editor.Scenes.MarkDirty(); });
        }
    }

    // ---------------------------------------------------------------- button

    static void MenuPicker(Gui gui, IEditorContext editor, Component owner, InspectorMember field, MemberEditor members, string label)
    {
        var ids = (owner.Entity?.Scene ?? editor.Scenes.Active).All().Select(e => e.Get<UIMenu>())
            .Where(m => m is { Enabled: true } && !string.IsNullOrWhiteSpace(m.Id))
            .Select(m => m!.Id).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
        members.Draw(gui, editor, owner, field, label, custom: (ref object? value) =>
        {
            var current = value as string ?? "";
            var selected = ids.FindIndex(id => string.Equals(id, current, StringComparison.OrdinalIgnoreCase)) + 1;
            var options = new List<string> { "(none)" };
            options.AddRange(ids);
            if (selected == 0 && current.Length > 0)
            {
                selected = options.Count;
                options.Add($"{current} (missing)");
            }
            if (!gui.Dropdown(label, ref selected, options) || selected > ids.Count) return false;
            value = selected == 0 ? "" : ids[selected - 1];
            return true;
        });
    }

    [ComponentInspector(typeof(UIMenu))]
    public static void DrawMenu(Gui gui, IEditorContext editor, UIMenu menu, MemberEditor members)
    {
        var fields = ReflectionInspector.Members(typeof(UIMenu)).ToDictionary(m => m.Name);
        members.Draw(gui, editor, menu, fields[nameof(UIMenu.Id)], "Menu ID");
        members.Draw(gui, editor, menu, fields[nameof(UIMenu.StartVisible)], "Show at start");
        members.Draw(gui, editor, menu, fields[nameof(UIMenu.Navigable)], "Navigation");
        gui.Tooltip("Allow keyboard and gamepad navigation in this menu.");
        if (menu.Navigable) MenuPicker(gui, editor, menu, fields[nameof(UIMenu.BackMenu)], members, "Escape / Back");
        foreach (var (_, message) in ComponentChecks.Problems(menu)) gui.Paragraph(message, TextTone.Warning);
    }

    static void DrawOnClick(Gui gui, IEditorContext editor, UIButton button, MemberEditor members, Dictionary<string, InspectorMember> all)
    {
        if (!gui.Section("On Click")) return;
        MenuPicker(gui, editor, button, all[nameof(UIButton.MenuTarget)], members, "Show menu");
        if (string.IsNullOrWhiteSpace(button.MenuTarget))
        {
            members.Draw(gui, editor, button, all[nameof(UIButton.SceneTarget)], "Open scene");
            members.Draw(gui, editor, button, all[nameof(UIButton.LoadingScene)], "Loading scene");
            if (string.IsNullOrWhiteSpace(button.SceneTarget))
                members.Draw(gui, editor, button, all[nameof(UIButton.TransitionId)], "Route");
        }
        else if (!string.IsNullOrWhiteSpace(button.SceneTarget) || !string.IsNullOrWhiteSpace(button.TransitionId))
            gui.Paragraph("Clear Show menu to use the saved scene or route instead.", TextTone.Warning);
        members.Draw(gui, editor, button, all[nameof(UIButton.Target)], "Target");
        gui.Tooltip("Whose scripts get the call. Empty: this object");
        var methods = UIDiagrams.ButtonMethods(button);
        members.Draw(gui, editor, button, all[nameof(UIButton.Method)], "Method", custom: (ref object? value) =>
        {
            var current = (value as string ?? "").Trim();
            var missing = current.Length > 0 && !methods.Contains(current);
            List<string> options = ["(nothing)", .. methods];
            if (missing) options.Add($"{current} (not found)");
            int Current() => current.Length == 0 ? 0 : missing ? options.Count - 1 : options.IndexOf(current);
            var before = Current();
            var index = before;
            if (!gui.Dropdown("Method", ref index, options) || index == before) return false;
            value = index == 0 ? "" : index <= methods.Count ? methods[index - 1] : current;
            return true;
        });
        var name = (button.Target ?? button.Entity)?.Name ?? "?";
        if (methods.Count == 0 && string.IsNullOrWhiteSpace(button.Method))
            gui.Callout($"No script on \"{name}\" has a method to call: a method with no parameters (or one UIButton) shows up here. Scripts can also check Clicked.", TextTone.Muted);
        else if (!string.IsNullOrWhiteSpace(button.Method) && !methods.Contains(button.Method.Trim()))
            gui.Callout($"Calls {button.Method.Trim()}(), but no script on \"{name}\" has it, so a click does nothing.", TextTone.Warning);
    }

    // ---------------------------------------------------------------- canvas

    [ComponentInspector(typeof(Canvas))]
    public static void DrawCanvas(Gui gui, IEditorContext editor, Canvas canvas, MemberEditor members)
    {
        var all = ReflectionInspector.Members(typeof(Canvas)).ToDictionary(m => m.Name);
        members.Draw(gui, editor, canvas, all[nameof(Canvas.Scale)], "Scale", style: FieldStyle.Segmented);
        if (canvas.Scale == UIScaleMode.ScaleWithScreen) members.Draw(gui, editor, canvas, all[nameof(Canvas.ReferenceHeight)], min: 240, max: 4320);
        members.Draw(gui, editor, canvas, all[nameof(Canvas.Order)], min: -10, max: 10);

        var elements = canvas.Entity?.Children.SelectMany(c => c.Components.OfType<UIElement>()).Count() ?? 0;
        if (elements == 0) gui.Callout("Nothing to draw yet: add UI elements (GameObject > UI) as children of this object.", TextTone.Muted);
    }
}
