using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;
using Geewiz.Editor.Host.Extensions;

namespace Geewiz.Editor.Tests;

/// <summary>The scene flow: reading the project into a graph, the changes made by joining and unjoining, and the Inspector for what is selected.</summary>
public class SceneFlowTests : IDisposable
{
    readonly TempDir _dir = new();
    readonly EditorContext _editor = new();
    readonly string _root;

    public SceneFlowTests()
    {
        _root = ProjectSession.Create("Flow", _dir.Path, asArchive: false);
        _editor.Project.Session = ProjectSession.Open(_root, Path.Combine(_dir.Path, "cache"));
        SceneFlowCache.Invalidate();
    }

    public void Dispose() => _dir.Dispose();

    const string Scenes = "Assets/Scenes/";

    void Save(Scene scene) => SceneFile.Save(scene, Path.Combine(_root, "Assets", "Scenes", scene.Name + SceneFile.Extension));

    Scene Load(string name) => SceneFile.Load(Path.Combine(_root, "Assets", "Scenes", name + SceneFile.Extension));

    static string P(string name) => $"{Scenes}{name}.scene";

    SceneFlowModel Read()
    {
        SceneFlowCache.Invalidate();
        return SceneFlowModel.Read(_editor);
    }

    /// <summary>A menu scene with a canvas, a "Main" menu and an "Options" menu, and a Play and an Options button on Main.</summary>
    Scene TitleWithMenus(out Entity main, out Entity play, out Entity options)
    {
        var title = new Scene { Name = "Title", Kind = SceneKind.Menu };
        var canvas = title.Create("Canvas");
        canvas.Add(new Canvas());
        main = title.Create("Main", canvas);
        main.Add(new UIMenu { Id = "Main", StartVisible = true });
        title.Create("Options", canvas).Add(new UIMenu { Id = "Options" });
        play = title.Create("Play", main);
        play.Add(new UIButton { Text = "Play" });
        options = title.Create("Options Button", main);
        options.Add(new UIButton { Text = "Options", MenuTarget = "Options" });
        return title;
    }

    [Fact]
    public void BackLinksFollowRenameAndDisconnect()
    {
        Save(TitleWithMenus(out var main, out _, out _));
        var model = Read();
        var a = model.Nodes.Single(n => n.Kind == FlowNodeKind.Menu && n.Title == "Options");
        var b = SceneFlowModel.MenuNodeId(P("Title"), main.Id);
        Assert.NotNull(SceneFlowEditor.Connect(_editor, model, Join(a.Id, "back", a.Id, "show")));
        Assert.Null(SceneFlowEditor.Connect(_editor, model, Join(a.Id, "back", b, "show")));
        SceneFlowEditor.RenameMenu(_editor, P("Title"), main.Id, "Home");
        model = Read();
        var link = model.Links.Single(l => l.Kind == FlowLinkKind.MenuBack);
        Assert.Equal("Home", model.Node(link.ToNode)!.Title);
        SceneFlowEditor.Disconnect(_editor, model, link.Id);
        Assert.DoesNotContain(Read().Links, l => l.Kind == FlowLinkKind.MenuBack);
    }

    // ---------------------------------------------------------------- reading

    [Fact]
    public void Model_ReadsScenesAndRealSceneLinks()
    {
        var menu = new Scene { Name = "Title", Kind = SceneKind.Menu };
        menu.Create("Play").Add(new SceneLink { Target = "Level", Via = "Loading", When = SceneLinkTrigger.OnClick });
        Save(menu);
        Save(new Scene { Name = "Loading", Kind = SceneKind.Loading, Loading = new LoadingSettings { Target = "Level" } });
        Save(new Scene { Name = "Level", Kind = SceneKind.World });

        var model = Read();

        Assert.Equal(["Level", "Loading", "Title"], model.Nodes.Where(n => n.Kind == FlowNodeKind.Scene).Select(n => n.Title).Order());
        var link = Assert.Single(model.Links, l => l.Kind == FlowLinkKind.SceneLink);
        Assert.Equal((P("Title"), "next", P("Loading"), "in"), (link.FromNode, link.FromPort, link.ToNode, link.ToPort));
        Assert.Equal(P("Loading"), link.Via);
        Assert.Equal("on click via Loading", link.Label);
        Assert.Contains(model.Links, l => l is { Kind: FlowLinkKind.LoadingPassThrough } && l.FromNode == P("Loading") && l.ToNode == P("Level"));
        Assert.Contains(model.Links, l => l is { Kind: FlowLinkKind.LoadingTarget } && l.FromNode == P("Loading") && l.ToNode == P("Level"));
    }

