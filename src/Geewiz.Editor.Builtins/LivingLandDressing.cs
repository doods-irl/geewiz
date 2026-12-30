using System.Numerics;

namespace Geewiz.Editor.Builtins;

/// <summary>
/// What turns a simulated Living Land into a place: images for its ground, grass, ferns, litter and stones where the simulation says they grow, and light to see it by. All of it is
/// ordinary components and image files, to change by hand afterwards.
/// </summary>
public static class LivingLandDressing
{
    /// <summary>Where the images go in a project.</summary>
    public const string Folder = "Assets/Nature/Living Land/";
    public const string MeadowName = "Living Land Meadow", FloorName = "Living Land Floor", StonesName = "Living Land Stones", LookName = "Living Land Look", SunName = "Living Land Sun";

    /// <summary>
    /// A layer's images: the material in <see cref="MaterialLibrary"/> it is best with, else the scan from the engine's own samples, else the generated kind that stands in for them; the metres
    /// per repeat; and the tint of each of the first two.
    /// </summary>
    sealed record Ground(string Layer, string? Material, string? Scan, GroundImages.Kind Kind, float Tiling, Vector3 Tint, Vector3 Plain);

    static Ground[] Grounds(bool dry)
    {
        Ground G(string layer, string? material, string? scan, GroundImages.Kind kind, float tiling, Vector3 tint, Vector3? plain = null) => new(layer, material, scan, kind, tiling, tint, plain ?? tint);
        return dry ?
        [
            G("Dry Grass", "withered_grass", "grass_ground", GroundImages.Kind.Grass, 2.5f, new(.98f, .92f, .72f), new(1.12f, .98f, .62f)),
            G("Red Rock", "cliff_side", "rock_face_03", GroundImages.Kind.Rock, 4.5f, new(1, .93f, .88f), new(1.32f, .8f, .58f)),
            G("Sand", "sand_01", null, GroundImages.Kind.Sand, 2.6f, new(1.08f, .96f, .8f), new(1.06f, .9f, .72f)),
            G("Silt", "mud_cracked_dry_riverbed_002", null, GroundImages.Kind.Silt, 3, new(1, .94f, .86f)),
            G("Gravel", "rocky_trail", "stony_dirt_path", GroundImages.Kind.Gravel, 2.6f, new(1.02f, .92f, .82f), new(1.25f, 1.05f, .92f)),
            G("Forest Floor", "dry_decay_leaves", "forest_ground_04", GroundImages.Kind.Litter, 2.4f, new(.9f, .84f, .72f), new(.82f, .86f, .68f)),
            G("Snow", "snow_02", null, GroundImages.Kind.Snow, 3.5f, Vector3.One),
            G("Leaf Litter", "dry_decay_leaves", "forest_ground_04", GroundImages.Kind.Litter, 2.1f, new(1, .93f, .8f)),
            G("Cracked Earth", "cracked_red_ground", null, GroundImages.Kind.Silt, 2.8f, new(1.02f, .92f, .84f), new(1.2f, .85f, .7f)),
            G("Mud", "mud_cracked_dry_riverbed_002", null, GroundImages.Kind.Silt, 2.2f, new(.72f, .66f, .6f)),
            G("Dry Scrub", "withered_grass", "grass_ground", GroundImages.Kind.Grass, 3.1f, new(.84f, .8f, .6f), new(1, .84f, .55f)),
            G("River Pebbles", "dry_river_pebbles", "stony_dirt_path", GroundImages.Kind.Gravel, 1.9f, new(.95f, .88f, .8f)),
            G("Scree", "rocky_trail", "stony_dirt_path", GroundImages.Kind.Gravel, 3.4f, new(1.12f, .9f, .76f)),
            G("Trail", "grass_path_2", "stony_dirt_path", GroundImages.Kind.Sand, 2.3f, new(1.02f, .92f, .76f)),
            G("Dark Rock", "dry_riverbed_rock", "rock_face_03", GroundImages.Kind.Rock, 4.2f, new(1, .92f, .88f), new(1, .7f, .56f)),
            G("Varnished Rock", "dark_rock_02", "rock_face_03", GroundImages.Kind.Rock, 4.8f, new(1.25f, .98f, .86f), new(.8f, .55f, .45f)),
        ] :
        [
            G("Grass", "grass_ground", "grass_ground", GroundImages.Kind.Grass, 2.5f, new(.66f, .88f, .56f)),
            G("Rock", null, "rock_face_03", GroundImages.Kind.Rock, 3.4f, new(.9f, .97f, 1.05f)),
            G("Sand", "coast_sand_01", null, GroundImages.Kind.Sand, 2.4f, new(1.06f, 1.02f, .94f), new(.66f, .61f, .54f)),
            G("Silt", "brown_mud", null, GroundImages.Kind.Silt, 2.6f, new(.96f, .92f, .84f), Vector3.One),
            G("Gravel", "river_small_rocks", "stony_dirt_path", GroundImages.Kind.Gravel, 2.4f, new(.98f, 1.02f, 1.06f), new(1.02f, 1.2f, 1.42f)),
            G("Forest Floor", "forest_leaves_03", "forest_ground_04", GroundImages.Kind.Litter, 2.3f, new(1.02f, .92f, .76f), new(.82f, .86f, .68f)),
            G("Snow", "snow_02", null, GroundImages.Kind.Snow, 3.5f, Vector3.One),
            G("Leaf Litter", "leaves_forest_ground", "forest_ground_04", GroundImages.Kind.Litter, 2, new(.66f, .6f, .52f), new(1.1f, .86f, .6f)),
            G("Needles", "forest_leaves_04", "forest_ground_04", GroundImages.Kind.Litter, 2.2f, new(.6f, .54f, .46f), new(1.05f, .8f, .58f)),
            G("Marsh", "mud_forest", null, GroundImages.Kind.Silt, 2.4f, new(.6f, .66f, .42f), new(.33f, .37f, .2f)),
            G("Moss", "rocky_terrain_02", "grass_ground", GroundImages.Kind.Grass, 2.8f, new(.92f, .96f, .74f), new(.5f, .7f, .36f)),
            G("River Pebbles", "ganges_river_pebbles", "stony_dirt_path", GroundImages.Kind.Gravel, 1.8f, new(.52f, .52f, .5f), new(.56f, .57f, .55f)),
            G("Scree", "rocks_ground_01", "stony_dirt_path", GroundImages.Kind.Gravel, 3, new(.64f, .66f, .68f), new(1.1f, 1.25f, 1.45f)),
            G("Trail", "grass_path_2", "stony_dirt_path", GroundImages.Kind.Sand, 2.2f, new(.86f, .8f, .68f)),
            G("Lichen Rock", "lichen_rock", "rock_face_03", GroundImages.Kind.Rock, 3.8f, new(1.5f, 1.5f, 1.48f), new(.72f, .76f, .78f)),
            G("Mossy Rock", "mossy_rock", "rock_face_03", GroundImages.Kind.Rock, 3.2f, new(.9f, .94f, .84f), new(.72f, .84f, .6f)),
        ];
    }

