using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace Geewiz.Editor.Builtins;

/// <summary>
/// Lists of project files that the interface asks for every frame (every scene, every tree file...), made at most once a second in a
/// running editor instead of walking the whole Assets folder each time they're asked for: the Project panel asked for every scene once
/// per scene row it drew. A file added or removed shows within a second. Outside a running editor (tests, tools) nothing is kept: each
/// call looks again, so what was just written is always there.
/// </summary>
public static class ProjectListing
{
    sealed class Frames { public long Count; }
    static readonly ConditionalWeakTable<IEditorContext, Frames> Counters = [];
    static readonly Dictionary<string, (long Made, object Value)> Kept = new(StringComparer.Ordinal);

    /// <summary>How long a list is kept.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(1);

    /// <summary>The list made by <paramref name="make"/>, kept for <see cref="Lifetime"/> under <paramref name="key"/> (with the project's root).</summary>
    public static T Get<T>(IEditorContext editor, string key, Func<T> make) where T : class
    {
        if (!Running(editor)) return make();
        var full = $"{editor.Project.Root}|{key}";
        lock (Kept)
        {
            if (Kept.TryGetValue(full, out var kept) && kept.Value is T value && Stopwatch.GetElapsedTime(kept.Made) < Lifetime) return value;
        }
        var made = make();
        lock (Kept) Kept[full] = (Stopwatch.GetTimestamp(), made);
        return made;
    }

    /// <summary>Forgets every kept list (after the editor itself adds, moves or deletes files).</summary>
    public static void Refresh()
    {
        lock (Kept) Kept.Clear();
    }

    /// <summary>Whether this editor is drawing frames (its Update event has been raised): only then are lists kept.</summary>
    static bool Running(IEditorContext editor)
    {
        if (!Counters.TryGetValue(editor, out var frames))
        {
            frames = Counters.GetValue(editor, _ => new Frames());
            editor.Events.Update += () => frames.Count++;
        }
        return frames.Count > 1;
    }
}
