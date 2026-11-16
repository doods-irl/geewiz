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

/// <summary>A text field becomes a box of <paramref name="lines"/> lines, for longer text.</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public sealed class MultilineAttribute(int lines = 3) : Attribute
{
    public int Lines { get; } = Math.Max(2, lines);
}

/// <summary>What the Inspector calls the field, instead of its name made readable.</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public sealed class InspectorNameAttribute(string name) : Attribute
{
    public string Name { get; } = name;
}
