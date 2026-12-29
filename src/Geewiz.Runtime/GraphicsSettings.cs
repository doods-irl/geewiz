using System.Text.Json;
using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>How soft shadows are filtered: more samples look smoother and cost more.</summary>
public enum ShadowFilter { Low, Medium, High }

/// <summary>Cloud quality: more steps through the clouds look smoother and cost more.</summary>
public enum CloudQuality { Low, Medium, High }

/// <summary>How many samples volumetric fog takes along each pixel's ray.</summary>
public enum FogQuality { Low, Medium, High }

/// <summary>What resolution the sky and clouds are worked out at (then smoothly stretched to the view).</summary>
public enum SkyResolution { Quarter, Half, Full }

/// <summary>
/// A project's rendering quality, saved in ProjectSettings/Graphics.json and edited in Project Settings.
/// <para>
/// The main light's shadow is split into <b>cascades</b>: shadow detail levels by distance. Each covers a slice
/// of what the camera sees with the same number of pixels, so near slices are small and sharp and far ones
/// cover more ground with less detail. Neighbouring cascades blend into each other so there's no visible line.
/// </para>
/// </summary>
public sealed class GraphicsSettings
{
    public const string File = "ProjectSettings/Graphics.json";
    public const int MaxCascades = 4;

    /// <summary>The settings in use (the open project's).</summary>
    public static GraphicsSettings Current { get; set; } = new();

    /// <summary>
    /// The game is drawn at this share (0.25 to 1) of its window's pixels and stretched to fit: lower is faster, higher is sharper. It applies to a
    /// built game and the Game view at Free Aspect (a fixed resolution there is what it says).
    /// </summary>
    public float RenderScale { get; set; } = 1f;

    /// <summary>
    /// In a built game, draw fewer pixels (down to 40%, never above <see cref="RenderScale"/>) while frames are slower than 60 a second, and
    /// more again when there is room. The Game view in the editor always draws at <see cref="RenderScale"/>, so it shows what you set.
    /// </summary>
    public bool AdaptiveResolution { get; set; } = true;

    /// <summary>
    /// Leaves out what is wholly hidden behind walls, hills and other solid things. Works out what hides what on the processor, on its own thread. Shadows aren't affected: what is hidden
    /// still casts them.
    /// </summary>
    public bool OcclusionCulling { get; set; } = true;

    // ---------------------------------------------------------------- level of detail, over everything's own settings

    /// <summary>How far grass, flowers and ground cover are drawn, as a share of what each is set to (0.25 to 3).</summary>
    public float VegetationDistance { get; set; } = 1f;

    /// <summary>How thick grass and ground cover grow, as a share of what each is set to (0.1 to 2): applied to the far ones too.</summary>
    public float VegetationDensity { get; set; } = 1f;

    /// <summary>How far out trees keep their detail: their switch distances (and billboard's) are multiplied by this (0.25 to 4).</summary>
    public float TreeDetail { get; set; } = 1f;

    /// <summary>The water surface's grid, as a share of what each water is set to (0.25 to 3).</summary>
    public float WaterDetail { get; set; } = 1f;

    /// <summary>Shadow detail levels for the main light: 1 (one map for everything) to 4.</summary>
    public int ShadowCascades { get; set; } = 4;

    /// <summary>Where each cascade ends, as a fraction of the light's shadow distance (Unity-like defaults: 6.7%, 20%, 46.7%).</summary>
    public float CascadeSplit1 { get; set; } = 0.067f;
    public float CascadeSplit2 { get; set; } = 0.2f;
    public float CascadeSplit3 { get; set; } = 0.467f;

    /// <summary>How much of each cascade fades into the next (0..0.5 of its length), so the change of detail isn't a hard line.</summary>
    public float CascadeBlend { get; set; } = 0.2f;

    /// <summary>How much of the shadow distance, at its far end, fades shadows out instead of cutting them off.</summary>
    public float ShadowFadeOut { get; set; } = 0.1f;

    /// <summary>Soft shadow smoothing. Far cascades use fewer samples, where detail can't be seen anyway.</summary>
    public ShadowFilter SoftShadowFilter { get; set; } = ShadowFilter.Medium;

    /// <summary>
    /// Point, spot, area and mesh lights farther than this from the camera (metres) get half-size shadow maps,
    /// and a quarter beyond twice this. 0 keeps full size everywhere.
    /// </summary>
    public float LocalShadowLodDistance { get; set; } = 20f;

