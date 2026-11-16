using System.Numerics;

namespace Geewiz.Editor.Tests;

public sealed class TweenScript : Script
{
    public readonly List<string> Events = [];
    public Routine Slot;

    public async Routine BounceUp()
    {
        Events.Add("start");
        await Transform.MoveTo(new Vector3(0, 2, 0), 0.5f).Ease(Ease.OutBack);
        Events.Add("up");
        await Transform.ScaleTo(2, 0.25f);
        Events.Add("big");
    }
}

/// <summary>Tweens, sequences and the maths behind them. Each test has its own runner (tweens play per thread).</summary>
public class TweenTests
{
    static (ScriptRunner Runner, Entity Entity) Setup()
    {
        var scene = new Scene();
        var entity = new Entity { Name = "Thing" };
        scene.Attach(entity, null);
        return (new ScriptRunner(scene), entity);
    }

    static void Run(ScriptRunner runner, float seconds)
    {
        for (var t = 0f; t < seconds - 1e-4f; t += 1 / 60f) runner.Tick(1 / 60f);
    }

    [Fact]
    public void ValuesTween_ToTheirTarget_WithEasing()
    {
        var (runner, _) = Setup();
        using var _r = runner;
        var value = 0f;
        var tween = Tween.To(() => value, v => value = v, 10f, 1f).Ease(Ease.InQuad);
        Run(runner, 0.5f);
        Assert.Equal(2.5f, value, 0.3f); // a quarter of the way at half time, eased in
        Run(runner, 0.6f);
        Assert.Equal(10, value);
        Assert.True(tween.IsDone);
        Assert.Equal(0, Tween.Playing);
    }

    [Fact]
    public void Shortcuts_MoveScaleRotateAndColour()
    {
        var (runner, entity) = Setup();
        using var _r = runner;
        var renderer = entity.Add(new MeshRenderer());
        entity.Transform.MoveTo(new Vector3(1, 2, 3), 0.5f);
        entity.Transform.ScaleTo(3, 0.5f);
        entity.Transform.RotateTo(new Vector3(0, 90, 0), 0.5f);
        ((MeshRenderer)renderer).ColorTo(new Color(1, 0, 0), 0.5f);
        Run(runner, 0.6f);
        Assert.Equal(new Vector3(1, 2, 3), entity.Transform.Position);
        Assert.Equal(new Vector3(3), entity.Transform.Scale);
        Assert.Equal(90, entity.Transform.Rotation.Y, 1);
        Assert.Equal(new Vector4(1, 0, 0, 1), ((MeshRenderer)renderer).Color);
    }

    [Fact]
    public void Delay_Relative_From_AndCallbacks()
    {
        var (runner, entity) = Setup();
        using var _r = runner;
        entity.Transform.Position = new Vector3(5, 0, 0);
        var events = new List<string>();
        entity.Transform.MoveBy(new Vector3(0, 1, 0), 0.2f).Delay(0.3f)
            .OnStart(() => events.Add("start")).OnDone(() => events.Add("done"));
        Run(runner, 0.25f);
        Assert.Equal(new Vector3(5, 0, 0), entity.Transform.Position); // still waiting
        Assert.Empty(events);
        Run(runner, 0.3f);
        Assert.Equal(new Vector3(5, 1, 0), entity.Transform.Position);
        Assert.Equal(["start", "done"], events);

        var value = 0f;
        Tween.To(() => value, v => value = v, 1f, 0.2f).From(-1f);
        runner.Tick(1 / 60f);
        Assert.True(value < -0.8f);
    }

    [Fact]
    public void Loops_RestartPingPongAndIncremental()
    {
        var (runner, _) = Setup();
        using var _r = runner;
        float a = 0, b = 0, c = 0;
        Tween.To(() => a, v => a = v, 1f, 0.5f).Loop(3, LoopMode.Restart);
        Tween.To(() => b, v => b = v, 1f, 0.5f).Loop(2, LoopMode.PingPong);
        Tween.To(() => c, v => c = v, 1f, 0.5f).Loop(3, LoopMode.Incremental);
        Run(runner, 0.75f);
        Assert.Equal(0.5f, a, 0.05f); // halfway through the second loop
        Assert.Equal(0.5f, b, 0.05f); // halfway back
        Assert.Equal(1.5f, c, 0.05f); // carrying on upwards
        Run(runner, 1);
        Assert.Equal((1f, 0f, 3f), (a, b, c));
    }

