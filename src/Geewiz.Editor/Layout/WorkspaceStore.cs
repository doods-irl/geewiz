using System.Text.Json;
using Geewiz.Core;

namespace Geewiz.Editor.Host.Layout;

/// <param name="Data">The panel's [Persist] fields, if any.</param>
public sealed record PanelState(string Type, string Instance, Dictionary<string, JsonElement>? Data = null);

/// <summary>Everything needed to restore a workspace: which panels are open and how they are docked.</summary>
public sealed record WorkspaceState
{
    public const int CurrentVersion = 1;

    public int Version { get; init; } = CurrentVersion;
    public List<PanelState> Panels { get; init; } = [];

    /// <summary>ImGui's own ini text: window positions, sizes and the dock node tree.</summary>
    public string ImGuiIni { get; init; } = "";

    public Dictionary<DockZone, uint> Zones { get; init; } = [];

    /// <summary>
    /// Every panel kind that existed when this was saved. Default panels added to the editor later (missing
    /// here) are opened when the workspace is restored, so updates don't hide new panels. Null in older files.
    /// </summary>
    public List<string>? KnownPanels { get; init; }
}

/// <summary>
/// Reads and writes the session workspace (workspace.json) and named layouts (Layouts/*.json)
/// under the editor's settings directory.
/// </summary>
public sealed class WorkspaceStore(string rootDirectory)
{
    const int MaxNameLength = 64;

    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
    };

    public string RootDirectory { get; } = rootDirectory;
    public string WorkspacePath => Path.Combine(RootDirectory, "workspace.json");
    public string LayoutsDirectory => Path.Combine(RootDirectory, "Layouts");

    public WorkspaceState? LoadWorkspace() => Read(WorkspacePath);

    public void SaveWorkspace(WorkspaceState state) => Write(WorkspacePath, state);

    public IReadOnlyList<string> ListLayouts() =>
        Directory.Exists(LayoutsDirectory)
            ? Directory.EnumerateFiles(LayoutsDirectory, "*.json")
                .Select(Path.GetFileNameWithoutExtension)
                .OfType<string>()
                .Order(StringComparer.OrdinalIgnoreCase)
                .ToList()
            : [];

    public WorkspaceState? LoadLayout(string name) => Read(LayoutPath(name));

    public void SaveLayout(string name, WorkspaceState state) => Write(LayoutPath(name), state);

    public bool DeleteLayout(string name)
    {
        var path = LayoutPath(name);
        if (!File.Exists(path)) return false;
        File.Delete(path);
        return true;
    }

    public bool LayoutExists(string name) => File.Exists(LayoutPath(name));

    /// <summary>A trimmed name safe to use as a file name, or null with a reason why not.</summary>
    public static string? ValidateLayoutName(string name, out string? error)
    {
        name = name.Trim();
        error = name.Length switch
        {
            0 => "Enter a name.",
            > MaxNameLength => $"Use at most {MaxNameLength} characters.",
            _ when name.StartsWith('.') => "Names can't start with a dot.",
            _ when name.IndexOfAny(['/', '\\', ':', '*', '?', '"', '<', '>', '|']) >= 0 || name.Any(char.IsControl)
                => "Names can't contain / \\ : * ? \" < > |",
            _ => null,
        };
        return error is null ? name : null;
    }

    string LayoutPath(string name)
    {
        var valid = ValidateLayoutName(name, out var error) ?? throw new ArgumentException(error, nameof(name));
        return Path.Combine(LayoutsDirectory, valid + ".json");
    }

    static WorkspaceState? Read(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            var state = JsonSerializer.Deserialize<WorkspaceState>(File.ReadAllText(path), Json);
            if (state is null || state.Version > WorkspaceState.CurrentVersion)
            {
                Log.Warning($"Ignoring {path}: unsupported format.");
                return null;
            }
            return state;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            Log.Warning($"Ignoring {path}: {e.Message}");
            return null;
        }
    }

    // Write to a temp file then move, so a crash mid-write never leaves a truncated file.
    static void Write(string path, WorkspaceState state)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(state, Json));
        File.Move(temp, path, overwrite: true);
    }
}
