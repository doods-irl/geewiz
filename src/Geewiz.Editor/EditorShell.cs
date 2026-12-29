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
    readonly DevReload _reload = new();

    /// <summary>Something asked for the window to close (Exit, Cmd+Q, a reload). The app closes it once the frame is finished: closing in the middle of one tears ImGui down under the code still drawing.</summary>
    public bool CloseRequested { get; private set; }

    /// <summary>Asks for the window to close after this frame.</summary>
    public void RequestClose() => CloseRequested = true;
    bool _devKeyUp; // for the --exec key command
    ImGuiKey? _devKey;
    ImGuiKey[] _devMods = []; // held with it: "key:Ctrl+Shift+F"


    /// <summary>The pointer scripted runs (--exec mouse:x:y, down, up, wheel:n) steer.</summary>
    internal DevPointer Pointer { get; init; } = new();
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
    readonly WorkspaceTabs _tabs = new();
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
        Clipboard.Reader = () => keyboard?.ClipboardText ?? "";
        Clipboard.Writer = text => { if (keyboard is not null) keyboard.ClipboardText = text; };
        _gui = new ImGuiGui(() => keyboard?.ClipboardText ?? "", text => { if (keyboard is not null) keyboard.ClipboardText = text; },
            () => keyboard is null ? KeyModifiers.None : ShortcutRouter.ReadModifiers(keyboard),
            hold =>
            {
                if (input.Mice.FirstOrDefault() is not { } mouse) return;
                try { mouse.Cursor.CursorMode = hold ? CursorMode.Disabled : CursorMode.Normal; } // disabled: hidden, held still, still reports movement
                catch (Exception e) when (e is NotSupportedException or InvalidOperationException) { Log.Warning($"The pointer can't be held: {e.Message}"); }
            },
            to => { if (input.Mice.FirstOrDefault() is { } mouse) mouse.Position = to; },
            texture => (graphics as Graphics.VulkanGraphics)?.InterfaceTextureOf(texture) ?? 0);
        _editor = new EditorContext(options.SettingsDirectory, graphics) { IsPlayer = options.Player };
        _editor.Inspectors.Sources = new InspectorSources(_editor);
        _extensions = new ExtensionHost(_editor);
        // Scripts compile against .NET plus exactly the public editor API, like extension DLLs.
        // Game scripts (everything under Assets/ outside Editor folders) see only the runtime, never the editor.
        _scripts = new ScriptHost(_extensions,
            new ScriptCompiler([typeof(Log).Assembly.Location, typeof(Scene).Assembly.Location, typeof(EditorPanel).Assembly.Location, typeof(Builtins.MemberEditor).Assembly.Location]),
            new ScriptCompiler([typeof(Log).Assembly.Location, typeof(Scene).Assembly.Location], ScriptKind.Game) { Debuggable = !options.Player });
        Text.CodeIntelligence.Provider = _scripts.CodeIntelligence;
        Text.CodeOutline.Provider = (language, text) => language == Text.CodeLanguage.CSharp ? ScriptOutline.Of(text) : [];
        _game = new Game.GameRuntime(_editor, _scripts, keyboard, input);
        _prefabs = new Game.PrefabSync(_editor);
        _projects = new ProjectController(_editor, _scripts, window, options.SettingsDirectory, _gui);
        _store = new WorkspaceStore(options.SettingsDirectory);
        _menu = new MenuBar(_editor.Commands, Execute) { DrawRight = DrawReloadButton };
        _palette = new CommandPalette(_editor.Commands, Enqueue, () => _editor.Project.Root, OpenAssetFromPalette, RecentFiles,
            () => Builtins.CodePanel.ActiveFile, (file, line, column) => Builtins.CodePanel.Open(_editor, file, line, column));
        // Scenes opened and files shown in the Code window: the palette lists them first (kept per project).
        _editor.Scenes.Changed += () => { if (_editor.Scenes.Path is { } scene) RememberRecent(scene); };
        Builtins.CodePanel.Shown += file => { if (_editor.Project.Root is { } root) RememberRecent(Path.GetRelativePath(root, file).Replace('\\', '/')); };
        _saveLayoutDialog = new SaveLayoutDialog(_store, SaveLayout);
        _toolbar = new PlayToolbar(_editor.PlayMode, _editor.Commands, Execute, _tabs, id => _editor.Panels.Descriptors.Any(d => d.Id == id), new TabChoices(_editor, _tabs));
        if (!options.Player) _editor.Panels.SelectTab = id => _tabs.IsVisible(id) && _tabs.Select(id);
        if (!options.Player) _editor.Panels.ShowInTab = id => _tabs.Owning(id) is { } owner && _tabs.IsVisible(owner.Id) && _tabs.Select(owner.Id);
        _ = new ShortcutRouter(_editor.Commands, input, Enqueue)
        {
            // Keys belong to the game while playing, and to "press a key to bind" while it's listening.
            LeavePlainKeysToGame = () => (_editor.PlayMode.State == PlayState.Playing && !ScriptDebugger.IsPaused) || InputDevices.Listening,
            LeaveMovementToView = () => _gui.OverFlyingView,
        };

        // Stopped at a breakpoint: show the line in the code editor.
        if (!options.Player)
            ScriptDebugger.Stopped += () =>
            {
                if (ScriptDebugger.Stop is { } stop) _editor.Project.OpenInCodeEditor(stop.Point.File, stop.Point.Line);
            };

        // The code editor's text size is kept between sessions.
        EditorFonts.CodeSize = _editor.Preferences.Get(CodeSizePreference, EditorFonts.MonoSize);
        EditorFonts.CodeSizeChanged += size => _editor.Preferences.Set(CodeSizePreference, size);
        Builtins.ScriptFormatting.Formatter = ScriptFormatter.Format;
        Builtins.CodeDocuments.FormatOnSave = _editor.Preferences.Get(Builtins.ScriptFormatting.Preference,false);
        _editor.Scenes.AskBeforeLeaving = !options.Player && _editor.Preferences.Get(AskKey,true);
        _editor.Scenes.Saved += path => { _saved = Path.GetFileName(path); _savedUntil = Environment.TickCount64 + 3500; };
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
        // Scenes are read with a progress bar where someone is watching; one opened by a script or a capture is wanted at once.
        _editor.Scenes.LoadsInBackground = Geewiz.Vulkan.VkSceneRenderer.CompileInBackground;
        _projects.OpenStartupProject(options.ProjectPath);
        // Dev: GEEWIZ_START_SCENE=Assets/Scenes/X.scene makes --player start there (for captures of a scene as a game shows it).
        if (options.Player && _editor.Project.Root is { } root && (Environment.GetEnvironmentVariable("GEEWIZ_START_SCENE") is { Length: > 0 } forced ? forced : BuildSettings.Load(root).StartScene) is { Length: > 0 } start) _editor.Scenes.Open(start);
    }

    /// <summary>True while scripts are waiting to compile or compiling (used to time --exec and --capture).</summary>
    public bool IsSettling => WaitingForPlayer || _scripts.IsBusy;

    /// <summary>Preference: how many frames a second the editor draws once nobody has touched it for a moment (0: always full speed).</summary>
    public const string IdleFpsPreference = "geewiz.editor.idleFps";

    /// <summary>Preference: the code editor's text size.</summary>
    public const string CodeSizePreference = "geewiz.code.fontSize";
    public const int DefaultIdleFps = 30;

    int _idleFps = DefaultIdleFps;
    long _idleFpsReadAt;

    /// <summary>The frame rate to fall back to while idle, or 0 for none (read from the preferences at most once a second).</summary>
    public int IdleFramesPerSecond
    {
        get
        {
            var now = Environment.TickCount64;
            if (now - _idleFpsReadAt > 1000)
            {
                _idleFpsReadAt = now;
                _idleFps = Math.Max(0, _editor.Preferences.Get(IdleFpsPreference, DefaultIdleFps));
            }
            return _idleFps;
        }
    }

    /// <summary>Whether the editor may slow down when idle: not while a game runs, scripts build or the debugger has stopped one.</summary>
    public bool MayIdle => _editor.PlayMode.State == PlayState.Editing && !IsSettling && !ScriptDebugger.IsPaused;
    readonly LandscapePreview? _landscapePreview =
        Environment.GetEnvironmentVariable("GEEWIZ_LANDSCAPE_PREVIEW") == "1" ? new() : null;
    internal bool WaitingForPlayer => _options.Player && !_playerStarted;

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
        if (!_options.Player && _editor.Project.Root is { } shaderRoot) ShaderPrecompiler.Remember(shaderRoot); // so the next Build Game ships what this session used
        _projects.Shutdown(); // packs a .geewiz project back into its file
        _recovery?.Finish();  // everything saved: the recovery copies go
        // The recovery window is about this session's leftovers: it isn't kept in the saved layout.
        if (_editor.Panels.OpenPanels.FirstOrDefault(p => p.Descriptor.Id == "geewiz.recovery") is { } recoveryPanel) _editor.Panels.Close(recoveryPanel);
    }

    /// <summary>Copies of unsaved work, against crashes (not in a built game).</summary>
    Services.Recovery? _recovery;
    string? _recoveryRoot;

    /// <summary>Once a frame: keeps the recovery copies up to date, and when a project opens, offers what an earlier session left unsaved.</summary>
    void TickRecovery()
    {
        if (_options.Player) return;
        if (_recovery is null && _editor.Scenes is Services.SceneService scenes)
            Panels.RecoveryPanel.Service = _recovery = new Services.Recovery(_editor, scenes);
        if (_recovery is null) return;
        if (_editor.Project.Root != _recoveryRoot)
        {
            _recoveryRoot = _editor.Project.Root;
            if (_recoveryRoot is { } root && Services.Recovery.LeftOver(root).Count > 0)
            {
                Log.Warning("An earlier session left unsaved work in this project: see File > Recover Unsaved Work.");
                _editor.Panels.Open("geewiz.recovery");
            }
        }
        _recovery.Tick();
    }

    public IEditorContext Editor => _editor;

    /// <summary>Queues a command to run at the start of the next frame.</summary>
    /// <summary>Taps the key an --exec key command asked for (down this frame, up the next); called just before ImGui starts a frame.</summary>
    public void ApplyDevInput()
    {
        var io = ImGui.GetIO();
        if (_devKeyUp && _devKey is { } release)
        {
            io.AddKeyEvent(release, false);
            foreach (var mod in _devMods) io.AddKeyEvent(mod, false);
            _devKey = null; _devKeyUp = false; _devMods = [];
        }
        else if (_devKey is { } tap)
        {
            foreach (var mod in _devMods) io.AddKeyEvent(mod, true);
            io.AddKeyEvent(tap, true);
            _devKeyUp = true;
        }
        CodeEditorWidget.DevPointer = Pointer.Position; // hovering in the code editor follows the same pointer
    }

    public void Enqueue(string commandId) => _pendingCommands.Enqueue(commandId);

    string RecentKey => $"geewiz.recentFiles.{(_editor.Project.Root is { } root ? Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(root)))[..12] : "none")}";

    /// <summary>The project's recently opened scenes and files (project-relative, newest first), those that still exist.</summary>
    IReadOnlyList<string> RecentFiles()
    {
        if (_editor.Project.Root is not { } root) return [];
        return [.. _editor.Preferences.Get(RecentKey, new List<string>()).Where(p => File.Exists(Path.Combine(root, p)))];
    }

    void RememberRecent(string relative)
    {
        if (_editor.Project.Root is null || relative.StartsWith("..", StringComparison.Ordinal)) return;
        var list = _editor.Preferences.Get(RecentKey, new List<string>());
        list.Remove(relative);
        list.Insert(0, relative);
        if (list.Count > 30) list.RemoveRange(30, list.Count - 30);
        _editor.Preferences.Set(RecentKey, list);
    }

    void OpenAssetFromPalette(string relative)
    {
        if (_editor.Project.Root is not { } root) return;
        var path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(path)) return;
        if (path.EndsWith(SceneFile.Extension, StringComparison.OrdinalIgnoreCase)) _editor.Scenes.OpenWithProgress(relative);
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
        // Dev hooks for captures: "breakpoint:Assets/Scripts/A.cs:8" toggles a breakpoint, "open-panel:geewiz.debugger" opens a panel, "open-universe:Assets/Universe/A.universe" opens the Universe Editor on a file, "select-file:Assets/Items/Sword.asset" selects a project file as the Project panel would, "open-scene:Assets/Scenes/X.scene" opens a scene, "select-entity:Terrain" selects an entity of it by name.
        if (commandId.StartsWith("select-file:", StringComparison.Ordinal) && _editor.Project.Root is { } fileRoot)
        {
            _editor.Selection.Select(new Builtins.ProjectItem(Path.Combine(fileRoot, commandId["select-file:".Length..])));
            return;
        }
        if (commandId.StartsWith("breakpoint:", StringComparison.Ordinal) && _editor.Project.Root is { } breakRoot)
        {
            var parts = commandId["breakpoint:".Length..].Split(':'); // "breakpoint:Assets/Scripts/A.cs:8" sets or removes one
            Breakpoints.Toggle(Path.Combine(breakRoot, parts[0]), int.Parse(parts[1]));
            return;
        }
        if (commandId.StartsWith("open-panel:", StringComparison.Ordinal))
        {
            _editor.Panels.Open(commandId["open-panel:".Length..]);
            return;
        }
        if (commandId.StartsWith("open-universe:", StringComparison.Ordinal))
        {
            Geewiz.Editor.Builtins.UniverseEditorPanel.OpenFile(_editor, commandId["open-universe:".Length..]); // dev hook: opens the Universe Editor on a .universe file
            return;
        }
        if (commandId.StartsWith("close-panel:", StringComparison.Ordinal))
        {
            var panelId = commandId["close-panel:".Length..];
            if (_editor.Panels.OpenPanels.FirstOrDefault(p => p.Descriptor.Id == panelId) is { } open) _editor.Panels.Close(open);
            return;
        }
        if (commandId.StartsWith("select-entity:", StringComparison.Ordinal)) // dev hook: selects the first entity of the open scene with that name
        {
            var name = commandId["select-entity:".Length..];
            if (_editor.Scenes.Active.All().FirstOrDefault(e => e.Name == name) is { } entity) _editor.Selection.Select(entity);
            return;
        }
        if (commandId.StartsWith("open-prefab:", StringComparison.Ordinal))
        {
            _editor.Scenes.OpenPrefab(commandId["open-prefab:".Length..]);
            return;
        }
        if (commandId == "close-prefab")
        {
            _editor.Scenes.ClosePrefab();
            return;
        }
        if (commandId.StartsWith("open-scene:", StringComparison.Ordinal))
        {
            _editor.Scenes.Open(commandId["open-scene:".Length..]);
            return;
        }
        // Dev hooks for captures of the code editor: "open-code:Assets/Scripts/A.cs:7:5" opens a file with the caret there (1-based),
        // "type:Maths." types into the focused editor like a keyboard would (~ stands for a comma, which --exec can't carry), "mouse:600:400" moves the pointer there.
        if (commandId.StartsWith("load-scene:", StringComparison.Ordinal)) // dev hook: as a double-click opens it, with the progress bar
        {
            _editor.Scenes.OpenWithProgress(commandId["load-scene:".Length..]);
            return;
        }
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
        // Pointer and keys for captures: "mouse:x:y" moves the pointer there and keeps it there, "down" and "up" press and let go of the left button
        // ("rdown"/"rup": the right), "wheel:-1" scrolls, "pad:Gamepad A" / "padup:Gamepad A" hold and release a control on a pretend gamepad, "padstick:0:1" holds its left stick, "key:Delete" taps a key (Delete, F, Escape, A).
        // "wait:300" pauses that long (ms) before the next step, for work that finishes on another thread (a search, a bake).
        if (commandId.StartsWith("wait:", StringComparison.Ordinal) && int.TryParse(commandId["wait:".Length..], out var waitMs))
        {
            Thread.Sleep(Math.Clamp(waitMs, 0, 10_000));
            return;
        }
        if (commandId.StartsWith("mouse:", StringComparison.Ordinal))
        {
            var xy = commandId["mouse:".Length..].Split(':');
            Pointer.Position = new Vector2(float.Parse(xy[0]), float.Parse(xy[1]));
            _game.DevMouse = Pointer.Position;
            return;
        }
        switch (commandId)
        {
            case "down": Pointer.Left = true; return;
            case "up": Pointer.Left = false; return;
            case "rdown": Pointer.Right = true; return;
            case "rup": Pointer.Right = false; return;
        }
        if (commandId.StartsWith("pad:", StringComparison.Ordinal)) { _game.DevControls.Add(commandId["pad:".Length..]); return; }
        if (commandId.StartsWith("padstick:", StringComparison.Ordinal))
        {
            var xy = commandId["padstick:".Length..].Split(':');
            _game.DevStick = new Vector2(float.Parse(xy[0]), float.Parse(xy[1]));
            return;
        }
        if (commandId.StartsWith("padup:", StringComparison.Ordinal)) { _game.DevControls.Remove(commandId["padup:".Length..]); return; }
        if (commandId.StartsWith("wheel:", StringComparison.Ordinal)) { (Pointer.Wheel, Pointer.WheelFrames) = (float.Parse(commandId["wheel:".Length..]), 1); return; }
        if (commandId.StartsWith("key:", StringComparison.Ordinal))
        {
            // "key:Ctrl+Shift+F" holds the modifiers while it taps the last key.
            var names = commandId["key:".Length..].Split('+');
            var mods = names[..^1].Select(m => m.ToLowerInvariant() switch
            {
                "ctrl" => ImGuiKey.ModCtrl, "shift" => ImGuiKey.ModShift, "alt" => ImGuiKey.ModAlt, "cmd" or "super" => ImGuiKey.ModSuper,
                _ => ImGuiKey.None,
            }).ToArray();
            if (Enum.TryParse<ImGuiKey>(names[^1], out var tapped) && !mods.Contains(ImGuiKey.None)) { _devKey = tapped; _devMods = mods; }
            else Log.Warning($"--exec {commandId}: not a key.");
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

    // ---------------------------------------------------------------- the reload button

    /// <summary>
    /// A circular arrow at the right end of the menu bar: rebuilds Geewiz from the repository it is running from and starts it again with the latest
    /// changes. It turns while building and goes red if the build failed (the Console has the errors). Hidden when not run from a checkout.
    /// </summary>
    void DrawReloadButton()
    {
        if (!DevReload.Available || _options.Player) return;
        var side = ImGui.GetFrameHeight();
        ImGui.SameLine(ImGui.GetWindowWidth() - side - ImGui.GetStyle().WindowPadding.X - 4);
        var origin = ImGui.GetCursorScreenPos();
        var clicked = ImGui.InvisibleButton("##reload", new Vector2(side, side));
        var hovered = ImGui.IsItemHovered();
        if (clicked && _reload.State != ReloadState.Building) { _reload.Dismiss(); _reload.Start(); }
        if (hovered)
            ImGui.SetTooltip(_reload.State switch
            {
                ReloadState.Building => "Building the latest changes…",
                ReloadState.Failed => $"The build failed: {_reload.Failure}\nClick to try again. The Console has the errors.",
                _ => "Rebuild and reload Geewiz with the latest changes",
            });

        var colour = _reload.State == ReloadState.Failed ? new Vector4(0.95f, 0.4f, 0.38f, 1)
            : _reload.State == ReloadState.Building ? new Vector4(0.4f, 0.66f, 1f, 1)
            : hovered ? new Vector4(1, 1, 1, 1) : new Vector4(0.72f, 0.75f, 0.82f, 1);
        var centre = origin + new Vector2(side, side) / 2;
        var radius = side * 0.27f;
        var draw = ImGui.GetWindowDrawList();
        var ink = ImGui.GetColorU32(colour);
        // An open circle with an arrow head on its end; while building the whole thing turns.
        var spin = _reload.State == ReloadState.Building ? (float)ImGui.GetTime() * 5f : 0f;
        float from = -1.2f + spin, to = 4.1f + spin;
        draw.PathArcTo(centre, radius, from, to, 24);
        draw.PathStroke(ink, ImDrawFlags.None, 1.8f);
        var tip = centre + new Vector2(MathF.Cos(to), MathF.Sin(to)) * radius;
        var along = new Vector2(-MathF.Sin(to), MathF.Cos(to));          // the way the arc is heading
        var across = new Vector2(MathF.Cos(to), MathF.Sin(to));
        draw.AddTriangleFilled(tip + along * 3.4f, tip - along * 1.2f + across * 2.9f, tip - along * 1.2f - across * 2.9f, ink);
    }

    // ---------------------------------------------------------------- frame

    public void Draw()
    {
        _gui.EndFrame();
        TickRecovery();
        _editor.Scenes.Tick();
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

        DrawInterface();
    }

    /// <summary>
    /// A frame drawn while the game is stopped at a breakpoint (see <see cref="ScriptDebugger"/>): the editor works as usual, but nothing in the
    /// game runs, and commands that would change what's playing wait until it carries on.
    /// </summary>
    public void DrawPaused()
    {
        _gui.EndFrame();
        var waiting = new List<string>();
        while (_pendingCommands.TryDequeue(out var id))
        {
            // The debugger's own commands run; so do the dev hooks (they all contain a colon). Anything else waits.
            if (id.StartsWith("debug.", StringComparison.Ordinal) || id.Contains(':')) Execute(id);
            else
            {
                waiting.Add(id);
                // Stop or Play while stopped means "stop the game": let the stopped script end first.
                if (id == "play.toggle") ScriptDebugger.Abort();
            }
        }
        foreach (var id in waiting) _pendingCommands.Enqueue(id);
        DrawInterface();
    }

    void DrawInterface()
    {
        if (_reload.Poll())
        {
            DevReload.SceneToReopen = _editor.Scenes.ScenePath; // so the scene being worked on is the one that comes back
            RequestClose(); // the latest changes are built: close, and Program starts it again
        }
        if (_options.Player) PlayerTick();
        else
        {
            _tabs.SceneIs(_editor.Scenes.Active);
            _tabs.PlayStateChanged(_editor.PlayMode.State != PlayState.Editing);
            _menu.Draw();
            _toolbar.Draw();
            DrawScenePrompt();
            DrawSceneLoading();
            DrawPreferences();
        }
        if (!_options.Player && !_tabs.ClassicShowing)
        {
            // A workspace tab: its panel fills the window between the toolbar and the status bar, and the docked layout rests until the Scene tab is chosen again.
            DrawStatusBar();
            DrawTabPanel();
            _palette.Draw();
            _saveLayoutDialog.Draw();
            _projects.DrawDialogs();
            return;
        }
        if (!_options.Player) foreach (var tab in _tabs.Visible) foreach (var region in tab.Regions) if (!region.Borrowed) _editor.Panels.AdoptIfOpen(region.PanelId);   // panels that live in a tab are not drawn in the docked layout
        DrawDockspace();
        if (!_options.Player) DrawStatusBar();
        if (_options.Player)
        {
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero); // the game reaches the window's edges
            ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
            _editor.Panels.Draw(_layout, _gui);
            ImGui.PopStyleVar(2);
            if (_playerStarted && _editor.PlayMode.State == PlayState.Playing)
                _landscapePreview?.Draw(_editor.Scenes.Active);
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
        if (_editor.PlayMode.State == PlayState.Editing) RequestClose();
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

    /// <summary>The showing workspace tab's panels, arranged as its layout says, filling the space between the toolbar and the status bar.</summary>
    void DrawTabPanel()
    {
        var tab = _tabs.Selected;
        var viewport = ImGui.GetMainViewport();
        var position = viewport.WorkPos + new Vector2(0, PlayToolbar.Height);
        var size = viewport.WorkSize - new Vector2(0, PlayToolbar.Height + StatusBarHeight);
        var drawn = false;
        foreach (var (region, at, space) in WorkspaceTabs.Arrange(position, size, tab.Regions))
        {
            var panel = region.Borrowed ? _editor.Panels.Borrow(region.PanelId) : _editor.Panels.Host(region.PanelId);
            if (panel is null) continue;
            _editor.Panels.DrawHosted(panel, at, space, _gui);
            drawn = true;
        }
        if (drawn) return;
        ImGui.SetNextWindowPos(position);
        ImGui.SetNextWindowSize(size);
        ImGui.SetNextWindowViewport(viewport.ID);
        if (ImGui.Begin("##TabMissing", ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoDocking))
            ImGui.TextDisabled($"{tab.Title} isn't available in this editor.");
        ImGui.End();
    }

    const string AskKey = "geewiz.scenes.askBeforeLeaving";
    bool _preferencesOpen, _focusPreferences;
    string _editorCommand = "", _saved = "";
    long _savedUntil;

    void DrawScenePrompt()
    {
        var scenes = _editor.Scenes;
        if (scenes.PendingLeave is not { } action) return;
        const string title = "Unsaved scene";
        if (!ImGui.IsPopupOpen(title)) ImGui.OpenPopup(title);
        var keep = true;
        if (!ImGui.BeginPopupModal(title,ref keep,ImGuiWindowFlags.AlwaysAutoResize))
        {
            if (!keep) scenes.ResolvePending(null);
            return;
        }
        ImGui.TextUnformatted($"Save changes to {scenes.Active.Name} before you {action}?");
        bool? answer = null;
        if (ImGui.Button("Save",new Vector2(96,0))) answer = true;
        ImGui.SetItemDefaultFocus();
        ImGui.SameLine();
        if (ImGui.Button("Don't Save",new Vector2(110,0))) answer = false;
        ImGui.SameLine();
        if (ImGui.Button("Cancel",new Vector2(96,0)) || ImGui.IsKeyPressed(ImGuiKey.Escape) || !keep || answer.HasValue)
        {
            ImGui.CloseCurrentPopup();
            scenes.ResolvePending(answer);
        }
        ImGui.EndPopup();
    }

    /// <summary>How many shaders are still being compiled for what is on screen (what uses them appears as they are done).</summary>
    public Func<int>? CompilingShaders { get; set; }
    int _mostCompiling;

    /// <summary>The bar while a scene is read, over everything because what is done to the old scene now would be lost; then a small one while its shaders compile, over nothing.</summary>
    void DrawSceneLoading()
    {
        const string title = "Opening scene";
        var load = _editor.Scenes.Loading;
        if (load is { Elapsed: > 150 } && _editor.Scenes.PendingLeave is null)
        {
            if (!ImGui.IsPopupOpen(title)) ImGui.OpenPopup(title);
        }
        var viewport = ImGui.GetMainViewport();
        ImGui.SetNextWindowPos(viewport.Pos + viewport.Size / 2, ImGuiCond.Always, new Vector2(.5f, .5f));
        if (ImGui.BeginPopupModal(title, ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings))
        {
            if (load is null) ImGui.CloseCurrentPopup();
            else
            {
                ImGui.TextUnformatted(load.Name);
                ImGui.ProgressBar(load.Progress, new Vector2(360, 0), $"{load.Progress * 100:0}%");
                ImGui.TextDisabled(load.Stage + "...");
                ImGui.SameLine(360 - 80);
                if (ImGui.Button("Cancel", new Vector2(88, 0)) || ImGui.IsKeyPressed(ImGuiKey.Escape))
                {
                    _editor.Scenes.CancelLoading();
                    ImGui.CloseCurrentPopup();
                }
            }
            ImGui.EndPopup();
        }

        var left = load is null ? CompilingShaders?.Invoke() ?? 0 : 0;
        _mostCompiling = left == 0 ? 0 : Math.Max(_mostCompiling, left);
        if (left == 0) return;
        ImGui.SetNextWindowPos(viewport.Pos + new Vector2(viewport.Size.X / 2, viewport.Size.Y - 48), ImGuiCond.Always, new Vector2(.5f, 1));
        ImGui.SetNextWindowBgAlpha(.9f);
        if (ImGui.Begin("##compiling", ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoInputs | ImGuiWindowFlags.NoDocking | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.AlwaysAutoResize))
            ImGui.ProgressBar((_mostCompiling - left) / (float)_mostCompiling, new Vector2(300, 0), left == 1 ? "Preparing 1 shader" : $"Preparing {left} shaders");
        ImGui.End();
    }

    void DrawPreferences()
    {
        if (!_preferencesOpen) return;
        if (_focusPreferences) { ImGui.SetNextWindowFocus(); _focusPreferences = false; }
        ImGui.SetNextWindowSize(new Vector2(520,355),ImGuiCond.FirstUseEver);
        if (ImGui.Begin("Preferences",ref _preferencesOpen,ImGuiWindowFlags.NoDocking))
        {
            var prefs = _editor.Preferences;
            ImGui.TextDisabled("Editor");
            var ask = _editor.Scenes.AskBeforeLeaving;
            if (ImGui.Checkbox("Ask before leaving an unsaved scene",ref ask))
                prefs.Set(AskKey, _editor.Scenes.AskBeforeLeaving = ask);
            var fps = IdleFramesPerSecond;
            if (ImGui.SliderInt("Idle FPS",ref fps,0,120))
            {
                _idleFps = Math.Clamp(fps,0,120);
                prefs.Set(IdleFpsPreference,_idleFps);
            }
            ImGui.TextDisabled("0 keeps the editor at full speed.");
            ImGui.Separator();
            ImGui.TextDisabled("Scripts");
            var sizes = EditorFonts.MonoSizes;
            int size = Array.IndexOf(sizes,EditorFonts.CodeSize);
            if (ImGui.Combo("Font size",ref size,sizes.Select(s=>s.ToString()).ToArray(),sizes.Length))
                EditorFonts.CodeSize = sizes[size];
            bool format = Builtins.CodeDocuments.FormatOnSave;
            if (ImGui.Checkbox("Format C# on save",ref format))
                prefs.Set(Builtins.ScriptFormatting.Preference,Builtins.CodeDocuments.FormatOnSave = format);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Uses Roslyn in memory. Files containing layout blocks or syntax errors stay unchanged.");
            const string externalKey = Services.ProjectService.OpenExternallyPreference;
            bool external = prefs.Get(externalKey,false);
            if (ImGui.Checkbox("Open scripts in an external editor",ref external)) prefs.Set(externalKey,external);
            ImGui.SetNextItemWidth(-1);
            ImGui.InputTextWithHint("##editorCommand","code --goto {file}:{line}:{column}",ref _editorCommand,1024);
            if (ImGui.IsItemDeactivatedAfterEdit()) prefs.Set(CodeEditorLauncher.CommandPreference,_editorCommand.Trim());
            ImGui.TextDisabled("Leave blank to use automatic detection.");
        }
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
            var sceneLabel = scenes.EditingPrefab is { } prefab ? $"Prefab: {Path.GetFileNameWithoutExtension(prefab)}" : scenes.Path is { } scenePath ? Path.GetFileName(scenePath) : $"{scenes.Active.Name} (not saved yet)";
            if (scenes.HasUnsavedChanges) ImGui.TextColored(new Vector4(0.95f, 0.75f, 0.3f, 1f), $"{sceneLabel} •");
            else ImGui.TextDisabled(sceneLabel);
            if (Environment.TickCount64 < _savedUntil)
            {
                ImGui.SameLine();
                ImGui.TextColored(new Vector4(.48f,.86f,.64f,1), $"Saved {_saved}");
            }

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

            // Shaders compiling in the background: the objects that use them appear when they're done.
            if (Geewiz.Vulkan.VkShaderCompiler.Compiling is var shaders and > 0)
            {
                ImGui.SameLine();
                ImGui.TextDisabled("·");
                ImGui.SameLine();
                ImGui.TextColored(new Vector4(0.95f, 0.75f, 0.3f, 1f), $"Compiling {shaders} shader{(shaders == 1 ? "" : "s")}...");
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
            Id = "app.reload", Label = "Geewiz: Rebuild and Reload", MenuPath = "Tools/Rebuild and Reload Geewiz", MenuOrder = 9000,
            CanExecute = () => DevReload.Available && _reload.State != ReloadState.Building,
            Execute = () => { _reload.Dismiss(); _reload.Start(); },
        });
        commands.Register(new EditorCommand
        {
            Id = "app.quit", Label = "File: Exit", MenuPath = "File/Exit", MenuOrder = 1000,
            Shortcut = Shortcut.Parse("Cmd+Q"), Execute = RequestClose,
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
            Id = "editor.preferences", Label = "Preferences", MenuPath = "Edit/Preferences...", MenuOrder = 99,
            Execute = () =>
            {
                _editorCommand = _editor.Preferences.Get(CodeEditorLauncher.CommandPreference, "") ?? "";
                _preferencesOpen = true;
                _focusPreferences = true;
            },
        });
        commands.Register(new EditorCommand
        {
            Id = "editor.savePowerWhenIdle", Label = "Editor: Save Power When Idle", MenuPath = "Window/Save Power When Idle", MenuOrder = 2,
            IsChecked = () => IdleFramesPerSecond > 0,
            Execute = () =>
            {
                _editor.Preferences.Set(IdleFpsPreference, IdleFramesPerSecond > 0 ? 0 : DefaultIdleFps);
                _idleFpsReadAt = 0;
                Log.Info(IdleFramesPerSecond > 0
                    ? $"The editor draws {IdleFramesPerSecond} frames a second when you haven't touched it for a moment (outside Play mode)."
                    : "The editor draws at full speed all the time.");
            },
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
        for (var i = 0; i < _tabs.Tabs.Count; i++)
        {
            var tab = _tabs.Tabs[i];
            // The number keys go to the tabs that are always there, so they don't move about as content tabs come and go.
            var number = tab.Appears is null ? _tabs.Tabs.Take(i + 1).Count(t => t.Appears is null) : 0;
            commands.Register(new EditorCommand
            {
                Id = "workspace." + tab.Id, Label = "Workspace: " + tab.Title, MenuPath = "Window/Workspace/" + tab.Title, MenuOrder = 5 + i,
                Shortcut = number > 0 ? Shortcut.Parse("Cmd+Alt+" + number) : null,
                IsChecked = () => _tabs.SelectedId == tab.Id,
                CanExecute = () =>
                {
                    _tabs.SceneIs(_editor.Scenes.Active);
                    return _tabs.IsVisible(tab.Id) && (tab.IsClassic || _editor.Panels.Descriptors.Any(d => d.Id == tab.PanelId));
                },
                Execute = () => _tabs.Select(tab.Id),
            });
        }
        commands.Register(new EditorCommand
        {
            Id = "play.toggle", Label = "Play: Play / Stop", MenuPath = "Edit/Play", MenuOrder = 100,
            Shortcut = Shortcut.Parse("Cmd+P"),
            DynamicMenuLabel = () => play.State == PlayState.Editing ? "Play" : "Stop",
            Execute = () => { if (play.State == PlayState.Editing) play.Play(); else play.Stop(); },
        });
        // The debugger's keys work while a script is stopped at a breakpoint.
        void DebugCommand(string id, string label, string shortcut, int order, Action run) => commands.Register(new EditorCommand
        {
            Id = id, Label = label, MenuPath = "Edit/Debug/" + label.Replace("Debug: ", ""), MenuOrder = order,
            Shortcut = Shortcut.Parse(shortcut), CanExecute = () => ScriptDebugger.IsPaused, Execute = run,
        });
        DebugCommand("debug.continue", "Debug: Continue", "F5", 110, ScriptDebugger.Continue);
        DebugCommand("debug.stepOver", "Debug: Step Over", "F10", 111, ScriptDebugger.StepOver);
        DebugCommand("debug.stepInto", "Debug: Step Into", "F11", 112, ScriptDebugger.StepInto);
        DebugCommand("debug.stepOut", "Debug: Step Out", "Shift+F11", 113, ScriptDebugger.StepOut);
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
