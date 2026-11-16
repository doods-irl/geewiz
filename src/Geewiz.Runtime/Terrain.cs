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
    public string Name { get; set; } = "Layer";

    /// <summary>Multiplies the texture (or is the whole look, with no texture).</summary>
    public Vector4 Color { get; set; } = Vector4.One;

    /// <summary>An image in the project (e.g. "Assets/Textures/Grass.png") that repeats across the ground.</summary>
    public string? Texture { get; set; }

    /// <summary>How many metres one repeat of the texture covers.</summary>
    public float Tiling { get; set; } = 4f;
}

/// <summary>A terrain's heights and paint, to put back (undo).</summary>
public sealed record TerrainState(int Resolution, ushort[] Heights, byte[] Splat);

/// <summary>
/// Hills and valleys: a square of ground made from a grid of heights, painted with up to four layers of ground texture.
/// Sculpt and paint it with the brushes in its Inspector; its height and slope are available to scripts
/// (<see cref="HeightAt(Vector3)"/>), and it's solid to physics. The object's position is the middle of its footprint and the
/// level of its lowest ground; its height range is <see cref="Size"/>.Y above that.
/// </summary>
public sealed class Terrain : Component
{
    /// <summary>The ground is drawn in chunks this many cells wide, each at a detail level by its distance.</summary>
    public const int ChunkCells = 32;

    public const int Layer = 4;

    public static readonly int[] Resolutions = [65, 129, 257];

    // ---------------------------------------------------------------- settings

    int _resolution = 129;

