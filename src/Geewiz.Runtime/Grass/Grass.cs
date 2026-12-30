using System.Diagnostics;
using System.Numerics;
using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>
/// Grass over an area or a terrain: too many blades to store, so they are made as the camera comes near. The ground is cut into 16 m chunks, and each chunk that comes within
/// <see cref="Distance"/> grows its clumps (a few blades each) from the rules here: where the terrain's paint, slope and height allow, thinned into patches by noise. Nothing is
/// saved but the settings. Clumps are drawn instanced with three levels of detail by distance, thinning and shrinking to nothing at the far edge, and sway in the scene's wind.
/// </summary>
public sealed class Grass : Component, IInstanceLayers
{
    /// <summary>The width and depth, in metres, of the area (centred on this object) grass may grow in.</summary>
    public Vector2 Area { get; set; } = new(100, 100);

    /// <summary>How far from the camera grass is drawn, in metres: it thins out and shrinks to nothing towards this.</summary>
    public float Distance { get; set; } = 70;

    /// <summary>Fraction of the draw distance over which this layer fades into the terrain.</summary>
    public float FadeFraction { get; set; } = .28f;

    /// <summary>How many clumps grow on each square metre, before the rules and patches thin them.</summary>
    public float Density { get; set; } = 8;

    /// <summary>Blades in a clump (a full one, up close).</summary>
    public int Blades { get; set; } = 8;

    /// <summary>How tall the blades are, in metres, and how much that varies from clump to clump (0.3: a third taller or shorter).</summary>
    public float Height { get; set; } = 0.55f;
    public float HeightVariation { get; set; } = 0.35f;

    /// <summary>How much the length of the grass differs from place to place: patches of long and short (0: the same everywhere).</summary>
    public float LengthVariation { get; set; } = 0.6f;

    /// <summary>How big, in metres, the long and short patches are.</summary>
    public float LengthPatchScale { get; set; } = 5;

    /// <summary>The share of clumps that stand out as tall, thin tufts above the rest.</summary>
    public float Tufts { get; set; } = 0.05f;

    /// <summary>How wide a blade is at its foot, in metres.</summary>
    public float Width { get; set; } = 0.045f;

    /// <summary>How far a clump's blades spread from its middle, in metres.</summary>
    public float ClumpRadius { get; set; } = 0.13f;

    /// <summary>Grow on the terrain under each place (its height, slope and paint); off, on flat ground at this object's height.</summary>
    public bool OnTerrain { get; set; } = true;

    /// <summary>Use the regional terrain on the same entity, with its exact tree and rock footprints.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Regional { get; set; }

    /// <summary>Only where this terrain paint layer is (grass thins where the paint fades out); −1 anywhere.</summary>
    public int Layer { get; set; } = -1;

    /// <summary>Clear grass and flowers from roads and their shoulders.</summary>
    public bool AvoidRoads { get; set; }

    // Index overlapping discs by grass chunk. Building a chunk never needs a
    // closest-point search over every spline for every candidate tuft.
    readonly Dictionary<(int X, int Z), List<Vector3>> _roads = new();

    void IndexRoads()
    {
        _roads.Clear();
        if (!AvoidRoads || Entity?.Scene is not { } scene) return;
        static int Cell(float v) => (int)MathF.Floor(v / ChunkSize);
        foreach (var road in scene.Active<Road>())
        {
            if (!road.Enabled || road.Length <= 0) continue;
            float radius = MathF.Max(0.5f, road.TotalWidth / 2 + ClumpRadius);
            int steps = (int)MathF.Ceiling(road.Length / Math.Min(radius * 0.6f, 2));
            for (int i = 0; i <= steps; i++)
            {
                var p = road.PointAt(road.Length * i / steps).Point;
                for (int z = Cell(p.Z - radius); z <= Cell(p.Z + radius); z++)
                    for (int x = Cell(p.X - radius); x <= Cell(p.X + radius); x++)
                    {
                        if (!_roads.TryGetValue((x, z), out var list)) _roads[(x, z)] = list = [];
                        list.Add(new Vector3(p.X, radius * radius, p.Z));
                    }
            }
        }
    }

    /// <summary>The slopes, in degrees, and the heights (world Y) it grows on.</summary>
    public float MinSlope { get; set; }
    public float MaxSlope { get; set; } = 40;
    public float MinHeight { get; set; } = -10000;
    public float MaxHeight { get; set; } = 10000;

    /// <summary>Patches: how big (metres) the bare and lush areas are, and how much they matter (0 grass everywhere evenly, 1 bare patches between lush ones).</summary>
    public float PatchScale { get; set; } = 14;
    public float PatchStrength { get; set; } = 0.35f;

    /// <summary>
    /// How much the grass grows in colonies that spread over the ground, as it would, instead of everywhere the rules allow: 0 not at all, 1 only where a colony reached.
    /// Colonies spread further on damp, gentle ground, and thin out in the shade of painted trees (see <see cref="ForestSimulation.Meadow"/>).
    /// </summary>
    public float Clustering { get; set; }

    float[]? _cover;
    (Vector2 Low, Vector2 Size, int Side) _coverArea;
    int _coverSignature;

