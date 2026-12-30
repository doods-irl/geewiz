using System.Numerics;
using System.Reflection;
using System.Text.Json;
using Geewiz.Core;

namespace Geewiz;

/// <summary>Hides a field or property from the Inspector (it's still saved).</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public sealed class HideAttribute : Attribute;

/// <summary>
/// Base class of game scripts. You rarely write it: a script file without a class becomes a Script
/// named after the file. These members are available in every script:
/// <list type="bullet">
/// <item>Lifecycle methods, found by name (any of them, none required): <c>Start()</c>, <c>Update()</c>,
/// <c>LateUpdate()</c>, <c>OnDestroy()</c>.</item>
/// <item>Shortcuts for this entity: <c>Position</c>, <c>Rotation</c>, <c>Scale</c>, <c>Move</c>, <c>Turn</c>,
/// <c>Get&lt;T&gt;</c>, <c>Has&lt;T&gt;</c>, <c>Add&lt;T&gt;</c>, <c>Destroy()</c>.</item>
/// <item>The scene: <c>Find("Name")</c>, <c>Spawn("Name")</c>, <c>Destroy(entity)</c>.</item>
/// <item>Everything else via static classes: <c>Time</c>, <c>Input</c>, <c>Maths</c>, <c>Noise</c>, <c>Ease</c>, <c>Color</c>.</item>
/// </list>
/// </summary>
public abstract class Script : Component
{
    protected Transform Transform => Entity!.Transform;

    /// <summary>Position relative to the parent (the world, for top-level entities).</summary>
    protected Vector3 Position { get => Transform.Position; set => Transform.Position = value; }

    /// <summary>Euler angles in degrees.</summary>
    protected Vector3 Rotation { get => Transform.Rotation; set => Transform.Rotation = value; }

    protected Vector3 Scale { get => Transform.Scale; set => Transform.Scale = value; }

    protected Vector3 WorldPosition { get => Transform.WorldPosition(); set => Transform.SetWorldPosition(value); }

    /// <summary>The way this entity faces (its local −Z).</summary>
    protected Vector3 Forward => Transform.Forward();

    protected string Name { get => Entity!.Name; set => Entity!.Name = value; }

    protected static Vector3 Up => Vector3.UnitY;
    protected static Vector3 Down => -Vector3.UnitY;
    protected static Vector3 Right => Vector3.UnitX;
    protected static Vector3 Left => -Vector3.UnitX;
    protected static Vector3 Ahead => -Vector3.UnitZ;
    protected static Vector3 Behind => Vector3.UnitZ;

    /// <summary>Moves by an offset (in the parent's space).</summary>
    protected void Move(float x, float y, float z) => Position += new Vector3(x, y, z);
    protected void Move(Vector3 offset) => Position += offset;

    /// <summary>Rotates by degrees around X, Y and Z.</summary>
    protected void Turn(float x, float y, float z) => Rotation += new Vector3(x, y, z);

    protected T? Get<T>() where T : Component => Entity!.Get<T>();
    protected bool Has<T>() where T : Component => Entity!.Get<T>() is not null;
    protected T Add<T>() where T : Component, new() => Entity!.Get<T>() ?? Entity!.Add<T>();

    /// <summary>The first entity in the scene with this name, or null. In a scene loaded into another (<see cref="ScenePart"/>), its own objects come first.</summary>
    protected Entity? Find(string name) => Entity?.Scene is { } scene ? ScenePart.Named(scene, name, Entity) : null;

    /// <summary>The first active object in the scene with this tag, or null.</summary>
    protected Entity? FindTagged(string tag) => Entity?.Scene?.WithTag(tag).FirstOrDefault();

    /// <summary>Every active object in the scene with this tag.</summary>
    protected List<Entity> FindAllTagged(string tag) => Entity?.Scene?.WithTag(tag).ToList() ?? [];

    /// <summary>Whether this object has the tag.</summary>
    protected bool HasTag(string tag) => Entity!.HasTag(tag);

    /// <summary>Creates an entity in the scene (at the end of this frame's updates it's live like any other).</summary>
    /// <summary>
    /// Adds an object to the scene: a copy of the prefab called <paramref name="name"/> if the project has one
    /// (e.g. Assets/Prefabs/Enemy.prefab for "Enemy"), else an empty object with that name.
    /// </summary>
    protected Entity Spawn(string name, Vector3? position = null, Quaternion? rotation = null)
    {
        var entity = Prefabs.FindByName(name) is { } prefab && Prefabs.Instantiate(prefab) is { } instance ? instance : new Entity { Name = name };
        if (position is { } p) entity.Transform.Position = p;
        if (rotation is { } r) entity.Transform.Rotation = Transform.ToEulerDegrees(r);
        Entity!.Scene!.Attach(entity, parent: null);
        ComponentConverter.ResolveEntityReferences(Entity.Scene);
        ComponentReferences.Fill(entity);
        return entity;
    }

    // ---------------------------------------------------------------- multiplayer (see Network)

    /// <summary>Whether this machine is the server (or host). True when the game isn't networked.</summary>
    protected bool IsServer => Network.ServerFor(this);

    /// <summary>Whether this machine is a client (or host). True when the game isn't networked.</summary>
    protected bool IsClient => Network.ClientFor(this);

    /// <summary>Whether this machine owns this object (its NetworkObject's owner; the server for one nobody owns). True when the game isn't networked.</summary>
    protected bool IsOwner => Network.OwnerFor(this);

    /// <summary>Asks the server to run this script's [ServerRpc] method <paramref name="method"/> (use nameof) with these values; on the server it just runs.</summary>
    protected void CallServer(string method, params object?[] args) => Network.CallServer(this, method, args);

    /// <summary>On the server: runs this script's [ClientRpc] method on every client (and the host).</summary>
    protected void CallClients(string method, params object?[] args) => Network.CallClients(this, method, args, ownerOnly: false);

    /// <summary>On the server: runs this script's [ClientRpc] method only on the machine that owns the object.</summary>
    protected void CallOwner(string method, params object?[] args) => Network.CallClients(this, method, args, ownerOnly: true);

    /// <summary>Starts a routine on its own, outside any slot (nothing stops it but itself, Stop() or its object going away).</summary>
    protected Routine Run(Routine routine)
    {
        routine.State?.Begin();
        return routine;
    }

    /// <summary>Removes this script's entity (and its children) at the end of the frame.</summary>
    protected void Destroy() => ScriptRunner.QueueDestroy(Entity!);

    protected void Destroy(Entity entity) => ScriptRunner.QueueDestroy(entity);

    protected static void Log(object? message) => Core.Log.Info(message?.ToString() ?? "null");
}

/// <summary>Frame timing while the game runs.</summary>
public static class Time
{
    // Per thread: the game loop is single-threaded; this keeps separate runners (e.g. tests) apart.
    [ThreadStatic] static float _delta, _elapsed, _unscaledDelta, _unscaledElapsed, _smoothDelta;
    [ThreadStatic] static long _frame;
    [ThreadStatic] static float? _scale, _feel;

    /// <summary>Seconds since the last frame (scaled by <see cref="Scale"/>). Multiply speeds by this.</summary>
    public static float Delta => _delta;

    /// <summary>Runs something that goes by <see cref="Delta"/> as several shorter frames, so that a long one doesn't carry it past or through things.</summary>
    internal static void InSteps(float longest, float most, Action<float> step)
    {
        var whole = _delta;
        var seconds = MathF.Min(whole, most);
        var steps = Math.Max(1, (int)MathF.Ceiling(seconds / longest - 1e-3f));
        try
        {
            _delta = seconds / steps;
            for (var i = 0; i < steps; i++) step(_delta);
        }
        finally { _delta = whole; }
    }

    /// <summary>Real seconds since the last frame, ignoring <see cref="Scale"/> (for menus during slow motion or pause).</summary>
    public static float UnscaledDelta => _unscaledDelta;

    /// <summary>Seconds since Play.</summary>
    public static float Elapsed => _elapsed;

    /// <summary>Seconds since Play began, unaffected by <see cref="Scale"/> or pausing.</summary>
    public static float UnscaledElapsed => _unscaledElapsed;

    /// <summary>A gently filtered scaled delta time, useful for presentation code and frame-rate displays.</summary>
    public static float SmoothDelta => _smoothDelta;

    /// <summary>The current frame rate estimate, or 0 before the first frame.</summary>
    public static float FrameRate => _unscaledDelta > 0 ? 1 / _unscaledDelta : 0;

