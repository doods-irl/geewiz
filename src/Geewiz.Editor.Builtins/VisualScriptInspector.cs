namespace Geewiz.Editor.Builtins;

/// <summary>The Visual Script's Inspector: which graph it runs, and this object's own values for the graph's variables.</summary>
public static class VisualScriptInspector
{
    [ComponentInspector(typeof(VisualScript))]
    public static void Draw(Gui gui, IEditorContext editor, VisualScript script, MemberEditor members)
    {
        var path = script.graph.Length == 0 ? null : script.graph;
        var result = gui.Slot("Graph", path is null ? null : Path.GetFileNameWithoutExtension(path), AssetSlots.Graph(editor, path));
        if (result.Changed) SetGraph(editor, script, result.Chosen ?? "");
        if (result.Reveal) AssetSlots.Reveal(editor, path);

        var program = VisualGraphs.Find(path);
        if (program is not null)
        {
            if (gui.Button("Edit Graph")) VisualScriptPanel.OpenFile(editor, path!);
        }
        else if (path is null && editor.Project.Root is { } root)
        {
            if (gui.Button("New Graph"))
            {
                var made = Path.GetRelativePath(root, ProjectFiles.NewGraph(Path.Combine(root, "Assets", "Graphs"))).Replace('\\', '/');
                SetGraph(editor, script, made);
                VisualScriptPanel.OpenFile(editor, made);
            }
            gui.Tooltip("Makes a graph file for this object and opens it");
        }
        if (program is null)
        {
            gui.Paragraph("Behaviour made by joining blocks instead of writing code.", TextTone.Muted);
            return;
        }
        if (program.Graph.Description.Length > 0) gui.Paragraph(program.Graph.Description, TextTone.Muted);
        foreach (var problem in program.Problems.Where(p => p.IsError).Take(3)) gui.Text(problem.Message, TextTone.Error);

        var playing = editor.PlayMode.IsPlaying && script.Program is not null;
        foreach (var variable in program.Graph.Variables.Where(v => v.Shown || playing)) DrawVariable(gui, editor, script, variable, playing);
    }

    static void SetGraph(IEditorContext editor, VisualScript script, string graph)
    {
        var before = script.graph;
        editor.Undo.Execute(graph.Length == 0 ? "Clear Graph" : "Set Graph", () => { script.graph = graph; editor.Scenes.MarkDirty(); }, () => { script.graph = before; editor.Scenes.MarkDirty(); });
    }

    static List<VariableSetting> Copy(List<VariableSetting> settings) => [.. settings.Select(s => new VariableSetting { name = s.name, value = s.value, thing = s.thing })];

    static List<VariableSetting>? _before;

    static void DrawVariable(Gui gui, IEditorContext editor, VisualScript script, GraphVariable variable, bool playing)
    {
        var own = script.settings.FirstOrDefault(s => s.name == variable.Key);
        var label = $"{BlockTypes.Pretty(variable.Name)}##graph.{variable.Key}";
        if (variable.Kind == VariableKind.Object)
        {
            var thing = playing ? script.Get<Entity?>(variable.Name, null) : own?.thing;
            var result = gui.Slot(label, thing?.Name, AssetSlots.Object(editor, thing));
            if (result.Reveal && thing is not null) editor.Selection.Select(thing);
            if (!result.Changed) return;
            var chosen = result.Chosen is { } id ? AssetSlots.EntityOf(editor, id) : null;
            if (playing) script.Set(variable.Name, chosen);
            else Change(editor, script, Copy(script.settings), Setting(script, variable, "", chosen));
            return;
        }

        // While the game plays it is the value now; otherwise what this object starts with.
        var before = Copy(script.settings);
        var text = playing ? BlockValues.Write(script.Get<object?>(variable.Name, null)) : own?.value ?? variable.Value;
        var changed = BlockFields.Draw(gui, label, variable.Type, ref text);
        if (playing) { if (changed) script.Set(variable.Name, BlockValues.Parse(text, variable.Type)); return; }
        if (gui.ItemActivated) _before = before;
        if (changed) { script.settings = Setting(script, variable, text, null); editor.Scenes.MarkDirty(); }
        if (gui.ItemDeactivatedAfterEdit && _before is { } start) { _before = null; Record(editor, script, start, script.settings); }
        else if (changed && _before is null) Record(editor, script, before, script.settings);
        if (own is null || !gui.ContextMenu($"##own.{variable.Key}")) return;
        if (gui.MenuItem($"Use the Graph's Value ({BlockValues.Show(BlockValues.Parse(variable.Value, variable.Type))})")) Change(editor, script, before, [.. before.Where(s => s.name != variable.Key)]);
        gui.EndContextMenu();
    }

    static List<VariableSetting> Setting(VisualScript script, GraphVariable variable, string value, Entity? thing)
    {
        var after = Copy(script.settings);
        if (after.FirstOrDefault(s => s.name == variable.Key) is not { } own) after.Add(own = new() { name = variable.Key });
        (own.value, own.thing) = (value, thing);
        return after;
    }

    static UndoableAction Action(IEditorContext editor, VisualScript script, List<VariableSetting> before, List<VariableSetting> after) =>
        new("Change Variable", () => { script.settings = Copy(after); editor.Scenes.MarkDirty(); }, () => { script.settings = Copy(before); editor.Scenes.MarkDirty(); });

    static void Change(IEditorContext editor, VisualScript script, List<VariableSetting> before, List<VariableSetting> after) => editor.Undo.Execute(Action(editor, script, before, after));
    static void Record(IEditorContext editor, VisualScript script, List<VariableSetting> before, List<VariableSetting> after) => editor.Undo.Record(Action(editor, script, before, after));
}
