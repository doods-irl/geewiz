using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>Moving around menus with a gamepad or the keyboard.</summary>
[Collection("Input")] // Input.Settings and the focus are shared
public class UINavigationTests : IDisposable
{
    static readonly Vector2 Screen1080 = new(1920, 1080);

    readonly InputSettings _previous = Input.Settings;
    readonly Scene _scene = new();
    readonly Entity _menu;
    readonly Entity _canvas;

    public UINavigationTests()
    {
        Input.Settings = new InputSettings();
        Input.Reset();
        UISystem.Reset();
        _canvas = new Entity { Name = "Canvas" };
        _canvas.Add(new Canvas());
        _scene.Attach(_canvas, null);
        _menu = new Entity { Name = "Main" };
        _menu.Add(new UIMenu { Id = "Main", StartVisible = true });
        _scene.Attach(_menu, _canvas);
    }

    public void Dispose()
    {
        Input.Settings = _previous;
        Input.Reset();
        UISystem.Reset();
    }

    T Add<T>(string name, T element, Entity? parent = null) where T : UIElement
    {
        var entity = new Entity { Name = name };
        entity.Add(element);
        _scene.Attach(entity, parent ?? _menu);
        return element;
    }

    /// <summary>Three buttons down the middle: Play, Options, Quit.</summary>
    (UIButton Play, UIButton Options, UIButton Quit) Column() => (
        Add("Play", new UIButton { Text = "Play", Anchor = UIAnchor.Center, Offset = new Vector2(0, -100), Size = new Vector2(300, 80) }),
        Add("Options", new UIButton { Text = "Options", Anchor = UIAnchor.Center, Offset = new Vector2(0, 0), Size = new Vector2(300, 80) }),
        Add("Quit", new UIButton { Text = "Quit", Anchor = UIAnchor.Center, Offset = new Vector2(0, 100), Size = new Vector2(300, 80) }));

    /// <summary>One frame of input, then the UI's turn: <paramref name="held"/> controls down.</summary>
    void Frame(float dt = 0.016f, params string[] held) => Frame(dt, null, held);

    void Frame(float dt, Action<InputFrame>? more, params string[] held)
    {
        var frame = new InputFrame();
        foreach (var control in held) frame.Values[control] = 1;
        more?.Invoke(frame);
        Input.Update(frame);
        UISystem.HandlePointer(_scene, Screen1080, null, down: false);
        UINavigation.Update(_scene, Screen1080, dt);
    }

    void Press(params string[] controls)
    {
        Frame();                       // let go first
        Frame(0.016f, controls);
        Frame();
    }

    // ---------------------------------------------------------------- moving

    [Fact]
    public void TheFirstPress_OnlyShowsWhereYouAre()
    {
        var (play, _, _) = Column();
        Frame();
        Assert.Null(UINavigation.Focused);

        Press("Gamepad DPad Down");

        Assert.Same(play, UINavigation.Focused);
    }

    [Fact]
    public void TheDPad_MovesToTheNearestButtonThatWay()
    {
        var (play, options, quit) = Column();
        Press("Gamepad DPad Down");
        Press("Gamepad DPad Down");
        Assert.Same(options, UINavigation.Focused);
        Press("Gamepad DPad Down");
        Assert.Same(quit, UINavigation.Focused);
        Press("Gamepad DPad Down");
        Assert.Same(quit, UINavigation.Focused); // the end: no wrapping
        Press("Gamepad DPad Up");
        Press("Gamepad DPad Up");
        Assert.Same(play, UINavigation.Focused);
    }

    [Fact]
    public void ArrowKeys_AndTheLeftStick_DoTheSame()
    {
        var (play, options, quit) = Column();
        Press("Down");
        Press("Down");
        Assert.Same(options, UINavigation.Focused);

        Frame();
        Frame(0.016f, f => f.Vectors["Gamepad Left Stick"] = new Vector2(0, -0.9f)); // down
        Assert.Same(quit, UINavigation.Focused);
        Frame(0.016f, f => f.Vectors["Gamepad Left Stick"] = new Vector2(0.2f, 0.3f)); // a small push is nothing
        Assert.Same(quit, UINavigation.Focused);
    }

    [Fact]
    public void AGrid_GoesToTheOneBesideAndNotTheOneDiagonal()
    {
        var left = Add("Left", new UIButton { Anchor = UIAnchor.Center, Offset = new Vector2(-200, 0), Size = new Vector2(150, 80) });
        var right = Add("Right", new UIButton { Anchor = UIAnchor.Center, Offset = new Vector2(200, 0), Size = new Vector2(150, 80) });
        var below = Add("Below", new UIButton { Anchor = UIAnchor.Center, Offset = new Vector2(-190, 150), Size = new Vector2(150, 80) });
        Press("Right"); // shows the first
        Assert.Same(left, UINavigation.Focused);

        Press("Right");
        Assert.Same(right, UINavigation.Focused);
        Press("Left");
        Press("Down");
        Assert.Same(below, UINavigation.Focused);
    }