    [Fact]
    public void Model_ShowsMenusWithButtonsAsPorts_AndWhatEachButtonDoes()
    {
        var title = TitleWithMenus(out _, out var play, out _);
        play.Get<UIButton>()!.TransitionId = "1";
        play.Get<UIButton>()!.LoadingScene = "Loading";
        Save(title);
        Save(new Scene { Name = "Loading", Kind = SceneKind.Loading, Loading = new LoadingSettings { Routes = { ["1"] = "Level" } } });
        Save(new Scene { Name = "Level", Kind = SceneKind.World });

        var model = Read();

        var main = Assert.Single(model.Nodes, n => n is { Kind: FlowNodeKind.Menu, Title: "Main" });
        Assert.Equal(["Play", "Options", "Escape / Back"], main.Outputs.Select(o => o.Label));
        Assert.True(main.StartVisible);
        Assert.Contains(model.Links, l => l.Kind == FlowLinkKind.ButtonMenu && l.FromNode == main.Id && l.ToNode.EndsWith("Options") is false && model.Node(l.ToNode)!.Title == "Options");
        var route = Assert.Single(model.Links, l => l.Kind == FlowLinkKind.ButtonRoute);
        Assert.Equal((P("Loading"), "route 1"), (route.ToNode, route.Label));
        var exit = Assert.Single(model.Links, l => l.Kind == FlowLinkKind.LoadingRoute);
        Assert.Equal((P("Loading"), "route:1", P("Level")), (exit.FromNode, exit.FromPort, exit.ToNode));
        Assert.Contains(model.Links, l => l.Kind == FlowLinkKind.MenuAtStart && l.ToNode == main.Id);
    }

    [Fact]
    public void Model_ButtonsThatLoadASceneDirectly()
    {
        var title = TitleWithMenus(out _, out var play, out _);
        play.Get<UIButton>()!.SceneTarget = "Level";
        play.Get<UIButton>()!.LoadingScene = "Loading";
        Save(title);
        Save(new Scene { Name = "Loading", Kind = SceneKind.Loading });
        Save(new Scene { Name = "Level", Kind = SceneKind.World });

        var model = Read();
        var link = Assert.Single(model.Links, l => l.Kind == FlowLinkKind.ButtonScene);

        Assert.Equal(P("Loading"), link.ToNode);
        Assert.Equal(P("Loading"), link.Via);
        Assert.Contains(model.Links, l => l is { Kind: FlowLinkKind.LoadingPassThrough } && l.FromNode == P("Loading") && l.ToNode == P("Level"));
    }

    [Fact]
    public void Model_ShowsTheConfiguredGameEntrypoint_AndAskForOneWhenThereIsNone()
    {
        Save(new Scene { Name = "Title", Kind = SceneKind.Menu });
        Assert.Contains(Read().Issues, i => i.NodeId == SceneFlowModel.EntryId);

        FlowFiles.SaveStart(_root, P("Title"));
        var model = Read();

        Assert.Equal(P("Title"), model.StartScene);
        Assert.Contains(model.Links, l => l is { Kind: FlowLinkKind.Start, FromNode: SceneFlowModel.EntryId } && l.ToNode == P("Title"));
        Assert.DoesNotContain(model.Issues, i => i.NodeId == SceneFlowModel.EntryId);
    }

    [Fact]
    public void Model_ShowsASceneThatDoesNotExist_AsAnEmptyNodeAndAProblem()
    {
        var title = new Scene { Name = "Title", Kind = SceneKind.Menu };
        title.Create("Go").Add(new SceneLink { Target = "Level 9" });
        Save(title);

        var model = Read();

        var ghost = Assert.Single(model.Nodes, n => n.Kind == FlowNodeKind.Missing);
        Assert.Equal("Level 9", ghost.Title);
        Assert.Contains(model.Issues, i => i.NodeId == ghost.Id);
        Assert.Contains(model.Links, l => l.Broken && l.ToNode == ghost.Id);
    }

