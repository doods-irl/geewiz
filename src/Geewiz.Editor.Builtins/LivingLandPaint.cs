using System.Numerics;

namespace Geewiz.Editor.Builtins;

/// <summary>
/// The second coat of paint on a Living Land. The simulation paints what the ground is made of; this paints what then happens to it: leaves and needles under the crowns that drop them, where
/// grass gives up for want of light; mud and shingle by the water; stones at the foot of cliffs; moss where it is damp and turned from the sun; lichen on old rock; earth trodden bare on trails.
/// </summary>
public static class LivingLandPaint
{
    /// <summary>The kinds of ground this adds after the simulation's seven, in order.</summary>
    public static IReadOnlyList<string> Added(bool dry) => dry
        ? ["Leaf Litter", "Cracked Earth", "Mud", "Dry Scrub", "River Pebbles", "Scree", "Trail", "Dark Rock", "Varnished Rock"]
        : ["Leaf Litter", "Needles", "Marsh", "Moss", "River Pebbles", "Scree", "Trail", "Lichen Rock", "Mossy Rock"];

    const int First = 7;

    /// <summary>Paints a terrain that has the simulation's paint on it. Changes its paint and layers only.</summary>
    public static void Apply(Terrain terrain, LivingLandResult land, LivingLandSite site, IReadOnlyList<LivingLandFlora.Plant> plants, IReadOnlyList<LivingLandStones.Stone> stones, bool dry, int seed)
    {
        if (terrain.Layers.Count != First) return;
        var added = Added(dry);
        terrain.SetLayerCount(First + added.Count);
        for (var i = 0; i < added.Count; i++) terrain.Layers[First + i].Name = added[i];
        var data = terrain.Data;
        var n = data.PaintResolution;
        float width = terrain.Size.X, half = width / 2, cell = width / n;

        // How much of the sky the crowns over each place take, broad leaves and needles apart.
        const int fine = LivingLandSite.Fine;
        var (broad, needle, trodden) = (new float[fine * fine], new float[fine * fine], new float[fine * fine]);
        var size = width / fine;
        void Disc(float[] on, float x, float z, float radius, float much)
        {
            float gx = (x + half) / size, gz = (z + half) / size, r = radius / size;
            for (var j = Math.Max(0, (int)(gz - r - 1)); j <= Math.Min(fine - 1, (int)(gz + r + 1)); j++)
                for (var i = Math.Max(0, (int)(gx - r - 1)); i <= Math.Min(fine - 1, (int)(gx + r + 1)); i++)
                {
                    var d = MathF.Sqrt((i + .5f - gx) * (i + .5f - gx) + (j + .5f - gz) * (j + .5f - gz)) / MathF.Max(r, .6f);
                    if (d < 1) on[j * fine + i] += much * (1 - d * d);
                }
        }
        foreach (var plant in plants)
        {
            var (crown, conifer, tall) = LivingLandFlora.About(plant.Kind);
            // Leaves blow a little further than the branch they fell from.
            Disc(conifer ? needle : broad, plant.X, plant.Z, crown * plant.Grown * 1.35f + .4f, tall ? 1 : .35f);
        }
        // Bare, sheltered soil against the foot of a big stone.
        foreach (var stone in stones) if (stone.Size > 1) Disc(trodden, stone.X, stone.Z, stone.Size * 1.5f, .7f);

        var groups = Enumerable.Range(0, data.PaintGroups).Select(data.AllPaint).ToArray();
        var drift = seed * 57.1f + 13;
        Jobs.ParallelFor(0, n, j =>
        {
            Span<float> w = stackalloc float[16];
            for (var i = 0; i < n; i++)
            {
                var o = (j * n + i) * 4;
                for (var k = 0; k < 16; k++) w[k] = k < First ? groups[k / 4][o + k % 4] / 255f : 0;
                float x = (i + .5f) * cell - half, z = (j + .5f) * cell - half;
                float slope = site.Slope(x, z), wet = site.Wet(x, z), water = site.Smoothly(site.Water, LivingLandSite.Grid, x, z), scree = site.Smoothly(site.Scree, LivingLandSite.Grid, x, z);
                float leaves = site.Smoothly(broad, fine, x, z), needles = site.Smoothly(needle, fine, x, z), trail = site.Smoothly(site.Trail, fine, x, z), foot = site.Smoothly(trodden, fine, x, z);
                float Wander(float over, float shift) => .5f + .8f * Noise.Perlin(x / over + drift + shift, z / over - drift);
                var (small, broadly) = (Wander(5.5f, 0), Wander(31, 40));
                var shaded = site.Shaded(x, z);
                var sea = land.SeaLevel > 0 && site.Height(x, z) < land.SeaLevel + 1.5f;

                // Moves a share of some kinds of ground into another.
                void Turn(Span<float> from, int to, float share, params ReadOnlySpan<int> kinds)
                {
                    share = Math.Clamp(share, 0, 1);
                    if (share <= 0) return;
                    var moved = 0f;
                    foreach (var k in kinds) { moved += from[k] * share; from[k] *= 1 - share; }
                    from[to] += moved;
                }

                // Under crowns: litter for grass. The deeper the shade the less is left, in tongues and gaps rather than a ring round each trunk.
                var crowns = leaves + needles;
                if (crowns > .02f && !sea)
                {
                    var shade = Maths.SmoothStep(.18f, .85f, crowns + (small - .5f) * .55f);
                    var needly = needles / crowns;
                    Turn(w, First + 1, shade * needly * .92f, 0, 3, 5);
                    Turn(w, First, shade * (1 - needly) * (.5f + .4f * small), 0, 3);
                    Turn(w, First, shade * .4f * broadly, 5);
                    Turn(w, 5, shade * .55f, 0);
                    if (!dry) Turn(w, First + 3, shade * Maths.SmoothStep(.5f, .72f, broadly * .6f + small * .2f + wet * .35f) * .75f, 0, 5, First, First + 1);
                }
                // Damp ground turned from the sun, wood or none.
                if (!dry && !sea) Turn(w, First + 3, Maths.SmoothStep(.62f, .95f, shaded * .55f + wet * .5f + (small - .5f) * .5f) * .55f, 0, 4, 5);
                if (dry) Turn(w, First + 1, Maths.SmoothStep(.55f, .8f, broadly) * (1 - Maths.SmoothStep(.3f, .5f, wet)) * .7f, 0, 3);

                // Stones that fell.
                Turn(w, First + 5, scree * (.55f + .7f * small), 0, 3, 4, 5, First, First + 1, First + 3);
                Turn(w, First + 5, scree * .5f * (1 - Maths.SmoothStep(34, 44, slope)), 1);

                // By water: shingle at the edge and under it, then mud where it is flat, all of it broken up.
                if (water > .05f && !sea)
                {
                    // What lies there goes by how high the water reaches it, not by how far off it is: a steep bank is green to within a stride of the river, a flat one is bare for metres.
                    var shore = site.Smoothly(site.Shore, fine, x, z);
                    if (shore > 0)
                    {
                        var above = terrain.HeightAtLocal(x, z) - site.Smoothly(site.Level, fine, x, z) + (small - .5f) * .5f + (broadly - .5f) * .3f;
                        var bar = site.Smoothly(site.Bar, fine, x, z);
                        // Damp earth where floods reach, on any bank; then sand with silt in its hollows on the bars, and shingle at and under the water and in tongues over the sand.
                        Turn(w, First + 2, shore * (1 - Maths.SmoothStep(.35f, 1.1f, above)) * .9f, 0, 1, 3, 4, 5, First, First + 1, First + 3);
                        Turn(w, 3, bar * shore * (1 - Maths.SmoothStep(.55f, 1.15f, above)) * Maths.SmoothStep(-1.1f, -.3f, above), 0, 1, 4, 5, First, First + 1, First + 2, First + 3, First + 5);
                        Turn(w, 2, .45f + .55f * Maths.SmoothStep(.3f, .5f, broadly * .5f + small * .5f), 3);
                        Turn(w, First + 4, bar * shore * Maths.SmoothStep(.44f, .66f, small * .7f + broadly * .3f) * (1 - Maths.SmoothStep(.6f, .9f, above)) * .8f, 2, 3);
                        Turn(w, First + 4, MathF.Min(1, shore * 1.4f) * (1 - Maths.SmoothStep(-.1f, .28f, above + (small - .5f) * .5f + bar * .12f)) * .95f, 0, 1, 2, 3, 4, 5, First, First + 1, First + 2, First + 3, First + 5);
                    }
                    Turn(w, First + 2, Maths.SmoothStep(.35f, .7f, water + (broadly - .5f) * .6f) * (1 - Maths.SmoothStep(6, 16, slope)) * Maths.SmoothStep(.5f, .8f, wet) * .5f, 0, 3, 5, First);
                }
                else if (!sea) Turn(w, First + 2, Maths.SmoothStep(.78f, .95f, wet + (small - .5f) * .3f) * (1 - Maths.SmoothStep(5, 14, slope)) * .6f, 0, 3);

                // A river's level ground is what it laid down: no rock shows there, however rocky the hill it was cut from.
                var beside = site.Smoothly(site.Edge, fine, x, z);
                if (!dry && beside is > 0 and < 60)
                    Turn(w, 0, (1 - Maths.SmoothStep(1.4f, 3.2f, terrain.HeightAtLocal(x, z) - site.Smoothly(site.Level, fine, x, z) + (small - .5f))) * (1 - Maths.SmoothStep(11, 20, slope)) * .95f, 1);
                // Marsh: black wet earth, over whatever else lay there.
                Turn(w, First + 2, site.Smoothly(site.Marsh, fine, x, z) * 1.15f, dry ? [] : [0, 1, 2, 3, 4, 5, First, First + 1, First + 3, First + 4]);

                // Rock ages in patches.
                Turn(w, First + 7, Maths.SmoothStep(.5f, .74f, Wander(44, 90) + (small - .5f) * .3f) * .85f, 1);
                Turn(w, First + 8, dry ? Maths.SmoothStep(.62f, .8f, Wander(27, 140)) * .7f : Maths.SmoothStep(.52f, .8f, shaded * .45f + wet * .35f + MathF.Min(crowns, 1) * .25f + (small - .5f) * .4f) * .85f, 1, First + 7);

                Turn(w, 5, foot * .6f, 0, First + 3);
                Turn(w, First + 6, MathF.Min(1, trail * 1.25f) * (.6f + .5f * small) * (water > 1 ? 0 : 1), 0, 3, 4, 5, First, First + 1, First + 2, First + 3);

                var sum = 0f;
                foreach (var v in w) sum += v;
                if (sum < 1e-4f) { w[0] = 1; sum = 1; }
                for (var k = 0; k < First + added.Count; k++) groups[k / 4][o + k % 4] = (byte)Math.Clamp(MathF.Round(w[k] / sum * 255), 0, 255);
            }
        });
        for (var g = 0; g < groups.Length; g++) data.SetAllPaint(g, n, groups[g]);
    }
}
