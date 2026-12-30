using System.Reflection;
using Geewiz.Core;

namespace Geewiz.Editor.Host.Services;

/// <summary>
/// Owns the edited scene: which file it is, whether it needs saving, and undoable entity operations.
/// Any change to the undo history marks the scene dirty (edits, undos and redos all change the scene).
/// </summary>
public sealed class SceneService : IScenes
{
    public const string DefaultFolder = "Assets/Scenes";

    readonly UndoStack _undo;
    readonly ISelection _selection;
    readonly IProject _project;
    Scene _scene = Scene.CreateDefault("Main");
    Scene? _playOriginal; // while playing: the scene being edited (Active is the running copy)
    bool _quiet; // replacing the scene clears undo history; that isn't an edit
    readonly List<(string Name, Action Apply, Action Revert)> _kept = []; // changes to keep from Play mode: already applied to the edited scene; undoable once Play ends

    public SceneService(UndoStack undo, ISelection selection, IProject project)
    {
        _undo = undo;
        _selection = selection;
        _project = project;
        _undo.Changed += () =>
        {
            if (!_quiet) HasUnsavedChanges = true;
        };
    }

    public Scene Active => _scene;

    /// <summary>The scene as edited: during Play mode, the one Stop returns to (Active is the running copy).</summary>
    public Scene Edited => _playOriginal ?? _scene;

    public bool IsPlaying => _playOriginal is not null;

    /// <summary>Play mode: show and run <paramref name="copy"/> while the edited scene waits untouched.</summary>
    internal void EnterPlay(Scene copy)
    {
        _playOriginal = _scene;
        _scene = copy;
    }

    /// <summary>Play mode: the game moved to another scene; show it (Stop still returns to the edited one).</summary>
    internal void SwapPlay(Scene scene)
    {
        if (_playOriginal is null) return;
        _scene = scene;
    }

    /// <summary>Back to the edited scene, with its unsaved-changes flag as it was before Play (unless changes were kept from it).</summary>
    internal void ExitPlay(bool hadUnsavedChanges)
    {
        if (_playOriginal is null) return;
        _scene = _playOriginal;
        _playOriginal = null;
        HasUnsavedChanges = hadUnsavedChanges;
        if (_kept.Count == 0) return;

        var kept = _kept.ToList();
        _kept.Clear();
        // Keep already applied each edit. Replaying here would attach the same instances twice.
        _undo.Record(new UndoableAction(kept.Count == 1 ? kept[0].Name : $"Keep {kept.Count} Changes from Play Mode",
            () => { foreach (var step in kept) step.Apply(); },
            () => { foreach (var step in Enumerable.Reverse(kept)) step.Revert(); }));
    }

    // ---------------------------------------------------------------- keeping what was changed in Play mode

    Entity? Counterpart(Entity running) => _playOriginal?.Find(running.Id);

    public bool KeepPlayTransform(Entity running)
    {
        if (Counterpart(running) is not { } target) return false;
        Keep($"Keep {running.Name}'s Transform", TransformStep(running, target));
        return true;
    }

    public bool KeepPlayComponent(Entity running, Component component)
    {
        if (Counterpart(running) is not { } target || !running.Components.Contains(component)) return false;
        Keep($"Keep {component.GetType().Name} on {running.Name}", ComponentStep(component, target));
        return true;
    }

    public bool KeepPlayObject(Entity running)
    {
        if (Counterpart(running) is not { } target) return false;
        var steps = new List<(Action Apply, Action Revert)> { TransformStep(running, target), EntityStep(running, target) };
        steps.AddRange(running.Components.Where(c => c is not PrefabInstance).Select(c => ComponentStep(c, target)));
        Keep($"Keep Changes to {running.Name}", [.. steps]);
        return true;
    }

    void Keep(string name, params (Action Apply, Action Revert)[] steps)
    {
        foreach (var (apply, _) in steps) apply();
        var all = steps.ToArray();
        _kept.Add((name, () => { foreach (var s in all) s.Apply(); }, () => { foreach (var s in Enumerable.Reverse(all)) s.Revert(); }));
    }

