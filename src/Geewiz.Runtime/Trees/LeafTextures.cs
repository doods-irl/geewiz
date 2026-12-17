using System.Numerics;

namespace Geewiz;

/// <summary>
/// The pictures that cards of leaves are cut from, drawn by the engine (nothing to import): a twig of broad leaves and a spray of needles. A card is a flat quad whose picture is a
/// whole cluster of leaves on a see-through background; the Leaves shader throws away the see-through parts (and so do the sun's shadows, so the ground gets dappled light).
/// The foot of the twig is at the top of the picture, where V is 0 (textures here start at their top row), and the brightness runs from about 0.8 at the foot to 1.2 at the
/// tips so the colour setting stays the average colour.
/// </summary>
public static class LeafTextures
{
    /// <summary>The pictures for ground cover (see <see cref="GroundCover"/>): one fern frond (grey, tinted by the shader) and a scatter of fallen leaves in browns, ochres and oranges (coloured).</summary>
    public const string FernKey = "generated:fern-1", LitterKey = "generated:leaf-litter-2", CloverKey = "generated:clover-2";

    public static string EnsureGrass()
    {
        const string key = "generated:meadow-1";
        if (Textures.Load(key)!=null) return key;
        var pixels=new byte[Size*Size*4];
        var rng=new RandomStream(4892);
        for(int i=0;i<160;i++)
        {
            float x=rng.Range(.19f,.81f), lean=rng.Range(-.14f,.14f)+.16f*(x-.5f);
            float h=rng.Range(.36f,.98f), tone=rng.Range(.66f,1);
            Vector2 Point(float t) => new(x+lean*t*t,h*t);
            for(int j=0;j<6;j++)
                DrawLine(pixels,Point(j/6f),Point((j+1)/6f),.013f-.0016f*j,tone*(.58f+.084f*j));
        }
        for(int i=0;i<pixels.Length;i+=4)
            if(pixels[i+3]==0) pixels[i]=pixels[i+1]=pixels[i+2]=185;
        Textures.AddEmbedded(key,new Texture("Grass fan",Size,Size,pixels));
        return key;
    }

    public static string EnsureClover()
    {
        if (Textures.Load(CloverKey) is null) Textures.AddEmbedded(CloverKey, Clover());
        return CloverKey;
    }

    /// <summary>Clover and other low weeds: three-lobed leaves on thin stalks, scattered over the card (grey, tinted green by the shader).</summary>
    public static Texture Clover()
    {
        var pixels = new byte[Size * Size * 4];
        var random = new RandomStream(97531);
        for (var i = 0; i < 34; i++)
        {
            var at = new Vector2(random.Range(0.08f, 0.92f), random.Range(0.08f, 0.92f));
            var turn = random.Range(0, MathF.Tau);
            var reach = random.Range(0.04f, 0.075f);
            var tone = random.Range(0.8f, 1.15f);
            var stalkEnd = at + new Vector2(MathF.Cos(turn), MathF.Sin(turn)) * reach * 1.6f;
            DrawLine(pixels, at, stalkEnd, 0.008f, 0.5f);
            for (var lobe = 0; lobe < 3; lobe++)
            {
                var angle = turn + lobe * MathF.Tau / 3;
                var centre = stalkEnd + new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * reach * 0.8f;
                DrawDisc(pixels, centre, reach, tone * (0.9f + 0.2f * lobe / 2f));
            }
        }
        return new Texture("clover", Size, Size, pixels);
    }

    static void DrawDisc(byte[] pixels, Vector2 centre, float radius, float tone)
    {
        var reach = (int)(radius * Size) + 2;
        var (cx, cy) = ((int)(centre.X * Size), (int)(centre.Y * Size));
        for (var y = cy - reach; y <= cy + reach; y++)
            for (var x = cx - reach; x <= cx + reach; x++)
            {
                var d = new Vector2((x + 0.5f) / Size, (y + 0.5f) / Size) - centre;
                var r = d.Length() / radius;
                if (r > 1) continue;
                Put(pixels, x, y, tone * MathF.Max(1.05f - 0.3f * r * r, 0.7f));
            }
    }

    public static string EnsureFern()
    {
        if (Textures.Load(FernKey) is null) Textures.AddEmbedded(FernKey, Fern());
        return FernKey;
    }

    public static string EnsureLitter()
    {
        if (Textures.Load(LitterKey) is null) Textures.AddEmbedded(LitterKey, Litter());
        return LitterKey;
    }

