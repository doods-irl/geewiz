using System.Numerics;
using System.Runtime.CompilerServices;

namespace Geewiz;

/// <summary>What a spot or point light's beam is shaped by, as if a cut-out stood in front of it.</summary>
public enum LightPicture
{
    /// <summary>Nothing: a plain light.</summary>
    None,
    /// <summary>A window with four panes.</summary>
    Window,
    /// <summary>The slats of a blind.</summary>
    Blinds,
    /// <summary>Light through leaves.</summary>
    Leaves,
    /// <summary>A grating.</summary>
    Grille,
    /// <summary>The uneven rings of a torch's mirror.</summary>
    Torch,
    /// <summary>Small stars, for a night light.</summary>
    Stars,
    /// <summary>The bright net that rippling water throws.</summary>
    Ripples,
    /// <summary>An image of your own.</summary>
    Custom,
}

/// <summary>The built-in <see cref="LightPicture"/>s, drawn once when first used, and what the renderer needs to know of any.</summary>
public static class LightPictures
{
    const int Size = 256;
    static readonly Dictionary<LightPicture, Texture> Made = [];
    static readonly ConditionalWeakTable<Texture, StrongBox<(int Version, Vector3 Average)>> Averages = new();

    /// <summary>Stands in where no light has a picture.</summary>
    public static Texture Blank { get; } = new("No light picture", 1, 1, [255, 255, 255, 255]);

    /// <summary>What a light shines through, or null for a plain one (or an image that isn't there).</summary>
    public static Texture? Of(ILightSource light) => light.Kind is not (LightType.Spot or LightType.Point) ? null : light.Picture switch
    {
        LightPicture.None => null,
        LightPicture.Custom => string.IsNullOrEmpty(light.PictureFile) ? null : Textures.Load(light.PictureFile),
        var made => Of(made),
    };

    public static Texture Of(LightPicture picture)
    {
        lock (Made)
        {
            if (Made.TryGetValue(picture, out var made)) return made;
            var pixels = new byte[Size * Size * 4];
            for (var y = 0; y < Size; y++)
                for (var x = 0; x < Size; x++)
                {
                    // Four looks at each pixel, so that edges are smooth.
                    var sum = 0f;
                    for (var i = 0; i < 4; i++) sum += Math.Clamp(At(picture, new((x + 0.25f + i % 2 * 0.5f) / Size * 2 - 1, (y + 0.25f + i / 2 * 0.5f) / Size * 2 - 1)), 0, 1);
                    var o = (y * Size + x) * 4;
                    pixels[o] = pixels[o + 1] = pixels[o + 2] = (byte)(MathF.Sqrt(sum / 4) * 255 + 0.5f);      // (the shader squares it again)
                    pixels[o + 3] = 255;
                }
            return Made[picture] = new Texture($"Light {picture}", Size, Size, pixels);
        }
    }

    /// <summary>How much of a light gets through a picture, all in all: for what is lit too roughly to see the picture (light probes).</summary>
    public static Vector3 Average(Texture picture)
    {
        var kept = Averages.GetValue(picture, static _ => new((-1, default)));
        lock (kept)
        {
            if (kept.Value.Version == picture.Version && picture.Pixels.Length > 0) return kept.Value.Average;
            var sum = Vector3.Zero;
            var count = Math.Max(picture.Pixels.Length / 4, 1);
            var step = Math.Max(1, count / 65536);
            var looked = 0;
            for (var i = 0; i < picture.Pixels.Length / 4; i += step, looked++)
            {
                var c = new Vector3(picture.Pixels[i * 4], picture.Pixels[i * 4 + 1], picture.Pixels[i * 4 + 2]) * (picture.Pixels[i * 4 + 3] / (255f * 255f));
                sum += c * c;
            }
            kept.Value = (picture.Version, sum / Math.Max(looked, 1));
            return kept.Value.Average;
        }
    }

    internal const string ShaderCode = """
        uniform sampler2D uLightPictures;
        // The light that comes through the picture in front of a lamp. at: where it is in the sheet (corner and size; size 0: no picture). p: from the lamp to the point. reach: half a spot's width a metre away, 0 for a
        // lamp that shines all round. detail: how big what is being lit is on the screen, in metres.
        vec3 GwThroughPicture(vec4 at, vec3 p, vec3 right, vec3 up, vec3 back, float reach, float blur, float detail)
        {
            if (at.z <= 0.0) return vec3(1.0);
            vec3 q = vec3(dot(p, right), dot(p, up), -dot(p, back));
            vec2 uv;
            float across;           // how wide the whole picture is there
            if (reach > 0.0)
            {
                if (q.z <= 1e-4) return vec3(0.0);
                across = 2.0 * reach * q.z;
                uv = vec2(0.5 + q.x / across, 0.5 - q.y / across);
                if (any(lessThan(uv, vec2(0.0))) || any(greaterThan(uv, vec2(1.0)))) return vec3(0.0);
            }
            else
            {
                float d = max(length(q), 1e-4);
                across = 6.2832 * d;
                uv = vec2(0.5 + atan(q.x, q.z) / 6.283186, acos(clamp(q.y / d, -1.0, 1.0)) / 3.141593);
            }
            float level = clamp(max(log2(max(detail * 496.0 / across, 1e-3)), blur * 4.0), 0.0, 4.0);
            // What is blurred reaches further round than the picture's border in the sheet: kept inside it.
            vec2 edge = vec2(max(exp2(ceil(level)) - 8.0, 0.0) / 496.0);
            vec2 aside = vec2(blur > 0.0 ? 0.5 * exp2(level) / 496.0 : 0.0);
            vec3 c = vec3(0.0);
            for (int i = 0; i < 4; i++)
            {
                vec2 to = uv + aside * vec2(i % 2 == 0 ? -1.0 : 1.0, i < 2 ? -1.0 : 1.0);
                c += textureLod(uLightPictures, at.xy + clamp(to, edge, 1.0 - edge) * at.zw, level).rgb;
                if (blur <= 0.0) { c *= 4.0; break; }
            }
            c *= 0.25;
            return c * c;
        }
        """;