    /// <summary>The engine's scanned materials, when it runs from a checkout that has them. Null in an installed copy, where generated images are used instead.</summary>
    static string? Scans()
    {
        for (var at = new DirectoryInfo(AppContext.BaseDirectory); at is not null; at = at.Parent)
            if (Path.Combine(at.FullName, "samples", "HillsideMaterials") is var folder && Directory.Exists(folder)) return folder;
        return null;
    }

    /// <summary>
    /// Puts the ground's images in the project (files already there are kept, so an edited one stays edited). Slow the first time, so call it from a background job.
    /// </summary>
    public static void Install(string root, bool dry)
    {
        var folder = Path.Combine(root, Folder);
        Directory.CreateDirectory(folder);
        var scans = Scans();
        foreach (var g in Grounds(dry))
        {
            // The library's, if it has been fetched: also into a project that was made before it was.
            if (g.Material is { } material && MaterialLibrary.Has(material))
            {
                foreach (var map in MaterialLibrary.Maps)
                    if (MaterialLibrary.File(material, map) is { } from && Path.Combine(folder, Path.GetFileName(from)) is var to && !File.Exists(to)) File.Copy(from, to);
                continue;
            }
            if (Files(root, g) is { Colour: not null, Normal: not null }) continue;
            if (g.Scan is { } scan && scans is not null && File.Exists(Path.Combine(scans, scan + "_diff_2k.jpg")) && File.Exists(Path.Combine(scans, scan + "_nor_gl_1k.jpg")))
            {
                File.Copy(Path.Combine(scans, scan + "_diff_2k.jpg"), Path.Combine(folder, scan + "_diff_2k.jpg"), overwrite: true);
                File.Copy(Path.Combine(scans, scan + "_nor_gl_1k.jpg"), Path.Combine(folder, scan + "_nor_gl_1k.jpg"), overwrite: true);
                continue;
            }
            var (made, bump) = GroundImages.Make(g.Kind);
            GroundImages.SavePng(made, Path.Combine(folder, g.Kind + ".png"));
            GroundImages.SavePng(bump, Path.Combine(folder, g.Kind + "_normal.png"));
        }
        LivingLandStones.Install(root);
        LivingLandFlora.Install(root, scans);
        if (scans is null) return;
        // The scans' licence goes with them.
        if (!File.Exists(Path.Combine(folder, "Sources.md")) && File.Exists(Path.Combine(scans, "Sources.md"))) File.Copy(Path.Combine(scans, "Sources.md"), Path.Combine(folder, "Sources.md"));
        Card("grass_medium_01", "Tussock", 196, 761, 485, 903, 1);
        Card("fern_02", "Fern", 319, 18, 472, 788, .46f);

        // One plant cut out of its scan's sheet, standing on the bottom edge of a card (V runs up from the ground).
        void Card(string scan, string name, int left, int top, int right, int bottom, float width)
        {
            var file = Path.Combine(folder, name + ".png");
            if (File.Exists(file) || !File.Exists(Path.Combine(scans, scan + "_alpha_1k.jpg"))) return;
            const int n = 512;
            var rgb = Textures.Decode(scan, File.ReadAllBytes(Path.Combine(scans, scan + "_diff_1k.jpg")));
            var mask = Textures.Decode(scan, File.ReadAllBytes(Path.Combine(scans, scan + "_alpha_1k.jpg")));
            var pixels = new byte[n * n * 4];
            var (sum, count) = (Vector3.Zero, 0);
            for (var y = 0; y < n; y++)
                for (var x = 0; x < n; x++)
                {
                    float u = ((x + .5f) / n - .5f) / width + .5f, v = (y + .5f) / n;
                    if (u < 0 || u >= 1) continue;
                    var from = (left + (int)(u * (right - left)) + (bottom - 1 - (int)(v * (bottom - top))) * rgb.Width) * 4;
                    var to = (y * n + x) * 4;
                    for (var k = 0; k < 3; k++) pixels[to + k] = rgb.Pixels[from + k];
                    pixels[to + 3] = mask.Pixels[from] < 24 ? (byte)0 : mask.Pixels[from];
                    if (pixels[to + 3] > 180) { sum += new Vector3(pixels[to], pixels[to + 1], pixels[to + 2]); count++; }
                }
            // The colour of a leaf under the see-through parts too, or its edges go dark from afar.
            var leaf = sum / Math.Max(count, 1);
            for (var i = 0; i < pixels.Length; i += 4)
                if (pixels[i + 3] < 32) (pixels[i], pixels[i + 1], pixels[i + 2]) = ((byte)leaf.X, (byte)leaf.Y, (byte)leaf.Z);
            GroundImages.SavePng(new Texture(name, n, n, pixels), file);
        }
    }

