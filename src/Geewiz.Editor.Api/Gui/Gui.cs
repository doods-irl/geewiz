using System.Numerics;
using Geewiz.Editor.Text;

namespace Geewiz.Editor;

public enum TextTone { Normal, Muted, Success, Warning, Error, Accent }

/// <summary>Where on a row something was dropped (see <see cref="Gui.DropTarget(string, out DropPlacement)"/>).</summary>
public enum DropPlacement { Before, Inside, After }

/// <summary>The drawing on a <see cref="Gui.Tile"/>.</summary>
public enum IconShape { Folder, Page, Sphere, Cube }

/// <summary>A tile's picture: a shape in a colour, with an optional short badge (e.g. "C#") on pages.</summary>
public readonly record struct Icon(IconShape Shape, Vector4 Color, string? Badge = null);

/// <summary>One tab in <see cref="Gui.Tabs"/>.</summary>
/// <param name="Unsaved">Shows the "unsaved" dot instead of the close button until hovered, like VS Code.</param>
public readonly record struct Tab(string Label, bool Unsaved = false, string? Tooltip = null);

/// <summary>One page in a <see cref="Gui.SideNav"/>. The first item of a <paramref name="Group"/> has the group's name above it.</summary>
/// <param name="Tone">Muted for a page about something the scene hasn't got; Warning for one that needs looking at.</param>
/// <param name="Step">For pages done in order: the number in the ring before the name (0: none).</param>
/// <param name="Done">Its ring is filled and ticked.</param>
public readonly record struct NavItem(string Label, string? Group = null, TextTone Tone = TextTone.Normal, string? Tooltip = null, int Step = 0, bool Done = false);

/// <summary>One choice in a slot's picker: <see cref="Value"/> is what gets assigned, <see cref="Label"/> what is listed, <see cref="Detail"/> a muted second text (a folder, a path).</summary>
public sealed record PickerItem(string Value, string Label, string? Detail = null, Icon? Icon = null, string? Group = null);

/// <summary>One item in a grouped dropdown: its group opens as a flyout containing the labelled item.</summary>
public sealed record FlyoutItem(string Group, string Label);

/// <summary>
/// What a slot accepts when something is dragged onto it: payloads of <see cref="Kind"/> that <see cref="Accepts"/> says yes to. <see cref="WhyNot"/>, if given,
/// says why another is refused ("Crate has no Light."), which the slot shows while it is held there.
/// </summary>
public readonly record struct SlotDrop(string Kind, Func<string, bool> Accepts, Func<string, string?>? WhyNot = null);

/// <summary>How a <see cref="Gui.Slot"/> looks and what it can be given.</summary>
public sealed class SlotOptions
{
    /// <summary>Shown while the slot is empty.</summary>
    public string Empty { get; init; } = "None";

    /// <summary>Tooltip for the filled slot (usually the full path).</summary>
    public string? Hint { get; init; }

    /// <summary>A small picture of the kind of thing it holds, when there's no <see cref="Thumbnail"/>.</summary>
    public Icon? Icon { get; init; }

    /// <summary>The image itself, shown large in the slot (a texture); the slot grows to fit it.</summary>
    public Texture? Thumbnail { get; init; }

    /// <summary>A muted line under the name (size, length, a problem).</summary>
    public string? Detail { get; init; }

    public TextTone DetailTone { get; init; } = TextTone.Muted;

    /// <summary>What can be dropped on it.</summary>
    public IReadOnlyList<SlotDrop> Drops { get; init; } = [];

    /// <summary>The choices a click offers, in a searchable list. Called when the list opens (not every frame). Null: clicking does nothing.</summary>
    public Func<IReadOnlyList<PickerItem>>? Items { get; init; }

    /// <summary>What a drop onto it reads, while something acceptable is being dragged (e.g. "Drop an image here").</summary>
    public string? DropHint { get; init; }

    /// <summary>The right-click menu entry that reveals it ("Show in Project" for files, "Select in Hierarchy" for objects).</summary>
    public string RevealLabel { get; init; } = "Show in Project";

    /// <summary>Whether it can be emptied (a × and a "None" choice).</summary>
    public bool CanClear { get; init; } = true;
}

