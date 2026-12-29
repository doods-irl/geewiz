using System.Numerics;

namespace Geewiz.Editor;

/// <summary>
/// Works out a <see cref="LightProbeGrid"/>'s light on the CPU, with no camera and no GPU (so it is the same everywhere, takes seconds, and runs in tests): from each place, rays go out in many
/// directions over the sphere and find what the light from that direction comes through and off. The scene is stood in for by what blocks light and has a colour: the terrain (rays are
/// marched against its heights, and it is coloured by its paint), the crowns of trees (soft ellipsoids that thin the light by how far a ray goes through them, and glow with the leaf colour
/// the sun and sky give them), meshes and painted rocks as they are (their triangles, see <see cref="MeshTracer"/>), and the water's level. A ray that meets none of them brings the sky's light from that direction; one that meets a surface
/// brings what that surface shows: its colour times the sky's ambient and the sun (if the sun can see it). The rays' light is projected onto the nine coefficients, scaled so that a place
/// in the open takes exactly the sky's ambient (so the probes continue the sky's lighting rather than replacing it with a different brightness).
/// </summary>
public static class ProbeBaker
{
    static Vector3[] FlatSky(Vector3 ambient) { var k = new Vector3[SkyIrradiance.Count]; k[0] = ambient; return k; }

    /// <summary>Works the grid's light out for the scene as it is, keeps it on the grid and writes it to its file (when it names one). Returns the data.</summary>
    public static ProbeData BakeAndKeep(Scene scene, LightProbeGrid grid, CancellationToken cancel = default)
    {
        var data = Bake(scene, grid, cancel);
        grid.SetBaked(data);
        grid.Save();
        return data;
    }

    /// <summary>The ambient light at a point for a surface facing <paramref name="normal"/>: the grid's probes inside its box, blended into the sky's (<paramref name="sky"/>) at its edge, and the sky's outside.</summary>
    public static Vector3 AmbientAt(this LightProbeGrid grid, Vector3 world, Vector3 normal, Lighting sky)
    {
        var skyLight = sky.AmbientFor(normal);
        var weight = grid.WeightAt(world);
        return weight <= 0 || grid.Baked is not { } data ? skyLight : Vector3.Lerp(skyLight, data.AmbientAt(world, normal, sky.ProbeSkySh ?? FlatSky(sky.Ambient)), weight);
    }

    const float TerrainReach = 400, CrownReach = 70, SunReach = 300;
    const float CellSize = 16;

    public static ProbeData Bake(Scene scene, LightProbeGrid grid, CancellationToken cancel = default) => Prepare(scene, grid).Run(null, cancel);

    /// <summary>
    /// Reads everything the bake needs from the scene (on the thread that owns it) and gives back the work to run anywhere: the rays take seconds, so the editor runs them on a background job.
    /// </summary>
    public static PreparedBake Prepare(Scene scene, LightProbeGrid grid)
    {
        var counts = grid.Counts(out var spacing);
        var bounds = grid.Bounds;
        var lighting = Lighting.From(scene);
        // (When the sun's bounce follows the sun it is worked out apart, from the rays kept, not baked into the sky's share.)
        var world = new ProbeWorld(scene, lighting, grid.LiveSunBounce ? 0 : Math.Clamp(grid.SunBounce, 0, 1), grid.LampBounce);
        var directions = SkyIrradiance.EvenDirections(Math.Clamp(grid.Rays, 16, 1024));
        var sky = new Vector3[directions.Length];
        var skyLight = Lighting.SkyRadiance(scene.Environment, lighting.Direction, lighting.SunLight);
        for (var i = 0; i < directions.Length; i++) sky[i] = skyLight(directions[i]);
        return new PreparedBake(counts, spacing, bounds.Min, lighting, world, directions, sky) { Bounces = Math.Clamp(grid.Bounces, 1, 4), LampBounce = grid.LampBounce, KeepHits = grid.LiveSunBounce };
    }

    /// <summary>A bake that has read its scene and is ready to run.</summary>
    public sealed class PreparedBake
    {
        readonly (int X, int Y, int Z) _counts;
        readonly float _spacing;
        readonly Vector3 _min;
        readonly Lighting _lighting;
        readonly ProbeWorld _world;
        readonly Vector3[] _directions, _sky;

        internal PreparedBake((int X, int Y, int Z) counts, float spacing, Vector3 min, Lighting lighting, ProbeWorld world, Vector3[] directions, Vector3[] sky) =>
            (_counts, _spacing, _min, _lighting, _world, _directions, _sky) = (counts, spacing, min, lighting, world, directions, sky);

        /// <summary>How many places there will be.</summary>
        public int Count => _counts.X * _counts.Y * _counts.Z;

        /// <summary>Passes of bouncing light (each lights the surfaces with what the last one found), and whether lamps' bounce is baked.</summary>
        public int Bounces { get; init; } = 1;
        public bool LampBounce { get; init; }

        /// <summary>Keep what each place's rays meet, and work the sun's bounce out from them (so it can be worked out again as the sun moves).</summary>
        public bool KeepHits { get; init; }

