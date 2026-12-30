using System.Globalization;
using System.Numerics;
using System.Reflection;
using System.Text.RegularExpressions;

namespace Geewiz;

/// <summary>
/// Paints the two sides of cards into images, from their <see cref="CardInfo"/> and <see cref="CardDesign"/>. Each different face is painted once and shared by every card that shows it.
/// </summary>
public static partial class CardFaces
{
    const int Tall = 716, Most = 300;
    /// <summary>Marks an image in a renderer's settings as one painted here: it is made again when needed, so it isn't saved with the scene.</summary>
    internal const string Prefix = "card:";

    static readonly LinkedList<string> Recent = new();
    static readonly Dictionary<string, LinkedListNode<string>> Made = new(StringComparer.Ordinal);
    static readonly object Gate = new();

    /// <summary>The front of a card (its <paramref name="text"/> with values filled in), as the name of an image for a shader's texture setting.</summary>
    public static string Front(CardInfo info, CardDesign design, int cost, string text)
    {
        var key = new HashCode();
        key.Add(design.LookKey()); key.Add(info.Title); key.Add(cost); key.Add(info.Kind); key.Add(text); key.Add(info.Color); key.Add(info.Rarity); key.Add(info.LeftNumber); key.Add(info.RightNumber);
        key.Add(info.Picture.Length > 0 && !design.FullPicture);
        return Get($"{Prefix}front:{info.Title}:{key.ToHashCode():x8}", () => PaintFront(info, design, cost, text));
    }

    /// <summary>The picture seen through the front's window: the card's own, or a pattern made up from its name.</summary>
    public static string Picture(CardInfo info) => info.Picture.Length > 0 && Textures.Load(info.Picture) is not null ? info.Picture
        : Get($"{Prefix}art:{info.Title}:{HashCode.Combine(info.Title, info.Color):x8}", () => PaintEmblem(info));

    public static string Back(CardDesign design) => design.BackPicture.Length > 0 && Textures.Load(design.BackPicture) is not null ? design.BackPicture
        : Get($"{Prefix}back:{design.LookKey():x8}", () => PaintBack(design));

    /// <summary>Where the picture shows on the front, as shares of it: left, top, width, height.</summary>
    public static Vector4 Window(CardDesign design) => design.FullPicture ? new(0, 0, 1, 1) : design.ShowText ? new(.075f, .125f, .85f, .40f) : new(.075f, .125f, .85f, .78f);

    static string Get(string name, Func<Texture> paint)
    {
        lock (Gate)
        {
            if (Made.TryGetValue(name, out var at)) { Recent.Remove(at); Recent.AddFirst(at); return name; }
        }
        var image = paint();
        lock (Gate)
        {
            if (Made.ContainsKey(name)) return name;
            Textures.AddEmbedded(name, image);
            Made[name] = Recent.AddFirst(name);
            while (Recent.Count > Most && Recent.Last is { } old) { Recent.RemoveLast(); Made.Remove(old.Value); Textures.RemoveEmbedded(old.Value); }
        }
        return name;
    }

    /// <summary>A card's rules with each {Field} replaced by that field's value (from the card itself, or its class).</summary>
    public static string Fill(CardInfo info, IReadOnlyDictionary<string, string>? own = null)
    {
        if (info.Text.Length == 0 && info.Effects.Count > 0)
            return string.Join('\n', info.Words().Select(w => w.Effect.Say(own is not null && own.TryGetValue(w.Word, out var now) ? now : null))) + (info.Exhausts ? "\n<i>Exhaust.</i>" : "");
        if (!info.Text.Contains('{')) return info.Text;
        return Braces().Replace(info.Text, m =>
        {
            var name = m.Groups[1].Value;
            if (own is not null && own.TryGetValue(name, out var mine)) return mine;
            const BindingFlags Any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.IgnoreCase;
            var value = info.GetType().GetField(name, Any)?.GetValue(info) ?? info.GetType().GetProperty(name, Any)?.GetValue(info);
            if (value is null) foreach (var (effect, word) in info.Words()) if (word.Equals(name, StringComparison.OrdinalIgnoreCase)) value = effect.Amount;
            return value is null ? m.Value : Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
        });
    }

    [GeneratedRegex(@"\{(\w+)\}")] private static partial Regex Braces();

    // ---------------------------------------------------------------- painting

