using System.Numerics;
using Geewiz.Core;
using Geewiz.Editor.Host.Extensions;
using Geewiz.Editor.Host.Scripting;
using Geewiz.Scripting;
using ImGuiNET;
using Silk.NET.Input;

namespace Geewiz.Editor.Host.Game;

/// <summary>
/// Connects game scripts to the editor: swaps the scene's script components to each new build (hot reload),
/// and runs the game in Play mode on a copy of the scene, restoring the edited scene, its undo history and
/// selection on Stop.
/// </summary>
public sealed class GameRuntime
{
    readonly EditorContext _editor;
    readonly IKeyboard? _keyboard;
    readonly Dictionary<Geewiz.Key, Silk.NET.Input.Key[]> _keyMap = BuildKeyMap();
    GameSession? _session;
    ScriptRunner? _runner => _session?.Runner;
    object? _undoBeforePlay;
    bool _dirtyBeforePlay;
    List<Guid> _selectedBeforePlay = [];

    readonly IInputContext? _input;
    readonly Controllers? _controllers;
    readonly Dictionary<Geewiz.Key, string> _keyLabels = [];
    long _labelsAt;
    InputFrame _lastPolled = new();
    Vector2 _lastPlayMouse;
    CursorMode _cursorMode = CursorMode.Normal;

    public GameRuntime(EditorContext editor, ScriptHost scripts, IKeyboard? keyboard, IInputContext? input = null)
    {
        _editor = editor;
        _keyboard = keyboard;
        _input = input;
        if (input is not null)
        {
            _controllers = Controllers.Start();
            InputDevices.KeyLabel = key => _keyLabels.GetValueOrDefault(key);
        }
        scripts.GameScriptsChanged += OnGameScripts;
        editor.PlayMode.StateChanged += OnPlayState;
        editor.PlayMode.Tick += OnTick;
    }

    void OnGameScripts(LoadedExtension? build, IReadOnlyList<LayoutSource> layouts)
    {
        var types = build?.Scope?.Assembly?.GetTypes() ?? [];
        ScriptTypes.Set(types);
        InspectorLayouts.Set(layouts.Select(l => new InspectorLayoutSource(l.ScriptName, l.File, l.Text, l.Line)));

        // Existing components switch to the new types, keeping their field values.
        var replaced = SceneFile.RebindScripts(_editor.Scenes.Active);
        _runner?.Rebound(replaced);
        if (_editor.Scenes.IsPlaying) SceneFile.RebindScripts(_editor.Scenes.Edited);

        var count = types.Count(t => t.IsSubclassOf(typeof(Script)) && !t.IsAbstract);
        Log.Info(build is null ? "Game scripts unloaded." : $"Game scripts ready: {count} script{(count == 1 ? "" : "s")}.");
    }

    void OnPlayState(PlayState state)
    {
        _session?.Audio.PauseAll(state == PlayState.Paused); // a paused game is silent
        if (state != PlayState.Editing && _runner is null)
        {
            Begin();
            ShowPanel("geewiz.game"); // playing: look at the game
        }
        else if (state == PlayState.Editing && _runner is not null)
        {
            End();
            ShowPanel("geewiz.scene"); // back to editing: back to the scene
        }
    }

    /// <summary>Brings a panel's tab to the front (opening it if it was closed).</summary>
    void ShowPanel(string id)
    {
        try
        {
            var panels = _editor.Panels;
            if (panels.OpenPanels.FirstOrDefault(p => p.Descriptor.Id == id) is { } open) panels.Focus(open);
            else if (panels.Descriptors.Any(d => d.Id == id)) panels.Focus(panels.Open(id));
        }
        catch (Exception e) when (e is InvalidOperationException or KeyNotFoundException)
        {
            // No such panel (e.g. the standard panels aren't loaded): nothing to show.
        }
    }

    /// <summary>
    /// What would go wrong as the game starts, said before it does: required fields left empty, scripts that aren't compiled, joints and bodies that
    /// can't work (the checks Window > Project Check runs over the whole project).
    /// </summary>
    static void WarnBeforePlay(Scene scene)
    {
        var found = new List<string>();
        foreach (var entity in scene.All())
            foreach (var component in entity.Components)
                foreach (var (severity, message) in Geewiz.Editor.Builtins.ComponentChecks.Problems(component))
                    if (severity != Geewiz.Editor.Builtins.ProjectCheck.Severity.Info)
                        found.Add($"{Geewiz.Editor.Builtins.ProjectCheck.PathOf(entity)} › {component.GetType().Name}: {message}");
        const int Shown = 12;
        foreach (var line in found.Take(Shown)) Log.Warning(line);
        if (found.Count > Shown) Log.Warning($"…and {found.Count - Shown} more (Window > Project Check lists them all).");
    }