        /// <summary>Casts the rays. <paramref name="progress"/> is told how far along it is (0 to 1), from any thread.</summary>
        public ProbeData Run(Action<float>? progress, CancellationToken cancel = default)
        {
            var data = new ProbeData(_counts.X, _counts.Y, _counts.Z, _spacing, _min);
            var (lighting, world, directions, sky) = (_lighting, _world, _directions, _sky);
            // The scale that makes an open place equal to the sky's ambient.
            var open = SkyIrradiance.ProjectSamples(directions, sky);
            var scale = SkyIrradiance.AnchorScale(open, lighting.Ambient);

            // The flat model, as coefficients: what a place under the ground is given when the whole column is buried.
            var below = lighting.AmbientBelow ?? lighting.Ambient * 0.4f;
            var flat = new Vector3[SkyIrradiance.Count];
            flat[0] = (lighting.Ambient + below) / 2;
            flat[1] = (lighting.Ambient - below) / 2;

            // What every place's coefficients are divided by (and a shader will multiply them by again): the open sky's, as it is under this sun.
            // (Worked out from the same rays as the places' own, so a place that sees only sky has a ratio of exactly 1 whatever the sky's shape.)
            var openScaled = (Vector3[])open.Clone();
            SkyIrradiance.Scale(openScaled, scale);
            var openSky = SkyIrradiance.ForShader(openScaled);
            var ratio = new Vector3[SkyIrradiance.Count];
            ProbeData.RatioOf(flat, openSky, ratio);
            flat = ratio;

            var buried = new bool[data.Count];
            var done = 0;
            var options = new ParallelOptions { CancellationToken = cancel };

            // First, how far each place can see each way (so that blending the places, here and in the shaders, leaves out those behind a wall). The passes below use it too.
            data.Distances = Distances(data, world, options);
            // Which places are near a mesh: only between those do the shaders weigh places by what they see (a mesh within a spacing of a place is the only thing that can stand
            // between it and a point of a cell it is a corner of; the ground is dealt with apart, below).
            var near = new byte[data.Count];
            Parallel.For(0, data.Count, options, index =>
            {
                int x = index % data.Nx, y = index / data.Nx % data.Ny, z = index / (data.Nx * data.Ny);
                near[index] = world.NearMesh(data.PositionOf(x, y, z), data.Spacing) ? (byte)1 : (byte)0;
            });
            data.NearMesh = near;
            // Each pass: the light every place gets (from the sky, and bounced from lamps), as absolute coefficients. The next pass lights the surfaces its rays meet with
            // what the places near them got in this one, so light carries on round corners and through doorways.
            var passes = Math.Max(Bounces, 1);
            ProbeData? skyPass = null, lampPass = null;
            for (var pass = 0; pass < passes; pass++)
            {
                world.Previous = (skyPass, lampPass);
                var nextSky = new ProbeData(data.Nx, data.Ny, data.Nz, data.Spacing, data.Min) { Distances = data.Distances };
                var nextLamp = new ProbeData(data.Nx, data.Ny, data.Nz, data.Spacing, data.Min) { Distances = data.Distances };
                var last = pass == passes - 1;
                Parallel.For(0, data.Count, options, index =>
                {
                    var x = index % data.Nx;
                    var y = index / data.Nx % data.Ny;
                    var z = index / (data.Nx * data.Ny);
                    var origin = data.PositionOf(x, y, z);
                    if (world.IsBelowGround(origin)) buried[index] = true;
                    else
                    {
                        var light = new Vector3[directions.Length];
                        var lamps = new Vector3[directions.Length];
                        for (var i = 0; i < directions.Length; i++) (light[i], lamps[i]) = world.Look(origin, directions[i], sky[i]);
                        var coefficients = SkyIrradiance.ProjectSamples(directions, light);
                        SkyIrradiance.Scale(coefficients, scale);
                        var folded = SkyIrradiance.ForShader(coefficients);
                        nextSky.Set(index, folded);
                        if (LampBounce)
                        {
                            var lampCoefficients = SkyIrradiance.ProjectSamples(directions, lamps);
                            SkyIrradiance.Scale(lampCoefficients, scale);
                            var lampFolded = SkyIrradiance.ForShader(lampCoefficients);
                            nextLamp.Set(index, lampFolded);
                            if (last) data.SetAdded(index, lampFolded);
                        }
                        if (last)
                        {
                            var asRatio = new Vector3[SkyIrradiance.Count];
                            ProbeData.RatioOf(folded, openSky, asRatio);
                            data.Set(index, asRatio);
                        }
                    }
                    var count = Interlocked.Increment(ref done);
                    if (progress is not null && (count & 63) == 0) progress(count / (float)(data.Count * passes));
                });
                (skyPass, lampPass) = (nextSky, nextLamp);
            }
            world.Previous = (null, null);

            // Places inside the ground take the lowest place above it in their column (or the flat model, where the whole column is buried).
            var copy = new Vector3[SkyIrradiance.Count];
            for (var z = 0; z < data.Nz; z++)
                for (var x = 0; x < data.Nx; x++)
                {
                    var lowest = -1;
                    for (var y = 0; y < data.Ny && lowest < 0; y++) if (!buried[data.IndexOf(x, y, z)]) lowest = data.IndexOf(x, y, z);
                    if (lowest >= 0) data.Get(lowest, copy); else Array.Copy(flat, copy, copy.Length);
                    var added = new Vector3[SkyIrradiance.Count];
                    if (lowest >= 0 && lampPass is not null) lampPass.Get(lowest, added);
                    for (var y = 0; y < data.Ny; y++)
                    {
                        var index = data.IndexOf(x, y, z);
                        if (!buried[index]) break;
                        data.Set(index, copy);
                        if (LampBounce) data.SetAdded(index, added);
                    }
                }
            if (KeepHits)
            {
                data.BounceScale = scale;
                KeepRays(data, world, options);
                data.SetSunBounce(SunBounceOf(data, world, world.TowardsSun, Bounces, options), world.TowardsSun);
            }
            progress?.Invoke(1);
            return data;
        }
    }

