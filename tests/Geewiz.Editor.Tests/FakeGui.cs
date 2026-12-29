using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>
/// A headless <see cref="Gui"/> for driving panel code in tests: records the text drawn and "clicks"
/// widgets whose labels are listed in <see cref="Click"/> (buttons, selectables, tree nodes).
/// </summary>
public sealed class FakeGui : Gui
{
    public List<string> Drawn { get; } = [];
    public HashSet<string> Click { get; } = [];
    public HashSet<string> DoubleClick { get; } = [];

    /// <summary>What <see cref="Viewport"/> returns.</summary>
    public ViewportInput ViewportInput { get; set; }

    string _last = "";

    sealed class NoScope : IDisposable { public void Dispose() { } }
    static readonly NoScope Scope = new();

    static string Label(string label) => label.Split("##")[0];

    readonly Stack<string> _ids = new();

    sealed class IdScope(Stack<string> ids) : IDisposable { public void Dispose() => ids.Pop(); }

    /// <summary>Every widget drawn, by its full ID as ImGui would see it: the enclosing IDs, then its label.</summary>
    public List<string> ItemIds { get; } = [];

    bool Item(string label)
    {
        _last = Label(label);
        Drawn.Add(_last);
        if (_disabledDepth > 0) DisabledItems.Add(_last);
        ItemIds.Add(string.Join('/', _ids.Reverse().Append(label.Contains("##") ? label : _last)));
        return Click.Contains(_last);
    }

    public override void Text(string text, TextTone tone = TextTone.Normal) => Drawn.Add(text);
    public override void FieldLabel(string text) => Drawn.Add(text);
    public override void Paragraph(string text, TextTone tone = TextTone.Normal) => Drawn.Add(text);
    public override void Heading(string text) => Drawn.Add(text);
    public override void Bullet(string text) => Drawn.Add(text);
    public override void LabeledValue(string label, string value) => Drawn.Add($"{label}: {value}");
    public override bool Button(string label) => Item(label) && _disabledDepth == 0; // a greyed-out button can't be clicked

    /// <summary>What was shown with SelectableText, and what was put on the clipboard.</summary>
    public List<string> SelectableTexts { get; } = [];
    public string? Clipboard { get; private set; }
    public override void SelectableText(string id, string text, float height = 0) => SelectableTexts.Add(text);
    public override void SetClipboard(string text) => Clipboard = text;
    /// <summary>Toggles (by full label, including any ##id) that are "clicked": they flip.</summary>
    public HashSet<string> FlipToggles { get; } = [];
    public override bool Toggle(string label, ref bool value)
    {
        Item(label);
        if (!FlipToggles.Contains(label)) return false;
        value = !value;
        return true;
    }
    public override bool RadioButton(string label, bool active) => Item(label);

    /// <summary>The documents shown with CodeEditor, in order.</summary>
    public List<Text.CodeDocument> CodeEditors { get; } = [];
    public override void CodeEditor(string id, Text.CodeDocument document, Vector2 size, Action? onSave = null) => CodeEditors.Add(document);

    /// <summary>What Tabs returns (a tab index to "close"), and the labels it was given.</summary>
    public int CloseTab { get; set; } = -1;
    public List<string> TabLabels { get; } = [];
    public override int Tabs(string id, IReadOnlyList<Tab> tabs, ref int selected, bool closable = true)
    {
        TabLabels.AddRange(tabs.Select(t => t.Label));
        if (SelectTab is { } index) selected = index;
        return closable ? CloseTab : -1;
    }

    /// <summary>Simulates clicking a tab.</summary>
    public int? SelectTab { get; set; }

    public override IDisposable ColoredArea(string id, Vector4 background, float height) => Scope;

