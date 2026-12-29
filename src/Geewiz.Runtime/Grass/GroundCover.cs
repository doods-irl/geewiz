using System.Numerics;
using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>What a layer of ground cover is.</summary>
public enum CoverKind
{
    /// <summary>Ferns: fronds arching out from one place.</summary>
    Ferns,
    /// <summary>Fallen leaves, flat on the ground, in browns and ochres.</summary>
    Litter,
    /// <summary>Clover and low weeds: flat patches of three-lobed leaves.</summary>
    Clover,
    /// <summary>Little groups of mushrooms: stem, cap and gills.</summary>
    Mushrooms,
    /// <summary>Stones, half buried.</summary>
    Pebbles,
    /// <summary>Fallen branches with twigs.</summary>
    Branches,
    /// <summary>Upright grass fans sharing one root, with a cutout texture.</summary>
    Tussocks,
    /// <summary>Cattails: tall sheaves of blades with brown heads, in the edge of the water and beside it.</summary>
    Cattails,
    /// <summary>Rushes: dense tufts of thin upright stems, on wet ground.</summary>
    Rushes,
    /// <summary>Water lilies: leaves and flowers lying on slow fresh water. They grow nowhere else.</summary>
    WaterLilies,
}

/// <summary>One kind of ground cover in a <see cref="GroundCover"/>: how much, how big, how far, where it likes to grow, and what it is drawn with.</summary>
public sealed class CoverLayer
{
    public CoverKind Kind { get; set; } = CoverKind.Ferns;

    /// <summary>How many grow on each square metre, before patches and trees thin them.</summary>
    public float Density { get; set; } = 0.35f;

    /// <summary>How big one is, in metres across (a fern's spread; a patch of leaves' side).</summary>
    public float Size { get; set; } = 0.9f;

    /// <summary>How far from the camera it is drawn, in metres: it thins out and shrinks away towards this.</summary>
    public float Distance { get; set; } = 40;

    /// <summary>Fraction of the draw distance over which this layer fades into the terrain.</summary>
    public float FadeFraction { get; set; } = .28f;

    /// <summary>How big the patches it grows in are, in metres, and how much they matter (0 even, 1 only in the middle of patches).</summary>
    public float PatchScale { get; set; } = 8;
    public float PatchStrength { get; set; } = 0.6f;

    /// <summary>How much it keeps to the ground under trees (their crowns): 0 everywhere alike, 1 only under them.</summary>
    public float UnderTrees { get; set; } = 0.6f;

    /// <summary>How deep it stands in water, in metres: 0 for what keeps to dry land. For water lilies, the deepest water they reach up through.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public float Wading { get; set; }

    /// <summary>The shader and settings (the built-in Cover shader; its Height and fade distances are filled in from here).</summary>
    public ShaderLayer Material { get; set; } = new() { Shader = "Cover" };

    /// <summary>Whether this kind is cut out of a picture (ferns, leaves, clover) rather than solid.</summary>
    [JsonIgnore] public bool IsCutOut => Kind is CoverKind.Tussocks or CoverKind.Ferns or CoverKind.Litter or CoverKind.Clover;

    /// <summary>Whether this kind lies on the ground (turned to its slope) rather than standing up.</summary>
    [JsonIgnore] public bool LiesFlat => Kind is CoverKind.Litter or CoverKind.Clover or CoverKind.Branches or CoverKind.Pebbles;

