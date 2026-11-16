using System.Numerics;
using Geewiz.Core;
using Geewiz.Editor.Host.Commands;
using Geewiz.Editor.Host.Extensions;
using Geewiz.Editor.Host.Interop;
using Geewiz.Editor.Host.Layout;
using Geewiz.Editor.Host.Panels;
using Geewiz.Editor.Host.Scripting;
using Geewiz.Scripting;
using ImGuiNET;
using Silk.NET.Input;
using Silk.NET.Windowing;

namespace Geewiz.Editor.Host;

/// <summary>
/// The editor's chrome and orchestration: menu bar, dockspace, status bar, panels, command palette,
/// shortcuts and workspace/layout persistence.
/// </summary>
public sealed class EditorShell
{
    const float StatusBarHeight = 24f;
    const string DockspaceName = "Geewiz.Dockspace";
    const string LayoutCommandPrefix = "layout.load.";
    const string LayoutDeletePrefix = "layout.delete.";

    readonly IWindow _window;
    readonly EditorContext _editor;
    readonly ExtensionHost _extensions;
    readonly ScriptHost _scripts;
    readonly Game.GameRuntime _game;
    readonly Game.PrefabSync _prefabs;
    readonly ProjectController _projects;
    readonly ImGuiGui _gui;
    readonly WorkspaceStore _store;
    readonly DockLayout _layout = new();
    readonly MenuBar _menu;
    readonly CommandPalette _palette;
    readonly SaveLayoutDialog _saveLayoutDialog;
    readonly PlayToolbar _toolbar;
    readonly Queue<string> _pendingCommands = new();
    readonly Queue<Action> _deferred = new();
    readonly List<string> _layoutCommandIds = [];

    WorkspaceState? _pendingState;   // applied at the start of the next frame
    bool _resetLayoutRequested;      // rebuilt inside the dockspace host before DockSpace()
    readonly Queue<EditorPanel> _focusAfterReset = new();
    int _focusCountdown;             // frames until _focusAfterReset starts being applied
    bool _showImGuiDemo;
    bool _showImGuiMetrics;

    readonly EditorOptions _options;
    bool _playerStarted;

