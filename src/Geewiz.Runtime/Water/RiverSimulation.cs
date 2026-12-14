using System.Numerics;

namespace Geewiz;

/// <summary>A hollow the water had to fill before it could go on: where, and how high its surface stands (world).</summary>
public readonly record struct RiverLake(Vector3 Centre, float Level, float Depth, float Area);

/// <summary>One branch of a river: its path (world, in the way the water runs), its widths, how many joins from the main stream it is, and whether it is an arm of a delta.</summary>
public sealed record RiverBranch(IReadOnlyList<Vector3> Points, IReadOnlyList<float> Widths, int Order, bool Delta = false);

/// <summary>The way water takes over a terrain from a spring: its path (world, never rising), how wide it is at each point, the lakes it fills on the way and where it ends.</summary>
public sealed record RiverCourse(IReadOnlyList<Vector3> Points, IReadOnlyList<float> Widths, IReadOnlyList<RiverLake> Lakes, bool ReachesWater)
{
    /// <summary>The streams that feed it (each ending where it joins, which may be on another of these) and, where it meets the sea on flat ground, the arms of its delta.</summary>
    public IReadOnlyList<RiverBranch> Branches { get; init; } = [];

    public float Length => Enumerable.Range(1, Math.Max(Points.Count - 1, 0)).Sum(i => Vector3.Distance(Points[i - 1], Points[i]));
}

/// <summary>
/// Finds the river a terrain would have from a spring, the way water does it. Every point of the ground is given the level water would have to stand at to get away from
/// there (hollows fill until they spill over their lowest lip), and the downhill direction on that surface: so from any spring the path always reaches the sea or the edge
/// of the map. Rain on the whole map is run down the same directions, so the river grows wider where valleys feed it. Where the ground is nearly flat it wanders in
/// meanders. The result is unique to the land it ran over.
/// </summary>
public static class RiverSimulation
{
    /// <summary>A stream's cells made into its course: eased, meandering on the flat, with control points a few widths apart on a surface that never rises.</summary>
    static (List<Vector3> Points, List<float> Widths, Vector2[] Line, float[] Surface) Shape(Terrain terrain, Hydrology water, List<int> path, float[] widths, float meander, int seed,
        (Vector2 At, float Surface)? join)
    {
        var (n, cell, half, world) = (water.N, water.Cell, water.Half, water.World);
        var (ground, filled) = (water.Ground, water.Filled);
        // The course: the path's cells eased out of their eight directions.
        var line = path.Select(c => new Vector2(-half.X + c % n * cell.X, -half.Y + c / n * cell.Y)).ToArray();
        for (var pass = 0; pass < 12; pass++)
        {
            var next = (Vector2[])line.Clone();
            for (var i = 1; i < line.Length - 1; i++) next[i] = line[i - 1] * 0.25f + line[i] * 0.5f + line[i + 1] * 0.25f;
            line = next;
        }
        var surfaces = path.Select(c => filled[c]).ToArray();
        var widest = widths[^1];

        // Meanders on the flat: swung from side to side, never up a bank.
        var along = 0f;
        var swing = 0f;
        var phase = (seed * 2.399f) % MathF.Tau;
        var wandered = (Vector2[])line.Clone();
        for (var i = 1; i < line.Length - 1; i++)
        {
            var step = Vector2.Distance(line[i - 1], line[i]);
            along += step;
            var window = Math.Min(8, Math.Min(i, line.Length - 1 - i));
            var run = MathF.Max(Vector2.Distance(line[i - window], line[i + window]), 0.1f);
            var slope = (surfaces[i - window] - surfaces[i + window]) / run;
            var flat = 1 - Maths.SmoothStep(0.012f, 0.05f, slope);
            phase += MathF.Tau * step / (widths[i] * 14 + 20) * (1 + 0.35f * Noise.Perlin(along / 90, seed * 3.1f));
            swing = Maths.Lerp(swing, flat, 0.15f);
            var way = line[i + 1] - line[i - 1];
            if (way.LengthSquared() < 1e-6f) continue;
            var side = Vector2.Normalize(new Vector2(-way.Y, way.X));
            var offset = side * (MathF.Sin(phase) * widths[i] * 1.8f * Math.Clamp(meander, 0, 1) * swing * Maths.SmoothStep(0, 60, MathF.Min(along, (line.Length - 1 - i) * cell.X)));
            var to = line[i] + offset;
            if (MathF.Abs(to.X) < half.X && MathF.Abs(to.Y) < half.Y && terrain.HeightAtLocal(to.X, to.Y) <= surfaces[i] + 1.2f) wandered[i] = to;
        }

        // Control points a few widths apart (no more than a spline wants), the surface never rising.
        var total = 0f;
        for (var i = 1; i < wandered.Length; i++) total += Vector2.Distance(wandered[i - 1], wandered[i]);
        var apart = MathF.Max(MathF.Max(widest * 1.6f, cell.X * 3), total / 140);
        var points2 = new List<Vector3>();
        var wide = new List<float>();
        var since = apart;
        var low = float.MaxValue;
        var surface = new float[wandered.Length];
        // A branch arrives where the stream it joins actually runs, easing to it over its last stretch.
        if (join is { } meet)
        {
            var miss = meet.At - wandered[^1];
            for (var i = 0; i < wandered.Length; i++) wandered[i] += miss * Maths.SmoothStep(MathF.Max(wandered.Length - 14, 0), wandered.Length - 1, i);
        }
        for (var i = 0; i < wandered.Length; i++)
        {
            if (i > 0) since += Vector2.Distance(wandered[i - 1], wandered[i]);
            // The water sits a little below the ground it runs over (in a hollow, at the lake's own level).
            var y = filled[path[i]] - ground[path[i]] > 1 ? filled[path[i]] : MathF.Min(filled[path[i]], terrain.HeightAtLocal(wandered[i].X, wandered[i].Y)) - 0.5f;
            low = MathF.Min(low, y);
            if (join is { } end) low = MathF.Max(low, end.Surface);          // never below what it flows into
            if (join is { } last && i == wandered.Length - 1) low = last.Surface;
            surface[i] = low;
            if (since < apart && i != wandered.Length - 1) continue;
            since = 0;
            points2.Add(Vector3.Transform(new Vector3(wandered[i].X, MathF.Max(low, 0.05f), wandered[i].Y), world));
            wide.Add(widths[i]);
        }
        return (points2, wide, wandered, surface);
    }

