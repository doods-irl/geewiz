using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;

namespace Geewiz.Editor.Tests;

/// <summary>A player changing their controls, combinations, groups, taps and holds.</summary>
[Collection("Prefabs")] // SavedGame.Folder and Input.Settings are shared
public sealed class ControlsTests : IDisposable
{
    readonly InputSettings _previous = Input.Settings;
    readonly string _folder = Directory.CreateTempSubdirectory("geewiz-controls-").FullName;

    public ControlsTests()
    {
        Input.Settings = new InputSettings();
        Time.Reset();
        SavedGame.Folder = _folder;
        Input.Reset();
        Input.EnableAllGroups();
        Controls.Forget();
        UISystem.Reset();
    }

    public void Dispose()
    {
        Input.Settings = _previous;
        Controls.Forget();
        Input.EnableAllGroups();
        Input.Reset();
        UISystem.Reset();
        SavedGame.DefaultFolder();
        Directory.Delete(_folder, recursive: true);
    }

    static void Frame(params string[] held)
    {
        var frame = new InputFrame();
        foreach (var control in held.Where(c => !c.StartsWith("Gamepad "))) frame.Values[control] = 1;
        frame.AddPad(0, "Xbox Controller", pad =>
        {
            foreach (var control in held.Where(c => c.StartsWith("Gamepad ")))
                if (InputControls.KindOf(control) == InputControlKind.Stick) pad.Vectors[control] = new Vector2(0, 1); else pad.Values[control] = 1;
        });
        Input.Update(frame);
    }

    static void Tap(params string[] keys) { Frame(keys); Frame(); }

    static readonly BindingSlot Jump = new("Jump", InputDevice.KeyboardMouse), Interact = new("Interact", InputDevice.KeyboardMouse), JumpPad = new("Jump", InputDevice.Gamepad);

    // ---------------------------------------------------------------- picking keys

    [Fact]
    public void PickingAKey_MovesTheAction_AndTheGameSeesNoneOfIt()
    {
        BindResult? heard = null;
        Frame("Enter");
        Controls.Listen(Jump, done: r => heard = r);
        Frame("Enter");             // still held from choosing the box: not picked
        Assert.True(Controls.IsListening);
        Frame("Enter", "F");
        Assert.False(Controls.IsListening);
        Assert.Equal("F", heard?.Control);
        Assert.False(Input.Down(Key.F));
        Assert.False(Input.Pressed("Jump"));
        Frame("F");
        Assert.False(Input.Down("Jump"));     // not until it is let go and pressed again
        Frame();
        Frame("F");
        Assert.True(Input.Pressed("Jump"));
        Frame("Space");
        Assert.False(Input.Down("Jump"));
        Assert.Equal("F", Input.Prompt("Jump", InputDevice.KeyboardMouse));
        Assert.Equal(["Space", "Gamepad A"], Input.Settings.Find("Jump")!.Bindings);     // the project's own are as they were
    }

    [Fact]
    public void AKeyThatIsTaken_IsSwapped_TakenOrRefused()
    {
        var swapped = Controls.Bind(Jump, "E");
        Assert.True(swapped.Bound);
        Assert.Equal("Interact", swapped.Clashed);
        Assert.Equal(("E", "Space"), (Controls.Get(Jump), Controls.Get(Interact)));
        Controls.ResetBindings();

        Controls.Bind(Jump, "E", ClashRule.Take);
        Assert.Equal(("E", ""), (Controls.Get(Jump), Controls.Get(Interact)));
        Controls.ResetBindings();

        Assert.False(Controls.Bind(Jump, "E", ClashRule.Refuse).Bound);
        Assert.Equal(("Space", "E"), (Controls.Get(Jump), Controls.Get(Interact)));

        Controls.Bind(Jump, "E", ClashRule.Allow);
        Assert.Equal(("E", "E"), (Controls.Get(Jump), Controls.Get(Interact)));

        Input.Settings.Find("Interact")!.CanRebind = false;
        Controls.ResetBindings();
        Assert.False(Controls.Bind(Jump, "E").Bound);       // it can't be pushed off a key the project keeps
    }