    /// <summary>A layer of a kind with settings that suit it.</summary>
    public static CoverLayer Preset(CoverKind kind) => kind switch
    {
        CoverKind.Tussocks => new CoverLayer
        {
            Kind=kind, Density=6, Size=.52f, Distance=34, PatchScale=4, PatchStrength=.45f, UnderTrees=0,
            Material=new ShaderLayer { Shader="Cover", Properties=new() { ["Color"]=[.52f,.58f,.31f,1], ["Sway"]=[.26f], ["Dark"]=[.48f], ["Softness"]=[.48f], ["GroundLight"]=[.86f] } }
        },
        CoverKind.Clover => new CoverLayer
        {
            Kind = kind, Density = 5, Size = 0.5f, Distance = 22, PatchScale = 5, PatchStrength = 0.55f, UnderTrees = 0.1f,
            Material = new ShaderLayer { Shader = "Cover", Properties = new() { ["Color"] = [0.36f, 0.56f, 0.2f, 1f], ["Sway"] = [0f], ["Dark"] = [0f], ["Softness"] = [0.2f], ["Translucency"] = [0.3f], ["GroundLight"] = [0.8f] } },
        },
        CoverKind.Mushrooms => new CoverLayer
        {
            Kind = kind, Density = 0.1f, Size = 1, Distance = 18, PatchScale = 5, PatchStrength = 0.9f, UnderTrees = 0.8f,
            Material = new ShaderLayer { Shader = "Detail", Properties = new() { ["Color"] = [0.55f, 0.3f, 0.15f, 1f], ["Color2"] = [0.86f, 0.8f, 0.68f, 1f], ["Stem"] = [1f], ["Variation"] = [0.45f], ["Roughness"] = [0.25f], ["Dark"] = [0.2f], ["Height"] = [0.1f] } },
        },
        CoverKind.Pebbles => new CoverLayer
        {
            Kind = kind, Density = 0.3f, Size = 1, Distance = 25, PatchScale = 6, PatchStrength = 0.6f, UnderTrees = 0,
            Material = new ShaderLayer { Shader = "Detail", Properties = new() { ["Color"] = [0.46f, 0.44f, 0.41f, 1f], ["Variation"] = [0.35f], ["Roughness"] = [1f], ["Moss"] = [0.25f], ["Height"] = [0.06f] } },
        },
        CoverKind.Branches => new CoverLayer
        {
            Kind = kind, Density = 0.12f, Size = 1, Distance = 28, PatchScale = 8, PatchStrength = 0.4f, UnderTrees = 0.8f,
            Material = new ShaderLayer { Shader = "Detail", Properties = new() { ["Color"] = [0.33f, 0.24f, 0.17f, 1f], ["Variation"] = [0.3f], ["Roughness"] = [0.8f], ["Moss"] = [0.35f], ["Dark"] = [0.15f], ["Height"] = [0.08f] } },
        },
        CoverKind.Litter => new CoverLayer
        {
            Kind = kind, Density = 1.8f, Size = 1.2f, Distance = 28, PatchScale = 6, PatchStrength = 0.3f, UnderTrees = 0.9f,
            Material = new ShaderLayer { Shader = "Cover", Properties = new() { ["Color"] = [0.82f, 0.78f, 0.72f, 1f], ["Sway"] = [0f], ["Dark"] = [0f], ["Softness"] = [0.1f], ["Translucency"] = [0f], ["GroundLight"] = [0.9f] } },
        },
        CoverKind.Cattails => new CoverLayer
        {
            Kind = kind, Density = 1.7f, Size = 2.1f, Distance = 150, FadeFraction = .5f, PatchScale = 11, PatchStrength = 0.92f, UnderTrees = 0, Wading = .6f,
            Material = Stems(new(.17f, .27f, .1f), new(.13f, .085f, .05f), .45f, .5f),
        },
        CoverKind.Rushes => new CoverLayer
        {
            Kind = kind, Density = 2.4f, Size = 0.85f, Distance = 80, FadeFraction = .5f, PatchScale = 6, PatchStrength = 0.8f, UnderTrees = 0, Wading = .2f,
            Material = Stems(new(.12f, .21f, .08f), new(.2f, .1f, .045f), .35f, .3f),
        },
        CoverKind.WaterLilies => new CoverLayer
        {
            Kind = kind, Density = 0.5f, Size = 1.5f, Distance = 90, FadeFraction = .3f, PatchScale = 13, PatchStrength = 0.97f, UnderTrees = 0, Wading = 2.2f,
            Material = new ShaderLayer { Shader = "Detail", Properties = new() { ["Color"] = [0.9f, 0.84f, 0.86f, 1f], ["Color2"] = [0.15f, 0.27f, 0.09f, 1f], ["Stem"] = [1f], ["Variation"] = [0.4f], ["Roughness"] = [0.15f], ["Smoothness"] = [0.62f], ["GroundBlend"] = [0f], ["FarBlend"] = [0f], ["GroundLight"] = [0f], ["Dark"] = [0f], ["Height"] = [0.08f] } },
        },
        _ => new CoverLayer
        {
            Kind = kind, Density = 0.35f, Size = 0.95f, Distance = 40, PatchScale = 8, PatchStrength = 0.65f, UnderTrees = 0.6f,
            Material = new ShaderLayer { Shader = "Cover", Properties = new() { ["Color"] = [0.2f, 0.42f, 0.14f, 1f], ["Sway"] = [0.6f], ["Dark"] = [0.5f], ["Softness"] = [0.4f], ["Translucency"] = [0.8f], ["GroundLight"] = [0.4f] } },
        },
    };

