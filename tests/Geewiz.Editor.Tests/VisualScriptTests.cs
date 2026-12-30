using System.Numerics;
using Geewiz.Editor.Builtins;

namespace Geewiz.Editor.Tests;

/// <summary>Visual scripts: graphs of blocks, run by real games.</summary>
[Collection("Prefabs")] // ScriptTypes, Prefabs.ProjectRoot and SavedGame.Folder are shared
public sealed class VisualScriptTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("geewiz-graphs-").FullName;
    readonly string? _previous = Prefabs.ProjectRoot;
    readonly long _logged = Logged() is { Count: > 0 } all ? all[^1].Id : -1;

    static List<Core.LogEntry> Logged() { var all = new List<Core.LogEntry>(); Core.Log.CopyTo(all); return all; }

    /// <summary>What this test's graphs complained of (other tests write to the same log).</summary>
    List<string> _errors => [.. Logged().Where(e => e.Id > _logged && e.Level == Core.LogLevel.Error && e.Message.StartsWith("Test", StringComparison.Ordinal)).Select(e => e.Message)];
    GameSession? _session;

    public VisualScriptTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "Assets", "Prefabs"));
        Prefabs.ProjectRoot = _root;
        SavedGame.Folder = Path.Combine(_root, "Saves");
        VisualGraphs.Clear();
        ScriptTypes.Set([typeof(GraphHelper)]);
    }

    public void Dispose()
    {
        _session?.Dispose();
        SavedGame.DefaultFolder();
        ScriptTypes.Set([]);
        Prefabs.ProjectRoot = _previous;
        VisualGraphs.Clear();
        Directory.Delete(_root, recursive: true);
    }

    string Write(string name, VisualGraph graph)
    {
        var path = $"Assets/{name}.graph";
        File.WriteAllText(Path.Combine(_root, path), graph.ToJson());
        VisualGraphs.Changed(path);
        return path;
    }

    static VisualGraph Graph(params (string Name, VariableKind Kind, string Value)[] variables)
    {
        var graph = new VisualGraph();
        foreach (var (name, kind, value) in variables) graph.Variables.Add(new() { Name = name, Kind = kind, Value = value });
        return graph;
    }

    /// <summary>A chain of blocks one after another: each block's first way on to the next's Do.</summary>
    static void Chain(VisualGraph graph, params GraphBlock[] blocks)
    {
        for (var i = 0; i + 1 < blocks.Length; i++) graph.Join(blocks[i], BlockTypes.Shape(graph, blocks[i])!.Outputs[0].Id, blocks[i + 1], "do");
    }

    static GraphBlock AddTo(VisualGraph graph, string variable, string amount = "1") => graph.Add("variable.add", 0, 0, ("variable", variable), ("amount", amount));

    VisualScript Run(VisualGraph graph, Action<Scene, Entity>? more = null, int frames = 1)
    {
        var scene = new Scene { Name = "Test" };
        var on = scene.Create("Thing");
        on.Add(new VisualScript { graph = Write("Test", graph) });
        more?.Invoke(scene, on);
        return Play(scene, frames);
    }

    VisualScript Play(Scene scene, int frames = 1)
    {
        _session?.Dispose();
        _session = new GameSession(SceneFile.Copy(scene), projectRoot: _root);
        Tick(frames);
        return Get("Thing").Get<VisualScript>()!;
    }

    void Tick(int frames = 1, float seconds = 0.1f) { for (var i = 0; i < frames; i++) _session!.Tick(seconds); }
    Entity Get(string name) => _session!.Scene.All().Single(e => e.Name == name);

    [Fact]
    public void EveryReadyMadeBlock_HasItsOwnName_AndMakesSense()
    {
        var all = BlockTypes.All;
        Assert.Equal(all.Count, all.Select(b => b.Id).Distinct().Count());
        foreach (var type in all)
        {
            var ports = type.Shape(new(), new() { Type = type.Id });
            Assert.False(string.IsNullOrWhiteSpace(type.Title), type.Id);
            Assert.True(ports.Inputs.Select(p => p.Id).Distinct().Count() == ports.Inputs.Count, type.Id + " inputs");
            Assert.True(ports.Outputs.Select(p => p.Id).Distinct().Count() == ports.Outputs.Count, type.Id + " outputs");
            Assert.True(type.Kind is BlockKind.Event or BlockKind.Note || type.Run is not null || type.Read is not null, type.Id);
            foreach (var port in ports.Inputs.Where(p => !p.IsFlow && !BlockFields.IsThing(p.Type!) && !BlockFields.IsList(p.Type!))) BlockValues.Parse(port.Default, port.Type!);   // (throws for one that can't be)
        }
        // No two in one menu read the same.
        Assert.Empty(all.Where(b => !b.Category.Contains('/')).GroupBy(b => (b.Category, b.Title)).Where(g => g.Count() > 1).Select(g => g.Key));
    }

    [Fact]
    public void TheStarter_TurnsItsObject_AtASpeedEachObjectCanHave()
    {
        var graph = VisualGraph.Starter();
        Assert.Empty(VisualProgram.Compile(graph).Problems);
        var scene = new Scene();
        var path = Write("Test", graph);
        scene.Create("Thing").Add(new VisualScript { graph = path });
        scene.Create("Fast").Add(new VisualScript { graph = path, settings = [new() { name = "speed", value = "180" }] });
        Play(scene, 10);
        Assert.Equal(90, Get("Thing").Transform.Rotation.Y, 1);
        Assert.Equal(180, Get("Fast").Transform.Rotation.Y, 1);
        Assert.Empty(_errors);
    }

    [Fact]
    public void ChoicesSequencesAndLoops_GoTheRightWay()
    {
        var g = Graph(("n", VariableKind.Number, "0"), ("yes", VariableKind.Number, "0"), ("no", VariableKind.Number, "0"), ("after", VariableKind.Number, "0"), ("sum", VariableKind.Number, "0"), ("left", VariableKind.Number, "10"), ("words", VariableKind.Text, ""));
        var start = g.Add("event.start");
        var sequence = g.Add("flow.sequence", 0, 0, ("ways", "4"));
        Chain(g, start, sequence);
        // 1: five times, yes when the number is over 2.
        var repeat = g.Add("flow.loop.repeat", 0, 0, ("times", "5"));
        var greater = g.Add("IsGreater", 0, 0, ("b", "2"));
        var choice = g.Add("flow.if");
        g.Join(sequence, "way1", repeat, "do");
        g.Join(repeat, "each", choice, "do");
        g.Join(repeat, "number", greater, "a");
        g.Join(greater, "result", choice, "condition");
        g.Join(choice, "yes", AddTo(g, "yes"), "do");
        g.Join(choice, "no", AddTo(g, "no"), "do");
        g.Join(repeat, "done", AddTo(g, "after"), "do");
        // 2: a loop in a loop, the inner one stopped at 2.
        var (outer, inner, stop, same, when) = (g.Add("flow.loop.repeat", 0, 0, ("times", "3")), g.Add("flow.loop.repeat", 0, 0, ("times", "100")), g.Add("flow.break"), g.Add("IsSame", 0, 0, ("b", "2")), g.Add("flow.if"));
        g.Join(sequence, "way2", outer, "do");
        g.Join(outer, "each", inner, "do");
        g.Join(inner, "each", when, "do");
        g.Join(inner, "number", same, "a");
        g.Join(same, "result", when, "condition");
        g.Join(when, "yes", stop, "do");
        g.Join(when, "no", AddTo(g, "sum"), "do");
        g.Join(inner, "done", AddTo(g, "sum", "100"), "do");
        // 3: while.
        var (loop, over, left) = (g.Add("flow.loop.while"), g.Add("IsGreater", 0, 0, ("b", "3")), g.Add("variable.get", 0, 0, ("variable", "left")));
        g.Join(sequence, "way3", loop, "do");
        g.Join(left, "value", over, "a");
        g.Join(over, "result", loop, "condition");
        g.Join(loop, "each", AddTo(g, "left", "-1"), "do");
        // 4: a switch on words, in any case.
        var (pick, set) = (g.Add("flow.switch", 0, 0, ("cases", "red, green"), ("value", "GREEN")), g.Add("variable.set", 0, 0, ("variable", "words"), ("value", "went green")));
        g.Join(sequence, "way4", pick, "do");
        g.Join(pick, "=green", set, "do");
        var script = Run(g);
        Assert.Empty(_errors);
        Assert.Equal((2f, 3f, 1f), (script.Get("yes", 0f), script.Get("no", 0f), script.Get("after", 0f)));
        Assert.Equal(3 * 2 + 300, script.Get("sum", 0f));
        Assert.Equal(3, script.Get("left", 0f));
        Assert.Equal("went green", script.Get("words", ""));
    }

    [Fact]
    public void AWait_HoldsUpOnlyItsOwnLine_EvenInALoop()
    {
        var g = Graph(("n", VariableKind.Number, "0"), ("frames", VariableKind.Number, "0"), ("done", VariableKind.Number, "0"));
        var repeat = g.Add("flow.loop.repeat", 0, 0, ("times", "3"));
        Chain(g, g.Add("event.start"), repeat);
        Chain(g, repeat, g.Add("flow.wait", 0, 0, ("seconds", "0.95")), AddTo(g, "n"));
        g.Join(repeat, "done", AddTo(g, "done"), "do");
        Chain(g, g.Add("event.frame"), AddTo(g, "frames"));
        var script = Run(g);
        Assert.Equal(0, script.Get("n", 0f));
        Tick(11);
        Assert.Equal((1f, 0f), (script.Get("n", 0f), script.Get("done", 0f)));
        Tick(22);
        Assert.Equal((3f, 1f), (script.Get("n", 0f), script.Get("done", 0f)));
        Assert.Equal(34, script.Get("frames", 0f));
        Tick(30);
        Assert.Equal(3, script.Get("n", 0f));
    }

    [Fact]
    public void TwoLinesAtOnce_KeepTheirOwnValues()
    {
        // Each message waits, then adds the value it came with.
        var g = Graph(("sum", VariableKind.Number, "0"), ("last", VariableKind.Number, "0"));
        var (message, wait, add, set) = (g.Add("event.message", 0, 0, ("message", "Go")), g.Add("flow.wait", 0, 0, ("seconds", "0.5")), AddTo(g, "sum"), g.Add("variable.set", 0, 0, ("variable", "last")));
        Chain(g, message, wait, add, set);
        g.Join(message, "value", add, "amount");
        g.Join(message, "value", set, "value");
        var script = Run(g);
        script.Trigger("Go", 5);
        Tick(2);
        script.Trigger("go", 70);
        Tick(4);
        Assert.Equal((5f, 5f), (script.Get("sum", 0f), script.Get("last", 0f)));
        Tick(3);
        Assert.Equal((75f, 70f), (script.Get("sum", 0f), script.Get("last", 0f)));
    }

    [Fact]
    public void ThingsThatTakeTime_GetThere_ThenGoOn()
    {
        var g = Graph(("there", VariableKind.YesNo, "no"));
        Chain(g, g.Add("event.start"), g.Add("move.by", 0, 0, ("by", "0, 4, 0"), ("seconds", "1")), g.Add("turn.to", 0, 0, ("to", "0, 350, 0"), ("seconds", "0.5")), g.Add("size.to", 0, 0, ("to", "2, 2, 2"), ("seconds", "0")),
            g.Add("variable.set", 0, 0, ("variable", "there"), ("value", "yes")));
        var script = Run(g, (_, on) => on.Transform.Position = new(1, 0, 0), frames: 6);
        Assert.InRange(script.Entity!.Transform.Position.Y, 1, 3);
        Assert.False(script.Get("there", true));
        Tick(7);
        Assert.Equal(new Vector3(1, 4, 0), script.Entity.Transform.Position, (a, b) => Vector3.Distance(a, b) < 1e-3f);
        Assert.InRange(script.Entity.Transform.Rotation.Y, -10, 0);      // the short way: down to -10, not up to 350
        Tick(10);
        Assert.True(script.Get("there", false));
        Assert.Equal(new Vector3(2), script.Entity.Transform.Scale);
    }

    [Fact]
    public void OnlyOnce_NotTooOften_AndGates_RememberFromTimeToTime()
    {
        var g = Graph(("once", VariableKind.Number, "0"), ("some", VariableKind.Number, "0"), ("open", VariableKind.Number, "0"), ("turns", VariableKind.Number, "0"));
        var all = g.Add("flow.sequence", 0, 0, ("ways", "4"));
        Chain(g, g.Add("event.frame"), all);
        var (once, cool, gate, turns) = (g.Add("flow.once"), g.Add("flow.cooldown", 0, 0, ("seconds", "0.45")), g.Add("flow.gate", 0, 0, ("open", "no")), g.Add("flow.turns", 0, 0, ("ways", "3")));
        g.Join(all, "way1", once, "do"); g.Join(once, "then", AddTo(g, "once"), "do");
        g.Join(all, "way2", cool, "do"); g.Join(cool, "then", AddTo(g, "some"), "do");
        g.Join(all, "way3", gate, "do"); g.Join(gate, "then", AddTo(g, "open"), "do");
        g.Join(all, "way4", turns, "do"); g.Join(turns, "way2", AddTo(g, "turns"), "do");
        g.Join(g.Add("event.message", 0, 0, ("message", "Open")), "then", gate, "open");
        g.Join(g.Add("event.message", 0, 0, ("message", "Again")), "then", once, "reset");
        var script = Run(g, frames: 9);
        Assert.Equal((1f, 2f, 0f, 3f), (script.Get("once", 0f), script.Get("some", 0f), script.Get("open", 0f), script.Get("turns", 0f)));
        script.Trigger("Open");
        script.Trigger("Again");
        Tick(2);
        Assert.Equal((2f, 2f), (script.Get("once", 0f), script.Get("open", 0f)));
    }

    [Fact]
    public void TimedAndConditionEvents_ComeWhenTheyShould()
    {
        var g = Graph(("beats", VariableKind.Number, "0"), ("crossed", VariableKind.Number, "0"));
        Chain(g, g.Add("event.every", 0, 0, ("seconds", "0.5")), AddTo(g, "beats"));
        var (when, over, beats) = (g.Add("event.when"), g.Add("IsAtLeast", 0, 0, ("b", "2")), g.Add("variable.get", 0, 0, ("variable", "beats")));
        g.Join(beats, "value", over, "a");
        g.Join(over, "result", when, "condition");
        Chain(g, when, AddTo(g, "crossed"));
        var script = Run(g, frames: 31);
        Assert.InRange(script.Get("beats", 0f), 5, 6);
        Assert.Equal(1, script.Get("crossed", 0f));
    }

    [Fact]
    public void ComponentsAndScripts_CanBeReadChangedAndCalled()
    {
        var g = Graph(("lamp", VariableKind.Object, ""), ("total", VariableKind.Number, "0"));
        var lamp = g.Add("variable.get", 0, 0, ("variable", "lamp"));
        var (bright, twice, set) = (g.Add("get:Light.Intensity"), g.Add("Multiply", 0, 0, ("b", "2")), g.Add("set:Light.Intensity"));
        g.Join(lamp, "value", bright, "on");
        g.Join(bright, "value", twice, "a");
        g.Join(twice, "result", set, "value");
        g.Join(lamp, "value", set, "on");
        var (hurt, health, keep) = (g.Add("call:GraphHelper.Hurt(Single)", 0, 0, ("amount", "30")), g.Add("set:GraphHelper.armour", 0, 0, ("value", "7")), g.Add("variable.set", 0, 0, ("variable", "total")));
        var both = g.Add("my:GraphHelper.Both", 0, 0, ("a", "3"), ("b", "4"));
        g.Join(both, "result", keep, "value");
        Chain(g, g.Add("event.start"), set, health, hurt, keep);
        Assert.Empty(VisualProgram.Compile(g).Problems);
        var script = Run(g, (scene, on) =>
        {
            var other = scene.Create("Lamp");
            other.Add(new Light { Intensity = 3 });
            on.Add(new GraphHelper());
            on.Get<VisualScript>()!.settings.Add(new() { name = "lamp", thing = other });
        });
        Assert.Empty(_errors);
        Assert.Equal(6, Get("Lamp").Get<Light>()!.Intensity);
        var helper = script.Entity!.Get<GraphHelper>()!;
        Assert.Equal((70f, 7), (helper.health, helper.armour));
        Assert.Equal(34, script.Get("total", 0f));
    }

    [Fact]
    public void Messages_ReachGraphsAndScripts_AndSayWhoSentThem()
    {
        var g = Graph(("friend", VariableKind.Object, ""));
        var (send, friend) = (g.Add("SendMessage", 0, 0, ("message", "Ping"), ("value", "9")), g.Add("variable.get", 0, 0, ("variable", "friend")));
        g.Join(friend, "value", send, "on");
        Chain(g, g.Add("event.start"), send);
        var h = Graph(("got", VariableKind.Number, "0"), ("from", VariableKind.Object, ""));
        var (ping, got, from) = (h.Add("event.message", 0, 0, ("message", "Ping")), h.Add("variable.set", 0, 0, ("variable", "got")), h.Add("variable.set", 0, 0, ("variable", "from")));
        h.Join(ping, "value", got, "value");
        h.Join(ping, "from", from, "value");
        Chain(h, ping, got, from);
        Run(g, (scene, on) =>
        {
            var other = scene.Create("Friend");
            other.Add(new VisualScript { graph = Write("Friend", h) });
            other.Add(new GraphHelper());
            on.Get<VisualScript>()!.settings.Add(new() { name = "friend", thing = other });
        });
        var heard = Get("Friend").Get<VisualScript>()!;
        Assert.Equal(9, heard.Get("got", 0f));
        Assert.Same(Get("Thing"), heard.Get<Entity?>("from", null));
        Assert.Equal(1, Get("Friend").Get<GraphHelper>()!.pings);
        Assert.Empty(_errors);
    }

    [Fact]
    public void Triggers_Hits_AndTheEnd_AreEvents()
    {
        var g = Graph(("came", VariableKind.Text, ""), ("who", VariableKind.Text, ""));
        var (enter, set, name) = (g.Add("event.enter"), g.Add("variable.set", 0, 0, ("variable", "came")), g.Add("NameOf"));
        g.Join(enter, "other", name, "of");
        g.Join(name, "result", set, "value");
        Chain(g, enter, set);
        var script = Run(g, (scene, on) =>
        {
            on.Add(new Collider { IsTrigger = true });
            var ball = scene.Create("Ball");
            ball.Transform.Position = new(0, 3, 0);
            ball.Add(new Collider { Shape = ColliderShape.Sphere });
            ball.Add(new Rigidbody());
        });
        for (var i = 0; i < 120; i++) Tick(1, 1 / 60f);
        Assert.Equal("Ball", script.Get("came", ""));
    }

    [Fact]
    public void Spawning_ForEach_AndDestroying()
    {
        var crate = new Entity { Name = "Crate" };
        crate.Tags.Add("crate");
        var workshop = new Scene();
        workshop.Attach(crate, null);
        Prefabs.Create(crate, "Assets/Prefabs/Crate.prefab");
        var g = Graph(("moved", VariableKind.Number, "0"));
        var (repeat, spawn, all, each, move) = (g.Add("flow.loop.repeat", 0, 0, ("times", "4")), g.Add("Spawn", 0, 0, ("prefab", "Crate"), ("at", "0, 1, 0")), g.Add("AllTagged", 0, 0, ("tag", "crate")), g.Add("flow.loop.each"), g.Add("Move", 0, 0, ("by", "5, 0, 0")));
        Chain(g, g.Add("event.start"), repeat, spawn);
        g.Join(repeat, "done", each, "do");
        g.Join(all, "result", each, "list");
        g.Join(each, "each", move, "do");
        g.Join(each, "item", move, "on");
        Chain(g, move, AddTo(g, "moved"));
        var (clear, every, gone) = (g.Add("event.message", 0, 0, ("message", "Clear")), g.Add("flow.loop.each"), g.Add("Destroy"));
        Chain(g, clear, every, gone);
        g.Join(all, "result", every, "list");
        g.Join(every, "item", gone, "on");
        var script = Run(g);
        Assert.Empty(_errors);
        Assert.Equal(4, script.Get("moved", 0f));
        Assert.Equal(4, _session!.Scene.All().Count(e => e.Name == "Crate" && e.Transform.Position == new Vector3(5, 1, 0)));
        script.Trigger("Clear");
        Tick(2);
        Assert.DoesNotContain(_session.Scene.All(), e => e.Name == "Crate");
    }

    [Fact]
    public void WhatGoesWrong_IsSaidOnce_OnItsBlock_AndTheRestGoesOn()
    {
        var g = Graph(("frames", VariableKind.Number, "0"));
        var divide = g.Add("Divide", 0, 0, ("a", "1"), ("b", "0"));
        var bad = g.Add("variable.set", 0, 0, ("variable", "frames"));
        g.Join(divide, "result", bad, "value");
        Chain(g, g.Add("event.frame"), bad);
        Chain(g, g.Add("event.frame"), AddTo(g, "frames"));
        var light = g.Add("set:Light.Intensity");
        Chain(g, g.Add("event.start"), light);
        var boom = g.Add("call:GraphHelper.Boom()");
        Chain(g, g.Add("event.start"), boom);
        var script = Run(g, (_, on) => on.Add(new GraphHelper()), frames: 5);
        Assert.Equal(5, script.Get("frames", 0f));
        Assert.Equal(3, _errors.Count);
        Assert.Contains(_errors, e => e.Contains("Test on Thing") && e.Contains("divide by 0"));
        Assert.Contains(_errors, e => e.Contains("There's no Light on Thing."));
        Assert.Contains(_errors, e => e.Contains("Boom!"));
        Assert.Equal("Can't divide by 0.", script.ErrorOf(bad.Id));
    }

    [Fact]
    public void EndlessLoops_AreStopped_AndMessagesThatSetEachOtherOff()
    {
        var g = Graph(("n", VariableKind.Number, "0"));
        Chain(g, g.Add("event.start"), g.Add("flow.loop.while", 0, 0, ("condition", "yes")), AddTo(g, "n"));
        // A wire that goes back to where it was, with no wait.
        var (first, second) = (g.Add("Log"), g.Add("variable.set", 0, 0, ("variable", "n"), ("value", "1")));
        var again = g.Add("variable.set", 0, 0, ("variable", "n"), ("value", "2"));
        Chain(g, g.Add("event.message", 0, 0, ("message", "Round")), second, again, second);
        // Tells itself.
        var ring = g.Add("SendMessage", 0, 0, ("message", "Echo"));
        Chain(g, g.Add("event.message", 0, 0, ("message", "Echo")), ring);
        var script = Run(g);
        Assert.Contains("without a Wait", Assert.Single(_errors));
        script.Trigger("Round");
        Assert.Equal(2, _errors.Count);
        script.Trigger("Echo");
        Assert.Contains("ring", _errors[^1]);
        Tick(3);
        Assert.Equal(3, _errors.Count);
    }

    [Fact]
    public void MistakesInAGraph_AreFound_BeforeItRuns()
    {
        var g = Graph(("n", VariableKind.Number, "0"));
        var (a, b) = (g.Add("Add"), g.Add("Multiply"));
        g.Join(a, "result", b, "a");
        g.Join(b, "result", a, "a");                                                // needs itself
        var gone = g.Add("get:NoSuchScript.speed");
        var lost = g.Add("variable.get", 0, 0, ("variable", "nothing"));
        var number = g.Add("Number", 0, 0, ("value", "lots"));
        var alone = g.Add("variable.set", 0, 0, ("variable", "n"));
        var vector = g.Add("MakeVector");
        g.Wires.Add(new(vector.Id, "result", alone.Id, "value"));                   // a vector into a number
        var problems = VisualProgram.Compile(VisualGraph.Parse(g.ToJson())).Problems;
        string On(GraphBlock block) => string.Join("|", problems.Where(p => p.Block == block.Id).Select(p => p.Message));
        Assert.Contains("needs itself", On(a) + On(b));
        Assert.Contains("There's no speed on NoSuchScript", On(gone));
        Assert.Contains("no variable called \"nothing\"", On(lost));
        Assert.Contains("isn't a number", On(number));
        Assert.Contains("Vector can't go into Number", On(alone));
        Assert.Contains(problems, p => p.Block == alone.Id && !p.IsError && p.Message.Contains("Nothing leads here"));
    }

    [Fact]
    public void AGraphChangedWhileItRuns_GoesOnWithTheValuesItHad()
    {
        var g = Graph(("n", VariableKind.Number, "0"));
        var add = AddTo(g, "n");
        Chain(g, g.Add("event.frame"), add);
        var script = Run(g, frames: 3);
        Assert.Equal(3, script.Get("n", 0f));
        add.Set["amount"] = "10";
        g.Variables.Add(new() { Name = "new", Kind = VariableKind.Text, Value = "hello" });
        Write("Test", g);
        Tick(2);
        Assert.Equal(23, script.Get("n", 0f));
        Assert.Equal("hello", script.Get("new", ""));
        File.WriteAllText(Path.Combine(_root, "Assets/Test.graph"), "{ not a graph");
        VisualGraphs.Changed("Assets/Test.graph");
        Tick(2);
        Assert.Contains("can't be read", Assert.Single(_errors));
    }

    [Fact]
    public void SavedVariables_ComeBackWithASavedGame_AndOthersDont()
    {
        var g = Graph(("coins", VariableKind.Number, "1"), ("place", VariableKind.Vector, "0, 0, 0"), ("friend", VariableKind.Object, ""), ("other", VariableKind.Number, "5"));
        foreach (var v in g.Variables.Take(3)) v.Saved = true;
        (g.Variables[0].Id, g.Variables[0].Name) = ("coins", "gold");               // renamed since the object was set up
        g.Add("event.start");
        var scene = new Scene { Name = "Level" };
        Directory.CreateDirectory(Path.Combine(_root, "Assets", "Scenes"));
        scene.Create("Thing").Add(new VisualScript { graph = Write("Test", g), settings = [new() { name = "coins", value = "4" }] });
        scene.Create("Friend");
        SceneFile.Save(scene, Path.Combine(_root, "Assets", "Scenes", "Level.scene"));
        var script = Play(scene);
        Assert.Equal(4, script.Get("gold", 0f));
        script.Set("gold", 12.345678f);
        script.Set("place", new Vector3(1.23456f, 2, 3));
        script.Set("friend", Get("Friend"));
        script.Set("other", 99);
        Assert.True(SavedGame.Save("One"));
        script = Play(scene);
        Assert.Equal(4, script.Get("gold", 0f));
        Assert.True(SavedGame.Load("One"));
        Tick(2);
        script = Get("Thing").Get<VisualScript>()!;
        Assert.Equal((12.345678f, 5f), (script.Get("gold", 0f), script.Get("other", 0f)));
        Assert.Equal(new Vector3(1.23456f, 2, 3), script.Get("place", Vector3.Zero));
        Assert.Same(Get("Friend"), script.Get<Entity?>("friend", null));
    }

    [Fact]
    public void AScriptsRoutineMethod_IsWaitedFor()
    {
        var g = Graph(("after", VariableKind.Number, "0"));
        var slow = g.Add("call:GraphHelper.Slowly()");
        Chain(g, g.Add("event.start"), slow, AddTo(g, "after"));
        var script = Run(g, (_, on) => on.Add(new GraphHelper()), frames: 3);
        var helper = script.Entity!.Get<GraphHelper>()!;
        Assert.Empty(_errors);
        Assert.Equal((1, 0f), (helper.slow, script.Get("after", 0f)));
        Tick(6);
        Assert.Equal((2, 1f), (helper.slow, script.Get("after", 0f)));
    }

    [Theory]
    [InlineData("3", typeof(float), 3f)]
    [InlineData("yes", typeof(bool), true)]
    [InlineData("no", typeof(bool), false)]
    [InlineData("2.6", typeof(int), 3)]
    [InlineData("Space", typeof(Key), Key.Space)]
    public void TypedValues_AreRead(string text, Type type, object value) => Assert.Equal(value, BlockValues.Parse(text, type));

    [Fact]
    public void ValuesTurnIntoEachOther_WhereThatMakesSense()
    {
        Assert.Equal("1.5, 2, 3", BlockValues.Show(new Vector3(1.5f, 2, 3)));
        Assert.Equal(new Vector3(2), BlockValues.To(2f, typeof(Vector3)));
        Assert.Equal("yes", BlockValues.To(true, typeof(string)));
        var thing = new Entity { Name = "Thing" };
        thing.Transform.Position = new(1, 2, 3);
        Assert.Equal(new Vector3(1, 2, 3), BlockValues.To(thing, typeof(Vector3)));
        Assert.Null(BlockValues.WhyNot(typeof(Entity), typeof(Light)));
        Assert.NotNull(BlockValues.WhyNot(typeof(Vector3), typeof(float)));
        Assert.NotNull(BlockValues.WhyNot(null, typeof(float)));
        foreach (var value in new object[] { 0.1f + 0.2f, new Vector3(0.1f, 1e-7f, 12345.678f), new Vector4(.1f, .2f, .3f, .4f), "words, and more", true, 7 })
            Assert.Equal(value, BlockValues.Parse(BlockValues.Write(value), value.GetType()));
    }
}

public sealed class GraphHelper : Script
{
    public float health = 100;
    public int armour, pings, slow;
    public void Hurt(float amount) => health -= amount;
    public void Ping() => pings++;
    public void Boom() => throw new InvalidOperationException("Boom!");
    public async Routine Slowly() { slow++; await Wait.Seconds(0.5f); slow++; }
    [Block("Sums")] static float Both(int a, int b) => a * 10 + b;
}
