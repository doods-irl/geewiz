using Silk.NET.OpenGL;

namespace Geewiz.Editor.Host;

/// <summary>
/// Dev/test hook: <c>--capture out.bmp</c> renders a few frames, saves the framebuffer and quits.
/// Lets the editor UI be checked without screen-recording permissions or a human looking at it.
/// </summary>
public static class FrameCapture
{
    /// <summary>Reads the current back buffer and writes it as a 32-bit BMP.</summary>
    public static void SaveBmp(GL gl, int width, int height, string path)
    {
        var pixels = new byte[width * height * 4];
        unsafe
        {
            fixed (byte* p = pixels)
                gl.ReadPixels(0, 0, (uint)width, (uint)height, PixelFormat.Bgra, PixelType.UnsignedByte, p);
        }

        // GL's origin is bottom-left, which is exactly BMP's default bottom-up row order.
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