    /// <summary>Works out where the colonies are, when the land under them, the trees over them or the settings changed.</summary>
    void Colonise()
    {
        if (Clustering <= 0 || Entity?.Scene is not { } scene) { _cover = null; return; }
        var terrain = scene.Active<Terrain>().FirstOrDefault(t => t.Enabled && t.Entity is not null);
        if (terrain is null) { _cover = null; return; }
        var trees = scene.Active<PaintedInstances>().Where(p => p.Palette.Any(b => b.Tree is not null)).ToList();
        var signature = HashCode.Combine(terrain.HeightVersion, terrain.Size, Area, Seed, Entity.Transform.WorldMatrix(), trees.Sum(t => t.Items.Revision), trees.Sum(t => t.Items.Count));
        if (_cover is not null && signature == _coverSignature) return;
        _coverSignature = signature;

        var at = Entity.Transform.WorldPosition();
        var size = new Vector2(MathF.Abs(Area.X), MathF.Abs(Area.Y));
        var low = new Vector2(at.X, at.Z) - size / 2;
        var side = Math.Clamp((int)(MathF.Max(size.X, size.Y) / 1.5f), 32, 384);
        var shade = new float[side * side];
        foreach (var layer in trees)
            foreach (var item in layer.Items.Items)
            {
                if (item.Brush < 0 || item.Brush >= layer.Palette.Count || layer.Palette[item.Brush].Tree is null) continue;
                if (item.CrownRadius > 0) continue; // sampled in metres below, independent of meadow resolution
                var radius = MathF.Max(layer.Palette[item.Brush].Spacing, 1) * item.Scale * 0.6f;
                var cellSize = size / side;
                int cx = (int)((item.Position.X - low.X) / cellSize.X), cz = (int)((item.Position.Z - low.Y) / cellSize.Y);
                int rx = (int)MathF.Ceiling(radius / cellSize.X), rz = (int)MathF.Ceiling(radius / cellSize.Y);
                for (var z = Math.Max(cz - rz, 0); z <= Math.Min(cz + rz, side - 1); z++)
                    for (var x = Math.Max(cx - rx, 0); x <= Math.Min(cx + rx, side - 1); x++) shade[z * side + x] = MathF.Min(shade[z * side + x] + 0.35f, 0.75f);
            }
        var ground = new GrowingGround(terrain);
        _cover = ForestSimulation.Meadow(p =>
        {
            if (ground.At(p) is not { } g || g.Slope > MaxSlope) return 0;
            var cell = (p - low) / size * side;
            var under = shade[Math.Clamp((int)cell.Y, 0, side - 1) * side + Math.Clamp((int)cell.X, 0, side - 1)];
            return (0.45f + 0.55f * g.Wet) * (1 - 0.5f * Maths.SmoothStep(MaxSlope * 0.5f, MaxSlope, g.Slope)) * (1 - under);
        }, low, size, side, Seed);
        _coverArea = (low, size, side);
        _field.Stale();
        _flowerField.Stale();
    }

    /// <summary>Whether any of the terrains has a paint layer anywhere in a chunk.</summary>
    internal static bool HasLayer(Terrain.Placed[] terrains, int layer, int cx, int cz)
    {
        foreach (var t in terrains)
        {
            Vector2 low = new(float.MaxValue), high = new(float.MinValue);
            for (var k = 0; k < 4; k++)
            {
                var p = t.Local(new Vector3((cx + (k & 1)) * ChunkSize, 0, (cz + (k >> 1)) * ChunkSize));
                (low, high) = (Vector2.Min(low, new(p.X, p.Z)), Vector2.Max(high, new(p.X, p.Z)));
            }
            if (t.Terrain.GrowsLayerIn(layer, low, high)) return true;
        }
        return false;
    }

    /// <summary>How much of a place the colonies hold (1 without clustering).</summary>
    public float CoverAt(float x, float z)
    {
        if (_cover is not { } cover) return 1;
        var (low, size, side) = _coverArea;
        var u = Math.Clamp((x - low.X) / size.X * side - 0.5f, 0, side - 1);
        var v = Math.Clamp((z - low.Y) / size.Y * side - 0.5f, 0, side - 1);
        var (x0, z0) = ((int)u, (int)v);
        var (x1, z1) = (Math.Min(x0 + 1, side - 1), Math.Min(z0 + 1, side - 1));
        var held = Maths.Lerp(Maths.Lerp(cover[z0 * side + x0], cover[z0 * side + x1], u - x0), Maths.Lerp(cover[z1 * side + x0], cover[z1 * side + x1], u - x0), v - z0);
        return Maths.Lerp(1, Maths.SmoothStep(0.1f, 0.55f, held), Math.Clamp(Clustering, 0, 1));
    }

    /// <summary>The same seed and settings always grow the same grass.</summary>
    public int Seed { get; set; } = 1;

    // ---------------------------------------------------------------- level of detail

    /// <summary>The share of the clumps still drawn at the far edge (1: as thick as near, at more cost; lower: thinner far away, so there can be more of it near).</summary>
    public float FarDensity { get; set; } = 0.35f;

    /// <summary>How much wider than usual the far clumps' blades are, to cover the ground when fewer are drawn.</summary>
    public float FarWidth { get; set; } = 1;

    /// <summary>The distances, in metres, from which clumps use their thinner and then their simplest mesh.</summary>
    public float NearDistance { get; set; } = 16;
    public float MidDistance { get; set; } = 38;

    /// <summary>Shows shadows cast onto it.</summary>
    public bool ReceiveShadows { get; set; } = true;

    /// <summary>Casts shadows: each clump shades the ground and its neighbours, so grass has depth in the sun. Only from near the camera (<see cref="ShadowDistance"/>), where it can be seen.</summary>
    public bool CastShadows { get; set; } = true;

    /// <summary>How far from the camera, in metres, grass casts shadows (the sun's shadow distance still limits it). More costs a lot: every blade is drawn again into the shadow map.</summary>
    public float ShadowDistance { get; set; } = 22;

