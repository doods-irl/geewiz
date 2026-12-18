using System.Numerics;

namespace Geewiz;

/// <summary>
/// One grid of the ground's own shadow: over the square from <see cref="Min"/>, <see cref="Extent"/> metres wide, <see cref="Size"/> points a side, the height below which
/// the sun is hidden by the ground. Kept the way a depth texture wants it: <c>1 - (height - Low) / Range</c>.
/// </summary>
public sealed record TerrainShadowLevel(Vector2 Min, Vector2 Extent, int Size, float[] Stored, float Low, float Range, float Bias, float Soft, int Version)
{
    internal float[] Ground { get; init; } = [];
    internal Vector3 Sun { get; init; }

    /// <summary>The height below which a point of the grid is in shadow, in world metres.</summary>
    public float ShadowHeight(int x, int z) => Low + (1 - Stored[z * Size + x]) * Range;

    /// <summary>Whether the sun reaches a world position (inside this grid), by the nearest point of the grid.</summary>
    public bool Lit(Vector3 world)
    {
        var x = Math.Clamp((int)((world.X - Min.X) / Extent.X * Size), 0, Size - 1);
        var z = Math.Clamp((int)((world.Z - Min.Y) / Extent.Y * Size), 0, Size - 1);
        return world.Y + Bias >= ShadowHeight(x, z);
    }
}

/// <summary>
/// Shadows the ground casts on everything, at any distance. Shadow maps only reach a light's shadow distance, but a mountain's shadow is kilometres long and is seen from
/// further still; the ground is a height field, so its shadow can be swept across it once and looked up by any surface, however far. There are up to three grids: a fine one
/// over the terrain, one over the country round it, and a coarse one as far as the land carried on (<see cref="TerrainBeyond"/>) keeps its shape; past that it is nearly flat
/// and casts nothing worth drawing. The heights are sampled again only when the ground changes, the shadows swept
/// again only when the ground or the sun moves. A sweep takes many frames' worth of time, so when only the sun has moved it is done off the calling thread.
/// </summary>
public sealed class TerrainShadows
{
    const float Nothing = -1e5f;                   // where there is no ground
    static int _versions;

    int _groundSignature, _size;
    Vector3 _sun;
    long _sampledAt = long.MinValue;
    readonly List<(Vector2 Min, Vector2 Extent, float[] Heights)> _grounds = [];
    TerrainShadowLevel[] _levels = [];
    // Two sets of the large arrays, so a moving sun doesn't make new ones each time: the one _levels uses, and the one the next sweep writes.
    SweepBuffers _front = new(), _back = new();
    Task<TerrainShadowLevel[]>? _sweeping;
    Task<(List<(Vector2 Min, Vector2 Extent, float[] Heights)> Grounds, TerrainShadowLevel[] Levels, SweepBuffers Buffers, Vector3 Sun)>? _building;

    /// <summary>
    /// New or changed ground is sampled and swept in the background too (the interactive editor), the grids from before (none, for a scene just
    /// opened) returned until the new ones are ready: a big terrain's first shadows took well over a second of the frame. Off by default, so a
    /// capture, a test or a game has them in the first frame it draws.
    /// </summary>
    public static bool Background { get; set; }

    sealed class SweepBuffers
    {
        public float[]?[] Shadows = new float[]?[3], Stored = new float[]?[3];
    }

