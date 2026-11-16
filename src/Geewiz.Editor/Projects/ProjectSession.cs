using Geewiz.Core;
using Geewiz.Projects;

namespace Geewiz.Editor.Host;

/// <summary>
/// The open project, in either form: a folder (edited in place, nothing to save) or a .geewiz file
/// (edited in an unpacked working copy and packed back on Save / Close).
/// </summary>
public sealed class ProjectSession : IDisposable
{
    /// <summary>How long to wait after a file change before re-checking for unsaved changes.</summary>
    static readonly TimeSpan RecheckDelay = TimeSpan.FromMilliseconds(400);

    readonly WorkingCopy? _workingCopy;
    readonly FileSystemWatcher? _watcher;
    volatile bool _changed;
    DateTime _changedAt;

    ProjectSession(string location, string root, ProjectManifest manifest, WorkingCopy? workingCopy)
    {
        Location = location;
        Root = root;
        Name = manifest.Name;
        _workingCopy = workingCopy;
        HasUnsavedChanges = workingCopy?.Recovered ?? false;

        if (workingCopy is not null)
        {
            _watcher = new FileSystemWatcher(root) { IncludeSubdirectories = true };
            FileSystemEventHandler changed = (_, _) => _changed = true;
            _watcher.Changed += changed;
            _watcher.Created += changed;
            _watcher.Deleted += changed;
            _watcher.Renamed += (_, _) => _changed = true;
            _watcher.EnableRaisingEvents = true;
        }
    }

    /// <summary>What the user opened: the project folder or the .geewiz file.</summary>
    public string Location { get; }

    /// <summary>The folder the editor works in (the project folder, or the .geewiz's working copy).</summary>
    public string Root { get; }

    public string Name { get; }
    public bool IsArchive => _workingCopy is not null;

    /// <summary>Only .geewiz projects can have unsaved changes; folders are always saved.</summary>
    public bool HasUnsavedChanges { get; private set; }

    /// <param name="workingCopies">Where .geewiz files are unpacked while open.</param>
    public static ProjectSession Open(string location, string workingCopies)
    {
        location = Path.GetFullPath(location.TrimEnd(Path.DirectorySeparatorChar));

        if (ProjectArchive.IsArchivePath(location))
        {
            var copy = WorkingCopy.Open(location, workingCopies);
            try
            {
                if (copy.Recovered) Log.Warning($"Recovered unsaved changes to {Path.GetFileName(location)} from the last session.");
                if (copy.SetAsidePath is { } aside)
                    Log.Warning($"{Path.GetFileName(location)} changed since your last session, which had unsaved edits. Those edits were kept in {aside}");
                var manifest = ProjectManifest.TryLoad(copy.Directory) ?? throw new InvalidDataException($"{location} has no project.json.");
                ProjectFolders.Upgrade(copy.Directory);
                return new ProjectSession(location, copy.Directory, manifest, copy);
            }
            catch
            {
                copy.Dispose();
                throw;
            }
        }

        if (!Directory.Exists(location))
            throw new DirectoryNotFoundException($"{location} doesn't exist. Open a project folder or a {ProjectArchive.Extension} file.");

        var existing = ProjectManifest.TryLoad(location);
        if (existing is null)
        {
            // A plain folder (e.g. from before projects had a manifest): make it a project.
            existing = new ProjectManifest { Name = Path.GetFileName(location) };
            existing.Save(location);
            Log.Info($"Created {ProjectManifest.FileName} in {location}.");
        }
        ProjectFolders.Upgrade(location);
        return new ProjectSession(location, location, existing, workingCopy: null);
    }

    /// <summary>Creates a new, empty project and returns its location (a folder or a .geewiz file).</summary>
    public static string Create(string name, string parentFolder, bool asArchive)
    {
        var folder = Path.Combine(parentFolder, name);
        var location = asArchive ? folder + ProjectArchive.Extension : folder;
        if (Directory.Exists(location) || File.Exists(location)) throw new IOException($"{location} already exists.");

        var root = asArchive ? Path.Combine(Path.GetTempPath(), "geewiz-new-" + Guid.NewGuid().ToString("N")) : folder;
        try
        {
            ProjectFolders.Create(root);
            new ProjectManifest { Name = name }.Save(root);
            File.WriteAllText(Path.Combine(root, ".gitignore"), "# Local and derived files; everything else is the project.\nLibrary/\n*.tmp\n.DS_Store\n");
            File.WriteAllText(Path.Combine(root, ".gitattributes"),
                "# Packed Geewiz files are zips: never merge them as text. With the optional \"geewiz\" diff driver\n" +
                "# (see the Geewiz README), git diff lists which files inside them changed.\n" +
                "*.geewiz -text -merge diff=geewiz\n*.gwpkg -text -merge diff=geewiz\n" +
                "# Scenes and prefabs merge by object id once each clone runs \"setup-git\" (see the README); until then git falls back to a text merge.\n" +
                "*.scene merge=geewiz\n*.prefab merge=geewiz\n");
            if (asArchive) ProjectArchive.Pack(root, location);
        }
        finally
        {
            if (asArchive && Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
        return location;
    }

    /// <summary>Call once per frame: re-checks for unsaved changes shortly after files change.</summary>
    public void Tick()
    {
        if (_workingCopy is null) return;
        if (_changed)
        {
            _changed = false;
            _changedAt = DateTime.UtcNow;
            _recheckPending = true;
        }
        if (_recheckPending && DateTime.UtcNow - _changedAt >= RecheckDelay)
        {
            _recheckPending = false;
            try { HasUnsavedChanges = _workingCopy.HasUnsavedChanges(); }
            catch (IOException) { _recheckPending = true; } // a file was mid-write; try again
        }
    }

    bool _recheckPending;

    /// <summary>Packs a .geewiz project back into its file. Returns false for folders (always saved) or when nothing changed.</summary>
    public bool Save()
    {
        if (_workingCopy is null) return false;
        var saved = _workingCopy.Save();
        HasUnsavedChanges = false;
        if (saved) Log.Info($"Saved {Path.GetFileName(Location)}.");
        return saved;
    }

    /// <summary>Saves (for .geewiz) and releases the project.</summary>
    public void Close()
    {
        _watcher?.Dispose();
        if (_workingCopy is null) return;
        try
        {
            _workingCopy.Close();
            Log.Info($"Saved and closed {Path.GetFileName(Location)}.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            // The working copy stays on disk, so the next open recovers it.
            Log.Error($"Couldn't save {Location}: {e.Message}. Your changes are kept and will be recovered when you reopen it.");
            _workingCopy.Dispose();
        }
    }

    public void Dispose()
    {
        _watcher?.Dispose();
        _workingCopy?.Dispose();
    }
}

