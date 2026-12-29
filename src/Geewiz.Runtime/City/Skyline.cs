using System.Numerics;
using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>
/// A city of towers made for you: fill a rectangle with blocks of buildings that stand on the terrain under them, taller towards the middle, with podiums, setbacks and crowns, glass or
/// concrete facades, and windows that light up as the sun goes down. It is one component and one shader, a few thousand triangles for a whole downtown, so it is for skylines seen from
/// a distance or from a street. The towers keep off water (a harbour or lake in the way stays clear), follow the ground's slope, and make the same city for the same <see cref="Seed"/>.
/// </summary>
public sealed class Skyline : Component, IInstanceLayers
{
    // ---------------------------------------------------------------- where

    /// <summary>The width and depth of the area the city fills, in metres, centred on the object (it stays square to the world).</summary>
    [Tooltip("The width and depth of the area the city fills, in metres, centred on this object")]
    public Vector2 Area { get; set; } = new(600, 600);

    /// <summary>How far apart the middles of the buildings are, in metres (one building to a block).</summary>
    [Range(15, 120), Tooltip("The size of a city block: one building stands in each")]
    public float BlockSize { get; set; } = 44;

    /// <summary>The width of the streets between the blocks, in metres.</summary>
    [Range(0, 40), Tooltip("The width of the streets between buildings")]
    public float StreetWidth { get; set; } = 12;

    /// <summary>The same number always makes the same city.</summary>
    public int Seed { get; set; } = 1;

    // ---------------------------------------------------------------- how tall

    [Min(4), Tooltip("The lowest a building gets, in metres")]
    public float MinHeight { get; set; } = 14;

    [Min(4), Tooltip("The tallest a tower gets, in metres")]
    public float MaxHeight { get; set; } = 160;

    /// <summary>0: heights are scattered evenly over the area. 1: the tall ones are in the middle and the buildings fall away towards the edge, like a downtown.</summary>
    [Range(0, 1), Tooltip("0 scatters heights evenly; 1 puts the tall towers in the middle and lets the city fall away to its edge")]
    public float CoreBias { get; set; } = 0.7f;

    /// <summary>How much of the area is built on: blocks left empty are parks and plazas.</summary>
    [Range(0, 1), Tooltip("How much of the area is built on; the rest is parks and plazas")]
    public float Density { get; set; } = 0.9f;

    /// <summary>How many of the tall towers get a setback podium and a crown; 0 plain boxes.</summary>
    [Range(0, 1), Tooltip("How many towers get a podium and a stepped crown (0 is plain boxes)")]
    public float Detail { get; set; } = 0.7f;

    // ---------------------------------------------------------------- on the land

    /// <summary>Leave out blocks whose ground is under water (a harbour, a lake, the sea), so nothing stands in it.</summary>
    [Tooltip("Leave out blocks whose ground is under water")]
    public bool AvoidWater { get; set; } = true;

    /// <summary>Leave out blocks that stand on ground steeper than this many degrees (across the block).</summary>
    [Range(0, 60), Tooltip("Leave out blocks on ground steeper than this, in degrees")]
    public float MaxSlope { get; set; } = 18;

    /// <summary>How far, in metres, the buildings reach below their lowest corner so none floats on a slope.</summary>
    [Range(0, 20), Tooltip("How far the buildings reach down below the ground, so none floats on a slope")]
    public float Foundation { get; set; } = 6;

    // ---------------------------------------------------------------- look

    [Tooltip("The colour of concrete and stone walls")]
    public Vector4 Concrete { get; set; } = new(0.72f, 0.7f, 0.66f, 1);

    [Tooltip("The colour of glass: the dark, reflecting windows and curtain walls")]
    public Vector4 Glass { get; set; } = new(0.16f, 0.27f, 0.36f, 1);

    /// <summary>How many buildings are glass towers, not concrete ones.</summary>
    [Range(0, 1), Tooltip("How many buildings are glass towers (the rest are concrete with windows)")]
    public float GlassShare { get; set; } = 0.55f;

    /// <summary>How much buildings differ in colour: 0 all the same, 1 a different tint each (pastels, cream, sand, pale blue).</summary>
    [Range(0, 1), Tooltip("How much the buildings' colours differ from each other")]
    public float Variety { get; set; } = 0.5f;

    /// <summary>How much of the windows are lit once it is dark (an office and apartment mix), and how bright.</summary>
    [Range(0, 1), Tooltip("How many windows are lit when it is dark")]
    public float LitWindows { get; set; } = 0.55f;

    [Range(0, 8), Tooltip("How bright lit windows are (above 1 they glow with Bloom)")]
    public float Glow { get; set; } = 1.6f;