    static ShaderLayer Stems(Vector3 green, Vector3 heads, float tips, float sway) => new()
    {
        Shader = "Detail",
        Properties = new()
        {
            ["Color"] = [heads.X, heads.Y, heads.Z, 1], ["Color2"] = [green.X, green.Y, green.Z, 1], ["Stem"] = [1], ["Variation"] = [.45f], ["Roughness"] = [0], ["Softness"] = [.55f], ["Dark"] = [.55f],
            ["GroundBlend"] = [.3f], ["GroundLight"] = [.3f], ["FarBlend"] = [.45f], ["Smoothness"] = [.3f], ["Height"] = [1], ["Sway"] = [sway], ["Tips"] = [tips],
        }
    };

    /// <summary>What grows together in a marsh: cattails in the water's edge, rushes and sedge tussocks on the wet ground behind, ferns under what trees there are, and lilies out on slow water.</summary>
    public static List<CoverLayer> Marsh()
    {
        var sedge = Preset(CoverKind.Tussocks);
        (sedge.Density, sedge.Size, sedge.Distance, sedge.PatchStrength, sedge.Wading) = (4.5f, .95f, 70, .5f, .1f);
        (sedge.Material.Properties["Color"], sedge.Material.Properties["Dark"]) = ([.5f, .56f, .27f, 1], [.6f]);
        var young = Preset(CoverKind.Cattails);
        (young.Density, young.Size, young.PatchScale, young.PatchStrength) = (.5f, 1.5f, 5, .85f);
        var ferns = Preset(CoverKind.Ferns);
        (ferns.Density, ferns.Size, ferns.UnderTrees) = (.5f, 1.2f, .5f);
        return [Preset(CoverKind.Cattails), young, Preset(CoverKind.Rushes), sedge, ferns, Preset(CoverKind.WaterLilies)];
    }
}

/// <summary>
/// Things that lie and grow on the ground between grass and trees: ferns, fallen leaves, clover, mushrooms, pebbles, fallen branches. Like grass, they are made as the camera comes near (16 m chunks, a few at a time),
/// from rules: the terrain's paint, slope and height, patches by noise, and the <b>trees</b> in the scene (each layer says how much it keeps to the ground under crowns: the
/// scene's Tree objects and the trees of a nature painter are found). Each carries the colour and slope of the ground under it, so it is lit as the ground is. Nothing is
/// saved but the settings.
/// </summary>
public sealed class GroundCover : Component, IInstanceLayers
{
    /// <summary>The width and depth, in metres, of the area (centred on this object) it may grow in.</summary>
    public Vector2 Area { get; set; } = new(100, 100);

    /// <summary>The layers: each a kind of cover with its own density and rules.</summary>
    public List<CoverLayer> Layers { get; set; } = [CoverLayer.Preset(CoverKind.Ferns), CoverLayer.Preset(CoverKind.Litter)];

    /// <summary>Grow on the terrain under each place (its height, slope and paint); off, on flat ground at this object's height.</summary>
    public bool OnTerrain { get; set; } = true;

    /// <summary>
    /// Keep to wet ground: only where it lies less than this many metres above the fresh water of a river or lake near by. 0 grows anywhere. What makes a cover a marsh: put it on a
    /// terrain and it finds the banks and hollows for itself.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public float NearWater { get; set; }

    /// <summary>Use the regional terrain on the same entity, with its exact tree and rock footprints.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Regional { get; set; }

    /// <summary>Only where this terrain paint layer is; −1 anywhere.</summary>
    public int Layer { get; set; } = -1;

    /// <summary>The slopes, in degrees, and heights (world Y) it grows on.</summary>
    public float MinSlope { get; set; }
    public float MaxSlope { get; set; } = 40;
    public float MinHeight { get; set; } = -10000;
    public float MaxHeight { get; set; } = 10000;

    /// <summary>The same seed and settings always grow the same cover.</summary>
    public int Seed { get; set; } = 1;

