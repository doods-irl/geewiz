using System.IO.Compression;
using System.Numerics;
using System.Text.Json.Serialization;
using Geewiz.Core;

namespace Geewiz;

/// <summary>What a terrain brush does.</summary>
public enum TerrainTool
{
    /// <summary>Pushes the ground up.</summary>
    Raise,
    /// <summary>Pushes the ground down.</summary>
    Lower,
    /// <summary>Evens out bumps.</summary>
    Smooth,
    /// <summary>Pulls the ground towards the height where you started the stroke.</summary>
    Flatten,
    /// <summary>Paints one of the terrain's layers (grass, rock, sand...) on it.</summary>
    Paint,
}

/// <summary>One kind of ground a terrain can be painted with.</summary>
public sealed class TerrainLayer
{
    [JsonIgnore, Hide] public bool IsMeadow => Name.Contains("grass",StringComparison.OrdinalIgnoreCase) ||
        Name.Contains("meadow",StringComparison.OrdinalIgnoreCase) || Name.Contains("floor",StringComparison.OrdinalIgnoreCase);
    [JsonIgnore, Hide] public bool IsRock => Name.Contains("rock",StringComparison.OrdinalIgnoreCase) ||
        Name.Contains("cliff",StringComparison.OrdinalIgnoreCase) || Name.Contains("stone",StringComparison.OrdinalIgnoreCase);
    public string Name { get; set; } = "Layer";

    /// <summary>Multiplies the texture (or is the whole look, with no texture).</summary>
    public Vector4 Color { get; set; } = Vector4.One;

    /// <summary>An image in the project (e.g. "Assets/Textures/Grass.png") that repeats across the ground.</summary>
    public string? Texture { get; set; }

    /// <summary>Optional OpenGL tangent-space normal map for direct four-layer terrain and outcrops.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? NormalMap { get; set; }

    /// <summary>Optional shading map for <see cref="Terrain.RichGround"/>: shade in the hollows in red, roughness in green (what scan libraries call ARM or ORM). Without one both are guessed.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SurfaceMap { get; set; }

    /// <summary>Optional height map for <see cref="Terrain.RichGround"/> (white is high): where two kinds of ground meet, the higher parts of each stand out of the other.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? HeightMap { get; set; }

    /// <summary>How many metres one repeat of the texture covers.</summary>
    public float Tiling { get; set; } = 4f;
}

/// <summary>A terrain's heights and paint, to put back (undo).</summary>
public sealed record TerrainState(TerrainData Data, Vector3 Size, List<TerrainLayer> Layers)
{
    public TerrainLandscape? Landscape { get; init; }
    public RiparianMap? Banks { get; init; }
    public bool ContinueBeyondEdges { get; init; }
}

/// <summary>
/// Hills and valleys: a square of ground made from a grid of heights, painted with up to 16 layers of ground texture.
/// Sculpt and paint it with the brushes in its Inspector; its height and slope are available to scripts
/// (<see cref="HeightAt(Vector3)"/>), and it's solid to physics. The object's position is the middle of its footprint and the
/// level of its lowest ground; its height range is <see cref="Size"/>.Y above that.
/// </summary>
public sealed partial class Terrain : Component
{
    /// <summary>The ground is drawn in chunks this many cells wide, each at a detail level by its distance.</summary>
    public const int ChunkCells = 32;

    public const int Layer = 4;

    /// <summary>Most layers a terrain can have (stored four to a paint map; the Terrain shader draws four, the TerrainLayers shader up to this many).</summary>
    public const int MaxLayers = TerrainData.MaxLayers;

    public static readonly int[] Resolutions = [65, 129, 257];

    // ---------------------------------------------------------------- settings

    /// <summary>The most grid points a side can have. Maps bigger than about 1,000 points are for the data and scripts; drawing and collision for them is limited until tiled rendering lands.</summary>
    public const int MaxResolution = TerrainData.MaxResolution;

    /// <summary>The most points a side can have and still be saved inside the scene file; bigger terrains are saved as a folder of tiles.</summary>
    public const int InlineLimit = 513;

    /// <summary>Grid points along each side (more is finer and heavier). Changing it resamples the ground.</summary>
    public int Resolution
    {
        get => _resolution;
        set
        {
            value = Math.Clamp(value, 17, MaxResolution);
            if (value != _resolution) Resample(value);
        }
    }

    /// <summary>Width, highest height and depth in metres.</summary>
    public Vector3 Size { get; set; } = new(100, 20, 100);

    /// <summary>The four kinds of ground that can be painted. Layer 1 covers new terrain.</summary>
    public List<TerrainLayer> Layers { get; set; } = DefaultLayers();

    public bool CastShadows { get; set; } = true;

    /// <summary>Solid to physics (raycasts and rigid bodies stand on it).</summary>
    public bool Collide { get; set; } = true;

    /// <summary>How many chunk widths from the camera ground stays at full detail; each ring beyond that, twice as far, has half the detail (0: always full).</summary>
    public float DetailDistance { get; set; } = 4f;

    /// <summary>Chunks farther than this many metres from the camera aren't drawn (0: no limit, except that terrains over 1,025 points a side stop at 1,500 m until they're drawn in tiles).</summary>
    public float DrawDistance { get; set; }

    /// <summary>
    /// Carry the land on past this terrain's edges, made from the terrain itself and joined to it without a seam, getting coarser with distance (see <see cref="TerrainBeyond"/>).
    /// It is scenery: nothing stands or collides on it, and it isn't sculpted.
    /// </summary>
    public bool ContinueBeyondEdges { get; set; }

    /// <summary>How far past the edges the land carries on, in metres.</summary>
    public float BeyondDistance { get; set; } = 60000;

    /// <summary>How much the carried-on land rises and falls of its own accord and bends the patches it is made of (0 to 1).</summary>
    public float BeyondVariation { get; set; } = 0.6f;

    /// <summary>What the carried-on land is like: more of this terrain, or country of another kind.</summary>
    public LandGeography BeyondGeography { get; set; }

    /// <summary>How tall that country's features are, in metres (0: about as tall as this terrain). Not used for more of the same.</summary>
    public float BeyondRelief { get; set; }

    /// <summary>How wide its features are (a mountain, a hill, a mesa), in metres.</summary>
    public float BeyondFeature { get; set; } = 2500;

    /// <summary>Which way its ranges run, or which way the sea lies, in degrees from +x towards +z.</summary>
    public float BeyondDirection { get; set; }

    /// <summary>How far past the edges the carried-on land keeps its full relief, in metres; over the same distance again it sinks to <see cref="BeyondFarRelief"/>.</summary>
    public float BeyondDetail { get; set; } = 4000;

    /// <summary>How much of its relief is left far away: 0 dead flat to the horizon, 1 no falloff.</summary>
    public float BeyondFarRelief { get; set; } = 0.12f;

    /// <summary>Another number gives other country of the same kind.</summary>
    public int BeyondSeed { get; set; } = 1;

    TerrainBeyond? _beyond;

    /// <summary>The land past the edges (what it is like, and the squares it is drawn in).</summary>
    [JsonIgnore, Hide] public TerrainBeyond Beyond => _beyond ??= new TerrainBeyond(this);

    /// <summary>How far chunks are drawn, in metres, or 0 for no limit.</summary>
    [JsonIgnore, Hide] public float EffectiveDrawDistance => DrawDistance > 0 ? DrawDistance : _resolution > 1025 && !(ContinueBeyondEdges && Landscape != null) ? 1500 : 0;

    static List<TerrainLayer> DefaultLayers() =>
    [
        new() { Name = "Grass", Color = new Vector4(0.36f, 0.55f, 0.22f, 1) },
        new() { Name = "Rock", Color = new Vector4(0.45f, 0.43f, 0.4f, 1), Tiling = 6 },
        new() { Name = "Sand", Color = new Vector4(0.78f, 0.7f, 0.48f, 1) },
        new() { Name = "Snow", Color = new Vector4(0.92f, 0.94f, 0.97f, 1) },
    ];

    // ---------------------------------------------------------------- data

    TerrainData? _data;
    string? _dataPath;
    int _version, _heightVersion;
    string? _encodedHeights, _encodedSplat;
    int _encodedHeightsAt = -1, _encodedSplatAt = -1;

    /// <summary>Grid points along each side (the same as <see cref="Resolution"/>).</summary>
    int _resolution => Data.Resolution;

    /// <summary>Grid points of the paint map along a side.</summary>
    [JsonIgnore, Hide] public int SplatResolution => Data.PaintResolution;
    int _splatResolution => Data.PaintResolution;

    /// <summary>
    /// The ground itself: heights and paint in tiles (see <see cref="TerrainData"/>). Changing it directly doesn't tell the drawing and physics; call
    /// <see cref="Refresh"/> afterwards.
    /// </summary>
    [JsonIgnore, Hide]
    public TerrainData Data
    {
        get => _data ??= OpenData();
        set { _data = value; Touch(heights: true); }
    }

