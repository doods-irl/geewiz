using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace Geewiz;

public sealed partial class Terrain
{
    /// <summary>
    /// Draws up to sixteen layers with their images, normal maps and heights at close to full size (the RichGround shader): stones stand out of soil, cliffs are painted from the side,
    /// detail carries on into the distance, hollows get less sky and banks are damp. Off, a terrain is drawn as it always was.
    /// </summary>
    [Tooltip("Full-size layer images with relief, for up to sixteen layers. Uses about 110 MB of video memory, or 190 with more than eight layers")]
    public bool RichGround { get; set; }

    RichGroundMaps? _rich;

    /// <summary>The pictures <see cref="RichGround"/> is drawn with, made on first use and again when what they show changes.</summary>
    internal RichGroundMaps RichMaps => _rich ??= new RichGroundMaps(this);

    /// <summary>Fills one of the RichGround shader's settings from this terrain. False for a name that is not that shader's own.</summary>
    public bool RichSetting(string name, ref Vector4 value, ref string? texture) => RichGroundMaps.Setting(this, name, ref value, ref texture);
}

/// <summary>The layers' images packed for the RichGround shader, and a map of the whole land's shade and damp.</summary>
internal sealed class RichGroundMaps(Terrain terrain)
{
    /// <summary>Layers it can hold, and how they are laid out: each in a cell with a border that carries its picture on, so repeats filter without a seam.</summary>
    public const int Layers = 16, Columns = 4, Cell = 1024, Gutter = 64, Content = Cell - 2 * Gutter;
    const int LandSide = 1024, FormSide = 2048;

    readonly string _colourKey = $"terrain:{Guid.NewGuid():N}", _reliefKey = $"terrain:{Guid.NewGuid():N}", _landKey = $"terrain:{Guid.NewGuid():N}", _formKey = $"terrain:{Guid.NewGuid():N}";
    Texture? _colour, _relief, _land, _form;
    string? _signature;
    readonly Vector4[] _means = new Vector4[Layers];

    // The land map is worked out off the main thread after an edit, so a brush stroke is not held up by it.
    Job<(byte[] Land, byte[] Form)>? _job;
    int _landVersion = -1;
    RiparianMap? _landBanks;

    public string Colour { get { Pack(); return _colourKey; } }
    public string Relief { get { Pack(); return _reliefKey; } }
    public Vector4 Mean(int layer) { Pack(); return _means[layer]; }

    /// <summary>The way the ground faces and where it is hollow (see <see cref="BakeForm"/>). Made with <see cref="Land"/>.</summary>
    public string Form { get { _ = Land; return _formKey; } }

    public string Land
    {
        get
        {
            if (_job is { IsDone: true } done)
            {
                _job = null;
                if (!done.IsFaulted && !done.IsCanceled) Show(done.Result);
            }
            if (_land is null)
            {
                (_landVersion, _landBanks) = (terrain.Version, terrain.Banks);
                Show((Bake(terrain), BakeForm(terrain)));
            }
            else if (_job is null && (_landVersion != terrain.Version || !ReferenceEquals(_landBanks, terrain.Banks)))
            {
                (_landVersion, _landBanks) = (terrain.Version, terrain.Banks);
                // A fork shares its tiles until one side writes, so the job reads the ground as it is now.
                var still = new Terrain { Size = terrain.Size, Data = terrain.Data.Fork(), Layers = terrain.Layers, Banks = terrain.Banks };
                _job = Jobs.Run(_ => (Bake(still), BakeForm(still)));
            }
            return _landKey;
        }
    }

    void Show((byte[] Land, byte[] Form) made)
    {
        Put(ref _land, _landKey, "land shade", LandSide, LandSide, made.Land);
        Put(ref _form, _formKey, "land form", FormSide, FormSide, made.Form);
    }

    static void Put(ref Texture? texture, string key, string name, int width, int height, byte[] pixels)
    {
        if (texture is null)
        {
            texture = new Texture(name, width, height, pixels);
            Textures.AddEmbedded(key, texture);
            return;
        }
        Buffer.BlockCopy(pixels, 0, texture.Pixels, 0, pixels.Length);
        texture.Touch();
    }

    int _asked;
    long _askedAt;

