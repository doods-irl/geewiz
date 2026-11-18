using System.Numerics;

namespace Geewiz.Editor.Tests;

public sealed class CutsceneReceiver : Script
{
    public int Calls;
    void Arrive() => Calls++;
}

[Collection("Prefabs")] // ScriptTypes is shared
public sealed class TimelineSplineConsoleTests : IDisposable
{
    public TimelineSplineConsoleTests() => RuntimeConsole.Reset();
    public void Dispose() { RuntimeConsole.Reset(); ScriptTypes.Set([]); }

    [ConsoleCommand("double", Help = "double <number>")]
    static string Double(IReadOnlyList<string> args) => (int.Parse(args[0]) * 2).ToString();

    [Fact]
    public void Spline_interpolates_endpoints_tangent_length_and_closest_point()
    {
        var scene = new Scene();
        var path = scene.Create("Path");
        path.Transform.Position = new Vector3(10, 0, 0);
        var spline = (Spline)path.Add(new Spline { Points = [Vector3.Zero, new(0, 0, -5), new(5, 0, -10)] });

        Assert.Equal(new Vector3(10, 0, 0), spline.Evaluate(0));
        Assert.Equal(new Vector3(15, 0, -10), spline.Evaluate(1));
        Assert.True(spline.Tangent(0.5f).Length() > 0.99f);
        Assert.True(spline.Length() > 10);
        Assert.InRange(spline.Closest(new Vector3(10, 0, -5)), 0.35f, 0.65f);
    }

    [Fact]
    public void Spline_can_place_and_face_an_entity()
    {
        var scene = new Scene();
        var path = scene.Create("Path");
        var spline = (Spline)path.Add(new Spline { Points = [Vector3.Zero, new(0, 0, -10)] });
        var cart = scene.Create("Cart");

        spline.Place(cart, 0.5f, faceForward: true);

        Assert.Equal(-5, cart.Transform.WorldPosition().Z, 3);
        Assert.True(Vector3.Dot(cart.Transform.Forward(), -Vector3.UnitZ) > 0.99f);
    }

    [Fact]
    public void Timeline_animates_properties_and_fires_script_events_once()
    {
        var scene = new Scene();
        var actor = scene.Create("Actor");
        var receiver = (CutsceneReceiver)actor.Add(new CutsceneReceiver());
        var director = scene.Create("Director");
        director.Add(new Timeline
        {
            Asset = new TimelineAsset
            {
                Duration = 2,
                Tracks = [new TimelineTrack { Target = "Actor", Property = TimelineProperty.Position, Keys = [new() { Time = 0, Value = Vector4.Zero }, new() { Time = 2, Value = new Vector4(10, 0, 0, 0) }] }],
                Events = [new TimelineEvent { Time = 1, Target = "Actor", Method = "Arrive" }],
            },
        });

        using var runner = new ScriptRunner(scene);
        runner.Tick(0.5f);
        Assert.Equal(2.5f, actor.Transform.Position.X, 3);
        Assert.Equal(0, receiver.Calls);
        runner.Tick(0.6f);
        Assert.Equal(5.5f, actor.Transform.Position.X, 3);
        Assert.Equal(1, receiver.Calls);
        runner.Tick(0.2f);
        Assert.Equal(1, receiver.Calls);
    }

    [Fact]
    public void Timeline_can_drive_an_entity_along_a_spline()
    {
        var scene = new Scene();
        scene.Create("Rail").Add(new Spline { Points = [Vector3.Zero, new(0, 0, -10)] });
        var camera = scene.Create("Camera");
        var director = scene.Create("Director");
        director.Add(new Timeline { Asset = new TimelineAsset { Duration = 1, Tracks = [new TimelineTrack { Target = "Camera", Spline = "Rail", Property = TimelineProperty.SplinePosition, Keys = [new() { Time = 0, Value = Vector4.Zero }, new() { Time = 1, Value = Vector4.UnitX }] }] } });

        using var runner = new ScriptRunner(scene);
        runner.Tick(0.5f);

        Assert.Equal(-5, camera.Transform.WorldPosition().Z, 3);
    }

    [Fact]
    public void Runtime_console_parses_quotes_runs_registered_commands_and_keeps_history()
    {
        IReadOnlyList<string>? received = null;
        RuntimeConsole.Register("spawn", args => { received = args; return $"spawned {args[0]}"; }, "spawn <name>");

        var result = RuntimeConsole.Execute("spawn \"Big Orc\" 3");

        Assert.True(result.Success);
        Assert.Equal(["Big Orc", "3"], received);
        Assert.Equal("spawned Big Orc", result.Text);
        Assert.Equal(["spawn \"Big Orc\" 3"], RuntimeConsole.History);
        Assert.Contains("> spawn \"Big Orc\" 3", RuntimeConsole.Output);
    }

    [Fact]
    public void Runtime_console_has_help_clear_and_useful_errors()
    {
        Assert.Contains("echo", RuntimeConsole.Execute("help").Text);
        Assert.Equal("hello world", RuntimeConsole.Execute("echo hello world").Text);
        Assert.False(RuntimeConsole.Execute("missing").Success);
        Assert.False(RuntimeConsole.Execute("echo \"unfinished").Success);
        RuntimeConsole.Execute("clear");
        Assert.Empty(RuntimeConsole.Output);
    }

    [Fact]
    public void Console_commands_can_be_discovered_from_game_scripts()
    {
        ScriptTypes.Set([typeof(TimelineSplineConsoleTests)]);

        Assert.Equal("42", RuntimeConsole.Execute("double 21").Text);
        Assert.Equal("double <number>", RuntimeConsole.Execute("help double").Text);
    }

    [Fact]
    public void New_components_round_trip_in_scenes()
    {
        var scene = new Scene();
        scene.Create("Path").Add(new Spline { Closed = true });
        scene.Create("Director").Add(new Timeline { Loop = true, Speed = 2 });

        var loaded = SceneFile.Deserialize(SceneFile.Serialize(scene));

        Assert.True(loaded.All().Single(e => e.Name == "Path").Get<Spline>()!.Closed);
        Assert.Equal(2, loaded.All().Single(e => e.Name == "Director").Get<Timeline>()!.Speed);
    }
}
