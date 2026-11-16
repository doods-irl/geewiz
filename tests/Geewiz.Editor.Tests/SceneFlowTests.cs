using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;
using Geewiz.Editor.Host.Extensions;

namespace Geewiz.Editor.Tests;

public class SceneFlowTests : IDisposable
{
    readonly TempDir _dir = new();
    readonly EditorContext _editor = new();
    readonly string _root;

    public SceneFlowTests()
    {
        _root = ProjectSession.Create("Flow", _dir.Path, asArchive: false);
        _editor.Project.Session = ProjectSession.Open(_root, Path.Combine(_dir.Path, "cache"));
    }

    public void Dispose() => _dir.Dispose();

    void Save(Scene scene)
    {
        var path = Path.Combine(_root, "Assets", "Scenes", scene.Name + SceneFile.Extension);
        SceneFile.Save(scene, path);
    }

    [Fact]
    public void Graph_ReadsTypedNodesAndRealSceneLinkEdges()
    {
        var menu = new Scene { Name = "Title", Kind = SceneKind.Menu };
        menu.Create("Play").Add(new SceneLink { Target = "Level", Via = "Loading", When = SceneLinkTrigger.OnClick });
        Save(menu);
        Save(new Scene { Name = "Loading", Kind = SceneKind.Loading, Loading = new LoadingSettings { Target = "Level" } });
        Save(new Scene { Name = "Level", Kind = SceneKind.World });

        var (nodes, edges) = SceneFlowGraph.Read(_editor);

        Assert.Contains(nodes, node => node is { Name: "Title", Kind: SceneKind.Menu });
        Assert.Contains(nodes, node => node is { Name: "Loading", Kind: SceneKind.Loading });
        Assert.Contains(nodes, node => node is { Name: "Level", Kind: SceneKind.World });
        Assert.Contains(edges, edge => edge is { Source: "Title", Target: "Level", Via: "Loading", Trigger: SceneLinkTrigger.OnClick });
        Assert.Contains(edges, edge => edge is { Source: "Loading", Target: "Level" });
        Assert.True(nodes.Single(node => node.Name == "Title").Position.X < nodes.Single(node => node.Name == "Loading").Position.X);
        Assert.True(nodes.Single(node => node.Name == "Loading").Position.X < nodes.Single(node => node.Name == "Level").Position.X);
    }

    [Fact]
    public void SceneKinds_HaveDistinctLabelsSymbolsTonesAndColors()
    {
        var kinds = Enum.GetValues<SceneKind>();
        Assert.Equal(3, kinds.Select(ScenePresentation.Label).Distinct().Count());
        Assert.Equal(3, kinds.Select(ScenePresentation.Symbol).Distinct().Count());
        Assert.Equal(3, kinds.Select(ScenePresentation.Tone).Distinct().Count());
        Assert.Equal(3, kinds.Select(ScenePresentation.Color).Distinct().Count());
    }

    [Fact]
    public void Graph_CombinesMenusButtonsAndLoadingRouteIds()
    {
        var title = new Scene { Name = "Title", Kind = SceneKind.Menu };
        var canvas = title.Create("Canvas"); canvas.Add(new Canvas());
        var main = title.Create("Main", canvas); main.Add(new UIMenu { Id = "Main", StartVisible = true });
        title.Create("Options", canvas).Add(new UIMenu { Id = "Options" });
        title.Create("Options Button", main).Add(new UIButton { Text = "Options", MenuTarget = "Options" });
        title.Create("Play Button", main).Add(new UIButton { Text = "Play", TransitionId = "1", LoadingScene = "Loading" });
        Save(title);
        Save(new Scene { Name = "Loading", Kind = SceneKind.Loading, Loading = new LoadingSettings { Routes = { ["1"] = "Level" } } });
        Save(new Scene { Name = "Level", Kind = SceneKind.World });

        var (nodes, edges) = SceneFlowGraph.Read(_editor);

        Assert.Contains(nodes, n => n is { Name: "Main", Type: SceneFlowNodeType.Menu });
        Assert.Contains(nodes, n => n is { Name: "Play", Type: SceneFlowNodeType.Button });
        Assert.Contains(edges, e => e is { Id: "1", Target: "Loading" });
        Assert.Contains(edges, e => e is { Id: "1", Source: "Loading", Target: "Level" });
        Assert.Contains(edges, e => e.MenuOnly && e.Target.EndsWith("#menu:Options"));
    }