    /// <summary>
    /// How far each place sees to the first solid surface, over its folded map (<see cref="ProbeData.DistanceTexels"/>² texels): a few rays spread over each texel, the mean of their distances and
    /// of their squares, in spacings and no farther than <see cref="ProbeData.DistanceReach"/>. A place inside the ground or a solid sees nothing (0 every way), so it lends no light to what is outside.
    /// </summary>
    internal static float[] Distances(ProbeData data, ProbeWorld world, ParallelOptions options)
    {
        const int n = ProbeData.DistanceTexels, side = 3;          // side × side rays a texel
        var reach = ProbeData.DistanceReach * data.Spacing;
        var distances = new float[data.Count * n * n * 2];
        Parallel.For(0, data.Count, options, index =>
        {
            int x = index % data.Nx, y = index / data.Nx % data.Ny, z = index / (data.Nx * data.Ny);
            var origin = data.PositionOf(x, y, z);
            // Inside the ground or a solid, or right on a solid's face (half its view would be the wall at no distance, a ragged map along the wall): all 0, left out of the blend.
            if (world.IsBelowGround(origin) || world.IsInsideSolid(origin, MathF.Max(0.01f, 0.02f * data.Spacing))) return;
            for (var row = 0; row < n; row++)
                for (var column = 0; column < n; column++)
                {
                    float sum = 0, squares = 0;
                    for (var j = 0; j < side * side; j++)
                    {
                        var p = new Vector2((column + (j % side + 0.5f) / side) / n * 2 - 1, (row + (j / side + 0.5f) / side) / n * 2 - 1);
                        var d = MathF.Min(world.Distance(origin, ProbeData.DirectionOf(p), reach), reach) / data.Spacing;
                        sum += d; squares += d * d;
                    }
                    var at = (index * n * n + row * n + column) * 2;
                    distances[at] = sum / (side * side);
                    distances[at + 1] = squares / (side * side);
                }
        });
        return distances;
    }

    /// <summary>What each place's rays (<see cref="ProbeData.RelightRays"/> of them) meet: the ground, solids and water, with how much the leaves on the way let through. Places inside something keep none.</summary>
    internal static void KeepRays(ProbeData data, ProbeWorld world, ParallelOptions options)
    {
        var perPlace = new ProbeData.RayHit[data.Count][];
        Parallel.For(0, data.Count, options, index =>
        {
            int x = index % data.Nx, y = index / data.Nx % data.Ny, z = index / (data.Nx * data.Ny);
            var origin = data.PositionOf(x, y, z);
            if (world.IsBelowGround(origin) || world.IsInsideSolid(origin, MathF.Max(0.01f, 0.02f * data.Spacing))) { perPlace[index] = []; return; }
            var hits = new List<ProbeData.RayHit>();
            for (var r = 0; r < ProbeData.RelightRays; r++)
            {
                var direction = ProbeData.RelightDirection(index, r);
                var (t, albedo, normal) = world.Surface(origin, direction);
                if (t == float.MaxValue) continue;
                hits.Add(ProbeData.RayHit.Of(r, t, normal, albedo, world.Through(origin, direction, t)));
            }
            perPlace[index] = [.. hits];
        });
        var start = new int[data.Count + 1];
        for (var i = 0; i < data.Count; i++) start[i + 1] = start[i] + perPlace[i].Length;
        var all = new ProbeData.RayHit[start[^1]];
        for (var i = 0; i < data.Count; i++) perPlace[i].CopyTo(all, start[i]);
        data.SetHits(start, all);
    }

    /// <summary>
    /// The sun's bounce at every place, for a white sun of strength 1 shining from <paramref name="towardsSun"/>: each kept ray brings the light of the surface it met, which is its colour times
    /// the sun on it (when the sun can see it) and, for each bounce after the first, the bounce the places near it got in the pass before, thinned by the leaves on the way; the rays' light is
    /// projected onto the first four coefficients, folded and scaled as the bake's are. A sun below the horizon bounces nothing.
    /// </summary>
    internal static float[] SunBounceOf(ProbeData data, ProbeWorld world, Vector3 towardsSun, int bounces, ParallelOptions? options = null)
    {
        options ??= new ParallelOptions();
        const int k = ProbeData.SunCoefficients;
        var result = new float[data.Count * k * 3];
        if (data.HitStart is not { } start || data.Hits is not { } hits) return result;
        var toSun = Vector3.Normalize(towardsSun);
        if (toSun.Y < -0.02f) return result;
        // A ray's share of each coefficient, folded and at the bake's scale: the basis functions (1, y, z, x) times their constant squared, the cosine lobe's (pi, 2pi/3) halved,
        // and the ray's part of the sphere (as SkyIrradiance.ProjectSamples and ForShader make them).
        var share = 4 * MathF.PI / ProbeData.RelightRays * data.BounceScale;
        float c0 = 0.282095f * 0.282095f * MathF.PI / 2 * share, c1 = 0.488603f * 0.488603f * MathF.PI / 3 * share;
        // The sun on each surface met (worked out once: it is the same every pass).
        var direct = new float[hits.Length];
        Parallel.For(0, data.Count, options, index =>
        {
            int x = index % data.Nx, y = index / data.Nx % data.Ny, z = index / (data.Nx * data.Ny);
            var origin = data.PositionOf(x, y, z);
            for (var h = start[index]; h < start[index + 1]; h++)
            {
                var hit = hits[h];
                var normal = hit.SurfaceNormal;
                var facing = Vector3.Dot(normal, toSun);
                direct[h] = facing <= 0 ? 0 : facing * world.SunReaching(origin + ProbeData.RelightDirection(index, hit.Ray) * hit.Distance, normal, toSun);
            }
        });
        var last = new ProbeData(data.Nx, data.Ny, data.Nz, data.Spacing, data.Min) { Distances = data.Distances };
        for (var pass = 0; pass < Math.Max(bounces, 1); pass++)
        {
            var feedback = pass > 0;
            if (feedback) last.SetSunBounce((float[])result.Clone(), toSun);
            var next = new float[result.Length];
            Parallel.For(0, data.Count, options, index =>
            {
                int x = index % data.Nx, y = index / data.Nx % data.Ny, z = index / (data.Nx * data.Ny);
                var origin = data.PositionOf(x, y, z);
                Span<Vector3> near = stackalloc Vector3[k];
                for (var h = start[index]; h < start[index + 1]; h++)
                {
                    var hit = hits[h];
                    var direction = ProbeData.RelightDirection(index, hit.Ray);
                    var light = direct[h];
                    var albedo = hit.Albedo;
                    var radiance = albedo * light;
                    if (feedback)
                    {
                        var normal = hit.SurfaceNormal;
                        var point = origin + direction * hit.Distance + normal * 0.3f;
                        if (InGrid(last, point))
                        {
                            last.SampleSunBounce(point, near);
                            radiance += albedo * ProbeData.EvaluateSun(near, normal);
                        }
                    }
                    radiance *= hit.Through;
                    if (radiance == Vector3.Zero) continue;
                    for (var i = 0; i < k; i++)
                    {
                        var w = i == 0 ? c0 : c1 * (i == 1 ? direction.Y : i == 2 ? direction.Z : direction.X);
                        var at = (index * k + i) * 3;
                        next[at] += radiance.X * w; next[at + 1] += radiance.Y * w; next[at + 2] += radiance.Z * w;
                    }
                }
            });
            result = Smooth(data, next);
        }
        return result;
    }