    public static long Frame => _frame;

    /// <summary>1 = normal speed, 0.5 = slow motion, 0 = frozen.</summary>
    public static float Scale
    {
        get => _scale ?? 1f;
        set => _scale = MathF.Max(0, value);
    }

    /// <summary>What freezes and slow motion of a <see cref="Feedback"/> multiply the speed by: apart from <see cref="Scale"/>, so neither undoes the other.</summary>
    internal static float Feel { get => _feel ?? 1f; set => _feel = Math.Clamp(value, 0, 1); }

    internal static void Reset()
    {
        _feel = 1;
        _delta = 0;
        _unscaledDelta = 0;
        _unscaledElapsed = 0;
        _smoothDelta = 0;
        _elapsed = 0;
        _frame = 0;
        _scale = 1;
    }

    internal static void Advance(float seconds)
    {
        _unscaledDelta = seconds;
        _delta = seconds * Scale * Feel;
        _elapsed += _delta;
        _unscaledElapsed += seconds;
        _smoothDelta = _smoothDelta == 0 ? _delta : _smoothDelta + (_delta - _smoothDelta) * (1 - MathF.Exp(-seconds * 8));
        _frame++;
    }
}

public enum Key
{
    A, B, C, D, E, F, G, H, I, J, K, L, M, N, O, P, Q, R, S, T, U, V, W, X, Y, Z,
    Number0, Number1, Number2, Number3, Number4, Number5, Number6, Number7, Number8, Number9,
    Space, Enter, Escape, Tab, Backspace, Delete, Up, Down, Left, Right, Shift, Control, Alt,
    F1, F2, F3, F4, F5, F6, F7, F8, F9, F10, F11, F12,
    Home, End, PageUp, PageDown,
    // Shift, Control and Alt are either side's; these are one side's.
    LeftShift, RightShift, LeftControl, RightControl, LeftAlt, RightAlt,
    // Named by where they are and what an American keyboard has there.
    Comma, Period, Slash, Semicolon, Quote, LeftBracket, RightBracket, Backslash, Minus, Equal, Backquote,
    Insert, CapsLock, ScrollLock, PrintScreen, PauseBreak, ContextMenu,
    Numpad0, Numpad1, Numpad2, Numpad3, Numpad4, Numpad5, Numpad6, Numpad7, Numpad8, Numpad9,
    NumpadPlus, NumpadMinus, NumpadMultiply, NumpadDivide, NumpadPeriod, NumpadEnter,
}

/// <summary>
/// The player's input. Ask for actions by name (set up in Project Settings > Input), so the same code works on
/// keyboard, mouse and gamepad: <c>Input.Pressed("Jump")</c>, <c>Input.Vector("Move")</c>. Keys and the mouse
/// can also be read directly.
/// </summary>
public static class Input
{
    /// <summary>The project's actions (from ProjectSettings/Input.json). Set by the editor.</summary>
    public static InputSettings Settings { get; set; } = new();

    // Per thread, like Time: the game loop is single-threaded; separate runners (tests) stay apart.
    [ThreadStatic] static InputFrame? _now, _before;
    [ThreadStatic] static HashSet<string>? _warned;

    static InputFrame Now => _now ??= new InputFrame();
    static InputFrame Before => _before ??= new InputFrame();

    static float StickDeadZone => Math.Clamp(Settings.StickDeadZone, 0, 0.9f);

    // ---------------------------------------------------------------- actions

    // player: -1 is everything (keyboard, mouse and every gamepad); a slot (0, 1…) is only that gamepad, for local multiplayer; KeyboardPlayer is only the keyboard and mouse.

    /// <summary>For <c>player:</c>, somebody on the keyboard and mouse: <c>Input.Vector("Move", Input.KeyboardPlayer)</c>.</summary>
    public const int KeyboardPlayer = -2;

    /// <summary>The action went down this frame (a button press; for axes and vectors, pushed past halfway).</summary>
    public static bool Pressed(string action, int player = -1) => Toggles(action, player) is { } t ? t.On && !t.WasOn : IsDown(action, Of(Now, player)) && !IsDown(action, Of(Before, player));

    /// <summary>The action is held (or switched on, for one that toggles).</summary>
    public static bool Down(string action, int player = -1) => Toggles(action, player) is { } t ? t.On : IsDown(action, Of(Now, player));

    /// <summary>The action was let go this frame.</summary>
    public static bool Released(string action, int player = -1) => Toggles(action, player) is { } t ? !t.On && t.WasOn : !IsDown(action, Of(Now, player)) && IsDown(action, Of(Before, player));

    /// <summary>An axis action's value, −1..1 (a button action gives 0 or 1).</summary>
    public static float Axis(string action, int player = -1) => Toggles(action, player) is { } t ? t.On ? 1 : 0 : Find(action) is { } a ? AxisValue(a, Of(Now, player)) : 0;

    /// <summary>A vector action's direction, at most 1 long (except mouse movement, which is in pixels, and more where the player asked for a faster stick to look with).</summary>
    public static Vector2 Vector(string action, int player = -1) => Find(action) is { } a ? VectorValue(a, Of(Now, player)) : Vector2.Zero;

    /// <summary>Whether the project has an action with this name.</summary>
    public static bool HasAction(string action) => Settings.Find(action) is not null;

    /// <summary>What a player sees of a frame: all of it, or just one gamepad's controls (nothing if it isn't plugged in).</summary>
    static InputFrame Of(InputFrame frame, int player) => player == KeyboardPlayer ? frame.Keyboard : player < 0 ? frame : frame.Pad(player)?.Controls ?? Empty;

    // ---------------------------------------------------------------- taps, holds and groups

    /// <summary>How long the action has been held, in seconds (0 when it isn't).</summary>
    public static float HeldFor(string action, int player = -1) => Timed(action, player) is { Down: true } s ? s.For : 0;

    /// <summary>The action has just been held this long: true once each time ("hold to open").</summary>
    public static bool LongPressed(string action, float seconds = 0.5f, int player = -1) => Timed(action, player) is { Down: true } s && s.For >= seconds && s.WasFor < seconds;

    /// <summary>The action was let go this frame, after no longer than this: a tap, where holding does something else.</summary>
    public static bool Tapped(string action, float within = 0.25f, int player = -1) => Timed(action, player) is { Down: false, WasDown: true } s && s.WasFor <= within;

    /// <summary>The action was pressed for the second time in quick succession (Project Settings has how quick).</summary>
    public static bool DoubleTapped(string action, int player = -1) => Timed(action, player) is { Second: true };

    /// <summary>
    /// The action was pressed no longer ago than this, and the press hasn't been used yet: <c>if (grounded &amp;&amp; Input.PressedWithin("Jump", 0.15f)) Jump();</c> also jumps for somebody
    /// who pressed a moment before landing. Each press counts once.
    /// </summary>
    public static bool PressedWithin(string action, float seconds, int player = -1)
    {
        if (Timed(action, player) is not { Used: false } s || _clock - s.Pressed > seconds) return false;
        return s.Used = true;
    }

    /// <summary>Which player pressed the action this frame (a gamepad's slot, or <see cref="KeyboardPlayer"/>), or null: for "press Start to join".</summary>
    public static int? WhoPressed(string action)
    {
        foreach (var pad in Now.Pads) if (Pressed(action, pad.Slot)) return pad.Slot;
        return Pressed(action, KeyboardPlayer) ? KeyboardPlayer : null;
    }

    [ThreadStatic] static HashSet<string>? _off;

    /// <summary>Switches a group of actions on or off: "Driving" on and "On Foot" off as the player gets in. Actions that are off read as not pressed. All are on when a game starts.</summary>
    public static void EnableGroup(string group, bool on = true)
    {
        _off ??= new(StringComparer.OrdinalIgnoreCase);
        if (on) _off.Remove(group); else if (group.Length > 0) _off.Add(group);
    }

    /// <summary>Switches this group on and every other off (actions with no group stay on).</summary>
    public static void OnlyGroup(string group)
    {
        foreach (var name in Settings.Actions.Select(a => a.Group).Distinct(StringComparer.OrdinalIgnoreCase).ToList()) EnableGroup(name, string.Equals(name, group, StringComparison.OrdinalIgnoreCase));
    }

    public static bool GroupEnabled(string group) => _off?.Contains(group) != true;
    internal static void EnableAllGroups() => _off = null;

