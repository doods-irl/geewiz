using System.Numerics;

namespace Geewiz;

/// <summary>One byte per sample. 255 excludes terrestrial plants, 0..254 measures root access to fresh water on dry ground.</summary>
public sealed record RiparianMap(int Side, byte[] Cells)
{
    /// <summary>Interleaved gravel, sand, silt cover and shallow groundwater availability, each 0..255.</summary>
    public byte[] Soil { get; init; } = [];
    public Vector4[] Stones { get; init; } = [];

    /// <summary>Groundwater reaching the surface from upslope, 0..255 per sample: seeps, spring lines and wetland flats. 0 in open water.</summary>
    public byte[] Seep { get; init; } = [];

    /// <summary>Spring heads: terrain-local x, z (metres) and strength 0..1.</summary>
    public Vector3[] Springs { get; init; } = [];

    /// <summary>The terrain's width and depth when baked, in metres, to turn local positions into map coordinates.</summary>
    public Vector2 Extent { get; init; }

    public float SeepAt(float u, float v)
    {
        if (Side < 2 || Seep.Length != Side * Side || u < 0 || v < 0 || u > 1 || v > 1) return 0;
        float x = u * (Side - 1), z = v * (Side - 1);
        int i = Math.Min((int)x, Side - 2), j = Math.Min((int)z, Side - 2);
        float Row(int k) => Maths.Lerp(Seep[k], Seep[k + 1], x - i);
        return Maths.Lerp(Row(j * Side + i), Row((j + 1) * Side + i), z - j) / 255;
    }

    public Vector4 SoilAt(float u, float v)
    {
        if (Side < 2 || Soil.Length != Side * Side * 4 || u < 0 || v < 0 || u > 1 || v > 1) return default;
        float x = u * (Side - 1), z = v * (Side - 1);
        int i = Math.Min((int)x, Side - 2), j = Math.Min((int)z, Side - 2);
        Vector4 Read(int k) => new(Soil[k], Soil[k+1], Soil[k+2], Soil[k+3]);
        Vector4 Row(int k) => Vector4.Lerp(Read(k), Read(k + 4), x - i);
        return Vector4.Lerp(Row(4 * (j * Side + i)), Row(4 * ((j + 1) * Side + i)), z - j) / 255;
    }

    // Open seeps keep only sparse cover: the mud of a spring flush shows through.
    internal static float Fertility(Vector4 soil, float seep = 0) =>
        (1 + .35f * soil.Z - .45f * soil.X - .26f * soil.Y) * (1 + .22f * soil.W - .5f * Maths.SmoothStep(.8f, 1, soil.W))
        * (1 - .35f * Maths.SmoothStep(.4f, 1, seep));

    internal float Sample(float u, float v)
    {
        if (Side < 2 || Cells.Length != Side * Side || u < 0 || v < 0 || u > 1 || v > 1) return 0;
        float x = u * (Side - 1), z = v * (Side - 1);
        int i = Math.Min((int)x, Side - 2), j = Math.Min((int)z, Side - 2);
        byte center = Cells[(int)(z + .5f) * Side + (int)(x + .5f)];
        if (center == 255) return -1;
        byte Land(int a) => Cells[a] == 255 ? center : Cells[a];
        float Row(int a) => Maths.Lerp(Land(a), Land(a + 1), x - i);
        return Math.Min(1, Maths.Lerp(Row(j * Side + i), Row((j + 1) * Side + i), z - j) / 254);
    }
}