    /// <summary>One fern frond growing from the top edge of the picture: a curving rib with narrow leaflets in pairs, long in the middle and short at both ends.</summary>
    public static Texture Fern()
    {
        var pixels = new byte[Size * Size * 4];
        var random = new RandomStream(777);
        Vector2 Rib(float s) => new(0.5f + 0.1f * MathF.Sin(s * 2.6f) * s, 0.01f + s * 0.97f);
        DrawLine(pixels, Rib(0), Rib(1), 0.018f, 0.55f);
        const int pairs = 20;
        for (var i = 1; i <= pairs; i++)
        {
            var s = 0.04f + 0.94f * i / pairs;
            var length = 0.36f * MathF.Sin(MathF.PI * MathF.Pow(s, 0.8f)) + 0.05f;
            foreach (var side in new[] { -1f, 1f })
            {
                var at = Rib(s);
                var angle = side * random.Range(1.05f, 1.35f) * (1.2f - 0.4f * s);           // nearly across the rib, turning towards the tip further up
                var direction = new Vector2(MathF.Sin(angle), MathF.Cos(angle));
                DrawLeaf(pixels, at, direction, length * random.Range(0.85f, 1.1f), length * 0.2f, random.Range(0.85f, 1.15f) * (0.85f + 0.3f * s));
            }
        }
        DrawLeaf(pixels, Rib(0.96f), Vector2.UnitY, 0.07f, 0.03f, 1.1f);
        return new Texture("fern", Size, Size, pixels);
    }

    /// <summary>Fallen leaves and a few twigs lying every which way, on a transparent background: for flat cards on the ground.</summary>
    public static Texture Litter()
    {
        var pixels = new byte[Size * Size * 4];
        var random = new RandomStream(2468);
        Vector3[] palette = [new(0.34f, 0.22f, 0.1f), new(0.46f, 0.32f, 0.12f), new(0.52f, 0.3f, 0.1f), new(0.3f, 0.25f, 0.1f), new(0.4f, 0.17f, 0.08f), new(0.42f, 0.4f, 0.16f)];
        for (var i = 0; i < 5; i++)
        {
            var at = new Vector2(random.Range(0.1f, 0.9f), random.Range(0.1f, 0.9f));
            var angle = random.Range(0, MathF.Tau);
            DrawLine(pixels, at, at + new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * random.Range(0.1f, 0.2f), 0.014f, 0.3f, new Vector3(0.28f, 0.2f, 0.12f));
        }
        for (var i = 0; i < 58; i++)
        {
            var at = new Vector2(random.Range(0.04f, 0.96f), random.Range(0.04f, 0.96f));
            var angle = random.Range(0, MathF.Tau);
            var length = random.Range(0.1f, 0.19f);
            DrawLeaf(pixels, at, new Vector2(MathF.Cos(angle), MathF.Sin(angle)), length, length * random.Range(0.5f, 0.7f), random.Range(0.8f, 1.15f), palette[random.Int(palette.Length)]);
        }
        return new Texture("leaf litter", Size, Size, pixels);
    }

    public const string ClusterKey = "generated:leaf-cluster-3", SprayKey = "generated:needle-spray-3";
    const int Size = 256;

    /// <summary>The key of the picture for a kind of leaf card, drawn and registered if it isn't yet (it is looked at every time a tree grows: it comes back if the textures were cleared).</summary>
    public static string Ensure(LeafKind kind)
    {
        var key = kind == LeafKind.Spray ? SprayKey : ClusterKey;
        if (Textures.Load(key) is null) Textures.AddEmbedded(key, kind == LeafKind.Spray ? Spray() : Cluster());
        return key;
    }

    /// <summary>A twig with leaves alternating up it, growing smaller towards the tip.</summary>
    public static Texture Cluster()
    {
        var pixels = new byte[Size * Size * 4];
        var random = new RandomStream(1234);
        // Card space: x 0..1 across, y 0..1 from the foot (the top row of the picture) to the tip.
        Vector2 Stem(float s) => new(0.5f + 0.04f * MathF.Sin(s * 3.1f), 0.02f + s * 0.9f);
        DrawLine(pixels, Stem(0), Stem(1), 0.014f, 0.55f);
        const int pairs = 12;
        for (var i = 0; i < pairs; i++)
        {
            var s = 0.16f + 0.74f * i / (pairs - 1f);
            foreach (var side in new[] { -1f, 1f })
            {
                var at = Stem(s + (side > 0 ? 0.03f : 0));
                var length = 0.3f * (1.05f - 0.4f * s) * random.Range(0.85f, 1.1f);
                var angle = side * random.Range(0.75f, 1.05f);                    // off the stem's direction (which is up the card, +y)
                var direction = new Vector2(MathF.Sin(angle), MathF.Cos(angle));
                DrawLeaf(pixels, at, direction, length, length * 0.66f, random.Range(0.82f, 1.12f) * (0.9f + 0.2f * s));
            }
        }
        DrawLeaf(pixels, Stem(0.9f), Vector2.UnitY, 0.26f, 0.17f, 1.12f);       // the leaf at the tip
        return new Texture("leaf cluster", Size, Size, pixels);
    }

