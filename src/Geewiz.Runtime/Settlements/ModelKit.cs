using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>What a piece of a kit is for.</summary>
public enum KitRole { Wall, Building, Prop, Vehicle }

/// <summary>One model of a kit: what it is for, the picture painted on it, which way its front looks and how often it is picked.</summary>
public sealed class KitPiece
{
    public string Model { get; set; } = "";
    public KitRole Role { get; set; }
    public string? Texture { get; set; }

    /// <summary>Which way its front faces, in degrees from its +z axis.</summary>
    public float FrontYaw { get; set; }

    public float Weight { get; set; } = 1;

    /// <summary>Whether layouts use it.</summary>
    public bool Use { get; set; } = true;

    [JsonIgnore] public string Name => Path.GetFileNameWithoutExtension(Model);
}

/// <summary>
/// A set of models to build settlements from, saved as a <c>.kit</c> file (plain JSON): which models are walls, buildings, props and vehicles, and what is painted on each, so
/// it is said once for a whole pack and not object by object.
/// </summary>
public sealed class ModelKit
{
    public const string Extension = ".kit";

    public string Name { get; set; } = "Kit";

    /// <summary>Tints everything placed from the kit: white as the textures are, darker and warmer for a weathered look.</summary>
    public float[] Tint { get; set; } = [1, 1, 1, 1];

    public List<KitPiece> Pieces { get; set; } = [];

    public IEnumerable<KitPiece> Of(KitRole role) => Pieces.Where(p => p.Role == role);

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase, Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) } };

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    public static ModelKit? FromJson(string text)
    {
        try { return JsonSerializer.Deserialize<ModelKit>(text, Json); }
        catch (JsonException) { return null; }
    }

    // Names that mark a part of something rather than a thing to place by itself.
    static readonly string[] Parts = ["glass", "_door", "attach", "interior", "wheel", "steering", "_lid", "_handle", "_flap", "fx_", "sk_wep", "sm_wep", "chr_", "item_", "collision"];

    static readonly string[] Walls = ["wall", "fence", "barricade", "sandbag", "tanktrap", "barrier", "palisade", "hedge"];

    /// <summary>What a model is for, from its name; null for a part of something, or a thing a settlement isn't built from (a weapon, a tree).</summary>
    public static KitRole? RoleOf(string name)
    {
        var n = name.ToLowerInvariant();
        if (Parts.Any(n.Contains) || n.Contains("_env_") || n.StartsWith("env_", StringComparison.Ordinal)) return null;
        if (n.Contains("veh") || n.Contains("car_") || n.Contains("truck")) return KitRole.Vehicle;
        if (Walls.Any(n.Contains)) return KitRole.Wall;
        if (n.Contains("bld") || n.Contains("house") || n.Contains("building") || n.Contains("shop") || n.Contains("tent")) return KitRole.Building;
        return KitRole.Prop;
    }

    /// <summary>
    /// A kit of every model in a folder of the project (and below), sorted into roles by name, each painted with the folder's likeliest texture: a vehicle one for vehicles,
    /// the first "01" or only image for the rest.
    /// </summary>
    public static ModelKit FromFolder(string projectRoot, string folder, string name)
    {
        var full = Path.Combine(projectRoot, folder);
        var kit = new ModelKit { Name = name };
        if (!Directory.Exists(full)) return kit;
        string Relative(string path) => Path.GetRelativePath(projectRoot, path).Replace('\\', '/');
        var images = Directory.EnumerateFiles(full, "*", SearchOption.AllDirectories).Where(Textures.IsImage).Order(StringComparer.OrdinalIgnoreCase).Select(Relative).ToList();
        bool Is(string path, params string[] words) => words.All(w => Path.GetFileNameWithoutExtension(path).Contains(w, StringComparison.OrdinalIgnoreCase));
        var plain = images.FirstOrDefault(i => Is(i, "texture", "01_a")) ?? images.FirstOrDefault(i => Is(i, "01") && !Is(i, "veh") && !Is(i, "emissive") && !Is(i, "normal")) ?? images.FirstOrDefault();
        var vehicle = images.FirstOrDefault(i => Is(i, "veh", "mud")) ?? images.FirstOrDefault(i => Is(i, "veh") && !Is(i, "emissive")) ?? plain;
        foreach (var model in Directory.EnumerateFiles(full, "*", SearchOption.AllDirectories).Order(StringComparer.OrdinalIgnoreCase))
        {
            if (!new[] { ".fbx", ".obj", ".glb", ".gltf" }.Contains(Path.GetExtension(model).ToLowerInvariant())) continue;
            var stem = Path.GetFileNameWithoutExtension(model);
            if (RoleOf(stem) is not { } role) continue;
            // Props that are big or few are set out one by one; very long or rare things (pylons, towers) are not in anything's default.
            var use = !new[] { "pylon", "bridge", "cooling", "crane", "powerpole", "sign", "rubble", "pebble", "tower", "smokestack", "lighthouse", "highrise", "nuke" }.Any(w => stem.Contains(w, StringComparison.OrdinalIgnoreCase));
            // Buildings of the "SM_Bld" naming style face +x; others are taken to face +z (a kit's "fronts" can be turned either way).
            var front = role == KitRole.Building && stem.StartsWith("SM_Bld", StringComparison.OrdinalIgnoreCase) ? 90 : 0;
            kit.Pieces.Add(new KitPiece { Model = Relative(model), Role = role, Texture = role == KitRole.Vehicle ? vehicle : plain, Use = use, FrontYaw = front });
        }
        return kit;
    }
}
