using System.Numerics;

namespace Geewiz;

/// <summary>How an overlay's picture is laid on the camera's: over it (by its transparency), added to it as light, or darkening it.</summary>
public enum OverlayBlend { Over, Add, Darken }

/// <summary>How an overlay's picture fits the camera's: stretched to it, filling it (cut off at the sides), or whole within it.</summary>
public enum OverlayFit { Stretch, Fill, Whole }

/// <summary>A picture of your own on the front of a camera's lens: scratches, a visor, a cracked screen, fingerprints. See <see cref="Camera.LensOverlays"/>.</summary>
public sealed class CameraOverlay
{
    /// <summary>The most that show at once (the first ones turned on).</summary>
    public const int Most = 4;

    public bool Enabled { get; set; } = true;

    /// <summary>The image, by project path.</summary>
    public string? Image { get; set; }

    /// <summary>0..1: how visible it is.</summary>
    [Range(0, 1)] public float Opacity { get; set; } = 1;

    public Vector4 Tint { get; set; } = Vector4.One;
    public OverlayBlend Blend { get; set; }
    public OverlayFit Fit { get; set; }

    /// <summary>1 fits as <see cref="Fit"/> says; larger spreads past the edges.</summary>
    [Range(.1f, 4)] public float Size { get; set; } = 1;

    /// <summary>Moves it, in pictures (0.5 is half a picture to the right, or up).</summary>
    public Vector2 Offset { get; set; }

    /// <summary>0..1: how far the light in the scene lights its colours. 0 keeps the image's own colours in any light; 1 makes it dark in the dark, and the colour of the light around.</summary>
    [Range(0, 1)] public float LitByScene { get; set; }

    /// <summary>0..1: how much it hides until light shines into the lens. 0 always shows; 1 is like dust, invisible until the sun or a lamp catches it.</summary>
    [Range(0, 1)] public float ShowsInLight { get; set; }

    /// <summary>How strongly it lights up when bright light shines into the lens.</summary>
    [Range(0, 4)] public float Glow { get; set; }
}
