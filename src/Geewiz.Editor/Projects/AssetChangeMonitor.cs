using System.Diagnostics;
using Geewiz.Core;

namespace Geewiz.Editor.Host;

/// <summary>Debounces filesystem noise under Assets/ and keeps the import cache synchronized.</summary>
public sealed class AssetChangeMonitor : IDisposable
{
    readonly Action _synchronize;
    readonly TimeSpan _debounce;
    readonly FileSystemWatcher? _watcher;
    long _lastChange;

    public AssetChangeMonitor(string projectRoot, Action synchronize, TimeSpan? debounce = null, bool watch = true)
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

    void Changed(object sender, FileSystemEventArgs e) => NotifyChanged();
    void Renamed(object sender, RenamedEventArgs e) => NotifyChanged();

    /// <summary>Marks the assets dirty. Public so importers and tests can feed non-filesystem changes through the same debounce.</summary>
    public void NotifyChanged() => Interlocked.Exchange(ref _lastChange, Stopwatch.GetTimestamp());

    /// <summary>Call from the editor thread. Returns true when a synchronization pass ran.</summary>
    public bool Tick()
    {
        var changed = Interlocked.Read(ref _lastChange);
        if (changed == 0 || Stopwatch.GetElapsedTime(changed) < _debounce) return false;
        if (Interlocked.CompareExchange(ref _lastChange, 0, changed) != changed) return false;
        _synchronize();
        return true;
    }

    public void Dispose() => _watcher?.Dispose();
}
