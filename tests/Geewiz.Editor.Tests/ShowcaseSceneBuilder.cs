using System.Numerics;
using Geewiz.Editor.Builtins;

namespace Geewiz.Editor.Tests;

/// <summary>
/// Builds the sample project's showcase scenes from code, to see the engine's look next to reference photographs: <b>Showcase Harbor</b> (a city across a bay at dusk),
/// <b>Showcase Beach</b> (a bright beach with towers behind it) and <b>Showcase Canyon</b> (red cliffs over a lake at the bottom and a smaller one above it). Runs only with
/// GEEWIZ_BUILD_SHOWCASE=harbor|beach|canyon (the scenes are files in the project: this is how they were made).
/// </summary>
public class ShowcaseSceneBuilder
{
    static float F(string name, float fallback) => float.TryParse(Environment.GetEnvironmentVariable(name), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : fallback;

    internal static string ProjectFolder()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Geewiz.sln"))) dir = dir.Parent;
        return Path.Combine(dir!.FullName, "samples", "SampleProject");
    }

    static Entity Add(Scene scene, string name, Vector3 position, Entity? parent = null, params Component[] components)
    {
        var entity = new Entity { Name = name };
        entity.Transform.Position = position;
        foreach (var c in components) entity.Add(c);
        scene.Attach(entity, parent);
        return entity;
    }