/// <summary>
/// What happened to a slot this frame: <see cref="Chosen"/> is the new value (a dropped item's payload, or a picked item's value),
/// <see cref="Cleared"/> is true after × or None, and <see cref="Reveal"/> after a double-click or "Show in Project".
/// </summary>
public readonly record struct SlotResult(string? Chosen = null, bool Cleared = false, bool Reveal = false)
{
    public bool Changed => Chosen is not null || Cleared;
}

/// <summary>The pictures a <see cref="Gui.RowButton"/> can show.</summary>
public enum RowIcon { Add, Remove, Up, Down, Duplicate }

/// <summary>Small pictures at the end of a row that say what it is, those that matter most first (see <see cref="Gui.RowMarks"/>).</summary>
public enum RowMark { Missing, Camera, Light, Script, Sound, Effect, Look, Motion, Land, Water, Plant, Interface, Body, Zone }

/// <summary>
/// Immediate-mode drawing for panels. Call widgets every frame from <see cref="EditorPanel.OnGui"/>;
/// inputs take the value by <c>ref</c> and return true on the frame it changed.
/// </summary>
/// <remarks>
/// Labels double as widget ids, so two widgets with the same label in one panel need an
/// <see cref="Id(string)"/> scope, or a "##suffix" ("Name##first") that is hidden from the label.
/// </remarks>
public abstract class Gui
{
    // ---------------------------------------------------------------- text

    public abstract void Text(string text, TextTone tone = TextTone.Normal);

    /// <summary>Text lined up with the fields beside it (a label in front of a field on the same line).</summary>
    public abstract void FieldLabel(string text);

    /// <summary>Text that wraps to the panel width.</summary>
    public abstract void Paragraph(string text, TextTone tone = TextTone.Normal);

    public abstract void Heading(string text);

    public abstract void Bullet(string text);

    /// <summary>A read-only "label: value" row, aligned like the input fields.</summary>
    public abstract void LabeledValue(string label, string value);

    // ---------------------------------------------------------------- inputs

    public abstract bool Button(string label);

    public abstract bool Toggle(string label, ref bool value);

    /// <summary>One option of a group; returns true when clicked. Draw <paramref name="active"/> for the current choice.</summary>
    public abstract bool RadioButton(string label, bool active);

    public abstract bool TextField(string label, ref string value, int maxLength = 256);

    /// <summary>A text field showing <paramref name="hint"/> in grey while empty (search boxes, filters).</summary>
    public abstract bool SearchField(string id, ref string value, string hint, int maxLength = 256);

    /// <summary>Multi-line text; <paramref name="height"/> 0 picks a few lines.</summary>
    public abstract bool TextArea(string label, ref string value, float height = 0, int maxLength = 8192);

    /// <summary>
    /// Text you can't change but can select with the mouse and copy (Cmd/Ctrl+C): error details, paths, logs.
    /// <paramref name="height"/> 0 fills the space left. Long lines scroll sideways.
    /// </summary>
    public abstract void SelectableText(string id, string text, float height = 0);

    /// <summary>Puts text on the system clipboard.</summary>
    public abstract void SetClipboard(string text);

    /// <summary>Drag horizontally to change, or double-click to type.</summary>
    public abstract bool IntField(string label, ref int value);

    /// <summary>Drag horizontally to change, or double-click to type.</summary>
    public abstract bool FloatField(string label, ref float value, float dragSpeed = 0.1f);

    public abstract bool Slider(string label, ref float value, float min, float max);

    public abstract bool Slider(string label, ref int value, int min, int max);

    public abstract bool Vector2Field(string label, ref Vector2 value, float dragSpeed = 0.1f);

    public abstract bool Vector3Field(string label, ref Vector3 value, float dragSpeed = 0.1f);

    /// <summary>Two whole numbers side by side, X and Y: drag to change, or double-click to type.</summary>
    public virtual bool Vector2IntField(string label, ref Vector2Int value)
    {
        Vector2 v = value;
        if (!Vector2Field(label, ref v, 0.25f) || Vector2Int.Round(v) == value) return false;
        value = Vector2Int.Round(v);
        return true;
    }

