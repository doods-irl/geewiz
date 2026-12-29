using System.Collections;
using System.Reflection;
using System.Text.Json;
using Geewiz.Core;

namespace Geewiz;

/// <summary>
/// Saves and loads the values of script and data asset fields that System.Text.Json can't do on its own: the project's own classes (their fields
/// of any visibility, like a script's), objects in the scene and their components, and lists of those. A field that can hold more than one class (an abstract
/// class, or one the project extends) is saved with a "$type" naming the class of each value, so a list of gun actions comes back as the
/// same Recoil, Spawn Object, … it was saved with. Everything else goes through System.Text.Json as before.
/// </summary>
static class ValueJson
{
    public const string TypeKey = "$type";
    const int MaxDepth = 32;

    [ThreadStatic] static int _depth;
    [ThreadStatic] static HashSet<object>? _writing;

    /// <summary>Raised when objects hold each other in a loop; the whole field they are in is left out of the file.</summary>
    public sealed class CycleException() : JsonException("These objects hold each other in a loop, so they can't be saved.");

    /// <summary>Entity references waiting for their targets (resolved after a scene is loaded).</summary>
    [ThreadStatic] static List<Action<Scene>>? _pending;

    /// <summary>What this thread has read but not yet pointed at a scene's objects, handed over to the thread that will.</summary>
    internal static List<Action<Scene>>? TakePending()
    {
        var taken = _pending is { Count: > 0 } ? _pending : null;
        _pending = null;
        return taken;
    }

    internal static void Adopt(List<Action<Scene>> references) => (_pending ??= []).AddRange(references);

    public static void ResolveAll(Scene scene)
    {
        if (_pending is not { Count: > 0 } pending) return;
        var work = pending.ToList();
        pending.Clear();
        foreach (var resolve in work) resolve(scene);
    }

    public static void Defer(Action<Scene> resolve) => (_pending ??= []).Add(resolve);

    /// <summary>Whether this type points at something in the scene (an object, or a component of one), which can only be found once the scene has loaded.</summary>
    static bool IsLink(Type type) => type == typeof(Entity) || ComponentReferences.IsReference(type);

    /// <summary>Whether values of this type need more than System.Text.Json: the project's classes, scene objects, their components, and lists of them.</summary>
    public static bool NeedsCustom(Type type)
    {
        if (IsLink(type) || type == typeof(object) || ScriptTypes.IsUserType(type)) return true; // object: a field that says what it accepts (see AcceptsAttribute)
        return ElementTypeOf(type) is { } element && NeedsCustom(element);
    }

