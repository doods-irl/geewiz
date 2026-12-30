using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace Geewiz;

/// <summary>
/// Fields that hold a component of an object in the scene: <c>public Light scope;</c>, <c>List&lt;Collider&gt; plates;</c> or, by what it does, <c>ILightSource lamp;</c>.
/// They are saved as the id of the object the component is on (with a number after it when that object has several that fit), so they are matched up again
/// after loading, copying and recompiling just as <see cref="Entity"/> fields are.
/// </summary>
public static class ComponentReferences
{
    // ---------------------------------------------------------------- which types

    // Weak keys: types of scripts that have been recompiled don't stay alive here.
    static readonly ConditionalWeakTable<Type, StrongBox<bool>> Interfaces = new();
    static readonly ConditionalWeakTable<Type, FieldInfo[]> Holding = new();
    static readonly ConditionalWeakTable<Type, FieldInfo[]> Filling = new();

    /// <summary>
    /// Whether a field of this type points at a component: a component class (or a base class of some), or an interface that only components implement.
    /// An interface that plain classes implement too holds those instead (see <see cref="ScriptTypes.IsUserType"/>).
    /// </summary>
    public static bool IsReference(Type type)
    {
        if (typeof(Component).IsAssignableFrom(type)) return true;
        return type.IsInterface && !type.IsGenericType && Interfaces.GetValue(type, static t => new(OnlyComponentsImplement(t))).Value;
    }

    /// <summary>Looks in the interface's own assembly, so the answer for a script's interface doesn't change when scripts recompile.</summary>
    static bool OnlyComponentsImplement(Type type)
    {
        if (type.Assembly == typeof(object).Assembly) return false;
        Type?[] all;
        try { all = type.Assembly.GetTypes(); }
        catch (ReflectionTypeLoadException e) { all = e.Types; }
        var classes = all.Where(t => t is { IsClass: true } && type.IsAssignableFrom(t)).ToList();
        return classes.Count > 0 && classes.All(t => typeof(Component).IsAssignableFrom(t));
    }

    /// <summary>A component that isn't in a scene any more (it was removed, or its object was deleted): a field still holding it counts as empty.</summary>
    public static bool IsGone(Component component) => component.Entity?.Scene is null;

    /// <summary>The components of <paramref name="entity"/> a field of <paramref name="type"/> can hold, in the order they are on it.</summary>
    public static IReadOnlyList<Component> Matching(Entity entity, Type type) => [.. entity.Components.Where(type.IsInstanceOfType)];

    // ---------------------------------------------------------------- saving

    /// <summary>The object's id; or <c>[id, n]</c> for the nth other component there that fits the field, since a plain id means the first.</summary>
    internal static void Write(Utf8JsonWriter writer, object? value, Type declared)
    {
        if (value is not Component { Entity: { } entity } component) { writer.WriteNullValue(); return; }
        var index = Matching(entity, declared).ToList().IndexOf(component);
        if (index <= 0) { writer.WriteStringValue(entity.Id.ToString()); return; }
        writer.WriteStartArray();
        writer.WriteStringValue(entity.Id.ToString());
        writer.WriteNumberValue(index);
        writer.WriteEndArray();
    }

    /// <summary>What finds a saved reference in a scene, or null when the value isn't one.</summary>
    internal static Func<Scene, Component?>? Read(JsonElement json, Type declared)
    {
        var index = 0;
        if (json.ValueKind == JsonValueKind.Array)
        {
            if (json.GetArrayLength() != 2 || json[1].ValueKind != JsonValueKind.Number || !json[1].TryGetInt32(out index) || index < 0) return null;
            json = json[0];
        }
        if (json.ValueKind != JsonValueKind.String || !Guid.TryParse(json.GetString(), out var id)) return null;
        return scene => scene.Find(id) is { } entity ? Matching(entity, declared).ElementAtOrDefault(index) : null;
    }

    // ---------------------------------------------------------------- following what happens to the components

    /// <summary>
    /// Passes every component a script's fields hold (in lists and in the project's own classes too) through <paramref name="map"/>, which gives back the
    /// same one to leave it, another to point at that instead, or null to empty the field. One that doesn't fit the field is ignored.
    /// </summary>
    public static void Rewrite(Script script, Func<Component, Component?> map) => Rewrite(script, map, null);

    /// <param name="undo">Gets what puts back each change made.</param>
    static void Rewrite(Script script, Func<Component, Component?> map, List<Action>? undo)
    {
        HashSet<object>? seen = null;
        RewriteFields(script, map, undo, ref seen);
    }

    static void RewriteFields(object holder, Func<Component, Component?> map, List<Action>? undo, ref HashSet<object>? seen)
    {
        foreach (var field in Holding.GetValue(holder.GetType(), static t => [.. ScriptTypes.Fields(t).Where(f => MayHold(f.FieldType))]))
        {
            var value = field.GetValue(holder);
            if (value is null) continue;
            var next = RewriteValue(value, field.FieldType, map, undo, ref seen);
            if (ReferenceEquals(next, value)) continue;
            field.SetValue(holder, next);
            undo?.Add(() => field.SetValue(holder, value));
        }
    }

    static object? RewriteValue(object? value, Type declared, Func<Component, Component?> map, List<Action>? undo, ref HashSet<object>? seen)
    {
        switch (value)
        {
            case null: return null;
            case Component component:
                var next = map(component);
                return next is null || declared.IsInstanceOfType(next) ? next : component;
            case IList list when ValueJson.ElementTypeOf(value.GetType()) is { } element:
                for (var i = 0; i < list.Count; i++)
                {
                    var item = list[i];
                    var changed = RewriteValue(item, element, map, undo, ref seen);
                    if (ReferenceEquals(changed, item)) continue;
                    list[i] = changed;
                    var place = i;
                    undo?.Add(() => { if (place < list.Count) list[place] = item; });
                }
                return value;
            default:
                if (ScriptTypes.IsUserType(value.GetType()) && (seen ??= new(ReferenceEqualityComparer.Instance)).Add(value)) RewriteFields(value, map, undo, ref seen);
                return value;
        }
    }