    void Begin()
    {
        var scenes = _editor.Scenes;
        var selected = _editor.Selection.Objects.OfType<Entity>().Select(e => e.Id).ToList();
        _selectedBeforePlay = selected;
        _undoBeforePlay = _editor.Undo.SaveState();
        _dirtyBeforePlay = scenes.HasUnsavedChanges;

        var edited = scenes.Active;
        var copy = SceneFile.Copy(edited);
        WarnBeforePlay(copy);
        scenes.EnterPlay(copy);
        _editor.Selection.Select(selected.Select(copy.Find).OfType<Entity>().Cast<object>());
        _session = new GameSession(copy, Physics.Settings, _editor.Project.Root, () => SceneFile.Copy(edited));
        _session.SceneChanged += OnSceneChanged;
        _lastPlayMouse = WindowMouse();
    }

    /// <summary>The game moved to another scene: show it in the editor (Stop still goes back to the edited scene).</summary>
    void OnSceneChanged(Scene scene)
    {
        _editor.Scenes.SwapPlay(scene);
        _editor.Selection.Clear();
        Log.Info($"Now playing {scene.Name}.");
    }

    void End()
    {
        var scenes = _editor.Scenes;
        var selected = _editor.Selection.Objects.OfType<Entity>().Select(e => e.Id).ToList();
        _session?.Dispose();
        _session = null;
        Cursor.Reset();
        Gamepad.StopRumble();
        ApplyRumble(); // motors off
        ApplyCursor(overGame: false); // the editor gets its pointer back
        if (_undoBeforePlay is not null) _editor.Undo.RestoreState(_undoBeforePlay); // marks dirty; ExitPlay resets it
        _undoBeforePlay = null;
        scenes.ExitPlay(_dirtyBeforePlay);
        // Keep what's selected now if it exists outside Play mode, else go back to what was selected before Play.
        var restored = selected.Select(scenes.Active.Find).OfType<Entity>().ToList();
        if (restored.Count == 0) restored = [.. _selectedBeforePlay.Select(scenes.Active.Find).OfType<Entity>()];
        _editor.Selection.Select(restored.Cast<object>());
    }

    void OnTick(double seconds)
    {
        if (_session is null) return;
        FeedInput();
        _session.Tick((float)seconds);
        ApplyRumble();
        if (_session is { QuitRequested: true }) _editor.PlayMode.Stop(); // Game.Quit()
    }

    /// <summary>
    /// The frame's input for the game. The mouse is in game pixels (the Game view's top-left is 0,0); while the
    /// cursor is locked it sits in the middle of the game and only its movement counts. Escape unlocks it.
    /// </summary>
    void FeedInput()
    {
        var frame = ReadDevices(ignoreKeysWhileTyping: true);
        var window = WindowMouse();
        frame.Vectors[InputControls.MouseDelta] = Screen.FromWindowDelta(window - _lastPlayMouse) * new Vector2(1, -1); // up is +Y, like sticks
        _lastPlayMouse = window;

        if (Cursor.Locked && frame.Value(nameof(Geewiz.Key.Escape)) >= 0.5f && _lastPolled.Value(nameof(Geewiz.Key.Escape)) < 0.5f)
        {
            Cursor.Locked = false; // let go of the mouse, as in Unity's editor
            Cursor.Visible = true;
        }
        if (Cursor.Locked) (frame.MousePosition, frame.MouseOverGame) = (Screen.Size / 2, true);
        else (frame.MousePosition, frame.MouseOverGame) = Screen.FromWindow(window);
        AddMouseFingers(frame);
        Input.Update(frame);
        ApplyCursor(frame.MouseOverGame);
    }

    bool _fingerDown;
    readonly List<(int Id, Vector2 Where)> _fingers = [];

