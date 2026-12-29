using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Geewiz.Core;

namespace Geewiz;

/// <summary>What a <see cref="Feedback"/> does when it is played while it is still playing.</summary>
public enum FeedbackWhenPlaying
{
    /// <summary>Starts again from the beginning.</summary>
    Restart,
    /// <summary>Plays another on top; what they do adds up.</summary>
    Overlap,
    /// <summary>Carries on, and this play is left out.</summary>
    Ignore,
}

/// <summary>
/// Makes a moment in the game feel like something: a list of effects (shake the camera, squash, flash, freeze for an instant, a sound, sparks, a number that
/// floats up) that all go off with one call:
/// <code>
/// public Feedback hit;
/// hit.Play();                                                       // as it is set up
/// hit.Play(damage / 20f, at: hit.Point, on: enemy, text: "12");     // stronger, there, on that object, with this number
/// </code>
/// What it moves, stretches and colours is put on after everything else in the frame has run and taken off before the next begins, so scripts, physics and saved
/// games never see it, and nothing is ever left out of place, however often it is played or stopped.
/// </summary>
public sealed class Feedback : Component
{
    /// <summary>What it does, from the top. They all start together unless one has a Delay, or a Wait comes before it.</summary>
    public List<FeedbackEffect> Effects { get; set; } = [];

    /// <summary>How strong all of it is: 0.5 is half as much, 2 twice.</summary>
    public float Strength { get; set; } = 1;

    public FeedbackWhenPlaying WhenPlaying { get; set; } = FeedbackWhenPlaying.Restart;

    /// <summary>Seconds after a play during which it won't play again.</summary>
    public float Cooldown { get; set; }

    /// <summary>Plays when the object first appears in the game.</summary>
    public bool PlayOnStart { get; set; }

    /// <summary>Starts again each time it ends, until <see cref="Stop"/>.</summary>
    public bool Loop { get; set; }

    /// <summary>Goes at real speed through slow motion and pauses (for menus).</summary>
    public bool RealTime { get; set; }

    [ThreadStatic] static float? _shaking, _flashing;

    /// <summary>A setting for the player, 0 to 1: how much of every feedback's camera shake and kick they want. 0 turns it off, for people it makes feel sick.</summary>
    public static float Shaking { get => _shaking ?? 1; set => _shaking = Math.Clamp(value, 0, 1); }

    /// <summary>A setting for the player, 0 to 1: how strong flashes and blinking are. 0 turns them off, for people sensitive to flashing light.</summary>
    public static float Flashing { get => _flashing ?? 1; set => _flashing = Math.Clamp(value, 0, 1); }

    internal float LastPlayed = float.NegativeInfinity;

    /// <summary>
    /// Plays it. <paramref name="strength"/> multiplies how strong it is; <paramref name="at"/> is where in the world it happens (the object itself, if not said);
    /// <paramref name="on"/> is what effects without an object of their own act on (this object, if not said), so one feedback can serve everything that gets hit;
    /// <paramref name="text"/> is what floating text says this time.
    /// </summary>
    /// <returns>Whether it played: not while it is off, cooling down, or told to ignore plays while playing, and not outside a running game.</returns>
    public bool Play(float strength = 1, Vector3? at = null, Entity? on = null, string? text = null) =>
        FeedbackSystem.Active is { } system && system.Scene == Entity?.Scene && system.Play(this, strength, at, on, text);

    /// <summary>Stops it at once and puts everything back.</summary>
    public void Stop() => FeedbackSystem.Active?.Stop(this);

    [JsonIgnore, Hide] public bool IsPlaying => FeedbackSystem.Active?.IsPlaying(this) ?? false;

    /// <summary>How long one play lasts, in seconds.</summary>
    [JsonIgnore, Hide] public float Duration => FeedbackPlay.Plan(this, null).Select(s => s.Start + s.Effect.Length).DefaultIfEmpty(0).Max();

    /// <summary>In a routine, waits for it to finish: <c>hit.Play(); await hit.Finished();</c></summary>
    public WaitAwaiter Finished() => Wait.Until(() => !IsPlaying);

    /// <summary>Replaces the effects with a ready-made set.</summary>
    public void Use(FeedbackPreset preset) => Effects = FeedbackPresets.Make(preset);
}

