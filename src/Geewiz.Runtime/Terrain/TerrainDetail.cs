using System.Numerics;

namespace Geewiz;

/// <summary>How a coarse simulation is turned into a finer terrain.</summary>
public sealed class TerrainDetailSettings
{
    /// <summary>Grid points a side of the finished terrain, 33 to 4097.</summary>
    public int Resolution { get; set; } = 2049;

    /// <summary>Seeds the fine detail (the same seed gives the same ground).</summary>
    public int Seed { get; set; }

    /// <summary>How much fine detail is added to the land: 0 is just the smooth land, 1 is natural crags and bumps, more is rougher.</summary>
    public float Detail { get; set; } = 1;

    /// <summary>How deep, in metres, the biggest rivers are cut into the fine ground along the coarse simulation's river paths.</summary>
    public float RiverDepth { get; set; } = 3;
}

/// <summary>A finished fine terrain, built apart from any terrain object: its ground and paint, size and layers, to put on one as a single step.</summary>
public sealed class TerrainDetailResult
{
    public TerrainLandscape? Landscape { get; init; }
    public required TerrainData Data { get; init; }
    public required Vector3 Size { get; init; }
    public required int Resolution { get; init; }

    /// <summary>The material set's layers (null: the terrain keeps its own, and its paint is carried over).</summary>
    public List<TerrainLayer>? Layers { get; init; }
}