    /// <summary>
    /// Each place's sun bounce blended with its neighbours' (a 3 × 3 × 3 kernel, 1 2 1 each way), counting only neighbours that can see it and it them, and none buried in the ground
    /// or a solid: 48 rays a place catch a patch of sun unevenly, and this takes the speckle out without carrying light through walls.
    /// </summary>
    static float[] Smooth(ProbeData data, float[] bounce)
    {
        const int stride = ProbeData.SunCoefficients * 3;
        var smoothed = new float[bounce.Length];
        Parallel.For(0, data.Count, index =>
        {
            int x = index % data.Nx, y = index / data.Nx % data.Ny, z = index / (data.Nx * data.Ny);
            if (IsBlind(data, index)) { Array.Copy(bounce, index * stride, smoothed, index * stride, stride); return; }
            var here = data.PositionOf(x, y, z);
            var total = 0f;
            Span<float> sum = stackalloc float[stride];
            for (var dz = -1; dz <= 1; dz++)
                for (var dy = -1; dy <= 1; dy++)
                    for (var dx = -1; dx <= 1; dx++)
                    {
                        int nx = x + dx, ny = y + dy, nz = z + dz;
                        if (nx < 0 || ny < 0 || nz < 0 || nx >= data.Nx || ny >= data.Ny || nz >= data.Nz) continue;
                        var other = data.IndexOf(nx, ny, nz);
                        var w = (float)((2 - Math.Abs(dx)) * (2 - Math.Abs(dy)) * (2 - Math.Abs(dz)));
                        if (other != index)
                        {
                            if (IsBlind(data, other)) continue;
                            var there = data.PositionOf(nx, ny, nz);
                            w *= MathF.Min(data.VisibilityOf(index, there), data.VisibilityOf(other, here));
                            if (w <= 1e-3f) continue;
                        }
                        for (var i = 0; i < stride; i++) sum[i] += bounce[other * stride + i] * w;
                        total += w;
                    }
            for (var i = 0; i < stride; i++) smoothed[index * stride + i] = sum[i] / total;
        });
        return smoothed;
    }

    /// <summary>Whether a place sees nothing (inside the ground or a solid: its distances are all 0).</summary>
    static bool IsBlind(ProbeData data, int index)
    {
        if (data.Distances is not { } d) return false;
        const int texels = ProbeData.DistanceTexels * ProbeData.DistanceTexels;
        for (var t = 0; t < texels; t++) if (d[(index * texels + t) * 2] > 0) return false;
        return true;
    }

    static bool InGrid(ProbeData data, Vector3 point)
    {
        var min = data.Min - new Vector3(data.Spacing * 0.5f);
        var max = data.Max + new Vector3(data.Spacing * 0.5f);
        return point.X >= min.X && point.Y >= min.Y && point.Z >= min.Z && point.X <= max.X && point.Y <= max.Y && point.Z <= max.Z;
    }

    /// <summary>What the bake sees of a scene: the things that block light, with colours.</summary>
    internal sealed class ProbeWorld
    {
        readonly record struct Crown(Vector3 Centre, Vector3 InverseRadii, float Density, Vector3 Glow, Vector3 Min, Vector3 Max);

        readonly List<Terrain> _terrains = [];
        readonly List<TerrainTrace> _traces = [];
        readonly List<Crown> _crowns = [];
        readonly MeshTracer _meshes = new();      // the meshes as they are: their triangles, each with its colour
        readonly Dictionary<(int X, int Z), List<int>> _crownCells = [];
        readonly float? _waterLevel;
        readonly Vector3 _waterAlbedo;
        readonly Vector3 _toSun, _sunColor, _ambientUp, _ambientDown;

        readonly float _sunBounce;

