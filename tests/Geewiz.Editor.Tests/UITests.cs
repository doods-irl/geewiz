using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;
using Geewiz.Editor.Host.Extensions;

namespace Geewiz.Editor.Tests;

public sealed class MenuScript : Script
{
    public int Starts, Clicks;
    public UIButton? Last;
    public void StartGame() => Starts++;
    public void Pressed(UIButton button) { Clicks++; Last = button; }
}

sealed class RecordingPainter : IUIPainter
{
    public readonly List<string> Texts = [];
    public int Rects;
    public void Rect(Vector2 min, Vector2 max, Vector4 color, float cornerRadius) => Rects++;
    public void RectOutline(Vector2 min, Vector2 max, Vector4 color, float cornerRadius, float thickness) => Rects++;
    public void Text(Vector2 position, string text, float size, Vector4 color) => Texts.Add(text);
    public Vector2 Measure(string text, float size) => new(text.Length * size * 0.5f, size);
}

/// <summary>Game UI. One class: the UI system keeps the mouse's pressed state between frames.</summary>
public class UITests
{
    static (Scene Scene, Entity Canvas) SceneWithCanvas(float referenceHeight = 1080)
    {
        var scene = new Scene();
        var canvas = new Entity { Name = "Canvas" };
        canvas.Add(new Canvas { ReferenceHeight = referenceHeight });
        scene.Attach(canvas, null);
        return (scene, canvas);
    }

    static T AddElement<T>(Scene scene, Entity parent, string name, T element) where T : UIElement
    {
        var entity = new Entity { Name = name };
        entity.Add(element);
        scene.Attach(entity, parent);
        return element;
    }

    [Fact]
    public void Layout_AnchorsOffsetsAndStretch_ScaledToTheScreen()
    {
        var (scene, canvas) = SceneWithCanvas();
        var corner = AddElement(scene, canvas, "Corner", new UIPanel { Anchor = UIAnchor.TopRight, Offset = new Vector2(-20, 20), Size = new Vector2(100, 50) });
        var middle = AddElement(scene, canvas, "Middle", new UIPanel { Anchor = UIAnchor.Center, Size = new Vector2(200, 100) });
        var fill = AddElement(scene, middle.Entity!, "Fill", new UIText { Anchor = UIAnchor.Stretch, Margin = 10 });

        UISystem.Layout(scene, new Vector2(960, 540)); // half the reference size: everything is half as big

        Assert.Equal((new Vector2(960 - 10 - 50, 10), new Vector2(50, 25)), (corner.ScreenPosition, corner.ScreenSize));
        Assert.Equal((new Vector2(430, 245), new Vector2(100, 50)), (middle.ScreenPosition, middle.ScreenSize));
        Assert.Equal((new Vector2(435, 250), new Vector2(90, 40)), (fill.ScreenPosition, fill.ScreenSize));
    }

    [Fact]
    public void Drawing_WrapsTextToFit_AndSkipsHiddenThings()
    {
        var (scene, canvas) = SceneWithCanvas(500);
        AddElement(scene, canvas, "Message", new UIText { Text = "one two three four", FontSize = 20, Size = new Vector2(100, 200) });
        var hidden = AddElement(scene, canvas, "Hidden", new UIText { Text = "secret" });
        hidden.Enabled = false;
        var painter = new RecordingPainter();

        UISystem.Draw(scene, new Vector2(500, 500), painter);

        Assert.Equal(["one two", "three four"], painter.Texts); // 10 px per letter: 100 px fits up to 10
    }

    [Fact]
    public void Buttons_Click_CallingTheirMethod_AndSettingClicked()
    {
        var (scene, canvas) = SceneWithCanvas();
        var menu = new MenuScript();
        canvas.Add(menu);
        var start = AddElement(scene, canvas, "Start", new UIButton { Size = new Vector2(200, 100), Method = "StartGame" });
        start.Target = canvas;
        var other = AddElement(scene, canvas, "Other", new UIButton { Anchor = UIAnchor.TopLeft, Size = new Vector2(100, 100), Method = "Pressed", Target = canvas });
        var screen = new Vector2(1920, 1080);
        var center = screen / 2;
        UISystem.Reset();

        UISystem.HandlePointer(scene, screen, center, down: false);
        Assert.True(start.Hovered);
        UISystem.HandlePointer(scene, screen, center, down: true);
        Assert.True(start.Pressed);
        UISystem.HandlePointer(scene, screen, center, down: false);

        Assert.True(start.Clicked);
        Assert.Equal(1, menu.Starts);
        Assert.True(Input.PointerOverUI);

        // Press on one button, let go elsewhere: no click.
        UISystem.HandlePointer(scene, screen, new Vector2(50, 50), down: true);
        UISystem.HandlePointer(scene, screen, center, down: false);
        Assert.Equal(0, menu.Clicks);
        UISystem.HandlePointer(scene, screen, new Vector2(50, 50), down: true);
        UISystem.HandlePointer(scene, screen, new Vector2(50, 50), down: false);
        Assert.Same(other, menu.Last);
    }

