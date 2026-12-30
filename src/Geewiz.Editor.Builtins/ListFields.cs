using System.Collections;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Geewiz.Editor.Builtins;

/// <summary>
/// Lists of things in the Inspector: an orderable list with a + at its corner, each item opening to show its own fields. A field that holds
/// the project's own classes (a <c>List&lt;GunAction&gt;</c>, a <c>GunAction[]</c>, a single <c>Tuning</c>) gets this automatically. If the type can
/// stand for several classes (an abstract class the project extends, say), + offers a menu of them and each item says which it is; the items
/// can be dragged (or moved with the arrows) to reorder them, copied, and removed, and every change is one undo step. Lists of numbers, text,
/// enums, objects in the scene and their components show one field per item.
/// </summary>
public sealed partial class MemberEditor
{
    const string ItemDragKind = "geewiz.list.item";

    // ---------------------------------------------------------------- which fields

    static Type? ElementOf(Type type) =>
        type == typeof(string) ? null
        : type.IsArray ? type.GetElementType()
        : type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>) ? type.GetGenericArguments()[0]
        : null;

    /// <summary>Whether a list's items can be edited here, and as what: items of the project's own classes show their fields; simple values show one field each.</summary>
    static bool CanEditItems(Type element) =>
        ReflectionInspector.IsSimple(element) || ReflectionInspector.IsStructured(element);

    /// <summary>The classes a field says it accepts with [Accepts(...)], in the order given (those that fit the field's type and can be made), or null if it doesn't say.</summary>
    static Type[]? AcceptedBy(InspectorMember member, Type? element)
    {
        if (member.Member.GetCustomAttribute<AcceptsAttribute>() is not { } attribute || element is null) return null;
        var types = attribute.Types.Where(t => t is { IsClass: true, IsAbstract: false } && element.IsAssignableFrom(t)).Distinct().ToArray();
        return types.Length > 0 ? types : null;
    }

    /// <summary>The classes that can be added to a list of <paramref name="element"/>: what the field accepts, if it says; else everything that fits, for a base class the project extends; the class itself otherwise.</summary>
    static IReadOnlyList<Type> AddableTypes(Type element, Type[]? accepts = null)
    {
        if (accepts is not null) return accepts;
        if (ScriptTypes.IsUserType(element)) return ScriptTypes.DerivedTypes(element);
        return element.IsClass && !element.IsAbstract && element != typeof(string) && ReflectionInspector.IsStructured(element) ? [element] : [];
    }

    /// <summary>A new item: an instance of <paramref name="type"/> for classes, the default for simple values.</summary>
    static object? NewItem(Type type, Type element)
    {
        if (ReflectionInspector.IsStructured(type))
            return ScriptTypes.IsUserType(type) ? ScriptTypes.CreateUser(type) : Activator.CreateInstance(type, nonPublic: true);
        if (element == typeof(string)) return "";
        if (element == typeof(Curve)) return Curve.Linear(0, 1);
        if (element == typeof(Gradient)) return Gradient.Fade(Vector4.One, new Vector4(1, 1, 1, 0));
        if (element.IsValueType) return Activator.CreateInstance(element);
        return null;
    }

    /// <summary>
    /// Draws a field that is a list, an array or a single object of the project's classes with the structured editor. Returns false for any other
    /// field, which the caller draws as usual.
    /// </summary>
    bool DrawStructured(Gui gui, IEditorContext editor, object target, InspectorMember member, string label, object? raw)
    {
        var elementType = ElementOf(member.Type);
        var accepts = AcceptedBy(member, elementType ?? member.Type);
        if (elementType is not null && (accepts is not null || CanEditItems(elementType)))
        {
            DrawList(gui, editor, target, member, label, elementType, raw as IList, accepts);
            return true;
        }
        if (accepts is not null || (ScriptTypes.IsUserType(member.Type) && member.Type != typeof(string)))
        {
            DrawObject(gui, editor, target, member, label, raw, accepts);
            return true;
        }
        return false;
    }

    // ---------------------------------------------------------------- a list

    enum Op { None, Remove, Duplicate, Move, Add }

    sealed record Pending(Op Op, int Index = -1, int To = -1, Type? Type = null);

    void DrawList(Gui gui, IEditorContext editor, object target, InspectorMember member, string label, Type element, IList? list, Type[]? accepts)
    {
        if (label.StartsWith("##", StringComparison.Ordinal)) label = member.Label; // a hidden label (a cell of a layout table) still needs a heading
        var items = list?.Cast<object?>().ToList() ?? [];
        var types = AddableTypes(element, accepts);
        var simple = accepts is null && ReflectionInspector.IsSimple(element);
        var polymorphic = accepts is not null ? accepts.Length > 1 : ScriptTypes.IsPolymorphic(element);
        var key = $"{RuntimeHelpers.GetHashCode(target)}.{member.Name}";
        var popup = $"##add.{key}";
        Pending pending = new(Op.None);

        bool open;
        using (gui.Bold()) open = gui.TreeNode($"{label} ({items.Count})##list", defaultOpen: true);
        var canAdd = simple || types.Count > 0;
        if (canAdd && gui.RowButton("add", RowIcon.Add))
        {
            if (simple || types.Count == 1 || !polymorphic) pending = new Pending(Op.Add, Type: simple ? element : types[0]);
            else gui.OpenPopup(popup);
        }
        if (canAdd) gui.Tooltip(types.Count > 1 && !simple ? "Add an item: choose which" : "Add an item");
        if (gui.Popup(popup))
        {
            foreach (var type in types)
                if (gui.MenuItem(ScriptTypes.DisplayName(type))) pending = new Pending(Op.Add, Type: type);
            gui.EndContextMenu();
        }

        if (open)
        {
            if (items.Count == 0)
                gui.Text(target is Component script && ComponentReferences.FoundFor(script, member.Member) is { Count: > 0 } found ? $"Fills itself when the game starts: {string.Join(", ", found.Select(AssetSlots.NameOf))}."
                    : canAdd ? "Empty. Use + to add one." : $"Empty, and nothing can be added: no class extends {element.Name} yet.", canAdd ? TextTone.Muted : TextTone.Warning);

            for (var i = 0; i < items.Count; i++)
            {
                var found = simple ? DrawSimpleRow(gui, editor, member, list!, element, i, items.Count) : DrawItemRow(gui, editor, items[i], element, i, items.Count, key);
                if (found.Op != Op.None) pending = found;
            }
            gui.TreePop();
        }

        if (pending.Op != Op.None) Apply(editor, target, member, element, items, pending);
    }

    /// <summary>One item of a list of simple values: a field for the value, and a button to take it out; right-click for the rest.</summary>
    Pending DrawSimpleRow(Gui gui, IEditorContext editor, InspectorMember of, IList list, Type element, int index, int count)
    {
        var pending = new Pending(Op.None);
        using var id = gui.Id(index);
        var holder = new InspectorMember($"[{index}]", element, list.GetType().GetProperty("Item") ?? typeof(List<object>).GetProperty("Item")!, true)
        {
            Label = $"Element {index + 1}",
            Getter = _ => list[index],
            Setter = (_, value) => list[index] = value,
            IsPicture = of.IsPicture, IsPrefab = of.IsPrefab, IsSound = of.IsSound,
        };
        gui.NextItemWidth(-28);
        Draw(gui, editor, list, holder, $"Element {index + 1}");
        if (gui.RowButton("remove", RowIcon.Remove)) pending = new Pending(Op.Remove, index);
        gui.Tooltip("Remove");

        if (gui.ContextMenu($"##element{index}"))
        {
            if (gui.MenuItem("Move Up", index > 0)) pending = new Pending(Op.Move, index, index - 1);
            if (gui.MenuItem("Move Down", index < count - 1)) pending = new Pending(Op.Move, index, index + 1);
            if (gui.MenuItem("Duplicate")) pending = new Pending(Op.Duplicate, index);
            if (gui.MenuItem("Remove")) pending = new Pending(Op.Remove, index);
            gui.EndContextMenu();
        }
        return pending;
    }

    /// <summary>One item of a list of classes: its name (and a summary, if the class gives one) as a foldout with its fields inside, and the buttons.</summary>
    Pending DrawItemRow(Gui gui, IEditorContext editor, object? item, Type element, int index, int count, string key)
    {
        var pending = new Pending(Op.None);
        using var id = gui.Id(item is null ? index : RuntimeHelpers.GetHashCode(item)); // follows the item, so a foldout stays with it when it moves
        var title = $"{index + 1}   {TitleOf(item)}";
        var members = item is null ? [] : ReflectionInspector.Members(item.GetType());
        var open = gui.TreeNode($"{title}##item", defaultOpen: true, leaf: members.Count == 0);

        // Dragging a row onto another moves it (the buttons and the right-click menu do the same).
        gui.DragSource(ItemDragKind, $"{key}:{index}", title);
        if (gui.DropTarget(ItemDragKind, out var placement) is { } payload && payload.StartsWith(key + ":", StringComparison.Ordinal) && int.TryParse(payload[(key.Length + 1)..], out var from))
        {
            var to = placement == DropPlacement.After ? index + 1 : index;
            if (from < to) to--;
            if (from != to) pending = new Pending(Op.Move, from, Math.Clamp(to, 0, count - 1));
        }

        if (gui.RowButton("remove", RowIcon.Remove, 0)) pending = new Pending(Op.Remove, index);
        gui.Tooltip("Remove");
        if (index < count - 1 && gui.RowButton("down", RowIcon.Down, 1)) pending = new Pending(Op.Move, index, index + 1);
        if (index < count - 1) gui.Tooltip("Move down");
        if (index > 0 && gui.RowButton("up", RowIcon.Up, index < count - 1 ? 2 : 1)) pending = new Pending(Op.Move, index, index - 1);
        if (index > 0) gui.Tooltip("Move up");

        if (gui.ContextMenu($"##itemmenu"))
        {
            if (gui.MenuItem("Duplicate", item is not null)) pending = new Pending(Op.Duplicate, index);
            if (gui.MenuItem("Move Up", index > 0)) pending = new Pending(Op.Move, index, index - 1);
            if (gui.MenuItem("Move Down", index < count - 1)) pending = new Pending(Op.Move, index, index + 1);
            if (gui.MenuItem("Remove")) pending = new Pending(Op.Remove, index);
            gui.EndContextMenu();
        }

        if (open)
        {
            if (item is not null)
                using (gui.Indent()) foreach (var field in members) Draw(gui, editor, item, field);
            gui.TreePop();
        }
        return pending;
    }

    /// <summary>"Recoil", or "Recoil · 2.5 over 0.1s" if the class says how to describe itself (it overrides ToString).</summary>
    static string TitleOf(object? item)
    {
        if (item is null) return "(empty)";
        var type = item.GetType();
        var name = ScriptTypes.IsUserType(type) ? ScriptTypes.DisplayName(type) : ReflectionInspector.Pretty(type.Name);
        try
        {
            var describe = type.GetMethod(nameof(ToString), Type.EmptyTypes);
            if (describe is not null && describe.DeclaringType != typeof(object) && describe.DeclaringType != typeof(ValueType) && item.ToString() is { Length: > 0 } text)
                return $"{name} · {(text.Length > 20 ? text[..20] + "…" : text)}"; // short, so it stays clear of the row's buttons
        }
        catch (Exception e) when (e is TargetInvocationException or NullReferenceException or InvalidOperationException) { }
        return name;
    }

    // ---------------------------------------------------------------- changing a list

    void Apply(IEditorContext editor, object target, InspectorMember member, Type element, List<object?> items, Pending pending)
    {
        var after = items.ToList();
        string name;
        switch (pending.Op)
        {
            case Op.Add:
                var made = NewItem(pending.Type!, element);
                if (made is null && !ReflectionInspector.IsSimple(element) && ReflectionInspector.IsStructured(element)) return; // couldn't be made
                after.Add(made);
                name = "Add Item";
                break;
            case Op.Remove:
                if (pending.Index < 0 || pending.Index >= after.Count) return;
                after.RemoveAt(pending.Index);
                name = "Remove Item";
                break;
            case Op.Duplicate:
                if (pending.Index < 0 || pending.Index >= after.Count) return;
                after.Insert(pending.Index + 1, ScriptTypes.DeepCopy(after[pending.Index]));
                name = "Duplicate Item";
                break;
            case Op.Move:
                if (pending.Index < 0 || pending.Index >= after.Count || pending.To < 0 || pending.To >= after.Count || pending.Index == pending.To) return;
                var moved = after[pending.Index];
                after.RemoveAt(pending.Index);
                after.Insert(pending.To, moved);
                name = "Reorder Items";
                break;
            default:
                return;
        }
        ReplaceList(editor, target, member, element, items, after, name);
    }

    /// <summary>Swaps the field's list for a new one holding <paramref name="after"/> (the old one is kept for undo), as one undo step.</summary>
    static void ReplaceList(IEditorContext editor, object target, InspectorMember member, Type element, List<object?> before, List<object?> after, string name)
    {
        var old = member.GetValue(target);
        var next = Build(member.Type, element, after);
        member.SetValue(target, next);
        editor.Undo.Record(member.Setter is null
            ? new MemberEdit(target, member.Member, old, next, name)
            : new UndoableAction(name, () => member.SetValue(target, next), () => member.SetValue(target, old)));
        editor.Undo.BreakMerge();
        editor.Scenes.MarkDirty();
    }

    /// <summary>A list or array of the field's type holding <paramref name="items"/>.</summary>
    static object Build(Type fieldType, Type element, List<object?> items)
    {
        if (fieldType.IsArray)
        {
            var array = Array.CreateInstance(element, items.Count);
            for (var i = 0; i < items.Count; i++) array.SetValue(items[i], i);
            return array;
        }
        var list = (IList)Activator.CreateInstance(fieldType)!;
        foreach (var item in items) list.Add(item);
        return list;
    }

    // ---------------------------------------------------------------- a single object

    /// <summary>A field holding one object of the project's classes: a foldout of its fields, or "None" with + to make one (a menu of the classes that fit, for a base class).</summary>
    void DrawObject(Gui gui, IEditorContext editor, object target, InspectorMember member, string label, object? value, Type[]? accepts)
    {
        if (label.StartsWith("##", StringComparison.Ordinal)) label = member.Label;
        IReadOnlyList<Type> types = accepts ?? ScriptTypes.DerivedTypes(member.Type);
        var polymorphic = accepts is not null ? accepts.Length > 1 : ScriptTypes.IsPolymorphic(member.Type);
        var key = $"{RuntimeHelpers.GetHashCode(target)}.{member.Name}";
        var popup = $"##make.{key}";
        Type? make = null;
        var remove = false;

        bool open;
        using (gui.Bold()) open = gui.TreeNode(value is null ? $"{label}: None##object" : polymorphic ? $"{label}: {TitleOf(value)}##object" : $"{label}##object", defaultOpen: true, leaf: value is null || ReflectionInspector.Members(value.GetType()).Count == 0);
        if (value is null)
        {
            if (types.Count > 0 && gui.RowButton("add", RowIcon.Add))
            {
                if (types.Count == 1 || !polymorphic) make = types[0];
                else gui.OpenPopup(popup);
            }
            if (types.Count > 0) gui.Tooltip(types.Count > 1 ? "Create one: choose which" : "Create one");
            if (gui.Popup(popup))
            {
                foreach (var type in types)
                    if (gui.MenuItem(ScriptTypes.DisplayName(type))) make = type;
                gui.EndContextMenu();
            }
        }
        else
        {
            remove = gui.RowButton("remove", RowIcon.Remove);
            gui.Tooltip("Remove");
        }

        if (open)
        {
            if (value is not null)
                using (gui.Indent()) foreach (var field in ReflectionInspector.Members(value.GetType())) Draw(gui, editor, value, field);
            gui.TreePop();
        }

        if (make is not null && ScriptTypes.CreateUser(make) is { } created) SetObject(editor, target, member, value, created, "Create " + ScriptTypes.DisplayName(make));
        else if (remove) SetObject(editor, target, member, value, null, "Remove " + label);
    }

    static void SetObject(IEditorContext editor, object target, InspectorMember member, object? before, object? after, string name)
    {
        member.SetValue(target, after);
        editor.Undo.Record(member.Setter is null
            ? new MemberEdit(target, member.Member, before, after, name)
            : new UndoableAction(name, () => member.SetValue(target, after), () => member.SetValue(target, before)));
        editor.Undo.BreakMerge();
        editor.Scenes.MarkDirty();
    }
}