    [Fact]
    public void Model_SaysWhichScenesTheGameNeverReaches_AndOpenLoadingRoutes()
    {
        FlowFiles.SaveStart(_root, P("Title"));
        Save(new Scene { Name = "Title", Kind = SceneKind.Menu });
        Save(new Scene { Name = "Lost", Kind = SceneKind.World });
        Save(new Scene { Name = "Loading", Kind = SceneKind.Loading, Loading = new LoadingSettings { Routes = { ["1"] = "" } } });

        var model = Read();

        Assert.Contains(model.Issues, i => i.Message.Contains("Lost") && i.Message.Contains("never reached"));
        Assert.DoesNotContain(model.Issues, i => i.Message.Contains("Title is never"));
        Assert.Contains(model.Issues, i => i.NodeId == P("Loading") && i.Message.Contains("route \"1\""));
    }

    [Fact]
    public void Model_ASceneIsReachedThroughALoadingScreenItIsSentVia()
    {
        FlowFiles.SaveStart(_root, P("Title"));
        var title = new Scene { Name = "Title", Kind = SceneKind.Menu };
        title.Create("Go").Add(new SceneLink { Target = "Level", Via = "Loading" });
        Save(title);
        Save(new Scene { Name = "Level" });
        Save(new Scene { Name = "Loading", Kind = SceneKind.Loading, Loading = new LoadingSettings { Target = "Level" } });

        Assert.Empty(Read().Issues);
    }

    [Fact]
    public void Layout_PutsSceneNodesInColumnsFromTheStartRightwards()
    {
        FlowFiles.SaveStart(_root, P("Title"));
        var title = new Scene { Name = "Title", Kind = SceneKind.Menu };
        title.Create("Go").Add(new SceneLink { Target = "Level" });
        Save(title);
        var level = new Scene { Name = "Level" };
        level.Create("Next").Add(new SceneLink { Target = "Boss" });
        Save(level);
        Save(new Scene { Name = "Boss" });

        var model = Read();
        var places = FlowLayout.Auto(model, _ => (200, 80));

        Assert.True(places[SceneFlowModel.EntryId].X < places[P("Title")].X);
        Assert.True(places[P("Title")].X < places[P("Level")].X);
        Assert.True(places[P("Level")].X < places[P("Boss")].X);
    }

    [Fact]
    public void Layout_NodesInAColumnDoNotOverlap_AndSubmenusFollowTheMenuThatShowsThem()
    {
        FlowFiles.SaveStart(_root, P("Title"));
        Save(TitleWithMenus(out var main, out _, out _));
        var model = Read();
        var places = FlowLayout.Auto(model, _ => (200, 90));

        var column = places.GroupBy(p => p.Value.X).Where(g => g.Count() > 1);
        foreach (var group in column)
        {
            var ys = group.Select(p => p.Value.Y).Order().ToList();
            for (var i = 1; i < ys.Count; i++) Assert.True(ys[i] - ys[i - 1] >= 90);
        }
        var mainNode = SceneFlowModel.MenuNodeId(P("Title"), main.Id);
        var options = model.Nodes.Single(n => n is { Kind: FlowNodeKind.Menu, Title: "Options" }).Id;
        Assert.True(places[mainNode].X < places[options].X);
    }

    [Fact]
    public void Positions_AreKeptInTheProject_WithoutTouchingTheBuildSettings()
    {
        File.WriteAllText(Path.Combine(_root, FlowFiles.BuildFile), "{\n  \"startScene\": \"Assets/Scenes/Title.scene\",\n  \"other\": 7\n}\n");
        FlowFiles.SavePositions(_root, new Dictionary<string, Vector2> { ["a"] = new(10.4f, -20.6f) });
        FlowFiles.SaveStart(_root, P("Level"));

        Assert.Equal(new Vector2(10, -21), FlowFiles.LoadPositions(_root)["a"]);
        var build = File.ReadAllText(Path.Combine(_root, FlowFiles.BuildFile));
        Assert.Contains("\"other\": 7", build);
        Assert.Equal(P("Level"), FlowFiles.LoadStart(_root));
        FlowFiles.SaveStart(_root, null);
        Assert.Null(FlowFiles.LoadStart(_root));
        Assert.Contains("\"other\": 7", File.ReadAllText(Path.Combine(_root, FlowFiles.BuildFile)));
    }