        /// <summary>A lamp as the bake sees it: where, how bright, how far it reaches, its cone, and for a glowing shape how big it looks (the square of a ball of the same size).</summary>
        readonly record struct Lamp(Vector3 Position, Vector3 Color, float Range, Vector3 Direction, float CosOuter, float CosInner, float GlowRadiusSquared);
        readonly List<Lamp> _lamps = [];

        /// <summary>The last pass's light at every place (sky, then lamps), absolute: what lights the surfaces this pass's rays meet. Null on the first pass.</summary>
        public (ProbeData? Sky, ProbeData? Lamps) Previous { get; set; }

        public ProbeWorld(Scene scene, Lighting lighting, float sunBounce, bool lamps = false)
        {
            _sunBounce = sunBounce;
            if (lamps)
                foreach (var l in lighting.Locals)
                {
                    var e = l.Extents;
                    var r2 = !l.Glowing ? 0 : l.Shape switch
                    {
                        LightShape.Sphere => e.X * e.X,
                        LightShape.Rectangle => 4 * e.X * e.Y / MathF.PI,
                        LightShape.Box => 2 * (e.X * e.Y + e.Y * e.Z + e.X * e.Z) / MathF.PI,   // a box's average outline: a quarter of its surface
                        LightShape.Capsule => e.X * e.X + 4 * e.X * e.Y * 0.785f / MathF.PI,
                        _ => 0.01f,
                    };
                    _lamps.Add(new Lamp(l.Position, l.Color * l.PictureShare, l.Range, l.Direction, l.CosOuter, l.CosInner, r2));
                }
            _toSun = -Vector3.Normalize(lighting.Direction);
            _sunColor = lighting.Color;
            _ambientUp = lighting.Ambient;
            _ambientDown = lighting.AmbientBelow ?? lighting.Ambient * 0.4f;

            foreach (var terrain in scene.Active<Terrain>()) if (terrain.Enabled) { _terrains.Add(terrain); _traces.Add(new TerrainTrace(terrain)); }
            foreach (var water in scene.Active<Water>())
                if (water.Enabled && water.Entity is { } e) { _waterLevel = e.Transform.WorldPosition().Y; _waterAlbedo = Linear(water.ShallowColor) * 0.25f; break; }

            foreach (var painted in scene.Active<PaintedInstances>())
            {
                if (!painted.Enabled) continue;
                var items = painted.Items.Items;
                for (var b = 0; b < painted.Palette.Count; b++)
                {
                    var brush = painted.Palette[b];
                    if (!string.IsNullOrEmpty(brush.Tree) && Trees.Find(brush.Tree) is { } definition)
                    {
                        var grown = Trees.Grow(definition, definition.Signature(), 1000);
                        foreach (var item in items) if (item.Brush == b) AddTree(definition, grown, item.World, item.Scale);
                    }
                    else if (string.IsNullOrEmpty(brush.Tree))
                    {
                        var mesh = brush.Mesh();
                        if (mesh.Bounds.Size.Length() * 0.5f < 1.2f) continue;            // (pebbles and the like: too small to matter to light a few metres across)
                        var albedo = LinearColor(brush.Properties, 0.5f);
                        foreach (var item in items) if (item.Brush == b) _meshes.Add(mesh, item.World, albedo);
                    }
                }
            }
            foreach (var tree in scene.Active<Tree>())
                if (tree.Enabled && tree.Entity is { } entity) AddTree(tree.Definition, tree.Grown, entity.Transform.WorldMatrix(), 1);
            foreach (var renderer in scene.Active<MeshRenderer>())
            {
                if (!renderer.Enabled || !renderer.CastShadows || renderer.Entity is not { } entity) continue;
                if (entity.Get<Light>() is { Enabled: true, Kind: LightType.Mesh }) continue;            // a glowing mesh is a lamp, not a wall
                if (SceneShader(renderer).Blend != ShaderBlend.Opaque) continue;
                var mesh = renderer.Mesh();
                var matrix = entity.Transform.WorldMatrix();
                var size = Vector3.Abs(Vector3.TransformNormal(mesh.Bounds.Size, matrix));
                if (MathF.Max(size.X, MathF.Max(size.Y, size.Z)) < 0.15f) continue;                       // (too small to matter)
                _meshes.Add(mesh, matrix, LinearColor(renderer.Properties, 0.5f));
            }
            _meshes.Build();
        }

        static Shader SceneShader(MeshRenderer renderer) => Shaders.Find(renderer.Shader) ?? Shaders.Find(Shaders.Default)!;

        static Vector3 Linear(Vector4 c) => new(MathF.Pow(MathF.Max(c.X, 0), 2.2f), MathF.Pow(MathF.Max(c.Y, 0), 2.2f), MathF.Pow(MathF.Max(c.Z, 0), 2.2f));

        static Vector3 LinearColor(Dictionary<string, float[]> properties, float fallback) =>
            properties.TryGetValue("Color", out var c) && c.Length >= 3 ? Linear(new Vector4(c[0], c[1], c[2], 1)) : new Vector3(MathF.Pow(fallback, 2.2f));

