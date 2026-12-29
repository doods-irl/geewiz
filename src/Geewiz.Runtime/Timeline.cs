using System.Numerics;
using System.Text.Json.Serialization;

namespace Geewiz;

public enum TimelineProperty { Position, Rotation, Scale, CameraFieldOfView, LightIntensity, AudioVolume, SplinePosition }

/// <summary>How a value goes from one key to the next.</summary>
public enum TimelineEase
{
    /// <summary>At an even pace.</summary>
    Linear,
    /// <summary>Starts and ends gently.</summary>
    Smooth,
    /// <summary>Starts gently.</summary>
    EaseIn,
    /// <summary>Ends gently.</summary>
    EaseOut,
    /// <summary>Goes a little too far and comes back.</summary>
    Overshoot,
    Bounce,
    /// <summary>Stays put, then jumps at the next key.</summary>
    Hold,
    /// <summary>Passes through the keys without stopping at them, and never goes beyond them: a camera gliding along several places.</summary>
    KeepMoving,
    /// <summary>As its two handles say (see <see cref="TimelineKey.Curve"/>).</summary>
    Curve,
}

public sealed class TimelineKey
{
    public float Time { get; set; }
    public Vector4 Value { get; set; }
    /// <summary>How it goes from this key to the next.</summary>
    public TimelineEase Ease { get; set; }

    /// <summary>
    /// The handles of <see cref="TimelineEase.Curve"/>, as in a CSS cubic-bezier: two points (x, y) and (z, w), where 0 to 1 across is from this key's time to the next one's, and 0 to 1 up
    /// from this value to the next.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public Vector4? Curve { get; set; }

    public static readonly Vector4 DefaultCurve = new(.42f, 0, .58f, 1);

    public TimelineKey Copy() => new() { Time = Time, Value = Value, Ease = Ease, Curve = Curve };
}

public sealed class TimelineTrack
{
    public string Target { get; set; } = "";
    public TimelineProperty Property { get; set; }
    /// <summary>Any setting of the object, in place of <see cref="Property"/>: a component or script, then its member ("Light.Intensity", "Door.openAmount", "Transform.Position").</summary>
    public string? Setting { get; set; }
    /// <summary>Left out of the timeline for now.</summary>
    public bool Off { get; set; }
    public string? Spline { get; set; }
    public bool FaceForward { get; set; }
    public List<TimelineKey> Keys { get; set; } = [];

    /// <summary>The setting it moves, whichever way it is given (a spline track's is the object's position).</summary>
    [JsonIgnore] public string Path => Setting ?? Property switch
    {
        TimelineProperty.Rotation => "Transform.Rotation",
        TimelineProperty.Scale => "Transform.Scale",
        TimelineProperty.CameraFieldOfView => "Camera.FieldOfView",
        TimelineProperty.LightIntensity => "Light.Intensity",
        TimelineProperty.AudioVolume => "AudioSource.Volume",
        _ => "Transform.Position",
    };
}

public sealed class TimelineEvent
{
    public float Time { get; set; }
    public string Target { get; set; } = "";
    public string Method { get; set; } = "";
    public string? AudioClip { get; set; }
}

/// <summary>A file-backed cutscene: property tracks plus audio or script events over time.</summary>
public sealed class TimelineAsset : DataAsset
{
    public float Duration = 5;
    public List<TimelineTrack> Tracks = [];
    public List<TimelineEvent> Events = [];
}

/// <summary>Plays a <see cref="TimelineAsset"/> on entities in this scene.</summary>
public sealed class Timeline : Component
{
    public TimelineAsset? Asset { get; set; }
    public bool PlayOnAwake { get; set; } = true;
    public bool Loop { get; set; }
    public float Speed { get; set; } = 1;
    [JsonIgnore, Hide] public float Time { get; private set; }
    [JsonIgnore, Hide] public bool IsPlaying { get; private set; }
    [JsonIgnore, Hide] bool _woken;
    readonly TimelinePlayer _player = new();

    public void Play() { IsPlaying = true; _woken = true; }
    public void Pause() => IsPlaying = false;
    public void Stop() { IsPlaying = false; Seek(0); }
    public void Seek(float time) { Time = Math.Clamp(time, 0, MathF.Max(0, Asset?.Duration ?? 0)); Apply(); }

    internal static void UpdateAll(Scene scene, float seconds)
    {
        foreach (var timeline in scene.Active<Timeline>().Where(t => t.Enabled).ToList())
            timeline.Tick(seconds);
    }

    void Tick(float seconds)
    {
        if (!_woken) { _woken = true; IsPlaying = PlayOnAwake; }
        if (!IsPlaying || Asset is null) return;
        var before = Time;
        Time += MathF.Max(0, seconds * Speed);
        var duration = MathF.Max(0, Asset.Duration);
        if (duration <= 0) { Apply(); IsPlaying = false; return; }
        if (Time >= duration)
        {
            Fire(before, duration);
            if (Loop) { Time %= duration; Fire(-0.0001f, Time); }
            else { Time = duration; IsPlaying = false; }
        }
        else Fire(before, Time);
        Apply();
    }

