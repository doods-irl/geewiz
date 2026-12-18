using System.Numerics;
using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>Where a <see cref="WaterBody"/>'s water goes inside its box.</summary>
public enum WaterSpread
{
    /// <summary>It spreads from the point under the object over the ground that is below the surface, and stops where the ground rises: a lake fills its own basin, and a hollow that isn't joined to it stays dry.</summary>
    Basin,
    /// <summary>Every place in the box where the ground is below the surface has water (separate hollows each get theirs, like the tide coming in).</summary>
    Everywhere,
}

/// <summary>
/// A lake, pond or pool held by a box. Put the object where the lake is and give it a <see cref="Box"/>: the water's surface is the box's top (or lower, with
/// <see cref="Fill"/>) and it can reach no further than the box's sides or down past its bottom, so lakes at different heights are just boxes at different heights.
/// Over a terrain it finds its own shore: it spreads from the point under the object across the ground that lies below the surface (<see cref="WaterSpread.Basin"/>) and stops
/// where the ground rises, so the water follows the basin's outline, is deepest where the ground is lowest, and gets foam and clear shallows along its edge. Ground that is
/// not under the surface stays dry however big the box is, and a hollow that is separate from the lake does not fill. With no terrain under it, it is a pool as deep as its box.
/// Everything else (waves, colour, foam, floating things, being under water) is the <see cref="Water"/> component's, and the lake lets the terrain's shape be adjusted to it:
/// <see cref="FitToBasin"/> sizes the box to the basin and <see cref="DigBasin"/> cuts a lake bed into flat ground. The box does not turn with the object (it stays square to the world).
/// </summary>
public sealed class WaterBody : Water
{
    // ---------------------------------------------------------------- the box

    /// <summary>The box's width (x), height (y) and depth (z), in metres, centred on the object. The surface is at its top; water gets no deeper than its bottom.</summary>
    public Vector3 Box { get; set; } = new(80, 10, 80);

    /// <summary>How full the box is: 1 puts the surface at its top, 0.5 half way. Change it to raise or lower the lake without moving it (a flood, a tide, a draining reservoir).</summary>
    public float Fill { get; set; } = 1;

    /// <summary>Whether the water spreads over only the basin under the object or over every low place in the box.</summary>
    public WaterSpread Spread { get; set; } = WaterSpread.Basin;

    public WaterBody()
    {
        // A lake is calmer than the sea.
        WaveHeight = 0.12f;
        WaveLength = 6;
        Choppiness = 0.35f;
        Clarity = 3.5f;
        FoamAmount = 0.5f;
        FoamShoreWidth = 0.6f;
        Ripples = 0.8f;
    }

    // ---------------------------------------------------------------- where it is

    /// <summary>The bottom of the box (world Y).</summary>
    [JsonIgnore, Hide] public float Floor => (Entity?.Transform.WorldPosition().Y ?? 0) - MathF.Max(Box.Y, 0.01f) / 2;

    /// <summary>The still surface's height (world Y): the bottom plus <see cref="Fill"/> of the box's height.</summary>
    [JsonIgnore, Hide] public override float Level => Floor + MathF.Max(Box.Y, 0.01f) * Math.Clamp(Fill, 0, 1);

    /// <summary>The middle of the box on the ground (world x and z).</summary>
    Vector2 Centre => Entity is null ? Vector2.Zero : new Vector2(Entity.Transform.WorldPosition().X, Entity.Transform.WorldPosition().Z);

    /// <summary>The box as a world rectangle: x and z of its corner, then its width and depth.</summary>
    [JsonIgnore, Hide] public Vector4 Footprint => new(Centre.X - Box.X / 2, Centre.Y - Box.Z / 2, MathF.Max(Box.X, 0.01f), MathF.Max(Box.Z, 0.01f));

    /// <summary>The box in the world: the lowest corner and the highest.</summary>
    [JsonIgnore, Hide]
    public (Vector3 Min, Vector3 Max) Bounds
    {
        get
        {
            var at = Entity?.Transform.WorldPosition() ?? Vector3.Zero;
            var half = new Vector3(MathF.Max(Box.X, 0.01f), MathF.Max(Box.Y, 0.01f), MathF.Max(Box.Z, 0.01f)) / 2;
            return (at - half, at + half);
        }
    }

    // ---------------------------------------------------------------- the lake's outline, from the terrain

