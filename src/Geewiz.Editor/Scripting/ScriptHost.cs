using System.Collections.Concurrent;
using Geewiz.Core;
using Geewiz.Editor.Text;
using Geewiz.Editor.Host.Extensions;
using Geewiz.Projects;
using Geewiz.Scripting;

namespace Geewiz.Editor.Host.Scripting;

public enum ScriptUnitState
{
    /// <summary>Changed; waiting for edits to settle before compiling.</summary>
    Pending,
    Compiling,
    /// <summary>Compiled and loaded.</summary>
    Ready,
    /// <summary>The last compile had errors; the previous good build (if any) is still loaded.</summary>
    Failed,
}

/// <summary>
/// A group of scripts compiled into one assembly: the files directly in Editor/, or one subfolder of it
/// (recursively). A compile error only blocks its own unit.
/// </summary>
public sealed class ScriptUnit
{
    internal ScriptUnit(string name, string folder, bool recursive, ScriptKind kind = ScriptKind.Editor)
    {
        Name = name;
        Folder = folder;
        Recursive = recursive;
        Kind = kind;
    }

    public ScriptKind Kind { get; }

    /// <summary>"Editor" for the root files, "Editor.Tools" for Editor/Tools/.</summary>
    public string Name { get; }
    public string Folder { get; }
    public bool Recursive { get; }

    public ScriptUnitState State { get; internal set; } = ScriptUnitState.Pending;
    public IReadOnlyList<string> Files { get; internal set; } = [];
    public IReadOnlyList<ScriptDiagnostic> Diagnostics { get; internal set; } = [];
    public TimeSpan LastCompileDuration { get; internal set; }
    public DateTime? LastCompiled { get; internal set; }

    /// <summary>The loaded build, if one compiled successfully.</summary>
    public LoadedExtension? Extension { get; internal set; }

    internal DateTime ChangedAt { get; set; } = DateTime.MinValue;
    internal bool ChangedDuringCompile { get; set; }
    internal Task<CompileResult>? Compile { get; set; }
}

/// <summary>
/// Watches a project's Editor/ folder, compiles its scripts with Roslyn on a background thread, and hot
/// reloads them through the <see cref="ExtensionHost"/> (so open panels keep their place and [Persist] state).
/// Call <see cref="Tick"/> once per frame on the main thread.
/// </summary>
/// <param name="gameCompiler">Compiles game scripts (everything in Assets/ outside Editor folders) into one "Game" unit; null for none.</param>
public sealed class ScriptHost(ExtensionHost extensions, ScriptCompiler compiler, ScriptCompiler? gameCompiler = null) : IDisposable
{
    public const string GameUnitName = "Game";

    /// <summary>Inspector layout template files, compiled (checked) with the game scripts.</summary>
    public const string LayoutExtension = GameScriptSource.LayoutExtension;

    /// <summary>
    /// A new game build loaded (or, with null, the game scripts went away). The handler swaps the scene's
    /// script components over to the new types; layouts are the scripts' Inspector designs.
    /// </summary>
    public event Action<LoadedExtension?, IReadOnlyList<LayoutSource>>? GameScriptsChanged;

    /// <summary>Name of the root unit (and prefix of subfolder units).</summary>
    public const string EditorFolderName = "Editor";

    /// <summary>How long to wait after the last file change before compiling (editors often write in bursts).</summary>
    public static TimeSpan Debounce { get; set; } = TimeSpan.FromMilliseconds(250);

    static readonly HashSet<string> IgnoredFolders = new(StringComparer.OrdinalIgnoreCase) { "bin", "obj" };

    readonly List<ScriptUnit> _units = [];
    readonly ConcurrentQueue<string> _changes = new();
    volatile bool _rescanAll;
    FileSystemWatcher? _watcher;

    /// <summary>What the code editor asks for completion lists, signature help and hover tips.</summary>
    public ICodeIntelligence CodeIntelligence => field ??= new ScriptCodeIntelligence(this);

    internal ScriptCompiler CompilerFor(ScriptKind kind) => kind == ScriptKind.Game ? gameCompiler ?? compiler : compiler;