    static bool IsOn(InputAction action) => action.Group.Length == 0 || _off is null || !_off.Contains(action.Group);

    // Timed from when each player is first asked about (-1, everything, always is).
    [ThreadStatic] static Dictionary<int, ActionStates>? _timed;
    [ThreadStatic] static double _clock;

    static ActionStates.State? Timed(string action, int player)
    {
        if (Find(action) is not { } found) return null;
        return TimedFor(player).Of(found.Name);
    }

    static ActionStates TimedFor(int player)
    {
        if ((_timed ??= []).TryGetValue(player, out var states)) return states;
        _timed[player] = states = new ActionStates();
        TimeActions(player, states, 0);
        return states;
    }

    static void TimeActions(int player, ActionStates states, float seconds)
    {
        var frame = Of(Now, player);
        foreach (var project in Settings.Actions) states.Step(project.Name, IsDown(Controls.Of(project), frame), _clock, seconds, Settings.DoubleTapSeconds);
    }

    static ActionStates.State? Toggles(string action, int player) => Find(action) is { Toggle: true, Type: InputActionType.Button } found && IsOn(found) ? TimedFor(player).Of(found.Name) : null;

    /// <summary>Controls held in a combination don't also count alone, until they are let go.</summary>
    static void TakeCombinations(InputFrame frame, InputFrame? before)
    {
        HashSet<string>? taken = null;
        foreach (var project in Settings.Actions)
        {
            var action = Controls.Of(project);
            if (!IsOn(action)) continue;
            foreach (var binding in action.Bindings)
                if (binding.Contains('+'))
                    foreach (var part in Parsed(binding))
                        if (part.With.Length > 0 && Held(part.With, frame) && (MathF.Abs(frame.Value(part.Control)) >= 0.5f || frame.Vector(part.Control).Length() >= 0.5f)) (taken ??= []).Add(part.Control);
        }
        if (before?.Taken is { } still)
            foreach (var control in still)
                if (MathF.Abs(frame.Value(control)) >= 0.5f || frame.Vector(control).Length() >= 0.5f) (taken ??= []).Add(control);
        frame.Taken = taken;
    }

    static bool Held(string[] controls, InputFrame frame)
    {
        foreach (var control in controls) if (MathF.Abs(frame.Value(control)) < 0.5f) return false;
        return true;
    }

    /// <summary>One control of a binding and those held with it: F with [Shift] of "Shift+F".</summary>
    readonly record struct Part(string Control, string[] With);

    [ThreadStatic] static Dictionary<string, Part[]>? _parsed;

    static Part[] Parsed(string binding)
    {
        if ((_parsed ??= new(StringComparer.Ordinal)).TryGetValue(binding, out var parts)) return parts;
        if (_parsed.Count > 500) _parsed.Clear();
        return _parsed[binding] = [.. binding.Split('|').Select(p => p.Split('+')).Select(c => new Part(c[^1], c[..^1]))];
    }

    static float Value(Part part, InputFrame frame) =>
        part.With.Length > 0 ? Held(part.With, frame) ? frame.Value(part.Control) : 0 : frame.Taken?.Contains(part.Control) == true ? 0 : frame.Value(part.Control);

    static readonly InputFrame Empty = new();

    static InputAction? Find(string action)
    {
        if (Settings.Find(action) is { } found) return Controls.Of(found);
        if ((_warned ??= []).Add(action))
            Core.Log.Warning($"There's no input action called \"{action}\". The project has: {string.Join(", ", Settings.Actions.Select(a => a.Name))}. Add it in Edit > Project Settings > Input.");
        return null;
    }

    static bool IsDown(string action, InputFrame frame) => Find(action) is { } a && IsDown(a, frame);

    static bool IsDown(InputAction action, InputFrame frame) => IsOn(action) && action.Type switch
    {
        InputActionType.Vector => VectorValue(action, frame).Length() >= 0.5f,
        _ => MathF.Abs(AxisValue(action, frame)) >= 0.5f,
    };

    static float AxisValue(InputAction action, InputFrame frame)
    {
        var best = 0f;
        if (!IsOn(action)) return 0;
        foreach (var binding in action.Bindings)
        {
            var value = BindingValue(binding, frame);
            var v = action.Type == InputActionType.Vector ? value.Length() : value.X;
            if (MathF.Abs(v) > MathF.Abs(best)) best = v;
        }
        return Math.Clamp(best, -1, 1);
    }

    static Vector2 VectorValue(InputAction action, InputFrame frame)
    {
        var best = Vector2.Zero;
        if (!IsOn(action)) return best;
        var looks = action.Bindings.Contains(InputControls.MouseDelta);
        foreach (var binding in action.Bindings)
        {
            var value = BindingValue(binding, frame);
            if (looks && value != Vector2.Zero)
            {
                value *= binding.StartsWith("Gamepad ", StringComparison.Ordinal) ? Controls.StickSensitivity : binding == InputControls.MouseDelta ? Controls.MouseSensitivity : 1;
                if (Controls.InvertLook) value.Y = -value.Y;
            }
            if (value.LengthSquared() > best.LengthSquared()) best = value;
        }
        return best;
    }

    /// <summary>What an action's controls are doing in a frame, in words, for the editor.</summary>
    public static string Describe(InputAction action, InputFrame frame)
    {
        if (action.Type == InputActionType.Vector) { var v = VectorValue(action, frame); return $"{v.X:0.00}, {v.Y:0.00}"; }
        var value = AxisValue(action, frame);
        return action.Type == InputActionType.Axis ? $"{value:0.00}" : MathF.Abs(value) >= 0.5f ? "pressed" : "not pressed";
    }

    /// <summary>A binding's value: X only for 1D things; composites ("S|W", "W|S|A|D") from their keys.</summary>
    static Vector2 BindingValue(string binding, InputFrame frame)
    {
        var parts = Parsed(binding);
        if (parts.Length == 2) return new Vector2(Value(parts[1], frame) - Value(parts[0], frame), 0);
        if (parts.Length == 4)
        {
            var v = new Vector2(Value(parts[3], frame) - Value(parts[2], frame), Value(parts[0], frame) - Value(parts[1], frame));
            return v.LengthSquared() > 1 ? Vector2.Normalize(v) : v;
        }
        var only = parts[0];
        if (InputControls.KindOf(only.Control) != InputControlKind.Stick) return new Vector2(Value(only, frame), 0);
        if (only.With.Length > 0 ? !Held(only.With, frame) : frame.Taken?.Contains(only.Control) == true) return Vector2.Zero;
        var stick = frame.Vector(only.Control);
        if (only.Control == InputControls.MouseDelta) return stick;
        var length = stick.Length();
        var deadZone = StickDeadZone;
        if (length < deadZone || length == 0) return Vector2.Zero;
        var pushed = MathF.Min(1, (length - deadZone) / (Math.Clamp(Settings.StickEdge, deadZone + 0.05f, 1) - deadZone)); // past the dead zone, from 0
        var curve = Math.Clamp(Settings.StickCurve, 0.25f, 4);
        return stick / length * (curve == 1 ? pushed : MathF.Pow(pushed, curve));
    }

    // ---------------------------------------------------------------- devices and prompts

    /// <summary>Which device the player touched last. Show button prompts for it.</summary>
    public static InputDevice LastDevice => _lastDevice;
    [ThreadStatic] static InputDevice _lastDevice;

    /// <summary>
    /// What to tell the player to press for an action on the device they're using: "Space" or "E" on the keyboard,
    /// "A" / "Cross" / "B" on a gamepad (by the kind of gamepad), "W / S / A / D" for a keyboard vector. Empty if the
    /// action has nothing bound on that device.
    /// </summary>
    public static string Prompt(string action) => Prompt(action, _lastDevice);

    /// <summary>Like <see cref="Prompt(string)"/> for a given device; <paramref name="player"/> picks whose gamepad's labels (-1: the first).</summary>
    public static string Prompt(string action, InputDevice device, int player = -1)
    {
        if (Settings.Find(action) is not { } project) return "";
        foreach (var binding in Controls.Of(project).Bindings)
        {
            if (binding.StartsWith("Gamepad ", StringComparison.Ordinal) != (device == InputDevice.Gamepad)) continue;
            if (binding.Split('|').All(p => p is "" or Controls.None or Controls.GamepadNone)) continue;
            return Label(binding, player);
        }
        return "";
    }