    static (Action Apply, Action Revert) TransformStep(Entity running, Entity target)
    {
        var after = (running.Transform.Position, running.Transform.Rotation, running.Transform.Scale);
        var before = (target.Transform.Position, target.Transform.Rotation, target.Transform.Scale);
        static void Set(Entity e, (System.Numerics.Vector3 P, System.Numerics.Vector3 R, System.Numerics.Vector3 S) v) => (e.Transform.Position, e.Transform.Rotation, e.Transform.Scale) = v;
        return (() => Set(target, after), () => Set(target, before));
    }

    static (Action Apply, Action Revert) EntityStep(Entity running, Entity target)
    {
        var after = (running.Name, running.Active, running.Layer, running.SavedTags, running.Row);
        var before = (target.Name, target.Active, target.Layer, target.SavedTags, target.Row);
        return (() => (target.Name, target.Active, target.Layer, target.SavedTags, target.Row) = after, () => (target.Name, target.Active, target.Layer, target.SavedTags, target.Row) = before);
    }

    /// <summary>The target's component of the same kind takes the running one's values (or the target gets one if it has none).</summary>
    (Action Apply, Action Revert) ComponentStep(Component running, Entity target)
    {
        var scene = _playOriginal!;
        bool SameKind(Component c) => c.GetType() == running.GetType() &&
            (running is not MissingScript missing || ((MissingScript)c).ScriptName == missing.ScriptName);
        var index = running.Entity!.Components.TakeWhile(c => c != running).Count(SameKind);
        var old = target.Components.Where(SameKind).ElementAtOrDefault(index);
        var fresh = SceneFile.CopyComponent(running, scene);

        void Put(Component? put, Component? taken)
        {
            if (put is not null && taken is not null && target.Replace(taken, put)) return; // in the same place, and what pointed at it still does
            if (taken is not null) target.Remove(taken);
            if (put is not null) target.Add(put);
        }
        return (() => Put(fresh, old), () => Put(old, fresh));
    }

    // ---------------------------------------------------------------- a prefab by itself

    /// <summary>The scene that waits while a prefab is open.</summary>
    sealed record Waiting(Scene Scene, bool Dirty, object Undo, List<object> Selected);

    Waiting? _waiting;
    string? _waitingPath;

    public string? EditingPrefab { get; private set; }

    /// <summary>The scene's file, also while a prefab is open over it.</summary>
    public string? ScenePath => _waiting is null ? Path : _waitingPath;

    /// <summary>The scene itself and whether it has unsaved changes, also while a prefab is open over it (crash recovery).</summary>
    internal (Scene Scene, bool Dirty) SceneBehind => _waiting is { } w ? (w.Scene, w.Dirty) : (Edited, HasUnsavedChanges);

    public bool OpenPrefab(string projectRelativePath) => OpenPrefab(projectRelativePath, null);

    /// <param name="recovered">Unsaved text to start from (see <see cref="Prefabs.ToText"/>).</param>
    internal bool OpenPrefab(string reference, string? recovered)
    {
        if (_project.Root is null) return false;
        if (reference == EditingPrefab && recovered is null) return true;
        if (IsPlaying) { Log.Warning("Stop Play mode before opening a prefab."); return false; }
        if (_waiting is not null) // from one prefab to another: only the one that is open needs saving
            return LeaveCurrent($"open {System.IO.Path.GetFileNameWithoutExtension(reference)}", () => { BackToScene(); return OpenPrefab(reference, recovered); });
        Entity? root;
        try { root = recovered is null ? Prefabs.Open(reference) : Prefabs.OpenText(recovered); }
        catch (System.Text.Json.JsonException e) { Log.Error($"Couldn't read the prefab {reference}: {e.Message}"); return false; }
        if (root is null) { Log.Error($"Couldn't open the prefab {reference}."); return false; }

        var stage = new Scene { Name = System.IO.Path.GetFileNameWithoutExtension(reference) };
        NaturalLook.Sky(stage.Environment);
        stage.Attach(root, null);
        ComponentConverter.ResolveEntityReferences(stage);
        CancelLoading();
        Prefabs.UpdateCopies(_scene); // so that what changes from here on is noticed on the way back
        _waiting = new Waiting(_scene, HasUnsavedChanges, _undo.SaveState(), [.. _selection.Objects]);
        _waitingPath = Path;
        Show(stage, null, recovered is not null, () => _undo.Clear());
        EditingPrefab = reference;
        _selection.Select(root);
        RaiseChanged();
        Log.Info($"Editing the prefab {reference}. Saving it updates every copy.");
        return true;
    }