    /// <summary>The unit a script file belongs to; safe to call from other threads (a rescan at that moment just means "not found").</summary>
    internal ScriptUnit? FindUnit(string path)
    {
        try { return UnitFor(path); }
        catch (InvalidOperationException) { return null; }
    }

    public string? ProjectRoot { get; private set; }
    /// <summary>Assets/Editor/: editor scripts, compiled into the editor itself.</summary>
    public string? EditorFolder => ProjectRoot is null ? null : ProjectFolders.Full(ProjectRoot, ProjectFolders.EditorScripts);

    public string? AssetsFolder => ProjectRoot is null ? null : ProjectFolders.Full(ProjectRoot, ProjectFolders.Assets);
    public IReadOnlyList<ScriptUnit> Units => _units;

    /// <summary>True while any unit is waiting to compile or compiling.</summary>
    public bool IsBusy => _units.Any(u => u.State is ScriptUnitState.Pending or ScriptUnitState.Compiling) || !_changes.IsEmpty || _rescanAll;

    public int ErrorCount => _units.Sum(u => u.Diagnostics.Count(d => d.Severity == ScriptSeverity.Error));

    /// <summary>Unloads the current project's scripts and starts watching and compiling <paramref name="root"/>'s.</summary>
    public void OpenProject(string? root)
    {
        CloseProject();
        if (root is null) return;

        ProjectRoot = Path.GetFullPath(root);
        Directory.CreateDirectory(EditorFolder!);
        StartWatching();
        _rescanAll = true;
    }

    public void CloseProject()
    {
        _watcher?.Dispose();
        _watcher = null;
        foreach (var unit in _units) UnloadUnit(unit);
        _units.Clear();
        _changes.Clear();
        ProjectRoot = null;
    }

    /// <summary>Recompiles every unit (e.g. after changing something the watcher can't see).</summary>
    public void RecompileAll() => _rescanAll = true;

    public void Dispose() => _watcher?.Dispose();

    // ---------------------------------------------------------------- per frame

    public void Tick()
    {
        if (ProjectRoot is null) return;

        ProcessChanges();

        var now = DateTime.UtcNow;
        foreach (var unit in _units.ToList())
        {
            if (unit.Compile is { IsCompleted: true } finished)
            {
                unit.Compile = null;
                Apply(unit, finished);
            }

            if (unit.State == ScriptUnitState.Pending && unit.Compile is null && now - unit.ChangedAt >= Debounce)
                StartCompile(unit);
        }
    }

    void ProcessChanges()
    {
        var rescan = _rescanAll;
        _rescanAll = false;
        var touched = new HashSet<ScriptUnit>();

        while (_changes.TryDequeue(out var path))
        {
            var unit = UnitFor(path);
            if (unit is null || !Directory.Exists(unit.Folder)) rescan = true; // new or removed folder
            else touched.Add(unit);
        }

        if (rescan) touched.UnionWith(Rescan());
        foreach (var unit in touched) MarkChanged(unit);
    }

    /// <summary>Re-reads the folder structure; returns every unit that exists afterwards (all need compiling).</summary>
    List<ScriptUnit> Rescan()
    {
        var editor = EditorFolder!;
        var wanted = new List<(string Name, string Folder, bool Recursive)> { (EditorFolderName, editor, false) };
        if (Directory.Exists(editor))
        {
            wanted.AddRange(Directory.EnumerateDirectories(editor)
                .Where(d => !IsIgnored(Path.GetFileName(d)))
                .Order(StringComparer.Ordinal)
                .Select(d => ($"{EditorFolderName}.{Path.GetFileName(d)}", d, true)));
        }

        var wantedKinds = wanted.Select(w => (w.Name, w.Folder, w.Recursive, Kind: ScriptKind.Editor)).ToList();
        if (gameCompiler is not null) wantedKinds.Add((GameUnitName, AssetsFolder!, true, ScriptKind.Game));

        foreach (var gone in _units.Where(u => wantedKinds.All(w => w.Folder != u.Folder || w.Kind != u.Kind)).ToList())
        {
            UnloadUnit(gone);
            _units.Remove(gone);
        }

        foreach (var (name, folder, recursive, kind) in wantedKinds)
            if (_units.All(u => u.Folder != folder || u.Kind != kind))
                _units.Add(new ScriptUnit(name, folder, recursive, kind));

        return _units.ToList();
    }

