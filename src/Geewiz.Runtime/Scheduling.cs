namespace Geewiz;

/// <summary>A resettable countdown or stopwatch, advanced explicitly so callers choose scaled or unscaled time.</summary>
public sealed class Timer(float seconds = 0, bool repeat = false)
{
    public float Duration { get; set; } = MathF.Max(0, seconds);
    public float Elapsed { get; private set; }
    public bool Repeat { get; set; } = repeat;
    public bool Paused { get; set; }
    public bool Finished { get; private set; }
    public float Remaining => MathF.Max(0, Duration - Elapsed);
    public float Progress => Duration <= 0 ? 1 : Math.Clamp(Elapsed / Duration, 0, 1);

    /// <summary>Advances and returns how many times the timer fired (more than one after a long repeating frame).</summary>
    public int Tick(float deltaTime)
    {
        if (Paused || Finished || deltaTime <= 0) return 0;
        if (Duration <= 0) { Finished = !Repeat; return 1; }
        Elapsed += deltaTime;
        var fired = (int)(Elapsed / Duration);
        if (fired == 0) return 0;
        if (Repeat) Elapsed %= Duration;
        else { Elapsed = Duration; Finished = true; fired = 1; }
        return fired;
    }

    public void Reset(float? seconds = null)
    {
        if (seconds is { } value) Duration = MathF.Max(0, value);
        Elapsed = 0; Finished = false; Paused = false;
    }
}

/// <summary>Named delayed and repeating actions, cancellable as a group. Call <see cref="Tick"/> from Update.</summary>
public sealed class Scheduler : IDisposable
{
    sealed class Job(string? id, float delay, bool repeat, Action action)
    {
        public readonly string? Id = id;
        public readonly Timer Timer = new(delay, repeat);
        public readonly Action Action = action;
        public bool Cancelled;
    }
    readonly List<Job> _jobs = [];
    bool _disposed;

    public int Count => _jobs.Count(j => !j.Cancelled);
    public void After(float seconds, Action action, string? id = null) => Add(seconds, false, action, id);
    public void Every(float seconds, Action action, string? id = null) => Add(seconds, true, action, id);
    void Add(float seconds, bool repeat, Action action, string? id)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (id is not null) Cancel(id);
        _jobs.Add(new Job(id, seconds, repeat, action));
    }
    public bool Cancel(string id)
    {
        var found = false;
        foreach (var job in _jobs.Where(j => j.Id == id && !j.Cancelled)) { job.Cancelled = true; found = true; }
        return found;
    }
    public void Tick(float deltaTime)
    {
        foreach (var job in _jobs.ToArray())
            if (!job.Cancelled)
                for (var i = job.Timer.Tick(deltaTime); i > 0 && !job.Cancelled; i--) job.Action();
        _jobs.RemoveAll(j => j.Cancelled || j.Timer.Finished);
    }
    public void Clear() => _jobs.Clear();
    public void Dispose() { Clear(); _disposed = true; }
}

/// <summary>A simple ability cooldown.</summary>
public sealed class Cooldown(float seconds)
{
    public float Duration { get; set; } = MathF.Max(0, seconds);
    public float Remaining { get; private set; }
    public bool Ready => Remaining <= 0;
    public bool TryUse() { if (!Ready) return false; Remaining = Duration; return true; }
    public void Tick(float deltaTime) => Remaining = MathF.Max(0, Remaining - MathF.Max(0, deltaTime));
    public void Reset(bool ready = true) => Remaining = ready ? 0 : Duration;
}
