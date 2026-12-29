using System.Collections;
using System.Collections.Concurrent;
using System.Reflection;
using Geewiz.Core;

namespace Geewiz.Editor.Builtins;

/// <summary>
/// What the Odin-style attributes ask of an object: whether a member is shown or editable ([ShowIf], [HideIf], [EnableIf], [DisableIf]), whether a value
/// counts as empty ([Required]), calling [OnChanged] methods, and finding [Button] methods. Members are looked up by name, public or not, on the object's
/// class and the classes it comes from.
/// </summary>
public static class InspectorConditions
{
    const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.FlattenHierarchy;

    /// <summary>Shown unless a [ShowIf] fails or a [HideIf] holds.</summary>
    public static bool Shown(object target, IReadOnlyList<InspectorConditionAttribute> conditions)
    {
        foreach (var c in conditions)
        {
            if (c is ShowIfAttribute && !Holds(target, c.Member, c.Value, c.Compares)) return false;
            if (c is HideIfAttribute && Holds(target, c.Member, c.Value, c.Compares)) return false;
        }
        return true;
    }

    /// <summary>Editable unless an [EnableIf] fails or a [DisableIf] holds.</summary>
    public static bool Enabled(object target, IReadOnlyList<InspectorConditionAttribute> conditions)
    {
        foreach (var c in conditions)
        {
            if (c is EnableIfAttribute && !Holds(target, c.Member, c.Value, c.Compares)) return false;
            if (c is DisableIfAttribute && Holds(target, c.Member, c.Value, c.Compares)) return false;
        }
        return true;
    }

    /// <summary>
    /// Whether member <paramref name="name"/> of <paramref name="target"/> equals <paramref name="value"/> (when <paramref name="compares"/>), or else is "on": true, not
    /// null, not empty, not zero. A member that isn't there counts as on (so a typo shows the field rather than hiding it), and is reported once.
    /// </summary>
    public static bool Holds(object target, string name, object? value, bool compares)
    {
        if (!TryRead(target, name, out var read)) return true;
        if (!compares) return IsOn(read);
        if (Equals(read, value)) return true;
        // An enum against its number, or numbers of different kinds (an int field against 2.0).
        try
        {
            if (read is Enum || value is Enum) return read != null && value != null && Convert.ToInt64(read) == Convert.ToInt64(value);
            if (read is IConvertible && value is IConvertible && IsNumber(read) && IsNumber(value)) return Convert.ToDouble(read) == Convert.ToDouble(value);
        }
        catch (Exception e) when (e is InvalidCastException or FormatException or OverflowException) { }
        return false;
    }

    static bool IsNumber(object o) => o is sbyte or byte or short or ushort or int or uint or long or ulong or float or double or decimal;

    static bool IsOn(object? value) => value switch
    {
        null => false,
        bool b => b,
        string s => s.Length > 0,
        ICollection c => c.Count > 0,
        _ when IsNumber(value) => Convert.ToDouble(value) != 0,
        _ => true,
    };

    /// <summary>What [Required] warns about: no object (or a component that isn't in the scene any more), no text, an empty list. (Numbers and false are values, not empty.)</summary>
    public static bool IsEmpty(object? value) => value switch
    {
        null => true,
        string s => string.IsNullOrWhiteSpace(s),
        ICollection c => c.Count == 0,
        Component c => ComponentReferences.IsGone(c),
        _ => false,
    };

    /// <summary>Whether a [Required] member has nothing in it, and won't have by the time the game starts (see <see cref="FromSelfAttribute"/>).</summary>
    public static bool IsMissing(object target, InspectorMember member, object? value) =>
        IsEmpty(value) && !(target is Component component && ComponentReferences.FoundFor(component, member.Member).Count > 0);

    static readonly ConcurrentDictionary<(Type, string), byte> Reported = new();

    static bool TryRead(object target, string name, out object? value)
    {
        value = null;
        var type = target.GetType();
        try
        {
            for (var t = type; t != null; t = t.BaseType)
            {
                const BindingFlags here = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
                if (t.GetField(name, here) is { } field) { value = field.GetValue(field.IsStatic ? null : target); return true; }
                if (t.GetProperty(name, here) is { GetMethod: not null } property && property.GetIndexParameters().Length == 0)
                {
                    value = property.GetValue(target);
                    return true;
                }
                if (t.GetMethods(here).FirstOrDefault(m => m.Name == name && m.GetParameters().Length == 0 && m.ReturnType != typeof(void)) is { } method)
                {
                    value = method.Invoke(method.IsStatic ? null : target, null);
                    return true;
                }
            }
        }
        catch (Exception e)
        {
            if (Reported.TryAdd((type, name + "!"), 0)) Log.Warning($"Inspector: reading {type.Name}.{name} for a condition failed: {(e.InnerException ?? e).Message}");
            return false;
        }
        if (Reported.TryAdd((type, name), 0)) Log.Warning($"Inspector: {type.Name} has no field, property or method \"{name}\" for a [ShowIf]/[HideIf]/[EnableIf]/[DisableIf]/[InfoBox] to read.");
        return false;
    }

    /// <summary>Calls [OnChanged]'s method on <paramref name="target"/>: with the new value if it takes one, else with nothing.</summary>
    public static void CallChanged(object target, string name, object? value)
    {
        var type = target.GetType();
        var methods = type.GetMethods(Any).Where(m => m.Name == name).ToList();
        var method = methods.FirstOrDefault(m => m.GetParameters() is [var p] && (value == null ? !p.ParameterType.IsValueType : p.ParameterType.IsInstanceOfType(value)))
                     ?? methods.FirstOrDefault(m => m.GetParameters().Length == 0);
        if (method == null)
        {
            if (Reported.TryAdd((type, "changed:" + name), 0)) Log.Warning($"Inspector: {type.Name} has no method \"{name}\" (with no parameters, or one for the new value) for [OnChanged].");
            return;
        }
        Invoke(target, method, method.GetParameters().Length == 1 ? [value] : null);
    }

    static readonly ConcurrentDictionary<Type, IReadOnlyList<(MethodInfo Method, string Label)>> ButtonCache = new();

    /// <summary>The [Button] methods of a class (no parameters), in the order they're written, with what each button says.</summary>
    public static IReadOnlyList<(MethodInfo Method, string Label)> Buttons(Type type) => ButtonCache.GetOrAdd(type, static t =>
    [
        .. t.GetMethods(Any)
            .Where(m => m.GetCustomAttribute<ButtonAttribute>() != null && m.GetParameters().Length == 0 && !m.IsGenericMethodDefinition)
            .OrderBy(m => m.MetadataToken)
            .Select(m => (m, m.GetCustomAttribute<ButtonAttribute>()!.Label ?? ReflectionInspector.Pretty(m.Name))),
    ]);

    /// <summary>Runs a [Button] method; a failure is logged, not thrown into the Inspector.</summary>
    public static void Run(object target, MethodInfo method) => Invoke(target, method, null);

    static void Invoke(object target, MethodInfo method, object?[]? arguments)
    {
        try { method.Invoke(method.IsStatic ? null : target, arguments); }
        catch (TargetInvocationException e) { Log.Error($"{target.GetType().Name}.{method.Name}() failed: {e.InnerException?.Message ?? e.Message}"); }
        catch (Exception e) when (e is ArgumentException or TargetParameterCountException or MethodAccessException)
        {
            Log.Error($"{target.GetType().Name}.{method.Name}() couldn't be called: {e.Message}");
        }
    }
}