/// <summary>One effect of a <see cref="Feedback"/>.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "effect")]
[JsonDerivedType(typeof(MoveEffect), "Move"), JsonDerivedType(typeof(TurnEffect), "Turn"), JsonDerivedType(typeof(SquashEffect), "Squash")]
[JsonDerivedType(typeof(FlashEffect), "Flash"), JsonDerivedType(typeof(BlinkEffect), "Blink"), JsonDerivedType(typeof(MaterialEffect), "Material"), JsonDerivedType(typeof(LightEffect), "Light")]
[JsonDerivedType(typeof(ShakeCameraEffect), "ShakeCamera"), JsonDerivedType(typeof(KickCameraEffect), "KickCamera"), JsonDerivedType(typeof(ZoomEffect), "Zoom")]
[JsonDerivedType(typeof(FlashScreenEffect), "FlashScreen"), JsonDerivedType(typeof(ScreenPulseEffect), "ScreenPulse")]
[JsonDerivedType(typeof(FreezeEffect), "Freeze"), JsonDerivedType(typeof(SlowMotionEffect), "SlowMotion")]
[JsonDerivedType(typeof(SoundEffect), "Sound"), JsonDerivedType(typeof(RumbleEffect), "Rumble")]
[JsonDerivedType(typeof(ParticlesEffect), "Particles"), JsonDerivedType(typeof(FloatingTextEffect), "FloatingText"), JsonDerivedType(typeof(SpawnEffect), "Spawn")]
[JsonDerivedType(typeof(CallScriptEffect), "CallScript"), JsonDerivedType(typeof(PlayFeedbackEffect), "PlayFeedback"), JsonDerivedType(typeof(WaitEffect), "Wait")]
public abstract class FeedbackEffect
{
    public bool Enabled { get; set; } = true;

    /// <summary>Seconds before it starts.</summary>
    public float Delay { get; set; }

    /// <summary>How often it happens at all, in percent: 100 is every time.</summary>
    public float Chance { get; set; } = 100;

    /// <summary>How many times it goes, one after another.</summary>
    public int Repeat { get; set; } = 1;

    /// <summary>Seconds between one time and the next.</summary>
    public float Interval { get; set; }

    /// <summary>The object it acts on. None: what the feedback was played on, or else the feedback's own object.</summary>
    [Hide, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? TargetId { get; set; }

    /// <summary>Makes it act on <paramref name="target"/>.</summary>
    public FeedbackEffect On(Entity? target) { TargetId = target?.Id; return this; }

    /// <summary>How long it takes, in seconds.</summary>
    [JsonIgnore, Hide] public abstract float Length { get; }

    /// <summary>It acts on an object, which can be chosen.</summary>
    [JsonIgnore, Hide] public virtual bool ActsOnObject => false;

    /// <summary>It can be shown in the Scene view while editing: it only changes how something looks, or makes a sound.</summary>
    [JsonIgnore, Hide] public virtual bool Previews => false;

    /// <summary>Its length is real seconds even in slow motion (it is what makes the slow motion).</summary>
    internal virtual bool AlwaysReal => false;

    internal virtual void Begin(FeedbackRun run) { }

    /// <summary>Puts on what it changes for this frame, through <see cref="FeedbackSystem.Change"/>. <paramref name="t"/> goes from 0 to 1.</summary>
    internal virtual void Show(FeedbackRun run, float t) { }

    internal virtual void End(FeedbackRun run) { }

    /// <summary>A copy with the same settings.</summary>
    public FeedbackEffect Copy() => JsonSerializer.Deserialize<FeedbackEffect>(JsonSerializer.Serialize(this, SceneFile.Options), SceneFile.Options)!;
}

/// <summary>One effect of one play, once.</summary>
internal sealed class FeedbackRun(FeedbackPlay play, FeedbackEffect effect, float start)
{
    public readonly FeedbackPlay Play = play;
    public readonly FeedbackEffect Effect = effect;
    public readonly float Start = start;
    public readonly float Seed = Random.Shared.NextSingle() * 1000 + 0.37f;   // (off the noise's whole numbers, where it is 0)
    public float Age;
    public bool Begun, Shown, Done;
    public object? State;

    public FeedbackSystem System => Play.System;
    public Scene Scene => Play.System.Scene;
    public float Strength => Play.Strength;

    /// <summary>What it acts on: its own choice, what the feedback was played on, or the feedback's object.</summary>
    public Entity? Target => Effect.TargetId is { } id ? Scene.Find(id) : Play.On ?? Play.Feedback.Entity;

