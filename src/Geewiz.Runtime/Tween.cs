using System.Numerics;
using System.Runtime.CompilerServices;
using Geewiz.Core;

namespace Geewiz;

/// <summary>How a looping tween goes round again.</summary>
public enum LoopMode
{
    /// <summary>Jump back to the start and play again.</summary>
    Restart,
    /// <summary>Play forwards, then backwards, then forwards...</summary>
    PingPong,
    /// <summary>Carry on from where it ended, adding the same change again (a step-by-step climb).</summary>
    Incremental,
}

/// <summary>
/// Something that plays over time: a <see cref="Tween{T}"/> (one value going somewhere) or a
/// <see cref="TweenSequence"/> (several, one after another or together). Settings chain, and it starts on its own
/// (on the next frame), so one line is enough:
/// <code>
/// Transform.MoveTo(new Vector3(0, 3, 0), 0.5f).Ease(Ease.OutBack).Delay(0.2f).OnDone(() => Log("up!"));
/// await Transform.ScaleTo(Vector3.Zero, 0.3f);   // inside a routine: wait for it to finish
/// </code>
/// Tweens play while the game is playing; ones attached to an object stop when it's destroyed.
/// </summary>
public abstract class Animation
{
    Func<float, float> _ease = Geewiz.Ease.Linear;
    Action? _onStart, _onDone, _onLoop;
    Action<float>? _onUpdate;
    float _delay;
    int _loops = 1, _loopsDone;
    float _time; // seconds into the current loop, after the delay
    bool _started;
    internal bool InSequence;

    /// <summary>One loop's length, in seconds.</summary>
    public float Duration { get; protected set; }

    /// <summary>The object it animates: destroying it stops the tween. Shortcuts like MoveTo set it.</summary>
    public Entity? Target { get; private set; }

    public LoopMode LoopMode { get; private set; } = LoopMode.Restart;
    public bool IsPlaying { get; private set; } = true;
    public bool IsDone { get; private set; }
    public bool IsKilled { get; private set; }

    /// <summary>Ignores <see cref="Time.Scale"/>: plays at real speed through slow motion and pauses.</summary>
    public bool IgnoresTimeScale { get; private set; }

    /// <summary>How far through the current loop, 0..1 (before easing).</summary>
    public float Progress => Duration <= 0 ? 1 : Math.Clamp(_time / Duration, 0, 1);

    /// <summary>Loops finished so far.</summary>
    public int CompletedLoops => _loopsDone;

    protected Animation()
    {
        if (TweenRunner.Active is { } runner) runner.Add(this);
        else Log.Warning("Tweens play while the game is playing; this one won't move.");
    }

    // ---------------------------------------------------------------- settings (chainable)

    /// <summary>The easing curve, e.g. <c>Ease.OutBack</c> (default: linear).</summary>
    public Animation Ease(Func<float, float> ease) { _ease = ease ?? Geewiz.Ease.Linear; return this; }

    /// <summary>Waits this many seconds before starting.</summary>
    public Animation Delay(float seconds) { _delay = MathF.Max(0, seconds); return this; }

    /// <summary>Plays <paramref name="times"/> times in all (-1: forever).</summary>
    public Animation Loop(int times = -1, LoopMode mode = LoopMode.Restart) { (_loops, LoopMode) = (times == 0 ? 1 : times, mode); return this; }

    /// <summary>Plays at real speed, ignoring <see cref="Time.Scale"/>.</summary>
    public Animation IgnoreTimeScale(bool ignore = true) { IgnoresTimeScale = ignore; return this; }

    /// <summary>Stops when <paramref name="entity"/> is destroyed.</summary>
    public Animation Attach(Entity? entity) { Target = entity; return this; }

    public Animation OnStart(Action action) { _onStart += action; return this; }
    public Animation OnUpdate(Action<float> action) { _onUpdate += action; return this; }
    public Animation OnLoop(Action action) { _onLoop += action; return this; }

    /// <summary>Runs when it finishes (not when it's killed).</summary>
    public Animation OnDone(Action action) { _onDone += action; return this; }