    [Fact]
    public void Sequences_PlayInOrder_Together_AndCall()
    {
        var (runner, entity) = Setup();
        using var _r = runner;
        var calls = new List<float>();
        float x = 0, y = 0;
        var sequence = Tween.Sequence()
            .Then(Tween.To(() => x, v => x = v, 1f, 0.5f))
            .With(Tween.To(() => y, v => y = v, 2f, 0.5f))
            .Wait(0.25f)
            .Call(() => calls.Add(Time.Elapsed))
            .Then(Tween.To(() => x, v => x = v, 0f, 0.25f));
        Assert.Equal(1f, sequence.Duration, 3);
        Run(runner, 0.5f);
        Assert.Equal((1f, 2f), (x, y));
        Assert.Empty(calls);
        Run(runner, 0.35f);
        Assert.Single(calls);
        Run(runner, 0.3f);
        Assert.Equal(0, x);
        Assert.True(sequence.IsDone);
    }

    [Fact]
    public void KillPauseComplete_AndDestroyedTargetsStop()
    {
        var (runner, entity) = Setup();
        using var _r = runner;
        var tween = entity.Transform.MoveTo(new Vector3(10, 0, 0), 1);
        Run(runner, 0.25f);
        tween.Pause();
        var paused = entity.Transform.Position.X;
        Run(runner, 0.25f);
        Assert.Equal(paused, entity.Transform.Position.X);
        tween.Play();
        tween.Complete();
        Assert.Equal(10, entity.Transform.Position.X);

        entity.Transform.MoveTo(Vector3.Zero, 1);
        Assert.Equal(1, Tween.Kill(entity));
        Run(runner, 0.2f);
        Assert.Equal(10, entity.Transform.Position.X);

        var orphan = entity.Transform.MoveTo(Vector3.Zero, 1);
        entity.Scene!.Detach(entity);
        Run(runner, 0.1f);
        Assert.True(orphan.IsKilled);
    }

    [Fact]
    public void TimeScale_SlowsTweens_UnlessTheyIgnoreIt()
    {
        var (runner, _) = Setup();
        using var _r = runner;
        float slow = 0, real = 0;
        Time.Scale = 0.5f;
        Tween.To(() => slow, v => slow = v, 1f, 1f);
        Tween.To(() => real, v => real = v, 1f, 1f).IgnoreTimeScale();
        Run(runner, 0.5f);
        Time.Scale = 1;
        Assert.Equal(0.25f, slow, 0.03f);
        Assert.Equal(0.5f, real, 0.03f);
    }

    [Fact]
    public void Routines_AwaitTweens()
    {
        var (runner, entity) = Setup();
        using var _r = runner;
        var script = new TweenScript();
        entity.Add(script);
        runner.Tick(1 / 60f);
        script.Slot.Run(script.BounceUp());
        Run(runner, 0.3f);
        Assert.Equal(["start"], script.Events);
        Run(runner, 0.3f);
        Assert.Equal(["start", "up"], script.Events);
        Run(runner, 0.35f);
        Assert.Equal(["start", "up", "big"], script.Events);
        Assert.Equal(new Vector3(2), entity.Transform.Scale);
    }

    [Fact]
    public void PunchAndShake_SettleBack()
    {
        var (runner, entity) = Setup();
        using var _r = runner;
        entity.Transform.Position = new Vector3(1, 1, 1);
        entity.Transform.Shake(0.5f, 0.3f);
        Run(runner, 0.1f);
        Assert.NotEqual(new Vector3(1, 1, 1), entity.Transform.Position);
        Run(runner, 0.3f);
        Assert.Equal(new Vector3(1, 1, 1), entity.Transform.Position);
        entity.Transform.PunchScale(new Vector3(0.3f), 0.3f);
        Run(runner, 0.4f);
        Assert.Equal(Vector3.One, entity.Transform.Scale);
    }

    // ---------------------------------------------------------------- maths

    [Fact]
    public void Eases_StartAtZero_AndEndAtOne()
    {
        var eases = typeof(Ease).GetMethods().Where(m => m.ReturnType == typeof(float) && m.GetParameters() is [{ ParameterType: var p }] && p == typeof(float));
        foreach (var ease in eases)
        {
            Assert.Equal(0, (float)ease.Invoke(null, [0f])!, 3);
            Assert.Equal(1, (float)ease.Invoke(null, [1f])!, 3);
        }
        Assert.Equal(0.5f, Ease.Steps(4)(0.6f));
        Assert.Equal(1f, Ease.ThereAndBack(Ease.Linear)(0.5f));
        Assert.Equal(1.2f, Ease.Curve(0, 1.2f, 1)(0.5f), 3);
    }