    // ---------------------------------------------------------------- joining

    static GraphConnect Join(string fromNode, string fromPort, string toNode, string toPort = "in") => new(fromNode, fromPort, toNode, toPort);

    [Fact]
    public void Join_GameStartToASceneSetsTheFirstScene()
    {
        Save(new Scene { Name = "Title", Kind = SceneKind.Menu });

        Assert.Null(SceneFlowEditor.Connect(_editor, Read(), Join(SceneFlowModel.EntryId, "start", P("Title"))));

        Assert.Equal(P("Title"), FlowFiles.LoadStart(_root));
    }

    [Fact]
    public void Join_SceneToSceneMakesASceneLink_AndUnjoiningTakesItAwayAgain()
    {
        Save(new Scene { Name = "Title", Kind = SceneKind.Menu });
        Save(new Scene { Name = "Level" });

        Assert.Null(SceneFlowEditor.Connect(_editor, Read(), Join(P("Title"), "next", P("Level"))));

        var link = Assert.Single(Load("Title").All().SelectMany(e => e.Components.OfType<SceneLink>()));
        Assert.Equal(("Level", SceneLinkTrigger.OnStart), (link.Target, link.When));
        var model = Read();
        var made = Assert.Single(model.Links, l => l.Kind == FlowLinkKind.SceneLink);

        SceneFlowEditor.Disconnect(_editor, model, made.Id);

        Assert.Empty(Load("Title").All().SelectMany(e => e.Components.OfType<SceneLink>()));
        Assert.DoesNotContain(Load("Title").All(), e => e.Name == "Go to Level"); // the object made to carry it went too
    }

    [Fact]
    public void Join_AButtonToAMenuOrASceneOrALoadingScreen()
    {
        Save(TitleWithMenus(out _, out var play, out _));
        Save(new Scene { Name = "Level" });
        Save(new Scene { Name = "Loading", Kind = SceneKind.Loading });
        var model = Read();
        var main = model.Nodes.Single(n => n is { Kind: FlowNodeKind.Menu, Title: "Main" });
        var options = model.Nodes.Single(n => n is { Kind: FlowNodeKind.Menu, Title: "Options" });
        var port = SceneFlowModel.ButtonPort(play.Id);

        // To another menu of the scene.
        Assert.Null(SceneFlowEditor.Connect(_editor, model, Join(main.Id, port, options.Id, "show")));
        Assert.Equal("Options", Load("Title").Find(play.Id)!.Get<UIButton>()!.MenuTarget);

        // To a scene: replaces what it did.
        Assert.Null(SceneFlowEditor.Connect(_editor, Read(), Join(main.Id, port, P("Level"))));
        var button = Load("Title").Find(play.Id)!.Get<UIButton>()!;
        Assert.Equal(("", "Level"), (button.MenuTarget, button.SceneTarget));

        // To a loading screen: a fresh route to point at a scene next.
        Assert.Null(SceneFlowEditor.Connect(_editor, Read(), Join(main.Id, port, P("Loading"))));
        button = Load("Title").Find(play.Id)!.Get<UIButton>()!;
        Assert.Equal(("", "1", "Loading"), (button.SceneTarget, button.TransitionId, button.LoadingScene));
        Assert.Equal("", Load("Loading").Loading.Routes["1"]);

        // The route goes to a scene.
        Assert.Null(SceneFlowEditor.Connect(_editor, Read(), Join(P("Loading"), "route:1", P("Level"))));
        Assert.Equal("Level", Load("Loading").Loading.Routes["1"]);
    }

    [Fact]
    public void Join_LoadingScreenTargetAndTheRoutesItsOwnerReuses()
    {
        Save(new Scene { Name = "Loading", Kind = SceneKind.Loading });
        Save(new Scene { Name = "Level" });

        Assert.Null(SceneFlowEditor.Connect(_editor, Read(), Join(P("Loading"), "default", P("Level"))));

        Assert.Equal("Level", Load("Loading").Loading.Target);
        SceneFlowEditor.Disconnect(_editor, Read(), $"default:{P("Loading")}");
        Assert.Null(Load("Loading").Loading.Target);
        Assert.Equal("1", SceneFlowEditor.FreeRoute(null));
        Assert.Equal("3", SceneFlowEditor.FreeRoute(new FlowScene { Path = "x", Name = "x", Routes = new Dictionary<string, string> { ["1"] = "", ["2"] = "" } }));
    }