    void Pack()
    {
        var layers = terrain.Layers;
        // Asked some twenty times each time the ground is drawn. Whether an image's file has changed is looked at a few times a second; a changed setting shows at once.
        var settings = new HashCode();
        for (var i = 0; i < layers.Count && i < Layers; i++)
        {
            var l = layers[i];
            settings.Add(l.Color); settings.Add(l.Texture); settings.Add(l.NormalMap); settings.Add(l.SurfaceMap); settings.Add(l.HeightMap); settings.Add(l.Name);
        }
        settings.Add(layers.Count);
        var (asked, now) = (settings.ToHashCode(), Environment.TickCount64);
        if (_signature is not null && asked == _asked && now - _askedAt < 250) return;
        (_asked, _askedAt) = (asked, now);
        static int Stamp(string? path) => path is { Length: > 0 } && Textures.Load(path) is { } image ? RuntimeHelpers.GetHashCode(image) : 0;
        var signature = string.Join('|', layers.Take(Layers).Select(l => $"{l.Color}/{l.Texture}/{Stamp(l.Texture)}/{l.NormalMap}/{Stamp(l.NormalMap)}/{l.SurfaceMap}/{Stamp(l.SurfaceMap)}/{l.HeightMap}/{Stamp(l.HeightMap)}/{l.Name}"));
        if (_signature == signature) return;
        _signature = signature;
        const int width = Cell * Columns;
        var height = Cell * Rows(terrain);
        var (colour, relief) = (new byte[width * height * 4], new byte[width * height * 4]);
        for (var i = 0; i < Rows(terrain) * Columns; i++) _means[i] = FillCell(colour, relief, i, i < layers.Count ? layers[i] : null);
        Put(ref _colour, _colourKey, "ground colour", width, height, colour);
        Put(ref _relief, _reliefKey, "ground relief", width, height, relief);
    }

    /// <summary>Rows of cells: two hold eight layers, four hold sixteen.</summary>
    static int Rows(Terrain terrain) => terrain.Layers.Count > 8 ? 4 : 2;

    /// <summary>How shiny a kind of ground is, dry.</summary>
    static float Smoothness(string name)
    {
        bool Is(params string[] words) => words.Any(w => name.Contains(w, StringComparison.OrdinalIgnoreCase));
        return Is("snow", "ice") ? .32f : Is("silt", "mud", "clay") ? .26f : Is("rock", "stone", "cliff") ? .24f : Is("sand") ? .14f : Is("gravel") ? .2f : .12f;
    }

    /// <summary>
    /// One layer: colour with its height in alpha (from how light the picture is against its surroundings, since stones and blades that catch the light are the ones that stand up),
    /// and the normal map with shine and hollows beside it. Returns its average colour.
    /// </summary>
    static Vector4 FillCell(byte[] colour, byte[] relief, int index, TerrainLayer? layer)
    {
        const int n = Content;
        var tint = layer is null ? new Vector3(.5f) : new Vector3(layer.Color.X, layer.Color.Y, layer.Color.Z);
        var picture = layer?.Texture is { Length: > 0 } path ? Textures.Load(path) : null;
        var normals = layer?.NormalMap is { Length: > 0 } bump ? Textures.Load(bump) : null;
        var surface = layer?.SurfaceMap is { Length: > 0 } packed ? Textures.Load(packed) : null;
        var raised = layer?.HeightMap is { Length: > 0 } tall ? Textures.Load(tall) : null;
        var rgb = new Vector3[n * n];
        var light = new float[n * n];
        Jobs.ParallelFor(0, n, v =>
        {
            for (var u = 0; u < n; u++)
            {
                var c = (picture is null ? Vector3.One : Average(picture, u, v)) * tint;
                rgb[v * n + u] = c;
                light[v * n + u] = Vector3.Dot(c, new(.3f, .59f, .11f));
            }
        });
        var around = Around(light, n, 40);
        var (spread, mean) = (0.0, Vector3.Zero);
        for (var i = 0; i < light.Length; i++) { light[i] -= around[i]; spread += light[i] * light[i]; mean += rgb[i]; }
        mean /= light.Length;
        var scale = .22f / Math.Max((float)Math.Sqrt(spread / light.Length), .004f);
        var shine = Smoothness(layer?.Name ?? "");
        // A measured height, if there is one, stretched so that every kind of ground uses the whole range and none always wins where two meet.
        float[]? measured = null;
        var (lowest, span) = (0f, 1f);
        if (raised is not null)
        {
            measured = new float[n * n];
            Jobs.ParallelFor(0, n, v => { for (var u = 0; u < n; u++) measured[v * n + u] = Average(raised, u, v).X; });
            var some = new float[4096];
            for (var i = 0; i < some.Length; i++) some[i] = measured[(int)((long)i * measured.Length / some.Length)];
            Array.Sort(some);
            (lowest, span) = (some[80], MathF.Max(some[^81] - some[80], .02f));
        }
        int left = index % Columns * Cell, top = index / Columns * Cell;
        Jobs.ParallelFor(0, Cell, y =>
        {
            var v = ((y - Gutter) % n + n) % n;
            for (var x = 0; x < Cell; x++)
            {
                var u = ((x - Gutter) % n + n) % n;
                var i = v * n + u;
                var o = ((top + y) * Cell * Columns + left + x) * 4;
                var height = Math.Clamp(measured is null ? .5f + light[i] * scale : (measured[i] - lowest) / span, 0, 1);
                (colour[o], colour[o + 1], colour[o + 2], colour[o + 3]) = (Byte(rgb[i].X), Byte(rgb[i].Y), Byte(rgb[i].Z), Byte(height));
                Vector2 slope;
                if (normals is not null) { var a = Average(normals, u, v); slope = new(a.X * 2 - 1, a.Y * 2 - 1); }
                else
                {
                    // No normal map: the slope of its height.
                    float At(int px, int pz) => light[((pz % n + n) % n) * n + (px % n + n) % n] * scale;
                    slope = new((At(u - 1, v) - At(u + 1, v)) * .9f, (At(u, v + 1) - At(u, v - 1)) * .9f);
                }
                (relief[o], relief[o + 1]) = (Byte(slope.X * .5f + .5f), Byte(slope.Y * .5f + .5f));
                if (surface is not null)
                {
                    // Measured: shade in the hollows, and roughness (dry ground is never a mirror, whatever the picture says).
                    var s = Average(surface, u, v);
                    relief[o + 2] = Byte(Math.Clamp(1 - s.Y, .02f, .6f));
                    relief[o + 3] = Byte(s.X);
                    continue;
                }
                relief[o + 2] = Byte(shine * (.7f + .6f * height));
                relief[o + 3] = Byte(1 - .75f * Maths.SmoothStep(.5f, .05f, height));
            }
        });
        return new Vector4(mean, 1);
    }

