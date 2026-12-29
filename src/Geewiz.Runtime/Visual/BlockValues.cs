using System.Collections;
using System.Globalization;
using System.Numerics;

namespace Geewiz;

/// <summary>Something a block couldn't do, in words for whoever made the graph.</summary>
public sealed class BlockException(string message) : Exception(message);

/// <summary>Turns values into each other as wires carry them: a number into text, an object into where it is, an object into one of its components.</summary>
public static class BlockValues
{
    static bool IsNumber(Type t) => t == typeof(float) || t == typeof(int) || t == typeof(double);
    static bool IsVector(Type t) => t == typeof(Vector2) || t == typeof(Vector3) || t == typeof(Vector4) || t == typeof(Color) || t == typeof(Quaternion);
    static bool IsThing(Type t) => t == typeof(Entity) || typeof(Component).IsAssignableFrom(t);

    /// <summary>Whether blocks can carry this type.</summary>
    public static bool Supports(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        return IsNumber(type) || IsVector(type) || IsThing(type) || type == typeof(bool) || type == typeof(string) || type == typeof(object) || type.IsEnum || IsList(type);
    }

    static bool IsList(Type type) => type != typeof(string) && typeof(IEnumerable).IsAssignableFrom(type) && (type == typeof(IEnumerable) || type.IsArray || type.IsGenericType);

    /// <summary>What a type is called on a block.</summary>
    public static string NameOf(Type? type)
    {
        if (type is null) return "Order";
        type = Nullable.GetUnderlyingType(type) ?? type;
        return IsNumber(type) ? "Number" : type == typeof(bool) ? "Yes or No" : type == typeof(string) ? "Text" : type == typeof(object) ? "Anything"
            : type == typeof(Vector4) || type == typeof(Color) ? "Colour" : IsVector(type) ? "Vector" : type == typeof(Entity) ? "Object" : IsList(type) ? "List" : type.Name;
    }

    /// <summary>Why a wire can't go from one type to another, or null when it can.</summary>
    public static string? WhyNot(Type? from, Type? to)
    {
        if (from is null != to is null) return from is null ? "This wire is an order of doing things, not a value." : "This wire is a value, not an order of doing things.";
        if (from is null || to is null) return null;
        (from, to) = (Nullable.GetUnderlyingType(from) ?? from, Nullable.GetUnderlyingType(to) ?? to);
        if (from == typeof(object) || to == typeof(object) || to.IsAssignableFrom(from) || to == typeof(string) || to == typeof(bool) || IsList(to)) return null;
        if ((IsNumber(from) || from == typeof(bool)) && (IsNumber(to) || IsVector(to) || to.IsEnum)) return null;
        if (IsVector(from) && IsVector(to)) return null;
        if (IsThing(from) && (IsThing(to) || to == typeof(Vector3))) return null;
        if (from == typeof(string) && (IsNumber(to) || to.IsEnum || to == typeof(Entity))) return null;
        return $"{NameOf(from)} can't go into {NameOf(to)}.";
    }

    static float Number(object value) => value switch
    {
        float f => f, int i => i, double d => (float)d, bool b => b ? 1 : 0, Enum e => Convert.ToInt32(e, CultureInfo.InvariantCulture),
        string s => float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? n : throw new BlockException($"\"{s}\" isn't a number."),
        IConvertible c => Convert.ToSingle(c, CultureInfo.InvariantCulture),
        _ => throw new BlockException($"{Show(value)} isn't a number."),
    };

    static Vector4 Vector(object value) => value switch
    {
        Vector3 v => new(v, 1), Vector2 v => new(v, 0, 1), Vector4 v => v, Color c => c, Quaternion q => new(Transform.ToEulerDegrees(q), 1),
        Entity e => new(e.Transform.WorldPosition(), 1), Component { Entity: { } e } => new(e.Transform.WorldPosition(), 1),
        string s => ParseVector(s) ?? throw new BlockException($"\"{s}\" isn't a vector."),
        float or int or double or bool => new Vector4(new Vector3(Number(value)), 1),
        _ => throw new BlockException($"{Show(value)} isn't a vector."),
    };