    /// <summary>
    /// The left button as a finger (Project Settings &gt; Input: Mouse As Touch), from a press over the game until it's let go. Alt adds a second finger
    /// mirrored about the middle of the game (pinch: move towards or away from the middle; twist: circle round it); Alt+Shift puts it beside the first
    /// (two-finger drag).
    /// </summary>
    void AddMouseFingers(InputFrame frame)
    {
        // Real fingers (an SDL window on a touchscreen) come first; SDL also turns them into mouse clicks, so then the mouse isn't a finger too.
        WindowBackend.ReadFingers(_fingers);
        if (_fingers.Count > 0 && ImGui.GetCurrentContext() != 0)
        {
            var window = ImGui.GetIO().DisplaySize;
            foreach (var (id, where) in _fingers)
            {
                var (point, inside) = Screen.FromWindow(where * window);
                if (inside || frame.Touches.Count > 0) frame.Touches.Add(new TouchContact(id, point));
            }
            _fingerDown = false;
            return;
        }
        var held = frame.Value(InputControls.MouseLeft) >= 0.5f;
        _fingerDown = held && !Cursor.Locked && Input.Settings.MouseAsTouch && (_fingerDown || frame.MouseOverGame);
        if (!_fingerDown) return;
        var at = frame.MousePosition;
        frame.Touches.Add(new TouchContact(0, at));
        if (frame.Value(nameof(Geewiz.Key.Alt)) < 0.5f) return;
        var second = frame.Value(nameof(Geewiz.Key.Shift)) >= 0.5f ? at + new Vector2(Screen.Height * 0.08f, 0) : Screen.Size - at;
        frame.Touches.Add(new TouchContact(1, second));
    }

    /// <summary>The mouse in editor-window coordinates (unbounded while the cursor is locked).</summary>
    Vector2 WindowMouse() =>
        DevMouse is { } pretend ? pretend
        : _input?.Mice.FirstOrDefault() is { } mouse ? mouse.Position
        : ImGui.GetCurrentContext() != 0 ? ImGui.GetIO().MousePos : Vector2.Zero;

    /// <summary>Hides or locks the system pointer as the game asks (hidden only while it's over the game).</summary>
    void ApplyCursor(bool overGame)
    {
        var mode = Cursor.Locked ? CursorMode.Disabled : !Cursor.Visible && overGame ? CursorMode.Hidden : CursorMode.Normal;
        if (mode == _cursorMode || _input?.Mice.FirstOrDefault() is not { } mouse) return;
        try { mouse.Cursor.CursorMode = mode; }
        catch (Exception e) when (e is NotSupportedException or InvalidOperationException) { Log.Warning($"The cursor can't be {mode}: {e.Message}"); }
        _cursorMode = mode;
    }

    /// <summary>
    /// Every editor frame: notes which key or gamepad button just went down (in edit mode too), for tools
    /// such as Project Settings' "press a key to bind".
    /// </summary>
    public void Poll()
    {
        var frame = ReadDevices(ignoreKeysWhileTyping: false);
        var pressed = frame.NewlyPressed(_lastPolled);
        if (pressed is not null && pressed.StartsWith("Mouse ", StringComparison.Ordinal)) pressed = null; // clicks are for the UI
        InputDevices.Update(pressed, frame.GamepadConnected, frame.Pads);
        InputDevices.Frame = frame;
        if (Environment.TickCount64 >= _labelsAt)
        {
            _labelsAt = Environment.TickCount64 + 2000;     // (the keyboard's language can change while it runs)
            WindowBackend.ReadKeyLabels(_keyMap, _keyLabels);
        }
        _lastPolled = frame;
    }

