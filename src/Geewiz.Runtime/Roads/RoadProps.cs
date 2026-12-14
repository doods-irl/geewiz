using System.Numerics;
using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>What a layer of road props is: one of the built-in shapes, or any mesh you give it.</summary>
public enum RoadPropKind { LampPost, GuardRail, Sign, Bollard, Custom }

/// <summary>Which side of the road a layer stands on, as seen going along it from the first point to the last.</summary>
public enum RoadSide { Right, Left, Both, Middle }

/// <summary>How a prop turns: with the road (what lamps, rails and signs need), or any which way (trees, bushes, rubbish).</summary>
public enum PropFacing { WithRoad, Random }

/// <summary>
/// One kind of prop in a <see cref="RoadProps"/>: what it is, how often and how far from the road it stands, and where it is left out. It is also the settings of its own material (a Lit shader by
/// default: set its colour).
/// </summary>
public sealed class RoadPropLayer : IShaderSettings
{
    public string Name { get; set; } = "Lamp Posts";

    /// <summary>One of the built-in shapes, or Custom for a <see cref="Shape"/> or a <see cref="Model"/> of your own.</summary>
    public RoadPropKind Kind { get; set; } = RoadPropKind.LampPost;

    /// <summary>The height of a lamp post, sign or bollard, in metres.</summary>
    public float Height { get; set; } = 7;

    /// <summary>A lamp's arm, or a guard rail's length of beam (a rail looks right when its <see cref="Spacing"/> is the same), in metres.</summary>
    public float Length { get; set; } = 2.2f;

    /// <summary>A round sign instead of a square one.</summary>
    public bool Round { get; set; }

    public PrimitiveShape Shape { get; set; } = PrimitiveShape.Cylinder;

    /// <summary>A model file in the project (FBX, OBJ, glTF, GLB), drawn instead of <see cref="Shape"/> when the kind is Custom. Model it standing on the ground, with the road running along -Z and reaching towards the road along -X.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Model { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ModelPart { get; set; }

    /// <summary>Which side of the road.</summary>
    public RoadSide Side { get; set; } = RoadSide.Both;

    /// <summary>How far beyond the outer edge of the shoulder, in metres, the props stand (ignored in the Middle).</summary>
    public float Offset { get; set; } = 0.8f;

    /// <summary>The distance, in metres, between one prop and the next on a side.</summary>
    public float Spacing { get; set; } = 24;

    /// <summary>With both sides: the left side's props stand half way between the right side's, so they alternate.</summary>
    public bool Stagger { get; set; } = true;

    /// <summary>How far from the start and from the end of the road, in metres, the first and last props are kept. Props are kept clear of junctions as well.</summary>
    public float StartMargin { get; set; }
    public float EndMargin { get; set; }

    /// <summary>How far, in metres, each prop may be moved along the road at random, and how many degrees it may be turned.</summary>
    public float Jitter { get; set; }
    public float YawJitter { get; set; }

    /// <summary>The smallest and largest size a prop gets.</summary>
    public float MinScale { get; set; } = 1;
    public float MaxScale { get; set; } = 1;

    /// <summary>The share of places that get a prop (0.6: three in five), picked from the <see cref="Seed"/>.</summary>
    public float Chance { get; set; } = 1;

    /// <summary>The same seed and settings always give the same props.</summary>
    public int Seed { get; set; } = 1;

    public PropFacing Facing { get; set; } = PropFacing.WithRoad;

    /// <summary>Tip each prop to the slope under it.</summary>
    public bool AlignToGround { get; set; }

    /// <summary>How far each prop sinks into the ground, in metres at size 1.</summary>
    public float Sink { get; set; }

    /// <summary>The steepest ground, in degrees, a prop may stand on.</summary>
    public float MaxSlope { get; set; } = 90;

    /// <summary>Leave out props that would stand on another road, or on a junction.</summary>
    public bool AvoidRoads { get; set; } = true;

    // ---- light

    /// <summary>Each prop gives light: a lamp post lights the road from its lamp head (a spot light pointing straight down). Only the few nearest the camera give light at once (a shader sees eight), faded so none pops in or out.</summary>
    public bool GivesLight { get; set; }

