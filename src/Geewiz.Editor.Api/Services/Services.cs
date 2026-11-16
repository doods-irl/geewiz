namespace Geewiz.Editor;

/// <summary>What the user has selected. Any panel can set it; any panel can react to it.</summary>
public interface ISelection
{
    /// <summary>All selected objects; <see cref="Active"/> is the last one.</summary>
    IReadOnlyList<object> Objects { get; }

    object? Active { get; }

    event Action? Changed;

    /// <summary>Replaces the selection with one object (or clears it when null).</summary>
    void Select(object? obj);

    void Select(IEnumerable<object> objects);

    /// <summary>Adds the object if absent, removes it if present (Cmd/Ctrl-click behaviour).</summary>
    void Toggle(object obj);

    void Clear();

    bool Contains(object obj);
}

/// <summary>
/// Persistent editor preferences: JSON values by key, saved immediately.
/// Prefix keys with your extension's name ("myext.gridSize") to avoid clashes.
/// </summary>
public interface IPreferences
{
    T Get<T>(string key, T defaultValue);

    void Set<T>(string key, T value);

    bool Remove(string key);

    bool Contains(string key);
}

/// <summary>Editor-wide events. Handlers added by an extension are removed when it unloads.</summary>
public interface IEditorEvents
{
    /// <summary>Once per frame, before panels draw.</summary>
    event Action? Update;

    /// <summary>The editor is closing; the workspace hasn't been saved yet.</summary>
    event Action? Quitting;
}