    /// <summary>
    /// A control or a whole binding as the player knows it: what the key prints on their keyboard, "Left Mouse", "Cross" or "A" by the kind of gamepad, "Shift + F", "W / S / A / D".
    /// </summary>
    public static string Label(string binding, int player = -1)
    {
        if (binding.Length == 0) return "";
        var pad = player >= 0 ? Now.Pad(player) : Now.Pads.FirstOrDefault() ?? InputDevices.Gamepads.FirstOrDefault();
        var kind = pad?.Kind ?? GamepadKind.Generic;
        return string.Join(" / ", binding.Split('|').Select(part => string.Join(" + ", part.Split('+').Select(One))));

        string One(string control)
        {
            if (control is "" or Controls.None or Controls.GamepadNone) return "—";
            if (control.StartsWith("Gamepad ", StringComparison.Ordinal)) return Gamepad.Label(control, kind);
            if (Enum.TryParse<Key>(control, out var key)) return InputDevices.KeyLabel?.Invoke(key) is { Length: > 0 } printed ? printed : KeyName(key);
            return control switch
            {
                InputControls.MouseLeft => "Left Mouse", InputControls.MouseRight => "Right Mouse", InputControls.MouseMiddle => "Middle Mouse", InputControls.MouseDelta => "Mouse",
                InputControls.MouseScroll => "Scroll", InputControls.ScrollUp => "Scroll Up", InputControls.ScrollDown => "Scroll Down", _ => control,
            };
        }
    }

    internal static string PlainKeyName(Key key) => KeyName(key);

    static string KeyName(Key key) => key switch
    {
        >= Key.Number0 and <= Key.Number9 => ((int)(key - Key.Number0)).ToString(),
        >= Key.Numpad0 and <= Key.Numpad9 => $"Num {(int)(key - Key.Numpad0)}",
        Key.Comma => ",", Key.Period => ".", Key.Slash => "/", Key.Semicolon => ";", Key.Quote => "'", Key.LeftBracket => "[", Key.RightBracket => "]", Key.Backslash => "\\", Key.Minus => "-",
        Key.Equal => "=", Key.Backquote => "`", Key.NumpadPlus => "Num +", Key.NumpadMinus => "Num -", Key.NumpadMultiply => "Num *", Key.NumpadDivide => "Num /", Key.NumpadPeriod => "Num .",
        Key.NumpadEnter => "Num Enter", Key.PageUp => "Page Up", Key.PageDown => "Page Down", Key.CapsLock => "Caps Lock", Key.ScrollLock => "Scroll Lock", Key.PrintScreen => "Print Screen",
        Key.PauseBreak => "Pause", Key.ContextMenu => "Menu Key", Key.LeftShift => "Left Shift", Key.RightShift => "Right Shift", Key.LeftControl => "Left Control", Key.RightControl => "Right Control",
        Key.LeftAlt => "Left Alt", Key.RightAlt => "Right Alt", _ => key.ToString(),
    };

    /// <summary>
    /// Puts the player's own keys into a text: "Press &lt;key=Interact&gt; to open" becomes "Press E to open", or "Press Square to open" on that gamepad. <see cref="UIText"/> and
    /// <see cref="UIButton"/> do it by themselves.
    /// </summary>
    public static string Fill(string text)
    {
        for (var at = 0; (at = text.IndexOf("<key=", at, StringComparison.OrdinalIgnoreCase)) >= 0;)
        {
            var end = text.IndexOf('>', at);
            if (end < 0) break;
            var action = text[(at + 5)..end].Trim();
            if (!HasAction(action)) { at = end; continue; }      // left as it is written, so the mistake shows
            var prompt = Prompt(action) is { Length: > 0 } own ? own : Prompt(action, _lastDevice == InputDevice.Gamepad ? InputDevice.KeyboardMouse : InputDevice.Gamepad);
            if (prompt.Length == 0) prompt = "—";
            text = string.Concat(text.AsSpan(0, at), prompt, text.AsSpan(end + 1));
            at += prompt.Length;
        }
        return text;
    }

    /// <summary>A stick or mouse movement's raw position by name ("Gamepad Left Stick"), up and right positive, with no dead zone.</summary>
    public static Vector2 RawVector(string control) => Now.Vector(control);

    /// <summary>A control (any name, see Project Settings > Input) went down this frame.</summary>
    public static bool RawPressed(string control) => Now.Value(control) >= 0.5f && Before.Value(control) < 0.5f;

    // ---------------------------------------------------------------- keys and mouse

    // Controls by their own names ("Gamepad Left Stick"), whatever the project's actions are.
    internal static bool IsHeld(string control) => Now.Value(control) >= 0.5f;
    internal static bool WentDown(string control) => IsHeld(control) && Before.Value(control) < 0.5f;
    internal static float Amount(string control) => Now.Value(control);
    internal static Vector2 Stick(string control) => Now.Vector(control) is var at && at.Length() > 0.15f ? at : Vector2.Zero;

    /// <summary>The key is held down.</summary>
    public static bool Down(Key key) => Now.Value(key.ToString()) >= 0.5f;

    /// <summary>The key went down this frame.</summary>
    public static bool Pressed(Key key) => Down(key) && Before.Value(key.ToString()) < 0.5f;

    /// <summary>Any key, mouse button or gamepad button went down this frame ("press any key").</summary>
    public static bool AnyKeyPressed => Now.NewlyPressed(Before) is not null;

    /// <summary>The key came up this frame.</summary>
    public static bool Released(Key key) => !Down(key) && Before.Value(key.ToString()) >= 0.5f;

    /// <summary>−1..1 left/right: the "Move" action's X if the project has one (keys, arrows, gamepad stick), else A/D and the arrow keys.</summary>
    public static float Horizontal => HasAction("Move") ? Vector("Move").X : (Down(Key.D) || Down(Key.Right) ? 1 : 0) - (Down(Key.A) || Down(Key.Left) ? 1 : 0);

    /// <summary>−1..1 down/up: the "Move" action's Y if the project has one, else S/W and the arrow keys.</summary>
    public static float Vertical => HasAction("Move") ? Vector("Move").Y : (Down(Key.W) || Down(Key.Up) ? 1 : 0) - (Down(Key.S) || Down(Key.Down) ? 1 : 0);

    /// <summary>The mouse position in game pixels from the screen's top-left (see <see cref="Screen"/>).</summary>
    public static Vector2 MousePosition => Now.MousePosition;

    /// <summary>How far the mouse moved this frame, in game pixels (right and up are positive, like a stick; works while the cursor is locked).</summary>
    public static Vector2 MouseDelta => Now.Vector(InputControls.MouseDelta);

    /// <summary>The scroll wheel this frame (positive is away from you).</summary>
    public static float Scroll => Now.Value(InputControls.MouseScroll);

    /// <summary>The mouse button is held: 0 = left, 1 = right, 2 = middle, 3 and 4 = the ones at the side (back and forward).</summary>
    public static bool MouseDown(int button) => MouseValue(Now, button);

    /// <summary>The mouse button went down this frame.</summary>
    public static bool MousePressed(int button) => MouseValue(Now, button) && !MouseValue(Before, button);

    /// <summary>The mouse button came up this frame.</summary>
    public static bool MouseReleased(int button) => !MouseValue(Now, button) && MouseValue(Before, button);

    static bool MouseValue(InputFrame frame, int button) => button switch
    {
        0 => frame.Value(InputControls.MouseLeft) >= 0.5f,
        1 => frame.Value(InputControls.MouseRight) >= 0.5f,
        2 => frame.Value(InputControls.MouseMiddle) >= 0.5f,
        3 => frame.Value(InputControls.MouseBack) >= 0.5f,
        4 => frame.Value(InputControls.MouseForward) >= 0.5f,
        _ => false,
    };

    /// <summary>The mouse is over the game (not elsewhere in the editor). Always true while the cursor is locked.</summary>
    public static bool MouseOverGame => Now.MouseOverGame;

    // ---------------------------------------------------------------- touch (see also Gestures)

    [ThreadStatic] static TouchTracker? _touches;
    static TouchTracker TouchState => _touches ??= new TouchTracker();

    /// <summary>The fingers on the screen, and any that lifted this frame (phase Ended), oldest first. The mouse counts as one unless turned off in Project Settings &gt; Input.</summary>
    public static IReadOnlyList<Touch> Touches => TouchState.Touches;

