using System.Collections.Concurrent;

namespace Geewiz;

/// <summary>A queue of work for one thread to run later. <see cref="MainThread"/> is the game's.</summary>
public sealed class WorkQueue
{
    readonly ConcurrentQueue<Action> _queue = new();

    public void Post(Action action) => _queue.Enqueue(action);

    /// <summary>How many posted actions are waiting.</summary>
    public int Pending => _queue.Count;

    /// <summary>Runs the waiting actions. Stops early after <paramref name="budgetMilliseconds"/> so one frame is never swallowed. Returns how many ran.</summary>
    public int Pump(double budgetMilliseconds = 4)
    {
        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        var ran = 0;
        while (_queue.TryDequeue(out var action))
        {
            try { action(); }
            catch (Exception e) { Core.Log.Error($"A main-thread job failed: {e.Message}"); }
            ran++;
            if (System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds > budgetMilliseconds) break;
        }
        return ran;
    }
}

/// <summary>
/// Work handed back to the game's main thread. Background work (generating terrain, baking, loading) finishes somewhere else, but scenes, components
/// and graphics may only be touched from the main thread: <see cref="Post"/> queues the finishing step, and the game calls <see cref="Pump"/> every frame.
/// </summary>
public static class MainThread
{
    internal static readonly WorkQueue Queue = new();

    /// <summary>Runs <paramref name="action"/> on the main thread, at the next <see cref="Pump"/>.</summary>
    public static void Post(Action action) => Queue.Post(action);

    /// <summary>How many posted actions are waiting.</summary>
    public static int Pending => Queue.Pending;

    /// <summary>Runs the waiting actions (called by the game loop each frame); see <see cref="WorkQueue.Pump"/>.</summary>
    public static int Pump(double budgetMilliseconds = 4) => Queue.Pump(budgetMilliseconds);
}

/// <summary>A piece of background work and what it produced.</summary>
public sealed class Job<T>
{
    readonly CancellationTokenSource _cancel = new();
    readonly Task<T> _task;

    internal Job(Func<CancellationToken, T> work) => _task = Task.Run(() => work(_cancel.Token), _cancel.Token);

    public bool IsDone => _task.IsCompleted;
    public bool IsCanceled => _task.IsCanceled;
    public bool IsFaulted => _task.IsFaulted;

    /// <summary>The error, if the work threw.</summary>
    public Exception? Error => _task.Exception?.GetBaseException();

    /// <summary>The result. Waits if the work isn't finished (so check <see cref="IsDone"/> first on the main thread).</summary>
    public T Result => _task.GetAwaiter().GetResult();

    /// <summary>Asks the work to stop (it must watch its token to notice).</summary>
    public void Cancel() => _cancel.Cancel();

    /// <summary>Runs <paramref name="onDone"/> on the main thread with the result once the work finishes (not if it failed or was cancelled).</summary>
    public Job<T> Then(Action<T> onDone)
    {
        _task.ContinueWith(t =>
        {
            if (t.IsCompletedSuccessfully) MainThread.Post(() => onDone(t.Result));
        }, TaskScheduler.Default);
        return this;
    }

    /// <summary>Runs <paramref name="onError"/> on the main thread if the work throws.</summary>
    public Job<T> OnError(Action<Exception> onError)
    {
        _task.ContinueWith(t =>
        {
            if (t.IsFaulted) MainThread.Post(() => onError(t.Exception!.GetBaseException()));
        }, TaskScheduler.Default);
        return this;
    }
}

/// <summary>
/// Doing work off the main thread: one-off background jobs with a result, and parallel loops that use every core. Typical uses: generating a terrain
/// tile, baking a mesh, filtering a height field, filling a noise texture. Never touch scenes or components inside a job: compute plain data, then hand it
/// back with <see cref="Job{T}.Then"/>.
/// </summary>
public static class Jobs
{
    /// <summary>Starts <paramref name="work"/> on a background thread.</summary>
    public static Job<T> Run<T>(Func<CancellationToken, T> work) => new(work);

    /// <summary>Starts <paramref name="work"/> on a background thread.</summary>
    public static Job<bool> Run(Action<CancellationToken> work) => new(token => { work(token); return true; });

    /// <summary>Runs <paramref name="body"/> for each index in [from, to), spread over the cores. Loop iterations must not depend on each other.</summary>
    public static void ParallelFor(int from, int to, Action<int> body)
    {
        if (to - from <= 0) return;
        if (to - from == 1) { body(from); return; }
        Parallel.For(from, to, body);
    }

    /// <summary>Runs <paramref name="body"/> for every cell of a width × height grid, one row per task.</summary>
    public static void ParallelFor2D(int width, int height, Action<int, int> body) =>
        ParallelFor(0, height, y => { for (var x = 0; x < width; x++) body(x, y); });
}
