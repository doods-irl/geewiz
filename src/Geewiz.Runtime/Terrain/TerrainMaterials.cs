using System.Numerics;

namespace Geewiz;

/// <summary>
/// One condition on a mask: full strength between <see cref="Min"/> and <see cref="Max"/>, fading to nothing over <see cref="Soft"/> beyond either end
/// (in the mask's own units: degrees for slope, metres for water, 0..1 for most).
/// </summary>
public readonly record struct MaskRange(TerrainMask Mask, float Min, float Max, float Soft = 0)
{
    public float Weight(float value)
    {
        if (Soft <= 1e-6f) return value >= Min && value <= Max ? 1 : 0;
        return Maths.SmoothStep(Min - Soft, Min, value) * (1 - Maths.SmoothStep(Max, Max + Soft, value));
    }
}

/// <summary>
/// "Put this layer where…": a layer and the conditions that call for it. A cell's strength for the rule is its weight times every condition's fuzzy match
/// (so "rock where it's steep and high" needs both); rules for the same layer add up, and the layers' strengths at a cell become its paint.
/// </summary>
public sealed class TerrainMaterialRule
{
    public string Name { get; set; } = "Rule";

    /// <summary>The layer to paint (an index into the terrain's layers).</summary>
    public int Layer { get; set; }

    public float Weight { get; set; } = 1;
    public List<MaskRange> Conditions { get; set; } = [];

    public TerrainMaterialRule() { }
    public TerrainMaterialRule(string name, int layer, float weight, params MaskRange[] conditions) =>
        (Name, Layer, Weight, Conditions) = (name, layer, weight, [.. conditions]);
}

/// <summary>The layers a map uses and the rules that decide where each goes.</summary>
public sealed class TerrainMaterialSet
{
    public List<TerrainLayer> Layers { get; set; } = [];
    public List<TerrainMaterialRule> Rules { get; set; } = [];

    // ---------------------------------------------------------------- editing (plain data, so an editor and scripts share it)

    /// <summary>A copy that shares nothing with this one.</summary>
    public TerrainMaterialSet Clone() => new()
    {
        Layers = Layers.Select(l => new TerrainLayer { Name = l.Name, Color = l.Color, Texture = l.Texture, NormalMap = l.NormalMap, SurfaceMap = l.SurfaceMap, HeightMap = l.HeightMap, Tiling = l.Tiling }).ToList(),
        Rules = Rules.Select(r => new TerrainMaterialRule { Name = r.Name, Layer = r.Layer, Weight = r.Weight, Conditions = [.. r.Conditions] }).ToList(),
    };

    /// <summary>Adds a layer (grey, up to 16) and returns its index, or -1 when there is no room.</summary>
    public int AddLayer(string? name = null)
    {
        if (Layers.Count >= Terrain.MaxLayers) return -1;
        Layers.Add(new TerrainLayer { Name = name ?? $"Layer {Layers.Count + 1}", Color = new Vector4(.55f, .55f, .55f, 1) });
        return Layers.Count - 1;
    }

    /// <summary>Removes a layer and the rules that paint it; rules for later layers move down one.</summary>
    public void RemoveLayer(int index)
    {
        if (index < 0 || index >= Layers.Count || Layers.Count <= 1) return;
        Layers.RemoveAt(index);
        Rules.RemoveAll(r => r.Layer == index);
        foreach (var rule in Rules.Where(r => r.Layer > index)) rule.Layer--;
    }

    /// <summary>Adds a rule for a layer (one condition on slope, to start from) and returns its index.</summary>
    public int AddRule(int layer = 0)
    {
        Rules.Add(new TerrainMaterialRule($"Rule {Rules.Count + 1}", Math.Clamp(layer, 0, Math.Max(0, Layers.Count - 1)), 1, new MaskRange(TerrainMask.Slope, 0, 30, 8)));
        return Rules.Count - 1;
    }

