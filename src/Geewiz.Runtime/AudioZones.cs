using System.Numerics;

namespace Geewiz;

/// <summary>A kind of space, for a <see cref="ReverbZone"/>: each sets how its echoes sound. Custom uses the zone's own numbers.</summary>
public enum ReverbPreset { Room, Bathroom, Hall, Cathedral, Cave, Tunnel, Forest, Underwater, Custom }

/// <summary>
/// How the space around the listener sounds: how long echoes ring on (<see cref="Decay"/>), how loud they are (<see cref="Wet"/>), how soon they start and how dull they are,
/// and how muffled everything is heard (<see cref="Muffle"/>, as through water or a wall). Open air is <see cref="Open"/>: no echo, nothing muffled.
/// </summary>
public readonly record struct AudioEnvironment(float Decay, float Wet, float Early, float Delay, float Density, float Brightness, float Muffle)
{
    /// <summary>Outdoors with nothing near: no echo at all.</summary>
    public static readonly AudioEnvironment Open = new(1, 0, 0, 0.02f, 1, 1, 0);

    /// <summary>The numbers for a preset (all our own, tuned by ear).</summary>
    public static AudioEnvironment Of(ReverbPreset preset) => preset switch
    {
        ReverbPreset.Room => new(0.5f, 0.35f, 0.5f, 0.01f, 1, 0.8f, 0),
        ReverbPreset.Bathroom => new(1.4f, 0.55f, 0.9f, 0.007f, 0.6f, 0.95f, 0),
        ReverbPreset.Hall => new(2.2f, 0.45f, 0.4f, 0.025f, 1, 0.75f, 0),
        ReverbPreset.Cathedral => new(5.5f, 0.55f, 0.3f, 0.05f, 1, 0.6f, 0),
        ReverbPreset.Cave => new(3f, 0.6f, 0.6f, 0.03f, 0.9f, 0.85f, 0),
        ReverbPreset.Tunnel => new(2.6f, 0.6f, 0.7f, 0.04f, 0.8f, 0.7f, 0),
        ReverbPreset.Forest => new(0.9f, 0.18f, 0.15f, 0.06f, 0.4f, 0.5f, 0),
        ReverbPreset.Underwater => new(1.5f, 0.6f, 0.3f, 0.01f, 1, 0.15f, 0.85f),
        _ => Open,
    };

    public static AudioEnvironment Lerp(in AudioEnvironment a, in AudioEnvironment b, float t) => new(
        float.Lerp(a.Decay, b.Decay, t), float.Lerp(a.Wet, b.Wet, t), float.Lerp(a.Early, b.Early, t), float.Lerp(a.Delay, b.Delay, t),
        float.Lerp(a.Density, b.Density, t), float.Lerp(a.Brightness, b.Brightness, t), float.Lerp(a.Muffle, b.Muffle, t));

    /// <summary>Whether two are near enough the same that the sound device needn't be told.</summary>
    public bool Near(in AudioEnvironment other) =>
        MathF.Abs(Decay - other.Decay) < 0.02f && MathF.Abs(Wet - other.Wet) < 0.005f && MathF.Abs(Early - other.Early) < 0.005f && MathF.Abs(Delay - other.Delay) < 0.001f &&
        MathF.Abs(Density - other.Density) < 0.01f && MathF.Abs(Brightness - other.Brightness) < 0.005f && MathF.Abs(Muffle - other.Muffle) < 0.005f;

    /// <summary>
    /// What the listener at <paramref name="listener"/> hears the space as: every <see cref="ReverbZone"/> it is in (fading in over each zone's blend distance), the more
    /// important ones over the rest, and the sea or a lake when its head is under the surface.
    /// </summary>
    public static AudioEnvironment At(Scene? scene, Vector3 listener)
    {
        var heard = Open;
        if (scene is null) return heard;
        var zones = new List<(ReverbZone Zone, float Weight)>();
        foreach (var entity in scene.All())
        {
            if (!entity.IsActiveInHierarchy()) continue;
            foreach (var zone in entity.Components.OfType<ReverbZone>())
                if (zone.Enabled && zone.InfluenceAt(listener) * Math.Clamp(zone.Weight, 0, 1) is var w and > 0) zones.Add((zone, w));
        }
        // Lowest priority first: each zone is laid over what is under it, as far as the listener is inside it.
        foreach (var (zone, weight) in zones.OrderBy(z => z.Zone.Priority)) heard = Lerp(heard, zone.Settings, weight);

        foreach (var water in scene.Active<Water>())
        {
            if (!water.Enabled || !water.Contains(listener)) continue;
            var depth = water.HeightAt(listener) - listener.Y;
            if (depth > 0) heard = Lerp(heard, Of(ReverbPreset.Underwater), Math.Clamp(depth / 0.3f, 0, 1)); // a little under, fully muffled
        }
        return heard;
    }
}