    // ---------------------------------------------------------------- the built-in ones, -1 to 1 each way, +Y down

    static float Step(float from, float to, float x)
    {
        var t = Math.Clamp((x - from) / (to - from), 0, 1);
        return t * t * (3 - 2 * t);
    }

    static float Hash(int x, int y, int more = 0) => Hashing.Hash01(x, y, more, 77);

    static float At(LightPicture picture, Vector2 p)
    {
        var r = p.Length();
        switch (picture)
        {
            case LightPicture.Window:
            {
                var (x, y) = (MathF.Abs(p.X), MathF.Abs(p.Y));
                return x < 0.5f && y < 0.66f && x > 0.035f && MathF.Abs(p.Y + 0.12f) > 0.035f ? 1 : 0;
            }
            case LightPicture.Blinds:
                return MathF.Abs(p.X) < 0.66f && MathF.Abs(p.Y) < 0.7f && MathF.Abs(MathF.Abs(p.X) - 0.36f) > 0.008f ? Step(0.42f, 0.5f, MathF.Abs((p.Y * 6.5f + 100) % 1 - 0.5f) * -1 + 0.8f) : 0;
            case LightPicture.Leaves:
            {
                // Sprays of leaves laid over each other: dark where any of them is, dimmer light through a single one.
                var through = 1f;
                for (var layer = 0; layer < 3; layer++)
                {
                    var q = p * (3.1f + layer * 0.9f) + new Vector2(layer * 7.7f, layer * 3.3f);
                    var (cx, cy) = ((int)MathF.Floor(q.X), (int)MathF.Floor(q.Y));
                    for (var dy = -1; dy <= 1; dy++)
                        for (var dx = -1; dx <= 1; dx++)
                        {
                            var (x, y) = (cx + dx, cy + dy);
                            if (Hash(x, y, layer) < 0.28f) continue;
                            var at = q - new Vector2(x + 0.2f + 0.6f * Hash(x, y, 10 + layer), y + 0.2f + 0.6f * Hash(x, y, 20 + layer));
                            var angle = Hash(x, y, 30 + layer) * MathF.Tau;
                            var (sin, cos) = MathF.SinCos(angle);
                            var (along, across) = (at.X * cos + at.Y * sin, at.Y * cos - at.X * sin);
                            var length = 0.42f + 0.3f * Hash(x, y, 40 + layer);
                            var width = length * 0.36f * (1 - along * along / (length * length)) * (1 - 0.35f * along / length);
                            if (MathF.Abs(along) < length) through *= 1 - 0.82f * (1 - Step(width - 0.05f, width + 0.02f, MathF.Abs(across)));
                        }
                }
                return through;
            }
            case LightPicture.Grille:
                return MathF.Abs((p.X * 4 + 100.5f) % 1 - 0.5f) < 0.36f && MathF.Abs((p.Y * 4 + 100.5f) % 1 - 0.5f) < 0.36f ? 1 : 0;
            case LightPicture.Torch:
            {
                var middle = MathF.Exp(-r * r * 22);
                var rings = 0.32f + 0.12f * MathF.Sin(r * 26) + 0.06f * MathF.Sin(r * 61 + 1);
                return MathF.Max(middle, rings * (1 - Step(0.82f, 0.98f, r)) + 0.35f * Step(0.7f, 0.8f, r) * (1 - Step(0.84f, 0.92f, r)));
            }
            case LightPicture.Stars:
            {
                var q = p * 5;
                var (x, y) = ((int)MathF.Floor(q.X), (int)MathF.Floor(q.Y));
                if (Hash(x, y, 1) < 0.35f) return 0;
                var size = 0.14f + 0.16f * Hash(x, y, 2);
                var at = q - new Vector2(x + 0.3f + 0.4f * Hash(x, y, 3), y + 0.3f + 0.4f * Hash(x, y, 4));
                var turn = MathF.Atan2(at.X, -at.Y) + Hash(x, y, 5);
                var fifth = MathF.Abs((turn / MathF.Tau * 5 + 100) % 1 - 0.5f) * 2;       // 1 at a point, 0 between two
                return at.Length() < size * float.Lerp(0.42f, 1, fifth * fifth) ? 1 : 0;
            }
            case LightPicture.Ripples:
            {
                // The edges between the cells of scattered points, bent: bright lines that meet in brighter knots.
                var q = p * 3.4f + new Vector2(MathF.Sin(p.Y * 5.1f), MathF.Sin(p.X * 4.3f + 1)) * 0.28f;
                var (cx, cy) = ((int)MathF.Floor(q.X), (int)MathF.Floor(q.Y));
                float first = 9, second = 9;
                for (var dy = -2; dy <= 2; dy++)
                    for (var dx = -2; dx <= 2; dx++)
                    {
                        var d = Vector2.Distance(q, new(cx + dx + Hash(cx + dx, cy + dy, 6), cy + dy + Hash(cx + dx, cy + dy, 7)));
                        if (d < first) (first, second) = (d, first); else if (d < second) second = d;
                    }
                return 0.12f + MathF.Pow(1 - Math.Clamp((second - first) * 1.6f, 0, 1), 5) * 0.95f;
            }
            default: return 1;
        }
    }
}