    // ---------------------------------------------------------------- control

    public void Pause() => IsPlaying = false;
    public void Play() => IsPlaying = true;

    /// <summary>Stops it where it is; <paramref name="complete"/> jumps to the end first.</summary>
    public void Kill(bool complete = false)
    {
        if (IsKilled) return;
        if (complete && !IsDone) Complete();
        IsKilled = true;
    }

    /// <summary>Jumps to the end (of the last loop) and finishes.</summary>
    public void Complete()
    {
        if (IsDone || IsKilled) return;
        Begin();
        _loopsDone = _loops > 0 ? _loops : _loopsDone + 1;
        Apply(1, endOfLoop: true);
        Finish();
    }

    /// <summary>Starts again from the beginning (and from the delay).</summary>
    public void Restart()
    {
        (_time, _loopsDone, IsDone, IsKilled, IsPlaying, _delayLeft) = (0, 0, false, false, true, _delay);
        _started = false;
        if (!InSequence && TweenRunner.Active is { } runner && !runner.Contains(this)) runner.Add(this);
    }

    /// <summary>Lets a routine <c>await</c> it: carries on when it's done (or killed).</summary>
    public WaitAwaiter GetAwaiter() => Wait.Until(() => IsDone || IsKilled).GetAwaiter();

    // ---------------------------------------------------------------- playing

    float? _delayLeft;

    /// <summary>Moves on by <paramref name="dt"/> seconds. False when it's finished.</summary>
    internal bool Advance(float dt)
    {
        if (IsKilled || IsDone) return false;
        if (Target is { } target && target.Scene is null) { Kill(); return false; } // its object was destroyed
        if (!IsPlaying) return true;

        _delayLeft ??= _delay;
        if (_delayLeft > 0)
        {
            _delayLeft -= dt;
            if (_delayLeft > 0) return true;
            dt = -_delayLeft.Value;
        }
        Begin();
        _time += dt;
        while (true)
        {
            if (Duration <= 0)
            {
                _loopsDone++;
                Apply(1, endOfLoop: true);
                break;
            }
            if (_time < Duration)
            {
                Apply(_time / Duration, endOfLoop: false);
                return true;
            }
            // A loop ended.
            _loopsDone++;
            var last = _loops > 0 && _loopsDone >= _loops;
            Apply(1, endOfLoop: true);
            if (last) break;
            _time -= Duration;
            _onLoop?.Invoke();
            NextLoop();
        }
        Finish();
        return false;
    }

    void Begin()
    {
        if (_started) return;
        _started = true;
        Start();
        _onStart?.Invoke();
    }

    void Finish()
    {
        IsDone = true;
        _onDone?.Invoke();
    }

    /// <summary>Shows the tween <paramref name="t"/> (0..1) through a loop: the current one, or the one that just ended.</summary>
    void Apply(float t, bool endOfLoop)
    {
        var loop = endOfLoop ? _loopsDone - 1 : _loopsDone;
        var forwards = LoopMode != LoopMode.PingPong || loop % 2 == 0; // ping-pong: odd loops play backwards
        Evaluate(_ease(forwards ? t : 1 - t), LoopMode == LoopMode.Incremental ? loop : 0);
        _onUpdate?.Invoke(t);
    }

    /// <summary>Called once, when it starts (after the delay): remember where things start from.</summary>
    protected abstract void Start();

    /// <summary>Shows the eased amount <paramref name="eased"/> (0..1, can overshoot) of loop number <paramref name="loop"/> (for incremental loops).</summary>
    protected abstract void Evaluate(float eased, int loop);

    /// <summary>A loop ended and another starts.</summary>
    protected virtual void NextLoop() { }