    /// <summary>Moves a rule to a new place in the list (rules add up, so the order is only for reading).</summary>
    public void MoveRule(int from, int to)
    {
        if (from < 0 || from >= Rules.Count) return;
        to = Math.Clamp(to, 0, Rules.Count - 1);
        var rule = Rules[from];
        Rules.RemoveAt(from);
        Rules.Insert(to, rule);
    }

    /// <summary>Copies a rule right after itself and returns the copy's index.</summary>
    public int DuplicateRule(int index)
    {
        if (index < 0 || index >= Rules.Count) return -1;
        var r = Rules[index];
        Rules.Insert(index + 1, new TerrainMaterialRule { Name = r.Name + " copy", Layer = r.Layer, Weight = r.Weight, Conditions = [.. r.Conditions] });
        return index + 1;
    }

    /// <summary>
    /// Works out every layer's share at every point of a width × width paint map (0..1, summing to 1). Rules cover the map; where none applies,
    /// layer 0 does. Returns one array per layer, row by row.
    /// </summary>
    public float[][] Evaluate(TerrainSimulationResult map, int width, int layerCount)
    {
        var fields = Enum.GetValues<TerrainMask>().ToDictionary(m => m, map.Mask);
        var n = map.Resolution;
        // The paint map's texel centres, in the mask's grid points.
        return EvaluateTile(width, width, layerCount, (mask, x, z) => fields[mask].Sample((x + .5f) / width * (n - 1), (z + .5f) / width * (n - 1)));
    }

    /// <summary>
    /// The same, for a rectangle of texels (so a huge map is evaluated a tile at a time): <paramref name="mask"/> gives a mask's value at texel (x, z) of the
    /// rectangle, and may be called from several threads. One array per layer, row by row, <paramref name="width"/> × <paramref name="height"/>.
    /// </summary>
    public float[][] EvaluateTile(int width, int height, int layerCount, Func<TerrainMask, int, int, float> mask)
    {
        layerCount = Math.Max(1, layerCount);
        var weights = new float[layerCount][];
        for (var l = 0; l < layerCount; l++) weights[l] = new float[width * height];
        var rules = Rules.Where(r => r.Layer >= 0 && r.Layer < layerCount && r.Weight > 0).ToArray();

        Jobs.ParallelFor(0, height, z =>
        {
            Span<float> sums = stackalloc float[Math.Min(layerCount, 64)];
            for (var x = 0; x < width; x++)
            {
                sums.Clear();
                foreach (var rule in rules)
                {
                    var strength = rule.Weight;
                    foreach (var condition in rule.Conditions)
                    {
                        strength *= condition.Weight(mask(condition.Mask, x, z));
                        if (strength <= 0) break;
                    }
                    if (strength > 0 && rule.Layer < sums.Length) sums[rule.Layer] += strength;
                }
                var total = 0f;
                foreach (var v in sums) total += v;
                var i = z * width + x;
                if (total < 1e-5f) { weights[0][i] = 1; continue; }
                for (var l = 0; l < Math.Min(layerCount, sums.Length); l++) weights[l][i] = sums[l] / total;
            }
        });
        return weights;
    }

    /// <summary>
    /// Every layer's share as the paint maps a <see cref="Terrain"/> keeps for a rectangle of texels (see <see cref="EvaluateTile"/>), one RGBA array per four layers.
    /// </summary>
    public byte[][] ToPaintTile(int width, int height, int layerCount, Func<TerrainMask, int, int, float> mask)
    {
        layerCount = Math.Clamp(layerCount, 1, TerrainData.MaxLayers);
        var weights = EvaluateTile(width, height, layerCount, mask);
        var groups = new byte[(layerCount + 3) / 4][];
        for (var g = 0; g < groups.Length; g++) groups[g] = new byte[width * height * 4];
        for (var l = 0; l < layerCount; l++)
        {
            var group = groups[l / 4];
            var channel = l % 4;
            var w = weights[l];
            for (var i = 0; i < w.Length; i++) group[i * 4 + channel] = (byte)Math.Clamp(MathF.Round(w[i] * 255), 0, 255);
        }
        return groups;
    }