    /// <summary>The blade's shader and settings (the built-in Grass shader: colours, dryness, sway; its Height and fade distances are filled in from here).</summary>
    public ShaderLayer Material { get; set; } = new()
    {
        Shader = "Grass",
        Properties = new()
        {
            ["BaseColor"] = [0.17f, 0.32f, 0.1f, 1f], ["TipColor"] = [0.55f, 0.74f, 0.24f, 1f], ["DryColor"] = [0.68f, 0.6f, 0.28f, 1f], ["Dryness"] = [0.3f], ["Sway"] = [1.4f],
            ["GroundBlend"] = [0.6f], ["GroundLight"] = [0.7f], ["Variation"] = [0.3f], ["RootDarkness"] = [0.45f], ["Translucency"] = [0.7f],
        },
    };

    // ---------------------------------------------------------------- flowers

    /// <summary>How many flowers grow on each square metre, before their patches thin them: 0 for none. They grow in patches of one colour among the grass, by the same rules (terrain, slope, height, paint layer).</summary>
    public float FlowerDensity { get; set; }

    /// <summary>How tall a flower's stem is, in metres, and how wide its head is (its radius).</summary>
    public float FlowerHeight { get; set; } = 0.5f;
    public float FlowerSize { get; set; } = 0.06f;

    /// <summary>How far from the camera flowers are drawn, in metres: they thin and shrink to nothing towards this.</summary>
    public float FlowerDistance { get; set; } = 45;

    /// <summary>How big the patches flowers grow in are, in metres, and how much they matter (0 flowers spread evenly, 1 only in the middle of patches).</summary>
    public float FlowerPatchScale { get; set; } = 9;
    public float FlowerPatchStrength { get; set; } = 0.85f;

    /// <summary>The petal colours: a patch is mostly one of them (with a few of the others among it).</summary>
    public List<Vector4> FlowerColors { get; set; } =
    [
        new(0.96f, 0.95f, 0.88f, 1), new(0.98f, 0.8f, 0.14f, 1), new(0.92f, 0.38f, 0.58f, 1), new(0.52f, 0.4f, 0.88f, 1),
    ];

    /// <summary>The flower's shader and settings (the built-in Flower shader: stem colour, sway; its height and fade distances are filled in from here).</summary>
    public ShaderLayer FlowerMaterial { get; set; } = new()
    {
        Shader = "Flower",
        Properties = new() { ["StemColor"] = [0.2f, 0.4f, 0.12f, 1f], ["MiddleColor"] = [0.95f, 0.7f, 0.1f, 1f], ["Sway"] = [1.2f], ["Translucency"] = [0.8f] },
    };

    // ---------------------------------------------------------------- what the Inspector reads

    /// <summary>How many clumps are grown right now, in how many chunks.</summary>
    [JsonIgnore, Hide] public int ClumpsLoaded => _field.Loaded;
    [JsonIgnore, Hide] public int ChunksLoaded => _field.ChunkCount;

    /// <summary>How many flowers are grown right now, and how many were drawn last frame.</summary>
    [JsonIgnore, Hide] public int FlowersLoaded => _flowerField.Loaded;
    [JsonIgnore, Hide] public int FlowersDrawn => _flowerField.DrawnLast;

    /// <summary>How many clumps were drawn last frame, and how many triangles they came to.</summary>
    [JsonIgnore, Hide] public int DrawnLast => _field.DrawnLast;
    [JsonIgnore, Hide] public long TrianglesLast => _field.TrianglesLast;

    /// <summary>Grows everything again at once (after editing the terrain under it).</summary>
    public void Rebuild() => _signature = 0;

    static float VegetationReach => Math.Clamp(GraphicsSettings.Current.VegetationDistance, 0.25f, 3f);

    // ---------------------------------------------------------------- growing

    /// <summary>How tall each clump of a chunk grows, as a multiple of <see cref="Height"/> (for tests).</summary>
    internal float[] ClumpHeights(int chunkX, int chunkZ)
    {
        Prepare();
        _noise = new NoiseSource(Seed);
        return [.. MakeChunk(chunkX, chunkZ).Clumps.Select(m => new Vector3(m.M21, m.M22, m.M23).Length())];
    }

    internal const float ChunkSize = 16;

    readonly GrassField _field, _flowerField;
    int _signature, _landSeen;
    InstanceLayer? _layer;
    long _checkedAt;
    NoiseSource _noise = new(1);

    public Grass()
    {
        _field = new GrassField((x, z) => MakeChunk(x, z), () => Height * (1 + HeightVariation) * (1 + LengthVariation) * 1.85f + 0.3f);
        _flowerField = new GrassField((x, z) => MakeChunk(x, z, flowers: true), () => FlowerHeight * 1.4f + 0.3f);
    }

    /// <summary>Settings that change what is grown: when any does, the chunks are thrown away and grown again as the camera needs them.</summary>
    int Sign()
    {
        var h = new HashCode();
        h.Add(AvoidRoads);
        h.Add(River.Sheets(Entity?.Scene).Version); h.Add(FlowingWater.In(Entity?.Scene).Version);          // nothing grows under water, so when that moves
        if (Entity?.Scene is { } world)
            foreach (var layer in world.Active<PaintedInstances>())
                if (layer.Enabled && layer.Items.HasCanopy) { h.Add(layer.Items); h.Add(layer.Items.Revision); }
        if (AvoidRoads && Entity?.Scene is { } scene)
            foreach (var road in scene.Active<Road>())
            {
                if (road.Enabled) h.Add(road.PreparedSignature);
            }
        h.Add(LengthVariation); h.Add(LengthPatchScale); h.Add(Tufts); h.Add(FarWidth); h.Add(GraphicsSettings.Current.VegetationDensity);
        h.Add(Regional); h.Add(Area); h.Add(Density); h.Add(Blades); h.Add(Height); h.Add(HeightVariation); h.Add(Width); h.Add(ClumpRadius); h.Add(OnTerrain); h.Add(Layer);
        h.Add(MinSlope); h.Add(MaxSlope); h.Add(MinHeight); h.Add(MaxHeight); h.Add(PatchScale); h.Add(PatchStrength); h.Add(Seed); h.Add(Clustering);
        h.Add(FlowerDensity); h.Add(FlowerHeight); h.Add(FlowerSize); h.Add(FlowerPatchScale); h.Add(FlowerPatchStrength);
        foreach (var c in FlowerColors) h.Add(c);
        h.Add(Entity?.Transform.WorldMatrix() ?? Matrix4x4.Identity);
        return h.ToHashCode() | 1;
    }