        void AddTree(TreeDefinition definition, GeneratedTree grown, Matrix4x4 world, float scale)
        {
            var density = definition.Leaves switch { LeafKind.None => 0f, LeafKind.Frond => 0.18f, LeafKind.Tuft => 0.6f, _ => 0.5f };
            if (density <= 0) return;
            var box = grown.Bounds;
            var size = box.Size;
            var frond = definition.Leaves == LeafKind.Frond;
            var local = new Vector3(box.Center.X, box.Min.Y + size.Y * (frond ? 0.88f : 0.62f), box.Center.Z);
            var radii = new Vector3(MathF.Max(size.X, size.Z) * 0.5f, size.Y * (frond ? 0.1f : 0.38f), MathF.Max(size.X, size.Z) * 0.5f) * MathF.Max(scale, 0.01f);
            radii = Vector3.Max(radii, new Vector3(0.3f));
            var centre = Vector3.Transform(local, world);
            var albedo = LinearColor(grown.LeafMaterial.Properties, 0.4f);
            var glow = albedo * (_ambientUp + _sunColor * (0.4f * _sunBounce));                       // lit as the shaders would light a leaf: its colour times the ambient and some of the sun
            var crown = new Crown(centre, new Vector3(1 / radii.X, 1 / radii.Y, 1 / radii.Z), density, glow, centre - radii, centre + radii);
            _crowns.Add(crown);
            Index(_crownCells, _crowns.Count - 1, crown.Min, crown.Max);
        }

        static void Index(Dictionary<(int, int), List<int>> cells, int id, Vector3 min, Vector3 max)
        {
            for (var cz = (int)MathF.Floor(min.Z / CellSize); cz <= (int)MathF.Floor(max.Z / CellSize); cz++)
                for (var cx = (int)MathF.Floor(min.X / CellSize); cx <= (int)MathF.Floor(max.X / CellSize); cx++)
                {
                    if (!cells.TryGetValue((cx, cz), out var list)) cells[(cx, cz)] = list = [];
                    list.Add(id);
                }
        }

        /// <summary>Whether a point is inside the ground of any terrain (a place there sees nothing: it takes a neighbour's light).</summary>
        public bool IsBelowGround(Vector3 point)
        {
            foreach (var terrain in _terrains)
                if (terrain.Contains(point) && point.Y < terrain.HeightAt(point) + 0.15f) return true;
            return false;
        }

        [ThreadStatic] static List<int>? _ids;
        [ThreadStatic] static List<(float Entry, float Absorbed, Vector3 Glow)>? _hits;

        // The ids of the things whose cells a segment passes (each once).
        static void Candidates(Dictionary<(int, int), List<int>> cells, Vector3 origin, Vector3 direction, float length, List<int> found)
        {
            found.Clear();
            if (cells.Count == 0) return;
            var steps = Math.Max(1, (int)MathF.Ceiling(length / (CellSize * 0.25f)));
            for (var s = 0; s <= steps; s++)
            {
                var p = origin + direction * (length * s / steps);
                if (!cells.TryGetValue(((int)MathF.Floor(p.X / CellSize), (int)MathF.Floor(p.Z / CellSize)), out var list)) continue;
                foreach (var id in list) if (!found.Contains(id)) found.Add(id);
            }
        }

        /// <summary>The light that arrives at <paramref name="origin"/> along the direction it looks in: <paramref name="skyLight"/> when nothing is in the way.</summary>
        public (Vector3 Sky, Vector3 Lamps) Look(Vector3 origin, Vector3 direction, Vector3 skyLight)
        {
            var (t, albedo, normal) = FirstSurface(origin, direction, TerrainReach);
            var (background, lamps) = t < float.MaxValue ? Shade(origin + direction * t, normal, albedo) : (skyLight, Vector3.Zero);
            var reach = MathF.Min(t, CrownReach);
            return (ThroughCrowns(origin, direction, reach, background), lamps == Vector3.Zero ? lamps : lamps * Transmittance(origin, direction, reach));
        }

        /// <summary>What the lamps light a surface with directly: each one's light (falling off as the renderer's does), its cone, and whether the way to it is clear.</summary>
        Vector3 LampLight(Vector3 point, Vector3 normal)
        {
            var sum = Vector3.Zero;
            foreach (var lamp in _lamps)
            {
                var to = lamp.Position - point;
                var d = to.Length();
                if (d >= lamp.Range || d < 1e-4f) continue;
                var l = to / d;
                var facing = Vector3.Dot(normal, l);
                if (facing <= 0) continue;
                var window = 1 - d * d / (lamp.Range * lamp.Range);
                var falloff = lamp.GlowRadiusSquared > 0 ? MathF.Min(lamp.GlowRadiusSquared / (d * d), 1) : 1 / MathF.Max(d * d, 0.01f);
                var cone = 1f;
                if (lamp.CosOuter > -0.5f)
                {
                    var c = Vector3.Dot(-l, lamp.Direction);
                    cone = Math.Clamp((c - lamp.CosOuter) / MathF.Max(lamp.CosInner - lamp.CosOuter, 1e-4f), 0, 1);
                    if (cone <= 0) continue;
                }
                var from = point + normal * 0.05f;
                var gap = d - 0.05f - MathF.Sqrt(lamp.GlowRadiusSquared) * 1.05f;
                if (gap > 0 && FirstSurface(from, l, gap).T < gap) continue;                       // something in the way
                sum += lamp.Color * (window * window * falloff * cone * facing);
            }
            return sum;
        }

        /// <summary>The light the last pass found at a point for a surface facing <paramref name="normal"/>, when the point is in the grid.</summary>
        static bool FromPrevious(ProbeData? data, Vector3 point, Vector3 normal, out Vector3 light)
        {
            light = default;
            if (data is null) return false;
            var min = data.Min - new Vector3(data.Spacing * 0.5f);
            var max = data.Max + new Vector3(data.Spacing * 0.5f);
            if (point.X < min.X || point.Y < min.Y || point.Z < min.Z || point.X > max.X || point.Y > max.Y || point.Z > max.Z) return false;
            Span<Vector3> k = stackalloc Vector3[SkyIrradiance.Count];
            data.Sample(point, k);
            light = Vector3.Max(SkyIrradiance.EvaluateFolded(k, normal), Vector3.Zero);
            return true;
        }

