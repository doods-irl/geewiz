using System.Diagnostics;
using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;

namespace Geewiz.Editor.Tests;

static class Burn
{
    /// <summary>Keeps the thread busy for about this long.</summary>
    public static void Milliseconds(double ms)
    {
        var until = Stopwatch.GetTimestamp() + (long)(ms / 1000 * Stopwatch.Frequency);
        while (Stopwatch.GetTimestamp() < until) { }
    }
}

public sealed class SlowScript : Script
{
    public int Updates;
    void Update()
    {
        Updates++;
        using (Profiler.Scope("Pathing")) Spin(2);
        Profiler.Counter("Enemies", 7);
    }

    static void Spin(double ms) => Burn.Milliseconds(ms);
}

/// <summary>The profiler's core: timed scopes in a frame, their tree, memory, counters, the history, spikes, and captures. (Each thread has its own profiler, so tests don't disturb each other.)</summary>
public class ProfilerTests : IDisposable
{
    public ProfilerTests()
    {
        Profiler.Enabled = true;
        Profiler.Resume();
        Profiler.PauseOnSpikeMs = 0;
        Profiler.Clear();
    }

    public void Dispose()
    {
        Profiler.EndFrame();
        Profiler.Clear();
    }

    static void Spin(double ms) => Burn.Milliseconds(ms);

    static ProfilerFrame Frame(Action work, double wallSeconds = 0.016)
    {
        Profiler.BeginFrame(wallSeconds);
        work();
        Profiler.EndFrame();
        return Profiler.Latest!;
    }

    [Fact]
    public void NestedScopes_KnowTheirParents_Depth_AndTime()
    {
        var frame = Frame(() =>
        {
            using (Profiler.Scope("A"))
            {
                using (Profiler.Scope("B")) Spin(3);
                using (Profiler.Scope("B")) Spin(1);
            }
            Profiler.Begin("C");
            Profiler.End();
        });

        Assert.Equal(["A", "B", "B", "C"], frame.Samples.Select(s => s.Name));
        Assert.Equal([0, 1, 1, 0], frame.Samples.Select(s => s.Depth));
        Assert.Equal([-1, 0, 0, -1], frame.Samples.Select(s => s.Parent));
        Assert.InRange(frame.Samples[1].DurationMs, 2.8f, 60f);
        Assert.InRange(frame.Samples[0].DurationMs, frame.Samples[1].DurationMs + frame.Samples[2].DurationMs - 0.01f, 80f); // the outer one holds both
        Assert.True(frame.Samples[2].StartMs >= frame.Samples[1].StartMs + frame.Samples[1].DurationMs - 0.01f);          // in order
        Assert.True(frame.CpuMs >= frame.Samples[0].DurationMs);
        Assert.Equal(0.016 * 1000, frame.WallMs, 3);
    }

    [Fact]
    public void TheTree_MergesSameNamedSiblings_AndSplitsSelfTimeFromChildrens()
    {
        var frame = Frame(() =>
        {
            using (Profiler.Scope("A"))
            {
                Spin(2);
                for (var i = 0; i < 3; i++) using (Profiler.Scope("B")) Spin(1);
            }
        });
        var a = Assert.Single(frame.Tree().Children);
        var b = Assert.Single(a.Children);
        Assert.Equal((1, 3), (a.Calls, b.Calls));
        Assert.Equal(a.TotalMs - b.TotalMs, a.SelfMs, 3);
        Assert.True(a.SelfMs >= 1.8);
        Assert.True(b.TotalMs >= 2.7);

        var flat = frame.Flat();
        Assert.Equal(["A", "B"], flat.Select(t => t.Name).Order());
        Assert.Equal(3, flat.Single(t => t.Name == "B").Calls);
        Assert.Equal(flat.Single(t => t.Name == "A").SelfMs, a.SelfMs, 3);
    }

    [Fact]
    public void ASampleInsideItself_IsCountedOnce_InTheFlatList()
    {
        var frame = Frame(() =>
        {
            using (Profiler.Scope("Recurse")) using (Profiler.Scope("Recurse")) Spin(2);
        });
        var total = frame.Flat().Single();
        Assert.Equal(2, total.Calls);
        Assert.InRange(total.TotalMs, 1.8, 40); // 2 ms, not 4
    }