    /// <summary>
    /// The course from <paramref name="spring"/> (world; only x and z count). <paramref name="sea"/> is the height of any sea (the river ends there),
    /// <paramref name="sourceWidth"/> how wide it begins, <paramref name="meander"/> 0 to 1 how much it wanders on flat ground, <paramref name="branching"/> 0 to 1 how small a
    /// stream still counts as a branch (0: the main stream only). Null when the spring is off the terrain or in the sea.
    /// </summary>
    public static RiverCourse? Trace(Terrain terrain, Vector3 spring, float sourceWidth = 3, float meander = 0.5f, float? sea = null, int seed = 1, float branching = 0.5f)
    {
        if (terrain.Entity is null || !Matrix4x4.Invert(terrain.Entity.Transform.WorldMatrix(), out var inverse)) return null;
        var world = terrain.Entity.Transform.WorldMatrix();
        var from = Vector3.Transform(spring, inverse);
        var half = new Vector2(terrain.Size.X, terrain.Size.Z) * 0.5f;
        if (MathF.Abs(from.X) > half.X || MathF.Abs(from.Z) > half.Y) return null;

        var water = new Hydrology(terrain, sea);
        var (n, cell, up, seaLocal) = (water.N, water.Cell, water.Up, water.SeaLocal);
        var (ground, filled, receiver, gathered) = (water.Ground, water.Filled, water.Receiver, water.Gathered);

        var start = water.Nearest(from.X, from.Z);
        if (ground[start] <= seaLocal || receiver[start] < 0) return null;
        var path = new List<int> { start };
        while (receiver[path[^1]] >= 0 && path.Count < n * n) path.Add(receiver[path[^1]]);

        // Hollows on the way: where the water stands well above the ground.
        var lakes = new List<RiverLake>();
        var counted = new bool[n * n];
        foreach (var c in path)
        {
            if (filled[c] - ground[c] < 1 || counted[c]) continue;
            var surface = filled[c];
            var hollow = water.Hollow(c, counted);
            var deepest = hollow.MinBy(i => ground[i]);
            var points = hollow.Count;
            var depth = surface - ground[deepest];
            var area = points * cell.X * cell.Y;
            if (depth < 1.5f || points < 12) continue;
            lakes.Add(new RiverLake(Vector3.Transform(new Vector3(-half.X + deepest % n * cell.X, surface, -half.Y + deepest / n * cell.Y), world), surface + up, depth, area));
        }

        float WidthFor(float area, float scale) => sourceWidth * scale * Math.Clamp(MathF.Sqrt(1 + area / 40000), 1, 6);
        var widths = new float[path.Count];
        var widest = sourceWidth;
        for (var i = 0; i < path.Count; i++) widths[i] = widest = MathF.Max(widest, WidthFor(gathered[path[i]], 1));
        var main = Shape(terrain, water, path, widths, meander, seed, null);
        if (main.Points.Count < 2) return null;

        // Where each cell of every stream so far came to lie, so that what joins it meets it there.
        var joined = new Dictionary<int, (Vector2 At, float Surface, float Width, int Order)>();
        for (var i = 0; i < path.Count; i++) joined[path[i]] = (main.Line[i], main.Surface[i], widths[i], 0);
        var branches = new List<RiverBranch>();
        if (branching > 0)
        {
            // Which cells drain into each.
            var donors = new List<int>[n * n];
            for (var c = 0; c < n * n; c++)
                if (receiver[c] >= 0) (donors[receiver[c]] ??= []).Add(c);
            var total = (n - 1) * (n - 1) * water.CellArea;
            var enough = total * Maths.Lerp(0.03f, 0.0025f, Math.Clamp(branching, 0, 1));
            var open = new PriorityQueue<(int Head, int Join), float>();   // the biggest streams first
            void Offer(int join)
            {
                foreach (var donor in donors[join] ?? [])
                    if (!joined.ContainsKey(donor) && gathered[donor] >= enough && ground[donor] > seaLocal) open.Enqueue((donor, join), -gathered[donor]);
            }
            foreach (var c in path.Skip(1)) Offer(c);
            var most = (int)MathF.Round(4 + 28 * Math.Clamp(branching, 0, 1));
            while (branches.Count < most && open.TryDequeue(out var next, out _))
            {
                if (joined.ContainsKey(next.Head)) continue;
                // Upstream from the join, always taking the bigger water, to where it is too little to count.
                var cells = new List<int> { next.Head };
                while (true)
                {
                    var best = -1;
                    foreach (var donor in donors[cells[^1]] ?? [])
                        if (!joined.ContainsKey(donor) && gathered[donor] >= enough * 0.35f && ground[donor] > seaLocal && (best < 0 || gathered[donor] > gathered[best])) best = donor;
                    if (best < 0) break;
                    cells.Add(best);
                }
                if (cells.Count < 6) continue;
                cells.Reverse();
                var into = joined[next.Join];
                cells.Add(next.Join);
                var wide = new float[cells.Count];
                var so = sourceWidth * 0.4f;
                for (var i = 0; i < cells.Count; i++) wide[i] = so = MathF.Min(MathF.Max(so, WidthFor(gathered[cells[Math.Min(i, cells.Count - 2)]], 0.65f)), into.Width * 0.85f);
                var shaped = Shape(terrain, water, cells, wide, meander, seed + branches.Count * 7 + 1, (into.At, into.Surface));
                if (shaped.Points.Count < 2) continue;
                var order = into.Order + 1;
                for (var i = 0; i < cells.Count - 1; i++) joined[cells[i]] = (shaped.Line[i], shaped.Surface[i], wide[i], order);
                branches.Add(new RiverBranch(shaped.Points, shaped.Widths, order));
                for (var i = 1; i < cells.Count - 1; i++) Offer(cells[i]);
            }

            // A delta: reaching the sea over flat ground, the river drops its load and splits.
            if (ground[path[^1]] <= seaLocal && path.Count > 20)
            {
                var fork = path.Count * 4 / 5;
                var drop = surfaces(fork) - surfaces(path.Count - 1);
                var reach = Vector2.Distance(main.Line[fork], main.Line[^1]);
                if (reach > widest * 4 && drop / reach < 0.03f)
                    for (var side = -1; side <= 1; side += 2)
                    {
                        var way = Vector2.Normalize(main.Line[^1] - main.Line[fork]);
                        var across = new Vector2(-way.Y, way.X) * side;
                        var arm = new List<Vector3>();
                        var low = main.Surface[fork];
                        for (var k = 0; k <= 8; k++)
                        {
                            var t = k / 8f;
                            var at = Vector2.Lerp(main.Line[fork], main.Line[^1], t) + across * (MathF.Sin(t * MathF.PI / 2) * reach * 0.45f);
                            at = Vector2.Clamp(at, -half, half);
                            low = MathF.Min(low, MathF.Max(terrain.HeightAtLocal(at.X, at.Y) - 0.5f, seaLocal));
                            arm.Add(Vector3.Transform(new Vector3(at.X, MathF.Max(low, 0.05f), at.Y), world));
                        }
                        branches.Add(new RiverBranch(arm, [.. Enumerable.Repeat(widest * 0.55f, arm.Count)], 1, Delta: true));
                    }
            }
        }
        float surfaces(int i) => filled[path[i]];
        return new RiverCourse(main.Points, main.Widths, lakes, ground[path[^1]] <= seaLocal) { Branches = branches };
    }
}
