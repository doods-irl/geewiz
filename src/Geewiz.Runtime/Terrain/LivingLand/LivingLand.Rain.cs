using System.Numerics;

namespace Geewiz;

public static partial class LivingLand
{
    /// <summary>Cubic metres a second off each square kilometre when the rivers fill their banks (which is what shapes them), for a land's rainfall, and the hectares that make a stream in it.</summary>
    public static float Runoff(LivingLandSettings s) => 6 * MathF.Max(s.Rain, .1f);
    public static float Catchment(LivingLandSettings s) => 7 / MathF.Max(s.Rain, .3f);

    /// <summary>
    /// Lets the rivers and lakes of a finished land form by themselves (<see cref="RiverFlow"/>), over the ground as it will really be: the fine one, if there is one. The water shapes its beds, and
    /// the land's maps, its list of rivers and its trees are brought into line with where it ended up. Water that comes in from the country beyond the map comes in at its edges.
    /// </summary>
    public static void Rain(LivingLandResult land, TerrainDetailResult? fine, LivingLandSettings settings, Action<float>? progress = null, CancellationToken cancel = default)
    {
        var map = land.Map;
        int m = map.Resolution, full = fine?.Resolution ?? m, n = Math.Min(full, 1025);
        var top = map.Size.Y;
        float[] ground;
        if (fine is null) ground = [.. map.Height.Data.Select(h => h * top)];
        else
        {
            var heights = fine.Data.AllHeights();
            var step = (full - 1) / (n - 1);
            ground = new float[n * n];
            for (var i = 0; i < ground.Length; i++) ground[i] = heights[i / n * step * full + i % n * step] / 65535f * top;
        }
        var cell = map.Size.X / (n - 1);
        var rain = new float[n * n];
        var scale = (m - 1) / (float)(n - 1);
        for (var i = 0; i < rain.Length; i++) rain[i] = 1;
        // Where the run knew of a river crossing the edge on its way in, its water is let in there.
        var least = Catchment(settings) * 1e4f;
        const int inside = 4;
        void Edge(Func<int, int> at, Func<int, int> inner)
        {
            for (var k = 8; k < m - 8; k++)
            {
                var passing = land.Discharge[at(k)];
                if (passing < least || map.Height.Data[inner(k)] >= map.Height.Data[at(k)]) continue;
                var biggest = true;
                for (var d = -6; d <= 6; d++) biggest &= d == 0 || land.Discharge[at(k + d)] is var other && (other < passing || other == passing && d > 0);
                if (!biggest) continue;
                var j = inner(k);
                rain[(int)(j / m / scale) * n + (int)(j % m / scale)] += passing / (cell * cell);
            }
        }
        Edge(k => k, k => inside * m + k);
        Edge(k => (m - 1) * m + k, k => (m - 1 - inside) * m + k);
        Edge(k => k * m, k => k * m + inside);
        Edge(k => k * m + m - 1, k => k * m + m - 1 - inside);

        var before = (float[])ground.Clone();
        var water = RiverFlow.Form(ground, n, cell, rain, new RiverFlowSettings
        {
            Runoff = Runoff(settings), SmallestCatchment = Catchment(settings), Seed = settings.Seed, Meander = settings.Momentum, MainWidth = settings.MainRiver, Sea = land.SeaLevel > 0 ? land.SeaLevel : float.NaN,
        }, progress, cancel);
        if (fine is not null)
        {
            var data = fine.Data.Fork();
            FlowingWater.Lower(data, top, before, water.Ground, n);
            fine.Data = data;
        }
        var (now, was) = (new Field2D(n, n, water.Ground), new Field2D(n, n, before));
        Jobs.ParallelFor(0, m, z =>
        {
            for (var x = 0; x < m; x++)
            {
                var i = z * m + x;
                map.Height.Data[i] = Math.Clamp(map.Height.Data[i] + (now.Sample(x / scale, z / scale) - was.Sample(x / scale, z / scale)) / top, 0, 1);
                var w = Math.Min((int)(z / scale + .5f), n - 1) * n + Math.Min((int)(x / scale + .5f), n - 1);
                if (water.Marine[w]) { map.River.Data[i] = 0; continue; }
                var wet = water.Depth[w] > .03f;
                map.River.Data[i] = wet ? 1 : 0;
                map.Water.Data[i] = wet ? water.Depth[w] : 0;
                if (wet) map.Wetness.Data[i] = 1;
            }
        });
        var half = map.Size.X / 2;
        land.Trees = [.. land.Trees.Where(t => water.Depth[Math.Clamp((int)((t.Z + half) / cell + .5f), 0, n - 1) * n + Math.Clamp((int)((t.X + half) / cell + .5f), 0, n - 1)] < .03f)];
        land.Rivers = [.. water.Courses.Where(c => c.Points.Count * cell > 60).Select(c =>
        {
            var points = c.Points.Select(p => new Vector3(p.X * cell - half, p.Y, p.Z * cell - half)).ToList();
            var depths = c.Points.Select(p => MathF.Max(water.Depth[(int)(p.Z + .5f) * n + (int)(p.X + .5f)], .05f)).ToList();
            return new ErosionRiver(points, c.Widths, depths.Average(), Depths: depths);
        })];
        land.Water = water;
    }
}