    /// <summary>How many overlay shapes were drawn (handles, rings...).</summary>
    public int OverlayShapes { get; private set; }
    public override void OverlayLine(Vector2 from, Vector2 to, Vector4 color, float thickness = 1.5f) => OverlayShapes++;
    public override void OverlayPolyline(ReadOnlySpan<Vector2> points, Vector4 color, bool closed = false, float thickness = 1.5f) => OverlayShapes++;
    public override void OverlayTriangle(Vector2 a, Vector2 b, Vector2 c, Vector4 color) => OverlayShapes++;
    public override void OverlayPolygon(ReadOnlySpan<Vector2> points, Vector4 color) => OverlayShapes++;
    public override void OverlayQuad(Vector2 a, Vector2 b, Vector2 c, Vector2 d, Vector4 color) => OverlayShapes++;
    public override void OverlayCircle(Vector2 center, float radius, Vector4 color, bool filled = false, float thickness = 1.5f) => OverlayShapes++;
    /// <summary>Text drawn with the default size on canvases (labels in inspector diagrams), in order.</summary>
    public List<string> OverlayLabels { get; } = [];
    public override void OverlayText(Vector2 position, string text, Vector4 color) { OverlayShapes++; OverlayLabels.Add(text); }
    /// <summary>Text "typed" into text fields, by label (including any ##id).</summary>
    public Dictionary<string, string> Typed { get; } = [];

    public override bool TextField(string label, ref string value, int maxLength = 256)
    {
        Item(label);
        if (!Typed.TryGetValue(label, out var typed)) return false;
        value = typed;
        return true;
    }
    /// <summary>Text areas drawn, by label, with their height.</summary>
    public Dictionary<string, float> TextAreas { get; } = [];
    public override bool TextArea(string label, ref string value, float height = 0, int maxLength = 8192) { Item(label); TextAreas[label] = height; return false; }
    /// <summary>Numbers to "type" into number fields and sliders, by label.</summary>
    public Dictionary<string, float> NumberEdits { get; } = [];
    /// <summary>The range each slider was given, by label.</summary>
    public Dictionary<string, (float Min, float Max)> Sliders { get; } = [];
    /// <summary>Labels of items drawn while disabled.</summary>
    public List<string> DisabledItems { get; } = [];
    public override bool IntField(string label, ref int value) { Item(label); if (!NumberEdits.TryGetValue(label, out var n)) return false; value = (int)n; return true; }
    public override bool FloatField(string label, ref float value, float dragSpeed = 0.1f) { Item(label); if (!NumberEdits.TryGetValue(label, out var n)) return false; value = n; return true; }
    public override bool Slider(string label, ref float value, float min, float max) { Item(label); Sliders[label] = (min, max); if (!NumberEdits.TryGetValue(label, out var n)) return false; value = Math.Clamp(n, min, max); return true; }
    public override bool Slider(string label, ref int value, int min, int max) { Item(label); Sliders[label] = (min, max); if (!NumberEdits.TryGetValue(label, out var n)) return false; value = Math.Clamp((int)n, min, max); return true; }
    public override bool Vector2Field(string label, ref Vector2 value, float dragSpeed = 0.1f) { Item(label); return false; }
    public override bool Vector3Field(string label, ref Vector3 value, float dragSpeed = 0.1f) { Item(label); return false; }
    public override bool ColorField(string label, ref Vector4 rgba, bool swatchOnly = false) { Item(label); return false; }
    /// <summary>The options each dropdown was given, by label, and the choice to "make" in one.</summary>
    public Dictionary<string, IReadOnlyList<string>> DropdownOptions { get; } = [];
    public Dictionary<string, int> DropdownChoice { get; } = [];
    public override bool Dropdown(string label, ref int selectedIndex, IReadOnlyList<string> options)
    {
        Item(label);
        DropdownOptions[Label(label)] = options;
        if (!DropdownChoice.TryGetValue(Label(label), out var choice)) return false;
        selectedIndex = choice;
        return true;
    }

    public Dictionary<string, IReadOnlyList<FlyoutItem>> FlyoutOptions { get; } = [];
    public Dictionary<string, int> FlyoutChoice { get; } = [];
    public override bool FlyoutDropdown(string label, string prompt, ref int selectedIndex, IReadOnlyList<FlyoutItem> options)
    {
        Item(label);
        FlyoutOptions[Label(label)] = options;
        if (!FlyoutChoice.TryGetValue(Label(label), out var choice)) return false;
        selectedIndex = choice;
        return true;
    }

    /// <summary>The page of each side bar to be on, by the bar's id and the page's label; and the pages each showed.</summary>
    public Dictionary<string, string> Pages { get; } = [];
    public Dictionary<string, IReadOnlyList<NavItem>> Navs { get; } = [];