    [Fact]
    public void Sliders_Drag_AndToggles_Switch_AndScriptsSeeItOnce()
    {
        var (scene, canvas) = SceneWithCanvas();
        var slider = AddElement(scene, canvas, "Volume", new UISlider { Anchor = UIAnchor.TopLeft, Size = new Vector2(1000, 40), Min = 0, Max = 10, Value = 0 });
        var toggle = AddElement(scene, canvas, "Music", new UIToggle { Anchor = UIAnchor.BottomLeft, Size = new Vector2(300, 50) });
        var screen = new Vector2(1920, 1080);
        UISystem.Reset();

        UISystem.HandlePointer(scene, screen, new Vector2(100, 20), down: true);
        UISystem.HandlePointer(scene, screen, new Vector2(750, 20), down: true); // dragged along
        UISystem.HandlePointer(scene, screen, new Vector2(750, 20), down: false);
        Assert.Equal(7.5f, slider.Value, 3);
        Assert.True(slider.Changed);

        UISystem.HandlePointer(scene, screen, new Vector2(20, 1060), down: true);
        UISystem.HandlePointer(scene, screen, new Vector2(20, 1060), down: false);
        Assert.True(toggle.IsOn);

        using var runner = new ScriptRunner(scene);
        runner.Tick(1 / 60f);
        Assert.False(slider.Changed); // cleared once scripts have had their frame
        Assert.False(toggle.Changed);
    }

    [Fact]
    public void ButtonTargets_SaveAsIds()
    {
        var (scene, canvas) = SceneWithCanvas();
        var button = AddElement(scene, canvas, "Go", new UIButton { Method = "StartGame" });
        button.Target = canvas;

        var loaded = SceneFile.Deserialize(SceneFile.Serialize(scene));
        var copy = loaded.All().Single(e => e.Name == "Go").Get<UIButton>()!;
        Assert.Same(loaded.All().Single(e => e.Name == "Canvas"), copy.Target);
        Assert.Equal("StartGame", copy.Method);
    }

    [Fact]
    public void CreateMenu_MakesACanvas_ThenPutsElementsInIt()
    {
        Assert.Contains(SceneCommands.Creators, creator => creator is { Category: "UI", Label: "Canvas" });
        Assert.Contains(SceneCommands.Creators, creator => creator is { Category: "UI", Label: "Button" });
        var editor = new EditorContext();
        new ExtensionHost(editor).LoadBuiltin(typeof(SceneViewPanel).Assembly, "Standard");
        var button = SceneCommands.CreateUI<UIButton>(editor, "Button", new Vector2(320, 80));
        Assert.NotNull(button.Parent!.Get<Canvas>());
        var text = SceneCommands.CreateUI<UIText>(editor, "Text", new Vector2(500, 80)); // the button is selected: inside it
        Assert.Same(button, text.Parent);

        editor.Undo.Undo();
        editor.Undo.Undo(); // the button and its new canvas went in one step
        Assert.DoesNotContain(editor.Scenes.Active.All(), e => e.Get<Canvas>() is not null);
    }

    [Fact]
    public void SettingsMenuTemplate_BuildsBoundVideoGraphicsAndAudioMenus()
    {
        var editor = new EditorContext();
        var canvas = SettingsMenuTemplate.Create(editor);
        var scene = canvas.Scene!;
        var menus = canvas.Children.Select(e => e.Get<UIMenu>()).OfType<UIMenu>().ToList();
        Assert.Equal(["Settings", "Video", "Graphics", "Audio"], menus.Select(m => m.Id));
        Assert.Contains(scene.All(), e => e.Get<UISettingBinding>()?.Setting == GameSetting.RenderScale);
        Assert.Contains(scene.All(), e => e.Get<UISettingBinding>()?.Setting == GameSetting.MasterVolume);
        Assert.All(scene.All().Select(e => e.Get<UIButton>()).OfType<UIButton>(), b => Assert.False(string.IsNullOrWhiteSpace(b.MenuTarget)));
    }

    [Fact]
    public void SettingBinding_SyncsInitialAndInspectorValuesWithTheLiveGame()
    {
        AudioSettings.Current = new AudioSettings { MasterVolume = .35f };
        var scene = new Scene { Name = "Settings" };
        var entity = scene.Create("Master");
        var slider = new UISlider { Value = 1 };
        entity.Add(slider);
        entity.Add(new UISettingBinding { Setting = GameSetting.MasterVolume });
        using var game = new GameSession(scene);

        game.Tick(0);
        Assert.Equal(.35f, slider.Value);
        slider.Value = .8f; // the Inspector changes this same live component during Play
        game.Tick(0);

        Assert.Equal(.8f, Audio.Master);
        Assert.Equal(.8f, AudioSettings.Current.MasterVolume);
    }

    [Fact]
    public void GameView_DrawsTheUI()
    {
        var editor = new EditorContext(graphics: null);
        new ExtensionHost(editor).LoadBuiltin(typeof(SceneViewPanel).Assembly, "Standard");
        SceneCommands.CreateUI<UIText>(editor, "Score", new Vector2(500, 80)).Get<UIText>()!.Text = "Score: 7";
        var gui = new FakeGui();
        editor.Panels.Open("geewiz.game").OnGui(gui);
        Assert.Contains("Score: 7", gui.OverlayTexts);
    }
}