    /// <summary>The item type of a list or array, or null if the type isn't one (strings are not lists).</summary>
    public static Type? ElementTypeOf(Type type)
    {
        if (type == typeof(string)) return null;
        if (type.IsArray) return type.GetElementType();
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>)) return type.GetGenericArguments()[0];
        return null;
    }

    // ---------------------------------------------------------------- copying

    /// <summary>
    /// A copy of a value of the project's classes with its own copies of everything inside it (lists and objects within), so changing the copy
    /// leaves the original alone. Scene objects are shared, not copied. Curves and gradients are cloned; anything else is assigned as it is.
    /// </summary>
    public static object? DeepCopy(object? value, int depth = 0)
    {
        if (value is null || depth > MaxDepth) return value;
        var type = value.GetType();
        if (value is Entity or Component or string || type.IsValueType) return value;
        if (value is Curve curve) return curve.Clone();
        if (value is Gradient gradient) return gradient.Clone();
        if (value is IList list && ElementTypeOf(type) is { } element)
        {
            if (type.IsArray)
            {
                var array = Array.CreateInstance(element, list.Count);
                for (var i = 0; i < list.Count; i++) array.SetValue(DeepCopy(list[i], depth + 1), i);
                return array;
            }
            var copy = (IList)Activator.CreateInstance(type)!;
            foreach (var item in list) copy.Add(DeepCopy(item, depth + 1));
            return copy;
        }
        if (!ScriptTypes.IsUserType(type)) return value;
        var clone = Activator.CreateInstance(type, nonPublic: true)!;
        foreach (var field in ScriptTypes.Fields(type)) field.SetValue(clone, DeepCopy(field.GetValue(value), depth + 1));
        return clone;
    }

    // ---------------------------------------------------------------- writing

    public static void Write(Utf8JsonWriter writer, object? value, Type declared, JsonSerializerOptions options)
    {
        if (value is null) { writer.WriteNullValue(); return; }
        if (declared == typeof(Entity) || value is Entity)
        {
            if (value is Entity entity) writer.WriteStringValue(entity.Id.ToString()); else writer.WriteNullValue();
            return;
        }
        if (ComponentReferences.IsReference(declared)) { ComponentReferences.Write(writer, value, declared); return; }
        if (ElementTypeOf(declared) is { } element && NeedsCustom(element) && value is IList list)
        {
            writer.WriteStartArray();
            foreach (var item in list) Write(writer, item, element, options);
            writer.WriteEndArray();
            return;
        }
        if (ScriptTypes.IsUserType(declared) || ScriptTypes.IsUserType(value.GetType()))
        {
            _writing ??= new HashSet<object>(ReferenceEqualityComparer.Instance);
            if (!_writing.Add(value) || _depth + 1 > MaxDepth) throw new CycleException();
            _depth++;
            try
            {
                writer.WriteStartObject();
                var actual = value.GetType();
                if (ScriptTypes.IsPolymorphic(declared) || actual != declared) writer.WriteString(TypeKey, actual.Name);
                ComponentConverter.WriteFields(writer, value, options);
                writer.WriteEndObject();
            }
            finally { _depth--; _writing.Remove(value); }
            return;
        }
        JsonSerializer.SerializeToElement(value, declared, options).WriteTo(writer);
    }

    // ---------------------------------------------------------------- reading

    /// <summary>
    /// Reads a value of <paramref name="declared"/> type. Entity references are filled in once the scene has loaded, through <paramref name="place"/>
    /// (null for an entity or component field, which the caller sets).
    /// </summary>
    public static object? Read(JsonElement json, Type declared, JsonSerializerOptions options, string where = "")
    {
        if (json.ValueKind == JsonValueKind.Null) return null;
        if (IsLink(declared)) return null; // set by the caller, who knows where it goes (see ReadEntity)

        if (ElementTypeOf(declared) is { } element && NeedsCustom(element))
        {
            if (json.ValueKind != JsonValueKind.Array) throw new JsonException("expected a list");
            var items = new List<object?>();
            var index = 0;
            foreach (var entry in json.EnumerateArray())
            {
                var slot = items.Count;
                try
                {
                    if (element == typeof(Entity))
                    {
                        items.Add(null);
                        if (entry.ValueKind == JsonValueKind.String && Guid.TryParse(entry.GetString(), out var id))
                            Defer(scene => SetItem(items, slot, scene.Find(id)));
                    }
                    else if (IsLink(element))
                    {
                        items.Add(null);
                        if (ComponentReferences.Read(entry, element) is { } find) Defer(scene => SetItem(items, slot, find(scene)));
                    }
                    else items.Add(Read(entry, element, options, $"{where}[{index}]"));
                }
                catch (JsonException e)
                {
                    Log.Warning($"{where}[{index}]: couldn't read this item ({e.Message}); leaving it out.");
                }
                index++;
            }
            var built = Build(declared, element, items);
            if (IsLink(element)) Defer(_ => { var into = (IList)built; for (var i = 0; i < items.Count && i < into.Count; i++) into[i] = items[i]; });
            return built;
        }

        if (declared == typeof(object) && !(json.ValueKind == JsonValueKind.Object && json.TryGetProperty(TypeKey, out _)))
            return json.Deserialize(declared, options); // an object field holding something that isn't one of the project's classes: as before

        if (ScriptTypes.IsUserType(declared) || declared == typeof(object))
        {
            if (json.ValueKind != JsonValueKind.Object) throw new JsonException("expected an object");
            var type = declared;
            if (json.TryGetProperty(TypeKey, out var name) && name.ValueKind == JsonValueKind.String)
                type = ScriptTypes.FindDerived(name.GetString() ?? "", declared) ?? throw new JsonException($"there's no class called \"{name.GetString()}\" that fits here any more");
            else if (declared.IsAbstract || declared.IsInterface || declared == typeof(object))
                throw new JsonException("it doesn't say which class it is");

            if (++_depth > MaxDepth) { _depth--; throw new JsonException("nested too deeply"); }
            try
            {
                object instance;
                try { instance = Activator.CreateInstance(type, nonPublic: true)!; }
                catch (MissingMethodException) { throw new JsonException($"{type.Name} needs a constructor with no parameters"); }
                ComponentConverter.ReadFields(instance, json, options);
                return instance;
            }
            finally { _depth--; }
        }

        return json.Deserialize(declared, options);
    }

    static void SetItem(List<object?> items, int slot, object? value)
    {
        if (slot < items.Count) items[slot] = value;
    }

    /// <summary>A list or array of the right type holding <paramref name="items"/> .</summary>
    internal static object Build(Type declared, Type element, List<object?> items)
    {
        if (declared.IsArray)
        {
            var array = Array.CreateInstance(element, items.Count);
            for (var i = 0; i < items.Count; i++) array.SetValue(items[i], i);
            return array;
        }
        var list = (IList)Activator.CreateInstance(declared)!;
        foreach (var item in items) list.Add(item);
        return list;
    }
}
