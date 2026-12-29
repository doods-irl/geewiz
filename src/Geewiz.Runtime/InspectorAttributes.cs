namespace Geewiz;

// Attributes that shape how a script's fields look in the Inspector, without a layout block. They change only the editing:
// the value is saved and loaded the same. A layout's own settings (slider 0..10, tooltip "...", readonly) win over them.

/// <summary>A number field becomes a slider over <paramref name="min"/> to <paramref name="max"/>, and its value stays inside.</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public sealed class RangeAttribute(float min, float max) : Attribute
{
    public float Min { get; } = min;
    public float Max { get; } = max;
}

/// <summary>A number field can't be set below <paramref name="min"/> in the Inspector (it is still a plain field, not a slider).</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public sealed class MinAttribute(float min) : Attribute
{
    public float Min { get; } = min;
}

/// <summary>
/// A slider whose ends can be changed in the Inspector: a number field stands at each end of it. The two ends are fields of the same object, so they are saved with it and code can read them:
/// <c>public float slowest = 1, fastest = 10; [SliderBetween(nameof(slowest), nameof(fastest))] public float speed = 4;</c>. The two are shown with the slider and not again on their own.
/// </summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public sealed class SliderBetweenAttribute(string min, string max) : Attribute
{
    public string Min { get; } = min;
    public string Max { get; } = max;
}

/// <summary>A <see cref="System.Numerics.Vector2"/> that holds a lowest and a highest value becomes one slider with two handles: <c>[MinMaxSlider(0, 100)] public Vector2 damage = new(10, 25);</c>.</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public sealed class MinMaxSliderAttribute(float min, float max) : Attribute
{
    public float Min { get; } = min;
    public float Max { get; } = max;
}

/// <summary>A colour field (Color, Vector4, or Vector3 for one without transparency) shows its colour wheel open in the Inspector, instead of a swatch that opens one.</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public sealed class ColorWheelAttribute(bool alpha = true) : Attribute
{
    public bool Alpha { get; } = alpha;
}

/// <summary>A Vector3 field is a colour (red, green and blue from 0 to 1) and is edited as one.</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public sealed class ColorRgbAttribute : Attribute;

/// <summary>
/// A <see cref="Curve"/> field is edited as a falloff: a bar that shows how much there is from one end to the other, with stops to drag along it, as the stops of a gradient. The ends' names are
/// what the bar says there, such as a distance in metres.
/// </summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public sealed class FalloffAttribute(float from = 0, float to = 1, string unit = "") : Attribute
{
    public float From { get; } = from;
    public float To { get; } = to;
    public string Unit { get; } = unit;
}

/// <summary>Shown when the mouse rests on the field in the Inspector.</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public sealed class TooltipAttribute(string text) : Attribute
{
    public string Text { get; } = text;
}

/// <summary>A bold heading above the field, to start a group of fields.</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public sealed class HeaderAttribute(string text) : Attribute
{
    public string Text { get; } = text;
}

/// <summary>Some space above the field (in points; the default is a line's worth).</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public sealed class SpaceAttribute(float height = 8) : Attribute
{
    public float Height { get; } = height;
}

/// <summary>Shown greyed out and can't be edited in the Inspector (code can still change it, and it's still saved).</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public sealed class ReadOnlyAttribute : Attribute;

/// <summary>This script field is kept in saved games (see <see cref="SavedGame"/>), without a <see cref="SaveThis"/> tick: <c>[Saved] public int coins;</c></summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public sealed class SavedAttribute : Attribute;

/// <summary>A text field holds an image's path in the project, and is a slot to drop or choose one in: <c>[PictureFile] public string icon = "";</c></summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public sealed class PictureFileAttribute : Attribute;

/// <summary>A text field holds a prefab's path in the project, and is a slot to drop or choose one in: <c>[PrefabFile] public string enemy = "";</c> then <c>Spawn(enemy)</c>.</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public sealed class PrefabFileAttribute : Attribute;

/// <summary>A text field, or a list of them, holds sounds' paths in the project, and is a slot to drop or choose one in: <c>[SoundFile] public string shot = "";</c></summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public sealed class SoundFileAttribute : Attribute;

/// <summary>A text field becomes a box of <paramref name="lines"/> lines, for longer text.</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public sealed class MultilineAttribute(int lines = 3) : Attribute
{
    public int Lines { get; } = Math.Max(2, lines);
}

/// <summary>What the Inspector calls the field (or a class in a list's "add" menu and item headers), instead of its name made readable.</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property | AttributeTargets.Class)]
public sealed class InspectorNameAttribute(string name) : Attribute
{
    public string Name { get; } = name;
}

/// <summary>
/// Says which classes a field can hold, for a list of different things that don't share a base class: <c>[Accepts(typeof(Recoil), typeof(MuzzleFlash))] public List&lt;object&gt; actions;</c>.
/// The Inspector's + offers exactly these (in this order), each item shows its own fields, and the list is saved with each item's class. Works on a
/// single <c>object</c> field too. (If the classes do share a base class or interface, a list of that needs no attribute.)
/// </summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public sealed class AcceptsAttribute(params Type[] types) : Attribute
{
    public Type[] Types { get; } = types;
}

// ---------------------------------------------------------------- conditions, actions and checks (Odin-style)