    /// <summary>What the keyboard, mouse and first connected gamepad are doing now, as control values.</summary>
    InputFrame ReadDevices(bool ignoreKeysWhileTyping)
    {
        var frame = new InputFrame();
        var hasImGui = ImGui.GetCurrentContext() != 0;
        var typing = ignoreKeysWhileTyping && hasImGui && ImGui.GetIO().WantTextInput;
        if (!typing && _keyboard is not null)
            foreach (var (key, silkKeys) in _keyMap)
                if (silkKeys.Any(_keyboard.IsKeyPressed)) frame.Values[key.ToString()] = 1;

        if (hasImGui)
        {
            var io = ImGui.GetIO();
            frame.MousePosition = io.MousePos;
            if (io.MouseDown[0]) frame.Values[InputControls.MouseLeft] = 1;
            if (io.MouseDown[1]) frame.Values[InputControls.MouseRight] = 1;
            if (io.MouseDown[2]) frame.Values[InputControls.MouseMiddle] = 1;
            if (io.MouseDown[3]) frame.Values[InputControls.MouseBack] = 1;
            if (io.MouseDown[4]) frame.Values[InputControls.MouseForward] = 1;
            if (io.MouseWheel != 0) frame.Values[InputControls.MouseScroll] = io.MouseWheel;
            if (!typing)
            {
                var typed = new System.Text.StringBuilder();
                for (var i = 0; i < io.InputQueueCharacters.Size; i++) typed.Append((char)io.InputQueueCharacters[i]);
                frame.Typed = typed.ToString();
            }
        }
        frame.Command = !typing && _keyboard is not null && (OperatingSystem.IsMacOS()
            ? _keyboard.IsKeyPressed(Silk.NET.Input.Key.SuperLeft) || _keyboard.IsKeyPressed(Silk.NET.Input.Key.SuperRight)
            : frame.Value(nameof(Geewiz.Key.Control)) >= 0.5f);

        if (_controllers is not null) _controllers.Read(frame);
        else foreach (var pad in (_input?.Gamepads ?? []).Where(g => g.IsConnected).OrderBy(g => g.Index))
            frame.AddPad(pad.Index, pad.Name ?? "", controls => ReadPad(pad, controls));
        foreach (var key in DevControls) if (!key.StartsWith("Gamepad ", StringComparison.Ordinal)) frame.Values[key] = 1;
        if (DevControls.Any(c => c.StartsWith("Gamepad ", StringComparison.Ordinal)) || DevStick != Vector2.Zero)
            frame.AddPad(9, "Dev Gamepad", controls =>
            {
                foreach (var control in DevControls) if (control.StartsWith("Gamepad ", StringComparison.Ordinal)) controls.Values[control] = 1;
                if (DevStick != Vector2.Zero)
                {
                    controls.Vectors["Gamepad Left Stick"] = DevStick;
                    controls.Values["Gamepad Left Stick X"] = DevStick.X;
                    controls.Values["Gamepad Left Stick Y"] = DevStick.Y;
                }
            });
        return frame;

    }

    /// <summary>For captures (--exec "pad:Gamepad DPad Down", "padup:…"): controls held on a pretend gamepad in slot 9, or keys ("pad:F").</summary>
    public HashSet<string> DevControls { get; } = [];

    /// <summary>For captures (--exec "padstick:0:1"): where the pretend gamepad's left stick is held (right and up positive).</summary>
    public Vector2 DevStick { get; set; }

    /// <summary>For captures (--exec mouse:x:y): where the pretend pointer is in the window, instead of the real one.</summary>
    public Vector2? DevMouse { get; set; }

    /// <summary>One gamepad's buttons, d-pad, triggers and sticks as control values.</summary>
    static void ReadPad(IGamepad pad, InputFrame controls)
    {
        foreach (var button in pad.Buttons)
            if (button.Pressed && GamepadButtonName(button.Name) is { } name) controls.Values[name] = 1;
        // Sticks: up is positive Y in Geewiz (devices report down as positive).
        if (pad.Thumbsticks.Count > 0) SetStick(controls, "Gamepad Left Stick", pad.Thumbsticks[0].X, -pad.Thumbsticks[0].Y);
        if (pad.Thumbsticks.Count > 1) SetStick(controls, "Gamepad Right Stick", pad.Thumbsticks[1].X, -pad.Thumbsticks[1].Y);
        if (pad.Triggers.Count > 0) controls.Values[InputControls.LeftTrigger] = Math.Clamp(pad.Triggers[0].Position, 0, 1);
        if (pad.Triggers.Count > 1) controls.Values[InputControls.RightTrigger] = Math.Clamp(pad.Triggers[1].Position, 0, 1);

        static void SetStick(InputFrame frame, string name, float x, float y)
        {
            frame.Vectors[name] = new Vector2(x, y);
            frame.Values[name + " X"] = x;
            frame.Values[name + " Y"] = y;
        }
    }

