using System.Numerics;

namespace Geewiz;

/// <summary>
/// How water moves over a terrain's ground, on a grid of it: the level water would have to stand at to get away from each point (hollows fill until they spill over their
/// lowest lip), which way it runs on that surface, and how much ground drains through each point. What the river and lake simulations read.
/// </summary>
internal sealed class Hydrology
{
    public const int Finest = 385;

    public static readonly (int X, int Z, float Far)[] Around = [(1, 0, 1), (-1, 0, 1), (0, 1, 1), (0, -1, 1), (1, 1, 1.4142f), (1, -1, 1.4142f), (-1, 1, 1.4142f), (-1, -1, 1.4142f)];

    public readonly int N;
    public readonly Vector2 Cell, Half;
    public readonly Matrix4x4 World, Inverse;
    public readonly float Up, SeaLocal;
    public readonly float[] Ground, Filled, Gathered;
    public readonly int[] Receiver;

    public float CellArea => Cell.X * Cell.Y;

    /// <summary>Where a grid point is, in the terrain's own x and z.</summary>
    public Vector2 At(int i) => new(-Half.X + i % N * Cell.X, -Half.Y + i / N * Cell.Y);

    /// <summary>The grid point nearest a place in the terrain's own x and z.</summary>
    public int Nearest(float x, float z) => Math.Clamp((int)MathF.Round((z + Half.Y) / Cell.Y), 0, N - 1) * N + Math.Clamp((int)MathF.Round((x + Half.X) / Cell.X), 0, N - 1);

    readonly int[] _order = [];
    public void RefreshSpill(float[] spill)
    {
        foreach (int c in _order)
            spill[c] = Receiver[c] < 0 ? Ground[c] : Math.Max(Ground[c], spill[Receiver[c]]);
    }

    public Hydrology(Terrain terrain, float? sea, int limit = Finest, float[]? spill = null)
        : this(terrain.Entity!.Transform.WorldMatrix(), new Vector2(terrain.Size.X, terrain.Size.Z) * .5f,
            Math.Min(terrain.Resolution, limit), sea, terrain, null, spill) { }

    // Snapshot on the simulation thread. The worker never accesses the scene,
    // the mutable terrain tile cache, or the active solver's water budgets.
    public Task<Hydrology> RebuildAsync(float? sea)
    {
        var heights = (float[])Ground.Clone();
        return Task.Run(() => new Hydrology(World, Half, N, sea, null, heights, new float[heights.Length]));
    }

    Hydrology(Matrix4x4 world, Vector2 half, int n, float? sea, Terrain? terrain, float[]? heights, float[]? spill)
    {
        World = world;
        Matrix4x4.Invert(World, out Inverse);
        Half = half;
        N = n;
        Cell = 2 * half / (n - 1);
        Up = World.M42;
        SeaLocal = sea is { } level ? level - Up : float.MinValue;
        Ground = heights ?? new float[n * n];
        if (terrain != null)
            for (var z = 0; z < n; z++)
                for (var x = 0; x < n; x++) Ground[z * n + x] = terrain.HeightAtLocal(-Half.X + x * Cell.X, -Half.Y + z * Cell.Y);

        // Priority flood from the map's edge and the sea: lowest first, each point stands at least as high as the one water would leave it by.
        Filled = new float[n * n];
        var parent = new int[n * n];
        var order = new List<int>(n * n);
        var seen = new bool[n * n];
        var queue = new PriorityQueue<int, float>();
        for (var z = 0; z < n; z++)
            for (var x = 0; x < n; x++)
            {
                var i = z * n + x;
                if (x != 0 && z != 0 && x != n - 1 && z != n - 1 && Ground[i] > SeaLocal) continue;
                (seen[i], parent[i], Filled[i]) = (true, -1, Ground[i]);
                queue.Enqueue(i, Filled[i]);
            }
        while (queue.TryDequeue(out var c, out _))
        {
            order.Add(c);
            foreach (var (dx, dz, _) in Around)
            {
                int x = c % n + dx, z = c / n + dz;
                if (x < 0 || z < 0 || x >= n || z >= n || seen[z * n + x]) continue;
                var next = z * n + x;
                (seen[next], parent[next]) = (true, c);
                Filled[next] = MathF.Max(Ground[next], Filled[c] + 0.001f);
                queue.Enqueue(next, Filled[next]);
            }
        }

        // Downhill on that surface, and the rain gathered along it.
        Receiver = new int[n * n];
        for (var c = 0; c < n * n; c++)
        {
            Receiver[c] = parent[c];
            if (parent[c] < 0) continue;
            var steepest = 0.0005f;
            foreach (var (dx, dz, far) in Around)
            {
                int x = c % n + dx, z = c / n + dz;
                if (x < 0 || z < 0 || x >= n || z >= n) continue;
                var fall = (Filled[c] - Filled[z * n + x]) / far;
                if (fall > steepest) (steepest, Receiver[c]) = (fall, z * n + x);
            }
        }
        // Reconstruct physical spill elevations downstream first. The small
        // gradient used for routing across flats must not impound real water.
        if (spill != null)
        {
            _order = order.ToArray();
            RefreshSpill(spill);
        }
        Gathered = new float[n * n];
        Array.Fill(Gathered, CellArea);
        for (var k = order.Count - 1; k >= 0; k--)
        {
            var c = order[k];
            if (Receiver[c] >= 0) Gathered[Receiver[c]] += Gathered[c];
        }
    }

    /// <summary>The connected hollow holding a point: the points water stands over (more than <paramref name="wet"/> deep) at about the same level.</summary>
    public List<int> Hollow(int start, bool[] counted, float wet = 0.05f)
    {
        var surface = Filled[start];
        var points = new List<int>();
        var open = new Stack<int>([start]);
        counted[start] = true;
        while (open.TryPop(out var at))
        {
            points.Add(at);
            foreach (var (dx, dz, _) in Around)
            {
                int x = at % N + dx, z = at / N + dz;
                if (x < 0 || z < 0 || x >= N || z >= N) continue;
                var next = z * N + x;
                if (counted[next] || Filled[next] - Ground[next] < wet || MathF.Abs(Filled[next] - surface) > 0.6f) continue;
                counted[next] = true;
                open.Push(next);
            }
        }
        return points;
    }
}
