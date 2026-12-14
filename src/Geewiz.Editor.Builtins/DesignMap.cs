using System.Numerics;

namespace Geewiz.Editor.Builtins;

/// <summary>Which part of the world a map shows: the point in its middle (world x and z) and how many metres each of its pixels covers. Up is −Z.</summary>
public readonly record struct MapFrame(Vector2 Centre, float MetresPerPixel, Vector2 Size)
{
    public Vector2 ToCanvas(Vector2 world) => Size / 2 + (world - Centre) / MetresPerPixel;

    public Vector2 ToCanvas(Vector3 world) => ToCanvas(new Vector2(world.X, world.Z));

    public Vector2 ToWorld(Vector2 canvas) => Centre + (canvas - Size / 2) * MetresPerPixel;

    /// <summary>Zoomed by a factor keeping the world point under <paramref name="at"/> where it is.</summary>
    public MapFrame Zoomed(float factor, Vector2 at)
    {
        var held = ToWorld(at);
        var scale = Math.Clamp(MetresPerPixel * factor, 0.05f, 400f);
        return this with { MetresPerPixel = scale, Centre = held - (at - Size / 2) * scale };
    }

    /// <summary>A frame showing a square of the world <paramref name="metres"/> wide with a little room round it.</summary>
    public static MapFrame Showing(Vector2 centre, float metres, Vector2 size) => new(centre, MathF.Max(metres, 1) * 1.08f / MathF.Max(MathF.Min(size.X, size.Y), 1), size);
}

/// <summary>
/// The Terrain tab's top-down picture: the land as it is, terrain and everything it carries on into, painted in its layers' colours, lit from the north-west, with water
/// where the water is and contour lines. Drawn on the CPU from the same functions the world is built from, so what it shows is what is there.
/// </summary>
public static class DesignMap
{
    /// <summary>What was drawn last, and of what, so it is only drawn again when something changed.</summary>
    public sealed class Picture
    {
        public Texture? Image;
        public MapFrame Frame;
        public int Signature;
        public long DrawnAt;
    }

    /// <summary>Pixels along the longer side of the picture (it is stretched to the canvas).</summary>
    public const int Detail = 512;

    /// <summary>Redraws <paramref name="picture"/> when the view or the land changed; while they keep changing (panning, sculpting) no more than about ten times a second.</summary>
    public static void Update(Picture picture, Scene scene, MapFrame frame, bool contours, bool force = false)
    {
        var signature = Signature(scene, contours);
        var moved = picture.Image is null || signature != picture.Signature || Vector2.Distance(picture.Frame.Centre, frame.Centre) > frame.MetresPerPixel * 0.5f
            || MathF.Abs(picture.Frame.MetresPerPixel / frame.MetresPerPixel - 1) > 0.002f || picture.Frame.Size != frame.Size;
        if (!moved) return;
        if (!force && picture.Image is not null && Environment.TickCount64 - picture.DrawnAt < 100) return;

        var shrink = MathF.Min(1, Detail / MathF.Max(frame.Size.X, frame.Size.Y));
        var width = Math.Max(8, (int)(frame.Size.X * shrink));
        var height = Math.Max(8, (int)(frame.Size.Y * shrink));
        var pixels = Pixels(scene, frame, width, height, contours);
        if (picture.Image is null || picture.Image.Width != width || picture.Image.Height != height) picture.Image = new Texture("terrain design map", width, height, pixels);
        else
        {
            Buffer.BlockCopy(pixels, 0, picture.Image.Pixels, 0, pixels.Length);
            picture.Image.Touch();
        }
        (picture.Frame, picture.Signature, picture.DrawnAt) = (frame, signature, Environment.TickCount64);
    }

    static int Signature(Scene scene, bool contours)
    {
        var h = new HashCode();
        h.Add(contours);
        foreach (var entity in scene.All())
        {
            if (!entity.IsActiveInHierarchy()) continue;
            if (entity.Get<Terrain>() is { Enabled: true } t)
            {
                h.Add(t.Version); h.Add(entity.Transform.WorldMatrix()); h.Add(t.ContinueBeyondEdges); h.Add(t.Beyond.Signature);
                foreach (var layer in t.Layers) h.Add(layer.Color);
            }
            if (entity.Get<Water>() is { Enabled: true } water) { h.Add(water.Level); h.Add(water.Size); h.Add(water.Infinite); h.Add(entity.Transform.WorldPosition()); }
        }
        return h.ToHashCode();
    }