    /// <summary>How many fingers are on the screen (not counting ones that just lifted).</summary>
    public static int TouchCount => TouchState.Touches.Count(t => t.IsDown);

    /// <summary>The <paramref name="index"/>th finger on the screen (oldest first), as <see cref="Touches"/> without the lifted ones.</summary>
    public static Touch GetTouch(int index) => TouchState.Touches.Where(t => t.IsDown).ElementAt(index);

    /// <summary>The mouse is over a UI button, slider or toggle: a click there is for the UI, not the game.</summary>
    public static bool PointerOverUI => UISystem.PointerOverUI;

    /// <summary>A gamepad is plugged in.</summary>
    public static bool GamepadConnected => Now.GamepadConnected;

    /// <summary>The gamepad slots that appeared / went away since the last frame.</summary>
    internal static IReadOnlyList<int> ConnectedThisFrame => [.. Now.Pads.Select(p => p.Slot).Where(s => Before.Pad(s) is null)];
    internal static IReadOnlyList<int> DisconnectedThisFrame => [.. Before.Pads.Select(p => p.Slot).Where(s => Now.Pad(s) is null)];

    internal static InputFrame CurrentFrame => Now;

    /// <summary>Any control's raw value by name ("Gamepad Left Trigger": 0..1, keys and buttons: 0 or 1).</summary>
    public static float Raw(string control) => Now.Value(control);

    // ---------------------------------------------------------------- typing

    /// <summary>What was typed this frame, as the keyboard's language makes it (é, ß, @). Empty while a <see cref="UITextBox"/> is being typed in: it's the box's then.</summary>
    public static string Typed => _typing ? "" : Now.Typed;

    /// <summary>A <see cref="UITextBox"/> is being typed in: keys and actions bound to keys read as not pressed, so "w" doesn't walk.</summary>
    public static bool IsTyping => _typing;

    static readonly HashSet<string> KeyNames = [.. Enum.GetNames<Key>()];
    [ThreadStatic] static bool _typing;
    [ThreadStatic] static HashSet<string>? _keys, _keysBefore, _swallowed;

    internal static string TypedRaw => Now.Typed;
    internal static bool TypingCommand => Now.Command;
    internal static bool TypingDown(Key key) => _keys?.Contains(key.ToString()) == true;
    internal static bool TypingPressed(Key key) => TypingDown(key) && _keysBefore?.Contains(key.ToString()) != true;

    internal static void BeginTyping() => _typing = true;

    /// <summary>The keys still held (Enter, say) aren't the game's until they've been let go.</summary>
    internal static void EndTyping()
    {
        _typing = false;
        _swallowed = [.. _keys ?? []];
    }

    internal static void ResetTyping() => (_typing, _swallowed) = (false, null);

    static void SetKeysAside(InputFrame frame)
    {
        _keysBefore = _keys;
        _keys = [.. frame.Values.Where(v => v.Value >= 0.5f && KeyNames.Contains(v.Key)).Select(v => v.Key)];
        if (_typing) foreach (var key in _keys) frame.Values.Remove(key);
        if (_swallowed is not { Count: > 0 } held) return;
        held.IntersectWith(_keys);
        foreach (var key in held) frame.Values.Remove(key);
    }

    // ---------------------------------------------------------------- engine side

    /// <summary>Called by the engine once per frame with what the devices are doing now.</summary>
    internal static void Update(InputFrame frame)
    {
        if (frame.Value(InputControls.MouseScroll) is var wheel and not 0) frame.Values[wheel > 0 ? InputControls.ScrollUp : InputControls.ScrollDown] = 1;
        NoteDevice(frame, Now);
        var seconds = Time.UnscaledDelta > 0 ? Time.UnscaledDelta : 1 / 60f;
        _clock += seconds;
        Controls.Hear(frame, seconds);
        SetKeysAside(frame);
        TakeCombinations(frame, Now);
        foreach (var pad in frame.Pads) TakeCombinations(pad.Controls, Now.Pad(pad.Slot)?.Controls);
        _before = Now;
        _now = frame;
        if ((_timed ??= []).Count == 0) _timed[-1] = new ActionStates();
        foreach (var (player, states) in _timed) TimeActions(player, states, seconds);
        TouchState.Update(frame.Touches, Time.UnscaledElapsed);
        Gestures.Update(TouchState.Touches, Time.UnscaledElapsed, Screen.Height / 1080f);
    }

    /// <summary>Remembers whether the player is on the keyboard and mouse or a gamepad, from what just went down or moved.</summary>
    static void NoteDevice(InputFrame now, InputFrame before)
    {
        var pad = false;
        var keys = false;
        foreach (var (control, value) in now.Values)
        {
            if (control == InputControls.MouseScroll || MathF.Abs(value) < 0.5f || MathF.Abs(before.Value(control)) >= 0.5f) continue;
            if (control.StartsWith("Gamepad ", StringComparison.Ordinal)) pad = true; else keys = true;
        }
        if (now.Vectors.Any(v => v.Key.StartsWith("Gamepad ", StringComparison.Ordinal) && v.Value.Length() >= 0.5f && before.Vector(v.Key).Length() < 0.5f)) pad = true;
        if (now.Vector(InputControls.MouseDelta).Length() >= 3) keys = true;
        if (pad && !keys) _lastDevice = InputDevice.Gamepad;
        else if (keys && !pad) _lastDevice = InputDevice.KeyboardMouse;
    }

    /// <summary>The old way of feeding input (keys and mouse buttons only), kept for tests and tools.</summary>
    internal static void Update(IEnumerable<Key> down, Vector2 mouse, bool left, bool right, bool middle)
    {
        var frame = new InputFrame { MousePosition = mouse };
        foreach (var key in down) frame.Values[key.ToString()] = 1;
        if (left) frame.Values[InputControls.MouseLeft] = 1;
        if (right) frame.Values[InputControls.MouseRight] = 1;
        if (middle) frame.Values[InputControls.MouseMiddle] = 1;
        frame.Vectors[InputControls.MouseDelta] = mouse - Now.MousePosition;
        Update(frame);
    }

    internal static void Reset()
    {
        _now = new InputFrame();
        _before = new InputFrame();
        _warned = null;
        _lastDevice = InputDevice.KeyboardMouse;
        _touches = null;
        _timed = null;
        Controls.Cancel();
        Gestures.Reset();
        Gamepad.Reset();
    }
}

/// <summary>A script component whose code isn't available (not compiled yet, or has errors). Its saved values are kept.</summary>
public sealed class MissingScript : Component
{
    public MissingScript(string scriptName, JsonElement fields)
    {
        ScriptName = scriptName;
        Fields = fields;
    }

    public string ScriptName { get; }
    public JsonElement Fields { get; }
}

/// <summary>The script classes of the current game build, by name. Replaced whenever scripts recompile.</summary>
public static class ScriptTypes
{
    /// <summary>The scripts every project has (Spin, Bob, Follow...).</summary>
    public static IReadOnlyList<Type> BuiltIn { get; } =
        [typeof(Spin), typeof(Bob), typeof(Follow), typeof(LookAt), typeof(MoveWithKeys), typeof(PaceAlong), typeof(Shover), typeof(Lifetime), typeof(DialogueBox), typeof(VisualScript)];

    static Dictionary<string, Type> _types = BuiltIn.ToDictionary(t => t.Name, StringComparer.Ordinal);

    /// <summary>The project's compiled scripts plus the built-in ones (a project script of the same name wins).</summary>
    public static IReadOnlyCollection<Type> All => _types.Values;

    public static Type? Find(string name)
    {
        for (var hops = 0; hops < 8; hops++)
        {
            if (_types.TryGetValue(name, out var type)) return type;
            if (!Renames.TryGetValue(name, out var renamed)) return null;
            name = renamed; // a script renamed this session: its components follow the new name
        }
        return null;
    }

    static readonly Dictionary<string, string> Renames = new(StringComparer.Ordinal);

    /// <summary>Records that a script file was renamed, so components saved under the old name find the new one.</summary>
    public static void Renamed(string from, string to)
    {
        if (from == to) return;
        Renames.Remove(to);
        Renames[from] = to;
    }

    public static bool IsBuiltIn(Type type) => type.Assembly == typeof(Script).Assembly;

    /// <summary>A script's one-line description ([Description] on the class), if it has one.</summary>
    public static string? Description(Type type) =>
        (Attribute.GetCustomAttribute(type, typeof(System.ComponentModel.DescriptionAttribute)) as System.ComponentModel.DescriptionAttribute)?.Description;

