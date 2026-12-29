using System.Numerics;
using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>
/// The rivers and lakes of a terrain as one body of water, formed by letting rain run over the ground (<see cref="RiverFlow"/>) instead of being drawn as lines: every stream is as wide as the
/// water in it, joins what it meets, fills what is hollow and runs out level into the sea. It remembers, over a grid as wide as the terrain, how high the water stands, how deep it is and which
/// way it moves, and draws, floats and carries things by that. Make one with <see cref="Form"/> (or Rivers from Rain in the editor); after changing the ground, form it again.
/// </summary>
public sealed class FlowingWater : Component, IInstanceLayers, IWaterSurface
{
    // ---------------------------------------------------------------- how it formed

    /// <summary>What it was formed with, and will be again.</summary>
    public float Runoff { get; set; } = 2.5f;
    public float SmallestCatchment { get; set; } = 6;
    public float Shaping { get; set; } = 1;
    public float Meander { get; set; } = .6f;
    public int Seed { get; set; } = 1;
    /// <summary>How wide its biggest river gets, in metres, as if it came from a larger country; 0 is only what the rain on this land feeds (<see cref="RiverFlowSettings.MainWidth"/>).</summary>
    public float MainWidth { get; set; } = 28;

    // ---------------------------------------------------------------- look

    public Vector4 ShallowColor { get; set; } = new(.22f, .24f, .14f, 1);
    public Vector4 DeepColor { get; set; } = new(.045f, .085f, .06f, 1);

    /// <summary>How far down you can see, in metres.</summary>
    public float Clarity { get; set; } = .45f;

    /// <summary>How rough the surface is: small ripples that ride along with the current.</summary>
    public float Ripples { get; set; } = .6f;

    /// <summary>White water where the river is quick and shallow. 0 none.</summary>
    public float Foam { get; set; } = .25f;
    public float Reflection { get; set; } = 1;
    public float Glitter { get; set; } = .6f;

    /// <summary>How much banks and trees hide the sky from narrow streams, where the screen doesn't show them.</summary>
    public float Shelter { get; set; } = .8f;

    // ---------------------------------------------------------------- the water itself

    /// <summary>The grid's points along a side, and the ground it covers (metres, centred on the object).</summary>
    [Hide] public int Side { get; set; }
    [Hide] public Vector2 Extent { get; set; }

    /// <summary>The heights the levels are counted between, in the object's own space.</summary>
    [Hide] public float Lowest { get; set; }
    [Hide] public float Highest { get; set; }