    void Prepare()
    {
        var now = Environment.TickCount64;
        if (_layer is not null && _signature != 0 && now - _checkedAt < 100) return; // settings are looked at again ten times a second
        _checkedAt = now;
        var land = (Regional || OnTerrain) && Entity?.Scene is { } scene ? GroundFollow.Of(scene).Look : 0;
        if (land != _landSeen)
        {
            _landSeen = land;
            _field.Stale();                 // the land under the grass moved or was repainted
            _flowerField.Stale();
        }
        Colonise();
        var signature = Sign();
        if (_layer is null || signature != _signature)
        {
            IndexRoads();
            _signature = signature;
            _noise = new NoiseSource(Seed);
            _field.Reset(GrassMesh.Clumps(Blades, Height, Width, ClumpRadius, Seed, FarWidth), MathF.Max(NearDistance, 1), MathF.Max(MidDistance, NearDistance + 1));
            _flowerField.Reset(GrassMesh.Flowers(FlowerHeight, FlowerSize, Seed), 1, 2);
            _layer = new InstanceLayer(Material, false, ReceiveShadows, _field, Distance);
        }
    }

    /// <inheritdoc/>
    public IReadOnlyList<InstanceLayer> InstanceLayers()
    {
        Prepare();
        // The material with the grass's height and fade distances filled in, as the shader wants them; the distance and shadow switches are read fresh.
        var settings = new ShaderLayer { Shader = Material.Shader, Properties = new(Material.Properties), Textures = new(Material.Textures) };
        settings.Properties["Height"] = [Height];
        var reach = Distance * VegetationReach;
        settings.Properties["FadeStart"] = [reach * (1f - Math.Clamp(FadeFraction, .01f, 1f))];
        settings.Properties["FadeEnd"] = [reach];
        _field.Thresholds(MathF.Max(NearDistance, 1), MathF.Max(MidDistance, NearDistance + 1));
        _field.FarShare = Math.Clamp(FarDensity, 0.05f, 1f);
        var layers = new List<InstanceLayer> { new(settings, CastShadows, ReceiveShadows, _field, reach, ShadowDistance) };
        if (FlowerDensity > 0 && FlowerColors.Count > 0)
        {
            var flowers = new ShaderLayer { Shader = FlowerMaterial.Shader, Properties = new(FlowerMaterial.Properties), Textures = new(FlowerMaterial.Textures) };
            flowers.Properties["Height"] = [FlowerHeight];
            flowers.Properties["FadeStart"] = [FlowerDistance * VegetationReach * 0.72f];
            flowers.Properties["FadeEnd"] = [FlowerDistance * VegetationReach];
            _flowerField.Thresholds(MathF.Max(FlowerDistance * 0.3f, 1), MathF.Max(FlowerDistance * 0.65f, 2));
            layers.Add(new InstanceLayer(flowers, false, ReceiveShadows, _flowerField, FlowerDistance * VegetationReach));
        }
        return layers;
    }

    /// <summary>Grows the chunks round a point now (up to <paramref name="chunks"/> of them, nearest first), instead of a few at a time as frames draw. For tests and loading screens.</summary>
    public int Warm(Vector3 centre, int chunks = int.MaxValue)
    {
        Prepare();
        if (FlowerDensity > 0 && FlowerColors.Count > 0) _flowerField.Warm(centre, FlowerDistance * VegetationReach, chunks);
        return _field.Warm(centre, Distance * VegetationReach, chunks);
    }

    /// <summary>The meshes flowers are drawn with at each level of detail.</summary>
    [JsonIgnore, Hide] public IReadOnlyList<Mesh> FlowerMeshes { get { Prepare(); return _flowerField.Meshes; } }

    /// <summary>The meshes clumps are drawn with at each level of detail (the first is the full clump).</summary>
    [JsonIgnore, Hide] public IReadOnlyList<Mesh> Meshes { get { Prepare(); return _field.Meshes; } }

    // ---------------------------------------------------------------- one chunk

    /// <summary>A colour as one float the shader can take apart: 8 bits each of red, green and blue as the whole number <c>r * 65536 + g * 256 + b</c> (exact in a float). 0 means "no colour", so the channels are never all 0.</summary>
    internal static float PackColour(Vector3 colour)
    {
        static int Channel(float v) => Math.Clamp((int)(v * 255 + 0.5f), 1, 255);
        return colour == Vector3.Zero ? 0 : Channel(colour.X) * 65536 + Channel(colour.Y) * 256 + Channel(colour.Z);
    }

