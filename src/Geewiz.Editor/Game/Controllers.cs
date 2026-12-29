using System.Numerics;
using Geewiz.Core;
using Silk.NET.SDL;

namespace Geewiz.Editor.Host.Game;

/// <summary>
/// Reads gamepads through SDL whichever library makes the window: it knows far more of them than GLFW, says what kind each is, and can shake them, light them and feel them turn. Only its
/// gamepad part is started. Set <c>GEEWIZ_GAMEPADS=window</c> to read them through the window's library instead (and if SDL isn't there, that happens by itself).
/// </summary>
public sealed unsafe class Controllers : IDisposable
{
    sealed class Pad
    {
        public GameController* Handle;
        public int Id, Slot;
        public string Name = "";
        public GamepadKind Kind;
        public bool CanRumble, HasLight, HasMotion, MotionOn;
        public GamepadBattery Battery;
        public (ushort Low, ushort High) Shaking;
        public long ShakenAt, BatteryAt;
        public Vector4? Light;
    }

    readonly Sdl _sdl;
    readonly List<Pad> _pads = [];
    readonly HashSet<int> _refused = [];

    Controllers(Sdl sdl) => _sdl = sdl;

    /// <summary>The gamepads plugged in: slot, name and kind.</summary>
    public IEnumerable<(int Slot, string Name, GamepadKind Kind)> Connected => _pads.Select(p => (p.Slot, p.Name, p.Kind));

    public static Controllers? Start()
    {
        if (string.Equals(Environment.GetEnvironmentVariable("GEEWIZ_GAMEPADS"), "window", StringComparison.OrdinalIgnoreCase)) return null;
        try
        {
            var sdl = SdlLibrary.Open();
            sdl.SetHint("SDL_NO_SIGNAL_HANDLERS", "1");                         // Ctrl+C stays ours
            sdl.SetHint("SDL_JOYSTICK_ALLOW_BACKGROUND_EVENTS", "1");          // the window isn't SDL's, so to it we are always in the background
            sdl.SetHint("SDL_JOYSTICK_THREAD", "1");
            sdl.SetHint("SDL_GAMECONTROLLER_USE_BUTTON_LABELS", "0");          // "Gamepad A" is the lowest button, whatever is printed on it
            sdl.SetHint("SDL_JOYSTICK_HIDAPI_PS4_RUMBLE", "1");
            sdl.SetHint("SDL_JOYSTICK_HIDAPI_PS5_RUMBLE", "1");
            if (sdl.InitSubSystem(Sdl.InitGamecontroller) == 0) return new Controllers(sdl);
            Log.Warning($"Gamepads: SDL couldn't start ({sdl.GetErrorS()}); reading them through the window (no rumble).");
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or FileNotFoundException or PlatformNotSupportedException)
        {
            Log.Warning($"Gamepads: SDL isn't here ({e.Message}); reading them through the window (no rumble).");
        }
        return null;
    }

    /// <summary>Adds every gamepad, as it is now, to a frame of input.</summary>
    public void Read(InputFrame frame)
    {
        _sdl.GameControllerUpdate();
        ComeAndGo();
        foreach (var pad in _pads)
        {
            var state = frame.AddPad(pad.Slot, pad.Name, controls => Read(pad, controls), pad.Kind);
            var now = Environment.TickCount64;
            if (now >= pad.BatteryAt)
            {
                pad.BatteryAt = now + 5000;
                pad.Battery = _sdl.JoystickCurrentPowerLevel(_sdl.GameControllerGetJoystick(pad.Handle)) switch
                {
                    JoystickPowerLevel.Empty => GamepadBattery.Empty, JoystickPowerLevel.Low => GamepadBattery.Low, JoystickPowerLevel.Medium => GamepadBattery.Medium,
                    JoystickPowerLevel.Full => GamepadBattery.Full, JoystickPowerLevel.Wired => GamepadBattery.Wired, _ => GamepadBattery.Unknown,
                };
            }
            (state.CanRumble, state.Battery) = (pad.CanRumble, pad.Battery);
            if (!pad.HasMotion) continue;
            if (pad.MotionOn != Gamepad.WantsMotion)
            {
                pad.MotionOn = Gamepad.WantsMotion;
                _sdl.GameControllerSetSensorEnabled(pad.Handle, SensorType.Gyro, pad.MotionOn ? SdlBool.True : SdlBool.False);
            }
            if (!pad.MotionOn) continue;
            var turning = stackalloc float[3];
            if (_sdl.GameControllerGetSensorData(pad.Handle, SensorType.Gyro, turning, 3) == 0) state.Turning = new Vector3(turning[0], turning[1], turning[2]) * (180 / MathF.PI);
        }
    }