    [Fact]
    public void OneWayOfADirection_CanBePicked_AndSwapsWithAnother()
    {
        BindingSlot up = new("Move", InputDevice.KeyboardMouse, 0), down = new("Move", InputDevice.KeyboardMouse, 1);
        Controls.Bind(up, "S");
        Assert.Equal(("S", "W"), (Controls.Get(up), Controls.Get(down)));
        Frame("S");
        Assert.Equal(new Vector2(0, 1), Input.Vector("Move"));
        Controls.Bind(up, "W");
        Assert.False(Controls.IsChanged("Move"));       // back where the project has it: nothing to remember
        Assert.True(Controls.Bind(new("Move", InputDevice.KeyboardMouse, 0, 1), "I").Bound);
        Frame("I");
        Assert.Equal(new Vector2(0, 1), Input.Vector("Move"));
        Frame("W");
        Assert.Equal(new Vector2(0, 1), Input.Vector("Move"));
    }

    [Fact]
    public void SticksSwap_AndOnlySticksGoWhereAStickIs()
    {
        BindingSlot move = new("Move", InputDevice.Gamepad), look = new("Look", InputDevice.Gamepad);
        Controls.Listen(move);
        Frame();
        Frame("Gamepad A");
        Assert.True(Controls.IsListening);
        Frame("Gamepad Right Stick");
        Assert.Equal((InputControls.RightStick, InputControls.LeftStick), (Controls.Get(move), Controls.Get(look)));
        Assert.False(Controls.Bind(JumpPad, InputControls.LeftStick).Bound);
        Assert.False(Controls.Bind(JumpPad, "F").Bound);
        Assert.False(Controls.CanChange(new("Look", InputDevice.KeyboardMouse)));       // the mouse's movement stays
    }

    [Fact]
    public void WaitingEnds_WithEscape_BOrTime()
    {
        Controls.Listen(Jump);
        Frame();
        Frame("Escape");
        Assert.False(Controls.IsListening);
        Assert.False(Input.Pressed("Pause"));
        Frame();
        Controls.Listen(Jump);
        Frame();
        Frame("Gamepad B");
        Assert.False(Controls.IsListening);
        Controls.Listen(Jump, seconds: 0.5f);
        for (var i = 0; i < 40; i++) Frame();
        Assert.False(Controls.IsListening);
        Assert.Equal("Space", Controls.Get(Jump));

        // The action Escape was made for can have it back.
        BindingSlot pause = new("Pause", InputDevice.KeyboardMouse);
        Controls.Bind(pause, "P");
        Controls.Listen(pause);
        Frame();
        Frame("Escape");
        Assert.Equal("Escape", Controls.Get(pause));
    }

    [Fact]
    public void AnEmptiedKey_DoesNothing_AndCanBeFilledAgain()
    {
        Controls.Clear(Jump);
        Assert.Equal("", Controls.Get(Jump));
        Frame("Space");
        Assert.False(Input.Down("Jump"));
        Frame("Gamepad A");
        Assert.True(Input.Down("Jump"));
        Assert.Equal("A", Input.Fill("<key=Jump>"));
        Controls.Bind(Jump, "Mouse 4");
        Frame("Mouse 4");
        Assert.True(Input.Down("Jump"));
        Assert.Equal("Gamepad A", Controls.Get(JumpPad));
    }

    [Fact]
    public void TheyAreKept_BetweenGames_ApartFromTheProject()
    {
        var scene = new Scene { Name = "Kept" };
        using (var session = new GameSession(scene))
        {
            Controls.Bind(Jump, "E");
            Controls.MouseSensitivity = 2.5f;
            (Controls.InvertLook, Controls.Vibration) = (true, 0.25f);
            Controls.SetToggle("Fire", true);
        }
        Assert.Equal("Space", Controls.Get(Jump));      // not playing: the project's
        using (var session = new GameSession(new Scene { Name = "Kept" }))
        {
            Assert.Equal(("E", "Space"), (Controls.Get(Jump), Controls.Get(Interact)));
            Assert.Equal((2.5f, true, 0.25f, true), (Controls.MouseSensitivity, Controls.InvertLook, Controls.Vibration, Controls.IsToggle("Fire")));
            Controls.ResetAll();
        }
        using (var session = new GameSession(new Scene { Name = "Kept" })) Assert.Equal(("Space", 1f), (Controls.Get(Jump), Controls.MouseSensitivity));

        File.WriteAllText(Controls.File, "{ \"bindings\": { \"Jump\": [\"Nonsense\", null], \"Gone\": [\"Q\"] }, \"mouseSensitivity\": -4 }");
        using (var session = new GameSession(new Scene { Name = "Kept" }))
        {
            Frame("Space");
            Assert.False(Input.Down("Jump"));
            Assert.Equal(0.05f, Controls.MouseSensitivity);
        }
        File.WriteAllText(Controls.File, "not json");
        using (var session = new GameSession(new Scene { Name = "Kept" })) Assert.Equal("Space", Controls.Get(Jump));
    }

