using System.Runtime.CompilerServices;
using Geewiz.Core;

namespace Geewiz;

/// <summary>
/// A routine: a piece of behaviour that runs over several frames, written as an <c>async Routine</c> method.
/// A <c>Routine</c> field is a slot that runs at most one routine at a time: <c>Run</c> stops whatever the slot
/// was running (its <c>finally</c> blocks run, so it can tidy up) and starts the new one.
/// <code>
/// Routine move;                                   // one movement at a time
/// void OnHover() => move.Run(Lift(0.2f));
/// void OnClick() => move.Run(FlyTo(hand));        // the lift stops; the flight starts
///
/// async Routine FlyTo(Vector3 target)
/// {
///     while (Vector3.Distance(Position, target) > 0.01f)
///     {
///         Position = Vector3.Lerp(Position, target, 10 * Time.Delta);
///         await Wait.Frame();
///     }
/// }
/// </code>
/// Routine methods don't start when called, only when run in a slot (<c>slot.Run(...)</c>), started on their
/// own (<c>Run(...)</c> in a script) or awaited by another routine. They run on the game loop (no threads),
/// stop when their object is destroyed, and pause while it's inactive or its script is turned off.
/// </summary>
[AsyncMethodBuilder(typeof(RoutineBuilder))]
public struct Routine
{
    internal RoutineState? State;

    internal Routine(RoutineState state) => State = state;

    /// <summary>Stops what this slot is running (if anything), then runs <paramref name="routine"/> in it.</summary>
    public Routine Run(Routine routine)
    {
        if (State is { } current && current != routine.State) current.Stop();
        this = routine;
        routine.State?.Begin();
        return this;
    }

    /// <summary>Stops the routine (its <c>finally</c> blocks run). The slot is then idle.</summary>
    public void Stop() => State?.Stop();

    /// <summary>Started and not yet finished or stopped.</summary>
    public readonly bool IsRunning => State?.Status == RoutineStatus.Running;

    /// <summary>The routine method's name ("FlyTo"), or null for an empty slot.</summary>
    public readonly string? Name => State?.Name;

    public readonly RoutineStatus Status => State?.Status ?? RoutineStatus.Idle;

    /// <summary>Waits for the routine to finish (or be stopped). Awaiting one that hasn't started starts it.</summary>
    public readonly RoutineAwaiter GetAwaiter() => new(State, RoutineState.Current);

    /// <summary>What the Inspector shows: "FlyTo · 0.4s", "done: FlyTo", or "idle".</summary>
    public override readonly string ToString() => State switch
    {
        null => "idle",
        { Status: RoutineStatus.Running } s => $"{s.Name} · {MathF.Max(0, Time.Elapsed - s.StartedAt):0.0}s",
        { Status: RoutineStatus.NotStarted } s => $"{s.Name} (not started)",
        var s => $"idle (last: {s.Name}, {s.Status.ToString().ToLowerInvariant()})",
    };
}

public enum RoutineStatus { Idle, NotStarted, Running, Done, Stopped, Failed }

/// <summary>Things a routine can <c>await</c>.</summary>
public static class Wait
{
    /// <summary>Until the next frame.</summary>
    public static WaitAwaiter Frame() => new(WaitKind.Frame, 0, null);

    /// <summary>For a number of seconds of game time.</summary>
    public static WaitAwaiter Seconds(float seconds) => new(WaitKind.Until, Time.Elapsed + MathF.Max(0, seconds), null);

    /// <summary>Until <paramref name="condition"/> is true (checked once a frame).</summary>
    public static WaitAwaiter Until(Func<bool> condition) => new(WaitKind.Condition, 0, condition);

    /// <summary>While <paramref name="condition"/> is true.</summary>
    public static WaitAwaiter While(Func<bool> condition) => new(WaitKind.Condition, 0, () => !condition());

    /// <summary>Until a task (a leaderboard's answer, a file read) has finished; then read its <c>Result</c>.</summary>
    public static WaitAwaiter For(Task task) => Until(() => task.IsCompleted);
}

public enum WaitKind { Frame, Until, Condition }

/// <summary>The awaiter behind <see cref="Wait"/>. If the routine is stopped while waiting, the await throws so its <c>finally</c> blocks run.</summary>
public readonly struct WaitAwaiter : ICriticalNotifyCompletion
{
    readonly WaitKind _kind;
    readonly float _until;
    readonly Func<bool>? _condition;
    readonly RoutineState? _routine;

    internal WaitAwaiter(WaitKind kind, float until, Func<bool>? condition)
    {
        (_kind, _until, _condition) = (kind, until, condition);
        _routine = RoutineState.Current;
    }

    public WaitAwaiter GetAwaiter() => this;

    public bool IsCompleted => _routine?.Stopping == true || (_kind == WaitKind.Condition && _condition!());

    public void OnCompleted(Action continuation) => UnsafeOnCompleted(continuation);

    public void UnsafeOnCompleted(Action continuation)
    {
        if (RoutineScheduler.Active is { } scheduler) scheduler.Add(new RoutineScheduler.Waiting(_routine, _kind, _until, _condition, null, continuation));
        else Log.Warning("Routines run while the game is playing; this wait will never end.");
    }

    public void GetResult()
    {
        if (_routine?.Stopping == true) throw new RoutineStoppedException();
    }
}