    /// <summary>The light's colour and how bright it is (a light component's intensity), how far it reaches in metres, and the width of its cone in degrees (0: all round, a point light).</summary>
    public Vector4 LightColor { get; set; } = new(1f, 0.8f, 0.5f, 1f);
    public float LightIntensity { get; set; } = 4;
    public float LightRange { get; set; } = 16;
    public float LightAngle { get; set; } = 110;

    /// <summary>Only give light when it is dark: the lamps come on at dusk and go off at dawn, by how bright the scene's sun and ambient light are.</summary>
    public bool LightAtNight { get; set; } = true;

    /// <summary>How far from the camera, in metres, lamps give light: they fade out towards it.</summary>
    public float LightDistance { get; set; } = 80;

    /// <summary>Where the light is, in the prop's own space (a lamp post's is under its lamp head, towards the road).</summary>
    public Vector3 LightPoint() => Kind == RoadPropKind.LampPost ? new Vector3(-MathF.Max(Length, 0.3f), MathF.Max(Height, 1) - 0.4f, 0) : new Vector3(0, MathF.Max(Height, 0.5f), 0);

    public bool CastShadows { get; set; } = true;
    public bool ReceiveShadows { get; set; } = true;

    /// <summary>Props further than this from the camera aren't drawn (0: no limit). Applied by whole cells.</summary>
    public float DrawDistance { get; set; } = 250;

    /// <inheritdoc/>
    [Hide] public string Shader { get; set; } = Shaders.Default;

    /// <inheritdoc/>
    [Hide] public Dictionary<string, float[]> Properties { get; set; } = new() { ["Color"] = [0.45f, 0.47f, 0.5f, 1f], ["Smoothness"] = [0.5f] };

    /// <inheritdoc/>
    [JsonIgnore, Hide]
    public Dictionary<string, string> Textures { get; set; } = [];