    void ComeAndGo()
    {
        for (var i = _pads.Count - 1; i >= 0; i--)
        {
            if (_sdl.GameControllerGetAttached(_pads[i].Handle) == SdlBool.True) continue;
            Log.Info($"Gamepad {_pads[i].Slot + 1} unplugged: {_pads[i].Name}");
            _sdl.GameControllerClose(_pads[i].Handle);
            _pads.RemoveAt(i);
        }
        var count = _sdl.NumJoysticks();
        for (var i = 0; i < count; i++)
        {
            var id = _sdl.JoystickGetDeviceInstanceID(i);
            if (id < 0 || _pads.Any(p => p.Id == id) || _refused.Contains(id)) continue;
            if (_sdl.IsGameController(i) != SdlBool.True || _sdl.GameControllerOpen(i) is var handle && handle is null) { _refused.Add(id); continue; }
            var name = _sdl.GameControllerNameS(handle) ?? "";
            var slot = 0;
            while (_pads.Any(p => p.Slot == slot)) slot++;      // the lowest free one: a pad that comes back gets its own again
            var pad = new Pad
            {
                Handle = handle, Id = id, Slot = slot, Name = name, Kind = KindOf(_sdl.GameControllerGetType(handle), name),
                CanRumble = _sdl.GameControllerHasRumble(handle) == SdlBool.True, HasLight = _sdl.GameControllerHasLED(handle) == SdlBool.True,
                HasMotion = _sdl.GameControllerHasSensor(handle, SensorType.Gyro) == SdlBool.True,
            };
            _pads.Add(pad);
            _pads.Sort((a, b) => a.Slot.CompareTo(b.Slot));
            Log.Info($"Gamepad {slot + 1}: {(name.Length > 0 ? name : "unnamed")} ({pad.Kind}{(pad.CanRumble ? ", rumbles" : "")}{(pad.HasMotion ? ", feels motion" : "")})");
        }
    }

    static GamepadKind KindOf(GameControllerType type, string name) => type switch
    {
        GameControllerType.Xbox360 or GameControllerType.Xboxone => GamepadKind.Xbox,
        GameControllerType.PS3 or GameControllerType.PS4 or GameControllerType.PS5 => GamepadKind.PlayStation,
        GameControllerType.NintendoSwitchPro or GameControllerType.NintendoSwitchJoyconLeft or GameControllerType.NintendoSwitchJoyconRight or GameControllerType.NintendoSwitchJoyconPair => GamepadKind.Nintendo,
        _ => Gamepad.KindOf(name),
    };

    static readonly (GameControllerButton Button, string Name)[] Buttons =
    [
        (GameControllerButton.A, "Gamepad A"), (GameControllerButton.B, "Gamepad B"), (GameControllerButton.X, "Gamepad X"), (GameControllerButton.Y, "Gamepad Y"),
        (GameControllerButton.Leftshoulder, "Gamepad Left Bumper"), (GameControllerButton.Rightshoulder, "Gamepad Right Bumper"),
        (GameControllerButton.Back, "Gamepad Back"), (GameControllerButton.Start, "Gamepad Start"),
        (GameControllerButton.Leftstick, "Gamepad Left Stick Press"), (GameControllerButton.Rightstick, "Gamepad Right Stick Press"),
        (GameControllerButton.DpadUp, "Gamepad DPad Up"), (GameControllerButton.DpadDown, "Gamepad DPad Down"), (GameControllerButton.DpadLeft, "Gamepad DPad Left"), (GameControllerButton.DpadRight, "Gamepad DPad Right"),
        (GameControllerButton.Touchpad, "Gamepad Touchpad"), (GameControllerButton.Misc1, "Gamepad Extra"),
        (GameControllerButton.Paddle1, "Gamepad Paddle 1"), (GameControllerButton.Paddle2, "Gamepad Paddle 2"), (GameControllerButton.Paddle3, "Gamepad Paddle 3"), (GameControllerButton.Paddle4, "Gamepad Paddle 4"),
    ];

    void Read(Pad pad, InputFrame controls)
    {
        foreach (var (button, name) in Buttons) if (_sdl.GameControllerGetButton(pad.Handle, button) != 0) controls.Values[name] = 1;
        float Axis(GameControllerAxis axis) => Math.Clamp(_sdl.GameControllerGetAxis(pad.Handle, axis) / 32767f, -1, 1);
        Stick(InputControls.LeftStick, Axis(GameControllerAxis.Leftx), -Axis(GameControllerAxis.Lefty));       // (they report down as positive)
        Stick(InputControls.RightStick, Axis(GameControllerAxis.Rightx), -Axis(GameControllerAxis.Righty));
        controls.Values[InputControls.LeftTrigger] = MathF.Max(0, Axis(GameControllerAxis.Triggerleft));
        controls.Values[InputControls.RightTrigger] = MathF.Max(0, Axis(GameControllerAxis.Triggerright));

        void Stick(string name, float x, float y)
        {
            controls.Vectors[name] = new Vector2(x, y);
            controls.Values[name + " X"] = x;
            controls.Values[name + " Y"] = y;
        }
    }

    /// <summary>Does what scripts asked of the motors and lights.</summary>
    public void Shake()
    {
        var now = Environment.TickCount64;
        foreach (var pad in _pads)
        {
            var (low, high) = Gamepad.Motors(pad.Slot);
            var wanted = ((ushort)(Math.Clamp(low, 0, 1) * 65535), (ushort)(Math.Clamp(high, 0, 1) * 65535));
            // Asked for a second at a time and again before it runs out, so a game that hangs doesn't shake for ever.
            if (pad.CanRumble && (wanted != pad.Shaking || wanted != default && now - pad.ShakenAt > 500))
            {
                (pad.Shaking, pad.ShakenAt) = (wanted, now);
                _sdl.GameControllerRumble(pad.Handle, wanted.Item1, wanted.Item2, 1000);
            }
            if (pad.HasLight && Gamepad.LightOf(pad.Slot) is { } light && light != pad.Light)
            {
                pad.Light = light;
                _sdl.GameControllerSetLED(pad.Handle, (byte)(light.X * 255), (byte)(light.Y * 255), (byte)(light.Z * 255));
            }
        }
    }

    public void Dispose()
    {
        foreach (var pad in _pads) _sdl.GameControllerClose(pad.Handle);
        _pads.Clear();
        _sdl.QuitSubSystem(Sdl.InitGamecontroller);
    }
}
