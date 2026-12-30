using System.Numerics;
using Geewiz.Core;
using Geewiz.Editor.Host.Scripting;
using Geewiz.Projects;
using ImGuiNET;
using Silk.NET.Windowing;

namespace Geewiz.Editor.Host;

/// <summary>
/// Owns the open project: File menu commands (New, Open, Open Recent, Save, Save a Copy, Close), their
/// dialogs, files dropped on the window, the window title, and handing the project to the script host.
/// </summary>
public sealed class ProjectController
{
    const string CurrentPreference = "geewiz.projects.current";
    const string LegacyPreference = "geewiz.scripts.project"; // M3 stored a bare folder here
    const string RecentPreference = "geewiz.projects.recent";
    const int MaxRecent = 8;

    static readonly string[] FormNames = ["Folder (for git)", ".geewiz file (single file)"];

    readonly EditorContext _editor;
    readonly ScriptHost _scripts;
    readonly IWindow _window;
    readonly string _workingCopies;
    readonly Gui _gui;
    readonly List<string> _recentCommandIds = [];
    string _title = "";

    // Dialog state
    enum Dialog { None, New, Open, SaveCopy }
    Dialog _requested, _open;
    string _newName = "MyGame";
    readonly PathField _newParent = new("newParent");
    int _newForm;
    readonly PathField _openPath = new("openPath");
    readonly PathField _copyPath = new("copyPath");
    int _copyForm = 1;
    bool _openCopyAfterwards;
    string? _dialogError;
    AssetChangeMonitor? _assetMonitor;

    public ProjectController(EditorContext editor, ScriptHost scripts, IWindow window, string settingsDirectory, Gui gui)
    {
        _editor = editor;
        _scripts = scripts;
        _window = window;
        _gui = gui;
        _workingCopies = Path.Combine(settingsDirectory, "WorkingCopies");
        _newParent.Value = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Geewiz Projects");
        RegisterCommands();
        RefreshRecent();
    }

    public ProjectSession? Current => _editor.Project.Session;

    /// <summary>Opens the project given on the command line, or else the last one.</summary>
    public void OpenStartupProject(string? requested)
    {
        var location = requested
            ?? _editor.Preferences.Get<string?>(CurrentPreference, null)
            ?? _editor.Preferences.Get<string?>(LegacyPreference, null);
        if (location is not null) Open(location);
    }

