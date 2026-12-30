using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>Gamepads: several at once, per-player input, prompts for the device in use, dead zone, rumble.</summary>
[Collection("Input")] // Input.Settings is shared
public class GamepadTests : IDisposable
{
    readonly InputSettings _previous = Input.Settings;

    public GamepadTests()
    {
        Input.Settings = new InputSettings();
        Input.Reset();
    }

    public void Dispose()
    {
        Input.Settings = _previous;
        Input.Reset();
    }

    /// <summary>A frame with these gamepads plugged in (slot → what it does).</summary>
    static void Frame(params (int Slot, string Name, Action<InputFrame> Read)[] pads) => Frame(null, pads);

    static void Frame(Action<InputFrame>? shared, params (int Slot, string Name, Action<InputFrame> Read)[] pads)
    {
        var frame = new InputFrame();
        shared?.Invoke(frame);
        foreach (var (slot, name, read) in pads) frame.AddPad(slot, name, read);
        Input.Update(frame);
    }

    static Action<InputFrame> Stick(float x, float y) => c => c.Vectors["Gamepad Left Stick"] = new Vector2(x, y);
    static Action<InputFrame> Hold(string control) => c => c.Values[control] = 1;

    // ---------------------------------------------------------------- kinds and labels

    [Theory]
    [InlineData("Xbox Wireless Controller", GamepadKind.Xbox)]
    [InlineData("Xbox 360 Controller", GamepadKind.Xbox)]
    [InlineData("PS5 Controller", GamepadKind.PlayStation)]
    [InlineData("PS4 Controller", GamepadKind.PlayStation)]
    [InlineData("Wireless Controller", GamepadKind.PlayStation)]
    [InlineData("DualSense Wireless Controller", GamepadKind.PlayStation)]
    [InlineData("Nintendo Switch Pro Controller", GamepadKind.Nintendo)]
    [InlineData("Logitech F310", GamepadKind.Generic)]
    [InlineData("", GamepadKind.Generic)]
    public void Kind_IsGuessedFromTheName(string name, GamepadKind expected) => Assert.Equal(expected, Gamepad.KindOf(name));

    [Fact]
    public void Labels_FollowTheKindOfGamepad()
    {
        Assert.Equal("A", Gamepad.Label("Gamepad A", GamepadKind.Xbox));
        Assert.Equal("Cross", Gamepad.Label("Gamepad A", GamepadKind.PlayStation));
        Assert.Equal("B", Gamepad.Label("Gamepad A", GamepadKind.Nintendo)); // the bottom button is B there
        Assert.Equal("R2", Gamepad.Label("Gamepad Right Trigger", GamepadKind.PlayStation));
        Assert.Equal("RT", Gamepad.Label("Gamepad Right Trigger", GamepadKind.Xbox));
        Assert.Equal("Options", Gamepad.Label("Gamepad Start", GamepadKind.PlayStation));
        Assert.Equal("Left Stick", Gamepad.Label("Gamepad Left Stick", GamepadKind.PlayStation));
        Assert.Equal("Space", Gamepad.Label("Space", GamepadKind.Xbox)); // keys are left alone
    }

    // ---------------------------------------------------------------- several gamepads

    [Fact]
    public void Gamepads_AreCountedByTheirSlots()
    {
        Frame();
        Assert.Equal(0, Gamepad.Count);
        Assert.False(Input.GamepadConnected);

        Frame((0, "Xbox Wireless Controller", Hold("Gamepad A")), (2, "PS5 Controller", _ => { }));

        Assert.Equal(2, Gamepad.Count);
        Assert.Equal([0, 2], Gamepad.Slots);
        Assert.True(Gamepad.IsConnected(2));
        Assert.False(Gamepad.IsConnected(1));
        Assert.Equal(GamepadKind.Xbox, Gamepad.Kind(0));
        Assert.Equal(GamepadKind.PlayStation, Gamepad.Kind(2));
        Assert.Equal("PS5 Controller", Gamepad.Name(2));
        Assert.Equal(GamepadKind.Generic, Gamepad.Kind(1));
        Assert.True(Input.GamepadConnected);
    }

