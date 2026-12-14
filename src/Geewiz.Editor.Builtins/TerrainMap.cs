using System.Numerics;
using System.Runtime.CompilerServices;

namespace Geewiz.Editor.Builtins;

/// <summary>What the Terrain Inspector's map shows.</summary>
public enum MapView
{
    /// <summary>The painted ground, lit from the side so hills show.</summary>
    Both,
    /// <summary>The paint only, flat.</summary>
    Paint,
    /// <summary>Height as colour (blue low, white high), lit from the side.</summary>
    Height,
}

/// <summary>
/// A top-down picture of a terrain for its Inspector: heights lit like a hill-shaded map, blended with the colour of each layer
/// painted there. It's drawn on the CPU from the terrain's own data, so what it shows is exactly the ground and paint, and it
/// can also preview a change (new hills, an auto-paint) on a scratch copy before it is applied.
/// </summary>
public static class TerrainMap
{
    /// <summary>Pixels along each side of the map.</summary>
    public const int Resolution = 96;

    sealed class Slot
    {
        public Texture? Image;
        public object? Key;
    }

    static readonly ConditionalWeakTable<Terrain, Slot[]> Slots = [];

    static Slot SlotOf(Terrain terrain, int index) => Slots.GetValue(terrain, _ => [new(), new(), new()])[index];

    /// <summary>The map of the terrain as it is now. Redrawn only when the ground, the paint or the layers' looks changed.</summary>
    public static Texture Image(Terrain terrain, MapView view) =>
        Update(SlotOf(terrain, 0), (view, terrain.Version, terrain.Resolution, terrain.Size, LayersKey(terrain.Layers)), () => Pixels(terrain, Resolution, view));

    /// <summary>The ground that "Generate Hills" would make with these settings, drawn as height.</summary>
    public static Texture Hills(Terrain terrain, int seed, float scale, int octaves, float amplitude) =>
        Update(SlotOf(terrain, 1), (seed, scale, octaves, amplitude, terrain.Size), () =>
        {
            var scratch = new Terrain { Resolution = 65, Size = terrain.Size };
            scratch.Generate(seed, scale, octaves, amplitude, 0.1f);
            return Pixels(scratch, Resolution, MapView.Height);
        });

    /// <summary>The terrain as "Auto Paint" with these settings would leave it.</summary>
    public static Texture AutoPaint(Terrain terrain, float sandBelow, float snowAbove, float rockSlope) =>
        Update(SlotOf(terrain, 2), (sandBelow, snowAbove, rockSlope, terrain.Version, terrain.Resolution, terrain.Size, LayersKey(terrain.Layers)), () =>
        {
            var scratch = new Terrain { Resolution = terrain.Resolution, Size = terrain.Size, Layers = terrain.Layers };
            scratch.Restore(terrain.Capture());
            scratch.AutoPaint(sandBelow, snowAbove, rockSlope);
            return Pixels(scratch, Resolution, MapView.Both);
        });

    static Texture Update(Slot slot, object key, Func<byte[]> draw)
    {
        if (slot.Image is not null && Equals(slot.Key, key)) return slot.Image;
        var pixels = draw();
        if (slot.Image is null) slot.Image = new Texture("terrain map", Resolution, Resolution, pixels);
        else
        {
            Buffer.BlockCopy(pixels, 0, slot.Image.Pixels, 0, pixels.Length);
            slot.Image.Touch();
        }
        slot.Key = key;
        return slot.Image;
    }

    static string LayersKey(List<TerrainLayer> layers) =>
        string.Join('|', layers.Take(Terrain.MaxLayers).Select(l => $"{l.Color}/{l.Texture}"));

