using Geewiz.Core;

namespace Geewiz.Editor.Builtins;

/// <summary>
/// The menu that opens when you right-click a component's title in the Inspector: reset it, take it away, move it up or down,
/// copy its values to another component of the same kind, and (the part that makes the editor yours) edit the Inspector that
/// draws it, which is an ordinary file in the project.
/// </summary>
public static class ComponentMenu
{
    /// <summary>Values copied with Copy Component: the kind it came from (by name, so nothing here keeps a reloaded script alive) and each field.</summary>
    static string? _copiedKind;
    static Dictionary<string, object?> _copied = [];

    /// <summary>What the menu did that changes the list of components, so the Inspector redraws after it.</summary>
    public enum Outcome { None, ListChanged }

    /// <summary>Draws the menu for the title just drawn. Call it from the header's callback.</summary>
    public static Outcome Draw(Gui gui, IEditorContext editor, Entity entity, Component component)
    {
        var outcome = Outcome.None;
        if (!gui.ContextMenu("##componentMenu")) return outcome;
        var type = component.GetType();
        var name = type.Name;
        var index = entity.Components.IndexOf(component);
        var before = Neighbour(entity, index, -1);
        var after = Neighbour(entity, index, +1);

        if (gui.MenuItem("Reset")) Reset(editor, entity, component);
        if (gui.MenuItem("Remove Component"))
        {
            editor.Scenes.RemoveComponent(entity, component);
            outcome = Outcome.ListChanged;
        }
        if (gui.MenuItem("Move Up", enabled: before >= 0)) { Move(editor, entity, component, index, before); outcome = Outcome.ListChanged; }
        if (gui.MenuItem("Move Down", enabled: after >= 0)) { Move(editor, entity, component, index, after); outcome = Outcome.ListChanged; }
        gui.Separator();
        if (gui.MenuItem("Copy Component")) Copy(component);
        if (gui.MenuItem("Paste Component Values", enabled: _copiedKind == name)) Paste(editor, component);

        if (editor.PlayMode.IsPlaying)
        {
            gui.Separator();
            DrawKeep(gui, editor, entity, () => editor.Scenes.KeepPlayComponent(entity, component), $"Keep {name} After Stop");
        }
        DrawPresets(gui, editor, entity, component);
        DrawInspectorItems(gui, editor, type);
        if (component is Script && ScriptFile(editor, name) is { } file)
        {
            gui.Separator();
            if (gui.MenuItem("Edit Script")) editor.Project.OpenInCodeEditor(file);
        }
        gui.EndContextMenu();
        return outcome;
    }

    // ---------------------------------------------------------------- keeping what changed while playing

    /// <summary>
    /// The items for Play mode, where everything is thrown away on Stop: keep this one thing, or all of the object. Shared by the component menus
    /// and the Transform's. <paramref name="keepThis"/> says whether it could be kept.
    /// </summary>
    public static void DrawKeep(Gui gui, IEditorContext editor, Entity entity, Func<bool> keepThis, string thisLabel)
    {
        if (gui.MenuItem(thisLabel)) Report(keepThis(), thisLabel, entity);
        if (gui.MenuItem("Keep Everything on This Object After Stop")) Report(editor.Scenes.KeepPlayObject(entity), "Keep Everything on This Object", entity);
    }

    static void Report(bool kept, string what, Entity entity)
    {
        if (kept) Log.Info($"{what.Replace(" After Stop", "")} ({entity.Name}): it will be in the scene when you stop.");
        else Log.Warning($"Can't keep changes to {entity.Name}: it isn't in the scene being edited (it was made while playing, or the game went to another scene).");
    }

    // ---------------------------------------------------------------- presets

    static void DrawPresets(Gui gui, IEditorContext editor, Entity entity, Component component)
    {
        if (component is Script or MissingScript or PrefabInstance) return;
        if (!gui.Menu("Presets")) return;
        var presets = PresetLibrary.For(editor, component.GetType());
        foreach (var entry in presets)
            if (gui.MenuItem(entry.IsBuiltIn ? entry.Name : $"{entry.Name}  (project)")) PresetLibrary.Apply(editor, entity, component, entry.Preset);
        if (presets.Count > 0) gui.Separator();
        if (gui.MenuItem("Save as Preset", enabled: editor.Project.Root is not null) && PresetLibrary.Save(editor, component) is { } path)
            editor.Selection.Select(new ProjectItem(path));
        gui.EndMenu();
    }

    // ---------------------------------------------------------------- the Inspector's own file

    static void DrawInspectorItems(Gui gui, IEditorContext editor, Type type)
    {
        if (type == typeof(Script) || type.IsSubclassOf(typeof(Script)) || type == typeof(MissingScript) || type == typeof(PrefabInstance)) return;
        var inspectors = editor.Inspectors;
        var own = inspectors.FindOverride(type);
        gui.Separator();
        if (own is null)
        {
            if (gui.MenuItem(inspectors.FindBuiltin(type) is null ? "Create Inspector..." : "Edit Inspector...")) EditInspector(editor, type);
            return;
        }

        if (gui.MenuItem("Edit Inspector...")) EditInspector(editor, type);
        var setAside = inspectors.UsesBuiltin(type);
        if (inspectors.FindBuiltin(type) is not null && gui.MenuItem(setAside ? "Use the Project's Inspector" : "Use the Built-in Inspector")) inspectors.SetUsesBuiltin(type, !setAside);
        if (inspectors.Sources is { } sources && sources.IsOutdated(type) && gui.MenuItem("Update Inspector from Built-in..."))
        {
            if (sources.UpdateCopy(type, out var problem) is { } path) editor.Project.OpenInCodeEditor(path);
            else Log.Warning(problem ?? "Couldn't update the Inspector.");
        }
    }