    /// <summary>
    /// Every layer's share as the paint maps a <see cref="Terrain"/> keeps: one RGBA map per four layers (rules for layers past
    /// <paramref name="layerCount"/> are left out), each texel's bytes summing to about 255.
    /// </summary>
    public byte[][] ToPaint(TerrainSimulationResult map, int width, int layerCount)
    {
        layerCount = Math.Clamp(layerCount, 1, TerrainData.MaxLayers);
        var weights = Evaluate(map, width, layerCount);
        var groups = new byte[(layerCount + 3) / 4][];
        for (var g = 0; g < groups.Length; g++) groups[g] = new byte[width * width * 4];
        for (var l = 0; l < layerCount; l++)
        {
            var group = groups[l / 4];
            var channel = l % 4;
            var w = weights[l];
            for (var i = 0; i < w.Length; i++) group[i * 4 + channel] = (byte)Math.Clamp(MathF.Round(w[i] * 255), 0, 255);
        }
        return groups;
    }

    /// <summary>The first four layers' shares as the 4-channel paint a <see cref="Terrain"/> keeps (the rest are folded into layer 1).</summary>
    public byte[] ToSplat(TerrainSimulationResult map, int width)
    {
        var count = Math.Max(4, Math.Min(Layers.Count, 16));
        var weights = Evaluate(map, width, count);
        var splat = new byte[width * width * 4];
        Span<float> channel = stackalloc float[4];
        for (var i = 0; i < width * width; i++)
        {
            var extra = 0f;
            for (var l = 4; l < weights.Length; l++) extra += weights[l][i];
            var total = 0f;
            for (var c = 0; c < 4; c++) { channel[c] = weights[c][i] + (c == 1 ? extra : 0); total += channel[c]; }
            for (var c = 0; c < 4; c++) splat[i * 4 + c] = (byte)Math.Clamp(MathF.Round(total > 0 ? channel[c] / total * 255 : c == 0 ? 255 : 0), 0, 255);
        }
        return splat;
    }
}

/// <summary>The rules and layers that suit each style: a starting point to edit, not a fixed look.</summary>
public static class TerrainPresets
{
    static TerrainLayer Layer(string name, float r, float g, float b, float tiling = 4) => new() { Name = name, Color = new Vector4(r, g, b, 1), Tiling = tiling };
    static MaskRange R(TerrainMask mask, float min, float max, float soft = 0) => new(mask, min, max, soft);

