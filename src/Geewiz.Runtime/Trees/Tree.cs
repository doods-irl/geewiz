using System.Numerics;
using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>
/// One tree standing where this object is: grown from its <see cref="Definition"/> and <see cref="Seed"/> (the trunk, branches and leaves are generated meshes, not
/// a model file), drawn with levels of detail, casting shadows and swaying in the scene's wind. Pick a preset or a <c>.tree</c> file in the Inspector, change what
/// you like (a taller trunk, more branches, other leaves) and the tree changes as you drag. For a whole forest, make a brush of the tree in a
/// <see cref="PaintedInstances"/> and paint it.
/// </summary>
public sealed class Tree : Component, IInstanceLayers
{
    /// <summary>The recipe. It is kept in the scene, so a tree is as you left it even if the preset or file it came from changes.</summary>
    public TreeDefinition Definition { get; set; } = Trees.BuiltIn("Oak")!;

    /// <summary>Where the recipe came from (a preset's name or a <c>.tree</c> path), so the Inspector can offer to reload it. Empty: made by hand.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Source { get; set; }

    /// <summary>The same seed always grows the same tree; another seed grows another tree of the same kind.</summary>
    public int Seed { get; set; } = 1;

    /// <summary>Stands on the terrain under it: sculpt the land (or move the tree) and it goes to the surface. Turn it off for a tree on top of something else, or one meant to float. With no terrain under it, nothing happens.</summary>
    public bool StickToGround { get; set; } = true;

    /// <summary>How far out this tree keeps its detail: its levels' switch distances (and billboard's) are multiplied by this, on top of Project Settings > Graphics > tree detail.</summary>
    public float DetailScale { get; set; } = 1;

    public bool CastShadows { get; set; } = true;
    public bool ReceiveShadows { get; set; } = true;

    /// <summary>Beyond this distance from the camera the tree isn't drawn (0: always).</summary>
    public float DrawDistance { get; set; }

    // ---------------------------------------------------------------- what is grown

    GeneratedTree? _grown;
    int _signature;
    readonly InstanceField _bark = new(), _leaves = new(), _billboard = new();
    InstanceLayer[] _layers = [];

    /// <summary>The tree as it is now (grown again if the recipe, seed or place changed).</summary>
    [JsonIgnore, Hide] public GeneratedTree Grown { get { Prepare(); return _grown!; } }

    /// <summary>How many triangles the whole tree has at each level of detail (for the Inspector).</summary>
    [JsonIgnore, Hide] public int[] TrianglesByLevel => [.. Grown.Lods.Select(l => l.Triangles)];

    /// <summary>Takes a preset's or a file's recipe (and remembers where it came from). False when there is no such tree.</summary>
    public bool Use(string reference)
    {
        if (Trees.Find(reference) is not { } found) return false;
        Definition.CopyFrom(found);
        Definition.Name = found.Name;
        Source = reference;
        _checkedAt = 0; // grow it now
        return true;
    }

    long _checkedAt;
    Matrix4x4 _placedAt;

    /// <summary>Moves the tree onto the terrain if it is off it. True when it moved.</summary>
    public bool SettleOnGround()
    {
        if (!StickToGround || Entity is not { Scene: { } scene } entity) return false;
        var ground = GroundFollow.Of(scene);
        if (ground.Terrains.Length == 0) return false;
        var at = entity.Transform.WorldPosition();
        if (GroundFollow.Under(ground.Terrains, at.X, at.Z) is not { } under || MathF.Abs(under.Height - at.Y) <= 0.05f) return false;
        entity.Transform.SetWorldPosition(new Vector3(at.X, under.Height, at.Z));
        return true;
    }