    public override IDisposable SideNav(string id, ref int selected, IReadOnlyList<NavItem> items, bool samePage = false)
    {
        Navs[id] = items;
        if (Pages.TryGetValue(id, out var page)) selected = items.Select(i => i.Label).ToList().IndexOf(page);
        return Id($"page-{selected}");
    }

    /// <summary>Choices to "click" in <see cref="Segmented"/>, by label (the index to select); and what each showed.</summary>
    public Dictionary<string, int> Segments { get; } = [];
    public Dictionary<string, IReadOnlyList<string>> SegmentOptions { get; } = [];

    public override bool Segmented(string label, ref int selected, IReadOnlyList<string> options)
    {
        Item(label);
        SegmentOptions[Label(label)] = options;
        if (!Segments.TryGetValue(Label(label), out var pick) || pick == selected) return false;
        selected = pick;
        return true;
    }

    /// <summary>New values to "drag" into a <see cref="RangeSlider"/> by label; the ranges it was shown with.</summary>
    public Dictionary<string, (float Low, float High)> RangeDrags { get; } = [];
    public Dictionary<string, (float Min, float Max)> Ranges { get; } = [];

    public override bool RangeSlider(string label, ref float low, ref float high, float min, float max)
    {
        Item(label);
        Ranges[Label(label)] = (min, max);
        if (!RangeDrags.TryGetValue(Label(label), out var drag)) return false;
        (low, high) = drag;
        return true;
    }

    /// <summary>Edits to "make" in a <see cref="CurveField"/> or <see cref="GradientField"/>, by label; and what was shown.</summary>
    public Dictionary<string, Action<Curve>> CurveEdits { get; } = [];
    public Dictionary<string, (float Min, float Max)> CurveRanges { get; } = [];
    public Dictionary<string, Action<Gradient>> GradientEdits { get; } = [];
    public List<string> Gradients { get; } = [];

    public override bool CurveField(string label, Curve curve, float min = 0, float max = 1, float height = 120)
    {
        Item(label);
        CurveRanges[Label(label)] = (min, max);
        if (!CurveEdits.TryGetValue(Label(label), out var edit)) return false;
        edit(curve);
        return true;
    }

    /// <summary>Colours to "pick" on a <see cref="ColorWheel"/>, by label; and the ends each <see cref="FalloffField"/> was shown with (edited through <see cref="CurveEdits"/>).</summary>
    public Dictionary<string, Vector4> Wheels { get; } = [];
    public Dictionary<string, (float From, float To, string Unit)> Falloffs { get; } = [];

    public override bool ColorWheel(string label, ref Vector4 rgba, bool alpha = true)
    {
        Item(label);
        if (!Wheels.TryGetValue(Label(label), out var picked)) return false;
        rgba = picked;
        return true;
    }

    public override bool FalloffField(string label, Curve falloff, float from = 0, float to = 1, string unit = "")
    {
        Item(label);
        Falloffs[Label(label)] = (from, to, unit);
        if (!CurveEdits.TryGetValue(Label(label), out var edit)) return false;
        edit(falloff);
        return true;
    }

    public override bool GradientField(string label, Gradient gradient)
    {
        Item(label);
        Gradients.Add(Label(label));
        if (!GradientEdits.TryGetValue(Label(label), out var edit)) return false;
        edit(gradient);
        return true;
    }

    /// <summary>Slots drawn (by label), what they showed, and results to hand back (by label).</summary>
    public Dictionary<string, (string? Name, SlotOptions Options)> Slots { get; } = [];
    public Dictionary<string, SlotResult> SlotResults { get; } = [];

    public override SlotResult Slot(string label, string? name, SlotOptions options)
    {
        Item(label);
        Slots[Label(label)] = (name, options);
        if (SlotResults.TryGetValue(Label(label), out var scripted)) return scripted;
        // Something dragged here (see Drop) lands if the slot accepts it, as a real drop would.
        foreach (var drop in options.Drops)
            if (Drop.TryGetValue(drop.Kind, out var payload) && drop.Accepts(payload))
            {
                Drop.Remove(drop.Kind);
                return new SlotResult(Chosen: payload);
            }
        return default;
    }

    public List<string> Meters { get; } = [];
    public override void Meter(string label, float fraction, string text, TextTone tone = TextTone.Accent) { Item(label); Meters.Add($"{Label(label)}: {text}"); }