    /// <summary>For sequences: shows this child as it is <paramref name="seconds"/> into the sequence's loop (before its start: not at all).</summary>
    internal void ScrubTo(float seconds)
    {
        if (seconds < 0) return;
        Begin();
        var total = _delay + Duration * Math.Max(1, _loops);
        var t = Math.Clamp(seconds - _delay, 0, Math.Max(0, total - _delay));
        if (seconds < _delay) return;
        if (Duration <= 0) { Evaluate(_ease(1), 0); return; }
        var loop = Math.Min((int)(t / Duration), Math.Max(1, _loops) - 1);
        var within = Math.Clamp((t - loop * Duration) / Duration, 0, 1);
        var forwards = LoopMode != LoopMode.PingPong || loop % 2 == 0;
        Evaluate(_ease(forwards ? within : 1 - within), LoopMode == LoopMode.Incremental ? loop : 0);
        if (seconds >= total && !IsDone) Finish();
    }

    /// <summary>How long a sequence should give it: its delay and all its loops.</summary>
    internal float TotalLength => _delay + Duration * Math.Max(1, _loops);

    internal void ResetForSequence() => (_started, IsDone) = (false, false);
}

/// <summary>A value moving from where it is (or <see cref="From"/>) to a target. Make one with <see cref="Tween.To{T}"/> or a shortcut like MoveTo.</summary>
public sealed class Tween<T> : Animation where T : struct
{
    readonly Func<T> _get;
    readonly Action<T> _set;
    readonly Func<T, T, float, T> _lerp;
    T _target, _start, _end;
    T? _from;
    bool _relative;

    internal Tween(Func<T> get, Action<T> set, T target, float duration, Func<T, T, float, T> lerp)
    {
        (_get, _set, _target, _lerp) = (get, set, target, lerp);
        Duration = MathF.Max(0, duration);
    }

    /// <summary>Starts from this value instead of the current one.</summary>
    public Tween<T> From(T start) { _from = start; return this; }

    /// <summary>The target is an offset from the start (move 2 up, rather than to 2).</summary>
    public Tween<T> Relative() { _relative = true; return this; }

    // Chainable settings keep their type, so From and Relative can follow them.
    public new Tween<T> Ease(Func<float, float> ease) { base.Ease(ease); return this; }
    public new Tween<T> Delay(float seconds) { base.Delay(seconds); return this; }
    public new Tween<T> Loop(int times = -1, LoopMode mode = LoopMode.Restart) { base.Loop(times, mode); return this; }
    public new Tween<T> IgnoreTimeScale(bool ignore = true) { base.IgnoreTimeScale(ignore); return this; }
    public new Tween<T> Attach(Entity? entity) { base.Attach(entity); return this; }
    public new Tween<T> OnStart(Action action) { base.OnStart(action); return this; }
    public new Tween<T> OnUpdate(Action<float> action) { base.OnUpdate(action); return this; }
    public new Tween<T> OnLoop(Action action) { base.OnLoop(action); return this; }
    public new Tween<T> OnDone(Action action) { base.OnDone(action); return this; }

    protected override void Start()
    {
        _start = _from ?? _get();
        _end = _relative ? Add(_start, _target) : _target;
    }

    protected override void Evaluate(float eased, int loop)
    {
        // Incremental loops carry on from the last loop's end: start + (loop + eased) × change.
        _set(loop == 0 ? _lerp(_start, _end, eased) : _lerp(_start, _end, loop + eased));
    }

    static T Add(T a, T b) => (a, b) switch
    {
        (float x, float y) => (T)(object)(x + y),
        (Vector2 x, Vector2 y) => (T)(object)(x + y),
        (Vector3 x, Vector3 y) => (T)(object)(x + y),
        (Vector4 x, Vector4 y) => (T)(object)(x + y),
        (Color x, Color y) => (T)(object)new Color(x.R + y.R, x.G + y.G, x.B + y.B, x.A + y.A),
        (Quaternion x, Quaternion y) => (T)(object)(y * x),
        _ => b,
    };
}

/// <summary>
/// Several animations played in order (<see cref="Then"/>), alongside one another (<see cref="With"/>), with
/// gaps (<see cref="Wait"/>) and calls (<see cref="Call"/>). It's an animation too: loop it, ease nothing, await it.
/// </summary>
public sealed class TweenSequence : Animation
{
    readonly List<(float Start, Animation Animation)> _steps = [];
    readonly List<(float At, Action Action)> _calls = [];
    float _lastStart, _cursor, _played = -1;

