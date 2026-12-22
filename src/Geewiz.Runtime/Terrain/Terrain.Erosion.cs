using System.Numerics;

namespace Geewiz;

public sealed partial class Terrain
{
    /// <summary>The ground now, in metres above the base, row by row: what <see cref="LandscapeEvolution"/> starts from.</summary>
    public float[] HeightsInMetres()
    {
        var raw = Data.AllHeights();
        var heights = new float[raw.Length];
        for (var i = 0; i < raw.Length; i++) heights[i] = raw[i] / 65535f * Size.Y;
        return heights;
    }

    /// <summary>
    /// Puts eroded land on this terrain (see <see cref="LandscapeEvolution"/>). With <paramref name="materials"/> the ground is painted again from the new land
    /// (rock on the cliffs, sand and soil where the rivers dropped them), using <paramref name="climate"/> for rain and temperature. Undo with <see cref="Capture"/>
    /// and <see cref="Restore"/>.
    /// </summary>
    public void ApplyErosion(ErosionResult land, TerrainMaterialSet? materials = null, TerrainSimulationSettings? climate = null)
    {
        var n = land.Resolution;
        // Uplift or deposits can reach above the terrain's range; it grows to fit.
        var top = Math.Max(Size.Y, MathF.Ceiling(land.Heights.Max()));
        var heights = new ushort[n * n];
        for (var i = 0; i < heights.Length; i++) heights[i] = (ushort)Math.Clamp(MathF.Round(land.Heights[i] / top * 65535f), 0, 65535);
        Size = new Vector3(Size.X, top, Size.Z);
        if (n != Resolution) throw new ArgumentException("The land was eroded from a terrain of another resolution.", nameof(land));
        Data.SetAllHeights(n, heights);
        Banks = land.Banks ?? LandscapeEvolution.Banks(land);

        if (Landscape != null || materials is { Layers.Count: > 0 })
        {
            var m = Math.Min(n, 1025);
            var shares = LandscapeEvolution.Resample(land.Heights, n, m);
            for (var i = 0; i < shares.Length; i++) shares[i] = Math.Clamp(shares[i] / top, 0, 1);
            var loose = LandscapeEvolution.Resample(land.Deposit, n, m);
            var recipe = (climate ?? Landscape?.Recipe ?? TerrainSimulationSettings.For(TerrainStyle.Hills)).Clone();
            recipe.Province = Landscape?.Province;
            recipe.Size = Size;
            if (land.SeaLevel >= 0) recipe.SeaLevel = land.SeaLevel / top;
            var map = TerrainSimulator.Describe(shares, m, Size, recipe, loose, Banks);
            if (map.Landscape != null) Landscape = map.Landscape;
            if (materials is not { Layers.Count: > 0 } set) { Touch(heights: true); return; }
            for (var i = 0; i < loose.Length; i++) map.Sediment.Data[i] = Math.Clamp(loose[i] / 2, 0, 1);
            var splat = Math.Clamp(Math.Max(16, n - 1), 1, TerrainData.MaxPaintResolution);
            var count = Math.Clamp(set.Layers.Count, Layer, MaxLayers);
            Data.SetLayerCount(count);
            Data.ClearPaint(splat);
            // The usual shore rule only sees submerged texels. Paint exposed,
            // gently sloping deposits too, without editing the artist's recipe.
            int sand = set.Layers.FindIndex(l => string.Equals(l.Name, "Sand", StringComparison.OrdinalIgnoreCase));
            if (land.CoastalDeposit > 0 && sand >= 0 && sand < count && top > 0)
            {
                set = set.Clone();
                set.Rules.Add(new TerrainMaterialRule("Coastal sand", sand, 4,
                    new MaskRange(TerrainMask.Height, (land.SeaLevel - 1) / top, (land.SeaLevel + .7f) / top, .5f / top),
                    new MaskRange(TerrainMask.Sediment, .12f, 1, .1f),
                    new MaskRange(TerrainMask.Slope, 0, 16, 8)));
            }
            if (Banks.Soil.Length == 4 * m * m)
            {
                map.Subsoil = [new(m,m), new(m,m), new(m,m), new(m,m), new(m,m)];
                for (int k = 0; k < 4; k++)
                    for (int i = 0; i < m*m; i++) map.Subsoil[k].Data[i] = Banks.Soil[4*i+k] / 255f;
                if (Banks.Seep.Length == m*m)
                    for (int i = 0; i < m*m; i++) map.Subsoil[4].Data[i] = Banks.Seep[i] / 255f;
                set = set.Clone();
                // Match by name only. An explicit mask rule takes precedence over the default.
                void Paint(TerrainMask mask, float weight, string[] names, float from = .85f, float slope = 26)
                {
                    if (set.Rules.Any(r => r.Conditions.Any(c => c.Mask == mask))) return;
                    foreach (string name in names)
                    {
                        int layer = set.Layers.FindIndex(l => string.Equals(l.Name, name, StringComparison.OrdinalIgnoreCase));
                        if (layer < 0 || layer >= count) continue;
                        set.Rules.Add(new TerrainMaterialRule(mask.ToString(), layer, weight,
                            new MaskRange(mask, from, 1, from), new MaskRange(TerrainMask.Slope, 0, slope, 10)));
                        break;
                    }
                }
                Paint(TerrainMask.Gravel, 3, ["Gravel", "Rock", "Pale Rock"]);
                Paint(TerrainMask.Sand, 3, ["Sand", "Gravel"]);
                Paint(TerrainMask.Silt, 2, ["Silt", "Mud", "Dry Earth", "Alpine Grass"]);
                Paint(TerrainMask.Groundwater, 1.4f, ["Mud", "Silt", "Dry Earth", "Alpine Grass"]);
                // Seeps darken even a sloping spring line, so they paint on steeper ground than wet flats.
                Paint(TerrainMask.Seepage, 1.8f, ["Mud", "Wetland", "Silt"], .5f, 30);
            }
            var groups = set.ToPaint(map, splat, count);
            for (var g = 0; g < groups.Length; g++) Data.SetAllPaint(g, splat, groups[g]);
            var old = Layers;
            Layers = set.Layers.Take(MaxLayers).Select((l, i) => new TerrainLayer { Name = l.Name, Color = l.Color, Tiling = l.Tiling, NormalMap = i < old.Count ? old[i].NormalMap : l.NormalMap, SurfaceMap = i < old.Count ? old[i].SurfaceMap : l.SurfaceMap, HeightMap = i < old.Count ? old[i].HeightMap : l.HeightMap, Texture = i < old.Count ? old[i].Texture : l.Texture }).ToList();
        }
        Touch(heights: true);
    }
}