    // ---------------------------------------------------------------- the project's own data classes

    static Type[] _userTypes = [];
    internal static IReadOnlyList<Type> UserTypes => _userTypes;
    static HashSet<Assembly> _userAssemblies = [];
    static readonly HashSet<Type> Registered = [];

    /// <summary>Earlier builds of the scripts (held weakly): when scripts recompile, the values to carry over are still of the old build's classes.</summary>
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Assembly, object> EarlierBuilds = new();

    /// <summary>
    /// Makes classes count as the project's own data classes (as everything in the compiled game scripts does): they can be held in script fields
    /// and lists, saved with a type name, and offered in a list's "add" menu. For extensions and tests; a class marked <c>[Serializable]</c> counts too.
    /// </summary>
    public static void RegisterUserTypes(params Type[] types)
    {
        lock (Registered) foreach (var type in types) Registered.Add(type);
    }

    /// <summary>
    /// A class (or abstract class or interface) from the project's scripts that fields and lists can hold: not a script, component, data asset or
    /// object in the scene. Lists of these, even of an abstract class, are saved with each item's class and edited with an add menu of the classes that fit.
    /// </summary>
    public static bool IsUserType(Type type)
    {
        if (!(type.IsClass || type.IsInterface) || type == typeof(string) || type.IsArray || type.IsGenericTypeDefinition) return false;
        if (typeof(Delegate).IsAssignableFrom(type) || typeof(Component).IsAssignableFrom(type) || typeof(DataAsset).IsAssignableFrom(type) || type == typeof(Entity)) return false;
        if (type.IsGenericType || ComponentReferences.IsReference(type)) return false; // (an interface that scripts implement holds the script)
        if (_userAssemblies.Contains(type.Assembly) || EarlierBuilds.TryGetValue(type.Assembly, out _) || type.IsDefined(typeof(SerializableAttribute), false)) return true;
        lock (Registered) return Registered.Any(r => r.IsAssignableFrom(type));
    }

    /// <summary>The classes that can stand in for <paramref name="declared"/> (itself if it isn't abstract, and everything of the project's that extends or implements it), by name.</summary>
    public static IReadOnlyList<Type> DerivedTypes(Type declared)
    {
        IEnumerable<Type> candidates = _userTypes.Append(declared);      // (the engine's own classes are in no list)
        lock (Registered) candidates = candidates.Concat(Registered).ToList();
        return [.. candidates.Distinct().Where(t => t.IsClass && !t.IsAbstract && !t.IsGenericType && declared.IsAssignableFrom(t) && IsUserType(t)).OrderBy(t => t.Name, StringComparer.Ordinal)];
    }

    /// <summary>Whether a field of this type can hold more than one class (it is abstract or an interface, or the project has classes that extend it).</summary>
    public static bool IsPolymorphic(Type declared) =>
        IsUserType(declared) && (declared.IsAbstract || declared.IsInterface || DerivedTypes(declared).Any(t => t != declared));

    /// <summary>The class called <paramref name="name"/> that can stand in for <paramref name="declared"/>, or null.</summary>
    public static Type? FindDerived(string name, Type declared)
    {
        var matches = DerivedTypes(declared).Where(t => t.Name == name || t.FullName == name).ToList();
        return matches.Count > 0 ? matches[0] : null;
    }

    /// <summary>A copy of a value of the project's classes (a list item, say) with its own copies of everything inside it; scene objects are shared.</summary>
    public static object? DeepCopy(object? value) => ValueJson.DeepCopy(value);

    /// <summary>A new, empty value of one of the project's classes (its fields at their defaults), or null if it can't be made (it needs constructor arguments).</summary>
    public static object? CreateUser(Type type)
    {
        try { return Activator.CreateInstance(type, nonPublic: true); }
        catch (Exception e) when (e is MissingMethodException or TargetInvocationException or MemberAccessException)
        {
            Core.Log.Warning($"{type.Name} can't be made here: it needs a constructor with no parameters.");
            return null;
        }
    }

    /// <summary>What the Inspector calls a data class: its [InspectorName], else its name made readable.</summary>
    public static string DisplayName(Type type) =>
        (Attribute.GetCustomAttribute(type, typeof(InspectorNameAttribute)) as InspectorNameAttribute)?.Name ?? Pretty(type.Name);

    /// <summary>"SpawnObject" → "Spawn Object".</summary>
    static string Pretty(string name)
    {
        var text = new System.Text.StringBuilder();
        for (var i = 0; i < name.Length; i++)
        {
            var c = name[i];
            if (i > 0 && char.IsUpper(c) && (char.IsLower(name[i - 1]) || char.IsDigit(name[i - 1]) || (char.IsUpper(name[i - 1]) && i + 1 < name.Length && char.IsLower(name[i + 1])))) text.Append(' ');
            text.Append(c);
        }
        return text.ToString();
    }

    internal static void Set(IEnumerable<Type> types)
    {
        var typeList = types.ToArray();
        Prefabs.EmptyStocks();      // (copies made ahead are of the old build's scripts)
        foreach (var assembly in _userAssemblies) if (assembly.IsCollectible) EarlierBuilds.AddOrUpdate(assembly, assembly.FullName ?? "");
        _userTypes = typeList;
        _userAssemblies = [.. typeList.Select(t => t.Assembly).Where(a => a != typeof(Script).Assembly)]; // the engine itself is never the project
        var all = BuiltIn.ToDictionary(t => t.Name, StringComparer.Ordinal);
        var data = new Dictionary<string, Type>(StringComparer.Ordinal) { [nameof(TimelineAsset)] = typeof(TimelineAsset), [nameof(Quest)] = typeof(Quest), [nameof(GameItem)] = typeof(GameItem), [nameof(Recipe)] = typeof(Recipe), [nameof(SpriteSheet)] = typeof(SpriteSheet), [nameof(CardInfo)] = typeof(CardInfo), [nameof(CardStatus)] = typeof(CardStatus), [nameof(RunMap)] = typeof(RunMap), [nameof(CardDeck)] = typeof(CardDeck), [nameof(CardDesign)] = typeof(CardDesign) };
        foreach (var type in types)
        {
            if (type.IsAbstract) continue;
            if (type.IsSubclassOf(typeof(Script))) all[type.Name] = type;
            else if (type.IsSubclassOf(typeof(DataAsset))) data[type.Name] = type;
        }
        _types = all;
        _dataTypes = data;
        RuntimeConsole.RegisterAttributed(types);
        BlockTypes.Refresh(); // the blocks made from the old classes
        DataAssets.Clear(); // the loaded ones were made from the old classes
    }

    static Dictionary<string, Type> _dataTypes = new(StringComparer.Ordinal) { [nameof(TimelineAsset)] = typeof(TimelineAsset), [nameof(Quest)] = typeof(Quest), [nameof(GameItem)] = typeof(GameItem), [nameof(Recipe)] = typeof(Recipe), [nameof(SpriteSheet)] = typeof(SpriteSheet), [nameof(CardInfo)] = typeof(CardInfo), [nameof(CardStatus)] = typeof(CardStatus), [nameof(RunMap)] = typeof(RunMap), [nameof(CardDeck)] = typeof(CardDeck), [nameof(CardDesign)] = typeof(CardDesign) };

    /// <summary>The project's data asset classes (everything that extends <see cref="DataAsset"/>), by name.</summary>
    public static IReadOnlyCollection<Type> DataTypes => _dataTypes.Values;

    public static Type? FindData(string name) => _dataTypes.GetValueOrDefault(name);

    /// <summary>
    /// A script's saved and inspectable fields: its instance fields (any visibility, declared in the script
    /// and any base classes below Script), in declaration order.
    /// </summary>
    public static IReadOnlyList<FieldInfo> Fields(Type scriptType)
    {
        var chain = new List<Type>();
        for (var t = scriptType; t is not null && t != typeof(Script) && t != typeof(DataAsset) && t != typeof(object); t = t.BaseType) chain.Insert(0, t);
        return [.. chain.SelectMany(t => t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
            .Where(f => !f.IsDefined(typeof(System.Runtime.CompilerServices.CompilerGeneratedAttribute)) && !f.IsDefined(typeof(NonSerializedAttribute)) && !f.IsInitOnly)
            .OrderBy(f => f.MetadataToken))];
    }
}