    [Fact]
    public void PluggingInAndOut_ShowsForOneFrame()
    {
        Frame((0, "Xbox Controller", _ => { }));
        Frame((0, "Xbox Controller", _ => { }), (1, "Xbox Controller", _ => { }));
        Assert.Equal([1], Gamepad.ConnectedThisFrame);
        Assert.Empty(Gamepad.DisconnectedThisFrame);

        Frame((0, "Xbox Controller", _ => { }), (1, "Xbox Controller", _ => { }));
        Assert.Empty(Gamepad.ConnectedThisFrame);

        Frame((1, "Xbox Controller", _ => { })); // the first one is pulled out: the second keeps its slot
        Assert.Equal([0], Gamepad.DisconnectedThisFrame);
        Assert.Equal([1], Gamepad.Slots);
    }

    [Fact]
    public void Actions_FollowEveryGamepad_UntilAskedForOne()
    {
        Frame((0, "Xbox Controller", _ => { }), (1, "Xbox Controller", Hold("Gamepad A")));

        Assert.True(Input.Down("Jump"));                  // any gamepad
        Assert.False(Input.Down("Jump", player: 0));
        Assert.True(Input.Down("Jump", player: 1));
        Assert.False(Input.Down("Jump", player: 3));      // nobody there
    }

    [Fact]
    public void Players_MoveWithTheirOwnSticks()
    {
        Frame((0, "Xbox Controller", Stick(1, 0)), (1, "Xbox Controller", Stick(0, -1)));

        Assert.True(Input.Vector("Move", 0).X > 0.99f);
        Assert.True(Input.Vector("Move", 1).Y < -0.99f);
        Assert.Equal(Vector2.Zero, Input.Vector("Move", 2));
        Assert.True(Input.Vector("Move").Length() > 0.99f);     // together: the stronger push
    }

    [Fact]
    public void Players_PressTheirOwnButtons()
    {
        Frame((0, "Xbox Controller", _ => { }), (1, "Xbox Controller", _ => { }));
        Frame((0, "Xbox Controller", _ => { }), (1, "Xbox Controller", Hold("Gamepad A")));
        Assert.True(Input.Pressed("Jump", 1));
        Assert.False(Input.Pressed("Jump", 0));

        Frame((0, "Xbox Controller", _ => { }), (1, "Xbox Controller", _ => { }));
        Assert.True(Input.Released("Jump", 1));
    }

    [Fact]
    public void PlayersDoNotSeeTheKeyboard()
    {
        Frame(f => f.Values["Space"] = 1, (0, "Xbox Controller", _ => { }));
        Assert.True(Input.Down("Jump"));
        Assert.False(Input.Down("Jump", player: 0));
    }

    // ---------------------------------------------------------------- dead zone

    [Fact]
    public void TheDeadZone_IsASetting_AndSavedWithTheActions()
    {
        Input.Settings.StickDeadZone = 0.4f;
        Frame((0, "Xbox Controller", Stick(0.3f, 0)));
        Assert.Equal(Vector2.Zero, Input.Vector("Move"));

        Frame((0, "Xbox Controller", Stick(1, 0)));
        Assert.Equal(1, Input.Vector("Move").X, 3);

        Frame((0, "Xbox Controller", Stick(0.7f, 0)));
        Assert.Equal(0.5f, Input.Vector("Move").X, 3); // (0.7 − 0.4) / 0.6, starting again from 0

        Assert.Equal(0.4f, InputSettings.FromJson(Input.Settings.ToJson()).StickDeadZone);
    }

    [Fact]
    public void OldInputFiles_WithoutADeadZone_GetTheDefault() =>
        Assert.Equal(0.15f, InputSettings.FromJson("{ \"actions\": [] }").StickDeadZone);

    // ---------------------------------------------------------------- prompts

    [Fact]
    public void Prompts_FollowTheDeviceInUse()
    {
        Frame(f => f.Values["Space"] = 1);
        Assert.Equal(InputDevice.KeyboardMouse, Input.LastDevice);
        Assert.Equal("Space", Input.Prompt("Jump"));
        Assert.Equal("W / S / A / D", Input.Prompt("Move"));

        Frame((0, "PS5 Controller", Hold("Gamepad A")));
        Assert.Equal(InputDevice.Gamepad, Input.LastDevice);
        Assert.Equal("Cross", Input.Prompt("Jump"));
        Assert.Equal("Left Stick", Input.Prompt("Move"));
        Assert.Equal("R2", Input.Prompt("Fire"));

        Frame(f => f.Values["Space"] = 1, (0, "PS5 Controller", _ => { }));
        Assert.Equal(InputDevice.KeyboardMouse, Input.LastDevice);
        Assert.Equal("Space", Input.Prompt("Jump"));
        Assert.Equal("Cross", Input.Prompt("Jump", InputDevice.Gamepad)); // or ask for a device
    }