    /// <summary>Shows shadows cast onto it.</summary>
    public bool ReceiveShadows { get; set; } = true;

    /// <summary>Ferns, mushrooms, pebbles and fallen branches cast shadows from near the camera (flat litter and clover do not).</summary>
    public bool CastShadows { get; set; } = true;

    /// <summary>How far from the camera, in metres, they cast.</summary>
    public float ShadowDistance { get; set; } = 16;

    // ---------------------------------------------------------------- what the Inspector reads

    [JsonIgnore, Hide] public int Loaded => _fields.Sum(f => f.Loaded);
    [JsonIgnore, Hide] public int DrawnLast => _fields.Sum(f => f.DrawnLast);
    [JsonIgnore, Hide] public long TrianglesLast => _fields.Sum(f => f.TrianglesLast);

    /// <summary>How many of layer <paramref name="layer"/> are grown now.</summary>
    public int LoadedOf(int layer) => layer >= 0 && layer < _fields.Count ? _fields[layer].Loaded : 0;

    /// <summary>The meshes of a layer at each level of detail.</summary>
    public IReadOnlyList<Mesh> MeshesOf(int layer) { Prepare(); return layer >= 0 && layer < _fields.Count ? _fields[layer].Meshes : []; }

    /// <summary>Grows everything again at once (after editing the terrain or the trees).</summary>
    public void Rebuild() => _signature = 0;

    // ---------------------------------------------------------------- growing

    readonly List<GrassField> _fields = [];
    int _signature;
    bool _prepared;
    long _checkedAt;
    int _landSeen;
    NoiseSource _noise = new(1);
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, float> _treeHeights = new(StringComparer.Ordinal);   // (chunks are grown on several threads)

    readonly System.Collections.Concurrent.ConcurrentDictionary<(int, int), WetGround?> _wet = new();       // the water round each chunk; null: none near

    int Sign()
    {
        var h = new HashCode();
        h.Add(Regional); h.Add(Area); h.Add(OnTerrain); h.Add(Layer); h.Add(MinSlope); h.Add(MaxSlope); h.Add(MinHeight); h.Add(MaxHeight); h.Add(Seed); h.Add(NearWater);
        h.Add(Entity?.Transform.WorldMatrix() ?? Matrix4x4.Identity);
        foreach (var l in Layers) { h.Add(l.Kind); h.Add(l.Density); h.Add(l.Size); h.Add(l.PatchScale); h.Add(l.PatchStrength); h.Add(l.UnderTrees); h.Add(l.Wading); }
        h.Add(TreeSignature());
        h.Add(River.Sheets(Entity?.Scene).Version); h.Add(FlowingWater.In(Entity?.Scene).Version);          // nothing grows under water, so when that moves
        if (NearWater > 0 || Layers.Any(l => l.Wading > 0)) h.Add(WetGround.LakesVersion(Entity?.Scene));
        return h.ToHashCode() | 1;
    }

    /// <summary>Changes whenever a tree is added, moved or removed (the scene's Tree objects and painted trees), so the cover under them is grown again.</summary>
    int TreeSignature()
    {
        var h = new HashCode();
        if (Entity?.Scene is not { } scene) return 0;
        foreach (var tree in scene.Active<Tree>()) h.Add(tree.Entity!.Transform.WorldPosition());
        foreach (var painted in scene.Active<PaintedInstances>()) { h.Add(painted.Enabled); h.Add(painted.Items); h.Add(painted.Items.Revision); h.Add(painted.Items.Count); foreach (var b in painted.Palette) h.Add(b.Tree); }
        return h.ToHashCode();
    }

