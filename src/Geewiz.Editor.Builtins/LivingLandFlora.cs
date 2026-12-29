using System.Numerics;

namespace Geewiz.Editor.Builtins;

/// <summary>
/// The woods of a Living Land. The simulation says where forest, thicket and open ground are; this fills them the way they are filled in life, from the top down: a canopy whose crowns
/// meet, younger trees under and at the edges of it, then shrubs, with willows and thickets along fresh water. Each kind is an ordinary <c>.tree</c> file with leaf pictures put together
/// from scanned leaves, to open and change by hand.
/// </summary>
public static class LivingLandFlora
{
    public const string Folder = LivingLandDressing.Folder + "Trees/";
    public const string ShrubsName = "Living Land Shrubs";

    /// <summary>What part a kind plays.</summary>
    enum Role { Canopy, Understory, Shrub }

    /// <summary>
    /// A kind: its part, how tall it gets and how wide its crown is then (metres of radius), the warmth it likes (mean °C at its feet, and how far off it bears), how damp, whether it keeps to
    /// banks, how much of it there is, and its recipe at a height.
    /// </summary>
    sealed record Kind(string Name, Role Role, float Full, float Crown, float Warm, float Range, float Damp, float DampRange, float Share, bool Bank, bool Arid, Func<bool, float, TreeDefinition> Make)
    {
        /// <summary>How much it is at home in a marsh, where the others are drowned: 0 not at all.</summary>
        public float Wet { get; init; }

        /// <summary>The ages it is grown at. A tree of any height is the nearest of these made a little bigger or smaller: near enough that its leaves and twigs stay the size leaves are.</summary>
        public (string Name, float Height)[] Ages { get; } = Role == Role.Canopy
            ? [.. Growth.Select(g => (Name + " " + g.Age, MathF.Round(Full * g.Share, 1)))]
            : [(Name, Full)];
    }

    static readonly (string Age, float Share)[] Growth = [("Sapling", .11f), ("Young", .23f), ("Grown", .47f), ("Old", .92f)];

    static readonly Kind[] Kinds =
    [
        new("Oak", Role.Canopy, 25, 8, 12, 6, .5f, .3f, 1, false, false, (s, h) => Broad(h, 25, 15, .42f, "Broad", new(.62f, .66f, .56f), s, t => { (t.Reach, t.Apical, t.Foliage) = (.62f, .1f, 5200); })),
        new("Maple", Role.Canopy, 26, 6.4f, 10, 6, .5f, .3f, .9f, false, false, (s, h) => Broad(h, 26, 17, .34f, "Heart", new(.5f, .64f, .52f), s, t => { (t.Reach, t.Apical, t.Foliage) = (.46f, .25f, 5000); })),
        new("Ash", Role.Canopy, 31, 5.6f, 11, 7, .6f, .3f, .7f, false, false, (s, h) => Broad(h, 31, 20, .33f, "Broad", new(.76f, .84f, .66f), s, t => { (t.Reach, t.Apical, t.Foliage, t.BranchStart) = (.36f, .4f, 4700, .36f); })),
        new("Birch", Role.Canopy, 22, 3.8f, 6, 7, .6f, .35f, .55f, false, false, (s, h) => Broad(h, 22, 14, .15f, "Heart", new(.64f, .8f, .55f), s, t =>
        {
            (t.Reach, t.Apical, t.Foliage, t.LeafSize, t.Gravity, t.LeafDroop) = (.32f, .4f, 4600, .62f, .4f, .3f);
            t.Bark = Trees.BuiltIn("Birch")!.Bark;
            t.Bark.Properties["Color"] = [.62f, .6f, .55f, 1];
        })),
        new("Pine", Role.Canopy, 36, 5.2f, 5, 7, .4f, .4f, .9f, false, false, (s, h) => Conifer(h, 36, 23, .36f, new(.25f, .35f, .17f), new(1.12f, .86f, .7f), s, t =>
        {
            (t.BranchStart, t.Reach, t.Crown, t.Apical, t.Foliage, t.LeafSize) = (.46f, .27f, TreeCrown.Round, .72f, 3900, 1.25f);
            Aged(t, h, 36, 23);
        })),
        new("Fir", Role.Canopy, 38, 4.9f, 2.5f, 5.5f, .5f, .4f, .9f, false, false, (s, h) => Conifer(h, 38, 19, .27f, new(.21f, .33f, .17f), new(.92f, .8f, .74f), s, t => Tiers(t, h))),
        new("Willow", Role.Canopy, 18, 7.2f, 12, 9, .85f, .35f, 1.6f, true, false, (s, h) => Broad(h, 18, 11, .34f, "Willow", new(.68f, .85f, .5f), s, t => { (t.Reach, t.Apical, t.Foliage, t.Gravity, t.LeafSize, t.BranchStart, t.LeafDroop) = (.66f, .05f, 4600, .7f, 1.05f, .16f, .85f); })) { Wet = 1f },
        new("Alder", Role.Canopy, 19, 3.6f, 9, 8, .9f, .35f, 1.1f, true, false, (s, h) => Broad(h, 19, 12, .19f, "Heart", new(.4f, .54f, .36f), s, t => { (t.Reach, t.Apical, t.Foliage, t.BranchStart, t.LeafSize) = (.34f, .5f, 4700, .2f, .8f); })) { Wet = 1.6f },
        // Swollen at the foot, bare below and feathery above.
        new("Swamp Cypress", Role.Canopy, 30, 4.8f, 23, 7, .95f, .35f, 1.2f, true, false, (s, h) => Broad(h, 30, 20, .62f, "Willow", new(.56f, .74f, .4f), s, t => { (t.Reach, t.Apical, t.Foliage, t.BranchStart, t.LeafSize, t.TrunkTaper, t.LeafDroop) = (.33f, .5f, 6200, .2f, .85f, .1f, .35f); })) { Wet = 2 },
        new("Fig", Role.Canopy, 24, 9, 23, 7, .6f, .35f, 1.4f, false, false, (s, h) => Broad(h, 24, 13, .46f, "Broad", new(.5f, .62f, .42f), s, t => { (t.Reach, t.Apical, t.Foliage, t.BranchStart) = (.74f, .02f, 5600, .14f); })),
        new("Snag", Role.Canopy, 18, 2.8f, 9, 14, .5f, .5f, .11f, false, false, (s, h) => Dead(h, s)) { Wet = .3f },
        new("Palm", Role.Canopy, 15, 3.6f, 24, 6, .55f, .35f, .8f, false, false, (_, h) => Palm(h)),
        new("Acacia", Role.Canopy, 12, 6.8f, 24, 8, .25f, .3f, 1, false, true, (s, h) => Broad(h, 12, 7, .22f, "Willow", new(.9f, .9f, .52f), s, t => { (t.Crown, t.Reach, t.Apical, t.Foliage, t.BranchStart, t.LeafSize) = (TreeCrown.Umbrella, .8f, .03f, 2600, .35f, .64f); })),

        new("Hazel", Role.Understory, 4.2f, 2, 11, 7, .55f, .35f, 1.1f, false, false, (s, _) => Broad(4.2f, 4.2f, 4.2f, .06f, "Heart", new(.54f, .69f, .5f), s, t => { (t.Name, t.Reach, t.Apical, t.Foliage, t.LeafSize, t.BranchStart) = ("Hazel", .6f, .02f, 1600, .57f, .05f); })),

        new("Bramble", Role.Shrub, 1.35f, 1, 12, 9, .55f, .35f, 1.2f, false, false, (s, _) => Shrub("Bramble", 1.35f, "Broad", new(.58f, .7f, .54f), s, .46f, 330, .72f)),
        new("Hazel Shrub", Role.Shrub, 1.9f, .95f, 12, 10, .6f, .35f, 1, false, false, (s, _) => Shrub("Hazel Shrub", 1.9f, "Heart", new(.52f, .67f, .5f), s, .5f, 380, .52f)),
        new("Sallow", Role.Shrub, 2.2f, 1.1f, 12, 14, .85f, .35f, 1.7f, true, false, (s, _) => Shrub("Sallow", 2.2f, "Willow", new(.64f, .82f, .5f), s, .58f, 400, .55f)) { Wet = 1.2f },
        new("Blossom", Role.Shrub, 1.6f, .95f, 14, 9, .5f, .3f, .32f, false, false, (s, _) => Shrub("Blossom", 1.6f, "Blossom", new(.84f, .92f, .84f), s, .48f, 330, .56f)),
        new("Heath", Role.Shrub, .75f, .6f, 4, 8, .35f, .4f, 1, false, false, (s, _) => Shrub("Heath", .75f, "Willow", new(.74f, .72f, .42f), s, .28f, 260, .8f)),
        new("Sage", Role.Shrub, .85f, .6f, 24, 12, .15f, .25f, 1.3f, false, true, (s, _) => Shrub("Sage", .85f, "Willow", new(1.15f, 1.08f, .86f), s, .3f, 260, .7f)),
        new("Thorn", Role.Shrub, 1.7f, 1, 24, 12, .25f, .3f, .6f, false, true, (s, _) => Shrub("Thorn", 1.7f, "Broad", new(.9f, .82f, .44f), s, .34f, 300, .6f)),
    ];