/// <summary>
/// Turns a coarse simulation into a big terrain without ever holding the big terrain's maps whole. The coarse land is the shape and decides where rivers
/// run; each 128-point tile of the finished ground is then worked out on its own, on background threads: the coarse heights smoothly resampled, fine
/// detail added (small crags and bumps, more on steep ground and less in river beds and on water), river beds cut along the coarse river paths, and
/// the paint worked out from the masks at the finished resolution (steepness read from the fine ground, so a crag on a hillside gets rock).
/// Everything about a point depends only on where it is, so tiles join with no seams and the result doesn't depend on thread timing.
/// </summary>
public static class TerrainDetailer
{
    /// <summary>
    /// Builds the terrain. <paramref name="materials"/> null leaves the paint out (<see cref="Terrain.ApplyDetailed"/> then carries the old paint over).
    /// Cancelling throws <see cref="OperationCanceledException"/>.
    /// </summary>
    public static TerrainDetailResult Build(TerrainSimulationResult map, TerrainMaterialSet? materials, TerrainDetailSettings settings,
        int layerCount = 4, Action<float, string>? progress = null, CancellationToken cancel = default)
    {
        var total = Math.Clamp(settings.Resolution, 33, TerrainData.MaxResolution);
        var n = map.Resolution;
        var size = map.Size;
        var paintResolution = Math.Clamp(Math.Max(16, total - 1), 1, TerrainData.MaxPaintResolution);
        layerCount = materials is { } set && set.Layers.Count > 0 ? Math.Clamp(set.Layers.Count, Terrain.Layer, Terrain.MaxLayers) : Math.Clamp(layerCount, 1, Terrain.MaxLayers);
        var data = TerrainData.Create(total, paintResolution, layerCount);

        var noise = new NoiseSource(settings.Seed);
        var ratio = (total - 1) / (float)(n - 1);
        var octaves = ratio > 1.01f ? Math.Clamp((int)MathF.Ceiling(MathF.Log2(ratio)) + 2, 1, 7) : 0;
        var frequency = (n - 1) / 2f;
        var coarseCell = MathF.Max(size.X, size.Z) / (n - 1);
        var detailMetres = settings.Detail * coarseCell * .35f;
        var cellX = size.X / (total - 1);
        var cellZ = size.Z / (total - 1);
        var height = map.Height.Data;
        var river = map.River.Data;
        var beds = map.Landscape?.Province;
        var (sin, cos) = MathF.SinCos(float.DegreesToRadians(beds?.Strike ?? 0));
        var bands = map.StrataBands > 0 ? map.StrataBands : 1;

        // The ground at fine grid point (gx, gz), 0..1 of the height range. A pure function of where the point is.
        float Ground(int gx, int gz)
        {
            float x = gx * (n - 1) / (float)(total - 1), z = gz * (n - 1) / (float)(total - 1);
            var baseHeight = Bicubic(height, n, x, z);
            var carve = 0f;
            var rough = 0f;
            if (octaves > 0 || settings.RiverDepth > 0)
            {
                var wet = Math.Clamp(Bicubic(river, n, x, z), 0, 1);
                carve = settings.RiverDepth * wet * MathF.Sqrt(wet);
                if (octaves > 0 && detailMetres > 0)
                {
                    var slope = map.Slope.Sample(x, z);
                    var water = Math.Clamp(map.Water.Sample(x, z) * 2, 0, 1);
                    rough = (.25f + .75f * Maths.SmoothStep(8, 40, slope)) * (1 - wet) * (1 - water);
                    if (rough > 0)
                    {
                        float u = gx / (float)(total - 1), v = gz / (float)(total - 1);
                        var crag = Maths.SmoothStep(25, 50, slope);
                        var soft = noise.Fbm(u * frequency, v * frequency, 0, octaves);
                        var value = crag > 0 ? soft * (1 - crag) + (noise.Ridged(u * frequency, v * frequency, 9, octaves) * 2 - 1) * crag : soft;
                        if (beds != null && crag > 0)
                        {
                            float east = (u-.5f)*size.X+beds.East, north = (v-.5f)*size.Z+beds.North;
                            float along = east*cos+north*sin, across = north*cos-east*sin;
                            float joints = noise.Ridged(along/36, across/7, 31, octaves);
                            value = Maths.Lerp(value, joints * 2 - 1, crag*.58f);
                        }
                        rough *= value * detailMetres;
                    }
                }
            }
            return Math.Clamp(baseHeight + (rough - carve) / MathF.Max(size.Y, 1e-3f), 0, 1);
        }

        var tilesAcross = (total + TerrainData.TileSize - 1) / TerrainData.TileSize;
        var tiles = tilesAcross * tilesAcross;
        var done = 0;
        var gate = new object();
        var failed = false;
        progress?.Invoke(0, "Adding detail");

        Jobs.ParallelFor(0, tiles, index =>
        {
            if (cancel.IsCancellationRequested || failed) return;
            int tx = index % tilesAcross, tz = index / tilesAcross;
            int gx0 = tx * TerrainData.TileSize, gz0 = tz * TerrainData.TileSize;
            // Samples this tile owns, and the one extra row and column a paint texel's slope reads.
            int own = Math.Min(TerrainData.TileSize, total - gx0), ownZ = Math.Min(TerrainData.TileSize, total - gz0);
            int bw = Math.Min(TerrainData.TileSize + 1, total - gx0), bh = Math.Min(TerrainData.TileSize + 1, total - gz0);
            var block = new float[bw * bh];
            for (var j = 0; j < bh; j++)
                for (var i = 0; i < bw; i++) block[j * bw + i] = Ground(gx0 + i, gz0 + j);

            var heights = new ushort[own * ownZ];
            for (var j = 0; j < ownZ; j++)
                for (var i = 0; i < own; i++) heights[j * own + i] = (ushort)Math.Clamp(MathF.Round(block[j * bw + i] * 65535f), 0, 65535);

            byte[][]? paint = null;
            int pw = Math.Min(TerrainData.TileSize, paintResolution - gx0), ph = Math.Min(TerrainData.TileSize, paintResolution - gz0);
            if (materials is not null && pw > 0 && ph > 0)
            {
                // Per paint texel: the fine ground's height and steepness (from the tile's own samples), the strata laid out along the fine height,
                // and every other mask read smoothly from the coarse simulation.
                float Mask(TerrainMask mask, int x, int z)
                {
                    float fx = (gx0 + x + .5f) / paintResolution * (n - 1), fz = (gz0 + z + .5f) / paintResolution * (n - 1);
                    var h00 = block[z * bw + x]; var h10 = block[z * bw + x + 1]; var h01 = block[(z + 1) * bw + x]; var h11 = block[(z + 1) * bw + x + 1];
                    switch (mask)
                    {
                        case TerrainMask.Height: return (h00 + h10 + h01 + h11) * .25f;
                        case TerrainMask.Slope:
                        {
                            var dx = (h10 + h11 - h00 - h01) * .5f * size.Y / cellX;
                            var dz = (h01 + h11 - h00 - h10) * .5f * size.Y / cellZ;
                            return MathF.Atan(MathF.Sqrt(dx * dx + dz * dz)) * 180 / MathF.PI;
                        }
                        case TerrainMask.Strata:
                        {
                            if (beds != null)
                                return map.Landscape!.Sampler.Phase(beds.East+(fx/(n-1)-.5f)*size.X,
                                    (h00+h10+h01+h11)*.25f*size.Y, beds.North+(fz/(n-1)-.5f)*size.Z);
                            // Interpolate the coarse strata around the circle (so the wrap from 1 back to 0 doesn't blend through the middle), then shift by how much the fine ground differs from the coarse.
                            var (c, sn) = (0f, 0f);
                            int ix = Math.Min((int)fx, n - 2), iz = Math.Min((int)fz, n - 2);
                            float tx2 = fx - ix, tz2 = fz - iz;
                            for (var k = 0; k < 4; k++)
                            {
                                int px = ix + (k & 1), pz = iz + (k >> 1);
                                var w = ((k & 1) == 0 ? 1 - tx2 : tx2) * ((k >> 1) == 0 ? 1 - tz2 : tz2);
                                var angle = map.Strata.Data[pz * n + px] * MathF.Tau;
                                c += w * MathF.Cos(angle); sn += w * MathF.Sin(angle);
                            }
                            var t = MathF.Atan2(sn, c) / MathF.Tau + (((h00 + h10 + h01 + h11) * .25f) - map.Height.Sample(fx, fz)) * bands;
                            return t - MathF.Floor(t);
                        }
                        default: return map.Mask(mask).Sample(fx, fz);
                    }
                }
                paint = materials.ToPaintTile(pw, ph, layerCount, Mask);
            }

            lock (gate)
            {
                data.WriteHeights(gx0, gz0, own, ownZ, heights);
                if (paint is not null)
                    for (var g = 0; g < paint.Length; g++) data.WritePaint(g, gx0, gz0, pw, ph, paint[g]);
            }
            var finished = Interlocked.Increment(ref done);
            progress?.Invoke(finished / (float)tiles, $"Adding detail ({finished}/{tiles} tiles)");
        });
        cancel.ThrowIfCancellationRequested();
        progress?.Invoke(1, "Done");

        return new TerrainDetailResult
        {
            Landscape = map.Landscape, Data = data, Size = size, Resolution = total,
            Layers = materials is { Layers.Count: > 0 } ? materials.Layers.Take(Terrain.MaxLayers).ToList() : null,
        };
    }