    // Cache a small stratified estimate of the texture colour. A white material
    // multiplier on a photograph should not make the grass turn white at its LOD.
    sealed class Swatch(Texture tex)
    {
        public readonly Vector3 Color = Sample(tex);
        static Vector3 Sample(Texture t)
        {
            if (t.Pixels.Length==0) return Vector3.One;
            Vector3 sum=default;
            for(int y=0;y<16;y++)
                for(int x=0;x<16;x++)
                {
                    int i=4*((2*x+1)*t.Width/32 + ((2*y+1)*t.Height/32)*t.Width);
                    sum+=new Vector3(t.Pixels[i],t.Pixels[i+1],t.Pixels[i+2]);
                }
            return sum/(256*255);
        }
    }
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Texture,Swatch> Swatches=new();
    // Asked for every chunk of every layer: looked up again a few times a second (each look asks the disk whether the pictures have changed).
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Terrain, KeptTint> KeptTints = new();
    sealed record KeptTint(long At, string?[] Of, Vector3[] Tints);
    internal static Vector3[] GroundTints(Terrain terrain)
    {
        if (KeptTints.TryGetValue(terrain, out var kept) && Environment.TickCount64 - kept.At < 250 && kept.Of.Length == terrain.Layers.Count)
        {
            var same = true;
            for (var i = 0; i < kept.Of.Length && same; i++) same = kept.Of[i] == terrain.Layers[i].Texture;
            if (same) return kept.Tints;
        }
        var tints = FindTints(terrain);
        KeptTints.AddOrUpdate(terrain, new(Environment.TickCount64, [.. terrain.Layers.Select(l => l.Texture)], tints));
        return tints;
    }
    static Vector3[] FindTints(Terrain terrain) => terrain.Layers.Select(l=>
        l.Texture is { Length:>0 } path && Textures.Load(path) is { } tex
            ? Swatches.GetValue(tex,static t=>new Swatch(t)).Color : Vector3.One).ToArray();

    /// <summary>The colour of the terrain's paint, from the weights of its layers at a point (zero when there is none). Never exactly zero otherwise, as zero means "no colour given".</summary>
    internal static Vector3 GroundColour(Terrain terrain, ReadOnlySpan<float> weights, Vector3[]? tints=null)
    {
        var (sum, colour) = (0f, Vector3.Zero);
        for (var i = 0; i < weights.Length && i < terrain.Layers.Count; i++)
        {
            var c = terrain.Layers[i].Color;
            colour += new Vector3(c.X, c.Y, c.Z) * (tints?[i] ?? Vector3.One) * weights[i];
            sum += weights[i];
        }
        return sum < 1e-4f ? Vector3.Zero : Vector3.Max(colour / sum, new Vector3(0.004f));
    }

    static float Smooth(float low, float high, float x)
    {
        var t = Math.Clamp((x - low) / (high - low), 0, 1);
        return t * t * (3 - 2 * t);
    }

