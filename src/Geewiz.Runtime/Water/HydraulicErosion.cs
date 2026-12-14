using System.Numerics;

namespace Geewiz;

/// <summary>
/// Water wearing the land: drop by drop, each running downhill, picking up soil where it is fast and has room to carry more, and dropping it where it slows. Drops fall over
/// the ground around the rivers and are let into the rivers themselves, so gullies cut back from the channels, banks round off, and fans and flats build up where the
/// water loses its speed. A particle simulation of rain (after Hans Beyer's), not a solution of the whole flow.
/// </summary>
public static class HydraulicErosion
{
    /// <summary>
    /// Erodes a terrain along some streams (world points, downstream). <paramref name="strength"/> 0 to 1 is how long it has been at work. No point moves more than
    /// <paramref name="most"/> metres. Returns how many grid points changed. Undo by restoring <see cref="Terrain.Capture"/> taken before.
    /// </summary>
    public static int Run(Terrain terrain, IReadOnlyList<IReadOnlyList<Vector3>> streams, float strength, int seed = 1, float most = 10)
    {
        strength = Math.Clamp(strength, 0, 1);
        if (strength <= 0 || terrain.Entity is null || streams.Count == 0 || !Matrix4x4.Invert(terrain.Entity.Transform.WorldMatrix(), out var inverse)) return 0;
        var n = terrain.Resolution;
        var cell = terrain.CellSize;
        var spacing = (cell.X + cell.Y) / 2;
        var half = new Vector2(terrain.Size.X, terrain.Size.Z) / 2;

        // The streams in grid units.
        var lines = streams.Select(s => s.Select(p => Vector3.Transform(p, inverse)).Select(p => new Vector2((p.X + half.X) / cell.X, (p.Z + half.Y) / cell.Y)).ToArray())
            .Where(l => l.Length > 1).ToList();
        if (lines.Count == 0) return 0;
        var spots = new List<Vector2>();
        foreach (var line in lines)
            for (var i = 1; i < line.Length; i++)
            {
                var steps = Math.Max((int)Vector2.Distance(line[i - 1], line[i]), 1);
                for (var k = 0; k < steps; k++) spots.Add(Vector2.Lerp(line[i - 1], line[i], k / (float)steps));
            }

        var was = new float[n * n];
        for (var z = 0; z < n; z++)
            for (var x = 0; x < n; x++) was[z * n + x] = terrain.HeightAtGrid(x, z);
        var height = (float[])was.Clone();

        var random = new Random(seed);
        var drops = (int)Math.Min(spots.Count * 55 * strength, 120_000);
        var around = MathF.Max(40 / spacing, 6);          // how far from the streams rain is followed, in cells
        for (var d = 0; d < drops; d++)
        {
            var at = spots[random.Next(spots.Count)];
            var inStream = d % 3 == 0;
            var spread = inStream ? 1.5f : around;
            at += new Vector2(random.NextSingle() * 2 - 1, random.NextSingle() * 2 - 1) * spread;
            Drop(height, n, spacing, at, water: inStream ? 2.2f : 1, random);
        }

        // The channels cut down: more where the stream is longer (more water) and steeper.
        foreach (var line in lines)
        {
            var length = 0f;
            for (var i = 1; i < line.Length; i++)
            {
                var run = Vector2.Distance(line[i - 1], line[i]) * spacing;
                length += run;
                var drop = Math.Max(Bilinear(height, n, line[i - 1]) - Bilinear(height, n, line[i]), 0);
                var cut = strength * MathF.Min(MathF.Sqrt(length / 200), 2) * MathF.Min(drop / MathF.Max(run, 0.5f) * 8 + 0.3f, 2.5f);
                Dig(height, n, line[i], MathF.Max(7 / spacing, 1.5f), cut);
            }
        }

        var changed = 0;
        for (var z = 0; z < n; z++)
            for (var x = 0; x < n; x++)
            {
                var i = z * n + x;
                var now = Math.Clamp(height[i], was[i] - most, was[i] + most);
                now = Math.Clamp(now, 0, terrain.Size.Y);
                if (MathF.Abs(now - was[i]) < 0.01f) continue;
                terrain.SetHeightAtGrid(x, z, now);
                changed++;
            }
        if (changed > 0) terrain.Refresh();
        return changed;
    }