    /// <summary>Callouts shown, with their tone.</summary>
    public List<(string Text, TextTone Tone)> Callouts { get; } = [];
    public override void Callout(string text, TextTone tone = TextTone.Muted) { Callouts.Add((text, tone)); Drawn.Add(text); }

    /// <summary>Canvases reserved (by id).</summary>
    public List<string> Canvases { get; } = [];
    public override Vector2 Canvas(string id, float height) { Canvases.Add(id); return height <= 0 ? new Vector2(1000, 600) : new Vector2(200, height); } // 0: the room that's left

    /// <summary>Canvas buttons (by id) that get "clicked".</summary>
    public HashSet<string> CanvasClicks { get; } = [];
    public List<(string Id, bool Selected)> CanvasButtons { get; } = [];

    /// <summary>Where the "mouse" is inside the last canvas.</summary>
    public Vector2? Pointer { get; set; }
    public override Vector2? CanvasPointer => Pointer;
    public CanvasInput Interaction { get; set; }
    public override CanvasInput CanvasInteraction => Interaction with { Hovered = Interaction.Hovered || Pointer is not null, MousePosition = Pointer ?? Interaction.MousePosition };
    public override bool CanvasButton(string id, float height, bool selected)
    {
        CanvasButtons.Add((id, selected));
        return CanvasClicks.Contains(id);
    }
    public List<(int Width, int Height)> Pictures { get; } = [];
    public override void OverlayTexture(Texture texture, Vector2 min, Vector2 max) => Pictures.Add((texture.Width, texture.Height));
    public override bool Selectable(string label, bool selected, TextTone tone = TextTone.Normal) { _cursor += 20; return Item(label); }

    /// <summary>Tiles drawn, as "label:shape".</summary>
    public List<string> Tiles { get; } = [];
    public Dictionary<string, Vector4> TileColours { get; } = [];

    public override bool Tile(string label, Icon icon, bool selected, float size = 72)
    {
        Tiles.Add($"{Label(label)}:{icon.Shape}");
        TileColours[Label(label)] = icon.Color;
        return Item(label);
    }
    /// <summary>Viewports shown, by id (with the aspect ratio asked for).</summary>
    public List<(string Id, float? Aspect)> Viewports { get; } = [];
    public override ViewportInput Viewport(string id, RenderTexture texture, Vector2 size, float? aspect = null) { Viewports.Add((id, aspect)); return ViewportInput; }
    public override void SameLine() { }

    /// <summary>The tints of rows, by the label of the row drawn next.</summary>
    public Dictionary<string, (Vector4 Color, float Strength)> Tints { get; } = [];
    (Vector4, float)? _tint;
    public override void RowTint(Vector4 color, float strength, float height = 0) => _tint = (color, strength);

    /// <summary>The pictures at the end of rows, by the row's label, and how deep the lines beside each row went.</summary>
    public Dictionary<string, RowMark[]> Marks { get; } = [];
    public List<int> Guides { get; } = [];
    public override RowMark? RowMarks(string label, IReadOnlyList<RowMark> marks) { if (marks.Count > 0) Marks[label] = [.. marks]; return null; }
    public override void RowGuides(int depth, float height = 0) => Guides.Add(depth);

    /// <summary>Swatches clicked, as "id/name".</summary>
    public HashSet<string> SwatchClicks { get; } = [];
    public override int Swatches(string id, IReadOnlyList<(string Name, Vector4 Color)> swatches, int selected)
    {
        for (var i = 0; i < swatches.Count; i++) if (SwatchClicks.Contains($"{id}/{swatches[i].Name}")) return i;
        return -1;
    }

    /// <summary>Row buttons drawn, as "row label/id".</summary>
    public List<string> RowButtons { get; } = [];

    /// <summary>Row buttons that get clicked, as "row label/id" (the row being the last item drawn).</summary>
    public HashSet<string> RowClicks { get; } = [];

    public override bool RowButton(string id, RowIcon icon, int slot = 0)
    {
        var key = $"{_last}/{id}";
        RowButtons.Add(key);
        return RowClicks.Contains(key);
    }

    /// <summary>Rows (by their tree node's label) whose <see cref="RowToggle"/> gets clicked.</summary>
    public HashSet<string> ToggleRows { get; } = [];

    public override bool RowToggle(string id, ref bool value)
    {
        if (!ToggleRows.Contains(_last)) return false;
        value = !value;
        return true;
    }