    /// <summary>The image files a layer has in the project (paths from its root), best first, or nulls; and whether they are the library's, which have shade, roughness and height too.</summary>
    static (string? Colour, string? Normal, string? Surface, string? Height, bool Library) Files(string root, Ground g)
    {
        string? There(string name) => File.Exists(Path.Combine(root, Folder, name)) ? Folder + name : null;
        if (g.Material is { } m && There(m + "_diff_1k.jpg") is { } best) return (best, There(m + "_nor_gl_1k.jpg"), There(m + "_arm_1k.jpg"), There(m + "_disp_1k.jpg"), true);
        if (g.Scan is { } scan && There(scan + "_diff_2k.jpg") is { } colour) return (colour, There(scan + "_nor_gl_1k.jpg"), null, null, false);
        return (There(g.Kind + ".png"), There(g.Kind + "_normal.png"), null, null, false);
    }

    /// <summary>Gives a terrain's layers the images installed for them and turns <see cref="Terrain.RichGround"/> on. Layers of other names are left alone.</summary>
    public static void Clothe(Terrain terrain, string root, bool dry)
    {
        foreach (var g in Grounds(dry))
        {
            if (terrain.Layers.FirstOrDefault(l => l.Name == g.Layer) is not { } layer || Files(root, g) is not { Colour: { } colour } files) continue;
            (layer.Texture, layer.NormalMap, layer.SurfaceMap, layer.HeightMap, layer.Tiling, layer.Color) = (colour, files.Normal, files.Surface, files.Height, g.Tiling, new Vector4(files.Library ? g.Tint : g.Plain, 1));
        }
        terrain.RichGround = true;
        terrain.Refresh();
    }

