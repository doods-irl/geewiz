using System.Numerics;
using System.Runtime.CompilerServices;

namespace Geewiz;

/// <summary>
/// Packs a terrain's layers (up to 16) into one picture, so the terrain shader reads any of them through one texture instead of
/// one texture unit each. A 4 × 4 grid of cells; each cell holds the layer's image, shrunk, times the layer's colour, with a border copied
/// from the opposite edge so the repeat seams filter correctly.
/// </summary>
public static class TerrainLayerAtlas
{
    /// <summary>Pixels a cell is wide, including its border.</summary>
    public const int Cell = 256;

    /// <summary>Pixels of border on each side of a cell's picture.</summary>
    public const int Gutter = 16;

    /// <summary>Pixels of a cell's picture (what one repeat of the layer shows).</summary>
    public const int Content = Cell - 2 * Gutter;

    /// <summary>Cells a side.</summary>
    public const int Columns = 4;

    /// <summary>Pixels a side of the whole picture.</summary>
    public const int Size = Cell * Columns;

    /// <summary>Changes when what the atlas shows would change (a layer's colour, image or that image's file).</summary>
    public static string Signature(IReadOnlyList<TerrainLayer> layers) =>
        string.Join('|', layers.Take(Columns * Columns).Select(l => $"{l.Color}/{l.Texture}/{(l.Texture is { } path && Textures.Load(path) is { } image ? RuntimeHelpers.GetHashCode(image) : 0)}"));

    /// <summary>The atlas as RGBA bytes, rows from the top. Cells past the last layer are mid grey.</summary>
    public static byte[] Build(IReadOnlyList<TerrainLayer> layers)
    {
        var pixels = new byte[Size * Size * 4];
        var images = Enumerable.Range(0, Columns * Columns).Select(i => i < layers.Count && layers[i].Texture is { } path ? Textures.Load(path) : null).ToArray();
        Jobs.ParallelFor(0, Columns * Columns, i => FillCell(pixels, i, i < layers.Count ? layers[i] : null, images[i]));
        return pixels;
    }

    static void FillCell(byte[] pixels, int index, TerrainLayer? layer, Texture? image)
    {
        var tint = layer is null ? new Vector3(0.5f) : new Vector3(layer.Color.X, layer.Color.Y, layer.Color.Z);
        int originX = index % Columns * Cell, originY = index / Columns * Cell;
        for (var y = 0; y < Cell; y++)
        {
            var v = ((y - Gutter) % Content + Content) % Content;
            for (var x = 0; x < Cell; x++)
            {
                var u = ((x - Gutter) % Content + Content) % Content;
                var color = image is null ? Vector3.One : Average(image, u, v);
                var o = ((originY + y) * Size + originX + x) * 4;
                pixels[o] = Channel(color.X * tint.X);
                pixels[o + 1] = Channel(color.Y * tint.Y);
                pixels[o + 2] = Channel(color.Z * tint.Z);
                pixels[o + 3] = 255;
            }
        }
    }

    /// <summary>The average colour (0..1) of the part of the image that picture pixel (u, v) of <see cref="Content"/> squared covers.</summary>
    static Vector3 Average(Texture image, int u, int v)
    {
        int x0 = (int)((long)u * image.Width / Content), x1 = Math.Max(x0 + 1, (int)((long)(u + 1) * image.Width / Content));
        int y0 = (int)((long)v * image.Height / Content), y1 = Math.Max(y0 + 1, (int)((long)(v + 1) * image.Height / Content));
        float r = 0, g = 0, b = 0;
        for (var y = y0; y < y1; y++)
            for (var x = x0; x < x1; x++)
            {
                var o = (y * image.Width + x) * 4;
                r += image.Pixels[o]; g += image.Pixels[o + 1]; b += image.Pixels[o + 2];
            }
        var n = (x1 - x0) * (y1 - y0) * 255f;
        return new Vector3(r / n, g / n, b / n);
    }

    static byte Channel(float value) => (byte)Math.Clamp(MathF.Round(value * 255), 0, 255);
}