    /// <summary>Three whole numbers side by side, X, Y and Z: drag to change, or double-click to type.</summary>
    public virtual bool Vector3IntField(string label, ref Vector3Int value)
    {
        Vector3 v = value;
        if (!Vector3Field(label, ref v, 0.25f) || Vector3Int.Round(v) == value) return false;
        value = Vector3Int.Round(v);
        return true;
    }

    /// <summary>RGBA, each component 0..1. <paramref name="swatchOnly"/> shows just the colour square (click to edit).</summary>
    public abstract bool ColorField(string label, ref Vector4 rgba, bool swatchOnly = false);

    /// <summary>A colour wheel, open where it stands: the hue round the ring, how strong and how light in the triangle, transparency beside it, and the numbers under it.</summary>
    public abstract bool ColorWheel(string label, ref Vector4 rgba, bool alpha = true);

    public abstract bool Dropdown(string label, ref int selectedIndex, IReadOnlyList<string> options);

    /// <summary>A dropdown whose top level contains groups and whose choices appear in group flyouts.</summary>
    public abstract bool FlyoutDropdown(string label, string prompt, ref int selectedIndex, IReadOnlyList<FlyoutItem> options);

    /// <summary>
    /// A row of buttons, one per option, with the chosen one lit: for a handful of choices (a light's kind, a shape)
    /// that read better all in view than hidden in a <see cref="Dropdown"/>. Wraps onto more rows when they don't fit.
    /// One widget, so it is the "previous item" for <see cref="ItemActivated"/> and <see cref="ItemDeactivatedAfterEdit"/>.
    /// </summary>
    public abstract bool Segmented(string label, ref int selected, IReadOnlyList<string> options);

    /// <summary>
    /// Two handles on one track, for a low and a high value (a limit range, a minimum and maximum).
    /// Drag either handle (the nearer one to where you press); <paramref name="low"/> never passes <paramref name="high"/>.
    /// </summary>
    public abstract bool RangeSlider(string label, ref float low, ref float high, float min, float max);

    /// <summary>
    /// A curve editor: the curve drawn over a grid, its keys as handles. Drag a key to move it, double-click empty space to add
    /// one and a key to remove it, right-click for straight or smooth segments and ready-made shapes. Edits <paramref name="curve"/>
    /// in place and returns true when it changed. The vertical range shown is at least <paramref name="min"/>..<paramref name="max"/>
    /// (wider if the curve goes outside it). The whole editor is one item for <see cref="ItemDeactivatedAfterEdit"/>: it reports the
    /// end of a drag or menu choice once nothing is held.
    /// </summary>
    public abstract bool CurveField(string label, Curve curve, float min = 0, float max = 1, float height = 120);

    /// <summary>
    /// A gradient editor: the colours drawn as a bar (over a chequerboard, so transparency shows) with a marker per stop. Drag a marker,
    /// double-click the bar to add a stop, right-click a marker to delete it or for ready-made gradients; the selected stop's colour and
    /// position are edited underneath. Edits <paramref name="gradient"/> in place and returns true when it changed; reports the end of
    /// a gesture like <see cref="CurveField"/>.
    /// </summary>
    public abstract bool GradientField(string label, Gradient gradient);

    /// <summary>
    /// How much of something there is between two places (fog between two distances, a sound's volume): a bar shaded by the amount, with a stop at each point that matters. Drag a stop along to
    /// move it and up or down to change its amount, double-click the bar to add one, right-click for ready-made falloffs; the chosen stop's place (in <paramref name="unit"/>, between
    /// <paramref name="from"/> and <paramref name="to"/>) and amount can be typed underneath. The curve's times are 0 to 1 along the bar and its values 0 to 1. Edits <paramref name="falloff"/>
    /// in place and returns true when it changed; reports the end of a gesture like <see cref="CurveField"/>.
    /// </summary>
    public abstract bool FalloffField(string label, Curve falloff, float from = 0, float to = 1, string unit = "");

    /// <summary>
    /// A slot for a thing held by reference (an image, a model, a sound, another object): a box showing it (a picture of an image,
    /// or an icon, with its name and a detail line), a × to empty it. Drop things on it, or click for a searchable list of choices.
    /// Double-click (or right-click > Show in Project) reports <see cref="SlotResult.Reveal"/>.
    /// </summary>
    public abstract SlotResult Slot(string label, string? name, SlotOptions options);