    static (Canvas2 Canvas, float W, float H) Sheet(CardDesign design)
    {
        var wide = Math.Clamp((int)(Tall * design.Width / MathF.Max(design.Height, .001f)), 64, 1400);
        return (new Canvas2(wide, Tall), wide, Tall);
    }

    static Vector4 Shade(Vector4 c, float by) => by <= 1 ? new(c.X * by, c.Y * by, c.Z * by, c.W) : Vector4.Lerp(c, new(1, 1, 1, c.W), by - 1);

    static Texture PaintFront(CardInfo info, CardDesign design, int cost, string text)
    {
        var (c, w, h) = Sheet(design);
        var look = new TextLook { Font = design.Font.Length > 0 ? design.Font : null, Bold = true };
        var window = Window(design);
        Vector2 a = new(window.X * w, window.Y * h), b = new((window.X + window.Z) * w, (window.Y + window.W) * h);
        var tone = info.Color with { W = 1 };
        var metal = info.Rarity switch { CardRarity.Uncommon => new Vector4(.72f, .78f, .86f, 1), CardRarity.Rare => new(.93f, .76f, .33f, 1), CardRarity.Legendary => new(1f, .55f, .24f, 1), _ => new(.55f, .52f, .48f, 1) };
        if (!design.FullPicture)
        {
            c.Gradient(Vector2.Zero, new(w, h), Shade(tone, .62f), Shade(tone, .26f), 0);
            c.Grain(.05f, 7);
            c.RectOutline(new(w * .022f), new(w * .978f, h - w * .022f), metal, w * .055f, w * .010f);
            c.Rect(a - new Vector2(w * .014f), b + new Vector2(w * .014f), metal, w * .03f);
            c.Rect(a - new Vector2(w * .006f), b + new Vector2(w * .006f), Shade(tone, .12f), w * .024f);
        }
        if (design.Frame.Length > 0 && Textures.Load(design.Frame) is { } frame) { c.Clear(); c.Image(frame, Vector2.Zero, new(w, h)); }
        else if (!design.FullPicture) c.Cut(a, b, w * .02f);
        else c.Clear();

        if (design.ShowTitle)
        {
            Vector2 from = new(w * .06f, h * .03f), to = new(w * .94f, h * .105f);
            if (design.Frame.Length == 0) { c.Rect(from, to, metal, h * .03f); c.Gradient(from + new Vector2(w * .007f), to - new Vector2(w * .007f), Shade(design.Paper, 1.2f), Shade(design.Paper, .84f), h * .026f); }
            c.Write(info.Title, h * .052f * design.TextSize, design.Ink, from + new Vector2(design.ShowCost ? w * .13f : w * .03f, 0), to - new Vector2(w * .03f, 0), look, shrink: true);
        }
        if (info.Kind.Length > 0 && design.ShowText)
        {
            var mid = b.Y + h * .012f;
            Vector2 from = new(w * .24f, mid - h * .022f), to = new(w * .76f, mid + h * .028f);
            if (design.Frame.Length == 0) { c.Rect(from, to, metal, h * .025f); c.Rect(from + new Vector2(w * .006f), to - new Vector2(w * .006f), Shade(tone, .4f), h * .022f); }
            c.Write(info.Kind, h * .029f * design.TextSize, new(1, 1, 1, 1), from, to, look, shrink: true);
        }
        if (design.ShowText)
        {
            Vector2 from = new(w * .065f, design.FullPicture ? h * .62f : b.Y + h * .052f), to = new(w * .935f, h * .945f);
            if (design.Frame.Length == 0)
            {
                c.Rect(from, to, metal with { W = design.FullPicture ? .8f : 1 }, w * .03f);
                c.Gradient(from + new Vector2(w * .007f), to - new Vector2(w * .007f), Shade(design.Paper, 1.08f) with { W = design.FullPicture ? .86f : 1 }, Shade(design.Paper, .88f) with { W = design.FullPicture ? .86f : 1 }, w * .025f);
            }
            c.Write(text, h * .054f * design.TextSize, design.Ink, from + new Vector2(w * .04f, h * .012f), to - new Vector2(w * .04f, h * .012f), look with { Bold = false }, wrap: true, shrink: true);
        }
        if (design.ShowCost) Gem(new(w * .115f, h * .067f), w * .095f, cost.ToString(CultureInfo.InvariantCulture), new(.16f, .42f, .82f, 1));
        if (info.LeftNumber.Length > 0) Gem(new(w * .13f, h * .925f), w * .085f, info.LeftNumber, new(.80f, .50f, .12f, 1));
        if (info.RightNumber.Length > 0) Gem(new(w * .87f, h * .925f), w * .085f, info.RightNumber, new(.72f, .14f, .16f, 1));
        return c.ToTexture("Card front");

        void Gem(Vector2 at, float r, string label, Vector4 color)
        {
            c.Disc(at + new Vector2(0, r * .08f), r * 1.12f, new(0, 0, 0, .35f), r * .2f);
            c.Disc(at, r * 1.06f, metal, 1);
            c.Ball(at, r * .92f, color);
            c.Write(label, r * 1.35f, new(1, 1, 1, 1), at - new Vector2(r), at + new Vector2(r), look with { Outline = r * .07f, OutlineColor = Shade(color, .25f) }, shrink: true);
        }
    }

