using System.Numerics;
using Geewiz.Editor.Host.Graphics;
using ImGuiNET;

namespace Geewiz.Editor.Host;

/// <summary>The <see cref="Gui"/> facade implemented with Dear ImGui.</summary>
/// <param name="getClipboard">The system clipboard (ImGui's own is per-process on macOS).</param>
public sealed class ImGuiGui(Func<string>? getClipboard = null, Action<string>? setClipboard = null, Func<KeyModifiers>? deviceModifiers = null, Action<bool>? holdMouse = null, Action<Vector2>? warpMouse = null, Func<Texture, nint>? textureOf = null) : Gui
{
    readonly Dictionary<uint, CodeEditorWidget> _codeEditors = [];
    readonly Dictionary<uint, int> _tabSelection = [];
    static readonly Vector4 SuccessColor = new(0.45f, 0.85f, 0.5f, 1f);
    static readonly Vector4 WarningColor = new(0.95f, 0.75f, 0.3f, 1f);
    static readonly Vector4 ErrorColor = new(1f, 0.45f, 0.4f, 1f);
    static readonly Vector4 AccentColor = new(0.45f, 0.72f, 1f, 1f);

    // Stateless scope objects: each Dispose pops exactly one level, so one instance serves every nesting depth.
    readonly IDisposable _idScope = new Scope(ImGui.PopID);
    readonly IDisposable _indentScope = new Scope(() => ImGui.Unindent());
    readonly IDisposable _disabledScope = new Scope(ImGui.EndDisabled);
    readonly IDisposable _childScope = new Scope(ImGui.EndChild);
    readonly IDisposable _stickyChildScope = new Scope(() =>
    {
        // Follow new content only while already scrolled to the end, so reading older lines isn't interrupted.
        if (ImGui.GetScrollY() >= ImGui.GetScrollMaxY() - 1) ImGui.SetScrollHereY(1f);
        ImGui.EndChild();
    });
    readonly bool _mac = OperatingSystem.IsMacOS();

    // ---------------------------------------------------------------- text

    public override void FieldLabel(string text)
    {
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(text);
    }

    public override void Text(string text, TextTone tone = TextTone.Normal)
    {
        if (!PushTone(tone)) { ImGui.TextUnformatted(text); return; }
        ImGui.TextUnformatted(text);
        ImGui.PopStyleColor();
    }

    public override void Paragraph(string text, TextTone tone = TextTone.Normal)
    {
        var pushed = PushTone(tone);
        ImGui.PushTextWrapPos(0);
        ImGui.TextUnformatted(text);
        ImGui.PopTextWrapPos();
        if (pushed) ImGui.PopStyleColor();
    }

    public override void Heading(string text)
    {
        ImGui.Spacing();
        EditorFonts.PushSemiBold();
        ImGui.TextUnformatted(text);
        EditorFonts.PopSemiBold();
        ImGui.Separator();
    }

    public override void Bullet(string text)
    {
        ImGui.Bullet();
        ImGui.PushTextWrapPos(0);
        ImGui.TextUnformatted(text);
        ImGui.PopTextWrapPos();
    }

    public override void LabeledValue(string label, string value)
    {
        if (_valueColumnX is null) { ImGui.LabelText(label, value.Replace("%", "%%")); return; }
        Left(label);
        ImGui.TextUnformatted(value);
    }