    sealed record Basin(Vector4 Rect, int Resolution, float[] Ground, bool[] Flooded, float Level, float Floor);

    int Resolution => Quality switch { WaterQuality.Low => 192, WaterQuality.High => 768, _ => 512 };   // (a big lake at 256 showed its pictures' squares)

    Basin? _basin;

    /// <summary>
    /// Works out which ground in <paramref name="rect"/> the water covers when its surface is at <paramref name="level"/>: <see cref="WaterSpread"/> decides how far it spreads.
    /// The ground of each cell is the highest of the scene's terrains (negative infinity where there is none).
    /// </summary>
    static readonly (int, int)[] Neighbours = [(1, 0), (-1, 0), (0, 1), (0, -1)];

    Basin Flood(Vector4 rect, int resolution, float level, float floor, WaterSpread spread, Vector2 seed)
    {
        var terrains = Entity?.Scene?.Active<Terrain>().Where(t => t.Enabled && t.Entity!.IsActiveInHierarchy()).ToArray() ?? [];
        var ground = new float[resolution * resolution];
        // The ground under every cell, rows side by side on several threads (reading heights is safe from any thread).
        Parallel.For(0, resolution, j =>
        {
            for (var i = 0; i < resolution; i++)
            {
                var point = new Vector3(rect.X + (i + 0.5f) / resolution * rect.Z, 0, rect.Y + (j + 0.5f) / resolution * rect.W);
                var best = float.NegativeInfinity;
                foreach (var terrain in terrains)
                    if (terrain.TryGround(point, out var h, out _, withNormal: false) && h > best) best = h;
                ground[j * resolution + i] = best;
            }
        });

        var flooded = new bool[ground.Length];
        bool Under(int index) => ground[index] < level - 0.005f;
        if (spread == WaterSpread.Everywhere)
        {
            for (var k = 0; k < ground.Length; k++) flooded[k] = Under(k);
            return new Basin(rect, resolution, ground, flooded, level, floor);
        }

        // From the cell under the object, if it is below the surface; otherwise from the lowest cell in the box.
        var start = -1;
        var si = (int)((seed.X - rect.X) / rect.Z * resolution);
        var sj = (int)((seed.Y - rect.Y) / rect.W * resolution);
        if (si >= 0 && sj >= 0 && si < resolution && sj < resolution && Under(sj * resolution + si)) start = sj * resolution + si;
        else
        {
            // The lowest ground there actually is (places with no terrain under them don't count: they are no basin), or if there is no terrain at all, the middle.
            var lowest = float.PositiveInfinity;
            for (var k = 0; k < ground.Length; k++)
                if (!float.IsNegativeInfinity(ground[k]) && ground[k] < lowest && Under(k)) { lowest = ground[k]; start = k; }
            if (start < 0 && ground.All(float.IsNegativeInfinity)) start = (resolution / 2) * resolution + resolution / 2;
        }
        if (start < 0) return new Basin(rect, resolution, ground, flooded, level, floor);

        var queue = new Queue<int>();
        queue.Enqueue(start);
        flooded[start] = true;
        while (queue.Count > 0)
        {
            var at = queue.Dequeue();
            int x = at % resolution, z = at / resolution;
            foreach (var (dx, dz) in Neighbours)
            {
                int nx = x + dx, nz = z + dz;
                if (nx < 0 || nz < 0 || nx >= resolution || nz >= resolution) continue;
                var next = nz * resolution + nx;
                if (flooded[next] || !Under(next)) continue;
                flooded[next] = true;
                queue.Enqueue(next);
            }
        }
        return new Basin(rect, resolution, ground, flooded, level, floor);
    }

    /// <summary>The basin as the box and the terrain make it now (made again by <see cref="PrepareDepth"/> when either changes).</summary>
    Basin? Current
    {
        get
        {
            // A change to the box, the fill or the spread shows at once; a change to the terrain within a tenth of a second.
            var own = HashCode.Combine(Box, Fill, Spread, Quality, Centre, Entity?.Transform.WorldPosition().Y ?? 0);
            if (own != _ownSignature)
            {
                _ownSignature = own;
                Rebuild();
            }
            _ = DepthPicture; // makes sure it is up to date
            return _basin;
        }
    }

    int _ownSignature;

    /// <inheritdoc/>
    protected override void CopiedFromWater(Water original)
    {
        if (original is WaterBody body) (_basin, _ownSignature) = (body._basin, body._ownSignature);
    }