    static Texture PaintBack(CardDesign design)
    {
        var (c, w, h) = Sheet(design);
        var (ground, line) = (design.BackColor with { W = 1 }, design.BackAccent with { W = 1 });
        c.Gradient(Vector2.Zero, new(w, h), Shade(ground, 1.12f), Shade(ground, .62f), 0);
        var middle = new Vector2(w, h) / 2;
        if (design.Pattern != CardBackPattern.Plain)
            c.Each((x, y, was) =>
            {
                var p = new Vector2(x, y) - middle;
                var on = design.Pattern switch
                {
                    CardBackPattern.Diamonds => Diamonds(p / (w * .085f)),
                    CardBackPattern.Rays => .5f + .5f * MathF.Sin(MathF.Atan2(p.Y, p.X) * 24 + p.Length() / w * 9),
                    _ => .5f + .5f * MathF.Cos(p.Length() / (w * .035f)),
                };
                return Vector4.Lerp(was, line, Math.Clamp(on, 0, 1) * .30f);
            });
        c.RectOutline(new(w * .05f), new(w * .95f, h - w * .05f), line, w * .05f, w * .012f);
        c.RectOutline(new(w * .08f), new(w * .92f, h - w * .08f), line with { W = .7f }, w * .035f, w * .004f);
        c.Disc(middle, w * .235f, line, 1);
        c.Disc(middle, w * .222f, Shade(ground, .7f), 1);
        for (var i = 0; i < 8; i++)
        {
            var (s, k) = MathF.SinCos(i * MathF.PI / 4);
            var tip = middle + new Vector2(k, s) * w * (i % 2 == 0 ? .20f : .13f);
            var side = new Vector2(-s, k) * w * .032f;
            c.Triangle(tip, middle + side, middle - side, i % 2 == 0 ? line : Shade(line, .72f));
        }
        c.Ball(middle, w * .04f, line);
        c.Grain(.03f, 3);
        return c.ToTexture("Card back");

        static float Diamonds(Vector2 p)
        {
            var u = MathF.Abs(Fold(p.X + p.Y * .7f) - .5f) * 2;
            var v = MathF.Abs(Fold(p.X - p.Y * .7f) - .5f) * 2;
            var edge = MathF.Min(u, v);
            return edge < .12f ? 1 : u > .72f && v > .72f ? .8f : 0;
        }
        static float Fold(float x) => x - MathF.Floor(x);
    }

    /// <summary>A picture for a card that has none: overlapping shapes in its colours, always the same for the same name.</summary>
    static Texture PaintEmblem(CardInfo info)
    {
        const int W = 480, H = 320;
        var c = new Canvas2(W, H);
        var seed = 17;
        foreach (var ch in info.Title) seed = seed * 31 + ch;
        var random = new Random(seed);
        var tone = info.Color with { W = 1 };
        c.Gradient(Vector2.Zero, new(W, H), Shade(tone, 1.35f), Shade(tone, .22f), 0);
        for (var i = 0; i < 9; i++)
        {
            var at = new Vector2(random.NextSingle() * W, random.NextSingle() * H);
            c.Disc(at, 20 + random.NextSingle() * 90, Shade(tone, .4f + random.NextSingle() * 1.2f) with { W = .25f }, 30);
        }
        var (points, middle, turn) = (3 + random.Next(6), new Vector2(W, H) / 2, random.NextSingle() * MathF.Tau);
        for (var ring = 0; ring < 3; ring++)
            for (var i = 0; i < points; i++)
            {
                var angle = turn * (ring + 1) + i * MathF.Tau / points;
                var reach = H * (.46f - ring * .12f);
                Vector2 Way(float t, float r) => middle + new Vector2(MathF.Cos(t), MathF.Sin(t)) * r;
                c.Triangle(Way(angle, reach), Way(angle + MathF.PI / points, reach * .42f), Way(angle - MathF.PI / points, reach * .42f), Shade(tone, 1.15f + ring * .25f) with { W = .55f });
            }
        c.Ball(middle, H * .09f, Shade(tone, 1.6f));
        return c.ToTexture("Card picture");
    }