    [Fact]
    public void HoldingADirection_PausesThenRepeats()
    {
        var (play, options, quit) = Column();
        Press("Down"); // shows Play
        Frame();
        Frame(0.016f, "Down");                  // moves at once
        Assert.Same(options, UINavigation.Focused);
        Frame(0.2f, "Down");                    // not yet
        Assert.Same(options, UINavigation.Focused);
        Frame(0.3f, "Down");                    // 0.5 s: repeating
        Assert.Same(quit, UINavigation.Focused);
    }

    [Fact]
    public void Tab_GoesRound_ShiftTabBack()
    {
        var (play, options, quit) = Column();
        Press("Tab");
        Assert.Same(play, UINavigation.Focused);
        Press("Tab");
        Assert.Same(options, UINavigation.Focused);
        Press("Tab"); Press("Tab");
        Assert.Same(play, UINavigation.Focused);   // wrapped
        Press("Tab", "Shift");
        Assert.Same(quit, UINavigation.Focused);
    }

    // ---------------------------------------------------------------- pressing

    [Fact]
    public void A_PressesTheButton_LikeAClick()
    {
        var script = new MenuScript();
        _menu.Add(script);
        var (play, _, _) = Column();
        play.Method = "StartGame";
        play.Target = _menu;
        Press("Gamepad DPad Down");
        Assert.Equal(0, script.Starts);

        Press("Gamepad A");

        Assert.Equal(1, script.Starts);
    }

    [Fact]
    public void TheFirstA_DoesNotPressWhatItJustShowed()
    {
        var script = new MenuScript();
        _menu.Add(script);
        var (play, _, _) = Column();
        play.Method = "StartGame";
        play.Target = _menu;

        Press("Gamepad A"); // nothing was highlighted yet

        Assert.Equal(0, script.Starts);
        Assert.Same(play, UINavigation.Focused);
    }

    [Fact]
    public void A_SwitchesAToggle_AndLeftRightNudgeASlider()
    {
        var toggle = Add("Fullscreen", new UIToggle { Anchor = UIAnchor.Center, Offset = new Vector2(0, 0), Size = new Vector2(300, 50) });
        var slider = Add("Volume", new UISlider { Anchor = UIAnchor.Center, Offset = new Vector2(0, 100), Size = new Vector2(300, 30), Value = 0.5f });
        Press("Down");
        Press("Gamepad A");
        Assert.True(toggle.IsOn);
        Assert.True(toggle.Changed);

        Press("Down");
        Assert.Same(slider, UINavigation.Focused);
        Press("Right");
        Assert.Equal(0.55f, slider.Value, 3);
        Press("Gamepad DPad Left"); Press("Gamepad DPad Left");
        Assert.Equal(0.45f, slider.Value, 3);
        Assert.Same(slider, UINavigation.Focused); // left and right don't leave it
        Press("Up");
        Assert.Same(toggle, UINavigation.Focused);
    }

    [Fact]
    public void ASlider_StopsAtItsEnds()
    {
        var slider = Add("Volume", new UISlider { Anchor = UIAnchor.Center, Size = new Vector2(300, 30), Value = 0.98f });
        Press("Down");
        Press("Right");
        Assert.Equal(1f, slider.Value);
        Press("Right");
        Assert.Equal(1f, slider.Value);
    }

    [Fact]
    public void ADisabledButton_IsSkipped()
    {
        var (play, options, quit) = Column();
        options.Interactable = false;
        Press("Down");
        Press("Down");
        Assert.Same(quit, UINavigation.Focused);
    }

    // ---------------------------------------------------------------- menus

    [Fact]
    public void B_GoesBackToTheBackMenu()
    {
        _menu.Get<UIMenu>()!.BackMenu = "";
        var options = new Entity { Name = "Options" };
        options.Add(new UIMenu { Id = "Options", BackMenu = "Main" });
        _scene.Attach(options, _canvas);
        Column();
        UIMenu.Start(_scene);
        UIMenu.Show(_scene, "Options");
        Add("Volume", new UISlider { Anchor = UIAnchor.Center, Size = new Vector2(300, 30) }, options);

        Press("Gamepad B");
        Assert.True(_menu.Active);
        Assert.False(options.Active);

        Press("Gamepad B"); // Main has no back: nothing happens
        Assert.True(_menu.Active);
    }

    [Fact]
    public void ANewMenu_GetsTheHighlightAtItsFirstControl()
    {
        var (play, options, _) = Column();
        options.MenuTarget = "Settings";
        var settings = new Entity { Name = "Settings" };
        settings.Add(new UIMenu { Id = "Settings" });
        _scene.Attach(settings, _canvas);
        var volume = Add("Volume", new UISlider { Anchor = UIAnchor.Center, Size = new Vector2(300, 30) }, settings);
        UIMenu.Start(_scene);

        Press("Down");   // Play
        Press("Down");   // Options
        Press("Gamepad A"); // opens Settings
        Frame();

        Assert.Same(volume, UINavigation.Focused);
    }

