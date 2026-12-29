using System.Numerics;
using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>A coarser mesh a <see cref="MeshInstances"/> switches to when copies are far away.</summary>
public sealed class InstanceLod
{
    /// <summary>Copies at least this far from the camera, in metres, use this level (until the next one starts).</summary>
    public float Distance { get; set; } = 40;

    /// <summary>The share of the triangles to keep (0.25: a quarter): the mesh is simplified to that (see <see cref="MeshSimplifier"/>). Not used when a <see cref="Model"/> is set.</summary>
    public float Detail { get; set; } = 0.25f;

    /// <summary>A lower-detail model file to draw instead of simplifying the mesh (an authored one).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Model { get; set; }

    /// <summary>One part of <see cref="Model"/> by name. Empty: the whole model.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ModelPart { get; set; }
}

/// <summary>One mesh's worth of copies to draw: the world matrices (the first <see cref="Count"/> of <see cref="Worlds"/>) and the level of detail they use.</summary>
/// <param name="Fade">While dissolving between levels: the distances this level fades in across (x to y) and out across (z to w); equal ones mean no fade.</param>
public readonly record struct InstanceDraw(Mesh Mesh, Matrix4x4[] Worlds, int Count, int Level, Vector4 Fade = default);

/// <summary>
/// Draws the <see cref="MeshRenderer"/> on this object many times: rocks, trees, grass tufts, debris. The copies are data, not objects (there is one
/// entity however many there are) and are drawn in one instanced draw call per shader pass, only those in view. They are scattered deterministically
/// from the settings (same seed, same field), optionally standing on a <see cref="Terrain"/>, and scripts can add their own.
/// The object's own mesh isn't drawn: only the copies. Copies keep the object's position only for placing them: each one has its own rotation and scale.
/// Instances don't take part in ambient occlusion, ink outlines or screen-space reflections (their shadows, lighting and fog are normal).
/// </summary>
public sealed class MeshInstances : Component
{
    /// <summary>How many copies to scatter.</summary>
    public int Count { get; set; } = 1000;

    /// <summary>The scatter's seed: the same seed and settings always give the same field.</summary>
    public int Seed { get; set; } = 1;

    /// <summary>The width and depth of the area (in the object's own x and z, centred on it) the copies are scattered over, in metres.</summary>
    public Vector2 Area { get; set; } = new(100, 100);

    /// <summary>The smallest and largest size a copy gets (a uniform scale; the mesh's own size is 1).</summary>
    public float MinScale { get; set; } = 0.8f;
    public float MaxScale { get; set; } = 1.4f;

    /// <summary>Turn each copy a random way round the up axis.</summary>
    public bool RandomYaw { get; set; } = true;

    /// <summary>How far, in degrees, each copy may lean in a random direction.</summary>
    public float Tilt { get; set; }

    /// <summary>Stand the copies on the terrain under them (where there is one) instead of at the object's height.</summary>
    public bool OnTerrain { get; set; } = true;

    /// <summary>Tip each copy to the slope it stands on (with <see cref="OnTerrain"/>).</summary>
    public bool AlignToSlope { get; set; }

    /// <summary>The steepest ground, in degrees, a copy may stand on (with <see cref="OnTerrain"/>); steeper places are left empty.</summary>
    public float MaxSlope { get; set; } = 90;

    /// <summary>How far above (or below) the ground, or the object's height, each copy sits, in metres.</summary>
    public float GroundOffset { get; set; }

    /// <summary>Copies further than this from the camera aren't drawn (0: no limit). Applied by whole cells, so a little may show past it.</summary>
    public float DrawDistance { get; set; }

    /// <summary>
    /// Coarser meshes for copies further from the camera (each copy uses the last level whose Distance it has passed): far rocks and trees cost a fraction of the
    /// triangles. The mesh's own level is always the first. A level that can't be coarser than the one before it (a small mesh) is left out. Empty: no levels.
    /// </summary>
    public List<InstanceLod> Levels { get; set; } = [new() { Distance = 40, Detail = 0.3f }, new() { Distance = 120, Detail = 0.1f }];