    [JsonInclude, JsonPropertyName("textures"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    Dictionary<string, string>? SavedTextures
    {
        get => Textures.Count == 0 ? null : Textures;
        set => Textures = value ?? [];
    }

    /// <summary>The mesh each prop is drawn with.</summary>
    public Mesh Mesh() => Kind switch
    {
        RoadPropKind.LampPost => RoadPropMeshes.LampPost(Height, Length),
        RoadPropKind.GuardRail => RoadPropMeshes.GuardRail(Length),
        RoadPropKind.Sign => RoadPropMeshes.Sign(Height, Round),
        RoadPropKind.Bollard => RoadPropMeshes.Bollard(Height),
        _ => !string.IsNullOrEmpty(Model) && Models.Load(Model) is { } model
            ? string.IsNullOrEmpty(ModelPart) ? model.Combined : model.Part(ModelPart)?.Mesh ?? model.Combined
            : Primitives.Get(Shape),
    };

    /// <summary>A layer set up for a kind of prop: its shape, size, how far out and how often, and a colour.</summary>
    public static RoadPropLayer Preset(RoadPropKind kind) => kind switch
    {
        RoadPropKind.LampPost => new RoadPropLayer { Name = "Lamp Posts", Kind = kind, Height = 7, Length = 2.2f, Side = RoadSide.Both, Stagger = true, Offset = 1.3f, Spacing = 26, StartMargin = 6, EndMargin = 6, GivesLight = true, Shader = "Lamp", Properties = Colour(0.28f, 0.3f, 0.33f, 0.55f) },
        RoadPropKind.GuardRail => new RoadPropLayer { Name = "Guard Rails", Kind = kind, Height = 0.95f, Length = 4, Side = RoadSide.Both, Stagger = false, Offset = 0.4f, Spacing = 4, StartMargin = 8, EndMargin = 8, CastShadows = false, DrawDistance = 150, Properties = Colour(0.72f, 0.74f, 0.76f, 0.45f) },
        RoadPropKind.Sign => new RoadPropLayer { Name = "Signs", Kind = kind, Height = 2.4f, Length = 0, Side = RoadSide.Right, Offset = 1.2f, Spacing = 90, StartMargin = 20, EndMargin = 20, Chance = 0.8f, YawJitter = 4, Properties = Colour(0.85f, 0.86f, 0.88f, 0.4f) },
        RoadPropKind.Bollard => new RoadPropLayer { Name = "Bollards", Kind = kind, Height = 0.9f, Length = 0, Side = RoadSide.Both, Stagger = false, Offset = 0.5f, Spacing = 6, StartMargin = 4, EndMargin = 4, DrawDistance = 120, Properties = Colour(0.94f, 0.94f, 0.9f, 0.4f) },
        _ => new RoadPropLayer { Name = "Props", Kind = RoadPropKind.Custom, Shape = PrimitiveShape.Sphere, Side = RoadSide.Both, Stagger = false, Offset = 3, Spacing = 15, Jitter = 4, YawJitter = 180, Facing = PropFacing.Random, MinScale = 0.7f, MaxScale = 1.3f, Chance = 0.7f, Properties = Colour(0.5f, 0.5f, 0.46f, 0.15f) },
    };

    static Dictionary<string, float[]> Colour(float r, float g, float b, float smoothness) => new() { ["Color"] = [r, g, b, 1f], ["Smoothness"] = [smoothness] };

    /// <summary>A number that changes when any setting does.</summary>
    internal int Signature()
    {
        var h = new HashCode();
        h.Add(Kind); h.Add(Height); h.Add(Length); h.Add(Round); h.Add(Shape); h.Add(Model); h.Add(ModelPart); h.Add(Side); h.Add(Offset); h.Add(Spacing); h.Add(Stagger);
        h.Add(StartMargin); h.Add(EndMargin); h.Add(Jitter); h.Add(YawJitter); h.Add(MinScale); h.Add(MaxScale); h.Add(Chance); h.Add(Seed); h.Add(Facing);
        h.Add(AlignToGround); h.Add(Sink); h.Add(MaxSlope); h.Add(AvoidRoads); h.Add(GivesLight); h.Add(Height); h.Add(Length); h.Add(Kind);
        return h.ToHashCode();
    }
}

/// <summary>
/// Props along the <see cref="Road"/> on the same object: lamp posts, guard rails, signs, bollards, or any mesh of your own, in layers. Each layer stands its props at a spacing along one or both
/// sides (or down the middle), a distance beyond the shoulder, turned to run with the road, with a little random variety if you want it, and leaves out any that would stand on another road, on a
/// junction, too near the road's ends or on ground that is too steep. They are drawn instanced (one draw call a layer, by cells in view) and cast shadows. Places are worked out from the road,
/// the terrain and the settings only, so they follow when the road, a junction or the terrain changes.
/// </summary>
public sealed class RoadProps : Component, IInstanceLayers, IVirtualLights
{
    /// <summary>The kinds of prop along the road. Add a preset layer from the Inspector, or edit the list.</summary>
    public List<RoadPropLayer> Layers { get; set; } = [RoadPropLayer.Preset(RoadPropKind.LampPost)];

    sealed class Built
    {
        public readonly InstanceField Field = new();
        public Matrix4x4[] Matrices = [];
        public Vector3[] LightAt = [];
        public Vector3[] LightDown = [];
    }

    readonly List<Built> _built = [];
    [JsonIgnore, Hide] int _signature;
    [JsonIgnore, Hide] long _checkedAt;

    /// <summary>Makes the props again at once.</summary>
    public void Rebuild() => _signature = 0;

    /// <summary>How many props there are in a layer (all layers: the total).</summary>
    public int Count(int layer) { Prepare(); return layer >= 0 && layer < _built.Count ? _built[layer].Matrices.Length : 0; }

    [JsonIgnore, Hide] public int Total { get { Prepare(); return _built.Sum(b => b.Matrices.Length); } }

    /// <summary>The place of each prop in a layer: a world matrix with the prop's size, turn and tilt (the mesh stands on y = 0).</summary>
    public IReadOnlyList<Matrix4x4> Placements(int layer) { Prepare(); return layer >= 0 && layer < _built.Count ? _built[layer].Matrices : []; }

    [JsonIgnore, Hide] public int DrawnLast => _built.Sum(b => b.Field.DrawnLast);
    [JsonIgnore, Hide] public long TrianglesLast => _built.Sum(b => b.Field.TrianglesLast);

    // ---------------------------------------------------------------- placing them

    IEnumerable<Terrain> Terrains() =>
        Entity?.Scene?.Active<Terrain>().Where(t => t.Enabled) ?? [];

    int Sign(Road road)
    {
        var h = new HashCode();
        h.Add(road.Revision);
        foreach (var layer in Layers) h.Add(layer.Signature());
        h.Add(Layers.Count);
        if (Layers.Any(l => l.AvoidRoads))
            foreach (var other in Entity?.Scene?.Active<Road>().Where(r => r != road && r.Enabled) ?? [])
            { h.Add(other.Entity!.Id); h.Add(other.Revision); }
        foreach (var terrain in Terrains()) { h.Add(terrain.Version); h.Add(terrain.Entity!.Transform.WorldMatrix()); }
        return h.ToHashCode() | 1;
    }

    /// <summary>Works the props out if the road, the settings or the ground changed since last time (looked at ten times a second).</summary>
    void Prepare()
    {
        var now = Environment.TickCount64;
        if (_signature != 0 && now - _checkedAt < 100) return;
        _checkedAt = now;
        if (Entity?.Get<Road>() is not { Enabled: true } road || road.RowCount < 2)
        {
            foreach (var b in _built) { b.Field.Clear(); b.Matrices = []; b.LightAt = []; b.LightDown = []; }
            _signature = 0;
            return;
        }
        var signature = Sign(road);
        if (signature == _signature) return;
        _signature = signature;
        while (_built.Count < Layers.Count) _built.Add(new Built());
        while (_built.Count > Layers.Count) _built.RemoveAt(_built.Count - 1);
        var terrains = Terrains().ToArray();
        var others = Layers.Any(l => l.AvoidRoads)
            ? Entity.Scene!.Active<Road>().Where(r => r != road && r.Enabled).ToArray()
            : [];
        for (var i = 0; i < Layers.Count; i++)
        {
            var matrices = Place(Layers[i], road, terrains, others);
            _built[i].Matrices = matrices;
            if (Layers[i].GivesLight)
            {
                var point = Layers[i].LightPoint();
                _built[i].LightAt = [.. matrices.Select(m => Vector3.Transform(point, m))];
                _built[i].LightDown = [.. matrices.Select(m => Vector3.Normalize(Vector3.TransformNormal(-Vector3.UnitY, m)))];
            }
            else (_built[i].LightAt, _built[i].LightDown) = ([], []);
            _built[i].Field.SetMesh(Layers[i].Mesh(), []);
            _built[i].Field.Build(matrices, Layers[i].Mesh());
        }
    }

    Matrix4x4[] Place(RoadPropLayer layer, Road road, Terrain[] terrains, Road[] others)
    {
        var half = MathF.Max(road.Width, 0.01f) / 2 + MathF.Max(road.Shoulder, 0) + layer.Offset;
        var (trimStart, trimEnd) = road.Trims;
        var from = MathF.Max(layer.StartMargin, trimStart > 0.01f ? trimStart + 1.5f : 0);
        var to = road.Length - MathF.Max(layer.EndMargin, trimEnd > 0.01f ? trimEnd + 1.5f : 0);
        var result = new List<Matrix4x4>();
        if (to - from < 0.1f || layer.Spacing <= 0) return [];
        var spacing = MathF.Max(layer.Spacing, (to - from) / 20_000f);
        var sides = layer.Side switch { RoadSide.Right => new[] { 1 }, RoadSide.Left => new[] { -1 }, RoadSide.Middle => new[] { 0 }, _ => new[] { 1, -1 } };
        var junctions = Entity!.Scene!.Active<RoadJunction>().Where(j => j.Enabled && j.IsBuilt).ToArray();
        var random = new RandomStream((ulong)(uint)layer.Seed * 2654435761UL + 1);
        var (low, high) = (MathF.Min(layer.MinScale, layer.MaxScale), MathF.Max(layer.MinScale, layer.MaxScale));
        foreach (var side in sides)
        {
            var phase = layer.Stagger && layer.Side == RoadSide.Both && side < 0 ? 0.5f : 0;
            for (var i = 0; ; i++)
            {
                var d = from + (i + 0.5f + phase) * spacing;
                if (d > to) break;
                // Every number is drawn for every place, so changing one setting doesn't reshuffle the rest.
                var (keep, along, turn, size, spin) = (random.Value(), random.Range(-1f, 1f), random.Range(-1f, 1f), random.Range(low, high), random.Range(0, MathF.Tau));
                if (keep > layer.Chance) continue;
                var (point, direction) = road.PointAt(Math.Clamp(d + along * layer.Jitter, from, to));
                var right = Vector3.Normalize(Vector3.Cross(direction, Vector3.UnitY));
                var position = point + right * (side == 0 ? 0 : side * half);
                var normal = Vector3.UnitY;
                // On a bridge the parapets are the rail; only lamps carry on across it, standing on them.
                var bridged = road.OnBridge(Math.Clamp(d, from, to));
                if (bridged)
                {
                    if (layer.Kind != RoadPropKind.LampPost) continue;
                    position = point + right * (side * (road.Width / 2 + road.Shoulder + 0.3f)) + Vector3.UnitY * road.Lift;
                }
                else foreach (var terrain in terrains)
                {
                    if (!terrain.TryGround(position, out var height, out var groundNormal)) continue;
                    position.Y = height;
                    normal = groundNormal;
                    break;
                }
                if (normal.Y < 0.9999f && float.RadiansToDegrees(MathF.Acos(Math.Clamp(normal.Y, -1, 1))) > layer.MaxSlope) continue;
                if (!bridged && layer.AvoidRoads && (others.Any(r => r.Contains(position, includeShoulder: true)) || junctions.Any(j => j.Contains(position)))) continue;

                var yaw = layer.Facing == PropFacing.Random ? spin : MathF.Atan2(-direction.X, -direction.Z) + (side < 0 ? MathF.PI : 0);
                yaw += turn * layer.YawJitter * MathF.PI / 180;
                var tilt = Matrix4x4.Identity;
                if (layer.AlignToGround && normal.Y < 0.9999f)
                {
                    var axis = Vector3.Cross(Vector3.UnitY, normal);
                    if (axis.LengthSquared() > 1e-10f) tilt = Matrix4x4.CreateFromAxisAngle(Vector3.Normalize(axis), MathF.Acos(Math.Clamp(normal.Y, -1, 1)));
                }
                position.Y -= layer.Sink * size;
                result.Add(Matrix4x4.CreateScale(size) * Matrix4x4.CreateRotationY(yaw) * tilt * Matrix4x4.CreateTranslation(position));
            }
        }
        return [.. result];
    }

    // ---------------------------------------------------------------- light

    /// <inheritdoc/>
    void IVirtualLights.Collect(Vector3 camera, float maxDistance, List<(VirtualLight Light, float Distance)> into)
    {
        Prepare();
        for (var i = 0; i < Layers.Count && i < _built.Count; i++)
        {
            var layer = Layers[i];
            if (!layer.GivesLight || layer.LightIntensity <= 0) continue;
            var reach = MathF.Min(layer.LightDistance, maxDistance);
            var reachSquared = reach * reach;
            var (at, down) = (_built[i].LightAt, _built[i].LightDown);
            var color = new Vector3(layer.LightColor.X, layer.LightColor.Y, layer.LightColor.Z) * layer.LightIntensity;
            var half = float.DegreesToRadians(Math.Clamp(layer.LightAngle, 0, 179f) / 2);
            for (var j = 0; j < at.Length; j++)
            {
                var d2 = Vector3.DistanceSquared(camera, at[j]);
                if (d2 > reachSquared) continue;
                var light = layer.LightAngle > 0
                    ? new VirtualLight(at[j], color, MathF.Max(layer.LightRange, 0.5f), down[j], MathF.Cos(half), MathF.Cos(half * 0.5f), layer.LightAtNight, layer.LightDistance)
                    : new VirtualLight(at[j], color, MathF.Max(layer.LightRange, 0.5f), Vector3.Zero, -1, -1, layer.LightAtNight, layer.LightDistance);
                into.Add((light, MathF.Sqrt(d2)));
            }
        }
    }

    // ---------------------------------------------------------------- drawing

    /// <inheritdoc/>
    public IReadOnlyList<InstanceLayer> InstanceLayers()
    {
        Prepare();
        var layers = new List<InstanceLayer>();
        for (var i = 0; i < Layers.Count && i < _built.Count; i++)
            layers.Add(new InstanceLayer(Layers[i], Layers[i].CastShadows, Layers[i].ReceiveShadows, _built[i].Field, Layers[i].DrawDistance));
        return layers;
    }
}
