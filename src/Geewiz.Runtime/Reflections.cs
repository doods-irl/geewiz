using System.Numerics;

namespace Geewiz;

/// <summary>When a <see cref="ReflectionProbe"/> looks at its surroundings again.</summary>
public enum ProbeRefresh
{
    /// <summary>Once, when it first shows (and when it's moved or its settings change): for scenery that doesn't change.</summary>
    Once,
    /// <summary>Every <see cref="ReflectionProbe.Interval"/> seconds.</summary>
    Timed,
    /// <summary>Every frame: always up to date, and the most work.</summary>
    EveryFrame,
}

public enum ProbeResolution { Low = 64, Medium = 128, High = 256 }

/// <summary>
/// Captures what's around it (the scene and sky, in every direction) for shiny surfaces nearby to reflect, like
/// HDRP's reflection probes. Objects inside its box reflect it instead of just the sky, fading in over
/// <see cref="BlendDistance"/>. Put one in each room or distinct area. Up to <see cref="Maximum"/> at once.
/// </summary>
public sealed class ReflectionProbe : Component
{
    public const int Maximum = 8;

    /// <summary>The box of objects that reflect this probe, centred on it (in world axes: it doesn't turn with the object).</summary>
    public Vector3 Size { get; set; } = new(10, 6, 10);

    /// <summary>Metres inside the box's edge over which the probe fades out to the sky's reflection.</summary>
    public float BlendDistance { get; set; } = 1f;

    /// <summary>Treat the box as the room's walls, so reflections line up with them (off: reflections as if everything were far away).</summary>
    public bool BoxProjection { get; set; } = true;

    public ProbeResolution Resolution { get; set; } = ProbeResolution.Medium;

    /// <summary>Brighter or dimmer reflections from this probe.</summary>
    public float Intensity { get; set; } = 1f;

    public ProbeRefresh Refresh { get; set; } = ProbeRefresh.Timed;

    /// <summary>Timed: seconds between captures.</summary>
    public float Interval { get; set; } = 2f;

    /// <summary>How far the capture sees.</summary>
    public float FarClip { get; set; } = 200f;

    /// <summary>How much an object at <paramref name="position"/> reflects this probe: 0 outside the box, 1 well inside.</summary>
    public float InfluenceAt(Vector3 position)
    {
        if (Entity is not { } entity) return 0;
        var inside = Vector3.Abs(Size) / 2 - Vector3.Abs(position - entity.Transform.WorldPosition());
        var nearestEdge = MathF.Min(inside.X, MathF.Min(inside.Y, inside.Z));
        if (nearestEdge <= 0) return 0;
        return BlendDistance <= 1e-4f ? 1 : Math.Clamp(nearestEdge / BlendDistance, 0, 1);
    }

    /// <summary>Changes when the probe is moved or set up differently (so it's captured again).</summary>
    public int Signature => HashCode.Combine(Entity?.Transform.WorldPosition(), Resolution, FarClip);

    /// <summary>The probe an object at <paramref name="position"/> reflects most (and how much), if any.</summary>
    public static (ReflectionProbe? Probe, float Weight) Strongest(IReadOnlyList<ReflectionProbe> probes, Vector3 position)
    {
        ReflectionProbe? best = null;
        var weight = 0f;
        foreach (var probe in probes)
        {
            var w = probe.InfluenceAt(position);
            if (w > weight) (best, weight) = (probe, w);
        }
        return (best, weight);
    }

    /// <summary>The scene's active probes, in hierarchy order (the first <see cref="Maximum"/> are used).</summary>
    public static List<ReflectionProbe> In(Scene scene) =>
        [.. scene.All().Where(e => e.IsActiveInHierarchy()).SelectMany(e => e.Components.OfType<ReflectionProbe>()).Where(p => p.Enabled).Take(Maximum)];
}