    [Fact]
    public void AMenuThatIsNotNavigable_IsLeftAlone()
    {
        _menu.Get<UIMenu>()!.Navigable = false;
        Column();
        Press("Down");
        Assert.Null(UINavigation.Focused);
        Assert.False(UINavigation.IsActive(_scene));
    }

    [Fact]
    public void WithoutAMenu_NothingMoves()
    {
        var scene = new Scene();
        var canvas = new Entity { Name = "Canvas" };
        canvas.Add(new Canvas());
        scene.Attach(canvas, null);
        var hud = new Entity { Name = "Fire Button" };
        hud.Add(new UIButton { Anchor = UIAnchor.Center });
        scene.Attach(hud, canvas);

        Input.Update(new InputFrame());
        var frame = new InputFrame();
        frame.Values["Gamepad DPad Down"] = 1;
        Input.Update(frame);
        UINavigation.Update(scene, Screen1080, 0.016f);

        Assert.Null(UINavigation.Focused);
        Assert.False(UINavigation.IsActive(scene));
    }

    [Fact]
    public void ButtonsOutsideAnyMenu_AreReachedWhileAMenuShows()
    {
        var (play, _, _) = Column();
        var hud = new Entity { Name = "Title Canvas" };
        hud.Add(new Canvas());
        _scene.Attach(hud, null);
        var start = Add("Start", new UIButton { Anchor = UIAnchor.Bottom, Offset = new Vector2(0, -50), Size = new Vector2(300, 80) }, hud);

        Press("Up");   // shows the first
        for (var i = 0; i < 4; i++) Press("Down");

        Assert.Same(start, UINavigation.Focused); // below Quit, in another canvas
    }

    [Fact]
    public void OnlyTheShowingMenusControlsAreReached()
    {
        var (play, _, _) = Column();
        var other = new Entity { Name = "Other" };
        other.Add(new UIMenu { Id = "Other" });
        _scene.Attach(other, _canvas);
        var hidden = Add("Hidden", new UIButton { Anchor = UIAnchor.Center, Offset = new Vector2(0, 200) }, other);
        UIMenu.Start(_scene);

        for (var i = 0; i < 6; i++) Press("Down");

        Assert.NotSame(hidden, UINavigation.Focused);
        Assert.NotNull(UINavigation.Focused);
    }

    // ---------------------------------------------------------------- the mouse

    [Fact]
    public void MovingTheMouse_HidesTheHighlight_AndTheNextPressBringsItBack()
    {
        var (play, options, _) = Column();
        Press("Down"); Press("Down");
        Assert.Same(options, UINavigation.Focused);

        Frame(0.016f, f => f.Vectors["Mouse Delta"] = new Vector2(30, 0));
        Assert.Null(UINavigation.Focused);

        Press("Down"); // shows it where it was, without moving
        Assert.Same(options, UINavigation.Focused);
    }

    [Fact]
    public void TheHighlightedButton_ShowsAsHovered_AndIsDrawnWithARing()
    {
        var (play, _, _) = Column();
        var before = new RecordingPainter();
        UISystem.Draw(_scene, Screen1080, before);

        Press("Down");
        Assert.True(play.Hovered);
        var after = new RecordingPainter();
        UISystem.Draw(_scene, Screen1080, after);

        Assert.Equal(before.Rects + 1, after.Rects);
    }

    [Fact]
    public void ScriptsCanChooseWhereItStarts()
    {
        var (play, options, _) = Column();
        UINavigation.Focus(options);

        Press("Down"); // shows it
        Assert.Same(options, UINavigation.Focused);
    }

    [Fact]
    public void TheMap_ShowsWhereEachDirectionGoes_TheDeadEnds_AndTheFirstControl()
    {
        var (play, options, quit) = Column();
        var volume = Add("Volume", new UISlider { Anchor = UIAnchor.Center, Offset = new Vector2(0, 200), Size = new Vector2(300, 30) });
        var map = UINavigation.Map(_scene, Screen1080);
        UIElement? Go(UIElement from, NavigationDirection way) => map.Links.Single(l => l.From == from && l.Direction == way).To;
        Assert.Same(play, map.First);
        Assert.Same(options, Go(play, NavigationDirection.Down));
        Assert.Same(play, Go(options, NavigationDirection.Up));
        Assert.Same(volume, Go(quit, NavigationDirection.Down));
        Assert.Null(Go(play, NavigationDirection.Up));                        // a dead end at the top
        Assert.Null(Go(play, NavigationDirection.Left));
        Assert.True(map.Links.Single(l => l.From == volume && l.Direction == NavigationDirection.Left).Nudges);
        Assert.Empty(map.Unreachable);
    }

    [Fact]
    public void WithoutANavigableMenu_ThereIsNoMap()
    {
        _menu.Get<UIMenu>()!.Navigable = false;
        Column();
        Assert.Empty(UINavigation.Map(_scene, Screen1080).Links);
    }
}