    void MarkChanged(ScriptUnit unit)
    {
        unit.ChangedAt = DateTime.UtcNow;
        if (unit.Compile is not null) unit.ChangedDuringCompile = true;
        else unit.State = ScriptUnitState.Pending;
    }

    ScriptUnit? UnitFor(string path)
    {
        var full = Path.GetFullPath(path);
        var inEditor = EditorFolder is { } editor && (IsUnder(full, editor) || full == editor);
        // The most specific unit wins: an editor subfolder over the editor root, either over the game unit.
        return _units
            .Where(u => u.Kind == ScriptKind.Game
                ? !inEditor && IsUnder(full, u.Folder) && !InAnyEditorFolder(full, u.Folder)
                : u.Recursive ? IsUnder(full, u.Folder) : string.Equals(Path.GetDirectoryName(full), u.Folder, StringComparison.Ordinal))
            .OrderByDescending(u => u.Kind == ScriptKind.Editor ? 1 : 0)
            .ThenByDescending(u => u.Folder.Length)
            .FirstOrDefault();
    }

    /// <summary>Unity's rule: any folder named Editor holds editor code, not game code.</summary>
    static bool InAnyEditorFolder(string path, string root) =>
        Path.GetRelativePath(root, path).Split(Path.DirectorySeparatorChar).SkipLast(1).Contains(EditorFolderName, StringComparer.OrdinalIgnoreCase);

    void StartCompile(ScriptUnit unit)
    {
        var files = FindFiles(unit);
        unit.Files = files;

        if (files.Count == 0)
        {
            // Nothing to compile (e.g. the last script was deleted): unload whatever was there.
            UnloadUnit(unit);
            unit.Diagnostics = [];
            unit.State = ScriptUnitState.Ready;
            if (unit.Recursive && !Directory.Exists(unit.Folder)) _units.Remove(unit);
            return;
        }

        unit.State = ScriptUnitState.Compiling;
        unit.ChangedDuringCompile = false;
        var assemblyName = unit.Kind == ScriptKind.Game ? GameUnitName : $"Scripts.{unit.Name}";
        var unitCompiler = unit.Kind == ScriptKind.Game ? gameCompiler! : compiler;
        // Builds are kept in Library/ScriptCache, so a project whose scripts haven't changed opens without compiling them.
        var cache = ProjectRoot is null ? null : Path.Combine(ProjectRoot, "Library", "ScriptCache");
        unit.Compile = Task.Run(() => unitCompiler.Compile(assemblyName, files, cacheFolder: cache));
    }

    void Apply(ScriptUnit unit, Task<CompileResult> task)
    {
        if (task.Exception is { } failure)
        {
            unit.State = ScriptUnitState.Failed;
            unit.Diagnostics = [new ScriptDiagnostic(ScriptSeverity.Error, "GW0002", $"The compiler crashed: {failure.InnerException?.Message}", null, 0, 0)];
            Log.Error($"Compiling {unit.Name} crashed: {failure.InnerException}");
            return;
        }

        var result = task.Result;
        unit.LastCompileDuration = result.Duration;
        unit.LastCompiled = DateTime.Now;
        unit.Diagnostics = result.Diagnostics;

        if (result.Success)
        {
            unit.Extension = extensions.LoadScript(unit.Name, unit.Folder, result.Image!, result.Pdb, replacing: unit.Extension);
            unit.State = ScriptUnitState.Ready;
            if (unit.Kind == ScriptKind.Game) ScriptDebugger.SetPoints(result.DebugPoints ?? []); // before the scene's scripts are swapped over to the new build
            if (unit.Kind == ScriptKind.Game) RaiseGameScriptsChanged(unit.Extension, result.Layouts ?? []);
            Log.Info(result.FromCache
                ? $"Loaded {unit.Name} ({unit.Files.Count} file{(unit.Files.Count == 1 ? "" : "s")}, unchanged) from the script cache in {result.Duration.TotalMilliseconds:F0} ms."
                : $"Compiled {unit.Name} ({unit.Files.Count} file{(unit.Files.Count == 1 ? "" : "s")}) in {result.Duration.TotalMilliseconds:F0} ms.");
        }
        else
        {
            unit.State = ScriptUnitState.Failed;
            var kept = unit.Extension is { State: ExtensionState.Loaded } ? " The previous build is still running." : "";
            Log.Warning($"{unit.Name} has {result.ErrorCount} compile error{(result.ErrorCount == 1 ? "" : "s")}.{kept}");
        }

        foreach (var diagnostic in result.Diagnostics)
        {
            var text = diagnostic.File is null ? diagnostic.ToString() : $"{diagnostic.File}({diagnostic.Line},{diagnostic.Column}): {diagnostic.Severity.ToString().ToLowerInvariant()} {diagnostic.Id}: {diagnostic.Message}";
            if (diagnostic.Severity == ScriptSeverity.Error) Log.Error(text);
            else Log.Warning(text);
        }

        if (unit.ChangedDuringCompile) MarkChanged(unit);
    }