    static bool PushTone(TextTone tone)
    {
        Vector4? color = tone switch
        {
            TextTone.Muted => ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled],
            TextTone.Success => SuccessColor,
            TextTone.Warning => WarningColor,
            TextTone.Error => ErrorColor,
            TextTone.Accent => AccentColor,
            _ => null,
        };
        if (color is null) return false;
        ImGui.PushStyleColor(ImGuiCol.Text, color.Value);
        return true;
    }

    // ---------------------------------------------------------------- inputs

    public override bool Button(string label) => ImGui.Button(label);

    public override bool Toggle(string label, ref bool value) => ImGui.Checkbox(Left(label), ref value);

    public override bool RadioButton(string label, bool active) => ImGui.RadioButton(label, active);

    public override bool TextField(string label, ref string value, int maxLength = 256) =>
        ImGui.InputText(Left(label), ref value, (uint)maxLength);

    public override bool SearchField(string id, ref string value, string hint, int maxLength = 256)
    {
        _pendingWidth = null;
        return ImGui.InputTextWithHint(id, hint, ref value, (uint)maxLength);
    }

    public override bool TextArea(string label, ref string value, float height = 0, int maxLength = 8192)
    {
        var size = new Vector2(-1, height > 0 ? height : ImGui.GetTextLineHeight() * 5);
        return ImGui.InputTextMultiline(Left(label), ref value, (uint)maxLength, size);
    }

    public override void SelectableText(string id, string text, float height = 0)
    {
        var size = new Vector2(-1, height > 0 ? height : MathF.Max(ImGui.GetTextLineHeight() * 3, ImGui.GetContentRegionAvail().Y));
        var copy = text;
        ImGui.InputTextMultiline($"##{id}", ref copy, (uint)text.Length + 16, size, ImGuiInputTextFlags.ReadOnly);
    }

    public override void SetClipboard(string text)
    {
        if (setClipboard is not null) setClipboard(text);
        else ImGui.SetClipboardText(text);
    }

    // ---------------------------------------------------------------- dragging a value

    DragCursor? _dragCursor;

    DragCursor? Cursor => _dragCursor ??= holdMouse is null || warpMouse is null ? null : new DragCursor(holdMouse, warpMouse);

    /// <summary>Every frame: gives the pointer back once the button is up, even if the widget isn't drawn any more.</summary>
    public void EndFrame() => Cursor?.Update(false, ImGui.IsMouseDown(ImGuiMouseButton.Left), Vector2.Zero);

    /// <summary>After a drag widget: once it's being dragged, the pointer is hidden and the field is lit up.</summary>
    bool AfterDrag(bool changed)
    {
        if (Cursor is not { } cursor) return changed;
        var active = ImGui.IsItemActive();
        var down = ImGui.IsMouseDown(ImGuiMouseButton.Left);
        cursor.Update(active && ImGui.IsMouseDragging(ImGuiMouseButton.Left, DragCursor.Threshold), down, ImGui.GetIO().MouseClickedPos[0]);
        if (cursor.Held && active)
            ImGui.GetWindowDrawList().AddRect(ImGui.GetItemRectMin() - new Vector2(1), ImGui.GetItemRectMax() + new Vector2(1),
                ImGui.GetColorU32(new Vector4(1f, 0.72f, 0.25f, 1f)), 3f, ImDrawFlags.None, 2f);
        return changed;
    }

    public override bool IntField(string label, ref int value)
    {
        return AfterDrag(ImGui.DragInt(Left(label), ref value));
    }

    public override bool FloatField(string label, ref float value, float dragSpeed = 0.1f)
    {
        return AfterDrag(ImGui.DragFloat(Left(label), ref value, dragSpeed));
    }

    // ---------------------------------------------------------------- sliders: click to type, drag to slide

    uint _slidingId, _typeNextId, _typingId;
    Vector2 _slidePress;
    bool _slideDragged;

    /// <summary>Before a slider: if the last click on it was a plain click, it turns into a text box for typing the value.</summary>
    void BeforeSlider(uint id)
    {
        if (_typeNextId != id) return;
        _typeNextId = 0;
        _typingId = id;
        ImGui.SetKeyboardFocusHere();
    }

    /// <summary>
    /// After a slider. A press that doesn't move leaves the value alone (a click types, a drag slides); letting go of such a
    /// click makes the slider a text box next frame. Returns whether the value changed.
    /// </summary>
    bool AfterSlider(uint id, bool changed)
    {
        if (_typingId == id)
        {
            if (ImGui.IsItemDeactivated()) _typingId = 0;
            return changed;
        }
        if (ImGui.IsItemActivated())
        {
            _slidingId = id;
            _slidePress = ImGui.GetIO().MouseClickedPos[0];
            _slideDragged = false;
        }
        if (_slidingId != id) return changed;
        if (ImGui.IsItemActive() && !_slideDragged)
        {
            if (Vector2.Distance(ImGui.GetIO().MousePos, _slidePress) >= DragCursor.Threshold) _slideDragged = true;
            else changed = false; // still just a click so far: the caller keeps the old value
        }
        if (ImGui.IsItemDeactivated())
        {
            if (!_slideDragged && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem)) _typeNextId = id;
            _slidingId = 0;
        }
        return changed;
    }

    public override bool Slider(string label, ref float value, float min, float max)
    {
        var shown = Left(label);
        var id = ImGui.GetID(shown);
        BeforeSlider(id);
        var before = value;
        var changed = ImGui.SliderFloat(shown, ref value, min, max);
        var result = AfterSlider(id, changed);
        if (changed && !result) value = before; // a click that hasn't moved doesn't change the value
        return result;
    }

    public override bool Slider(string label, ref int value, int min, int max)
    {
        var shown = Left(label);
        var id = ImGui.GetID(shown);
        BeforeSlider(id);
        var before = value;
        var changed = ImGui.SliderInt(shown, ref value, min, max);
        var result = AfterSlider(id, changed);
        if (changed && !result) value = before;
        return result;
    }

    /// <summary>
    /// A row of drag fields side by side (X, Y, Z), each its own widget, so the one being dragged is the one that lights up
    /// and hides the pointer.
    /// </summary>
    bool DragComponents(string label, Span<float> values, float dragSpeed) => DragComponents(label, values, null, dragSpeed);

    bool DragComponents(string label, Span<int> values) => DragComponents(label, default, values, 0.1f);

    /// <summary>A row of fields, one per component of a vector (floats, or whole numbers when <paramref name="whole"/> is given).</summary>
    bool DragComponents(string label, Span<float> floats, Span<int> whole, float dragSpeed)
    {
        var count = whole.Length > 0 ? whole.Length : floats.Length;
        var id = Left(label);
        var hash = id.IndexOf("##", StringComparison.Ordinal);
        var visible = hash > 0 ? id[..hash] : ""; // a label still to draw (when labels aren't on the left)
        var total = ImGui.CalcItemWidth();
        var spacing = ImGui.GetStyle().ItemInnerSpacing.X;
        var each = MathF.Max(8, (total - spacing * (count - 1)) / count);
        var changed = false;
        var finished = false;
        ImGui.PushID(id);
        for (var i = 0; i < count; i++)
        {
            if (i > 0) ImGui.SameLine(0, spacing);
            ImGui.PushID(i);
            ImGui.SetNextItemWidth(each);
            if (whole.Length > 0)
            {
                var number = whole[i];
                if (ImGui.DragInt("##v", ref number)) { whole[i] = number; changed = true; }
            }
            else
            {
                var value = floats[i];
                if (ImGui.DragFloat("##v", ref value, dragSpeed)) { floats[i] = value; changed = true; }
            }
            AfterDrag(false);
            finished |= ImGui.IsItemDeactivatedAfterEdit();
            if (count <= 3) TintAxis(i); // X red, Y green, Z blue: which one is which, at a glance
            _rowLastId = ImGui.GetItemID();
            ImGui.PopID();
        }
        _rowDeactivatedAfterEdit = finished;
        ImGui.PopID();
        if (visible.Length > 0)
        {
            ImGui.SameLine(0, spacing);
            ImGui.TextUnformatted(visible);
        }
        return changed;
    }

    static readonly Vector4[] AxisColors = [new(0.86f, 0.32f, 0.32f, 1f), new(0.42f, 0.76f, 0.36f, 1f), new(0.36f, 0.52f, 0.92f, 1f)];

    /// <summary>A thin coloured edge on the left of the last item (one axis of a vector).</summary>
    static void TintAxis(int axis)
    {
        var min = ImGui.GetItemRectMin();
        var max = ImGui.GetItemRectMax();
        ImGui.GetWindowDrawList().AddRectFilled(min, new Vector2(min.X + 2.5f, max.Y), ImGui.GetColorU32(AxisColors[axis]), ImGui.GetStyle().FrameRounding, ImDrawFlags.RoundCornersLeft);
    }

    public override bool Vector2Field(string label, ref Vector2 value, float dragSpeed = 0.1f)
    {
        Span<float> parts = [value.X, value.Y];
        if (!DragComponents(label, parts, dragSpeed)) return false;
        value = new Vector2(parts[0], parts[1]);
        return true;
    }

    public override bool Vector2IntField(string label, ref Vector2Int value)
    {
        Span<int> parts = [value.X, value.Y];
        if (!DragComponents(label, parts)) return false;
        value = new Vector2Int(parts[0], parts[1]);
        return true;
    }

    public override bool Vector3IntField(string label, ref Vector3Int value)
    {
        Span<int> parts = [value.X, value.Y, value.Z];
        if (!DragComponents(label, parts)) return false;
        value = new Vector3Int(parts[0], parts[1], parts[2]);
        return true;
    }

    public override bool Vector3Field(string label, ref Vector3 value, float dragSpeed = 0.1f)
    {
        Span<float> parts = [value.X, value.Y, value.Z];
        if (!DragComponents(label, parts, dragSpeed)) return false;
        value = new Vector3(parts[0], parts[1], parts[2]);
        return true;
    }

    public override bool ColorField(string label, ref Vector4 rgba, bool swatchOnly = false) =>
        ImGui.ColorEdit4(swatchOnly ? label : Left(label), ref rgba, WheelFlags | (swatchOnly ? ImGuiColorEditFlags.NoInputs | ImGuiColorEditFlags.NoLabel : ImGuiColorEditFlags.None));

    /// <summary>What every colour's picker looks like: a wheel, with transparency beside it and shown on the swatch.</summary>
    const ImGuiColorEditFlags WheelFlags = ImGuiColorEditFlags.PickerHueWheel | ImGuiColorEditFlags.AlphaBar | ImGuiColorEditFlags.AlphaPreviewHalf;

    public override bool ColorWheel(string label, ref Vector4 rgba, bool alpha = true)
    {
        var title = label.Split("##")[0];
        if (title.Length > 0) ImGui.TextUnformatted(title);
        ImGui.SetNextItemWidth(Math.Clamp(ImGui.GetContentRegionAvail().X, 120, 260));
        return ImGui.ColorPicker4($"##wheel{label}", ref rgba, (alpha ? WheelFlags : ImGuiColorEditFlags.PickerHueWheel | ImGuiColorEditFlags.NoAlpha) | ImGuiColorEditFlags.NoSidePreview | ImGuiColorEditFlags.DisplayRGB | ImGuiColorEditFlags.DisplayHex);
    }

    public override bool Dropdown(string label, ref int selectedIndex, IReadOnlyList<string> options)
    {
        var preview = selectedIndex >= 0 && selectedIndex < options.Count ? options[selectedIndex] : "";
        if (!ImGui.BeginCombo(Left(label), preview)) return false;

        var changed = false;
        for (var i = 0; i < options.Count; i++)
        {
            var isSelected = i == selectedIndex;
            if (ImGui.Selectable($"{options[i]}##{i}", isSelected) && !isSelected)
            {
                selectedIndex = i;
                changed = true;
            }
            if (isSelected) ImGui.SetItemDefaultFocus();
        }
        ImGui.EndCombo();
        return changed;
    }

    public override bool FlyoutDropdown(string label, string prompt, ref int selectedIndex, IReadOnlyList<FlyoutItem> options)
    {
        if (!ImGui.BeginCombo(Left(label), prompt)) return false;

        var changed = false;
        foreach (var group in options.Select(option => option.Group).Distinct(StringComparer.Ordinal))
        {
            if (!ImGui.BeginMenu(group)) continue;
            for (var i = 0; i < options.Count; i++)
            {
                if (options[i].Group != group) continue;
                if (!ImGui.MenuItem($"{options[i].Label}##{i}")) continue;
                selectedIndex = i;
                changed = true;
            }
            ImGui.EndMenu();
        }
        ImGui.EndCombo();
        return changed;
    }

    // ---------------------------------------------------------------- templates: segmented, range, meter, callout, canvas

    /// <summary>The colour a tone draws in (text tones, and the accent of callouts and meters).</summary>
    static Vector4 ToneColor(TextTone tone) => tone switch
    {
        TextTone.Success => SuccessColor,
        TextTone.Warning => WarningColor,
        TextTone.Error => ErrorColor,
        TextTone.Accent => AccentColor,
        _ => ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled],
    };

    static Vector4 WithAlpha(Vector4 color, float alpha) => new(color.X, color.Y, color.Z, alpha);

    public override bool Segmented(string label, ref int selected, IReadOnlyList<string> options)
    {
        var id = Left(label);
        var hash = id.IndexOf("##", StringComparison.Ordinal);
        var visible = hash > 0 ? id[..hash] : "";
        var total = MathF.Max(40, ImGui.CalcItemWidth());
        var style = ImGui.GetStyle();
        const float gap = 2f;

        // As many segments per row as fit, spread evenly over the rows.
        var widest = 0f;
        foreach (var option in options) widest = MathF.Max(widest, ImGui.CalcTextSize(option).X);
        widest += style.FramePadding.X * 2 + 4;
        var perRow = Math.Clamp((int)((total + gap) / (widest + gap)), 1, Math.Max(1, options.Count));
        var rows = (options.Count + perRow - 1) / Math.Max(1, perRow);
        perRow = (options.Count + rows - 1) / Math.Max(1, rows);
        var height = ImGui.GetFrameHeight();
        var width = (total - gap * (perRow - 1)) / perRow;

        ImGui.PushID(id);
        var origin = ImGui.GetCursorScreenPos();
        ImGui.InvisibleButton("##segments", new Vector2(total, rows * height + (rows - 1) * gap));
        ImGui.PopID();

        var mouse = ImGui.GetIO().MousePos;
        Vector2 CellMin(int i) => origin + new Vector2(i % perRow * (width + gap), i / perRow * (height + gap));
        var hot = -1;
        for (var i = 0; i < options.Count; i++)
        {
            var min = CellMin(i);
            if (mouse.X >= min.X && mouse.X < min.X + width && mouse.Y >= min.Y && mouse.Y < min.Y + height) hot = i;
        }

        var changed = false;
        if (ImGui.IsItemActivated() && hot >= 0 && hot != selected)
        {
            selected = hot;
            changed = true;
            _editedItems.Add(ImGui.GetItemID());
        }

        var draw = ImGui.GetWindowDrawList();
        var hovered = ImGui.IsItemHovered();
        var textColor = ImGui.GetColorU32(ImGuiCol.Text);
        for (var i = 0; i < options.Count; i++)
        {
            var min = CellMin(i);
            var max = min + new Vector2(width, height);
            var isSelected = i == selected;
            var fill = isSelected ? style.Colors[(int)ImGuiCol.ButtonActive]
                : hovered && i == hot ? style.Colors[(int)ImGuiCol.ButtonHovered]
                : style.Colors[(int)ImGuiCol.FrameBg];
            // Rounded outer corners only, so the row reads as one control.
            var flags = ImDrawFlags.RoundCornersNone;
            var column = i % perRow;
            var row = i / perRow;
            if (column == 0 && row == 0) flags |= ImDrawFlags.RoundCornersTopLeft;
            if (column == perRow - 1 && row == 0 || i == options.Count - 1 && row == 0) flags |= ImDrawFlags.RoundCornersTopRight;
            if (column == 0 && row == rows - 1) flags |= ImDrawFlags.RoundCornersBottomLeft;
            if (i == options.Count - 1) flags |= ImDrawFlags.RoundCornersBottomRight;
            draw.AddRectFilled(min, max, ImGui.GetColorU32(fill), style.FrameRounding, flags);
            var size = ImGui.CalcTextSize(options[i]);
            draw.AddText(min + new Vector2(MathF.Max(0, (width - size.X) / 2), (height - size.Y) / 2), isSelected ? ImGui.GetColorU32(new Vector4(1, 1, 1, 1)) : textColor, options[i]);
        }

        if (visible.Length > 0)
        {
            ImGui.SameLine(0, style.ItemInnerSpacing.X);
            ImGui.TextUnformatted(visible);
        }
        return changed;
    }

    /// <summary>Which handle of a range slider is being dragged (0 low, 1 high), while one is.</summary>
    int _rangeHandle;

    public override bool RangeSlider(string label, ref float low, ref float high, float min, float max)
    {
        var id = Left(label);
        var hash = id.IndexOf("##", StringComparison.Ordinal);
        var visible = hash > 0 ? id[..hash] : "";
        var total = MathF.Max(60, ImGui.CalcItemWidth());
        var style = ImGui.GetStyle();
        var height = ImGui.GetFrameHeight();
        var lineHeight = ImGui.GetTextLineHeight();

        ImGui.PushID(id);
        var origin = ImGui.GetCursorScreenPos();
        ImGui.InvisibleButton("##range", new Vector2(total, height + lineHeight));
        ImGui.PopID();

        var margin = 8f; // room for the handles at the ends
        var left = origin.X + margin;
        var right = origin.X + total - margin;
        float X(float v) => left + (right - left) * Math.Clamp((v - min) / MathF.Max(1e-6f, max - min), 0, 1);
        float ValueAt(float x) => min + (max - min) * Math.Clamp((x - left) / MathF.Max(1, right - left), 0, 1);

        var changed = false;
        var mouseX = ImGui.GetIO().MousePos.X;
        if (ImGui.IsItemActivated()) _rangeHandle = MathF.Abs(mouseX - X(low)) <= MathF.Abs(mouseX - X(high)) && !(mouseX > X(high) && low == high) ? 0 : 1;
        if (ImGui.IsItemActive())
        {
            var value = ValueAt(mouseX);
            if (_rangeHandle == 0 && MathF.Abs(value - low) > 1e-6f) { low = MathF.Min(value, high); changed = true; }
            else if (_rangeHandle == 1 && MathF.Abs(value - high) > 1e-6f) { high = MathF.Max(value, low); changed = true; }
            if (changed) _editedItems.Add(ImGui.GetItemID());
        }

        var draw = ImGui.GetWindowDrawList();
        var mid = origin.Y + height / 2;
        draw.AddRectFilled(origin, new Vector2(origin.X + total, origin.Y + height), ImGui.GetColorU32(ImGuiCol.FrameBg), style.FrameRounding);
        draw.AddRectFilled(new Vector2(left, mid - 2), new Vector2(right, mid + 2), ImGui.GetColorU32(new Vector4(1, 1, 1, 0.12f)), 2);
        draw.AddRectFilled(new Vector2(X(low), mid - 2), new Vector2(X(high), mid + 2), ImGui.GetColorU32(AccentColor), 2);
        var active = ImGui.IsItemActive();
        foreach (var (v, handle) in new[] { (low, 0), (high, 1) })
        {
            var lit = active && _rangeHandle == handle;
            draw.AddCircleFilled(new Vector2(X(v), mid), lit ? 6.5f : 5.5f, ImGui.GetColorU32(lit ? new Vector4(1, 1, 1, 1) : new Vector4(0.9f, 0.9f, 0.92f, 1)));
        }
        // The two values, each under its own handle, kept in the row and apart from each other.
        var (lowValue, highValue) = (low, high);
        var textY = origin.Y + height + 1;
        var lowText = lowValue.ToString("0.##");
        var highText = highValue.ToString("0.##");
        var lowSize = ImGui.CalcTextSize(lowText);
        var highSize = ImGui.CalcTextSize(highText);
        var centre = origin.X + total / 2;
        var lowX = Math.Clamp(X(lowValue) - lowSize.X / 2, origin.X, MathF.Min(origin.X + total - lowSize.X, centre - lowSize.X - 2));
        var highX = Math.Clamp(X(highValue) - highSize.X / 2, MathF.Max(origin.X, centre + 2), origin.X + total - highSize.X);
        var textColor = ImGui.GetColorU32(ImGuiCol.TextDisabled);
        draw.AddText(new Vector2(lowX, textY), textColor, lowText);
        draw.AddText(new Vector2(highX, textY), textColor, highText);

        if (visible.Length > 0)
        {
            ImGui.SameLine(0, style.ItemInnerSpacing.X);
            ImGui.TextUnformatted(visible);
        }
        return changed;
    }

    // ---------------------------------------------------------------- curve editor

    static readonly (string Name, Func<Curve> Make)[] CurvePresets =
    [
        ("Flat", () => Curve.Constant(1)),
        ("Straight up", () => Curve.Linear(0, 1)),
        ("Straight down", () => Curve.Linear(1, 0)),
        ("Ease in and out", Curve.EaseInOut),
        ("Ease in", () => Curve.EaseIn(0, 1)),
        ("Bell", () => Curve.Bell(1)),
    ];

    uint _curveMenuFor;
    int _curveMenuKey = -1;
    int _curveDragKey = -1;

    public override bool CurveField(string label, Curve curve, float min = 0, float max = 1, float height = 120)
    {
        var hash = label.IndexOf("##", StringComparison.Ordinal);
        var title = hash < 0 ? label : label[..hash];
        if (title.Length > 0) ImGui.TextUnformatted(title);
        var changed = false;
        ImGui.PushID(label);

        // The right-click menu is drawn before the canvas, so the canvas is the last item (what callers ask about).
        var menuId = ImGui.GetID("##curveMenu");
        if (_curveMenuFor == menuId) { ImGui.OpenPopup("##curveMenu"); _curveMenuFor = 0; }
        if (ImGui.BeginPopup("##curveMenu"))
        {
            var key = _curveMenuKey;
            if (key >= 0 && key < curve.Keys.Count)
            {
                var straight = curve.Keys[key].Linear;
                if (ImGui.MenuItem("Straight line after this key", null, straight)) { curve.SetLinear(key, !straight); changed = true; }
                if (ImGui.MenuItem("Delete this key", null, false, curve.Keys.Count > 2)) { curve.RemoveKey(key); changed = true; }
                ImGui.Separator();
            }
            ImGui.TextDisabled("Replace with a shape");
            foreach (var (name, make) in CurvePresets)
                if (ImGui.MenuItem(name)) { curve.Keys = make().Keys; changed = true; }
            ImGui.EndPopup();
        }

        var width = MathF.Max(80, ImGui.GetContentRegionAvail().X);
        var origin = ImGui.GetCursorScreenPos();
        ImGui.InvisibleButton("##curve", new Vector2(width, height));
        var id = ImGui.GetItemID();
        var active = ImGui.IsItemActive();
        var hovered = ImGui.IsItemHovered();
        var mouse = ImGui.GetIO().MousePos;

        const float pad = 14f;
        var lo = MathF.Min(min, curve.MinValue);
        var hi = MathF.Max(max, curve.MaxValue);
        if (hi - lo < 1e-4f) hi = lo + 1;
        float X(float t) => origin.X + pad + t * (width - 2 * pad);
        float Y(float v) => origin.Y + height - pad - (v - lo) / (hi - lo) * (height - 2 * pad);
        float TimeAt(float x) => Math.Clamp((x - origin.X - pad) / (width - 2 * pad), 0, 1);
        float ValueAt(float y) => lo + (hi - lo) * Math.Clamp((origin.Y + height - pad - y) / (height - 2 * pad), 0, 1);

        var hit = -1;
        var best = 11f * 11f;
        for (var i = 0; i < curve.Keys.Count; i++)
        {
            var d = Vector2.DistanceSquared(mouse, new Vector2(X(curve.Keys[i].Time), Y(curve.Keys[i].Value)));
            if (d <= best) { best = d; hit = i; }
        }

        if (ImGui.IsItemActivated()) _curveDragKey = hit;
        if (hovered && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left))
        {
            if (hit >= 0) changed |= curve.RemoveKey(hit);
            else { curve.AddKey(TimeAt(mouse.X), ValueAt(mouse.Y)); changed = true; }
            _curveDragKey = -1;
        }
        else if (active && _curveDragKey >= 0 && _curveDragKey < curve.Keys.Count)
        {
            var before = curve.Keys[_curveDragKey];
            var shift = (Modifiers & KeyModifiers.Shift) != 0; // shift: only up and down
            curve.MoveKey(_curveDragKey, shift ? before.Time : TimeAt(mouse.X), ValueAt(mouse.Y));
            changed |= curve.Keys[_curveDragKey] != before;
        }
        if (!active) _curveDragKey = -1;
        if (ImGui.IsItemClicked(ImGuiMouseButton.Right)) { _curveMenuFor = menuId; _curveMenuKey = hit; }

        // drawing
        var draw = ImGui.GetWindowDrawList();
        var frame = origin + new Vector2(width, height);
        draw.AddRectFilled(origin, frame, ImGui.GetColorU32(new Vector4(0.07f, 0.075f, 0.085f, 1f)), 4f);
        var faint = ImGui.GetColorU32(new Vector4(1, 1, 1, 0.07f));
        var label2 = ImGui.GetColorU32(new Vector4(0.6f, 0.62f, 0.68f, 1f));
        for (var q = 0; q <= 4; q++) draw.AddLine(new Vector2(X(q / 4f), origin.Y + pad), new Vector2(X(q / 4f), frame.Y - pad), faint);
        foreach (var v in new[] { lo, (lo + hi) / 2, hi })
        {
            draw.AddLine(new Vector2(origin.X + pad, Y(v)), new Vector2(frame.X - pad, Y(v)), faint);
        }
        draw.AddText(new Vector2(origin.X + 2, Y(hi) - 7), label2, hi.ToString("0.##"));
        draw.AddText(new Vector2(origin.X + 2, Y(lo) - 7), label2, lo.ToString("0.##"));

        const int samples = 96;
        var points = new Vector2[samples + 1];
        for (var i = 0; i <= samples; i++)
        {
            var t = i / (float)samples;
            points[i] = new Vector2(X(t), Y(Math.Clamp(curve.Evaluate(t), lo, hi)));
        }
        draw.AddPolyline(ref points[0], points.Length, ImGui.GetColorU32(AccentColor), ImDrawFlags.None, 2f);

        for (var i = 0; i < curve.Keys.Count; i++)
        {
            var k = curve.Keys[i];
            var centre = new Vector2(X(k.Time), Y(k.Value));
            var lit = i == hit && (hovered || active) || active && i == _curveDragKey;
            var radius = lit ? 6f : 4.5f;
            var fill = ImGui.GetColorU32(lit ? new Vector4(1, 1, 1, 1) : new Vector4(0.92f, 0.93f, 0.96f, 1));
            if (k.Linear) draw.AddQuadFilled(centre + new Vector2(0, -radius - 1), centre + new Vector2(radius + 1, 0), centre + new Vector2(0, radius + 1), centre + new Vector2(-radius - 1, 0), fill);
            else draw.AddCircleFilled(centre, radius, fill);
        }
        if (hovered && hit >= 0 || active && _curveDragKey >= 0)
        {
            var k = curve.Keys[Math.Clamp(active && _curveDragKey >= 0 ? _curveDragKey : hit, 0, curve.Keys.Count - 1)];
            ImGui.SetTooltip($"time {k.Time:0.##}, value {k.Value:0.###}");
        }
        else if (hovered)
        {
            ImGui.SetTooltip("Drag a point · double-click to add or remove one · right-click for shapes");
        }

        FinishComposite(changed);
        ImGui.PopID();
        return changed;
    }

    // ---------------------------------------------------------------- gradient editor

    static readonly (string Name, Func<Gradient> Make)[] GradientPresets =
    [
        ("White", () => Gradient.Solid(Vector4.One)),
        ("White to transparent", () => Gradient.FadeOut(Vector4.One)),
        ("Black to white", () => Gradient.Fade(new Vector4(0, 0, 0, 1), Vector4.One)),
        ("Red to green", Gradient.RedToGreen),
        ("Fire", Gradient.Fire),
    ];

    readonly Dictionary<uint, int> _gradientSelected = [];
    uint _gradientMenuFor;
    int _gradientMenuStop = -1;
    int _gradientDragStop = -1;

    public override bool GradientField(string label, Gradient gradient)
    {
        var hash = label.IndexOf("##", StringComparison.Ordinal);
        var title = hash < 0 ? label : label[..hash];
        if (title.Length > 0) ImGui.TextUnformatted(title);
        var changed = false;
        ImGui.PushID(label);
        var widgetId = ImGui.GetID("##gradient");
        _gradientSelected.TryGetValue(widgetId, out var selected);
        selected = Math.Clamp(selected, 0, Math.Max(0, gradient.Stops.Count - 1));

        var menuId = ImGui.GetID("##gradientMenu");
        if (_gradientMenuFor == menuId) { ImGui.OpenPopup("##gradientMenu"); _gradientMenuFor = 0; }
        if (ImGui.BeginPopup("##gradientMenu"))
        {
            var stop = _gradientMenuStop;
            if (stop >= 0 && stop < gradient.Stops.Count)
            {
                if (ImGui.MenuItem("Delete this stop", null, false, gradient.Stops.Count > 2)) { gradient.RemoveStop(stop); changed = true; }
                ImGui.Separator();
            }
            ImGui.TextDisabled("Replace with");
            foreach (var (name, make) in GradientPresets)
                if (ImGui.MenuItem(name)) { gradient.Stops = make().Stops; selected = 0; changed = true; }
            ImGui.EndPopup();
        }

        const float barHeight = 24f, markerHeight = 15f, pad = 8f;
        var width = MathF.Max(80, ImGui.GetContentRegionAvail().X);
        var top = ImGui.GetCursorScreenPos();

        // The selected stop's colour and place are drawn first (below the bar), so the bar is the last item.
        ImGui.SetCursorScreenPos(new Vector2(top.X, top.Y + barHeight + markerHeight + 4));
        if (gradient.Stops.Count > 0)
        {
            var stop = gradient.Stops[selected];
            var color = stop.Color;
            ImGui.PushID("selected");
            if (ImGui.ColorEdit4("##color", ref color, ImGuiColorEditFlags.NoInputs | ImGuiColorEditFlags.NoLabel | ImGuiColorEditFlags.AlphaPreviewHalf | ImGuiColorEditFlags.AlphaBar))
            {
                gradient.SetColor(selected, color);
                changed = true;
            }
            ImGui.SameLine();
            var percent = stop.Position * 100;
            ImGui.SetNextItemWidth(MathF.Max(60, width - ImGui.GetFrameHeight() - ImGui.GetStyle().ItemSpacing.X));
            var floor = selected > 0 ? gradient.Stops[selected - 1].Position * 100 : 0;
            var ceiling = selected < gradient.Stops.Count - 1 ? gradient.Stops[selected + 1].Position * 100 : 100;
            if (ImGui.DragFloat("##position", ref percent, 0.25f, floor, ceiling, "Stop at %.0f%%"))
            {
                gradient.MoveStop(selected, percent / 100);
                changed = true;
            }
            ImGui.PopID();
        }
        var end = ImGui.GetCursorScreenPos();

        ImGui.SetCursorScreenPos(top);
        ImGui.InvisibleButton("##bar", new Vector2(width, barHeight + markerHeight));
        var id = ImGui.GetItemID();
        var active = ImGui.IsItemActive();
        var hovered = ImGui.IsItemHovered();
        var mouse = ImGui.GetIO().MousePos;
        var left = top.X + pad;
        var right = top.X + width - pad;
        float StopX(float p) => left + p * (right - left);
        float PositionAt(float x) => Math.Clamp((x - left) / (right - left), 0, 1);

        var hit = -1;
        var bestDistance = 8f;
        if (mouse.Y >= top.Y + barHeight - 3)
            for (var i = 0; i < gradient.Stops.Count; i++)
            {
                var d = MathF.Abs(mouse.X - StopX(gradient.Stops[i].Position));
                if (d <= bestDistance) { bestDistance = d; hit = i; }
            }

        if (ImGui.IsItemActivated())
        {
            _gradientDragStop = hit;
            if (hit >= 0) selected = hit;
        }
        if (hovered && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left))
        {
            if (hit >= 0) { if (gradient.RemoveStop(hit)) { changed = true; selected = Math.Clamp(selected, 0, gradient.Stops.Count - 1); } }
            else { selected = gradient.AddStop(PositionAt(mouse.X)); changed = true; }
            _gradientDragStop = -1;
        }
        else if (active && _gradientDragStop >= 0 && _gradientDragStop < gradient.Stops.Count)
        {
            var before = gradient.Stops[_gradientDragStop].Position;
            gradient.MoveStop(_gradientDragStop, PositionAt(mouse.X));
            changed |= gradient.Stops[_gradientDragStop].Position != before;
        }
        if (!active) _gradientDragStop = -1;
        if (ImGui.IsItemClicked(ImGuiMouseButton.Right)) { _gradientMenuFor = menuId; _gradientMenuStop = hit; if (hit >= 0) selected = hit; }
        _gradientSelected[widgetId] = selected;

        // drawing: a chequerboard under the bar, then the colours in strips between stops
        var draw = ImGui.GetWindowDrawList();
        var barMin = new Vector2(left, top.Y);
        var barMax = new Vector2(right, top.Y + barHeight);
        const float cell = 8f;
        var dark = ImGui.GetColorU32(new Vector4(0.25f, 0.25f, 0.27f, 1f));
        var light = ImGui.GetColorU32(new Vector4(0.42f, 0.42f, 0.45f, 1f));
        for (var row = 0; row * cell < barHeight; row++)
            for (var column = 0; barMin.X + column * cell < barMax.X; column++)
            {
                var a = barMin + new Vector2(column * cell, row * cell);
                var b = new Vector2(MathF.Min(a.X + cell, barMax.X), MathF.Min(a.Y + cell, barMax.Y));
                draw.AddRectFilled(a, b, (row + column) % 2 == 0 ? dark : light);
            }
        var anchors = new List<(float Position, Vector4 Color)> { (0f, gradient.Evaluate(0)) };
        anchors.AddRange(gradient.Stops.Select(stop => (stop.Position, stop.Color)));
        anchors.Add((1f, gradient.Evaluate(1)));
        for (var i = 0; i + 1 < anchors.Count; i++)
        {
            var (p0, c0) = anchors[i];
            var (p1, c1) = anchors[i + 1];
            if (p1 <= p0) continue;
            var u = ImGui.GetColorU32(c0);
            var v = ImGui.GetColorU32(c1);
            draw.AddRectFilledMultiColor(new Vector2(StopX(p0), barMin.Y), new Vector2(StopX(p1), barMax.Y), u, v, v, u);
        }
        draw.AddRect(barMin, barMax, ImGui.GetColorU32(new Vector4(1, 1, 1, 0.25f)), 0f);

        for (var i = 0; i < gradient.Stops.Count; i++)
        {
            var stop = gradient.Stops[i];
            var x = StopX(stop.Position);
            var y = top.Y + barHeight + 1;
            Vector2[] house = [new(x, y), new(x + 6, y + 6), new(x + 6, y + markerHeight - 2), new(x - 6, y + markerHeight - 2), new(x - 6, y + 6)];
            draw.AddConvexPolyFilled(ref house[0], house.Length, ImGui.GetColorU32(new Vector4(stop.Color.X, stop.Color.Y, stop.Color.Z, 1)));
            var lit = i == selected;
            draw.AddPolyline(ref house[0], house.Length, ImGui.GetColorU32(lit ? new Vector4(1, 1, 1, 1) : new Vector4(0.6f, 0.62f, 0.68f, 1)), ImDrawFlags.Closed, lit ? 2f : 1f);
        }
        if (hovered && hit < 0 && !active) ImGui.SetTooltip("Double-click to add a stop · drag a marker to move it · right-click for more");

        ImGui.SetCursorScreenPos(end);
        FinishComposite(changed);
        ImGui.PopID();
        return changed;
    }

    // ---------------------------------------------------------------- falloff

    static readonly (string Name, Func<Curve> Make)[] FalloffPresets =
    [
        ("Even", () => Curve.Linear(0, 1)),
        ("Slow to start (squared)", () => Steps(t => t * t)),
        ("Quick to start", () => Steps(t => 1 - (1 - t) * (1 - t))),
        ("Smooth at both ends", () => Steps(t => t * t * (3 - 2 * t))),
        ("Thickens like mist", () => Steps(t => (1 - MathF.Exp(-3 * t)) / (1 - MathF.Exp(-3)))),
        ("All at the far end", () => new([new(0, 0, true), new(.75f, .06f, true), new(1, 1, true)])),
    ];

    static Curve Steps(Func<float, float> f) => new(Enumerable.Range(0, 6).Select(i => new CurveKey(i / 5f, f(i / 5f), true)));

    readonly Dictionary<uint, int> _falloffSelected = [];
    uint _falloffMenuFor;
    int _falloffMenuStop, _falloffDrag = -1;

    public override bool FalloffField(string label, Curve falloff, float from = 0, float to = 1, string unit = "")
    {
        var title = label.Split("##")[0];
        if (title.Length > 0) ImGui.TextUnformatted(title);
        var changed = false;
        ImGui.PushID(label);
        var widget = ImGui.GetID("##falloff");
        _falloffSelected.TryGetValue(widget, out var selected);
        selected = Math.Clamp(selected, 0, Math.Max(0, falloff.Keys.Count - 1));
        var menuId = ImGui.GetID("##falloffMenu");
        if (_falloffMenuFor == menuId) { ImGui.OpenPopup("##falloffMenu"); _falloffMenuFor = 0; }
        if (ImGui.BeginPopup("##falloffMenu"))
        {
            if (_falloffMenuStop >= 0 && _falloffMenuStop < falloff.Keys.Count)
            {
                if (ImGui.MenuItem("Straight to the next stop", null, falloff.Keys[_falloffMenuStop].Linear)) { falloff.SetLinear(_falloffMenuStop, !falloff.Keys[_falloffMenuStop].Linear); changed = true; }
                if (ImGui.MenuItem("Delete this stop", null, false, falloff.Keys.Count > 2)) { falloff.RemoveKey(_falloffMenuStop); changed = true; }
                ImGui.Separator();
            }
            ImGui.TextDisabled("Replace with");
            foreach (var (name, make) in FalloffPresets) if (ImGui.MenuItem(name)) { falloff.Keys = make().Keys; selected = 0; changed = true; }
            if (ImGui.MenuItem("The other way round")) { falloff.Keys = [.. falloff.Keys.Select((k, i) => new CurveKey(1 - k.Time, k.Value, i > 0 && falloff.Keys[i - 1].Linear)).Reverse()]; changed = true; }
            ImGui.EndPopup();
        }

        const float height = 64, foot = 15, pad = 8;
        var width = MathF.Max(120, ImGui.GetContentRegionAvail().X);
        var top = ImGui.GetCursorScreenPos();
        var text = ImGui.GetTextLineHeight();
        // The chosen stop's numbers first (they stand below), so that the bar is the last item.
        ImGui.SetCursorScreenPos(new Vector2(top.X, top.Y + height + foot + text + 6));
        selected = Math.Clamp(selected, 0, Math.Max(0, falloff.Keys.Count - 1));
        if (falloff.Keys.Count > 0)
        {
            var key = falloff.Keys[selected];
            var (place, amount) = (from + key.Time * (to - from), key.Value * 100);
            float Limit(int i, float end) => i >= 0 && i < falloff.Keys.Count ? from + falloff.Keys[i].Time * (to - from) : end;
            var half = (width - ImGui.GetStyle().ItemSpacing.X) / 2;
            ImGui.SetNextItemWidth(half);
            if (ImGui.DragFloat("##place", ref place, MathF.Max(MathF.Abs(to - from) / 400, 1e-4f), Limit(selected - 1, from), Limit(selected + 1, to), MathF.Abs(to - from) > 20 ? $"At %.0f {unit}" : $"At %.2f {unit}"))
            {
                falloff.MoveKey(selected, (place - from) / (MathF.Abs(to - from) < 1e-6f ? 1 : to - from), key.Value);
                changed = true;
            }
            ImGui.SameLine();
            ImGui.SetNextItemWidth(half);
            if (ImGui.SliderFloat("##amount", ref amount, 0, 100, "Amount %.0f%%")) { falloff.MoveKey(selected, key.Time, Math.Clamp(amount / 100, 0, 1)); changed = true; }
        }
        var end = ImGui.GetCursorScreenPos();

        ImGui.SetCursorScreenPos(top);
        ImGui.InvisibleButton("##bar", new Vector2(width, height + foot));
        var (active, hovered, mouse) = (ImGui.IsItemActive(), ImGui.IsItemHovered(), ImGui.GetIO().MousePos);
        float left = top.X + pad, right = top.X + width - pad, high = top.Y + 5, low = top.Y + height - 2;
        float X(float t) => left + t * (right - left);
        float Y(float v) => low + (high - low) * Math.Clamp(v, 0, 1);
        float TimeAt(float x) => Math.Clamp((x - left) / (right - left), 0, 1);
        float AmountAt(float y) => Math.Clamp((y - low) / (high - low), 0, 1);
        var hit = -1;
        var nearest = 100f;
        for (var i = 0; i < falloff.Keys.Count; i++)
        {
            var key = falloff.Keys[i];
            // A stop is held by its point on the line, or by its marker under the bar.
            var away = MathF.Min(Vector2.DistanceSquared(mouse, new(X(key.Time), Y(key.Value))), mouse.Y > top.Y + height - 2 ? (mouse.X - X(key.Time)) * (mouse.X - X(key.Time)) : 1e9f);
            if (away < nearest) (hit, nearest) = (i, away);
        }
        if (ImGui.IsItemActivated()) { _falloffDrag = hit; if (hit >= 0) selected = hit; _falloffByMarker = mouse.Y > top.Y + height; }
        if (hovered && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left))
        {
            if (hit < 0) { selected = falloff.AddKey(TimeAt(mouse.X), AmountAt(mouse.Y)); falloff.SetLinear(selected, true); changed = true; }
            else if (falloff.RemoveKey(hit)) { selected = Math.Clamp(selected, 0, falloff.Keys.Count - 1); changed = true; }
            _falloffDrag = -1;
        }
        else if (active && _falloffDrag >= 0 && _falloffDrag < falloff.Keys.Count && ImGui.IsMouseDragging(ImGuiMouseButton.Left, 2))
        {
            var was = falloff.Keys[_falloffDrag];
            falloff.MoveKey(_falloffDrag, TimeAt(mouse.X), _falloffByMarker ? was.Value : AmountAt(mouse.Y));
            changed |= falloff.Keys[_falloffDrag] != was;
        }
        if (!active) _falloffDrag = -1;
        if (ImGui.IsItemClicked(ImGuiMouseButton.Right)) { _falloffMenuFor = menuId; _falloffMenuStop = hit; if (hit >= 0) selected = hit; }
        _falloffSelected[widget] = selected;

        // The bar: from clear to full by the amount, the line over it, and the stops.
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(new(left, top.Y), new(right, top.Y + height), ImGui.GetColorU32(ImGuiCol.FrameBg), 3);
        var steps = Math.Max(8, (int)((right - left) / 4));
        for (var i = 0; i < steps; i++)
        {
            float a = i / (float)steps, b = (i + 1) / (float)steps, va = Math.Clamp(falloff.Evaluate(a), 0, 1), vb = Math.Clamp(falloff.Evaluate(b), 0, 1);
            uint ca = ImGui.GetColorU32(new Vector4(1, 1, 1, va * .75f)), cb = ImGui.GetColorU32(new Vector4(1, 1, 1, vb * .75f));
            draw.AddRectFilledMultiColor(new(X(a), top.Y), new(X(b), top.Y + height), ca, cb, cb, ca);
            draw.AddLine(new(X(a), Y(va)), new(X(b), Y(vb)), ImGui.GetColorU32(new Vector4(0, 0, 0, .55f)), 4);
            draw.AddLine(new(X(a), Y(va)), new(X(b), Y(vb)), ImGui.GetColorU32(AccentColor), 2);
        }
        for (var i = 0; i < falloff.Keys.Count; i++)
        {
            var key = falloff.Keys[i];
            var lit = i == selected;
            var edge = ImGui.GetColorU32(lit ? new Vector4(1, 1, 1, 1) : new Vector4(.6f, .62f, .68f, 1));
            var at = new Vector2(X(key.Time), Y(key.Value));
            draw.AddCircleFilled(at, lit ? 5 : 4, ImGui.GetColorU32(new Vector4(.1f, .1f, .12f, 1)));
            draw.AddCircle(at, lit ? 5 : 4, edge, 0, 2);
            float x = at.X, y = top.Y + height + 1;
            Vector2[] house = [new(x, y), new(x + 6, y + 6), new(x + 6, y + foot - 2), new(x - 6, y + foot - 2), new(x - 6, y + 6)];
            draw.AddConvexPolyFilled(ref house[0], house.Length, ImGui.GetColorU32(new Vector4(new Vector3(.12f + .88f * Math.Clamp(key.Value, 0, 1)), 1)));
            draw.AddPolyline(ref house[0], house.Length, edge, ImDrawFlags.Closed, lit ? 2 : 1);
        }
        string At(float v) => $"{v.ToString(MathF.Abs(to - from) > 20 ? "0" : "0.##")} {unit}".Trim();
        var dim = ImGui.GetColorU32(ImGuiCol.TextDisabled);
        draw.AddText(new(left, top.Y + height + foot + 1), dim, At(from));
        draw.AddText(new(right - ImGui.CalcTextSize(At(to)).X, top.Y + height + foot + 1), dim, At(to));
        if (hovered && hit < 0 && !active) ImGui.SetTooltip($"{falloff.Evaluate(TimeAt(mouse.X)):P0} at {At(from + TimeAt(mouse.X) * (to - from))}\nDouble-click to add a stop · drag one to move it · right-click for ready-made falloffs");

        ImGui.SetCursorScreenPos(end);
        FinishComposite(changed);
        ImGui.PopID();
        return changed;
    }

    bool _falloffByMarker;

    // ---------------------------------------------------------------- slots and pickers

    /// <summary>Dev/test: GEEWIZ_OPEN_PICKER=Label opens the picker of the slot with that label once, so a capture can show it.</summary>
    static readonly string? DevOpenPicker = Environment.GetEnvironmentVariable("GEEWIZ_OPEN_PICKER");
    bool _devPickerOpened;

    IReadOnlyList<PickerItem> _pickerItems = [];
    string _pickerSearch = "";
    bool _pickerFocus;

    static bool Matches(PickerItem item, string[] terms) =>
        terms.All(t => item.Label.Contains(t, StringComparison.OrdinalIgnoreCase) || item.Detail?.Contains(t, StringComparison.OrdinalIgnoreCase) == true);

    public override unsafe SlotResult Slot(string label, string? name, SlotOptions options)
    {
        var id = Left(label);
        var hash = id.IndexOf("##", StringComparison.Ordinal);
        var visible = hash > 0 ? id[..hash] : "";
        var style = ImGui.GetStyle();
        var total = MathF.Max(90, ImGui.CalcItemWidth());
        var filled = name is not null;
        var thumbnail = filled && options.Thumbnail is not null && textureOf?.Invoke(options.Thumbnail) is { } and not 0;
        var height = thumbnail ? 52f : ImGui.GetFrameHeight();
        var clearWidth = filled && options.CanClear ? ImGui.GetFrameHeight() : 0f;
        var mainWidth = total - clearWidth - (clearWidth > 0 ? style.ItemInnerSpacing.X : 0);
        string? chosen = null;
        var (cleared, reveal) = (false, false);

        ImGui.PushID(id);
        var origin = ImGui.GetCursorScreenPos();
        ImGui.InvisibleButton("##slot", new Vector2(mainWidth, height));
        var hovered = ImGui.IsItemHovered();
        var clicked = ImGui.IsItemClicked(ImGuiMouseButton.Left);
        if (DevOpenPicker is { } wanted && wanted == label && !_devPickerOpened) { clicked = true; _devPickerOpened = true; }
        if (hovered && filled && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left)) reveal = true;

        // Dropping: something of an accepted kind, checked before it is delivered.
        var dragFits = false;
        string? refused = null;
        foreach (var drop in options.Drops)
            if (DragPayload(drop.Kind) is { } dragging && drop.Accepts(dragging)) dragFits = true;
        if (options.Drops.Count > 0 && ImGui.BeginDragDropTarget())
        {
            foreach (var drop in options.Drops)
            {
                var payload = ImGui.AcceptDragDropPayload(drop.Kind, ImGuiDragDropFlags.AcceptBeforeDelivery | ImGuiDragDropFlags.AcceptNoDrawDefaultRect);
                if (payload.NativePtr == null || payload.Data == IntPtr.Zero) continue;
                var data = System.Text.Encoding.UTF8.GetString((byte*)payload.Data, payload.DataSize);
                if (!drop.Accepts(data)) refused = drop.WhyNot?.Invoke(data);
                else if (payload.IsDelivery()) chosen = data;
            }
            if (refused is not null) ImGui.SetTooltip(refused.Replace("%", "%%"));
            ImGui.EndDragDropTarget();
        }

        if (ImGui.BeginPopupContextItem("##slotMenu"))
        {
            if (ImGui.MenuItem(options.RevealLabel, null, false, filled)) reveal = true;
            if (ImGui.MenuItem("Clear", null, false, filled && options.CanClear)) cleared = true;
            ImGui.EndPopup();
        }

        if (clicked && !reveal && options.Items is { } items)
        {
            _pickerItems = items();
            _pickerSearch = "";
            _pickerFocus = true;
            ImGui.OpenPopup("##picker");
        }
        // The list is as wide as the slot (at least 280), kept inside the window it was opened from.
        var windowLeft = ImGui.GetWindowPos().X;
        var windowRight = windowLeft + ImGui.GetWindowWidth();
        var listWidth = MathF.Min(MathF.Max(total, 280), windowRight - windowLeft - 8);
        var picked = DrawPicker(options, new Vector2(Math.Clamp(origin.X, windowLeft + 4, MathF.Max(windowLeft + 4, windowRight - listWidth - 4)), origin.Y + height + 2), listWidth, filled);
        if (picked.Chosen is not null) chosen = picked.Chosen;
        cleared |= picked.Cleared;

        // The box itself.
        var draw = ImGui.GetWindowDrawList();
        var max = origin + new Vector2(mainWidth, height);
        var fill = dragFits ? new Vector4(AccentColor.X, AccentColor.Y, AccentColor.Z, 0.22f)
            : hovered ? style.Colors[(int)ImGuiCol.FrameBgHovered] : style.Colors[(int)ImGuiCol.FrameBg];
        draw.AddRectFilled(origin, max, ImGui.GetColorU32(fill), style.FrameRounding);
        if (dragFits) draw.AddRect(origin, max, ImGui.GetColorU32(AccentColor), style.FrameRounding, ImDrawFlags.None, 2f);
        else if (refused is not null) draw.AddRect(origin, max, ImGui.GetColorU32(ToneColor(TextTone.Error)), style.FrameRounding, ImDrawFlags.None, 2f);

        var square = height - 8;
        var left = origin.X + 4;
        var textX = left + 2;
        if (thumbnail)
        {
            var (tw, th) = (options.Thumbnail!.Width, options.Thumbnail.Height);
            var fit = MathF.Min(square / MathF.Max(tw, 1), square / MathF.Max(th, 1));
            var size = new Vector2(tw * fit, th * fit);
            var pos = new Vector2(left + (square - size.X) / 2, origin.Y + 4 + (square - size.Y) / 2);
            draw.AddRectFilled(new Vector2(left, origin.Y + 4), new Vector2(left + square, origin.Y + 4 + square), ImGui.GetColorU32(new Vector4(0.07f, 0.075f, 0.085f, 1)), 3f);
            draw.AddImage(textureOf!(options.Thumbnail), pos, pos + size);
            textX = left + square + 8;
        }
        else if (options.Icon is { } icon && filled)
        {
            var iconSize = height - 6;
            IconPainter.Draw(draw, icon, new Vector2(left, origin.Y + 3), iconSize);
            textX = left + iconSize + 4;
        }

        var room = max.X - textX - 6;
        var line = ImGui.GetTextLineHeight();
        if (refused is not null)
        {
            draw.AddText(new Vector2(textX, origin.Y + (height - line) / 2), ImGui.GetColorU32(ToneColor(TextTone.Error)), Shorten(refused, room));
        }
        else if (dragFits && options.DropHint is { } dropHint)
        {
            draw.AddText(new Vector2(textX, origin.Y + (height - line) / 2), ImGui.GetColorU32(AccentColor), Shorten(dropHint, room));
        }
        else if (!filled)
        {
            draw.AddText(new Vector2(textX, origin.Y + (height - line) / 2), ImGui.GetColorU32(ImGuiCol.TextDisabled), Shorten(options.Empty, room));
        }
        else if (thumbnail || options.Detail is not null && height > line * 1.8f)
        {
            draw.AddText(new Vector2(textX, origin.Y + height / 2 - line - 1), ImGui.GetColorU32(ImGuiCol.Text), Shorten(name!, room));
            if (options.Detail is { } detail)
                draw.AddText(new Vector2(textX, origin.Y + height / 2 + 1), ImGui.GetColorU32(ToneColor(options.DetailTone)), Shorten(detail, room));
        }
        else
        {
            var shown = Shorten(name!, room);
            draw.AddText(new Vector2(textX, origin.Y + (height - line) / 2), ImGui.GetColorU32(ImGuiCol.Text), shown);
            if (options.Detail is { } detail)
            {
                var used = ImGui.CalcTextSize(shown).X + 12;
                var detailText = Shorten(detail, room - used);
                var w = ImGui.CalcTextSize(detailText).X;
                if (room - used > 30) draw.AddText(new Vector2(max.X - w - 6, origin.Y + (height - line) / 2), ImGui.GetColorU32(ToneColor(options.DetailTone)), detailText);
            }
        }
        if (hovered && !dragFits)
            ImGui.SetTooltip((options.Hint ?? name ?? options.Empty).Replace("%", "%%") + (options.Items is not null ? "\nClick to choose" : "") + (options.Drops.Count > 0 ? "\nOr drag one here" : ""));

        if (clearWidth > 0)
        {
            ImGui.SameLine(0, style.ItemInnerSpacing.X);
            if (ImGui.Button("×", new Vector2(clearWidth, height))) cleared = true;
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Clear");
        }
        ImGui.PopID();
        if (visible.Length > 0)
        {
            ImGui.SameLine(0, style.ItemInnerSpacing.X);
            ImGui.TextUnformatted(visible);
        }
        return new SlotResult(chosen, cleared && chosen is null, reveal);
    }

    /// <summary>The searchable list that opens under a slot: a search box (focused), then matching choices; Enter takes the first.</summary>
    SlotResult DrawPicker(SlotOptions options, Vector2 at, float width, bool filled)
    {
        ImGui.SetNextWindowPos(at);
        ImGui.SetNextWindowSize(new Vector2(width, 0));
        if (!ImGui.BeginPopup("##picker")) return default;
        string? chosen = null;
        var cleared = false;

        if (_pickerFocus) { ImGui.SetKeyboardFocusHere(); _pickerFocus = false; }
        ImGui.SetNextItemWidth(-1);
        var enter = ImGui.InputTextWithHint("##search", "Search...", ref _pickerSearch, 128, ImGuiInputTextFlags.EnterReturnsTrue);
        var terms = _pickerSearch.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var matches = _pickerItems.Where(i => Matches(i, terms)).ToList();
        var showNone = options.CanClear && filled && terms.Length == 0;

        const float row = 24f;
        var rows = matches.Count + (showNone ? 1 : 0) + Math.Max(0, matches.Select(m => m.Group).Distinct().Count(g => g is not null));
        ImGui.BeginChild("##list", new Vector2(0, MathF.Min(300, MathF.Max(rows, 1) * (row + 2) + 6)));
        var draw = ImGui.GetWindowDrawList();
        if (showNone && ImGui.Selectable("None##none", false, ImGuiSelectableFlags.None, new Vector2(0, row))) { cleared = true; ImGui.CloseCurrentPopup(); }
        if (matches.Count == 0) ImGui.TextDisabled(_pickerItems.Count == 0 ? "Nothing here yet." : "Nothing matches.");
        string? group = null;
        for (var i = 0; i < matches.Count; i++)
        {
            var item = matches[i];
            if (item.Group is not null && item.Group != group) { ImGui.TextDisabled(item.Group); group = item.Group; }
            if (ImGui.Selectable($"##item{i}", false, ImGuiSelectableFlags.None, new Vector2(0, row)) || enter && i == 0)
            {
                chosen = item.Value;
                ImGui.CloseCurrentPopup();
            }
            var min = ImGui.GetItemRectMin();
            var maxPoint = ImGui.GetItemRectMax();
            var textX = min.X + 6;
            if (item.Icon is { } icon)
            {
                IconPainter.Draw(draw, icon, new Vector2(min.X + 3, min.Y + 2), row - 4);
                textX = min.X + row + 4;
            }
            var line = ImGui.GetTextLineHeight();
            var detailWidth = item.Detail is null ? 0 : MathF.Min(ImGui.CalcTextSize(item.Detail).X, (maxPoint.X - textX) * 0.5f);
            draw.AddText(new Vector2(textX, min.Y + (row - line) / 2), ImGui.GetColorU32(ImGuiCol.Text), Shorten(item.Label, maxPoint.X - textX - detailWidth - 14));
            if (item.Detail is { } detail && detailWidth > 0)
                draw.AddText(new Vector2(maxPoint.X - detailWidth - 8, min.Y + (row - line) / 2), ImGui.GetColorU32(ImGuiCol.TextDisabled), Shorten(detail, detailWidth));
        }
        ImGui.EndChild();
        ImGui.EndPopup();
        return new SlotResult(chosen, cleared);
    }

    public override void Meter(string label, float fraction, string text, TextTone tone = TextTone.Accent)
    {
        var id = Left(label);
        ImGui.PushStyleColor(ImGuiCol.PlotHistogram, WithAlpha(ToneColor(tone), 0.85f));
        ImGui.ProgressBar(Math.Clamp(fraction, 0, 1), new Vector2(-1, 0), text); // the overlay is plain text, not a format string
        ImGui.PopStyleColor();
        _ = id;
    }

    public override void Callout(string text, TextTone tone = TextTone.Muted)
    {
        var draw = ImGui.GetWindowDrawList();
        var style = ImGui.GetStyle();
        var accent = tone == TextTone.Muted ? new Vector4(0.55f, 0.58f, 0.65f, 1f) : ToneColor(tone);
        const float pad = 6f, bar = 3f;
        var origin = ImGui.GetCursorScreenPos();
        var localX = ImGui.GetCursorPos().X; // text wrapping is set in window coordinates, not screen ones
        var width = ImGui.GetContentRegionAvail().X;

        draw.ChannelsSplit(2);
        draw.ChannelsSetCurrent(1);
        ImGui.BeginGroup();
        ImGui.Dummy(new Vector2(0, pad - style.ItemSpacing.Y * 0.5f));
        ImGui.Indent(pad + bar);
        ImGui.PushTextWrapPos(localX + width - pad);
        if (tone != TextTone.Muted) ImGui.PushStyleColor(ImGuiCol.Text, WithAlpha(accent, 1f));
        ImGui.TextUnformatted(text);
        if (tone != TextTone.Muted) ImGui.PopStyleColor();
        ImGui.PopTextWrapPos();
        ImGui.Unindent(pad + bar);
        ImGui.Dummy(new Vector2(0, pad - style.ItemSpacing.Y * 0.5f));
        ImGui.EndGroup();
        var max = new Vector2(origin.X + width, ImGui.GetItemRectMax().Y);
        draw.ChannelsSetCurrent(0);
        draw.AddRectFilled(origin, max, ImGui.GetColorU32(WithAlpha(accent, 0.10f)), 3f);
        draw.AddRectFilled(origin, new Vector2(origin.X + bar, max.Y), ImGui.GetColorU32(WithAlpha(accent, 0.9f)), 3f, ImDrawFlags.RoundCornersLeft);
        draw.ChannelsMerge();
    }

    public override Vector2 Canvas(string id, float height)
    {
        var width = MathF.Max(40, ImGui.GetContentRegionAvail().X);
        if (height <= 0) height = MathF.Max(80, ImGui.GetContentRegionAvail().Y); // 0: all the room that's left
        var origin = ImGui.GetCursorScreenPos();
        ImGui.PushID(id);
        ImGui.InvisibleButton("##canvas", new Vector2(width, height), ImGuiButtonFlags.MouseButtonLeft | ImGuiButtonFlags.MouseButtonRight | ImGuiButtonFlags.MouseButtonMiddle);
        ImGui.PopID();
        _canvasHovered = ImGui.IsItemHovered();
        _canvasActive = ImGui.IsItemActive();
        // The wheel belongs to the canvas while the pointer is over it: without this the window under it scrolls as well.
        Interop.ImGuiInternal.SetItemKeyOwner(ImGuiKey.MouseWheelY, 0);
        Interop.ImGuiInternal.SetItemKeyOwner(ImGuiKey.MouseWheelX, 0);

        var io = ImGui.GetIO();
        _canvasLeftPressed = _canvasHovered && ImGui.IsMouseClicked(ImGuiMouseButton.Left);
        _canvasRightPressed = _canvasHovered && ImGui.IsMouseClicked(ImGuiMouseButton.Right);
        _canvasDoubleClicked = _canvasHovered && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left);
        _canvasLeftReleased = ImGui.IsMouseReleased(ImGuiMouseButton.Left) && (_canvasWasActive || _canvasHovered);
        _canvasRightReleased = ImGui.IsMouseReleased(ImGuiMouseButton.Right) && (_canvasWasActive || _canvasHovered);
        _canvasWasActive = _canvasActive;

        // Keys only while the pointer is over the canvas, and then they are the canvas's, not the editor's shortcuts.
        _canvasKeys = CanvasKeys.None;
        if (_canvasHovered || _canvasActive)
        {
            var primary = OperatingSystem.IsMacOS() ? io.KeySuper : io.KeyCtrl;
            if (ImGui.IsKeyPressed(ImGuiKey.Delete, false) || ImGui.IsKeyPressed(ImGuiKey.Backspace, false)) _canvasKeys |= CanvasKeys.Delete;
            if (primary && ImGui.IsKeyPressed(ImGuiKey.A, false)) _canvasKeys |= CanvasKeys.SelectAll;
            if (!primary && !io.KeyShift && !io.KeyAlt && ImGui.IsKeyPressed(ImGuiKey.F, false)) _canvasKeys |= CanvasKeys.Frame;
            if (ImGui.IsKeyPressed(ImGuiKey.Escape, false)) _canvasKeys |= CanvasKeys.Cancel;
            if (_canvasKeys != CanvasKeys.None) io.WantCaptureKeyboard = true;
        }

        ImGui.GetWindowDrawList().AddRectFilled(origin, origin + new Vector2(width, height), ImGui.GetColorU32(new Vector4(0.07f, 0.075f, 0.085f, 1f)), 4f);
        _overlayOrigin = origin;
        _overlayMax = origin + new Vector2(width, height);
        return new Vector2(width, height);
    }

    bool _canvasHovered, _canvasActive, _canvasWasActive;
    bool _canvasLeftPressed, _canvasRightPressed, _canvasLeftReleased, _canvasRightReleased, _canvasDoubleClicked;
    CanvasKeys _canvasKeys;

    public override Vector2? CanvasPointer
    {
        get
        {
            var mouse = ImGui.GetIO().MousePos;
            var inside = mouse.X >= _overlayOrigin.X && mouse.Y >= _overlayOrigin.Y && mouse.X <= _overlayMax.X && mouse.Y <= _overlayMax.Y;
            return inside && ImGui.IsWindowHovered() ? mouse - _overlayOrigin : null;
        }
    }

    public override CanvasInput CanvasInteraction
    {
        get
        {
            var io = ImGui.GetIO();
            var ownsPointer = _canvasHovered || _canvasActive;
            var pointer = io.MousePos - _overlayOrigin;
            return new CanvasInput(_canvasHovered, pointer, ownsPointer ? io.MouseDelta : Vector2.Zero,
                _canvasActive && ImGui.IsMouseDown(ImGuiMouseButton.Left), _canvasActive && ImGui.IsMouseDown(ImGuiMouseButton.Right),
                _canvasActive && ImGui.IsMouseDown(ImGuiMouseButton.Middle), _canvasHovered ? io.MouseWheel : 0, Modifiers)
            {
                ScrollH = _canvasHovered ? io.MouseWheelH : 0,
                LeftPressed = _canvasLeftPressed,
                LeftReleased = _canvasLeftReleased,
                RightPressed = _canvasRightPressed,
                RightReleased = _canvasRightReleased,
                LeftDoubleClicked = _canvasDoubleClicked,
                SpaceHeld = (_canvasHovered || _canvasActive) && ImGui.IsKeyDown(ImGuiKey.Space),
                Keys = _canvasKeys,
            };
        }
    }

    public override bool CanvasButton(string id, float height, bool selected)
    {
        var width = MathF.Max(40, ImGui.GetContentRegionAvail().X);
        var origin = ImGui.GetCursorScreenPos();
        ImGui.PushID(id);
        ImGui.InvisibleButton("##row", new Vector2(width, height));
        ImGui.PopID();
        var hovered = ImGui.IsItemHovered();
        var clicked = ImGui.IsItemClicked(ImGuiMouseButton.Left);
        var draw = ImGui.GetWindowDrawList();
        var max = origin + new Vector2(width, height);
        var accent = ImGui.GetStyle().Colors[(int)ImGuiCol.CheckMark];
        draw.AddRectFilled(origin, max, ImGui.GetColorU32(hovered ? new Vector4(0.12f, 0.13f, 0.15f, 1f) : new Vector4(0.085f, 0.09f, 0.1f, 1f)), 4f);
        if (selected) draw.AddRect(origin, max, ImGui.GetColorU32(accent), 4f, ImDrawFlags.None, 1.5f);
        _overlayOrigin = origin;
        _overlayMax = max;
        return clicked;
    }

    public override bool Tile(string label, Icon icon, bool selected, float size = 72)
    {
        var hash = label.IndexOf("##", StringComparison.Ordinal);
        var text = hash < 0 ? label : label[..hash];
        var lineHeight = ImGui.GetTextLineHeight();
        var origin = ImGui.GetCursorScreenPos();

        var iconSize = size * 0.8f;
        var labelY = 2 + iconSize * 0.95f; // just under the drawing
        ImGui.PushID(label);
        var clicked = ImGui.Selectable("##tile", selected, ImGuiSelectableFlags.None, new Vector2(size, labelY + lineHeight + 4));
        var hovered = ImGui.IsItemHovered();
        ImGui.PopID();

        var draw = ImGui.GetWindowDrawList();
        IconPainter.Draw(draw, icon, origin + new Vector2((size - iconSize) / 2, 2), iconSize);

        var shown = Shorten(text, size - 4);
        var textWidth = ImGui.CalcTextSize(shown).X;
        draw.AddText(origin + new Vector2((size - textWidth) / 2, labelY), ImGui.GetColorU32(ImGuiCol.Text), shown);
        if (hovered && shown != text) ImGui.SetTooltip(text);
        return clicked;
    }

    public override bool Selectable(string label, bool selected, TextTone tone = TextTone.Normal)
    {
        var pushed = PushTone(tone);
        var clicked = ImGui.Selectable(label, selected);
        if (pushed) ImGui.PopStyleColor();
        return clicked;
    }

    public override ViewportInput Viewport(string id, RenderTexture texture, Vector2 size, float? aspect = null) => ViewportAt(id, texture, size, aspect, null);

    public override ViewportInput Viewport(string id, RenderTexture texture, Vector2 size, Vector2 imageSize) => ViewportAt(id, texture, size, null, imageSize);

    ViewportInput ViewportAt(string id, RenderTexture texture, Vector2 size, float? aspect, Vector2? exact)
    {
        size = Vector2.Max(size, Vector2.One);
        var io = ImGui.GetIO();
        var areaOrigin = ImGui.GetCursorScreenPos();

        // Letterbox: the image keeps its aspect (or is exactly the size asked for), centred, with dark bars filling the rest. Exact sizes land on whole pixels.
        var imageSize = exact is { } e ? Vector2.Max(e, Vector2.One) : aspect is { } a ? Vector2.Max(Viewports.Fit(size, a), Vector2.One) : size;
        var origin = areaOrigin + (size - imageSize) * 0.5f;
        if (exact is not null) origin = new Vector2(MathF.Round(origin.X * io.DisplayFramebufferScale.X) / io.DisplayFramebufferScale.X, MathF.Round(origin.Y * io.DisplayFramebufferScale.Y) / io.DisplayFramebufferScale.Y);
        if (aspect is not null || exact is not null)
            ImGui.GetWindowDrawList().AddRectFilled(areaOrigin, areaOrigin + size, ImGui.GetColorU32(new Vector4(0.05f, 0.05f, 0.055f, 1f)));

        // An invisible button owns the area, so drags with any button belong to the viewport, not the window.
        ImGui.SetCursorScreenPos(areaOrigin);
        ImGui.InvisibleButton(id, size, ImGuiButtonFlags.MouseButtonLeft | ImGuiButtonFlags.MouseButtonRight | ImGuiButtonFlags.MouseButtonMiddle);
        var hovered = ImGui.IsItemHovered();
        var active = ImGui.IsItemActive();
        var clicked = ImGui.IsItemClicked(ImGuiMouseButton.Left);

        _overlayOrigin = origin;
        _overlayMax = origin + imageSize;

        // GL textures are stored bottom-up, so flip vertically (Vulkan's are top-down already).
        if (texture is Graphics.IUiTexture { UiId: not 0 and var uiId })
            ImGui.GetWindowDrawList().AddImage(uiId, origin, origin + imageSize, Vector2.Zero, Vector2.One);

        var modifiers = Modifiers;
        return new ViewportInput(
            Hovered: hovered,
            Active: active,
            MousePosition: io.MousePos - origin,
            MouseDelta: hovered || active ? io.MouseDelta : Vector2.Zero,
            LeftDown: active && ImGui.IsMouseDown(ImGuiMouseButton.Left),
            RightDown: active && ImGui.IsMouseDown(ImGuiMouseButton.Right),
            MiddleDown: active && ImGui.IsMouseDown(ImGuiMouseButton.Middle),
            Scroll: hovered ? io.MouseWheel : 0,
            Modifiers: modifiers,
            Clicked: clicked,
            Origin: origin) { ScrollH = hovered ? io.MouseWheelH : 0 };
    }

    // ---------------------------------------------------------------- layout

    // ---------------------------------------------------------------- code

    public override void CodeEditor(string id, Text.CodeDocument document, Vector2 size, Action? onSave = null)
    {
        var key = ImGui.GetID(id);
        if (!_codeEditors.TryGetValue(key, out var widget))
            _codeEditors[key] = widget = new CodeEditorWidget(getClipboard ?? (() => ImGui.GetClipboardText() ?? ""), setClipboard ?? ImGui.SetClipboardText);
        widget.Draw(id, document, size, onSave);
    }

    // VS Code's tab colours.
    static readonly Vector4 TabBackground = new(0.176f, 0.176f, 0.176f, 1f);     // #2D2D2D
    static readonly Vector4 TabActive = new(0.118f, 0.118f, 0.118f, 1f);         // #1E1E1E
    static readonly Vector4 TabHovered = new(0.2f, 0.2f, 0.2f, 1f);

    public override int Tabs(string id, IReadOnlyList<Tab> tabs, ref int selected, bool closable = true)
    {
        var key = ImGui.GetID(id);
        var forceSelection = !_tabSelection.TryGetValue(key, out var lastSelected) || lastSelected != selected;
        var closed = -1;

        ImGui.PushStyleColor(ImGuiCol.Tab, TabBackground);
        ImGui.PushStyleColor(ImGuiCol.TabActive, TabActive);
        ImGui.PushStyleColor(ImGuiCol.TabHovered, TabHovered);
        ImGui.PushStyleColor(ImGuiCol.TabUnfocusedActive, TabActive);
        ImGui.PushStyleVar(ImGuiStyleVar.TabRounding, 0f);
        if (ImGui.BeginTabBar(id, ImGuiTabBarFlags.FittingPolicyScroll | ImGuiTabBarFlags.NoCloseWithMiddleMouseButton))
        {
            for (var i = 0; i < tabs.Count; i++)
            {
                var tab = tabs[i];
                var open = true;
                var flags = tab.Unsaved ? ImGuiTabItemFlags.UnsavedDocument : ImGuiTabItemFlags.None;
                if (forceSelection && i == selected) flags |= ImGuiTabItemFlags.SetSelected;
                var visible = closable ? ImGui.BeginTabItem($"{tab.Label}###{id}{i}", ref open, flags) : BeginTabWithoutClose($"{tab.Label}###{id}{i}", flags);
                if (visible)
                {
                    if (!forceSelection) selected = i;
                    ImGui.EndTabItem();
                }
                if (tab.Tooltip is { } tip && ImGui.IsItemHovered()) ImGui.SetTooltip(tip.Replace("%", "%%"));
                // A middle click closes a tab the way its × does (the owner can still ask about unsaved changes).
                if (closable && ImGui.IsItemHovered() && ImGui.IsMouseReleased(ImGuiMouseButton.Middle)) open = false;
                if (!open) closed = i;
            }
            ImGui.EndTabBar();
        }
        ImGui.PopStyleVar();
        ImGui.PopStyleColor(4);

        _tabSelection[key] = selected;
        return closed;
    }

    // ImGui.NET has no (label, flags) overload; a null p_open means "no close button".
    static unsafe bool BeginTabWithoutClose(string label, ImGuiTabItemFlags flags)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(label + "\0");
        fixed (byte* p = bytes) return ImGuiNative.igBeginTabItem(p, null, flags) != 0;
    }

    public override IDisposable ColoredArea(string id, Vector4 background, float height)
    {
        ImGui.PushStyleColor(ImGuiCol.ChildBg, background);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(10, 3));
        ImGui.BeginChild(id, new Vector2(0, height), ImGuiChildFlags.AlwaysUseWindowPadding, ImGuiWindowFlags.NoScrollbar);
        return _coloredAreaScope;
    }

    readonly IDisposable _coloredAreaScope = new Scope(() =>
    {
        ImGui.EndChild();
        ImGui.PopStyleVar();
        ImGui.PopStyleColor();
    });

    // ---------------------------------------------------------------- viewport overlay

    Vector2 _overlayOrigin, _overlayMax;

    public override void PushOverlayClip(Vector2 min,Vector2 max) =>
        ImGui.GetWindowDrawList().PushClipRect(_overlayOrigin+min,_overlayOrigin+max,true);
    public override void PopOverlayClip() => ImGui.GetWindowDrawList().PopClipRect();

    ImDrawListPtr BeginOverlay()
    {
        var draw = ImGui.GetWindowDrawList();
        draw.PushClipRect(_overlayOrigin, _overlayMax, true);
        return draw;
    }

    static uint Color(Vector4 color) => ImGui.GetColorU32(color);

    public override void OverlayLine(Vector2 from, Vector2 to, Vector4 color, float thickness = 1.5f)
    {
        var draw = BeginOverlay();
        draw.AddLine(_overlayOrigin + from, _overlayOrigin + to, Color(color), thickness);
        draw.PopClipRect();
    }

    public override void OverlayPolyline(ReadOnlySpan<Vector2> points, Vector4 color, bool closed = false, float thickness = 1.5f)
    {
        if (points.Length < 2) return;
        var shifted = new Vector2[points.Length];
        for (var i = 0; i < points.Length; i++) shifted[i] = _overlayOrigin + points[i];
        var draw = BeginOverlay();
        draw.AddPolyline(ref shifted[0], shifted.Length, Color(color), closed ? ImDrawFlags.Closed : ImDrawFlags.None, thickness);
        draw.PopClipRect();
    }

    public override void OverlayTriangle(Vector2 a, Vector2 b, Vector2 c, Vector4 color)
    {
        var draw = BeginOverlay();
        draw.AddTriangleFilled(_overlayOrigin + a, _overlayOrigin + b, _overlayOrigin + c, Color(color));
        draw.PopClipRect();
    }

    public override void OverlayPolygon(ReadOnlySpan<Vector2> points, Vector4 color)
    {
        if (points.Length < 3) return;
        var shifted = new Vector2[points.Length];
        for (var i = 0; i < points.Length; i++) shifted[i] = _overlayOrigin + points[i];
        var draw = BeginOverlay();
        draw.AddConvexPolyFilled(ref shifted[0], shifted.Length, Color(color));
        draw.PopClipRect();
    }

    public override void OverlayQuad(Vector2 a, Vector2 b, Vector2 c, Vector2 d, Vector4 color)
    {
        var draw = BeginOverlay();
        draw.AddQuadFilled(_overlayOrigin + a, _overlayOrigin + b, _overlayOrigin + c, _overlayOrigin + d, Color(color));
        draw.PopClipRect();
    }

    public override void OverlayCircle(Vector2 center, float radius, Vector4 color, bool filled = false, float thickness = 1.5f)
    {
        var draw = BeginOverlay();
        if (filled) draw.AddCircleFilled(_overlayOrigin + center, radius, Color(color));
        else draw.AddCircle(_overlayOrigin + center, radius, Color(color), 0, thickness);
        draw.PopClipRect();
    }

    public override void OverlayText(Vector2 position, string text, Vector4 color, float size)
    {
        var draw = BeginOverlay();
        var font = EditorFonts.Loaded ? EditorFonts.Label(size) : ImGui.GetFont();
        draw.AddText(font, size, _overlayOrigin + position, Color(color), text);
        draw.PopClipRect();
    }

    public override Vector2 MeasureText(string text, float size)
    {
        var font = EditorFonts.Loaded ? EditorFonts.Label(size) : ImGui.GetFont();
        return font.CalcTextSizeA(size, float.MaxValue, 0, text);
    }

    public override void OverlayRect(Vector2 min, Vector2 max, Vector4 color, float rounding = 0, float thickness = 0)
    {
        var draw = BeginOverlay();
        rounding = MathF.Max(0, MathF.Min(rounding, MathF.Min(max.X - min.X, max.Y - min.Y) / 2));
        if (thickness <= 0) draw.AddRectFilled(_overlayOrigin + min, _overlayOrigin + max, Color(color), rounding);
        else draw.AddRect(_overlayOrigin + min, _overlayOrigin + max, Color(color), rounding, ImDrawFlags.None, thickness);
        draw.PopClipRect();
    }

    public override void OverlayImage(RenderTexture texture, Vector2 min, Vector2 max)
    {
        if (texture is not Graphics.IUiTexture { UiId: not 0 and var uiId }) return;
        var draw = BeginOverlay();
        draw.AddImage(uiId, _overlayOrigin + min, _overlayOrigin + max, Vector2.Zero, Vector2.One);
        draw.PopClipRect();
    }

    public override void OverlayTexture(Texture texture, Vector2 min, Vector2 max)
    {
        if (textureOf?.Invoke(texture) is not { } id || id == 0) return;
        var draw = BeginOverlay();
        draw.AddImage(id, _overlayOrigin + min, _overlayOrigin + max);
        draw.PopClipRect();
    }

    public override void OverlayShape(ReadOnlySpan<UIVertex> triangles, Texture? image = null, RenderTexture? rendered = null)
    {
        if (triangles.Length < 3) return;
        nint id = 0;
        if (image is not null) { if (textureOf?.Invoke(image) is not { } found || found == 0) return; id = found; }
        else if (rendered is not null) { if (rendered is not Graphics.IUiTexture { UiId: not 0 and var ui }) return; id = ui; }
        var draw = BeginOverlay();
        var white = ImGui.GetFontTexUvWhitePixel();
        if (id != 0) draw.PushTextureID(id);
        // In runs that a draw list's indices can always count.
        for (var from = 0; from < triangles.Length; from += 30_000)
        {
            var run = triangles.Slice(from, Math.Min(30_000, triangles.Length - from));
            draw.PrimReserve(run.Length, run.Length);
            foreach (ref readonly var v in run)
            {
                draw.PrimWriteIdx((ushort)draw._VtxCurrentIdx);
                draw.PrimWriteVtx(_overlayOrigin + v.Position, id == 0 ? white : v.Uv, Color(v.Color));
            }
        }
        if (id != 0) draw.PopTextureID();
        draw.PopClipRect();
    }

    public override bool DrawsGlyphs => textureOf is not null && TextSetter.Available;

    public override void OverlayGlyphs(ReadOnlySpan<GlyphQuad> glyphs, float density)
    {
        if (glyphs.IsEmpty || textureOf is null) return;
        var draw = BeginOverlay();
        // On whole screen pixels, so letters are drawn exactly as they were made.
        var origin = new Vector2(MathF.Round(_overlayOrigin.X * density), MathF.Round(_overlayOrigin.Y * density));
        Texture? page = null;
        nint id = 0;
        foreach (ref readonly var g in glyphs)
        {
            if (g.Page != page) id = textureOf(page = g.Page);
            if (id != 0) draw.AddImage(id, (origin + g.Min) / density, (origin + g.Max) / density, g.UvMin, g.UvMax, Color(g.Color));
        }
        draw.PopClipRect();
    }

    public override void OverlayText(Vector2 position, string text, Vector4 color)
    {
        var draw = BeginOverlay();
        draw.AddText(_overlayOrigin + position, Color(color), text);
        draw.PopClipRect();
    }

    public override void SameLine() => ImGui.SameLine();

    static readonly IDisposable EndTableScope = new Scope(ImGui.EndTable);
    static readonly IDisposable NoScope = new Scope(() => { });

    public override IDisposable Table(string id, int columns, bool borders = false, bool resizable = false)
    {
        var flags = ImGuiTableFlags.SizingStretchSame | ImGuiTableFlags.PadOuterX;
        if (borders) flags |= ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.BordersInnerH;
        if (resizable) flags |= ImGuiTableFlags.Resizable | ImGuiTableFlags.BordersInnerV;
        return ImGui.BeginTable(id, Math.Clamp(columns, 1, 64), flags) ? EndTableScope : NoScope;
    }

    public override IDisposable Table(string id, IReadOnlyList<float> widths, bool resizable = true)
    {
        var flags = ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.PadOuterX;
        if (resizable) flags |= ImGuiTableFlags.Resizable | ImGuiTableFlags.BordersInnerV;
        if (!ImGui.BeginTable(id, Math.Clamp(widths.Count, 1, 64), flags)) return NoScope;
        for (var i = 0; i < widths.Count; i++) ImGui.TableSetupColumn($"##{i}", ImGuiTableColumnFlags.WidthStretch, MathF.Max(widths[i], 0.01f));
        return EndTableScope;
    }

    public override void NextCell() => ImGui.TableNextColumn();

    public override void SetNextOpen(bool open) => ImGui.SetNextItemOpen(open);

    public override bool IsVisible(float below, float height)
    {
        var at = ImGui.GetCursorScreenPos() + new Vector2(0, below);
        return ImGui.IsRectVisible(at, at + new Vector2(MathF.Max(1, ImGui.GetContentRegionAvail().X), MathF.Max(1, height)));
    }

    public override void Gap(float height)
    {
        // A dummy advances by its height plus the item spacing; take the spacing back off so the gap is exact.
        var spacing = ImGui.GetStyle().ItemSpacing.Y;
        if (height > spacing) ImGui.Dummy(new Vector2(0, height - spacing));
    }

    public override float CursorY => ImGui.GetCursorPosY();

    public override void ScrollAtDragEdge()
    {
        if (!ImGui.IsWindowHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem)) return;
        float y = ImGui.GetMousePos().Y - ImGui.GetWindowPos().Y;
        float speed = Math.Clamp((y - ImGui.GetWindowHeight() + 36) / 36,0,1) - Math.Clamp((36-y)/36,0,1);
        if (speed != 0) ImGui.SetScrollY(Math.Clamp(ImGui.GetScrollY() + speed * 680 * ImGui.GetIO().DeltaTime,0,ImGui.GetScrollMaxY()));
    }

    public override void ScrollTo(float y) => ImGui.SetScrollY(MathF.Max(0, y - ImGui.GetWindowHeight() * 0.4f));

    /// <summary>Dev/test: the first context menu with this id opens by itself (beside its item), so a capture can show it.</summary>
    static readonly string? OpenMenu = Environment.GetEnvironmentVariable("GEEWIZ_OPEN_MENU");
    static bool _menuOpened;

    public override bool ContextMenu(string id, bool background = false)
    {
        if (OpenMenu is not null && !_menuOpened && id == OpenMenu && !background)
        {
            _menuOpened = true;
            ImGui.OpenPopup(id);
        }
        if (background) return ImGui.BeginPopupContextWindow(id, ImGuiPopupFlags.MouseButtonRight | ImGuiPopupFlags.NoOpenOverItems);
        if (OpenMenu is not null && id == OpenMenu && ImGui.IsPopupOpen(id)) ImGui.SetNextWindowPos(ImGui.GetItemRectMin() + new Vector2(120, 24));
        return ImGui.BeginPopupContextItem(id);
    }

    public override bool MenuItem(string label, bool enabled = true, string? shortcut = null) =>
        ImGui.MenuItem(label, shortcut ?? "", false, enabled);

    public override void EndContextMenu() => ImGui.EndPopup();

    public override void OpenPopup(string id) => ImGui.OpenPopup(id);

    public override bool Popup(string id) => ImGui.BeginPopup(id);

    public override void ClosePopup() => ImGui.CloseCurrentPopup();

    public override bool Menu(string label, bool enabled = true) => ImGui.BeginMenu(label, enabled);

    public override void EndMenu() => ImGui.EndMenu();

    public override void FocusNext() => ImGui.SetKeyboardFocusHere();

    long _flownAt = long.MinValue / 2;

    /// <summary>The pointer was over a view that can be flown through in the last few frames (its movement letters are not shortcuts then).</summary>
    public bool OverFlyingView => Environment.TickCount64 - _flownAt < 250;

    public override Vector3 FlyKeys(bool overView, out bool fast)
    {
        var io = ImGui.GetIO();
        fast = io.KeyShift;
        if (!overView || io.WantTextInput) return default;
        _flownAt = Environment.TickCount64;
        if (io.KeyCtrl || io.KeySuper || io.KeyAlt) return default;
        float Held(ImGuiKey key) => ImGui.IsKeyDown(key) ? 1 : 0;
        return new Vector3(Held(ImGuiKey.D) - Held(ImGuiKey.A), Held(ImGuiKey.E) - Held(ImGuiKey.Q), Held(ImGuiKey.W) - Held(ImGuiKey.S));
    }

    public override bool KeyPressed(string key)
    {
        var name = key switch { "Enter" => "Enter", "Escape" => "Escape", "Delete" => "Delete", "Backspace" => "Backspace", _ => key };
        if (!Enum.TryParse<ImGuiKey>(name, out var imguiKey)) return false;
        var typing = ImGui.GetIO().WantTextInput;
        if (typing && imguiKey is not (ImGuiKey.Enter or ImGuiKey.Escape)) return false;
        return ImGui.IsKeyPressed(imguiKey, false) || (imguiKey == ImGuiKey.Enter && ImGui.IsKeyPressed(ImGuiKey.KeypadEnter, false));
    }
    public override bool KeyHeld(string key) => Enum.TryParse<ImGuiKey>(key, out var imguiKey) && !ImGui.GetIO().WantTextInput && ImGui.IsKeyDown(imguiKey);

    public override bool KeyRepeated(string key)
    {
        if (!Enum.TryParse<ImGuiKey>(key, out var imguiKey) || ImGui.GetIO().WantTextInput) return false;
        return ImGui.IsKeyPressed(imguiKey, true);
    }

    public override void NextItemWidth(float width)
    {
        ImGui.SetNextItemWidth(width);
        _pendingWidth = width; // a left-side label is an item too, so the width is re-applied after it
    }

    // ---------------------------------------------------------------- labels on the left

    readonly Stack<float?> _valueColumns = new();
    float? _valueColumnX;   // screen x where fields start, while LabelsOnLeft is active
    float? _pendingWidth;

    public override IDisposable LabelsOnLeft(float labelFraction = 0.4f)
    {
        _valueColumns.Push(_valueColumnX);
        var start = ImGui.GetCursorScreenPos().X;
        var labelWidth = Math.Clamp(ImGui.GetContentRegionAvail().X * labelFraction, 70f, 240f);
        _valueColumnX = start + labelWidth;
        return new Scope(() => _valueColumnX = _valueColumns.Pop());
    }

    /// <summary>
    /// In LabelsOnLeft mode, draws the visible part of <paramref name="label"/> on the left, moves to the
    /// field column and returns an id-only label for the widget. Otherwise returns the label unchanged.
    /// </summary>
    string Left(string label)
    {
        var width = _pendingWidth;
        _pendingWidth = null;
        if (_valueColumnX is not { } column) return label;
        var hash = label.IndexOf("##", StringComparison.Ordinal);
        var text = hash < 0 ? label : label[..hash];
        if (text.Length == 0) return label; // already hidden (e.g. table cells): nothing to move

        var startX = ImGui.GetCursorScreenPos().X;
        var spacing = ImGui.GetStyle().ItemInnerSpacing.X;
        var valueX = MathF.Max(column, startX + 40); // deep indentation still leaves a little room for the label
        var shown = Shorten(text, valueX - startX - spacing);
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(shown);
        if (shown != text && ImGui.IsItemHovered()) ImGui.SetTooltip(text);
        ImGui.SameLine();
        ImGui.SetCursorScreenPos(new Vector2(valueX, ImGui.GetCursorScreenPos().Y));
        ImGui.SetNextItemWidth(width is { } w && w != 0 ? w : -1); // negative: that much room left on the right
        return FieldId(label);
    }

    /// <summary>
    /// The label a field is drawn with once its name stands on the left: nothing to see, but the whole label still tells it apart. "Show Cracks##thing" and "Pull Apart##thing" are two
    /// fields, as they are where labels aren't moved.
    /// </summary>
    internal static string FieldId(string label) => "##" + label;

    static string Shorten(string text, float room)
    {
        if (ImGui.CalcTextSize(text).X <= room) return text;
        for (var length = text.Length - 1; length > 0; length--)
        {
            var candidate = text[..length].TrimEnd() + "…";
            if (ImGui.CalcTextSize(candidate).X <= room) return candidate;
        }
        return "…";
    }
    public override void Separator() => ImGui.Separator();
    public override void Space() => ImGui.Spacing();

    /// <summary>Dev/test: sections named in GEEWIZ_COLLAPSE (comma separated) start closed, so a capture can reach what's below them.</summary>
    static readonly HashSet<string> CollapsedByDefault =
        [.. (Environment.GetEnvironmentVariable("GEEWIZ_COLLAPSE") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];

    /// <summary>Dev/test: sections named in GEEWIZ_EXPAND start open.</summary>
    static readonly HashSet<string> ExpandedByDefault =
        [.. (Environment.GetEnvironmentVariable("GEEWIZ_EXPAND") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];

    /// <summary>Dev/test: the section named in GEEWIZ_SCROLL_TO is scrolled to the top of its window once, so a capture can show what's far down.</summary>
    static readonly string? ScrollToSection = Environment.GetEnvironmentVariable("GEEWIZ_SCROLL_TO");
    static bool _scrolled;

    public override bool Section(string label, bool defaultOpen = true)
    {
        if (CollapsedByDefault.Contains(label)) defaultOpen = false;
        else if (ExpandedByDefault.Contains(label)) defaultOpen = true;
        if (ScrollToSection == label && !_scrolled && ImGui.GetFrameCount() > 20)
        {
            ImGui.SetScrollHereY(0);
            _scrolled = true;
        }
        EditorFonts.PushSemiBold();
        var open = ImGui.CollapsingHeader(label, defaultOpen ? ImGuiTreeNodeFlags.DefaultOpen : ImGuiTreeNodeFlags.None);
        EditorFonts.PopSemiBold();
        return open;
    }

    public override bool Section(string label, out bool closed, bool defaultOpen = true, Action? onHeader = null)
    {
        var visible = true;
        EditorFonts.PushSemiBold();
        var open = ImGui.CollapsingHeader(label, ref visible, defaultOpen ? ImGuiTreeNodeFlags.DefaultOpen : ImGuiTreeNodeFlags.None);
        EditorFonts.PopSemiBold();
        onHeader?.Invoke();
        closed = !visible;
        return open && visible;
    }

    public override bool Section(string label, ref bool enabled, out bool closed, bool defaultOpen = true, Action? onHeader = null)
    {
        // Room for the checkbox between the arrow and the title: the header's title is padded with spaces.
        var box = ImGui.GetFrameHeight();
        var spaces = (int)MathF.Ceiling((box + ImGui.GetStyle().ItemInnerSpacing.X) / MathF.Max(1, ImGui.CalcTextSize(" ").X));
        var hash = label.IndexOf("##", StringComparison.Ordinal);
        var title = hash < 0 ? label : label[..hash];
        var id = hash < 0 ? label : label[(hash + 2)..].TrimStart('#'); // the id stays put when the title changes

        var visible = true;
        var flags = ImGuiTreeNodeFlags.AllowOverlap | (defaultOpen ? ImGuiTreeNodeFlags.DefaultOpen : ImGuiTreeNodeFlags.None);
        if (!enabled) ImGui.PushStyleColor(ImGuiCol.Text, ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled]);
        EditorFonts.PushSemiBold();
        var open = ImGui.CollapsingHeader($"{new string(' ', spaces)}{title}###{id}", ref visible, flags);
        EditorFonts.PopSemiBold();
        if (!enabled) ImGui.PopStyleColor();
        closed = !visible;
        onHeader?.Invoke(); // before the checkbox, so it's about the header

        // The checkbox sits on the header, after the arrow; it takes the click instead of the header.
        var min = ImGui.GetItemRectMin();
        var next = ImGui.GetCursorScreenPos();
        ImGui.SetCursorScreenPos(new Vector2(min.X + ImGui.GetTreeNodeToLabelSpacing() - ImGui.GetStyle().FramePadding.X * 0.5f, min.Y));
        ImGui.PushID(id);
        ImGui.Checkbox("##enabled", ref enabled);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(enabled ? "On: click to turn off without removing" : "Off: click to turn on");
        ImGui.PopID();
        ImGui.SetCursorScreenPos(next);
        return open && visible;
    }

    public override unsafe void DragSource(string kind, string payload, string preview)
    {
        if (!ImGui.BeginDragDropSource(ImGuiDragDropFlags.None)) return;
        var bytes = System.Text.Encoding.UTF8.GetBytes(payload);
        fixed (byte* data = bytes) ImGui.SetDragDropPayload(kind, (IntPtr)data, (uint)bytes.Length);
        ImGui.TextUnformatted(preview);
        ImGui.EndDragDropSource();
    }

    public override unsafe string? DropTarget(string kind)
    {
        if (!ImGui.BeginDragDropTarget()) return null;
        string? result = null;
        var payload = ImGui.AcceptDragDropPayload(kind);
        if (payload.NativePtr != null && payload.Data != IntPtr.Zero)
            result = System.Text.Encoding.UTF8.GetString((byte*)payload.Data, payload.DataSize);
        ImGui.EndDragDropTarget();
        return result;
    }

    public override unsafe string? DropTarget(string kind, out DropPlacement placement)
    {
        placement = DropPlacement.Inside;
        if (!ImGui.BeginDragDropTarget()) return null;
        string? result = null;
        var payload = ImGui.AcceptDragDropPayload(kind, ImGuiDragDropFlags.AcceptBeforeDelivery | ImGuiDragDropFlags.AcceptNoDrawDefaultRect);
        if (payload.NativePtr != null)
        {
            var min = ImGui.GetItemRectMin();
            var max = ImGui.GetItemRectMax();
            var y = (ImGui.GetMousePos().Y - min.Y) / MathF.Max(1, max.Y - min.Y);
            placement = y < 0.25f ? DropPlacement.Before : y > 0.75f ? DropPlacement.After : DropPlacement.Inside;
            var draw = ImGui.GetWindowDrawList();
            var color = ImGui.GetColorU32(ImGuiCol.DragDropTarget);
            if (placement == DropPlacement.Inside) draw.AddRect(min, max, color, 3, ImDrawFlags.None, 2);
            else
            {
                var lineY = placement == DropPlacement.Before ? min.Y : max.Y;
                draw.AddLine(new Vector2(min.X, lineY), new Vector2(max.X, lineY), color, 2.5f);
            }
            if (payload.IsDelivery() && payload.Data != IntPtr.Zero)
                result = System.Text.Encoding.UTF8.GetString((byte*)payload.Data, payload.DataSize);
        }
        ImGui.EndDragDropTarget();
        return result;
    }

    public override unsafe string? DragPayload(string kind)
    {
        var payload = ImGui.GetDragDropPayload();
        if (payload.NativePtr == null || !payload.IsDataType(kind) || payload.Data == IntPtr.Zero) return null;
        return System.Text.Encoding.UTF8.GetString((byte*)payload.Data, payload.DataSize);
    }

    public override bool TreeNode(string label, bool defaultOpen = false, bool selected = false, bool leaf = false, TextTone tone = TextTone.Normal)
    {
        // AllowOverlap: a RowToggle can sit on top of the row and still be clicked.
        var flags = ImGuiTreeNodeFlags.OpenOnArrow | ImGuiTreeNodeFlags.OpenOnDoubleClick | ImGuiTreeNodeFlags.SpanAvailWidth | ImGuiTreeNodeFlags.AllowOverlap;
        if (defaultOpen) flags |= ImGuiTreeNodeFlags.DefaultOpen;
        if (selected) flags |= ImGuiTreeNodeFlags.Selected;
        if (leaf) flags |= ImGuiTreeNodeFlags.Leaf;
        var pushed = PushTone(tone);
        var open = ImGui.TreeNodeEx(label, flags);
        if (pushed) ImGui.PopStyleColor();
        return open;
    }

    public override void RowTint(Vector4 color, float strength, float height = 0)
    {
        var gap = ImGui.GetStyle().ItemSpacing.Y;
        if (height <= 0) height = ImGui.GetTextLineHeight() + gap;
        var left = ImGui.GetWindowPos().X;
        var top = ImGui.GetCursorScreenPos().Y - gap / 2;
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(new Vector2(left, top), new Vector2(left + ImGui.GetWindowWidth(), top + height), ImGui.GetColorU32(color with { W = strength * 0.6f }));
        draw.AddRectFilled(new Vector2(left, top), new Vector2(left + 3, top + height), ImGui.GetColorU32(color with { W = MathF.Min(1, 0.35f + strength) }));
    }

    public override void RowGuides(int depth, float height = 0)
    {
        var gap = ImGui.GetStyle().ItemSpacing.Y;
        if (height <= 0) height = ImGui.GetTextLineHeight() + gap;
        var at = ImGui.GetCursorScreenPos();
        var draw = ImGui.GetWindowDrawList();
        var (step, colour) = (ImGui.GetStyle().IndentSpacing, ImGui.GetColorU32(new Vector4(1, 1, 1, 0.09f)));
        for (var i = 1; i <= depth; i++)
        {
            var x = MathF.Floor(at.X - i * step + ImGui.GetFontSize() * 0.5f + 2) + 0.5f;
            draw.AddLine(new Vector2(x, at.Y - gap / 2), new Vector2(x, at.Y - gap / 2 + height), colour);
        }
    }

    public override RowMark? RowMarks(string label, IReadOnlyList<RowMark> marks)
    {
        if (marks.Count == 0) return null;
        var (min, max) = (ImGui.GetItemRectMin(), ImGui.GetItemRectMax());
        var side = MathF.Floor(ImGui.GetFontSize() * 0.95f);
        var x = ImGui.GetWindowPos().X + ImGui.GetWindowContentRegionMax().X - ImGui.GetFrameHeight() - side * 0.5f;
        var clear = min.X + ImGui.GetFontSize() + 12 + ImGui.CalcTextSize(label).X;
        var draw = ImGui.GetWindowDrawList();
        var y = MathF.Floor((min.Y + max.Y) / 2);
        var (mouse, rowHovered) = (ImGui.GetIO().MousePos, ImGui.IsItemHovered());
        RowMark? on = null;
        foreach (var mark in marks)
        {
            if (x - side / 2 < clear) break;
            var over = rowHovered && MathF.Abs(mouse.X - x) <= side * 0.55f;
            if (over) on = mark;
            RowMarkPainter.Draw(draw, mark, new Vector2(x, y), side / 14f, over ? 1 : 0.62f);
            x -= side + 4;
        }
        return on;
    }

    public override void ShareBar(string label, float part, string detail)
    {
        var size = new Vector2(ImGui.GetContentRegionAvail().X, ImGui.GetFrameHeight());
        var at = ImGui.GetCursorScreenPos();
        ImGui.Dummy(size);
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(at, at + size, ImGui.GetColorU32(ImGuiCol.FrameBg, 0.45f), 3);
        if (part > 0) draw.AddRectFilled(at, at + size with { X = MathF.Max(3, size.X * Math.Clamp(part, 0, 1)) }, ImGui.GetColorU32(new Vector4(0.2f, 0.45f, 0.78f, 0.85f)), 3);
        var textY = at.Y + (size.Y - ImGui.GetTextLineHeight()) / 2;
        draw.AddText(new Vector2(at.X + 8, textY), ImGui.GetColorU32(ImGuiCol.Text), label.Split("##")[0]);
        draw.AddText(new Vector2(at.X + size.X - 8 - ImGui.CalcTextSize(detail).X, textY), ImGui.GetColorU32(ImGuiCol.Text), detail);
    }

    public override int Swatches(string id, IReadOnlyList<(string Name, Vector4 Color)> swatches, int selected)
    {
        var side = ImGui.GetTextLineHeight() + 2;
        var clicked = -1;
        var draw = ImGui.GetWindowDrawList();
        ImGui.PushID(id);
        for (var i = 0; i < swatches.Count; i++)
        {
            if (i > 0) ImGui.SameLine(0, 5);
            ImGui.PushID(i);
            if (ImGui.InvisibleButton("##swatch", new Vector2(side, side))) clicked = i;
            ImGui.PopID();
            var (min, max) = (ImGui.GetItemRectMin(), ImGui.GetItemRectMax());
            var hovered = ImGui.IsItemHovered();
            var (name, color) = swatches[i];
            if (color.W > 0) draw.AddRectFilled(min, max, ImGui.GetColorU32(color), 4);
            else
            {
                var line = ImGui.GetColorU32(ImGuiCol.TextDisabled);
                draw.AddRect(min, max, line, 4);
                draw.AddLine(min + new Vector2(4, side - 4), min + new Vector2(side - 4, 4), line, 1.5f);
            }
            if (i == selected || hovered) draw.AddRect(min - Vector2.One, max + Vector2.One, ImGui.GetColorU32(new Vector4(1, 1, 1, i == selected ? 1 : 0.55f)), 5, ImDrawFlags.None, i == selected ? 2 : 1);
            if (hovered) ImGui.SetTooltip(name);
        }
        ImGui.PopID();
        return clicked;
    }

    static readonly IDisposable EndBold = new Scope(EditorFonts.PopSemiBold);

    public override IDisposable Bold()
    {
        EditorFonts.PushSemiBold();
        return EndBold;
    }

    public override void TreePop() => ImGui.TreePop();

    public override IDisposable Indent()
    {
        ImGui.Indent();
        return _indentScope;
    }

    public override IDisposable Id(string id)
    {
        ImGui.PushID(id);
        return _idScope;
    }

    public override IDisposable Id(int id)
    {
        ImGui.PushID(id);
        return _idScope;
    }

    public override IDisposable Disabled(bool disabled = true)
    {
        ImGui.BeginDisabled(disabled);
        return _disabledScope;
    }

    public override IDisposable SideNav(string id, ref int selected, IReadOnlyList<NavItem> items, bool samePage = false)
    {
        var style = ImGui.GetStyle();
        var widest = 0f;
        const float ring = 26;     // what a step's number takes up before its name
        foreach (var item in items) widest = MathF.Max(widest, ImGui.CalcTextSize(item.Label).X + (item.Step > 0 ? ring : 0));
        var room = ImGui.GetContentRegionAvail();
        const float inset = 12;
        var width = MathF.Floor(MathF.Min(widest + inset * 2 + style.ScrollbarSize, MathF.Min(room.X * 0.45f, 240)));

        ImGui.PushID(id);
        ImGui.PushStyleColor(ImGuiCol.ChildBg, new Vector4(0, 0, 0, 0.18f));
        ImGui.BeginChild("##nav", new Vector2(width, 0));
        string? group = null;
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (item.Group is not null && item.Group != group)
            {
                ImGui.Dummy(new Vector2(0, i == 0 ? 2 : 8));
                ImGui.SetCursorPosX(inset);
                ImGui.PushStyleColor(ImGuiCol.Text, ImGui.GetColorU32(ImGuiCol.TextDisabled));
                ImGui.TextUnformatted(item.Group);
                ImGui.PopStyleColor();
            }
            group = item.Group;

            var at = ImGui.GetCursorScreenPos();
            var size = new Vector2(ImGui.GetContentRegionAvail().X, ImGui.GetFrameHeight() + 4);
            if (ImGui.Selectable($"##page{i}", i == selected, ImGuiSelectableFlags.None, size)) selected = i;
            if (i != selected && item.Tooltip is { } tip && ImGui.IsItemHovered(ImGuiHoveredFlags.DelayNormal)) ImGui.SetTooltip(tip);
            var draw = ImGui.GetWindowDrawList();
            if (i == selected) draw.AddRectFilled(at, at + new Vector2(3, size.Y), ImGui.GetColorU32(ImGuiCol.CheckMark));
            var pushed = PushTone(i == selected && item.Tone == TextTone.Muted ? TextTone.Normal : item.Tone);
            draw.AddText(at + new Vector2(inset + (item.Step > 0 ? ring : 0), (size.Y - ImGui.GetTextLineHeight()) / 2), ImGui.GetColorU32(ImGuiCol.Text), item.Label);
            if (item.Step > 0)
            {
                var centre = at + new Vector2(inset + 7, size.Y / 2);
                if (item.Done)
                {
                    draw.AddCircleFilled(centre, 9, ImGui.GetColorU32(new Vector4(0.25f, 0.58f, 0.36f, 1)));
                    var white = ImGui.GetColorU32(new Vector4(1, 1, 1, 0.95f));
                    draw.AddLine(centre + new Vector2(-4, 0), centre + new Vector2(-1, 3.5f), white, 1.8f);
                    draw.AddLine(centre + new Vector2(-1, 3.5f), centre + new Vector2(4.5f, -3.5f), white, 1.8f);
                }
                else
                {
                    var colour = ImGui.GetColorU32(ImGuiCol.TextDisabled);
                    var number = item.Step.ToString();
                    draw.AddCircle(centre, 9, colour, 0, 1.3f);
                    draw.AddText(centre - ImGui.CalcTextSize(number) / 2, colour, number);
                }
            }
            if (pushed) ImGui.PopStyleColor();
        }
        ImGui.EndChild();
        ImGui.PopStyleColor();
        ImGui.SameLine();
        ImGui.BeginChild(samePage ? "##page" : $"##page-{selected}", Vector2.Zero);     // one each, so every page keeps its own scroll position
        return _navScope;
    }

    readonly IDisposable _navScope = new Scope(() => { ImGui.EndChild(); ImGui.PopID(); });

    public override IDisposable ScrollArea(string id, float height = 0, bool stickToBottom = false)
    {
        ImGui.BeginChild(id, new Vector2(0, height)); // EndChild is required whatever BeginChild returns
        return stickToBottom ? _stickyChildScope : _childScope;
    }

    public override IDisposable Floating(string id, Vector2 min, Vector2 max)
    {
        var after = ImGui.GetCursorScreenPos();
        ImGui.SetCursorScreenPos(_overlayOrigin + min);
        ImGui.PushStyleColor(ImGuiCol.ChildBg, new Vector4(.09f, .10f, .12f, .94f));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(12, 10));
        ImGui.BeginChild(id, Vector2.Max(max - min, Vector2.One), ImGuiChildFlags.AlwaysUseWindowPadding);
        return new Scope(() =>
        {
            ImGui.EndChild();
            ImGui.PopStyleVar();
            ImGui.PopStyleColor();
            ImGui.SetCursorScreenPos(after - new Vector2(0, ImGui.GetStyle().ItemSpacing.Y));   // no further than the picture reached: the panel stays as tall as it was
        });
    }

    public override float AvailableWidth => ImGui.GetContentRegionAvail().X;
    public override Vector2 AvailableSize => ImGui.GetContentRegionAvail();

    // ---------------------------------------------------------------- last widget

    public override bool ItemHovered => ImGui.IsItemHovered();

    public override KeyModifiers Modifiers
    {
        get
        {
            var io = ImGui.GetIO();
            var modifiers = KeyModifiers.None;
            if (_mac ? io.KeySuper : io.KeyCtrl) modifiers |= KeyModifiers.Primary;
            if (io.KeyShift) modifiers |= KeyModifiers.Shift;
            if (io.KeyAlt) modifiers |= KeyModifiers.Alt;
            // ImGui can lag behind (or miss) a modifier held while the mouse goes down: ask the keyboard too.
            return modifiers | (deviceModifiers?.Invoke() ?? KeyModifiers.None);
        }
    }
    // On release, over the item the press started on, without a drag in between: dragging something out of a list
    // (into the Inspector, say) leaves the selection alone.
    public override bool ItemClicked
    {
        get
        {
            if (!ImGui.IsMouseReleased(ImGuiMouseButton.Left) || !ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem)) return false;
            if (ImGui.IsItemToggledOpen()) return false;
            var io = ImGui.GetIO();
            var pressedAt = io.MouseClickedPos[0];
            var (min, max) = (ImGui.GetItemRectMin(), ImGui.GetItemRectMax());
            if (pressedAt.X < min.X || pressedAt.Y < min.Y || pressedAt.X > max.X || pressedAt.Y > max.Y) return false;
            return (io.MousePos - pressedAt).Length() < io.MouseDragThreshold;
        }
    }

    public override bool RowButton(string id, RowIcon icon, int slot = 0)
    {
        var side = ImGui.GetFrameHeight() - 2;
        var x = ImGui.GetWindowContentRegionMax().X - (slot + 1) * (side + 2);
        ImGui.SameLine(MathF.Max(x, ImGui.GetCursorPosX()));
        ImGui.PushID(id);
        var clicked = ImGui.InvisibleButton("##rowbutton", new Vector2(side, side));
        var hovered = ImGui.IsItemHovered();
        ImGui.PopID();

        var min = ImGui.GetItemRectMin();
        var draw = ImGui.GetWindowDrawList();
        var centre = min + new Vector2(side, side) / 2;
        if (hovered) draw.AddRectFilled(min, min + new Vector2(side, side), ImGui.GetColorU32(ImGuiCol.ButtonHovered), 3);
        var colour = ImGui.GetColorU32(icon == RowIcon.Remove && hovered ? new Vector4(1f, 0.45f, 0.4f, 1) : hovered ? new Vector4(1, 1, 1, 1) : new Vector4(0.72f, 0.75f, 0.82f, 1));
        var r = side * 0.24f;
        switch (icon)
        {
            case RowIcon.Add:
                draw.AddLine(centre - new Vector2(r, 0), centre + new Vector2(r, 0), colour, 1.6f);
                draw.AddLine(centre - new Vector2(0, r), centre + new Vector2(0, r), colour, 1.6f);
                break;
            case RowIcon.Remove:
                draw.AddLine(centre - new Vector2(r, r), centre + new Vector2(r, r), colour, 1.6f);
                draw.AddLine(centre - new Vector2(r, -r), centre + new Vector2(r, -r), colour, 1.6f);
                break;
            case RowIcon.Up:
                draw.AddLine(centre + new Vector2(-r, r * 0.5f), centre + new Vector2(0, -r * 0.5f), colour, 1.6f);
                draw.AddLine(centre + new Vector2(0, -r * 0.5f), centre + new Vector2(r, r * 0.5f), colour, 1.6f);
                break;
            case RowIcon.Down:
                draw.AddLine(centre + new Vector2(-r, -r * 0.5f), centre + new Vector2(0, r * 0.5f), colour, 1.6f);
                draw.AddLine(centre + new Vector2(0, r * 0.5f), centre + new Vector2(r, -r * 0.5f), colour, 1.6f);
                break;
            case RowIcon.Duplicate:
                draw.AddRect(centre + new Vector2(-r, -r * 0.4f), centre + new Vector2(r * 0.5f, r), colour, 1, ImDrawFlags.None, 1.3f);
                draw.AddRect(centre + new Vector2(-r * 0.5f, -r), centre + new Vector2(r, r * 0.5f), colour, 1, ImDrawFlags.None, 1.3f);
                break;
        }
        return clicked;
    }

    public override bool RowToggle(string id, ref bool value)
    {
        var size = ImGui.GetFrameHeight();
        ImGui.SameLine(MathF.Max(ImGui.GetWindowContentRegionMax().X - size * 0.85f, ImGui.GetCursorPosX()));
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(1, 1));
        var changed = ImGui.Checkbox(id, ref value);
        ImGui.PopStyleVar();
        return changed;
    }
    public override bool ItemDoubleClicked => ImGui.IsItemHovered() && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left);
    public override bool ItemActivated => ImGui.IsItemActivated();
    // A row of drag fields (X, Y, Z) counts as one item: an edit finished on any of them is reported after the row.
    uint _rowLastId;
    bool _rowDeactivatedAfterEdit;

    /// <summary>Custom-drawn widgets (segments, range handles) that changed their value: they can't tell ImGui, so say it here when they let go.</summary>
    readonly HashSet<uint> _editedItems = [];

    // Composite widgets (curve, gradient) are several items and popups; they report one gesture: edits start it, and it
    // ends on the first frame after, once nothing is held and no menu or picker is open.
    readonly HashSet<uint> _compositeEdits = [];
    uint _compositeId;
    bool _compositeEnded;

    /// <summary>Call right after a composite widget's last item (the one the caller sees as "previous item").</summary>
    void FinishComposite(bool changed)
    {
        var id = ImGui.GetItemID();
        _compositeId = id;
        _compositeEnded = false;
        if (changed) _compositeEdits.Add(id);
        else if (_compositeEdits.Contains(id) && !ImGui.IsAnyItemActive() && !ImGui.IsPopupOpen("", ImGuiPopupFlags.AnyPopupId | ImGuiPopupFlags.AnyPopupLevel))
        {
            _compositeEdits.Remove(id);
            _compositeEnded = true;
        }
    }

    public override bool ItemDeactivatedAfterEdit =>
        ImGui.GetItemID() == _compositeId ? _compositeEnded
        : ImGui.GetItemID() == _rowLastId ? _rowDeactivatedAfterEdit
        : ImGui.IsItemDeactivatedAfterEdit() || ImGui.IsItemDeactivated() && _editedItems.Remove(ImGui.GetItemID());

    public override void Tooltip(string text)
    {
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(text.Replace("%", "%%"));
    }

    sealed class Scope(Action onDispose) : IDisposable
    {
        public void Dispose() => onDispose();
    }
}
