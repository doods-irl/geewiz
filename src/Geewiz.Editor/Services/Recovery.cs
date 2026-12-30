using System.Text.Json;
using Geewiz.Core;
using Geewiz.Editor.Builtins;

namespace Geewiz.Editor.Host.Services;

/// <summary>
/// Keeps copies of unsaved work, so a crash or a power cut doesn't lose it. While the scene or a code file has unsaved changes, a
/// copy is written at most every <see cref="Interval"/> (only after something changed) into the project's
/// <c>Library/Recovery/&lt;session&gt;/</c>, never over your own files. Saving clears it, and so does quitting normally. A session
/// holds a lock on its folder, so a folder whose lock is free was left by an editor that didn't get to quit: the next time the
/// project opens, the Recover Unsaved Work window offers what's in it.
/// </summary>
public sealed class Recovery : IDisposable
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(20);

    const string SceneFileName = "scene.scene", SceneInfoName = "scene.json", PrefabName = "prefab.txt", PrefabInfoName = "prefab.json", CodeFolder = "code", CodeIndexName = "index.json", LockName = "lock";

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    readonly IEditorContext _editor;
    readonly SceneService _scenes;
    readonly string _session = $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Environment.ProcessId}";
    string? _root;
    FileStream? _lock;
    long _lastWrite;
    int _sceneEdits;
    bool _sceneWritten;
    string _codeKey = "";
    Task _writing = Task.CompletedTask;

    public Recovery(IEditorContext editor, SceneService scenes)
    {
        _editor = editor;
        _scenes = scenes;
        editor.Undo.Changed += () => { _sceneEdits++; _prefabEdits++; };
        editor.Scenes.Changed += () => { _sceneEdits++; _sceneWritten = false; };
    }

    /// <summary>The project's folder of recovery copies.</summary>
    public static string FolderOf(string projectRoot) => Path.Combine(projectRoot, "Library", "Recovery");

    string? Own => _root is null ? null : Path.Combine(FolderOf(_root), _session);

    /// <summary>Once a frame: notices a project change, and writes copies when they're due.</summary>
    public void Tick()
    {
        if (_editor.Project.Root != _root) Switch(_editor.Project.Root);
        if (_root is null || Environment.TickCount64 - _lastWrite < Interval.TotalMilliseconds) return;
        _lastWrite = Environment.TickCount64;
        Write();
    }

    void Switch(string? root)
    {
        Finish();
        _root = root;
        (_sceneWritten, _prefabWritten) = (false, false);
        _codeKey = "";
        _lastWrite = Environment.TickCount64;
    }

    /// <summary>Writes (or clears) the copies now, from the editor's thread; the files are written on a worker.</summary>
    public void Write()
    {
        if (Own is not { } own) return;

        WritePrefab(own);
        var (scene, unsaved) = _scenes.SceneBehind;
        if (unsaved)
        {
            if (_sceneEdits > 0 || !_sceneWritten)
            {
                var text = SceneFile.Serialize(scene);
                var info = new SceneInfo(_scenes.ScenePath, scene.Name, DateTime.UtcNow);
                _sceneEdits = 0;
                _sceneWritten = true;
                Queue(() =>
                {
                    Lock(own);
                    WriteAtomically(Path.Combine(own, SceneFileName), text);
                    WriteAtomically(Path.Combine(own, SceneInfoName), JsonSerializer.Serialize(info, Json));
                });
            }
        }
        else if (_sceneWritten)
        {
            _sceneWritten = false;
            Queue(() => { Delete(Path.Combine(own, SceneInfoName)); Delete(Path.Combine(own, SceneFileName)); });
        }

        var root = _root!;
        var dirty = CodeDocuments.All
            .Where(d => d.IsDirty && d.Path is { } p && Path.GetFullPath(p).StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            .ToList();
        var key = string.Join("|", dirty.Select(d => $"{d.Path}#{d.Version}"));
        if (key == _codeKey) return;
        _codeKey = key;
        var copies = dirty.Select(d => (Relative: Path.GetRelativePath(root, d.Path!).Replace('\\', '/'), d.Text)).ToList();
        Queue(() =>
        {
            var folder = Path.Combine(own, CodeFolder);
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
            if (copies.Count == 0) return;
            Lock(own);
            Directory.CreateDirectory(folder);
            var index = new List<CodeInfo>();
            for (var i = 0; i < copies.Count; i++)
            {
                var name = $"{i}.txt";
                WriteAtomically(Path.Combine(folder, name), copies[i].Text);
                index.Add(new CodeInfo(copies[i].Relative, name, DateTime.UtcNow));
            }
            WriteAtomically(Path.Combine(folder, CodeIndexName), JsonSerializer.Serialize(index, Json));
        });
    }

    bool _prefabWritten;
    int _prefabEdits;

    /// <summary>The prefab open by itself, when it has unsaved changes; the scene behind it is kept as usual.</summary>
    void WritePrefab(string own)
    {
        if (_scenes is { EditingPrefab: { } reference, HasUnsavedChanges: true })
        {
            if (_prefabWritten && _prefabEdits == 0) return;
            var text = Prefabs.ToText(_scenes.Active.Roots[0]);
            var info = new SceneInfo(reference, System.IO.Path.GetFileNameWithoutExtension(reference), DateTime.UtcNow);
            (_prefabWritten, _prefabEdits) = (true, 0);
            Queue(() =>
            {
                Lock(own);
                WriteAtomically(Path.Combine(own, PrefabName), text);
                WriteAtomically(Path.Combine(own, PrefabInfoName), JsonSerializer.Serialize(info, Json));
            });
        }
        else if (_prefabWritten)
        {
            _prefabWritten = false;
            Queue(() => { Delete(Path.Combine(own, PrefabInfoName)); Delete(Path.Combine(own, PrefabName)); });
        }
    }

    /// <summary>Waits for copies being written (tests, and quitting).</summary>
    public void Flush()
    {
        try { _writing.Wait(TimeSpan.FromSeconds(5)); }
        catch (AggregateException) { }
    }

    void Queue(Action write) => _writing = _writing.ContinueWith(_ =>
    {
        try { write(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Warning($"Couldn't keep a recovery copy: {e.Message}"); }
    }, TaskScheduler.Default);

    /// <summary>This session's claim on its folder: while it's held, no other editor offers the folder as left over.</summary>
    void Lock(string own)
    {
        if (_lock is not null) return;
        Directory.CreateDirectory(own);
        _lock = new FileStream(Path.Combine(own, LockName), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    /// <summary>
    /// Quitting normally (or closing the project): once everything is saved the copies go; if something couldn't be saved they stay,
    /// and the next session offers them.
    /// </summary>
    public void Finish()
    {
        if (Own is not { } own) return;
        Flush();
        var unsaved = _scenes.HasUnsavedChanges || _scenes.SceneBehind.Dirty || CodeDocuments.All.Any(d => d.IsDirty);
        _lock?.Dispose();
        _lock = null;
        if (!unsaved && Directory.Exists(own))
        {
            try { Directory.Delete(own, recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        if (Directory.Exists(FolderOf(_root!)) && !Directory.EnumerateFileSystemEntries(FolderOf(_root!)).Any())
            Directory.Delete(FolderOf(_root!));
    }

    public void Dispose() => Finish();

    static void WriteAtomically(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        File.WriteAllText(temp, text);
        File.Move(temp, path, overwrite: true);
    }

    static void Delete(string path)
    {
        if (File.Exists(path)) File.Delete(path);
    }

    // ---------------------------------------------------------------- what's left over

    public sealed record SceneInfo(string? Path, string Name, DateTime Time);
    public sealed record CodeInfo(string Path, string File, DateTime Time);

    /// <summary>One thing a past session left unsaved: a scene, or a code file (by project path), with the text to restore.</summary>
    public sealed record Item(string Folder, bool IsScene, string? Path, string Name, DateTime Time, string Text)
    {
        /// <summary>The objects of a prefab that was open by itself.</summary>
        public bool IsPrefab { get; init; }
    }

    /// <summary>
    /// What earlier sessions of this project left unsaved and nobody is still editing (their folders aren't locked), newest first.
    /// Copies identical to the file on disk (it was saved after all) are left out and their folders tidied away.
    /// </summary>
    public static List<Item> LeftOver(string projectRoot)
    {
        var found = new List<Item>();
        var folder = FolderOf(projectRoot);
        if (!Directory.Exists(folder)) return found;
        foreach (var session in Directory.EnumerateDirectories(folder))
        {
            if (InUse(session)) continue;
            var items = new List<Item>();
            try
            {
                var sceneInfo = Path.Combine(session, SceneInfoName);
                if (File.Exists(sceneInfo) && File.Exists(Path.Combine(session, SceneFileName))
                    && JsonSerializer.Deserialize<SceneInfo>(File.ReadAllText(sceneInfo), Json) is { } info)
                    items.Add(new Item(session, true, info.Path, info.Name, info.Time, File.ReadAllText(Path.Combine(session, SceneFileName))));
                var prefabInfo = Path.Combine(session, PrefabInfoName);
                if (File.Exists(prefabInfo) && File.Exists(Path.Combine(session, PrefabName))
                    && JsonSerializer.Deserialize<SceneInfo>(File.ReadAllText(prefabInfo), Json) is { } prefab)
                    items.Add(new Item(session, false, prefab.Path, prefab.Name, prefab.Time, File.ReadAllText(Path.Combine(session, PrefabName))) { IsPrefab = true });
                var index = Path.Combine(session, CodeFolder, CodeIndexName);
                if (File.Exists(index) && JsonSerializer.Deserialize<List<CodeInfo>>(File.ReadAllText(index), Json) is { } code)
                    foreach (var entry in code)
                        if (File.Exists(Path.Combine(session, CodeFolder, entry.File)))
                            items.Add(new Item(session, false, entry.Path, System.IO.Path.GetFileName(entry.Path), entry.Time, File.ReadAllText(Path.Combine(session, CodeFolder, entry.File))));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { continue; }

            var useful = items.Where(i => !SameAsDisk(projectRoot, i)).ToList();
            if (useful.Count == 0) { TryDelete(session); continue; }
            found.AddRange(useful);
        }
        return [.. found.OrderByDescending(i => i.Time)];
    }

    static bool InUse(string session)
    {
        var path = Path.Combine(session, LockName);
        if (!File.Exists(path)) return false;
        try
        {
            using var probe = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return false;
        }
        catch (IOException) { return true; }
    }

    static bool SameAsDisk(string root, Item item)
    {
        if (item.Path is null) return false;
        var file = Path.Combine(root, item.Path.Replace('/', Path.DirectorySeparatorChar));
        try
        {
            if (!File.Exists(file)) return false;
            var disk = File.ReadAllText(file).Replace("\r\n", "\n");
            if (disk == item.Text.Replace("\r\n", "\n")) return true;
            // A scene is compared as the editor would write it (the file may be formatted differently).
            return item.IsScene && SceneFile.Serialize(SceneFile.Deserialize(disk)) == item.Text;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException) { return false; }
    }

    /// <summary>Puts a copy back: a scene becomes the open scene (unsaved, at its old file); a code file's text goes into its document, as an edit you can undo.</summary>
    public void Restore(Item item)
    {
        if (_editor.Project.Root is not { } root) return;
        if (item.IsScene)
        {
            _scenes.Recover(SceneFile.Deserialize(item.Text), item.Path);
            Log.Info($"Recovered the unsaved scene \"{item.Name}\". Save it (Cmd+S) to keep it.");
        }
        else if (item.IsPrefab)
        {
            if (!_scenes.OpenPrefab(item.Path!, item.Text)) return; // kept, to try again
            Log.Info($"Recovered unsaved changes to the prefab \"{item.Name}\". Save it (Cmd+S) to keep them.");
        }
        else if (item.Path is { } relative)
        {
            var file = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(file))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllText(file, ""); // it was deleted since: it comes back with the recovered text, unsaved
            }
            if (CodeDocuments.Get(file) is { } document && document.Text != item.Text.Replace("\r\n", "\n"))
            {
                document.SelectAll();
                document.Paste(item.Text);
            }
            _editor.Project.OpenInCodeEditor(file);
            Log.Info($"Recovered unsaved changes to {relative}. Save the file to keep them.");
        }
        Forget(item);
    }

    /// <summary>Drops a copy without restoring it.</summary>
    public static void Forget(Item item)
    {
        try
        {
            if (item.IsScene)
            {
                Delete(Path.Combine(item.Folder, SceneInfoName));
                Delete(Path.Combine(item.Folder, SceneFileName));
            }
            else if (item.IsPrefab)
            {
                Delete(Path.Combine(item.Folder, PrefabInfoName));
                Delete(Path.Combine(item.Folder, PrefabName));
            }
            else
            {
                var index = Path.Combine(item.Folder, CodeFolder, CodeIndexName);
                if (File.Exists(index) && JsonSerializer.Deserialize<List<CodeInfo>>(File.ReadAllText(index), Json) is { } code)
                {
                    foreach (var entry in code.Where(e => e.Path == item.Path)) Delete(Path.Combine(item.Folder, CodeFolder, entry.File));
                    var left = code.Where(e => e.Path != item.Path).ToList();
                    if (left.Count > 0) WriteAtomically(index, JsonSerializer.Serialize(left, Json));
                    else Delete(index);
                }
            }
            if (!Directory.EnumerateFiles(item.Folder, "*", SearchOption.AllDirectories).Any(f => !f.EndsWith(LockName, StringComparison.Ordinal))) TryDelete(item.Folder);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { Log.Warning($"Couldn't remove a recovery copy: {e.Message}"); }
    }

    static void TryDelete(string folder)
    {
        try { Directory.Delete(folder, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