    // ---------------------------------------------------------------- the trees themselves

    static readonly string[] Pictures = ["Broad", "Heart", "Willow", "Blossom", "Herb"];

    static string Picture(string name) => LivingLandDressing.Folder + "Twig " + name + ".png";

    static void Bark(TreeDefinition t, Vector3 colour)
    {
        t.Bark.Properties["Color"] = [colour.X, colour.Y, colour.Z, 1];
        t.Bark.Properties["Bump"] = [.016f];
        t.Bark.Properties["Ridges"] = [24];
    }

    static void Leaves(TreeDefinition t, string picture, Vector3 tint)
    {
        t.Leaf.Textures["Cutout"] = Picture(picture);
        var p = t.Leaf.Properties;
        p["Color"] = [tint.X, tint.Y, tint.Z, 1];
        (p["Variation"], p["Softness"], p["Translucency"], p["CanopyShade"]) = ([.42f], [.24f], [.85f], [.7f]);
    }

    static void Scanned(TreeDefinition t, Vector3 tint)
    {
        t.Bark.Properties["BarkTint"] = [tint.X, tint.Y, tint.Z, 1];
        t.Bark.Textures["BarkMap"] = LivingLandDressing.Folder + "jolcham_oak_bark_01_diff_2k.jpg";
        t.Bark.Textures["BarkNormal"] = LivingLandDressing.Folder + "jolcham_oak_bark_01_nor_gl_1k.jpg";
        t.Bark.Properties["BarkStrength"] = [.92f];
    }

    /// <summary>Level distances by size: a sapling is as small in the picture at 40 m as an old oak at 200.</summary>
    static void Reaches(TreeDefinition t, float height) =>
        (t.LodDistance1, t.LodDistance2, t.BillboardDistance, t.BillboardFade) = height < 3.5f ? (17, 36, 62, 18) : height < 8 ? (22, 48, 88, 24) : height < 20 ? (30, 68, 125, 30) : (38, 85, 150, 36);

    /// <summary>
    /// What a recipe written for a tree <paramref name="known"/> metres tall is at another height, for a kind that reaches <paramref name="full"/>: a young one is slim and pointed with branches near
    /// the ground, an old one thick, spreading and clear below, and leaves are nearly the same size on both.
    /// </summary>
    static void Aged(TreeDefinition t, float height, float full, float known)
    {
        float size = height / known, age = Math.Clamp(height / full, 0, 1), early = MathF.Pow(1 - age, 2);
        t.Foliage = (int)Math.Clamp(t.Foliage * MathF.Pow(size, 1.5f), 420, 7600);
        t.LeafSize *= Math.Clamp(MathF.Pow(size, .4f), .5f, 1.12f);
        t.Apical = MathF.Min(.9f, t.Apical + .32f * early);
        t.BranchStart *= Maths.Lerp(1, .3f, early);
        t.Reach *= Maths.Lerp(1, .78f, early);
        t.GrowthCycles = (int)(8 + 5 * MathF.Pow(age, .6f));
    }