    /// <summary>When the lights come on: -1 follows the sky (they come on at dusk), 0 never, 1 always.</summary>
    [Range(-1, 1), Tooltip("-1: the lights come on at dusk by themselves; 0 never; 1 always")]
    public float NightLights { get; set; } = -1;

    [Range(0, 1), Tooltip("How shiny the glass is: how much of the sky and its surroundings it reflects")]
    public float Smoothness { get; set; } = 0.78f;

    /// <summary>How far from the camera, in metres, the buildings are drawn.</summary>
    [Range(100, 20000), Tooltip("How far from the camera the buildings are drawn, in metres")]
    public float DrawDistance { get; set; } = 6000;

    public bool CastShadows { get; set; } = true;
    public bool ReceiveShadows { get; set; } = true;

    // ---------------------------------------------------------------- what was made

    /// <summary>How many buildings there are.</summary>
    [JsonIgnore, Hide] public int Buildings { get; private set; }

    /// <summary>How many triangles all of them come to.</summary>
    [JsonIgnore, Hide] public int Triangles { get; private set; }

    /// <summary>The height of the tallest building, in metres (above its ground).</summary>
    [JsonIgnore, Hide] public float Tallest { get; private set; }

    /// <summary>Makes the city again at once (after changing the terrain or the water).</summary>
    public void Rebuild()
    {
        _signature = 0;
        _checkedAt = 0;
    }

    // ---------------------------------------------------------------- making it

    const int ChunkBlocks = 8; // blocks to a side in one piece of mesh: one draw each, culled by the camera

    readonly List<(Mesh Mesh, InstanceField Field)> _chunks = [];
    int _signature;
    long _checkedAt;
    InstanceLayer[] _layers = [];

    /// <summary>The ground's height (world Y) at a point from the scene's terrains, or null where there is none.</summary>
    float? Ground(Terrain[] terrains, float x, float z)
    {
        float? best = null;
        var point = new Vector3(x, 0, z);
        foreach (var terrain in terrains)
            if (terrain.TryGround(point, out var h, out _, withNormal: false) && (best is null || h > best)) best = h;
        return best;
    }

    int ComputeSignature(Terrain[] terrains)
    {
        var h = new HashCode();
        h.Add(Area); h.Add(BlockSize); h.Add(StreetWidth); h.Add(Seed); h.Add(MinHeight); h.Add(MaxHeight); h.Add(CoreBias); h.Add(Density); h.Add(Detail);
        h.Add(AvoidWater); h.Add(MaxSlope); h.Add(Foundation);
        h.Add(Entity?.Transform.WorldPosition() ?? Vector3.Zero);
        foreach (var terrain in terrains) h.Add(terrain.Version);
        if (AvoidWater && Entity?.Scene is { } scene)
            foreach (var water in scene.Active<Water>())
                if (water.Enabled) { h.Add(water.Level); h.Add(water.Infinite); h.Add(water is WaterBody b ? b.Box : Vector3.Zero); }
        return h.ToHashCode() | 1;
    }

    void Prepare()
    {
        var now = Environment.TickCount64;
        if (_chunks.Count > 0 && now - _checkedAt < 500) return;
        _checkedAt = now;
        var terrains = Entity?.Scene?.Active<Terrain>().Where(t => t.Enabled).ToArray() ?? [];
        var signature = ComputeSignature(terrains);
        if (signature == _signature) return;
        _signature = signature;
        Make(terrains);
    }

    static float Hash(int a, int b, int c)
    {
        unchecked
        {
            var h = (uint)(a * 374761393 + b * 668265263 + c * 1274126177);
            h = (h ^ (h >> 13)) * 1274126177u;
            return ((h ^ (h >> 16)) & 0xFFFFFF) / (float)0x1000000;
        }
    }

