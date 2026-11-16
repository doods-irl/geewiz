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

public sealed class LightmapEntry
{
    public Guid Entity { get; set; }
    public string Texture { get; set; } = "";
    public Vector4 ScaleOffset { get; set; } = new(1, 1, 0, 0);
}

/// <summary>File-backed baked-lighting result: lightmap textures and each renderer's UV scale/offset.</summary>
public sealed class LightmapAsset : DataAsset
{
    public List<LightmapEntry> Entries = [];
    public float Intensity = 1;
}

/// <summary>Applies a baked lightmap set to this scene while retaining realtime lights and shadows.</summary>
public sealed class BakedLighting : Component
{
    public LightmapAsset? Lightmap { get; set; }
    public bool MixRealtimeLighting { get; set; } = true;
}