    /// <summary>Where it happens.</summary>
    public Vector3 Place => Effect.TargetId is null || Target is not { } target ? Play.At : target.Transform.WorldPosition();
}

/// <summary>One play of a feedback.</summary>
internal sealed class FeedbackPlay
{
    public readonly FeedbackSystem System;
    public readonly Feedback Feedback;
    public readonly float Strength;
    public readonly Vector3 At;
    public readonly Entity? On;
    public readonly string? Text;
    public readonly int Depth;
    public readonly List<FeedbackRun> Runs;
    public float Time;
    public bool Fresh = true, Stopped;

    public FeedbackPlay(FeedbackSystem system, Feedback feedback, float strength, Vector3 at, Entity? on, string? text, int depth)
    {
        (System, Feedback, Strength, At, On, Text, Depth) = (system, feedback, strength, at, on, text, depth);
        Runs = [.. Plan(feedback, Random.Shared).Select(s => new FeedbackRun(this, s.Effect, s.Start))];
    }

    public bool Done => Stopped || Runs.TrueForAll(r => r.Done);

    /// <summary>When each effect starts. Without <paramref name="dice"/>, everything that might happen does.</summary>
    public static List<(FeedbackEffect Effect, float Start)> Plan(Feedback feedback, Random? dice)
    {
        var plan = new List<(FeedbackEffect, float)>();
        float from = 0, end = 0;
        foreach (var effect in feedback.Effects)
        {
            if (effect is not { Enabled: true } || dice is not null && effect.Chance < 100 && dice.NextSingle() * 100 >= effect.Chance) continue;
            if (effect is WaitEffect wait)
            {
                from = (wait.ForThoseAbove ? MathF.Max(from, end) : from) + MathF.Max(wait.Seconds, 0);
                end = MathF.Max(end, from);
                continue;
            }
            var start = from + MathF.Max(effect.Delay, 0);
            for (var i = 0; i < Math.Clamp(effect.Repeat, 1, 100); i++)
            {
                plan.Add((effect, start));
                end = MathF.Max(end, start + effect.Length);
                start += effect.Length + MathF.Max(effect.Interval, 0);
            }
        }
        return plan;
    }
}

/// <summary>
/// The feedbacks playing in a scene. What they change is put on by <see cref="Apply"/> when the rest of the frame is done, and taken off by <see cref="Undo"/>
/// before anything else looks at the scene again.
/// </summary>
public sealed class FeedbackSystem(Scene scene, bool preview = false)
{
    [ThreadStatic] internal static FeedbackSystem? Active;

    const int MostPlays = 200, Deepest = 8;

    public Scene Scene => scene;
    public bool IsPreview => preview;

    readonly List<FeedbackPlay> _plays = [];
    readonly Stack<Action> _undo = [];
    readonly HashSet<Feedback> _started = new(ReferenceEqualityComparer.Instance);
    float _real;
    int _depth;

    public bool IsPlaying(Feedback feedback) => _plays.Exists(p => p.Feedback == feedback && !p.Done);
    public int Count => _plays.Count;

    /// <summary>How fast time goes because of freezes and slow motion that are on now: the slowest of them, 1 with none.</summary>
    public float Speed { get; private set; } = 1;
    float _speed = 1;
    public void SlowTo(float speed) => _speed = MathF.Min(_speed, Math.Clamp(speed, 0, 1));

    public bool Play(Feedback feedback, float strength, Vector3? at, Entity? on, string? text)
    {
        if (!feedback.Enabled || feedback.Entity is not { } entity || _depth >= Deepest || !preview && _real - feedback.LastPlayed < feedback.Cooldown && _real >= feedback.LastPlayed) return false;
        if (IsPlaying(feedback))
        {
            if (feedback.WhenPlaying == FeedbackWhenPlaying.Ignore) return false;
            if (feedback.WhenPlaying == FeedbackWhenPlaying.Restart) Stop(feedback);
        }
        if (_plays.Count >= MostPlays) return false;
        feedback.LastPlayed = _real;
        var total = float.IsFinite(strength) ? MathF.Max(strength * feedback.Strength, 0) : 0;
        _plays.Add(new FeedbackPlay(this, feedback, total, at ?? (on ?? entity).Transform.WorldPosition(), on, text, _depth));
        return true;
    }

    public void Stop(Feedback feedback)
    {
        foreach (var play in _plays) if (play.Feedback == feedback) Stop(play);
    }