    /// <summary>Grass, ferns, litter and stones over a terrain, as children of it. Each grows where the terrain's paint for it is, and the paint is the simulation's own soil and shade.</summary>
    public static void Plant(IEditorContext editor, Terrain terrain, string? root, bool dry)
    {
        if (terrain.Entity is not { } ground) return;
        string? Picture(string name) => root is not null && File.Exists(Path.Combine(root, Folder, name)) ? Folder + name : null;
        int Paint(string name) => terrain.Layers.FindIndex(l => l.Name == name);
        var (grass, wood, gravel) = (Paint(dry ? "Dry Grass" : "Grass"), Paint("Forest Floor"), Paint("Gravel"));

        if (grass >= 0)
        {
            var meadow = TerrainUnderstory.Meadow(terrain);
            (meadow.Regional, meadow.Layer, meadow.MaxSlope) = (false, grass, 50);
            // Fine blades, many to a clump and dense near by, thinning as the ground's own picture takes over.
            (meadow.Height, meadow.Width, meadow.HeightVariation, meadow.LengthVariation) = (dry ? .32f : .36f, .011f, .5f, .75f);
            (meadow.Density, meadow.Blades, meadow.ClumpRadius, meadow.Tufts) = (dry ? 9 : 26, 16, .13f, .04f);
            (meadow.Distance, meadow.FadeFraction, meadow.NearDistance, meadow.MidDistance, meadow.FarDensity) = (72, .57f, 8, 20, .2f);
            (meadow.PatchStrength, meadow.PatchScale) = (dry ? .8f : .4f, 7);
            (meadow.FlowerDensity, meadow.FlowerSize, meadow.FlowerHeight) = (dry ? .1f : .8f, .024f, .42f);
            meadow.FlowerColors = [new(.9f, .87f, .74f, 1), new(.95f, .74f, .16f, 1), new(.56f, .42f, .74f, 1), new(.86f, .5f, .55f, 1)];
            var look = meadow.Material.Properties;
            look["GroundBlend"] = [.43f];
            look["FarBlend"] = [.88f];
            look["Sway"] = [.47f];
            look["Dryness"] = [dry ? .75f : .1f];
            look["TipColor"] = dry ? [.62f, .52f, .28f, 1] : [.37f, .46f, .17f, 1];
            look["BaseColor"] = dry ? [.32f, .27f, .13f, 1] : [.17f, .24f, .08f, 1];
            look["RootDarkness"] = [.5f];

            // Taller seed heads in colonies through it.
            var tall = TerrainUnderstory.Meadow(terrain);
            (tall.Regional, tall.Layer, tall.MaxSlope, tall.Seed) = (false, grass, 44, 329);
            (tall.Height, tall.Width, tall.Tufts, tall.Density, tall.Distance, tall.FadeFraction) = (.5f, .0055f, .03f, 2.4f, 46, .55f);
            (tall.PatchStrength, tall.PatchScale, tall.FlowerDensity) = (.97f, 9, 0);
            tall.Material.Properties["Dryness"] = [dry ? .9f : .5f];
            tall.Material.Properties["GroundBlend"] = [.16f];
            tall.Material.Properties["FarBlend"] = [.5f];
            tall.Material.Properties["Sway"] = [.5f];
            LivingLandInspector.Put(editor, ground, TerrainLayout.Grasses, MeadowName, e => { e.Add(meadow); });
            LivingLandInspector.Put(editor, ground, TerrainLayout.Grasses, MeadowName + " Tall", e => { e.Add(tall); });

            // Long sedge through the marsh, and on what silt lies bare beside water.
            foreach (var (silt, name) in new[] { (Paint("Silt"), " Reeds"), (Paint("Marsh"), " Sedge") }.Where(p => !dry && p.Item1 >= 0))
            {
                var reeds = TerrainUnderstory.Meadow(terrain);
                (reeds.Regional, reeds.Layer, reeds.MaxSlope, reeds.Seed) = (false, silt, 40, 77);
                (reeds.Height, reeds.Width, reeds.Density, reeds.Blades, reeds.ClumpRadius, reeds.Tufts) = (.95f, .012f, 9, 14, .2f, .2f);
                (reeds.Distance, reeds.FadeFraction, reeds.PatchStrength, reeds.PatchScale, reeds.FlowerDensity) = (80, .5f, .75f, 6, 0);
                (reeds.HeightVariation, reeds.LengthVariation) = (.35f, .5f);
                reeds.Material.Properties["TipColor"] = [.44f, .47f, .2f, 1];
                reeds.Material.Properties["BaseColor"] = [.13f, .19f, .07f, 1];
                reeds.Material.Properties["GroundBlend"] = [.12f];
                reeds.Material.Properties["Dryness"] = [.3f];
                if (name == " Sedge") (reeds.Distance, reeds.Seed) = (130, 78);
                LivingLandInspector.Put(editor, ground, TerrainLayout.Grasses, MeadowName + name, e => { e.Add(reeds); });
            }
        }

        void Cover(string name, int layer, int seed, params CoverLayer[] kinds)
        {
            if (layer < 0) return;
            LivingLandInspector.Put(editor, ground, name == StonesName ? TerrainLayout.Rocks : TerrainLayout.Undergrowth, name, e => e.Add(new GroundCover { Area = new(terrain.Size.X, terrain.Size.Z), Layer = layer, MaxSlope = 55, Seed = seed, Layers = [.. kinds] }));
        }
        CoverLayer Make(CoverKind kind, float density, float size, float distance, float underTrees, Action<CoverLayer>? more = null)
        {
            var made = CoverLayer.Preset(kind);
            (made.Density, made.Size, made.Distance, made.UnderTrees, made.FadeFraction) = (density, size, distance, underTrees, .5f);
            more?.Invoke(made);
            return made;
        }
        CoverLayer Tussocks(float density, float size, float patches) => Make(CoverKind.Tussocks, density, size, 40, 0, l =>
        {
            l.PatchStrength = patches;
            if (Picture("Tussock.png") is not { } card) return;
            l.Material.Textures["Cutout"] = card;
            l.Material.Properties["Color"] = dry ? [1.45f, 1.15f, .8f, 1] : [.8f, .86f, .76f, 1];
            l.Material.Properties["FarBlend"] = [.75f];
            l.Material.Properties["Dark"] = [.21f];
        });
        CoverLayer Ferns(float density, float size) => Make(CoverKind.Ferns, density, size, 44, .4f, l =>
        {
            if (Picture("Fern.png") is not { } card) return;
            l.Material.Textures["Cutout"] = card;
            l.Material.Properties["Color"] = [1.2f, 1.08f, 1.05f, 1];
            l.Material.Properties["FarBlend"] = [.05f];
        });
        CoverLayer Stones(float density, float size, float distance) => Make(CoverKind.Pebbles, density, size, distance, 0, l =>
        {
            l.Material.Properties["Color"] = dry ? [.43f, .265f, .195f, 1] : [.36f, .345f, .32f, 1];
            // Some of the ground they lie in is on them.
            l.Material.Properties["GroundBlend"] = [.6f];
            l.Material.Properties["Variation"] = [.6f];
        });
        // Grey and weathered, as wood is that has lain a winter.
        CoverLayer Sticks(float density, float size, float distance, float underTrees) => Make(CoverKind.Branches, density, size, distance, underTrees, l =>
        {
            l.Material.Properties["Color"] = [.27f, .235f, .195f, 1];
            l.Material.Properties["GroundBlend"] = [.1f];
            l.Material.Properties["FarBlend"] = [.25f];
        });
        CoverLayer Fallen(float density, float underTrees) => Make(CoverKind.Litter, density, .5f, 22, underTrees, l => l.Material.Properties["Color"] = [.46f, .4f, .32f, 1]);
        CoverLayer Clover(float density, float underTrees) => Make(CoverKind.Clover, density, .28f, 22, underTrees, l => l.Material.Properties["Color"] = [.23f, .32f, .13f, 1]);
        // Broad leaves among the grass: nettles and docks in the open, saplings and brambles in the wood.
        CoverLayer Herbs(float density, float size, float underTrees, float patches) => Make(CoverKind.Tussocks, density, size, 46, underTrees, l =>
        {
            (l.PatchStrength, l.PatchScale) = (patches, 5);
            if (Picture("Twig Herb.png") is not { } card) return;
            l.Material.Textures["Cutout"] = card;
            l.Material.Properties["Color"] = [.62f, .74f, .56f, 1];
            l.Material.Properties["FarBlend"] = [.5f];
            l.Material.Properties["Dark"] = [.45f];
        });
        var pebbles = Stones(.12f, 1.1f, 28);
        if (dry) Cover(FloorName, grass, 11, Tussocks(2.4f, .55f, .7f), pebbles);
        else Cover(FloorName, grass, 11, Tussocks(8, .6f, .45f), Herbs(1.6f, .5f, 0, .82f), Ferns(.16f, .95f), Clover(.9f, .1f), pebbles);
        // Under trees there is little grass: ferns, scrub, seedlings, twigs, and leaves on leaves.
        Cover(FloorName + " Wood", wood, 783, Ferns(1.5f, 1.15f), Herbs(1.3f, .62f, .15f, .7f), Tussocks(1.6f, .6f, .85f), Fallen(6, .5f), Sticks(.45f, 1.1f, 34, .4f), Sticks(.6f, .5f, 26, .4f), Clover(.8f, .2f));
        Cover(FloorName + " Litter", Paint("Leaf Litter"), 131, Ferns(.8f, 1.1f), Herbs(1, .55f, .1f, .8f), Fallen(9, .2f), Sticks(.4f, 1.15f, 34, .2f), Sticks(.7f, .55f, 26, .2f), Make(CoverKind.Mushrooms, .12f, 1, 18, .4f));
        if (!dry)
        {
            Cover(FloorName + " Needles", Paint("Needles"), 219, Ferns(.35f, .9f), Sticks(.5f, 1, 32, .2f), Sticks(1.1f, .5f, 26, .2f), Make(CoverKind.Mushrooms, .16f, 1, 18, .4f));
            Cover(FloorName + " Moss", Paint("Moss"), 347, Ferns(.7f, .8f), Clover(2.2f, 0), Make(CoverKind.Mushrooms, .07f, .9f, 18, .4f));
            Cover(FloorName + " Shingle", Paint("River Pebbles"), 602, Stones(4.5f, 1.5f, 34), Tussocks(.8f, .7f, .85f));
            // The marsh has its own plants, and no others: cattails into the water, rushes and sedge behind them, lilies out on the slack water.
            var marsh = CoverLayer.Marsh();
            foreach (var sedge in marsh.Where(l => l.Kind == CoverKind.Tussocks))
                if (Picture("Tussock.png") is { } card)
                {
                    sedge.Material.Textures["Cutout"] = card;
                    (sedge.Material.Properties["Color"], sedge.Material.Properties["FarBlend"]) = ([.66f, .74f, .48f, 1], [.6f]);
                }
            Cover(FloorName + " Marsh", Paint("Marsh"), 655, [.. marsh, Fallen(1, 0)]);
        }
        Cover(FloorName + " Scree", Paint("Scree"), 711, Stones(5, 1.3f, 34), Stones(1.6f, 2.2f, 44), Tussocks(.5f, .45f, .9f));
        // What takes hold on stony ground and in the cracks of rock: tufts and ferns in pockets, mostly bare between.
        if (dry) Cover(StonesName, gravel, 91, Stones(5, 1.7f, 34), Stones(2.2f, 1.05f, 30), Stones(.7f, 2.3f, 44));
        else
        {
            Cover(StonesName, gravel, 91, Stones(5, 1.7f, 34), Stones(2.2f, 1.05f, 30), Stones(.7f, 2.3f, 44), Tussocks(2.6f, .6f, .7f), Herbs(.5f, .5f, 0, .85f));
            Cover(FloorName + " Rock", Paint("Rock"), 407, Tussocks(2.2f, .5f, .93f), Ferns(.35f, .7f), Stones(.5f, 1.6f, 30));
            Cover(FloorName + " Bank", Paint("Sand"), 512, Tussocks(1.8f, .75f, .8f), Herbs(.6f, .6f, 0, .8f), Stones(1.6f, 1.2f, 30), Sticks(.35f, .8f, 30, .1f), Fallen(.8f, 0));
        }
    }