    /// <summary>A value as another type. Throws a <see cref="BlockException"/> saying why when it can't be.</summary>
    public static object? To(object? value, Type type)
    {
        if (Nullable.GetUnderlyingType(type) is { } inner) return value is null ? null : To(value, inner);
        if (value is null) return type == typeof(string) ? "" : type.IsValueType ? Activator.CreateInstance(type) : null;
        if (type.IsInstanceOfType(value)) return value;
        if (type == typeof(float)) return Number(value);
        if (type == typeof(bool)) return value switch { string s => s.Length > 0 && !Is(s, "no") && !Is(s, "false") && s != "0", float or int or double => Number(value) != 0, Entity e => e.Scene is not null, _ => true };
        if (type == typeof(string)) return Show(value);
        if (type == typeof(int)) return (int)MathF.Round(Number(value));
        if (type == typeof(double)) return (double)Number(value);
        if (type == typeof(Vector3)) { var v = Vector(value); return new Vector3(v.X, v.Y, v.Z); }
        if (type == typeof(Vector2)) { var v = Vector(value); return new Vector2(v.X, v.Y); }
        if (type == typeof(Vector4)) return Vector(value);
        if (type == typeof(Color)) return (Color)Vector(value);
        if (type == typeof(Quaternion)) { var v = Vector(value); return Maths.Euler(v.X, v.Y, v.Z); }
        if (type == typeof(Entity)) return value switch { Component c => c.Entity, string s => ScriptRunner.ActiveScene?.All().FirstOrDefault(e => e.Name == s), _ => throw new BlockException($"{Show(value)} isn't an object.") };
        if (typeof(Component).IsAssignableFrom(type))
        {
            var on = value as Entity ?? (value as Component)?.Entity ?? throw new BlockException($"{Show(value)} isn't an object.");
            return on.Components.FirstOrDefault(type.IsInstanceOfType) ?? throw new BlockException($"There's no {type.Name} on {on.Name}.");
        }
        if (type.IsEnum) return value is string text ? Enum.TryParse(type, text, true, out var named) ? named : throw new BlockException($"There's no {type.Name} called \"{text}\".") : Enum.ToObject(type, (int)Number(value));
        if (type == typeof(IEnumerable)) return value is IEnumerable and not string ? value : new[] { value };
        throw new BlockException($"{Show(value)} can't be used as {NameOf(type)}.");
    }

    static bool Is(string a, string b) => a.Trim().Equals(b, StringComparison.OrdinalIgnoreCase);

    static Vector4? ParseVector(string text)
    {
        var parts = text.Split(',', StringSplitOptions.TrimEntries);
        var n = new float[4] { 0, 0, 0, 1 };
        if (parts.Length > 4) return null;
        for (var i = 0; i < parts.Length; i++) if (!float.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out n[i])) return null;
        return parts.Length == 1 ? new(new Vector3(n[0]), 1) : new(n[0], n[1], n[2], n[3]);
    }

    /// <summary>What someone typed into a block, as a value: empty is the type's nothing.</summary>
    public static object? Parse(string text, Type type)
    {
        if (type == typeof(string)) return text;
        if (type == typeof(object)) return text.Length == 0 ? null : float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? n : Is(text, "yes") || Is(text, "true") ? true : Is(text, "no") || Is(text, "false") ? false : text;
        return text.Trim().Length == 0 ? To(null, type) : To(text, type);
    }

    /// <summary>A value as text that <see cref="Parse"/> takes back exactly as it was.</summary>
    public static string Write(object? value)
    {
        static string N(params ReadOnlySpan<float> f) { var parts = new string[f.Length]; for (var i = 0; i < f.Length; i++) parts[i] = f[i].ToString("R", CultureInfo.InvariantCulture); return string.Join(", ", parts); }
        return value switch
        {
            null => "", float f => N(f), Vector2 v => N(v.X, v.Y), Vector3 v => N(v.X, v.Y, v.Z), Vector4 v => N(v.X, v.Y, v.Z, v.W), Color c => Write((Vector4)c), _ => Show(value),
        };
    }

    /// <summary>A value as text a person can read, which <see cref="Parse"/> can take back for simple ones.</summary>
    public static string Show(object? value)
    {
        static string N(float f) => f.ToString("0.###", CultureInfo.InvariantCulture) is var text && text == "-0" ? "0" : text;
        return value switch
        {
            null => "nothing", string s => s, bool b => b ? "yes" : "no", float f => N(f), double d => N((float)d),
            Vector2 v => $"{N(v.X)}, {N(v.Y)}", Vector3 v => $"{N(v.X)}, {N(v.Y)}, {N(v.Z)}", Vector4 v => $"{N(v.X)}, {N(v.Y)}, {N(v.Z)}, {N(v.W)}", Color c => Show((Vector4)c),
            Quaternion q => Show(Transform.ToEulerDegrees(q)), Entity e => e.Name, Component c => $"{c.GetType().Name} on {c.Entity?.Name}",
            IEnumerable list => string.Join(", ", list.Cast<object?>().Take(8).Select(Show)),
            IFormattable f => f.ToString(null, CultureInfo.InvariantCulture), _ => value.ToString() ?? "",
        };
    }
}
