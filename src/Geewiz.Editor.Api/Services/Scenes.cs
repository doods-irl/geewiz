namespace Geewiz.Editor;

/// <summary>
/// The scene being edited, and undoable ways to change it. Edit entities through these methods (or record
/// your own <see cref="IUndoableAction"/>s) so changes can be undone and the scene knows it needs saving.
/// </summary>
public interface IScenes
{
    Scene Active { get; }

    /// <summary>The scene's file, relative to the project root ('/'-separated), or null if it has never been saved.</summary>
    string? Path { get; }

    /// <summary>Tells the scene service a file or folder moved (project-relative paths), so the open scene keeps its file.</summary>
    void FileMoved(string fromRelative, string toRelative);

    bool HasUnsavedChanges { get; }

    /// <summary>A different scene was opened or created (not raised for edits).</summary>
    event Action? Changed;

    /// <summary>Saves the current scene if needed, then starts a new one with a camera and a light.</summary>
    void New();

    /// <summary>Saves the current scene if needed, then opens a .scene file (path relative to the project).</summary>
    bool Open(string projectRelativePath);

    /// <summary>
    /// Opens a scene as the person at the window wants it: read in the background with a progress bar, and in place of the current one a moment later. Use <see cref="Open"/> where the
    /// next line needs the scene. False when it couldn't start.
    /// </summary>
    bool OpenWithProgress(string projectRelativePath) => Open(projectRelativePath);

    /// <summary>Reload a clean scene after a batch edit on disk.</summary>
    bool ReloadSaved() => false;

    /// <summary>Writes the scene to its file (new scenes go to Assets/Scenes/). Needs an open project.</summary>
    bool Save();

    /// <summary>
    /// The prefab open by itself (project-relative), or null while a scene is being edited. Meanwhile <see cref="Active"/> holds just the prefab's objects, <see cref="Path"/> is
    /// null, <see cref="Save"/> writes the prefab, and the scene waits with its unsaved changes and undo history.
    /// </summary>
    string? EditingPrefab => null;

    /// <summary>Opens a prefab by itself in place of the scene. False when it couldn't, or is waiting for an answer about unsaved changes.</summary>
    bool OpenPrefab(string projectRelativePath) => false;

    /// <summary>Goes back from the prefab to the scene as it was left; its copies follow what was saved. Unsaved prefab changes are saved or asked about, as with scenes.</summary>
    bool ClosePrefab() => false;

    /// <summary>Flags the scene as changed, for edits made without the undo stack.</summary>
    void MarkDirty();

    /// <summary>Creates an entity (undoable) and selects it. <paramref name="setup"/> runs before it joins the scene.</summary>
    Entity CreateEntity(string name, Entity? parent = null, Action<Entity>? setup = null);

    /// <summary>Adds a ready-made entity tree (e.g. a prefab instance) to the scene (undoable) and selects it.</summary>
    Entity AddEntity(Entity entity, Entity? parent = null);

    /// <summary>Deletes entities and their children (undoable).</summary>
    void Delete(IEnumerable<Entity> entities);

    /// <summary>Copies entities next to the originals (undoable) and selects the copies.</summary>
    IReadOnlyList<Entity> Duplicate(IEnumerable<Entity> entities);
    void CopyObjects(IEnumerable<Entity> entities) { }
    IReadOnlyList<Entity> PasteObjects() => [];

    /// <summary>
    /// Moves entities under <paramref name="parent"/> (null: the top level), before <paramref name="insertBefore"/>
    /// (null: at the end), keeping where they are in the world (undoable). Refuses to put something inside itself.
    /// </summary>
    bool SetParent(IEnumerable<Entity> entities, Entity? parent, Entity? insertBefore = null);

    /// <summary>
    /// While playing: gives the scene being edited the values the game has now, so they are there after Stop (one undo step then).
    /// <paramref name="running"/> is an object of the running scene. False when the edited scene has no such object (it was made while playing, or the game went to another scene).
    /// </summary>
    bool KeepPlayTransform(Entity running);

    /// <inheritdoc cref="KeepPlayTransform"/>
    bool KeepPlayComponent(Entity running, Component component);

    /// <summary>Everything about the object: name, whether it is on, its transform and all its components.</summary>
    bool KeepPlayObject(Entity running);

    void AddComponent(Entity entity, Component component);

    void RemoveComponent(Entity entity, Component component);
}