    /// <summary>
    /// Where the tiles are saved, a folder relative to the project (for example "Assets/Terrain/Hills.terrain"), or null while the ground is saved inside the scene
    /// file. Big terrains (more than <see cref="InlineLimit"/> points a side, or more than four layers) are always saved as tiles: the scene file then holds only this path.
    /// </summary>
    [Hide, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DataPath
    {
        get => _dataPath;
        set
        {
            if (_dataPath == value) return;
            _dataPath = value;
            _data = null; // read again from there when next needed
            Edits++;
            _version++;
            _heightVersion++;
        }
    }

    /// <summary>True when this terrain is saved as a folder of tiles rather than inside the scene file.</summary>
    [JsonIgnore, Hide] public bool UsesFiles => _dataPath is not null || _resolution > InlineLimit || Data.LayerCount > 4;

    TerrainData OpenData()
    {
        if (_dataPath is { } path)
        {
            var folder = ResolveFolder(path);
            try
            {
                if (TerrainData.Exists(folder)) return TerrainData.Open(folder);
                Log.Warning($"The terrain data at {path} is missing; the terrain starts flat.");
            }
            catch (Exception e) when (e is IOException or InvalidDataException or System.Text.Json.JsonException or UnauthorizedAccessException)
            {
                Log.Warning($"The terrain data at {path} couldn't be read ({e.Message}); the terrain starts flat.");
            }
        }
        return TerrainData.Create(129, 128, 4);
    }

    static string ResolveFolder(string path) =>
        Path.IsPathRooted(path) ? path : Path.Combine(Textures.ProjectRoot ?? Directory.GetCurrentDirectory(), path);

    /// <summary>Writes the tiles that changed to this terrain's folder (choosing one the first time) so the scene file can refer to it. Terrains small enough to live inside the scene do nothing.</summary>
    internal void PrepareToSave()
    {
        if (!UsesFiles) return;
        _dataPath ??= $"Assets/Terrain/{Sanitise(Entity?.Name ?? "Terrain")}-{(Entity?.Id ?? Guid.NewGuid()).ToString("N")[..8]}.terrain";
        var folder = ResolveFolder(_dataPath);
        var data = Data;
        if (data.IsDirty || data.Folder is null || !string.Equals(Path.GetFullPath(data.Folder), Path.GetFullPath(folder), StringComparison.Ordinal)) data.Save(folder);
    }

    static string Sanitise(string name) => new(name.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_').ToArray());

    /// <summary>A copy of the scene (Play mode, duplicating) shares this terrain's ground, tile for tile, until either side changes it, so unsaved edits come along.</summary>
    protected internal override void CopiedFrom(Component source)
    {
        if (source is not Terrain original) return;
        if (original.UsesFiles) _data = original.Data.Fork();
        // The same ground: the chunks the original has built are this one's too (its own table of them, so a change on either side
        // drops only its own), instead of being built again for Play mode's first frame.
        if (original.Resolution == Resolution && original.Size == Size)
        {
            foreach (var (key, built) in original._meshes) _meshes[key] = built;
            _chunkVersions = [.. original._chunkVersions];
            (_allChunks, _selections) = (original._allChunks, original._selections);
        }
    }

    /// <summary>Counts every change to any terrain, so what stands on the land can notice one at once.</summary>
    internal static int Edits;

    /// <summary>Changes whenever the ground's shape or paint changes.</summary>
    [JsonIgnore, Hide] public int Version => _version;

    /// <summary>Changes whenever the ground's shape changes (not just its paint).</summary>
    [JsonIgnore, Hide] public int HeightVersion => _heightVersion;

    [JsonIgnore, Hide] public int ChunksAcross => (_resolution - 1 + ChunkCells - 1) / ChunkCells;

    /// <summary>The heights, as saved: a deflated, base64 grid.</summary>
    [Hide]
    public string HeightData
    {
        get
        {
            if (UsesFiles) return ""; // the tiles hold them
            if (_encodedHeightsAt != _heightVersion || _encodedHeights is null)
            {
                var heights = Data.AllHeights();
                var bytes = new byte[4 + heights.Length * 2];
                BitConverter.TryWriteBytes(bytes, _resolution);
                Buffer.BlockCopy(heights, 0, bytes, 4, heights.Length * 2);
                (_encodedHeights, _encodedHeightsAt) = (Pack(bytes), _heightVersion);
            }
            return _encodedHeights;
        }
        set
        {
            if (string.IsNullOrEmpty(value)) return;
            try
            {
                var bytes = Unpack(value);
                var resolution = BitConverter.ToInt32(bytes, 0);
                if (resolution is < 17 or > InlineLimit || bytes.Length != 4 + resolution * resolution * 2) throw new InvalidDataException("the height grid is the wrong size");
                var heights = new ushort[resolution * resolution];
                Buffer.BlockCopy(bytes, 4, heights, 0, heights.Length * 2);
                Data.SetAllHeights(resolution, heights);
                Touch(heights: true);
            }
            catch (Exception e) when (e is FormatException or InvalidDataException or IOException or ArgumentException)
            {
                Log.Warning($"A terrain's heights couldn't be read ({e.Message}); it starts flat.");
            }
        }
    }

    /// <summary>The paint, as saved.</summary>
    [Hide]
    public string SplatData
    {
        get
        {
            if (UsesFiles) return "";
            if (_encodedSplatAt != _version || _encodedSplat is null)
            {
                var splat = Data.AllPaint(0);
                var bytes = new byte[4 + splat.Length];
                BitConverter.TryWriteBytes(bytes, _splatResolution);
                Buffer.BlockCopy(splat, 0, bytes, 4, splat.Length);
                (_encodedSplat, _encodedSplatAt) = (Pack(bytes), _version);
            }
            return _encodedSplat;
        }
        set
        {
            if (string.IsNullOrEmpty(value)) return;
            try
            {
                var bytes = Unpack(value);
                var resolution = BitConverter.ToInt32(bytes, 0);
                if (resolution is < 8 or > 1024 || bytes.Length != 4 + resolution * resolution * 4) throw new InvalidDataException("the paint grid is the wrong size");
                var splat = new byte[resolution * resolution * 4];
                Buffer.BlockCopy(bytes, 4, splat, 0, splat.Length);
                Data.SetAllPaint(0, resolution, splat);
                Touch(heights: false);
            }
            catch (Exception e) when (e is FormatException or InvalidDataException or IOException or ArgumentException)
            {
                Log.Warning($"A terrain's paint couldn't be read ({e.Message}); it starts as the first layer.");
            }
        }
    }

    static string Pack(byte[] bytes)
    {
        using var output = new MemoryStream();
        using (var deflate = new DeflateStream(output, CompressionLevel.Fastest, leaveOpen: true)) deflate.Write(bytes);
        return Convert.ToBase64String(output.ToArray());
    }

    static byte[] Unpack(string text)
    {
        using var input = new MemoryStream(Convert.FromBase64String(text));
        using var deflate = new DeflateStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        deflate.CopyTo(output);
        return output.ToArray();
    }

    void Touch(bool heights)
    {
        Edits++;
        _version++;
        if (heights) _heightVersion++;
        _meshes.Clear();
        _chunkVersions = [];
        _allChunks++;
    }

    int[] _chunkVersions = [];
    int _allChunks;

    /// <summary>Changes whenever the ground under chunk (<paramref name="cx"/>, <paramref name="cz"/>) is edited (or everything changes), so what was built from it (a physics tile) knows to rebuild.</summary>
    public int ChunkVersion(int cx, int cz)
    {
        var index = cz * ChunksAcross + cx;
        return _allChunks * 100003 + (index < _chunkVersions.Length ? _chunkVersions[index] : 0);
    }


    // ---------------------------------------------------------------- reading the ground

    /// <summary>Metres between neighbouring grid points.</summary>
    [JsonIgnore, Hide] public Vector2 CellSize => new(Size.X / (_resolution - 1), Size.Z / (_resolution - 1));

    float Metres(ushort h) => h / 65535f * Size.Y;

    /// <summary>The height at grid point (x, z) in metres above the terrain's base.</summary>
    public float HeightAtGrid(int x, int z) => Metres(Data.GetHeight(x, z));

    /// <summary>
    /// The ground's height at a point in the terrain's own space (x and z from the middle of its footprint), on the same
    /// triangles it's drawn and collided with. Outside the footprint, the nearest edge's height.
    /// </summary>
    public float HeightAtLocal(float x, float z)
    {
        var gx = Math.Clamp((x / Size.X + 0.5f) * (_resolution - 1), 0, _resolution - 1);
        var gz = Math.Clamp((z / Size.Z + 0.5f) * (_resolution - 1), 0, _resolution - 1);
        var ix = Math.Min((int)gx, _resolution - 2);
        var iz = Math.Min((int)gz, _resolution - 2);
        float fx = gx - ix, fz = gz - iz;
        float h00 = HeightAtGrid(ix, iz), h10 = HeightAtGrid(ix + 1, iz), h01 = HeightAtGrid(ix, iz + 1), h11 = HeightAtGrid(ix + 1, iz + 1);
        // The cell is two triangles split from (0,0) to (1,1), as in its mesh.
        return fz >= fx ? h00 + (h01 - h00) * fz + (h11 - h01) * fx : h00 + (h10 - h00) * fx + (h11 - h10) * fz;
    }

    Matrix4x4 World => Entity?.Transform.WorldMatrix() ?? Matrix4x4.Identity;

    bool ToLocal(Vector3 world, out Vector3 local)
    {
        local = world;
        if (!Matrix4x4.Invert(World, out var inverse)) return false;
        local = Vector3.Transform(world, inverse);
        return true;
    }

    /// <summary>True when the world point is over the terrain's footprint.</summary>
    public bool Contains(Vector3 world) => ToLocal(world, out var l) && MathF.Abs(l.X) <= Size.X / 2 && MathF.Abs(l.Z) <= Size.Z / 2;

    /// <summary>The ground's height (world Y) under a world point. Outside the footprint, the nearest edge's.</summary>
    public float HeightAt(Vector3 world)
    {
        if (!ToLocal(world, out var l)) return world.Y;
        return Vector3.Transform(new Vector3(l.X, HeightAtLocal(l.X, l.Z), l.Z), World).Y;
    }

    /// <summary>
    /// The ground under a world point in one lookup: whether the point is over the terrain's footprint, and if so the ground's height (world Y) and, when asked for, which way it faces. Cheaper than
    /// <see cref="Contains"/> then <see cref="HeightAt"/> then <see cref="NormalAt"/> (each works out the terrain's transform again), which matters when placing thousands of things.
    /// </summary>
    public bool TryGround(Vector3 world, out float height, out Vector3 normal, bool withNormal = true)
    {
        (height, normal) = (world.Y, Vector3.UnitY);
        var matrix = World;
        if (!Matrix4x4.Invert(matrix, out var inverse)) return false;
        var l = Vector3.Transform(world, inverse);
        if (MathF.Abs(l.X) > Size.X / 2 || MathF.Abs(l.Z) > Size.Z / 2) return false;
        height = Vector3.Transform(new Vector3(l.X, HeightAtLocal(l.X, l.Z), l.Z), matrix).Y;
        if (withNormal)
        {
            var transformed = Vector3.TransformNormal(LocalNormal(l.X, l.Z), matrix);
            normal = transformed.LengthSquared() > 1e-12f ? Vector3.Normalize(transformed) : Vector3.UnitY;
        }
        return true;
    }

    /// <summary>
    /// The terrain's place in the world worked out once, for asking about thousands of points in a row: the same answers as <see cref="Contains"/> and <see cref="TryGround"/>, which work it
    /// out again each time. Use it while the terrain stays where it is.
    /// </summary>
    internal readonly struct Placed
    {
        readonly Terrain _terrain;
        readonly Matrix4x4 _world, _inverse;
        readonly bool _usable;

        public Placed(Terrain terrain)
        {
            (_terrain, _world) = (terrain, terrain.World);
            _usable = Matrix4x4.Invert(_world, out _inverse);
            if (!_usable) _inverse = Matrix4x4.Identity;
        }

        public Terrain Terrain => _terrain;

        /// <summary>A world point in the terrain's own space.</summary>
        public Vector3 Local(Vector3 world) => Vector3.Transform(world, _inverse);

        public bool TryGround(Vector3 world, out float height, out Vector3 normal)
        {
            (height, normal) = (world.Y, Vector3.UnitY);
            if (!_usable) return false;
            var l = Vector3.Transform(world, _inverse);
            var (size, terrain) = (_terrain.Size, _terrain);
            if (MathF.Abs(l.X) > size.X / 2 || MathF.Abs(l.Z) > size.Z / 2) return false;
            height = Vector3.Transform(new Vector3(l.X, terrain.HeightAtLocal(l.X, l.Z), l.Z), _world).Y;
            var transformed = Vector3.TransformNormal(terrain.LocalNormal(l.X, l.Z), _world);
            normal = transformed.LengthSquared() > 1e-12f ? Vector3.Normalize(transformed) : Vector3.UnitY;
            return true;
        }
    }

    /// <summary>Which way the ground faces at a world point: straight up on flat ground, tilted on slopes.</summary>
    public Vector3 NormalAt(Vector3 world)
    {
        if (!ToLocal(world, out var l)) return Vector3.UnitY;
        var normal = LocalNormal(l.X, l.Z);
        var transformed = Vector3.TransformNormal(normal, World);
        return transformed.LengthSquared() > 1e-12f ? Vector3.Normalize(transformed) : Vector3.UnitY;
    }

    Vector3 LocalNormal(float x, float z)
    {
        var cell = CellSize;
        var dx = HeightAtLocal(x + cell.X, z) - HeightAtLocal(x - cell.X, z);
        var dz = HeightAtLocal(x, z + cell.Y) - HeightAtLocal(x, z - cell.Y);
        return Vector3.Normalize(new Vector3(-dx / (2 * cell.X), 1, -dz / (2 * cell.Y)));
    }

    /// <summary>How steep the ground is at a world point, in degrees (0 flat, 90 a wall).</summary>
    public float SlopeAt(Vector3 world) => float.RadiansToDegrees(MathF.Acos(Math.Clamp(NormalAt(world).Y, -1, 1)));

    /// <summary>The first terrain (in the running game's scene) whose footprint is under <paramref name="world"/>, or null.</summary>
    public static Terrain? Under(Vector3 world) =>
        ScriptRunner.ActiveScene?.Active<Terrain>().FirstOrDefault(t => t.Enabled && t.Contains(world));

    /// <summary>The ground's height under a point in the running game, or null when there's no terrain there. For standing things on it.</summary>
    public static float? GroundHeight(Vector3 world) => Under(world)?.HeightAt(world);

    /// <summary>
    /// The first place a ray (in the world) meets the ground. <paramref name="distance"/> is in the ray direction's length.
    /// </summary>
    public bool Raycast(Vector3 origin, Vector3 direction, float maxDistance, out Vector3 point, out float distance)
    {
        var (hit, p, d) = Trace(origin, direction, maxDistance);
        (point, distance) = (p, d);
        return hit;
    }

    (bool Hit, Vector3 Point, float Distance) Trace(Vector3 origin, Vector3 direction, float maxDistance)
    {
        if (!Matrix4x4.Invert(World, out var inverse)) return (false, default, 0);
        var o = Vector3.Transform(origin, inverse);
        var d = Vector3.TransformNormal(direction, inverse);
        var length = d.Length();
        if (length < 1e-9f) return (false, default, 0);
        d /= length;
        var worldPerLocal = direction.Length() / length;

        // The stretch of the ray inside the terrain's box.
        float min = Size.X / -2, max = Size.X / 2, zMin = Size.Z / -2, zMax = Size.Z / 2;
        float t0 = 0, t1 = maxDistance / worldPerLocal;
        if (!Slab(o.X, d.X, min, max, ref t0, ref t1) || !Slab(o.Y, d.Y, 0, Size.Y, ref t0, ref t1) || !Slab(o.Z, d.Z, zMin, zMax, ref t0, ref t1)) return (false, default, 0);

        var step = MathF.Min(CellSize.X, CellSize.Y) * 0.5f;
        float Above(float t)
        {
            var p = o + d * t;
            return p.Y - HeightAtLocal(p.X, p.Z);
        }
        var previous = t0;
        var wasAbove = Above(t0) >= 0;
        if (!wasAbove) { return Hit(t0); } // started under the ground
        for (var t = t0 + step; ; t += step)
        {
            var at = MathF.Min(t, t1);
            var above = Above(at) >= 0;
            if (!above)
            {
                var low = previous;
                var high = at;
                for (var i = 0; i < 12; i++)
                {
                    var middle = (low + high) / 2;
                    if (Above(middle) >= 0) low = middle; else high = middle;
                }
                return Hit((low + high) / 2);
            }
            previous = at;
            if (at >= t1) return (false, default, 0);
        }

        (bool, Vector3, float) Hit(float t) => (true, Vector3.Transform(o + d * t, World), t * worldPerLocal);

        static bool Slab(float origin, float direction, float lo, float hi, ref float near, ref float far)
        {
            if (MathF.Abs(direction) < 1e-9f) return origin >= lo && origin <= hi;
            var a = (lo - origin) / direction;
            var b = (hi - origin) / direction;
            if (a > b) (a, b) = (b, a);
            near = MathF.Max(near, a);
            far = MathF.Min(far, b);
            return near <= far;
        }
    }

    // ---------------------------------------------------------------- editing

    /// <summary>The ground and its paint now, to restore later.</summary>
    public TerrainState Capture() => new(Data.Fork(), Size, Layers.Select(l => new TerrainLayer { Name = l.Name, Color = l.Color, Texture = l.Texture, NormalMap = l.NormalMap, SurfaceMap = l.SurfaceMap, HeightMap = l.HeightMap, Tiling = l.Tiling }).ToList())
        { Banks = Banks, Landscape = Landscape, ContinueBeyondEdges = ContinueBeyondEdges };

    /// <summary>Puts back what <see cref="Capture"/> took.</summary>
    public void Restore(TerrainState state)
    {
        _data = state.Data.Fork(); // a fork, so restoring twice (undo, redo, undo) never writes into the saved state
        Size = state.Size;
        Banks = state.Banks;
        Landscape = state.Landscape;
        ContinueBeyondEdges = state.ContinueBeyondEdges;
        // Layers are only swapped if they differ, so edits that hold on to a layer (a texture change to undo) keep working.
        if (!LayersMatch(state.Layers, Layers))
            Layers = state.Layers.Select(l => new TerrainLayer { Name = l.Name, Color = l.Color, Texture = l.Texture, NormalMap = l.NormalMap, SurfaceMap = l.SurfaceMap, HeightMap = l.HeightMap, Tiling = l.Tiling }).ToList();
        Touch(heights: true);
    }

    static bool LayersMatch(List<TerrainLayer> a, List<TerrainLayer> b) =>
        a.Count == b.Count && a.Zip(b).All(p => p.First.Name == p.Second.Name && p.First.Color == p.Second.Color && p.First.Texture == p.Second.Texture && p.First.NormalMap == p.Second.NormalMap && p.First.SurfaceMap == p.Second.SurfaceMap && p.First.HeightMap == p.Second.HeightMap && p.First.Tiling == p.Second.Tiling);

    /// <summary>Changes how many grid points there are, keeping the shape and the paint.</summary>
    void Resample(int resolution)
    {
        var data = Data;
        var oldResolution = data.Resolution;
        if (data.HeightsAreFlat) data.ResetHeights(resolution); // nothing written: nothing to carry over
        else
        {
            var old = data.AllHeights();
            var heights = new ushort[resolution * resolution];
            Jobs.ParallelFor(0, resolution, z =>
            {
                for (var x = 0; x < resolution; x++)
                {
                    float fx = x / (float)(resolution - 1) * (oldResolution - 1), fz = z / (float)(resolution - 1) * (oldResolution - 1);
                    int ix = Math.Min((int)fx, oldResolution - 2), iz = Math.Min((int)fz, oldResolution - 2);
                    float ax = fx - ix, az = fz - iz;
                    float Of(int px, int pz) => old[pz * oldResolution + px];
                    var top = Of(ix, iz) * (1 - ax) + Of(ix + 1, iz) * ax;
                    var bottom = Of(ix, iz + 1) * (1 - ax) + Of(ix + 1, iz + 1) * ax;
                    heights[z * resolution + x] = (ushort)Math.Clamp(top * (1 - az) + bottom * az, 0, 65535);
                }
            });
            data.SetAllHeights(resolution, heights);
        }
        data.ResizePaint(Math.Clamp(Math.Max(16, resolution - 1), 1, TerrainData.MaxPaintResolution));
        Touch(heights: true);
    }

    /// <summary>Every grid point to one height (metres above the base).</summary>
    public void Flatten(float height)
    {
        Banks = null;
        Landscape = null;
        Data.FillHeights((ushort)Math.Clamp(height / MathF.Max(Size.Y, 1e-4f) * 65535f, 0, 65535));
        Touch(heights: true);
    }

    /// <summary>Hills made of fractal noise: <paramref name="scale"/> is how many bumps fit across, <paramref name="amplitude"/> how much of the height range they use (0..1).</summary>
    public void Generate(int seed, float scale = 3f, int octaves = 5, float amplitude = 0.6f, float baseLevel = 0.15f)
    {
        Banks = null;
        Landscape = null;
        var noise = new NoiseSource(seed); // every seed is its own world, not a shifted copy of one
        var size = _resolution;
        var heights = new ushort[size * size];
        octaves = Math.Clamp(octaves, 1, 8);
        Jobs.ParallelFor(0, size, z =>
        {
            for (var x = 0; x < size; x++)
            {
                var n = noise.Fbm(x / (float)(size - 1) * scale, z / (float)(size - 1) * scale, 0, octaves);
                var h = baseLevel + (n * 0.5f + 0.5f) * amplitude;
                heights[z * size + x] = (ushort)Math.Clamp(h * 65535f, 0, 65535);
            }
        });
        Data.SetAllHeights(size, heights);
        Touch(heights: true);
    }

    /// <summary>Sets the ground from an image's brightness (black low, white high), stretched over the whole terrain.</summary>
    public void ImportHeightmap(Texture image)
    {
        Banks = null;
        Landscape = null;
        var n = _resolution;
        var heights = new ushort[n * n];
        for (var z = 0; z < _resolution; z++)
            for (var x = 0; x < _resolution; x++)
            {
                var px = Math.Min((int)(x / (float)(_resolution - 1) * (image.Width - 1) + 0.5f), image.Width - 1);
                var pz = Math.Min((int)(z / (float)(_resolution - 1) * (image.Height - 1) + 0.5f), image.Height - 1);
                var i = (pz * image.Width + px) * 4;
                var brightness = (image.Pixels[i] * 0.299f + image.Pixels[i + 1] * 0.587f + image.Pixels[i + 2] * 0.114f) / 255f;
                heights[z * n + x] = (ushort)(brightness * 65535f);
            }
        Data.SetAllHeights(n, heights);
        Touch(heights: true);
    }

    /// <summary>
    /// Makes this terrain the land a simulation produced (see <see cref="TerrainSimulator"/>): its shape, its size and, when <paramref name="materials"/> is given,
    /// paint worked out from the simulation's masks (and the material set's layers, unless <paramref name="applyLayers"/> is off). Maps larger than
    /// <see cref="MaxResolution"/> points are sampled down.
    /// </summary>
    public void ApplySimulation(TerrainSimulationResult map, TerrainMaterialSet? materials = null, bool applyLayers = true)
    {
        var n = Math.Clamp(map.Resolution, 17, MaxResolution);
        var heights = new ushort[n * n];
        Jobs.ParallelFor(0, n, z =>
        {
            for (var x = 0; x < n; x++)
            {
                var h = n == map.Resolution ? map.Height.Data[z * n + x]
                    : map.Height.Sample(x / (float)(n - 1) * (map.Resolution - 1), z / (float)(n - 1) * (map.Resolution - 1));
                heights[z * n + x] = (ushort)Math.Clamp(MathF.Round(h * 65535f), 0, 65535);
            }
        });
        Size = map.Size;
        Banks = null;
        Landscape = map.Landscape;
        if (Landscape != null) ContinueBeyondEdges = true;
        Data.SetAllHeights(n, heights);

        var splatResolution = Math.Clamp(Math.Max(16, n - 1), 1, TerrainData.MaxPaintResolution);
        if (materials is { } set)
        {
            var count = applyLayers && set.Layers.Count > 0 ? Math.Clamp(set.Layers.Count, Layer, MaxLayers) : Data.LayerCount;
            Data.SetLayerCount(count);
            Data.ClearPaint(splatResolution);
            var groups = set.ToPaint(map, splatResolution, count);
            for (var g = 0; g < groups.Length; g++) Data.SetAllPaint(g, splatResolution, groups[g]);
            if (applyLayers && set.Layers.Count > 0)
            {
                var old = Layers;
                Layers = set.Layers.Take(MaxLayers).Select((l, i) => new TerrainLayer { Name = l.Name, Color = l.Color, Tiling = l.Tiling, NormalMap = i < old.Count ? old[i].NormalMap : l.NormalMap, SurfaceMap = i < old.Count ? old[i].SurfaceMap : l.SurfaceMap, HeightMap = i < old.Count ? old[i].HeightMap : l.HeightMap, Texture = i < old.Count ? old[i].Texture : l.Texture }).ToList();
            }
        }
        else Data.ClearPaint(splatResolution);
        Touch(heights: true);
    }

    /// <summary>
    /// Makes this terrain the big ground <see cref="TerrainDetailer"/> built: its size, its ground and (if it has paint) its paint and layers. One quick step on the main thread:
    /// the work was done on a background job. Without paint in <paramref name="detailed"/>, the paint already here is carried over, resampled.
    /// </summary>
    public void ApplyDetailed(TerrainDetailResult detailed)
    {
        var data = detailed.Data;
        if (detailed.Layers is null)
        {
            // Keep the existing paint, resampled to the new paint grid (and its layers).
            var old = Data;
            data.SetLayerCount(old.LayerCount);
            for (var g = 0; g < (old.LayerCount + 3) / 4; g++) data.SetAllPaint(g, data.PaintResolution, old.ReadPaintScaled(g, data.PaintResolution));
        }
        Size = detailed.Size;
        Banks = null;
        Landscape = detailed.Landscape;
        if (Landscape != null) ContinueBeyondEdges = true;
        if (detailed.Layers is { } layers)
        {
            var old = Layers;
            Layers = layers.Select((l, i) => new TerrainLayer { Name = l.Name, Color = l.Color, Tiling = l.Tiling, NormalMap = i < old.Count ? old[i].NormalMap : l.NormalMap, SurfaceMap = i < old.Count ? old[i].SurfaceMap : l.SurfaceMap, HeightMap = i < old.Count ? old[i].HeightMap : l.HeightMap, Texture = i < old.Count ? old[i].Texture : l.Texture }).ToList();
        }
        Data = data;
    }

    /// <summary>Tells the terrain that the grid points from (x0, z0) to (x1, z1) were written through <see cref="Data"/>, so only what's drawn and collided there is rebuilt.</summary>
    public void RegionEdited(int x0, int z0, int x1, int z1) => MarkDirty(x0, z0, x1, z1);

    /// <summary>Sets one grid point's height (metres above the base). For scripts building ground by hand; call <see cref="Refresh"/> after many.</summary>
    public void SetHeightAtGrid(int x, int z, float height)
    {
        if (x < 0 || z < 0 || x >= _resolution || z >= _resolution) return;
        Data.SetHeight(x, z, (ushort)Math.Clamp(height / MathF.Max(Size.Y, 1e-4f) * 65535f, 0, 65535));
    }

    /// <summary>Tells the terrain its grid was changed with <see cref="SetHeightAtGrid"/>.</summary>
    public void Refresh() => Touch(heights: true);

    /// <summary>
    /// Paints the whole terrain by its shape: layer 3 (sand) below <paramref name="sandBelow"/> of its height range, layer 4 (snow) above
    /// <paramref name="snowAbove"/>, layer 2 (rock) where it's steeper than <paramref name="rockSlope"/> degrees, and layer 1 (grass) elsewhere. Edges blend.
    /// </summary>
    public void AutoPaint(float sandBelow = 0.12f, float snowAbove = 0.7f, float rockSlope = 35f)
    {
        var n = _splatResolution;
        var splat = new byte[n * n * 4];
        Jobs.ParallelFor(0, n, z =>
        {
            Span<float> weights = stackalloc float[4];
            for (var x = 0; x < n; x++)
            {
                float u = (x + 0.5f) / n, v = (z + 0.5f) / n;
                var local = new Vector3((u - 0.5f) * Size.X, 0, (v - 0.5f) * Size.Z);
                var height = HeightAtLocal(local.X, local.Z) / MathF.Max(Size.Y, 1e-4f);
                var slope = float.RadiansToDegrees(MathF.Acos(Math.Clamp(LocalNormal(local.X, local.Z).Y, -1, 1)));
                var sand = 1 - Smooth(sandBelow - 0.04f, sandBelow + 0.04f, height);
                var snow = Smooth(snowAbove - 0.05f, snowAbove + 0.05f, height);
                var rock = Smooth(rockSlope - 6, rockSlope + 6, slope);
                weights[0] = (1 - sand) * (1 - snow) * (1 - rock);
                weights[1] = rock;
                weights[2] = sand * (1 - rock);
                weights[3] = snow * (1 - rock);
                var total = weights[0] + weights[1] + weights[2] + weights[3];
                var i = (z * n + x) * 4;
                for (var c = 0; c < 4; c++) splat[i + c] = (byte)Math.Clamp(MathF.Round(weights[c] / total * 255), 0, 255);
            }
        });
        Data.ClearPaint(n); // layers past the fourth start empty
        Data.SetAllPaint(0, n, splat);
        Edits++;
        _version++;
        static float Smooth(float a, float b, float t)
        {
            var f = Math.Clamp((t - a) / (b - a), 0, 1);
            return f * f * (3 - 2 * f);
        }
    }

    /// <summary>The weights of the four layers (0..1) at a world point.</summary>
    public Vector4 LayerWeightsAt(Vector3 world)
    {
        if (!ToLocal(world, out var l)) return Vector4.Zero;
        return LayerWeightsAtLocal(l.X, l.Z);
    }

    /// <summary>The weights of the four layers (0..1) at a point in the terrain's own space (x and z from the middle of its footprint).</summary>
    public Vector4 LayerWeightsAtLocal(float x, float z)
    {
        var ix = Math.Clamp((int)((x / Size.X + 0.5f) * _splatResolution), 0, _splatResolution - 1);
        var iz = Math.Clamp((int)((z / Size.Z + 0.5f) * _splatResolution), 0, _splatResolution - 1);
        Span<byte> weights = stackalloc byte[4];
        Data.GetWeights(ix, iz, weights);
        return new Vector4(weights[0], weights[1], weights[2], weights[3]) / 255f;
    }

    /// <summary>How strongly a brush acts at <paramref name="distance"/> (0 at the centre, 1 at the edge): full out to <paramref name="hardness"/>, then a smooth fade to nothing.</summary>
    public static float BrushFalloff(float distance, float hardness)
    {
        hardness = Math.Clamp(hardness, 0, 0.99f);
        if (distance >= 1) return 0;
        if (distance <= hardness) return 1;
        var f = (distance - hardness) / (1 - hardness);
        return 1 - f * f * (3 - 2 * f);
    }

    /// <summary>How much of the ground each layer covers (fractions that add up to 1; at least four entries).</summary>
    public float[] Coverage()
    {
        var count = Math.Max(Layer, Data.LayerCount);
        var totals = new double[count];
        var cells = _splatResolution * _splatResolution;
        for (var group = 0; group * 4 < Data.LayerCount; group++)
        {
            var paint = Data.AllPaint(group);
            for (var i = 0; i < cells; i++)
                for (var c = 0; c < 4 && group * 4 + c < count; c++) totals[group * 4 + c] += paint[i * 4 + c];
        }
        var sum = totals.Sum();
        if (sum <= 0) { var none = new float[count]; none[0] = 1; return none; }
        return totals.Select(t => (float)(t / sum)).ToArray();
    }

    /// <summary>Every layer's weight (0..1) at a point in the terrain's own space; returns how many layers it filled in.</summary>
    public int WeightsAtLocal(float x, float z, Span<float> weights)
    {
        var ix = Math.Clamp((int)((x / Size.X + 0.5f) * _splatResolution), 0, _splatResolution - 1);
        var iz = Math.Clamp((int)((z / Size.Z + 0.5f) * _splatResolution), 0, _splatResolution - 1);
        Span<byte> stored = stackalloc byte[MaxLayers];
        Data.GetWeights(ix, iz, stored);
        var count = Math.Min(Data.LayerCount, weights.Length);
        for (var i = 0; i < count; i++) weights[i] = stored[i] / 255f;
        return count;
    }

    // One wobble for every kind of plant, so that where one gives way to another they still meet.
    static readonly NoiseSource EdgeWobble = new(7);
    const float WobbleTexels = 1.3f;

    /// <summary>
    /// How much of each layer is painted at a place, for things that grow there: eased from one texel to the next, and its edges wandering a little. Read texel by texel
    /// (<see cref="WeightsAtLocal"/>) the plants would stop along the map's squares, a couple of metres across on a big land.
    /// </summary>
    public int GrowingWeightsAtLocal(float x, float z, Span<float> weights)
    {
        var n = _splatResolution;
        float u = (x / Size.X + .5f) * n - .5f, v = (z / Size.Z + .5f) * n - .5f;
        u += WobbleTexels * (.7f * EdgeWobble.Perlin(u * .31f + 3.1f, v * .31f - 8.7f) + .5f * EdgeWobble.Perlin(u * .9f - 21.9f, v * .9f + 4.3f));
        v += WobbleTexels * (.7f * EdgeWobble.Perlin(u * .31f - 47.3f, v * .31f + 15.9f) + .5f * EdgeWobble.Perlin(u * .9f + 33.7f, v * .9f - 29.1f));
        (u, v) = (Math.Clamp(u, 0, n - 1), Math.Clamp(v, 0, n - 1));
        int i = Math.Min((int)u, Math.Max(n - 2, 0)), j = Math.Min((int)v, Math.Max(n - 2, 0));
        float fu = u - i, fv = v - j;
        Span<byte> stored = stackalloc byte[MaxLayers];
        var count = Math.Min(Data.LayerCount, weights.Length);
        weights[..count].Clear();
        for (var k = 0; k < 4; k++)
        {
            var share = ((k & 1) == 0 ? 1 - fu : fu) * (k < 2 ? 1 - fv : fv);
            if (share <= 0) continue;
            Data.GetWeights(Math.Min(i + (k & 1), n - 1), Math.Min(j + (k >> 1), n - 1), stored);
            for (var l = 0; l < count; l++) weights[l] += stored[l] * share / 255f;
        }
        return count;
    }

    /// <summary>Whether <see cref="GrowingWeightsAtLocal"/> can find any of a layer in a rectangle: false only when there is certainly none.</summary>
    internal bool GrowsLayerIn(int layer, Vector2 low, Vector2 high)
    {
        if (layer < 0 || layer >= Data.LayerCount) return false;
        var n = _splatResolution;
        const float Beyond = WobbleTexels * 1.2f + 1;
        int Texel(float at, float size, float more) => Math.Clamp((int)MathF.Floor((at / size + .5f) * n - .5f + more), 0, n - 1);
        int x0 = Texel(low.X, Size.X, -Beyond), x1 = Texel(high.X, Size.X, Beyond + 1), z0 = Texel(low.Y, Size.Z, -Beyond), z1 = Texel(high.Y, Size.Z, Beyond + 1);
        if ((x1 - x0) * (z1 - z0) > 1600) return true;       // a fine map: looking costs as much as growing
        Span<byte> stored = stackalloc byte[MaxLayers];
        for (var z = z0; z <= z1; z++)
            for (var x = x0; x <= x1; x++)
            {
                Data.GetWeights(x, z, stored);
                if (stored[layer] > 0) return true;
            }
        return false;
    }

    /// <summary>Changes how many layers the terrain has (1 to 16): new ones start empty and look grey, dropped ones stop contributing.</summary>
    public void SetLayerCount(int count)
    {
        count = Math.Clamp(count, 1, MaxLayers);
        Data.SetLayerCount(count);
        while (Layers.Count > count) Layers.RemoveAt(Layers.Count - 1);
        while (Layers.Count < count) Layers.Add(new TerrainLayer { Name = $"Layer {Layers.Count + 1}", Color = new Vector4(0.55f, 0.55f, 0.55f, 1) });
        Touch(heights: false);
    }

    /// <summary>True when the terrain has more layers than the four-layer Terrain shader draws, so the TerrainLayers shader is used.</summary>
    [JsonIgnore, Hide] public bool UsesLayerAtlas => Layers.Count > Layer || Data.LayerCount > Layer;

    /// <summary>
    /// Applies a brush at a world position for <paramref name="seconds"/> (call each frame while the mouse is down).
    /// <paramref name="strength"/> 0..1; <paramref name="hardness"/> how much of the radius is at full strength (the rest fades out).
    /// For Flatten, <paramref name="target"/> is the height to flatten to (metres above the base); for Paint, <paramref name="layer"/> is 0..3.
    /// </summary>
    public void Brush(TerrainTool tool, Vector3 world, float radius, float strength, float hardness, float seconds, int layer = 0, float? target = null)
    {
        if (!ToLocal(world, out var center) || radius <= 0 || seconds <= 0) return;
        Matrix4x4.Decompose(World, out var scale, out _, out _);
        var localRadius = radius / MathF.Max(MathF.Max(MathF.Abs(scale.X), MathF.Abs(scale.Z)), 1e-4f);
        strength = Math.Clamp(strength, 0, 1);
        hardness = Math.Clamp(hardness, 0, 0.99f);

        float Weight(float dx, float dz) => BrushFalloff(MathF.Sqrt(dx * dx + dz * dz) / localRadius, hardness);

        if (tool == TerrainTool.Paint)
        {
            PaintBrush(center, localRadius, strength, seconds, Math.Clamp(layer, 0, Data.LayerCount - 1), Weight);
            return;
        }

        var cell = CellSize;
        int x0 = Math.Max(0, (int)MathF.Floor((center.X - localRadius) / cell.X + (_resolution - 1) / 2f));
        int x1 = Math.Min(_resolution - 1, (int)MathF.Ceiling((center.X + localRadius) / cell.X + (_resolution - 1) / 2f));
        int z0 = Math.Max(0, (int)MathF.Floor((center.Z - localRadius) / cell.Y + (_resolution - 1) / 2f));
        int z1 = Math.Min(_resolution - 1, (int)MathF.Ceiling((center.Z + localRadius) / cell.Y + (_resolution - 1) / 2f));
        if (x1 < x0 || z1 < z0) return;

        // Work on a copy of the rectangle the brush reaches (with a one-point margin for Smooth to read), then write it back.
        int width = x1 - x0 + 1, rows = z1 - z0 + 1;
        var region = new ushort[width * rows];
        Data.ReadHeights(x0, z0, width, rows, region);
        var around = new ushort[(width + 2) * (rows + 2)];
        if (tool == TerrainTool.Smooth) Data.ReadHeights(x0 - 1, z0 - 1, width + 2, rows + 2, around);
        var rate = strength * seconds * 65535f;
        for (var z = z0; z <= z1; z++)
            for (var x = x0; x <= x1; x++)
            {
                var w = Weight((x - (_resolution - 1) / 2f) * cell.X - center.X, (z - (_resolution - 1) / 2f) * cell.Y - center.Z);
                if (w <= 0) continue;
                var i = (z - z0) * width + (x - x0);
                float h = region[i];
                switch (tool)
                {
                    case TerrainTool.Raise: h += rate * w * 0.25f; break;
                    case TerrainTool.Lower: h -= rate * w * 0.25f; break;
                    case TerrainTool.Flatten:
                    {
                        var goal = (target ?? HeightAtLocal(center.X, center.Z)) / MathF.Max(Size.Y, 1e-4f) * 65535f;
                        h += (goal - h) * Math.Min(1, w * strength * seconds * 8);
                        break;
                    }
                    case TerrainTool.Smooth:
                    {
                        float sum = 0;
                        var count = 0;
                        for (var dz = -1; dz <= 1; dz++)
                            for (var dx = -1; dx <= 1; dx++)
                            {
                                sum += around[(z - z0 + 1 + dz) * (width + 2) + (x - x0 + 1 + dx)];
                                count++;
                            }
                        h += (sum / count - h) * Math.Min(1, w * strength * seconds * 10);
                        break;
                    }
                }
                region[i] = (ushort)Math.Clamp(h, 0, 65535);
            }
        Data.WriteHeights(x0, z0, width, rows, region);
        MarkDirty(x0, z0, x1, z1);
    }

    void MarkDirty(int x0, int z0, int x1, int z1)
    {
        Edits++;
        _version++;
        _heightVersion++;
        // A chunk's normals look one point past its edge, so neighbours of an edited point are redrawn too.
        int cx0 = Math.Max(0, (x0 - 1) / ChunkCells), cx1 = Math.Min(ChunksAcross - 1, (x1 + 1) / ChunkCells);
        int cz0 = Math.Max(0, (z0 - 1) / ChunkCells), cz1 = Math.Min(ChunksAcross - 1, (z1 + 1) / ChunkCells);
        if (_chunkVersions.Length != ChunksAcross * ChunksAcross) _chunkVersions = new int[ChunksAcross * ChunksAcross];
        for (var cz = cz0; cz <= cz1; cz++)
            for (var cx = cx0; cx <= cx1; cx++) _chunkVersions[cz * ChunksAcross + cx]++;
        List<(int, int, int)>? stale = null;
        foreach (var key in _meshes.Keys)
        {
            var (level, nx, nz) = key;
            if (nx << level > cx1 || (nx + 1 << level) - 1 < cx0 || nz << level > cz1 || (nz + 1 << level) - 1 < cz0) continue;
            (stale ??= []).Add(key);
        }
        if (stale is not null) foreach (var key in stale) _meshes.Remove(key);
    }

    void PaintBrush(Vector3 center, float localRadius, float strength, float seconds, int layer, Func<float, float, float> weight)
    {
        var n = _splatResolution;
        float cellX = Size.X / n, cellZ = Size.Z / n;
        int x0 = Math.Max(0, (int)MathF.Floor((center.X - localRadius) / cellX + n / 2f)), x1 = Math.Min(n - 1, (int)MathF.Ceiling((center.X + localRadius) / cellX + n / 2f));
        int z0 = Math.Max(0, (int)MathF.Floor((center.Z - localRadius) / cellZ + n / 2f)), z1 = Math.Min(n - 1, (int)MathF.Ceiling((center.Z + localRadius) / cellZ + n / 2f));
        var data = Data;
        var layers = data.LayerCount;
        Span<float> weights = stackalloc float[TerrainData.MaxLayers];
        Span<byte> stored = stackalloc byte[TerrainData.MaxLayers];
        for (var z = z0; z <= z1; z++)
            for (var x = x0; x <= x1; x++)
            {
                var w = weight((x + 0.5f - n / 2f) * cellX - center.X, (z + 0.5f - n / 2f) * cellZ - center.Z);
                if (w <= 0) continue;
                data.GetWeights(x, z, stored);
                var total = 0f;
                for (var c = 0; c < layers; c++) { weights[c] = stored[c]; total += weights[c]; }
                var add = Math.Min(255f - weights[layer], 255f * strength * w * seconds * 3f);
                if (add <= 0) continue;
                var others = total - weights[layer];
                weights[layer] += add;
                if (others > 1e-3f)
                    for (var c = 0; c < layers; c++)
                        if (c != layer) weights[c] *= Math.Max(0, others - add) / others;
                for (var c = 0; c < layers; c++) stored[c] = (byte)Math.Clamp(MathF.Round(weights[c]), 0, 255);
                data.SetWeights(x, z, stored[..layers]);
            }
        Edits++;
        _version++;
    }

    // ---------------------------------------------------------------- paint map as an image

    /// <summary>The paint map is shown to the shader as one picture, at most this many texels a side (bigger maps are sampled down until tiled drawing).</summary>
    public const int PaintPictureLimit = 1024;

    sealed class PaintImage(int group)
    {
        public Texture? Texture;
        public readonly string Key = $"terrain:{Guid.NewGuid():N}";
        public int BuiltAt = -1;

        public void Update(TerrainData data, int version)
        {
            var size = Math.Min(data.PaintResolution, PaintPictureLimit);
            var pixels = data.PaintResolution <= PaintPictureLimit ? data.AllPaint(group) : data.ReadPaintScaled(group, size);
            if (Texture is null || Texture.Width != size)
            {
                Texture = new Texture("terrain paint", size, size, pixels);
                Textures.AddEmbedded(Key, Texture);
            }
            else
            {
                Buffer.BlockCopy(pixels, 0, Texture.Pixels, 0, pixels.Length);
                Texture.Touch();
            }
            BuiltAt = version;
        }
    }

    readonly List<PaintImage> _paints = [];

    /// <summary>The paint map as a texture key the renderer's shader can use (red, green, blue and alpha are the first four layers). Rebuilt when the paint changed.</summary>
    public string PaintTexture => PaintTextureFor(0);

    /// <summary>One paint map (four layers: group 0 is layers 1 to 4, group 1 is 5 to 8, ...) as a texture key. Rebuilt when the paint changed.</summary>
    public string PaintTextureFor(int group)
    {
        group = Math.Clamp(group, 0, (Data.LayerCount - 1) / 4);
        while (_paints.Count <= group) _paints.Add(new PaintImage(_paints.Count));
        var image = _paints[group];
        if (image.Texture is null || image.BuiltAt != _version) image.Update(Data, _version);
        return image.Key;
    }

    string? _atlasKey, _atlasSignature;
    Texture? _atlas;

    /// <summary>The layers packed into one picture (see <see cref="TerrainLayerAtlas"/>) as a texture key, rebuilt when a layer's look changes.</summary>
    public string LayerAtlasTexture
    {
        get
        {
            var signature = TerrainLayerAtlas.Signature(Layers);
            if (_atlas is null || _atlasSignature != signature)
            {
                var pixels = TerrainLayerAtlas.Build(Layers);
                if (_atlas is null)
                {
                    _atlas = new Texture("terrain layers", TerrainLayerAtlas.Size, TerrainLayerAtlas.Size, pixels);
                    _atlasKey = $"terrain:{Guid.NewGuid():N}";
                    Textures.AddEmbedded(_atlasKey, _atlas);
                }
                else
                {
                    Buffer.BlockCopy(pixels, 0, _atlas.Pixels, 0, pixels.Length);
                    _atlas.Touch();
                }
                _atlasSignature = signature;
            }
            return _atlasKey!;
        }
    }

    /// <summary>Metres per repeat of each layer, four to a vector (layers 1 to 4 in the first), for the TerrainLayers shader.</summary>
    public Vector4[] LayerTilings()
    {
        var tilings = new Vector4[4];
        for (var group = 0; group < 4; group++)
        {
            Span<float> t = [4, 4, 4, 4];
            for (var c = 0; c < 4; c++)
                if (group * 4 + c < Layers.Count) t[c] = MathF.Max(Layers[group * 4 + c].Tiling, 0.05f);
            tilings[group] = new Vector4(t[0], t[1], t[2], t[3]);
        }
        return tilings;
    }

    // ---------------------------------------------------------------- meshes

    readonly Dictionary<(int Level, int X, int Z), (Mesh Mesh, long Used)> _meshes = [];
    long _selections;

    /// <summary>
    /// A square of ground drawn as one mesh: <c>Level</c> 0 is one chunk (32 cells) at full detail, level 1 is 2 × 2 chunks with the same
    /// number of triangles (every second point), level 2 is 4 × 4, and so on. Far ground is a few big coarse nodes, near ground many fine ones.
    /// </summary>
    public readonly record struct TerrainNode(int Level, int X, int Z);

    /// <summary>The level of the single node that covers the whole terrain.</summary>
    [JsonIgnore, Hide]
    public int TopLevel
    {
        get
        {
            var level = 0;
            while (1 << level < ChunksAcross) level++;
            return level;
        }
    }

    /// <summary>A node's box in the terrain's own space (clipped to the footprint; the height range is the whole terrain's).</summary>
    public (Vector3 Min, Vector3 Max) NodeBounds(TerrainNode node)
    {
        var cell = CellSize;
        var span = ChunkCells << node.Level;
        float half = (_resolution - 1) / 2f;
        float x0 = (node.X * span - half) * cell.X, x1 = (Math.Min((node.X + 1) * span, _resolution - 1) - half) * cell.X;
        float z0 = (node.Z * span - half) * cell.Y, z1 = (Math.Min((node.Z + 1) * span, _resolution - 1) - half) * cell.Y;
        return (new Vector3(x0, 0, z0), new Vector3(x1, Size.Y, z1));
    }

    /// <summary>
    /// Chooses the nodes to draw from a camera position (in the terrain's space): a node splits into its four children while the camera
    /// is within <see cref="DetailDistance"/> / 2 of its widths, so detail halves with each ring outwards. Nodes beyond
    /// <paramref name="maxDistance"/> or failing <paramref name="visible"/> (given a node's box) are skipped, and none finer than
    /// <paramref name="minLevel"/> are chosen. With <see cref="DetailDistance"/> 0 every node is a chunk at full detail.
    /// </summary>
    public void SelectNodes(Vector3 camera, List<TerrainNode> nodes, Func<Vector3, Vector3, bool>? visible = null, int minLevel = 0, float maxDistance = 0)
    {
        _selections++;
        if (_meshes.Count > 2500) TrimMeshes();
        Collect(camera, nodes, visible, minLevel, maxDistance);
    }

    // Ground out of view, built ahead on a worker one node at a time, so that turning the camera finds it ready
    // instead of building it all in that frame (Hillside: tens of milliseconds on a quarter turn).
    Task<Mesh>? _ahead;
    (int Level, int X, int Z) _aheadKey;
    int _aheadVersion;
    readonly List<TerrainNode> _around = [];

    /// <summary>
    /// Builds ahead, on a worker thread, the nodes <see cref="SelectNodes"/> would pick around <paramref name="camera"/> in every direction that aren't built
    /// yet: the nearest first, one at a time. Each is kept when done, unless the ground changed meanwhile. Call once a frame after drawing.
    /// Returns whether a node is being built.
    /// </summary>
    public bool PrepareAround(Vector3 camera, int minLevel = 0, float maxDistance = 0)
    {
        AcceptPrepared();
        if (_ahead is not null) return true;
        _around.Clear();
        Collect(camera, _around, null, minLevel, maxDistance);
        TerrainNode? nearest = null;
        var best = float.MaxValue;
        foreach (var node in _around)
        {
            if (_meshes.ContainsKey((node.Level, node.X, node.Z))) continue;
            var (min, max) = NodeBounds(node);
            var d = Vector3.DistanceSquared(Vector3.Clamp(camera, min, max), camera);
            if (d < best) (best, nearest) = (d, node);
        }
        if (nearest is not { } next) return false;
        (_aheadKey, _aheadVersion) = ((next.Level, next.X, next.Z), _version);
        _ahead = Task.Run(() => BuildNode(next));
        return true;
    }

    /// <summary>
    /// Builds those of these nodes that aren't built yet on several cores at once, so moving fast onto new ground doesn't build them one after another in the frame that draws them
    /// (<see cref="NodeMesh"/> would). The caller waits.
    /// </summary>
    public void BuildNodes(IReadOnlyList<TerrainNode> nodes)
    {
        AcceptPrepared();
        List<TerrainNode>? missing = null;
        foreach (var node in nodes)
            if (!IsBuilt(node)) (missing ??= []).Add(node);
        if (missing is not { Count: > 1 }) return;          // (one is as quick here)
        using var timing = Profiler.Scope("Terrain: build tiles");
        var made = new Mesh[missing.Count];
        Parallel.For(0, made.Length, i => made[i] = BuildNode(missing[i]));
        for (var i = 0; i < made.Length; i++) _meshes[(missing[i].Level, missing[i].X, missing[i].Z)] = (made[i], _selections);
    }

    internal bool IsBuilt(TerrainNode node) => _meshes.ContainsKey((node.Level, node.X, node.Z));

    void Collect(Vector3 camera, List<TerrainNode> nodes, Func<Vector3, Vector3, bool>? visible, int minLevel, float maxDistance)
    {
        var across = ChunksAcross;
        var width = ChunkCells * MathF.Max(CellSize.X, CellSize.Y);
        var ratio = DetailDistance / 2;

        void Visit(TerrainNode node)
        {
            var (min, max) = NodeBounds(node);
            var d = new Vector3(MathF.Max(MathF.Max(min.X - camera.X, camera.X - max.X), 0), MathF.Max(MathF.Max(min.Y - camera.Y, camera.Y - max.Y), 0), MathF.Max(MathF.Max(min.Z - camera.Z, camera.Z - max.Z), 0)).Length();
            if (maxDistance > 0 && d > maxDistance) return;
            if (visible is not null && !visible(min, max)) return;
            if (node.Level > minLevel && (DetailDistance <= 0 || d < ratio * width * (1 << node.Level)))
            {
                int cx = node.X * 2, cz = node.Z * 2, level = node.Level - 1;
                for (var j = 0; j < 2; j++)
                    for (var i = 0; i < 2; i++)
                        if (cx + i << level < across && cz + j << level < across) Visit(new TerrainNode(level, cx + i, cz + j));
                return;
            }
            nodes.Add(node);
        }
        Visit(new TerrainNode(TopLevel, 0, 0));
    }

    Vector2 _prefetchedAt = new(float.NaN);

    /// <summary>
    /// Starts loading the tiles around a camera position (in the terrain's space) so ground that is about to be drawn isn't read from disk
    /// on the frame it's needed, and lets go of far tiles when memory is over its limit. Does nothing until the camera has moved a good way.
    /// </summary>
    public void PrefetchAround(Vector3 camera, float radius)
    {
        if (!UsesFiles || radius <= 0) return;
        if (!float.IsNaN(_prefetchedAt.X) && Vector2.Distance(_prefetchedAt, new Vector2(camera.X, camera.Z)) < radius * 0.25f) return;
        _prefetchedAt = new Vector2(camera.X, camera.Z);
        var cell = CellSize;
        var half = (_resolution - 1) / 2f;
        int x0 = (int)MathF.Floor((camera.X - radius) / cell.X + half), x1 = (int)MathF.Ceiling((camera.X + radius) / cell.X + half);
        int z0 = (int)MathF.Floor((camera.Z - radius) / cell.Y + half), z1 = (int)MathF.Ceiling((camera.Z + radius) / cell.Y + half);
        Data.Trim();
        Data.Prefetch(x0, z0, x1, z1);
    }

    void TrimMeshes()
    {
        var old = _meshes.Where(m => m.Value.Used < _selections - 64).Select(m => m.Key).ToList();
        foreach (var key in old) _meshes.Remove(key);
    }

    /// <summary>The chunk at (<paramref name="cx"/>, <paramref name="cz"/>) at full detail.</summary>
    public Mesh ChunkMesh(int cx, int cz) => NodeMesh(new TerrainNode(0, cx, cz));

    // A worker can finish between the previous draw's PrepareAround and this
    // lookup. Publish before a cache miss causes a second synchronous build.
    void AcceptPrepared()
    {
        if (_ahead is { IsCompleted: true } done)
        {
            if (done.IsCompletedSuccessfully && _aheadVersion == _version && !_meshes.ContainsKey(_aheadKey)) _meshes[_aheadKey] = (done.Result, _selections);
            else _ = done.Exception;   // (the ground changed while it was built: dropped)
            _ahead = null;
        }
    }

    internal Task<Mesh>? PendingTile => _ahead;

    /// <summary>A node's ground as a mesh, rebuilt only when the ground under it changed. Skirts hang from its edges so neighbours at other levels leave no cracks.</summary>
    public Mesh NodeMesh(TerrainNode node)
    {
        var key = (node.Level, node.X, node.Z);
        if (_ahead!=null) AcceptPrepared();
        if (_meshes.TryGetValue(key, out var cached))
        {
            _meshes[key] = (cached.Mesh, _selections);
            return cached.Mesh;
        }
        using var timing=Profiler.Scope("Terrain: build local tile");
        var mesh = BuildNode(node);
        _meshes[key] = (mesh, _selections);
        return mesh;
    }

    Mesh BuildNode(TerrainNode node)
    {
        var stride = 1 << node.Level;
        var cells = ChunkCells;
        var n = cells + 1;
        var cell = CellSize;
        var gx0 = node.X * cells * stride;
        var gz0 = node.Z * cells * stride;
        var last = _resolution - 1;
        var skirt = Size.Y * 0.03f + MathF.Min(MathF.Max(cell.X, cell.Y) * 2 * stride, Size.Y * 0.25f);

        var positions = new List<Vector3>(n * n + 4 * n);
        var normals = new List<Vector3>(n * n + 4 * n);
        var uvs = new List<Vector2>(n * n + 4 * n);
        for (var j = 0; j < n; j++)
            for (var i = 0; i < n; i++)
            {
                int gx = Math.Min(gx0 + i * stride, last), gz = Math.Min(gz0 + j * stride, last);
                var x = (gx - last / 2f) * cell.X;
                var z = (gz - last / 2f) * cell.Y;
                positions.Add(new Vector3(x, HeightAtGrid(gx, gz), z));
                normals.Add(GridNormal(gx, gz));
                uvs.Add(new Vector2(gx / (float)last, gz / (float)last));
            }
        var indices = new List<uint>(cells * cells * 6 + cells * 24);
        for (var j = 0; j < cells; j++)
            for (var i = 0; i < cells; i++)
            {
                uint v00 = (uint)(j * n + i), v10 = v00 + 1, v01 = (uint)((j + 1) * n + i), v11 = v01 + 1;
                indices.AddRange([v00, v01, v11, v00, v11, v10]);
            }

        // Skirts: a copy of each edge vertex pushed down, joined by outward-facing quads.
        uint Drop(uint v)
        {
            positions.Add(positions[(int)v] - new Vector3(0, skirt, 0));
            normals.Add(normals[(int)v]);
            uvs.Add(uvs[(int)v]);
            return (uint)(positions.Count - 1);
        }
        void Edge(uint a, uint b, bool flip)
        {
            uint a2 = Drop(a), b2 = Drop(b);
            if (!flip) indices.AddRange([a, b, b2, a, b2, a2]);
            else indices.AddRange([b, a, a2, b, a2, b2]);
        }
        for (var i = 0; i < cells; i++)
        {
            Edge((uint)i, (uint)(i + 1), flip: false);                                                    // z = 0 (faces −Z)
            Edge((uint)(cells * n + i), (uint)(cells * n + i + 1), flip: true);                           // far z (faces +Z)
            Edge((uint)(i * n), (uint)((i + 1) * n), flip: true);                                         // x = 0 (faces −X)
            Edge((uint)(i * n + cells), (uint)((i + 1) * n + cells), flip: false);                        // far x (faces +X)
        }
        return new Mesh($"Terrain {node.X},{node.Z} x{stride}", [.. positions], [.. normals], [.. indices], [.. uvs]);
    }

    Vector3 GridNormal(int x, int z)
    {
        var cell = CellSize;
        float L = HeightAtGrid(x - 1, z), R = HeightAtGrid(x + 1, z), D = HeightAtGrid(x, z - 1), U = HeightAtGrid(x, z + 1);
        float sx = x == 0 || x == _resolution - 1 ? 1 : 2, sz = z == 0 || z == _resolution - 1 ? 1 : 2;
        return Vector3.Normalize(new Vector3(-(R - L) / (sx * cell.X), 1, -(U - D) / (sz * cell.Y)));
    }

    // ---------------------------------------------------------------- collision tiles

    /// <summary>Samples in a side of a collision tile: a chunk's 32 cells.</summary>
    public const int TileSamples = ChunkCells + 1;

    /// <summary>
    /// The heights (metres above the base, row by row) of chunk (<paramref name="cx"/>, <paramref name="cz"/>)'s <see cref="TileSamples"/> squared
    /// points, for a physics heightfield. Points beyond the terrain's edge (in a last chunk that isn't full) are <paramref name="outside"/>.
    /// </summary>
    internal void TileHeights(int cx, int cz, float[] samples, float outside)
    {
        int gx0 = cx * ChunkCells, gz0 = cz * ChunkCells;
        for (var j = 0; j < TileSamples; j++)
            for (var i = 0; i < TileSamples; i++)
            {
                int gx = gx0 + i, gz = gz0 + j;
                samples[j * TileSamples + i] = gx < _resolution && gz < _resolution ? HeightAtGrid(gx, gz) : outside;
            }
    }

    /// <summary>The terrain-space position of a chunk's first sample (its minimum corner).</summary>
    internal Vector2 TileOrigin(int cx, int cz)
    {
        var cell = CellSize;
        var half = (_resolution - 1) / 2f;
        return new Vector2((cx * ChunkCells - half) * cell.X, (cz * ChunkCells - half) * cell.Y);
    }

    /// <summary>The chunks whose ground a box (in the terrain's space) could touch, or false if it is wholly outside the footprint.</summary>
    internal bool ChunksTouching(Vector3 min, Vector3 max, out int cx0, out int cz0, out int cx1, out int cz1)
    {
        var cell = CellSize;
        var half = (_resolution - 1) / 2f;
        cx0 = (int)MathF.Floor((min.X / cell.X + half) / ChunkCells);
        cx1 = (int)MathF.Floor((max.X / cell.X + half) / ChunkCells);
        cz0 = (int)MathF.Floor((min.Z / cell.Y + half) / ChunkCells);
        cz1 = (int)MathF.Floor((max.Z / cell.Y + half) / ChunkCells);
        if (cx1 < 0 || cz1 < 0 || cx0 >= ChunksAcross || cz0 >= ChunksAcross) return false;
        (cx0, cz0, cx1, cz1) = (Math.Max(cx0, 0), Math.Max(cz0, 0), Math.Min(cx1, ChunksAcross - 1), Math.Min(cz1, ChunksAcross - 1));
        return true;
    }

    // ---------------------------------------------------------------- navigation

    /// <summary>
    /// The ground inside a box (in the terrain's space) as triangles, for baking a navigation mesh, at the terrain's own resolution (every cell, however big the
    /// map; only if the box holds more than <paramref name="maxTriangles"/> are points skipped evenly). Cells that touch the box at all are included. Heights are
    /// read a rectangle at a time, so tiles outside the box are never loaded.
    /// </summary>
    internal (Vector3 A, Vector3 B, Vector3 C)[] NavTriangles(Vector3 min, Vector3 max, int maxTriangles = 2_000_000)
    {
        var cell = CellSize;
        var half = (_resolution - 1) / 2f;
        int x0 = Math.Clamp((int)MathF.Floor(min.X / cell.X + half), 0, _resolution - 1), x1 = Math.Clamp((int)MathF.Ceiling(max.X / cell.X + half), 0, _resolution - 1);
        int z0 = Math.Clamp((int)MathF.Floor(min.Z / cell.Y + half), 0, _resolution - 1), z1 = Math.Clamp((int)MathF.Ceiling(max.Z / cell.Y + half), 0, _resolution - 1);
        if (max.X < -Size.X / 2 || min.X > Size.X / 2 || max.Z < -Size.Z / 2 || min.Z > Size.Z / 2 || x1 <= x0 || z1 <= z0) return [];

        var cells = (long)(x1 - x0) * (z1 - z0);
        var step = cells * 2 > maxTriangles ? (int)Math.Ceiling(Math.Sqrt(cells * 2.0 / maxTriangles)) : 1;
        int nx = (x1 - x0 + step - 1) / step, nz = (z1 - z0 + step - 1) / step;

        // Read the rectangle once; point (i, j) of the triangles is grid point (x0 + i * step, z0 + j * step), clamped to the edge.
        int width = x1 - x0 + 1, rows = z1 - z0 + 1;
        var raw = new ushort[width * rows];
        Data.ReadHeights(x0, z0, width, rows, raw);
        Vector3 P(int i, int j)
        {
            int gx = Math.Min(x0 + i * step, x1), gz = Math.Min(z0 + j * step, z1);
            return new Vector3((gx - half) * cell.X, Metres(raw[(gz - z0) * width + gx - x0]), (gz - half) * cell.Y);
        }
        var triangles = new (Vector3, Vector3, Vector3)[nx * nz * 2];
        var k = 0;
        for (var j = 0; j < nz; j++)
            for (var i = 0; i < nx; i++)
            {
                triangles[k++] = (P(i, j), P(i, j + 1), P(i + 1, j + 1));
                triangles[k++] = (P(i, j), P(i + 1, j + 1), P(i + 1, j));
            }
        return triangles;
    }

    // ---------------------------------------------------------------- collision

    /// <summary>The ground as triangles in the terrain's space, for physics.</summary>
    internal (Vector3 A, Vector3 B, Vector3 C)[] CollisionTriangles()
    {
        // A huge map would be tens of millions of triangles: past 513 points a side this sees every few-th point. (Physics no longer uses it: it makes a heightfield per chunk. The navigation mesh builder does.)
        var step = Math.Max(1, (_resolution - 1 + 511) / 512);
        var cells = (_resolution - 1 + step - 1) / step;
        var cell = CellSize;
        var triangles = new (Vector3, Vector3, Vector3)[cells * cells * 2];
        var k = 0;
        Vector3 P(int x, int z)
        {
            int gx = Math.Min(x * step, _resolution - 1), gz = Math.Min(z * step, _resolution - 1);
            return new((gx - (_resolution - 1) / 2f) * cell.X, HeightAtGrid(gx, gz), (gz - (_resolution - 1) / 2f) * cell.Y);
        }
        for (var z = 0; z < cells; z++)
            for (var x = 0; x < cells; x++)
            {
                triangles[k++] = (P(x, z), P(x, z + 1), P(x + 1, z + 1));
                triangles[k++] = (P(x, z), P(x + 1, z + 1), P(x + 1, z));
            }
        return triangles;
    }
}