    /// <summary>
    /// The shadow grids for these terrains with the sun in a direction (towards it), <paramref name="size"/> points a side; empty when the sun is down or there is no ground.
    /// New or changed ground is swept before this returns. A sun that has only moved is swept in the background: the grids from before are returned until the new
    /// ones are ready. The arrays in what is returned are used again by a later sweep, so read them before calling this again.
    /// </summary>
    public TerrainShadowLevel[] Update(IReadOnlyList<Terrain> terrains, Vector3 toSun, int size)
    {
        toSun = Vector3.Normalize(toSun);
        if (toSun.Y <= 0.002f) return [];
        var casting = terrains.Where(t => t.CastShadows && t.Entity is not null).ToList();
        if (casting.Count == 0) return [];

        var signature = size;
        foreach (var t in casting)
            signature = HashCode.Combine(signature, t, t.HeightVersion, t.Entity!.Transform.WorldMatrix(), t.ContinueBeyondEdges, t.Beyond.Signature);

        // New ground finished in the background: it replaces what there was (and a sun sweep of the old ground is forgotten).
        if (_building is { IsCompleted: true } built)
        {
            _building = null;
            if (built.IsCompletedSuccessfully)
            {
                var (grounds, levels, buffers, sun) = built.Result;
                _grounds.Clear();
                _grounds.AddRange(grounds);
                (_sweeping, _front, _back, _sun, _levels) = (null, buffers, new SweepBuffers(), sun, levels);
                return _levels;
            }
        }
        var ground = signature != _groundSignature;
        // While the ground is being sculpted it changes every frame; the shadows catch up a few times a second.
        if (ground && _levels.Length > 0 && _size == size && Environment.TickCount64 - _sampledAt < 300) ground = false;
        if (ground && Background)
        {
            (_groundSignature, _size, _sampledAt) = (signature, size, Environment.TickCount64);
            var (buffers, sun) = (new SweepBuffers(), toSun);
            _building = Task.Run(() =>
            {
                var grounds = Sample(casting, size);
                return (grounds, Sweep([.. grounds], sun, buffers), buffers, sun);
            });
            return _levels;
        }
        if (ground)
        {
            (_groundSignature, _size, _sampledAt) = (signature, size, Environment.TickCount64);
            var grounds = Sample(casting, size);
            _grounds.Clear();
            _grounds.AddRange(grounds);
        }
        if (ground)
        {
            // A sweep still running is of the old ground: it is left to finish with its own arrays and forgotten.
            (_sweeping, _front, _back) = (null, new SweepBuffers(), new SweepBuffers());
            _sun = toSun;
            _levels = Sweep([.. _grounds], toSun, _front);
            return _levels;
        }
        if (_sweeping is { IsCompleted: true } done)
        {
            _levels = done.GetAwaiter().GetResult();
            (_front, _back) = (_back, _front);
            _sweeping = null;
            return _levels; // (the next sweep starts on a later call, once these have been read)
        }
        if (_sweeping is null && Vector3.Dot(toSun, _sun) < 0.999996f) // about a sixth of a degree
        {
            _sun = toSun;
            var (grounds, into) = (_grounds.ToArray(), _back);
            _sweeping = Task.Run(() => Sweep(grounds, toSun, into));
        }
        return _levels;
    }