    /// <summary>The clumps of chunk (<paramref name="cx"/>, <paramref name="cz"/>) as world matrices, in a random order that is also the order they are thinned in (the first ones stay longest).</summary>
    internal (Matrix4x4[] Clumps, float MinY, float MaxY) MakeChunk(int cx, int cz, bool flowers = false)
    {
        var scene = Entity?.Scene;
        var world = Entity?.Transform.WorldMatrix() ?? Matrix4x4.Identity;
        Matrix4x4.Invert(world, out var inverse);
        var owner = Regional ? Entity?.Get<Terrain>() : null;
        var region = TerrainUnderstory.For(owner);
        if (Regional && (region == null || owner is not { Enabled:true })) return ([],0,0);
        Terrain[] terrains = Regional ? owner is { Enabled:true, Landscape:not null } ? [owner] : []
            : OnTerrain && scene != null ? scene.Active<Terrain>().Where(t => t.Enabled).ToArray() : [];
        var placed = terrains.Select(t => new Terrain.Placed(t)).ToArray();
        if (Layer >= 0 && placed.Length > 0 && !HasLayer(placed, Layer, cx, cz)) return ([], 0, 0);
        var tints = terrains.Select(Grass.GroundTints).ToArray();
        var half = owner != null ? new Vector2(owner.Size.X,owner.Size.Z)*.5f : new Vector2(MathF.Abs(Area.X), MathF.Abs(Area.Y)) / 2;
        var flat = world.Translation.Y;
        var cells = Math.Clamp((int)MathF.Ceiling(ChunkSize * MathF.Sqrt(MathF.Max((flowers ? FlowerDensity : Density) * Math.Clamp(GraphicsSettings.Current.VegetationDensity, 0.1f, 2f), 0.01f))), 1, 64);
        var step = ChunkSize / cells;
        var random = new RandomStream(Hashing.Hash(cx, cz, flowers ? 29 : 17, (uint)Seed));
        var stand = StandCanopy.ForChunk(scene, cx, cz);
        Span<float> weights = stackalloc float[Terrain.MaxLayers];
        _roads.TryGetValue((cx, cz), out var roads);
        var rivers = River.Sheets(scene).Rivers;
        var waters = FlowingWater.In(scene).Waters;
        var picked = new List<(float Rank, Matrix4x4 World)>(cells * cells);
        float low = float.MaxValue, high = float.MinValue;

        for (var j = 0; j < cells; j++)
            for (var i = 0; i < cells; i++)
            {
                // Every number is drawn whether or not the place is used, so changing a rule doesn't reshuffle the grass that stays.
                var x = cx * ChunkSize + (i + random.Value()) * step;
                var z = cz * ChunkSize + (j + random.Value()) * step;
                var (rank, yaw, size) = (random.Value(), random.Range(0, MathF.Tau), 1 + (flowers ? 0.3f : HeightVariation) * random.Range(-1f, 1f));
                var wild = flowers ? random.Value() : 0;                                         // (which colour, when a flower is not the patch's)

                var local = Vector3.Transform(new Vector3(x, 0, z), inverse);
                if (MathF.Abs(local.X) > half.X || MathF.Abs(local.Z) > half.Y) continue;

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
                    var count = under.GrowingWeightsAtLocal(terrainLocal.X, terrainLocal.Z, weights);
                    if (Layer >= 0) keep *= Layer < count ? Math.Clamp(weights[Layer] * 1.4f, 0, 1) : 0; // grass thins out where the paint does
                    if (region != null)
                    {
                        var (crown,stone) = region.At(terrainLocal.X,terrainLocal.Z);
                        float meadow = 0;
                        bool paintedMeadow = false;
                        for (int l=0; l<Math.Min(count,under.Layers.Count); l++)
                            if (under.Layers[l].IsMeadow) { paintedMeadow = true; meadow += weights[l]; }
                        keep = MathF.Sqrt(keep) * (1-stone) * (1-.68f*crown);
                        if (paintedMeadow) keep *= Math.Clamp(.08f+meadow*1.9f,0,1);
                        size *= .65f+.55f*keep;
                    }
                    ground = GroundColour(under, weights[..count], tints[underIndex]);
                }
                else if (Regional || Layer >= 0 && OnTerrain && terrains.Length > 0) continue;       // asked for a paint layer and there's no terrain here
                if (slope < MinSlope || slope > MaxSlope || y < MinHeight || y > MaxHeight) continue;

                var flowerColour = Vector3.Zero;
                if (flowers)
                {
                    // Flowers grow in patches: where a slow noise is high, each patch mostly one colour of the palette.
                    var scale = MathF.Max(FlowerPatchScale, 0.5f);
                    var patch = 0.5f + 0.5f * _noise.Perlin(x / scale + 41.7f, z / scale - 17.3f);
                    keep *= 1 - FlowerPatchStrength * (1 - Smooth(0.4f, 0.62f, patch));
                    var tone = 0.5f + 0.5f * _noise.Perlin(x / (scale * 1.8f) - 63.1f, z / (scale * 1.8f) + 8.9f);
                    var index = wild < 0.12f ? (int)(wild / 0.12f * FlowerColors.Count) : (int)(Math.Clamp(tone, 0, 0.999f) * FlowerColors.Count);
                    var c = FlowerColors[Math.Clamp(index, 0, FlowerColors.Count - 1)];
                    flowerColour = new Vector3(c.X, c.Y, c.Z);
                }
                else if (PatchStrength > 0)
                {
                    var patch = 0.5f + 0.5f * _noise.Perlin(x / MathF.Max(PatchScale, 0.5f), z / MathF.Max(PatchScale, 0.5f));
                    keep *= 1 - PatchStrength * (1 - Smooth(0.28f, 0.62f, patch));                    // 1 where the patch is lush, towards 1 - strength where it is bare
                }
                keep *= CoverAt(x, z);
                if (stand != null) keep *= 1 - (flowers ? .94f : .78f) * stand.At(x, z);
                if (roads is not null && rank < keep)
                    foreach (var p in roads)
                        if ((x - p.X) * (x - p.X) + (z - p.Z) * (z - p.Z) <= p.Y) { keep = 0; break; }
                if (rank >= keep || River.UnderWater(rivers, new Vector3(x, y, z)) || FlowingWater.Covers(waters, new Vector3(x, y, z))) continue;                                                       // thinned: the same clumps go first, so it is stable

                // How long it grows here: patches of long and short, finer differences within them, and now and then a tuft standing above the rest.
                var tall = 1f;
                if (!flowers)
                {
                    var length = MathF.Max(LengthPatchScale, 0.5f);
                    var wave = 0.7f * _noise.Perlin(x / length - 11.3f, z / length + 5.1f) + 0.3f * _noise.Perlin(x / (length * 0.37f) + 23.9f, z / (length * 0.37f) - 7.7f);
                    tall = MathF.Max(1 + LengthVariation * Math.Clamp(wave * 1.8f, -0.75f, 1f), 0.2f);
                    var lot = rank * 61.803f % 1f;                                  // (from the clump's own number, so nothing else reshuffles)
                    if (lot < Tufts) tall *= 1.45f + lot / MathF.Max(Tufts, 1e-4f) * 0.4f;
                }
                var thing = Matrix4x4.CreateScale(size, size * tall, size) * Matrix4x4.CreateRotationY(yaw) * Matrix4x4.CreateTranslation(x, y, z);
                // The ground under the clump rides in the matrix's unused column (the shader reads it as InstanceData): its colour packed in one number, and which way it faces.
                (thing.M14, thing.M24, thing.M34) = (PackColour(flowers ? flowerColour : ground), up.X, up.Z);
                picked.Add((rank / MathF.Max(keep, 1e-4f), thing));
                low = MathF.Min(low, y);
                high = MathF.Max(high, y);
            }
        // Sorted so that the first clumps are the ones that stay when grass thins with distance.
        picked.Sort((a, b) => a.Rank.CompareTo(b.Rank));
        return ([.. picked.Select(p => p.World)], low == float.MaxValue ? flat : low, high == float.MinValue ? flat : high);
    }
}

/// <summary>
/// The clumps in view (of grass, flowers or ground cover), made chunk by chunk as the camera needs them by <c>maker</c> (which returns a chunk's matrices and the lowest and highest ground in it; <c>reach</c> is how far above the ground they stand). It is an <see cref="InstanceField"/> so the scene renderer draws it like any other: each frame it
/// gathers the chunks near and in view into one buffer per level of detail (a few draws however many chunks), thinning the far ones.
/// </summary>
internal sealed class GrassField(Func<int, int, (Matrix4x4[] Clumps, float MinY, float MaxY)> maker, Func<float> reach) : InstanceField
{
    sealed record Chunk(Matrix4x4[] Clumps, Vector3 Min, Vector3 Max);

