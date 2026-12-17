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

        if (Landscape != null || materials is { Layers.Count: > 0 })
        {
            var m = Math.Min(n, 1025);
            var shares = LandscapeEvolution.Resample(land.Heights, n, m);
            for (var i = 0; i < shares.Length; i++) shares[i] = Math.Clamp(shares[i] / top, 0, 1);
            var loose = LandscapeEvolution.Resample(land.Deposit, n, m);
            var recipe = (climate ?? Landscape?.Recipe ?? TerrainSimulationSettings.For(TerrainStyle.Hills)).Clone();
            recipe.Province = Landscape?.Province;
            recipe.Size = Size;
            var map = TerrainSimulator.Describe(shares, m, Size, recipe, loose);
            if (map.Landscape != null) Landscape = map.Landscape;
            if (materials is not { Layers.Count: > 0 } set) { Touch(heights: true); return; }
            for (var i = 0; i < loose.Length; i++) map.Sediment.Data[i] = Math.Clamp(loose[i] / 2, 0, 1);
            var splat = Math.Clamp(Math.Max(16, n - 1), 1, TerrainData.MaxPaintResolution);
            var count = Math.Clamp(set.Layers.Count, Layer, MaxLayers);
            Data.SetLayerCount(count);
            Data.ClearPaint(splat);
            var groups = set.ToPaint(map, splat, count);
            for (var g = 0; g < groups.Length; g++) Data.SetAllPaint(g, splat, groups[g]);
            var old = Layers;
            Layers = set.Layers.Take(MaxLayers).Select((l, i) => new TerrainLayer { Name = l.Name, Color = l.Color, Tiling = l.Tiling, NormalMap = i < old.Count ? old[i].NormalMap : l.NormalMap, Texture = i < old.Count ? old[i].Texture : l.Texture }).ToList();
        }
        Touch(heights: true);
    }
}