    /// <summary>The terrains' heights on the grids, made fresh (safe on any thread: it only reads the terrains).</summary>
    static List<(Vector2 Min, Vector2 Extent, float[] Heights)> Sample(List<Terrain> terrains, int size)
    {
        var placed = terrains.Select(t =>
        {
            var world = t.Entity!.Transform.WorldMatrix();
            Matrix4x4.Invert(world, out var inverse);
            var half = new Vector2(t.Size.X, t.Size.Z) * 0.5f;
            Vector2 low = new(float.MaxValue), high = new(float.MinValue);
            foreach (var corner in new[] { new Vector3(-half.X, 0, -half.Y), new Vector3(half.X, 0, -half.Y), new Vector3(-half.X, 0, half.Y), new Vector3(half.X, 0, half.Y) })
            {
                var p = Vector3.Transform(corner, world);
                (low, high) = (Vector2.Min(low, new Vector2(p.X, p.Z)), Vector2.Max(high, new Vector2(p.X, p.Z)));
            }
            var reach = t.ContinueBeyondEdges ? Math.Min(t.Beyond.Reach, 30000) : 0;
            // Only as far as the carried-on land keeps relief enough to shade anything: past that the grid would be stretched for nothing.
            var shaped = t.Landscape != null || t.BeyondFarRelief > 0.4f ? reach : MathF.Min(reach, MathF.Max(t.BeyondDetail, 0) * 2 + 2000);
            return (Terrain: t, World: world, Inverse: inverse, Half: half, Low: low, High: high, Reach: reach, Shaped: shaped);
        }).ToList();

        // The fine grid: the smallest terrain and those near its size. The coarse one: everything, as far as it carries on.
        var smallest = placed.Min(p => p.Half.X * p.Half.Y);
        var close = placed.Where(p => p.Half.X * p.Half.Y <= smallest * 4).ToList();
        var nearLow = close.Select(p => p.Low).Aggregate(Vector2.Min);
        var nearHigh = close.Select(p => p.High).Aggregate(Vector2.Max);
        var pad = (nearHigh - nearLow) * 0.12f;
        (nearLow, nearHigh) = (nearLow - pad, nearHigh + pad);
        var farLow = placed.Select(p => p.Low - new Vector2(p.Shaped)).Aggregate(Vector2.Min);
        var farHigh = placed.Select(p => p.High + new Vector2(p.Shaped)).Aggregate(Vector2.Max);
        var midLow = Vector2.Max(placed.Select(p => p.Low - new Vector2(MathF.Min(p.Reach, 1500))).Aggregate(Vector2.Min), farLow);
        var midHigh = Vector2.Min(placed.Select(p => p.High + new Vector2(MathF.Min(p.Reach, 1500))).Aggregate(Vector2.Max), farHigh);

        float HeightAt(float x, float z)
        {
            var highest = Nothing;
            foreach (var p in placed)
            {
                var local = Vector3.Transform(new Vector3(x, p.World.M42, z), p.Inverse);
                var outside = Vector2.Max(new Vector2(MathF.Abs(local.X), MathF.Abs(local.Z)) - p.Half, Vector2.Zero);
                float h;
                if (outside == Vector2.Zero) h = p.Terrain.HeightAtLocal(local.X, local.Z);
                else if (p.Reach > 0 && outside.Length() <= p.Reach) h = p.Terrain.Beyond.HeightAt(local.X, local.Z);
                else continue;
                highest = MathF.Max(highest, Vector3.Transform(new Vector3(local.X, h, local.Z), p.World).Y);
            }
            return highest;
        }

        var made = new List<(Vector2 Min, Vector2 Extent, float[] Heights)>();
        void Grid(Vector2 low, Vector2 high, int most)
        {
            var points = Math.Min(most, size);
            var extent = Vector2.Max(high - low, Vector2.One);
            var cell = extent / points;
            var heights = new float[points * points];
            Parallel.For(0, points, z =>
            {
                for (var x = 0; x < points; x++) heights[z * points + x] = HeightAt(low.X + (x + 0.5f) * cell.X, low.Y + (z + 0.5f) * cell.Y);
            });
            made.Add((low, extent, heights));
        }
        Grid(nearLow, nearHigh, 2048);
        var previous = nearHigh - nearLow;
        foreach (var (low, high) in new[] { (midLow, midHigh), (farLow, farHigh) })
        {
            var wider = high - low;
            if (wider.X <= previous.X * 1.3f && wider.Y <= previous.Y * 1.3f) continue;
            Grid(low, high, 1024);
            previous = wider;
        }
        return made;
    }

    static TerrainShadowLevel[] Sweep((Vector2 Min, Vector2 Extent, float[] Heights)[] grounds, Vector3 toSun, SweepBuffers buffers)
    {
        var shadows = new float[grounds.Length][];
        // Coarsest first: what lies towards the sun beyond a grid reaches into it from the next one out.
        for (var level = grounds.Length - 1; level >= 0; level--)
        {
            var (low, extent, heights) = grounds[level];
            var size = (int)MathF.Round(MathF.Sqrt(heights.Length));
            var cell = extent / size;
            Func<float, float, float>? incoming = null;
            if (level + 1 < grounds.Length)
            {
                var (wideLow, wideExtent, wideHeights) = grounds[level + 1];
                var wide = shadows[level + 1];
                var wideSize = (int)MathF.Round(MathF.Sqrt(wideHeights.Length));
                incoming = (i, j) =>
                {
                    var at = (low + new Vector2(i + 0.5f, j + 0.5f) * cell - wideLow) / wideExtent * wideSize;
                    var x = (int)MathF.Floor(at.X);
                    var z = (int)MathF.Floor(at.Y);
                    if (x < 0 || z < 0 || x >= wideSize || z >= wideSize) return Nothing;
                    return MathF.Max(wideHeights[z * wideSize + x], wide[z * wideSize + x]);
                };
            }
            shadows[level] = buffers.Shadows[level] ??= new float[size * size];
            Cast(heights, size, cell, toSun, shadows[level], incoming);
        }

        var levels = new TerrainShadowLevel[grounds.Length];
        for (var level = 0; level < grounds.Length; level++)
        {
            var (low, extent, heights) = grounds[level];
            var size = (int)MathF.Round(MathF.Sqrt(heights.Length));
            float bottom = float.MaxValue, top = float.MinValue;
            foreach (var h in heights)
                if (h > Nothing / 2) (bottom, top) = (MathF.Min(bottom, h), MathF.Max(top, h));
            if (bottom > top) (bottom, top) = (0, 1);
            bottom -= 10;
            var range = top - bottom + 10;
            var stored = buffers.Stored[level] ??= new float[size * size];
            var shadow = shadows[level];
            for (var i = 0; i < stored.Length; i++) stored[i] = 1 - Math.Clamp((LitBelow(heights, shadow, size, i) - bottom) / range, 0, 1);
            var cell = MathF.Max(extent.X, extent.Y) / size;
            levels[level] = new TerrainShadowLevel(low, extent, size, stored, bottom, range, 0.5f + 0.5f * cell, 0.4f + 0.5f * cell, Interlocked.Increment(ref _versions)) { Ground = heights, Sun = toSun };
        }
        return levels;
    }