    /// <summary>The water, packed: a point's level, depth, speed and freshness, a plane at a time and squeezed.</summary>
    [Hide, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public byte[]? Packed { get => _packed; set { _packed = value; _maps = null; _tiles = null; } }

    byte[]? _packed;
    Maps? _maps;
    List<TileMesh>? _tiles;
    Vector3 _drawnAt;
    Matrix4x4 _drawnWorld;

    sealed record Place(Matrix4x4 World, Matrix4x4 Inverse);
    Place? _place;

    sealed record Maps(ushort[] Level, short[] Depth, sbyte[] East, sbyte[] South, byte[] Fresh);
    const float DepthUnit = .0025f, SpeedUnit = 1 / 24f;

    [JsonIgnore, Hide] public bool HasWater => Read() is not null;

    /// <summary>A number that changes when the water does.</summary>
    [JsonIgnore, Hide] public int Version => _packed is null ? 0 : HashCode.Combine(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(_packed), Entity?.Transform.WorldMatrix() ?? Matrix4x4.Identity);

    public void Set(RiverFlowResult water)
    {
        var n = water.Side;
        (Side, Extent) = (n, new((n - 1) * water.Cell));
        // A dry point beside the water keeps the level it would have there, and how far its ground is above it: the water's edge is then where the two meet, not a stair of grid squares.
        var rim = new float[n * n];
        for (var z = 0; z < n; z++)
            for (var x = 0; x < n; x++)
            {
                var i = z * n + x;
                rim[i] = float.NaN;
                if (water.Depth[i] > 0) continue;
                float sum = 0, count = 0;
                for (var dz = -2; dz <= 2; dz++)
                    for (var dx = -2; dx <= 2; dx++)
                        if ((uint)(x + dx) < (uint)n && (uint)(z + dz) < (uint)n && i + dz * n + dx is var j && water.Depth[j] > 0 && water.Fresh[j] > 0)
                        {
                            var w = 1f / MathF.Pow(dx * dx + dz * dz, 1.5f);
                            sum += w * water.Level(j);
                            count += w;
                        }
                if (count > 0) rim[i] = MathF.Min(sum / count, water.Ground[i] - .004f);
            }
        var (low, high) = (float.MaxValue, float.MinValue);
        for (var i = 0; i < n * n; i++)
        {
            if (water.Depth[i] <= 0 || water.Fresh[i] <= 0) continue;
            low = MathF.Min(low, water.Level(i));
            high = MathF.Max(high, water.Level(i));
        }
        foreach (var r in rim) if (!float.IsNaN(r)) low = MathF.Min(low, r);
        if (low > high) (low, high) = (0, 1);
        (Lowest, Highest) = (low, MathF.Max(high, low + .1f));
        var bytes = new byte[n * n * 7];
        for (var i = 0; i < n * n; i++)
        {
            var dry = !float.IsNaN(rim[i]);
            if (!dry && (water.Depth[i] <= 0 || water.Fresh[i] <= 0)) continue;
            var level = (ushort)MathF.Round(((dry ? rim[i] : water.Level(i)) - Lowest) / (Highest - Lowest) * 65535);
            var depth = (ushort)(short)(dry ? Math.Clamp(MathF.Round((rim[i] - water.Ground[i]) / DepthUnit), -32767, -1) : Math.Clamp(MathF.Round(water.Depth[i] / DepthUnit), 1, 32767));
            int c = n * n;
            (bytes[i], bytes[c + i], bytes[2 * c + i], bytes[3 * c + i]) = ((byte)(level >> 8), (byte)level, (byte)(depth >> 8), (byte)depth);
            bytes[4 * c + i] = (byte)(sbyte)Math.Clamp(MathF.Round(water.East[i] / SpeedUnit), -127, 127);
            bytes[5 * c + i] = (byte)(sbyte)Math.Clamp(MathF.Round(water.South[i] / SpeedUnit), -127, 127);
            bytes[6 * c + i] = (byte)Math.Clamp(MathF.Round(water.Fresh[i] * 255), 1, 255);
        }
        using var to = new MemoryStream();
        using (var squeeze = new System.IO.Compression.BrotliStream(to, System.IO.Compression.CompressionLevel.Fastest)) squeeze.Write(bytes);
        Packed = to.ToArray();
    }

    /// <summary>The water it holds, to be put back by an undo.</summary>
    public (byte[]? Packed, int Side, Vector2 Extent, float Lowest, float Highest) Keep() => (_packed, Side, Extent, Lowest, Highest);
    public void Put((byte[]? Packed, int Side, Vector2 Extent, float Lowest, float Highest) kept) => ((Side, Extent, Lowest, Highest), Packed) = ((kept.Side, kept.Extent, kept.Lowest, kept.Highest), kept.Packed);

    Maps? Read()
    {
        if (_maps is not null) return _maps;
        if (_packed is null || Side < 2) return null;
        var c = Side * Side;
        var bytes = new byte[c * 7];
        try
        {
            using var from = new System.IO.Compression.BrotliStream(new MemoryStream(_packed), System.IO.Compression.CompressionMode.Decompress);
            from.ReadExactly(bytes);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException) { _packed = null; Core.Log.Warning("A Flowing Water's saved water can't be read: form it again."); return null; }
        var maps = new Maps(new ushort[c], new short[c], new sbyte[c], new sbyte[c], bytes[(6 * c)..]);
        for (var i = 0; i < c; i++)
        {
            maps.Level[i] = (ushort)(bytes[i] << 8 | bytes[c + i]);
            maps.Depth[i] = (short)(bytes[2 * c + i] << 8 | bytes[3 * c + i]);
            (maps.East[i], maps.South[i]) = ((sbyte)bytes[4 * c + i], (sbyte)bytes[5 * c + i]);
        }
        return _maps = maps;
    }

    // ---------------------------------------------------------------- forming

    /// <summary>What forming needs of a terrain, taken on the main thread; the work can then run on another.</summary>
    public sealed record Plan(float[] Ground, int Side, float Cell, float Top, RiverFlowSettings Settings, int GroundVersion);

    /// <summary>Takes a copy of a terrain's ground, at most 1,025 points a side, in the terrain's own metres. <paramref name="sea"/> is the sea's height above its base, if there is one.</summary>
    public Plan Prepare(Terrain terrain, float? sea)
    {
        var n = Math.Clamp(terrain.Resolution, 65, 1025);
        var ground = terrain.HeightsInMetres();
        if (n != terrain.Resolution)
        {
            var from = new Field2D(terrain.Resolution, terrain.Resolution, ground);
            var scale = (terrain.Resolution - 1) / (float)(n - 1);
            ground = new Field2D(n, n).Fill((x, z) => from.Sample(x * scale, z * scale)).Data;
        }
        return new Plan(ground, n, terrain.Size.X / (n - 1), terrain.Size.Y,
            new RiverFlowSettings { Runoff = Runoff, SmallestCatchment = SmallestCatchment, Shaping = Shaping, Meander = Meander, Seed = Seed, MainWidth = MainWidth, Sea = sea ?? float.NaN }, terrain.Version);
    }

    public static RiverFlowResult Run(Plan plan, Action<float>? progress = null, CancellationToken cancel = default) => RiverFlow.Form((float[])plan.Ground.Clone(), plan.Side, plan.Cell, null, plan.Settings, progress, cancel);

    /// <summary>Takes the water, and puts what it did to the ground on the terrain (its finer detail stays).</summary>
    public void Apply(Terrain terrain, Plan plan, RiverFlowResult water)
    {
        if (plan.Settings.Shaping > 0) Lower(terrain, plan.Ground, water.Ground, plan.Side);
        Set(water);
    }

    /// <summary>Adds the difference between two grids of heights to a terrain's ground.</summary>
    public static void Lower(Terrain terrain, float[] before, float[] after, int side)
    {
        var data = terrain.Data;
        Lower(data, terrain.Size.Y, before, after, side);
        terrain.Data = data;
    }

    internal static void Lower(TerrainData data, float top, float[] before, float[] after, int side)
    {
        var n = data.Resolution;
        var heights = data.AllHeights();
        var change = new Field2D(side, side, [.. after.Select((h, i) => h - before[i])]);
        var scale = (side - 1) / (float)(n - 1);
        Jobs.ParallelFor(0, n, z =>
        {
            for (var x = 0; x < n; x++)
                if (Smooth(x * scale, z * scale) is var by && MathF.Abs(by) > .002f)
                    heights[z * n + x] = (ushort)Math.Clamp(MathF.Round(heights[z * n + x] + by / top * 65535f), 0, 65535);
        });
        data.SetAllHeights(n, heights);

        // A curved surface through the points (Catmull-Rom), not flat facets between them: a channel three points wide would have scalloped banks.
        float Smooth(float x, float z)
        {
            int i = (int)x, j = (int)z;
            float fx = x - i, fz = z - j;
            float Row(int r) => Cubic(change[i - 1, r], change[i, r], change[i + 1, r], change[i + 2, r], fx);
            return Cubic(Row(j - 1), Row(j), Row(j + 1), Row(j + 2), fz);
        }

        static float Cubic(float a, float b, float c, float d, float t) => b + .5f * t * (c - a + t * (2 * a - 5 * b + 4 * c - d + t * (3 * (b - c) + d - a)));
    }

    /// <summary>All of it at once: rains on a terrain, shapes its ground and holds the water. Takes a second or so on a big terrain.</summary>
    public void Form(Terrain terrain, float? sea = null)
    {
        var plan = Prepare(terrain, sea);
        Apply(terrain, plan, Run(plan));
    }

    // ---------------------------------------------------------------- as a water surface

    /// <summary>The water at a place in the world: 0 depth where it is dry. The level is a height in the world.</summary>
    (float Level, float Depth, Vector2 Speed, float Fresh) At(Vector3 world)
    {
        if (Read() is not { } maps || Entity is not { } entity) return default;
        var matrix = entity.Transform.WorldMatrix();
        // Asked by thousands of plants and floating things in a row: the inverse is only worked out when the object moves (one object holds both, so threads never see half of a change).
        if (_place is not { } place || place.World != matrix)
        {
            if (!Matrix4x4.Invert(matrix, out var turned)) return default;
            _place = place = new Place(matrix, turned);
        }
        var p = Vector3.Transform(world, place.Inverse);
        float gx = (p.X / Extent.X + .5f) * (Side - 1), gz = (p.Z / Extent.Y + .5f) * (Side - 1);
        if (!(gx >= 0 && gz >= 0 && gx <= Side - 1 && gz <= Side - 1)) return default;
        int x = Math.Min((int)gx, Side - 2), z = Math.Min((int)gz, Side - 2);
        float fx = gx - x, fz = gz - z, level = 0, depth = 0, fresh = 0, weight = 0;
        var speed = Vector2.Zero;
        for (var k = 0; k < 4; k++)
        {
            var i = (z + (k >> 1)) * Side + x + (k & 1);
            var w = ((k & 1) == 0 ? 1 - fx : fx) * (k < 2 ? 1 - fz : fz);
            if (maps.Depth[i] == 0) continue;
            weight += w;
            level += w * (Lowest + maps.Level[i] / 65535f * (Highest - Lowest));
            depth += w * maps.Depth[i] * DepthUnit;
            fresh += w * maps.Fresh[i] / 255f;
            speed += w * SpeedUnit * new Vector2(maps.East[i], maps.South[i]);
        }
        if (weight <= .05f) return default;
        if (depth <= 0) return default;
        return (Vector3.Transform(new Vector3(p.X, level / weight, p.Z), matrix).Y, depth, speed / weight, fresh / weight);
    }

    /// <summary>How far the water at a place is this water: 1 in the river, less and less out into the sea, 0 elsewhere.</summary>
    internal float FreshAt(Vector3 world) => At(world).Fresh;

    /// <summary>How deep the water stands at a place, in metres; 0 where it is dry or the sea has taken over.</summary>
    public float DepthAt(Vector3 world) => At(world) is { Fresh: > .5f } water ? water.Depth : 0;

    /// <summary>The surface as it is drawn at a place: only between four wet points, on the triangle there. Beside a fall the point above would otherwise hold the water up over the one below.</summary>
    float? Drawn(Vector3 world)
    {
        if (Read() is not { } maps || At(world).Depth <= 0 || _place is not { } place) return null;
        var p = Vector3.Transform(world, place.Inverse);
        float gx = (p.X / Extent.X + .5f) * (Side - 1), gz = (p.Z / Extent.Y + .5f) * (Side - 1);
        int x = Math.Min((int)gx, Side - 2), z = Math.Min((int)gz, Side - 2), i = z * Side + x;
        if (maps.Depth[i] == 0 || maps.Depth[i + 1] == 0 || maps.Depth[i + Side] == 0 || maps.Depth[i + Side + 1] == 0) return null;
        float u = gx - x, v = gz - z, a = maps.Level[i], b = maps.Level[i + 1], c = maps.Level[i + Side], d = maps.Level[i + Side + 1];
        var level = u + v <= 1 ? a + (b - a) * u + (c - a) * v : d + (c - d) * (1 - u) + (b - d) * (1 - v);
        return Vector3.Transform(new Vector3(p.X, Lowest + level / 65535f * (Highest - Lowest), p.Z), place.World).Y;
    }

    /// <inheritdoc/>
    public bool Contains(Vector3 world) => DepthAt(world) > .04f && Drawn(world) is not null;
    /// <inheritdoc/>
    public float HeightAt(Vector3 world) => Drawn(world) ?? (At(world) is { Depth: > 0 } water ? water.Level : float.NegativeInfinity);
    /// <inheritdoc/>
    public Vector3 FlowAt(Vector3 world)
    {
        var speed = At(world).Speed;
        return Entity is { } entity ? Vector3.TransformNormal(new Vector3(speed.X, 0, speed.Y), entity.Transform.WorldMatrix()) : default;
    }

    [JsonIgnore, Hide] public WaterLook Look => WaterLook.From(ShallowColor, DeepColor, Clarity * 2, .5f);

    /// <summary>The scene's flowing water, ready to be asked what is wet, and a number that changes when any of it does.</summary>
    public static (FlowingWater[] Waters, int Version) In(Scene? scene)
    {
        if (scene is null) return ([], 0);
        var waters = scene.Active<FlowingWater>().Where(w => w.Enabled && w.HasWater).ToArray();
        var hash = new HashCode();
        foreach (var water in waters) hash.Add(water.Version);
        return (waters, waters.Length == 0 ? 0 : hash.ToHashCode());
    }

    public static bool Covers(FlowingWater[] waters, Vector3 world)
    {
        foreach (var water in waters) if (water.DepthAt(world) > .04f) return true;
        return false;
    }

    /// <summary>The share of the land that is under this water, and the length of its streams roughly (for the Inspector).</summary>
    [JsonIgnore, Hide]
    public float WetShare => Read() is { } maps ? maps.Depth.Where((d, i) => d > 0 && maps.Fresh[i] == 255).Count() / (float)maps.Depth.Length : 0;

    // ---------------------------------------------------------------- drawing

    sealed class TileMesh
    {
        public readonly InstanceField Field = new();
        public required List<(Mesh Mesh, float From)> Levels;
    }

    const int Span = 48;

    /// <inheritdoc/>
    public IReadOnlyList<InstanceLayer> InstanceLayers()
    {
        if (Read() is not { } maps || Entity is not { } entity) return [];
        _tiles ??= Build(maps);
        var world = entity.Transform.WorldMatrix();
        if (world != _drawnWorld || _drawnAt.X == 0)
        {
            foreach (var tile in _tiles) tile.Field.Build([world], tile.Levels[0].Mesh);
            (_drawnWorld, _drawnAt) = (world, Vector3.One);
        }
        var layer = new ShaderLayer
        {
            Shader = "FlowingWater",
            Properties = new()
            {
                ["ShallowColor"] = [ShallowColor.X, ShallowColor.Y, ShallowColor.Z, ShallowColor.W], ["DeepColor"] = [DeepColor.X, DeepColor.Y, DeepColor.Z, DeepColor.W],
                ["Clarity"] = [MathF.Max(Clarity, .02f)], ["Ripples"] = [Ripples], ["Foam"] = [Foam], ["Reflection"] = [Reflection], ["Glitter"] = [Glitter], ["Shelter"] = [Shelter], ["Clock"] = [Water.Clock],
            },
        };
        return [.. _tiles.Select(t => new InstanceLayer(layer, false, true, t.Field, 0))];
    }

    List<TileMesh> Build(Maps maps)
    {
        _drawnAt = default;
        var n = Side;
        var cell = Extent / (n - 1);
        var level = new float[n * n];
        for (var i = 0; i < level.Length; i++) level[i] = maps.Depth[i] == 0 ? float.NaN : Lowest + maps.Level[i] / 65535f * (Highest - Lowest);
        var tiles = new List<TileMesh>();
        for (var tz = 0; tz < n - 1; tz += Span)
            for (var tx = 0; tx < n - 1; tx += Span)
            {
                Mesh? Make(int step)
                {
                    int w = (Math.Min(tx + Span, n - 1) - tx) / step + 1, d = (Math.Min(tz + Span, n - 1) - tz) / step + 1;
                    if (w < 2 || d < 2) return null;
                    var index = new Dictionary<int, uint>();
                    var (positions, normals, uvs, moving, indices) = (new List<Vector3>(), new List<Vector3>(), new List<Vector2>(), new List<Vector4>(), new List<uint>());
                    uint At(int x, int z)
                    {
                        var i = z * n + x;
                        if (index.TryGetValue(i, out var known)) return known;
                        positions.Add(new Vector3((x / (n - 1f) - .5f) * Extent.X, level[i], (z / (n - 1f) - .5f) * Extent.Y));
                        // (Its slope is the water's own, never that of the dry point beside it, which may lie lower: water leaning away from the eye there would mirror the sky in a white line along the bank.)
                        float L(int a, int b) => (uint)a < (uint)n && (uint)b < (uint)n && maps.Depth[i] > 0 && maps.Depth[b * n + a] > 0 ? level[b * n + a] : level[i];
                        normals.Add(Vector3.Normalize(new Vector3((L(x - 1, z) - L(x + 1, z)) / (2 * cell.X), 1, (L(x, z - 1) - L(x, z + 1)) / (2 * cell.Y))));
                        float u = 0, v = 0, near = 0, churn = 0;
                        for (var dz = -1; dz <= 1; dz++)
                            for (var dx = -1; dx <= 1; dx++)
                                if ((uint)(x + dx) < (uint)n && (uint)(z + dz) < (uint)n && maps.Depth[i + dz * n + dx] is > 0 and var wet)
                                {
                                    float a = maps.East[i + dz * n + dx] * SpeedUnit, b = maps.South[i + dz * n + dx] * SpeedUnit;
                                    u += a; v += b; near++;
                                    // Fast for its depth: that is where water breaks. (Not in the film along a bank, or every river would be drawn round in white.)
                                    churn += Maths.SmoothStep(.9f, 1.6f, MathF.Sqrt((a * a + b * b) / (9.81f * MathF.Max(wet * DepthUnit, .05f)))) * Maths.SmoothStep(.06f, .22f, wet * DepthUnit);
                                }
                        // How wide the water is here, from how much of the ground round about is wet: narrow streams run in the shade of their banks.
                        var open = 0;
                        for (var k = 0; k < 16; k++)
                        {
                            var (sin, cos) = MathF.SinCos(k * MathF.Tau / 8);
                            var far = (k < 8 ? 7 : 16) / cell.X;
                            int ox = x + (int)(cos * far), oz = z + (int)(sin * far);
                            if ((uint)ox < (uint)n && (uint)oz < (uint)n && maps.Depth[oz * n + ox] > 0) open++;
                        }
                        uvs.Add(new Vector2(maps.Depth[i] > 0 ? maps.Fresh[i] / 255f : 1, open / 16f));
                        moving.Add(new Vector4(u / MathF.Max(near, 1), v / MathF.Max(near, 1), maps.Depth[i] * DepthUnit, churn / MathF.Max(near, 1) * (near / 9) * (near / 9)));
                        return index[i] = (uint)positions.Count - 1;
                    }
                    for (var z = 0; z < d - 1; z++)
                        for (var x = 0; x < w - 1; x++)
                        {
                            int x0 = tx + x * step, z0 = tz + z * step, x1 = x0 + step, z1 = z0 + step;
                            int a = z0 * n + x0, b = z0 * n + x1, c = z1 * n + x0, e = z1 * n + x1;
                            if (float.IsNaN(level[a]) || float.IsNaN(level[b]) || float.IsNaN(level[c]) || float.IsNaN(level[e])) continue;
                            if (maps.Depth[a] <= 0 && maps.Depth[b] <= 0 && maps.Depth[c] <= 0 && maps.Depth[e] <= 0) continue;
                            uint i0 = At(x0, z0), i1 = At(x1, z0), i2 = At(x0, z1), i3 = At(x1, z1);
                            indices.AddRange([i0, i2, i1, i1, i2, i3]);
                        }
                    return indices.Count == 0 ? null : new Mesh("Flowing water", [.. positions], [.. normals], [.. indices], [.. uvs], dynamics: [.. moving]);
                }
                if (Make(1) is not { } fine) continue;
                var tile = new TileMesh { Levels = [(fine, 0)] };
                tile.Field.SetMeshes([(fine, 0)]);
                tiles.Add(tile);
            }
        return tiles;
    }
}
