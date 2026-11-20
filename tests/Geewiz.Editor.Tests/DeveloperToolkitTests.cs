using System.Numerics;

namespace Geewiz.Editor.Tests;

public class DeveloperToolkitTests
{
    [Fact]
    public void TimerSchedulerAndCooldown_HandleLargeFramesAndCancellation()
    {
        var repeating = new Timer(.5f, repeat: true);
        Assert.Equal(2, repeating.Tick(1.2f));
        Assert.Equal(.2f, repeating.Elapsed, 4);

        var calls = 0; using var scheduler = new Scheduler();
        scheduler.Every(.25f, () => calls++, "pulse");
        scheduler.Tick(.8f);
        Assert.Equal(3, calls);
        Assert.True(scheduler.Cancel("pulse"));
        scheduler.Tick(1);
        Assert.Equal(3, calls);

        var cooldown = new Cooldown(1);
        Assert.True(cooldown.TryUse()); Assert.False(cooldown.TryUse());
        cooldown.Tick(1); Assert.True(cooldown.TryUse());
    }

    [Fact]
    public void RandomStream_IsRepeatableAndProvidesWeightedSpatialChoices()
    {
        var a = new RandomStream(42); var b = new RandomStream(42);
        Assert.Equal(Enumerable.Range(0, 20).Select(_ => a.Int(1000)), Enumerable.Range(0, 20).Select(_ => b.Int(1000)));
        Assert.InRange(a.InsideCircle().Length(), 0, 1);
        Assert.InRange(a.InsideSphere().Length(), 0, 1);
        Assert.Equal("only", a.Weighted([("never", 0), ("only", 1)]));
        var values = Enumerable.Range(0, 20).ToList(); a.Shuffle(values);
        Assert.Equal(Enumerable.Range(0, 20), values.Order());
    }

    sealed class Context { public int Value; public readonly List<string> Events = []; }
    sealed class State(string name) : IState<Context>
    {
        public void Enter(Context c) => c.Events.Add("enter " + name);
        public void Update(Context c, float deltaTime) => c.Value++;
        public void Exit(Context c) => c.Events.Add("exit " + name);
    }

    [Fact]
    public void StateMachine_TransitionsAndRestoresPushedStates()
    {
        var context = new Context();
        var machine = new StateMachine<Context>(context).Add("idle", new State("idle")).Add("run", new State("run")).Add("pause", new State("pause"))
            .Transition("idle", "run", c => c.Value >= 1);
        machine.Start("idle"); machine.Update(.1f); machine.Update(.1f);
        Assert.Equal("run", machine.CurrentName);
        machine.Push("pause"); Assert.Equal("pause", machine.CurrentName);
        Assert.True(machine.Pop()); Assert.Equal("run", machine.CurrentName);
        Assert.Contains("exit idle", context.Events);
    }

    [Fact]
    public void PoolsRingBuffersAndSpatialHashes_ReuseAndBoundData()
    {
        var made = 0; var pool = new ObjectPool<List<int>>(() => { made++; return []; }, list => list.Clear());
        var list = pool.Get(); list.Add(1); Assert.True(pool.Return(list));
        Assert.Same(list, pool.Get()); Assert.Empty(list); Assert.Equal(1, made);

        var ring = new RingBuffer<int>(3); foreach (var value in new[] { 1, 2, 3, 4 }) ring.Add(value);
        Assert.Equal([2, 3, 4], ring);

        var spatial = new SpatialHash<string>(2); spatial.Set("near", Vector3.Zero); spatial.Set("far", new Vector3(50));
        Assert.Contains("near", spatial.Near(Vector3.Zero, 1)); Assert.DoesNotContain("far", spatial.Near(Vector3.Zero, 1));
    }

    [Fact]
    public void SignalsReactiveValuesAndSubscriptions_AreLifetimeSafe()
    {
        var signal = new Signal<int>(); var total = 0;
        using (signal.Listen(value => total += value)) signal.Emit(2);
        signal.Emit(10); Assert.Equal(2, total);
        signal.Once(value => total += value); signal.Emit(3); signal.Emit(3); Assert.Equal(5, total);

        var observed = new ObservableValue<int>(1); var changes = 0;
        observed.Changed.Listen(_ => changes++); observed.Value = 1; observed.Value = 2;
        Assert.Equal(1, changes);
    }

    [Fact]
    public void RuntimeCommandsUndoAndRedo()
    {
        var value = 0; var history = new CommandHistory();
        history.Execute(new GameCommand(() => value += 4, () => value -= 4));
        Assert.Equal(4, value); Assert.True(history.Undo()); Assert.Equal(0, value);
        Assert.True(history.Redo()); Assert.Equal(4, value);
    }

    [Fact]
    public void TagsTextAndUnits_AvoidStringAndConversionBoilerplate()
    {
        GameId a = " Enemy "; GameId b = "enemy"; Assert.Equal(a, b);
        var tags = new TagSet(); tags.Add(a); tags.Add("poisoned");
        Assert.True(tags.HasAll("enemy", "poisoned"));
        Assert.Equal("2 wolves", Texts.Plural(2, "wolf", "wolves"));
        Assert.Equal("1:05", Texts.Duration(65));
        Assert.Equal("Player health", Texts.Humanize("playerHealth"));
        Assert.Equal(1000, Units.KilometresToMetres(1));
        Assert.Equal(36, Units.MetresPerSecondToKilometresPerHour(10));
    }

    [Fact]
    public void Geometry_HandlesBarycentricsIntersectionsAndBounds()
    {
        var triangle = new Triangle(Vector3.Zero, Vector3.UnitX, Vector3.UnitY);
        var point = new Vector3(.25f, .25f, 0); var barycentric = Geometry.Barycentric(point, triangle);
        Assert.True(Geometry.Contains(triangle, point)); Assert.True(Vector3.Distance(point, triangle.Point(barycentric)) < 1e-5f);
        Assert.True(Geometry.RayPlane(new Ray(new(0, 1, 0), -Vector3.UnitY), Vector3.Zero, Vector3.UnitY, out var planeDistance));
        Assert.Equal(1, planeDistance, 5);
        Assert.True(Geometry.RaySphere(new Ray(new(0, 0, 3), -Vector3.UnitZ), Vector3.Zero, 1, out var sphereDistance));
        Assert.Equal(2, sphereDistance, 5);
    }

    sealed record SaveGame(string Name, int Level);

    [Fact]
    public void Saves_AreAtomicVersionedCompressedAndMigratable()
    {
        using var directory = new TempDir(); var before = Saves.Root;
        try
        {
            Saves.Root = directory.Path;
            Saves.Save("slot-1", new SaveGame("Ada", 4), version: 2, compressed: true);
            Assert.True(Saves.Exists("slot-1"));
            Assert.Equal(new SaveGame("Ada", 4), Saves.Load<SaveGame>("slot-1"));
            Assert.Equal(2, Assert.Single(Saves.List()).Version);
            var migrated = Saves.Load("slot-1", (version, json) => new SaveGame(json.GetProperty("name").GetString()!, json.GetProperty("level").GetInt32() + version));
            Assert.Equal(6, migrated!.Level);
            Assert.True(Saves.Delete("slot-1")); Assert.False(Saves.Exists("slot-1"));
        }
        finally { Saves.Root = before; }
    }
}