    // ---------------------------------------------------------------- combinations, groups, timing

    [Fact]
    public void ACombination_DoesNotAlsoPressItsKeyAlone()
    {
        Input.Settings.Actions.Add(new InputAction { Name = "Throw", Bindings = ["Shift+E"] });
        Frame("Shift", "LeftShift");
        Frame("Shift", "LeftShift", "E");
        Assert.True(Input.Pressed("Throw"));
        Assert.False(Input.Down("Interact"));
        Frame("E");                                      // Shift let go first: E still belongs to the throw
        Assert.False(Input.Down("Interact"));
        Frame();
        Frame("E");
        Assert.True(Input.Pressed("Interact"));
        Assert.False(Input.Down("Throw"));
        Assert.Equal("Shift + E", Input.Prompt("Throw", InputDevice.KeyboardMouse));
        Frame();

        Controls.Listen(Jump, combinations: true);
        Frame();
        Frame("Control", "LeftControl");
        Assert.True(Controls.IsListening);
        Frame("Control", "LeftControl", "Q");
        Assert.Equal("Control+Q", Controls.Get(Jump));
        Frame();
        Controls.Listen(Jump, combinations: true);
        Frame();
        Frame("Shift", "LeftShift");
        Frame();
        Assert.Equal("Shift", Controls.Get(Jump));       // on its own, once it is let go
    }

    [Fact]
    public void Groups_SwitchOnAndOff_AndShareKeys()
    {
        Input.Settings.Actions.Add(new InputAction { Name = "Horn", Group = "Driving", Bindings = ["H"] });
        Input.Settings.Actions.Add(new InputAction { Name = "Heal", Group = "On Foot", Bindings = ["Q"] });
        Assert.Empty(Controls.Clashes(new("Horn", InputDevice.KeyboardMouse), "Q"));
        Assert.Single(Controls.Clashes(new("Horn", InputDevice.KeyboardMouse), "Space"));       // no group: always on
        Assert.True(Controls.Bind(new("Horn", InputDevice.KeyboardMouse), "Q").Bound);
        Input.OnlyGroup("Driving");
        Frame("Q");
        Assert.Equal((true, false), (Input.Pressed("Horn"), Input.Down("Heal")));
        Input.OnlyGroup("On Foot");
        Frame();
        Frame("Q", "Space");
        Assert.Equal((false, true, true), (Input.Down("Horn"), Input.Pressed("Heal"), Input.Pressed("Jump")));
    }

    [Fact]
    public void TapsHoldsAndDoubleTaps_AreToldApart()
    {
        Frame("E");
        for (var i = 0; i < 5; i++) Frame("E");
        Assert.InRange(Input.HeldFor("Interact"), 0.07f, 0.1f);
        Frame();
        Assert.True(Input.Tapped("Interact"));
        Assert.False(Input.DoubleTapped("Interact"));
        Frame("E");
        Assert.True(Input.DoubleTapped("Interact"));
        var held = 0;
        for (var i = 0; i < 60; i++) { Frame("E"); if (Input.LongPressed("Interact", 0.5f)) held++; }
        Assert.Equal(1, held);
        Frame();
        Assert.False(Input.Tapped("Interact"));

        Frame("Space");
        Frame();
        for (var i = 0; i < 4; i++) Frame();
        Assert.True(Input.PressedWithin("Jump", 0.15f));
        Assert.False(Input.PressedWithin("Jump", 0.15f));       // once for each press
        Frame("Space");
        for (var i = 0; i < 20; i++) Frame();
        Assert.False(Input.PressedWithin("Jump", 0.15f));
    }

    [Fact]
    public void AToggle_StaysOn_UntilPressedAgain()
    {
        Controls.SetToggle("Interact", true);
        Frame("E");
        Assert.True(Input.Pressed("Interact"));
        Frame();
        Frame();
        Assert.True(Input.Down("Interact"));
        Assert.False(Input.Pressed("Interact"));
        Frame("E");
        Assert.True(Input.Released("Interact"));
        Assert.False(Input.Down("Interact"));
    }

