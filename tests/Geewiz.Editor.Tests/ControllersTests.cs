using System.Numerics;
using System.Runtime.InteropServices;
using Geewiz.Editor.Host.Game;
using Silk.NET.SDL;

namespace Geewiz.Editor.Tests;

/// <summary>Reading gamepads through SDL, tried on pretend ones it plugs in by itself.</summary>
[Collection("Input")]
public sealed unsafe class ControllersTests : IDisposable
{
    readonly Sdl _sdl = SdlLibrary.Open();
    readonly Controllers? _controllers = Controllers.Start();
    static (ushort Low, ushort High) _shaken;

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    static int Shaken(void* user, ushort low, ushort high) { _shaken = (low, high); return 0; }

    int Plug(string name)
    {
        var text = SilkMarshal(name);
        var made = new VirtualJoystickDesc
        {
            Version = 1, Type = (ushort)JoystickType.Gamecontroller, Naxes = 6, Nbuttons = 21, VendorId = 0x045e, ProductId = 0x028e, Name = (byte*)text,
            Rumble = new((delegate* unmanaged[Cdecl]<void*, ushort, ushort, int>)&Shaken),
        };
        var index = _sdl.JoystickAttachVirtualEx(&made);
        Marshal.FreeHGlobal(text);
        Assert.True(index >= 0, _sdl.GetErrorS());
        return _sdl.JoystickGetDeviceInstanceID(index);
    }

    static nint SilkMarshal(string text) => Marshal.StringToHGlobalAnsi(text);

    void Unplug(int id) { for (var i = _sdl.NumJoysticks() - 1; i >= 0; i--) if (_sdl.JoystickGetDeviceInstanceID(i) == id) _sdl.JoystickDetachVirtual(i); }

    InputFrame Read() { var frame = new InputFrame(); _controllers!.Read(frame); return frame; }

    public void Dispose()
    {
        _controllers?.Dispose();
        Input.Reset();
    }

    [Fact]
    public void AGamepad_IsRead_ShakesAndComesBackToItsSlot()
    {
        Assert.NotNull(_controllers);
        Input.Reset();
        var others = Read().Pads.Count;         // real ones on this computer
        var first = Plug("Pretend One");
        var second = Plug("Pretend Two");
        var frame = Read();
        Assert.Equal(others + 2, frame.Pads.Count);
        var one = frame.Pads[others];
        Assert.True(one.CanRumble);

        var stick = _sdl.JoystickFromInstanceID(first);
        _sdl.JoystickSetVirtualButton(stick, (int)GameControllerButton.A, 1);
        _sdl.JoystickSetVirtualAxis(stick, (int)GameControllerAxis.Lefty, -32767);
        _sdl.JoystickSetVirtualAxis(stick, (int)GameControllerAxis.Triggerright, 32767);
        Read();
        frame = Read();
        Input.Update(frame);
        Assert.Equal(1, frame.Pad(one.Slot)!.Controls.Value("Gamepad A"));
        Assert.Equal(1, frame.Pad(one.Slot)!.Controls.Vector(InputControls.LeftStick).Y, 2);      // pushed up: up
        Assert.Equal(1, frame.Pad(one.Slot)!.Controls.Value(InputControls.RightTrigger), 2);
        Assert.True(Input.Down("Jump", one.Slot));
        Assert.False(Input.Down("Jump", one.Slot + 1));

        Gamepad.Rumble(1, 0.5f, 1, one.Slot);
        _controllers!.Shake();
        Assert.Equal((65535, 32767), ((int)_shaken.Low, (int)_shaken.High));
        Gamepad.StopRumble();
        Gamepad.Rumble(0, 0.25f, 1);
        _controllers.Shake();
        Assert.Equal((0, 16383), ((int)_shaken.Low, (int)_shaken.High));
        Gamepad.StopRumble();       // (stopping altogether can't be seen here: SDL answers that a pretend gamepad never shook)

        Unplug(first);
        frame = Read();
        Assert.Null(frame.Pad(one.Slot));
        Assert.NotNull(frame.Pad(one.Slot + 1));        // the other keeps its place
        first = Plug("Pretend One");
        Assert.NotNull(Read().Pad(one.Slot));
        Unplug(first);
        Unplug(second);
        Assert.Equal(others, Read().Pads.Count);
    }
}