    public bool ClosePrefab() => _waiting is not null && LeaveCurrent($"go back to {_waiting.Scene.Name}", () => { BackToScene(); return true; });

    void BackToScene()
    {
        if (_waiting is not { } waiting) return;
        var path = _waitingPath;
        (_waiting, _waitingPath, EditingPrefab) = (null, null, null);
        Show(waiting.Scene, path, waiting.Dirty, () => _undo.RestoreState(waiting.Undo));
        foreach (var (prefab, copies) in Prefabs.UpdateCopies(_scene))
            Log.Info($"Updated {copies} cop{(copies == 1 ? "y" : "ies")} of {System.IO.Path.GetFileNameWithoutExtension(prefab)} from the prefab.");
        _selection.Select(waiting.Selected.Where(o => o is not Entity e || e.Scene == _scene).ToArray());
        RaiseChanged();
    }

    /// <summary>Changes which scene is shown without that counting as an edit.</summary>
    void Show(Scene scene, string? path, bool dirty, Action history)
    {
        _quiet = true;
        try
        {
            _selection.Clear();
            history();
        }
        finally { _quiet = false; }
        (_scene, Path, HasUnsavedChanges) = (scene, path, dirty);
    }

    void RaiseChanged()
    {
        try { Changed?.Invoke(); }
        catch (Exception e) { Log.Error($"Scene Changed handler failed: {e}"); }
    }

    /// <summary>
    /// Play runs the scene, not a prefab: with one open, goes back first (asking about unsaved changes) and then does <paramref name="play"/>. False when there was no prefab
    /// open and nothing was done.
    /// </summary>
    internal bool BeforePlay(Action play)
    {
        if (_waiting is null) return false;
        LeaveCurrent("play the scene", () => { BackToScene(); play(); return true; });
        return true;
    }

    bool SavePrefab(string reference)
    {
        var root = _scene.Roots[0];
        // (tools that put things straight into the scene leave them beside the prefab's object: they belong under it)
        foreach (var stray in _scene.Roots.Skip(1).ToList())
        {
            _scene.Detach(stray);
            _scene.Attach(stray, root);
            Log.Info($"{stray.Name} was put under {root.Name}: a prefab has one object at the top.");
        }
        try { Prefabs.Save(reference, root); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Log.Error($"Couldn't save the prefab {reference}: {e.Message}");
            return false;
        }
        HasUnsavedChanges = false;
        Builtins.ProjectListing.Refresh();
        Log.Info($"Saved prefab {reference}");
        Saved?.Invoke(reference);
        return true;
    }

    /// <summary>With a prefab open, what would go to the top level goes under its object instead.</summary>
    Entity? Under(Entity? parent) => parent ?? (_waiting is null ? null : _scene.Roots.FirstOrDefault());

    // ---------------------------------------------------------------- files

    public string? Path { get; private set; }
    public bool HasUnsavedChanges { get; private set; }
    public event Action? Changed;

    /// <summary>
    /// Loads the project's main scene: Assets/Scenes/Main.scene, else the first .scene under Assets/,
    /// else a new one (saved there on the first save). With no project, a scratch scene.
    /// </summary>
    public void LoadForProject()
    {
        if (_project.Root is not { } root)
        {
            Replace(Scene.CreateDefault("Main"), path: null, dirty: false);
            return;
        }

        var main = $"{DefaultFolder}/Main{SceneFile.Extension}";
        var candidate = File.Exists(Absolute(root, main)) ? main : FindFirstScene(root);
        if (candidate is not null && LoadsInBackground)
        {
            Replace(Scene.CreateDefault(System.IO.Path.GetFileNameWithoutExtension(candidate)), path: null, dirty: false);   // something to look at until it is in
            Loading = new SceneLoad(Absolute(root, candidate), candidate);
            return;
        }
        if (candidate is null || !TryLoad(root, candidate))
            Replace(Scene.CreateNatural("Main"), path: null, dirty: true); // a fresh project gets a scene to save
    }