/// <summary>
/// A method with no parameters becomes a button in the Inspector (under the fields): <c>[Button] void Respawn() { ... }</c>, or <c>[Button("Fill with test data")]</c>.
/// It runs in the editor too, not only while playing, so it can set up a scene. What it changes can't be undone.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class ButtonAttribute(string? label = null) : Attribute
{
    public string? Label { get; } = label;
}

/// <summary>
/// The base of <see cref="ShowIfAttribute"/>, <see cref="HideIfAttribute"/>, <see cref="EnableIfAttribute"/> and <see cref="DisableIfAttribute"/>: a test on another member
/// of the same object, by name (use <c>nameof</c>). With no value the member must be true (a bool), non-null and non-empty; with a value it must equal it
/// (<c>[ShowIf(nameof(mode), Mode.Advanced)]</c>). The member can be a field, a property, or a method with no parameters.
/// </summary>
public abstract class InspectorConditionAttribute(string member, object? value, bool compares) : Attribute
{
    public string Member { get; } = member;
    public object? Value { get; } = value;
    /// <summary>Whether a value to compare with was given (null can be one).</summary>
    public bool Compares { get; } = compares;
}

/// <summary>The field is shown only while another member says so (see <see cref="InspectorConditionAttribute"/>): <c>[ShowIf(nameof(hasShield))] float shieldStrength;</c>.</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property | AttributeTargets.Method, AllowMultiple = true)]
public sealed class ShowIfAttribute : InspectorConditionAttribute
{
    public ShowIfAttribute(string member) : base(member, null, false) { }
    public ShowIfAttribute(string member, object? value) : base(member, value, true) { }
}

/// <summary>The field is hidden while another member says so (see <see cref="InspectorConditionAttribute"/>).</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property | AttributeTargets.Method, AllowMultiple = true)]
public sealed class HideIfAttribute : InspectorConditionAttribute
{
    public HideIfAttribute(string member) : base(member, null, false) { }
    public HideIfAttribute(string member, object? value) : base(member, value, true) { }
}

/// <summary>The field can be edited only while another member says so; otherwise it's greyed out (see <see cref="InspectorConditionAttribute"/>).</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property | AttributeTargets.Method, AllowMultiple = true)]
public sealed class EnableIfAttribute : InspectorConditionAttribute
{
    public EnableIfAttribute(string member) : base(member, null, false) { }
    public EnableIfAttribute(string member, object? value) : base(member, value, true) { }
}

/// <summary>The field is greyed out while another member says so (see <see cref="InspectorConditionAttribute"/>).</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property | AttributeTargets.Method, AllowMultiple = true)]
public sealed class DisableIfAttribute : InspectorConditionAttribute
{
    public DisableIfAttribute(string member) : base(member, null, false) { }
    public DisableIfAttribute(string member, object? value) : base(member, value, true) { }
}

/// <summary>
/// After the field is edited in the Inspector, this method of the same object is called: <c>[OnChanged(nameof(Rebuild))] int segments;</c>. The method takes
/// no parameters, or one: the new value. (Changes made by code, or by undo, don't call it.)
/// </summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public sealed class OnChangedAttribute(string method) : Attribute
{
    public string Method { get; } = method;
}

/// <summary>A warning under the field while it is empty: no object, no asset, no text, an empty list. <c>[Required] Entity target;</c>, or with your own message.</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public sealed class RequiredAttribute(string? message = null) : Attribute
{
    public string? Message { get; } = message;
}

/// <summary>
/// The field fills itself with the component of its type on the script's own object, before <c>Start</c>: <c>[FromSelf] Rigidbody body;</c> instead of
/// <c>body = Get&lt;Rigidbody&gt;();</c>. On a list or array: with every one that fits. A component chosen in the Inspector is kept instead. To look in the
/// children too, use <see cref="FromChildrenAttribute"/>.
/// </summary>
[AttributeUsage(AttributeTargets.Field)]
public class FromSelfAttribute : Attribute
{
    /// <summary>Whether the object's children (and theirs) are looked through after the object itself.</summary>
    public virtual bool Children => false;
}

/// <summary>Like <see cref="FromSelfAttribute"/>, looking on the script's own object first and then through its children: <c>[FromChildren] Light lamp;</c>.</summary>
[AttributeUsage(AttributeTargets.Field)]
public sealed class FromChildrenAttribute : FromSelfAttribute
{
    public override bool Children => true;
}

/// <summary>How an <see cref="InfoBoxAttribute"/> looks.</summary>
public enum InfoBoxKind { Info, Warning, Error }

/// <summary>A note above the field: how to use it, or a warning. With <paramref name="visibleIf"/>, only while that member says so (as <see cref="ShowIfAttribute"/>).</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, AllowMultiple = true)]
public sealed class InfoBoxAttribute(string text, InfoBoxKind kind = InfoBoxKind.Info, string? visibleIf = null) : Attribute
{
    public string Text { get; } = text;
    public InfoBoxKind Kind { get; } = kind;
    public string? VisibleIf { get; } = visibleIf;
}

/// <summary>
/// Puts the field in a collapsible group with the others of the same name, where the first of them is: <c>[Foldout("Advanced")]</c>. Groups start open
/// unless <paramref name="closed"/>.
/// </summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public sealed class FoldoutAttribute(string group, bool closed = false) : Attribute
{
    public string Group { get; } = group;
    public bool Closed { get; } = closed;
}
