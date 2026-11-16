using System.Numerics;
using System.Text.Json.Serialization;

namespace Geewiz;

public enum TimelineProperty { Position, Rotation, Scale, CameraFieldOfView, LightIntensity, AudioVolume, SplinePosition }

public sealed class TimelineKey
{
    public float Time { get; set; }
    public Vector4 Value { get; set; }
}

public sealed class TimelineTrack
{
    public string Target { get; set; } = "";
    public TimelineProperty Property { get; set; }
    public string? Spline { get; set; }
    public bool FaceForward { get; set; }
    public List<TimelineKey> Keys { get; set; } = [];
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

    public void Play() { IsPlaying = true; _woken = true; }
    public void Pause() => IsPlaying = false;
    public void Stop() { IsPlaying = false; Seek(0); }
    public void Seek(float time) { Time = Math.Clamp(time, 0, MathF.Max(0, Asset?.Duration ?? 0)); Apply(); }

    internal static void UpdateAll(Scene scene, float seconds)
    {
        foreach (var timeline in scene.All().Where(e => e.IsActiveInHierarchy()).SelectMany(e => e.Components.OfType<Timeline>()).Where(t => t.Enabled).ToList())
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
        foreach (var track in Asset.Tracks)
        {
            var target = scene.All().FirstOrDefault(e => e.Name == track.Target);
            if (target is null || Sample(track.Keys, Time) is not { } value) continue;
            switch (track.Property)
            {
                case TimelineProperty.Position: target.Transform.Position = new(value.X, value.Y, value.Z); break;
                case TimelineProperty.Rotation: target.Transform.Rotation = new(value.X, value.Y, value.Z); break;
                case TimelineProperty.Scale: target.Transform.Scale = new(value.X, value.Y, value.Z); break;
                case TimelineProperty.CameraFieldOfView when target.Get<Camera>() is { } camera: camera.FieldOfView = value.X; break;
                case TimelineProperty.LightIntensity when target.Get<Light>() is { } light: light.Intensity = value.X; break;
                case TimelineProperty.AudioVolume when target.Get<AudioSource>() is { } audio: audio.Volume = value.X; break;
                case TimelineProperty.SplinePosition when scene.All().FirstOrDefault(e => e.Name == track.Spline)?.Get<Spline>() is { } spline:
                    spline.Place(target, value.X, track.FaceForward); break;
            }
        }
    }

    void Fire(float after, float through)
    {
        if (Asset is null || Entity?.Scene is not { } scene) return;
        foreach (var e in Asset.Events.Where(e => e.Time > after && e.Time <= through))
        {
            var target = scene.All().FirstOrDefault(x => x.Name == e.Target) ?? Entity;
            if (!string.IsNullOrWhiteSpace(e.AudioClip)) target.Get<AudioSource>()?.PlayOneShot(e.AudioClip!);
            if (!string.IsNullOrWhiteSpace(e.Method)) ScriptRunner.Send(target, e.Method);
        }
    }

    public static Vector4? Sample(IReadOnlyList<TimelineKey> keys, float time)
    {
        if (keys.Count == 0) return null;
        var ordered = keys.OrderBy(k => k.Time).ToList();
        if (time <= ordered[0].Time) return ordered[0].Value;
        if (time >= ordered[^1].Time) return ordered[^1].Value;
        for (var i = 1; i < ordered.Count; i++) if (time <= ordered[i].Time)
        {
            var a = ordered[i - 1]; var b = ordered[i];
            return Vector4.Lerp(a.Value, b.Value, (time - a.Time) / MathF.Max(1e-6f, b.Time - a.Time));
        }
        return ordered[^1].Value;
    }
}