    static string? FindFirstScene(string root)
    {
        var assets = System.IO.Path.Combine(root, "Assets");
        if (!Directory.Exists(assets)) return null;
        var first = Directory.EnumerateFiles(assets, "*" + SceneFile.Extension, SearchOption.AllDirectories).Order(StringComparer.Ordinal).FirstOrDefault();
        return first is null ? null : System.IO.Path.GetRelativePath(root, first).Replace('\\', '/');
    }

    public void New()
    {
        if (IsPlaying) { Log.Warning("Stop Play mode before switching scenes."); return; }
        Leave("make a new scene", () =>
        {
            Replace(Scene.CreateNatural(), path: null, dirty: false);
            Log.Info("New scene.");
            return true;
        });
    }

    /// <summary>
    /// Ask before leaving a scene with unsaved changes (Save / Don't Save / Cancel) instead of saving it (the geewiz.scenes.askBeforeLeaving
    /// preference). Off: it's saved, as it always was.
    /// </summary>
    public bool AskBeforeLeaving { get; set; }

    /// <summary>A switch waiting for the answer to "save the scene first?" (what it was going to do), or null.</summary>
    public string? PendingLeave => _pending?.What;

    (string What, Func<bool> Then)? _pending;

    /// <summary>Raised after the scene is written to its file (with its project-relative path): the editor says so in its status bar.</summary>
    public event Action<string>? Saved;

    /// <summary>Saves (or, when asking, waits for the answer) and then does <paramref name="then"/>. False when it's waiting, or failed.</summary>
    bool Leave(string what, Func<bool> then) =>
        _waiting is null ? LeaveCurrent(what, then) : LeaveCurrent(what, () => { BackToScene(); return LeaveCurrent(what, then); });

    /// <summary>The same for just what is open now: a prefab, without the scene behind it.</summary>
    bool LeaveCurrent(string what, Func<bool> then)
    {
        if (AskBeforeLeaving && HasUnsavedChanges && _project.Root is not null)
        {
            _pending = (what, then);
            return false;
        }
        if (HasUnsavedChanges && _project.Root is not null && !Save()) return false;
        return then();
    }

    /// <summary>Answers <see cref="PendingLeave"/>: save first, leave without saving, or (null) stay.</summary>
    public void ResolvePending(bool? save)
    {
        if (_pending is not { } pending) return;
        _pending = null;
        if (save is null) return;
        if (save == true && !Save()) return; // couldn't save: stay
        // Only Replace clears the dirty flag. If the destination fails to load the original stays editable.
        pending.Then();
    }

    public bool ReloadSaved() => _waiting is null && !IsPlaying && !HasUnsavedChanges && Path != null &&
        _project.Root is { } root && TryLoad(root, Path);

    public bool Open(string projectRelativePath)
    {
        if (_project.Root is not { } root) return false;
        if (projectRelativePath == Path) return true;
        if (_waiting is not null && projectRelativePath == _waitingPath) return ClosePrefab();
        if (IsPlaying) { Log.Warning("Stop Play mode before switching scenes."); return false; }
        return Leave($"open {System.IO.Path.GetFileNameWithoutExtension(projectRelativePath)}", () => TryLoad(root, projectRelativePath));
    }

    // ---------------------------------------------------------------- opening with a progress bar

    /// <summary>Read scenes in the background when nothing waits for them (the interactive editor). Off by default: a script, capture or test has its scene at once.</summary>
    public bool LoadsInBackground { get; set; }

    /// <summary>The scene being read, or null.</summary>
    public SceneLoad? Loading { get; private set; }

    public bool OpenWithProgress(string projectRelativePath)
    {
        if (!LoadsInBackground) return Open(projectRelativePath);
        if (_project.Root is not { } root) return false;
        if (Loading?.Path == projectRelativePath) return true;
        if (projectRelativePath == Path && Loading is null) return true;
        if (_waiting is not null && projectRelativePath == _waitingPath) return ClosePrefab();
        if (IsPlaying) { Log.Warning("Stop Play mode before switching scenes."); return false; }
        return Leave($"open {System.IO.Path.GetFileNameWithoutExtension(projectRelativePath)}", () =>
        {
            CancelLoading();
            Loading = new SceneLoad(Absolute(root, projectRelativePath), projectRelativePath);
            return true;
        });
    }