    [Fact]
    public void Prompts_UseTheAskedPlayersGamepad()
    {
        Frame((0, "Xbox Controller", _ => { }), (1, "PS5 Controller", _ => { }));
        Assert.Equal("A", Input.Prompt("Jump", InputDevice.Gamepad, player: 0));
        Assert.Equal("Cross", Input.Prompt("Jump", InputDevice.Gamepad, player: 1));
    }

    [Fact]
    public void Prompts_AreEmpty_WhenNothingIsBoundOnThatDevice()
    {
        Input.Settings.Actions.Add(new InputAction { Name = "Whistle", Bindings = ["C"] });
        Frame();
        Assert.Equal("", Input.Prompt("Whistle", InputDevice.Gamepad));
        Assert.Equal("", Input.Prompt("Nope"));
    }

    [Fact]
    public void ANudgedMouse_DoesNotStealThePrompts_ButAKeyPressDoes()
    {
        Frame((0, "Xbox Controller", Hold("Gamepad A")));
        Assert.Equal(InputDevice.Gamepad, Input.LastDevice);

        Frame(f => f.Vectors["Mouse Delta"] = new Vector2(1, 0), (0, "Xbox Controller", Hold("Gamepad A")));
        Assert.Equal(InputDevice.Gamepad, Input.LastDevice); // a small nudge isn't use

        Frame(f => f.Vectors["Mouse Delta"] = new Vector2(20, 0), (0, "Xbox Controller", Hold("Gamepad A")));
        Assert.Equal(InputDevice.KeyboardMouse, Input.LastDevice);

        Frame((0, "Xbox Controller", Hold("Gamepad B")));
        Assert.Equal(InputDevice.Gamepad, Input.LastDevice);
        Frame(f => f.Values["W"] = 1, (0, "Xbox Controller", Hold("Gamepad B")));
        Assert.Equal(InputDevice.KeyboardMouse, Input.LastDevice);
    }

    // ---------------------------------------------------------------- rumble

    [Fact]
    public void Rumble_RunsDown_AndTheStrongestWins()
    {
        Gamepad.Rumble(0.4f, 0, 1f);
        Gamepad.Rumble(0.2f, 0.9f, 0.5f);
        Assert.Equal((0.4f, 0.9f), Gamepad.Motors(0));

        Gamepad.Tick(0.6f);
        Assert.Equal((0.4f, 0f), Gamepad.Motors(0));  // the short one ran out

        Gamepad.Tick(0.5f);
        Assert.Equal((0f, 0f), Gamepad.Motors(0));
    }

    [Fact]
    public void Rumble_CanBeForOnePlayer_AndStopped()
    {
        Gamepad.Rumble(1, 1, 5, player: 1);
        Assert.Equal((0f, 0f), Gamepad.Motors(0));
        Assert.Equal((1f, 1f), Gamepad.Motors(1));

        Gamepad.Rumble(0.5f, 0, 5);                    // everyone
        Assert.Equal((0.5f, 0f), Gamepad.Motors(0));

        Gamepad.StopRumble(1);                          // everything shaking player 1, which includes the one for everyone
        Assert.Equal((0f, 0f), Gamepad.Motors(1));
        Gamepad.Rumble(0.3f, 0, 5, player: 0);
        Gamepad.StopRumble();
        Assert.Equal((0f, 0f), Gamepad.Motors(0));
    }

    [Fact]
    public void Rumble_IsClamped_AndNeedsATime()
    {
        Gamepad.Rumble(5, -1, 1);
        Assert.Equal((1f, 0f), Gamepad.Motors(0));
        Gamepad.StopRumble();
        Gamepad.Rumble(1, 1, 0);
        Assert.Equal((0f, 0f), Gamepad.Motors(0));
    }
}