    static TreeDefinition Broad(float height, float full, float known, float trunk, string picture, Vector3 tint, bool scans, Action<TreeDefinition> more)
    {
        var t = Trees.BuiltIn("Oak")!;
        (t.Height, t.TrunkRadius, t.TrunkBend, t.TrunkTaper, t.LeafSize) = (height, trunk * MathF.Pow(height / known, 1.2f), 7, .18f, .9f);
        (t.SegmentLength, t.Competition, t.Shedding, t.Phototropism, t.Upward, t.BranchAngle, t.BranchAngleVariance, t.Twist) = (MathF.Max(.35f, height / 16), .55f, .25f, .6f, .24f, 56, 18, 42);
        Reaches(t, height);
        t.Sides = height < 4 ? 9 : 14;
        Bark(t, new(.33f, .29f, .24f));
        if (scans) Scanned(t, Vector3.One);
        Leaves(t, picture, tint);
        more(t);
        Aged(t, height, full, known);
        return t;
    }

    static TreeDefinition Conifer(float height, float full, float known, float trunk, Vector3 tint, Vector3 bark, bool scans, Action<TreeDefinition> more)
    {
        var t = Trees.BuiltIn("Pine")!;
        (t.Height, t.TrunkRadius) = (height, trunk * MathF.Pow(height / known, 1.15f));
        Reaches(t, height);
        t.Sides = height < 4 ? 9 : 14;
        Bark(t, new(.3f, .23f, .18f));
        if (scans) Scanned(t, bark);
        var p = t.Leaf.Properties;
        p["Color"] = [tint.X, tint.Y, tint.Z, 1];
        (p["Variation"], p["CanopyShade"]) = ([.4f], [.66f]);
        more(t);
        return t;
    }

    /// <summary>A fir's build: level tiers of boughs, long at the foot and short at the top, close enough to hide the trunk; an old one has lost the lowest.</summary>
    static void Tiers(TreeDefinition t, float height)
    {
        var old = Math.Clamp(height / 35, 0, 1);
        (t.Method, t.Levels, t.Crown) = (TreeMethod.Recipe, 2, TreeCrown.Conical);
        (t.BranchStart, t.BranchEnd, t.Branches, t.BranchLength, t.BranchAngle, t.BranchAngleVariance) = (Maths.Lerp(.02f, .13f, old), .98f, (int)Math.Clamp(28 + 3 * height, 32, 124), Maths.Lerp(.32f, .17f, MathF.Sqrt(old)), 92, 9);
        (t.ChildBranches, t.ChildLength, t.ChildAngle, t.LeavesPerBranch, t.LeafSize, t.Gravity, t.Upward) = (5, .42f, 58, 8, Math.Clamp(.34f + .062f * height, .5f, 1.95f), .3f, .05f);
    }

    /// <summary>A tree that died standing: for the woodpeckers.</summary>
    static TreeDefinition Dead(float height, bool scans)
    {
        var t = Trees.BuiltIn("Dead Tree")!;
        (t.Height, t.TrunkRadius, t.Sides) = (height, .26f * MathF.Pow(height / 11, 1.15f), height < 4 ? 7 : 12);
        Reaches(t, height);
        Bark(t, new(.36f, .33f, .3f));
        if (scans) Scanned(t, new(.95f, .97f, 1));
        return t;
    }

    static TreeDefinition Palm(float height)
    {
        var t = Trees.BuiltIn("Palm")!;
        // A palm has its girth before it has its height, and its fronds are nearly as long young as old.
        (t.Height, t.LeavesPerBranch, t.LeafSize, t.TrunkRadius) = (height, (int)Math.Clamp(12 + height, 13, 24), Math.Clamp(1.5f + .4f * height, 1.9f, 3.9f), Math.Clamp(.1f + .014f * height, .1f, .27f));
        (t.Sides, t.SegmentLength) = (12, MathF.Max(.25f, height / 14));
        Reaches(t, height);
        t.Leaf.Properties["Color"] = [.2f, .33f, .12f, 1];
        return t;
    }

    static TreeDefinition Shrub(string name, float height, string picture, Vector3 tint, bool scans, float leaf, int foliage, float reach)
    {
        var t = Trees.BuiltIn("Bush")!;
        (t.Name, t.Height, t.TrunkRadius, t.LeafSize, t.Foliage, t.Reach) = (name, height, .02f, leaf * .82f, foliage * 3 / 2, reach);
        (t.LodDistance1, t.LodDistance2, t.BillboardDistance, t.BillboardFade) = (17, 34, 58, 16);
        (t.GrowthCycles, t.Sides) = (7, 6);
        Bark(t, new(.27f, .22f, .17f));
        Leaves(t, picture, tint);
        t.Leaf.Properties["Translucency"] = [.7f];
        return t;
    }

    /// <summary>Puts the leaf pictures and the <c>.tree</c> files in the project. Files already there are kept, so an edited tree stays edited.</summary>
    internal static void Install(string root, string? scans)
    {
        var made = new Dictionary<string, Func<Texture>>
        {
            ["Broad"] = () => Twig(Leaf.From(scans, "shrub_01", [(345, 600), (580, 220), (840, 600)], .62f), 11, .125f, 381),
            ["Heart"] = () => Twig(Leaf.From(scans, "shrub_03", [(170, 500), (420, 230), (620, 780), (530, 460)], .8f), 10, .115f, 77),
            ["Willow"] = () => Twig(Leaf.From(scans, "shrub_02", [(256, 540), (580, 600), (750, 620), (910, 620)], .22f), 9, .2f, 529),
            ["Blossom"] = () => Twig(Leaf.From(scans, "shrub_01", [(345, 600), (580, 220), (840, 600)], .62f), 9, .1f, 911, flowers: 26),
            ["Herb"] = () => Herb(Leaf.From(scans, "shrub_01", [(345, 600), (580, 220), (840, 600)], .62f)),
        };
        Jobs.ParallelFor(0, Pictures.Length, i =>
        {
            var file = Path.Combine(root, Picture(Pictures[i]));
            if (!File.Exists(file)) GroundImages.SavePng(made[Pictures[i]](), file);
        });
        if (scans is not null)
            foreach (var bark in new[] { "jolcham_oak_bark_01_diff_2k.jpg", "jolcham_oak_bark_01_nor_gl_1k.jpg" })
                if (Path.Combine(root, LivingLandDressing.Folder, bark) is var to && !File.Exists(to) && File.Exists(Path.Combine(scans, bark))) File.Copy(Path.Combine(scans, bark), to);
        Directory.CreateDirectory(Path.Combine(root, Folder));
        var barked = File.Exists(Path.Combine(root, LivingLandDressing.Folder, "jolcham_oak_bark_01_diff_2k.jpg"));
        foreach (var kind in Kinds)
            foreach (var (name, height) in kind.Ages)
            {
                var file = Path.Combine(root, Folder, name + Trees.Extension);
                var (views, pixels) = kind.Role == Role.Shrub ? (6, 56) : (8, height < 4 ? 64 : height < 8 ? 88 : height < 20 ? 144 : 176);
                TreeDefinition recipe;
                if (!File.Exists(file)) recipe = kind.Make(barked, height);
                else
                {
                    // One made before far trees were impostors gets that and keeps everything else as it is.
                    var text = File.ReadAllText(file);
                    if (text.Contains("\"billboardViews\"", StringComparison.Ordinal) || TreeDefinition.FromJson(text, out _) is not { } kept) continue;
                    recipe = kept;
                }
                (recipe.Name, recipe.BillboardViews, recipe.BillboardPixels) = (name, views, pixels);
                File.WriteAllText(file, recipe.ToJson() + "\n");
            }
    }