    static float Bilinear(float[] h, int n, Vector2 at)
    {
        int x = Math.Clamp((int)at.X, 0, n - 2), z = Math.Clamp((int)at.Y, 0, n - 2);
        float u = Math.Clamp(at.X - x, 0, 1), v = Math.Clamp(at.Y - z, 0, 1);
        return Maths.Lerp(Maths.Lerp(h[z * n + x], h[z * n + x + 1], u), Maths.Lerp(h[(z + 1) * n + x], h[(z + 1) * n + x + 1], u), v);
    }

    static void Dig(float[] h, int n, Vector2 at, float radius, float depth)
    {
        for (var z = Math.Max((int)(at.Y - radius), 0); z <= Math.Min((int)(at.Y + radius) + 1, n - 1); z++)
            for (var x = Math.Max((int)(at.X - radius), 0); x <= Math.Min((int)(at.X + radius) + 1, n - 1); x++)
            {
                var d = Vector2.Distance(new Vector2(x, z), at) / radius;
                // Spread over the points it passes: neighbouring steps overlap, so each takes a share.
                if (d < 1) h[z * n + x] -= depth * 0.18f * (1 - d * d);
            }
    }

    static void Drop(float[] h, int n, float spacing, Vector2 at, float water, Random random)
    {
        var way = Vector2.Zero;
        var (speed, load) = (1f, 0f);
        for (var life = 0; life < 70; life++)
        {
            int x = (int)at.X, z = (int)at.Y;
            if (x < 1 || z < 1 || x >= n - 2 || z >= n - 2) return;
            float u = at.X - x, v = at.Y - z;
            float a = h[z * n + x], b = h[z * n + x + 1], c = h[(z + 1) * n + x], d = h[(z + 1) * n + x + 1];
            var slope = new Vector2((b - a) * (1 - v) + (d - c) * v, (c - a) * (1 - u) + (d - b) * u);
            way = way * 0.08f - slope * 0.92f;
            if (way.LengthSquared() < 1e-8f)
            {
                var turn = random.NextSingle() * MathF.Tau;
                way = new Vector2(MathF.Cos(turn), MathF.Sin(turn));
            }
            way = Vector2.Normalize(way);
            var before = Bilinear(h, n, at);
            var next = at + way;
            if (next.X < 1 || next.Y < 1 || next.X >= n - 2 || next.Y >= n - 2) return;
            var fall = Bilinear(h, n, next) - before;

            var capacity = MathF.Max(-fall / spacing, 0.015f) * speed * water * 3.2f;
            if (load > capacity || fall > 0)
            {
                // Slowing (or running into a hollow): drop what it can't carry, filling no higher than the hollow.
                var lay = fall > 0 ? MathF.Min(fall, load) : (load - capacity) * 0.25f;
                load -= lay;
                h[z * n + x] += lay * (1 - u) * (1 - v);
                h[z * n + x + 1] += lay * u * (1 - v);
                h[(z + 1) * n + x] += lay * (1 - u) * v;
                h[(z + 1) * n + x + 1] += lay * u * v;
            }
            else
            {
                var take = MathF.Min((capacity - load) * 0.28f, -fall);
                load += take;
                // Worn from a small patch round the drop, so it doesn't drill pits.
                var total = 0f;
                Span<float> share = stackalloc float[16];
                for (var j = -1; j <= 2; j++)
                    for (var i = -1; i <= 2; i++)
                    {
                        var s = MathF.Max(0, 1.8f - Vector2.Distance(new Vector2(x + i, z + j), at));
                        share[(j + 1) * 4 + i + 1] = s;
                        total += s;
                    }
                for (var j = -1; j <= 2; j++)
                    for (var i = -1; i <= 2; i++)
                    {
                        int px = x + i, pz = z + j;
                        if (px >= 0 && pz >= 0 && px < n && pz < n) h[pz * n + px] -= take * share[(j + 1) * 4 + i + 1] / total;
                    }
            }
            speed = MathF.Sqrt(MathF.Max(speed * speed - fall / spacing * 6, 0.05f));
            water *= 0.985f;
            at = next;
        }
    }
}