    [Fact]
    public void Unjoin_ButtonsAndRoutesAndTheGameStart()
    {
        FlowFiles.SaveStart(_root, P("Title"));
        var title = TitleWithMenus(out _, out var play, out var options);
        play.Get<UIButton>()!.SceneTarget = "Level";
        Save(title);
        Save(new Scene { Name = "Level" });
        Save(new Scene { Name = "Loading", Kind = SceneKind.Loading, Loading = new LoadingSettings { Routes = { ["1"] = "Level" } } });

        var model = Read();
        foreach (var kind in new[] { FlowLinkKind.ButtonScene, FlowLinkKind.ButtonMenu })
            SceneFlowEditor.Disconnect(_editor, model, model.Links.Single(l => l.Kind == kind).Id);
        SceneFlowEditor.Disconnect(_editor, model, model.Links.Single(l => l.Kind == FlowLinkKind.LoadingRoute).Id);
        SceneFlowEditor.Disconnect(_editor, model, "start");

        var after = Load("Title");
        Assert.Equal("", after.Find(play.Id)!.Get<UIButton>()!.SceneTarget);
        Assert.Equal("", after.Find(options.Id)!.Get<UIButton>()!.MenuTarget);
        Assert.Equal("", Load("Loading").Loading.Routes["1"]); // the route stays, open
        Assert.Null(FlowFiles.LoadStart(_root));
    }

    [Fact]
    public void Validate_SaysWhyAJoinIsNotAllowed()
    {
        Save(TitleWithMenus(out _, out var play, out _));
        Save(new Scene { Name = "Level" });
        Save(new Scene { Name = "Other", Kind = SceneKind.Menu });
        var other = new Scene { Name = "Other2", Kind = SceneKind.Menu };
        AddMenu(other);
        Save(other);
        var model = Read();
        var main = model.Nodes.Single(n => n is { Kind: FlowNodeKind.Menu, Title: "Main" });
        var foreignMenu = model.Nodes.Single(n => n is { Kind: FlowNodeKind.Menu } && n.ScenePath == P("Other2"));

        GraphPortRef Out(string node, string port) => new(node, port, PortSide.Output);
        GraphPortRef In(string node, string port) => new(node, port, PortSide.Input);

        Assert.Null(SceneFlowEditor.Validate(model, Out(SceneFlowModel.EntryId, "start"), In(P("Level"), "in")));
        Assert.Contains("scene", SceneFlowEditor.Validate(model, Out(SceneFlowModel.EntryId, "start"), In(main.Id, "show"))!);
        Assert.Contains("own scene", SceneFlowEditor.Validate(model, Out(main.Id, SceneFlowModel.ButtonPort(play.Id)), In(foreignMenu.Id, "show"))!);
        Assert.Contains("start menu", SceneFlowEditor.Validate(model, Out(P("Title"), "menu"), In(main.Id, "show"))!);
        Assert.Null(SceneFlowEditor.Validate(model, Out(P("Title"), "next"), In(P("Level"), "in")));
        Assert.Contains("scene", SceneFlowEditor.Validate(model, Out(P("Title"), "next"), In(main.Id, "show"))!);
    }

    void AddMenu(Scene scene)
    {
        var canvas = scene.Create("Canvas");
        canvas.Add(new Canvas());
        scene.Create("Menu", canvas).Add(new UIMenu { Id = "Menu", StartVisible = true });
    }

    [Fact]
    public void Validate_RefusesALinkThatIsAlreadyThere()
    {
        FlowFiles.SaveStart(_root, P("Title"));
        Save(new Scene { Name = "Title", Kind = SceneKind.Menu });

        Assert.Equal("Already linked", SceneFlowEditor.Validate(Read(), new GraphPortRef(SceneFlowModel.EntryId, "start", PortSide.Output), new GraphPortRef(P("Title"), "in", PortSide.Input)));
    }