    [Fact]
    public void LookingFollowsThePlayersSpeeds_AndSomebodyOnTheKeyboardIsAPlayer()
    {
        (Controls.MouseSensitivity, Controls.StickSensitivity, Controls.InvertLook) = (2, 0.5f, true);
        var frame = new InputFrame();
        frame.Vectors[InputControls.MouseDelta] = new(3, 4);
        Input.Update(frame);
        Assert.Equal(new Vector2(6, -8), Input.Vector("Look"));
        Assert.Equal(new Vector2(3, 4), Input.MouseDelta);
        Frame(InputControls.RightStick);
        Assert.Equal(new Vector2(0, -0.5f), Input.Vector("Look"));
        Frame(InputControls.LeftStick);
        Assert.Equal(new Vector2(0, 1), Input.Vector("Move"));       // only what the mouse does too

        Frame("Space");
        Assert.True(Input.Down("Jump", Input.KeyboardPlayer));
        Assert.False(Input.Down("Jump", 0));
        Assert.Equal(Input.KeyboardPlayer, Input.WhoPressed("Jump"));
        Frame("Gamepad A");
        Assert.False(Input.Down("Jump", Input.KeyboardPlayer));
        Assert.Equal(0, Input.WhoPressed("Jump"));
    }

    // ---------------------------------------------------------------- the menu

    static readonly Vector2 Screen = new(1920, 1080);

    static (EditorContext Editor, Entity Menu) Made()
    {
        var editor = new EditorContext();
        return (editor, ControlsMenuTemplate.Create(editor));
    }

    static UIKeyBinding Box(Scene scene, string action, BindingDevice device, BindingPart part = BindingPart.Whole) =>
        scene.All().Select(e => e.Get<UIKeyBinding>()).OfType<UIKeyBinding>().First(b => b.Action == action && b.Device == device && b.Part == part);

    [Fact]
    public void TheMenu_HasALineForEveryAction_AndTakesNewOnesByItself()
    {
        var (editor, menu) = Made();
        string[] lines = ["Move Up", "Move Down", "Move Left", "Move Right", "Look", "Jump", "Sprint", "Crouch", "Fire", "Interact", "Pause"];
        Assert.Equal(lines, menu.Get<ControlsMenu>()!.List!.Entity!.Children.Select(e => e.Name));
        editor.Undo.Undo();
        Assert.DoesNotContain(editor.Scenes.Active.All(), e => e.Get<ControlsMenu>() is not null);
        editor.Undo.Redo();

        Input.Settings.Actions.Add(new InputAction { Name = "Horn", Group = "Driving", Bindings = ["H"] });
        Input.Settings.Actions.Add(new InputAction { Name = "Cheat", CanRebind = false, Bindings = ["F9"] });
        using var session = new GameSession(SceneFile.Copy(editor.Scenes.Active));
        var list = session.Scene.All().Select(e => e.Get<ControlsMenu>()).OfType<ControlsMenu>().Single().List!.Entity!;
        Assert.Equal([.. lines, "Driving", "Horn"], list.Children.Select(e => e.Name));

        // Nothing sits on anything else, and it all fits the screen.
        var elements = UISystem.Layout(session.Scene, Screen).SelectMany(c => c.Elements).Where(e => e is UIKeyBinding or UISlider or UIToggle or UIButton && e.Clip is null).ToList();
        foreach (var a in elements.Where(e => e.Clip is null))
        {
            Assert.InRange(a.ScreenPosition.Y + a.ScreenSize.Y, 0, Screen.Y);
            foreach (var b in elements.Where(e => e != a && e.Clip is null))
                Assert.False(a.ScreenPosition.X < b.ScreenPosition.X + b.ScreenSize.X && b.ScreenPosition.X < a.ScreenPosition.X + a.ScreenSize.X
                    && a.ScreenPosition.Y < b.ScreenPosition.Y + b.ScreenSize.Y && b.ScreenPosition.Y < a.ScreenPosition.Y + a.ScreenSize.Y, $"{a.Entity!.Name} is on {b.Entity!.Name}");
        }
    }