    /// <summary>A bar filled to <paramref name="fraction"/> (0..1) with <paramref name="text"/> over it, for read-outs (a force against its limit, a volume).</summary>
    public abstract void Meter(string label, float fraction, string text, TextTone tone = TextTone.Accent);

    /// <summary>
    /// A boxed note: the text wrapped inside a tinted block with a coloured edge. For explanations and warnings that
    /// should stand apart from the fields (a plain <see cref="Paragraph"/> gets lost between them).
    /// </summary>
    public abstract void Callout(string text, TextTone tone = TextTone.Muted);

    /// <summary>
    /// Reserves a full-width, <paramref name="height"/>-tall box and returns its size. Draw into it with the Overlay
    /// methods, whose coordinates then start at the box's top-left: for small diagrams that show what a setting does
    /// (a spot light's cone, the slope a character can climb).
    /// </summary>
    public abstract Vector2 Canvas(string id, float height);

    /// <summary>
    /// Like <see cref="Canvas"/>, but the whole box is a button: it lights on hover, shows <paramref name="selected"/> with an
    /// edge, and returns true when clicked. For list rows that carry their own drawing (a terrain layer's swatch and coverage).
    /// </summary>
    public abstract bool CanvasButton(string id, float height, bool selected);

    /// <summary>
    /// Where the mouse is inside the last <see cref="Canvas"/> or <see cref="CanvasButton"/> (from its top-left, the same
    /// coordinates as the Overlay methods), or null when it isn't over it. With a canvas button's click, it lets a drawing
    /// be its own control (pick an anchor by clicking its dot).
    /// </summary>
    public abstract Vector2? CanvasPointer { get; }

    /// <summary>Mouse and wheel state over the last canvas, for reusable interactive diagrams and node editors.</summary>
    public abstract CanvasInput CanvasInteraction { get; }

    /// <summary>
    /// A square, clickable tile with a drawn <paramref name="icon"/> and the label under it (shortened to fit,
    /// in full as a tooltip), for icon views like the Project panel's. Returns true when clicked; it's the
    /// "previous item" for drags, drops and double-clicks. Lay several out with <see cref="SameLine"/>.
    /// </summary>
    public abstract bool Tile(string label, Icon icon, bool selected, float size = 72);

    /// <summary>A full-width clickable row; returns true when clicked.</summary>
    public abstract bool Selectable(string label, bool selected, TextTone tone = TextTone.Normal);

    /// <summary>
    /// Shows a <see cref="RenderTexture"/> at <paramref name="size"/> (logical pixels) and returns the mouse
    /// input over it. Dragging inside a viewport never moves or docks the panel.
    /// </summary>
    /// <param name="aspect">
    /// When set, the image keeps this width/height ratio, centred in <paramref name="size"/> with bars around it
    /// (size the texture with <see cref="Viewports.Fit"/>). Mouse positions are then relative to the image.
    /// </param>
    public abstract ViewportInput Viewport(string id, RenderTexture texture, Vector2 size, float? aspect = null);

    /// <summary>
    /// A viewport filling <paramref name="size"/> whose picture is drawn exactly <paramref name="imageSize"/> big, centred (dark bars round it): a picture shown at a whole
    /// number of screen pixels to each of its own stays even. By default, fitted by its aspect.
    /// </summary>
    public virtual ViewportInput Viewport(string id, RenderTexture texture, Vector2 size, Vector2 imageSize) => Viewport(id, texture, size, imageSize.X / MathF.Max(imageSize.Y, 1));

    // ---------------------------------------------------------------- code

    /// <summary>
    /// A VS Code-style code editor for <paramref name="document"/>: line numbers, syntax highlighting for the
    /// document's language, indent guides, mouse and keyboard selection, clipboard, undo, auto-indent,
    /// Tab/Shift+Tab, Cmd/Ctrl+/ comments. Cmd/Ctrl+S calls <paramref name="onSave"/>.
    /// A size of 0 on either axis fills the remaining space.
    /// </summary>
    public abstract void CodeEditor(string id, CodeDocument document, Vector2 size, Action? onSave = null);

    /// <summary>
    /// A row of tabs. <paramref name="selected"/> follows clicks, and changing it selects that tab.
    /// Returns the index of a tab whose close button was pressed, or -1 (always -1 when not <paramref name="closable"/>).
    /// </summary>
    public abstract int Tabs(string id, IReadOnlyList<Tab> tabs, ref int selected, bool closable = true);