    /// <summary>Stays with the scene that is open.</summary>
    public void CancelLoading()
    {
        Loading?.Dispose();
        Loading = null;
    }

    /// <summary>Once a frame: shows the scene that was being read, if it is ready.</summary>
    public void Tick()
    {
        if (Loading is not { Work.IsCompleted: true } load || IsPlaying || _pending is not null) return;
        // (something may have been changed in the moment before the window about it came up)
        Loading = null;
        if (load.Work.IsCompletedSuccessfully)
            Leave($"open {load.Name}", () =>
            {
                Replace(load.Work.Result, load.Path, dirty: false);
                Log.Info($"Opened scene {load.Path} ({load.Elapsed / 1000f:0.0} s)");
                return true;
            });
        else Log.Error($"Couldn't open scene {load.Path}: {load.Work.Exception?.GetBaseException().Message ?? "it was cancelled"}");
    }

    bool TryLoad(string root, string relative)
    {
        try
        {
            var scene = SceneFile.Load(Absolute(root, relative));
            Replace(scene, relative, dirty: false);
            Log.Info($"Opened scene {relative}");
            return true;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or System.Text.Json.JsonException or UnauthorizedAccessException)
        {
            Log.Error($"Couldn't open scene {relative}: {e.Message}");
            return false;
        }
    }

    public bool Save()
    {
        if (_project.Root is not { } root)
        {
            Log.Warning("Open or create a project to save scenes into.");
            return false;
        }

        if (EditingPrefab is { } prefab) return SavePrefab(prefab);
        Path ??= UniquePath(root, Edited.Name);
        try
        {
            SceneFile.Save(Edited, Absolute(root, Path)); // never the running Play-mode copy
            Builtins.ProjectListing.Refresh();            // a new scene file shows in lists at once
            HasUnsavedChanges = false;
            Log.Info($"Saved scene {Path}");
            Saved?.Invoke(Path);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Error($"Couldn't save scene {Path}: {e.Message}");
            return false;
        }
    }

    /// <summary>Saves if there's something to save and somewhere to save it (used before switching scenes or projects, and on quit).</summary>
    public void SaveIfNeeded()
    {
        if (HasUnsavedChanges && _project.Root is not null && !Save()) return;
        if (_waiting is null) return;
        BackToScene();
        SaveIfNeeded();
    }

    public void MarkDirty() => HasUnsavedChanges = true;

    public void FileMoved(string fromRelative, string toRelative)
    {
        string? Moved(string? path) => path is null ? null
            : path == fromRelative ? toRelative
            : path.StartsWith(fromRelative + "/", StringComparison.Ordinal) ? toRelative + path[fromRelative.Length..] : path;
        (Path, _waitingPath, EditingPrefab) = (Moved(Path), Moved(_waitingPath), Moved(EditingPrefab));
    }

    static string UniquePath(string root, string name)
    {
        var safe = string.Concat(name.Select(c => System.IO.Path.GetInvalidFileNameChars().Contains(c) || c == '/' ? '_' : c)).Trim();
        if (safe.Length == 0) safe = "Untitled";
        var path = $"{DefaultFolder}/{safe}{SceneFile.Extension}";
        for (var n = 2; File.Exists(Absolute(root, path)); n++) path = $"{DefaultFolder}/{safe} {n}{SceneFile.Extension}";
        return path;
    }

    /// <summary>Makes a recovered copy the open scene, unsaved, saving to <paramref name="path"/> (crash recovery: see <see cref="Recovery"/>).</summary>
    public void Recover(Scene scene, string? path)
    {
        if (IsPlaying) { Log.Warning("Stop Play mode before recovering a scene."); return; }
        SaveIfNeeded();
        Replace(scene, path, dirty: true);
    }

    static string Absolute(string root, string relative) => System.IO.Path.Combine(root, relative.Replace('/', System.IO.Path.DirectorySeparatorChar));