public static partial class LandscapeEvolution
{
    // Re-measure after meanders, oxbows and mouth cuts. A drainage line on the original hillside
    // can be a long way from the water that the artist actually sees.
    internal static RiparianMap Banks(ErosionResult land, CancellationToken cancel = default,
        float[]? gravel = null, float[]? sand = null, float[]? original = null, float[]? rain = null, float recharge = 1, int seed = 1, float[]? drainage = null)
    {
        int n = Math.Min(1025, land.Resolution);
        var h = n == land.Resolution ? land.Heights : Resample(land.Heights, land.Resolution, n);
        var sediment = n == land.Resolution ? land.Deposit : Resample(land.Deposit, land.Resolution, n);
        var level = new float[h.Length];
        TerrainSimulator.Route(h, n, new int[h.Length], new int[h.Length], level, 0);
        var grid = new Grid { N = n, H = h, Sea = land.SeaLevel, Marine = new bool[h.Length] };
        if (land.SeaLevel >= 0) FindSea(grid);
        float dx = land.Size.X / (n - 1), dz = land.Size.Z / (n - 1);
        float diagonal = MathF.Sqrt(dx * dx + dz * dz);
        var cells = new byte[h.Length];
        for (int i = 0; i < cells.Length; i++)
            if (grid.Marine[i] || level[i] > h[i] + .3f) cells[i] = 255;

        foreach (var river in land.Rivers)
        {
            cancel.ThrowIfCancellationRequested();
            var spline = new Spline { Points = [.. river.Points] };
            float length = 0;
            for (int i = 1; i < river.Points.Count; i++) length += Vector3.Distance(river.Points[i-1], river.Points[i]);
            int steps = Math.Clamp((int)(2 * length / Math.Min(dx, dz)) + 2, 8, 20000);
            for (int k = 0; k <= steps; k++)
            {
                float t = k / (float)steps;
                var p = spline.EvaluateLocal(t);
                float along = t * (river.Widths.Count - 1);
                int j = Math.Min((int)along, river.Widths.Count - 2);
                float width = Maths.Lerp(river.Widths[j], river.Widths[j + 1], along - j);
                Disc(n, land.Size, new(p.X, p.Z), Math.Max(width * .5f, .55f * diagonal), (i, _) =>
                {
                    cells[i] = 255;
                    level[i] = Math.Max(level[i], p.Y);
                }, margin: 0);
            }
        }

        // Distance through soil, in metres. Climbing a metre costs ten flat metres.
        // Alluvium holds moisture longer. Only freshwater fronts can seed the search.
        const float reach = 36;
        var cost = new float[h.Length];
        Array.Fill(cost, reach);
        var queue = new PriorityQueue<int, float>();
        void Spread(int c, float distance)
        {
            foreach (var (ox, oz) in Around)
            {
                int x = c % n + ox, z = c / n + oz;
                if ((uint)x >= n || (uint)z >= n) continue;
                int i = z * n + x;
                if (cells[i] == 255) continue;
                float step = ox == 0 ? dz : oz == 0 ? dx : diagonal;
                float next = distance + step / (1 + .6f * Math.Clamp(sediment[i], 0, 1))
                    + 10 * Math.Max(0, h[i] - (cells[c] == 255 ? level[c] : h[c]));
                if (next >= cost[i]) continue;
                cost[i] = next;
                queue.Enqueue(i, next);
            }
        }
        for (int i = 0; i < cells.Length; i++)
            if (cells[i] == 255 && !grid.Marine[i]) Spread(i, 0);
        while (queue.TryDequeue(out int i, out float distance))
        {
            cancel.ThrowIfCancellationRequested();
            if (distance > cost[i]) continue;
            cells[i] = (byte)MathF.Round(254 * (1 - Maths.SmoothStep(0, reach, distance)));
            Spread(i, distance);
        }
        if (land.SeaLevel >= 0)
            for (int i = 0; i < h.Length; i++)
                if (grid.Marine[i]) level[i] = land.SeaLevel;
        drainage ??= land.Drainage.Length == land.Resolution * land.Resolution
            ? (n == land.Resolution ? land.Drainage : Resample(land.Drainage, land.Resolution, n)) : null;
        return Groundwater(n, cells, h, level, grid.Marine, sediment, gravel, sand, original, rain, drainage,
            recharge, seed, land.Size, cancel);
    }
}
