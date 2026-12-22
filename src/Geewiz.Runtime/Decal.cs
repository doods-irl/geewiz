using System.Numerics;

namespace Geewiz;

/// <summary>A projected material volume. Renderers inside its box receive its texture/colour in decal-capable renderers.</summary>
public sealed class Decal : Component
{
    public string? Texture { get; set; }
    public Vector4 Color { get; set; } = Vector4.One;
    public Vector3 Size { get; set; } = Vector3.One;
    public float Opacity { get; set; } = 1;
    public float AngleFade { get; set; } = 0.2f;
    public int Order { get; set; }
}