/// <summary>
/// Makes sounds echo like the space they're in while the listener is inside its box: a tiled bathroom, a stone hall, a cave, a forest. Zones fade in over
/// <see cref="BlendDistance"/>; where several overlap, the higher <see cref="Priority"/> wins. Under water, everything is muffled without a zone.
/// </summary>
public sealed class ReverbZone : Component
{
    /// <summary>Everywhere, whatever the box (a whole level that is a cave).</summary>
    public bool IsGlobal { get; set; }

    /// <summary>The box's size in metres, centred on the object and turned with it.</summary>
    public Vector3 Size { get; set; } = new(10, 5, 10);

    /// <summary>How far outside the box it starts fading in, in metres.</summary>
    public float BlendDistance { get; set; } = 2f;

    /// <summary>Where zones overlap, higher wins (a bathroom inside a house).</summary>
    public float Priority { get; set; }

    /// <summary>0..1: how much of the zone's sound is used.</summary>
    public float Weight { get; set; } = 1f;

    public ReverbPreset Preset { get; set; } = ReverbPreset.Room;

    /// <summary>Custom: how long the echoes ring on, in seconds.</summary>
    public float DecayTime { get; set; } = 1.5f;

    /// <summary>Custom: how loud the echoes are, 0..1.</summary>
    public float Wetness { get; set; } = 0.4f;

    /// <summary>Custom: how loud the first, separate echoes off near walls are, 0..1.</summary>
    public float EarlyReflections { get; set; } = 0.5f;

    /// <summary>Custom: 0..1, dull (soft furnishings, trees) to bright (tile, stone).</summary>
    public float Brightness { get; set; } = 0.8f;

    /// <summary>Custom: 0..1, how muffled everything is heard (0 clear).</summary>
    public float Muffle { get; set; }

    /// <summary>What the zone sounds like.</summary>
    [System.Text.Json.Serialization.JsonIgnore, Hide]
    public AudioEnvironment Settings => Preset == ReverbPreset.Custom
        ? new(Math.Clamp(DecayTime, 0.1f, 20), Math.Clamp(Wetness, 0, 1), Math.Clamp(EarlyReflections, 0, 1), 0.02f, 1, Math.Clamp(Brightness, 0, 1), Math.Clamp(Muffle, 0, 1))
        : AudioEnvironment.Of(Preset);

    /// <summary>How much the zone applies to a listener at <paramref name="position"/>: 0 none, 1 fully (before <see cref="Weight"/>).</summary>
    public float InfluenceAt(Vector3 position)
    {
        if (IsGlobal) return 1;
        if (Entity is null) return 0;
        if (!Matrix4x4.Invert(Entity.Transform.WorldMatrix(), out var inverse)) return 0;
        var local = Vector3.Transform(position, inverse);
        var scale = Entity.Transform.WorldMatrix() is var m ? new Vector3(new Vector3(m.M11, m.M12, m.M13).Length(), new Vector3(m.M21, m.M22, m.M23).Length(), new Vector3(m.M31, m.M32, m.M33).Length()) : Vector3.One;
        var outside = Vector3.Max(Vector3.Abs(local) - Size / 2, Vector3.Zero) * scale; // metres past each face
        var distance = outside.Length();
        return BlendDistance <= 1e-4f ? (distance <= 0 ? 1 : 0) : Math.Clamp(1 - distance / BlendDistance, 0, 1);
    }
}
