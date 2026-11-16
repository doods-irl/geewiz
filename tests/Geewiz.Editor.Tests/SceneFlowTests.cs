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
