using Geewiz.Core;

namespace Geewiz.Editor.Host.Game;

/// <summary>
/// Keeps prefab instances in the open scene up to date: when a prefab file changes (an edit outside the editor, or another window's), every instance
/// follows, keeping its own changes.
/// </summary>
public sealed class PrefabSync(EditorContext editor)
{
    long _lastCheck;

    /// <summary>Called every frame; looks at most a few times a second. Not while playing (that scene is a throwaway copy).</summary>
    public void Tick()
    {
        var now = Environment.TickCount64;
        if (now - _lastCheck < 300 || editor.PlayMode.State != PlayState.Editing) return;
        _lastCheck = now;

        var scene = editor.Scenes.Active;
        var updated = Prefabs.UpdateCopies(scene);
        if (updated.Count == 0) return;
        foreach (var (prefab, copies) in updated)
            Log.Info($"Updated {copies} cop{(copies == 1 ? "y" : "ies")} of {Path.GetFileNameWithoutExtension(prefab)} from the prefab.");
        // What the prefab no longer has is gone from its copies: it can't stay selected.
        if (editor.Selection.Objects.Any(o => o is Entity { Scene: null }))
            editor.Selection.Select(editor.Selection.Objects.Where(o => o is not Entity { Scene: null }).ToArray());
    }
}