    /// <summary>
    /// The shadow height kept for point <paramref name="i"/>. A point in sun keeps it just under the lowest ground around it: the shader blends the grid between its
    /// points, and ground between two lit points can sit lower than the blend of their shadow heights (on any convex slope), which shadowed it in stripes along the
    /// grid. Points in shadow keep theirs, so shadow edges stay where they are.
    /// </summary>
    static float LitBelow(float[] heights, float[] shadow, int size, int i)
    {
        var h = heights[i];
        if (h <= Nothing / 2 || shadow[i] > h) return shadow[i];
        int x = i % size, z = i / size;
        var lowest = h;
        for (var dz = -1; dz <= 1; dz++)
            for (var dx = -1; dx <= 1; dx++)
            {
                int nx = x + dx, nz = z + dz;
                if (nx < 0 || nz < 0 || nx >= size || nz >= size) continue;
                var n = heights[nz * size + nx];
                if (n > Nothing / 2) lowest = MathF.Min(lowest, n);
            }
        return MathF.Min(shadow[i], lowest - 0.25f);
    }

    /// <summary>
    /// Sweeps a height field away from the sun: for each point, the height under which the ground between it and the sun hides it. <paramref name="heights"/> is row by row
    /// (z × <paramref name="size"/> + x) with <paramref name="cell"/> metres between points; <paramref name="incoming"/> gives what stands at points off the grid (in grid
    /// steps), if anything does.
    /// </summary>
    public static float[] Cast(float[] heights, int size, Vector2 cell, Vector3 toSun, Func<float, float, float>? incoming = null)
    {
        var shadow = new float[size * size];
        Cast(heights, size, cell, toSun, shadow, incoming);
        return shadow;
    }

    static void Cast(float[] heights, int size, Vector2 cell, Vector3 toSun, float[] shadow, Func<float, float, float>? incoming)
    {
        var level = new Vector2(toSun.X, toSun.Z).Length();
        if (level < 1e-4f)
        {
            Array.Fill(shadow, Nothing);
            return;
        }
        var rise = toSun.Y / level;
        // The way to the sun in grid steps; walk along whichever axis it crosses faster, one column at a time starting from the sun's side.
        var (gx, gz) = (toSun.X / cell.X, toSun.Z / cell.Y);
        var alongX = MathF.Abs(gx) >= MathF.Abs(gz);
        var (major, minor) = alongX ? (gx, gz) : (gz, gx);
        var towards = major >= 0 ? 1 : -1;
        var drift = minor / MathF.Abs(major);
        var (majorCell, minorCell) = alongX ? (cell.X, cell.Y) : (cell.Y, cell.X);
        var drop = MathF.Sqrt(majorCell * majorCell + drift * minorCell * drift * minorCell) * rise;

        int Index(int a, int b) => alongX ? b * size + a : a * size + b;
        for (var step = 0; step < size; step++)
        {
            var a = towards > 0 ? size - 1 - step : step;
            var from = a + towards;
            for (var b = 0; b < size; b++)
            {
                var at = b + drift;
                float standing;
                if (from < 0 || from >= size || at < 0 || at > size - 1)
                    standing = incoming is null ? Nothing : alongX ? incoming(from, at) : incoming(at, from);
                else
                {
                    var low = Math.Min((int)at, size - 2);
                    var t = at - low;
                    var (i, j) = (Index(from, low), Index(from, low + 1));
                    standing = MathF.Max(heights[i], shadow[i]) * (1 - t) + MathF.Max(heights[j], shadow[j]) * t;
                }
                shadow[Index(a, b)] = MathF.Max(standing - drop, Nothing);
            }
        }
    }
}