    /// <summary>A box average over a square of <paramref name="radius"/>, wrapping at the edges as the picture does.</summary>
    static float[] Around(float[] from, int n, int radius)
    {
        var (half, done) = (new float[n * n], new float[n * n]);
        void Pass(float[] a, float[] b) => Jobs.ParallelFor(0, n, z =>
        {
            var sum = 0f;
            for (var x = -radius; x <= radius; x++) sum += a[z * n + (x + n) % n];
            for (var x = 0; x < n; x++)
            {
                b[x * n + z] = sum / (2 * radius + 1);
                sum += a[z * n + (x + radius + 1) % n] - a[z * n + (x - radius + n) % n];
            }
        });
        Pass(from, half);
        Pass(half, done);
        return done;
    }

    static Vector3 Average(Texture image, int u, int v)
    {
        int x0 = (int)((long)u * image.Width / Content), x1 = Math.Max(x0 + 1, (int)((long)(u + 1) * image.Width / Content));
        int y0 = (int)((long)v * image.Height / Content), y1 = Math.Max(y0 + 1, (int)((long)(v + 1) * image.Height / Content));
        int r = 0, g = 0, b = 0;
        for (var y = y0; y < y1; y++)
            for (var x = x0; x < x1; x++)
            {
                var o = (y * image.Width + x) * 4;
                r += image.Pixels[o]; g += image.Pixels[o + 1]; b += image.Pixels[o + 2];
            }
        return new Vector3(r, g, b) / ((x1 - x0) * (y1 - y0) * 255f);
    }

    static byte Byte(float value) => (byte)Math.Clamp(MathF.Round(value * 255), 0, 255);