    /// <summary>Sends what scripts asked of <see cref="Gamepad.Rumble"/> to the gamepads' motors, where the backend has any.</summary>
    void ApplyRumble()
    {
        if (_controllers is not null) { _controllers.Shake(); return; }
        foreach (var pad in (_input?.Gamepads ?? []).Where(g => g.IsConnected))
        {
            if (pad.VibrationMotors.Count == 0) continue;
            var (low, high) = Gamepad.Motors(pad.Index);
            pad.VibrationMotors[0].Speed = low;
            if (pad.VibrationMotors.Count > 1) pad.VibrationMotors[1].Speed = high;
        }
    }

    static string? GamepadButtonName(ButtonName button) => button switch
    {
        ButtonName.A => "Gamepad A",
        ButtonName.B => "Gamepad B",
        ButtonName.X => "Gamepad X",
        ButtonName.Y => "Gamepad Y",
        ButtonName.LeftBumper => "Gamepad Left Bumper",
        ButtonName.RightBumper => "Gamepad Right Bumper",
        ButtonName.Back => "Gamepad Back",
        ButtonName.Start => "Gamepad Start",
        ButtonName.LeftStick => "Gamepad Left Stick Press",
        ButtonName.RightStick => "Gamepad Right Stick Press",
        ButtonName.DPadUp => "Gamepad DPad Up",
        ButtonName.DPadDown => "Gamepad DPad Down",
        ButtonName.DPadLeft => "Gamepad DPad Left",
        ButtonName.DPadRight => "Gamepad DPad Right",
        _ => null,
    };

    internal static Dictionary<Geewiz.Key, Silk.NET.Input.Key[]> BuildKeyMap()
    {
        var map = new Dictionary<Geewiz.Key, Silk.NET.Input.Key[]>();
        foreach (var key in Enum.GetValues<Geewiz.Key>())
        {
            map[key] = key switch
            {
                Geewiz.Key.Shift => [Silk.NET.Input.Key.ShiftLeft, Silk.NET.Input.Key.ShiftRight],
                Geewiz.Key.Control => [Silk.NET.Input.Key.ControlLeft, Silk.NET.Input.Key.ControlRight],
                Geewiz.Key.Alt => [Silk.NET.Input.Key.AltLeft, Silk.NET.Input.Key.AltRight],
                Geewiz.Key.Enter => [Silk.NET.Input.Key.Enter, Silk.NET.Input.Key.KeypadEnter],
                Geewiz.Key.LeftShift => [Silk.NET.Input.Key.ShiftLeft], Geewiz.Key.RightShift => [Silk.NET.Input.Key.ShiftRight],
                Geewiz.Key.LeftControl => [Silk.NET.Input.Key.ControlLeft], Geewiz.Key.RightControl => [Silk.NET.Input.Key.ControlRight],
                Geewiz.Key.LeftAlt => [Silk.NET.Input.Key.AltLeft], Geewiz.Key.RightAlt => [Silk.NET.Input.Key.AltRight],
                Geewiz.Key.Quote => [Silk.NET.Input.Key.Apostrophe], Geewiz.Key.Backslash => [Silk.NET.Input.Key.BackSlash], Geewiz.Key.Backquote => [Silk.NET.Input.Key.GraveAccent],
                Geewiz.Key.PauseBreak => [Silk.NET.Input.Key.Pause], Geewiz.Key.ContextMenu => [Silk.NET.Input.Key.Menu],
                >= Geewiz.Key.Numpad0 and <= Geewiz.Key.Numpad9 => [Silk.NET.Input.Key.Keypad0 + (key - Geewiz.Key.Numpad0)],
                Geewiz.Key.NumpadPlus => [Silk.NET.Input.Key.KeypadAdd], Geewiz.Key.NumpadMinus => [Silk.NET.Input.Key.KeypadSubtract], Geewiz.Key.NumpadMultiply => [Silk.NET.Input.Key.KeypadMultiply],
                Geewiz.Key.NumpadDivide => [Silk.NET.Input.Key.KeypadDivide], Geewiz.Key.NumpadPeriod => [Silk.NET.Input.Key.KeypadDecimal], Geewiz.Key.NumpadEnter => [Silk.NET.Input.Key.KeypadEnter],
                _ => Enum.TryParse<Silk.NET.Input.Key>(key.ToString(), out var silk) ? [silk] : [],
            };
        }
        return map;
    }
}