    [Fact]
    public void VectorAndRotationHelpers()
    {
        Assert.Equal(new Vector3(1, 0, 0), Maths.ProjectOnPlane(new Vector3(1, 3, 0), Vector3.UnitY));
        Assert.Equal(new Vector3(1, 1, 0), Maths.Reflect(new Vector3(1, -1, 0), Vector3.UnitY));
        Assert.Equal(45, Maths.Angle(Vector3.UnitX, Maths.RotateTowards(Vector3.UnitX, Vector3.UnitZ, 45)), 2);
        Assert.Equal(new Vector3(0, 0, 0.5f), Maths.ClosestPointOnSegment(new Vector3(3, 0, 0.5f), Vector3.Zero, Vector3.UnitZ));
        Assert.Equal(new Vector3(1, 2.5f, -0.5f), Maths.Snap(new Vector3(1.2f, 2.4f, -0.6f), 0.5f));

        var look = Maths.LookRotation(Vector3.UnitX);
        Assert.True(Vector3.Distance(Vector3.Transform(-Vector3.UnitZ, look), Vector3.UnitX) < 1e-4f); // Geewiz looks along −Z
        var turn = Maths.FromToRotation(Vector3.UnitY, Vector3.UnitZ);
        Assert.True(Vector3.Distance(Vector3.Transform(Vector3.UnitY, turn), Vector3.UnitZ) < 1e-4f);
        Assert.Equal(new Vector3(10, 20, 0), Maths.ToEuler(Maths.Euler(10, 20, 0)), new VectorTolerance(0.01f));
        Assert.Equal(90, Maths.Angle(Quaternion.Identity, Maths.AngleAxis(90, Vector3.UnitY)), 2);
    }

    [Fact]
    public void CurvesAndSprings()
    {
        Assert.Equal(new Vector3(1, 1, 0), Maths.Bezier(Vector3.Zero, new Vector3(1, 2, 0), new Vector3(2, 0, 0), 0.5f));
        var path = new[] { Vector3.Zero, Vector3.UnitX, new Vector3(2, 1, 0) };
        Assert.Equal(Vector3.UnitX, Maths.Path(path, 0.5f));
        Assert.Equal(path[^1], Maths.Path(path, 1));

        float x = 0, v = 0;
        var overshot = false;
        for (var i = 0; i < 240; i++)
        {
            x = Maths.Spring(x, 1, ref v, frequency: 2, damping: 0.2f, deltaTime: 1 / 60f);
            overshot |= x > 1.05f;
        }
        Assert.True(overshot);
        Assert.Equal(1, x, 1);
        // Stable even with a huge step.
        float y = 0, w = 0;
        y = Maths.Spring(y, 1, ref w, 20, 1, 1f);
        Assert.InRange(y, 0, 1.01f);
    }

    [Fact]
    public void RandomHelpers()
    {
        Maths.Seed(5);
        Assert.All(Enumerable.Range(0, 100).Select(_ => Maths.InsideUnitCircle()), p => Assert.True(p.Length() <= 1));
        Assert.All(Enumerable.Range(0, 100).Select(_ => Maths.OnUnitSphere()), p => Assert.Equal(1, p.Length(), 3));
        var picks = Enumerable.Range(0, 2000).Select(_ => Maths.PickWeighted(("common", 9f), ("rare", 1f))).Count(p => p == "rare");
        Assert.InRange(picks, 120, 300);
        var list = Enumerable.Range(0, 20).ToList();
        Maths.Shuffle(list);
        Assert.Equal(Enumerable.Range(0, 20), list.Order());
    }

    [Fact]
    public void LaunchVelocity_LandsOnTheTarget()
    {
        var from = new Vector3(0, 1, 0);
        var to = new Vector3(8, 0, -3);
        var velocity = Physics.LaunchVelocity(from, to, arcHeight: 3);
        var arc = Physics.Trajectory(from, velocity, seconds: 5, points: 2000);
        var landing = arc.Zip(arc.Skip(1)).First(p => p.First.Y >= 0 && p.Second.Y < 0 && p.First.X > 1).First;
        Assert.True(Vector3.Distance(landing, to) < 0.1f, landing.ToString());
        Assert.Equal(4, arc.Max(p => p.Y), 1); // 3 m above the higher end
    }

    sealed class VectorTolerance(float tolerance) : IEqualityComparer<Vector3>
    {
        public bool Equals(Vector3 a, Vector3 b) => Vector3.Distance(a, b) <= tolerance;
        public int GetHashCode(Vector3 v) => 0;
    }
}