    // ---------------------------------------------------------------- making things

    [Fact]
    public void Create_ScenesOfEachKind_WithUniqueNames()
    {
        var first = SceneFlowEditor.CreateScene(_editor, SceneKind.World);
        var second = SceneFlowEditor.CreateScene(_editor, SceneKind.World);
        var menu = SceneFlowEditor.CreateScene(_editor, SceneKind.Menu);
        var loading = SceneFlowEditor.CreateScene(_editor, SceneKind.Loading);

        Assert.Equal([P("New Scene"), P("New Scene 2")], [first, second]);
        Assert.Equal(SceneKind.Menu, Load("New Menu").Kind);
        Assert.Contains(Load("New Menu").All(), e => e.Get<UIMenu>() is { StartVisible: true });
        Assert.Equal(SceneKind.Loading, Load("New Loading Screen").Kind);
        Assert.NotEmpty(Load("New Scene").All()); // a game scene has its camera and light
        Assert.Equal(P("New Menu"), menu);
        Assert.Equal(P("New Loading Screen"), loading);
    }

    [Fact]
    public void Create_MenusAndButtons_ShowAtStartOnlyForTheFirstMenu_AndButtonsDoNotOverlap()
    {
        Save(new Scene { Name = "Title", Kind = SceneKind.Menu });

        var first = SceneFlowEditor.AddMenu(_editor, P("Title"), "Menu");
        var second = SceneFlowEditor.AddMenu(_editor, P("Title"), "Menu");
        var a = SceneFlowEditor.AddButton(_editor, P("Title"), first, "A");
        var b = SceneFlowEditor.AddButton(_editor, P("Title"), first, "B");

        var scene = Load("Title");
        Assert.Equal(("Menu", true), (scene.Find(first)!.Get<UIMenu>()!.Id, scene.Find(first)!.Get<UIMenu>()!.StartVisible));
        Assert.Equal(("Menu 2", false), (scene.Find(second)!.Get<UIMenu>()!.Id, scene.Find(second)!.Get<UIMenu>()!.StartVisible));
        Assert.NotEqual(scene.Find(a)!.Get<UIButton>()!.Offset, scene.Find(b)!.Get<UIButton>()!.Offset);
        Assert.Single(scene.All(), e => e.Get<Canvas>() is not null);
    }

    [Fact]
    public void Edit_RenamingAMenuUpdatesTheButtonsThatShowIt_AndShowAtStartMovesBetweenMenus()
    {
        Save(TitleWithMenus(out var main, out _, out var optionsButton));
        var model = Read();
        var optionsMenu = model.Scene(P("Title"))!.Menus.Single(m => m.Id == "Options");

        SceneFlowEditor.RenameMenu(_editor, P("Title"), optionsMenu.EntityId, "Settings");
        SceneFlowEditor.ShowMenuAtStart(_editor, P("Title"), optionsMenu.EntityId);

        var scene = Load("Title");
        Assert.Equal("Settings", scene.Find(optionsButton.Id)!.Get<UIButton>()!.MenuTarget);
        Assert.Equal("Settings", scene.Find(optionsMenu.EntityId)!.Get<UIMenu>()!.Id);
        Assert.True(scene.Find(optionsMenu.EntityId)!.Get<UIMenu>()!.StartVisible);
        Assert.False(scene.Find(main.Id)!.Get<UIMenu>()!.StartVisible);
    }

    [Fact]
    public void Edit_TheOpenSceneIsChangedInMemory_NotUnderneathTheEditor()
    {
        Save(new Scene { Name = "Title", Kind = SceneKind.Menu });
        Save(new Scene { Name = "Level" });
        Assert.True(_editor.Scenes.Open(P("Title")));
        var before = File.ReadAllText(Path.Combine(_root, "Assets", "Scenes", "Title.scene"));

        Assert.Null(SceneFlowEditor.Connect(_editor, Read(), Join(P("Title"), "next", P("Level"))));

        Assert.True(_editor.Scenes.HasUnsavedChanges);
        Assert.Contains(_editor.Scenes.Active.All(), e => e.Components.OfType<SceneLink>().Any());
        Assert.Equal(before, File.ReadAllText(Path.Combine(_root, "Assets", "Scenes", "Title.scene"))); // the file waits for Save
        Assert.Contains(Read().Links, l => l.Kind == FlowLinkKind.SceneLink); // yet the flow already shows it
    }

