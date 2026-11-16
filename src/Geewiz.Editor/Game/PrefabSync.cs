using System.Text.Json.Nodes;
using Geewiz.Core;

namespace Geewiz.Editor.Host.Game;

/// <summary>
/// Keeps prefab instances in the open scene up to date: when a prefab file changes (Apply from a copy, or an
/// edit outside the editor), every instance is rebuilt from the new prefab, keeping its own changes.
/// </summary>
public sealed class PrefabSync(EditorContext editor)
{
    readonly Dictionary<string, (JsonObject Root, int Version)> _seen = new(StringComparer.Ordinal);
    long _lastCheck;

    /// <summary>Called every frame; looks at most a few times a second. Not while playing (that scene is a throwaway copy).</summary>
    public void Tick()
    {
        var now = Environment.TickCount64;
        if (now - _lastCheck < 300 || editor.PlayMode.State != PlayState.Editing) return;
        _lastCheck = now;

        var scene = editor.Scenes.Active;
        var instances = scene.All()
            .Select(e => (Entity: e, Link: e.Get<PrefabInstance>()))
            .Where(p => p.Link is not null)
            .GroupBy(p => p.Link!.Prefab)
            .ToList();
        foreach (var group in instances)
        {
            if (Prefabs.Load(group.Key) is not var (root, version)) continue;
            if (!_seen.TryGetValue(group.Key, out var seen))
            {
                _seen[group.Key] = (root, version);
                continue;
            }
            if (seen.Version == version) continue;
            _seen[group.Key] = (root, version);
            if (JsonNode.DeepEquals(seen.Root, root)) continue;

            var count = 0;
            foreach (var (entity, _) in group)
            {
                if (entity.Scene != scene) continue;
                Prefabs.Refresh(scene, entity, seen.Root, root);
                count++;
            }
            Reselect(scene);
            Log.Info($"Updated {count} cop{(count == 1 ? "y" : "ies")} of {Path.GetFileNameWithoutExtension(group.Key)} from the prefab.");
        }
    }

    /// <summary>Rebuilt instances have new objects (with the same ids): point the selection at them.</summary>
    void Reselect(Scene scene)
    {
        var selected = editor.Selection.Objects.ToList();
        if (!selected.OfType<Entity>().Any(e => e.Scene != scene)) return;
        editor.Selection.Select(selected.Select(o => o is Entity e && e.Scene != scene ? scene.Find(e.Id) : o).OfType<object>());
    }
}
