using System.Diagnostics;
using Geewiz.Core;

namespace Geewiz.Editor.Host;

/// <summary>Debounces filesystem noise under Assets/ and keeps the import cache synchronized.</summary>
public sealed class AssetChangeMonitor : IDisposable
{
    readonly Action<IReadOnlyCollection<string>> _synchronize;
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _paths = new();
    readonly TimeSpan _debounce;
    readonly FileSystemWatcher? _watcher;
    long _lastChange;

    public AssetChangeMonitor(string projectRoot, Action synchronize, TimeSpan? debounce = null, bool watch = true)
        : this(projectRoot, _ => synchronize(), debounce, watch) { }

    /// <param name="synchronize">Given the files that changed (full paths; renames give both names).</param>
    public AssetChangeMonitor(string projectRoot, Action<IReadOnlyCollection<string>> synchronize, TimeSpan? debounce = null, bool watch = true)
    {
        _synchronize = synchronize;
        _debounce = debounce ?? TimeSpan.FromMilliseconds(300);
        var assets = Path.Combine(projectRoot, "Assets");
        if (!watch || !Directory.Exists(assets)) return;

        _watcher = new FileSystemWatcher(assets)
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
            EnableRaisingEvents = true,
        };
        _watcher.Created += Changed;
        _watcher.Changed += Changed;
        _watcher.Deleted += Changed;
        _watcher.Renamed += Renamed;
        _watcher.Error += (_, e) => Log.Warning($"Asset watcher needs a project refresh: {e.GetException().Message}");
    }

    void Changed(object sender, FileSystemEventArgs e)
    {
        _paths[e.FullPath] = 0;
        NotifyChanged();
    }

    void Renamed(object sender, RenamedEventArgs e)
    {
        _paths[e.OldFullPath] = 0;
        _paths[e.FullPath] = 0;
        NotifyChanged();
    }

    /// <summary>Marks the assets dirty. Public so importers and tests can feed non-filesystem changes through the same debounce.</summary>
    public void NotifyChanged() => Interlocked.Exchange(ref _lastChange, Stopwatch.GetTimestamp());

    /// <summary>Call from the editor thread. Returns true when a synchronization pass ran.</summary>
    public bool Tick()
    {
        var changed = Interlocked.Read(ref _lastChange);
        if (changed == 0 || Stopwatch.GetElapsedTime(changed) < _debounce) return false;
        if (Interlocked.CompareExchange(ref _lastChange, 0, changed) != changed) return false;
        var paths = new List<string>();
        foreach (var path in _paths.Keys)
            if (_paths.TryRemove(path, out _)) paths.Add(path);
        _synchronize(paths);
        return true;
    }

    public void Dispose() => _watcher?.Dispose();
}