    /// <summary>Catmull-Rom interpolation of a square grid of values at (x, y) in grid points (smooth, no facets when the grid is magnified).</summary>
    static float Bicubic(float[] values, int n, float x, float y)
    {
        var ix = (int)MathF.Floor(x);
        var iy = (int)MathF.Floor(y);
        float fx = x - ix, fy = y - iy;
        Span<float> column = stackalloc float[4];
        for (var j = 0; j < 4; j++)
        {
            var row = Math.Clamp(iy - 1 + j, 0, n - 1) * n;
            float p0 = values[row + Math.Clamp(ix - 1, 0, n - 1)], p1 = values[row + Math.Clamp(ix, 0, n - 1)];
            float p2 = values[row + Math.Clamp(ix + 1, 0, n - 1)], p3 = values[row + Math.Clamp(ix + 2, 0, n - 1)];
            column[j] = CatmullRom(p0, p1, p2, p3, fx);
        }
        return CatmullRom(column[0], column[1], column[2], column[3], fy);
    }

    static float CatmullRom(float p0, float p1, float p2, float p3, float t) =>
        p1 + .5f * t * (p2 - p0 + t * (2 * p0 - 5 * p1 + 4 * p2 - p3 + t * (3 * (p1 - p2) + p3 - p0)));
}