    static void Stop(FeedbackPlay play)
    {
        if (play.Stopped) return;
        play.Stopped = true;
        foreach (var run in play.Runs) if (run is { Begun: true, Done: false }) Guard(run, () => run.Effect.End(run));
    }

    public void Clear()
    {
        Undo();
        foreach (var play in _plays) Stop(play);
        _plays.Clear();
        (Speed, _speed) = (1, 1);
    }

    /// <summary>Moves every play on.</summary>
    public void Tick(float delta, float unscaledDelta)
    {
        _real += unscaledDelta;
        if (!preview)
            foreach (var feedback in scene.Active<Feedback>())
                if (feedback is { PlayOnStart: true, Enabled: true } && _started.Add(feedback)) Play(feedback, 1, null, null, null);

        for (var i = 0; i < _plays.Count; i++)      // (one may start another, which goes on the end)
        {
            var play = _plays[i];
            if (play.Stopped) continue;
            // It begins in the frame it was asked for.
            if (play.Fresh) play.Fresh = false;
            else play.Time += play.Feedback.RealTime ? unscaledDelta : delta;
            _depth = play.Depth + 1;
            foreach (var run in play.Runs)
            {
                if (run.Done || play.Stopped) continue;
                if (!run.Begun)
                {
                    if (play.Time < run.Start) continue;
                    run.Begun = true;
                    run.Age = play.Time - run.Start;
                    if (preview && !run.Effect.Previews) { run.Done = true; continue; }
                    Guard(run, () => run.Effect.Begin(run));
                }
                else run.Age += play.Feedback.RealTime || run.Effect.AlwaysReal ? unscaledDelta : delta;
                // (Shown for at least one frame, however short it is and however long the frame was.)
                if (run.Age < run.Effect.Length || !run.Shown && run.Effect.Length > 0) continue;
                run.Done = true;
                Guard(run, () => run.Effect.End(run));
            }
            _depth = 0;
        }
        foreach (var done in _plays.Where(p => p is { Done: true, Stopped: false, Feedback: { Loop: true, Enabled: true } } && p.Runs.Count > 0 && p.Feedback.Entity?.Scene == scene).ToList())
            if (_plays.Count < MostPlays) _plays.Add(new FeedbackPlay(this, done.Feedback, done.Strength, done.At, done.On, done.Text, done.Depth));
        _plays.RemoveAll(p => p.Done);
    }

    /// <summary>Puts on what every play changes.</summary>
    public void Apply()
    {
        Undo();
        _speed = 1;
        foreach (var play in _plays)
            foreach (var run in play.Runs)
            {
                if (!run.Begun || run.Done || run.Effect.Length <= 0) continue;
                var t = Math.Clamp(run.Age / run.Effect.Length, 0, 1);
                if (!run.Shown) t = MathF.Min(t, 0.5f);
                run.Shown = true;
                Guard(run, () => run.Effect.Show(run, t));
            }
        Speed = _speed;
    }

    /// <summary>Takes off everything <see cref="Apply"/> put on, last first.</summary>
    public void Undo()
    {
        while (_undo.TryPop(out var undo)) undo();
    }

    /// <summary>Gives something another value until the next <see cref="Undo"/>. If someone else changes it before then, theirs is kept.</summary>
    public void Change<T>(Func<T> get, Action<T> set, T value)
    {
        var before = get();
        set(value);
        var now = get();
        _undo.Push(() => { if (EqualityComparer<T>.Default.Equals(get(), now)) set(before); });
    }

    /// <summary>The same for one of a renderer's shader settings, which may not have been set at all.</summary>
    public void Change(IShaderSettings settings, string name, Vector4 value, ShaderPropertyKind kind = ShaderPropertyKind.Color)
    {
        settings.Properties.TryGetValue(name, out var before);
        settings.Set(name, value, kind);
        var now = settings.Properties[name];
        _undo.Push(() =>
        {
            if (!settings.Properties.TryGetValue(name, out var current) || !ReferenceEquals(current, now)) return;
            if (before is null) settings.Properties.Remove(name);
            else settings.Properties[name] = before;
        });
    }

    static void Guard(FeedbackRun run, Action action)
    {
        try { action(); }
        catch (Exception e)
        {
            run.Done = true;
            Log.Error($"The {run.Effect.GetType().Name} of the feedback on \"{run.Play.Feedback.Entity?.Name}\" failed and was stopped: {e.Message}");
        }
    }
}