    [Fact]
    public void ClickingABox_AndPressingAKey_ChangesIt_WithMouseOrGamepad()
    {
        var (editor, _) = Made();
        using var session = new GameSession(SceneFile.Copy(editor.Scenes.Active));
        var scene = session.Scene;
        void Step(Vector2? pointer, params string[] held)
        {
            Frame(held);
            session.Tick(1 / 60f);
            UISystem.HandlePointer(scene, Screen, pointer, held.Contains("Mouse Left"));
            UINavigation.Update(scene, Screen, 1 / 60f);
        }
        Step(null);
        var jump = Box(scene, "Jump", BindingDevice.Keyboard);
        UISystem.Reveal(jump);
        Step(null);
        var at = jump.ScreenPosition + jump.ScreenSize / 2;
        Step(at);
        Step(at, "Mouse Left");
        Step(at);
        Assert.True(jump.IsWaiting);
        Step(at);
        Assert.StartsWith("Press a key for Jump", scene.All().First(e => e.Name == "Message").Get<UIText>()!.Text);
        Step(at, "Mouse Left");     // the mouse's own button can be picked, and doesn't click the box again
        Assert.False(Controls.IsListening);
        Step(at);
        Step(at);
        Assert.False(Controls.IsListening);
        Assert.Equal("Mouse Left", Controls.Get(Jump));
        Assert.Equal("Jump is Left Mouse. Fire is Space now.", scene.All().First(e => e.Name == "Message").Get<UIText>()!.Text);
        Step(at, "Mouse Right");
        Assert.Equal("", Controls.Get(Jump));

        // With a gamepad: choose the box with A, then press the button; Y empties it.
        var pad = Box(scene, "Jump", BindingDevice.Gamepad);
        UINavigation.Show(pad);
        Step(null);
        Step(null, "Gamepad A");
        Assert.True(pad.IsWaiting);
        Step(null);
        Step(null, "Gamepad B");
        Assert.Equal("Gamepad B", Controls.Get(JumpPad));
        Assert.Same(pad, UINavigation.Focused);
        Step(null);
        Step(null, "Gamepad Y");
        Assert.Equal("", Controls.Get(JumpPad));
        Step(null);

        // Reset Keys.
        UINavigation.Show(scene.All().First(e => e.Name == "Reset").Get<UIButton>()!);
        Step(null, "Enter");
        Assert.Equal(("Space", "Gamepad A"), (Controls.Get(Jump), Controls.Get(JumpPad)));
    }

    [Fact]
    public void ThePressThatOpensAMenu_DoesNotAlsoCloseIt()
    {
        var scene = new Scene { Name = "Pausing" };
        var canvas = new Entity { Name = "Canvas" };
        canvas.Add(new Canvas());
        scene.Attach(canvas, null);
        foreach (var (id, start, back) in new[] { ("Game", true, ""), ("Paused", false, "Game") })
        {
            var menu = new Entity { Name = id };
            menu.Add(new UIMenu { Id = id, StartVisible = start, BackMenu = back, Navigable = !start });
            menu.Add(new UIButton());
            scene.Attach(menu, canvas);
        }
        UIMenu.Start(scene);
        var paused = scene.All().First(e => e.Name == "Paused");
        Frame();
        UINavigation.Update(scene, Screen, 1 / 60f);
        Frame("Escape");
        UIMenu.Show(scene, "Paused");
        UINavigation.Update(scene, Screen, 1 / 60f);
        Assert.True(paused.Active);
        Frame();
        UINavigation.Update(scene, Screen, 1 / 60f);
        Frame("Escape");
        UINavigation.Update(scene, Screen, 1 / 60f);
        Assert.False(paused.Active);
    }

    [Fact]
    public void Texts_ShowThePlayersOwnKeys()
    {
        var text = new UIText { Text = "Press <key=Interact> to open, <b><key=Nothing></b>" };
        Assert.Equal("Press E to open, <key=Nothing>", text.PlainText);
        Controls.Bind(Interact, "LeftBracket");
        Assert.StartsWith("Press [ to", text.PlainText);
        Frame("Gamepad X");
        Assert.StartsWith("Press X to", text.PlainText);
    }

    [Fact]
    public void EveryDeviceKey_HasAName_AndIsRead()
    {
        foreach (var key in Enum.GetValues<Key>()) Assert.NotEmpty(Input.Label(key.ToString()));
        Assert.Equal(Enum.GetValues<Key>().Length, Enum.GetValues<Key>().Select(k => Input.Label(k.ToString())).Distinct().Count());
        foreach (var (key, devices) in Geewiz.Editor.Host.Game.GameRuntime.BuildKeyMap()) Assert.True(devices.Length > 0, $"{key} is no key on the keyboard");
    }
}