/// <summary>The awaiter for <c>await someRoutine</c>.</summary>
public readonly struct RoutineAwaiter : ICriticalNotifyCompletion
{
    readonly RoutineState? _awaited;
    readonly RoutineState? _waiter;

    internal RoutineAwaiter(RoutineState? awaited, RoutineState? waiter) => (_awaited, _waiter) = (awaited, waiter);

    public bool IsCompleted => _awaited is null || _awaited.IsFinished || _waiter?.Stopping == true;

    public void OnCompleted(Action continuation) => UnsafeOnCompleted(continuation);

    public void UnsafeOnCompleted(Action continuation)
    {
        if (_awaited is null) { continuation(); return; }
        if (_awaited.Status == RoutineStatus.NotStarted)
        {
            _awaited.Parent = _waiter; // stopping the waiter stops this one too
            _awaited.Begin();
        }
        if (_awaited.IsFinished) { continuation(); return; }
        var awaited = _awaited;
        if (RoutineScheduler.Active is { } scheduler) scheduler.Add(new RoutineScheduler.Waiting(_waiter, WaitKind.Condition, 0, () => awaited.IsFinished, awaited, continuation));
    }

    public void GetResult()
    {
        if (_waiter?.Stopping == true) throw new RoutineStoppedException();
    }
}

/// <summary>Thrown at a stopped routine's await, so its <c>finally</c> blocks run. The routine system catches it.</summary>
public sealed class RoutineStoppedException() : OperationCanceledException("The routine was stopped.");

/// <summary>A running (or finished) routine: its compiled state machine, status and owner.</summary>
internal sealed class RoutineState
{
    /// <summary>The routine whose code is running right now (single-threaded game loop).</summary>
    [ThreadStatic] internal static RoutineState? Current;

    IAsyncStateMachine? _machine;
    Action? _moveNext;

    public RoutineStatus Status { get; private set; } = RoutineStatus.NotStarted;
    public string Name { get; private set; } = "Routine";
    public float StartedAt { get; private set; }
    public Script? Owner { get; private set; }
    public RoutineState? Parent { get; set; }

    /// <summary>Stop was asked for: awaits throw until the routine has unwound.</summary>
    public bool Stopping { get; private set; }

    public bool IsFinished => Status is RoutineStatus.Done or RoutineStatus.Stopped or RoutineStatus.Failed;

    public void SetMachine(IAsyncStateMachine machine)
    {
        _machine = machine;
        Name = NameOf(machine.GetType().Name);
        _moveNext = MoveNext;
    }

    /// <summary>"&lt;FlyTo&gt;d__3" → "FlyTo".</summary>
    static string NameOf(string machineType)
    {
        var start = machineType.IndexOf('<');
        var end = machineType.IndexOf('>');
        return start >= 0 && end > start + 1 ? machineType[(start + 1)..end].Trim('<') : machineType;
    }

    public Action MoveNextAction => _moveNext ?? (() => { });

    public void Begin()
    {
        if (Status != RoutineStatus.NotStarted) return;
        Status = RoutineStatus.Running;
        StartedAt = Time.Elapsed;
        Owner = ScriptRunner.CurrentScript ?? Parent?.Owner;
        MoveNext();
    }

    void MoveNext()
    {
        if (_machine is null || IsFinished) return;
        var previous = Current;
        Current = this;
        try { _machine.MoveNext(); }
        finally { Current = previous; }
    }

    /// <summary>Stops it: waiting routines are woken so their awaits throw and <c>finally</c> blocks run.</summary>
    public void Stop()
    {
        if (Status == RoutineStatus.NotStarted)
        {
            Status = RoutineStatus.Stopped;
            return;
        }
        if (Status != RoutineStatus.Running || Stopping) return;
        Stopping = true;
        RoutineScheduler.Active?.StopChildrenOf(this);
        if (Current == this) return; // stopping itself: its next await throws
        RoutineScheduler.Active?.Wake(this);
        if (!IsFinished && Current != this && !RoutineScheduler.WaitingFor(this)) Finish(RoutineStatus.Stopped);
    }

    /// <summary>Its object went away (destroyed, or its script replaced by a reload): dropped without running more of its code.</summary>
    public void Abandon()
    {
        if (IsFinished) return;
        Stopping = true;
        Finish(RoutineStatus.Stopped);
    }

    public void Complete() => Finish(RoutineStatus.Done);