    [Fact]
    public void Runtime_AButtonWithASceneTargetIsPreloadedAndLoadsThatScene()
    {
        var title = TitleWithMenus(out _, out var play, out _);
        play.Get<UIButton>()!.SceneTarget = "Level";
        play.Get<UIButton>()!.LoadingScene = "Loading";

        Assert.Contains("Level", GameSession.LinkedScenes(title));
        Assert.Contains("Loading", GameSession.LinkedScenes(title));
    }

    // ---------------------------------------------------------------- the panel and the Inspector

    void NewPanel(out EditorPanel panel)
    {
        new ExtensionHost(_editor).LoadBuiltin(typeof(SceneFlowPanel).Assembly, "Standard");
        panel = _editor.Panels.Open("geewiz.sceneFlow");
    }

    [Fact]
    public void Panel_DrawsTheGraphAndItsNodes_AndKeepsWhereNodesAreAcrossFrames()
    {
        FlowFiles.SaveStart(_root, P("Title"));
        Save(new Scene { Name = "Title", Kind = SceneKind.Menu });
        Save(new Scene { Name = "Level" });
        NewPanel(out var panel);

        var gui = new FakeGui();
        panel.OnGui(gui);

        Assert.Contains("##sceneFlowGraph", gui.Canvases);
        Assert.Contains("Title", gui.OverlayTexts);
        Assert.Contains("Game Start", gui.OverlayTexts);
        var saved = FlowFiles.LoadPositions(_root);
        Assert.True(saved.ContainsKey(P("Title")) && saved.ContainsKey(SceneFlowModel.EntryId) && saved.ContainsKey(P("Level")));

        // Another scene appears: what was placed stays where it was.
        Save(new Scene { Name = "Boss" });
        SceneFlowCache.Invalidate();
        panel.OnGui(new FakeGui());
        var after = FlowFiles.LoadPositions(_root);
        Assert.Equal(saved[P("Title")], after[P("Title")]);
        Assert.Equal(saved[P("Level")], after[P("Level")]);
        Assert.True(after.ContainsKey(P("Boss")));
    }

    [Fact]
    public void ThePanelsBar_ListsEveryScene_AndPickingOneShowsItInTheInspector()
    {
        FlowFiles.SaveStart(_root, P("Title"));
        Save(new Scene { Name = "Title", Kind = SceneKind.Menu });
        Save(new Scene { Name = "Level" });
        Save(new Scene { Name = "Wait", Kind = SceneKind.Loading });
        NewPanel(out var panel);
        var gui = new FakeGui();
        panel.OnGui(gui);
        Assert.Equal([("Overview", "Game"), ("Level", "Scenes"), ("Title", "Menus"), ("Wait", "Loading screens")], gui.Navs["scenes"].Select(i => (i.Label, i.Group!)).ToArray());
        Assert.Equal(new FlowItem(null, null), _editor.Selection.Active);     // opened with nothing selected: the flow as a whole

        panel.OnGui(new FakeGui { Pages = { ["scenes"] = "Level" } });
        Assert.Equal(new FlowItem(P("Level"), null), _editor.Selection.Active);
        panel.OnGui(new FakeGui());
        Assert.Equal(new FlowItem(P("Level"), null), _editor.Selection.Active);
        panel.OnGui(new FakeGui { Pages = { ["scenes"] = "Overview" } });
        Assert.Equal(new FlowItem(null, null), _editor.Selection.Active);

        _editor.Selection.Select((object?)null);                              // what is selected elsewhere is left alone after that
        panel.OnGui(new FakeGui());
        Assert.Null(_editor.Selection.Active);
    }

    [Fact]
    public void Panel_NewSceneMakesASceneWhereTheMenuWasOpened()
    {
        Save(new Scene { Name = "Title", Kind = SceneKind.Menu });
        NewPanel(out var panel);
        var gui = new FakeGui();
        gui.Click.Add("New Scene...");
        panel.OnGui(gui);
        Assert.Contains("##flowMenu", gui.OpenedPopups);

        var menu = new FakeGui();
        menu.ShownPopups.Add("##flowMenu");
        menu.Click.Add("New Menu Scene Here");
        panel.OnGui(menu);

        Assert.True(File.Exists(Path.Combine(_root, "Assets", "Scenes", "New Menu.scene")));
        Assert.Contains(P("New Menu"), FlowFiles.LoadPositions(_root).Keys);
    }