    void Replace(Scene scene, string? path, bool dirty)
    {
        _quiet = true;
        try
        {
            _selection.Clear();
            _undo.Clear(); // history refers to the old scene's entities
        }
        finally
        {
            _quiet = false;
        }
        _pending = null;
        CancelLoading();
        (_waiting, _waitingPath, EditingPrefab) = (null, null, null);
        _scene = scene;
        Path = path;
        HasUnsavedChanges = dirty;
        RaiseChanged();
    }

    // ---------------------------------------------------------------- undoable editing

    void DetachForUndo(Scene scene, Entity entity)
    {
        scene.Detach(entity);
        DeselectDetached();
    }

    void DeselectDetached()
    {
        if (_selection.Objects.Any(item => item is Entity { Scene: null }))
            _selection.Select(_selection.Objects.Where(item => item is not Entity { Scene: null }).ToArray());
    }

    public Entity CreateEntity(string name, Entity? parent = null, Action<Entity>? setup = null)
    {
        var scene = _scene;
        parent = Under(parent);
        var entity = new Entity { Name = name };
        setup?.Invoke(entity);
        _undo.Execute(new UndoableAction($"Create {name}", () => scene.Attach(entity, parent), () => DetachForUndo(scene, entity)));
        _selection.Select(entity);
        return entity;
    }

    public Entity AddEntity(Entity entity, Entity? parent = null)
    {
        var scene = _scene;
        parent = Under(parent);
        _undo.Execute(new UndoableAction($"Add {entity.Name}",
            () =>
            {
                scene.Attach(entity, parent);
                ComponentConverter.ResolveEntityReferences(scene);
            },
            () => DetachForUndo(scene, entity)));
        _selection.Select(entity);
        return entity;
    }

    public void Delete(IEnumerable<Entity> entities)
    {
        var scene = _scene;
        var targets = TopMost(entities.Where(e => e.Scene == scene)).ToList();
        if (_waiting is not null && targets.RemoveAll(e => e.Parent is null) > 0) Log.Warning("The prefab's own object can't be deleted while it is open.");
        if (targets.Count == 0) return;

        var places = new Dictionary<Entity, (Entity? Parent, int Index)>();
        Action? remember = null; // while playing, scripts that pointed at a component of these read null at once
        _undo.Execute(new UndoableAction(
            targets.Count == 1 ? $"Delete {targets[0].Name}" : $"Delete {targets.Count} Objects",
            () =>
            {
                foreach (var entity in targets) places[entity] = scene.Detach(entity);
                remember = IsPlaying ? ComponentReferences.Forget(scene, ComponentReferences.IsGone) : null;
                DeselectDetached();
            },
            () =>
            {
                // Re-insert in reverse so earlier indices are still valid.
                for (var i = targets.Count - 1; i >= 0; i--)
                {
                    var (parent, index) = places[targets[i]];
                    scene.Attach(targets[i], parent, index);
                }
                remember?.Invoke();
            }));
    }

    List<Entity> CloneGroup(List<Entity> originals)
    {
        var copies = originals.Select(SceneFile.Clone).ToList();
        // A part of a prefab's copy is the only one of its kind there: a duplicate of it is an addition.
        foreach (var (original, copy) in originals.Zip(copies))
            if (original.PrefabId is not null && !Prefabs.IsOwnCopy(original)) Prefabs.Loosen(copy, FollowedBy(original));
        // Resolve links across the whole selection, including separately selected siblings.
        var remap = originals.SelectMany(e => e.SelfAndDescendants())
            .Zip(copies.SelectMany(e => e.SelfAndDescendants())).ToDictionary(pair => pair.First.Id, pair => pair.Second);
        foreach (var copy in remap.Values)
        {
            // Every "that object" a component keeps by its id: a joint's other half, a rig's target, a button's, a picture's camera.
            foreach (var component in copy.Components)
                foreach (var link in LinksOf(component.GetType()))
                    if (link.GetValue(component) is Guid id && remap.TryGetValue(id, out var other)) link.SetValue(component, (Guid?)other.Id);
            foreach (var effect in copy.Components.OfType<Feedback>().SelectMany(f => f.Effects))
                if (effect.TargetId is { } effectId && remap.TryGetValue(effectId, out var acted)) effect.TargetId = acted.Id;
            foreach (var script in copy.Components.OfType<Script>())
                foreach (var field in ScriptTypes.Fields(script.GetType()))
                    if (field.FieldType == typeof(Entity) && field.GetValue(script) is Entity referenced &&
                        remap.TryGetValue(referenced.Id, out var counterpart)) field.SetValue(script, counterpart);
            foreach (var script in copy.Components.OfType<Script>())
                ComponentReferences.Rewrite(script, c => c.Entity is { } on && remap.TryGetValue(on.Id, out var twin) ? ComponentReferences.Counterpart(c, twin) ?? c : c);
        }
        return copies;
    }

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Type, System.Reflection.PropertyInfo[]> Links = [];

