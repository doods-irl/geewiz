using System.Reflection;
using Geewiz.Core;

namespace Geewiz.Editor.Builtins;

/// <summary>A script's layout with its templates and tables expanded, ready to draw.</summary>
public sealed record ResolvedLayout(InspectorLayout Source, IReadOnlyList<LayoutItem> Items);

/// <summary>
/// The parsed Inspector layouts of the current game build: each script's <c>layout { }</c> plus the
/// templates from .layout files (and from layout blocks). Re-parsed when <see cref="InspectorLayouts"/> changes;
/// problems are logged once per build.
/// </summary>
public static class ScriptLayouts
{
    static int _version = -1;
    static Dictionary<string, ResolvedLayout> _scripts = [];

    public static ResolvedLayout? For(string scriptName)
    {
        Refresh();
        return _scripts.GetValueOrDefault(scriptName);
    }

    static void Refresh()
    {
        if (_version == InspectorLayouts.Version) return;
        _version = InspectorLayouts.Version;

        var parsed = InspectorLayouts.Sources
            .Select(s => (s.ScriptName, Layout: LayoutParser.Parse(s.Text, s.File, s.Line)))
            .ToList();

        var templates = new Dictionary<string, LayoutTemplate>(StringComparer.Ordinal);
        foreach (var (_, layout) in parsed)
        {
            if (layout.Error is { } error) Log.Warning($"Inspector layout {Path.GetFileName(layout.File)} line {layout.ErrorLine}: {error}");
            foreach (var template in layout.Templates)
            {
                if (templates.TryGetValue(template.Name, out var other))
                    Log.Warning($"Inspector layout template \"{template.Name}\" is defined twice ({Path.GetFileName(other.File)} line {other.Line} and {Path.GetFileName(template.File)} line {template.Line}); using the second.");
                templates[template.Name] = template;
            }
        }

        _scripts = [];
        foreach (var (name, layout) in parsed)
        {
            if (name is null) continue;
            var items = layout.Error is null ? LayoutParser.Expand(layout.Items, templates) : [];
            _scripts[name] = new ResolvedLayout(layout, items);
        }
    }
}

/// <summary>Draws a script component the way its layout says.</summary>
public static class LayoutRenderer
{
    /// <summary>The open tab of each tabs { } block, by file and line.</summary>
    static readonly Dictionary<(string File, int Line), int> OpenTabs = [];

    public static void Draw(Gui gui, IEditorContext editor, Entity entity, Script script, ResolvedLayout layout, MemberEditor members)
    {
        var source = layout.Source;
        if (source.Error is { } error)
        {
            gui.Text($"Layout error, {Path.GetFileName(source.File)} line {source.ErrorLine}: {error}", TextTone.Warning);
            gui.Text("Showing the default layout until it's fixed.", TextTone.Muted);
            members.DrawAll(gui, editor, script);
            return;
        }

        var context = new Context(gui, editor, entity, script, members, source.File);
        DrawItems(context, layout.Items);
        DrawUnlisted(gui, editor, script, layout, members);
        MemberEditor.DrawButtons(gui, script);   // [Button] methods, under everything
    }

    static void DrawUnlisted(Gui gui, IEditorContext editor, Script script, ResolvedLayout layout, MemberEditor members)
    {
        if (layout.Source.HideUnlisted) return;
        var listed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        CollectFields(layout.Items, listed);
        var unlisted = ReflectionInspector.Members(script.GetType()).Where(m => !listed.Contains(m.Name)).ToList();
        if (unlisted.Count == 0) return;
        using var id = gui.Id("unlisted");
        if (layout.Items.Count > 0) gui.Separator();
        members.DrawMembers(gui, editor, script, unlisted);
    }

    sealed record Context(Gui Gui, IEditorContext Editor, Entity Entity, Script Script, MemberEditor Members, string File);

    static void DrawItems(Context c, IReadOnlyList<LayoutItem> items)
    {
        for (var i = 0; i < items.Count; i++)
        {
            using var id = c.Gui.Id(i);
            DrawItem(c, items[i], inCell: false);
        }
    }

    static void DrawItem(Context c, LayoutItem item, bool inCell)
    {
        var gui = c.Gui;
        switch (item)
        {
            case LayoutField field:
                DrawField(c, field, inCell);
                break;
            case LayoutGroup group:
                if (!gui.Section($"{group.Title}##group{group.Line}")) break;
                using (gui.Indent()) DrawItems(c, group.Items);
                break;
            case LayoutRow row:
                DrawGrid(c, $"row{row.Line}", row.Items.Count, row.Items.Select(i => (LayoutItem?)i).ToList(), labelsFromFields: true);
                break;
            case LayoutTable table:
                DrawGrid(c, $"table{table.Line}", table.Columns,
                    [.. table.Cells, .. Enumerable.Repeat<LayoutItem?>(null, table.Columns * table.Rows - table.Cells.Count)], labelsFromFields: false);
                break;
            case LayoutTabs tabs:
            {
                var key = (c.File, tabs.Line);
                var selected = Math.Clamp(OpenTabs.GetValueOrDefault(key), 0, tabs.Tabs.Count - 1);
                gui.Tabs($"##tabs{tabs.Line}", [.. tabs.Tabs.Select(t => new Tab(t.Title))], ref selected, closable: false);
                OpenTabs[key] = selected;
                using (gui.Id(selected)) DrawItems(c, tabs.Tabs[selected].Items);
                break;
            }
            case LayoutLabel label:
                gui.Text(label.Text);
                break;
            case LayoutSpace:
                gui.Space();
                break;
            case LayoutSeparator:
                gui.Separator();
                break;
            case LayoutButton button:
                if (inCell) gui.NextItemWidth(-1);
                if (gui.Button(button.Text)) Invoke(c, button);
                break;
            case LayoutProblem problem:
                Problem(c, problem.Line, problem.Message);
                break;
            case LayoutCall call: // only if expansion was skipped
                Problem(c, call.Line, $"{call.Name}(...) wasn't expanded.");
                break;
        }
    }