    /// <summary>Scatter <see cref="Count"/> copies over the area. Off: only the copies a script adds.</summary>
    public bool Scatter { get; set; } = true;

    // ---------------------------------------------------------------- what scripts and the Inspector read

    /// <summary>How many copies there are now (scattered and added).</summary>
    [JsonIgnore, Hide] public int InstanceCount { get { Prepare(); return _field.Count; } }

    /// <summary>How many were drawn in the last frame (those in view).</summary>
    [JsonIgnore, Hide] public int DrawnLast => _field.DrawnLast;

    /// <summary>How many triangles the last frame's copies came to (all levels), for seeing what the levels save.</summary>
    [JsonIgnore, Hide] public long TrianglesLast => _field.TrianglesLast;

    /// <summary>How many copies each level drew last frame (level 0 is the mesh itself).</summary>
    [JsonIgnore, Hide] public int[] DrawnByLevel => _field.DrawnByLevel;

    /// <summary>The cells the copies are sorted into (for tests and the Inspector).</summary>
    [JsonIgnore, Hide] public int CellCount { get { Prepare(); return _field.CellCount; } }

    /// <summary>The meshes the copies use at each distance (level 0 first), as of now.</summary>
    [JsonIgnore, Hide] public IReadOnlyList<Mesh> LevelMeshes { get { Prepare(); return _field.LevelMeshes; } }

    /// <summary>Scatters again at once (after editing the terrain under the copies, say).</summary>
    public void Rebuild() => _signature = 0;

    readonly List<Matrix4x4> _extra = [];

    /// <summary>Adds a copy by hand, with its full world matrix. Kept until <see cref="ClearAdded"/>.</summary>
    public void Add(Matrix4x4 world)
    {
        _extra.Add(world);
        _signature = 0;
    }

    /// <summary>Adds a copy by hand.</summary>
    public void Add(Vector3 position, float scale = 1, float yawDegrees = 0) =>
        Add(Matrix4x4.CreateScale(scale) * Matrix4x4.CreateRotationY(yawDegrees * MathF.PI / 180) * Matrix4x4.CreateTranslation(position));

    /// <summary>Forgets the copies added by hand (the scatter stays).</summary>
    public void ClearAdded()
    {
        _extra.Clear();
        _signature = 0;
    }

    // ---------------------------------------------------------------- building

    readonly InstanceField _field = new();
    int _signature;

    int Sign(Mesh mesh)
    {
        var h = new HashCode();
        h.Add(Count); h.Add(Seed); h.Add(Area); h.Add(MinScale); h.Add(MaxScale); h.Add(RandomYaw); h.Add(Tilt); h.Add(OnTerrain);
        h.Add(AlignToSlope); h.Add(MaxSlope); h.Add(GroundOffset); h.Add(Scatter); h.Add(_extra.Count);
        h.Add(Entity?.Transform.WorldMatrix() ?? Matrix4x4.Identity);
        h.Add(mesh.Bounds);
        return h.ToHashCode() | 1; // never 0: 0 means "rebuild"
    }

    /// <summary>Builds the copies if the settings, the object's place or the mesh changed since last time.</summary>
    void Prepare()
    {
        if (Entity?.Get<MeshRenderer>() is not { } renderer) { _field.Clear(); _signature = 0; return; }
        var mesh = renderer.Mesh();
        _field.SetMesh(mesh, Levels);
        var signature = Sign(mesh);
        if (signature == _signature) return;
        _signature = signature;

        var world = Entity.Transform.WorldMatrix();
        var copies = new List<Matrix4x4>(Math.Max(Count, 0) + _extra.Count);
        if (Scatter) Generate(copies, world);
        copies.AddRange(_extra);
        _field.Build(copies, mesh);
    }