    internal TweenSequence() { }

    /// <summary>Plays <paramref name="animation"/> after everything so far.</summary>
    public TweenSequence Then(Animation animation)
    {
        Adopt(animation);
        _lastStart = _cursor;
        _steps.Add((_cursor, animation));
        _cursor += animation.TotalLength;
        Duration = MathF.Max(Duration, _cursor);
        return this;
    }

    /// <summary>Plays <paramref name="animation"/> at the same time as the one added before it.</summary>
    public TweenSequence With(Animation animation)
    {
        Adopt(animation);
        _steps.Add((_lastStart, animation));
        Duration = MathF.Max(Duration, _lastStart + animation.TotalLength);
        _cursor = MathF.Max(_cursor, _lastStart + animation.TotalLength);
        return this;
    }

    /// <summary>A pause before whatever comes next.</summary>
    public TweenSequence Wait(float seconds)
    {
        _cursor += MathF.Max(0, seconds);
        _lastStart = _cursor;
        Duration = MathF.Max(Duration, _cursor);
        return this;
    }

    /// <summary>Calls <paramref name="action"/> at this point in the sequence.</summary>
    public TweenSequence Call(Action action)
    {
        _calls.Add((_cursor, action));
        return this;
    }

    // Chainable settings keep their type.
    public new TweenSequence Delay(float seconds) { base.Delay(seconds); return this; }
    public new TweenSequence Loop(int times = -1, LoopMode mode = LoopMode.Restart) { base.Loop(times, mode == LoopMode.PingPong ? LoopMode.Restart : mode); return this; }
    public new TweenSequence IgnoreTimeScale(bool ignore = true) { base.IgnoreTimeScale(ignore); return this; }
    public new TweenSequence Attach(Entity? entity) { base.Attach(entity); return this; }
    public new TweenSequence OnDone(Action action) { base.OnDone(action); return this; }

    void Adopt(Animation animation)
    {
        animation.InSequence = true; // the sequence plays it now, not the runner
        TweenRunner.Active?.Remove(animation);
    }

    protected override void Start() { }

    protected override void Evaluate(float eased, int loop)
    {
        var seconds = eased * Duration; // sequences play linearly (their parts have their own easing)
        foreach (var (start, animation) in _steps) animation.ScrubTo(seconds - start);
        foreach (var (at, action) in _calls)
            if (at <= seconds && at > _played || at == 0 && _played < 0 && seconds >= 0) action();
        _played = seconds;
    }

    protected override void NextLoop()
    {
        _played = -1;
        foreach (var (_, animation) in _steps) animation.ResetForSequence();
    }
}

/// <summary>Making tweens: <c>Tween.To(() => value, v => value = v, 10f, 0.5f)</c>, sequences, and stopping them all.</summary>
public static class Tween
{
    public static Tween<float> To(Func<float> get, Action<float> set, float target, float seconds) => new(get, set, target, seconds, (a, b, t) => a + (b - a) * t);
    public static Tween<Vector2> To(Func<Vector2> get, Action<Vector2> set, Vector2 target, float seconds) => new(get, set, target, seconds, (a, b, t) => a + (b - a) * t);
    public static Tween<Vector3> To(Func<Vector3> get, Action<Vector3> set, Vector3 target, float seconds) => new(get, set, target, seconds, (a, b, t) => a + (b - a) * t);
    public static Tween<Vector4> To(Func<Vector4> get, Action<Vector4> set, Vector4 target, float seconds) => new(get, set, target, seconds, (a, b, t) => a + (b - a) * t);
    public static Tween<Color> To(Func<Color> get, Action<Color> set, Color target, float seconds) =>
        new(get, set, target, seconds, (a, b, t) => new Color(a.R + (b.R - a.R) * t, a.G + (b.G - a.G) * t, a.B + (b.B - a.B) * t, a.A + (b.A - a.A) * t));
    public static Tween<Quaternion> To(Func<Quaternion> get, Action<Quaternion> set, Quaternion target, float seconds) =>
        new(get, set, target, seconds, (a, b, t) => t is >= 0 and <= 1 ? Quaternion.Slerp(a, b, t) : Quaternion.Normalize(Quaternion.Lerp(a, b, t)));

