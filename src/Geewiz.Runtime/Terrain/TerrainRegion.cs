using System.Numerics;

namespace Geewiz;

/// <summary>
/// Reworks one square of an existing terrain by simulating erosion on it again, with the land around it as the fixed edge of the simulation, so the
/// rest of the map is untouched and the new valleys join up with the old ones. The square is the <i>core</i>; a margin around it (a quarter of its width on
/// each side) is where the change fades out. Made in three steps so the slow one can run on a background job:
/// <see cref="Prepare"/> (quick, reads the ground), <see cref="Run"/> (the simulation) and <see cref="Apply"/> (quick, writes only the rectangle).
/// What the simulation changed is added to the existing ground, so fine detail already there (from <see cref="TerrainDetailer"/>) is kept.
/// </summary>
public sealed class TerrainRegion
{
    /// <summary>The window onto the terrain, in grid points: where it starts and how many cells wide it is (core and margin).</summary>
    public int X0 { get; private init; }
    public int Z0 { get; private init; }
    public int Cells { get; private init; }

    /// <summary>The core square in grid points: the part that is fully reworked.</summary>
    public int CoreX0 { get; private init; }
    public int CoreZ0 { get; private init; }
    public int CoreCells { get; private init; }

    /// <summary>Grid points of the terrain per simulation point (1 unless the window is wider than the simulation can be).</summary>
    public int Step { get; private init; }

    /// <summary>The simulation to run: the window's heights as the start, its edge pinned.</summary>
    public TerrainSimulationSettings Settings { get; private init; } = new();

    /// <summary>Smallest core, in terrain cells.</summary>
    public const int MinCells = 24;

    /// <summary>
    /// Reads the ground for a square core of <paramref name="coreMetres"/> centred on (<paramref name="centreX"/>, <paramref name="centreZ"/>) in the terrain's own
    /// space (metres from its middle). <paramref name="template"/> gives the erosion settings (its size, resolution and seed are replaced).
    /// </summary>
    public static TerrainRegion Prepare(Terrain terrain, float centreX, float centreZ, float coreMetres, TerrainSimulationSettings template)
    {
        var n = terrain.Resolution;
        var cell = terrain.CellSize;
        var core = Math.Clamp((int)MathF.Round(coreMetres / cell.X), MinCells, (int)((n - 1) / 1.5f));
        var window = Math.Min((int)MathF.Round(core * 1.5f), n - 1);
        // The window's origin, kept inside the terrain, and the core inside the window.
        var cx = (centreX / terrain.Size.X + .5f) * (n - 1);
        var cz = (centreZ / terrain.Size.Z + .5f) * (n - 1);
        var x0 = Math.Clamp((int)MathF.Round(cx - window / 2f), 0, n - 1 - window);
        var z0 = Math.Clamp((int)MathF.Round(cz - window / 2f), 0, n - 1 - window);
        var coreX = Math.Clamp((int)MathF.Round(cx - core / 2f), x0, x0 + window - core);
        var coreZ = Math.Clamp((int)MathF.Round(cz - core / 2f), z0, z0 + window - core);

        var step = Math.Max(1, (window + 1023) / 1024);
        var points = window / step + 1;
        var start = new float[points * points];
        var rangeY = MathF.Max(terrain.Size.Y, 1e-3f);
        for (var j = 0; j < points; j++)
            for (var i = 0; i < points; i++)
                start[j * points + i] = terrain.HeightAtGrid(Math.Min(x0 + i * step, n - 1), Math.Min(z0 + j * step, n - 1)) / rangeY;

        var settings = Clone(template);
        settings.Resolution = points;
        settings.Size = new Vector3(window * cell.X, terrain.Size.Y, window * cell.Y);
        settings.Start = start;
        settings.Province = terrain.Landscape?.Province is { } p ? p with
        {
            East = p.East + (x0 + window*.5f)*cell.X - terrain.Size.X*.5f,
            North = p.North + (z0 + window*.5f)*cell.Y - terrain.Size.Z*.5f
        } : null;
        settings.PinEdges = true;
        settings.Uplift = 0; // the land around doesn't rise, so neither may this: reworking only wears the ground
        return new TerrainRegion { X0 = x0, Z0 = z0, Cells = window, CoreX0 = coreX, CoreZ0 = coreZ, CoreCells = core, Step = step, Settings = settings };
    }

    /// <summary>Runs the simulation on the window (on a background job): its land and masks.</summary>
    public TerrainSimulationResult Run(Action<float, string>? progress = null, CancellationToken cancel = default) =>
        TerrainSimulator.Run(Settings, progress, cancel);

