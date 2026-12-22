using System.Numerics;

namespace Geewiz;

/// <summary>
/// How much of the sky a wood hides from what is in and under it, worked out from the painted trees' crowns: without it the floor of a forest is lit as brightly by the sky as an open
/// field. For every place on a grid it follows 32 rays up through the crowns around it, and keeps the share of the sky's light that gets through to the ground there together with
/// the heights the crowns lie between; a surface part of the way up through them has part of that in its way (see <c>CanopyOpenness</c> in the shaders). Built once, and again in
/// the background when trees are painted.
/// </summary>
public sealed class CanopySky
{
    internal const int Side = 512;

    /// <summary>How thick one crown's leaves are to light coming straight down through its middle (an optical depth: e to the minus this gets through).</summary>
    const float Crown = 2.4f;

    readonly record struct Tree(float X, float Z, float Foot, float Base, float Top, float Radius);

    readonly Texture _texture = Texture.OfFloats("Canopy sky", Side, Side, new float[Side * Side * 4]);
    int _signature;
    bool _any;
    Task<(float[] Pixels, Vector4 Bounds, bool Any)>? _building;

    /// <summary>The grid's least x and z, and one over how far it reaches in each.</summary>
    public Vector4 Bounds { get; private set; }

    /// <summary>The map as it is now: red the share of the sky level ground gets, alpha what an upright surface there gets, green and blue the heights (in the world) the crowns begin and end at. Null when there are no painted trees.</summary>
    public Texture? Update(Scene scene, bool wait = false)
    {
        if (_building is { } built && (built.IsCompleted || wait))
        {
            _building = null;
            Take(built.GetAwaiter().GetResult());
        }
        var hash = new HashCode();
        foreach (var layer in scene.Active<PaintedInstances>())
            if (Wooded(layer)) { hash.Add(layer.Items); hash.Add(layer.Items.Revision); hash.Add(layer.Palette.Count); }
        var signature = hash.ToHashCode();
        if (signature != _signature && _building is null)
        {
            var first = _signature == 0;
            _signature = signature;
            var trees = Gather(scene);
            if (first || wait) Take(Build(trees));
            else _building = Task.Run(() => Build(trees));
        }
        return _any ? _texture : null;
    }

    void Take((float[] Pixels, Vector4 Bounds, bool Any) built)
    {
        (_any, Bounds) = (built.Any, built.Bounds);
        if (!built.Any) return;
        built.Pixels.CopyTo(_texture.Floats!, 0);
        _texture.Touch();
    }

    static bool Wooded(PaintedInstances layer) => layer.Enabled && layer.Items.Count > 0 && layer.Palette.Any(b => !string.IsNullOrEmpty(b.Tree));

    static List<Tree> Gather(Scene scene)
    {
        var trees = new List<Tree>();
        foreach (var layer in scene.Active<PaintedInstances>())
        {
            if (!Wooded(layer)) continue;
            // (what is under three metres is a bush: it stands in the shade, and its own is too small for this grid)
            var kinds = layer.Palette.Select(b => string.IsNullOrEmpty(b.Tree) || Trees.Find(b.Tree) is not { Height: >= 3 } d || d.Leaves == LeafKind.None ? null : d).ToArray();
            foreach (var t in layer.Items.Items)
            {
                if ((uint)t.Brush >= kinds.Length || kinds[t.Brush] is not { } kind || t.Scale <= 0) continue;
                var (at, height) = (StandCanopy.Centre(t), kind.Height * t.Scale);
                // Its leaves begin a little above its lowest branches, which leave upwards on most trees; a palm's are all at the top.
                var from = kind.Leaves == LeafKind.Frond ? .75f : Math.Clamp(kind.BranchStart + .06f, 0, .85f);
                trees.Add(new(at.X, at.Z, t.Position.Y, t.Position.Y + height * from, t.Position.Y + height, t.CrownRadius > 0 ? t.CrownRadius : StandCanopy.Radius(kind, layer.Palette[t.Brush], t.Scale)));
            }
        }
        return trees;
    }