    /// <summary>A region with its own background colour (e.g. a status bar); draw its contents, then dispose.</summary>
    public abstract IDisposable ColoredArea(string id, Vector4 background, float height);

    // ---------------------------------------------------------------- viewport overlay
    // 2D drawing on top of the most recent Viewport, in the same coordinates as ViewportInput.MousePosition
    // (logical pixels from the image's top-left), clipped to it and never hidden by the 3D scene.
    // Used for handles and annotations: antialiased, constant thickness, always on top.

    public virtual void PushOverlayClip(Vector2 min,Vector2 max) { }
    public virtual void PopOverlayClip() { }

    public abstract void OverlayLine(Vector2 from, Vector2 to, Vector4 color, float thickness = 1.5f);

    public abstract void OverlayPolyline(ReadOnlySpan<Vector2> points, Vector4 color, bool closed = false, float thickness = 1.5f);

    public abstract void OverlayTriangle(Vector2 a, Vector2 b, Vector2 c, Vector4 color);

    /// <summary>A filled convex polygon (corners in order around it), without seams: for fans and wedges.</summary>
    public abstract void OverlayPolygon(ReadOnlySpan<Vector2> points, Vector4 color);

    /// <summary>A filled quadrilateral (corners in order around it).</summary>
    public abstract void OverlayQuad(Vector2 a, Vector2 b, Vector2 c, Vector2 d, Vector4 color);

    public abstract void OverlayCircle(Vector2 center, float radius, Vector4 color, bool filled = false, float thickness = 1.5f);

    public abstract void OverlayText(Vector2 position, string text, Vector4 color);

    /// <summary>Text at any <paramref name="size"/> (pixels tall), in the game-UI font.</summary>
    public abstract void OverlayText(Vector2 position, string text, Vector4 color, float size);

    /// <summary>How big <paramref name="text"/> is at <paramref name="size"/> in the game-UI font.</summary>
    public abstract Vector2 MeasureText(string text, float size);

    /// <summary>A rectangle: filled, or with <paramref name="thickness"/> &gt; 0 just its outline; corners rounded by <paramref name="rounding"/>.</summary>
    /// <summary>Draws a rendered picture over the viewport (a camera's preview), between two corners in viewport pixels.</summary>
    public abstract void OverlayImage(RenderTexture texture, Vector2 min, Vector2 max);

    /// <summary>Draws a CPU image (top row first, like a file) into a rectangle of the current canvas. Nothing if it can't be shown.</summary>
    public abstract void OverlayTexture(Texture texture, Vector2 min, Vector2 max);

    /// <summary>Triangles, three corners each, filled with an image or a rendered picture, or (with neither) only their own colours.</summary>
    public virtual void OverlayShape(ReadOnlySpan<UIVertex> triangles, Texture? image = null, RenderTexture? rendered = null) { }

    public abstract void OverlayRect(Vector2 min, Vector2 max, Vector4 color, float rounding = 0, float thickness = 0);

    /// <summary>Whether <see cref="OverlayGlyphs"/> draws (text set by <see cref="TextSetter"/>, in any font).</summary>
    public virtual bool DrawsGlyphs => false;

    /// <summary>Letters set by <see cref="TextSetter"/>, in screen pixels (<paramref name="density"/> of them to one of the interface's units).</summary>
    public virtual void OverlayGlyphs(ReadOnlySpan<GlyphQuad> glyphs, float density) { }

    // ---------------------------------------------------------------- layout

    /// <summary>Places the next widget on the same line as the previous one.</summary>
    public abstract void SameLine();

    /// <summary>
    /// Starts a table of equal-width columns; dispose to end it. Call <see cref="NextCell"/> before each cell's
    /// contents (cells fill left to right, then the next row).
    /// </summary>
    /// <param name="resizable">The user can drag the lines between columns to resize them (side-by-side panes).</param>
    public abstract IDisposable Table(string id, int columns, bool borders = false, bool resizable = false);

    /// <summary>A table whose columns start at these shares of the width (resizable: the user can drag the lines between them). By default, equal columns.</summary>
    public virtual IDisposable Table(string id, IReadOnlyList<float> widths, bool resizable = true) => Table(id, widths.Count, resizable: resizable);

