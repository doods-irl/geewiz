using System.Numerics;

namespace Geewiz;

/// <summary>A lake the land would hold, and whether the ground already holds it or a basin has to be dug for it.</summary>
public readonly record struct LakeSite(RiverLake Lake, bool Dug, float Catchment);

/// <summary>
/// Where lakes would form on a terrain. Hollows are filled as far as the rain falling on the ground that drains into them can keep them (a big dry basin holds only a pool in
/// its bottom). Land worn by rivers has few hollows of its own, so lakes can also be put where water gathers on nearly level ground, with a basin to be dug.
/// </summary>
public static class LakeSimulation
{
    /// <summary>
    /// The lakes of a terrain, biggest first. <paramref name="rain"/> 0 to 1 is how wet the climate is (more and fuller lakes), <paramref name="most"/> how many at most,
    /// <paramref name="dig"/> whether to add sites that need a basin when the ground holds fewer. <paramref name="sea"/> is the height of any sea (no lakes below it).
    /// </summary>
    public static IReadOnlyList<LakeSite> Find(Terrain terrain, float rain = 0.5f, int most = 8, bool dig = true, float? sea = null)
    {
        if (terrain.Entity is null || rain <= 0 || most <= 0) return [];
        var water = new Hydrology(terrain, sea);
        var n = water.N;
        var sites = new List<LakeSite>();
        var counted = new bool[n * n];
        var smallest = MathF.Max(terrain.Size.X * terrain.Size.Z * 0.0004f, 150);

        // What the ground holds.
        for (var i = 0; i < n * n; i++)
        {
            if (counted[i] || water.Filled[i] - water.Ground[i] < 0.5f || water.Ground[i] <= water.SeaLocal) continue;
            var hollow = water.Hollow(i, counted);
            var catchment = hollow.Max(c => water.Gathered[c]);
            // Rain on the catchment keeps at most this much water open to the sun.
            var keeps = catchment * 0.35f * Math.Clamp(rain, 0, 1);
            var byDepth = hollow.OrderBy(c => water.Ground[c]).ToList();
            var level = water.Filled[i];
            if (byDepth.Count * water.CellArea > keeps)
            {
                var count = Math.Max((int)(keeps / water.CellArea), 1);
                level = water.Ground[byDepth[Math.Min(count, byDepth.Count - 1)]];
            }
            var wet = byDepth.TakeWhile(c => water.Ground[c] < level).ToList();
            var area = wet.Count * water.CellArea;
            var depth = level - water.Ground[byDepth[0]];
            if (area < smallest || depth < 1.2f) continue;
            var at = water.At(byDepth[0]);
            var centre = Vector3.Transform(new Vector3(at.X, level, at.Y), water.World);
            sites.Add(new LakeSite(new RiverLake(centre, level + water.Up, depth, area), Dug: false, catchment));
        }
        sites = [.. sites.OrderByDescending(s => s.Lake.Area).Take(most)];

        // Where water gathers on level ground, if the ground holds fewer than the rain would make.
        var wanted = (int)MathF.Round(most * Math.Clamp(rain, 0, 1));
        if (!dig || sites.Count >= wanted) return sites;
        var apart = MathF.Max(terrain.Size.X, terrain.Size.Z) * 0.18f;
        var margin = Math.Max(n / 10, 4);
        var candidates = new List<(int Point, float Score)>();
        for (var z = margin; z < n - margin; z += 2)
            for (var x = margin; x < n - margin; x += 2)
            {
                var i = z * n + x;
                if (water.Ground[i] <= water.SeaLocal + 1 || water.Gathered[i] < smallest * 12) continue;
                var steep = MathF.Max(MathF.Abs(water.Ground[i + 4] - water.Ground[i - 4]) / (8 * water.Cell.X), MathF.Abs(water.Ground[i + 4 * n] - water.Ground[i - 4 * n]) / (8 * water.Cell.Y));
                if (steep > 0.08f) continue;
                candidates.Add((i, water.Gathered[i] / (1 + steep * 60)));
            }
        foreach (var (point, _) in candidates.OrderByDescending(c => c.Score))
        {
            if (sites.Count >= wanted) break;
            var at = water.At(point);
            var centre = Vector3.Transform(new Vector3(at.X, water.Ground[point], at.Y), water.World);
            if (sites.Any(s => Vector2.Distance(new Vector2(s.Lake.Centre.X, s.Lake.Centre.Z), new Vector2(centre.X, centre.Z)) < apart)) continue;
            var area = Math.Clamp(water.Gathered[point] * 0.03f * rain, smallest, terrain.Size.X * terrain.Size.Z * 0.01f);
            var depth = Math.Clamp(MathF.Sqrt(area) * 0.05f, 2, 8);
            sites.Add(new LakeSite(new RiverLake(centre, centre.Y - 0.4f, depth, area), Dug: true, water.Gathered[point]));
        }
        return sites;
    }
}