    /// <summary>
    /// Light as a camera would find it on a clear afternoon: a sun and sky of the same air at their real strengths, haze between the hills, clouds with shadows, light bounced off the ground
    /// and shade in the corners. One undo step. Changes the scene's sky, fog and sun, so it is asked for rather than done with the land.
    /// </summary>
    public static void Light(IEditorContext editor)
    {
        using var group = editor.Undo.BeginGroup("Natural Light");
        var env = editor.Scenes.Active.Environment;
        var before = (env.Sky, env.SunFromTimeOfDay, env.Exposure, env.Haze, env.AirColor, env.Fog, env.AtmosphereFogScale, env.AerialPerspectiveLut, env.SkyViewLut, env.Ambient, env.PhysicalSkyLight, env.LandscapeBounce, env.CanopyShade, env.GroundColor,
            env.AmbientIntensity, env.WindStrength, env.WindGustiness, env.Clouds, env.CloudCoverage, env.CloudShadows, env.CloudShadowStrength, env.CloudBase, env.CloudThickness, env.CloudHigh, env.MultipleScattering);
        void On()
        {
            NaturalLook.Sky(env);
            editor.Scenes.MarkDirty();
        }
        void Off()
        {
            (env.Sky, env.SunFromTimeOfDay, env.Exposure, env.Haze, env.AirColor, env.Fog, env.AtmosphereFogScale, env.AerialPerspectiveLut, env.SkyViewLut, env.Ambient, env.PhysicalSkyLight, env.LandscapeBounce, env.CanopyShade, env.GroundColor,
                env.AmbientIntensity, env.WindStrength, env.WindGustiness, env.Clouds, env.CloudCoverage, env.CloudShadows, env.CloudShadowStrength, env.CloudBase, env.CloudThickness, env.CloudHigh, env.MultipleScattering) = before;
            editor.Scenes.MarkDirty();
        }
        editor.Undo.Execute("Natural Light", On, Off);

        if (editor.Scenes.Active.All().Select(e => e.Get<Light>()).FirstOrDefault(l => l is { Enabled: true, Kind: LightType.Directional }) is { } sun)
        {
            var was = (sun.Color, sun.Intensity, sun.Shadows, sun.ShadowStrength, sun.ShadowDistance, sun.ShadowResolution);
            editor.Undo.Execute("Sunlight",
                () => { NaturalLook.Sun(sun); editor.Scenes.MarkDirty(); },
                () => { (sun.Color, sun.Intensity, sun.Shadows, sun.ShadowStrength, sun.ShadowDistance, sun.ShadowResolution) = was; editor.Scenes.MarkDirty(); });
        }
        else
            editor.Scenes.CreateEntity(SunName, null, e =>
            {
                (e.Transform.Position, e.Transform.Rotation) = (new(0, 400, 0), new(-32, 250, 0));
                var light = new Light { Kind = LightType.Directional };
                NaturalLook.Sun(light);
                e.Add(light);
            });

        var old = editor.Scenes.Active.All().Where(e => e.Name is LookName or NaturalLook.VolumeName && e.Get<Volume>() is not null).ToList();
        if (old.Count > 0) editor.Scenes.Delete(old);
        editor.Scenes.CreateEntity(LookName, null, e => e.Add(NaturalLook.Effects()));
    }
}