    void Prepare()
    {
        var now = Environment.TickCount64;
        if (_prepared && now - _checkedAt < 100) return;     // settings and trees are looked at again ten times a second
        _checkedAt = now;
        var land = Entity?.Scene is { } scene ? GroundFollow.Of(scene).Look : 0;
        if (land != _landSeen)
        {
            _landSeen = land;
            foreach (var field in _fields) field.Stale();      // the land moved or was repainted
            _wet.Clear();
        }
        var signature = Sign();
        if (_prepared && signature == _signature) return;
        _prepared = true;
        _signature = signature;
        _noise = new NoiseSource(Seed);
        _treeHeights.Clear();
        _wet.Clear();
        _fields.Clear();
        for (var i = 0; i < Layers.Count; i++)
        {
            var (index, layer) = (i, Layers[i]);
            var field = new GrassField((x, z) => MakeChunk(index, x, z), () => ReachOf(layer));
            var meshes = layer.Kind switch
            {
                CoverKind.Tussocks => CoverMesh.Tussocks(layer.Size),
                CoverKind.Litter => CoverMesh.Litter(layer.Size, Seed + i),
                CoverKind.Clover => CoverMesh.Clover(layer.Size, Seed + i),
                CoverKind.Mushrooms => CoverMesh.Mushrooms(layer.Size, Seed + i),
                CoverKind.Pebbles => CoverMesh.Pebbles(layer.Size, Seed + i),
                CoverKind.Branches => CoverMesh.Branches(layer.Size, Seed + i),
                CoverKind.Cattails => CoverMesh.Cattails(layer.Size, Seed + i),
                CoverKind.Rushes => CoverMesh.Rushes(layer.Size, Seed + i),
                CoverKind.WaterLilies => CoverMesh.Lilies(layer.Size, Seed + i),
                _ => CoverMesh.Ferns(layer.Size, Seed + i),
            };
            field.Reset(meshes, MathF.Max(layer.Distance * 0.3f, 1), MathF.Max(layer.Distance * 0.65f, 2));
            _fields.Add(field);
        }
    }

    /// <summary>How high a layer's things stand above the ground, in metres (for the boxes round chunks).</summary>
    static float ReachOf(CoverLayer layer) => layer.Kind switch
    {
        CoverKind.Ferns or CoverKind.Tussocks => layer.Size * 0.5f,
        CoverKind.Mushrooms => 0.15f * layer.Size + 0.05f,
        CoverKind.Pebbles => 0.1f * layer.Size + 0.05f,
        CoverKind.Branches => 0.3f * layer.Size + 0.1f,
        CoverKind.Cattails or CoverKind.Rushes => layer.Size,
        _ => 0.15f,
    };

    /// <inheritdoc/>
    public IReadOnlyList<InstanceLayer> InstanceLayers()
    {
        Prepare();
        var layers = new List<InstanceLayer>();
        for (var i = 0; i < Layers.Count && i < _fields.Count; i++)
        {
            var layer = Layers[i];
            if (layer.Density <= 0) continue;
            var settings = new ShaderLayer { Shader = layer.Material.Shader, Properties = new(layer.Material.Properties), Textures = new(layer.Material.Textures) };
            if (layer.Kind==CoverKind.Tussocks) settings.Properties["Turf"]=[1];
            settings.Properties["Height"] = [layer.Kind is CoverKind.Ferns or CoverKind.Tussocks ? layer.Size * 0.5f : ReachOf(layer)];
            settings.Properties["FadeStart"] = [layer.Distance * (1f - Math.Clamp(layer.FadeFraction, .01f, 1f))];
            settings.Properties["FadeEnd"] = [layer.Distance];
            if (layer.IsCutOut && string.IsNullOrWhiteSpace(settings.Textures.GetValueOrDefault("Cutout")))
                settings.Textures["Cutout"] = layer.Kind switch
                {
                    CoverKind.Tussocks => LeafTextures.EnsureGrass(),
                    CoverKind.Litter => LeafTextures.EnsureLitter(),
                    CoverKind.Clover => LeafTextures.EnsureClover(),
                    _ => LeafTextures.EnsureFern()
                };
            _fields[i].Thresholds(MathF.Max(layer.Distance * 0.3f, 1), MathF.Max(layer.Distance * 0.65f, 2));
            layers.Add(new InstanceLayer(settings, CastShadows && layer.Kind is CoverKind.Ferns or CoverKind.Mushrooms or CoverKind.Pebbles or CoverKind.Branches or CoverKind.Cattails or CoverKind.Rushes, ReceiveShadows, _fields[i], layer.Distance * Math.Clamp(GraphicsSettings.Current.VegetationDistance, 0.25f, 3f), ShadowDistance));
        }
        return layers;
    }