    // ---------------------------------------------------------------- leaf pictures

    /// <summary>One leaf cut out of a sheet, its foot at the bottom.</summary>
    sealed class Leaf(int width, int height, byte[] pixels, float foot)
    {
        public readonly int Width = width, Height = height;
        public readonly byte[] Pixels = pixels;       // top row first
        public readonly float Foot = foot;            // where across the bottom its stalk is, 0..1

        /// <summary>The leaves standing at these places of a scan's sheet, or drawn ones of about that shape when there is no scan.</summary>
        public static Leaf[] From(string? scans, string sheet, (int X, int Y)[] at, float aspect)
        {
            if (scans is null || !File.Exists(Path.Combine(scans, sheet + "_alpha_1k.jpg"))) return [Drawn(aspect, 1), Drawn(aspect * .9f, 2), Drawn(aspect * 1.1f, 3)];
            var rgb = Textures.Decode(sheet, File.ReadAllBytes(Path.Combine(scans, sheet + "_diff_1k.jpg")));
            var mask = Textures.Decode(sheet, File.ReadAllBytes(Path.Combine(scans, sheet + "_alpha_1k.jpg")));
            var found = at.Select(p => Cut(rgb, mask, p.X, p.Y)).OfType<Leaf>().ToArray();
            return found.Length > 0 ? found : [Drawn(aspect, 1)];
        }

        // The whole patch of the mask that is joined to this pixel, and nothing of its neighbours.
        static Leaf? Cut(Texture rgb, Texture mask, int x, int y)
        {
            var w = mask.Width;
            var seen = new bool[w * mask.Height];
            var open = new Stack<(int X, int Y)>();
            open.Push((x, y));
            int left = x, right = x, top = y, bottom = y;
            while (open.TryPop(out var p))
            {
                if ((uint)p.X >= (uint)w || (uint)p.Y >= (uint)mask.Height || seen[p.Y * w + p.X] || mask.Pixels[(p.Y * w + p.X) * 4] < 110) continue;
                seen[p.Y * w + p.X] = true;
                (left, right, top, bottom) = (Math.Min(left, p.X), Math.Max(right, p.X), Math.Min(top, p.Y), Math.Max(bottom, p.Y));
                open.Push((p.X + 1, p.Y)); open.Push((p.X - 1, p.Y)); open.Push((p.X, p.Y + 1)); open.Push((p.X, p.Y - 1));
            }
            int width = right - left + 1, height = bottom - top + 1;
            if (width < 12 || height < 24 || width > 420 || height > 700) return null;
            var pixels = new byte[width * height * 4];
            var (sum, count) = (0f, 0);
            for (var v = 0; v < height; v++)
                for (var u = 0; u < width; u++)
                {
                    int from = ((v + top) * w + u + left) * 4, to = (v * width + u) * 4;
                    Buffer.BlockCopy(rgb.Pixels, from, pixels, to, 3);
                    pixels[to + 3] = seen[(v + top) * w + u + left] ? (byte)255 : (byte)0;
                    if (v > height * .96f && pixels[to + 3] > 0) { sum += u; count++; }
                }
            return new Leaf(width, height, pixels, count > 0 ? sum / count / width : .5f);
        }