    void UnloadUnit(ScriptUnit unit)
    {
        var had = unit.Extension is { State: ExtensionState.Loaded };
        if (unit.Extension is { State: ExtensionState.Loaded } loaded) extensions.Unload(loaded);
        unit.Extension = null;
        if (had && unit.Kind == ScriptKind.Game)
        {
            ScriptDebugger.SetPoints([]);
            RaiseGameScriptsChanged(null, []);
        }
    }

    void RaiseGameScriptsChanged(LoadedExtension? build, IReadOnlyList<LayoutSource> layouts)
    {
        try { GameScriptsChanged?.Invoke(build, layouts); }
        catch (Exception e) { Log.Error($"Updating the scene's scripts failed: {e}"); }
    }

    static List<string> FindFiles(ScriptUnit unit)
    {
        if (!Directory.Exists(unit.Folder)) return [];
        if (unit.Kind == ScriptKind.Game) // C# scripts, plus .layout files (Inspector layout templates)
            return Directory.EnumerateFiles(unit.Folder, "*", SearchOption.AllDirectories)
                .Where(f => f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) || f.EndsWith(LayoutExtension, StringComparison.OrdinalIgnoreCase))
                .Where(f => !Path.GetRelativePath(unit.Folder, f).Split(Path.DirectorySeparatorChar).SkipLast(1)
                    .Any(part => IsIgnored(part) || part.Equals(EditorFolderName, StringComparison.OrdinalIgnoreCase)))
                .Where(f => !IsIgnored(Path.GetFileName(f)))
                .Order(StringComparer.Ordinal).ToList();
        var files = unit.Recursive
            ? Directory.EnumerateFiles(unit.Folder, "*.cs", SearchOption.AllDirectories)
                .Where(f => !Path.GetRelativePath(unit.Folder, f).Split(Path.DirectorySeparatorChar).SkipLast(1).Any(IsIgnored))
            : Directory.EnumerateFiles(unit.Folder, "*.cs", SearchOption.TopDirectoryOnly);
        return files.Where(f => !IsIgnored(Path.GetFileName(f))).Order(StringComparer.Ordinal).ToList();
    }

    static bool IsIgnored(string name) => name.StartsWith('.') || IgnoredFolders.Contains(name);

    static bool IsUnder(string path, string folder) =>
        path.StartsWith(folder.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.Ordinal);

    // ---------------------------------------------------------------- file watching (background threads)

    void StartWatching()
    {
        _watcher = new FileSystemWatcher(AssetsFolder!)
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
        };
        _watcher.Changed += (_, e) => OnFileEvent(e.FullPath);
        _watcher.Created += (_, e) => OnFileEvent(e.FullPath);
        _watcher.Deleted += (_, e) => OnFileEvent(e.FullPath);
        _watcher.Renamed += (_, e) => { OnFileEvent(e.OldFullPath); OnFileEvent(e.FullPath); };
        _watcher.Error += (_, _) => _rescanAll = true; // e.g. buffer overflow: we may have missed events
        _watcher.EnableRaisingEvents = true;
    }

    void OnFileEvent(string path)
    {
        // Script files, and directories (which have no extension); ignore everything else.
        var extension = Path.GetExtension(path);
        if (extension.Length == 0 || extension.Equals(".cs", StringComparison.OrdinalIgnoreCase) || extension.Equals(LayoutExtension, StringComparison.OrdinalIgnoreCase))
            _changes.Enqueue(path);
    }
}