    // ---------------------------------------------------------------- a small painting surface

    sealed class Canvas2(int width, int height) : IUIPainter
    {
        readonly Vector4[] _pixels = new Vector4[width * height];     // colour as shown, alpha beside it

        public bool Kerns => true;

        void Mix(int x, int y, Vector4 color, float cover)
        {
            var a = color.W * Math.Clamp(cover, 0, 1);
            if (a <= 0 || (uint)x >= width || (uint)y >= height) return;
            ref var p = ref _pixels[y * width + x];
            var alpha = a + p.W * (1 - a);
            var rgb = (new Vector3(color.X, color.Y, color.Z) * a + new Vector3(p.X, p.Y, p.Z) * p.W * (1 - a)) / MathF.Max(alpha, 1e-5f);
            p = new(rgb, alpha);
        }

        static float Edge(Vector2 at, Vector2 min, Vector2 max, float r)          // pixels outside a rounded box (below 0: inside)
        {
            var half = (max - min) / 2;
            r = MathF.Min(r, MathF.Min(half.X, half.Y));
            var q = Vector2.Abs(at - (min + max) / 2) - half + new Vector2(r);
            return Vector2.Max(q, Vector2.Zero).Length() + MathF.Min(MathF.Max(q.X, q.Y), 0) - r;
        }

        void Over(Vector2 min, Vector2 max, Action<int, int, Vector2> each)
        {
            for (var y = Math.Max((int)min.Y - 1, 0); y <= Math.Min((int)max.Y + 1, height - 1); y++)
                for (var x = Math.Max((int)min.X - 1, 0); x <= Math.Min((int)max.X + 1, width - 1); x++) each(x, y, new(x + .5f, y + .5f));
        }

        public void Clear() => Array.Clear(_pixels);
        public void Rect(Vector2 min, Vector2 max, Vector4 color, float r) => Over(min, max, (x, y, p) => Mix(x, y, color, .5f - Edge(p, min, max, r)));
        public void RectOutline(Vector2 min, Vector2 max, Vector4 color, float r, float thick) => Over(min, max, (x, y, p) => Mix(x, y, color, .5f - MathF.Abs(Edge(p, min, max, r) + thick / 2) + thick / 2));
        public void Gradient(Vector2 min, Vector2 max, Vector4 top, Vector4 bottom, float r) =>
            Over(min, max, (x, y, p) => Mix(x, y, Vector4.Lerp(top, bottom, Math.Clamp((p.Y - min.Y) / (max.Y - min.Y), 0, 1)), .5f - Edge(p, min, max, r)));
        public void Cut(Vector2 min, Vector2 max, float r) => Over(min, max, (x, y, p) => _pixels[y * width + x].W *= 1 - Math.Clamp(.5f - Edge(p, min, max, r), 0, 1));
        public void Disc(Vector2 at, float r, Vector4 color, float soft) =>
            Over(at - new Vector2(r + soft), at + new Vector2(r + soft), (x, y, p) => Mix(x, y, color, .5f - (Vector2.Distance(p, at) - r) / MathF.Max(soft, 1)));
        public void Ball(Vector2 at, float r, Vector4 color) => Over(at - new Vector2(r), at + new Vector2(r), (x, y, p) =>
        {
            var q = (p - at) / r;
            var light = .62f - q.Y * .38f + 1.1f * MathF.Exp(-(q - new Vector2(-.25f, -.45f)).LengthSquared() * 9);
            Mix(x, y, Shade(color, light), .5f - (Vector2.Distance(p, at) - r));
        });
        public void Triangle(Vector2 a, Vector2 b, Vector2 c, Vector4 color)
        {
            if ((b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X) < 0) (b, c) = (c, b);
            static float Side(Vector2 p, Vector2 a, Vector2 b) { var d = Vector2.Normalize(b - a); return (p.Y - a.Y) * d.X - (p.X - a.X) * d.Y; }
            Over(Vector2.Min(a, Vector2.Min(b, c)), Vector2.Max(a, Vector2.Max(b, c)), (x, y, p) => Mix(x, y, color, .5f + MathF.Min(Side(p, a, b), MathF.Min(Side(p, b, c), Side(p, c, a)))));
        }
        public void Each(Func<int, int, Vector4, Vector4> change)
        {
            for (var y = 0; y < height; y++) for (var x = 0; x < width; x++) _pixels[y * width + x] = change(x, y, _pixels[y * width + x]);
        }
        public void Grain(float amount, int seed)
        {
            var random = new Random(seed);
            Each((_, _, p) => { var g = 1 + (random.NextSingle() - .5f) * amount * 2; return new(p.X * g, p.Y * g, p.Z * g, p.W); });
        }
        public void Image(Texture image, Vector2 min, Vector2 max)
        {
            if (image.Floats is not null) return;
            var step = new Vector2(image.Width, image.Height) / (max - min);
            Over(min, max, (x, y, p) =>
            {
                if (p.X < min.X || p.Y < min.Y || p.X > max.X || p.Y > max.Y) return;
                int x0 = (int)((x - min.X) * step.X), y0 = (int)((y - min.Y) * step.Y), x1 = Math.Max((int)((x + 1 - min.X) * step.X), x0 + 1), y1 = Math.Max((int)((y + 1 - min.Y) * step.Y), y0 + 1);
                Vector4 sum = default;
                for (var v = y0; v < y1; v++)
                    for (var u = x0; u < x1; u++)
                    {
                        var i = (Math.Clamp(v, 0, image.Height - 1) * image.Width + Math.Clamp(u, 0, image.Width - 1)) * 4;
                        var a = image.Pixels[i + 3] / 255f;
                        sum += new Vector4(image.Pixels[i] * a / 255f, image.Pixels[i + 1] * a / 255f, image.Pixels[i + 2] * a / 255f, a);
                    }
                if (sum.W > 0) Mix(x, y, new(sum.X / sum.W, sum.Y / sum.W, sum.Z / sum.W, sum.W / ((x1 - x0) * (y1 - y0))), 1);
            });
        }