    public EditorShell(IWindow window, IInputContext input, EditorOptions options, IGraphics graphics)
    {
        _window = window;
        _options = options;
        var keyboard = input.Keyboards.FirstOrDefault();
        _gui = new ImGuiGui(() => keyboard?.ClipboardText ?? "", text => { if (keyboard is not null) keyboard.ClipboardText = text; },
            () => keyboard is null ? KeyModifiers.None : ShortcutRouter.ReadModifiers(keyboard),
            hold =>
            {
                if (input.Mice.FirstOrDefault() is not { } mouse) return;
                try { mouse.Cursor.CursorMode = hold ? CursorMode.Disabled : CursorMode.Normal; } // disabled: hidden, held still, still reports movement
                catch (Exception e) when (e is NotSupportedException or InvalidOperationException) { Log.Warning($"The pointer can't be held: {e.Message}"); }
            },
            to => { if (input.Mice.FirstOrDefault() is { } mouse) mouse.Position = to; },
            texture => (graphics as Graphics.GlGraphics)?.InterfaceTextureOf(texture) ?? 0);
        _editor = new EditorContext(options.SettingsDirectory, graphics) { IsPlayer = options.Player };
        _editor.Inspectors.Sources = new InspectorSources(_editor);
        _extensions = new ExtensionHost(_editor);
        // Scripts compile against .NET plus exactly the public editor API, like extension DLLs.
        // Game scripts (everything under Assets/ outside Editor folders) see only the runtime, never the editor.
        _scripts = new ScriptHost(_extensions,
            new ScriptCompiler([typeof(Log).Assembly.Location, typeof(Scene).Assembly.Location, typeof(EditorPanel).Assembly.Location, typeof(Builtins.MemberEditor).Assembly.Location]),
            new ScriptCompiler([typeof(Log).Assembly.Location, typeof(Scene).Assembly.Location], ScriptKind.Game));
        Text.CodeIntelligence.Provider = _scripts.CodeIntelligence;
        _game = new Game.GameRuntime(_editor, _scripts, keyboard, input);
        _prefabs = new Game.PrefabSync(_editor);
        _projects = new ProjectController(_editor, _scripts, window, options.SettingsDirectory, _gui);
        _store = new WorkspaceStore(options.SettingsDirectory);
        _menu = new MenuBar(_editor.Commands, Execute);
        _palette = new CommandPalette(_editor.Commands, Enqueue, () => _editor.Project.Root, OpenAssetFromPalette);
        _saveLayoutDialog = new SaveLayoutDialog(_store, SaveLayout);
        _toolbar = new PlayToolbar(_editor.PlayMode, _editor.Commands, Execute);
        _ = new ShortcutRouter(_editor.Commands, input, Enqueue)
        {
            // Keys belong to the game while playing, and to "press a key to bind" while it's listening.
            LeavePlainKeysToGame = () => _editor.PlayMode.State == PlayState.Playing || InputDevices.Listening,
        };

        RegisterBuiltinCommands();
        // The standard panels are an extension assembly built only against the public API.
        _extensions.LoadBuiltin(typeof(Builtins.SceneViewPanel).Assembly, "Geewiz Standard Panels");
        _editor.Project.OpenBuiltIn = (file, line, column) => Builtins.CodePanel.Open(_editor, file, line, column);
        _extensions.LoadBuiltin(typeof(EditorShell).Assembly, "Geewiz Editor");
        _editor.Panels.Register(ExtensionsPanel.CreateDescriptor(_extensions, Defer));
        _editor.Panels.Register(ScriptsPanel.CreateDescriptor(_scripts, Execute) with { OpenByDefault = true });
        PackagePanels.Register(_editor, Defer);
        LoadStartupExtensions(options);
        RefreshLayoutCommands();

        window.FileDrop += paths => Defer(() => _projects.HandleDrop(paths, PackagePanels.OpenImport(_editor)));

        // Compiling starts on the first frame; script panels in the saved workspace wait as dormant until then.
        _projects.OpenStartupProject(options.ProjectPath);
        if (options.Player && _editor.Project.Root is { } root && BuildSettings.Load(root).StartScene is { Length: > 0 } start) _editor.Scenes.Open(start);
    }

    /// <summary>True while scripts are waiting to compile or compiling (used to time --exec and --capture).</summary>
    public bool IsSettling => _scripts.IsBusy;

    /// <summary>
    /// Extensions from --extension flags, from {settings}/Extensions/{Name}/{Name}.dll, and DLLs previously
    /// loaded from the Extensions panel. Loaded before the workspace is restored so their panels reopen.
    /// </summary>
    void LoadStartupExtensions(EditorOptions options)
    {
        var installed = Path.Combine(options.SettingsDirectory, "Extensions");
        var conventional = Directory.Exists(installed)
            ? Directory.EnumerateDirectories(installed)
                .Select(dir => Path.Combine(dir, Path.GetFileName(dir) + ".dll"))
                .Where(File.Exists)
            : [];
        var remembered = _editor.Preferences.Get(ExtensionsPanel.UserPathsKey, new List<string>());

        foreach (var path in options.Extensions.Concat(conventional).Concat(remembered).Select(Path.GetFullPath).Distinct())
            _extensions.LoadFile(path);
    }

    /// <summary>Runs an action at the start of the next frame (e.g. unloading an extension from a button).</summary>
    public void Defer(Action action) => _deferred.Enqueue(action);

    public void RaiseQuitting()
    {
        _editor.Events.RaiseQuitting();
        _scripts.Dispose();
        _projects.Shutdown(); // packs a .geewiz project back into its file
    }

    public IEditorContext Editor => _editor;

    /// <summary>Queues a command to run at the start of the next frame.</summary>
    public void Enqueue(string commandId) => _pendingCommands.Enqueue(commandId);