    public void Fail(Exception error)
    {
        if (error is OperationCanceledException && Stopping)
        {
            Finish(RoutineStatus.Stopped);
            return;
        }
        Finish(RoutineStatus.Failed);
        Log.Error($"Routine {Name}{(Owner?.Entity is { } e ? $" on \"{e.Name}\"" : "")} failed: {error}");
    }

    void Finish(RoutineStatus status)
    {
        if (IsFinished) return;
        Status = status;
        _machine = null; // let it go
    }
}

/// <summary>Runs waiting routines' continuations on the game loop. One per <see cref="ScriptRunner"/>.</summary>
internal sealed class RoutineScheduler
{
    [ThreadStatic] internal static RoutineScheduler? Active;

    internal sealed record Waiting(RoutineState? Routine, WaitKind Kind, float Until, Func<bool>? Condition, RoutineState? Awaited, Action Continuation)
    {
        public long Frame;
    }

    readonly List<Waiting> _waiting = [];
    long _frame;

    public void Add(Waiting waiting)
    {
        waiting.Frame = _frame;
        _waiting.Add(waiting);
    }

    internal static bool WaitingFor(RoutineState routine) => Active?._waiting.Any(w => w.Routine == routine) == true;

    /// <summary>Once a frame, after scripts' Update: resumes routines whose wait is over.</summary>
    public void Tick()
    {
        foreach (var waiting in _waiting.ToList())
        {
            if (!_waiting.Contains(waiting)) continue;
            var routine = waiting.Routine;
            if (routine is { IsFinished: true }) { _waiting.Remove(waiting); continue; }
            if (routine?.Owner is { } owner)
            {
                if (owner.Entity is null || owner.Entity.Scene is null) // destroyed, or replaced by a reload
                {
                    _waiting.Remove(waiting);
                    routine.Abandon();
                    continue;
                }
                if (!owner.Enabled || !owner.Entity.IsActiveInHierarchy()) continue; // paused
            }
            var ready = routine?.Stopping == true || waiting.Kind switch
            {
                WaitKind.Frame => waiting.Frame < _frame,
                WaitKind.Until => Time.Elapsed >= waiting.Until,
                _ => Ready(waiting),
            };
            if (!ready) continue;
            _waiting.Remove(waiting);
            Resume(waiting);
        }
        _frame++; // waits for "the next frame" made during this one resume next tick
    }

    static bool Ready(Waiting waiting)
    {
        try { return waiting.Condition!(); }
        catch (Exception e)
        {
            Log.Error($"A Wait.Until condition in {waiting.Routine?.Name ?? "a routine"} threw: {e.Message}");
            return true;
        }
    }

    /// <summary>Wakes a stopping routine now, so its <c>finally</c> blocks run at once.</summary>
    public void Wake(RoutineState routine)
    {
        foreach (var waiting in _waiting.Where(w => w.Routine == routine).ToList())
        {
            _waiting.Remove(waiting);
            Resume(waiting);
        }
    }

    public void StopChildrenOf(RoutineState parent)
    {
        foreach (var child in _waiting.Select(w => w.Awaited).OfType<RoutineState>().Where(c => c.Parent == parent).Distinct().ToList())
            child.Stop();
    }

    static void Resume(Waiting waiting)
    {
        var previous = RoutineState.Current;
        RoutineState.Current = waiting.Routine;
        try { waiting.Continuation(); }
        finally { RoutineState.Current = previous; }
    }

    /// <summary>Play mode ended: everything is dropped.</summary>
    public void Clear()
    {
        foreach (var waiting in _waiting) waiting.Routine?.Abandon();
        _waiting.Clear();
    }
}

/// <summary>Lets the compiler build <c>async Routine</c> methods. They start "cold": nothing runs until the routine is run or awaited.</summary>
public struct RoutineBuilder
{
    RoutineState? _state;

    public static RoutineBuilder Create() => default;

    public Routine Task => new(_state ??= new RoutineState());

    public void Start<TStateMachine>(ref TStateMachine stateMachine) where TStateMachine : IAsyncStateMachine
    {
        _state ??= new RoutineState();
        // Box once (a struct state machine becomes a class), keeping our state reference in its builder copy.
        IAsyncStateMachine boxed = stateMachine;
        boxed.SetStateMachine(boxed);
        _state.SetMachine(boxed);
    }

    public void SetStateMachine(IAsyncStateMachine stateMachine) { }

    public void SetResult() => _state?.Complete();

    public void SetException(Exception exception) => _state?.Fail(exception);

    public void AwaitOnCompleted<TAwaiter, TStateMachine>(ref TAwaiter awaiter, ref TStateMachine stateMachine)
        where TAwaiter : INotifyCompletion where TStateMachine : IAsyncStateMachine =>
        awaiter.OnCompleted(_state!.MoveNextAction);

    public void AwaitUnsafeOnCompleted<TAwaiter, TStateMachine>(ref TAwaiter awaiter, ref TStateMachine stateMachine)
        where TAwaiter : ICriticalNotifyCompletion where TStateMachine : IAsyncStateMachine =>
        awaiter.UnsafeOnCompleted(_state!.MoveNextAction);
}
