using System.Numerics;

namespace Geewiz.Editor.Builtins;

/// <summary>Batch operations on the current selection. The active object is last.</summary>
public sealed class SelectionTools
{
    string _filter = "", _kind = "";
    int _slot, _lineAxis;

    public static void Change(IEditorContext editor, IReadOnlyList<Entity> objects, Type type, int slot, bool add)
    {
        if (editor.PlayMode.State != PlayState.Editing || slot < 0) return;
        var changes = new List<(Entity Owner, Component Part)>();
        foreach (var e in objects.Distinct().Where(e => e.Scene == editor.Scenes.Active))
        {
            var parts = e.Components.Where(c => c.GetType() == type).ToArray();
            if (add && parts.Length == slot && EntityInspector.AddableComponents(e).Contains(type))
                changes.Add((e, EntityInspector.NewComponent(e, type)));
            if (!add && slot < parts.Length && type != typeof(PrefabInstance) && type != typeof(MissingScript))
                changes.Add((e, parts[slot]));
        }
        if (changes.Count == 0) return;
        using var group = editor.Undo.BeginGroup($"{(add ? "Add" : "Remove")} {type.Name} on {changes.Count} objects");
        foreach (var (owner, part) in changes)
            if (add) editor.Scenes.AddComponent(owner, part);
            else editor.Scenes.RemoveComponent(owner, part);
    }

    static IEnumerable<Component> Matching(IEnumerable<Entity> objects, Type type, int slot) =>
        objects.Distinct().Select(e => e.Components.Where(c => c.GetType() == type).ElementAtOrDefault(slot)).OfType<Component>();

    public static void SetEnabled(IEditorContext editor, IEnumerable<Entity> objects, Type type, int slot, bool enabled)
    {
        if (editor.PlayMode.State != PlayState.Editing || slot < 0 || type == typeof(PrefabInstance) || type == typeof(MissingScript)) return;
        var parts = Matching(objects.Where(e => e.Scene == editor.Scenes.Active), type, slot)
            .Where(c => c.Enabled != enabled).ToArray();
        if (parts.Length == 0) return;
        using var group = editor.Undo.BeginGroup($"{(enabled ? "Enable" : "Disable")} {type.Name} on {parts.Length} objects");
        foreach (var part in parts) EntityInspector.SetEnabled(editor, part, enabled, type.Name);
    }

    public static void Align(IEditorContext editor, IReadOnlyList<Entity> objects, int axis)
    {
        if (objects.Count < 2 || axis is < 0 or > 2 || editor.PlayMode.State != PlayState.Editing) return;
        var target = objects[^1].Transform.WorldPosition()[axis];
        static int Depth(Entity e) { int n = 0; for (var p = e.Parent; p != null; p = p.Parent) n++; return n; }
        var before = objects.Distinct().OrderBy(Depth).Select(e =>
            (T: e.Transform, Local: e.Transform.Position, World: e.Transform.WorldPosition())).ToArray();
        if (before.All(o => o.World[axis] == target)) return;
        editor.Undo.Execute($"Align world {"XYZ"[axis]}", () =>
        {
            foreach (var o in before)
            {
                var p = o.World;
                p[axis] = target;
                o.T.SetWorldPosition(p);
            }
        }, () => { foreach (var o in before) o.T.Position = o.Local; });
    }

    public void Draw(Gui gui, IEditorContext editor, IReadOnlyList<Entity> objects)
    {
        gui.Paragraph($"Align world position to {objects[^1].Name}", TextTone.Muted);
        for (int axis = 0; axis < 3; axis++)
        {
            if (axis > 0) gui.SameLine();
            if (gui.Button($"Align {"XYZ"[axis]}")) Align(editor, objects, axis);
        }
        gui.Paragraph("Line up the edges of what is drawn", TextTone.Muted);
        gui.NextItemWidth(120);
        gui.Dropdown("##lineAxis", ref _lineAxis, ["Along X", "Along Y (up)", "Along Z"]);
        foreach (var (by, label) in new[] { (LineUpBy.Least, "Low Side"), (LineUpBy.Middle, "Middles"), (LineUpBy.Most, "High Side") })
        {
            gui.SameLine();
            if (gui.Button(label)) Arrange.LineUp(editor, objects, _lineAxis, by);
        }
        using (gui.Disabled(objects.Count < 3))
            if (gui.Button("Space Evenly")) Arrange.SpaceEvenly(editor, objects);
        gui.Tooltip("The same gap between each and the next, the two at the ends staying put (three objects or more)");
        gui.SameLine();
        if (gui.Button("Drop to Ground")) Arrange.Drop(editor, objects, tilt: false);
        gui.Tooltip("Rests each on whatever is under it");
        gui.SearchField("##batchFilter", ref _filter, "Filter components");
        var types = EntityInspector.ComponentTypes.Concat(ScriptTypes.All)
            .Concat(objects.SelectMany(e => e.Components).Where(c => c is not (PrefabInstance or MissingScript)).Select(c => c.GetType()))
            .Distinct().Where(t => t.Name.Contains(_filter.Trim().Replace(" ", ""), StringComparison.OrdinalIgnoreCase))
            .OrderBy(t => t.Name).ToArray();
        if (types.Length == 0) { gui.Text("No matching components."); return; }
        int index = Math.Max(0, Array.FindIndex(types, t => t.FullName == _kind));
        gui.Dropdown("Component", ref index, types.Select(t => t.Name).ToArray());
        var type = types[index];
        if (_kind != type.FullName) { _slot = 0; _kind = type.FullName!; }
        var counts = objects.Select(e => e.Components.Count(c => c.GetType() == type)).ToArray();
        if (type == typeof(Collider) || type == typeof(Joint))
        {
            _slot = Math.Min(_slot, counts.Max());
            gui.Dropdown("Slot", ref _slot, Enumerable.Range(1, counts.Max() + 1).Select(i => $"#{i}").ToArray());
        }
        int present = counts.Count(n => n > _slot);
        int add = objects.Where((e,i) => counts[i] == _slot && EntityInspector.AddableComponents(e).Contains(type)).Count();
        gui.Text($"Present on {present} of {objects.Count}", TextTone.Muted);
        int on = Matching(objects, type, _slot).Count(c => c.Enabled);
        if (on < present && gui.Button($"Enable on {present - on}")) SetEnabled(editor, objects, type, _slot, true);
        if (on > 0 && gui.Button($"Disable on {on}")) SetEnabled(editor, objects, type, _slot, false);
        if (add > 0 && gui.Button($"Add to {add}")) Change(editor, objects, type, _slot, true);
        if (present > 0 && gui.Button($"Remove from {present}")) Change(editor, objects, type, _slot, false);
    }
}
