namespace Geewiz.Editor.Host;

/// <summary>
/// Dev/test hook: <c>--capture out.bmp</c> renders a few frames, saves the window's picture and quits.
/// Lets the editor UI be checked without screen-recording permissions or a human looking at it.
/// </summary>
public static class FrameCapture
{
    /// <summary>Writes a picture (RGBA, 8 bits each, top row first) as a 32-bit BMP.</summary>
    public static void SaveBmp(byte[] rgba, int width, int height, string path)
    {
        // BMP keeps rows bottom-up and each pixel as blue, green, red, alpha.
        var pixels = new byte[width * height * 4];
        var row = width * 4;
        for (var y = 0; y < height; y++)
        {
            var from = (height - 1 - y) * row;
            var to = y * row;
            for (var x = 0; x < row; x += 4)
            {
                pixels[to + x] = rgba[from + x + 2];
                pixels[to + x + 1] = rgba[from + x + 1];
                pixels[to + x + 2] = rgba[from + x];
                pixels[to + x + 3] = rgba[from + x + 3];
            }
        }

        const int headerSize = 14 + 40;
        using var w = new BinaryWriter(File.Create(path));
        w.Write((byte)'B'); w.Write((byte)'M');
        w.Write(headerSize + pixels.Length);
        w.Write(0);
        w.Write(headerSize);
        w.Write(40);            // BITMAPINFOHEADER size
        w.Write(width);
        w.Write(height);
        w.Write((short)1);      // planes
        w.Write((short)32);     // bits per pixel
        w.Write(0);             // BI_RGB
        w.Write(pixels.Length);
        w.Write(2835); w.Write(2835); // 72 DPI
        w.Write(0); w.Write(0);
        w.Write(pixels);
    }
}