    /// <summary>An empty sequence: add to it with Then, With, Wait and Call.</summary>
    public static TweenSequence Sequence() => new();

    /// <summary>A sequence that just waits, then calls <paramref name="action"/> (a timer).</summary>
    public static TweenSequence After(float seconds, Action action) => new TweenSequence().Wait(seconds).Call(action);

    /// <summary>Stops every tween on <paramref name="target"/> (<paramref name="complete"/>: jumping each to its end first).</summary>
    public static int Kill(Entity target, bool complete = false) => TweenRunner.Active?.Kill(a => a.Target == target, complete) ?? 0;

    /// <summary>Stops every tween.</summary>
    public static int KillAll(bool complete = false) => TweenRunner.Active?.Kill(_ => true, complete) ?? 0;

    /// <summary>Tweens playing now.</summary>
    public static int Playing => TweenRunner.Active?.Count ?? 0;
}

/// <summary>Shortcuts for the usual things to animate.</summary>
public static class TweenShortcuts
{
    /// <summary>Moves to a position (relative to the parent, like <see cref="Transform.Position"/>).</summary>
    public static Tween<Vector3> MoveTo(this Transform t, Vector3 position, float seconds) =>
        Tween.To(() => t.Position, v => t.Position = v, position, seconds).Attach(t.Owner);

    /// <summary>Moves by an offset from wherever it is when the tween starts.</summary>
    public static Tween<Vector3> MoveBy(this Transform t, Vector3 offset, float seconds) => t.MoveTo(offset, seconds).Relative();

    /// <summary>Moves to a world position, whatever the parents.</summary>
    public static Tween<Vector3> MoveToWorld(this Transform t, Vector3 position, float seconds) =>
        Tween.To(t.WorldPosition, t.SetWorldPosition, position, seconds).Attach(t.Owner);

    /// <summary>Turns to a rotation (Euler degrees), the short way round.</summary>
    public static Tween<Quaternion> RotateTo(this Transform t, Vector3 degrees, float seconds) =>
        Tween.To(t.RotationQuaternion, q => t.Rotation = Transform.ToEulerDegrees(q), Euler(degrees), seconds).Attach(t.Owner);

    /// <summary>Turns by this many degrees around each axis, every degree of the way (360 is a full spin).</summary>
    public static Tween<Vector3> RotateBy(this Transform t, Vector3 degrees, float seconds) =>
        Tween.To(() => t.Rotation, v => t.Rotation = v, degrees, seconds).Relative().Attach(t.Owner);

    public static Tween<Vector3> ScaleTo(this Transform t, Vector3 scale, float seconds) =>
        Tween.To(() => t.Scale, v => t.Scale = v, scale, seconds).Attach(t.Owner);

    public static Tween<Vector3> ScaleTo(this Transform t, float scale, float seconds) => t.ScaleTo(new Vector3(scale), seconds);

    /// <summary>A springy kick that settles back to where it was: <paramref name="amount"/> is the first swing's size.</summary>
    public static Tween<float> PunchPosition(this Transform t, Vector3 amount, float seconds, int wobbles = 6)
    {
        var start = t.Position;
        return Wobble(t, seconds, wobbles, k => t.Position = start + amount * k).OnDone(() => t.Position = start);
    }

    /// <summary>A springy squash and stretch that settles back to its size.</summary>
    public static Tween<float> PunchScale(this Transform t, Vector3 amount, float seconds, int wobbles = 6)
    {
        var start = t.Scale;
        return Wobble(t, seconds, wobbles, k => t.Scale = start + amount * k).OnDone(() => t.Scale = start);
    }

