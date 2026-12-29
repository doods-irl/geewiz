using System.Collections;
using System.Numerics;

namespace Geewiz.Editor.Builtins;

/// <summary>Fields for the values of a visual script, which are kept as text: a box for a number, a tick for yes or no, a colour to pick.</summary>
public static class BlockFields
{
    /// <summary>A field for a value of <paramref name="type"/>. True while it is being changed; what it is now is in <paramref name="text"/>.</summary>
    public static bool Draw(Gui gui, string label, Type type, ref string text)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        object? value;
        try { value = BlockValues.Parse(text, type); }
        catch (BlockException) { value = BlockValues.To(null, type); }
        bool changed;
        switch (value)
        {
            case float f: changed = gui.FloatField(label, ref f, 0.05f); value = f; break;
            case double d: { var f = (float)d; changed = gui.FloatField(label, ref f, 0.05f); value = f; break; }
            case int i: changed = gui.IntField(label, ref i); value = i; break;
            case bool b when type == typeof(bool): changed = gui.Toggle(label, ref b); value = b; break;
            case Vector2 v: changed = gui.Vector2Field(label, ref v); value = v; break;
            case Vector3 v: changed = gui.Vector3Field(label, ref v); value = v; break;
            case Quaternion q: { var v = Transform.ToEulerDegrees(q); changed = gui.Vector3Field(label, ref v); value = v; break; }
            case Vector4 c: changed = gui.ColorField(label, ref c); value = c; break;
            case Color c: { Vector4 v = c; changed = gui.ColorField(label, ref v); value = v; break; }
            case Enum e:
            {
                var names = Enum.GetNames(type);
                var index = Math.Max(0, Array.IndexOf(names, e.ToString()));
                changed = gui.Dropdown(label, ref index, names);
                value = names[index];
                break;
            }
            default:
            {
                var words = text;
                changed = gui.TextField(label, ref words, 400);
                if (type == typeof(object)) gui.Tooltip("A number, yes or no, or any words");
                if (changed) text = words;
                return changed;
            }
        }
        if (changed) text = BlockValues.Write(value);
        return changed;
    }

    public static bool IsThing(Type type) => type == typeof(Entity) || typeof(Component).IsAssignableFrom(type);
    public static bool IsList(Type type) => type != typeof(string) && typeof(IEnumerable).IsAssignableFrom(type);

    public static readonly string[] KindNames = ["Number", "Yes or No", "Text", "Vector", "Colour", "Object"];

    public static Vector4 ColorOf(Type? type)
    {
        type = type is null ? null : Nullable.GetUnderlyingType(type) ?? type;
        return type is null ? new(.93f, .95f, .98f, 1)
            : type == typeof(float) || type == typeof(int) || type == typeof(double) ? new(.5f, .87f, .52f, 1)
            : type == typeof(bool) ? new(.96f, .47f, .42f, 1)
            : type == typeof(string) ? new(.95f, .6f, .82f, 1)
            : type == typeof(Vector4) || type == typeof(Color) ? new(.74f, .58f, 1f, 1)
            : type == typeof(Vector3) || type == typeof(Vector2) || type == typeof(Quaternion) ? new(.98f, .82f, .35f, 1)
            : IsThing(type) ? new(.42f, .7f, 1f, 1)
            : IsList(type) ? new(.35f, .82f, .8f, 1)
            : new(.7f, .72f, .76f, 1);
    }

    public static Vector4 CategoryColor(string category) => category.Split('/')[0] switch
    {
        "Events" => new(.95f, .5f, .38f, 1),
        "Flow" => new(.75f, .79f, .87f, 1),
        "Variables" => new(.5f, .84f, .55f, 1),
        "Objects" => new(.42f, .7f, 1f, 1),
        "Move" => new(.98f, .8f, .35f, 1),
        "Maths" => new(.5f, .8f, .65f, 1),
        "Logic" => new(.95f, .55f, .5f, 1),
        "Vectors" => new(.88f, .75f, .4f, 1),
        "Text" or "Lists" => new(.92f, .62f, .82f, 1),
        "Input" => new(.4f, .8f, .92f, 1),
        "Physics" => new(.95f, .66f, .35f, 1),
        "Messages" => new(.7f, .62f, 1f, 1),
        "Quests" => new(1f, .8f, .35f, 1),
        "Game" => new(.6f, .72f, .95f, 1),
        "My Blocks" or "My Scripts" => new(.45f, .86f, .8f, 1),
        _ => new(.6f, .65f, .75f, 1),
    };
}