/// <summary>
/// Runs a scene's scripts: Start once (before a script's first Update), then Update and LateUpdate every frame,
/// and OnDestroy when its entity is destroyed. Exceptions are logged (once per script method) and the game goes on.
/// </summary>
public sealed class ScriptRunner : IDisposable
{
    sealed record Methods(MethodInfo? Start, MethodInfo? Update, MethodInfo? LateUpdate, MethodInfo? OnDestroy, MethodInfo? FixedUpdate);

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Type, Methods> Cache = new();
    [ThreadStatic] static List<Entity>? _destroyQueue;

    readonly Scene _scene;
    readonly HashSet<Script> _started = [];
    readonly HashSet<string> _reported = [];

    readonly PhysicsWorld _physics;
    readonly RoutineScheduler _routines = new();
    readonly MouseEvents _mouse = new();
    readonly TweenRunner _tweens = new();
    readonly FeedbackSystem _feedback;
    readonly AudioSystem _audio;
    readonly bool _ownsAudio;

    /// <summary>This game's sound.</summary>
    public AudioSystem Audio => _audio;

    /// <summary>The scene the game on this thread is running (for <see cref="Camera.Main"/>).</summary>
    [ThreadStatic] internal static Scene? ActiveScene;

    /// <summary>The script whose method is running right now (routines started there belong to it).</summary>
    [ThreadStatic] internal static Script? CurrentScript;

    /// <param name="audio">Sound shared with other runners (a game that changes scene keeps its music playing); null: this runner has its own.</param>
    public ScriptRunner(Scene scene, PhysicsSettings? physics = null, AudioSystem? audio = null)
    {
        _scene = scene;
        (_audio, _ownsAudio) = audio is null ? (new AudioSystem(Geewiz.Audio.Backend), true) : (audio, false);
        AudioSystem.Active = _audio;
        Time.Reset();
        Input.Reset();
        _destroyQueue = [];
        _physics = new PhysicsWorld(scene, physics);
        FeedbackSystem.Active = _feedback = new FeedbackSystem(scene);
        Physics.World = _physics;
        ActiveScene = scene;
        Debug.Clear(); // what editor scripts drew isn't part of the game, and its clock is different
        NavMesh.Active = NavMeshSurface.BakeFor(scene);
        RoutineScheduler.Active = _routines;
        UISystem.Reset();
        Cursor.Reset();
        ActiveScene = scene;
        TweenRunner.Active = _tweens;
        ComponentReferences.Fill(scene);
        Network.AutoStart(scene);   // a NetworkManager set to host, serve or join
    }

    public PhysicsWorld PhysicsWorld => _physics;

    public void Dispose()
    {
        NetworkPeer.For(_scene)?.Dispose();   // stopping play leaves the network game
        if (ReferenceEquals(Physics.World, _physics)) Physics.World = null;
        if (ActiveScene == _scene) { NavMesh.Active = null; Debug.Clear(); }
        _physics.Dispose();
        _routines.Clear();
        if (RoutineScheduler.Active == _routines) RoutineScheduler.Active = null;
        if (ActiveScene == _scene) ActiveScene = null;
        _feedback.Clear();
        if (FeedbackSystem.Active == _feedback) FeedbackSystem.Active = null;
        _tweens.Clear();
        if (TweenRunner.Active == _tweens) TweenRunner.Active = null;
        if (_ownsAudio) _audio.Dispose();
        else if (ReferenceEquals(AudioSystem.Active, _audio)) AudioSystem.Active = null;
        Cursor.Reset();
    }

    public Scene Scene => _scene;

    /// <summary>Scripts recompiled mid-game: replacements of started scripts count as started (no second Start).</summary>
    public void Rebound(IEnumerable<(Component Old, Component New)> replaced)
    {
        foreach (var (old, fresh) in replaced)
        {
            if (fresh is Script script) ComponentReferences.Fill(script); // a [FromSelf] field that was just written
            if (old is Script o && _started.Remove(o) && fresh is Script f) _started.Add(f);
        }
    }

    /// <summary>Calls <paramref name="method"/>() (no parameters) on each enabled script of an entity, if it has one (mouse events).</summary>
    internal static void Send(Entity entity, string method) => Send(entity, method, null);

    /// <summary>Calls <paramref name="method"/>(<paramref name="argument"/>) on each enabled script of an entity, if it has one (physics events).</summary>
    internal static void Send(Entity entity, string method, object? argument)
    {
        if (method == "OnTriggerExit") { QuestAction.Left(entity, argument as Entity); Hurts.Touched(entity, argument as Entity, false); }
        if (method == "OnHit" && argument is Collision struck) Hurts.Touched(entity, struck.Other, true);
        if (method == "OnHitEnd") Hurts.Touched(entity, argument as Entity, false);
        if (method == "OnTriggerEnter") GameSession.TriggerEntered(entity, argument as Entity); // scene links and save points on triggers
        if (!entity.IsActiveInHierarchy()) return;
        foreach (var script in entity.Components.OfType<Script>().Where(s => s.Enabled).ToList())
        {
            var target = EventCache.GetValue(script.GetType(), static _ => new Dictionary<string, MethodInfo?>());
            if (!target.TryGetValue(method, out var info))
            {
                info = script.GetType().GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                    .FirstOrDefault(m => m.Name == method && m.DeclaringType != typeof(Script) && (argument is null
                        ? m.GetParameters().Length == 0
                        : m.GetParameters() is [var p] && p.ParameterType.IsInstanceOfType(argument)));
                target[method] = info;
            }
            if (info is null) continue;
            var previous = CurrentScript;
            CurrentScript = script;
            try { info.Invoke(script, argument is null ? null : [argument]); }
            catch (TargetInvocationException e) when (e.InnerException is DebugAbortException) { /* stopped from the debugger: the game is about to stop */ }
            catch (TargetInvocationException e) when (e.InnerException is { } error)
            {
                Core.Log.Error($"{script.GetType().Name}.{method} on \"{entity.Name}\" threw: {error}");
            }
            finally
            {
                CurrentScript = previous;
            }
        }
    }

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Type, Dictionary<string, MethodInfo?>> EventCache = new();

    internal static void QueueDestroy(Entity entity) => (_destroyQueue ??= []).Add(entity);

    /// <summary>Whether an object is about to be destroyed, at the end of this frame.</summary>
    internal static bool IsGoing(Entity entity) => _destroyQueue is { Count: > 0 } queue && queue.Contains(entity);

    /// <summary>Told when a script's Start has run, and when all of a frame's have.</summary>
    internal Action<Script>? ScriptStarted;
    internal Action? AllStarted;

    /// <summary>Puts back what feedbacks moved for the picture, until the next frame.</summary>
    internal void PutBackFeedback() => _feedback.Undo();

    /// <summary>One game frame of <paramref name="seconds"/>.</summary>
    /// <summary>A frame in which the game is held still (see <see cref="PhotoMode"/>): the clock on the wall goes on and what is on screen can be clicked, and nothing else happens.</summary>
    internal void Hold(float seconds)
    {
        var (scale, feel) = (Time.Scale, Time.Feel);
        (Time.Scale, Time.Feel) = (0, 1);
        Time.Advance(seconds);
        (Time.Scale, Time.Feel) = (scale, feel);
        ActiveScene = _scene;
        UISystem.EndFrame(_scene);
        Gamepad.StopRumble();
        Atmosphere.ApplySun(_scene);
        FlushDestroyed();
    }

