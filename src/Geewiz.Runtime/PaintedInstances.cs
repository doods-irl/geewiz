using System.Numerics;
using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>
/// Finds the ground under a point for placing things on it: the height there and which way it faces (straight up on flat ground), or null where there is
/// none. <paramref name="nearHeight"/> is a height to start from (the brush's), for grounds with more than one level.
/// </summary>
public delegate (float Height, Vector3 Normal)? GroundQuery(float x, float z, float nearHeight);

/// <summary>One kind of thing in a <see cref="PaintedInstances"/> palette: what it looks like, how it is placed, and where it may stand.</summary>
public sealed class ScatterBrush : IShaderSettings
{
    public string Name { get; set; } = "Rock";

    /// <summary>
    /// A tree to paint (a built-in name like "Pine", or a <c>.tree</c> path) instead of a mesh: each thing is a tree grown from it, in <see cref="TreeVariants"/> different
    /// seeds so a forest is not made of clones, with its own bark and leaf shaders and levels of detail (the mesh, shader and levels settings below are not used).
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Tree { get; set; }

    /// <summary>A plant the forest simulation may spread, for brushes that draw a model or shape (tree brushes always are).</summary>
    public bool Grows { get; set; }

    /// <summary>How many different trees are grown from <see cref="Tree"/> (each painted thing is one of them, chosen by where it stands).</summary>
    public int TreeVariants { get; set; } = 4;