    void Make(Terrain[] terrains)
    {
        _chunks.Clear();
        var centre = Entity?.Transform.WorldPosition() ?? Vector3.Zero;
        var block = MathF.Max(BlockSize, 8);
        var cellsX = Math.Max((int)(Area.X / block), 1);
        var cellsZ = Math.Max((int)(Area.Y / block), 1);
        var origin = new Vector2(centre.X - cellsX * block / 2, centre.Z - cellsZ * block / 2);
        var scene = Entity?.Scene;
        var surfaces = AvoidWater && scene is not null ? scene.Active<Water>().Where(w => w.Enabled).Cast<IWaterSurface>().Concat(scene.Active<River>().Where(r => r.Enabled)).Concat(FlowingWater.In(scene).Waters).ToList() : [];

        var builders = new Dictionary<(int, int), (MeshBuilder Builder, int Count)>();
        int buildings = 0, triangles = 0, id = 0;
        float tallest = 0;
        var half = new Vector2(cellsX * block / 2, cellsZ * block / 2);
        for (var bz = 0; bz < cellsZ; bz++)
            for (var bx = 0; bx < cellsX; bx++)
            {
                var r0 = Hash(Seed, bx, bz);
                var cx = origin.X + (bx + 0.5f) * block;
                var cz = origin.Y + (bz + 0.5f) * block;
                var dx = (cx - centre.X) / half.X;
                var dz = (cz - centre.Z) / half.Y;
                var core = Math.Clamp(1 - (dx * dx + dz * dz), 0, 1);                         // 1 in the middle, 0 at the edge
                // Fewer buildings towards the edge as well as lower ones.
                if (r0 > Density * (0.55f + 0.45f * MathF.Sqrt(core) * CoreBias + 0.45f * (1 - CoreBias))) continue;

                var footprintShare = 0.62f + 0.38f * Hash(Seed + 1, bx, bz);
                var width = MathF.Max(block - StreetWidth, 4) * footprintShare;
                var depth = MathF.Max(block - StreetWidth, 4) * (0.62f + 0.38f * Hash(Seed + 2, bx, bz));
                var jitterX = (Hash(Seed + 3, bx, bz) - 0.5f) * MathF.Max(block - StreetWidth - width, 0);
                var jitterZ = (Hash(Seed + 4, bx, bz) - 0.5f) * MathF.Max(block - StreetWidth - depth, 0);
                var (px, pz) = (cx + jitterX, cz + jitterZ);

                // The ground under the footprint: its lowest and highest points, and so how steep.
                float low = float.MaxValue, high = float.MinValue;
                var sampled = 0;
                foreach (var (sx, sz) in new[] { (-1f, -1f), (1f, -1f), (1f, 1f), (-1f, 1f), (0f, 0f) })
                {
                    if (Ground(terrains, px + sx * width / 2, pz + sz * depth / 2) is not { } g) continue;
                    low = MathF.Min(low, g);
                    high = MathF.Max(high, g);
                    sampled++;
                }
                if (sampled == 0) { low = high = centre.Y; }
                var run = MathF.Max(width, depth);
                if (MathF.Atan((high - low) / run) * 180 / MathF.PI > MaxSlope) continue;
                if (surfaces.Count > 0)
                {
                    var wet = false;
                    foreach (var (sx, sz) in new[] { (0f, 0f), (-1f, -1f), (1f, -1f), (1f, 1f), (-1f, 1f) })
                    {
                        var p = new Vector3(px + sx * width / 2, low, pz + sz * depth / 2);
                        if (WaterSurface.At(surfaces, p) is { } water && water.HeightAt(p) > low - 0.05f) { wet = true; break; }
                    }
                    if (wet) continue;
                }

                var weight = Math.Clamp(Hash(Seed + 5, bx, bz) * (1 - CoreBias) + core * CoreBias * (0.3f + 0.7f * Hash(Seed + 6, bx, bz)), 0, 1);
                var height = MinHeight + (MaxHeight - MinHeight) * MathF.Pow(weight, 1.25f);
                var baseY = low - Foundation;
                var chunk = (bx / ChunkBlocks, bz / ChunkBlocks);
                if (!builders.TryGetValue(chunk, out var entry)) builders[chunk] = entry = (new MeshBuilder(), 0);
                AddBuilding(entry.Builder, ++id, px, pz, width, depth, baseY, Foundation + (high - low) + height, Hash(Seed + 7, bx, bz), Detail);
                builders[chunk] = (entry.Builder, entry.Count + 1);
                buildings++;
                tallest = MathF.Max(tallest, height);
            }

        foreach (var (_, entry) in builders.OrderBy(b => b.Key))
        {
            var mesh = entry.Builder.ToMesh("Skyline");
            triangles += mesh.TriangleCount;
            var field = new InstanceField();
            field.Build([Matrix4x4.Identity], mesh);
            field.SetMesh(mesh, []);
            _chunks.Add((mesh, field));
        }
        (Buildings, Triangles, Tallest) = (buildings, triangles, tallest);
        _layers = [];
    }

