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
    public int Depth;
    public readonly List<(Vector2 Min,Vector2 Max)> Clips=[];
    public void PushClip(Vector2 min,Vector2 max) { Depth++; Clips.Add((min,max)); }
    public void PopClip() => Depth--;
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

    [Theory]
    [InlineData(UILayoutMode.Vertical,1)]
    [InlineData(UILayoutMode.Horizontal,1)]
    [InlineData(UILayoutMode.Grid,3)]
    public void VirtualRowsReuseControlsAndOnlyBindTheWindow(UILayoutMode mode,int columns)
    {
        UISystem.Reset();
        var (scene,canvas)=SceneWithCanvas(200);
        var screen=new Vector2(400,400);
        var group=AddElement(scene,canvas,"list",new UILayoutGroup { Anchor=UIAnchor.TopLeft, Mode=mode,
            Size=new(100,100),Padding=0,Spacing=0,RowHeight=20,Columns=columns });
        for (int i=0;i<8*columns;i++) AddElement(scene,group.Entity!,"row",new UIButton());
        int binds=0;
        group.SetVirtualItems(30000,(control,i)=> { ((UIButton)control).Text=i.ToString(); binds++; });
        UIButton[] Layout()=>UISystem.Layout(scene,screen).Single().Elements.OfType<UIButton>().ToArray();
        Assert.Equal(6*columns,Layout().Length);
        Assert.Equal("0",Layout()[0].Text);
        Assert.Equal(6*columns,binds);
        group.ScrollOffset=20;
        Assert.Equal(7*columns,Layout().Length);
        Assert.Equal(7*columns,binds);
        group.ScrollOffset=float.MaxValue;
        Assert.Equal("29999",Layout()[^1].Text);
        Assert.Equal(30000/columns*20-100,group.MaxScroll);
        group.SetVirtualItems(0,(_,_)=>Assert.Fail());
        Assert.Empty(Layout());
        Assert.Equal(0,group.ScrollOffset);
    }

    [Fact]
    public void RecycledButtonCannotClickTheNextItem()
    {
        UISystem.Reset();
        var (scene,canvas)=SceneWithCanvas(200);
        var screen=new Vector2(200,200);
        var group=AddElement(scene,canvas,"list",new UILayoutGroup { Anchor=UIAnchor.TopLeft,
            Size=new(100,100),Padding=0,Spacing=0,RowHeight=20 });
        for(int i=0;i<8;i++) AddElement(scene,group.Entity!,"row",new UIButton { Method="StartGame",Target=canvas });
        var script=new MenuScript();
        canvas.Add(script);
        group.SetVirtualItems(100,(row,i)=>((UIButton)row).Text=i.ToString());
        var cursor=new Vector2(5,5);
        UISystem.HandlePointer(scene,screen,cursor,true);
        group.ScrollOffset=160;
        UISystem.HandlePointer(scene,screen,cursor,false);
        Assert.Equal(0,script.Starts);
        UISystem.HandlePointer(scene,screen,cursor,true);
        UISystem.HandlePointer(scene,screen,cursor,false);
        Assert.Equal(1,script.Starts);
    }

    [Fact]
    public void ScrollingClipsControlsAndHandlesWheelFocusAndThumb()
    {
        UISystem.Reset();
        var (scene,canvas)=SceneWithCanvas(200);
        var screen=new Vector2(600,400);
        var list=AddElement(scene,canvas,"List",new UILayoutGroup { Anchor=UIAnchor.TopLeft,Size=new(150,100),
            Padding=0,Spacing=0,Scrollable=true,WheelStep=50 });
        var buttons=Enumerable.Range(0,5).Select(i=>AddElement(scene,list.Entity!,"Item"+i,
            new UIButton { Text="Item"+i,Size=new(100,50) })).ToArray();
        var painter=new RecordingPainter();
        UISystem.Draw(scene,screen,painter);
        Assert.Equal(0,painter.Depth);
        Assert.Contains((Vector2.Zero,new Vector2(276,200)),painter.Clips);
        Assert.DoesNotContain("Item2",painter.Texts);
        Assert.False(buttons[2].Contains(new(20,250)));
        Assert.True(UISystem.HandlePointer(scene,screen,new(20,50),false,-1));
        Assert.Equal(50,list.ScrollOffset);
        Assert.True(buttons[1].Contains(new(20,50)));
        UISystem.Reveal(buttons[4]);
        Assert.Equal(150,list.ScrollOffset);
        UISystem.HandlePointer(scene,screen,new(290,170),true);
        UISystem.HandlePointer(scene,screen,new(290,0),true);
        UISystem.HandlePointer(scene,screen,new(290,0),false);
        Assert.Equal(0,list.ScrollOffset);
        Assert.False(buttons[0].Clicked);
        UISystem.Reset();
    }

    [Fact]
    public void NestedScrollHandsOffAtEdgesAndHorizontalListsClip()
    {
        UISystem.Reset();
        var (scene,canvas)=SceneWithCanvas(200);
        var screen=new Vector2(300,200);
        var outer=AddElement(scene,canvas,"outer",new UILayoutGroup { Anchor=UIAnchor.TopLeft,Size=new(150,100),
            Padding=0,Spacing=0,Scrollable=true });
        var row=AddElement(scene,outer.Entity!,"inner",new UILayoutGroup { Mode=UILayoutMode.Horizontal,
            Size=new(100,150),Padding=0,Spacing=0,Scrollable=true });
        AddElement(scene,row.Entity!,"a",new UIButton { Size=new(120,50) });
        var b=AddElement(scene,row.Entity!,"b",new UIButton { Size=new(120,50) });
        UISystem.HandlePointer(scene,screen,new(20,50),false,0,-4);
        Assert.Equal(102,row.ScrollOffset);
        Assert.False(b.Contains(new(40,115)));
        Assert.Equal(0,outer.ScrollOffset);
        UISystem.HandlePointer(scene,screen,new(20,50),false,-1);
        Assert.Equal(48,outer.ScrollOffset);
        row.Scrollable=false;
        row.ClipChildren=true;
        UISystem.Layout(scene,screen);
        Assert.Equal(0,row.ScrollOffset);
        Assert.False(b.Contains(new(155,40)));
        UISystem.Reset();
    }

    [Fact]
    public void ContainersScaleNestAndReflowWithoutChangingAuthoredSizes()
    {
        var (scene,canvas)=SceneWithCanvas(500);
        var group=AddElement(scene,canvas,"menu",new UILayoutGroup { Anchor=UIAnchor.TopLeft,Size=new(300,200),Padding=10,Spacing=10 });
        var a=AddElement(scene,group.Entity!,"a",new UIButton { Size=new(60,30) });
        var b=AddElement(scene,group.Entity!,"b",new UILayoutGroup { Mode=UILayoutMode.Grid,Size=new(70,80),Columns=2,Padding=0,Spacing=0 });
        AddElement(scene,b.Entity!,"one",new UIText());
        var two=AddElement(scene,b.Entity!,"two",new UIButton());
        void Layout()=>UISystem.Layout(scene,new(1200,1000));
        Layout();
        Assert.Equal(new Vector2(300,100),two.ScreenPosition);
        Assert.True(two.Contains(new(320,110)));
        Assert.Equal(new Vector2(60,30),a.Size);
        group.Mode=UILayoutMode.Horizontal;
        group.EqualSize=true;
        Layout();
        Assert.Equal(new Vector2(310,20),b.ScreenPosition);
        a.Enabled=false;
        Layout();
        Assert.Equal(new Vector2(20,20),b.ScreenPosition);
        Assert.Equal(new Vector2(560,360),b.ScreenSize);
        using var dir=new TempDir();
        var file=Path.Combine(dir.Path,"containers.scene");
        SceneFile.Save(scene,file);
        var saved=SceneFile.Load(file);
        Assert.Equal(2,saved.Active<UILayoutGroup>().Count());
        UISystem.Layout(saved,new(1200,1000));
        Assert.Equal(two.ScreenPosition,saved.All().Single(e=>e.Name=="two").Get<UIButton>()!.ScreenPosition);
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
        Assert.Equal(["Settings", "Video", "Graphics", "Audio", "Subtitles", "Controls"], menus.Select(m => m.Id));
        Assert.Contains(scene.All(), e => e.Get<UISettingBinding>()?.Setting == GameSetting.RenderScale);
        Assert.Contains(scene.All(), e => e.Get<UISettingBinding>()?.Setting == GameSetting.MasterVolume);
        Assert.All(scene.All().Select(e => e.Get<UIButton>()).OfType<UIButton>().Where(b => b.Entity!.Get<ResetControls>() is null), b => Assert.False(string.IsNullOrWhiteSpace(b.MenuTarget)));
        // Each button has a place of its own.
        var buttons = menus[0].Entity!.Children.Select(e => e.Get<UIButton>()).OfType<UIButton>().Select(b => b.Offset.Y).ToList();
        Assert.Equal(5, buttons.Distinct().Count());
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