    sealed record Land(Terrain Terrain, Matrix4x4 World, Matrix4x4 Inverse, Vector2 Half, Vector3[] Tints, byte[][] Paint, int PaintSize);

    sealed record Pool(float Level, Vector2 Low, Vector2 High, Vector4 Color);

    /// <summary>The picture itself, RGBA, top row first.</summary>
    public static byte[] Pixels(Scene scene, MapFrame frame, int width, int height, bool contours)
    {
        var lands = new List<Land>();
        var pools = new List<Pool>();
        foreach (var entity in scene.All())
        {
            if (!entity.IsActiveInHierarchy()) continue;
            if (entity.Get<Terrain>() is { Enabled: true } t)
            {
                var world = entity.Transform.WorldMatrix();
                Matrix4x4.Invert(world, out var inverse);
                var paintSize = Math.Min(t.Data.PaintResolution, 512);
                var paint = Enumerable.Range(0, (t.Data.LayerCount + 3) / 4)
                    .Select(g => t.Data.PaintResolution <= 512 ? t.Data.AllPaint(g) : t.Data.ReadPaintScaled(g, paintSize)).ToArray();
                var tints = Enumerable.Range(0, paint.Length * 4).Select(i => i < t.Layers.Count ? TerrainMap.Tint(t.Layers[i]) : Vector3.One).ToArray();
                lands.Add(new Land(t, world, inverse, new Vector2(t.Size.X, t.Size.Z) / 2, tints, paint, paintSize));
            }
            if (entity.Get<Water>() is { Enabled: true } water)
            {
                var at = entity.Transform.WorldPosition();
                var (low, high) = water is WaterBody body
                    ? (new Vector2(body.Footprint.X, body.Footprint.Y), new Vector2(body.Footprint.X + body.Footprint.Z, body.Footprint.Y + body.Footprint.W))
                    : water.Infinite ? (new Vector2(float.MinValue), new Vector2(float.MaxValue))
                    : (new Vector2(at.X, at.Z) - water.Size / 2, new Vector2(at.X, at.Z) + water.Size / 2);
                pools.Add(new Pool(water.Level, low, high, water.ShallowColor));
            }
        }
        lands.Sort((a, b) => (a.Half.X * a.Half.Y).CompareTo(b.Half.X * b.Half.Y));   // the smallest first: where two overlap the finer one is shown

        var scaleX = frame.Size.X / width * frame.MetresPerPixel;
        var scaleZ = frame.Size.Y / height * frame.MetresPerPixel;
        var heights = new float[width * height];
        var colours = new Vector3[width * height];
        var inside = new bool[width * height];
        var origin = frame.Centre - frame.Size / 2 * frame.MetresPerPixel;

        Parallel.For(0, height, py =>
        {
            Span<float> mixed = stackalloc float[16];
            for (var px = 0; px < width; px++)
            {
                var at = origin + new Vector2((px + 0.5f) * scaleX, (py + 0.5f) * scaleZ);
                var i = py * width + px;
                heights[i] = float.NaN;
                foreach (var land in lands)
                {
                    var local = Vector3.Transform(new Vector3(at.X, land.World.M42, at.Y), land.Inverse);
                    var outside = Vector2.Max(new Vector2(MathF.Abs(local.X), MathF.Abs(local.Z)) - land.Half, Vector2.Zero);
                    var core = outside == Vector2.Zero;
                    if (!core && (!land.Terrain.ContinueBeyondEdges || outside.Length() > land.Terrain.BeyondDistance)) continue;
                    var y = core ? land.Terrain.HeightAtLocal(local.X, local.Z) : land.Terrain.Beyond.HeightAt(local.X, local.Z);
                    heights[i] = Vector3.Transform(new Vector3(local.X, y, local.Z), land.World).Y;
                    mixed.Clear();
                    if (core) Add(land, mixed, new Vector2(local.X, local.Z), 1);
                    else
                    {
                        var slope = 0f;
                        if (land.Terrain.BeyondGeography != LandGeography.LikeTheTerrain)
                        {
                            var sx = (land.Terrain.Beyond.HeightAt(local.X + scaleX, local.Z) - y) / scaleX;
                            var sz = (land.Terrain.Beyond.HeightAt(local.X, local.Z + scaleZ) - y) / scaleZ;
                            slope = MathF.Sqrt(sx * sx + sz * sz);
                        }
                        land.Terrain.Beyond.Weights(local.X, local.Z, y, slope, mixed);
                        for (var w = 0; w < mixed.Length; w++) mixed[w] /= 255;
                    }
                    var colour = Vector3.Zero;
                    var total = 0f;
                    for (var l = 0; l < land.Tints.Length; l++) { colour += land.Tints[l] * mixed[l]; total += mixed[l]; }
                    colours[i] = total > 0.01f ? colour / total : land.Tints[0];
                    inside[i] = core;
                    break;
                }
            }

            static void Add(Land land, Span<float> into, Vector2 at, float share)
            {
                if (share <= 0) return;
                var n = land.PaintSize;
                var x = Math.Clamp((int)((at.X / (land.Half.X * 2) + 0.5f) * n), 0, n - 1);
                var z = Math.Clamp((int)((at.Y / (land.Half.Y * 2) + 0.5f) * n), 0, n - 1);
                for (var g = 0; g < land.Paint.Length; g++)
                    for (var c = 0; c < 4; c++) into[g * 4 + c] += land.Paint[g][(z * n + x) * 4 + c] * share;
            }
        });

        float bottom = float.MaxValue, top = float.MinValue;
        foreach (var h in heights)
            if (!float.IsNaN(h)) (bottom, top) = (MathF.Min(bottom, h), MathF.Max(top, h));
        var interval = ContourInterval(top - bottom);

        var pixels = new byte[width * height * 4];
        var light = Vector3.Normalize(new Vector3(-1f, 1.2f, -1f));
        Parallel.For(0, height, py =>
        {
            for (var px = 0; px < width; px++)
            {
                var i = py * width + px;
                var h = heights[i];
                Vector3 colour;
                if (float.IsNaN(h)) colour = new Vector3(0.085f, 0.09f, 0.1f);
                else
                {
                    float At(int x, int z)
                    {
                        var v = heights[Math.Clamp(z, 0, height - 1) * width + Math.Clamp(x, 0, width - 1)];
                        return float.IsNaN(v) ? h : v;
                    }
                    var dx = (At(px + 1, py) - At(px - 1, py)) / (2 * scaleX);
                    var dz = (At(px, py + 1) - At(px, py - 1)) / (2 * scaleZ);
                    var shade = TerrainMap.Shade(dx, dz, light);
                    // Higher ground a little paler, so the lie of the land reads where it is all one colour.
                    var lift = top > bottom ? (h - bottom) / (top - bottom) : 0.5f;
                    colour = colours[i] * shade * (0.82f + 0.38f * lift);
                    if (contours && interval > 0)
                    {
                        var band = MathF.Floor(h / interval);
                        if (band != MathF.Floor(At(px + 1, py) / interval) || band != MathF.Floor(At(px, py + 1) / interval)) colour *= 0.72f;
                    }
                    var at = origin + new Vector2((px + 0.5f) * scaleX, (py + 0.5f) * scaleZ);
                    foreach (var pool in pools)
                    {
                        if (h >= pool.Level || at.X < pool.Low.X || at.Y < pool.Low.Y || at.X > pool.High.X || at.Y > pool.High.Y) continue;
                        var deep = Math.Clamp((pool.Level - h) / 12f, 0, 1);
                        colour = Vector3.Lerp(new Vector3(pool.Color.X, pool.Color.Y, pool.Color.Z) * 0.9f, new Vector3(0.05f, 0.16f, 0.28f), deep);
                        break;
                    }
                    if (!inside[i]) colour *= 0.7f;       // what is carried on is for looking at, not for editing: dimmer
                }
                pixels[i * 4] = Channel(colour.X);
                pixels[i * 4 + 1] = Channel(colour.Y);
                pixels[i * 4 + 2] = Channel(colour.Z);
                pixels[i * 4 + 3] = 255;
            }
        });
        return pixels;

        static byte Channel(float v) => (byte)Math.Clamp(v * 255, 0, 255);
    }

    /// <summary>How far apart in height contour lines are drawn: a round number giving about fifteen of them.</summary>
    public static float ContourInterval(float range)
    {
        if (!(range > 0.5f)) return 0;
        var rough = range / 15;
        var ten = MathF.Pow(10, MathF.Floor(MathF.Log10(rough)));
        return ten * (rough / ten < 1.5f ? 1 : rough / ten < 3.5f ? 2 : rough / ten < 7.5f ? 5 : 10);
    }

    /// <summary>A round length for the scale bar that takes up at most <paramref name="pixels"/>.</summary>
    public static float ScaleLength(float metresPerPixel, float pixels = 140)
    {
        var most = metresPerPixel * pixels;
        var ten = MathF.Pow(10, MathF.Floor(MathF.Log10(most)));
        return ten * (most / ten >= 5 ? 5 : most / ten >= 2 ? 2 : 1);
    }
}
