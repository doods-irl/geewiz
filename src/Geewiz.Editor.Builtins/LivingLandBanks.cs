using System.Numerics;

namespace Geewiz.Editor.Builtins;

/// <summary>
/// The ground beside the rivers of a Living Land. The simulation cuts a river as wide and as deep as its water needs, which on its own leaves a trench with the same slope on both sides all the
/// way down. This lays a low bar where <see cref="LivingLandSite.Bar"/> says the river drops its load, running out under the water, and breaks up the rest so that the waterline wanders.
/// The middle of the bed is left alone, so the river still runs through.
/// </summary>
public static class LivingLandBanks
{
    /// <summary>The ground's height beside a river, given what it was. Everything in metres: <paramref name="edge"/> from the water's edge (below 0 on the river), the rest above the terrain's base.</summary>
    public static float Shape(float was, float level, float edge, float shore, float bar, float x, float z)
    {
        if (shore <= 0) return was;
        // From a little under the water, up about one in eleven, uneven, with a lip where the last flood stopped.
        float wide = 3.5f + 3 * bar, swell = Noise.Perlin(x / 9.5f + 7, z / 9.5f) * .22f;
        var beach = level + (edge + wide * .45f) * .09f + swell + .16f * Maths.SmoothStep(wide * .45f, wide * .7f, edge);
        var share = bar * shore * Maths.SmoothStep(-wide * 1.5f, -wide * .3f, edge) * (1 - Maths.SmoothStep(wide * .5f, wide * 1.9f, edge));
        var now = was + Math.Clamp(beach - was, -2.4f, 1.1f) * share;
        // Lumps and hollows of a stride and of a boat's length, only about the height of the water: they move its edge far on a flat bank and little on a steep one.
        var about = 1 - Maths.SmoothStep(.35f, 1.7f, MathF.Abs(now - level));
        var lumps = Noise.Perlin(x / 6.3f, z / 6.3f + 40) * .34f + Noise.Perlin(x / 2.4f + 90, z / 2.4f) * .13f;
        return now + lumps * about * shore * Maths.SmoothStep(-3.5f, -.5f, edge);
    }

    /// <summary>Shapes a terrain's ground that has a Living Land laid on it. Changes its heights only.</summary>
    public static void Apply(Terrain terrain, LivingLandSite site)
    {
        var data = terrain.Data;
        var n = data.Resolution;
        var heights = data.AllHeights();
        float width = terrain.Size.X, half = width / 2, top = terrain.Size.Y, step = width / (n - 1);
        const int fine = LivingLandSite.Fine;
        Jobs.ParallelFor(0, n, j =>
        {
            for (var i = 0; i < n; i++)
            {
                float x = i * step - half, z = j * step - half;
                var shore = site.Smoothly(site.Shore, fine, x, z);
                if (shore <= 0) continue;
                var was = heights[j * n + i] / 65535f * top;
                var now = Shape(was, site.Smoothly(site.Level, fine, x, z), site.Smoothly(site.Edge, fine, x, z), shore, site.Smoothly(site.Bar, fine, x, z), x, z);
                heights[j * n + i] = (ushort)Math.Clamp(MathF.Round(now / top * 65535f), 0, 65535);
            }
        });
        data.SetAllHeights(n, heights);
        terrain.Data = data;                    // tells it the ground changed
    }
}