    [Hide, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ForestProfile? Ecology { get; set; }

    public PrimitiveShape Shape { get; set; } = PrimitiveShape.Sphere;

    /// <summary>A model file in the project (FBX, OBJ, glTF, GLB), drawn instead of <see cref="Shape"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Model { get; set; }

    /// <summary>One part of <see cref="Model"/> by name. Empty: the whole model.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ModelPart { get; set; }

    public bool CastShadows { get; set; } = true;
    public bool ReceiveShadows { get; set; } = true;

    /// <inheritdoc/>
    [Hide] public string Shader { get; set; } = Shaders.Default;

    /// <inheritdoc/>
    [Hide] public Dictionary<string, float[]> Properties { get; set; } = new() { ["Color"] = [0.55f, 0.52f, 0.48f, 1f] };

    /// <inheritdoc/>
    [JsonIgnore, Hide]
    public Dictionary<string, string> Textures { get; set; } = [];

    [JsonInclude, JsonPropertyName("textures"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    Dictionary<string, string>? SavedTextures
    {
        get => Textures.Count == 0 ? null : Textures;
        set => Textures = value ?? [];
    }

    /// <summary>How often this one is picked when painting with the whole palette (a share of the total).</summary>
    public float Weight { get; set; } = 1;

    /// <summary>The smallest and largest size a thing gets (a uniform scale; the mesh's own size is 1).</summary>
    public float MinScale { get; set; } = 0.6f;
    public float MaxScale { get; set; } = 1.4f;

    /// <summary>Turn each thing a random way round the up axis.</summary>
    public bool RandomYaw { get; set; } = true;

    /// <summary>How far, in degrees, each thing may lean in a random direction.</summary>
    public float Tilt { get; set; }

    /// <summary>Tip each thing to the slope it stands on.</summary>
    public bool AlignToSlope { get; set; }

    /// <summary>How far each thing sinks into the ground, in metres at size 1 (more for bigger ones): so rocks sit in the dirt.</summary>
    public float Sink { get; set; }

    /// <summary>
    /// Stays on the terrain: when the land under a thing is sculpted (or the thing is found floating or buried), it is moved to the new surface, sunk by <see cref="Sink"/> as when
    /// painted. Turn it off for things placed on top of other things over a terrain. Things with no terrain under them are never moved.
    /// </summary>
    public bool FollowGround { get; set; } = true;

    /// <summary>
    /// Solid in Play mode: bodies rest on it, characters walk into it and rays hit it, as the convex hull of its mesh. Bodies exist only for the things near something that moves or a
    /// query, so a land of rocks can have it on. A painted tree is solid as its trunk only.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Collide { get; set; }

    /// <summary>The least distance between this and its neighbours' middles, in metres at size 1, so things don't pile on each other.</summary>
    public float Spacing { get; set; } = 1;

    /// <summary>The ground slopes it may stand on, in degrees (0 flat, 90 a wall).</summary>
    public float MinSlope { get; set; }
    public float MaxSlope { get; set; } = 90;

    /// <summary>The heights (world Y) it may stand at.</summary>
    public float MinHeight { get; set; } = -10000;
    public float MaxHeight { get; set; } = 10000;

    /// <summary>Coarser meshes for far-away things (see <see cref="MeshInstances.Levels"/>).</summary>
    public List<InstanceLod> Levels { get; set; } = [new() { Distance = 40, Detail = 0.3f }, new() { Distance = 120, Detail = 0.1f }];

    /// <summary>What is drawn: the model (or its part) if there is one and it can be read, else the primitive shape.</summary>
    public Mesh Mesh()
    {
        // Loading a model again asks the disk for the file's date. A forest has dozens of brushes, each asked several times a frame, so a mesh is trusted for a tenth of a second.
        var now = Environment.TickCount64;
        if (_mesh is { } known && now - known.At < 100 && known.Model == Model && known.Part == ModelPart && known.Shape == Shape) return known.Mesh;
        var mesh = FindMesh();
        _mesh = new(Model, ModelPart, Shape, mesh, now);
        return mesh;
    }

    sealed record Found(string? Model, string? Part, PrimitiveShape Shape, Mesh Mesh, long At);
    Found? _mesh;

    Mesh FindMesh()
    {
        if (string.IsNullOrEmpty(Model) || Models.Load(Model) is not { } model) return Primitives.Get(Shape);
        if (string.IsNullOrEmpty(ModelPart)) return model.Combined;
        return model.Part(ModelPart)?.Mesh ?? model.Combined;
    }

    /// <summary>Whether it may stand on ground at this height that faces this way.</summary>
    public bool Fits(float height, Vector3 normal)
    {
        var slope = float.RadiansToDegrees(MathF.Acos(Math.Clamp(normal.Y, -1, 1)));
        return slope >= MinSlope && slope <= MaxSlope && height >= MinHeight && height <= MaxHeight;
    }

    /// <summary>One thing of this brush on the ground at <paramref name="point"/>, sized, turned and sunk as the brush says (drawing random numbers from <paramref name="random"/>).</summary>
    public ScatterInstance Place(int index, Vector3 point, Vector3 normal, RandomStream random)
    {
        var (low, high) = (MathF.Min(MinScale, MaxScale), MathF.Max(MinScale, MaxScale));
        // Every number is drawn whether or not it is used, so changing one setting doesn't reshuffle what is painted after.
        var (yaw, lean, leanDirection, size) = (random.Range(0, MathF.Tau), random.Value(), random.Range(0, MathF.Tau), random.Range(low, high));
        var rotation = Matrix4x4.CreateRotationY(RandomYaw ? yaw : 0);
        if (Tilt > 0) rotation *= Matrix4x4.CreateFromAxisAngle(new Vector3(MathF.Cos(leanDirection), 0, MathF.Sin(leanDirection)), lean * Tilt * MathF.PI / 180);
        if (AlignToSlope && normal.Y < 0.9999f)
        {
            var axis = Vector3.Cross(Vector3.UnitY, normal);
            if (axis.LengthSquared() > 1e-10f) rotation *= Matrix4x4.CreateFromAxisAngle(Vector3.Normalize(axis), MathF.Acos(Math.Clamp(normal.Y, -1, 1)));
        }
        var position = point - (AlignToSlope ? normal : Vector3.UnitY) * (Sink * size);
        return new ScatterInstance(index, position, Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(rotation)), size);
    }
}

/// <summary>
/// Things painted onto the ground with the Scene view's nature painter: rocks, bushes, flowers, anything in the <see cref="Palette"/>. Each is a point, a turn and a size
/// in a <c>.scatter</c> file (not an object in the scene), so a hundred thousand of them cost one entity, and they are drawn instanced, in view only and with
/// levels of detail, as <see cref="MeshInstances"/> are. The brushes have rules (slope, height, spacing), so painting is quick and believable.
/// </summary>
public sealed class PaintedInstances : Component, IInstanceLayers
{
    /// <summary>The project path of the file the things are kept in (<c>Assets/Scatter/Forest.scatter</c>); the painter makes one on the first stroke. Empty: kept only in memory.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Data { get; set; }

    /// <summary>What can be painted: each entry is a kind of thing with its own look, size, spacing and rules.</summary>
    public List<ScatterBrush> Palette { get; set; } = [new()];

    /// <summary>Things further than this from the camera aren't drawn (0: no limit). Applied by whole cells.</summary>
    public float DrawDistance { get; set; }

    /// <summary>How far out painted trees keep their detail: their levels' switch distances are multiplied by this, on top of Project Settings > Graphics > tree detail.</summary>
    public float DetailScale { get; set; } = 1;

    // ---------------------------------------------------------------- the things

    ScatterData? _items;

    /// <summary>What has been painted: read from the file on first use (or empty).</summary>
    [JsonIgnore, Hide]
    public ScatterData Items
    {
        get
        {
            if (_items is not null) return _items;
            _items = new ScatterData();
            if (!string.IsNullOrEmpty(Data) && FullPath(Data) is { } path)
            {
                _items = ScatterData.Load(path, out var problem);
                if (problem is not null) Core.Log.Warning($"{Entity?.Name ?? "Painted Instances"}: {Data}: {problem}");
            }
            return _items;
        }
    }

    /// <summary>Takes the things from somewhere else (a test, or a script that built them).</summary>
    public void SetItems(ScatterData items)
    {
        _items = items;
        _brushes = [];
    }

    protected internal override void CopiedFrom(Component source)
    {
        // A copy for Play mode (or a duplicate) starts with its own copy of the things, as they are now in the editor, saved or not.
        if (source is PaintedInstances { _items: { } items }) _items = ScatterData.FromBytes(items.ToBytes(), out _);
    }

    static string? FullPath(string path) => Textures.ProjectRoot is { } root && !Path.IsPathRooted(path) ? Path.Combine(root, path) : path;

    /// <summary>Writes the things to <see cref="Data"/> (when it names a file and the project folder is known). False when there's nowhere to write.</summary>
    public bool Save()
    {
        if (string.IsNullOrEmpty(Data) || FullPath(Data) is not { } path) return false;
        try { Items.Save(path); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Core.Log.Warning($"{Data} couldn't be saved: {e.Message}");
            return false;
        }
    }

    // ---------------------------------------------------------------- painting

    /// <summary>
    /// The ground under a point: the terrain in the scene whose footprint holds it, else flat ground at <c>nearHeight</c>.
    /// </summary>
    public GroundQuery TerrainGround()
    {
        var terrains = Entity?.Scene is { } scene
            ? scene.Active<Terrain>().Where(t => t.Enabled).ToArray()
            : [];
        return (x, z, near) =>
        {
            var probe = new Vector3(x, near, z);
            foreach (var terrain in terrains)
                if (terrain.Contains(probe)) return (terrain.HeightAt(probe), terrain.NormalAt(probe));
            return (near, Vector3.UnitY);
        };
    }

    int PickBrush(RandomStream random, float height, Vector3 normal)
    {
        var total = 0f;
        foreach (var brush in Palette) if (brush.Weight > 0 && brush.Fits(height, normal)) total += brush.Weight;
        if (total <= 0) return -1;
        var roll = random.Range(0, total);
        for (var i = 0; i < Palette.Count; i++)
        {
            if (Palette[i].Weight <= 0 || !Palette[i].Fits(height, normal)) continue;
            roll -= Palette[i].Weight;
            if (roll <= 0) return i;
        }
        return Palette.Count - 1;
    }

    bool Crowded(ScatterBrush brush, Vector3 position, float size)
    {
        var spacing = brush.Spacing * size;
        var data = Items;
        var reach = Math.Max(spacing, 0.01f) + MaxSpacing();
        foreach (var i in data.Near(position, reach))
        {
            var other = data.Items[i];
            var otherSpacing = other.Brush >= 0 && other.Brush < Palette.Count ? Palette[other.Brush].Spacing * other.Scale : 0;
            var least = (spacing + otherSpacing) * 0.5f;
            var dx = other.Position.X - position.X;
            var dz = other.Position.Z - position.Z;
            if (dx * dx + dz * dz < least * least) return true;
        }
        return false;
    }

    float MaxSpacing() => Palette.Count == 0 ? 0 : Palette.Max(b => b.Spacing * MathF.Max(b.MaxScale, b.MinScale));

    /// <summary>
    /// One brush dab: tries <paramref name="attempts"/> random spots inside a circle (<paramref name="radius"/> round <paramref name="centre"/>) and puts a thing at each that suits the
    /// brush's rules and isn't too close to another. <paramref name="brush"/> is a palette index, or −1 for any (by weight). Returns what was added (already in <see cref="Items"/>).
    /// </summary>
    public List<ScatterInstance> Paint(Vector3 centre, float radius, int attempts, int brush, RandomStream random, GroundQuery? ground = null)
    {
        var added = new List<ScatterInstance>();
        if (Palette.Count == 0 || radius <= 0) return added;
        ground ??= TerrainGround();
        for (var i = 0; i < attempts; i++)
        {
            var offset = random.InsideCircle() * radius;
            var (x, z) = (centre.X + offset.X, centre.Z + offset.Y);
            if (ground(x, z, centre.Y) is not { } found) continue;
            var point = new Vector3(x, found.Height, z);
            var index = brush >= 0 && brush < Palette.Count ? (Palette[brush].Fits(found.Height, found.Normal) ? brush : -1) : PickBrush(random, found.Height, found.Normal);
            if (index < 0) continue;
            var thing = Palette[index].Place(index, point, found.Normal, random);
            if (Crowded(Palette[index], thing.Position, thing.Scale)) continue;
            Items.Add(thing);
            added.Add(thing);
        }
        return added;
    }

    /// <summary>Removes the things within a circle (optionally only one brush's); returns them.</summary>
    public List<ScatterInstance> Erase(Vector3 centre, float radius, int? brush = null) => Items.RemoveNear(centre, radius, brush);

    /// <summary>
    /// Fills a rectangle (<paramref name="area"/> wide and deep, centred on this object) with up to <paramref name="count"/> things by the palette's weights and rules,
    /// from a <paramref name="seed"/> (the same seed gives the same result). Returns what was added.
    /// </summary>
    public List<ScatterInstance> Fill(Vector2 area, int count, int seed, int brush = -1, GroundQuery? ground = null)
    {
        var added = new List<ScatterInstance>();
        if (Palette.Count == 0 || Entity is not { } entity) return added;
        ground ??= TerrainGround();
        var random = new RandomStream((ulong)(uint)seed);
        var world = entity.Transform.WorldMatrix();
        var half = new Vector2(MathF.Abs(area.X), MathF.Abs(area.Y)) / 2;
        var origin = world.Translation;
        // More tries than things asked for: some spots are too steep, too high or too crowded.
        for (var attempts = 0; added.Count < count && attempts < count * 4; attempts++)
        {
            var local = new Vector3(random.Range(-half.X, half.X), 0, random.Range(-half.Y, half.Y));
            var at = Vector3.Transform(local, world);
            if (ground(at.X, at.Z, origin.Y) is not { } found) continue;
            var index = brush >= 0 && brush < Palette.Count ? (Palette[brush].Fits(found.Height, found.Normal) ? brush : -1) : PickBrush(random, found.Height, found.Normal);
            if (index < 0) continue;
            var thing = Palette[index].Place(index, new Vector3(at.X, found.Height, at.Z), found.Normal, random);
            if (Crowded(Palette[index], thing.Position, thing.Scale)) continue;
            Items.Add(thing);
            added.Add(thing);
        }
        return added;
    }

    /// <summary>
    /// Follows a change of the palette (a brush removed or moved): <paramref name="map"/> gives each old brush index its new one, or −1 when the brush is gone (its things go too).
    /// Returns the things that were dropped.
    /// </summary>
    public List<ScatterInstance> RemapBrushes(IReadOnlyList<int> map)
    {
        var all = Items.Items.ToList();
        var dropped = all.Where(i => i.Brush < 0 || i.Brush >= map.Count || map[i.Brush] < 0).ToList();
        if (dropped.Count == 0 && all.All(i => map[i.Brush] == i.Brush)) return dropped;
        Items.Clear();
        Items.AddRange(all.Where(i => i.Brush >= 0 && i.Brush < map.Count && map[i.Brush] >= 0).Select(i => i with { Brush = map[i.Brush] }));
        return dropped;
    }

    /// <summary>Puts back things that were removed and takes out things that were added (undo and redo of a stroke).</summary>
    public void Apply(IReadOnlyCollection<ScatterInstance> add, IReadOnlyCollection<ScatterInstance> remove)
    {
        if (remove.Count > 0)
        {
            var take = remove.ToHashSet();
            Items.RemoveWhere(i => take.Remove(i)); // each removal is used up once, so duplicates aren't over-removed
        }
        if (add.Count > 0) Items.AddRange(add);
    }

    // ---------------------------------------------------------------- drawing

    /// <summary>What one brush draws with: for a mesh brush one field, for a tree brush a bark and a leaf field for each variant, each with the settings to draw with.</summary>
    sealed class BrushDraw
    {
        public int Signature;
        public long CheckedAt;
        public int Revision = -1, Recipe, Variants;
        /// <summary>A tree brush's fields by variant, with what they were built from: felling or planting one tree makes only its own kind again.</summary>
        public Dictionary<int, (GeneratedTree Tree, List<Matrix4x4> At, List<(IShaderSettings Settings, InstanceField Field, bool Counts)> Fields)> Kept = [];
        public readonly List<(IShaderSettings Settings, InstanceField Field, bool Counts)> Fields = [];
    }

    BrushDraw[] _brushes = [];

    /// <summary>Which of a tree brush's variants a thing at this place is: the same each time, from where it stands.</summary>
    public static int VariantOf(Vector3 position, int variants)
    {
        if (variants <= 1) return 0;
        // Mixed well, because the bits of a position that is a round number are mostly zero and would pick the same variant again and again.
        var h = (uint)BitConverter.SingleToInt32Bits(position.X) * 0x9E3779B1u ^ (uint)BitConverter.SingleToInt32Bits(position.Z) * 0x85EBCA77u;
        h ^= h >> 15; h *= 0x2C1B3C6Du; h ^= h >> 12; h *= 0x297A2D39u; h ^= h >> 15;
        return (int)(h % (uint)variants);
    }

    readonly Dictionary<int, (ScatterData Data, int Revision, bool Forms)> _forms = [];

    /// <summary>Whether any of a brush's trees has a crown shaped by where it stands (see <see cref="StandCanopy"/>): then all of them are drawn from the shaped kinds.</summary>
    internal bool HasForms(int brush)
    {
        var revision = Items.BrushRevision(brush);
        if (_forms.TryGetValue(brush, out var known) && known.Data == Items && known.Revision == revision) return known.Forms;
        var forms = Items.Items.Any(i => i.Brush == brush && i.Form != CrownForm.Default);
        _forms[brush] = (Items, revision, forms);
        return forms;
    }

    int _groundSeen;

    /// <summary>Puts the things whose brush follows the ground back on it, where the terrain has changed under them. Returns how many moved. Called before drawing; cheap when nothing changed.</summary>
    public int SettleOnGround()
    {
        if (Entity?.Scene is not { } scene) return 0;
        var ground = GroundFollow.Of(scene);
        if (ground.Shape == _groundSeen) return 0;
        _groundSeen = ground.Shape;
        if (ground.Terrains.Length == 0) return 0;
        return Items.Settle(thing =>
        {
            if (thing.Brush < 0 || thing.Brush >= Palette.Count || Palette[thing.Brush] is not { FollowGround: true } brush) return null;
            if (GroundFollow.Under(ground.Terrains, thing.Position.X, thing.Position.Z) is not { } under) return null;
            var height = under.Height - brush.Sink * thing.Scale * (brush.AlignToSlope ? under.Normal.Y : 1);
            return MathF.Abs(height - thing.Position.Y) > 0.05f ? thing.Position with { Y = height } : null;
        });
    }

    BrushDraw[] Prepare()
    {
        SettleOnGround();
        var data = Items;
        if (_brushes.Length != Palette.Count) _brushes = [.. Enumerable.Range(0, Palette.Count).Select(_ => new BrushDraw())];
        var now = Environment.TickCount64;
        // Trees (grown and pictured from a recipe, the slow part) for several brushes at once: each writes only its own BrushDraw.
        // Mesh brushes after, one by one (they load models).
        var stale = Enumerable.Range(0, Palette.Count).Where(i => !string.IsNullOrEmpty(Palette[i].Tree) && !Fresh(_brushes[i], data.BrushRevision(i), now)).ToArray();
        if (stale.Length == 1) PrepareTree(stale[0], Palette[stale[0]], _brushes[stale[0]], data, now);
        else if (stale.Length > 1) Parallel.ForEach(stale, i => PrepareTree(i, Palette[i], _brushes[i], data, now));
        for (var i = 0; i < Palette.Count; i++)
            if (string.IsNullOrEmpty(Palette[i].Tree)) PrepareMesh(i, Palette[i], _brushes[i], data);
        return _brushes;
    }

    /// <summary>
    /// The slow part of getting its trees ready to draw, in pieces: each grows one shape of tree and makes its distant picture. They can be run side by side, on any thread, and what they
    /// make is kept where drawing looks for it.
    /// </summary>
    public IReadOnlyList<Action> Growing()
    {
        var used = new HashSet<(int Brush, int Variant)>();
        var shaped = new HashSet<int>();
        foreach (var item in Items.Items)
        {
            if ((uint)item.Brush >= Palette.Count) continue;
            var variants = Math.Clamp(Palette[item.Brush].TreeVariants, 1, 12);
            if (item.Form != CrownForm.Default) shaped.Add(item.Brush);
            used.Add((item.Brush, StandCanopy.Slot(item.Form, VariantOf(item.Position, variants), variants)));
        }
        var pieces = new List<Action>();
        foreach (var brush in used.GroupBy(u => u.Brush))
        {
            if (string.IsNullOrEmpty(Palette[brush.Key].Tree) || Trees.Find(Palette[brush.Key].Tree) is not { } definition) continue;
            var formed = shaped.Contains(brush.Key) && Math.Clamp(Palette[brush.Key].TreeVariants, 1, 12) > 1;
            foreach (var (_, v) in brush)
                pieces.Add(() =>
                {
                    var model = formed ? StandCanopy.Shape(definition, v) : definition;
                    _ = Trees.Grow(model, model.Signature(), 1000 + v).Billboard;
                });
        }
        return pieces;
    }

    void PrepareMesh(int index, ScatterBrush brush, BrushDraw draw, ScatterData data)
    {
        var mesh = brush.Mesh();
        if (draw.Fields.Count != 1 || draw.Fields[0].Settings != brush) { draw.Fields.Clear(); draw.Fields.Add((brush, new InstanceField(), true)); draw.Signature = 0; }
        var field = draw.Fields[0].Field;
        field.SetMesh(mesh, brush.Levels);
        var signature = HashCode.Combine(data.BrushRevision(index), System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(mesh), mesh.Bounds) | 1;
        if (signature == draw.Signature) return;
        draw.Signature = signature;
        var matrices = new List<Matrix4x4>();
        foreach (var item in data.Items) if (item.Brush == index) matrices.Add(item.World);
        field.Build(matrices, mesh);
    }

    // (A brush nothing was painted with has no fields and is as fresh as any: it used to be made again, from every thing there is, each time it was asked.)
    static bool Fresh(BrushDraw draw, int revision, long now) => revision == draw.Revision && now - draw.CheckedAt < 100;

    void PrepareTree(int index, ScatterBrush brush, BrushDraw draw, ScatterData data, long now)
    {
        // Nothing changed in the things and the recipe was looked at a moment ago: as it was. (The recipe may be a file, and is compared as text, so it is looked at
        // again at most ten times a second.)
        var revision = data.BrushRevision(index);
        if (Fresh(draw, revision, now)) return;
        draw.CheckedAt = now;
        if (Trees.Find(brush.Tree) is not { } definition)
        {
            draw.Fields.Clear();
            draw.Revision = -1;
            return;
        }
        var variants = Math.Clamp(brush.TreeVariants, 1, 12);
        var detail = Math.Clamp(DetailScale * GraphicsSettings.Current.TreeDetail, 0.1f, 8f);
        var recipe = HashCode.Combine(definition.Signature(), detail);
        if (revision == draw.Revision && recipe == draw.Recipe && variants == draw.Variants) return;
        var kept = recipe == draw.Recipe && variants == draw.Variants ? draw.Kept : [];
        draw.Kept = [];
        (draw.Revision, draw.Recipe, draw.Variants) = (revision, recipe, variants);
        draw.Fields.Clear();

        var perVariant = Enumerable.Range(0, variants).Select(_ => new List<Matrix4x4>()).ToArray();
        bool shaped = false;
        foreach (var item in data.Items)
        {
            if (item.Brush != index) continue;
            shaped |= item.Form != CrownForm.Default;
            int seed = VariantOf(item.Position, variants);
            perVariant[StandCanopy.Slot(item.Form, seed, variants)].Add(item.World);
        }
        // Every variant grown, and its distant card picture made, at the same time on several threads (each takes tens of milliseconds:
        // a forest of three kinds of five variants used to hold up a scene's first picture for about a second and a half).
        Parallel.For(0, variants, v =>
        {
            if (perVariant[v].Count == 0) return;
            var model = shaped && variants > 1 ? StandCanopy.Shape(definition, v) : definition;
            _ = Trees.Grow(model, model.Signature(), 1000 + v).Billboard;
        });
        for (var v = 0; v < variants; v++)
        {
            if (perVariant[v].Count == 0) continue;
            var model = shaped && variants > 1 ? StandCanopy.Shape(definition, v) : definition;
            var tree = Trees.Grow(model, model.Signature(), 1000 + v);
            if (kept.TryGetValue(v, out var same) && ReferenceEquals(same.Tree, tree) && System.Runtime.InteropServices.CollectionsMarshal.AsSpan(same.At).SequenceEqual(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(perVariant[v])))
            {
                draw.Kept[v] = same;
                draw.Fields.AddRange(same.Fields);
                continue;
            }
            var before = draw.Fields.Count;
            var lods = tree.Lods;
            var billboard = tree.Billboard;
            var bark = new InstanceField();
            var barkLevels = new List<(Mesh, float)> { (lods[0].Bark, 0), (lods[1].Bark, definition.LodDistance1 * detail), (lods[2].Bark, definition.LodDistance2 * detail) };
            if (billboard is not null) barkLevels.Add((TreeBillboard.Nothing, tree.BillboardTo * detail));
            bark.SetMeshes(barkLevels);
            bark.Build(perVariant[v], lods[0].Bark);
            draw.Fields.Add((Tree.Faded(tree.BarkMaterial, detail), bark, true));
            if (lods[0].Leaves is { } leaves)
            {
                var leafField = new InstanceField();
                var leafLevels = new List<(Mesh, float)> { (leaves, 0), (lods[1].Leaves ?? leaves, definition.LodDistance1 * detail), (lods[2].Leaves ?? leaves, definition.LodDistance2 * detail) };
                if (billboard is not null) leafLevels.Add((TreeBillboard.Nothing, tree.BillboardTo * detail));
                leafField.SetMeshes(leafLevels);
                leafField.Build(perVariant[v], leaves);
                draw.Fields.Add((Tree.Faded(tree.LeafMaterial, detail), leafField, false));
            }
            if (billboard is not null)
            {
                var cards = new InstanceField();
                cards.SetMeshes([(TreeBillboard.Nothing, 0), (billboard.Mesh, tree.BillboardFrom * detail)]);
                cards.Build(perVariant[v], billboard.Mesh);
                draw.Fields.Add((Tree.Faded(billboard.Material, detail), cards, false));
            }
            draw.Kept[v] = (tree, perVariant[v], draw.Fields[before..]);
        }
    }

    /// <summary>One brush's things as a field ready to draw (a tree brush shows its first field: the first variant's bark). Made again only when they or the brush changed.</summary>
    public IReadOnlyList<(ScatterBrush Brush, InstanceField Field)> Layers()
    {
        var brushes = Prepare();
        var layers = new List<(ScatterBrush, InstanceField)>(Palette.Count);
        for (var i = 0; i < Palette.Count; i++)
            layers.Add((Palette[i], brushes[i].Fields.Count > 0 ? brushes[i].Fields[0].Field : new InstanceField()));
        return layers;
    }

    /// <inheritdoc/>
    public IReadOnlyList<InstanceLayer> InstanceLayers()
    {
        var brushes = Prepare();
        var layers = new List<InstanceLayer>();
        for (var i = 0; i < Palette.Count; i++)
            foreach (var (settings, field, _) in brushes[i].Fields)
                layers.Add(new InstanceLayer(settings, Palette[i].CastShadows, Palette[i].ReceiveShadows, field, DrawDistance, Sun: settings.Shader == "Impostor" ? SunShadow.FarCascades
                    : ReferenceEquals(field.LevelMeshes.LastOrDefault(), TreeBillboard.Nothing) ? SunShadow.NearCascades : SunShadow.ByDistance));
        return layers;
    }

    /// <summary>How many things were drawn last frame, over all brushes.</summary>
    [JsonIgnore, Hide] public int DrawnLast => _brushes.Sum(b => b.Fields.Where(f => f.Counts).Sum(f => f.Field.DrawnLast));

    /// <summary>How many triangles the last frame's things came to.</summary>
    [JsonIgnore, Hide] public long TrianglesLast => _brushes.Sum(b => b.Fields.Sum(f => f.Field.TrianglesLast));
}