    void Prepare()
    {
        SettleOnGround();
        var world = Entity?.Transform.WorldMatrix() ?? Matrix4x4.Identity;
        // The recipe is looked at again at most ten times a second (it is saved as text, so asking is not free): edits show a moment after they're made.
        var now = Environment.TickCount64;
        if (_grown is not null && now - _checkedAt < 100 && world == _placedAt) return;
        _checkedAt = now;
        _placedAt = world;
        var detail = Math.Clamp(DetailScale * GraphicsSettings.Current.TreeDetail, 0.1f, 8f);
        var signature = HashCode.Combine(Definition.Signature(), Seed, world, detail);
        if (_grown is not null && signature == _signature) return;
        _signature = signature;
        _grown = Trees.Grow(Definition, Seed);
        var lods = _grown.Lods;
        (float, float) from = (Definition.LodDistance1 * detail, Definition.LodDistance2 * detail);
        // Far enough away the meshes are replaced by a few cards showing the tree (a level that draws nothing, and a layer of its own for the cards).
        var billboard = _grown.Billboard;
        var (cardsFrom, meshesTo) = (_grown.BillboardFrom * detail, _grown.BillboardTo * detail);
        var barkLevels = new List<(Mesh, float)> { (lods[0].Bark, 0), (lods[1].Bark, from.Item1), (lods[2].Bark, from.Item2) };
        if (billboard is not null) barkLevels.Add((TreeBillboard.Nothing, meshesTo));
        _bark.SetMeshes(barkLevels);
        _bark.Build([world], lods[0].Bark);
        var near = billboard is null ? SunShadow.ByDistance : SunShadow.NearCascades;
        var layers = new List<InstanceLayer> { new(Faded(_grown.BarkMaterial, detail), CastShadows, ReceiveShadows, _bark, DrawDistance, Sun: near) };
        if (lods[0].Leaves is { } leaves)
        {
            var leafLevels = new List<(Mesh, float)> { (leaves, 0), (lods[1].Leaves ?? leaves, from.Item1), (lods[2].Leaves ?? leaves, from.Item2) };
            if (billboard is not null) leafLevels.Add((TreeBillboard.Nothing, meshesTo));
            _leaves.SetMeshes(leafLevels);
            _leaves.Build([world], leaves);
            layers.Add(new InstanceLayer(Faded(_grown.LeafMaterial, detail), CastShadows, ReceiveShadows, _leaves, DrawDistance, Sun: near));
        }
        if (billboard is not null)
        {
            _billboard.SetMeshes([(TreeBillboard.Nothing, 0), (billboard.Mesh, cardsFrom)]);
            _billboard.Build([world], billboard.Mesh);
            layers.Add(new InstanceLayer(Faded(billboard.Material, detail), CastShadows, ReceiveShadows, _billboard, DrawDistance, Sun: SunShadow.FarCascades));
        }
        _layers = [.. layers];
    }

    /// <summary>A material with its billboard hand-over distances moved with the detail scale (the same material when they don't move).</summary>
    internal static ShaderLayer Faded(ShaderLayer material, float detail)
    {
        if (detail == 1 || !material.Properties.ContainsKey("FadeTo")) return material;
        var copy = new ShaderLayer { Shader = material.Shader, Properties = new(material.Properties), Textures = new(material.Textures) };
        copy.Properties["FadeFrom"] = [material.Properties["FadeFrom"][0] * detail];
        copy.Properties["FadeTo"] = [material.Properties["FadeTo"][0] * detail];
        return copy;
    }

    /// <inheritdoc/>
    public IReadOnlyList<InstanceLayer> InstanceLayers()
    {
        Prepare();
        _grown!.Billboard?.Ensure();
        // The draw distance and shadow settings are the object's, read fresh so they apply without growing the tree again. The billboard casts too: its crossed
        // cards make a tree-shaped shadow from any sun, and without it the ground under every far tree would stand in full sun.
        return [.. _layers.Select(l => l with { CastShadows = CastShadows && Definition.CastShadows, ReceiveShadows = ReceiveShadows, DrawDistance = DrawDistance })];
    }
}
