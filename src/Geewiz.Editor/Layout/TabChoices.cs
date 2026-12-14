namespace Geewiz.Editor.Host.Layout;

/// <summary>Which tabs the open scene shows, and changing that: each change is saved with the scene and can be undone.</summary>
public sealed class TabChoices(IEditorContext editor, WorkspaceTabs tabs)
{
    /// <summary>The tabs that can be turned on and off, with whether each shows now and whether the author chose that.</summary>
    public IReadOnlyList<(WorkspaceTab Tab, bool Shown, bool Chosen)> Items =>
        [.. tabs.Tabs.Where(t => t.Id != WorkspaceTabs.SceneId)
            .Select(t => (t, WorkspaceTabs.Shows(editor.Scenes.Active, t), editor.Scenes.Active.EditorTabs?.ContainsKey(t.Id) == true))];

    public bool AnyChosen => editor.Scenes.Active.EditorTabs is { Count: > 0 };

    public void Set(string id, bool show)
    {
        var tab = tabs.Tabs.FirstOrDefault(t => t.Id == id);
        if (tab is null || tab.Id == WorkspaceTabs.SceneId || WorkspaceTabs.Shows(editor.Scenes.Active, tab) == show) return;
        Apply($"{(show ? "Show" : "Hide")} {tab.Title} Tab", tabs.ChoicesWith(editor.Scenes.Active, id, show));
    }

    public void Toggle(string id)
    {
        if (tabs.Tabs.FirstOrDefault(t => t.Id == id) is { } tab) Set(id, !WorkspaceTabs.Shows(editor.Scenes.Active, tab));
    }

    /// <summary>Back to every tab following its own rule.</summary>
    public void Reset()
    {
        if (AnyChosen) Apply("Reset Tabs", null);
    }

    void Apply(string name, Dictionary<string, bool>? next)
    {
        var scene = editor.Scenes.Active;
        var before = scene.EditorTabs;
        editor.Undo.Execute(name,
            () => { scene.EditorTabs = next; editor.Scenes.MarkDirty(); tabs.SceneIs(editor.Scenes.Active); },
            () => { scene.EditorTabs = before; editor.Scenes.MarkDirty(); tabs.SceneIs(editor.Scenes.Active); });
    }
}