    /// <summary>Text drawn on overlays (game UI), in order.</summary>
    public List<string> OverlayTexts { get; } = [];
    public int OverlayRects;

    public override void OverlayText(Vector2 position, string text, Vector4 color, float size) => OverlayTexts.Add(text);
    public override Vector2 MeasureText(string text, float size) => new(text.Length * size * 0.5f, size); // roughly, for layout tests
    public int OverlayImages;
    public override void OverlayImage(RenderTexture texture, Vector2 min, Vector2 max) => OverlayImages++;
    public override void OverlayRect(Vector2 min, Vector2 max, Vector4 color, float rounding = 0, float thickness = 0) => OverlayRects++;
    public override IDisposable LabelsOnLeft(float labelFraction = 0.4f) => Scope;

    /// <summary>Sections whose × is "clicked", by label.</summary>
    public HashSet<string> CloseSection { get; } = [];

    /// <summary>What is "dropped" on drop targets, by kind.</summary>
    public Dictionary<string, string> Drop { get; } = [];

    /// <summary>Drag sources offered, as "kind:payload".</summary>
    public List<string> DragSources { get; } = [];

    public override bool Section(string label, out bool closed, bool defaultOpen = true, Action? onHeader = null)
    {
        Item(label);
        onHeader?.Invoke();
        closed = CloseSection.Contains(Label(label));
        return !closed;
    }

    /// <summary>Sections whose on/off checkbox is "clicked", by label.</summary>
    public HashSet<string> ToggleSection { get; } = [];

    public override bool Section(string label, ref bool enabled, out bool closed, bool defaultOpen = true, Action? onHeader = null)
    {
        Item(label);
        onHeader?.Invoke();
        if (ToggleSection.Contains(Label(label))) enabled = !enabled;
        closed = CloseSection.Contains(Label(label));
        return !closed;
    }

    public override void DragSource(string kind, string payload, string preview) => DragSources.Add($"{kind}:{payload}");
    public override string? DropTarget(string kind) => Drop.Remove(kind, out var payload) ? payload : null;

    /// <summary>Where "drops" land on rows.</summary>
    public DropPlacement DropPlacement { get; set; } = DropPlacement.Inside;

    /// <summary>Restricts fake drops to the row with this label (null: the first row that asks).</summary>
    public string? DropOn { get; set; }

    public override string? DropTarget(string kind, out DropPlacement placement)
    {
        placement = DropPlacement;
        if (DropOn is not null && DropOn != _last) return null;
        return Drop.Remove(kind, out var payload) ? payload : null;
    }
    public override string? DragPayload(string kind) => Drop.GetValueOrDefault(kind);

    /// <summary>Tables started, as "id:columns".</summary>
    public readonly List<string> Tables = [];
    public int Cells;

    public override void SetNextOpen(bool open) => _nextOpen = open;
    bool? _nextOpen;

    /// <summary>A pretend scroll area this tall: tree rows are 20 apart, and rows below it aren't visible.</summary>
    public float VisibleHeight { get; set; } = float.MaxValue;
    float _cursor;
    public override bool IsVisible(float below, float height) => _cursor + below < VisibleHeight;
    public override void Gap(float height) { _cursor += height; Gaps.Add(height); }
    public override float CursorY => _cursor;
    /// <summary>Where ScrollTo was asked to go (null: never).</summary>
    public float? ScrolledTo { get; private set; }
    public override void ScrollTo(float y) => ScrolledTo = y;
    /// <summary>The gaps left for rows that weren't drawn.</summary>
    public List<float> Gaps { get; } = [];
    /// <summary>Tree nodes (by label) that are "folded": they return false.</summary>
    public HashSet<string> Folded { get; } = [];

    /// <summary>Context menus that are "open", by id; their items are clicked through <see cref="Click"/>.</summary>
    public HashSet<string> OpenContextMenus { get; } = [];

    /// <summary>Keys "pressed" this frame.</summary>
    public HashSet<string> Keys { get; } = [];

    public override bool ContextMenu(string id, bool background = false) => OpenContextMenus.Contains(id);
    public override bool MenuItem(string label, bool enabled = true, string? shortcut = null) => Item(label) && enabled;
    public override void EndContextMenu() { }