    /// <summary>
    /// The land as a whole: red is how damp the ground is beside fresh water, green how much of the sky it sees past the hills round it (screen-space occlusion only knows the last metre or
    /// two, so without this a gorge is as bright as a summit), blue how much woodland stands over it.
    /// </summary>
    internal static byte[] Bake(Terrain terrain)
    {
        const int n = LandSide;
        var size = terrain.Size;
        var heights = new float[n * n];
        var wood = terrain.Layers.FindIndex(l => l.Name.Contains("forest", StringComparison.OrdinalIgnoreCase));
        (int X, int Z)[] ways = [(1, 0), (-1, 0), (0, 1), (0, -1), (1, 1), (-1, 1), (1, -1), (-1, -1)];
        Jobs.ParallelFor(0, n, z =>
        {
            for (var x = 0; x < n; x++) heights[z * n + x] = terrain.HeightAtLocal((x / (n - 1f) - .5f) * size.X, (z / (n - 1f) - .5f) * size.Z);
        });
        var cell = MathF.Max(size.X, size.Z) / (n - 1);
        var pixels = new byte[n * n * 4];
        Jobs.ParallelFor(0, n, z =>
        {
            Span<float> weights = stackalloc float[Terrain.MaxLayers];
            for (var x = 0; x < n; x++)
            {
                var i = z * n + x;
                var open = 0f;
                foreach (var (dx, dz) in ways)
                {
                    var rise = 0f;
                    var far = (dx & dz & 1) != 0 ? 1.4142f : 1;
                    for (var step = 1; step <= 48; step = step < 4 ? step + 1 : step * 3 / 2)
                    {
                        int px = x + dx * step, pz = z + dz * step;
                        if ((uint)px >= n || (uint)pz >= n) break;
                        rise = MathF.Max(rise, (heights[pz * n + px] - heights[i]) / (step * far * cell));
                    }
                    // The share of that eighth of the sky still seen above the horizon, weighted as light falls on level ground.
                    open += 1 / (1 + rise * rise);
                }
                float u = x / (n - 1f), v = z / (n - 1f);
                var count = wood >= 0 ? terrain.WeightsAtLocal((u - .5f) * size.X, (v - .5f) * size.Z, weights) : 0;
                var damp = terrain.Banks?.Sample(u, v) ?? 0;
                pixels[i * 4] = Byte(damp < 0 ? 1 : damp);
                pixels[i * 4 + 1] = Byte(open / 8);
                pixels[i * 4 + 2] = Byte(wood >= 0 && wood < count ? weights[wood] : 0);
                pixels[i * 4 + 3] = 255;
            }
        });
        return pixels;
    }

    /// <summary>
    /// The ground's own shape as a picture: red and green are the way it faces (X and Z), blue is 0 in gullies and 1 on ridges. Far ground is drawn with few triangles, and lit by this it
    /// keeps every spur and gully all the same.
    /// </summary>
    internal static byte[] BakeForm(Terrain terrain)
    {
        const int n = FormSide;
        var size = terrain.Size;
        var heights = new float[n * n];
        Jobs.ParallelFor(0, n, z =>
        {
            for (var x = 0; x < n; x++) heights[z * n + x] = terrain.HeightAtLocal(((x + .5f) / n - .5f) * size.X, ((z + .5f) / n - .5f) * size.Z);
        });
        float dx = size.X / n, dz = size.Z / n;
        var pixels = new byte[n * n * 4];
        Jobs.ParallelFor(0, n, z =>
        {
            float At(int x, int y) => heights[Math.Clamp(y, 0, n - 1) * n + Math.Clamp(x, 0, n - 1)];
            for (var x = 0; x < n; x++)
            {
                var normal = Vector3.Normalize(new Vector3((At(x - 1, z) - At(x + 1, z)) / (2 * dx), 1, (At(x, z - 1) - At(x, z + 1)) / (2 * dz)));
                var here = At(x, z);
                float near = (At(x - 2, z) + At(x + 2, z) + At(x, z - 2) + At(x, z + 2)) / 4 - here, wide = (At(x - 9, z) + At(x + 9, z) + At(x, z - 9) + At(x, z + 9)) / 4 - here;
                var i = (z * n + x) * 4;
                pixels[i] = Byte(normal.X * .5f + .5f);
                pixels[i + 1] = Byte(normal.Z * .5f + .5f);
                pixels[i + 2] = Byte(.5f - near / (dx * 4) - wide / (dx * 18));
                pixels[i + 3] = 255;
            }
        });
        return pixels;
    }

    /// <summary>Fills one of the RichGround shader's settings from a terrain. False for a name that is not this shader's own.</summary>
    public static bool Setting(Terrain terrain, string name, ref Vector4 value, ref string? texture)
    {
        switch (name)
        {
            case "GroundColour": texture = terrain.RichMaps.Colour; return true;
            case "GroundRelief": texture = terrain.RichMaps.Relief; return true;
            case "LandShade": texture = terrain.RichMaps.Land; return true;
            case "LandForm": texture = terrain.RichMaps.Form; return true;
            case "SheetRows": value = new(Rows(terrain)); return true;
            case "MeadowMask": value = new(Mask(terrain, l => l.IsMeadow)); return true;
            case "RockMask": value = new(Mask(terrain, l => l.IsRock)); return true;
            default:
                if (name.StartsWith("Mean", StringComparison.Ordinal) && int.TryParse(name.AsSpan(4), out var which) && which is >= 1 and <= Layers) { value = terrain.RichMaps.Mean(which - 1); return true; }
                return false;
        }
    }

    static int Mask(Terrain terrain, Func<TerrainLayer, bool> which) => terrain.Layers.Take(Layers).Select((l, i) => which(l) ? 1 << i : 0).Sum();
}