    [Fact]
    public void Allocations_AreAttributedToTheScopeThatMadeThem()
    {
        object? keep = null;
        var frame = Frame(() =>
        {
            using (Profiler.Scope("Quiet")) Spin(0.2);
            using (Profiler.Scope("Hungry")) keep = new byte[200_000];
        });
        GC.KeepAlive(keep);
        Assert.True(frame.Samples.Single(s => s.Name == "Hungry").AllocBytes >= 200_000);
        Assert.True(frame.Samples.Single(s => s.Name == "Quiet").AllocBytes < 2_000);
        Assert.True(frame.AllocBytes >= 200_000);
        Assert.True(frame.HeapBytes > 0);
    }

    [Fact]
    public void Counters_AreKeptWithTheFrame_AndTheEngineAddsItsOwn()
    {
        var frame = Frame(() =>
        {
            Profiler.Counter("Enemies", 12);
            Profiler.Add("Shots");
            Profiler.Add("Shots", 2);
            Profiler.CountDraw(100);
            Profiler.CountDraw(50);
        });
        Assert.Equal(12, frame.Counters["Enemies"]);
        Assert.Equal(3, frame.Counters["Shots"]);
        Assert.Equal((2, 150), (frame.Counters["Draw Calls"], frame.Counters["Triangles"]));
        Assert.True(frame.Counters["Managed Memory (MB)"] > 0);

        Profiler.Counter("Outside", 1); // not in a frame: ignored
        Assert.False(Frame(() => { }).Counters.ContainsKey("Outside"));
        Assert.False(Frame(() => { }).Counters.ContainsKey("Enemies")); // and each frame starts afresh
    }

    [Fact]
    public void TheHistory_KeepsTheNewestFrames_OldestFirst_AndFindsThemByNumber()
    {
        for (var i = 0; i < Profiler.Capacity + 25; i++) Frame(() => { });
        Assert.Equal(Profiler.Capacity, Profiler.Frames.Count);
        var numbers = Profiler.Frames.Select(f => f.Number).ToList();
        Assert.Equal(numbers.Order(), numbers);
        Assert.Equal(25 + 1 + numbers[0] - 26, numbers[0]);
        Assert.Equal(Profiler.Latest!.Number, numbers[^1]);
        Assert.Same(Profiler.Latest, Profiler.Frames.Find(numbers[^1]));
        Assert.Null(Profiler.Frames.Find(numbers[0] - 1));              // the oldest ones have gone
        Assert.Equal(numbers.Count, numbers.Distinct().Count());
    }

    [Fact]
    public void WhenNotRecording_OrDisabled_NothingIsKept_AndScopesDoNothing()
    {
        Frame(() => { });
        var count = Profiler.Frames.Count;
        Profiler.Recording = false;
        Frame(() => { using (Profiler.Scope("Nope")) { } });
        Assert.Equal(count, Profiler.Frames.Count);

        Profiler.Resume();
        Profiler.Enabled = false;
        Frame(() => { });
        Assert.Equal(count, Profiler.Frames.Count);
        using (Profiler.Scope("Free")) { } // costs nothing, throws nothing
        Profiler.Enabled = true;
        Frame(() => { });
        Assert.Equal(count + 1, Profiler.Frames.Count);
    }

    [Fact]
    public void ASpike_StopsRecording_AtTheSlowFrame_UntilResumed()
    {
        Profiler.PauseOnSpikeMs = 2;
        Frame(() => Spin(0.1));
        Assert.True(Profiler.Recording);
        var slow = Frame(() => Spin(4));
        Assert.False(Profiler.Recording);
        Assert.Equal(slow.Number, Profiler.SpikeFrame);
        var count = Profiler.Frames.Count;
        Frame(() => { });
        Assert.Equal(count, Profiler.Frames.Count);          // the slow frame is the newest: it stays put

        Profiler.Resume();
        Assert.True(Profiler.Recording);
        Assert.Equal(-1, Profiler.SpikeFrame);
    }

    [Fact]
    public void MismatchedScopes_AreTolerated_AndOtherThreadsAreNotMeasured()
    {
        Profiler.End(); // nothing open: ignored
        var frame = Frame(() =>
        {
            Profiler.Begin("Left open");
            using (Profiler.Scope("Inner")) { }
            var other = new Thread(() => { using (Profiler.Scope("Elsewhere")) { } }); // another thread: its own profiler, no frame
            other.Start();
            other.Join();
        });
        Assert.Equal(["Left open", "Inner"], frame.Samples.Select(s => s.Name));
        Assert.All(frame.Samples, s => Assert.True(s.DurationMs >= 0));         // the open one was closed with the frame

        var many = Frame(() => { for (var i = 0; i < Profiler.MaxSamples + 50; i++) { Profiler.Begin("x"); Profiler.End(); } });
        Assert.Equal(Profiler.MaxSamples, many.Samples.Count);                  // a runaway loop is capped
    }