    public void Tick(float seconds)
    {
        // Days pass where the scene says they should (play runs on a copy of the scene, so stopping puts the date back).
        if (_scene.Universe is { UseUniverse: true, RunClock: true } sky) sky.JulianDate += seconds * sky.TimeScale / 86400.0;
        using var tick = Profiler.Scope("Game Tick");
        _feedback.Undo(); // what feedbacks moved and coloured for the last picture goes back before anything looks
        Time.Feel = _feedback.Speed;
        Time.Advance(seconds);
        Debug.Advance(); // what was drawn for one frame goes, and what has run its time
        RoutineScheduler.Active = _routines;
        TweenRunner.Active = _tweens;
        FeedbackSystem.Active = _feedback;
        ActiveScene = _scene;
        var network = NetworkPeer.For(_scene);
        using (Profiler.Scope("Network: Receive")) network?.Receive(Time.UnscaledDelta > 0 ? Time.UnscaledDelta : seconds); // what other machines said, before scripts see the frame
        Platform.Update(); // a store's callbacks (achievements stored, leaderboards answered)
        var scripts = ActiveScripts().ToList();

        foreach (var script in scripts)
            if (!_started.Contains(script)) ComponentReferences.Fill(script); // before any Start, so a Start can use another script's
        using (Profiler.Scope("Scripts: Start"))
            foreach (var script in scripts)
                if (_started.Add(script))
                {
                    Call(script, MethodsOf(script).Start, "Start");
                    ScriptStarted?.Invoke(script);
                }
        AllStarted?.Invoke();

        // Physics in fixed steps (FixedUpdate before each), then the frame's Update.
        _physics.Slowness = Time.Scale * Time.Feel;
        using (Profiler.Scope("Physics"))
            _physics.Advance(Time.Delta, () =>
            {
                using var fixedUpdate = Profiler.Scope("Scripts: FixedUpdate");
                foreach (var script in ActiveScripts().ToList()) Call(script, MethodsOf(script).FixedUpdate, "FixedUpdate");
                using (Profiler.Scope("Vehicles")) Vehicles.Step(_scene, _physics.StepSeconds); // cars, tyres and bullets act on what scripts just set
                using (Profiler.Scope("Environment")) EnvironmentDirector.StepAll(_scene, _physics.StepSeconds);   // before the weather: it tells it what to be
                using (Profiler.Scope("Weather")) Weather.StepAll(_scene, _physics.StepSeconds);
                using (Profiler.Scope("Grass trail")) GrassTrail.StepAll(_scene, _physics.StepSeconds);
                using (Profiler.Scope("Shallow water")) ShallowWater.StepAll(_scene, _physics.StepSeconds);
            });

        using (Profiler.Scope("Zones")) Zone.UpdateAll(_scene); // what is where, before scripts ask
        using (Profiler.Scope("Mouse Events")) _mouse.Update(); // OnMouseEnter/Over/Exit/Down/Drag/Up, then Update
        scripts = ActiveScripts().ToList();
        using (Profiler.Scope("Scripts: Update"))
            foreach (var script in scripts) Call(script, MethodsOf(script).Update, "Update");
        using (Profiler.Scope("AI: Planners")) Planner.UpdateAll(_scene, Time.Delta); // plans use the facts scripts just set; the actions they start run this frame
        using (Profiler.Scope("AI: Navigation")) { NavMesh.Follow(_scene); NavAgent.UpdateAll(_scene, Time.Delta); } // and agents walk where they were just told to
        using (Profiler.Scope("Grid Movers")) { GridMover.UpdateAll(_scene, Time.Delta); GridVeil.UpdateAll(_scene, Time.UnscaledDelta); }
        using (Profiler.Scope("Character Movement")) CharacterMovement.UpdateAll(_scene, Time.Delta); // after scripts said where to go
        using (Profiler.Scope("2D")) { PlatformerMovement.UpdateAll(_scene, Time.Delta); TopDownMovement.UpdateAll(_scene, Time.Delta); Sprite.UpdateAll(_scene, Time.Delta); }
        using (Profiler.Scope("Cards")) CardSystem.UpdateAll(_scene, Time.Delta);
        using (Profiler.Scope("Animation")) Animator.UpdateAll(_scene, Time.Delta); // and animations play with the parameters scripts set and where agents moved
        using (Profiler.Scope("Timelines")) Timeline.UpdateAll(_scene, Time.Delta);
        using (Profiler.Scope("Routines")) _routines.Tick(); // routines carry on after Update, like coroutines
        using (Profiler.Scope("Tweens")) _tweens.Tick(Time.Delta, Time.UnscaledDelta); // then tweens move things
        using (Profiler.Scope("Particles")) { ParticleSystem.UpdateAll(_scene, Time.Delta); Decal.UpdateAll(_scene, Time.Delta); }
        AudioSystem.Active = _audio;
        using (Profiler.Scope("Scripts: LateUpdate"))
            foreach (var script in scripts) Call(script, MethodsOf(script).LateUpdate, "LateUpdate");
        using (Profiler.Scope("Ropes")) { Rope.UpdateAll(_scene, Time.Delta); OnRope.UpdateAll(_scene); }
        using (Profiler.Scope("Cloth")) Cloth.UpdateAll(_scene, Time.Delta); // hangs from where things ended up this frame
        using (Profiler.Scope("Trails")) TrailRenderer.UpdateAll(_scene, Time.Delta); // where things ended up this frame
        using (Profiler.Scope("Camera Rigs")) { CameraRig.UpdateAll(_scene, _physics, Time.Delta); CameraFollow2D.UpdateAll(_scene, Time.Delta); Parallax.UpdateAll(_scene, Time.Delta); } // after everything that moves what they follow
        using (Profiler.Scope("UI")) UISystem.EndFrame(_scene); // scripts have seen this frame's clicks
        Gamepad.Tick(seconds); // rumbles run down
        LocalizedText.UpdateAll(_scene);
        Atmosphere.ApplySun(_scene); // scripts may have changed the time of day
        Subtitles.Update(_scene, Time.Delta);
        using (Profiler.Scope("Audio")) _audio.Update(_scene, Time.UnscaledDelta > 0 ? Time.UnscaledDelta : seconds);

        using (Profiler.Scope("Destroy")) FlushDestroyed();
        using (Profiler.Scope("Network: Send")) network?.Send(Time.UnscaledDelta > 0 ? Time.UnscaledDelta : seconds); // what changed, after it's all happened
        using (Profiler.Scope("Feedback")) // last: only the picture sees what they change
        {
            _feedback.Tick(Time.Delta, Time.UnscaledDelta);
            _feedback.Apply();
        }
        Profiler.Counter("Scripts Running", scripts.Count);
    }

    IEnumerable<Script> ActiveScripts() =>
        _scene.Active<Script>().Where(s => s.Enabled);

    void FlushDestroyed()
    {
        if (_destroyQueue is not { Count: > 0 } queue) return;
        var destroyed = false;
        foreach (var entity in queue.Distinct().ToList())
        {
            if (entity.Scene != _scene) continue;
            foreach (var script in entity.SelfAndDescendants().SelectMany(e => e.Components.OfType<Script>()).ToList())
            {
                Call(script, MethodsOf(script).OnDestroy, "OnDestroy");
                _started.Remove(script);
            }
            foreach (var part in entity.SelfAndDescendants().ToList()) { QuestAction.Destroyed(part); AchievementAction.Destroyed(part); }
            _scene.Detach(entity);
            destroyed = true;
        }
        queue.Clear();
        if (destroyed) ComponentReferences.Forget(_scene, c => ComponentReferences.IsGone(c) && !StreamedWorld.ComesBack(c)); // fields that pointed at them read null
    }

    static Methods MethodsOf(Script script) => Cache.GetValue(script.GetType(), static type =>
    {
        MethodInfo? Find(string name) =>
            type.GetMethod(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, Type.EmptyTypes) is { } m &&
            m.DeclaringType != typeof(Script) && m.DeclaringType != typeof(Component) && m.DeclaringType != typeof(object) ? m : null;
        return new Methods(Find("Start"), Find("Update"), Find("LateUpdate"), Find("OnDestroy"), Find("FixedUpdate"));
    });

    static readonly Dictionary<(Type, string), string> ProfilerNames = [];

    /// <summary>"Guard.Update": what a script's method is called in the Profiler (made once per script and method).</summary>
    static string ProfilerName(Script script, string method)
    {
        var key = (script.GetType(), method);
        if (!ProfilerNames.TryGetValue(key, out var name)) ProfilerNames[key] = name = $"{script.GetType().Name}.{method}";
        return name;
    }

    void Call(Script script, MethodInfo? method, string name)
    {
        if (method is null) return;
        using var timed = Profiler.Scope(ProfilerName(script, name));
        var previous = CurrentScript;
        CurrentScript = script;
        try
        {
            method.Invoke(script, null);
        }
        catch (TargetInvocationException e) when (e.InnerException is DebugAbortException) { /* stopped from the debugger: the game is about to stop */ }
        catch (TargetInvocationException e) when (e.InnerException is { } error)
        {
            // Report each failing method once, not every frame.
            if (_reported.Add($"{script.GetType().Name}.{name}"))
                Core.Log.Error($"{script.GetType().Name}.{name} on \"{script.Entity?.Name}\" threw (shown once): {error}");
        }
        finally
        {
            CurrentScript = previous;
        }
    }
}