    /// <summary>
    /// One building: a shaft (a box), sometimes on a wider podium and under a stepped crown with a mast. Walls carry their building's number and their distance along them
    /// in UV.x (number × 256 + metres along), and their height above the foundation's bottom in UV.y, so the shader can lay out windows and tell buildings apart.
    /// </summary>
    static void AddBuilding(MeshBuilder b, int id, float x, float z, float width, float depth, float baseY, float height, float r, float detail)
    {
        var top = baseY + height;
        var tiers = new List<(float W, float D, float Y0, float Y1)>();
        var tall = height > 55 && r < detail;
        if (tall)
        {
            // A podium the whole footprint, then the tower set back from it, then a crown.
            var podium = MathF.Min(height * 0.14f, 16);
            var inset = 0.58f + 0.3f * Hash(id, 11, 3);
            var crown = MathF.Min(height * 0.07f, 12);
            tiers.Add((width, depth, baseY, baseY + podium));
            tiers.Add((width * inset, depth * inset, baseY + podium, top - crown));
            tiers.Add((width * inset * 0.7f, depth * inset * 0.7f, top - crown, top));
            if (height > 110 && Hash(id, 5, 9) < 0.45f) tiers.Add((MathF.Max(width * 0.06f, 1), MathF.Max(depth * 0.06f, 1), top, top + height * 0.12f));
        }
        else if (height > 30 && r < 0.5f)
        {
            var step = baseY + height * (0.55f + 0.2f * Hash(id, 2, 8));
            tiers.Add((width, depth, baseY, step));
            tiers.Add((width * 0.78f, depth * 0.78f, step, top));
        }
        else tiers.Add((width, depth, baseY, top));

        foreach (var (w, d, y0, y1) in tiers)
        {
            float hx = w / 2, hz = d / 2;
            float v0 = y0 - baseY, v1 = y1 - baseY;
            var u0 = id * 256f;
            // Four walls, each running 0..length in UV.x; the roof is a flat quad facing up.
            Wall(b, new Vector3(x - hx, y0, z + hz), new Vector3(x + hx, y0, z + hz), y1 - y0, new Vector3(0, 0, 1), u0, v0, v1);   // +Z
            Wall(b, new Vector3(x + hx, y0, z + hz), new Vector3(x + hx, y0, z - hz), y1 - y0, new Vector3(1, 0, 0), u0 + w, v0, v1);   // +X
            Wall(b, new Vector3(x + hx, y0, z - hz), new Vector3(x - hx, y0, z - hz), y1 - y0, new Vector3(0, 0, -1), u0 + w + d, v0, v1); // -Z
            Wall(b, new Vector3(x - hx, y0, z - hz), new Vector3(x - hx, y0, z + hz), y1 - y0, new Vector3(-1, 0, 0), u0 + 2 * w + d, v0, v1); // -X
            var n = Vector3.UnitY;
            var roof = u0 + 250f;
            b.AddQuad(b.AddVertex(new Vector3(x - hx, y1, z + hz), n, new Vector2(roof, v1)), b.AddVertex(new Vector3(x + hx, y1, z + hz), n, new Vector2(roof + w, v1)),
                b.AddVertex(new Vector3(x + hx, y1, z - hz), n, new Vector2(roof + w, v1 + d)), b.AddVertex(new Vector3(x - hx, y1, z - hz), n, new Vector2(roof, v1 + d)));
        }
    }

    static void Wall(MeshBuilder b, Vector3 from, Vector3 to, float height, Vector3 normal, float u, float v0, float v1)
    {
        var length = (to - from).Length();
        var up = new Vector3(0, height, 0);
        // Counter-clockwise from outside: bottom-left, bottom-right, top-right, top-left, seen with the wall's outward normal towards you.
        var a = b.AddVertex(from, normal, new Vector2(u, v0));
        var c = b.AddVertex(to, normal, new Vector2(u + length, v0));
        var d = b.AddVertex(to + up, normal, new Vector2(u + length, v1));
        var e = b.AddVertex(from + up, normal, new Vector2(u, v1));
        // The corner order above runs one way round the footprint; the quad faces out when its winding agrees with the normal.
        var facing = Vector3.Dot(Vector3.Cross(to - from, up), normal);
        if (facing > 0) b.AddQuad(a, c, d, e); else b.AddQuad(a, e, d, c);
    }

    // ---------------------------------------------------------------- drawing

    /// <inheritdoc/>
    public IReadOnlyList<InstanceLayer> InstanceLayers()
    {
        Prepare();
        if (_layers.Length != _chunks.Count)
        {
            var settings = new ShaderLayer
            {
                Shader = "Building",
                Properties = new()
                {
                    ["Concrete"] = [Concrete.X, Concrete.Y, Concrete.Z, 1],
                    ["Glass"] = [Glass.X, Glass.Y, Glass.Z, 1],
                    ["GlassShare"] = [GlassShare], ["Variety"] = [Variety], ["LitShare"] = [LitWindows], ["Glow"] = [Glow], ["Night"] = [NightLights], ["Smoothness"] = [Smoothness],
                },
            };
            _layers = [.. _chunks.Select(c => new InstanceLayer(settings, CastShadows, ReceiveShadows, c.Field, DrawDistance))];
        }
        return _layers;
    }
}