    /// <summary>How much of the change applies at a terrain grid point: 1 in the core, fading to 0 across the margin.</summary>
    public float Weight(int gx, int gz)
    {
        var margin = MathF.Max(1, (Cells - CoreCells) / 2f);
        float dx = Math.Max(Math.Max(CoreX0 - gx, gx - (CoreX0 + CoreCells)), 0), dz = Math.Max(Math.Max(CoreZ0 - gz, gz - (CoreZ0 + CoreCells)), 0);
        return 1 - Maths.SmoothStep(0, margin, MathF.Sqrt(dx * dx + dz * dz));
    }

    /// <summary>
    /// Puts the result on the terrain: heights change by what the simulation changed (faded out across the margin), and, with <paramref name="materials"/>, the paint
    /// follows the new land in the same way. Only the window's rectangle is written. Do this on the main thread.
    /// </summary>
    public void Apply(Terrain terrain, TerrainSimulationResult result, TerrainMaterialSet? materials = null)
    {
        var data = terrain.Data;
        var side = Cells + 1;
        var heights = new ushort[side * side];
        data.ReadHeights(X0, Z0, side, side, heights);
        var start = Settings.Start!;
        var points = Settings.Resolution;
        for (var j = 0; j < side; j++)
            for (var i = 0; i < side; i++)
            {
                var w = Weight(X0 + i, Z0 + j);
                if (w <= 0) continue;
                float sx = i / (float)Step, sz = j / (float)Step;
                var change = result.Height.Sample(sx, sz) - Sample(start, points, sx, sz);
                heights[j * side + i] = (ushort)Math.Clamp(MathF.Round(heights[j * side + i] + w * change * 65535f), 0, 65535);
            }
        data.WriteHeights(X0, Z0, side, side, heights);

        if (materials is not null) ApplyPaint(terrain, result, materials);
        if (terrain.Landscape is { } prior && result.Landscape is { } patch)
            terrain.Landscape = prior.Rework(this, terrain, patch);
        terrain.RegionEdited(X0, Z0, X0 + Cells, Z0 + Cells);
    }

    void ApplyPaint(Terrain terrain, TerrainSimulationResult result, TerrainMaterialSet materials)
    {
        var data = terrain.Data;
        var layers = data.LayerCount;
        var scale = data.PaintResolution / (float)(terrain.Resolution - 1); // paint texels per grid cell
        int px0 = (int)MathF.Floor(X0 * scale), pz0 = (int)MathF.Floor(Z0 * scale);
        int px1 = Math.Min(data.PaintResolution, (int)MathF.Ceiling((X0 + Cells) * scale)), pz1 = Math.Min(data.PaintResolution, (int)MathF.Ceiling((Z0 + Cells) * scale));
        int width = px1 - px0, height = pz1 - pz0;
        if (width <= 0 || height <= 0) return;

        var fields = Enum.GetValues<TerrainMask>().ToDictionary(m => m, result.Mask);
        var last = result.Resolution - 1;
        // Texel (x, z) of the rectangle, in the window's simulation points.
        (float X, float Z) Where(int x, int z) => (((px0 + x + .5f) / scale - X0) / Step, ((pz0 + z + .5f) / scale - Z0) / Step);
        var fresh = materials.ToPaintTile(width, height, layers, (mask, x, z) =>
        {
            var (fx, fz) = Where(x, z);
            return fields[mask].Sample(Math.Clamp(fx, 0, last), Math.Clamp(fz, 0, last));
        });

        var groups = fresh.Length;
        for (var g = 0; g < groups; g++)
        {
            var old = new byte[width * height * 4];
            data.ReadPaint(g, px0, pz0, width, height, old);
            for (var z = 0; z < height; z++)
                for (var x = 0; x < width; x++)
                {
                    var w = Weight((int)MathF.Round((px0 + x + .5f) / scale), (int)MathF.Round((pz0 + z + .5f) / scale));
                    if (w <= 0) continue;
                    var i = (z * width + x) * 4;
                    for (var c = 0; c < 4; c++) old[i + c] = (byte)Math.Clamp(MathF.Round(old[i + c] + (fresh[g][i + c] - old[i + c]) * w), 0, 255);
                }
            data.WritePaint(g, px0, pz0, width, height, old);
        }
    }

    static float Sample(float[] values, int n, float x, float y)
    {
        x = Math.Clamp(x, 0, n - 1); y = Math.Clamp(y, 0, n - 1);
        int ix = Math.Min((int)x, n - 2), iy = Math.Min((int)y, n - 2);
        float fx = x - ix, fy = y - iy;
        return (values[iy * n + ix] * (1 - fx) + values[iy * n + ix + 1] * fx) * (1 - fy) + (values[(iy + 1) * n + ix] * (1 - fx) + values[(iy + 1) * n + ix + 1] * fx) * fy;
    }

    static TerrainSimulationSettings Clone(TerrainSimulationSettings s) => s.Clone();
}