    // ---------------------------------------------------------------- the depth picture

    /// <inheritdoc/>
    protected override float DeepestDepth => MathF.Max(Box.Y, 0.5f);

    /// <inheritdoc/>
    protected override bool Bounded => true;

    /// <inheritdoc/>
    protected override void AddToDepthSignature(ref HashCode h)
    {
        h.Add(Box); h.Add(Fill); h.Add(Spread); h.Add(Quality); h.Add(Centre);
        h.Add(Entity?.Transform.WorldPosition().Y ?? 0);
    }

    /// <inheritdoc/>
    protected override void BuildDepth()
    {
        var rect = Footprint;
        var longest = MathF.Max(rect.Z, rect.W);
        // Finer than a quarter of a metre is wasted; a huge lake gets the picture's full size.
        var resolution = Math.Clamp((int)MathF.Ceiling(longest / 0.25f), 32, Resolution);
        var level = Level;
        var basin = Flood(rect, resolution, level, Floor, Spread, Centre);
        _basin = basin;

        var pixels = new byte[resolution * resolution * 4];
        var span = MathF.Max(Box.Y, 0.5f);
        for (var k = 0; k < basin.Ground.Length; k++)
        {
            var depth = basin.Flooded[k] ? MathF.Min(level - MathF.Max(basin.Ground[k], basin.Floor), span) : 0;
            depth = MathF.Max(depth, 0);
            var p = k * 4;
            pixels[p] = (byte)MathF.Round(Math.Clamp(depth / 4, 0, 1) * 255);
            pixels[p + 1] = (byte)MathF.Round(Math.Clamp(depth / span, 0, 1) * 255);
            pixels[p + 2] = basin.Flooded[k] ? (byte)255 : (byte)0;
            pixels[p + 3] = 255;
        }
        StoreDepth(resolution, pixels, rect);
    }

    /// <inheritdoc/>
    internal override (Matrix4x4 World, Vector3 Min, Vector3 Max) Placement(Vector3 camera)
    {
        var rect = Footprint;
        var level = Level;
        var reach = Waves.Amplitude * 2 + 2;
        var matrix = Matrix4x4.CreateScale(rect.Z, 1, rect.W) * Matrix4x4.CreateTranslation(rect.X + rect.Z / 2, level, rect.Y + rect.W / 2);
        return (matrix, new Vector3(rect.X, level - reach, rect.Y), new Vector3(rect.X + rect.Z, level + reach, rect.Y + rect.W));
    }

    // ---------------------------------------------------------------- asking about it

    /// <summary>Whether a point of the world is over this lake's water: inside the box and over a place the water reaches.</summary>
    public override bool Contains(Vector3 world)
    {
        if (Entity is null) return false;
        var rect = Footprint;
        if (world.X < rect.X || world.Z < rect.Y || world.X > rect.X + rect.Z || world.Z > rect.Y + rect.W) return false;
        if (Current is not { } basin) return false;
        var i = Math.Clamp((int)((world.X - rect.X) / rect.Z * basin.Resolution), 0, basin.Resolution - 1);
        var j = Math.Clamp((int)((world.Z - rect.Y) / rect.W * basin.Resolution), 0, basin.Resolution - 1);
        return basin.Flooded[j * basin.Resolution + i];
    }

    /// <summary>How deep the water is over the ground at a point (0 where it is dry, outside the lake, or above the surface).</summary>
    public override float DepthAt(Vector3 world)
    {
        if (!Contains(world)) return 0;
        var basin = Current!;
        var rect = basin.Rect;
        var i = Math.Clamp((int)((world.X - rect.X) / rect.Z * basin.Resolution), 0, basin.Resolution - 1);
        var j = Math.Clamp((int)((world.Z - rect.Y) / rect.W * basin.Resolution), 0, basin.Resolution - 1);
        var ground = MathF.Max(basin.Ground[j * basin.Resolution + i], basin.Floor);
        return MathF.Max(0, HeightAt(world) - ground);
    }

    /// <summary>How much of the box's footprint the water covers, in square metres (0 if there is no scene or the lake is dry).</summary>
    [JsonIgnore, Hide]
    public float Area
    {
        get
        {
            if (Current is not { } basin) return 0;
            var count = 0;
            foreach (var wet in basin.Flooded) if (wet) count++;
            return count * (basin.Rect.Z / basin.Resolution) * (basin.Rect.W / basin.Resolution);
        }
    }