    void Generate(List<Matrix4x4> into, Matrix4x4 world)
    {
        var random = new RandomStream((ulong)(uint)Seed);
        var terrains = OnTerrain && Entity?.Scene is { } scene
            ? scene.Active<Terrain>().Where(t => t.Enabled).ToArray()
            : [];
        var half = new Vector2(MathF.Abs(Area.X), MathF.Abs(Area.Y)) / 2;
        var (low, high) = (MathF.Min(MinScale, MaxScale), MathF.Max(MinScale, MaxScale));
        var wanted = Math.Max(Count, 0);
        for (var attempts = 0; into.Count < wanted && attempts < wanted * 4; attempts++)
        {
            // Every random number is drawn whether or not the spot is used, so changing one setting doesn't reshuffle the whole field.
            var (x, z) = (random.Range(-half.X, half.X), random.Range(-half.Y, half.Y));
            var (yaw, lean, leanDirection, size) = (random.Range(0, MathF.Tau), random.Value(), random.Range(0, MathF.Tau), random.Range(low, high));
            var point = Vector3.Transform(new Vector3(x, 0, z), world);
            var up = Vector3.UnitY;
            if (terrains.FirstOrDefault(t => t.Contains(point)) is { } ground)
            {
                if (ground.SlopeAt(point) > MaxSlope) continue;
                point.Y = ground.HeightAt(point);
                if (AlignToSlope) up = ground.NormalAt(point);
            }
            point.Y += GroundOffset;

            var rotation = Matrix4x4.CreateRotationY(RandomYaw ? yaw : 0);
            if (Tilt > 0)
            {
                var axis = new Vector3(MathF.Cos(leanDirection), 0, MathF.Sin(leanDirection));
                rotation *= Matrix4x4.CreateFromAxisAngle(axis, lean * Tilt * MathF.PI / 180);
            }
            if (AlignToSlope && up != Vector3.UnitY)
            {
                var axis = Vector3.Cross(Vector3.UnitY, up);
                if (axis.LengthSquared() > 1e-10f) rotation *= Matrix4x4.CreateFromAxisAngle(Vector3.Normalize(axis), MathF.Acos(Math.Clamp(up.Y, -1, 1)));
            }
            into.Add(Matrix4x4.CreateScale(size) * rotation * Matrix4x4.CreateTranslation(point));
        }
    }

    // ---------------------------------------------------------------- what the renderer asks for

    /// <summary>
    /// What to draw from a camera: for each level of detail, the copies in cells inside the frustum and within <see cref="DrawDistance"/> (world matrices, in
    /// buffers that hold them until the next call). For the main pass. When the frustum is for positions relative to a render origin, say which in
    /// <paramref name="frustumOrigin"/>.
    /// </summary>
    public ReadOnlySpan<InstanceDraw> Visible(in Frustum frustum, Vector3 camera, Vector3 frustumOrigin = default, OcclusionBuffer? occlusion = null)
    {
        Prepare();
        _field.Occlusion = occlusion;
        return _field.Visible(frustum, camera, DrawDistance, frustumOrigin);
    }

    /// <summary>
    /// The copies within <paramref name="radius"/> of a point (the sun's shadow reaches that far from the camera; a light's range), by level of detail (chosen by
    /// the distance from <paramref name="lodPoint"/>, the camera), with positions relative to <paramref name="origin"/> as the shadow passes want them. For the
    /// shadow pass: buffers that hold them until the next call.
    /// </summary>
    public ReadOnlySpan<InstanceDraw> Near(Vector3 centre, float radius, Vector3 origin, Vector3? lodPoint = null)
    {
        Prepare();
        return _field.Near(centre, radius, origin, lodPoint);
    }

    /// <summary>Like <see cref="Near"/> but in new arrays (for the caller to keep).</summary>
    public InstanceDraw[] NearCopy(Vector3 centre, float radius, Vector3 origin, Vector3? lodPoint = null)
    {
        Prepare();
        return _field.NearCopy(centre, radius, origin, lodPoint);
    }
}