    /// <summary>Opens (or closes) the next <see cref="TreeNode"/>, e.g. to reveal a folder the user navigated into.</summary>
    public abstract void SetNextOpen(bool open);

    /// <summary>
    /// Whether the band from <paramref name="below"/> to <paramref name="below"/> + <paramref name="height"/> under
    /// where the next item goes would be on screen (inside its scroll area). Long lists use it, with
    /// <see cref="Gap"/>, to draw only the rows that show. Always true unless the interface can tell.
    /// </summary>
    public virtual bool IsVisible(float below, float height) => true;

    /// <summary>Leaves empty space this tall where the next item goes (the rows of a long list that aren't on screen).</summary>
    public virtual void Gap(float height) { }

    /// <summary>How far down its panel or scroll area the next item goes; the difference across a row is that row's height.</summary>
    public virtual float CursorY => 0;

    /// <summary>Scrolls the scroll area being drawn so that <paramref name="y"/> (a <see cref="CursorY"/> value) is in view, a little above the middle.</summary>
    public virtual void ScrollTo(float y) { }
    public virtual void ScrollAtDragEdge() { }

    /// <summary>Moves to the next cell of the current <see cref="Table"/>.</summary>
    public abstract void NextCell();

    /// <summary>Sets the width of the next input widget, in logical pixels (negative: leave that much space on the right).</summary>
    public abstract void NextItemWidth(float width);

    /// <summary>
    /// Until disposed, labelled fields show their label in a column on the left with the field to its right
    /// (Inspector style) instead of after it. Labels too long for the column are shortened, with the full
    /// text as a tooltip.
    /// </summary>
    /// <param name="labelFraction">The label column's share of the available width (kept between about 70 and 240 pixels).</param>
    public abstract IDisposable LabelsOnLeft(float labelFraction = 0.4f);

    public abstract void Separator();

    public abstract void Space();

    /// <summary>A collapsible header; draw the section's contents only when it returns true.</summary>
    public abstract bool Section(string label, bool defaultOpen = true);

    /// <summary>A collapsible header with an × at its right end; <paramref name="closed"/> is true the frame the × is clicked.</summary>
    /// <param name="onHeader">Runs right after the header itself is drawn: drags, drops, menus and tooltips made there belong to the header.</param>
    public abstract bool Section(string label, out bool closed, bool defaultOpen = true, Action? onHeader = null);

    /// <summary>
    /// A collapsible header with an on/off checkbox at its left and an × at its right (Inspector components).
    /// The title is greyed while <paramref name="enabled"/> is off; it changes when the checkbox is clicked.
    /// </summary>
    public abstract bool Section(string label, ref bool enabled, out bool closed, bool defaultOpen = true, Action? onHeader = null);

    /// <summary>
    /// Makes the previous item draggable. Dragging carries <paramref name="payload"/> (e.g. a file path) of
    /// the given <paramref name="kind"/>, with <paramref name="preview"/> shown under the mouse.
    /// </summary>
    public abstract void DragSource(string kind, string payload, string preview);

    /// <summary>Lets the previous item accept drops of <paramref name="kind"/>: returns the payload in the frame one is dropped on it.</summary>
    public abstract string? DropTarget(string kind);

    /// <summary>
    /// Like <see cref="DropTarget(string)"/>, for rows in a list or tree: also says whether the drop was on the row's
    /// top edge (before it), its bottom edge (after it) or its middle (into it); a line or box shows which while dragging.
    /// </summary>
    public abstract string? DropTarget(string kind, out DropPlacement placement);

    /// <summary>True while something of <paramref name="kind"/> is being dragged (to highlight places it can go).</summary>
    public bool IsDragging(string kind) => DragPayload(kind) is not null;

    /// <summary>What's being dragged, if it's of <paramref name="kind"/> (to decide whether to offer a drop), else null.</summary>
    public abstract string? DragPayload(string kind);