    [Fact]
    public void Inspector_ChangesWhenALinkFiresAndWhichLoadingScreenItGoesThrough()
    {
        Save(new Scene { Name = "Title", Kind = SceneKind.Menu });
        Save(new Scene { Name = "Level" });
        Save(new Scene { Name = "Loading", Kind = SceneKind.Loading });
        SceneFlowEditor.Connect(_editor, Read(), Join(P("Title"), "next", P("Level")));
        var link = Assert.Single(Read().Links, l => l.Kind == FlowLinkKind.SceneLink);

        var gui = new FakeGui();
        gui.DropdownChoice["When"] = (int)SceneLinkTrigger.OnTriggerEnter;
        gui.SlotResults["Through"] = new SlotResult(Chosen: P("Loading"));
        new FlowItem(null, link.Id).OnInspectorGui(gui, _editor);

        var saved = Assert.Single(Load("Title").All().SelectMany(e => e.Components.OfType<SceneLink>()));
        Assert.Equal((SceneLinkTrigger.OnTriggerEnter, "Loading"), (saved.When, saved.Via));
    }

    [Fact]
    public void Inspector_ASceneChangesKindAndGetsMenusAndRoutes()
    {
        Save(new Scene { Name = "Level" });
        Save(new Scene { Name = "Loading", Kind = SceneKind.Loading });

        var kind = new FakeGui();
        kind.DropdownChoice["Kind"] = (int)SceneKind.Menu;
        new FlowItem(P("Level"), null).OnInspectorGui(kind, _editor);
        Assert.Equal(SceneKind.Menu, Load("Level").Kind);

        var menu = new FakeGui();
        menu.Click.Add("Add Menu");
        new FlowItem(P("Level"), null).OnInspectorGui(menu, _editor);
        Assert.Contains(Load("Level").All(), e => e.Get<UIMenu>() is not null);

        var route = new FakeGui();
        route.Click.Add("Add Route");
        new FlowItem(P("Loading"), null).OnInspectorGui(route, _editor);
        Assert.True(Load("Loading").Loading.Routes.ContainsKey("1"));
    }

    [Fact]
    public void Inspector_AMenuAddsAndRemovesButtons_AndAMissingSceneCanBeCreated()
    {
        Save(TitleWithMenus(out var main, out var play, out _));
        var menuNode = SceneFlowModel.MenuNodeId(P("Title"), main.Id);

        var add = new FakeGui();
        add.Click.Add("Add Button");
        new FlowItem(menuNode, null).OnInspectorGui(add, _editor);
        Assert.Equal(3, Load("Title").Find(main.Id)!.Children.Count);

        var remove = new FakeGui();
        remove.Click.Add("Remove");
        new FlowItem(menuNode, null).OnInspectorGui(remove, _editor);
        Assert.Null(Load("Title").Find(play.Id)); // the first button's Remove was the one clicked

        var ghostScene = new Scene { Name = "Title2", Kind = SceneKind.Menu };
        ghostScene.Create("Go").Add(new SceneLink { Target = "Nowhere" });
        Save(ghostScene);
        var create = new FakeGui();
        create.Click.Add("Create a Loading Screen");
        new FlowItem("?Nowhere", null).OnInspectorGui(create, _editor);
        Assert.Equal(SceneKind.Loading, Load("Nowhere").Kind);
        Assert.DoesNotContain(Read().Nodes, n => n.Kind == FlowNodeKind.Missing);
    }

    [Fact]
    public void Inspector_WithNothingChosenShowsTheFirstSceneAndTheProblems()
    {
        Save(new Scene { Name = "Title", Kind = SceneKind.Menu });
        var gui = new FakeGui();
        gui.SlotResults["First scene"] = new SlotResult(Chosen: P("Title"));

        new FlowItem(null, null).OnInspectorGui(gui, _editor);

        Assert.Equal(P("Title"), FlowFiles.LoadStart(_root));
    }
}
