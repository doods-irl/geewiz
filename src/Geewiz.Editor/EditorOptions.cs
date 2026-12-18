namespace Geewiz.Editor.Host;

/// <summary>
/// Command-line options. Apart from --extension and --project, these are dev/test hooks:
/// <list type="bullet">
/// <item><c>--extension FILE.dll</c>: load an extension DLL (repeatable).</item>
/// <item><c>--project PATH</c> (or just <c>PATH</c>): open a project folder or .geewiz file.</item>
/// <item><c>--settings-dir DIR</c>: use DIR instead of the user's settings (workspace, layouts).</item>
/// <item><c>--player</c>: run the project as a game (what built games use).</item>
/// <item><c>--exec id[,id...]</c>: run commands; repeat the flag for later steps (each ~10 frames apart).</item>
/// <item><c>--capture FILE.bmp</c>: after the steps, save a screenshot of the editor and exit.</item>
/// <item><c>--window sdl|glfw</c>: which library makes the window (SDL reads touchscreen fingers; GLFW is the default).</item>
/// </list>
/// </summary>
public sealed record EditorOptions
{
    public static readonly string DefaultSettingsDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Geewiz");

    public string SettingsDirectory { get; init; } = DefaultSettingsDirectory;
    public bool HasCustomSettingsDirectory { get; init; }
    public string? CapturePath { get; init; }
    public List<string[]> ExecSteps { get; init; } = [];
    public List<string> Extensions { get; init; } = [];
    public string? ProjectPath { get; init; }

    /// <summary>"sdl" or "glfw" (--window), or null for GEEWIZ_WINDOW or the default.</summary>
    public string? WindowBackend { get; init; }

    /// <summary>Run as a game: no editor chrome, just the game filling the window, started at once. What File > Build Game's launchers use.</summary>
    public bool Player { get; init; }

    /// <summary>Captures never overwrite the user's own workspace; with --settings-dir they save there.</summary>
    public bool SaveWorkspaceOnExit => !Player && (CapturePath is null || HasCustomSettingsDirectory);

    public static EditorOptions Parse(IReadOnlyList<string> args)
    {
        var options = new EditorOptions();
        for (var i = 0; i < args.Count; i++)
        {
            string Value() => i + 1 < args.Count ? args[++i] : throw new ArgumentException($"{args[i]} needs a value.");

            switch (args[i])
            {
                case "--capture":
                    options = options with { CapturePath = Path.GetFullPath(Value()) };
                    break;
                case "--settings-dir":
                    options = options with { SettingsDirectory = Path.GetFullPath(Value()), HasCustomSettingsDirectory = true };
                    break;
                case "--project":
                    options = options with { ProjectPath = Path.GetFullPath(Value()) };
                    break;
                case "--player":
                    options = options with { Player = true };
                    break;
                case "--window":
                    options = options with { WindowBackend = Value() };
                    break;
                case "--extension":
                    options.Extensions.Add(Path.GetFullPath(Value()));
                    break;
                case "--exec":
                    options.ExecSteps.Add(Value().Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
                    break;
                case var path when !path.StartsWith('-') && options.ProjectPath is null:
                    options = options with { ProjectPath = Path.GetFullPath(path) }; // e.g. "Open With" a .geewiz
                    break;
                default:
                    throw new ArgumentException($"Unknown argument '{args[i]}'.");
            }
        }
        // A game keeps its own settings, apart from the editor's workspace and preferences.
        if (options.Player && !options.HasCustomSettingsDirectory)
            options = options with { SettingsDirectory = Path.Combine(DefaultSettingsDirectory, "Player") };
        return options;
    }
}