    /// <summary>
    /// A tree node. When it returns true, draw the children and then call <see cref="TreePop"/>.
    /// Clicking the label (not the arrow) sets <see cref="ItemClicked"/>; <paramref name="selected"/> highlights it.
    /// </summary>
    /// <param name="leaf">A node without children or an arrow (e.g. a file); still call TreePop when it returns true.</param>
    public abstract bool TreeNode(string label, bool defaultOpen = false, bool selected = false, bool leaf = false, TextTone tone = TextTone.Normal);

    /// <summary>
    /// Colours the whole width behind the next row (a <see cref="TreeNode"/>), with a bar of the solid colour at its left end. <paramref name="strength"/>: how strong, 0 to 1.
    /// <paramref name="height"/> is the row's height with the gap under it, so that rows of one colour join up; 0 for a line of text.
    /// </summary>
    public virtual void RowTint(Vector4 color, float strength, float height = 0) { }

    /// <summary>Thin upright lines beside the next row, one for each row it is inside, so that a long list shows what belongs to what. <paramref name="height"/> is as for <see cref="RowTint"/>.</summary>
    public virtual void RowGuides(int depth, float height = 0) { }

    /// <summary>
    /// Small pictures at the right of the previous row (a <see cref="TreeNode"/> with this <paramref name="label"/>), left of its <see cref="RowToggle"/>. Those that would lie over the label
    /// are left out. Only drawing: the row stays the previous item. Returns the one the pointer is on.
    /// </summary>
    public virtual RowMark? RowMarks(string label, IReadOnlyList<RowMark> marks) => null;