    static System.Reflection.PropertyInfo[] LinksOf(Type component) => Links.GetValue(component, static type =>
        [.. type.GetProperties().Where(p => p.PropertyType == typeof(Guid?) && p.CanRead && p.CanWrite && p.GetIndexParameters().Length == 0)]);

    /// <summary>The prefab whose ids an object's PrefabId is about: that of the copy it is in, or for a variant open by itself, its base.</summary>
    string? FollowedBy(Entity entity) =>
        Prefabs.InstanceRootOf(entity)?.Get<PrefabInstance>()?.Prefab ?? (EditingPrefab is { } editing ? Prefabs.BaseOf(editing) : null);

    Scene? _clipboard;
    string? _clipboardRoot;
    public void CopyObjects(IEnumerable<Entity> entities)
    {
        var originals = TopMost(entities.Where(e=>e.Scene == _scene)).ToList();
        if (originals.Count == 0) return;
        var snapshot = new Scene();
        foreach (var copy in CloneGroup(originals)) snapshot.Attach(copy,null);
        _clipboard = snapshot;
        _clipboardRoot = _project.Root;
    }

    public IReadOnlyList<Entity> PasteObjects()
    {
        if (IsPlaying || _clipboard == null || _project.Root != _clipboardRoot) return [];
        var parent = (_selection.Active as Entity)?.Parent;
        if (parent?.Scene != _scene) parent = null;
        var copies = CloneGroup(_clipboard.Roots);
        using var group = _undo.BeginGroup("Paste objects");
        foreach (var copy in copies) AddEntity(copy,parent);
        _selection.Select(copies.Cast<object>());
        return copies;
    }

    public IReadOnlyList<Entity> Duplicate(IEnumerable<Entity> entities)
    {
        var scene = _scene;
        var originals = TopMost(entities.Where(e => e.Scene == scene)).ToList();
        if (_waiting is not null) originals.RemoveAll(e => e.Parent is null); // a prefab has one object at the top
        if (originals.Count == 0) return [];

        var copies = CloneGroup(originals);
        _undo.Execute(new UndoableAction(
            originals.Count == 1 ? $"Duplicate {originals[0].Name}" : $"Duplicate {originals.Count} Objects",
            () =>
            {
                for (var i = 0; i < originals.Count; i++)
                {
                    var original = originals[i];
                    var siblings = original.Parent?.Children ?? scene.Roots;
                    scene.Attach(copies[i], original.Parent, siblings.IndexOf(original) + 1);
                }
            },
            () =>
            {
                foreach (var copy in copies) scene.Detach(copy);
                DeselectDetached();
            }));
        _selection.Select(copies);
        return copies;
    }