    /// <summary>Submenus that are "open", by label.</summary>
    public HashSet<string> OpenMenus { get; } = [];
    public override bool Menu(string label, bool enabled = true) { Item(label); return enabled && OpenMenus.Contains(Label(label)); }
    public override void EndMenu() { }
    public override void FocusNext() { }

    /// <summary>What search fields contain, by id (set it to "type" a search).</summary>
    public Dictionary<string, string> Searches { get; } = [];

    public override bool SearchField(string id, ref string value, string hint, int maxLength = 256)
    {
        Item(id);
        if (!Searches.TryGetValue(id, out var typed)) return false;
        value = typed;
        return true;
    }
    public override bool KeyPressed(string key) => Keys.Contains(key);
    public HashSet<string> Held { get; } = [];
    public override bool KeyHeld(string key) => Held.Contains(key);

    public override IDisposable Table(string id, int columns, bool borders = false, bool resizable = false)
    {
        Tables.Add($"{id}:{columns}");
        return Scope;
    }

    public override void NextCell() => Cells++;
    public override void NextItemWidth(float width) { }
    public override void Separator() { }
    /// <summary>How many times <see cref="Space"/> was called.</summary>
    public int Spaces { get; private set; }
    public override void Space() => Spaces++;
    /// <summary>Sections drawn that start closed.</summary>
    public HashSet<string> ClosedByDefault { get; } = [];
    /// <summary>Whether plain sections draw their contents (true by default); with false, only those in <see cref="OpenSections"/> do.</summary>
    public bool SectionsOpen { get; set; } = true;
    public HashSet<string> OpenSections { get; } = [];
    public override bool Section(string label, bool defaultOpen = true) { Item(label); if (!defaultOpen) ClosedByDefault.Add(Label(label)); return SectionsOpen || OpenSections.Contains(Label(label)); }
    public override bool TreeNode(string label, bool defaultOpen = false, bool selected = false, bool leaf = false, TextTone tone = TextTone.Normal)
    {
        Item(label);
        if (_tint is { } tint) Tints[Label(label)] = tint;
        _tint = null;
        _cursor += 20;
        var open = _nextOpen ?? true;
        _nextOpen = null;
        return open && !Folded.Contains(Label(label));
    }
    public override IDisposable Bold() => Scope;
    public override void TreePop() { }
    public override IDisposable Indent() => Scope;
    public override IDisposable Id(string id) { _ids.Push(id); return new IdScope(_ids); }
    public override IDisposable Id(int id) { _ids.Push(id.ToString()); return new IdScope(_ids); }
    int _disabledDepth;

    sealed class DisabledScope(Action end) : IDisposable { public void Dispose() => end(); }

    public override IDisposable Disabled(bool disabled = true)
    {
        if (!disabled) return Scope;
        _disabledDepth++;
        return new DisabledScope(() => _disabledDepth--);
    }
    public override IDisposable ScrollArea(string id, float height = 0, bool stickToBottom = false) => Scope;
    /// <summary>How wide the panel is: views that lay themselves out by it can be drawn both ways.</summary>
    public float Width { get; set; } = 400;
    public override float AvailableWidth => Width;
    public override Vector2 AvailableSize => new(400, 300);
    public override bool ItemHovered => false;
    public override KeyModifiers Modifiers => HeldModifiers;
    public KeyModifiers HeldModifiers { get; set; }
    public override bool ItemClicked => Click.Contains(_last);
    public override bool ItemDoubleClicked => DoubleClick.Contains(_last);
    public override bool ItemActivated => false;
    /// <summary>Set to make every widget report that an edit gesture just ended (a drag let go), so undo steps get recorded.</summary>
    public bool EndGestures { get; set; }
    public override bool ItemDeactivatedAfterEdit => EndGestures;
    /// <summary>Tooltips given, in order.</summary>
    public List<string> Tooltips { get; } = [];
    /// <summary>Popups opened with <see cref="OpenPopup"/>, in order.</summary>
    public List<string> OpenedPopups { get; } = [];
    /// <summary>Popups that are showing (set one to draw its menu items).</summary>
    public HashSet<string> ShownPopups { get; } = [];
    public override void OpenPopup(string id) { OpenedPopups.Add(id); ShownPopups.Add(id); }
    public override bool Popup(string id) => ShownPopups.Contains(id);

    public override void Tooltip(string text) => Tooltips.Add(text);
}