    /// <summary>Grows the chunks round a point now, for every layer (up to <paramref name="chunks"/> of each, nearest first). For tests and loading screens.</summary>
    public int Warm(Vector3 centre, int chunks = int.MaxValue)
    {
        Prepare();
        var grown = 0;
        for (var i = 0; i < _fields.Count && i < Layers.Count; i++) grown += _fields[i].Warm(centre, Layers[i].Distance, chunks);
        return grown;
    }

    // ---------------------------------------------------------------- the trees

    /// <summary>The trees that can reach into a chunk: where they stand and how far their crown reaches.</summary>
    internal List<(Vector3 Position, float Radius)> TreesNear(int cx, int cz)
    {
        var found = new List<(Vector3, float)>();
        if (Entity?.Scene is not { } scene) return found;
        var centre = new Vector3((cx + 0.5f) * Grass.ChunkSize, 0, (cz + 0.5f) * Grass.ChunkSize);
        var reach = Grass.ChunkSize * 0.75f + 12;
        foreach (var tree in scene.Active<Tree>())
        {
            var at = tree.Entity!.Transform.WorldPosition();
            var radius = CrownRadius(tree.Definition.Height, tree.Entity.Transform.WorldScale().X);
            if (Distance2(at, centre) < (reach + radius) * (reach + radius)) found.Add((at, radius));
        }
        foreach (var painted in scene.Active<PaintedInstances>())
        {
            var data = painted.Items;
            foreach (var i in data.Near(centre, reach + 8))
            {
                var thing = data.Items[i];
                if (thing.CrownRadius > 0) continue;
                if (thing.Brush < 0 || thing.Brush >= painted.Palette.Count || string.IsNullOrEmpty(painted.Palette[thing.Brush].Tree)) continue;
                var radius = CrownRadius(HeightOf(painted.Palette[thing.Brush].Tree!), thing.Scale);
                if (Distance2(thing.Position, centre) < (reach + radius) * (reach + radius)) found.Add((thing.Position, radius));
            }
        }
        return found;
    }

    static float Distance2(Vector3 a, Vector3 b) => (a.X - b.X) * (a.X - b.X) + (a.Z - b.Z) * (a.Z - b.Z);

    /// <summary>How far a tree's crown reaches from its trunk, in metres, for a tree of this height.</summary>
    public static float CrownRadius(float height, float scale = 1) => MathF.Max(1.5f, height * 0.4f) * MathF.Max(scale, 0.1f);

    float HeightOf(string tree)
    {
        if (_treeHeights.TryGetValue(tree, out var known)) return known;
        return _treeHeights[tree] = Trees.Find(tree)?.Height ?? 8;
    }

    /// <summary>How much a point is under trees: 1 under a crown, falling to 0 a little way beyond it.</summary>
    internal static float UnderCrowns(List<(Vector3 Position, float Radius)> trees, float x, float z)
    {
        var best = 0f;
        foreach (var (position, radius) in trees)
        {
            var distance = MathF.Sqrt((position.X - x) * (position.X - x) + (position.Z - z) * (position.Z - z));
            var t = Math.Clamp((distance - radius * 0.65f) / (radius * 0.9f), 0, 1);
            best = MathF.Max(best, 1 - t * t * (3 - 2 * t));
        }
        return best;
    }

    // ---------------------------------------------------------------- one chunk

    static float Smooth(float low, float high, float x)
    {
        var t = Math.Clamp((x - low) / (high - low), 0, 1);
        return t * t * (3 - 2 * t);
    }

    /// <summary>The rotation that turns up (+Y) to a direction.</summary>
    static Matrix4x4 Align(Vector3 up)
    {
        var axis = Vector3.Cross(Vector3.UnitY, up);
        return axis.LengthSquared() < 1e-8f ? Matrix4x4.Identity : Matrix4x4.CreateFromAxisAngle(Vector3.Normalize(axis), MathF.Acos(Math.Clamp(up.Y, -1, 1)));
    }