    /// <summary>A spray of staggered shoots, each with its own fan of needles.</summary>
    public static Texture Spray()
    {
        var pixels = new byte[Size * Size * 4];
        var random = new RandomStream(4321);
        Vector2 Stem(float s) => new(.5f + .017f*s*MathF.Sin(s*5),.02f+s*.92f);
        for (int i=0;i<24;i++)
        {
            float s = i/24f;
            DrawLine(pixels,Stem(s),Stem(s+1/24f),.023f-.016f*s,.48f+.36f*s);
            float angle = (i%2==0 ? 1 : -1)*random.Range(.65f,1.25f);
            float reach = Math.Min(.405f-.18f*s,.94f-.88f*s)*random.Range(.75f,1.02f);
            Vector2 shoot = new(MathF.Sin(angle),MathF.Cos(angle));
            var start = Stem(s+.014f);
            DrawLine(pixels,start,start+shoot*reach,.012f,.61f);
            float tone = random.Range(.76f,1.09f);
            for (int k=0;k<48;k++)
            {
                float t = (k+random.Value())/48;
                float turn = angle + (k%2==0 ? 1 : -1)*random.Range(.32f,1.24f)*(1-.48f*t);
                var at = start+shoot*(reach*t);
                var length = random.Range(.045f,.097f)*(1-.43f*t);
                var tip = at+new Vector2(MathF.Sin(turn),MathF.Cos(turn))*length;
                DrawLine(pixels,at,tip,.005f,tone*random.Range(.75f,1.24f)*(.87f+.24f*t));
            }
        }
        return new Texture("needle spray", Size, Size, pixels);
    }

    static void Put(byte[] pixels, int x, int y, float brightness, Vector3? colour = null)
    {
        if ((uint)x >= Size || (uint)y >= Size) return;
        var c = (colour ?? Vector3.One) * brightness;
        var i = (y * Size + x) * 4;
        (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]) = ((byte)Math.Clamp((int)(c.X * 255), 0, 255), (byte)Math.Clamp((int)(c.Y * 255), 0, 255), (byte)Math.Clamp((int)(c.Z * 255), 0, 255), 255);
    }

    /// <summary>A leaf: pointed at both ends, widest 40% of the way out, a lighter rib down the middle and brighter towards the tip.</summary>
    static void DrawLeaf(byte[] pixels, Vector2 at, Vector2 direction, float length, float width, float tone, Vector3? colour = null)
    {
        var normal = new Vector2(-direction.Y, direction.X);
        var reach = (int)((length + width) * Size) + 2;
        var (cx, cy) = ((int)(at.X * Size), (int)(at.Y * Size));
        for (var y = cy - reach; y <= cy + reach; y++)
            for (var x = cx - reach; x <= cx + reach; x++)
            {
                var p = new Vector2((x + 0.5f) / Size, (y + 0.5f) / Size) - at;
                var u = Vector2.Dot(p, direction) / length;
                if (u < 0 || u > 1) continue;
                var half = width * 0.5f * MathF.Sin(MathF.PI * MathF.Pow(u, 0.62f));
                var across = Vector2.Dot(p, normal);
                if (MathF.Abs(across) > half) continue;
                var rib = MathF.Abs(across) < 0.006f ? 0.14f : 0;
                var edge = 1 - 0.12f * MathF.Abs(across) / MathF.Max(half, 1e-4f);
                Put(pixels, x, y, tone * (0.8f + 0.4f * MathF.Pow(u, 0.8f)) * edge + rib, colour);
            }
    }

    static void DrawLine(byte[] pixels, Vector2 a, Vector2 b, float width, float tone, Vector3? colour = null)
    {
        var steps = (int)(Vector2.Distance(a, b) * Size * 2) + 1;
        var radius = Math.Max(1, (int)(width * Size * 0.5f + 0.5f));
        for (var i = 0; i <= steps; i++)
        {
            var p = Vector2.Lerp(a, b, i / (float)steps) * Size;
            for (var dy = -radius + 1; dy < radius; dy++)
                for (var dx = -radius + 1; dx < radius; dx++)
                    Put(pixels, (int)p.X + dx, (int)p.Y + dy, tone, colour);
        }
    }
}