    /// <summary>Opens a project folder or .geewiz file, closing (and saving) the current one first.</summary>
    public bool Open(string location)
    {
        location = Path.GetFullPath(location.Trim().TrimEnd(Path.DirectorySeparatorChar));
        if (Current?.Location == location) return true;

        ProjectSession session;
        try
        {
            session = ProjectSession.Open(location, _workingCopies);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
        {
            Log.Error($"Couldn't open {location}: {e.Message}");
            return false;
        }

        _editor.Scenes.SaveIfNeeded();
        _assetMonitor?.Dispose();
        _assetMonitor = null;
        Current?.Close();
        _editor.Project.Session = session;
        Shaders.ProjectRoot = session.Root;
        EnvironmentPreset.ProjectRoot = session.Root;
        Prefabs.ProjectRoot = session.Root;
        Models.ProjectRoot = session.Root;
        Textures.ProjectRoot = session.Root;
        Fonts.ProjectRoot = session.Root;
        AudioClips.ProjectRoot = session.Root;
        HtnDomains.ProjectRoot = session.Root;
        Dialogue.ProjectRoot = session.Root;
        VisualGraphs.Clear();
        DataAssets.ProjectRoot = session.Root;
        DataAssets.Clear();
        Breakpoints.ProjectRoot = session.Root;
        AnimatorControllers.ProjectRoot = session.Root;
        AnimatorControllers.Clear();
        ClipFiles.Clear();
        HtnDomains.Clear();
        Dialogue.Clear();
        Models.Clear();
        Textures.Clear();
        AudioClips.Clear();
        AudioSettings.Current = AudioSettings.Load(session.Root);
        Physics.Settings = PhysicsSettings.Load(session.Root);
        GraphicsSettings.Current = GraphicsSettings.Load(session.Root);
        Input.Settings = InputSettings.Load(session.Root);
        PlatformSettings.Current = PlatformSettings.Load(session.Root);
        Platforms.SteamPlatform.ProjectRoot = session.Root;
        Platform.Use(null);   // made again from this project's settings when first used
        SynchronizeAssets(session.Root);
        _assetMonitor = new AssetChangeMonitor(session.Root, changed => SynchronizeAssets(session.Root, changed));
        _scripts.OpenProject(session.Root);
        _editor.Preferences.Set(CurrentPreference, session.Location);
        _editor.Preferences.Remove(LegacyPreference);
        AddRecent(session.Location);
        _editor.Project.RaiseChanged();
        _editor.Scenes.LoadForProject();
        if (DevReload.TakeSceneToReopen() is { } reopen && File.Exists(Path.Combine(session.Root, reopen))) _editor.Scenes.OpenWithProgress(reopen); // after a reload: back to where you were
        Log.Info($"Opened project \"{session.Name}\" ({(session.IsArchive ? "single file" : "folder")}): {session.Location}");
        return true;
    }

    public void Close()
    {
        if (Current is null) return;
        _assetMonitor?.Dispose();
        _assetMonitor = null;
        _editor.Scenes.SaveIfNeeded();
        Current.Close();
        _scripts.CloseProject();
        Shaders.ProjectRoot = null;
        EnvironmentPreset.ProjectRoot = null;
        Prefabs.ProjectRoot = null;
        Models.ProjectRoot = null;
        Textures.ProjectRoot = null;
        Fonts.ProjectRoot = null;
        Fonts.Clear();
        Fonts.Fallbacks.Clear();
        AudioClips.ProjectRoot = null;
        HtnDomains.ProjectRoot = null;
        Dialogue.ProjectRoot = null;
        VisualGraphs.Clear();
        DataAssets.ProjectRoot = null;
        DataAssets.Clear();
        Breakpoints.ProjectRoot = null;
        AnimatorControllers.ProjectRoot = null;
        AnimatorControllers.Clear();
        HtnDomains.Clear();
        Dialogue.Clear();
        Models.Clear();
        Textures.Clear();
        AudioClips.Clear();
        AudioSettings.Current = new AudioSettings();
        Physics.Settings = new PhysicsSettings();
        GraphicsSettings.Current = new GraphicsSettings();
        Input.Settings = new InputSettings();
        _editor.Project.Session = null;
        _editor.Preferences.Remove(CurrentPreference);
        _editor.Project.RaiseChanged();
        _editor.Scenes.LoadForProject();
    }

    /// <summary>On quit: saves a .geewiz project and releases it, keeping it as the project to reopen next time.</summary>
    public void Shutdown()
    {
        _assetMonitor?.Dispose();
        _assetMonitor = null;
        _editor.Scenes.SaveIfNeeded();
        Current?.Close();
        _editor.Project.Session = null;
    }

    public void Tick()
    {
        Current?.Tick();
        _assetMonitor?.Tick();
        var title = Current is null ? "Geewiz" : $"{Current.Name}{(Current.HasUnsavedChanges ? " •" : "")} — Geewiz";
        if (title != _title) _window.Title = _title = title;
    }

    /// <summary>The open project's asset database and pipeline, kept between changes so a change only redoes what it touched.</summary>
    AssetPipeline? _pipeline;
    string? _pipelineRoot;

    /// <summary>
    /// Brings the project's assets up to date: all of them when the project opens (or <paramref name="changed"/> is null), afterwards only
    /// the files that changed (a file added, removed or moved still redoes everything, as other files may point at it).
    /// </summary>
    void SynchronizeAssets(string root, IReadOnlyCollection<string>? changed = null)
    {
        Builtins.ProjectListing.Refresh(); // files came, went or changed: lists of them are made again
        try
        {
            if (_pipelineRoot != root || changed is null || _pipeline is null)
            {
                (_pipeline, _pipelineRoot) = (new AssetPipeline(new AssetDatabase(root)), root);
                changed = null;
            }
            var results = changed is null ? _pipeline.ImportAll() : _pipeline.ImportChanged(changed);
            foreach (var failed in results.Where(result => result.Status == AssetImportStatus.Failed))
                Log.Error($"Couldn't import {failed.Path}: {failed.Error}");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Error($"Couldn't synchronize changed assets: {e.Message}");
        }
    }

    /// <summary>
    /// Files dropped on the window: projects open, packages go to Import Package, and anything else is copied into
    /// the folder the Project panel shows (models, images, sounds, scripts: whatever the project can use).
    /// </summary>
    public void HandleDrop(IEnumerable<string> paths, Action<string> importPackage)
    {
        var assets = new List<string>();
        foreach (var path in paths)
        {
            if (path.EndsWith(Package.Extension, StringComparison.OrdinalIgnoreCase)) importPackage(path);
            else if (ProjectArchive.IsArchivePath(path) || (Directory.Exists(path) && File.Exists(Path.Combine(path, "project.json")))) Open(path);
            else assets.Add(path);
        }
        if (assets.Count == 0) return;
        if (_editor.Project.Root is not { } root)
        {
            Log.Warning($"Open a project first, then drop {(assets.Count == 1 ? Path.GetFileName(assets[0]) : "these files")} to add {(assets.Count == 1 ? "it" : "them")} to its assets.");
            return;
        }
        AssetImport.Import(assets, root, _editor.Project.ImportFolder);
    }

    /// <summary>Builds the open project into <c>Builds/{name}</c> beside it, starting in the scene being edited.</summary>
    void BuildGame(bool run)
    {
        if (Current is not { } project || _editor.Project.Root is not { } root) return;
        _editor.Scenes.SaveIfNeeded();
        var start = BuildSettings.Load(root).StartScene ?? _editor.Scenes.ScenePath;
        var outputRoot = Path.Combine(project.IsArchive ? Path.GetDirectoryName(project.Location)! : project.Location, "Builds");
        var clock = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            var folder = GameBuilder.Build(root, project.Name, start, outputRoot, selfContained: true,
                prepareEngine: engine => ShaderPrecompiler.Run(_editor, root, Path.Combine(engine, "Shaders")));
            Log.Info($"Built {project.Name}{(start is null ? "" : $" (starts in {Path.GetFileName(start)})")}: {folder}");
            var report = Builtins.BuildReport.Of(folder, project.Name, clock.Elapsed.TotalSeconds);
            report.Save(root);
            Log.Info($"It is {Builtins.BuildReport.Size(report.Total)}: Window > Build Report shows what takes the room.");
            if (run) GameBuilder.Run(folder);
            else
            {
                Log.Info("Double-click its Play launcher on this platform or use File > Build and Run Game. The runtime is included.");
                _editor.Project.Reveal(folder);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            Log.Error($"Couldn't build the game: {e}");
        }
    }

    // ---------------------------------------------------------------- commands

    void RegisterCommands()
    {
        var commands = _editor.Commands;
        commands.Register(new EditorCommand
        {
            Id = "file.newProject", Label = "File: New Project...", MenuPath = "File/New Project...", MenuOrder = 0,
            Shortcut = Shortcut.Parse("Cmd+Shift+N"), Execute = () => Show(Dialog.New),
        });
        commands.Register(new EditorCommand
        {
            Id = "file.openProject", Label = "File: Open Project...", MenuPath = "File/Open Project...", MenuOrder = 1,
            Shortcut = Shortcut.Parse("Cmd+O"), Execute = () => Show(Dialog.Open),
        });
        commands.Register(new EditorCommand
        {
            Id = "file.buildAndRun", Label = "File: Build and Run Game", MenuPath = "File/Build and Run Game", MenuOrder = 150,
            Shortcut = Shortcut.Parse("Cmd+B"), CanExecute = () => Current is not null && _editor.PlayMode.State == PlayState.Editing,
            Execute = () => BuildGame(run: true),
        });
        commands.Register(new EditorCommand
        {
            Id = "file.buildGame", Label = "File: Build Game", MenuPath = "File/Build Game", MenuOrder = 151,
            CanExecute = () => Current is not null && _editor.PlayMode.State == PlayState.Editing,
            Execute = () => BuildGame(run: false),
        });
        commands.Register(new EditorCommand
        {
            Id = "file.save", Label = "File: Save (scene and project)", MenuPath = "File/Save", MenuOrder = 100,
            Shortcut = Shortcut.Parse("Cmd+S"), CanExecute = () => Current is not null,
            Execute = () =>
            {
                var scene = _editor.Scenes.HasUnsavedChanges || _editor.Scenes is { Path: null, EditingPrefab: null } ? _editor.Scenes.Save() : false;
                var project = Current?.Save() ?? false; // packs a .geewiz; folders are already on disk
                if (!scene && !project) Log.Info("Everything is already saved.");
            },
        });
        commands.Register(new EditorCommand
        {
            Id = "file.saveCopy", Label = "File: Save a Copy...", MenuPath = "File/Save a Copy...", MenuOrder = 101,
            CanExecute = () => Current is not null, Execute = () => Show(Dialog.SaveCopy),
        });
        commands.Register(new EditorCommand
        {
            Id = "file.closeProject", Label = "File: Close Project", MenuPath = "File/Close Project", MenuOrder = 102,
            CanExecute = () => Current is not null, Execute = Close,
        });
        commands.Register(new EditorCommand
        {
            Id = "file.revealProject", Label = "File: Show Project in Finder", MenuPath = "File/Show Project in Finder", MenuOrder = 103,
            CanExecute = () => Current is not null, Execute = () => CodeEditorLauncher.Reveal(Current!.Location),
        });
    }

    void AddRecent(string location)
    {
        var recent = _editor.Preferences.Get(RecentPreference, new List<string>());
        recent.Remove(location);
        recent.Insert(0, location);
        if (recent.Count > MaxRecent) recent.RemoveRange(MaxRecent, recent.Count - MaxRecent);
        _editor.Preferences.Set(RecentPreference, recent);
        RefreshRecent();
    }

    void RefreshRecent()
    {
        foreach (var id in _recentCommandIds) _editor.Commands.Unregister(id);
        _recentCommandIds.Clear();

        var recent = _editor.Preferences.Get(RecentPreference, new List<string>());
        var names = recent.Select(Path.GetFileName).ToList();
        for (var i = 0; i < recent.Count; i++)
        {
            var location = recent[i];
            // Same name twice (e.g. a folder and its .geewiz copy elsewhere): add the parent folder.
            var label = names.Count(n => n == names[i]) > 1 ? $"{names[i]} ({Path.GetFileName(Path.GetDirectoryName(location))})" : names[i]!;
            var command = new EditorCommand
            {
                Id = $"file.openRecent.{i}", Label = $"File: Open Recent {label}", MenuPath = $"File/Open Recent/{label.Replace('/', '-')}",
                MenuOrder = 2 + i, Execute = () => Open(location),
                CanExecute = () => File.Exists(location) || Directory.Exists(location),
            };
            _editor.Commands.Register(command);
            _recentCommandIds.Add(command.Id);
        }
    }

    // ---------------------------------------------------------------- dialogs

    void Show(Dialog dialog)
    {
        _requested = dialog;
        _dialogError = null;
        if (dialog == Dialog.SaveCopy && Current is { } project) _copyPath.Value = DefaultCopyPath(project, _copyForm == 1);
    }

    static string DefaultCopyPath(ProjectSession project, bool asArchive)
    {
        var folder = Path.GetDirectoryName(project.Location)!;
        var name = Path.GetFileNameWithoutExtension(project.Location);
        return Path.Combine(folder, asArchive ? $"{name}{ProjectArchive.Extension}" : $"{name} copy");
    }

    /// <summary>Draws whichever dialog is open. Call once per frame at the top level (not inside a window).</summary>
    public void DrawDialogs()
    {
        var titles = new Dictionary<Dialog, string>
        {
            [Dialog.New] = "New Project", [Dialog.Open] = "Open Project", [Dialog.SaveCopy] = "Save a Copy",
        };

        if (_requested != Dialog.None)
        {
            _open = _requested;
            _requested = Dialog.None;
            ImGui.OpenPopup(titles[_open]);
        }
        if (_open == Dialog.None) return;

        var viewport = ImGui.GetMainViewport();
        ImGui.SetNextWindowPos(viewport.WorkPos + viewport.WorkSize * 0.5f, ImGuiCond.Appearing, new Vector2(0.5f));
        ImGui.SetNextWindowSize(new Vector2(560, 0));
        var keepOpen = true;
        if (!ImGui.BeginPopupModal(titles[_open], ref keepOpen, ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoSavedSettings))
        {
            _open = Dialog.None;
            return;
        }

        var done = _open switch
        {
            Dialog.New => DrawNew(),
            Dialog.Open => DrawOpen(),
            _ => DrawSaveCopy(),
        };

        if (_dialogError is not null) _gui.Paragraph(_dialogError, TextTone.Error);
        _gui.Space();
        var cancel = _gui.Button("Cancel") || ImGui.IsKeyPressed(ImGuiKey.Escape);
        if (done || cancel || !keepOpen)
        {
            _open = Dialog.None;
            ImGui.CloseCurrentPopup();
        }
        ImGui.EndPopup();
    }

    bool DrawNew()
    {
        _gui.Text("Name");
        _gui.NextItemWidth(-1);
        _gui.TextField("##newName", ref _newName, 64);
        _gui.Text("Location");
        _newParent.Draw(_gui, ("Choose...", () => NativeDialogs.ChooseFolder("Where should the new project go?")));
        _gui.Text("Form");
        _gui.NextItemWidth(-1);
        _gui.Dropdown("##newForm", ref _newForm, FormNames);

        var name = _newName.Trim();
        var nameOk = name.Length > 0 && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && !name.StartsWith('.');
        var target = Path.Combine(_newParent.Value.Trim(), name) + (_newForm == 1 ? ProjectArchive.Extension : "");
        _gui.Text(nameOk ? $"Creates {target}" : "Enter a name without / : or a leading dot.", nameOk ? TextTone.Muted : TextTone.Warning);
        _gui.Text(_newForm == 0
            ? "Edited in place. Commit the folder to git."
            : "One file you can move, copy and share. Unpacked while open; Cmd+S saves into it.", TextTone.Muted);

        _gui.Space();
        using (_gui.Disabled(!nameOk || _newParent.Value.Trim().Length == 0))
        {
            if (!_gui.Button("Create")) { _gui.SameLine(); return false; }
        }
        try
        {
            var location = ProjectSession.Create(name, Path.GetFullPath(_newParent.Value.Trim()), _newForm == 1);
            Log.Info($"Created project {location}");
            return Open(location) || Fail("The project was created but couldn't be opened; see the Console.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return Fail(e.Message);
        }
    }

    bool DrawOpen()
    {
        _gui.Text($"A project folder or a {ProjectArchive.Extension} file:");
        _openPath.Draw(_gui,
            ("File...", () => NativeDialogs.ChooseFile("Choose a .geewiz project file")),
            ("Folder...", () => NativeDialogs.ChooseFolder("Choose a project folder")));
        _gui.Text("You can also drop a project folder or file onto the editor window.", TextTone.Muted);

        _gui.Space();
        var path = _openPath.Value.Trim();
        using (_gui.Disabled(path.Length == 0))
        {
            if (!_gui.Button("Open")) { _gui.SameLine(); return false; }
        }
        return Open(path) || Fail("Couldn't open that; see the Console for why.");
    }

    bool DrawSaveCopy()
    {
        var project = Current;
        if (project is null) return true;

        _gui.Text($"Save a copy of \"{project.Name}\" as");
        _gui.NextItemWidth(-1);
        if (_gui.Dropdown("##copyForm", ref _copyForm, FormNames)) _copyPath.Value = DefaultCopyPath(project, _copyForm == 1);
        _copyPath.Draw(_gui, ("Choose...", () => _copyForm == 1
            ? NativeDialogs.ChooseSaveLocation("Save the project as", Path.GetFileName(_copyPath.Value))
            : NativeDialogs.ChooseSaveLocation("Folder to create for the copy", Path.GetFileName(_copyPath.Value))));
        _gui.Toggle("Open the copy afterwards", ref _openCopyAfterwards);
        _gui.Text(project.IsArchive ? "Includes unsaved changes." : "Leaves out .git, Library and build output.", TextTone.Muted);

        var destination = _copyPath.Value.Trim();
        _gui.Space();
        using (_gui.Disabled(destination.Length == 0))
        {
            if (!_gui.Button("Save Copy")) { _gui.SameLine(); return false; }
        }

        destination = Path.GetFullPath(destination);
        if (_copyForm == 1 && !ProjectArchive.IsArchivePath(destination)) destination += ProjectArchive.Extension;
        if (File.Exists(destination) || Directory.Exists(destination)) return Fail($"{destination} already exists.");
        if (destination.StartsWith(project.Root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            return Fail("Choose a place outside the project itself.");

        try
        {
            if (_copyForm == 1) ProjectArchive.Pack(project.Root, destination);
            else ProjectArchive.CopyProject(project.Root, destination);
            Log.Info($"Saved a copy of \"{project.Name}\" to {destination}");
            if (_openCopyAfterwards) Open(destination);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return Fail(e.Message);
        }
    }

    bool Fail(string message)
    {
        _dialogError = message;
        return false;
    }
}