    /// <summary>How deep the water is at its deepest, in metres.</summary>
    [JsonIgnore, Hide]
    public float DeepestPoint
    {
        get
        {
            if (Current is not { } basin) return 0;
            var deepest = 0f;
            for (var k = 0; k < basin.Ground.Length; k++)
                if (basin.Flooded[k]) deepest = MathF.Max(deepest, MathF.Min(basin.Level - MathF.Max(basin.Ground[k], basin.Floor), Box.Y));
            return deepest;
        }
    }

    /// <summary>
    /// The lake's outline at the surface, as short segments between the water and the dry ground (for the Scene view to draw). Empty when it has no water. Edges where the water meets the
    /// side of the box are included.
    /// </summary>
    public IReadOnlyList<(Vector3 A, Vector3 B)> Shore
    {
        get
        {
            var segments = new List<(Vector3, Vector3)>();
            if (Current is not { } basin) return segments;
            var res = basin.Resolution;
            float cx = basin.Rect.Z / res, cz = basin.Rect.W / res;
            bool Wet(int x, int z) => x >= 0 && z >= 0 && x < res && z < res && basin.Flooded[z * res + x];
            for (var z = 0; z < res; z++)
                for (var x = 0; x < res; x++)
                {
                    if (!Wet(x, z)) continue;
                    float x0 = basin.Rect.X + x * cx, x1 = x0 + cx, z0 = basin.Rect.Y + z * cz, z1 = z0 + cz;
                    var y = basin.Level;
                    if (!Wet(x - 1, z)) segments.Add((new Vector3(x0, y, z0), new Vector3(x0, y, z1)));
                    if (!Wet(x + 1, z)) segments.Add((new Vector3(x1, y, z0), new Vector3(x1, y, z1)));
                    if (!Wet(x, z - 1)) segments.Add((new Vector3(x0, y, z0), new Vector3(x1, y, z0)));
                    if (!Wet(x, z + 1)) segments.Add((new Vector3(x0, y, z1), new Vector3(x1, y, z1)));
                }
            return segments;
        }
    }

    // ---------------------------------------------------------------- shaping the box and the land to each other

    /// <summary>
    /// Sizes and centres the box to the basin the water fills at its current level (looking up to <paramref name="reach"/> times the box's size round it), with
    /// <paramref name="margin"/> metres to spare. Returns false when no water fills anything there (the terrain is above the surface, or there is none), or when the water runs out of
    /// the search area (an open sea rather than a lake: the box is left as it was).
    /// </summary>
    public bool FitToBasin(float margin = 4, float reach = 4)
    {
        if (Entity is null) return false;
        var rect = Footprint;
        var centre = Centre;
        var search = new Vector4(centre.X - rect.Z * reach / 2, centre.Y - rect.W * reach / 2, MathF.Min(rect.Z * reach, 4000), MathF.Min(rect.W * reach, 4000));
        search.X = centre.X - search.Z / 2;
        search.Y = centre.Y - search.W / 2;
        var resolution = 384;
        var basin = Flood(search, resolution, Level, float.NegativeInfinity, WaterSpread.Basin, centre);

        int x0 = resolution, z0 = resolution, x1 = -1, z1 = -1;
        for (var k = 0; k < basin.Flooded.Length; k++)
        {
            if (!basin.Flooded[k]) continue;
            int x = k % resolution, z = k / resolution;
            (x0, x1, z0, z1) = (Math.Min(x0, x), Math.Max(x1, x), Math.Min(z0, z), Math.Max(z1, z));
        }
        if (x1 < 0) return false;
        // Touching the edge of what was searched means the water goes on: that is not a lake.
        if (x0 == 0 || z0 == 0 || x1 == resolution - 1 || z1 == resolution - 1) return false;

        var cellX = search.Z / resolution;
        var cellZ = search.W / resolution;
        float minX = search.X + x0 * cellX - margin, maxX = search.X + (x1 + 1) * cellX + margin;
        float minZ = search.Y + z0 * cellZ - margin, maxZ = search.Y + (z1 + 1) * cellZ + margin;

        // Deep enough for the lowest ground the water covers, and the box's top stays at the surface.
        var lowest = float.PositiveInfinity;
        for (var k = 0; k < basin.Ground.Length; k++) if (basin.Flooded[k]) lowest = MathF.Min(lowest, basin.Ground[k]);
        var level = Level;
        var height = MathF.Max(level - lowest + 1, 1);

        var position = Entity.Transform.WorldPosition();
        var fill = Math.Clamp(Fill, 0.01f, 1);
        // Keep the surface where it is: the bottom goes to (level − fill's share of the new height).
        var floor = level - height * fill;
        Entity.Transform.SetWorldPosition(new Vector3((minX + maxX) / 2, floor + height / 2, (minZ + maxZ) / 2));
        Box = new Vector3(maxX - minX, height, maxZ - minZ);
        _ = position;
        Rebuild();
        return true;
    }