    void Apply()
    {
        if (Asset is null || Entity?.Scene is not { } scene) return;
        _player.Apply(Asset, scene, Time, from: Entity);
    }

    void Fire(float after, float through)
    {
        if (Asset is null || Entity?.Scene is not { } scene) return;
        foreach (var e in Asset.Events.Where(e => e.Time > after && e.Time <= through))
        {
            var target = ScenePart.Named(scene, e.Target, Entity) ?? Entity;
            if (!string.IsNullOrWhiteSpace(e.AudioClip)) target.Get<AudioSource>()?.PlayOneShot(e.AudioClip!);
            if (!string.IsNullOrWhiteSpace(e.Method)) ScriptRunner.Send(target, e.Method);
        }
    }

    public static Vector4? Sample(IReadOnlyList<TimelineKey> keys, float time)
    {
        if (keys.Count == 0) return null;
        // Keys are kept in order by the Timeline panel; a file written by hand may not be.
        for (var i = 1; i < keys.Count; i++) if (keys[i].Time < keys[i - 1].Time) { keys = [.. keys.OrderBy(k => k.Time)]; break; }
        if (time <= keys[0].Time) return keys[0].Value;
        if (time >= keys[^1].Time) return keys[^1].Value;
        for (var i = 1; i < keys.Count; i++) if (time < keys[i].Time)
        {
            var (a, b) = (keys[i - 1], keys[i]);
            var t = (time - a.Time) / MathF.Max(1e-6f, b.Time - a.Time);
            if (a.Ease == TimelineEase.KeepMoving)
            {
                var length = b.Time - a.Time;
                var (s2, s3) = (t * t, t * t * t);
                return a.Value * (2 * s3 - 3 * s2 + 1) + Slope(keys, i - 1) * (length * (s3 - 2 * s2 + t)) + b.Value * (3 * s2 - 2 * s3) + Slope(keys, i) * (length * (s3 - s2));
            }
            return Vector4.Lerp(a.Value, b.Value, a.Ease switch
            {
                TimelineEase.Smooth => Ease.InOutSine(t),
                TimelineEase.EaseIn => Ease.InQuad(t),
                TimelineEase.EaseOut => Ease.OutQuad(t),
                TimelineEase.Overshoot => Ease.OutBack(t),
                TimelineEase.Bounce => Ease.OutBounce(t),
                TimelineEase.Hold => 0,
                TimelineEase.Curve => Bezier(a.Curve ?? TimelineKey.DefaultCurve, t),
                _ => t,
            });
        }
        return keys[^1].Value;
    }

    /// <summary>
    /// How fast each part of the value changes as it passes a key, for <see cref="TimelineEase.KeepMoving"/>: between the pace before and the pace after, and nothing where it turns round or
    /// rests, so that it can't go past a key (the weighted harmonic mean of Fritsch and Butland).
    /// </summary>
    public static Vector4 Slope(IReadOnlyList<TimelineKey> keys, int at)
    {
        if (at <= 0 || at >= keys.Count - 1 || keys[at - 1].Ease == TimelineEase.Hold) return default;
        var (before, here, after) = (keys[at - 1], keys[at], keys[at + 1]);
        var (h0, h1) = (here.Time - before.Time, after.Time - here.Time);
        if (h0 < 1e-5f || h1 < 1e-5f) return default;
        var slope = default(Vector4);
        for (var c = 0; c < 4; c++)
        {
            var (d0, d1) = ((here.Value[c] - before.Value[c]) / h0, (after.Value[c] - here.Value[c]) / h1);
            if (d0 * d1 > 0) slope[c] = 3 * (h0 + h1) / ((2 * h1 + h0) / d0 + (h1 + 2 * h0) / d1);
        }
        return slope;
    }

    /// <summary>How far along a curve with these handles is at <paramref name="x"/> of the way through.</summary>
    internal static float Bezier(Vector4 handles, float x)
    {
        if (x <= 0) return 0;
        if (x >= 1) return 1;
        var (x1, x2) = (Math.Clamp(handles.X, 0, 1), Math.Clamp(handles.Z, 0, 1));      // time only goes forward
        static float At(float a, float b, float t) => ((1 - 3 * b + 3 * a) * t + (3 * b - 6 * a)) * t * t + 3 * a * t;
        // The place on the curve at this time: halving finds it whatever the shape is.
        var (low, high) = (0f, 1f);
        for (var i = 0; i < 22; i++)
        {
            var middle = (low + high) / 2;
            if (At(x1, x2, middle) < x) low = middle; else high = middle;
        }
        return At(handles.Y, handles.W, (low + high) / 2);
    }

    /// <summary>The value of the last key passed (or the first one's), for what can't lie between two values.</summary>
    public static Vector4 Held(IReadOnlyList<TimelineKey> keys, float time)
    {
        TimelineKey? last = null, first = null;
        foreach (var key in keys)
        {
            if (first is null || key.Time < first.Time) first = key;
            if (key.Time <= time + 1e-5f && (last is null || key.Time >= last.Time)) last = key;
        }
        return (last ?? first)?.Value ?? default;
    }
}