    /// <summary>Grid points along each side (more is finer and heavier). Changing it resamples the ground.</summary>
    public int Resolution
    {
        get => _resolution;
        set
        {
            value = Math.Clamp(value, 17, 513);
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

    /// <summary>Chunks farther than this many of their own widths from the camera use half the detail, and so on (0: always full).</summary>
    public float DetailDistance { get; set; } = 4f;

    static List<TerrainLayer> DefaultLayers() =>
    [
        new() { Name = "Grass", Color = new Vector4(0.36f, 0.55f, 0.22f, 1) },
        new() { Name = "Rock", Color = new Vector4(0.45f, 0.43f, 0.4f, 1), Tiling = 6 },
        new() { Name = "Sand", Color = new Vector4(0.78f, 0.7f, 0.48f, 1) },
        new() { Name = "Snow", Color = new Vector4(0.92f, 0.94f, 0.97f, 1) },
    ];

    // ---------------------------------------------------------------- data

    ushort[] _heights = new ushort[129 * 129];
    byte[] _splat = NewSplat(128);
    int _version, _heightVersion;
    int[] _chunkVersions = [];
    string? _encodedHeights, _encodedSplat;
    int _encodedHeightsAt = -1, _encodedSplatAt = -1;

    /// <summary>Grid points of the paint map along a side.</summary>
    [JsonIgnore, Hide] public int SplatResolution => _splatResolution;
    int _splatResolution = 128;

    /// <summary>Changes whenever the ground's shape or paint changes.</summary>
    [JsonIgnore, Hide] public int Version => _version;

    /// <summary>Changes whenever the ground's shape changes (not just its paint).</summary>
    [JsonIgnore, Hide] public int HeightVersion => _heightVersion;

    [JsonIgnore, Hide] public int ChunksAcross => (_resolution - 1 + ChunkCells - 1) / ChunkCells;

    static byte[] NewSplat(int resolution)
    {
        var splat = new byte[resolution * resolution * 4];
        for (var i = 0; i < splat.Length; i += 4) splat[i] = 255; // all of the first layer
        return splat;
    }

    /// <summary>The heights, as saved: a deflated, base64 grid.</summary>
    [Hide]
    public string HeightData
    {
        get
        {
            if (_encodedHeightsAt != _heightVersion || _encodedHeights is null)
            {
                var bytes = new byte[4 + _heights.Length * 2];
                BitConverter.TryWriteBytes(bytes, _resolution);
                Buffer.BlockCopy(_heights, 0, bytes, 4, _heights.Length * 2);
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
                if (resolution is < 17 or > 513 || bytes.Length != 4 + resolution * resolution * 2) throw new InvalidDataException("the height grid is the wrong size");
                _resolution = resolution;
                _heights = new ushort[resolution * resolution];
                Buffer.BlockCopy(bytes, 4, _heights, 0, _heights.Length * 2);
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
            if (_encodedSplatAt != _version || _encodedSplat is null)
            {
                var bytes = new byte[4 + _splat.Length];
                BitConverter.TryWriteBytes(bytes, _splatResolution);
                Buffer.BlockCopy(_splat, 0, bytes, 4, _splat.Length);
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
                _splatResolution = resolution;
                _splat = new byte[resolution * resolution * 4];
                Buffer.BlockCopy(bytes, 4, _splat, 0, _splat.Length);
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

    void Touch(bool heights, int? chunk = null)
    {
        _version++;
        if (heights) _heightVersion++;
        EnsureChunks();
        if (chunk is { } c) _chunkVersions[c]++;
        else for (var i = 0; i < _chunkVersions.Length; i++) _chunkVersions[i]++;
        _paint?.Update(_splat, _splatResolution);
    }

    void EnsureChunks()
    {
        var count = ChunksAcross * ChunksAcross;
        if (_chunkVersions.Length != count) _chunkVersions = new int[count];
    }

    // ---------------------------------------------------------------- reading the ground

    /// <summary>Metres between neighbouring grid points.</summary>
    [JsonIgnore, Hide] public Vector2 CellSize => new(Size.X / (_resolution - 1), Size.Z / (_resolution - 1));

    float Metres(ushort h) => h / 65535f * Size.Y;

    /// <summary>The height at grid point (x, z) in metres above the terrain's base.</summary>
    public float HeightAtGrid(int x, int z) => Metres(_heights[Math.Clamp(z, 0, _resolution - 1) * _resolution + Math.Clamp(x, 0, _resolution - 1)]);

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
        ScriptRunner.ActiveScene?.All().Where(e => e.IsActiveInHierarchy()).SelectMany(e => e.Components.OfType<Terrain>()).FirstOrDefault(t => t.Enabled && t.Contains(world));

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
    public TerrainState Capture() => new(_resolution, (ushort[])_heights.Clone(), (byte[])_splat.Clone());

    /// <summary>Puts back what <see cref="Capture"/> took.</summary>
    public void Restore(TerrainState state)
    {
        _resolution = state.Resolution;
        _heights = (ushort[])state.Heights.Clone();
        _splatResolution = (int)MathF.Sqrt(state.Splat.Length / 4);
        _splat = (byte[])state.Splat.Clone();
        Touch(heights: true);
    }

    /// <summary>Changes how many grid points there are, keeping the shape and the paint.</summary>
    void Resample(int resolution)
    {
        var old = _heights;
        var oldResolution = _resolution;
        var heights = new ushort[resolution * resolution];
        for (var z = 0; z < resolution; z++)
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
        _heights = heights;
        _resolution = resolution;

        var splatResolution = Math.Max(16, resolution - 1);
        var splat = new byte[splatResolution * splatResolution * 4];
        for (var z = 0; z < splatResolution; z++)
            for (var x = 0; x < splatResolution; x++)
            {
                var sx = x * _splatResolution / splatResolution;
                var sz = z * _splatResolution / splatResolution;
                Buffer.BlockCopy(_splat, (sz * _splatResolution + sx) * 4, splat, (z * splatResolution + x) * 4, 4);
            }
        _splat = splat;
        _splatResolution = splatResolution;
        Touch(heights: true);
    }

    /// <summary>Every grid point to one height (metres above the base).</summary>
    public void Flatten(float height)
    {
        Array.Fill(_heights, (ushort)Math.Clamp(height / MathF.Max(Size.Y, 1e-4f) * 65535f, 0, 65535));
        Touch(heights: true);
    }

    /// <summary>Hills made of fractal noise: <paramref name="scale"/> is how many bumps fit across, <paramref name="amplitude"/> how much of the height range they use (0..1).</summary>
    public void Generate(int seed, float scale = 3f, int octaves = 5, float amplitude = 0.6f, float baseLevel = 0.15f)
    {
        var offset = new Vector2((seed * 37 % 1000) * 0.731f, (seed * 91 % 1000) * 0.417f);
        for (var z = 0; z < _resolution; z++)
            for (var x = 0; x < _resolution; x++)
            {
                var n = Noise.Fractal(x / (float)(_resolution - 1) * scale + offset.X, z / (float)(_resolution - 1) * scale + offset.Y, Math.Clamp(octaves, 1, 8));
                var h = baseLevel + (n * 0.5f + 0.5f) * amplitude;
                _heights[z * _resolution + x] = (ushort)Math.Clamp(h * 65535f, 0, 65535);
            }
        Touch(heights: true);
    }

    /// <summary>Sets the ground from an image's brightness (black low, white high), stretched over the whole terrain.</summary>
    public void ImportHeightmap(Texture image)
    {
        for (var z = 0; z < _resolution; z++)
            for (var x = 0; x < _resolution; x++)
            {
                var px = Math.Min((int)(x / (float)(_resolution - 1) * (image.Width - 1) + 0.5f), image.Width - 1);
                var pz = Math.Min((int)(z / (float)(_resolution - 1) * (image.Height - 1) + 0.5f), image.Height - 1);
                var i = (pz * image.Width + px) * 4;
                var brightness = (image.Pixels[i] * 0.299f + image.Pixels[i + 1] * 0.587f + image.Pixels[i + 2] * 0.114f) / 255f;
                _heights[z * _resolution + x] = (ushort)(brightness * 65535f);
            }
        Touch(heights: true);
    }

    /// <summary>Sets one grid point's height (metres above the base). For scripts building ground by hand; call <see cref="Refresh"/> after many.</summary>
    public void SetHeightAtGrid(int x, int z, float height)
    {
        if (x < 0 || z < 0 || x >= _resolution || z >= _resolution) return;
        _heights[z * _resolution + x] = (ushort)Math.Clamp(height / MathF.Max(Size.Y, 1e-4f) * 65535f, 0, 65535);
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
        for (var z = 0; z < n; z++)
            for (var x = 0; x < n; x++)
            {
                float u = (x + 0.5f) / n, v = (z + 0.5f) / n;
                var local = new Vector3((u - 0.5f) * Size.X, 0, (v - 0.5f) * Size.Z);
                var height = HeightAtLocal(local.X, local.Z) / MathF.Max(Size.Y, 1e-4f);
                var slope = float.RadiansToDegrees(MathF.Acos(Math.Clamp(LocalNormal(local.X, local.Z).Y, -1, 1)));
                var sand = 1 - Smooth(sandBelow - 0.04f, sandBelow + 0.04f, height);
                var snow = Smooth(snowAbove - 0.05f, snowAbove + 0.05f, height);
                var rock = Smooth(rockSlope - 6, rockSlope + 6, slope);
                var weights = new float[4];
                weights[0] = (1 - sand) * (1 - snow) * (1 - rock);
                weights[1] = rock;
                weights[2] = sand * (1 - rock);
                weights[3] = snow * (1 - rock);
                var total = weights.Sum();
                var i = (z * n + x) * 4;
                for (var c = 0; c < 4; c++) _splat[i + c] = (byte)Math.Clamp(MathF.Round(weights[c] / total * 255), 0, 255);
            }
        _version++;
        _paint?.Update(_splat, _splatResolution);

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
        var i = (iz * _splatResolution + ix) * 4;
        return new Vector4(_splat[i], _splat[i + 1], _splat[i + 2], _splat[i + 3]) / 255f;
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

    /// <summary>How much of the ground each of the four layers covers (fractions that add up to 1).</summary>
    public float[] Coverage()
    {
        var totals = new double[4];
        var cells = _splatResolution * _splatResolution;
        for (var i = 0; i < cells; i++)
            for (var c = 0; c < 4; c++) totals[c] += _splat[i * 4 + c];
        var sum = totals.Sum();
        return sum <= 0 ? [1, 0, 0, 0] : totals.Select(t => (float)(t / sum)).ToArray();
    }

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
            PaintBrush(center, localRadius, strength, seconds, Math.Clamp(layer, 0, 3), Weight);
            return;
        }

        var cell = CellSize;
        int x0 = Math.Max(0, (int)MathF.Floor((center.X - localRadius) / cell.X + (_resolution - 1) / 2f));
        int x1 = Math.Min(_resolution - 1, (int)MathF.Ceiling((center.X + localRadius) / cell.X + (_resolution - 1) / 2f));
        int z0 = Math.Max(0, (int)MathF.Floor((center.Z - localRadius) / cell.Y + (_resolution - 1) / 2f));
        int z1 = Math.Min(_resolution - 1, (int)MathF.Ceiling((center.Z + localRadius) / cell.Y + (_resolution - 1) / 2f));
        if (x1 < x0 || z1 < z0) return;

        var source = tool == TerrainTool.Smooth ? (ushort[])_heights.Clone() : _heights;
        var rate = strength * seconds * 65535f;
        for (var z = z0; z <= z1; z++)
            for (var x = x0; x <= x1; x++)
            {
                var w = Weight((x - (_resolution - 1) / 2f) * cell.X - center.X, (z - (_resolution - 1) / 2f) * cell.Y - center.Z);
                if (w <= 0) continue;
                var i = z * _resolution + x;
                float h = _heights[i];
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
                                int nx = Math.Clamp(x + dx, 0, _resolution - 1), nz = Math.Clamp(z + dz, 0, _resolution - 1);
                                sum += source[nz * _resolution + nx];
                                count++;
                            }
                        h += (sum / count - h) * Math.Min(1, w * strength * seconds * 10);
                        break;
                    }
                }
                _heights[i] = (ushort)Math.Clamp(h, 0, 65535);
            }
        MarkDirty(x0, z0, x1, z1);
    }

    void MarkDirty(int x0, int z0, int x1, int z1)
    {
        _version++;
        _heightVersion++;
        EnsureChunks();
        // A chunk's normals look one point past its edge, so neighbours of an edited point are redrawn too.
        int cx0 = Math.Max(0, (x0 - 1) / ChunkCells), cx1 = Math.Min(ChunksAcross - 1, (x1 + 1) / ChunkCells);
        int cz0 = Math.Max(0, (z0 - 1) / ChunkCells), cz1 = Math.Min(ChunksAcross - 1, (z1 + 1) / ChunkCells);
        for (var cz = cz0; cz <= cz1; cz++)
            for (var cx = cx0; cx <= cx1; cx++) _chunkVersions[cz * ChunksAcross + cx]++;
    }

    void PaintBrush(Vector3 center, float localRadius, float strength, float seconds, int layer, Func<float, float, float> weight)
    {
        var n = _splatResolution;
        float cellX = Size.X / n, cellZ = Size.Z / n;
        int x0 = Math.Max(0, (int)MathF.Floor((center.X - localRadius) / cellX + n / 2f)), x1 = Math.Min(n - 1, (int)MathF.Ceiling((center.X + localRadius) / cellX + n / 2f));
        int z0 = Math.Max(0, (int)MathF.Floor((center.Z - localRadius) / cellZ + n / 2f)), z1 = Math.Min(n - 1, (int)MathF.Ceiling((center.Z + localRadius) / cellZ + n / 2f));
        for (var z = z0; z <= z1; z++)
            for (var x = x0; x <= x1; x++)
            {
                var w = weight((x + 0.5f - n / 2f) * cellX - center.X, (z + 0.5f - n / 2f) * cellZ - center.Z);
                if (w <= 0) continue;
                var i = (z * n + x) * 4;
                Span<float> weights = [_splat[i], _splat[i + 1], _splat[i + 2], _splat[i + 3]];
                var add = Math.Min(255f - weights[layer], 255f * strength * w * seconds * 3f);
                if (add <= 0) continue;
                var others = weights[0] + weights[1] + weights[2] + weights[3] - weights[layer];
                weights[layer] += add;
                if (others > 1e-3f)
                    for (var c = 0; c < 4; c++)
                        if (c != layer) weights[c] *= Math.Max(0, others - add) / others;
                for (var c = 0; c < 4; c++) _splat[i + c] = (byte)Math.Clamp(MathF.Round(weights[c]), 0, 255);
            }
        _version++;
        _paint?.Update(_splat, _splatResolution);
    }

    // ---------------------------------------------------------------- paint map as an image

    sealed class PaintImage
    {
        public Texture? Texture;
        public readonly string Key = $"terrain:{Guid.NewGuid():N}";

        public void Update(byte[] splat, int resolution)
        {
            if (Texture is null || Texture.Width != resolution)
            {
                Texture = new Texture("terrain paint", resolution, resolution, (byte[])splat.Clone());
                Textures.AddEmbedded(Key, Texture);
            }
            else
            {
                Buffer.BlockCopy(splat, 0, Texture.Pixels, 0, splat.Length);
                Texture.Touch();
            }
        }
    }

    PaintImage? _paint;

    /// <summary>The paint map as a texture key the renderer's shader can use (red, green, blue and alpha are the four layers).</summary>
    public string PaintTexture
    {
        get
        {
            _paint ??= new PaintImage();
            if (_paint.Texture is null) _paint.Update(_splat, _splatResolution);
            return _paint.Key;
        }
    }

    // ---------------------------------------------------------------- meshes

    readonly Dictionary<(int Chunk, int Lod), (int Version, Mesh Mesh)> _meshes = [];

    /// <summary>Detail levels: 0 is every grid point, 1 every second, 2 every fourth.</summary>
    public const int Lods = 3;

    /// <summary>How coarse a chunk should be when its centre is <paramref name="distance"/> metres from the camera.</summary>
    public int LodFor(float distance)
    {
        if (DetailDistance <= 0) return 0;
        var widths = distance / MathF.Max(ChunkCells * MathF.Max(CellSize.X, CellSize.Y), 1e-3f);
        return widths < DetailDistance ? 0 : widths < DetailDistance * 2 ? 1 : 2;
    }

    /// <summary>The chunk's centre in the terrain's space (for distances).</summary>
    public Vector3 ChunkCenter(int cx, int cz)
    {
        var cell = CellSize;
        var x = ((cx + 0.5f) * ChunkCells - (_resolution - 1) / 2f) * cell.X;
        var z = ((cz + 0.5f) * ChunkCells - (_resolution - 1) / 2f) * cell.Y;
        return new Vector3(x, HeightAtLocal(x, z), z);
    }

    /// <summary>A chunk's ground as a mesh at a detail level, rebuilt only when the ground under it changed. Skirts hang from its edges so neighbours at other levels leave no cracks.</summary>
    public Mesh ChunkMesh(int cx, int cz, int lod)
    {
        EnsureChunks();
        lod = Math.Clamp(lod, 0, Lods - 1);
        var chunk = cz * ChunksAcross + cx;
        if (_meshes.TryGetValue((chunk, lod), out var cached) && cached.Version == _chunkVersions[chunk]) return cached.Mesh;
        var mesh = BuildChunk(cx, cz, 1 << lod);
        _meshes[(chunk, lod)] = (_chunkVersions[chunk], mesh);
        return mesh;
    }

    Mesh BuildChunk(int cx, int cz, int stride)
    {
        var cells = ChunkCells / stride;
        var n = cells + 1;
        var cell = CellSize;
        var gx0 = cx * ChunkCells;
        var gz0 = cz * ChunkCells;
        var skirt = Size.Y * 0.03f + MathF.Max(cell.X, cell.Y) * 2 * stride;

        var positions = new List<Vector3>(n * n + 4 * n);
        var normals = new List<Vector3>(n * n + 4 * n);
        var uvs = new List<Vector2>(n * n + 4 * n);
        for (var j = 0; j < n; j++)
            for (var i = 0; i < n; i++)
            {
                int gx = gx0 + i * stride, gz = gz0 + j * stride;
                var x = (gx - (_resolution - 1) / 2f) * cell.X;
                var z = (gz - (_resolution - 1) / 2f) * cell.Y;
                positions.Add(new Vector3(x, HeightAtGrid(gx, gz), z));
                normals.Add(GridNormal(gx, gz));
                uvs.Add(new Vector2(gx / (float)(_resolution - 1), gz / (float)(_resolution - 1)));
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
        return new Mesh($"Terrain {cx},{cz} x{stride}", [.. positions], [.. normals], [.. indices], [.. uvs]);
    }

    Vector3 GridNormal(int x, int z)
    {
        var cell = CellSize;
        float L = HeightAtGrid(x - 1, z), R = HeightAtGrid(x + 1, z), D = HeightAtGrid(x, z - 1), U = HeightAtGrid(x, z + 1);
        float sx = x == 0 || x == _resolution - 1 ? 1 : 2, sz = z == 0 || z == _resolution - 1 ? 1 : 2;
        return Vector3.Normalize(new Vector3(-(R - L) / (sx * cell.X), 1, -(U - D) / (sz * cell.Y)));
    }

    // ---------------------------------------------------------------- collision

    /// <summary>The ground as triangles in the terrain's space, for physics.</summary>
    internal (Vector3 A, Vector3 B, Vector3 C)[] CollisionTriangles()
    {
        var cell = CellSize;
        var triangles = new (Vector3, Vector3, Vector3)[(_resolution - 1) * (_resolution - 1) * 2];
        var k = 0;
        Vector3 P(int x, int z) => new((x - (_resolution - 1) / 2f) * cell.X, HeightAtGrid(x, z), (z - (_resolution - 1) / 2f) * cell.Y);
        for (var z = 0; z < _resolution - 1; z++)
            for (var x = 0; x < _resolution - 1; x++)
            {
                triangles[k++] = (P(x, z), P(x, z + 1), P(x + 1, z + 1));
                triangles[k++] = (P(x, z), P(x + 1, z + 1), P(x + 1, z));
            }
        return triangles;
    }
}