    readonly Dictionary<(int X, int Z), Chunk> _chunks = [];
    readonly HashSet<(int X, int Z)> _stale = [];       // grown before the land changed: drawn until grown again
    Mesh[] _meshes = [];
    float _near = 16, _mid = 40;
    readonly Matrix4x4[][] _buffers = [[], [], []];
    readonly int[] _counts = new int[3];
    InstanceDraw[] _draws = [];

    /// <summary>Most chunks kept at once.</summary>
    const int MaxChunks = 900;

    /// <summary>The time a field drawn on its own may spend growing chunks, in milliseconds: the rest wait for the next frame, so walking into new ground never stalls.</summary>
    const double BudgetMilliseconds = 5;

    /// <summary>The time a frame may spend growing the chunks of every field together (see <see cref="GrowAhead"/>), in milliseconds.</summary>
    internal const double SharedMilliseconds = 3;

    // GrowAhead has already grown what this draw had time for.
    bool _grownAhead;

    public int Loaded => _chunks.Values.Sum(c => c.Clumps.Length);
    public int ChunkCount => _chunks.Count;
    public IReadOnlyList<Mesh> Meshes => _meshes;

    public override int Count => Loaded;
    public override bool GrowsAhead => true;
    public override bool IsEmpty => false; // it grows its clumps as the camera looks

    public void Reset(Mesh[] meshes, float near, float mid)
    {
        _meshes = meshes;
        (_near, _mid) = (near, mid);
        _chunks.Clear();
        _stale.Clear();
        _grownAhead = false;
        _filled = null;
    }

    /// <summary>The ground changed: every chunk is grown again as there is time, nearest first, and until then draws as it was (so grass doesn't blink away while sculpting).</summary>
    public void Stale() => _stale.UnionWith(_chunks.Keys);

    public int StaleCount => _stale.Count;

    /// <summary>The share of a chunk's clumps drawn at the far edge.</summary>
    public float FarShare { get; set; } = 0.35f;

    public void Thresholds(float near, float mid) => (_near, _mid) = (near, mid);

    /// <summary>Chunks that are within a distance of a point, nearest first.</summary>
    IEnumerable<(int X, int Z, float Distance)> Around(Vector3 centre, float distance)
    {
        var size = Grass.ChunkSize;
        var (x0, x1) = ((int)MathF.Floor((centre.X - distance) / size), (int)MathF.Floor((centre.X + distance) / size));
        var (z0, z1) = ((int)MathF.Floor((centre.Z - distance) / size), (int)MathF.Floor((centre.Z + distance) / size));
        for (var z = z0; z <= z1; z++)
            for (var x = x0; x <= x1; x++)
            {
                var nearestX = Math.Clamp(centre.X, x * size, (x + 1) * size);
                var nearestZ = Math.Clamp(centre.Z, z * size, (z + 1) * size);
                var d = MathF.Sqrt((nearestX - centre.X) * (nearestX - centre.X) + (nearestZ - centre.Z) * (nearestZ - centre.Z));
                if (d <= distance) yield return (x, z, d);
            }
    }

    // Only reads the scene, so chunks can be made on several threads at once.
    Chunk Make(int x, int z)
    {
        var (clumps, low, high) = maker(x, z);
        return new Chunk(clumps, new Vector3(x * Grass.ChunkSize, low - 0.2f, z * Grass.ChunkSize), new Vector3((x + 1) * Grass.ChunkSize, high + reach(), (z + 1) * Grass.ChunkSize));
    }

    Chunk Keep(int x, int z, Chunk chunk)
    {
        _chunks[(x, z)] = chunk;
        _stale.Remove((x, z));
        return chunk;
    }

    Chunk Grow(int x, int z) => Keep(x, z, Make(x, z));

    /// <summary>
    /// The work of <see cref="InstanceField.GrowAhead"/>. The caller waits, so nothing in the scene changes meanwhile.
    /// </summary>
    internal static int GrowAhead(IReadOnlyList<(GrassField Field, float Distance)> fields, in Frustum frustum, Vector3 camera, Vector3 frustumOrigin = default, double milliseconds = SharedMilliseconds)
    {
        var watch = Stopwatch.StartNew();
        List<(GrassField Field, int X, int Z, float Order)>? wanted = null;
        foreach (var (field, distance) in fields)
        {
            if (field._meshes.Length == 0 || distance <= 0) continue;
            field._grownAhead = true;
            foreach (var (x, z, away) in field.Around(camera, distance))
            {
                if (field._chunks.ContainsKey((x, z)) && (field._stale.Count == 0 || !field._stale.Contains((x, z)))) continue;
                // How high its ground is isn't known until it is grown: a tall box says whether it is to the side or behind.
                var low = new Vector3(x * Grass.ChunkSize, camera.Y - 1000, z * Grass.ChunkSize) - frustumOrigin;
                var seen = frustum.Intersects(low, low + new Vector3(Grass.ChunkSize, 2000, Grass.ChunkSize));
                (wanted ??= []).Add((field, x, z, seen ? away : away + 1e6f));
            }
        }
        if (wanted is null) return 0;
        using var timed = Profiler.Scope("Vegetation: grow");
        wanted.Sort((a, b) => a.Order.CompareTo(b.Order));
        var made = new Chunk?[wanted.Count];
        var next = -1;
        void Work()
        {
            while (true)
            {
                var i = Interlocked.Increment(ref next);
                if (i >= made.Length || i > 0 && watch.Elapsed.TotalMilliseconds > milliseconds) return;
                made[i] = wanted[i].Field.Make(wanted[i].X, wanted[i].Z);
            }
        }
        // (Two cores are left for the ground being built and the rest of the computer.)
        var workers = Math.Min(Math.Clamp(Environment.ProcessorCount - 2, 1, 16), made.Length);
        if (workers < 2) Work();
        else Parallel.For(0, workers, new ParallelOptions { MaxDegreeOfParallelism = workers }, _ => Work());
        var grown = 0;
        for (var i = 0; i < made.Length; i++)
            if (made[i] is { } chunk) { wanted[i].Field.Keep(wanted[i].X, wanted[i].Z, chunk); grown++; }
        return grown;
    }