    /// <summary>The things of layer <paramref name="layerIndex"/> in chunk (<paramref name="cx"/>, <paramref name="cz"/>) as world matrices, in the order they are thinned in (the first stay longest).</summary>
    internal (Matrix4x4[] Items, float MinY, float MaxY) MakeChunk(int layerIndex, int cx, int cz)
    {
        if (layerIndex < 0 || layerIndex >= Layers.Count) return ([], 0, 0);
        var layer = Layers[layerIndex];
        var scene = Entity?.Scene;
        var world = Entity?.Transform.WorldMatrix() ?? Matrix4x4.Identity;
        Matrix4x4.Invert(world, out var inverse);
        var owner = Regional ? Entity?.Get<Terrain>() : null;
        var region = TerrainUnderstory.For(owner);
        if (Regional && (region == null || owner is not { Enabled:true })) return ([],0,0);
        Terrain[] terrains = Regional ? owner is { Enabled:true, Landscape:not null } ? [owner] : []
            : OnTerrain && scene != null ? scene.Active<Terrain>().Where(t => t.Enabled).ToArray() : [];
        var placed = terrains.Select(t => new Terrain.Placed(t)).ToArray();
        if (Layer >= 0 && placed.Length > 0 && !Grass.HasLayer(placed, Layer, cx, cz)) return ([], 0, 0);
        var tints = terrains.Select(Grass.GroundTints).ToArray();
        var half = owner != null ? new Vector2(owner.Size.X,owner.Size.Z)*.5f : new Vector2(MathF.Abs(Area.X), MathF.Abs(Area.Y)) / 2;
        var flat = world.Translation.Y;
        var cells = Math.Clamp((int)MathF.Ceiling(Grass.ChunkSize * MathF.Sqrt(MathF.Max(layer.Density, 0.01f))), 1, 64);
        var step = Grass.ChunkSize / cells;
        var random = new RandomStream(Hashing.Hash(cx, cz, 41 + layerIndex, (uint)Seed));
        var trees = layer.UnderTrees > 0 ? TreesNear(cx, cz) : [];
        var stand = StandCanopy.ForChunk(scene, cx, cz);
        Span<float> weights = stackalloc float[Terrain.MaxLayers];
        var rivers = layer.Kind == CoverKind.Pebbles ? [] : River.Sheets(scene).Rivers;
        var waters = layer.Kind == CoverKind.Pebbles ? [] : FlowingWater.In(scene).Waters;
        // Marsh plants ask the water where it is.
        WetGround? wet = null;
        if (NearWater > 0)
        {
            // Every layer asks the same of the same square.
            if (!_wet.TryGetValue((cx, cz), out wet))
            {
                wet = new WetGround(scene);
                if (!wet.Look(cx * Grass.ChunkSize, cz * Grass.ChunkSize, Grass.ChunkSize, (x, z) =>
                    {
                        foreach (var t in placed) if (t.TryGround(new Vector3(x, flat, z), out var at, out _)) return at;
                        return flat;
                    })) wet = null;
                if (_wet.Count > 4096) _wet.Clear();
                _wet[(cx, cz)] = wet;
            }
            if (wet is null) return ([], 0, 0);
        }
        else if (layer.Wading > 0 || layer.Kind == CoverKind.WaterLilies) wet = new WetGround(scene);
        var picked = new List<(float Rank, Matrix4x4 World)>(cells * cells);
        float low = float.MaxValue, high = float.MinValue;
        var offset = new Vector2(11.3f, -7.1f) * (layerIndex + 1);

        for (var j = 0; j < cells; j++)
            for (var i = 0; i < cells; i++)
            {
                // Every number is drawn whether or not the place is used, so changing a rule doesn't reshuffle what stays.
                var x = cx * Grass.ChunkSize + (i + random.Value()) * step;
                var z = cz * Grass.ChunkSize + (j + random.Value()) * step;
                var (rank, yaw, size) = (random.Value(), random.Range(0, MathF.Tau), random.Range(0.75f, 1.25f));

                var local = Vector3.Transform(new Vector3(x, 0, z), inverse);
                if (MathF.Abs(local.X) > half.X || MathF.Abs(local.Z) > half.Y) continue;

                float canopy = 0;
                var keep = 1f;
                var y = flat;
                var slope = 0f;
                var probe = new Vector3(x, flat, z);
                var up = Vector3.UnitY;
                Terrain? under = null;
                var underIndex = -1;
                for (var k = 0; k < placed.Length; k++) if (placed[k].TryGround(probe, out y, out up)) { under = terrains[k]; underIndex = k; break; }
                var ground = Vector3.Zero;
                if (under is not null)
                {
                    slope = float.RadiansToDegrees(MathF.Acos(Math.Clamp(up.Y, -1, 1)));
                    var terrainLocal = placed[underIndex].Local(new Vector3(x, y, z));
                    if (region != null && under.Landscape?.Recipe is { SeaLevel:>0 } recipe && terrainLocal.Y <= recipe.SeaLevel*under.Size.Y) continue;
                    keep *= under.HabitatAtLocal(terrainLocal.X, terrainLocal.Z);
                    if (region != null)
                    {
                        var (crown,stone) = region.At(terrainLocal.X,terrainLocal.Z);
                        crown = Math.Max(crown, stand?.At(x,z) ?? 0);
                        canopy = crown;
                        float habitat = MathF.Sqrt(keep);
                        keep = layer.Kind switch
                        {
                            CoverKind.Pebbles => Math.Clamp(.035f + .76f*stone + .36f*Maths.SmoothStep(14,39,slope),0,1),
                            CoverKind.Litter or CoverKind.Branches => Math.Max(habitat,crown)*(1-stone),
                            CoverKind.Ferns => Math.Max(habitat,crown*.56f)*(1-stone),
                            _ => habitat*(1-stone)*(1-.68f*crown)
                        };
                        if (slope>36 && layer.Kind!=CoverKind.Pebbles) continue;
                    }
                    var count = under.GrowingWeightsAtLocal(terrainLocal.X, terrainLocal.Z, weights);
                    if (Layer >= 0) keep *= Layer < count ? Math.Clamp(weights[Layer] * 1.4f, 0, 1) : 0;
                    ground = Grass.GroundColour(under, weights[..count], tints[underIndex]);
                }
                else if (Regional || Layer >= 0 && OnTerrain && terrains.Length > 0) continue;
                if (slope < MinSlope || slope > MaxSlope || y < MinHeight || y > MaxHeight) continue;

                if (layer.PatchStrength > 0)
                {
                    var scale = MathF.Max(layer.PatchScale, 0.5f);
                    var patch = 0.5f + 0.5f * _noise.Perlin(x / scale + offset.X, z / scale + offset.Y);
                    keep *= 1 - layer.PatchStrength * (1 - Smooth(0.3f, 0.6f, patch));
                }
                if (layer.UnderTrees > 0)
                {
                    if (stand != null) canopy = Math.Max(canopy, stand.At(x,z));
                    if (trees.Count>0) canopy = Math.Max(canopy,UnderCrowns(trees,x,z));
                    keep *= 1 + layer.UnderTrees*(canopy-1);
                }
                if (NearWater > 0 && rank < keep) keep *= wet!.At(new Vector3(x, y, z), NearWater);
                if (rank >= keep) continue;
                if (wet is null) { if (River.UnderWater(rivers, new Vector3(x, y, z)) || FlowingWater.Covers(waters, new Vector3(x, y, z))) continue; }
                else
                {
                    var surface = wet.Surface(new Vector3(x, y, z));
                    var deep = surface - y ?? 0;
                    if (deep > MathF.Max(layer.Wading, .04f)) continue;
                    if (layer.Kind == CoverKind.WaterLilies)
                    {
                        // On the water, over a bed not far down, and never where it would be carried off.
                        if (deep < .25f || wet.DepthAt(new Vector3(x, y, z)) < .25f || wet.SpeedAt(new Vector3(x, y, z)) > .45f) continue;
                        (y, up, ground) = (surface!.Value, Vector3.UnitY, Vector3.Zero);
                    }
                }

                var thing = layer.LiesFlat
                    ? Matrix4x4.CreateScale(size) * Matrix4x4.CreateRotationY(yaw) * Align(up) * Matrix4x4.CreateTranslation(x, y, z)
                    : Matrix4x4.CreateScale(size) * Matrix4x4.CreateRotationY(yaw) * Matrix4x4.CreateTranslation(x, y, z);
                // The ground under it rides in the matrix's unused column (see InstanceData in the shaders): its colour packed in one number, and which way it faces.
                (thing.M14, thing.M24, thing.M34) = (Grass.PackColour(ground), up.X, up.Z);
                picked.Add((rank / MathF.Max(keep, 1e-4f), thing));
                low = MathF.Min(low, y);
                high = MathF.Max(high, y);
            }
        picked.Sort((a, b) => a.Rank.CompareTo(b.Rank));
        return ([.. picked.Select(p => p.World)], low == float.MaxValue ? flat : low, high == float.MinValue ? flat : high);
    }
}
