#pragma warning disable CS4014 // slot.Run inside a routine starts it without waiting, on purpose
using Geewiz.Core;
using Geewiz.Scripting;

namespace Geewiz.Editor.Tests;

public sealed class RoutineCard : Script
{
    public Routine move, glow;
    public readonly List<string> Events = [];
    public int A, B, Glows;
    public bool StartOnStart = true;

    void Start()
    {
        if (StartOnStart) move.Run(Count("a"));
    }

    public async Routine Count(string name)
    {
        try
        {
            while (true)
            {
                if (name == "a") A++; else B++;
                await Wait.Frame();
            }
        }
        finally
        {
            Events.Add($"{name} stopped");
        }
    }

    public async Routine Glow()
    {
        Glows++;
        await Wait.Seconds(0.5f);
        Glows++;
        await Wait.Until(() => B > 0);
        Glows++;
    }

    public async Routine Parent()
    {
        try { await Count("b"); }
        finally { Events.Add("parent stopped"); }
    }

    public async Routine Broken()
    {
        await Wait.Frame();
        throw new InvalidOperationException("oops");
    }

    public async Routine SwitchesItself()
    {
        A++;
        move.Run(Count("b"));   // replaces itself: it stops at its next await
        await Wait.Frame();
        A += 100;               // never reached
    }

    public void Hover() => move.Run(Count("b"));
}

/// <summary>Routines through the script runner. One class: they use the game clock (Time), which is shared.</summary>
public class RoutineTests
{
    static (Scene Scene, Entity Entity, RoutineCard Card, ScriptRunner Runner) Setup(bool startOnStart = true)
    {
        var scene = new Scene();
        var entity = new Entity { Name = "Card" };
        var card = new RoutineCard { StartOnStart = startOnStart };
        entity.Add(card);
        scene.Attach(entity, null);
        return (scene, entity, card, new ScriptRunner(scene));
    }

    static void Frames(ScriptRunner runner, int count)
    {
        for (var i = 0; i < count; i++) runner.Tick(1 / 60f);
    }

    [Fact]
    public void RunningANewRoutine_StopsTheOldOne_RunningItsFinally()
    {
        var (_, _, card, runner) = Setup();
        using var _ = runner;
        Frames(runner, 3);
        Assert.Equal(3, card.A);
        Assert.Equal("Count", card.move.Name);

        card.Hover();
        Frames(runner, 3);

        Assert.Equal(3, card.A);                    // the first count stopped...
        Assert.Equal(["a stopped"], card.Events);   // ...tidily, at once
        Assert.Equal(3, card.B);                    // the second runs: once when started, then from the next frame on
        Assert.True(card.move.IsRunning);
    }

    [Fact]
    public void RoutineMethods_DontRunUntilRunOrAwaited()
    {
        var (_, _, card, runner) = Setup(startOnStart: false);
        using var _ = runner;
        var cold = card.Count("a");
        Frames(runner, 3);
        Assert.Equal(0, card.A);
        Assert.Equal(RoutineStatus.NotStarted, cold.Status);
    }

    [Fact]
    public void SeparateSlots_RunSideBySide_AndWaitsWork()
    {
        var (_, _, card, runner) = Setup();
        using var _ = runner;
        card.glow.Run(card.Glow());
        Assert.Equal(1, card.Glows);

        Frames(runner, 20);
        Assert.Equal(1, card.Glows);   // still waiting its half second
        Frames(runner, 20);
        Assert.Equal(2, card.Glows);   // waiting until B > 0
        Assert.True(card.A > 30);      // move kept going all along

        card.Hover();
        Frames(runner, 2);
        Assert.Equal(3, card.Glows);
        Assert.Equal(RoutineStatus.Done, card.glow.Status);
    }

    [Fact]
    public void StoppingARoutine_StopsTheOneItIsAwaiting()
    {
        var (_, _, card, runner) = Setup(startOnStart: false);
        using var _ = runner;
        card.move.Run(card.Parent());
        Frames(runner, 2);
        Assert.True(card.B > 0);

        card.move.Stop();

        Assert.Equal(["b stopped", "parent stopped"], card.Events);
        Assert.False(card.move.IsRunning);
    }

    [Fact]
    public void ARoutineCanReplaceItself()
    {
        var (_, _, card, runner) = Setup(startOnStart: false);
        using var _ = runner;
        card.move.Run(card.SwitchesItself());
        Frames(runner, 3);
        Assert.Equal(1, card.A);
        Assert.True(card.B > 0);
    }

    [Fact]
    public void DestroyedObjects_DropTheirRoutines_AndInactiveOnesPause()
    {
        var (scene, entity, card, runner) = Setup();
        using var _ = runner;
        Frames(runner, 2);

        entity.Active = false;
        var paused = card.A;
        Frames(runner, 3);
        Assert.Equal(paused, card.A);

        entity.Active = true;
        Frames(runner, 2);
        Assert.True(card.A > paused);

        scene.Detach(entity);
        var gone = card.A;
        Frames(runner, 3);
        Assert.Equal(gone, card.A);
        Assert.Equal(RoutineStatus.Stopped, card.move.Status);
    }

    [Fact]
    public void Errors_AreLogged_AndTheRoutineEnds()
    {
        var (_, _, card, runner) = Setup(startOnStart: false);
        using var _ = runner;
        card.move.Run(card.Broken());
        Frames(runner, 2);
        var entries = new List<LogEntry>();
        Log.CopyTo(entries);
        Assert.Equal(RoutineStatus.Failed, card.move.Status);
        Assert.Contains(entries, e => e.Level == LogLevel.Error && e.Message.Contains("Routine Broken") && e.Message.Contains("oops"));
    }

    [Fact]
    public void Slots_ShowWhatTheyRun_AndArentSaved()
    {
        var (scene, _, card, runner) = Setup();
        using var run = runner;
        Frames(runner, 1);

        Assert.StartsWith("Count · ", card.move.ToString());
        Assert.Equal("idle", card.glow.ToString());
        Assert.DoesNotContain("\"move\"", SceneFile.Serialize(scene));
    }

    [Fact]
    public void ClassFreeScripts_CanDeclareSlotsAndRoutines()
    {
        using var dir = new TempDir();
        var file = dir.Write("Card.cs", """
            Routine move;

            void OnClick() => move.Run(FlyTo(Vector3.One));

            async Routine FlyTo(Vector3 target)
            {
                while (Vector3.Distance(Position, target) > 0.01f)
                {
                    Position = Vector3.Lerp(Position, target, 10 * Time.Delta);
                    await Wait.Frame();
                }
            }
            """);
        var result = new ScriptCompiler([typeof(Log).Assembly.Location, typeof(Scene).Assembly.Location], ScriptKind.Game).Compile("Game", [file]);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
    }
}
