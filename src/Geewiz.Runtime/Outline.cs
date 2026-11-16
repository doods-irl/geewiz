using System.Numerics;

namespace Geewiz;

/// <summary>
/// Ink lines around an object (and its children), like a comic book: drawn after the scene from what the camera
/// sees, so they're an even width at any distance or angle. Lines go where the object meets what's behind it
/// (its silhouette), where part of it passes in front of another part (a nose seen from the side), and along
/// creases sharper than <see cref="CreaseAngle"/> (a nose's ridge seen from the front).
/// </summary>
public sealed class Outline : Component
{
    public Vector4 Color { get; set; } = new(0.05f, 0.05f, 0.07f, 1);

    /// <summary>Line width, in pixels.</summary>
    public float Width { get; set; } = 2f;

    /// <summary>0: no lines; 1: solid ink.</summary>
    public float Strength { get; set; } = 1f;

    /// <summary>Lines inside the shape too: creases and parts in front of other parts. Off: only the outer edge.</summary>
    public bool InnerLines { get; set; } = true;

    /// <summary>Surfaces meeting at a sharper angle than this (degrees) get a line. 180: no crease lines.</summary>
    public float CreaseAngle { get; set; } = 40f;

    /// <summary>How small a step in depth draws a line where one part passes in front of another (0..1).</summary>
    public float DepthSensitivity { get; set; } = 0.5f;

    /// <summary>Lines get thinner far from the camera, as an artist would draw them.</summary>
    public bool ThinWithDistance { get; set; } = true;

    /// <summary>The Outline that applies to an entity: its own, or the nearest ancestor's (so a whole model is inked at once).</summary>
    public static Outline? For(Entity entity)
    {
        for (var e = entity; e is not null; e = e.Parent)
            if (e.Get<Outline>() is { Enabled: true } outline) return outline;
        return null;
    }
}