        public void Write(string markup, float size, Vector4 color, Vector2 min, Vector2 max, TextLook look, bool wrap = false, bool shrink = false)
        {
            if (string.IsNullOrWhiteSpace(markup)) return;
            var rich = RichText.Parse(markup);
            for (var i = 0; shrink && i < 14; i++)
            {
                var needs = rich.Measure(this, size, 1, wrap ? max.X - min.X : float.MaxValue, look, 1);
                if (needs.X <= max.X - min.X + 1 && needs.Y <= MathF.Max(max.Y - min.Y, size) + 1) break;
                size *= .92f;
            }
            rich.Draw(this, size, 1, color, min, max, TextAlign.Center, VerticalAlign.Middle, wrap, 0, look: look);
        }

        public void Text(Vector2 position, string text, float size, Vector4 color) => Text(position, text, size, color, default);
        public Vector2 Measure(string text, float size) => TextSetter.Measure(text, size, default);
        public Vector2 Measure(string text, float size, in TextLook look) => TextSetter.Measure(text, size, look);
        public void Text(Vector2 position, string text, float size, Vector4 color, in TextLook look)
        {
            var quads = new List<GlyphQuad>();
            TextSetter.Set(position, text, size, color, look, quads);
            foreach (var q in quads)
            {
                var page = q.Page;
                int u0 = (int)MathF.Round(q.UvMin.X * page.Width), v0 = (int)MathF.Round(q.UvMin.Y * page.Height), wide = (int)MathF.Round((q.UvMax.X - q.UvMin.X) * page.Width), high = (int)MathF.Round((q.UvMax.Y - q.UvMin.Y) * page.Height);
                int left = (int)MathF.Round(q.Min.X), top = (int)MathF.Round(q.Min.Y);
                for (var y = 0; y < high; y++)
                    for (var x = 0; x < wide; x++) Mix(left + x, top + y, q.Color, page.Pixels[((v0 + y) * page.Width + u0 + x) * 4 + 3] / 255f);
            }
        }

        public Texture ToTexture(string name)
        {
            var bytes = new byte[width * height * 4];
            for (var i = 0; i < _pixels.Length; i++)
                for (var k = 0; k < 4; k++) bytes[i * 4 + k] = (byte)Math.Clamp(_pixels[i][k] * 255 + .5f, 0, 255);
            return new Texture(name, width, height, bytes);
        }
    }
}
