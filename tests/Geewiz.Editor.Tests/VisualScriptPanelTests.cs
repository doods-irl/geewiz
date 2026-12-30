using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;
using Geewiz.Editor.Host.Extensions;

namespace Geewiz.Editor.Tests;

/// <summary>The visual script editor and the component's Inspector.</summary>
[Collection("Prefabs")]
public sealed class VisualScriptPanelTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("geewiz-graphpanel-").FullName;
    readonly string? _previous = Prefabs.ProjectRoot;
    const string Door = "Assets/Door.graph";
    readonly EditorContext _editor = new();
    readonly VisualScriptPanel _panel;

    public VisualScriptPanelTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "Assets"));
        Prefabs.ProjectRoot = _root;
        VisualGraphs.Clear();
        File.WriteAllText(Path.Combine(_root, Door), VisualGraph.Starter().ToJson());
        new ExtensionHost(_editor).LoadBuiltin(typeof(VisualScriptPanel).Assembly, "Standard");
        _panel = VisualScriptPanel.OpenFile(_editor, Door)!;
        Assert.Null(_panel.Error);
    }

    public void Dispose()
    {
        Prefabs.ProjectRoot = _previous;
        VisualGraphs.Clear();
        Directory.Delete(_root, recursive: true);
    }

    VisualGraph OnDisk => VisualGraph.Parse(File.ReadAllText(Path.Combine(_root, Door)));
    FakeGui Draw(FakeGui? gui = null) { gui ??= new(); _panel.OnGui(gui); return gui; }

    [Fact]
    public void Blocks_CanBeAddedJoinedCopiedAndDeleted_EachUndoable_AndWritten()
    {
        var count = OnDisk.Blocks.Count;
        var start = _panel.AddBlock("event.start", new(13, 27))!;
        Assert.Equal(new Vector2(20, 20), OnDisk.Block(start)!.At);
        var log = _panel.AddBlock("Log", new(300, 20), ("message", "hello"))!;
        Assert.Contains(_panel.Problems, p => p.Block == log && !p.IsError);
        Assert.True(_panel.Connect(start, "then", log, "do"));
        Assert.Empty(_panel.Problems);
        Assert.Contains(OnDisk.Wires, w => w.From == start && w.To == log);
        Draw();
        _panel.Duplicate([start, log]);
        Assert.Equal((count + 4, 2), (OnDisk.Blocks.Count, OnDisk.Wires.Count(w => w.Out == "then" && OnDisk.Block(w.To)!.Type == "Log")));
        _panel.DeleteBlocks([log]);
        Assert.DoesNotContain(OnDisk.Wires, w => w.To == log);
        for (var i = 0; i < 5; i++) _editor.Undo.Undo();
        Assert.Equal(VisualGraph.Starter().Blocks.Count, OnDisk.Blocks.Count);
        for (var i = 0; i < 3; i++) _editor.Undo.Redo();
        Assert.Equal(count + 2, OnDisk.Blocks.Count);
        Assert.Contains(OnDisk.Wires, w => w.From == start && w.To == log);
    }

    [Fact]
    public void OnlyWiresThatMakeSense_CanBeMade()
    {
        var (add, times, vector, frame) = (_panel.AddBlock("Add", default)!, _panel.AddBlock("Multiply", default)!, _panel.AddBlock("MakeVector", default)!, _panel.AddBlock("event.frame", default)!);
        Assert.True(_panel.Connect(add, "result", times, "a"));
        Assert.Contains("itself", _panel.CanConnect(times, "result", add, "a"));
        Assert.Contains("own", _panel.CanConnect(add, "result", add, "a"));
        Assert.Contains("can't go into", _panel.CanConnect(vector, "result", add, "a"));
        Assert.Contains("order", _panel.CanConnect(frame, "then", add, "a"));
        Assert.Null(_panel.CanConnect(add, "result", vector, "x"));
        // One value into an input, one way on from an output; any number of ways in.
        Assert.True(_panel.Connect(vector, "result", _panel.Graph.Blocks.Single(b => b.Type == "Turn").Id, "degrees"));
        Assert.Single(OnDisk.Wires, w => w.In == "degrees");
        var log = _panel.AddBlock("Log", default)!;
        var first = _panel.Graph.Blocks.First(b => b.Type == "event.frame").Id;
        Assert.True(_panel.Connect(frame, "then", log, "do"));
        Assert.True(_panel.Connect(first, "then", log, "do"));
        Assert.Equal(2, OnDisk.Wires.Count(w => w.To == log));
        Assert.Single(OnDisk.Wires, w => w.From == first);
    }

    [Fact]
    public void TheAddMenu_FindsBlocks_AndJoinsThemToWhereTheWireWasDropped()
    {
        // Dropping the end of a wire from the variable's value onto nothing asks what goes there.
        var speed = _panel.Graph.Blocks.Single(b => b.Type == "variable.get");
        Draw();                                                             // (frames)
        var gui = new FakeGui();
        Vector2 At(Vector2 world) => View.WorldToScreen(world);
        var port = At(speed.At + new Vector2(WidthOf(speed.Id), GraphNode.HeaderHeight + GraphNode.RowHeight / 2));
        gui.Interaction = new(true, port, default, true, false, false, 0, KeyModifiers.None) { LeftPressed = true };
        Draw(gui);
        var empty = At(speed.At + new Vector2(60, 400));
        gui.Interaction = new(true, empty, empty - port, true, false, false, 0, KeyModifiers.None);
        Draw(gui);
        gui.Interaction = new(true, empty, default, false, false, false, 0, KeyModifiers.None) { LeftReleased = true };
        gui.ShownPopups.Add("##graphAdd");
        gui.Searches["##graphSearch"] = "round down";
        gui.Click.Add("Round Down");
        Draw(gui);
        var made = Assert.Single(OnDisk.Blocks, b => b.Type == "RoundDown");
        Assert.Contains(OnDisk.Wires, w => w.From == speed.Id && w.To == made.Id && w.In == "value");
        Assert.Equal("Add Round Down", _editor.Undo.NextUndoName);          // one step, wire and all
        _editor.Undo.Undo();
        Assert.Equal(VisualGraph.Starter().Wires.Count, OnDisk.Wires.Count);

        // By category, with the variables by name.
        gui = new FakeGui { Interaction = default };
        gui.Click.Add("Add Block...");
        gui.ShownPopups.Add("##graphAdd");
        gui.OpenMenus.UnionWith(["Variables", "Events", "Components", "Light"]);
        Draw(gui);
        Assert.Contains("Set speed", gui.Drawn);
        Assert.Contains("Every Frame", gui.Drawn);
        Assert.Contains("Set Intensity", gui.Drawn);
    }

    NodeGraphState View => (NodeGraphState)typeof(VisualScriptPanel).GetField("_view", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(_panel)!;
    float WidthOf(string block) => ((List<GraphNode>)typeof(VisualScriptPanel).GetMethod("BuildNodes", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(_panel, [null])!).Single(n => n.Id == block).Width;

    [Fact]
    public void AVariable_CanBeRenamedAndObjectsKeepTheirValue()
    {
        Assert.True(_panel.RenameVariable("speed", "turning speed"));
        var variable = Assert.Single(OnDisk.Variables);
        Assert.Equal(("turning speed", "speed"), (variable.Name, variable.Key));
        Assert.Equal("turning speed", OnDisk.Blocks.Single(b => b.Type == "variable.get").Set["variable"]);
        Assert.Empty(_panel.Problems);
        Assert.Equal("speed", _panel.AddVariable("speed"));                 // free again, but not the same variable
        Assert.Equal(2, OnDisk.Variables.Select(v => v.Key).Distinct().Count());
        Assert.False(_panel.RenameVariable("speed", "turning speed"));
        _panel.DeleteVariable("turning speed");
        Assert.Contains(_panel.Problems, p => p.IsError && p.Message.Contains("turning speed"));
        Draw();
    }

    [Fact]
    public void ABlocksSettings_AreEditedAtTheSide()
    {
        var spawn = _panel.AddBlock("Spawn", default)!;
        var gui = new FakeGui();
        gui.SlotResults["Prefab"] = new(Chosen: "Assets/Prefabs/Crate.prefab");
        Draw(gui);
        Assert.Equal("Crate", OnDisk.Block(spawn)!.Set["prefab"]);
        var wait = _panel.AddBlock("flow.wait", default)!;
        gui = new FakeGui();
        gui.NumberEdits[$"Seconds##{wait}.in.seconds"] = 2.5f;
        Draw(gui);
        Assert.Equal("2.5", OnDisk.Block(wait)!.Set["seconds"]);
        var sequence = _panel.AddBlock("flow.sequence", default)!;
        gui = new FakeGui();
        gui.DropdownChoice["Ways"] = 2;
        Draw(gui);
        Assert.Equal(4, BlockTypes.Shape(OnDisk, OnDisk.Block(sequence)!)!.Outputs.Count);
        foreach (var type in BlockTypes.All.Where(t => !t.Category.Contains('/')))      // every ready-made block's side can be drawn
        {
            _panel.AddBlock(type.Id, default);
            Draw();
        }
    }

    [Fact]
    public void TheInspector_GivesEachObjectItsOwnValues()
    {
        var thing = _editor.Scenes.Active.Create("Thing");
        var script = new VisualScript();
        thing.Add(script);
        _editor.Selection.Select(thing);
        var gui = new FakeGui();
        gui.SlotResults["Graph"] = new(Chosen: Door);
        VisualScriptInspector.Draw(gui, _editor, script, new MemberEditor());
        Assert.Equal(Door, script.graph);
        gui = new FakeGui();
        gui.NumberEdits["Speed##graph.speed"] = 45;
        VisualScriptInspector.Draw(gui, _editor, script, new MemberEditor());
        Assert.Contains("Edit Graph", gui.Drawn);
        Assert.Equal(("speed", "45"), (script.settings.Single().name, script.settings.Single().value));
        _editor.Undo.Undo();
        Assert.Empty(script.settings);
        _editor.Undo.Undo();
        Assert.Equal("", script.graph);
    }

    [Fact]
    public void ACheck_FindsObjectsWhoseGraphHasMistakes()
    {
        Assert.Null(_panel.AddBlock("get:Gone.speed", default));
        _panel.Change("Test", g => g.Add("get:Gone.speed"));
        var thing = new Entity { Name = "Thing" };
        thing.Add(new VisualScript { graph = Door });
        Assert.Contains(ComponentChecks.Problems(thing.Get<VisualScript>()!, new HashSet<string>(), new HashSet<string>()), p => p.Message.Contains("There's no speed on Gone"));
        thing.Get<VisualScript>()!.graph = "";
        Assert.Contains(ComponentChecks.Problems(thing.Get<VisualScript>()!, new HashSet<string>(), new HashSet<string>()), p => p.Message.Contains("no graph"));
    }
}