    [Fact]
    public void Captures_RoundTrip_ThroughAFile_AndLoadingStopsRecording()
    {
        Frame(() => { using (Profiler.Scope("A")) Spin(1); Profiler.Counter("Enemies", 3); });
        Frame(() => { using (Profiler.Scope("B")) { } });
        var saved = Profiler.Frames.Select(f => (f.Number, f.Samples.Count, f.CpuMs)).ToList();

        using var dir = new TempDir();
        var path = Path.Combine(dir.Path, "capture.json");
        Profiler.Save(path);
        Profiler.Clear();
        Assert.Empty(Profiler.Frames);

        Assert.Equal(2, Profiler.Load(path));
        Assert.False(Profiler.Recording);
        Assert.Equal(saved, Profiler.Frames.Select(f => (f.Number, f.Samples.Count, f.CpuMs)).ToList());
        Assert.Equal(3, Profiler.Frames[0].Counters["Enemies"]);
        Assert.Equal("A", Profiler.Frames[0].Samples[0].Name);

        File.WriteAllText(path, "{ \"nothing\": 1 }");
        Assert.Throws<InvalidDataException>(() => Profiler.Load(path));
    }

    [Fact]
    public void TheReport_ListsTheTreeAndCounters()
    {
        var frame = Frame(() =>
        {
            using (Profiler.Scope("Outer")) using (Profiler.Scope("Inner")) Spin(1);
            Profiler.Counter("Enemies", 5);
        });
        var report = frame.ToReport();
        Assert.StartsWith($"Frame {frame.Number}: ", report);
        Assert.Contains("\nOuter  ", report);
        Assert.Contains("\n  Inner  ", report);
        Assert.Contains("Enemies: 5", report);
        Assert.Equal("1.5 KB", ProfilerFrame.Format(1536));
    }

    // ---------------------------------------------------------------- what the engine measures

    [Fact]
    public void TheGameTick_ReportsItsPhases_EachScriptsMethods_AndTheScriptsOwnScopes()
    {
        var scene = new Scene { Name = "Profiled" };
        var entity = new Entity { Name = "Worker" };
        entity.Add(new SlowScript());
        var crate = new Entity { Name = "Crate" };
        crate.Add(Collider.Box());
        crate.Add(new Rigidbody());
        scene.Attach(entity, null);
        scene.Attach(crate, null);
        using var runner = new ScriptRunner(scene);

        var frame = Frame(() => runner.Tick(1 / 60f));
        var names = frame.Samples.Select(s => s.Name).ToHashSet();
        Assert.Contains("Game Tick", names);
        Assert.Contains("Scripts: Update", names);
        Assert.Contains("SlowScript.Update", names);
        Assert.Contains("Pathing", names);                        // the script's own scope, inside its Update
        Assert.Contains("Physics: Simulate", names);
        Assert.Contains("Animation", names);
        Assert.Equal(7, frame.Counters["Enemies"]);
        Assert.Equal(1, frame.Counters["Scripts Running"]);
        Assert.True(frame.Counters["Physics Bodies"] >= 1);

        var update = frame.Samples.First(s => s.Name == "SlowScript.Update");
        var pathing = frame.Samples.First(s => s.Name == "Pathing");
        Assert.Equal(frame.Samples.IndexOf(update), pathing.Parent);
        Assert.True(pathing.DurationMs >= 1.8f);
        Assert.Equal(1, frame.Samples.Count(s => s.Name == "Game Tick"));
    }
}

/// <summary>The Profiler panel: the chart, picking a frame, the three views, filtering, and the stop-on-spike switch.</summary>
public class ProfilerPanelTests : IDisposable
{
    readonly EditorContext _editor = new();

    public ProfilerPanelTests()
    {
        new Host.Extensions.ExtensionHost(_editor).LoadBuiltin(typeof(SceneViewPanel).Assembly, "Geewiz Standard Panels");
        Profiler.Enabled = true;
        Profiler.Resume();
        Profiler.PauseOnSpikeMs = 0;
        Profiler.Clear();
    }

    public void Dispose()
    {
        Profiler.PauseOnSpikeMs = 0;
        Profiler.Resume();
        Profiler.Clear();
    }