    [Fact]
    public void Graph_ShowsTheConfiguredGameEntrypoint()
    {
        Save(new Scene { Name = "Title", Kind = SceneKind.Menu });
        new BuildSettings { StartScene = "Assets/Scenes/Title.scene" }.Save(_root);

        var (nodes, edges) = SceneFlowGraph.Read(_editor);

        Assert.Contains(nodes, n => n is { Path: "$entry", Type: SceneFlowNodeType.Entry });
        Assert.Contains(edges, e => e is { Source: "$entry", Target: "Assets/Scenes/Title.scene", Id: "ENTRY" });
    }

    [Fact]
    public void InfiniteNodeCanvas_PansZoomsAndTransformsBothDirections()
    {
        var state = new NodeCanvasState();
        var gui = new FakeGui { Interaction = new CanvasInput(true, new System.Numerics.Vector2(100), new System.Numerics.Vector2(-12, 9), false, false, true, 1, KeyModifiers.None) };
        var node = new NodeCanvasNode("a", "A", new System.Numerics.Vector2(-500, 700));
        NodeCanvas.Draw(gui, "nodes", 200, state, [node], []);
        Assert.NotEqual(new System.Numerics.Vector2(24), state.Pan);
        Assert.True(state.Zoom > 1);
        var world = new System.Numerics.Vector2(-321, 654);
        Assert.True(System.Numerics.Vector2.Distance(world, state.ScreenToWorld(state.WorldToScreen(world))) < .001f);
    }

    [Fact]
    public void InfiniteNodeCanvas_LeftDragOnEmptySpacePansTheView()
    {
        var state = new NodeCanvasState();
        var gui = new FakeGui { Interaction = new CanvasInput(true, new System.Numerics.Vector2(180), new System.Numerics.Vector2(14, -11), true, false, false, 0, KeyModifiers.None) };

        NodeCanvas.Draw(gui, "nodes", 200, state, [new NodeCanvasNode("a", "A", System.Numerics.Vector2.Zero)], []);

        Assert.Equal(new System.Numerics.Vector2(38, 13), state.Pan);
    }

    [Fact]
    public void Panel_AddsARealSceneLinkThroughAChosenLoadingScene()
    {
        Save(new Scene { Name = "Title", Kind = SceneKind.Menu });
        Save(new Scene { Name = "Loading", Kind = SceneKind.Loading });
        Save(new Scene { Name = "Level", Kind = SceneKind.World });
        new ExtensionHost(_editor).LoadBuiltin(typeof(SceneFlowPanel).Assembly, "Standard");
        var panel = _editor.Panels.Open("geewiz.sceneFlow");
        var gui = new FakeGui();
        gui.SlotResults["From"] = new SlotResult(Chosen: "Assets/Scenes/Title.scene");
        gui.SlotResults["To"] = new SlotResult(Chosen: "Assets/Scenes/Level.scene");
        gui.SlotResults["Via"] = new SlotResult(Chosen: "Assets/Scenes/Loading.scene");
        gui.DropdownChoice["When"] = (int)SceneLinkTrigger.OnClick;
        gui.Click.Add("Add Scene Link");

        panel.OnGui(gui);

        var title = SceneFile.Load(Path.Combine(_root, "Assets", "Scenes", "Title.scene"));
        var link = Assert.Single(title.All().SelectMany(entity => entity.Components.OfType<SceneLink>()));
        Assert.Equal(("Level", "Loading", SceneLinkTrigger.OnClick), (link.Target, link.Via, link.When));
        Assert.Contains("##sceneFlowGraph", gui.Canvases);
        Assert.Contains("▣  Title", gui.OverlayLabels);
    }
}
