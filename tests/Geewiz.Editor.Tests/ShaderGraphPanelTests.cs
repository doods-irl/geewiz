using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;
using Geewiz.Editor.Host.Extensions;

namespace Geewiz.Editor.Tests;

/// <summary>The Shader Graph editor: opening a graph file, adding, joining, copying and deleting nodes, every change written to the file and undoable.</summary>
[Collection("Prefabs")] // Textures.ProjectRoot and Shaders.ProjectRoot are shared
public class ShaderGraphPanelTests : IDisposable
{
    static string Sample => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../samples/SampleProject"));

    readonly string _root = Path.Combine(Path.GetTempPath(), "geewiz-sg-" + Guid.NewGuid().ToString("N"));
    readonly string? _textures = Textures.ProjectRoot, _shaders = Shaders.ProjectRoot;
    const string Shield = "Assets/Shaders/Energy Shield.shadergraph";

    public ShaderGraphPanelTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "Assets", "Shaders"));
        File.Copy(Path.Combine(Sample, Shield), Path.Combine(_root, Shield));
        Textures.ProjectRoot = Shaders.ProjectRoot = _root;
    }

    public void Dispose()
    {
        (Textures.ProjectRoot, Shaders.ProjectRoot) = (_textures, _shaders);
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    static (EditorContext Editor, ShaderGraphPanel Panel) Open()
    {
        var editor = new EditorContext();
        new ExtensionHost(editor).LoadBuiltin(typeof(UniversePanel).Assembly, "Standard");
        var panel = (ShaderGraphPanel)editor.Panels.Open(ShaderGraphPanel.Id)!;
        Assert.True(panel.Load(Shield));
        return (editor, panel);
    }

    ShaderGraph OnDisk => ShaderGraph.Parse(File.ReadAllText(Path.Combine(_root, Shield)));

    [Fact]
    public void TheSampleGraph_Opens_AndCompilesToAShader()
    {
        var (_, panel) = Open();
        Assert.Equal("Energy Shield", panel.Graph.Name);
        Assert.Empty(panel.Problems);
        Assert.Contains("surface {", panel.Code);
        Assert.Contains("Fresnel(", panel.Code);
        Assert.Null(Shaders.Find(Shield)!.Error);
        var gui = new FakeGui();
        panel.OnGui(gui);                                                        // draws, nothing selected: the shader's own settings
        Assert.Contains("Shader", gui.Drawn);
    }

    [Fact]
    public void AddingANode_WritesTheFile_AndUndoTakesItAway()
    {
        var (editor, panel) = Open();
        var count = panel.Graph.Nodes.Count;
        var id = panel.AddNode("Checker", new Vector2(13, 27))!;
        Assert.Equal(new Vector2(20, 20), panel.Graph.Node(id)!.Position);   // snapped to the grid
        Assert.Equal(panel.Selected, id);
        Assert.Equal(count + 1, OnDisk.Nodes.Count);
        Assert.Null(panel.AddNode("Surface", Vector2.Zero));                 // there's one already
        Assert.Null(panel.AddNode("NoSuchNode", Vector2.Zero));

        // Its settings are shown when it is selected.
        var gui = new FakeGui();
        panel.OnGui(gui);
        Assert.Contains("Checkerboard", gui.Drawn);

        editor.Undo.Undo();
        Assert.Equal(count, panel.Graph.Nodes.Count);
        Assert.Equal(count, OnDisk.Nodes.Count);
        editor.Undo.Redo();
        Assert.Equal(count + 1, OnDisk.Nodes.Count);
    }

    [Fact]
    public void JoiningAnInput_ReplacesWhatWasThere_AndLoopsAreRefused()
    {
        var (editor, panel) = Open();
        var color = panel.AddNode("Color", new Vector2(-300, 400))!;
        Assert.True(panel.Connect(color, "rgb", "surface", "color"));
        var into = panel.Graph.Links.Where(l => l.To == "surface" && l.ToPort == "color").ToList();
        Assert.Equal(color, Assert.Single(into).From);                       // the Lerp's link was replaced
        Assert.Equal("Join", editor.Undo.NextUndoName);

        // The Power node feeds the Lerp: the Lerp's output can't go back into the Power.
        Assert.NotNull(panel.CanConnect("mix", "sharp"));
        Assert.False(panel.Connect("mix", "out", "sharp", "b"));
        Assert.NotNull(panel.CanConnect("mix", "mix"));
    }

    [Fact]
    public void DeletingNodes_TakesTheirLinks_AndDuplicatingKeepsTheLinksBetweenThem()
    {
        var (editor, panel) = Open();
        panel.Duplicate(["pan", "noise"]);
        var copies = panel.Graph.Nodes.Where(n => n.Type is "Panner" or "Noise").ToList();
        Assert.Equal(4, copies.Count);
        var copiedPan = copies.Single(n => n.Type == "Panner" && n.Id != "pan");
        Assert.Contains(panel.Graph.Links, l => l.From == copiedPan.Id && panel.Graph.Node(l.To)!.Type == "Noise" && l.To != "noise");

        panel.DeleteNodes(["mix"]);
        Assert.DoesNotContain(panel.Graph.Links, l => l.From == "mix" || l.To == "mix");
        Assert.Null(OnDisk.Node("mix"));
        panel.DeleteNodes(["surface"]);
        Assert.Contains(panel.Problems, p => p.Node is null);                 // no Surface: a problem for the whole graph
        editor.Undo.Undo();
        editor.Undo.Undo();
        Assert.NotNull(panel.Graph.Node("mix"));
        Assert.Empty(panel.Problems);
    }

    [Fact]
    public void ANewGraphFile_IsAStarterThatCompiles()
    {
        var path = ProjectFiles.NewShaderGraph(Path.Combine(_root, "Assets", "Shaders"));
        Assert.EndsWith("New Shader Graph.shadergraph", path);
        var shader = Shaders.Find(Path.GetRelativePath(_root, path).Replace('\\', '/'))!;
        Assert.Null(shader.Error);
        Assert.Equal("New Shader Graph", shader.Name);
    }
}