    public bool SetParent(IEnumerable<Entity> entities, Entity? parent, Entity? insertBefore = null)
    {
        var scene = _scene;
        parent = Under(parent);
        var moving = TopMost(entities.Where(e => e.Scene == scene)).ToList();
        if (moving.Count == 0 || (parent != null && parent.Scene != scene) ||
            (insertBefore != null && insertBefore.Scene != scene)) return false;
        for (var p = parent; p is not null; p = p.Parent)
            if (moving.Contains(p)) return false; // into itself or its own child
        if (insertBefore is not null && (moving.Contains(insertBefore) || insertBefore.Parent != parent)) insertBefore = null;
        if (moving.All(e => e.Parent == parent) && insertBefore is null && moving.All(e => (parent?.Children ?? scene.Roots).IndexOf(e) >= (parent?.Children ?? scene.Roots).Count - moving.Count))
            return false; // already there

        var before = moving.Select(e => (Entity: e, e.Parent, Index: (e.Parent?.Children ?? scene.Roots).IndexOf(e), e.Transform.Position, e.Transform.Rotation, e.Transform.Scale)).ToList();
        // Taken out of a prefab's copy, objects stop being part of it.
        var leaving = moving.Where(e => !Prefabs.IsOwnCopy(e)).Select(e => (Entity: e, Copy: Prefabs.InstanceRootOf(e)))
            .Where(m => m.Copy is not null && (parent is null || Prefabs.InstanceRootOf(parent) != m.Copy)).Select(m => (m.Entity, m.Copy!.Get<PrefabInstance>()!.Prefab)).ToList();
        var prefabIds = leaving.SelectMany(m => m.Entity.SelfAndDescendants()).Select(e => (Entity: e, e.PrefabId)).ToList();
        var name = moving.Count == 1 ? (parent is null ? $"Unparent {moving[0].Name}" : $"Parent {moving[0].Name} to {parent.Name}") : $"Move {moving.Count} Objects";
        _undo.Execute(new UndoableAction(name,
            () =>
            {
                var worlds = moving.ToDictionary(e => e, e => e.Transform.WorldMatrix());
                foreach (var e in moving) scene.Detach(e);
                var siblings = parent?.Children ?? scene.Roots;
                var index = insertBefore is null ? siblings.Count : siblings.IndexOf(insertBefore);
                foreach (var e in moving)
                {
                    scene.Attach(e, parent, index++);
                    KeepWorld(e, worlds[e]);
                }
                foreach (var (e, prefab) in leaving) Prefabs.Loosen(e, prefab);
            },
            () =>
            {
                foreach (var e in moving) scene.Detach(e);
                foreach (var (e, oldParent, oldIndex, position, rotation, scale) in before.OrderBy(b => b.Index))
                {
                    scene.Attach(e, oldParent, oldIndex);
                    (e.Transform.Position, e.Transform.Rotation, e.Transform.Scale) = (position, rotation, scale);
                }
                foreach (var (e, id) in prefabIds) e.PrefabId = id;
            }));
        return true;
    }

    /// <summary>Sets an entity's local transform so its world transform is <paramref name="world"/> under its (new) parent.</summary>
    static void KeepWorld(Entity entity, System.Numerics.Matrix4x4 world)
    {
        var parentWorld = entity.Parent?.Transform.WorldMatrix() ?? System.Numerics.Matrix4x4.Identity;
        if (!System.Numerics.Matrix4x4.Invert(parentWorld, out var inverse)) return;
        if (!System.Numerics.Matrix4x4.Decompose(world * inverse, out var scale, out var rotation, out var position)) return;
        entity.Transform.Position = position;
        entity.Transform.Rotation = Transform.ToEulerDegrees(rotation);
        entity.Transform.Scale = scale;
    }

    public void AddComponent(Entity entity, Component component) =>
        _undo.Execute(new UndoableAction($"Add {component.GetType().Name}", () => entity.Add(component), () => entity.Remove(component)));

    public void RemoveComponent(Entity entity, Component component)
    {
        var index = entity.Components.IndexOf(component);
        if (index < 0) return;
        _undo.Execute(new UndoableAction($"Remove {component.GetType().Name}",
            () => entity.Remove(component),
            () =>
            {
                entity.Add(component);
                entity.Components.Remove(component);
                entity.Components.Insert(Math.Min(index, entity.Components.Count), component);
            }));
    }

    /// <summary>Drops entities whose ancestor is also in the set (acting on the ancestor covers them).</summary>
    static IEnumerable<Entity> TopMost(IEnumerable<Entity> entities)
    {
        var set = entities.ToHashSet();
        if (set.Count <= 1) return set;
        // One hierarchy traversal per multi-selection, rather than one for every selected item.
        return set.First().Scene!.All().Where(e =>
        {
            if (!set.Contains(e)) return false;
            for (var p = e.Parent; p is not null; p = p.Parent)
                if (set.Contains(p)) return false;
            return true;
        });
    }

    internal void ReleaseAssembly(Assembly assembly) => Changed = Delegates.Without(Changed, assembly);
}
