using System.Numerics;
using Geewiz.Editor.Builtins;

using Geewiz.Editor;

namespace Geewiz.Editor.Tests;

/// <summary>
/// Builds the sample project's <b>Island</b> scene (Assets/Scenes/Island.scene), its rock models and scatter files, from code: an eroded island (the terrain simulator), an
/// ocean, sand, jungle, grass with flowers, forests of the generated trees, ground cover under them, boulders, a dock with a boat and a campfire, golden-hour light with
/// volumetric shafts and post-processing. Runs only with GEEWIZ_BUILD_ISLAND=1 (the scene is a file in the project: this is how it was made, and how to remake it).
/// </summary>
public class IslandSceneBuilder
{
    static float F(string name, float fallback) => float.TryParse(Environment.GetEnvironmentVariable(name), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : fallback;

    static string ProjectFolder()
    {
        // (GEEWIZ_ISLAND_PROJECT: build into another copy of the project, to compare with the one checked in.)
        if (Environment.GetEnvironmentVariable("GEEWIZ_ISLAND_PROJECT") is { Length: > 0 } other) return other;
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
    public void BuildTheIslandScene()
    {
        if (Environment.GetEnvironmentVariable("GEEWIZ_BUILD_ISLAND") != "1") return;
        var project = ProjectFolder();
        Textures.ProjectRoot = project;
        Models.ProjectRoot = project;
        // Start clean: the scatter files (a painted layer reads its file when it is made) of an earlier build would be added to.
        foreach (var file in new[] { "Island Trees.scatter", "Island Rocks.scatter" }) File.Delete(Path.Combine(project, "Assets", "Scatter", file));
        var scene = new Scene { Name = "Island" };

        // ---------------------------------------------------------------- the land
        var settings = TerrainSimulationSettings.For(TerrainStyle.Islands, (int)F("SEED", 3));
        settings.Resolution = 513;
        settings.Size = new Vector3(800, 130, 800);
        settings.Iterations = (int)F("ITER", 28);
        settings.Scale = F("SCALE", 3f); settings.Octaves = (int)F("OCT", 6); settings.Talus = F("TALUS", 40);
        var map = TerrainSimulator.Run(settings);
        var materials = TerrainPresets.Materials(TerrainStyle.Islands);
        // A warmer, brighter sand and a lusher floor than the preset's.
        foreach (var l in materials.Layers)
        {
            if (l.Name == "Sand") l.Color = new Vector4(0.93f, 0.84f, 0.64f, 1);
            if (l.Name == "Jungle Floor") l.Color = new Vector4(0.2f, 0.4f, 0.14f, 1);
            if (l.Name == "Mud") l.Color = new Vector4(0.26f, 0.3f, 0.14f, 1);
        }
        // The beach is sand a few metres above the sea and the jungle starts above it (the preset blends them over a wide band that reads as olive).
        foreach (var rule in materials.Rules)
        {
            if (rule.Name == "Beach") rule.Conditions = [new(TerrainMask.Height, 0, 0.215f, 0.02f), new(TerrainMask.Slope, 0, 22, 8)];
            if (rule.Name == "Jungle") rule.Conditions = [new(TerrainMask.Slope, 0, 34, 8), new(TerrainMask.Height, 0.235f, 1, 0.02f)];
        }
        var terrain = new Terrain();
        terrain.ApplySimulation(map, materials);
        var seaLevel = map.SeaLevel * map.Size.Y;
        var land = Add(scene, "Island", Vector3.Zero, null, terrain);
        int Layer(string name) => terrain.Layers.FindIndex(l => l.Name == name);
        int jungle = Layer("Jungle Floor"), sand = Layer("Sand");

        // ---------------------------------------------------------------- the sea
        var sea = new Water { Infinite = true, Radius = 100000, DepthArea = new Vector2(900, 900), MaxDepth = 45, WaveHeight = F("WAVEH", 1.3f), WaveLength = F("WAVEL", 26), Choppiness = F("CHOP", 0.65f), Quality = WaterQuality.High, FoamAmount = 0.9f, Clarity = F("CLARITY", 2.2f), ShallowColor = new Vector4(0.1f, 0.62f, 0.66f, 1), DeepColor = new Vector4(0.02f, 0.24f, 0.34f, 1), Reflection = F("REFL", 0.9f), Ripples = F("RIPPLES", 0.8f), Scatter = F("SCATTER", 0.9f) };
        Add(scene, "Ocean", new Vector3(0, seaLevel - 0.15f, 0), null, sea);
        // The sea floor goes on past the edge of the terrain (so the fog has a surface to stop at there too, and the water gets deep): a big plane the colour of the sand under the water.
        var floorHeight = float.MaxValue;
        for (var i = -396; i <= 396; i += 6) foreach (var (x, z) in new[] { (i, 396), (i, -396), (396, i), (-396, i) }) floorHeight = MathF.Min(floorHeight, terrain.HeightAt(new Vector3(x, 0, z)));
        floorHeight = MathF.Min(floorHeight, seaLevel - 45);
        var landRadius = 0f;
        for (var x = -396; x <= 396; x += 8) for (var z = -396; z <= 396; z += 8) if (terrain.HeightAt(new Vector3(x, 0, z)) > seaLevel) landRadius = MathF.Max(landRadius, MathF.Sqrt(x * x + z * z));
        Console.WriteLine($"ISLAND sea floor at the edge {floorHeight:0.0}, land reaches {landRadius:0} m from the middle");
        Add(scene, "Sea Floor", new Vector3(0, floorHeight - 0.05f, 0), null, new MeshRenderer { Shape = PrimitiveShape.Plane, Color = new Vector4(0.12f, 0.22f, 0.26f, 1), CastShadows = false }).Transform.Scale = new Vector3(300, 1, 300);

        // ---------------------------------------------------------------- where the shore is: the gentlest beach faces the dock
        (float Angle, float Radius, float Slope) beach = (0, 0, 99);
        for (var degrees = 0; degrees < 360; degrees += 5)
        {
            var (dx, dz) = (MathF.Cos(degrees * MathF.PI / 180), MathF.Sin(degrees * MathF.PI / 180));
            float? found = null;
            for (var r = 392f; r > 20; r -= 1)
                if (terrain.HeightAt(new Vector3(dx * r, 0, dz * r)) > seaLevel + 0.4f) { found = r; break; }
            if (found is not { } at) continue;
            var higher = terrain.HeightAt(new Vector3(dx * (at - 14), 0, dz * (at - 14)));
            var offshore = terrain.HeightAt(new Vector3(dx * (at + 14), 0, dz * (at + 14)));
            var slope = MathF.Abs(higher - offshore) / 28;
            if (slope < beach.Slope && Environment.GetEnvironmentVariable("ANGLE") is null) beach = (degrees, at, slope);
        }
        if (Environment.GetEnvironmentVariable("ANGLE") is { } forced)
        {
            var degrees = float.Parse(forced);
            var (dx, dz) = (MathF.Cos(degrees * MathF.PI / 180), MathF.Sin(degrees * MathF.PI / 180));
            for (var r = 392f; r > 20; r -= 1) if (terrain.HeightAt(new Vector3(dx * r, 0, dz * r)) > seaLevel + 0.4f) { beach = (degrees, r, 0); break; }
        }
        Console.WriteLine($"ISLAND sea {seaLevel:0.0} beach angle {beach.Angle} radius {beach.Radius} slope {beach.Slope:0.00}");

        // ---------------------------------------------------------------- the rocks (generated models, saved as files)
        var modelFolder = Path.Combine(project, "Assets", "Models", "Island");
        Directory.CreateDirectory(modelFolder);
        (string Name, int Seed, float Roughness, float Flat)[] rockKinds = [("Boulder A", 11, 0.34f, 0.75f), ("Boulder B", 12, 0.4f, 0.65f), ("Slab", 13, 0.28f, 0.42f), ("Crag", 14, 0.55f, 1.0f), ("Boulder C", 15, 0.36f, 0.85f), ("Stone", 16, 0.3f, 0.7f)];
        foreach (var (name, seed, roughness, flat) in rockKinds) File.WriteAllText(Path.Combine(modelFolder, name + ".obj"), RockGenerator.ToObj(RockGenerator.Generate(seed, roughness, flat), name));
        Models.Clear();

        ShaderLayer RockLook(float moss) => new()
        {
            Shader = "Detail",
            Properties = new()
            {
                ["Color"] = [0.5f, 0.47f, 0.43f, 1f], ["Variation"] = [0.3f], ["Roughness"] = [1.3f], ["Grain"] = [0.14f], ["Moss"] = [moss], ["MossColor"] = [0.3f, 0.5f, 0.17f, 1f],
                ["Dark"] = [0.35f], ["GroundBlend"] = [0.2f], ["Height"] = [1.2f], ["FadeStart"] = [4000f], ["FadeEnd"] = [5000f], ["Smoothness"] = [0.12f],
            },
        };
        ScatterBrush Rock(string name, float weight, float min, float max, float minSlope, float maxSlope, float minHeight, float maxHeight, float moss, float spacing) => new()
        {
            Name = name, Model = $"Assets/Models/Island/{name}.obj", Shader = "Detail", Properties = RockLook(moss).Properties, Weight = weight, MinScale = min, MaxScale = max, Sink = 0.18f, Tilt = 8,
            AlignToSlope = true, Spacing = spacing, MinSlope = minSlope, MaxSlope = maxSlope, MinHeight = minHeight, MaxHeight = maxHeight,
            Levels = [new() { Distance = 80, Detail = 0.35f }, new() { Distance = 220, Detail = 0.12f }],
        };
        var rocks = new PaintedInstances
        {
            Data = "Assets/Scatter/Island Rocks.scatter",
            Palette =
            [
                Rock("Boulder A", 3, 1.6f, 4.2f, 0, 55, seaLevel - 1.5f, seaLevel + 4, 0.2f, 5),     // on the beach and in the shallows
                Rock("Boulder B", 3, 1.4f, 3.6f, 0, 55, seaLevel - 1.5f, seaLevel + 5, 0.15f, 5),
                Rock("Slab", 2, 1.8f, 4.5f, 0, 40, seaLevel - 1f, seaLevel + 3, 0.1f, 6),
                Rock("Stone", 4, 0.4f, 1f, 0, 45, seaLevel - 0.6f, seaLevel + 6, 0.25f, 2.5f),
                Rock("Crag", 3, 2f, 6f, 30, 90, seaLevel + 4, seaLevel + 120, 0.5f, 9),             // on the cliffs
                Rock("Boulder C", 3, 1.2f, 3.5f, 22, 90, seaLevel + 6, seaLevel + 120, 0.55f, 7),
            ],
        };
        var rockEntity = Add(scene, "Rocks", Vector3.Zero, null, rocks);

        // ---------------------------------------------------------------- the trees
        ScatterBrush Tree(string name, string tree, float weight, float minHeight, float maxHeight, float maxSlope, float spacing, float min, float max) => new()
        {
            Name = name, Tree = tree, TreeVariants = 5, Weight = weight, MinHeight = minHeight, MaxHeight = maxHeight, MaxSlope = maxSlope, Spacing = spacing, MinScale = min, MaxScale = max, Tilt = 2,
        };
        var trees = new PaintedInstances
        {
            Data = "Assets/Scatter/Island Trees.scatter",
            Palette =
            [
                Tree("Palms", "Palm", 1, seaLevel + 0.8f, seaLevel + 5.5f, 14, 5.5f, 0.85f, 1.25f),
                Tree("Oaks", "Oak", 1, seaLevel + 4f, seaLevel + 55, 36, 6f, 0.8f, 1.3f),
                Tree("Birches", "Birch", 1, seaLevel + 9, seaLevel + 75, 34, 4.5f, 0.85f, 1.3f),
                Tree("Pines", "Pine", 1, seaLevel + 25, seaLevel + 120, 44, 5f, 0.8f, 1.4f),
                Tree("Bushes", "Bush", 1, seaLevel + 2f, seaLevel + 80, 42, 2.2f, 0.8f, 1.4f),
            ],
        };
        var treeEntity = Add(scene, "Forest", Vector3.Zero, null, trees);

        int FillTo(PaintedInstances layer, int brush, int target, int seed)
        {
            for (var round = 0; round < 40 && layer.Items.Items.Count(i => i.Brush == brush) < target; round++) layer.Fill(new Vector2(800, 800), 400, seed + round * 17, brush);
            return layer.Items.Items.Count(i => i.Brush == brush);
        }
        var density = F("TREES", 1f);
        Console.WriteLine($"ISLAND palms {FillTo(trees, 0, (int)(70 * density), 100)} oaks {FillTo(trees, 1, (int)(520 * density), 200)} birches {FillTo(trees, 2, (int)(260 * density), 300)} pines {FillTo(trees, 3, (int)(520 * density), 400)} bushes {FillTo(trees, 4, (int)(600 * density), 500)}");
        Console.WriteLine($"ISLAND rocks {FillTo(rocks, 0, 26, 600)} {FillTo(rocks, 1, 26, 700)} {FillTo(rocks, 2, 14, 800)} {FillTo(rocks, 3, 90, 900)} {FillTo(rocks, 4, 70, 1000)} {FillTo(rocks, 5, 60, 1100)}");
        // Keep the beach by the dock open: no trees or rocks within a few metres of the camera, the dock and the fire.
        var clear = new List<(Vector3 At, float Radius)>();
        {
            var (c0, s0) = (MathF.Cos(beach.Angle * MathF.PI / 180), MathF.Sin(beach.Angle * MathF.PI / 180));
            var o = new Vector3(c0, 0, s0);
            var a = new Vector3(-s0, 0, c0);
            var at = o * (beach.Radius - 6);
            clear.Add((at, 9f)); clear.Add((at - o * 10, 14f)); clear.Add((at + o * 13, 9f)); clear.Add((o * (beach.Radius - 12) + a * -9, 6f));
        }
        foreach (var layer in new[] { trees, rocks })
            layer.Items.RemoveWhere(i => clear.Any(c => Vector2.Distance(new Vector2(i.Position.X, i.Position.Z), new Vector2(c.At.X, c.At.Z)) < c.Radius));
        Directory.CreateDirectory(Path.Combine(project, "Assets", "Scatter"));
        trees.Items.Save(Path.Combine(project, trees.Data!));
        rocks.Items.Save(Path.Combine(project, rocks.Data!));

        // ---------------------------------------------------------------- grass, flowers, ground cover
        Add(scene, "Grass", Vector3.Zero, null, new Grass
        {
            Area = new Vector2(800, 800), Layer = jungle, MaxSlope = 40, MinHeight = seaLevel + 3.2f, Distance = 95, Density = 8, Blades = 8, Height = 0.55f, FlowerDensity = 1.6f, FlowerDistance = 55, FlowerPatchStrength = 0.9f,
        });
        var floor = new GroundCover { Area = new Vector2(800, 800), Layer = jungle, MinHeight = seaLevel + 4.5f, MaxSlope = 38, Layers = [CoverLayer.Preset(CoverKind.Ferns), CoverLayer.Preset(CoverKind.Litter), CoverLayer.Preset(CoverKind.Mushrooms), CoverLayer.Preset(CoverKind.Branches), CoverLayer.Preset(CoverKind.Clover)] };
        floor.Layers[0].Density = 0.6f; floor.Layers[2].Density = 0.16f; floor.Layers[3].Density = 0.12f;
        Add(scene, "Forest Floor", Vector3.Zero, null, floor);
        var shore = new GroundCover { Area = new Vector2(800, 800), Layer = sand, MinHeight = seaLevel - 0.3f, MaxSlope = 35, Layers = [CoverLayer.Preset(CoverKind.Pebbles), CoverLayer.Preset(CoverKind.Branches)] };
        shore.Layers[0].Density = 0.22f; shore.Layers[0].UnderTrees = 0; shore.Layers[0].Material.Properties["Color"] = [0.78f, 0.75f, 0.7f, 1f]; shore.Layers[0].Material.Properties["Roughness"] = [0.5f]; shore.Layers[0].Material.Properties["Variation"] = [0.45f]; shore.Layers[0].Material.Properties["Dark"] = [0.15f]; shore.Layers[0].Material.Properties["Moss"] = [0.1f]; shore.Layers[1].Density = 0.05f; shore.Layers[1].UnderTrees = 0;
        Add(scene, "Shore Stones", Vector3.Zero, null, shore);

        // ---------------------------------------------------------------- the dock, a boat, a campfire
        var (cos, sin) = (MathF.Cos(beach.Angle * MathF.PI / 180), MathF.Sin(beach.Angle * MathF.PI / 180));
        var outward = new Vector3(cos, 0, sin);
        var across = new Vector3(-sin, 0, cos);
        var root = outward * (beach.Radius - 6);
        root.Y = terrain.HeightAt(root);
        var dockYaw = MathF.Atan2(outward.X, -outward.Z) * 180 / MathF.PI;         // forward is (sin yaw, -cos yaw)
        var dock = Add(scene, "Dock", new Vector3(root.X, seaLevel + 0.55f, root.Z));
        dock.Transform.Rotation = new Vector3(0, dockYaw, 0);
        var wood = new Vector4(0.42f, 0.3f, 0.2f, 1);
        var length = 26f;
        for (var i = 0; i < (int)(length / 0.42f); i++)
            Add(scene, $"Plank {i}", new Vector3(0, 0, -i * 0.42f), dock, new MeshRenderer { Shape = PrimitiveShape.Cube, Color = wood * new Vector4(0.9f + 0.1f * ((i * 7) % 5) / 4f, 0.9f + 0.1f * ((i * 3) % 4) / 3f, 1, 1) }).Transform.Scale = new Vector3(2.1f, 0.09f, 0.38f);
        for (var i = 0; i < 9; i++)
            foreach (var side in new[] { -1f, 1f })
                Add(scene, $"Post {i}", new Vector3(side * 1.0f, -0.9f, -i * 3.2f), dock, new MeshRenderer { Shape = PrimitiveShape.Cylinder, Color = wood * 0.7f }).Transform.Scale = new Vector3(0.22f, 2.6f, 0.22f);
        foreach (var side in new[] { -1f, 1f })
            Add(scene, "Beam", new Vector3(side * 1.0f, -0.12f, -length * 0.5f), dock, new MeshRenderer { Shape = PrimitiveShape.Cube, Color = wood * 0.8f }).Transform.Scale = new Vector3(0.2f, 0.2f, length);
        var lantern = Add(scene, "Lantern", new Vector3(1.0f, 1.05f, -length + 0.4f), dock);
        // The glass is the light (a glowing sphere). 40 reads as a lit lantern by day: one as bright at a metre as a point light of 4.5 would be near 370, a glare.
        Add(scene, "Lantern Glass", Vector3.Zero, lantern, new MeshRenderer { Shape = PrimitiveShape.Sphere, Color = new Vector4(1f, 0.75f, 0.4f, 1), CastShadows = false },
            new Light { Kind = LightType.Mesh, Color = new Vector4(1f, 0.7f, 0.35f, 1), Intensity = 40, Range = 14, Shadows = ShadowMode.None, GlowingMesh = true }).Transform.Scale = new Vector3(0.22f);
        Add(scene, "Lantern Post", new Vector3(0, -0.6f, 0), lantern, new MeshRenderer { Shape = PrimitiveShape.Cylinder, Color = wood * 0.6f }).Transform.Scale = new Vector3(0.09f, 1.2f, 0.09f);

        var boatAt = root + outward * (length * 0.5f) + across * 4.5f;
        var boat = Add(scene, "Rowing Boat", new Vector3(boatAt.X, seaLevel + 0.25f, boatAt.Z), null, new Rigidbody { Mass = 300 }, new Collider { Shape = ColliderShape.Box, Size = new Vector3(3.2f, 0.5f, 1.3f) }, new Buoyant());
        boat.Transform.Rotation = new Vector3(0, dockYaw + 18, 0);
        var hullColour = new Vector4(0.5f, 0.32f, 0.18f, 1);
        Add(scene, "Hull Bottom", new Vector3(0, -0.12f, 0), boat, new MeshRenderer { Shape = PrimitiveShape.Cube, Color = hullColour * 0.8f }).Transform.Scale = new Vector3(3.0f, 0.1f, 0.9f);
        foreach (var side in new[] { -1f, 1f })
        {
            Add(scene, "Hull Side", new Vector3(0, 0.02f, side * 0.5f), boat, new MeshRenderer { Shape = PrimitiveShape.Cube, Color = hullColour }).Transform.Rotation = new Vector3(side * 14, 0, 0);
            boat.Children[^1].Transform.Scale = new Vector3(3.1f, 0.42f, 0.07f);
            Add(scene, "Bow Side", new Vector3(1.55f, 0.02f, side * 0.24f), boat, new MeshRenderer { Shape = PrimitiveShape.Cube, Color = hullColour }).Transform.Rotation = new Vector3(side * 10, -side * 28, 0);
            boat.Children[^1].Transform.Scale = new Vector3(0.62f, 0.4f, 0.07f);
        }
        Add(scene, "Stern", new Vector3(-1.5f, 0.02f, 0), boat, new MeshRenderer { Shape = PrimitiveShape.Cube, Color = hullColour * 0.9f }).Transform.Scale = new Vector3(0.07f, 0.4f, 1.0f);
        Add(scene, "Oar", new Vector3(0.2f, 0.3f, 0.9f), boat, new MeshRenderer { Shape = PrimitiveShape.Cylinder, Color = wood * 1.1f }).Transform.Rotation = new Vector3(0, 0, 80);
        boat.Children[^1].Transform.Scale = new Vector3(0.05f, 1.2f, 0.05f);
        Add(scene, "Seat", new Vector3(0, 0.28f, 0.2f), boat, new MeshRenderer { Shape = PrimitiveShape.Cube, Color = wood }).Transform.Scale = new Vector3(0.3f, 0.06f, 1.2f);
        Add(scene, "Seat Stern", new Vector3(0, 0.28f, -1.0f), boat, new MeshRenderer { Shape = PrimitiveShape.Cube, Color = wood }).Transform.Scale = new Vector3(0.3f, 0.06f, 1.2f);

        // The campfire on the sand, to one side of the dock.
        var firePoint = outward * (beach.Radius - 12) + across * -9;
        firePoint.Y = terrain.HeightAt(firePoint);
        var fire = Add(scene, "Campfire", firePoint + Vector3.UnitY * 0.1f);
        var flames = new ParticleSystem();
        flames.ApplyPreset(ParticlePreset.Fire);
        fire.Add(flames);

        Add(scene, "Campfire Light", new Vector3(0, 0.8f, 0), fire, new Light { Kind = LightType.Point, Color = new Vector4(1f, 0.55f, 0.2f, 1), Intensity = 5.92f, Range = 12, Shadows = ShadowMode.None });
        for (var i = 0; i < 7; i++)
        {
            var angle = i / 7f * MathF.Tau;
            Add(scene, "Fire Stone", new Vector3(MathF.Cos(angle) * 0.62f, -0.02f, MathF.Sin(angle) * 0.62f), fire, new MeshRenderer { Shape = PrimitiveShape.Sphere, Color = new Vector4(0.4f, 0.38f, 0.36f, 1) }).Transform.Scale = new Vector3(0.28f, 0.2f, 0.28f);
        }
        Add(scene, "Log", new Vector3(0, 0.12f, 0), fire, new MeshRenderer { Shape = PrimitiveShape.Cylinder, Color = new Vector4(0.25f, 0.17f, 0.11f, 1) }).Transform.Rotation = new Vector3(90, 30, 0);

        // ---------------------------------------------------------------- the air: fireflies drifting in the lower forest
        foreach (var (name, offsetAngle, distance) in new[] { ("Fireflies A", 28f, 40f), ("Fireflies B", -34f, 55f), ("Fireflies C", 70f, 70f) })
        {
            if (Environment.GetEnvironmentVariable("NOFLIES") == "1") break;
            var angle = (beach.Angle + offsetAngle) * MathF.PI / 180;
            var at = new Vector3(MathF.Cos(angle), 0, MathF.Sin(angle)) * (beach.Radius - distance);
            at.Y = terrain.HeightAt(at) + 2.2f;
            var system = new ParticleSystem();
            system.ApplyPreset(ParticlePreset.Magic);
            system.Rate = 20; system.MaxParticles = 640; system.Gpu = true;     // (on the graphics card: four times as many as on the processor) system.LifetimeMin = 5; system.LifetimeMax = 9; system.SpeedMin = 0.05f; system.SpeedMax = 0.25f; system.SizeMin = 0.05f; system.SizeMax = 0.1f; system.EndSize = 0.4f;
            system.StartColor = new Vector4(1f, 0.9f, 0.4f, 1); system.StartColor2 = new Vector4(0.7f, 1f, 0.45f, 1); system.EndColor = new Vector4(1f, 0.85f, 0.3f, 0);
            system.Shape = ParticleEmitterShape.Box; system.ShapeSize = new Vector3(34, 5, 34); system.Gravity = 0; system.Turbulence = 0.8f; system.TurbulenceScale = 0.6f; system.Prewarm = true; system.Blend = ParticleBlend.Additive; system.Intensity = 2.2f;
            Add(scene, name, at, null, system);
        }

        // ---------------------------------------------------------------- light, sky, post-processing
        var env = scene.Environment;
        env.Sky = SkyMode.Physical; env.SunFromTimeOfDay = false; env.Clouds = true; env.CloudCoverage = 0.42f; env.CloudDensity = 1; env.CloudBase = 1800; env.CloudThickness = 1200; env.CloudSilverLining = 0.9f; env.CloudShadows = true;
        env.Haze = 1.2f; env.AtmosphereFogScale = 40; env.GroundColor = new Vector4(0.5f, 0.52f, 0.5f, 1); env.Fog = FogMode.Atmosphere; env.Ambient = AmbientMode.Sky; env.AmbientIntensity = 0.55f;
        env.WindDirection = F("WIND", 40); env.WindSpeed = 9; env.WindStrength = 0.6f; env.WindGustiness = 0.7f;
        var sunYaw = F("SUNYAW", -44);
        var sun = Add(scene, "Sun", new Vector3(0, 100, 0), null, new Light { Kind = LightType.Directional, Color = new Vector4(1f, 0.8f, 0.58f, 1), Intensity = F("SUNI", 1.75f), Shadows = ShadowMode.Soft, ShadowStrength = 0.9f, ShadowResolution = ShadowResolution.VeryHigh, ShadowDistance = 170, ShadowBias = 0.05f });
        sun.Transform.Rotation = new Vector3(-F("ELEV", 10), sunYaw + dockYaw + 180, 0);

        Add(scene, "Global Volume", Vector3.Zero, null, new Volume
        {
            IsGlobal = true,
            Exposure = new ExposureOverride { Active = true, Mode = ExposureMode.Fixed, Compensation = F("EXPO", -0.4f) },
            Tonemapping = new TonemappingOverride { Active = true, Mode = Tonemapping.ACES },
            Bloom = new BloomOverride { Active = true, Intensity = 0.45f, Threshold = 2.2f, Scatter = 0.75f, Tint = new Vector4(1f, 0.92f, 0.8f, 1) },
            ColorAdjustments = new ColorAdjustmentsOverride { Active = true, PostExposure = 0, Contrast = 12, Saturation = 14, ColorFilter = new Vector4(1f, 0.97f, 0.92f, 1) },
            Vignette = new VignetteOverride { Active = true, Intensity = 0.28f, Smoothness = 0.5f },
            AmbientOcclusion = new AmbientOcclusionOverride { Active = true, Intensity = 0.8f, Radius = 0.8f },
            ScreenSpaceReflections = new ScreenSpaceReflectionsOverride { Active = true, Intensity = 0.3f, MaxDistance = 40 },
            LightShafts = new LightShaftsOverride { Active = true, Intensity = 0.45f, Length = 0.7f, Tint = new Vector4(1f, 0.92f, 0.8f, 1) },
            VolumetricFog = new VolumetricFogOverride { Active = true, Density = F("FOG", 0.006f), Anisotropy = 0.72f, Intensity = F("FOGI", 1.25f), MaxDistance = F("FOGMAX", 110), Distant = F("DISTANT", 0.12f), BaseHeight = seaLevel + F("FOGBASE", 8), HeightFalloff = F("FOGFALL", 0.025f), Ambient = 0.5f, Tint = new Vector4(1f, 0.93f, 0.82f, 1), LocalLights = true },
        });

        // ---------------------------------------------------------------- cameras
        void Camera(string name, Vector3 position, float yaw, float pitch, bool main, float fov = 62)
        {
            var e = Add(scene, name, position, null, new Camera { FieldOfView = fov, NearClip = 0.15f, FarClip = 3000, Antialiasing = Antialiasing.TAA });
            e.Transform.Rotation = new Vector3(pitch, yaw, 0);
            e.Active = main;
        }
        var standing = root - outward * 5; standing.Y = terrain.HeightAt(standing) + F("CAMH", 1.9f);
        var pick = Environment.GetEnvironmentVariable("CAMERA") ?? "beach";
        Camera(pick == "beach" ? "Main Camera" : "Camera Beach", standing + across * F("CAMSIDE", 1.5f), dockYaw + F("CAMYAW", -6), F("CAMPITCH", 1), pick == "beach");
        var overview = outward * (beach.Radius + F("OVERBACK", 270)); overview.Y = seaLevel + F("OVERHEIGHT", 75);
        Camera(pick == "overview" ? "Main Camera" : "Camera Overview", overview, dockYaw + 180 + F("OVERYAW", 0), F("OVERPITCH", -17), pick == "overview", 55);
        var inland = outward * (beach.Radius - F("FORESTIN", 75)); inland.Y = terrain.HeightAt(inland) + 1.8f;
        Camera(pick == "forest" ? "Main Camera" : "Camera Forest", inland + across * F("FORESTSIDE", 0), dockYaw + F("FORESTYAW", 0), F("FORESTPITCH", 3), pick == "forest");

        var floorAt = outward * (beach.Radius - F("FLOORIN", 55)); floorAt.Y = terrain.HeightAt(floorAt) + F("FLOORH", 1.0f);
        Camera(pick == "floor" ? "Main Camera" : "Camera Forest Floor", floorAt + across * F("FLOORSIDE", 0), dockYaw + F("FLOORYAW", 4), F("FLOORPITCH", -4), pick == "floor");
        // A camera on the boulders nearest the dock.
        var rock = rocks.Items.Items.Where(r => r.Brush <= 2 && r.Scale > 1.5f).OrderBy(r => Vector3.Distance(r.Position, root)).FirstOrDefault();
        if (rock.Scale > 0 && pick == "rocks")     // (only on request: a spare camera for looking at the boulders)
        {
            var toward = Vector3.Normalize(new Vector3(rock.Position.X - root.X, 0, rock.Position.Z - root.Z));
            var rockCamera = rock.Position - toward * (rock.Scale * 3.2f + 3) + Vector3.UnitY * 1.3f;
            rockCamera.Y = MathF.Max(rockCamera.Y, terrain.HeightAt(rockCamera) + 1.3f);
            Camera(pick == "rocks" ? "Main Camera" : "Camera Rocks", rockCamera, MathF.Atan2(toward.X, -toward.Z) * 180 / MathF.PI, -4, pick == "rocks");
            Console.WriteLine($"ISLAND rock camera at {rockCamera}, rock {rock.Position} size {rock.Scale:0.0}");
        }
        // A chase camera on the rowing boat, off: turn it on (it outranks the others) to follow the boat.
        var boatCamera = Add(scene, "Camera Boat", boat.Transform.Position + new Vector3(0, 2.5f, 7), null,
            new Camera { FieldOfView = 62, NearClip = 0.15f, FarClip = 3000, Antialiasing = Antialiasing.TAA, Priority = 1, BlendIn = 1.2f },
            new CameraRig { Mode = CameraRigMode.VehicleChase, Target = boat, Distance = 7, Height = 2.2f, Pitch = 10 });
        boatCamera.Active = false;

        // Light probes over the land: the box reaches from just under the sea to above the tallest trees on the highest ground, and the light is baked once (the scenery does not change with the
        // camera, so the file is only made again when it is missing or GEEWIZ_BAKE_PROBES=1).
        var highest = seaLevel;
        for (var x = -396; x <= 396; x += 8) for (var z = -396; z <= 396; z += 8) highest = MathF.Max(highest, terrain.HeightAt(new Vector3(x, 0, z)));
        var across2 = MathF.Min(landRadius * 2 + 60, 780);
        var probeHeight = MathF.Min(highest - seaLevel + 34, 140);
        var grid = new LightProbeGrid { Size = new Vector3(across2, probeHeight, across2), Spacing = F("PROBESPACING", 12), Rays = 96, Strength = F("PROBESTRENGTH", 1), Data = "Assets/Lighting/Island.probes" };
        Add(scene, "Light Probes", new Vector3(0, seaLevel - 3 + probeHeight / 2, 0), null, grid);
        if (Environment.GetEnvironmentVariable("GEEWIZ_BAKE_PROBES") == "1" || !File.Exists(Path.Combine(project, "Assets", "Lighting", "Island.probes")))
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var baked = ProbeBaker.BakeAndKeep(scene, grid);
            Console.WriteLine($"ISLAND probes {baked.Nx}x{baked.Ny}x{baked.Nz} = {baked.Count} baked in {clock.Elapsed.TotalSeconds:0.0} s");
        }
        File.WriteAllText(Path.Combine(project, "Assets", "Scenes", "Island.scene"), SceneFile.Serialize(scene));
        var meta = Path.Combine(project, "Assets", "Scenes", "Island.scene.meta");
        if (!File.Exists(meta)) File.Copy(Path.Combine(project, "Assets", "Scenes", "Terrain Demo.scene.meta"), meta);
        Console.WriteLine($"ISLAND wrote {new FileInfo(Path.Combine(project, "Assets", "Scenes", "Island.scene")).Length / 1024} KB");
    }
}