    /// <summary>
    /// Cuts a lake bed into the terrain under the box: a smooth bowl <paramref name="depth"/> metres deep in the middle that reaches the surface at the box's sides (an ellipse in the box),
    /// with the banks beyond eased down to it over <paramref name="bankWidth"/> metres. Only ever lowers ground. Returns how many grid points changed. Undo by restoring
    /// <see cref="Terrain.Capture"/> taken before.
    /// </summary>
    public int DigBasin(Terrain terrain, float depth = 4, float bankWidth = 10)
    {
        if (Entity is null || terrain.Entity is null) return 0;
        var level = Level;
        var centre = Centre;
        var rect = Footprint;
        var halfX = MathF.Max(rect.Z / 2, 0.5f);
        var halfZ = MathF.Max(rect.W / 2, 0.5f);
        var reach = MathF.Max(bankWidth, 0.1f);
        var terrainWorld = terrain.Entity.Transform.WorldMatrix();
        if (!Matrix4x4.Invert(terrainWorld, out var terrainInverse)) return 0;
        var res = terrain.Resolution;

        var lo = Vector3.Transform(new Vector3(centre.X - halfX - reach, 0, centre.Y - halfZ - reach), terrainInverse);
        var hi = Vector3.Transform(new Vector3(centre.X + halfX + reach, 0, centre.Y + halfZ + reach), terrainInverse);
        int x0 = Math.Clamp((int)MathF.Floor((MathF.Min(lo.X, hi.X) / terrain.Size.X + 0.5f) * (res - 1)) - 1, 0, res - 1);
        int x1 = Math.Clamp((int)MathF.Ceiling((MathF.Max(lo.X, hi.X) / terrain.Size.X + 0.5f) * (res - 1)) + 1, 0, res - 1);
        int z0 = Math.Clamp((int)MathF.Floor((MathF.Min(lo.Z, hi.Z) / terrain.Size.Z + 0.5f) * (res - 1)) - 1, 0, res - 1);
        int z1 = Math.Clamp((int)MathF.Ceiling((MathF.Max(lo.Z, hi.Z) / terrain.Size.Z + 0.5f) * (res - 1)) + 1, 0, res - 1);

        var changed = 0;
        for (var gz = z0; gz <= z1; gz++)
            for (var gx = x0; gx <= x1; gx++)
            {
                var local = new Vector3((gx / (float)(res - 1) - 0.5f) * terrain.Size.X, 0, (gz / (float)(res - 1) - 0.5f) * terrain.Size.Z);
                var world = Vector3.Transform(local, terrainWorld);
                float u = (world.X - centre.X) / halfX, v = (world.Z - centre.Y) / halfZ;
                var r = MathF.Sqrt(u * u + v * v);
                float target, weight;
                if (r <= 1)
                {
                    target = level - depth * (1 - r * r);
                    weight = 1;
                }
                else
                {
                    // Beyond the rim: the ground is brought down to the rim's height and eased back out to what was there.
                    var beyond = (r - 1) * MathF.Min(halfX, halfZ);
                    if (beyond >= reach) continue;
                    var t = beyond / reach;
                    weight = 1 - t * t * (3 - 2 * t);
                    target = level;
                }
                var current = terrain.HeightAtGrid(gx, gz);
                var targetLocal = Vector3.Transform(new Vector3(world.X, target, world.Z), terrainInverse).Y;
                if (targetLocal >= current) continue;
                var next = current + (targetLocal - current) * weight;
                if (MathF.Abs(next - current) < 1e-4f) continue;
                terrain.SetHeightAtGrid(gx, gz, MathF.Max(next, 0));
                changed++;
            }
        if (changed > 0) terrain.Refresh();
        return changed;
    }
}