    public static TerrainMaterialSet Materials(TerrainStyle style) => style switch
    {
        TerrainStyle.Mountains => new()
        {
            Layers = [Layer("Alpine Grass", .32f, .46f, .2f), Layer("Rock", .42f, .4f, .38f, 6), Layer("Gravel", .55f, .5f, .43f), Layer("Snow", .93f, .95f, .98f)],
            Rules =
            [
                new("Meadow", 0, 1.2f, R(TerrainMask.Slope, 0, 28, 10), R(TerrainMask.SoilDepth, .25f, 1, .15f), R(TerrainMask.Temperature, 2, 40, 4)),
                new("Cliffs", 1, 1.5f, R(TerrainMask.Slope, 34, 90, 8)),
                new("High rock", 1, .8f, R(TerrainMask.Height, .75f, 1, .1f), R(TerrainMask.Slope, 20, 90, 8)),
                new("Scree", 2, 1, R(TerrainMask.Slope, 22, 38, 6), R(TerrainMask.Height, 0, .85f, .1f)),
                new("River gravel", 2, 1.4f, R(TerrainMask.River, .25f, 1, .2f)),
                new("Snow", 3, 1.5f, R(TerrainMask.Temperature, -60, -.4f, 1.2f), R(TerrainMask.Slope, 0, 34, 8)),
                new("Plain", 0, .2f, R(TerrainMask.Slope, 0, 90)),
            ],
        },
        TerrainStyle.CanyonDesert => new()
        {
            Layers = [Layer("Dry Earth", .66f, .5f, .36f), Layer("Red Rock", .62f, .3f, .2f, 6), Layer("Sand", .84f, .72f, .5f), Layer("Pale Rock", .82f, .7f, .56f, 6)],
            Rules =
            [
                new("Dry earth", 0, 1, R(TerrainMask.Slope, 0, 22, 8), R(TerrainMask.Sediment, 0, .45f, .25f)),
                new("Red cliffs", 1, 1.5f, R(TerrainMask.Slope, 30, 90, 8), R(TerrainMask.Strata, 0, .45f, .1f)),
                new("Pale cliffs", 3, 1.5f, R(TerrainMask.Slope, 30, 90, 8), R(TerrainMask.Strata, .45f, 1, .1f)),
                new("Sandy plain", 2, 1.2f, R(TerrainMask.Sediment, .35f, 1, .3f), R(TerrainMask.Slope, 0, 15, 8)),
                new("Dry river bed", 2, 1.5f, R(TerrainMask.River, .2f, 1, .2f)),
                new("Rim rock", 3, .7f, R(TerrainMask.Curvature, .25f, 1, .2f), R(TerrainMask.Slope, 12, 40, 8)),
                new("Plain", 0, .15f, R(TerrainMask.Slope, 0, 90)),
            ],
        },
        TerrainStyle.Islands => new()
        {
            Layers = [Layer("Jungle Floor", .24f, .42f, .18f), Layer("Rock", .4f, .38f, .34f, 6), Layer("Sand", .88f, .8f, .6f), Layer("Mud", .3f, .24f, .17f)],
            Rules =
            [
                new("Jungle", 0, 1.2f, R(TerrainMask.Slope, 0, 32, 8), R(TerrainMask.Height, .22f, 1, .05f)),
                new("Cliffs", 1, 1.5f, R(TerrainMask.Slope, 38, 90, 8)),
                new("Beach", 2, 1.8f, R(TerrainMask.Height, 0, .23f, .04f), R(TerrainMask.Slope, 0, 20, 8)),
                new("Sandbank", 2, 1.2f, R(TerrainMask.Water, .3f, 4, .25f)),
                new("Wet mud", 3, 1.2f, R(TerrainMask.Wetness, .75f, 1, .15f), R(TerrainMask.Height, .18f, 1, .05f), R(TerrainMask.Slope, 0, 14, 6)),
                new("River mud", 3, 1.2f, R(TerrainMask.River, .3f, 1, .2f), R(TerrainMask.Height, .2f, 1, .05f)),
                new("Plain", 0, .15f, R(TerrainMask.Slope, 0, 90)),
            ],
        },
        _ => new()
        {
            Layers = [Layer("Grass", .36f, .55f, .22f), Layer("Rock", .45f, .43f, .4f, 6), Layer("Sand", .78f, .7f, .48f), Layer("Mud", .34f, .26f, .18f)],
            Rules =
            [
                new("Grass", 0, 1.2f, R(TerrainMask.Slope, 0, 26, 9), R(TerrainMask.Wetness, 0, .85f, .15f)),
                new("Rock", 1, 1.5f, R(TerrainMask.Slope, 32, 90, 8)),
                new("Ridge rock", 1, .6f, R(TerrainMask.Curvature, .4f, 1, .2f), R(TerrainMask.SoilDepth, 0, .35f, .15f)),
                new("Banks", 2, 1.5f, R(TerrainMask.River, .25f, 1, .2f), R(TerrainMask.Slope, 0, 20, 8)),
                new("Shore", 2, 1.2f, R(TerrainMask.Water, .3f, 3, .25f)),
                new("Floodplain", 3, 1, R(TerrainMask.Wetness, .8f, 1, .1f), R(TerrainMask.Sediment, .3f, 1, .25f), R(TerrainMask.Slope, 0, 10, 5)),
                new("Plain", 0, .15f, R(TerrainMask.Slope, 0, 90)),
            ],
        },
    };
}
