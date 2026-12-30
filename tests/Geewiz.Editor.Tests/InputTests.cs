using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;
using Geewiz.Editor.Host.Extensions;

namespace Geewiz.Editor.Tests;

/// <summary>Input actions. One collection with the gamepad tests: Input.Settings and InputDevices are shared.</summary>
[Collection("Input")]
public class InputTests : IDisposable
{
    readonly InputSettings _previous = Input.Settings;

    public InputTests()
    {
        Input.Settings = new InputSettings();
        Input.Reset();
    }

    public void Dispose()
    {
        Input.Settings = _previous;
        Input.Reset();
        InputDevices.Update(null, false);
        InputDevices.Frame = new InputFrame();
        InputDevices.Listening = false;
    }

    static void Frame(Action<InputFrame>? set = null)
    {
        var frame = new InputFrame();
        set?.Invoke(frame);
        Input.Update(frame);
    }

    [Fact]
    public void Buttons_PressHoldAndRelease_FromAnyBinding()
    {
        Frame();
        Frame(f => f.Values["Space"] = 1);
        Assert.True(Input.Pressed("Jump"));
        Assert.True(Input.Down("jump")); // names aren't case-sensitive

        Frame(f => f.Values["Gamepad A"] = 1); // still held, now through the gamepad
        Assert.False(Input.Pressed("Jump"));
        Assert.True(Input.Down("Jump"));

        Frame();
        Assert.True(Input.Released("Jump"));
    }

    [Fact]
    public void Vectors_ComeFromKeysOrSticks_TheStrongestWinning()
    {
        Frame(f => { f.Values["W"] = 1; f.Values["D"] = 1; });
        var keys = Input.Vector("Move");
        Assert.Equal(1, keys.Length(), 3);                            // diagonal keys don't move faster
        Assert.True(keys.X > 0 && keys.Y > 0);

        Frame(f => f.Vectors["Gamepad Left Stick"] = new Vector2(0.1f, 0.05f)); // inside the dead zone
        Assert.Equal(Vector2.Zero, Input.Vector("Move"));

        Frame(f => f.Vectors["Gamepad Left Stick"] = new Vector2(0, -1));
        Assert.Equal(new Vector2(0, -1), Input.Vector("Move"));
        Assert.Equal(-1, Input.Vertical); // Horizontal/Vertical follow the Move action
    }

    [Fact]
    public void Axes_FromKeyPairs_AndTriggers()
    {
        Input.Settings.Actions.Add(new InputAction { Name = "Throttle", Type = InputActionType.Axis, Bindings = ["S|W", "Gamepad Right Trigger"] });
        Frame(f => f.Values["S"] = 1);
        Assert.Equal(-1, Input.Axis("Throttle"));
        Frame(f => f.Values["Gamepad Right Trigger"] = 0.4f);
        Assert.Equal(0.4f, Input.Axis("Throttle"), 3);
        Assert.False(Input.Down("Throttle")); // under halfway
    }

    [Fact]
    public void UnknownActions_AreZero_WithAWarning()
    {
        Frame();
        Assert.False(Input.Pressed("Dash"));
        Assert.Equal(Vector2.Zero, Input.Vector("Dash"));
        Assert.False(Input.HasAction("Dash"));
    }

    [Fact]
    public void KeysAndMouse_StillWorkDirectly()
    {
        Frame();
        Frame(f => { f.Values["Q"] = 1; f.Values[InputControls.MouseLeft] = 1; f.Values[InputControls.MouseScroll] = 2; });
        Assert.True(Input.Pressed(Key.Q));
        Assert.True(Input.MouseDown(0));
        Assert.Equal(2, Input.Scroll);
        Assert.True(Input.Pressed("Fire")); // Mouse Left is a Fire binding
    }

    [Fact]
    public void Settings_SaveAndLoad_WithDefaultsForNewProjects()
    {
        using var dir = new TempDir();
        Assert.Equal(["Move", "Look", "Jump", "Sprint", "Crouch", "Fire", "Interact", "Pause"], InputSettings.Load(dir.Path).Actions.Select(a => a.Name));

        var settings = new InputSettings();
        settings.Actions.Add(new InputAction { Name = "Dash", Bindings = ["Shift", "Gamepad B"] });
        settings.Save(dir.Path);
        var loaded = InputSettings.Load(dir.Path);
        Assert.Equal(["Shift", "Gamepad B"], loaded.Find("Dash")!.Bindings);
        Assert.Contains("\"type\": \"Vector\"", File.ReadAllText(Path.Combine(dir.Path, InputSettings.File)));
    }

    [Fact]
    public void ProjectSettings_AddsActions_AndBindsTheNextKeyPressed()
    {
        using var dir = new TempDir();
        var editor = new EditorContext();
        editor.Project.Session = ProjectSession.Open(dir.Path, Path.Combine(dir.Path, "..", "wc-" + Guid.NewGuid()));
        new ExtensionHost(editor).LoadBuiltin(typeof(ProjectPanel).Assembly, "Standard");
        var panel = editor.Panels.Open("geewiz.projectSettings");
        void Draw(Action<FakeGui>? setup = null)
        {
            var gui = new FakeGui { SelectTab = 1 };
            setup?.Invoke(gui);
            panel.OnGui(gui);
        }

        Draw(g => g.Click.Add("Add Action"));
        var added = Input.Settings.Find("New Action")!;
        Assert.NotNull(added);

        // "Jump: Space" clicked: listening; then Q is pressed.
        Draw(g => g.Click.Add("Space"));
        Assert.True(InputDevices.Listening);
        InputDevices.Frame = new InputFrame();
        Draw();
        InputDevices.Frame = new InputFrame { Values = { ["Q"] = 1 } };
        Draw();
        Assert.Equal(["Q", "Gamepad A"], Input.Settings.Find("Jump")!.Bindings);
        Assert.False(InputDevices.Listening);

        Draw(); // saves
        Assert.Contains("\"Q\"", File.ReadAllText(Path.Combine(dir.Path, InputSettings.File)));

        editor.Undo.Undo();
        Assert.Equal(["Space", "Gamepad A"], Input.Settings.Find("Jump")!.Bindings);
    }
}