    [Fact]
    public void BuildAShowcaseScene()
    {
        var kind = Environment.GetEnvironmentVariable("GEEWIZ_BUILD_SHOWCASE");
        if (kind is not ("harbor" or "beach" or "canyon")) return;
        var project = ProjectFolder();
        Textures.ProjectRoot = project;
        Models.ProjectRoot = project;
        var scene = new Scene { Name = kind switch { "harbor" => "Showcase Harbor", "beach" => "Showcase Beach", _ => "Showcase Canyon" } };

        // ---------------------------------------------------------------- the land
        var style = kind == "canyon" ? TerrainStyle.CanyonDesert : TerrainStyle.Islands;
        var settings = TerrainSimulationSettings.For(style, (int)F("SEED", kind == "canyon" ? 7 : 3));
        settings.Resolution = 513;
        settings.Size = kind == "canyon" ? new Vector3(1400, 260, 1400) : new Vector3(1100, 120, 1100);
        settings.Iterations = (int)F("ITER", 26);
        if (kind != "canyon") { settings.Scale = F("SCALE", 3f); settings.Octaves = 6; settings.Talus = F("TALUS", 40); }
        var map = TerrainSimulator.Run(settings);
        var materials = TerrainPresets.Materials(style);
        if (kind == "canyon")
        {
            // Deeper rust and sandstone than the preset: red cliffs with tan bands between, and a dry earth the colour of the rock's own dust.
            foreach (var l in materials.Layers)
            {
                if (l.Name == "Red Rock") l.Color = new Vector4(F("RED", 0.46f), 0.22f, 0.14f, 1);
                if (l.Name == "Pale Rock") l.Color = new Vector4(0.7f, 0.5f, 0.34f, 1);
                if (l.Name == "Dry Earth") l.Color = new Vector4(0.52f, 0.36f, 0.24f, 1);
                if (l.Name == "Sand") l.Color = new Vector4(0.72f, 0.58f, 0.4f, 1);
            }
            foreach (var l in materials.Layers) if (l.Name == "Pale Rock") l.Color = new Vector4(F("PALE", 0.6f), 0.37f, 0.25f, 1);
            // Dry scrub and grass on the gentler slopes (the red cliffs stay bare): an olive layer where it is not too steep, patchy by the soil's wetness.
            materials.Layers.Add(new TerrainLayer { Name = "Scrub", Color = new Vector4(0.3f, 0.33f, 0.16f, 1), Tiling = 5 });
            var scrub = materials.Layers.Count - 1;
            materials.Rules.Insert(0, new TerrainMaterialRule("Scrub slopes", scrub, F("SCRUBW", 1.7f), new MaskRange(TerrainMask.Slope, 4, 40, 10), new MaskRange(TerrainMask.Wetness, F("SCRUBWET", 0.12f), 1, 0.2f)));
            materials.Rules.Insert(0, new TerrainMaterialRule("Lakeside green", scrub, 2.2f, new MaskRange(TerrainMask.Slope, 0, 30, 10), new MaskRange(TerrainMask.Height, 0, 0.14f, 0.05f)));
        }
        if (kind != "canyon")
        {
            // Weed on the shallow sea floor in patches (dark against the sand): the water shows it through itself.
            materials.Layers.Add(new TerrainLayer { Name = "Seagrass", Color = new Vector4(0.09f, 0.2f, 0.12f, 1), Tiling = 6 });
            materials.Rules.Insert(0, new TerrainMaterialRule("Seagrass", materials.Layers.Count - 1, 1.6f, new MaskRange(TerrainMask.Water, F("GRASSMIN", 1.2f), 10, 0.6f), new MaskRange(TerrainMask.Moisture, F("GRASSWET", 0.5f), 1, 0.15f)));
        }
        var terrain = new Terrain();
        terrain.ApplySimulation(map, materials);
        Add(scene, "Land", Vector3.Zero, null, terrain);
        var seaLevel = map.SeaLevel * map.Size.Y;
        if (kind == "canyon" && F("FAR", 1) > 0)
        {
            // The same country carried on to the horizon, joined to the land without a seam.
            terrain.ContinueBeyondEdges = true;
            terrain.BeyondDistance = F("BEYOND", 60000);
            terrain.BeyondVariation = F("VARY", 0.6f);
            terrain.BeyondGeography = (LandGeography)(int)F("GEO", (int)LandGeography.LikeTheTerrain);
            terrain.BeyondRelief = F("RELIEF", 0); terrain.BeyondFeature = F("FEATURE", 2200);
        }
        Console.WriteLine($"SHOWCASE {kind}: sea level {seaLevel:0.0}");

        var env = scene.Environment;
        env.Sky = SkyMode.Physical; env.SunFromTimeOfDay = false; env.Fog = FogMode.Atmosphere; env.Ambient = AmbientMode.Sky;
        env.Clouds = true; env.CloudCoverage = F("CLOUDS", kind == "harbor" ? 0.1f : 0.38f); env.CloudBase = 1800; env.CloudThickness = 1100;
        env.WindDirection = 40; env.WindSpeed = 7; env.WindStrength = 0.5f;

        // ---------------------------------------------------------------- water
        if (kind == "canyon")
        {
            // A lake in the bottom of the canyon, and a small one on the ledge above it: boxes at two heights, each filling the basin under it.
            (Vector3 Where, float Depth) lowest = (Vector3.Zero, float.MaxValue);
            for (var x = -600; x <= 600; x += 12) for (var z = -600; z <= 600; z += 12) { var h = terrain.HeightAt(new Vector3(x, 0, z)); if (h < lowest.Depth) lowest = (new Vector3(x, h, z), h); }
            var lakeLevel = lowest.Depth + F("LAKEDEPTH", 9);
            var lake = new WaterBody { Box = new Vector3(900, 40, 900), Quality = WaterQuality.High, Clarity = 5, ShallowColor = new Vector4(0.12f, 0.56f, 0.6f, 1), DeepColor = new Vector4(0.03f, 0.3f, 0.38f, 1), Reflection = F("REFL", 1f), Ripples = F("RIPPLE", 0.25f), WaveHeight = F("LAKEWAVE", 0.06f), WaveLength = 9 };
            Add(scene, "Lake", new Vector3(lowest.Where.X, lakeLevel - 20, lowest.Where.Z), null, lake);
            lake.FitToBasin(margin: 6, reach: 1.5f);
            Console.WriteLine($"SHOWCASE lake at {lowest.Where} level {lakeLevel:0.0}: {lake.Area:0} m², deepest {lake.DeepestPoint:0.0} m, box {lake.Box}");
        }
        else
        {
            var sea = new Water { Infinite = true, Radius = 100000, DepthArea = new Vector2(1100, 1100), MaxDepth = 45, WaveHeight = F("WAVEH", kind == "harbor" ? 0.7f : 1.0f), WaveLength = F("WAVEL", 22), Choppiness = 0.6f, Quality = WaterQuality.High, FoamAmount = 0.9f, Clarity = F("CLARITY", kind == "beach" ? 3.5f : 2.2f), ShallowColor = kind == "beach" ? new Vector4(0.08f, 0.78f, 0.74f, 1) : new Vector4(0.12f, 0.45f, 0.55f, 1), DeepColor = kind == "beach" ? new Vector4(0.02f, 0.3f, 0.42f, 1) : new Vector4(0.02f, 0.1f, 0.2f, 1), Reflection = 0.95f, Ripples = 0.8f };
            Add(scene, "Ocean", new Vector3(0, seaLevel - 0.15f, 0), null, sea);
            var floor = seaLevel - 45;
            Add(scene, "Sea Floor", new Vector3(0, floor, 0), null, new MeshRenderer { Shape = PrimitiveShape.Plane, Color = new Vector4(0.12f, 0.22f, 0.26f, 1), CastShadows = false }).Transform.Scale = new Vector3(300, 1, 300);
        }

        // ---------------------------------------------------------------- the city (harbor, beach): on the flattest, highest ground near the shore
        Vector3 cityAt = Vector3.Zero;
        if (kind != "canyon")
        {
            var best = (Score: float.MinValue, At: Vector3.Zero);
            for (var x = -420; x <= 420; x += 20)
                for (var z = -420; z <= 420; z += 20)
                {
                    var h = terrain.HeightAt(new Vector3(x, 0, z));
                    if (h < seaLevel + 2.5f || h > seaLevel + 40) continue;
                    var slope = 0f;
                    foreach (var (dx, dz) in new[] { (30, 0), (-30, 0), (0, 30), (0, -30) }) slope = MathF.Max(slope, MathF.Abs(terrain.HeightAt(new Vector3(x + dx, 0, z + dz)) - h));
                    var score = -slope * 3 - MathF.Abs(h - seaLevel - 7) * 0.6f;   // flat, and a few metres above the sea: low-lying, like a waterfront city
                    if (score > best.Score) best = (score, new Vector3(x, h, z));
                }
            cityAt = best.At;
            // A level platform for the city, a few metres above the sea, blended into the land round it (the way a waterfront is built up).
            var platform = seaLevel + F("PLATFORM", 7);
            var (halfW, halfD, blend) = (F("CITYW", 520) / 2, F("CITYD", 420) / 2, 70f);
            var res = terrain.Resolution;
            for (var gz = 0; gz < res; gz++)
                for (var gx = 0; gx < res; gx++)
                {
                    var x = (gx / (float)(res - 1) - 0.5f) * terrain.Size.X;
                    var z = (gz / (float)(res - 1) - 0.5f) * terrain.Size.Z;
                    var outside = MathF.Max(MathF.Abs(x - cityAt.X) - halfW, MathF.Abs(z - cityAt.Z) - halfD);
                    if (outside >= blend) continue;
                    var t = Math.Clamp(outside / blend, 0, 1);
                    var weight = outside <= 0 ? 1 : 1 - t * t * (3 - 2 * t);
                    var current = terrain.HeightAtGrid(gx, gz);
                    terrain.SetHeightAtGrid(gx, gz, current + (platform - current) * weight);
                }
            terrain.Refresh();
            cityAt.Y = platform;
            Console.WriteLine($"SHOWCASE city at {cityAt}");
            var city = new Skyline
            {
                Area = new Vector2(F("CITYW", 520), F("CITYD", 420)), BlockSize = F("BLOCK", 40), StreetWidth = 11, Seed = (int)F("CITYSEED", 4), MinHeight = F("CITYMIN", 16), MaxHeight = F("CITYMAX", 170),
                CoreBias = 0.75f, Density = 0.9f, MaxSlope = F("CITYSLOPE", 12), GlassShare = kind == "harbor" ? 0.7f : 0.4f, Variety = kind == "beach" ? 0.9f : 0.35f,
                LitWindows = kind == "harbor" ? 0.6f : 0.4f, Glow = F("GLOW", 1.8f),
                Concrete = kind == "beach" ? new Vector4(0.9f, 0.88f, 0.84f, 1) : new Vector4(0.62f, 0.6f, 0.58f, 1),
            };
            Add(scene, "City", new Vector3(cityAt.X, seaLevel, cityAt.Z), null, city);
            city.InstanceLayers();
            Console.WriteLine($"SHOWCASE city: {city.Buildings} buildings, {city.Triangles:N0} triangles, tallest {city.Tallest:0} m");
        }

        // ---------------------------------------------------------------- vegetation: trees and scrub scattered by height and slope, grass on the soil
        if (Environment.GetEnvironmentVariable("NOVEG") != "1")
        {
            var scatterFile = $"Assets/Scatter/{scene.Name} Trees.scatter";
            File.Delete(Path.Combine(project, scatterFile));
            Directory.CreateDirectory(Path.Combine(project, "Assets", "Scatter"));
            ScatterBrush Plant(string name, string tree, float weight, float minHeight, float maxHeight, float maxSlope, float spacing, float min, float max) => new()
            {
                Name = name, Tree = tree, TreeVariants = 5, Weight = weight, MinHeight = minHeight, MaxHeight = maxHeight, MaxSlope = maxSlope, Spacing = spacing, MinScale = min, MaxScale = max, Tilt = 2,
            };
            var lakeLevel = kind == "canyon" ? scene.Active<WaterBody>().First().Level : seaLevel;
            var density = F("TREES", 1f);
            var size = new Vector2(terrain.Size.X, terrain.Size.Z);
            if (kind == "canyon")
            {
                // Dry-country trees as .tree files: a low, spreading scrub oak with dusty olive leaves, and a juniper (dark blue-green, broad and ragged).
                Directory.CreateDirectory(Path.Combine(project, "Assets", "Trees"));
                var scrub = Trees.BuiltIn("Oak")!;
                scrub.Name = "Desert Scrub"; scrub.Height = 3.6f; scrub.TrunkRadius = 0.12f; scrub.Reach = 0.85f; scrub.Apical = 0.05f; scrub.BranchStart = 0.04f; scrub.Foliage = 420; scrub.LeafSize = 0.55f; scrub.GrowthCycles = 14; scrub.Shedding = 0.2f; scrub.Competition = 0.5f; scrub.TrunkStiffness = 0.45f; scrub.BranchSway = 1.1f; scrub.LeafFlutter = 0.8f;
                scrub.Leaf = new ShaderLayer { Shader = "Leaves", Properties = new() { ["Color"] = [0.36f, 0.38f, 0.17f, 1f], ["Sway"] = [1f], ["Flutter"] = [0.4f], ["Variation"] = [0.5f], ["CanopyShade"] = [0.35f], ["Translucency"] = [0.5f] } };
                File.WriteAllText(Path.Combine(project, "Assets", "Trees", "Desert Scrub.tree"), scrub.ToJson());
                var juniper = Trees.BuiltIn("Pine")!;
                juniper.Name = "Juniper"; juniper.Height = 6.5f; juniper.TrunkRadius = 0.2f; juniper.Apical = 0.45f; juniper.Reach = 0.42f; juniper.BranchStart = 0.08f; juniper.Foliage = 800; juniper.LeafSize = 1.0f; juniper.Shedding = 0.25f; juniper.TrunkStiffness = 0.6f; juniper.BranchSway = 0.7f; juniper.LeafFlutter = 0.4f;
                juniper.Leaf = new ShaderLayer { Shader = "Leaves", Properties = new() { ["Color"] = [0.17f, 0.28f, 0.2f, 1f], ["Sway"] = [0.7f], ["Flutter"] = [0.2f], ["Variation"] = [0.35f], ["CanopyShade"] = [0.5f], ["Translucency"] = [0.3f], ["Softness"] = [0.3f] } };
                File.WriteAllText(Path.Combine(project, "Assets", "Trees", "Juniper.tree"), juniper.ToJson());
            }
            PaintedInstances plants;
            if (kind == "canyon")
                plants = new PaintedInstances
                {
                    Data = scatterFile,
                    Palette =
                    [
                        Plant("Scrub", "Assets/Trees/Desert Scrub.tree", 3, lakeLevel + 0.6f, lakeLevel + 170, 55, 2.2f, 0.7f, 1.6f),
                        Plant("Junipers", "Assets/Trees/Juniper.tree", 2, lakeLevel + 1.5f, lakeLevel + 120, 42, 5f, 0.7f, 1.3f),
                        Plant("Oaks", "Oak", 1, lakeLevel + 0.8f, lakeLevel + 40, 32, 9f, 0.7f, 1.1f),
                    ],
                };
            else
                plants = new PaintedInstances
                {
                    Data = scatterFile,
                    Palette =
                    [
                        Plant("Palms", "Palm", 1, seaLevel + 0.8f, seaLevel + 9, 16, 5f, 0.9f, 1.3f),
                        Plant("Oaks", "Oak", 1, seaLevel + 6, seaLevel + 60, 36, 6f, 0.8f, 1.3f),
                        Plant("Birches", "Birch", 1, seaLevel + 10, seaLevel + 80, 34, 5f, 0.85f, 1.3f),
                        Plant("Pines", "Pine", 1, seaLevel + 28, seaLevel + 120, 44, 5f, 0.8f, 1.4f),
                        Plant("Bushes", "Bush", 1, seaLevel + 2f, seaLevel + 80, 42, 2.4f, 0.8f, 1.4f),
                    ],
                };
            Add(scene, "Vegetation", Vector3.Zero, null, plants);
            // Forests that spread rather than a sprinkle: groves where the ground suits each kind, gaps and clearings between.
            var growing = new GrowingGround(terrain, kind == "canyon" ? scene.Active<WaterBody>().First().Level : seaLevel);
            var grown = ForestSimulation.Grow(growing, [.. plants.Palette.Select(PlantSpecies.For)], (int)F("YEARS", 30), F("FOUNDERS", kind == "canyon" ? 90 : 120), 11,
                most: (int)((kind == "canyon" ? 9000 : 3000) * density));
            var luck = new RandomStream(5);
            var placed = new List<ScatterInstance>();
            foreach (var plant in grown)
            {
                if (growing.At(plant.At) is not { } g) continue;
                var brush = plants.Palette[plant.Species];
                var one = brush.Place(plant.Species, new Vector3(plant.At.X, g.Height, plant.At.Y), Vector3.UnitY, luck);
                var y = terrain.HeightAt(new Vector3(plant.At.X, 0, plant.At.Y)) - brush.Sink * one.Scale;
                placed.Add(one with { Position = one.Position with { Y = y }, Scale = one.Scale * (0.35f + 0.65f * plant.Grown) });
            }
            plants.Items.AddRange(placed);
            for (var b = 0; b < plants.Palette.Count; b++) Console.WriteLine($"SHOWCASE {plants.Palette[b].Name}: {plants.Items.Items.Count(i => i.Brush == b)}");
            if (kind == "canyon")
            {
                // Fallen rock: boulders and slabs of the cliffs' own red sandstone lying where the slopes ease off below them, and big crags on the steep ground.
                var modelFolder = Path.Combine(project, "Assets", "Models", "Canyon");
                Directory.CreateDirectory(modelFolder);
                (string Name, int Seed, float Roughness, float Flat)[] kinds = [("Boulder A", 21, 0.36f, 0.8f), ("Boulder B", 22, 0.42f, 0.65f), ("Slab", 23, 0.3f, 0.4f), ("Crag", 24, 0.55f, 1.0f), ("Stone", 25, 0.3f, 0.7f)];
                foreach (var (name, seed, roughness, flat) in kinds) File.WriteAllText(Path.Combine(modelFolder, name + ".obj"), RockGenerator.ToObj(RockGenerator.Generate(seed, roughness, flat), name));
                Models.Clear();
                Dictionary<string, float[]> RockLook() => new()
                {
                    ["Color"] = [0.5f, 0.27f, 0.17f, 1f], ["Variation"] = [0.35f], ["Roughness"] = [1.3f], ["Grain"] = [0.14f], ["Moss"] = [0f], ["Dark"] = [0.3f], ["GroundBlend"] = [0.3f], ["Height"] = [1.2f],
                    ["FadeStart"] = [4000f], ["FadeEnd"] = [5000f], ["Smoothness"] = [0.1f],
                };
                ScatterBrush Rock(string name, float weight, float min, float max, float minSlope, float maxSlope, float spacing) => new()
                {
                    Name = name, Model = $"Assets/Models/Canyon/{name}.obj", Shader = "Detail", Properties = RockLook(), Weight = weight, MinScale = min, MaxScale = max, Sink = 0.2f, Tilt = 8, AlignToSlope = true,
                    Spacing = spacing, MinSlope = minSlope, MaxSlope = maxSlope, MinHeight = lakeLevel - 1f, MaxHeight = lakeLevel + 200,
                    Levels = [new() { Distance = 90, Detail = 0.35f }, new() { Distance = 260, Detail = 0.12f }],
                };
                var rocks = new PaintedInstances
                {
                    Data = "Assets/Scatter/Canyon Rocks.scatter",
                    Palette = [Rock("Boulder A", 3, 3.5f, 11f, 8, 50, 8), Rock("Boulder B", 3, 3f, 10f, 8, 50, 8), Rock("Slab", 2, 4.5f, 12f, 5, 40, 10), Rock("Crag", 3, 8f, 24f, 35, 90, 18), Rock("Stone", 4, 0.8f, 2.6f, 0, 55, 3)],
                };
                Add(scene, "Rocks", Vector3.Zero, null, rocks);
                var rockCounts = new[] { 220, 220, 140, 220, 700 };
                for (var b = 0; b < rockCounts.Length; b++)
                {
                    for (var round = 0; round < 40 && rocks.Items.Items.Count(i => i.Brush == b) < (int)(rockCounts[b] * F("ROCKS", 1f)); round++) rocks.Fill(size, 400, 500 + 100 * b + round * 13, b);
                    Console.WriteLine($"SHOWCASE {rocks.Palette[b].Name}: {rocks.Items.Items.Count(i => i.Brush == b)}");
                }
                rocks.Items.Save(Path.Combine(project, "Assets/Scatter/Canyon Rocks.scatter"));
            }
            // Keep the city's streets free of trees (palms along its waterfront edge stay).
            if (kind != "canyon")
                plants.Items.RemoveWhere(i => MathF.Abs(i.Position.X - cityAt.X) < F("CITYW", 520) / 2 - 20 && MathF.Abs(i.Position.Z - cityAt.Z) < F("CITYD", 420) / 2 - 20);
            plants.Items.Save(Path.Combine(project, scatterFile));

            // Grass on the soil: green on the island, dry and sparse in the canyon.
            if (kind != "canyon")
            {
                var jungle = terrain.Layers.FindIndex(l => l.Name == "Jungle Floor");
                Add(scene, "Grass", Vector3.Zero, null, new Grass { Area = size, Clustering = 0.8f, Layer = jungle, MaxSlope = 40, MinHeight = seaLevel + 3.2f, Distance = 120, Density = 8, Blades = 8, Height = 0.55f, FlowerDensity = 1.2f, FlowerDistance = 55, FlowerPatchStrength = 0.9f });
            }
        }

        // ---------------------------------------------------------------- the camera
        var cam = Environment.GetEnvironmentVariable("CAM") is { } given ? given.Split(',').Select(float.Parse).ToArray() : null;
        Vector3 at; float yaw, pitch;
        if (cam is { Length: >= 5 }) { at = new Vector3(cam[0], cam[1], cam[2]); yaw = cam[3]; pitch = cam[4]; }
        else if (kind == "canyon")
        {
            var lake = scene.Active<WaterBody>().First();
            var shore = lake.Shore;
            var middle = shore.Count > 0 ? new Vector3(shore.Average(x => x.A.X), 0, shore.Average(x => x.A.Z)) : lake.Entity!.Transform.WorldPosition();
            // Back off from the lake's middle, up above the ground, and look at it.
            at = new Vector3(middle.X + F("CAMX", 0), lake.Level + F("CAMH", 120), middle.Z + F("CAMZ", 330)); yaw = F("YAW", 0); pitch = F("PITCH", -17);
            while (terrain.HeightAt(at) > at.Y - 4) at.Y += 6;
        }
        else
        {
            // From the sea, looking at the city across the water: the direction from the city with the most open water.
            var (bestDirection, bestClear) = (Vector3.UnitX, -1);
            for (var degrees = 0; degrees < 360; degrees += 10)
            {
                var d = new Vector3(MathF.Cos(degrees * MathF.PI / 180), 0, MathF.Sin(degrees * MathF.PI / 180));
                var clear = 0;
                for (var r = 60; r <= 700; r += 20)
                {
                    var p = cityAt + d * r;
                    if (MathF.Abs(p.X) > 540 || MathF.Abs(p.Z) > 540) { clear += 3; continue; }       // off the map's edge is open sea too
                    if (terrain.HeightAt(p) < seaLevel - 0.5f) clear++; else if (r > 100) break;
                }
                if (clear > bestClear) (bestDirection, bestClear) = (d, clear);
            }
            at = cityAt + bestDirection * F("BACK", 430); at.Y = seaLevel + F("CAMH", kind == "harbor" ? 38 : 30);
            yaw = MathF.Atan2(bestDirection.X, bestDirection.Z) * 180 / MathF.PI + F("YAW", 0); pitch = F("PITCH", -3);
            Console.WriteLine($"SHOWCASE open water {bestClear} cells towards {bestDirection}");
        }
        if (kind == "beach" && F("ZONE", 1) > 0)
        {
            // A patch of green, silty water in the shallows by the city (a stream mouth, a weedy channel): murkier, and the bottom fades out in it. It sits over the shallow sea
            // nearest the city that is wide enough to show it.
            Vector3? best = null; var bestScore = float.MaxValue;
            for (var x = -500; x <= 500; x += 20)
                for (var z = -500; z <= 500; z += 20)
                {
                    var d = terrain.HeightAt(new Vector3(x, 0, z)) - seaLevel;
                    if (d > -1.5f || d < -7) continue;
                    var score = Vector3.Distance(new Vector3(x, 0, z), cityAt) + F("ZOFF", 0) * MathF.Abs(x - z) * 0.01f;
                    if (score < bestScore && score > F("ZMIN", 110)) { bestScore = score; best = new Vector3(x, seaLevel, z); }
                }
            if (best is { } where) Add(scene, "Murky Water", where, null, new WaterZone { Size = new Vector3(F("ZS", 130), 10, F("ZS", 130)), Murk = F("ZMURK", 0.8f), Edge = 35 });
            Console.WriteLine($"SHOWCASE murky zone at {best}, ground there {(best is { } w ? terrain.HeightAt(w) : 0):0.0}, sea {seaLevel:0.0}, city {cityAt}");
        }
        Add(scene, "Main Camera", at, null, new Camera { FieldOfView = F("FOV", 60), NearClip = 0.3f, FarClip = kind == "canyon" ? 12000 : 6000, Antialiasing = Antialiasing.FXAA, PhysicalLens = F("PHYS", 1) > 0, FocalLength = F("FOCAL", 22), SensorHeight = 24, AutoExposure = true, ExposureCompensation = F("COMP", kind == "harbor" ? -1.0f : kind == "beach" ? 1.1f : -0.3f), Aperture = F("APERTURE", 8) }).Transform.Rotation = new Vector3(pitch, yaw, 0);

        // ---------------------------------------------------------------- light
        var sunPitch = F("ELEV", kind == "harbor" ? -4.5f : kind == "beach" ? 31f : 14f);
        var sunYaw = F("SUNYAW", kind == "harbor" ? yaw : kind == "beach" ? yaw + 195 : 130);   // behind the city for the dusk, behind the camera for the day
        var sun = Add(scene, "Sun", new Vector3(0, 100, 0), null, new Light
        {
            Kind = LightType.Directional,
            Color = kind == "harbor" ? new Vector4(1f, 0.55f, 0.32f, 1) : kind == "beach" ? new Vector4(1f, 0.95f, 0.86f, 1) : new Vector4(1f, 0.82f, 0.62f, 1),
            Intensity = F("SUNI", kind == "harbor" ? 0.4f : kind == "beach" ? 3.2f : 2.4f),
            Shadows = ShadowMode.Soft, ShadowStrength = 0.9f, ShadowResolution = ShadowResolution.VeryHigh, ShadowDistance = 400, ShadowBias = 0.05f,
        });
        sun.Transform.Rotation = new Vector3(-sunPitch, sunYaw + 180, 0);
        env.Haze = F("HAZE", kind == "canyon" ? 0.2f : kind == "harbor" ? 1.0f : 0.4f); env.AtmosphereFogScale = F("FOGSCALE", kind == "canyon" ? 12 : 40); env.GroundColor = kind == "canyon" ? new Vector4(0.55f, 0.36f, 0.25f, 1) : new Vector4(0.5f, 0.52f, 0.5f, 1); env.AmbientIntensity = F("AMBI", kind == "harbor" ? 1.5f : kind == "beach" ? 0.42f : 0.5f);

        Add(scene, "Global Volume", Vector3.Zero, null, new Volume
        {
            IsGlobal = true,
            Exposure = new ExposureOverride { Active = true, Mode = ExposureMode.Fixed, Compensation = F("EXPO", kind == "harbor" ? 0.9f : kind == "beach" ? -0.7f : -0.9f) },
            Tonemapping = new TonemappingOverride { Active = true, Mode = Tonemapping.ACES },
            Bloom = new BloomOverride { Active = true, Intensity = F("BLOOM", kind == "harbor" ? 0.9f : 0.4f), Threshold = kind == "harbor" ? 1.2f : 2f, Scatter = 0.75f, Tint = new Vector4(1f, 0.92f, 0.85f, 1) },
            ColorAdjustments = new ColorAdjustmentsOverride { Active = true, Contrast = 14, Saturation = kind == "harbor" ? 18 : 12, ColorFilter = new Vector4(1f, 0.97f, 0.93f, 1) },
            Vignette = new VignetteOverride { Active = true, Intensity = 0.25f, Smoothness = 0.5f },
            AmbientOcclusion = new AmbientOcclusionOverride { Active = true, Intensity = 0.8f, Radius = 0.9f },
            ScreenSpaceReflections = new ScreenSpaceReflectionsOverride { Active = true, Intensity = F("SSR", kind == "harbor" ? 0.9f : 0.4f), MaxDistance = F("SSRDIST", kind == "harbor" ? 400 : 60) },
            VolumetricFog = new VolumetricFogOverride { Active = true, Density = F("FOG", kind == "canyon" ? 0.0006f : 0.0015f), Anisotropy = 0.7f, Intensity = 1.1f, MaxDistance = F("FOGMAX", 140), Distant = F("DISTANT", kind == "canyon" ? 0.04f : kind == "harbor" ? 0.1f : 0.08f), BaseHeight = seaLevel + 6, HeightFalloff = 0.02f, Ambient = 0.5f, Tint = new Vector4(1f, 0.93f, 0.85f, 1), LocalLights = true },
        });

        if (Environment.GetEnvironmentVariable("NOFOG") == "1") { env.Fog = FogMode.Off; foreach (var v in scene.Active<Volume>()) v.VolumetricFog = new VolumetricFogOverride { Active = false }; }

        foreach (var land in scene.Active<Terrain>()) land.PrepareToSave();   // a terrain with more than four layers is saved as a folder of tiles, which this writes
        var file = Path.Combine(project, "Assets", "Scenes", scene.Name + ".scene");
        File.WriteAllText(file, SceneFile.Serialize(scene));
        var meta = file + ".meta";
        if (!File.Exists(meta)) File.Copy(Path.Combine(project, "Assets", "Scenes", "Terrain Demo.scene.meta"), meta);
        Console.WriteLine($"SHOWCASE wrote {file} ({new FileInfo(file).Length / 1024} KB); camera {at} yaw {yaw:0} pitch {pitch:0}");
    }
}