    void OpenAssetFromPalette(string relative)
    {
        if (_editor.Project.Root is not { } root) return;
        var path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(path)) return;
        if (path.EndsWith(SceneFile.Extension, StringComparison.OrdinalIgnoreCase)) _editor.Scenes.Open(relative);
        else if (path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)) Builtins.CodePanel.Open(_editor, path, 1, 1);
        else
        {
            _editor.Selection.Select(new Builtins.ProjectItem(path));
            var inspector = _editor.Panels.OpenPanels.FirstOrDefault(panel => panel.Descriptor.Id == "geewiz.inspector")
                ?? _editor.Panels.Open("geewiz.inspector");
            _editor.Panels.Focus(inspector);
        }
    }

    void Execute(string commandId)
    {
        // Dev hook for --exec: "select:Name" selects the first object with that name in the open scene (for captures).
        if (commandId.StartsWith("select:", StringComparison.Ordinal))
        {
            var name = commandId["select:".Length..];
            if (_editor.Scenes.Active.All().FirstOrDefault(e => e.Name == name) is { } found) _editor.Selection.Select(found);
            else Log.Warning($"--exec {commandId}: no object called \"{name}\".");
            return;
        }
        // Dev hook: "edit-terrain:Paint" turns terrain editing on with that brush (for captures).
        if (commandId.StartsWith("edit-terrain:", StringComparison.Ordinal) && Enum.TryParse<TerrainTool>(commandId["edit-terrain:".Length..], out var tool))
        {
            Builtins.TerrainTools.Tool = tool;
            Builtins.TerrainTools.Active = true;
            return;
        }
        // Dev hook: "edit-inspector:Light" does what Edit Inspector... does in a component's right-click menu.
        if (commandId.StartsWith("edit-inspector:", StringComparison.Ordinal))
        {
            var typeName = commandId["edit-inspector:".Length..];
            if (Builtins.EntityInspector.ComponentTypes.FirstOrDefault(t => t.Name == typeName) is { } type) Builtins.ComponentMenu.EditInspector(_editor, type);
            else Log.Warning($"--exec {commandId}: there's no component called \"{typeName}\".");
            return;
        }
        // Dev hooks for captures of the code editor: "open-code:Assets/Scripts/A.cs:7:5" opens a file with the caret there (1-based),
        // "type:Maths." types into the focused editor like a keyboard would (~ stands for a comma, which --exec can't carry), "mouse:600:400" moves the pointer there.
        if (commandId.StartsWith("open-code:", StringComparison.Ordinal) && _editor.Project.Root is { } projectRoot)
        {
            var parts = commandId["open-code:".Length..].Split(':');
            Builtins.CodePanel.Open(_editor, Path.Combine(projectRoot, parts[0]), parts.Length > 1 ? int.Parse(parts[1]) : 1, parts.Length > 2 ? int.Parse(parts[2]) : 1);
            return;
        }
        if (commandId.StartsWith("type:", StringComparison.Ordinal))
        {
            foreach (var c in commandId["type:".Length..]) ImGui.GetIO().AddInputCharacter(c == '~' ? ',' : c);
            return;
        }
        if (commandId.StartsWith("mouse:", StringComparison.Ordinal))
        {
            var xy = commandId["mouse:".Length..].Split(':');
            CodeEditorWidget.DevPointer = new Vector2(float.Parse(xy[0]), float.Parse(xy[1]));
            return;
        }
        // Dev hook: "bake-nav" does what Bake does on every NavMeshSurface in the open scene (for captures).
        if (commandId == "bake-nav")
        {
            foreach (var surface in _editor.Scenes.Active.All().SelectMany(e => e.Components.OfType<NavMeshSurface>())) surface.BakePreview();
            return;
        }
        _editor.Commands.TryExecute(commandId);
    }

    /// <summary>Called once ImGui exists, before its first frame: restores the last session or the default layout.</summary>
    public void InitializeWorkspace()
    {
        if (_options.Player)
        {
            // A game shows only the Game view, filling the window.
            _editor.Panels.OpenDefaults();
            foreach (var panel in _editor.Panels.OpenPanels.Where(p => p.Descriptor.Id != "geewiz.game").ToList()) _editor.Panels.Close(panel);
            if (!_editor.Panels.IsOpen("geewiz.game")) _editor.Panels.Open("geewiz.game");
            _resetLayoutRequested = true;
            return;
        }
        var saved = _store.LoadWorkspace();
        if (saved is null)
        {
            Log.Info("No saved workspace; using the default layout.");
            ResetLayout();
            return;
        }

        ApplyState(saved);
        Log.Info($"Restored workspace from {_store.WorkspacePath}");
    }

    public void SaveWorkspace()
    {
        _store.SaveWorkspace(CaptureState());
        Log.Info($"Saved workspace to {_store.WorkspacePath}");
    }

    WorkspaceState CaptureState() => new()
    {
        Panels = _editor.Panels.Capture(),
        ImGuiIni = ImGui.SaveIniSettingsToMemory(),
        Zones = new(_layout.Zones),
        KnownPanels = [.. _editor.Panels.Descriptors.Select(d => d.Id)],
    };

    void ApplyState(WorkspaceState state)
    {
        _editor.Panels.Restore(state.Panels);
        ImGuiInternal.ClearIniSettings();
        ImGui.LoadIniSettingsFromMemory(state.ImGuiIni);
        _layout.SetZones(state.Zones);

        // Older workspaces don't list known panels; treat the panels they contain as known.
        var known = state.KnownPanels ?? [.. state.Panels.Select(p => p.Type)];
        var added = _editor.Panels.OpenNewDefaults(known);
        if (added.Count > 0)
            Log.Info($"Added new panels to your layout: {string.Join(", ", added.Select(id => _editor.Panels.Descriptors.First(d => d.Id == id).Title))}. " +
                     "Window > Layout > Reset to Default arranges everything the standard way.");
    }

    void ResetLayout()
    {
        _editor.Panels.OpenDefaults();
        _resetLayoutRequested = true;

        // Show the first panel of each dock area (registration order: Scene, Console, Project, Inspector...).
        // A dock area shows the tab of the focused window, and only one window can be focused per frame,
        // so once the windows exist, focus one per frame.
        _focusAfterReset.Clear();
        foreach (var first in _editor.Panels.OpenPanels.GroupBy(p => p.Descriptor.DefaultZone).Select(g => g.First()))
            if (first.Descriptor.DefaultZone != DockZone.Floating) _focusAfterReset.Enqueue(first);
        _focusCountdown = 3;
    }

    // ---------------------------------------------------------------- frame

    public void Draw()
    {
        _gui.EndFrame();
        if (_pendingState is { } state)
        {
            _pendingState = null;
            ApplyState(state);
        }

        while (_deferred.TryDequeue(out var action))
        {
            try { action(); }
            catch (Exception e) { Log.Error($"Deferred action failed: {e}"); }
        }
        while (_pendingCommands.TryDequeue(out var id)) Execute(id);
        if (_focusCountdown > 0) _focusCountdown--;
        else if (_focusAfterReset.TryDequeue(out var toFocus) && _editor.Panels.OpenPanels.Contains(toFocus))
            _editor.Panels.Focus(toFocus);
        _extensions.Tick();
        _scripts.Tick();
        _prefabs.Tick();
        _game.Poll();
        _projects.Tick();
        _editor.Events.RaiseUpdate();
        _editor.PlayMode.Update(ImGui.GetIO().DeltaTime);

        if (_options.Player) PlayerTick();
        else
        {
            _menu.Draw();
            _toolbar.Draw();
        }
        DrawDockspace();
        if (!_options.Player) DrawStatusBar();
        if (_options.Player)
        {
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero); // the game reaches the window's edges
            ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
            _editor.Panels.Draw(_layout, _gui);
            ImGui.PopStyleVar(2);
            return;
        }
        _editor.Panels.Draw(_layout, _gui);

        _palette.Draw();
        _saveLayoutDialog.Draw();
        _projects.DrawDialogs();
        if (_showImGuiDemo) ImGui.ShowDemoWindow(ref _showImGuiDemo);
        if (_showImGuiMetrics) ImGui.ShowMetricsWindow(ref _showImGuiMetrics);
    }

    /// <summary>
    /// A player starts the game once its scripts are compiled, and closes the window when the game ends (Game.Quit).
    /// </summary>
    void PlayerTick()
    {
        if (!_playerStarted)
        {
            if (PlayerMode.ReadyToStart(_editor.Project.Root is not null, _scripts.ProjectRoot is not null, _scripts.IsBusy))
            {
                _playerStarted = true;
                _editor.PlayMode.Play();
            }
            return;
        }
        if (_editor.PlayMode.State == PlayState.Editing) _window.Close();
    }

    /// <summary>A borderless host window filling the space between the toolbar and the status bar (the whole window, in a player).</summary>
    void DrawDockspace()
    {
        var viewport = ImGui.GetMainViewport();
        var top = _options.Player ? 0 : PlayToolbar.Height;
        var size = viewport.WorkSize - new Vector2(0, _options.Player ? 0 : PlayToolbar.Height + StatusBarHeight);
        ImGui.SetNextWindowPos(viewport.WorkPos + new Vector2(0, top));
        ImGui.SetNextWindowSize(size);
        ImGui.SetNextWindowViewport(viewport.ID);

        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 0f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);

        const ImGuiWindowFlags hostFlags =
            ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoDocking |
            ImGuiWindowFlags.NoBringToFrontOnFocus | ImGuiWindowFlags.NoNavFocus | ImGuiWindowFlags.NoSavedSettings;

        ImGui.Begin("##DockspaceHost", hostFlags);
        ImGui.PopStyleVar(3);

        var id = ImGui.GetID(DockspaceName);
        _layout.DockspaceId = id;

        if (_resetLayoutRequested)
        {
            _resetLayoutRequested = false;
            _layout.BuildDefault(id, size, _editor.Panels.OpenPanels
                .Select(p => (PanelManager.WindowName(p), p.Descriptor.DefaultZone)));
        }

        ImGui.DockSpace(id, Vector2.Zero, _options.Player ? ImGuiDockNodeFlags.AutoHideTabBar : ImGuiDockNodeFlags.None);
        ImGui.End();
    }

    void DrawStatusBar()
    {
        var viewport = ImGui.GetMainViewport();
        ImGui.SetNextWindowPos(viewport.WorkPos with { Y = viewport.WorkPos.Y + viewport.WorkSize.Y - StatusBarHeight });
        ImGui.SetNextWindowSize(new Vector2(viewport.WorkSize.X, StatusBarHeight));
        ImGui.SetNextWindowViewport(viewport.ID);

        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 0f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(10, 4));

        const ImGuiWindowFlags barFlags =
            ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoDocking |
            ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoNav;

        if (ImGui.Begin("##StatusBar", barFlags))
        {
            switch (_editor.PlayMode.State)
            {
                case PlayState.Playing: ImGui.TextColored(new Vector4(0.45f, 0.7f, 1f, 1f), "Play mode"); break;
                case PlayState.Paused: ImGui.TextColored(new Vector4(0.45f, 0.7f, 1f, 1f), "Play mode (paused)"); break;
                default: ImGui.TextDisabled("Edit mode"); break;
            }
            var scenes = _editor.Scenes;
            ImGui.SameLine();
            ImGui.TextDisabled("·");
            ImGui.SameLine();
            var sceneLabel = scenes.Path is { } scenePath ? Path.GetFileName(scenePath) : $"{scenes.Active.Name} (not saved yet)";
            if (scenes.HasUnsavedChanges) ImGui.TextColored(new Vector4(0.95f, 0.75f, 0.3f, 1f), $"{sceneLabel} •");
            else ImGui.TextDisabled(sceneLabel);

            if (_editor.Project.Session is { } project)
            {
                ImGui.SameLine();
                ImGui.TextDisabled("·");
                ImGui.SameLine();
                var form = project.IsArchive ? Path.GetFileName(project.Location) : $"{project.Name} (folder)";
                if (project.HasUnsavedChanges) ImGui.TextColored(new Vector4(0.95f, 0.75f, 0.3f, 1f), $"{form} · not saved (Cmd+S)");
                else ImGui.TextDisabled(form);
            }

            if (_scripts.ProjectRoot is not null)
            {
                ImGui.SameLine();
                ImGui.TextDisabled("·");
                ImGui.SameLine();
                if (_scripts.IsBusy) ImGui.TextColored(new Vector4(0.95f, 0.75f, 0.3f, 1f), "Compiling scripts...");
                else if (_scripts.ErrorCount > 0) ImGui.TextColored(new Vector4(1f, 0.45f, 0.4f, 1f), $"Scripts: {_scripts.ErrorCount} error{(_scripts.ErrorCount == 1 ? "" : "s")}");
                else ImGui.TextDisabled("Scripts compiled");
            }

            var fps = $"{ImGui.GetIO().Framerate:F0} fps";
            ImGui.SameLine(ImGui.GetWindowWidth() - ImGui.CalcTextSize(fps).X - 10);
            ImGui.TextDisabled(fps);
        }
        ImGui.End();
        ImGui.PopStyleVar(2);
    }

    // ---------------------------------------------------------------- commands

    void RegisterBuiltinCommands()
    {
        var commands = _editor.Commands;
        var undo = _editor.Undo;

        commands.Register(new EditorCommand
        {
            Id = "app.quit", Label = "File: Exit", MenuPath = "File/Exit", MenuOrder = 1000,
            Shortcut = Shortcut.Parse("Cmd+Q"), Execute = _window.Close,
        });

        commands.Register(new EditorCommand
        {
            Id = "edit.undo", Label = "Edit: Undo", MenuPath = "Edit/Undo", MenuOrder = 0,
            Shortcut = Shortcut.Parse("Cmd+Z"),
            CanExecute = () => undo.CanUndo,
            DynamicMenuLabel = () => undo.NextUndoName is { } name ? $"Undo {name}" : "Undo",
            Execute = () => undo.Undo(),
        });
        commands.Register(new EditorCommand
        {
            Id = "edit.redo", Label = "Edit: Redo", MenuPath = "Edit/Redo", MenuOrder = 1,
            Shortcut = Shortcut.Parse("Cmd+Shift+Z"),
            CanExecute = () => undo.CanRedo,
            DynamicMenuLabel = () => undo.NextRedoName is { } name ? $"Redo {name}" : "Redo",
            Execute = () => undo.Redo(),
        });

        commands.Register(new EditorCommand
        {
            Id = "palette.open", Label = "Command Palette", MenuPath = "Window/Command Palette...", MenuOrder = 0,
            Shortcut = Shortcut.Parse("Cmd+Shift+P"), ShowInPalette = false, Execute = _palette.Open,
        });

        commands.Register(new EditorCommand
        {
            Id = "layout.reset", Label = "Layout: Reset to Default", MenuPath = "Window/Layout/Reset to Default",
            MenuOrder = 0, Execute = ResetLayout,
        });
        commands.Register(new EditorCommand
        {
            Id = "layout.saveAs", Label = "Layout: Save Layout As...", MenuPath = "Window/Layout/Save Layout As...",
            MenuOrder = 1, Execute = _saveLayoutDialog.Open,
        });

        commands.Register(new EditorCommand
        {
            Id = "extensions.reloadAll", Label = "Extensions: Reload All",
            CanExecute = () => _extensions.Extensions.Any(e => e.Kind == ExtensionKind.Dll && e.State == ExtensionState.Loaded),
            // Deferred so an extension is never unloaded while its own code is on the stack.
            Execute = () => Defer(() =>
            {
                foreach (var extension in _extensions.Extensions.Where(e => e.Kind == ExtensionKind.Dll && e.State == ExtensionState.Loaded).ToList())
                    _extensions.Reload(extension);
            }),
        });

        var play = _editor.PlayMode;
        commands.Register(new EditorCommand
        {
            Id = "play.toggle", Label = "Play: Play / Stop", MenuPath = "Edit/Play", MenuOrder = 100,
            Shortcut = Shortcut.Parse("Cmd+P"),
            DynamicMenuLabel = () => play.State == PlayState.Editing ? "Play" : "Stop",
            Execute = () => { if (play.State == PlayState.Editing) play.Play(); else play.Stop(); },
        });
        commands.Register(new EditorCommand
        {
            Id = "play.pause", Label = "Play: Pause / Resume", MenuPath = "Edit/Pause", MenuOrder = 101,
            Shortcut = Shortcut.Parse("Cmd+Alt+P"),
            CanExecute = () => play.State != PlayState.Editing,
            IsChecked = () => play.State == PlayState.Paused,
            Execute = play.TogglePause,
        });
        commands.Register(new EditorCommand
        {
            Id = "play.step", Label = "Play: Step One Frame", MenuPath = "Edit/Step", MenuOrder = 102,
            Shortcut = Shortcut.Parse("Cmd+Alt+."), Execute = play.Step,
        });

        commands.Register(new EditorCommand
        {
            Id = "scripts.recompile", Label = "Scripts: Recompile All", Shortcut = Shortcut.Parse("Cmd+R"),
            CanExecute = () => _scripts.ProjectRoot is not null, Execute = _scripts.RecompileAll,
        });

        commands.Register(new EditorCommand
        {
            Id = "dev.imguiDemo", Label = "Developer: ImGui Demo", MenuPath = "Window/Developer/ImGui Demo",
            MenuOrder = 1100, IsChecked = () => _showImGuiDemo, Execute = () => _showImGuiDemo = !_showImGuiDemo,
        });
        commands.Register(new EditorCommand
        {
            Id = "dev.imguiMetrics", Label = "Developer: ImGui Metrics", MenuPath = "Window/Developer/ImGui Metrics",
            MenuOrder = 1101, IsChecked = () => _showImGuiMetrics, Execute = () => _showImGuiMetrics = !_showImGuiMetrics,
        });
    }

    /// <summary>One Load and one Delete command per saved layout file.</summary>
    void RefreshLayoutCommands()
    {
        foreach (var id in _layoutCommandIds) _editor.Commands.Unregister(id);
        _layoutCommandIds.Clear();

        var names = _store.ListLayouts();
        for (var i = 0; i < names.Count; i++)
        {
            var name = names[i];
            Add(new EditorCommand
            {
                Id = LayoutCommandPrefix + name, Label = $"Layout: Load \"{name}\"",
                MenuPath = $"Window/Layout/{name}", MenuOrder = 100 + i, Execute = () => LoadLayout(name),
            });
            Add(new EditorCommand
            {
                Id = LayoutDeletePrefix + name, Label = $"Layout: Delete \"{name}\"",
                MenuPath = $"Window/Layout/Delete/{name}", MenuOrder = 1000 + i, Execute = () => DeleteLayout(name),
            });
        }

        void Add(EditorCommand command)
        {
            _editor.Commands.Register(command);
            _layoutCommandIds.Add(command.Id);
        }
    }

    void SaveLayout(string name)
    {
        _store.SaveLayout(name, CaptureState());
        Log.Info($"Saved layout \"{name}\".");
        RefreshLayoutCommands();
    }

    void LoadLayout(string name)
    {
        if (_store.LoadLayout(name) is { } state) _pendingState = state;
        else Log.Warning($"Layout \"{name}\" could not be loaded.");
    }

    void DeleteLayout(string name)
    {
        if (_store.DeleteLayout(name)) Log.Info($"Deleted layout \"{name}\".");
        RefreshLayoutCommands();
    }
}