    static void Record(int frames)
    {
        for (var i = 0; i < frames; i++)
        {
            Profiler.BeginFrame(0.016);
            using (Profiler.Scope("Game Tick"))
            {
                using (Profiler.Scope("Scripts: Update")) Burn.Milliseconds(0.3);
                using (Profiler.Scope("Physics")) Burn.Milliseconds(0.2);
            }
            Profiler.Counter("Enemies", i);
            Profiler.EndFrame();
        }
    }

    FakeGui Draw(Action<FakeGui>? setup = null)
    {
        var gui = new FakeGui();
        setup?.Invoke(gui);
        (_editor.Panels.OpenPanels.FirstOrDefault(p => p.Descriptor.Id == "geewiz.profiler") ?? _editor.Panels.Open("geewiz.profiler")).OnGui(gui);
        return gui;
    }

    [Fact]
    public void WithNoFrames_ItSaysSo()
    {
        var gui = Draw();
        Assert.Contains(gui.Drawn, d => d.StartsWith("No frames yet"));
    }

    [Fact]
    public void TheNewestFrame_IsShown_AsASummary_AndATree()
    {
        Record(5);
        var gui = Draw();
        Assert.Contains(gui.CanvasButtons, b => b.Id == "##profilerFrames");
        Assert.True(gui.OverlayRects >= 10);                                                       // two bars a frame
        Assert.Contains(gui.Drawn, d => d.StartsWith($"Frame {Profiler.Latest!.Number} · "));
        Assert.Contains("Game Tick", gui.Drawn);
        Assert.Contains("Scripts: Update", gui.Drawn);
        Assert.Contains("Total ms", gui.Drawn);
        Assert.Contains("Enemies: 4", gui.Drawn);                                                   // counters, for the newest frame
    }

    [Fact]
    public void ClickingTheChart_PicksThatFrame_AndFollowLatestReturns()
    {
        Record(10);
        var first = Profiler.Frames[0].Number;
        Draw(g => { g.CanvasClicks.Add("##profilerFrames"); g.Pointer = new Vector2(1, 50); }); // the leftmost bar
        var gui = Draw();
        Assert.Contains(gui.Drawn, d => d.StartsWith($"Frame {first} · "));
        Assert.Contains(gui.Drawn, d => d == "Follow Latest");

        Draw(g => g.Click.Add("Follow Latest"));
        Assert.Contains(Draw().Drawn, d => d.StartsWith($"Frame {Profiler.Latest!.Number} · "));
    }

    [Fact]
    public void TheViews_ShowTheFlatList_ASortedTimeline_AndTheFilterNarrowsThem()
    {
        Record(3);
        var flat = Draw(g => g.Segments["View"] = 1);
        Assert.Contains("Physics", flat.Drawn);
        Assert.Contains("Calls", flat.Drawn);

        Draw(g => g.Segments["View"] = 0);
        var filtered = Draw(g => g.Searches["##profilerFilter"] = "phys");
        Assert.Contains("Physics", filtered.Drawn);
        Assert.Contains("Game Tick", filtered.Drawn);        // its parent stays, so it can be found
        Assert.DoesNotContain("Scripts: Update", filtered.Drawn);

        Draw(g => g.Searches["##profilerFilter"] = "");
        var timeline = Draw(g => g.Segments["View"] = 2);
        Assert.Contains(timeline.CanvasButtons, b => b.Id == "##profilerTimeline");
        Assert.True(timeline.OverlayRects >= 3 * 2);          // the chart's bars and the frame's three samples
        Assert.Contains(timeline.Drawn, d => d.Contains("3 samples"));
    }

    [Fact]
    public void Record_Clear_CopyReport_AndPauseOnSpike_DoWhatTheySay()
    {
        Record(4);
        var copy = Draw(g => g.Click.Add("Copy Report"));
        Assert.Contains("Game Tick", copy.Clipboard);

        Draw(g => g.FlipToggles.Add("Record"));
        Assert.False(Profiler.Recording);
        Draw(g => g.FlipToggles.Add("Record"));
        Assert.True(Profiler.Recording);

        Draw(g => g.FlipToggles.Add("Pause on spike"));
        Assert.Equal(33, Profiler.PauseOnSpikeMs);
        Profiler.BeginFrame(0.05);
        Burn.Milliseconds(40);
        Profiler.EndFrame();
        Assert.False(Profiler.Recording);
        Assert.Contains(Draw().Drawn, d => d.StartsWith("Paused here"));
        Assert.Contains(Draw().Drawn, d => d.StartsWith($"Frame {Profiler.SpikeFrame} · "));

        Draw(g => g.Click.Add("Clear"));
        Assert.Empty(Profiler.Frames);
    }
}