    /// <summary>Steps through the clouds: Low 48, Medium 96, High 128. More steps: smoother, less grainy clouds.</summary>
    public CloudQuality CloudQuality { get; set; } = CloudQuality.Medium;

    /// <summary>The sky (atmosphere and clouds) is worked out at this resolution; suns and moons stay sharp.</summary>
    public SkyResolution SkyResolution { get; set; } = SkyResolution.Quarter;

    /// <summary>Reproject cloud samples between frames in perspective views.</summary>
    public bool TemporalClouds { get; set; } = true;

    /// <summary>Reduce planar reflection width and height to a quarter of the viewport for rough water.</summary>
    public bool LowResolutionReflections { get; set; }

    public FogQuality FogQuality { get; set; } = FogQuality.Medium;

    [JsonIgnore] public int FogSteps => FogQuality switch { FogQuality.Low => 24, FogQuality.High => 64, _ => 40 };

    [JsonIgnore] public int CloudSteps => CloudQuality switch { CloudQuality.Low => 48, CloudQuality.High => 128, _ => 96 };

    [JsonIgnore] public float SkyScale => SkyResolution switch { SkyResolution.Quarter => 0.25f, SkyResolution.Full => 1f, _ => 0.5f };

    [JsonIgnore] public int CascadeCount => Math.Clamp(ShadowCascades, 1, MaxCascades);

    /// <summary>Where each cascade ends, as fractions of the shadow distance: increasing, the last always 1.</summary>
    public float[] CascadeEnds()
    {
        var count = CascadeCount;
        var ends = new float[count];
        float[] splits = [CascadeSplit1, CascadeSplit2, CascadeSplit3];
        var previous = 0f;
        for (var i = 0; i < count - 1; i++)
        {
            // Each split at least a little past the previous one, leaving room for those after it.
            var room = 1f - 0.01f * (count - 1 - i);
            previous = ends[i] = Math.Clamp(splits[i], previous + 0.01f, room);
        }
        ends[count - 1] = 1f;
        return ends;
    }

    /// <summary>The resolution a local light's shadow uses at <paramref name="distance"/> from the camera.</summary>
    public int LocalShadowResolution(int resolution, float distance)
    {
        if (LocalShadowLodDistance <= 0 || distance <= LocalShadowLodDistance) return resolution;
        var level = distance > LocalShadowLodDistance * 2 ? 2 : 1;
        return Math.Max(64, resolution >> level);
    }

    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };

    public static GraphicsSettings Load(string? projectRoot)
    {
        if (projectRoot is null) return new GraphicsSettings();
        var path = Path.Combine(projectRoot, File);
        try
        {
            return System.IO.File.Exists(path) ? JsonSerializer.Deserialize<GraphicsSettings>(System.IO.File.ReadAllText(path), Json) ?? new() : new();
        }
        catch (Exception e) when (e is JsonException or IOException)
        {
            Core.Log.Warning($"Couldn't read {File} ({e.Message}); using the default graphics settings.");
            return new GraphicsSettings();
        }
    }

    public void Save(string projectRoot)
    {
        var path = Path.Combine(projectRoot, File);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        System.IO.File.WriteAllText(path, ToJson());
    }

    public string ToJson() => JsonSerializer.Serialize(this, Json) + "\n";

    public GraphicsSettings Clone() => JsonSerializer.Deserialize<GraphicsSettings>(ToJson(), Json)!;

    public void CopyFrom(GraphicsSettings other)
    {
        ShadowCascades = other.ShadowCascades;
        (CascadeSplit1, CascadeSplit2, CascadeSplit3) = (other.CascadeSplit1, other.CascadeSplit2, other.CascadeSplit3);
        RenderScale = other.RenderScale;
        AdaptiveResolution = other.AdaptiveResolution;
        (VegetationDistance, VegetationDensity, TreeDetail, WaterDetail) = (other.VegetationDistance, other.VegetationDensity, other.TreeDetail, other.WaterDetail);
        CascadeBlend = other.CascadeBlend;
        ShadowFadeOut = other.ShadowFadeOut;
        SoftShadowFilter = other.SoftShadowFilter;
        LocalShadowLodDistance = other.LocalShadowLodDistance;
        CloudQuality = other.CloudQuality;
        FogQuality = other.FogQuality;
        SkyResolution = other.SkyResolution;
        TemporalClouds = other.TemporalClouds;
        LowResolutionReflections = other.LowResolutionReflections;
    }
}