        static Leaf Drawn(float aspect, int seed)
        {
            const int height = 220;
            var width = Math.Max(16, (int)(height * aspect));
            var pixels = new byte[width * height * 4];
            for (var v = 0; v < height; v++)
                for (var u = 0; u < width; u++)
                {
                    float along = 1 - (v + .5f) / height, across = MathF.Abs((u + .5f) / width * 2 - 1);
                    var edge = along < .08f ? .05f : MathF.Pow(MathF.Sin(MathF.Pow((along - .08f) / .92f, .72f) * MathF.PI), .8f) * (.94f + .06f * MathF.Sin(along * 90 + seed));
                    var i = (v * width + u) * 4;
                    var vein = across < .035f || MathF.Abs((along * 9 - across * 1.6f) % 1) < .09f ? 1.22f : 1;
                    var tone = (.86f + .2f * Hashing.Hash01(u / 9, v / 9, seed, 5)) * vein;
                    (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]) = ((byte)(92 * tone), (byte)(122 * tone), (byte)(50 * tone), across < edge ? (byte)255 : (byte)0);
                }
            return new Leaf(width, height, pixels, .5f);
        }
    }

    /// <summary>A picture being put together, its bottom row first (as cards are read).</summary>
    sealed class Card(int side)
    {
        public readonly byte[] Pixels = new byte[side * side * 4];

        /// <summary>Lays a leaf with its foot at a place, pointing a way (radians from straight up), a share of the card long.</summary>
        public void Stamp(Leaf leaf, Vector2 foot, float angle, float length, float tone, float warmth = 0, bool mirror = false)
        {
            var (s, c) = MathF.SinCos(angle);
            var width = length * leaf.Width / leaf.Height;
            var reach = length + width;
            int x0 = Math.Max(0, (int)((foot.X - reach) * side)), x1 = Math.Min(side - 1, (int)((foot.X + reach) * side));
            int y0 = Math.Max(0, (int)((foot.Y - reach) * side)), y1 = Math.Min(side - 1, (int)((foot.Y + reach) * side));
            for (var y = y0; y <= y1; y++)
                for (var x = x0; x <= x1; x++)
                {
                    float dx = (x + .5f) / side - foot.X, dy = (y + .5f) / side - foot.Y;
                    float u = (dx * c - dy * s) / width, v = (dx * s + dy * c) / length;
                    u = (mirror ? -u : u) + leaf.Foot;
                    if (u < 0 || u >= 1 || v < 0 || v >= 1) continue;
                    var from = ((leaf.Height - 1 - (int)(v * leaf.Height)) * leaf.Width + (int)(u * leaf.Width)) * 4;
                    if (leaf.Pixels[from + 3] < 128) continue;
                    var to = (y * side + x) * 4;
                    // Each leaf shades the next a little along its lower edge, so they part from each other.
                    var t = tone * (.86f + .2f * v);
                    Pixels[to] = Clip(leaf.Pixels[from] * t * (1 + warmth));
                    Pixels[to + 1] = Clip(leaf.Pixels[from + 1] * t * (1 + warmth * .35f));
                    Pixels[to + 2] = Clip(leaf.Pixels[from + 2] * t * (1 - warmth * .5f));
                    Pixels[to + 3] = 255;
                }
        }

        public void Line(Vector2 a, Vector2 b, float width, Vector3 colour)
        {
            var steps = (int)(Vector2.Distance(a, b) * side * 1.5f) + 1;
            for (var k = 0; k <= steps; k++)
            {
                var p = Vector2.Lerp(a, b, k / (float)steps) * side;
                var r = MathF.Max(1, width * side * (1 - .55f * k / steps));
                for (var y = (int)(p.Y - r); y <= p.Y + r; y++)
                    for (var x = (int)(p.X - r); x <= p.X + r; x++)
                        if ((uint)x < (uint)side && (uint)y < (uint)side) Dot(x, y, colour * (1 + .25f * (x - p.X) / r));
            }
        }

        public void Flower(Vector2 at, float size, float turn, Vector3 colour)
        {
            var r = (int)(size * side);
            for (var y = -r; y <= r; y++)
                for (var x = -r; x <= r; x++)
                {
                    int px = (int)(at.X * side) + x, py = (int)(at.Y * side) + y;
                    if ((uint)px >= (uint)side || (uint)py >= (uint)side) continue;
                    float far = MathF.Sqrt(x * x + y * y) / r, petal = .62f + .38f * MathF.Abs(MathF.Cos((MathF.Atan2(y, x) + turn) * 2.5f));
                    if (far > petal) continue;
                    Dot(px, py, far < .2f ? new(.85f, .68f, .2f) : colour * (.78f + .22f * far));
                }
        }

        void Dot(int x, int y, Vector3 c)
        {
            var i = (y * side + x) * 4;
            (Pixels[i], Pixels[i + 1], Pixels[i + 2], Pixels[i + 3]) = (Clip(c.X * 255), Clip(c.Y * 255), Clip(c.Z * 255), 255);
        }

        static byte Clip(float value) => (byte)Math.Clamp(value, 0, 255);

        /// <summary>The leaves' own colour carried under the see-through parts, or their edges go dark from afar.</summary>
        public Texture Done(string name)
        {
            var (sum, count) = (Vector3.Zero, 0);
            for (var i = 0; i < Pixels.Length; i += 4) if (Pixels[i + 3] > 0) { sum += new Vector3(Pixels[i], Pixels[i + 1], Pixels[i + 2]); count++; }
            sum /= Math.Max(1, count);
            for (var i = 0; i < Pixels.Length; i += 4) if (Pixels[i + 3] == 0) (Pixels[i], Pixels[i + 1], Pixels[i + 2]) = ((byte)sum.X, (byte)sum.Y, (byte)sum.Z);
            return new Texture(name, side, side, Pixels);
        }
    }

    const int Side = 1024;
    static readonly Vector3 Wood = new(.3f, .25f, .16f);

    /// <summary>A leafy twig: side shoots off a stem, small leaves in pairs along each, the ones behind laid first and darker.</summary>
    static Texture Twig(Leaf[] leaves, int shoots, float length, int seed, int flowers = 0)
    {
        var card = new Card(Side);
        var random = new RandomStream((ulong)seed);
        for (var layer = 0; layer < 2; layer++)
        {
            var shade = layer == 0 ? .58f : 1;
            for (var n = 0; n < shoots; n++)
            {
                var up = (n + layer * .5f) / shoots;
                var side = (n + layer) % 2 == 0 ? 1 : -1;
                var angle = side * (1.18f - .62f * up + random.Range(-.16f, .16f));
                var root = new Vector2(.5f + .02f * MathF.Sin(up * 7), .03f + .72f * up);
                var axis = new Vector2(MathF.Sin(angle), MathF.Cos(angle));
                var reach = (.42f - .2f * up) * random.Range(.85f, 1.05f);
                card.Line(root, root + axis * reach, .0032f, Wood * shade);
                var count = Math.Max(3, (int)(reach / length * 3.1f));
                for (var k = 0; k <= count; k++)
                {
                    var t = k / (float)count;
                    var at = root + axis * (reach * (.12f + .88f * t));
                    var turn = k == count ? 0 : (k % 2 == 0 ? 1 : -1) * random.Range(.5f, .95f);
                    card.Stamp(leaves[(int)(random.Value() * leaves.Length)], at, angle + turn, length * random.Range(.75f, 1.12f) * (1 - .22f * t), shade * random.Range(.8f, 1.18f), random.Range(-.04f, .14f), random.Chance(.5f));
                }
            }
            if (layer == 0) card.Line(new(.5f, 0), new(.5f, .82f), .006f, Wood);
        }
        for (var k = 0; k < 4; k++) card.Stamp(leaves[k % leaves.Length], new(.5f, .74f + .03f * k), (k % 2 == 0 ? 1 : -1) * (.6f - .17f * k), length * 1.1f, 1.05f);
        for (var k = 0; k < flowers; k++) card.Flower(new(random.Range(.16f, .84f), random.Range(.2f, .94f)), random.Range(.017f, .028f), random.Range(0, 6), Vector3.Lerp(new(.93f, .9f, .86f), new(.9f, .66f, .72f), random.Value()));
        return card.Done("twig");
    }

    /// <summary>Broad leaves rising from the ground: nettles, docks, saplings.</summary>
    static Texture Herb(Leaf[] leaves)
    {
        var card = new Card(Side);
        var random = new RandomStream(41);
        for (var stem = 0; stem < 7; stem++)
        {
            var lean = (stem - 3) * .19f + random.Range(-.07f, .07f);
            var foot = new Vector2(.5f + (stem - 3) * .03f, 0);
            var axis = new Vector2(MathF.Sin(lean), MathF.Cos(lean));
            var tall = random.Range(.5f, .82f);
            card.Line(foot, foot + axis * tall, .005f, new(.27f, .33f, .14f));
            for (var k = 0; k < 9; k++)
            {
                var t = .16f + .84f * k / 8f;
                card.Stamp(leaves[(int)(random.Value() * leaves.Length)], foot + axis * (tall * t), lean + (k == 8 ? 0 : (k % 2 == 0 ? 1 : -1) * random.Range(.85f, 1.35f)), .2f * (1.12f - .55f * t) * random.Range(.8f, 1.15f), (.55f + .55f * t) * random.Range(.88f, 1.12f), random.Range(-.04f, .1f), k % 2 == 0);
            }
        }
        return card.Done("herb");
    }

    // ---------------------------------------------------------------- planting

    /// <summary>The kinds as a palette for <see cref="PaintedInstances"/>, a tree once for each of its ages.</summary>
    static List<ScatterBrush> Palette(bool shrubs) => [.. Kinds.Where(k => k.Role == Role.Shrub == shrubs).SelectMany(k => k.Ages.Select(a => new ScatterBrush
    {
        Name = a.Name, Tree = Folder + a.Name + Trees.Extension, TreeVariants = k.Role == Role.Canopy && a.Height > k.Full * .3f && a.Height < k.Full * .6f ? 3 : 2, Spacing = k.Crown * a.Height / k.Full * 1.4f,
        MinScale = .72f, MaxScale = 1.35f, MaxSlope = 55, Sink = shrubs ? .22f : .12f, Tilt = shrubs ? 6 : 3,
    }))];

    /// <summary>Where one plant stands (the terrain's own space), which kind it is and how big it has grown: 1 is as tall as its kind usually gets, and a rare one is a little more.</summary>
    public readonly record struct Plant(int Kind, float X, float Z, float Grown);

    /// <summary>How tall a plant is, in metres.</summary>
    public static float HeightOf(Plant plant) => Kinds[plant.Kind].Full * plant.Grown;

    /// <summary>
    /// Everything that grows on the land, taller than grass. <paramref name="lushness"/> is how full it is: 0 only the simulation's own trees, 1 closed woods with full edges, 2 jungle.
    /// The same land and settings always give the same plants.
    /// </summary>
    public static List<Plant> Fill(LivingLandResult land, LivingLandSite site, IReadOnlyList<LivingLandStones.Stone> stones, bool dry, float baseWarmth, float lapse, int seed, float lushness)
    {
        var map = land.Map;
        float width = map.Size.X, half = width / 2;
        const int grid = 512;
        // How wooded each few metres are: the simulation's grown trees, spread as far as a stand reaches.
        var wood = new float[grid * grid];
        foreach (var tree in land.Trees)
        {
            int x = Math.Clamp((int)((tree.X + half) / width * grid), 0, grid - 1), z = Math.Clamp((int)((tree.Z + half) / width * grid), 0, grid - 1);
            wood[z * grid + x] += tree.Species == 3 ? .3f : .35f + .65f * tree.Grown;
        }
        Blur(wood, grid, Math.Max(1, (int)MathF.Round(13 * grid / width)));
        var perHectare = 10_000 / (width / grid * (width / grid));
        Field2D At(TerrainMask mask) => map.Mask(mask);
        var (slope, soil, wet, deep, warmth) = (At(TerrainMask.Slope), At(TerrainMask.SoilDepth), At(TerrainMask.Wetness), At(TerrainMask.Water), At(TerrainMask.Height));
        float Read(Field2D field, float x, float z) => field.Data[Math.Clamp((int)((z + half) / width * (field.Height - 1) + .5f), 0, field.Height - 1) * field.Width + Math.Clamp((int)((x + half) / width * (field.Width - 1) + .5f), 0, field.Width - 1)];
        float Smoothly(float[] field, float x, float z)
        {
            float gx = Math.Clamp((x + half) / width * grid - .5f, 0, grid - 1.001f), gz = Math.Clamp((z + half) / width * grid - .5f, 0, grid - 1.001f);
            int x0 = (int)gx, z0 = (int)gz;
            float fx = gx - x0, fz = gz - z0;
            return (field[z0 * grid + x0] * (1 - fx) + field[z0 * grid + x0 + 1] * fx) * (1 - fz) + (field[(z0 + 1) * grid + x0] * (1 - fx) + field[(z0 + 1) * grid + x0 + 1] * fx) * fz;
        }

        var salt = (uint)seed * 7919 + 31;
        var drift = seed * 131.7f + 517;
        var plants = new List<Plant>();
        // What already stands in each two metres or so of ground, to keep trunks and crowns apart.
        var taken = new Dictionary<(int, int), List<(float X, float Z, float R, bool Solid)>>();
        const float bin = 12;
        bool Free(float x, float z, float r, float overlap)
        {
            int bx = (int)MathF.Floor(x / bin), bz = (int)MathF.Floor(z / bin);
            for (var j = -1; j <= 1; j++)
                for (var i = -1; i <= 1; i++)
                    if (taken.TryGetValue((bx + i, bz + j), out var list))
                        foreach (var o in list)
                        {
                            // A sapling stands well inside a big tree's reach, but no crown grows through another of its own size, and nothing through a stone.
                            var need = o.Solid ? o.R + .3f : (r + o.R) * (r < .45f * o.R ? overlap * .62f : overlap);
                            if ((o.X - x) * (o.X - x) + (o.Z - z) * (o.Z - z) < need * need) return false;
                        }
            return true;
        }
        void Take(float x, float z, float r, bool solid = false)
        {
            var key = ((int)MathF.Floor(x / bin), (int)MathF.Floor(z / bin));
            if (!taken.TryGetValue(key, out var list)) taken[key] = list = [];
            list.Add((x, z, r, solid));
        }

        // Which kind: what suits the warmth and the damp, and in stands (one kind mostly with its own) rather than shaken together.
        int Choose(Role role, float x, float z, float warm, float damp, float bank, float marsh, float lot)
        {
            Span<float> odds = stackalloc float[Kinds.Length];
            var sum = 0f;
            for (var k = 0; k < Kinds.Length; k++)
            {
                var kind = Kinds[k];
                if (kind.Role != role || (dry ? !kind.Arid && kind.Name is not ("Palm" or "Sallow" or "Fig") : kind.Arid)) continue;
                if (dry && !kind.Arid && damp < .5f && bank < .3f) continue;
                float w = (warm - kind.Warm) / kind.Range, d = (damp - kind.Damp) / kind.DampRange;
                var stand = .5f + .5f * Noise.Perlin(drift + x / (role == Role.Shrub ? 23 : 85) + k * 37.7f, z / (role == Role.Shrub ? 23 : 85) - k * 19.3f);
                odds[k] = kind.Share * MathF.Exp(-w * w - d * d * .7f) * (.06f + 2.4f * stand * stand * stand) * (kind.Bank ? MathF.Max(bank * 2.6f * (kind.Wet > 1.5f ? .35f : 1), marsh * kind.Wet * 3) : kind.Wet > 0 ? 1 + marsh * kind.Wet * 6 : 1 - .97f * marsh);
                sum += odds[k];
            }
            if (sum < 1e-5f) return -1;
            lot *= sum;
            for (var k = 0; k < Kinds.Length; k++) if (odds[k] > 0 && (lot -= odds[k]) <= 0) return k;
            return -1;
        }

        (float Wood, float Bank, float Damp, float Warm, float Glade, float Marsh)? Ground(float x, float z, float steepest)
        {
            var river = site.Smoothly(site.Water, LivingLandSite.Grid, x, z);
            if (river > 1.05f || site.Smoothly(site.Trail, LivingLandSite.Fine, x, z) > .08f || Read(deep, x, z) > .04f) return null;
            var height = Read(warmth, x, z) * map.Size.Y;
            if (land.SeaLevel > 0 && height < land.SeaLevel + 1.2f) return null;
            if (Read(slope, x, z) > steepest || Read(soil, x, z) < .025f) return null;
            var per = Smoothly(wood, x, z) * perHectare;
            var glade = .5f + .5f * (Noise.Perlin(drift + x / 95, z / 95) * .7f + Noise.Perlin(drift + x / 31 + 9, z / 31 - 4) * .3f) * 1.7f;
            // Floods keep a bar clear, but for what has seeded since the last one; the bank across from it is where the bushes hang over the water.
            var bare = site.Smoothly(site.Bar, LivingLandSite.Fine, x, z) * Maths.SmoothStep(.1f, .7f, site.Smoothly(site.Shore, LivingLandSite.Fine, x, z));
            var marsh = site.Smoothly(site.Marsh, LivingLandSite.Fine, x, z);
            if (bare > .55f && marsh < .3f) return null;
            return (Maths.SmoothStep(6, 46, per), Math.Clamp(river, 0, 1) * (1 - bare), Read(wet, x, z), baseWarmth - lapse * height / 1000, glade, marsh);
        }

        // Nothing grows through a boulder.
        foreach (var stone in stones) if (stone.Size > .8f) Take(stone.X, stone.Z, stone.Size * 1.1f, solid: true);

        // The simulation's own trees first: they are where they are for a reason.
        var index = 0;
        foreach (var tree in land.Trees)
        {
            index++;
            // (Most drown where it is marsh now.)
            if (tree.Species == 3 || Ground(tree.X, tree.Z, 58) is not { } g || Hashing.Hash01(index, 3, 0, salt) < g.Marsh * .8f) continue;
            var k = Choose(Role.Canopy, tree.X, tree.Z, g.Warm, g.Damp, g.Bank, g.Marsh, Hashing.Hash01(index, 1, 0, salt));
            var grown = MathF.Min(1.2f, (.16f + .8f * tree.Grown) * (.7f + .6f * Hashing.Hash01(index, 2, 0, salt)));
            if (k < 0 || !Free(tree.X, tree.Z, Kinds[k].Crown * grown, .45f)) continue;
            plants.Add(new(k, tree.X, tree.Z, grown));
            Take(tree.X, tree.Z, Kinds[k].Crown * grown);
        }
        if (lushness <= 0) return plants;

        void Scatter(Role role, float cell, float steepest, float overlap, int most, uint pass, Func<(float Wood, float Bank, float Damp, float Warm, float Glade, float Marsh), float> chance)
        {
            var n = (int)(width / cell);
            // The likely places are found side by side; standing them down happens in order, so it comes out the same on any machine.
            var rows = new List<(float X, float Z, int K, float Grown)>[n];
            Jobs.ParallelFor(0, n, j =>
            {
                var row = rows[j] = [];
                for (var i = 0; i < n; i++)
                {
                    float x = (i + Hashing.Hash01(i, j, (int)pass, salt)) * cell - half, z = (j + Hashing.Hash01(i, j, (int)pass + 1, salt)) * cell - half;
                    if (Ground(x, z, steepest) is not { } g || Hashing.Hash01(i, j, (int)pass + 2, salt) >= chance(g) * lushness) continue;
                    // How big: of a wood's trees most are small, fewer middling, and one in a hundred a giant, with every size between (as counts of real woods fall off). In the open they stay smaller.
                    var lot = Hashing.Hash01(i, j, (int)pass + 4, salt);
                    var grown = role == Role.Shrub ? .34f + 1.1f * lot * lot : MathF.Min(1.25f, .075f - MathF.Log(1 - .988f * lot) * Maths.Lerp(.17f, .27f, g.Wood));
                    // Hazels fill in low down among the young trees.
                    var part = role == Role.Canopy && grown < .3f && Hashing.Hash01(i, j, (int)pass + 5, salt) < .24f ? Role.Understory : role;
                    if (part == Role.Understory) grown = .4f + 3.2f * grown;
                    var k = Choose(part, x, z, g.Warm, g.Damp, g.Bank, g.Marsh, Hashing.Hash01(i, j, (int)pass + 3, salt));
                    if (k >= 0) row.Add((x, z, k, grown));
                }
            });
            // The biggest first: they have their room, and the rest grow up in what is left between and under them.
            var all = rows.SelectMany(r => r).ToList();
            if (role != Role.Shrub) all = [.. all.OrderByDescending(p => Kinds[p.K].Crown * p.Grown)];
            var keep = MathF.Min(1, most * 1.25f / Math.Max(1, all.Count));
            var added = 0;
            for (var q = 0; q < all.Count && added < most; q++)
            {
                var (x, z, k, grown) = all[q];
                if (Hashing.Hash01(q, 5, (int)pass, salt) > keep) continue;
                var r = Kinds[k].Crown * grown;
                if (!Free(x, z, r, overlap)) continue;
                plants.Add(new(k, x, z, grown));
                if (role != Role.Shrub) Take(x, z, r);
                added++;
            }
        }

        var most = MathF.Min(lushness, 2);
        if (dry)
        {
            Scatter(Role.Canopy, 7, 34, .8f, (int)(12_000 * most), 100, g => .06f * g.Glade + .55f * g.Bank + .45f * Maths.SmoothStep(.4f, .7f, g.Damp));
            Scatter(Role.Shrub, 3.2f, 46, .2f, (int)(70_000 * most), 300, g => .035f + .3f * Maths.SmoothStep(.35f, .75f, g.Glade) + .5f * g.Bank);
            return plants;
        }
        // Open marsh, with alders and willows in clumps. Elsewhere crowns that meet, thinned by glades; more along water, and thickets of young ones at the edge of the wood, where there is light.
        Scatter(Role.Canopy, 3.2f, 51, .6f, (int)(74_000 * most), 100, g => (g.Wood * (.25f + .65f * Maths.SmoothStep(.2f, .5f, g.Glade)) + .7f * g.Wood * (1 - g.Wood) + .05f + .5f * g.Bank) * (1 - g.Marsh) + g.Marsh * (.012f + .16f * Maths.SmoothStep(.5f, .8f, g.Glade)));
        Scatter(Role.Shrub, 2.3f, 56, .22f, (int)(105_000 * most), 300, g => (.045f + .34f * g.Wood + .85f * g.Wood * (1 - g.Wood) + .8f * g.Bank + .22f * Maths.SmoothStep(.55f, .85f, g.Glade)) * (1 - g.Marsh) + g.Marsh * (.02f + .2f * Maths.SmoothStep(.45f, .75f, g.Glade)));
        return plants;
    }

    static void Blur(float[] data, int n, int radius)
    {
        var other = new float[data.Length];
        void Pass(float[] from, float[] to) => Jobs.ParallelFor(0, n, z =>
        {
            var sum = 0f;
            for (var x = 0; x <= Math.Min(radius, n - 1); x++) sum += from[z * n + x];
            for (var x = 0; x < n; x++)
            {
                to[x * n + z] = MathF.Max(0, sum) / (2 * radius + 1);
                if (x + radius + 1 < n) sum += from[z * n + x + radius + 1];
                if (x - radius >= 0) sum -= from[z * n + x - radius];
            }
        });
        for (var k = 0; k < 2; k++) { Pass(data, other); Pass(other, data); }
    }

    /// <summary>A kind's crown (metres of radius), whether it drops needles, and whether it is a tree.</summary>
    public static (float Crown, bool Conifer, bool Tall) About(int kind) => (Kinds[kind].Crown, Kinds[kind].Name.Contains("Fir") || Kinds[kind].Name == "Pine", Kinds[kind].Role != Role.Shrub);

    internal static bool IsTall(Plant plant) => Kinds[plant.Kind].Role == Role.Canopy && HeightOf(plant) > 6;

    /// <summary>Stands the plants on the terrain: tall ones in one layer, shrubs (drawn less far) in another. Part of the caller's undo step.</summary>
    internal static void Stand(IEditorContext editor, Terrain terrain, Entity ground, List<Plant> plants, string treesName)
    {
        var world = ground.Transform.WorldMatrix();
        foreach (var shrubs in new[] { false, true })
        {
            var palette = Palette(shrubs);
            var number = palette.Select((b, i) => (b.Name, i)).ToDictionary(p => p.Name, p => p.i);
            // (As tall as the file says, which someone may have changed.)
            var tall = palette.Select(b => MathF.Max(.2f, Trees.Find(b.Tree)?.Height ?? 1)).ToArray();
            var random = new RandomStream(shrubs ? 11ul : 7ul);
            var items = new List<ScatterInstance>();
            foreach (var plant in plants)
            {
                var kind = Kinds[plant.Kind];
                if (kind.Role == Role.Shrub != shrubs) continue;
                var height = HeightOf(plant);
                var brush = number[kind.Ages.MinBy(a => MathF.Abs(MathF.Log(a.Height / height))).Name];
                var at = Vector3.Transform(new Vector3(plant.X, terrain.HeightAtLocal(plant.X, plant.Z), plant.Z), world);
                items.Add(palette[brush].Place(brush, at, Vector3.UnitY, random) with { Scale = height / tall[brush], ForestGenerated = true });
            }
            if (items.Count == 0) continue;
            var layer = LivingLandInspector.Put(editor, ground, shrubs ? TerrainLayout.Bushes : TerrainLayout.Trees, shrubs ? ShrubsName : treesName, e => e.Add(new PaintedInstances { Palette = palette, DrawDistance = shrubs ? 520 : 0 })).Get<PaintedInstances>()!;
            NatureTools.EnsureFile(editor, layer);
            void Swap(List<ScatterInstance> add, List<ScatterInstance> remove)
            {
                layer.Apply(add, remove);
                layer.Save();
                editor.Scenes.MarkDirty();
            }
            editor.Undo.Execute("Plant Living Land", () => Swap(items, []), () => Swap([], items));
        }
    }
}