    public int Warm(Vector3 centre, float distance, int budget)
    {
        var grown = 0;
        foreach (var (x, z, _) in Around(centre, distance).OrderBy(c => c.Distance))
        {
            if (grown >= budget) break;
            if (_chunks.ContainsKey((x, z)) && !_stale.Contains((x, z))) continue;
            Grow(x, z);
            grown++;
        }
        return grown;
    }

    // What the buffers already hold (see InstanceField.GatherVisible).
    (Frustum, Vector3, float, Vector3, OcclusionBuffer?)? _filled;

    // (Only once it has been grown for this frame: growing reads the scene and is shared out by GrowAhead.)
    public override void GatherVisible(in Frustum frustum, Vector3 camera, float drawDistance, Vector3 frustumOrigin = default)
    {
        if (!_grownAhead || _meshes.Length == 0 || drawDistance <= 0) return;
        Fill(frustum, camera, drawDistance, frustumOrigin);
        _filled = (frustum, camera, drawDistance, frustumOrigin, Occlusion);
    }

    void Fill(in Frustum frustum, Vector3 camera, float drawDistance, Vector3 frustumOrigin)
    {
        var watch = Stopwatch.StartNew();
        var budget = _grownAhead ? -1 : BudgetMilliseconds;
        _grownAhead = false;
        Array.Clear(_counts);
        _around.Clear();
        _around.AddRange(Around(camera, drawDistance));
        _around.Sort(static (a, b) => a.Distance.CompareTo(b.Distance));
        foreach (var (x, z, distance) in _around)
        {
            if (!_chunks.TryGetValue((x, z), out var chunk))
            {
                if (watch.Elapsed.TotalMilliseconds > budget) continue;   // the rest are grown on the frames to come
                chunk = Grow(x, z);
            }
            else if (_stale.Count > 0 && _stale.Contains((x, z)) && watch.Elapsed.TotalMilliseconds <= budget) chunk = Grow(x, z);
            if (chunk.Clumps.Length == 0 || !frustum.Intersects(chunk.Min - frustumOrigin, chunk.Max - frustumOrigin)) continue;
            if (Occlusion?.Hides(chunk.Min - frustumOrigin, chunk.Max - frustumOrigin) == true) continue;

            var lod = distance < _near ? 0 : distance < _mid ? 1 : 2;
            // Further out, fewer of the clumps (the first in their order, so the same ones stay), down to a third at the edge.
            var share = lod < 2 ? 1f : 1 - (1 - FarShare) * Math.Clamp((distance - _mid) / MathF.Max(drawDistance - _mid, 1), 0, 1);
            var count = (int)MathF.Ceiling(chunk.Clumps.Length * share);
            if (_counts[lod] + count > _buffers[lod].Length) Array.Resize(ref _buffers[lod], Math.Max(_buffers[lod].Length * 2, _counts[lod] + count));
            Array.Copy(chunk.Clumps, 0, _buffers[lod], _counts[lod], count);
            _counts[lod] += count;
        }
        Evict(camera, drawDistance);
    }

    readonly List<(int X, int Z, float Distance)> _around = [];

    public override ReadOnlySpan<InstanceDraw> Visible(in Frustum frustum, Vector3 camera, float drawDistance, Vector3 frustumOrigin = default)
    {
        if (_meshes.Length == 0 || drawDistance <= 0) return default;
        if (_filled != (frustum, camera, drawDistance, frustumOrigin, Occlusion)) Fill(frustum, camera, drawDistance, frustumOrigin);
        _filled = null;

        var draws = new List<InstanceDraw>(3);
        DrawnLast = 0;
        TrianglesLast = 0;
        DrawnByLevel = new int[3];
        for (var lod = 0; lod < 3; lod++)
        {
            if (_counts[lod] == 0) continue;
            draws.Add(new InstanceDraw(_meshes[lod], _buffers[lod], _counts[lod], lod));
            DrawnLast += _counts[lod];
            TrianglesLast += (long)_counts[lod] * _meshes[lod].TriangleCount;
            DrawnByLevel[lod] = _counts[lod];
        }
        _draws = [.. draws];
        return _draws;
    }

    /// <summary>Forgets chunks that are far behind, so walking a long way doesn't keep growing the pile.</summary>
    void Evict(Vector3 camera, float distance)
    {
        if (_chunks.Count <= MaxChunks / 2) return;
        var keep = distance + 2 * Grass.ChunkSize;
        foreach (var key in _chunks.Keys.ToList())
        {
            var (cx, cz) = (key.X * Grass.ChunkSize + Grass.ChunkSize / 2, key.Z * Grass.ChunkSize + Grass.ChunkSize / 2);
            if (Math.Abs(cx - camera.X) > keep || Math.Abs(cz - camera.Z) > keep) _chunks.Remove(key);
        }
    }

    // Grass casts no shadows (there is too much of it to draw into a shadow map).
    public override ReadOnlySpan<InstanceDraw> Near(Vector3 centre, float radius, Vector3 origin, Vector3? lodPoint = null) => default;
    public override InstanceDraw[] NearCopy(Vector3 centre, float radius, Vector3 origin, Vector3? lodPoint = null) => [];
}