        /// <summary>The way to the sun the bake was lit by.</summary>
        public Vector3 TowardsSun => _toSun;

        /// <summary>The first surface a ray meets (the ground, a solid, the water): how far (float.MaxValue: none), its colour and the way it faces.</summary>
        public (float T, Vector3 Albedo, Vector3 Normal) Surface(Vector3 origin, Vector3 direction) => FirstSurface(origin, direction, TerrainReach);

        /// <summary>How much light gets through the leaves along a ray's first <paramref name="length"/> metres (as far as leaves are looked for).</summary>
        public float Through(Vector3 origin, Vector3 direction, float length) => Transmittance(origin, direction, MathF.Min(length, CrownReach));

        /// <summary>How much of the sun reaches a surface (0 to 1): none when something solid is in the way, thinned by leaves.</summary>
        public float SunReaching(Vector3 point, Vector3 normal, Vector3 towardsSun)
        {
            var from = point + normal * 0.1f;
            if (_meshes.Blocked(from, towardsSun, SunReach)) return 0;          // (any mesh at all is enough: no need for the nearest)
            return FirstSurface(from, towardsSun, SunReach).T == float.MaxValue ? Transmittance(from, towardsSun, CrownReach) : 0;
        }

        /// <summary>How far a ray goes before it meets the ground or a solid (not water, not leaves), up to <paramref name="reach"/>; <paramref name="reach"/> when it meets neither.</summary>
        public float Distance(Vector3 origin, Vector3 direction, float reach)
        {
            var best = reach;
            for (var i = 0; i < _traces.Count; i++)
                if (_traces[i].Raycast(origin, direction, reach, out var distance) && distance < best) best = MathF.Max(distance, 0);
            if (_meshes.Raycast(origin, direction, best, out var t, out _, out _, out _)) best = t;
            return best;
        }

        /// <summary>Whether a mesh's surface is within <paramref name="margin"/> of a point, or the point is inside one.</summary>
        public bool NearMesh(Vector3 point, float margin) => _meshes.NearSurface(point, margin) || _meshes.IsInside(point, 0);

        /// <summary>Whether a point is inside one of the meshes, or within <paramref name="margin"/> of one's surface (a probe there sees nothing).</summary>
        public bool IsInsideSolid(Vector3 point, float margin = 0) => _meshes.IsInside(point, margin);

        // The nearest thing that blocks light outright along a ray: its distance (float.MaxValue: none), colour and the way it faces.
        (float T, Vector3 Albedo, Vector3 Normal) FirstSurface(Vector3 origin, Vector3 direction, float reach)
        {
            var best = (T: float.MaxValue, Albedo: Vector3.Zero, Normal: Vector3.UnitY);
            for (var i = 0; i < _terrains.Count; i++)
                if (_traces[i].Raycast(origin, direction, reach, out var distance) && distance < best.T)
                {
                    var terrain = _terrains[i];
                    var point = origin + direction * distance;
                    var weights = terrain.LayerWeightsAt(point);
                    var albedo = Vector3.Zero;
                    var total = 0f;
                    for (var layer = 0; layer < 4 && layer < terrain.Layers.Count; layer++) { albedo += Linear(terrain.Layers[layer].Color) * weights[layer]; total += weights[layer]; }
                    best = (distance, total > 1e-3f ? albedo / total : new Vector3(0.2f), terrain.NormalAt(point));
                }
            if (_waterLevel is { } level && direction.Y < -1e-4f && origin.Y > level)
            {
                var t = (level - origin.Y) / direction.Y;
                if (t < best.T && t <= reach) best = (t, _waterAlbedo, Vector3.UnitY);
            }
            if (_meshes.Raycast(origin, direction, MathF.Min(reach, best.T), out var at, out var facing, out var colour, out _)) best = (at, colour, facing);
            return best;
        }

        // What a surface shows: its colour times the sky's ambient on it and the sun, when the sun can see it.
        (Vector3 Sky, Vector3 Lamps) Shade(Vector3 point, Vector3 normal, Vector3 albedo)
        {
            // The sky's light on it: after the first pass, what the places by it found (it carries on bouncing); before, or outside the grid, the open sky's.
            var near = point + normal * 0.3f;
            if (!FromPrevious(Previous.Sky, near, normal, out var ambient)) ambient = Vector3.Lerp(_ambientDown, _ambientUp, normal.Y * 0.5f + 0.5f);
            var lamps = Vector3.Zero;
            if (_lamps.Count > 0)
            {
                lamps = LampLight(point + normal * 0.02f, normal);
                if (FromPrevious(Previous.Lamps, near, normal, out var bounced)) lamps += bounced;
                lamps *= albedo;
            }
            return (ShadeSky(point, normal, albedo, ambient), lamps);
        }

        Vector3 ShadeSky(Vector3 point, Vector3 normal, Vector3 albedo, Vector3 ambient)
        {
            var sun = MathF.Max(Vector3.Dot(normal, _toSun), 0);
            var light = ambient;
            if (sun > 0 && _sunBounce > 0)
            {
                var from = point + normal * 0.1f;
                if (FirstSurface(from, _toSun, SunReach).T == float.MaxValue) light += _sunColor * (sun * _sunBounce) * Transmittance(from, _toSun, CrownReach);
            }
            return albedo * light;
        }

        // How much of the light along a segment gets through the crowns on it (1 none, 0 all).
        float Transmittance(Vector3 origin, Vector3 direction, float length)
        {
            var through = 1f;
            var ids = _ids ??= [];
            Candidates(_crownCells, origin, direction, length, ids);
            foreach (var id in ids) through *= MathF.Exp(-Chord(_crowns[id], origin, direction, length) * _crowns[id].Density);
            return through;
        }

