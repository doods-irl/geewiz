using System.Numerics;
using Silk.NET.Input;

namespace Geewiz.Editor.Host;

/// <summary>
/// For captures and tests of the real editor (--exec mouse:x:y, down, up, wheel:n): the pointer an editor run with scripted steps sees.
/// ImGui is fed the mouse straight from the window's mouse every frame, so the only way to hold a button or a position is to be that mouse.
/// </summary>
sealed class DevPointer
{
    public Vector2? Position;
    public bool Left, Right, Middle;
    public float Wheel;
    public int WheelFrames;

    /// <summary>Once per frame, before ImGui reads the mouse: a wheel turn lasts one frame.</summary>
    public void Tick()
    {
        if (WheelFrames > 0) WheelFrames--;
        else Wheel = 0;
    }
}

/// <summary>An input context whose mouse can be taken over by a <see cref="DevPointer"/>; everything else is the real one.</summary>
sealed class DevInputContext(IInputContext inner, DevPointer pointer) : IInputContext
{
    readonly IReadOnlyList<IMouse> _mice = [.. inner.Mice.Select(m => (IMouse)new DevMouse(m, pointer))];

    public nint Handle => inner.Handle;
    public IReadOnlyList<IGamepad> Gamepads => inner.Gamepads;
    public IReadOnlyList<IJoystick> Joysticks => inner.Joysticks;
    public IReadOnlyList<IKeyboard> Keyboards => inner.Keyboards;
    public IReadOnlyList<IMouse> Mice => _mice;
    public IReadOnlyList<IInputDevice> OtherDevices => inner.OtherDevices;

    public event Action<IInputDevice, bool>? ConnectionChanged
    {
        add => inner.ConnectionChanged += value;
        remove => inner.ConnectionChanged -= value;
    }

    public void Dispose() => inner.Dispose();
}

sealed class DevMouse(IMouse inner, DevPointer pointer) : IMouse
{
    public string Name => inner.Name;
    public int Index => inner.Index;
    public bool IsConnected => inner.IsConnected;
    public IReadOnlyList<MouseButton> SupportedButtons => inner.SupportedButtons;
    public IReadOnlyList<ScrollWheel> ScrollWheels => pointer.Wheel != 0 ? [new ScrollWheel(0, pointer.Wheel)] : inner.ScrollWheels;
    public ICursor Cursor => inner.Cursor;
    public int DoubleClickTime { get => inner.DoubleClickTime; set => inner.DoubleClickTime = value; }
    public int DoubleClickRange { get => inner.DoubleClickRange; set => inner.DoubleClickRange = value; }

    public Vector2 Position
    {
        get => pointer.Position ?? inner.Position;
        set => inner.Position = value;
    }

    /// <summary>The scripted wheel turn this frame (0 when none).</summary>
    public float DevWheel => pointer.Wheel;

    public bool IsButtonPressed(MouseButton button) => pointer.Position is null
        ? inner.IsButtonPressed(button)
        : button switch { MouseButton.Left => pointer.Left, MouseButton.Right => pointer.Right, MouseButton.Middle => pointer.Middle, _ => false };

    public event Action<IMouse, MouseButton>? MouseDown { add => inner.MouseDown += value; remove => inner.MouseDown -= value; }
    public event Action<IMouse, MouseButton>? MouseUp { add => inner.MouseUp += value; remove => inner.MouseUp -= value; }
    public event Action<IMouse, MouseButton, Vector2>? Click { add => inner.Click += value; remove => inner.Click -= value; }
    public event Action<IMouse, MouseButton, Vector2>? DoubleClick { add => inner.DoubleClick += value; remove => inner.DoubleClick -= value; }
    public event Action<IMouse, Vector2>? MouseMove { add => inner.MouseMove += value; remove => inner.MouseMove -= value; }
    public event Action<IMouse, ScrollWheel>? Scroll { add => inner.Scroll += value; remove => inner.Scroll -= value; }
}