    /// <summary>Rows and tables: cells left to right, then down. A labelled field shows "Label [field]".</summary>
    static void DrawGrid(Context c, string id, int columns, IReadOnlyList<LayoutItem?> cells, bool labelsFromFields)
    {
        if (columns == 0) return;
        var gui = c.Gui;
        using var table = gui.Table($"##{id}", columns);
        for (var i = 0; i < cells.Count; i++)
        {
            gui.NextCell();
            if (cells[i] is not { } cell) continue;
            using var cellId = gui.Id(i);
            if (cell is LayoutField field && labelsFromFields && field.Label is null)
                cell = field with { Label = Resolve(c, field.Path, out _)?.Member.Label };
            DrawItem(c, cell, inCell: true);
        }
    }

    static void DrawField(Context c, LayoutField field, bool inCell)
    {
        var gui = c.Gui;
        if (Resolve(c, field.Path, out var error) is not var (target, member))
        {
            Problem(c, field.Line, error!);
            return;
        }

        using var disabled = gui.Disabled(field.ReadOnly);
        if (inCell)
        {
            // Label to the left, the field filling the rest of the cell.
            if (!string.IsNullOrEmpty(field.Label))
            {
                gui.FieldLabel(field.Label);
                gui.SameLine();
            }
            gui.NextItemWidth(-1);
            c.Members.Draw(gui, c.Editor, target, member, $"##{field.Path}", field.Min, field.Max);
        }
        else
        {
            c.Members.Draw(gui, c.Editor, target, member, field.Label, field.Min, field.Max);
        }
        if (field.Tooltip is { } tooltip) gui.Tooltip(tooltip);
    }

    /// <summary>
    /// <c>field</c> is a field of the script; <c>Component.member</c> is a member of another component on the
    /// same object (<c>Transform.position</c>, <c>MeshRenderer.color</c>, <c>Health.max</c>).
    /// </summary>
    static (object Target, InspectorMember Member)? Resolve(Context c, string path, out string? error)
    {
        error = null;
        var parts = path.Split('.');
        if (parts.Length == 1)
        {
            if (FindMember(c.Script, parts[0]) is { } own) return (c.Script, own);
            error = $"{c.Script.GetType().Name} has no field called \"{parts[0]}\".";
            return null;
        }

        if (FindMember(c.Script, parts[0]) is not null)
        {
            error = $"\"{path}\": parts of a field can't be shown separately yet; show \"{parts[0]}\" instead.";
            return null;
        }
        if (parts.Length > 2)
        {
            error = $"\"{path}\": write Component.field (one dot).";
            return null;
        }

        object? component = parts[0].Equals("Transform", StringComparison.OrdinalIgnoreCase) ? c.Entity.Transform
            : c.Entity.Components.FirstOrDefault(x => x.GetType().Name.Equals(parts[0], StringComparison.OrdinalIgnoreCase));
        if (component is null)
        {
            error = $"\"{path}\": this object has no {parts[0]} component.";
            return null;
        }
        if (FindMember(component, parts[1]) is { } member) return (component, member);
        error = $"{component.GetType().Name} has no field called \"{parts[1]}\".";
        return null;
    }

    static InspectorMember? FindMember(object target, string name)
    {
        var members = ReflectionInspector.Members(target.GetType()).Where(m => m.Member.DeclaringType != typeof(Component)).ToList();
        var found = members.FirstOrDefault(m => m.Name == name) ?? members.FirstOrDefault(m => m.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (found is not null || target is not Script) return found;

        // A layout may show a [Hide] field on purpose.
        var hidden = ScriptTypes.Fields(target.GetType()).FirstOrDefault(f => f.Name == name || f.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        return hidden is null ? null : new InspectorMember(hidden.Name, hidden.FieldType, hidden, true) { Label = ReflectionInspector.Pretty(hidden.Name) };
    }

    static void Invoke(Context c, LayoutButton button)
    {
        var method = c.Script.GetType().GetMethod(button.Method, BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic, Type.EmptyTypes);
        if (method is null)
        {
            Log.Warning($"{c.Script.GetType().Name} has no method {button.Method}() for the button \"{button.Text}\" ({Path.GetFileName(c.File)} line {button.Line}).");
            return;
        }
        try
        {
            method.Invoke(method.IsStatic ? null : c.Script, null);
            c.Editor.Scenes.MarkDirty();
        }
        catch (TargetInvocationException e) when (e.InnerException is { } inner)
        {
            Log.Error($"{c.Script.GetType().Name}.{button.Method}() threw: {inner}");
        }
    }

    static void Problem(Context c, int line, string message) =>
        c.Gui.Text($"{Path.GetFileName(c.File)} line {line}: {message}", TextTone.Warning);

    static void CollectFields(IEnumerable<LayoutItem?> items, HashSet<string> into)
    {
        foreach (var item in items)
        {
            switch (item)
            {
                case LayoutField f when !f.Path.Contains('.'): into.Add(f.Path); break;
                case LayoutGroup g: CollectFields(g.Items, into); break;
                case LayoutRow r: CollectFields(r.Items, into); break;
                case LayoutTable t: CollectFields(t.Cells, into); break;
                case LayoutTabs t: foreach (var tab in t.Tabs) CollectFields(tab.Items, into); break;
            }
        }
    }
}