        // The light that comes out of a segment of crowns: background seen through them, each crown (nearest last) thinning what is behind it and adding its own glow.
        Vector3 ThroughCrowns(Vector3 origin, Vector3 direction, float length, Vector3 background)
        {
            if (_crowns.Count == 0 || length <= 0) return background;
            var ids = _ids ??= [];
            Candidates(_crownCells, origin, direction, length, ids);
            if (ids.Count == 0) return background;
            var hits = _hits ??= [];
            hits.Clear();
            foreach (var id in ids)
            {
                var crown = _crowns[id];
                var chord = Chord(crown, origin, direction, length, out var entry);
                if (chord > 1e-3f) hits.Add((entry, 1 - MathF.Exp(-chord * crown.Density), crown.Glow));
            }
            hits.Sort((a, b) => b.Entry.CompareTo(a.Entry));                          // far ones first
            var light = background;
            foreach (var (_, absorbed, glow) in hits) light = light * (1 - absorbed) + glow * absorbed;
            return light;
        }

        static float Chord(in Crown crown, Vector3 origin, Vector3 direction, float length) => Chord(crown, origin, direction, length, out _);

        // How far a ray goes through a crown's ellipsoid within [0, length]: scale space until the ellipsoid is a unit sphere, then solve a quadratic.
        static float Chord(in Crown crown, Vector3 origin, Vector3 direction, float length, out float entry)
        {
            entry = 0;
            var o = (origin - crown.Centre) * crown.InverseRadii;
            var d = direction * crown.InverseRadii;
            float a = Vector3.Dot(d, d), b = Vector3.Dot(o, d), c = Vector3.Dot(o, o) - 1;
            var discriminant = b * b - a * c;
            if (discriminant <= 0 || a < 1e-12f) return 0;
            var root = MathF.Sqrt(discriminant);
            float t0 = (-b - root) / a, t1 = (-b + root) / a;
            if (t1 <= 0 || t0 >= length) return 0;
            entry = MathF.Max(t0, 0);
            return MathF.Min(t1, length) - entry;
        }

        /// <summary>
        /// A faster march over one terrain's heights than <see cref="Terrain.Raycast"/> for the thousands of rays a bake casts: the inverse matrix is made once, the step grows with distance
        /// (a ray far away only needs to find the ridge, not the pebble), and a ray that has climbed above the tallest point stops at once. Terrains that are scaled use the terrain's own.
        /// </summary>
        sealed class TerrainTrace
        {
            readonly Terrain _terrain;
            readonly Matrix4x4 _inverse;
            readonly bool _simple;
            readonly float _step, _maxHeight;

            public TerrainTrace(Terrain terrain)
            {
                _terrain = terrain;
                var world = terrain.Entity?.Transform.WorldMatrix() ?? Matrix4x4.Identity;
                _simple = Matrix4x4.Invert(world, out _inverse) && MathF.Abs(MathF.Abs(world.GetDeterminant()) - 1) < 1e-3f;
                _step = MathF.Min(terrain.CellSize.X, terrain.CellSize.Y) * 0.7f;
                var max = 0f;
                for (var z = 0; z < terrain.Resolution; z += 2) for (var x = 0; x < terrain.Resolution; x += 2) max = MathF.Max(max, terrain.HeightAtGrid(x, z));
                _maxHeight = max + 0.5f;
            }

            public bool Raycast(Vector3 origin, Vector3 direction, float reach, out float distance)
            {
                distance = 0;
                if (!_simple) { var hit = _terrain.Raycast(origin, direction, reach, out _, out distance); return hit; }
                var o = Vector3.Transform(origin, _inverse);
                var d = Vector3.TransformNormal(direction, _inverse);
                float half = _terrain.Size.X / 2, halfZ = _terrain.Size.Z / 2;
                float t0 = 0, t1 = reach;
                if (!Slab(o.X, d.X, -half, half, ref t0, ref t1) || !Slab(o.Z, d.Z, -halfZ, halfZ, ref t0, ref t1)) return false;
                // Above the tallest point and going up (or never coming down to it) there is nothing to meet.
                if (d.Y > 0 && o.Y > _maxHeight) return false;
                if (d.Y < 0) { var down = (_maxHeight - o.Y) / d.Y; if (down > t0) t0 = down; if (t0 >= t1) return false; }
                float Above(float t) { var p = o + d * t; return p.Y - _terrain.HeightAtLocal(p.X, p.Z); }
                if (Above(t0) < 0) { distance = t0; return true; }
                var previous = t0;
                for (var t = t0;;)
                {
                    t += MathF.Max(_step, t * 0.02f);
                    var at = MathF.Min(t, t1);
                    if (d.Y > 0 && (o + d * at).Y > _maxHeight) return false;
                    if (Above(at) < 0)
                    {
                        float low = previous, high = at;
                        for (var i = 0; i < 10; i++) { var middle = (low + high) / 2; if (Above(middle) >= 0) low = middle; else high = middle; }
                        distance = (low + high) / 2;
                        return true;
                    }
                    previous = at;
                    if (at >= t1) return false;
                }
            }

            static bool Slab(float origin, float direction, float lo, float hi, ref float near, ref float far)
            {
                if (MathF.Abs(direction) < 1e-9f) return origin >= lo && origin <= hi;
                float a = (lo - origin) / direction, b = (hi - origin) / direction;
                if (a > b) (a, b) = (b, a);
                near = MathF.Max(near, a);
                far = MathF.Min(far, b);
                return near <= far;
            }
        }

    }
}
