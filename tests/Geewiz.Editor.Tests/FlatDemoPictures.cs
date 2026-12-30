using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>The pictures of the 2D Demo, drawn here pixel by pixel (they are this project's own).</summary>
static class FlatDemoPictures
{
    sealed class Canvas(int w, int h)
    {
        public readonly byte[] Pixels = new byte[w * h * 4];
        public int W => w;
        public int H => h;
        public void Dot(int x, int y, uint rgb, int alpha = 255)
        {
            if (x < 0 || y < 0 || x >= w || y >= h) return;
            var i = (y * w + x) * 4;
            (Pixels[i], Pixels[i + 1], Pixels[i + 2], Pixels[i + 3]) = ((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb, (byte)alpha);
        }
        public void Box(int x, int y, int wide, int high, uint rgb, int alpha = 255) { for (var j = 0; j < high; j++) for (var i = 0; i < wide; i++) Dot(x + i, y + j, rgb, alpha); }
        public void Disc(float cx, float cy, float rx, float ry, uint rgb) { for (var y = (int)(cy - ry); y <= cy + ry; y++) for (var x = (int)(cx - rx); x <= cx + rx; x++) if (MathF.Pow((x + .5f - cx) / rx, 2) + MathF.Pow((y + .5f - cy) / ry, 2) <= 1) Dot(x, y, rgb); }
        public Texture ToTexture(string name) => new(name, w, h, Pixels);
    }

    static int Noise(int x, int y, int seed) { var h = (uint)(x * 374761393 + y * 668265263 + seed * 982451653); h = (h ^ (h >> 13)) * 1274126177; return (int)((h ^ (h >> 16)) & 255); }

    public const int Plank = 16, Coin = 20, Surface = 24, Water = 28, Tuft = 29, Flower = 30, Sign = 31, Crate = 32, Spring = 33;

    /// <summary>Eight by eight tiles of 16 pixels: sixteen of ground that join up, then planks, a coin, water, plants, a crate and a spring.</summary>
    public static Texture Tiles()
    {
        var c = new Canvas(128, 128);
        for (var n = 0; n < 16; n++)
        {
            var (ox, oy) = (n % 8 * 16, n / 8 * 16);
            bool up = (n & 1) != 0, right = (n & 2) != 0, down = (n & 4) != 0, left = (n & 8) != 0;
            for (var y = 0; y < 16; y++)
                for (var x = 0; x < 16; x++)
                {
                    var spot = Noise(x / 2, y / 2, 3);
                    uint earth = spot > 228 ? 0x9a6a43u : spot < 26 ? 0x5e3d2bu : 0x7a5236u;
                    // Its edges darken where it has no neighbour.
                    if (!left && x == 0 || !right && x == 15 || !down && y == 15) earth = 0x3f2a22;
                    else if (!left && x == 1 || !right && x == 14 || !down && y == 14) earth = 0x5e3d2b;
                    if (!up)
                    {
                        var hang = 4 + Noise(x, 7, 5) % 3;
                        if (y == 0) earth = 0xb6e36a;
                        else if (y < hang) earth = 0x6fbf45;
                        else if (y == hang) earth = 0x3f8f3a;
                    }
                    // Corners are rounded off.
                    if (!up && y == 0 && (!left && x < 2 || !right && x > 13) || !up && y == 1 && (!left && x < 1 || !right && x > 14) || !down && y == 15 && (!left && x < 1 || !right && x > 14)) continue;
                    c.Dot(ox + x, oy + y, earth);
                }
        }
        (int X, int Y) At(int n) => (n % 8 * 16, n / 8 * 16);
        for (var i = 0; i < 3; i++)
        {
            var (x, y) = At(Plank + i);
            c.Box(x, y, 16, 5, 0xb98a55);
            c.Box(x, y, 16, 1, 0xe0b77c);
            c.Box(x, y + 5, 16, 1, 0x6b4a2c);
            for (var k = i * 3; k < 16; k += 7) c.Box(x + k, y + 1, 1, 4, 0x8a6239);
            if (i != 1) c.Box(x + (i == 0 ? 2 : 11), y + 6, 3, 4, 0x6b4a2c);
        }
        for (var i = 0; i < 4; i++)
        {
            var (x, y) = At(Coin + i);
            float[] wide = [5, 3.5f, 1.2f, 3.5f];
            c.Disc(x + 8, y + 8, wide[i] + 1, 6, 0xa8651a);
            c.Disc(x + 8, y + 8, wide[i], 5, 0xffcf3f);
            if (i != 2) c.Disc(x + 8 - wide[i] * .25f, y + 7, wide[i] * .45f, 2.6f, 0xfff2a8);
        }
        for (var i = 0; i < 4; i++)
        {
            var (x, y) = At(Surface + i);
            for (var px = 0; px < 16; px++)
            {
                var high = 4 + (int)MathF.Round(MathF.Sin((px / 16f + i / 4f) * MathF.Tau) * 1.4f);
                for (var py = high; py < 16; py++) c.Dot(x + px, y + py, py == high ? 0xd9f6ffu : py == high + 1 ? 0x7fd0f2u : 0x3a8fd0u, py < high + 2 ? 235 : 190);
            }
        }
        var (wx, wy) = At(Water);
        c.Box(wx, wy, 16, 16, 0x3a8fd0, 190);
        var (tx, ty) = At(Tuft);
        foreach (var (x, tall) in new[] { (3, 5), (5, 8), (7, 6), (9, 9), (11, 5), (12, 7) }) c.Box(tx + x, ty + 16 - tall, 1, tall, x % 2 == 0 ? 0x3f8f3au : 0x6fbf45u);
        var (fx, fy) = At(Flower);
        c.Box(fx + 7, fy + 7, 1, 9, 0x3f8f3a);
        c.Box(fx + 8, fy + 12, 2, 1, 0x3f8f3a);
        c.Disc(fx + 7.5f, fy + 6, 3.2f, 3.2f, 0xf06a8a);
        c.Box(fx + 7, fy + 5, 1, 2, 0xffe27a);
        var (sx, sy) = At(Sign);
        c.Box(sx + 7, sy + 8, 2, 8, 0x6b4a2c);
        c.Box(sx + 1, sy + 2, 14, 7, 0xb98a55);
        c.Box(sx + 1, sy + 2, 14, 1, 0xe0b77c);
        c.Box(sx + 4, sy + 5, 6, 1, 0x4a3220);
        c.Box(sx + 8, sy + 4, 1, 3, 0x4a3220);
        c.Box(sx + 9, sy + 5, 2, 1, 0x4a3220);
        var (kx, ky) = At(Crate);
        c.Box(kx, ky, 16, 16, 0x5a3b22);
        c.Box(kx + 1, ky + 1, 14, 14, 0xc08a4e);
        for (var i = 3; i < 13; i++) { c.Box(kx + i, ky + i, 2, 1, 0x8a5c31); c.Box(kx + 14 - i, ky + i, 2, 1, 0x8a5c31); }
        foreach (var i in new[] { 1, 13 }) { c.Box(kx + 1, ky + i, 14, 2, 0xdba865); c.Box(kx + i, ky + 1, 2, 14, 0xdba865); }
        var (px2, py2) = At(Spring);
        c.Box(px2 + 1, py2 + 13, 14, 3, 0x55606e);
        for (var i = 0; i < 3; i++) c.Box(px2 + 3 + i % 2 * 2, py2 + 7 + i * 2, 8, 1, 0xc6d0da);
        c.Box(px2 + 1, py2 + 4, 14, 3, 0xe4503f);
        c.Box(px2 + 1, py2 + 4, 14, 1, 0xff9a86);
        return c.ToTexture("Tiles");
    }

    /// <summary>Six across and three down of 24 pixels: standing, running, in the air, on a wall and dashing.</summary>
    public static Texture Hero()
    {
        var c = new Canvas(144, 72);
        void Person(int frame, int lift, int lean, (int X, int Y) one, (int X, int Y) other, int arm, bool blink = false)
        {
            var (x, y) = (frame % 6 * 24 + 12, frame / 6 * 24 + 23 - lift);
            void Leg((int X, int Y) foot, uint colour)
            {
                for (var i = 0; i <= 5; i++) c.Box(x - 1 + foot.X * i / 5, y - 5 + (5 - foot.Y) * i / 5, 2, 1, colour);
                c.Box(x - 1 + foot.X, y - foot.Y, 4, 1, 0x3a2a35);
            }
            Leg(other, 0x274a78);
            // A coat, a scarf that streams behind, a head with a cap.
            c.Box(x - 4 + lean, y - 12, 8, 8, 0x2f6fb5);
            c.Box(x - 4 + lean, y - 12, 2, 8, 0x255a96);
            Leg(one, 0x31598f);
            c.Box(x - 1 + lean, y - 11 + Math.Max(0, arm), 3, 5 - Math.Abs(arm) / 2, 0x4f93dc);
            c.Box(x + arm + lean, y - 7 + Math.Max(0, -arm), 2, 2, 0xf2c39a);
            c.Box(x - 5 + lean, y - 13, 9, 2, 0xe4503f);
            c.Box(x - 9 + lean - Math.Abs(lean), y - 13 + lift % 2, 5, 2, 0xc23f33);
            c.Box(x - 4 + lean, y - 20, 9, 7, 0xf2c39a);
            c.Box(x - 5 + lean, y - 22, 9, 4, 0x6a3f2a);
            c.Box(x - 5 + lean, y - 19, 2, 5, 0x6a3f2a);
            if (blink) c.Box(x + 2 + lean, y - 16, 2, 1, 0xc08a68); else c.Box(x + 2 + lean, y - 17, 1, 2, 0x2a2030);
        }
        Person(0, 0, 0, (2, 0), (-3, 0), 0);
        Person(1, 0, 0, (2, 0), (-3, 0), 0, blink: true);
        for (var i = 0; i < 6; i++)
        {
            var a = i / 6f * MathF.Tau;
            (int, int) Foot(float at) => ((int)MathF.Round(MathF.Cos(at) * 5), (int)MathF.Round(MathF.Max(0, -MathF.Sin(at)) * 3));
            Person(2 + i, i % 3 == 1 ? 1 : 0, 1, Foot(a), Foot(a + MathF.PI), (int)MathF.Round(MathF.Cos(a + MathF.PI) * 4));
        }
        Person(8, 1, 0, (3, 3), (-3, 0), 4);
        Person(9, 1, 0, (3, 1), (-4, 2), -4);
        Person(10, 1, 1, (3, 3), (2, 0), 4);
        Person(11, 0, 3, (-6, 3), (-5, 1), 5);
        return c.ToTexture("Hero");
    }

    /// <summary>Hills that go round: the right edge fits the left.</summary>
    public static Texture Hills(uint light, uint dark, float high, int seed, bool trees)
    {
        var c = new Canvas(256, 96);
        for (var x = 0; x < 256; x++)
        {
            var a = x / 256f * MathF.Tau;
            var top = 96 * (1 - high * (.62f + .2f * MathF.Sin(a * 2 + seed) + .13f * MathF.Sin(a * 3 + seed * 2.3f) + .06f * MathF.Sin(a * 7 + seed * 1.7f)));
            if (trees) top -= 3 + 6 * MathF.Abs(MathF.Sin(a * 22 + MathF.Sin(a * 5) * 1.5f));
            for (var y = Math.Max(0, (int)top); y < 96; y++) c.Dot(x, y, y < top + 3 ? light : Noise(x / 3, y / 3, seed) > 236 ? light : dark);
        }
        return c.ToTexture("Hills");
    }

    public static Texture Clouds()
    {
        var c = new Canvas(256, 64);
        foreach (var (x, y, size) in new[] { (40, 34, 1f), (128, 22, .7f), (205, 42, 1.2f) })
        {
            void Puff(uint colour, float down) { foreach (var (dx, dy, r) in new[] { (-14f, 2f, 7f), (-5f, -3f, 10f), (7f, -1f, 8f), (15f, 3f, 6f) }) c.Disc(x + dx * size, y + (dy + down) * size, r * size, r * size * .7f, colour); }
            Puff(0xc9def0, 2);
            Puff(0xffffff, 0);
        }
        return c.ToTexture("Clouds");
    }
}