    /// <summary>Whether a value of this type could be, or have inside it, a component reference (so scripts without any cost nothing to go through).</summary>
    static bool MayHold(Type type)
    {
        if (type == typeof(object) || IsReference(type)) return true;
        if (ValueJson.ElementTypeOf(type) is { } element) return MayHold(element);
        return (type.IsClass || type.IsInterface) && !type.IsArray && !type.IsGenericType && !typeof(Delegate).IsAssignableFrom(type) && !typeof(DataAsset).IsAssignableFrom(type)
            && type.Assembly != typeof(object).Assembly && type.Assembly != typeof(Script).Assembly;
    }

    static IEnumerable<Script> ScriptsIn(Scene scene)
    {
        foreach (var entity in scene.All())
            for (var i = 0; i < entity.Components.Count; i++)
                if (entity.Components[i] is Script script) yield return script;
    }

    /// <summary>Points fields that held <paramref name="old"/> at the component that took its place (it was reset, say).</summary>
    internal static void Redirect(Scene scene, Component old, Component replacement)
    {
        foreach (var script in ScriptsIn(scene)) Rewrite(script, c => c == old ? replacement : c);
    }

    /// <summary>Empties the fields that hold a component <paramref name="gone"/> says yes to, so scripts read null. Returns what puts them back (for undo).</summary>
    internal static Action Forget(Scene scene, Func<Component, bool> gone)
    {
        var restore = new List<Action>();
        foreach (var script in ScriptsIn(scene)) Rewrite(script, c => gone(c) ? null : c, restore);
        return () => { foreach (var put in restore) put(); };
    }

    /// <summary>
    /// After objects were rebuilt under the same ids (a prefab's copies brought up to date): points fields that still hold a component of the old object at the
    /// same one of the new object. Components of objects that are simply gone are left alone, so undoing a delete brings the reference back.
    /// </summary>
    internal static void Repair(Scene scene, bool objects = false)
    {
        Dictionary<Guid, Entity>? byId = null;
        Entity? Now(Entity old)
        {
            if (byId is null)
            {
                byId = [];
                foreach (var entity in scene.All()) byId.TryAdd(entity.Id, entity);
            }
            return byId.GetValueOrDefault(old.Id);
        }
        if (objects)
            foreach (var script in ScriptsIn(scene))
                foreach (var field in ScriptTypes.Fields(script.GetType()))
                    if (field.FieldType == typeof(Entity)) { if (field.GetValue(script) is Entity { Scene: null } old && Now(old) is { } now) field.SetValue(script, now); }
                    else if (ValueJson.ElementTypeOf(field.FieldType) == typeof(Entity) && field.GetValue(script) is IList list)
                        for (var i = 0; i < list.Count; i++)
                            if (list[i] is Entity { Scene: null } one && Now(one) is { } its) list[i] = its;
        foreach (var script in ScriptsIn(scene))
            Rewrite(script, c =>
            {
                if (c.Entity is not { Scene: null } old) return c;
                return Now(old) is { } now ? Counterpart(c, now) ?? c : c;
            });
    }

    /// <summary>The component of <paramref name="copy"/> that stands where <paramref name="component"/> does on its own object: the same kind, and the same one of them.</summary>
    internal static Component? Counterpart(Component component, Entity copy)
    {
        var type = component.GetType();
        var index = component.Entity!.Components.TakeWhile(c => c != component).Count(c => c.GetType() == type);
        return copy.Components.Where(c => c.GetType() == type).ElementAtOrDefault(index);
    }

    // ---------------------------------------------------------------- [FromSelf] and [FromChildren]

    /// <summary>What a [FromSelf] or [FromChildren] field finds on the script's object (never the script itself); empty for any other field.</summary>
    public static IReadOnlyList<Component> FoundFor(Component script, MemberInfo member)
    {
        if (script.Entity is not { } entity || member is not FieldInfo field || field.GetCustomAttribute<FromSelfAttribute>() is not { } from) return [];
        var element = ValueJson.ElementTypeOf(field.FieldType);
        var type = element ?? field.FieldType;
        if (!IsReference(type)) return [];
        var found = (from.Children ? entity.SelfAndDescendants() : [entity]).SelectMany(e => e.Components).Where(c => c != script && type.IsInstanceOfType(c));
        return element is null ? [.. found.Take(1)] : [.. found];
    }

    /// <summary>Fills the script's empty [FromSelf] and [FromChildren] fields. What was chosen in the Inspector, or set by code, stays.</summary>
    public static void Fill(Script script)
    {
        foreach (var field in Filling.GetValue(script.GetType(), static t => [.. ScriptTypes.Fields(t).Where(f => f.IsDefined(typeof(FromSelfAttribute)))]))
        {
            var value = field.GetValue(script);
            if (value is Component held ? !IsGone(held) : value is ICollection { Count: > 0 }) continue;
            var found = FoundFor(script, field);
            if (found.Count == 0) continue;
            field.SetValue(script, ValueJson.ElementTypeOf(field.FieldType) is { } element ? ValueJson.Build(field.FieldType, element, [.. found]) : found[0]);
        }
    }

    internal static void Fill(Entity root)
    {
        foreach (var entity in root.SelfAndDescendants())
            foreach (var script in entity.Components.OfType<Script>()) Fill(script);
    }

    internal static void Fill(Scene scene)
    {
        foreach (var script in ScriptsIn(scene)) Fill(script);
    }
}
