using System.Numerics;
using System.Text.Json.Serialization;

namespace Geewiz;

public enum DistortionKind
{
    /// <summary>Air that shimmers as it rises: over a fire, an engine, a road in the sun.</summary>
    Heat,
    /// <summary>A ring that runs outwards, once.</summary>
    Shockwave,
    /// <summary>A ball of glass, or of bent space: what is behind it is drawn in, or pushed out.</summary>
    Ball,
}

/// <summary>
/// Bends what is seen through it, without being seen itself. What is nearer than it stays as it is.
/// <code>Distortion.Shock(hit.Point, 5);</code>
/// </summary>
public sealed class Distortion : Component
{
    public DistortionKind Kind { get; set; }

    /// <summary>Half its width, in metres. A shockwave ends this far out.</summary>
    [Min(0.05f)] public float Radius { get; set; } = 1;

    /// <summary>How high the hot air goes, in metres, from the object up.</summary>
    [ShowIf(nameof(Kind), DistortionKind.Heat), Min(0.05f)] public float Height { get; set; } = 2.5f;

    /// <summary>1 is about what a camp fire does. A ball with less than 0 pushes outwards.</summary>
    [Range(-3, 3)] public float Strength { get; set; } = 1;

    /// <summary>How fast the air rises.</summary>
    [ShowIf(nameof(Kind), DistortionKind.Heat), Range(0, 4)] public float Speed { get; set; } = 1;

    /// <summary>The size of the ripples, in metres.</summary>
    [ShowIf(nameof(Kind), DistortionKind.Heat), Range(0.05f, 3)] public float Ripples { get; set; } = .35f;

    /// <summary>How long the ring takes, in seconds.</summary>
    [ShowIf(nameof(Kind), DistortionKind.Shockwave), Min(0.05f)] public float Seconds { get; set; } = .6f;

    /// <summary>The shockwave runs when the object appears. Off: when a script calls <see cref="Play"/>.</summary>
    [ShowIf(nameof(Kind), DistortionKind.Shockwave)] public bool AtStart { get; set; } = true;

    /// <summary>The object goes when the shockwave has.</summary>
    [ShowIf(nameof(Kind), DistortionKind.Shockwave)] public bool Vanishes { get; set; }

    /// <summary>The most that are drawn at once: the nearest.</summary>
    public const int Most = 12;

    float _gone = -1;
    bool _started;

    /// <summary>Sends the ring out, from the start.</summary>
    public void Play() => (_gone, _started) = (0, true);

    /// <summary>A shockwave at a place, now: an explosion, a heavy landing, a spell.</summary>
    public static Distortion? Shock(Vector3 at, float radius = 4, float strength = 1, float seconds = .5f)
    {
        if (ScriptRunner.ActiveScene is not { } scene) return null;
        var made = new Entity { Name = "Shockwave" };
        made.Transform.Position = at;
        var shock = (Distortion)made.Add(new Distortion { Kind = DistortionKind.Shockwave, Radius = MathF.Max(radius, .05f), Strength = strength, Seconds = seconds, Vanishes = true });
        scene.Attach(made, null);
        return shock;
    }

    internal static void UpdateAll(Scene scene, float seconds)
    {
        foreach (var one in scene.Active<Distortion>().Where(d => d is { Enabled: true, Kind: DistortionKind.Shockwave }).ToList())
        {
            if (!one._started) (one._started, one._gone) = (true, one.AtStart ? 0 : -1);
            else if (one._gone >= 0) one._gone += seconds;
            if (one._gone <= MathF.Max(one.Seconds, .05f)) continue;
            one._gone = -1;
            if (one.Vanishes && one.Entity is { } entity) ScriptRunner.QueueDestroy(entity);
        }
    }

    /// <summary>One as the picture needs it: its middle in the world, half its width and height, how much it bends, and how far on it is.</summary>
    public readonly record struct Shown(DistortionKind Kind, Vector3 Middle, float HalfWidth, float HalfHeight, float Strength, float Phase, float Ripples);

    /// <summary>Those near a place, nearest first.</summary>
    public static Shown[] Near(Scene scene, Vector3 eye)
    {
        List<Shown>? all = null;
        foreach (var one in scene.Active<Distortion>())
        {
            if (!one.Enabled || one.Strength == 0 || one.Look() is not { } look) continue;
            (all ??= []).Add(look);
        }
        return all is null ? [] : all.Count <= Most ? [.. all] : [.. all.OrderBy(d => Vector3.DistanceSquared(d.Middle, eye)).Take(Most)];
    }

    Shown? Look()
    {
        var at = Entity!.Transform.WorldPosition();
        var scale = Vector3.Abs(Entity.Transform.WorldScale());
        var wide = MathF.Max(Radius, .05f) * MathF.Max(scale.X, scale.Z);
        switch (Kind)
        {
            case DistortionKind.Heat:
                var half = MathF.Max(Height, .05f) * scale.Y / 2;
                return new(Kind, at + new Vector3(0, half * .9f, 0), wide, half, Strength, Water.Clock * Speed, MathF.Max(Ripples, .02f));
            case DistortionKind.Ball: return new(Kind, at, wide, wide, Strength, 0, 0);
        }
        if (_gone < 0) return null;
        // Fast at first, then slower and fainter.
        var t = Math.Clamp(_gone / MathF.Max(Seconds, .05f), 0, 1);
        var out_ = 1 - (1 - t) * (1 - t);
        return new(Kind, at, wide * MathF.Max(out_, .02f), wide * MathF.Max(out_, .02f), Strength * (1 - t) * MathF.Min(1, t * 12), 0, 0);
    }
}