    /// <summary>Shakes about randomly, calming down by the end, then puts it back (hits, earthquakes, camera shake).</summary>
    public static Tween<float> Shake(this Transform t, float strength, float seconds, int frequency = 25)
    {
        var start = t.Position;
        var seed = Maths.Random(0, 1000) + 0.37f; // off the noise's whole-number grid, where it's zero
        return Tween.To(() => 0f, k =>
        {
            var fade = 1 - k;
            var time = k * seconds * frequency;
            t.Position = start + new Vector3(Noise.Perlin(time, seed), Noise.Perlin(seed, time), Noise.Perlin(time + seed, time)) * strength * 2 * fade;
        }, 1f, seconds).Attach(t.Owner).OnDone(() => t.Position = start);
    }

    static Tween<float> Wobble(Transform t, float seconds, int wobbles, Action<float> set) =>
        Tween.To(() => 0f, k => set(MathF.Sin(k * MathF.PI * Math.Max(1, wobbles)) * (1 - k)), 1f, seconds).Attach(t.Owner);

    /// <summary>Fades the "Color" setting to a colour.</summary>
    public static Tween<Vector4> ColorTo(this MeshRenderer r, Color color, float seconds) =>
        Tween.To(() => r.Color, v => r.Color = v, (Vector4)color, seconds).Attach(r.Entity);

    /// <summary>Fades the "Color" setting to a colour given as RGBA (as <see cref="MeshRenderer.Color"/> returns it).</summary>
    public static Tween<Vector4> ColorTo(this MeshRenderer r, Vector4 color, float seconds) =>
        Tween.To(() => r.Color, v => r.Color = v, color, seconds).Attach(r.Entity);

    /// <summary>Fades the colour's alpha (for see-through shaders).</summary>
    public static Tween<float> FadeTo(this MeshRenderer r, float alpha, float seconds) =>
        Tween.To(() => r.Color.W, a => r.Color = r.Color with { W = a }, alpha, seconds).Attach(r.Entity);

    /// <summary>Counts a number up or down on screen: <c>scoreText.CountTo(0, 100, 1, n => $"Score: {n:0}")</c>.</summary>
    public static Tween<float> CountTo(this UIText text, float from, float to, float seconds, Func<float, string>? format = null) =>
        Tween.To(() => from, v => text.Text = format?.Invoke(v) ?? MathF.Round(v).ToString(System.Globalization.CultureInfo.InvariantCulture), to, seconds).Attach(text.Entity);

    public static Tween<float> IntensityTo(this Light light, float intensity, float seconds) =>
        Tween.To(() => light.Intensity, v => light.Intensity = v, intensity, seconds).Attach(light.Entity);

    static Quaternion Euler(Vector3 degrees) =>
        Quaternion.CreateFromYawPitchRoll(float.DegreesToRadians(degrees.Y), float.DegreesToRadians(degrees.X), float.DegreesToRadians(degrees.Z));
}

/// <summary>Plays the tweens of a running game, once a frame after scripts' Update and routines.</summary>
internal sealed class TweenRunner
{
    [ThreadStatic] internal static TweenRunner? Active;

    readonly List<Animation> _playing = [];

    public int Count => _playing.Count(a => !a.IsDone && !a.IsKilled);

    public void Add(Animation animation) => _playing.Add(animation);
    public void Remove(Animation animation) => _playing.Remove(animation);
    public bool Contains(Animation animation) => _playing.Contains(animation);

    public void Tick(float delta, float unscaledDelta)
    {
        foreach (var animation in _playing.ToList())
        {
            try
            {
                if (!animation.Advance(animation.IgnoresTimeScale ? unscaledDelta : delta)) _playing.Remove(animation);
            }
            catch (Exception e)
            {
                Log.Error($"A tween failed and was stopped: {e.Message}");
                animation.Kill();
                _playing.Remove(animation);
            }
        }
    }

    public int Kill(Func<Animation, bool> which, bool complete)
    {
        var killed = 0;
        foreach (var animation in _playing.Where(a => !a.IsDone && !a.IsKilled && which(a)).ToList())
        {
            animation.Kill(complete);
            _playing.Remove(animation);
            killed++;
        }
        return killed;
    }

    public void Clear() => _playing.Clear();
}