    static (float[], Vector4, bool) Build(List<Tree> trees)
    {
        if (trees.Count == 0) return ([], default, false);
        const float Reach = 40;                                       // (past the last tree, its shade still falls on the ground beside it)
        var (low, high) = (new Vector2(float.MaxValue), new Vector2(float.MinValue));
        foreach (var t in trees) (low, high) = (Vector2.Min(low, new(t.X, t.Z)), Vector2.Max(high, new(t.X, t.Z)));
        var middle = (low + high) / 2;
        var extent = MathF.Max(MathF.Max(high.X - low.X, high.Y - low.Y) + 2 * Reach, Side * .5f);
        low = middle - new Vector2(extent / 2);
        var cell = extent / Side;

        // The crowns laid on the grid: how thick, and (weighted by that) where they begin and end and where their trees stand.
        var thick = new float[Side * Side];
        var heights = new Vector4[Side * Side];                       // (foot, base, top, weight), the first three times the weight
        foreach (var t in trees)
        {
            float x = (t.X - low.X) / cell - .5f, z = (t.Z - low.Y) / cell - .5f, r = MathF.Max(t.Radius / cell, .75f);
            var share = MathF.Min(1, t.Radius * t.Radius / (r * r * cell * cell));
            for (var j = Math.Max(0, (int)MathF.Ceiling(z - r)); j <= Math.Min(Side - 1, z + r); j++)
                for (var i = Math.Max(0, (int)MathF.Ceiling(x - r)); i <= Math.Min(Side - 1, x + r); i++)
                {
                    var away = ((i - x) * (i - x) + (j - z) * (j - z)) / (r * r);
                    if (away >= 1) continue;
                    var tau = Crown * share * MathF.Sqrt(1 - away);     // (a ball of leaves is thickest through its middle)
                    thick[j * Side + i] += tau;
                    heights[j * Side + i] += new Vector4(t.Foot * tau, t.Base * tau, t.Top * tau, tau);
                }
        }
        var place = Spread(heights);

        // Up through them, eight ways round at four heights. A level surface takes most of its light from high up and an upright one from low down, where there are far more crowns in the
        // way: each ring counts for as much as such a surface would receive from that part of an even sky.
        ReadOnlySpan<(float Degrees, float Level, float Upright)> rings = [(8, .067f, .326f), (25, .262f, .362f), (45, .342f, .223f), (70, .329f, .089f)];
        var rays = new (float X, float Z, float Rise, float Level, float Upright)[rings.Length * 8];
        for (var i = 0; i < rays.Length; i++)
        {
            var ring = rings[i / 8];
            var (s, c) = MathF.SinCos((i % 8 + i / 8 / 4f) * MathF.Tau / 8);
            rays[i] = (c, s, MathF.Tan(ring.Degrees * MathF.PI / 180), ring.Level / 8, ring.Upright / 8);
        }
        var tallest = trees.Max(t => t.Top - t.Foot) + 6;
        var pixels = new float[Side * Side * 4];
        Parallel.For(0, Side, z =>
        {
            for (var x = 0; x < Side; x++)
            {
                var here = place[z * Side + x];
                var (level, upright) = (0f, 0f);
                foreach (var (dx, dz, rise, toLevel, toUpright) in rays)
                {
                    // A step is a cell across, or two metres up when it is steep.
                    var step = MathF.Min(cell, 2 / rise);
                    var length = step * MathF.Sqrt(1 + rise * rise);
                    var depth = 0f;
                    for (var k = 0; k * step * rise < tallest && depth < 7; k++)
                    {
                        var along = (k + .5f) * step;
                        int i = (int)(x + .5f + dx * along / cell), j = (int)(z + .5f + dz * along / cell);
                        if ((uint)i >= Side || (uint)j >= Side) break;
                        var there = j * Side + i;
                        if (thick[there] <= 0) continue;
                        var y = here.X + along * rise;
                        var (from, to) = (place[there].Y, place[there].Z);
                        if (y > from && y < to) depth += thick[there] * length / MathF.Max(to - from, 1);
                    }
                    var through = MathF.Exp(-depth);
                    level += toLevel * through;
                    upright += toUpright * through;
                }
                var at = (z * Side + x) * 4;
                (pixels[at], pixels[at + 1], pixels[at + 2], pixels[at + 3]) = (level, here.Y, MathF.Max(here.Z, here.Y + 1), upright);
            }
        });
        return (pixels, new(low.X, low.Y, 1 / extent, 1 / extent), true);
    }

    /// <summary>The weighted heights made whole: each cell's own where there are crowns, and between them what the nearest have, drawn from ever coarser grids.</summary>
    static Vector4[] Spread(Vector4[] fine)
    {
        var levels = new List<Vector4[]> { fine };
        for (var side = Side / 2; side >= 1; side /= 2)
        {
            var (from, to) = (levels[^1], new Vector4[side * side]);
            for (var z = 0; z < side; z++)
                for (var x = 0; x < side; x++)
                {
                    var i = z * 2 * side * 2 + x * 2;
                    to[z * side + x] = (from[i] + from[i + 1] + from[i + side * 2] + from[i + side * 2 + 1]) / 4;
                }
            levels.Add(to);
        }
        var coarse = new[] { levels[^1][0] / MathF.Max(levels[^1][0].W, 1e-12f) };
        for (var level = levels.Count - 2; level >= 0; level--)
        {
            var (own, side) = (levels[level], Side >> level);
            var half = side / 2;
            var next = new Vector4[side * side];
            for (var z = 0; z < side; z++)
                for (var x = 0; x < side; x++)
                {
                    float u = Math.Clamp((x + .5f) / 2 - .5f, 0, half - 1), v = Math.Clamp((z + .5f) / 2 - .5f, 0, half - 1);
                    int i = Math.Min((int)u, Math.Max(half - 2, 0)), j = Math.Min((int)v, Math.Max(half - 2, 0)), i1 = Math.Min(i + 1, half - 1), j1 = Math.Min(j + 1, half - 1);
                    var behind = Vector4.Lerp(Vector4.Lerp(coarse[j * half + i], coarse[j * half + i1], u - i), Vector4.Lerp(coarse[j1 * half + i], coarse[j1 * half + i1], u - i), v - j);
                    var mine = own[z * side + x];
                    next[z * side + x] = mine.W > 0 ? Vector4.Lerp(behind, mine / mine.W, mine.W / (mine.W + .3f)) : behind;
                }
            coarse = next;
        }
        return coarse;
    }
}