    /// <summary>Opens the project's Inspector file for a component type, making it from the editor's own first if there isn't one.</summary>
    public static string? EditInspector(IEditorContext editor, Type type)
    {
        if (editor.Inspectors.Sources is not { } sources)
        {
            Log.Warning("Inspectors can't be edited here.");
            return null;
        }
        string? problem = null;
        var path = sources.FileFor(type) ?? sources.CopyBuiltin(type, out problem);
        if (path is null)
        {
            Log.Warning(problem ?? $"Couldn't make an Inspector for {type.Name}.");
            return null;
        }
        editor.Project.OpenInCodeEditor(path);
        return path;
    }

    static string? ScriptFile(IEditorContext editor, string name)
    {
        if (editor.Project.Root is not { } root || !Directory.Exists(Path.Combine(root, "Assets"))) return null;
        return Directory.EnumerateFiles(Path.Combine(root, "Assets"), name + ".cs", SearchOption.AllDirectories).FirstOrDefault();
    }

    // ---------------------------------------------------------------- order

    /// <summary>The index of the visible component next to this one in a direction, or -1.</summary>
    static int Neighbour(Entity entity, int index, int step)
    {
        for (var i = index + step; i >= 0 && i < entity.Components.Count; i += step)
            if (entity.Components[i] is not PrefabInstance) return i;
        return -1;
    }

    static void Move(IEditorContext editor, Entity entity, Component component, int from, int to)
    {
        void Swap(int a, int b)
        {
            (entity.Components[a], entity.Components[b]) = (entity.Components[b], entity.Components[a]);
            editor.Scenes.MarkDirty();
        }
        editor.Undo.Execute($"Move {component.GetType().Name}", () => Swap(from, to), () => Swap(to, from));
    }

    // ---------------------------------------------------------------- reset, copy, paste

    /// <summary>Puts a component back to how a new one starts (it stays on, in the same place in the list).</summary>
    public static void Reset(IEditorContext editor, Entity entity, Component component)
    {
        Component fresh;
        try { fresh = EntityInspector.NewComponent(entity, component.GetType()); }
        catch (Exception e) { Log.Warning($"Couldn't reset {component.GetType().Name}: {(e.InnerException ?? e).Message}"); return; }
        fresh.Enabled = component.Enabled;
        Replace(editor, entity, component, fresh, $"Reset {component.GetType().Name}");
    }

    /// <summary>Puts <paramref name="fresh"/> where <paramref name="component"/> is in the entity's list, as one undo step.</summary>
    public static void Replace(IEditorContext editor, Entity entity, Component component, Component fresh, string label)
    {
        if (entity.Components.IndexOf(component) < 0) return;

        void Put(Component put, Component taken)
        {
            var at = entity.Components.IndexOf(taken);
            if (at < 0) return;
            entity.Remove(taken);
            entity.Add(put);
            entity.Components.Remove(put);
            entity.Components.Insert(at, put);
            editor.Scenes.MarkDirty();
        }
        editor.Undo.Execute(label, () => Put(fresh, component), () => Put(component, fresh));
    }

    /// <summary>The fields a copy carries: everything the default list could edit.</summary>
    static IEnumerable<InspectorMember> Copyable(Type type) =>
        ReflectionInspector.Members(type).Where(m => ReflectionInspector.CanEdit(m) && m.Member.DeclaringType != typeof(Component) && m.Name != nameof(Component.Enabled));

    static object? Detached(object? value) => value switch
    {
        Curve curve => curve.Clone(),
        Gradient gradient => gradient.Clone(),
        _ => value,
    };

    public static void Copy(Component component)
    {
        _copiedKind = component.GetType().Name;
        _copied = Copyable(component.GetType()).ToDictionary(m => m.Name, m => Detached(m.GetValue(component)));
    }

    public static void Paste(IEditorContext editor, Component component)
    {
        if (_copiedKind != component.GetType().Name) return;
        var members = Copyable(component.GetType()).Where(m => _copied.ContainsKey(m.Name)).ToList();
        var before = members.ToDictionary(m => m.Name, m => Detached(m.GetValue(component)));
        var after = members.ToDictionary(m => m.Name, m => Detached(_copied[m.Name]));

        void Apply(Dictionary<string, object?> values)
        {
            foreach (var member in members) member.SetValue(component, Detached(values[member.Name]));
            editor.Scenes.MarkDirty();
        }
        editor.Undo.Execute($"Paste {component.GetType().Name} Values", () => Apply(after), () => Apply(before));
    }
}
