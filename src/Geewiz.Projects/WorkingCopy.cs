using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Geewiz.Core;

namespace Geewiz.Projects;

/// <summary>
/// An unpacked, editable copy of a .geewiz file. The editor works in the folder; <see cref="Save"/> packs it
/// back into the .geewiz. If the editor stops without saving, the next <see cref="Open"/> recovers the changes
/// (or, if the .geewiz was changed elsewhere in the meantime, sets them aside instead of losing either).
/// </summary>
public sealed class WorkingCopy : IDisposable
{
    sealed record State(string ArchivePath, string ArchiveSha256, string SavedContentHash);

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    readonly string _statePath;
    readonly string _lockPath;
    State _state;

    WorkingCopy(string archivePath, string directory, string statePath, string lockPath, State state)
    {
        ArchivePath = archivePath;
        Directory = directory;
        _statePath = statePath;
        _lockPath = lockPath;
        _state = state;
    }

    /// <summary>The .geewiz file.</summary>
    public string ArchivePath { get; }

    /// <summary>The unpacked project the editor works in.</summary>
    public string Directory { get; }

    /// <summary>Set when Open found unsaved changes from a previous session and kept them.</summary>
    public bool Recovered { get; private init; }

    /// <summary>Set when Open had to move unsaved changes aside because the .geewiz had changed; where they went.</summary>
    public string? SetAsidePath { get; private init; }

    /// <param name="cacheRoot">Where working copies live (e.g. the editor's settings folder / WorkingCopies).</param>
    public static WorkingCopy Open(string archivePath, string cacheRoot)
    {
        archivePath = Path.GetFullPath(archivePath);
        if (!File.Exists(archivePath)) throw new FileNotFoundException("Project file not found.", archivePath);

        var id = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(archivePath)))[..16];
        var directory = Path.Combine(cacheRoot, id, Path.GetFileNameWithoutExtension(archivePath));
        var statePath = Path.Combine(cacheRoot, id, "state.json");
        var lockPath = Path.Combine(cacheRoot, id, "lock");
        System.IO.Directory.CreateDirectory(Path.GetDirectoryName(statePath)!);

        TakeLock(lockPath, archivePath);
        try
        {
            var archiveSha = ProjectArchive.FileSha256(archivePath);
            var previous = ReadState(statePath);
            var recovered = false;
            string? setAside = null;

            if (previous is not null && System.IO.Directory.Exists(directory) && ProjectFiles.ContentHash(directory) != previous.SavedContentHash)
            {
                if (previous.ArchiveSha256 == archiveSha)
                {
                    recovered = true; // unsaved work from last time, and the .geewiz hasn't moved on: keep it
                }
                else
                {
                    // Both changed: don't pick a winner. Keep the old edits next to the project file.
                    setAside = Path.Combine(Path.GetDirectoryName(archivePath)!,
                        $"{Path.GetFileNameWithoutExtension(archivePath)} (recovered {DateTime.Now:yyyy-MM-dd HHmm})");
                    System.IO.Directory.Move(directory, setAside);
                }
            }

            if (!recovered)
            {
                if (System.IO.Directory.Exists(directory)) System.IO.Directory.Delete(directory, recursive: true);
                ProjectArchive.Unpack(archivePath, directory);
            }

            var state = recovered ? previous! : new State(archivePath, archiveSha, ProjectFiles.ContentHash(directory));
            WriteState(statePath, state);
            return new WorkingCopy(archivePath, directory, statePath, lockPath, state) { Recovered = recovered, SetAsidePath = setAside };
        }
        catch
        {
            File.Delete(lockPath);
            throw;
        }
    }

    /// <summary>True when the folder's content differs from what was last saved into the .geewiz.</summary>
    public bool HasUnsavedChanges() => ProjectFiles.ContentHash(Directory) != _state.SavedContentHash;

    /// <summary>Packs the working folder into the .geewiz (atomically). Returns false when there was nothing to save.</summary>
    public bool Save()
    {
        var content = ProjectFiles.ContentHash(Directory);
        if (content == _state.SavedContentHash && File.Exists(ArchivePath)) return false;

        var sha = ProjectArchive.Pack(Directory, ArchivePath);
        _state = _state with { ArchiveSha256 = sha, SavedContentHash = content };
        WriteState(_statePath, _state);
        return true;
    }

    /// <summary>Saves, then removes the working folder. If saving fails the folder is kept for recovery.</summary>
    public void Close()
    {
        Save();
        System.IO.Directory.Delete(Path.GetDirectoryName(_statePath)!, recursive: true);
    }

    /// <summary>Releases the lock without saving or deleting (the next Open recovers any changes).</summary>
    public void Dispose()
    {
        if (File.Exists(_lockPath)) File.Delete(_lockPath);
    }

    static void TakeLock(string lockPath, string archivePath)
    {
        if (File.Exists(lockPath) && int.TryParse(File.ReadAllText(lockPath), out var pid) && pid != Environment.ProcessId && IsRunning(pid))
            throw new IOException($"{Path.GetFileName(archivePath)} is already open in another Geewiz window (process {pid}).");
        File.WriteAllText(lockPath, Environment.ProcessId.ToString());
    }

    static bool IsRunning(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    static State? ReadState(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            return JsonSerializer.Deserialize<State>(File.ReadAllText(path), Json);
        }
        catch (JsonException e)
        {
            Log.Warning($"Ignoring unreadable working copy state {path}: {e.Message}");
            return null;
        }
    }

    static void WriteState(string path, State state) => File.WriteAllText(path, JsonSerializer.Serialize(state, Json));
}