    /// <summary>A bar filled from the left, with its name on it and <paramref name="detail"/> at the right end: how much of something there is.</summary>
    public virtual void ShareBar(string label, float part, string detail) => Text($"{label.Split("##")[0]}: {detail}");

    /// <summary>A row of small coloured squares to click, each with its name as a tooltip; one with no alpha is drawn crossed out, for "none". Returns the one clicked, or -1.</summary>
    public virtual int Swatches(string id, IReadOnlyList<(string Name, Vector4 Color)> swatches, int selected) => -1;

    /// <summary>
    /// A small icon button at the right end of the current row (after a <see cref="TreeNode"/>, or a field that left room with <see cref="NextItemWidth"/>):
    /// add, remove, move. <paramref name="slot"/> 0 is the far right, 1 the one beside it, and so on. Give it a tooltip with <see cref="Tooltip"/> straight after.
    /// Call it after the row's own item checks (clicks, drags), as it becomes the last item.
    /// </summary>
    public virtual bool RowButton(string id, RowIcon icon, int slot = 0) => false;

    /// <summary>
    /// A small checkbox at the right end of the current row (after a <see cref="TreeNode"/>, say), e.g. to turn an
    /// object on and off. Call it after the row's own item checks (clicks, drags), as it becomes the last item.
    /// </summary>
    public virtual bool RowToggle(string id, ref bool value)
    {
        SameLine();
        return Toggle(id, ref value);
    }

    /// <summary>Draws what follows in the semibold font until disposed (e.g. overridden fields' labels).</summary>
    public abstract IDisposable Bold();

    public abstract void TreePop();

    public abstract IDisposable Indent();

    /// <summary>Scopes widget ids, e.g. around each row of a list.</summary>
    public abstract IDisposable Id(string id);

    public abstract IDisposable Id(int id);

    public abstract IDisposable Disabled(bool disabled = true);

    /// <summary>
    /// A bar of pages down the left of the panel. What is drawn until the returned scope is disposed goes to its right, scrolling by itself, and should be the
    /// <paramref name="selected"/> page's. Fills the rest of the panel. <paramref name="selected"/> may be -1: none of them.
    /// </summary>
    /// <param name="samePage">For a bar that lists what is in one view (a graph's nodes) rather than pages: what is beside it stays the same, scroll, drags and all, whichever is selected.</param>
    public abstract IDisposable SideNav(string id, ref int selected, IReadOnlyList<NavItem> items, bool samePage = false);

    /// <summary>
    /// A scrolling region; <paramref name="height"/> 0 fills the remaining space. With
    /// <paramref name="stickToBottom"/>, it follows new content while scrolled to the end (like a log).
    /// </summary>
    public abstract IDisposable ScrollArea(string id, float height = 0, bool stickToBottom = false);

    /// <summary>
    /// An area lying over the last <see cref="Canvas"/> or <see cref="Viewport"/>, at the same coordinates as the Overlay methods, that scrolls on its own: settings beside what they
    /// change. What is drawn after it is disposed goes on where the panel was.
    /// </summary>
    public virtual IDisposable Floating(string id, Vector2 min, Vector2 max) => ScrollArea(id);

    public abstract float AvailableWidth { get; }

    /// <summary>Space left in the panel from the current position, in logical pixels.</summary>
    public abstract Vector2 AvailableSize { get; }

    // ---------------------------------------------------------------- last widget

    public abstract bool ItemHovered { get; }

    /// <summary>Modifier keys held right now (e.g. Cmd/Ctrl-click to add to a selection).</summary>
    public abstract KeyModifiers Modifiers { get; }

    /// <summary>
    /// A right-click menu for the previous item, or with <paramref name="background"/>, for empty space in the
    /// current window or scroll area. Returns true while it's open: draw <see cref="MenuItem"/>s, then call
    /// <see cref="EndContextMenu"/>.
    /// </summary>
    public abstract bool ContextMenu(string id, bool background = false);

    /// <summary>Opens the popup menu called <paramref name="id"/> at the pointer, for code that decides when (a right-click that wasn't a drag, a link dropped on empty space).</summary>
    public abstract void OpenPopup(string id);

    /// <summary>
    /// The popup menu <paramref name="id"/>, after <see cref="OpenPopup"/>. Returns true while it's open: draw
    /// <see cref="MenuItem"/>s, then call <see cref="EndContextMenu"/>. It closes by itself when something is chosen or the user clicks away.
    /// </summary>
    public abstract bool Popup(string id);

    /// <summary>Closes the popup being drawn (choosing a <see cref="MenuItem"/> does that by itself; Enter in a search box doesn't).</summary>
    public virtual void ClosePopup() { }

    /// <summary>An entry in a context menu; returns true when chosen.</summary>
    public abstract bool MenuItem(string label, bool enabled = true, string? shortcut = null);

    public abstract void EndContextMenu();

    /// <summary>A submenu inside a context menu: when it returns true it is open, so draw its <see cref="MenuItem"/>s, then call <see cref="EndMenu"/>.</summary>
    public abstract bool Menu(string label, bool enabled = true);

    public abstract void EndMenu();

    /// <summary>Puts the keyboard cursor in the next text field (e.g. when starting a rename).</summary>
    public abstract void FocusNext();

    /// <summary>
    /// True in the frame a key was pressed: "F2", "Enter", "Escape", "Delete", "Backspace", or a letter.
    /// Ignored while typing in a text field, except Enter and Escape.
    /// </summary>
    public abstract bool KeyPressed(string key);

    /// <summary>Whether a letter key is down now, for keys that change what the mouse does while they are held. Not while typing.</summary>
    public virtual bool KeyHeld(string key) => false;

    /// <summary>Like <see cref="KeyPressed"/>, but true again every so often while the key is held (for moving through a list).</summary>
    public virtual bool KeyRepeated(string key) => KeyPressed(key);

    /// <summary>
    /// The movement keys held for a view being flown through: x right (D) less left (A), y up (E) less down (Q), z forward (W) less back (S). Zero unless
    /// <paramref name="overView"/>, while typing, or with Cmd/Ctrl or Alt held. While the pointer is over such a view those letters are the view's, not editor shortcuts.
    /// </summary>
    public virtual Vector3 FlyKeys(bool overView, out bool fast)
    {
        fast = false;
        return default;
    }

    /// <summary>
    /// The last widget was clicked this frame: the left button went down on it and came up on it without being
    /// dragged. Starting a drag (to drop a file in the Inspector, say) doesn't count, so it doesn't change the selection.
    /// </summary>
    public abstract bool ItemClicked { get; }

    /// <summary>The last widget was double-clicked this frame.</summary>
    public abstract bool ItemDoubleClicked { get; }

    /// <summary>The last widget just became active (mouse down on it, or it took keyboard focus).</summary>
    public abstract bool ItemActivated { get; }

    /// <summary>The last widget just stopped being active after changing its value: one whole edit gesture.</summary>
    public abstract bool ItemDeactivatedAfterEdit { get; }

    /// <summary>Shows a tooltip while the last widget is hovered.</summary>
    public abstract void Tooltip(string text);
}