    /// <summary>The map as RGBA bytes, <paramref name="size"/> pixels square, top row first (the terrain's -Z edge).</summary>
    public static byte[] Pixels(Terrain terrain, int size, MapView view)
    {
        var pixels = new byte[size * size * 4];
        var tints = Enumerable.Range(0, Math.Max(Terrain.Layer, terrain.Layers.Count)).Select(i => i < terrain.Layers.Count ? Tint(terrain.Layers[i]) : Vector3.One).ToArray();
        var light = Vector3.Normalize(new Vector3(-1f, 1.6f, -1f));
        var weights = new float[Terrain.MaxLayers];
        // Slopes are read over about one map pixel, in metres on the ground.
        float stepX = terrain.Size.X / size, stepZ = terrain.Size.Z / size;
        for (var py = 0; py < size; py++)
            for (var px = 0; px < size; px++)
            {
                float x = ((px + 0.5f) / size - 0.5f) * terrain.Size.X, z = ((py + 0.5f) / size - 0.5f) * terrain.Size.Z;
                var height = terrain.HeightAtLocal(x, z);

                var shade = 0.8f;
                if (view != MapView.Paint)
                {
                    var dx = (terrain.HeightAtLocal(x + stepX, z) - terrain.HeightAtLocal(x - stepX, z)) / (2 * stepX);
                    var dz = (terrain.HeightAtLocal(x, z + stepZ) - terrain.HeightAtLocal(x, z - stepZ)) / (2 * stepZ);
                    shade = Shade(dx, dz, light);
                }

                Vector3 color;
                if (view == MapView.Height) color = HeightColor(height / MathF.Max(terrain.Size.Y, 1e-4f));
                else
                {
                    var n = terrain.WeightsAtLocal(x, z, weights);
                    color = Vector3.Zero;
                    for (var l = 0; l < n && l < tints.Length; l++) color += tints[l] * weights[l];
                }
                if (view == MapView.Paint) shade = 1;

                var i = (py * size + px) * 4;
                pixels[i] = Channel(color.X * shade);
                pixels[i + 1] = Channel(color.Y * shade);
                pixels[i + 2] = Channel(color.Z * shade);
                pixels[i + 3] = 255;
            }
        return pixels;
    }

    /// <summary>How lit ground that slopes <paramref name="dx"/> and <paramref name="dz"/> (metres of rise per metre) is: 0.8 flat, brighter facing the light.</summary>
    public static float Shade(float dx, float dz, Vector3 light)
    {
        var normal = Vector3.Normalize(new Vector3(-dx, 1, -dz));
        return Math.Clamp(0.8f * Vector3.Dot(normal, light) / light.Y, 0.25f, 1.25f);
    }

    /// <summary>Height from 0 (low) to 1 (high) as a colour: deep blue, green, tan, white.</summary>
    public static Vector3 HeightColor(float t)
    {
        t = Math.Clamp(t, 0, 1);
        ReadOnlySpan<(float At, Vector3 Color)> stops =
        [
            (0f, new Vector3(0.14f, 0.24f, 0.42f)),
            (0.2f, new Vector3(0.28f, 0.52f, 0.34f)),
            (0.55f, new Vector3(0.7f, 0.62f, 0.4f)),
            (1f, new Vector3(0.96f, 0.96f, 0.96f)),
        ];
        for (var i = 1; i < stops.Length; i++)
            if (t <= stops[i].At) return Vector3.Lerp(stops[i - 1].Color, stops[i].Color, (t - stops[i - 1].At) / (stops[i].At - stops[i - 1].At));
        return stops[^1].Color;
    }

    /// <summary>A layer's look from far away: its colour times the average colour of its image, if it has one.</summary>
    public static Vector3 Tint(TerrainLayer layer)
    {
        var color = new Vector3(layer.Color.X, layer.Color.Y, layer.Color.Z);
        if (layer.Texture is not { } path || Textures.Load(path) is not { } image) return color;
        return color * Average(image);
    }

    static readonly ConditionalWeakTable<Texture, StrongBox<Vector3>> Averages = [];

    static Vector3 Average(Texture image)
    {
        if (Averages.TryGetValue(image, out var known)) return known.Value;
        Vector3 sum = default;
        var count = 0;
        var step = Math.Max(1, image.Width * image.Height / 1024);
        for (var p = 0; p < image.Width * image.Height; p += step)
        {
            sum += new Vector3(image.Pixels[p * 4], image.Pixels[p * 4 + 1], image.Pixels[p * 4 + 2]) / 255f;
            count++;
        }
        var average = count == 0 ? Vector3.One : sum / count;
        Averages.AddOrUpdate(image, new StrongBox<Vector3>(average));
        return average;
    }

    static byte Channel(float v) => (byte)Math.Clamp(MathF.Round(v * 255), 0, 255);

    /// <summary>Where the map goes in a box <paramref name="box"/> big: as large as fits, in the terrain's proportions, centred with a margin.</summary>
    public static (Vector2 Min, Vector2 Max) Fit(Vector2 box, Vector3 terrainSize, float margin = 6)
    {
        var room = new Vector2(MathF.Max(1, box.X - margin * 2), MathF.Max(1, box.Y - margin * 2));
        var aspect = terrainSize.X / MathF.Max(terrainSize.Z, 1e-4f);
        var shown = room.X / room.Y > aspect ? new Vector2(room.Y * aspect, room.Y) : new Vector2(room.X, room.X / aspect);
        var min = (box - shown) / 2;
        return (min, min + shown);
    }
}
