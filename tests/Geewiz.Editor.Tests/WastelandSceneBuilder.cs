using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;

namespace Geewiz.Editor.Tests;

/// <summary>
/// Builds the sample project's "Wasteland" scene: an open-world apocalypse map made with the Terrain tab's own tools (landforms, a simulated river and lake, routed roads, a grown
/// forest) and models from the POLYGON Apocalypse pack. Runs only when <c>GEEWIZ_BUILD_WASTELAND</c> names the folder the pack is unpacked in (it is not part of the repository).
/// </summary>
public class WastelandSceneBuilder
{
    const string Models3D = "Assets/Apocalypse/Models";
    const string TextureFolder = "Assets/Apocalypse/Models/Textures";
    const string Atlas = TextureFolder + "/PolygonApocalypse_Texture_01_A.png";
    const string BurntAtlas = TextureFolder + "/PolygonApocalypse_Texture_01_Burnt.png";
    const string VehicleAtlas = TextureFolder + "/PolygonApocalypse_Veh_Texture_01_Mud.png";

    string _project = "", _pack = "";
    EditorContext _editor = null!;
    Terrain _land = null!;
    Entity _ground = null!;
    Vector2 _zero;
    readonly Random _random = new(77);
    readonly List<(Vector2 Centre, float Radius)> _taken = [];

    static float F(string name, float fallback) => float.TryParse(Environment.GetEnvironmentVariable(name), out var v) ? v : fallback;

    float Range(float low, float high) => low + (float)_random.NextDouble() * (high - low);

    static T With<T>(Entity entity, T component) where T : Component
    {
        entity.Add(component);
        return component;
    }

    // ---------------------------------------------------------------- models

    /// <summary>Copies a model of the pack into the project (once) and returns its project path.</summary>
    string Use(string name)
    {
        var target = Path.Combine(_project, Models3D, name + ".fbx");
        if (!File.Exists(target))
        {
            // (the damaged car is the one dropped loose into Assets)
            var source = new[] { "", "Vehicles", "Rigged" }.Select(f => Path.Combine(_pack, "FBX", f, name + ".fbx")).Append(Path.Combine(_project, "Assets", name + ".fbx")).FirstOrDefault(File.Exists)
                ?? throw new FileNotFoundException($"The pack has no {name}.fbx");
            File.Copy(source, target);
        }
        return $"{Models3D}/{name}.fbx";
    }

    BoundingBox Bounds(string name) => Geewiz.Models.Load(Use(name))?.Combined.Bounds ?? throw new InvalidDataException($"{name} didn't load");

    static Dictionary<string, string> Skin(string name) => new() { ["Texture"] = name.StartsWith("SK_Veh", StringComparison.Ordinal) ? VehicleAtlas : Atlas };

    /// <summary>One model standing on the ground at a place (its pivot may be anywhere: its mesh's bottom is what rests there).</summary>
    Entity Put(string model, Vector2 at, float yaw, Entity? parent = null, float scale = 1, float lift = 0, float tilt = 0, float roll = 0, string? label = null)
    {
        var path = Use(model);
        var bounds = Bounds(model);
        var low = bounds.Center.Y - bounds.Size.Y / 2;
        var y = _land.HeightAt(new Vector3(at.X, 0, at.Y)) - low * scale + lift;
        var entity = new Entity { Name = label ?? model.Replace("SM_", "").Replace("SK_Veh_", "").Replace('_', ' ') };
        var renderer = With(entity, new MeshRenderer { Model = path, Shader = "Lit", Textures = Skin(model) });
        var grime = model.StartsWith("SK_Veh", StringComparison.Ordinal) || model.Contains("Car_Damaged") ? Range(0.55f, 0.8f) : Range(0.68f, 0.84f);
        renderer.Properties["Color"] = [grime, grime * 0.93f, grime * 0.82f, 1f];      // dust and weathering: nothing out here is clean
        renderer.Properties["Smoothness"] = [0.2f];
        renderer.Properties["Shine"] = [0.15f];
        _editor.Scenes.Active.Attach(entity, parent);
        entity.Transform.SetWorldPosition(new Vector3(at.X, y, at.Y));
        entity.Transform.Rotation = new Vector3(tilt, yaw, roll);
        entity.Transform.Scale = new Vector3(scale);
        if (model.Contains("House") && _random.NextDouble() < 0.4) renderer.Textures = new() { ["Texture"] = BurntAtlas };
        return entity;
    }

    Entity Group(string name, Vector2 at)
    {
        var entity = new Entity { Name = name };
        _editor.Scenes.Active.Attach(entity, null);
        entity.Transform.SetWorldPosition(new Vector3(at.X, _land.HeightAt(new Vector3(at.X, 0, at.Y)), at.Y));
        return entity;
    }

    // ---------------------------------------------------------------- sites

    float Height(Vector2 p) => _land.HeightAt(new Vector3(p.X, 0, p.Y));

    /// <summary>The flattest dry spot near an intended place, wide enough for a site.</summary>
    Vector2 FindSite(Vector2 wanted, float search, float radius)
    {
        var best = wanted;
        var bestScore = float.MaxValue;
        for (var dz = -search; dz <= search; dz += 25)
            for (var dx = -search; dx <= search; dx += 25)
            {
                var c = wanted + new Vector2(dx, dz);
                if (MathF.Abs(c.X) > 900 || MathF.Abs(c.Y) > 900 || _taken.Any(t => Vector2.Distance(t.Centre, c) < t.Radius + radius + 60)) continue;
                var (low, high) = (float.MaxValue, float.MinValue);
                for (var a = 0; a < 8; a++)
                    for (var r = 0.4f; r <= 1; r += 0.3f)
                    {
                        var h = Height(c + new Vector2(MathF.Cos(a * 0.785f), MathF.Sin(a * 0.785f)) * radius * r);
                        (low, high) = (MathF.Min(low, h), MathF.Max(high, h));
                    }
                var score = high - low + new Vector2(dx, dz).Length() * 0.01f;
                if (score < bestScore) (bestScore, best) = (score, c);
            }
        _taken.Add((best, radius));
        return best;
    }

    /// <summary>Levels a site's ground, easing wide so it doesn't sit on a plinth.</summary>
    float Flatten(Vector2 centre, float halfX, float halfZ)
    {
        var heights = new List<float>();
        for (var i = -3; i <= 3; i++)
            for (var j = -3; j <= 3; j++) heights.Add(Height(centre + new Vector2(i * halfX / 3, j * halfZ / 3)));
        heights.Sort();
        var level = heights[heights.Count / 2];
        TerrainLandforms.Level(_land, new Vector3(centre.X, level, centre.Y), new Vector2(halfX, halfZ), level, blend: 55);
        return level;
    }

    [Fact]
    public void BuildTheWasteland()
    {
        var pack = Environment.GetEnvironmentVariable("GEEWIZ_BUILD_WASTELAND");
        if (pack is null || !Directory.Exists(Path.Combine(pack, "FBX"))) return;
        _pack = pack;
        _project = ShowcaseSceneBuilder.ProjectFolder();
        Textures.ProjectRoot = _project;
        Geewiz.Models.ProjectRoot = _project;
        Directory.CreateDirectory(Path.Combine(_project, TextureFolder));
        foreach (var (from, name) in new[] { ("Textures", "PolygonApocalypse_Texture_01_A.png"), ("Textures/Veh", "PolygonApocalypse_Veh_Texture_01_Mud.png"), ("Textures/Veh", "PolygonApocalypse_Vehicle_Texture_01.png"), ("Textures/Misc", "PolygonApocalypse_Texture_01_Burnt.png") })
        {
            var target = Path.Combine(_project, TextureFolder, name);
            if (!File.Exists(target)) File.Copy(Path.Combine(pack, from, name), target);
        }

        _editor = new EditorContext();
        var scene = _editor.Scenes.Active;
        _editor.Scenes.Delete(scene.Roots.ToList());
        scene.Name = "Wasteland";

        // ---------------------------------------------------------------- the land: dry eroded hills 2 km across
        var settings = TerrainSimulationSettings.For(TerrainStyle.Hills, (int)F("SEED", 21));
        settings.Resolution = 513;
        settings.Size = new Vector3(2000, 190, 2000);
        settings.Scale = 2.4f; settings.Iterations = 20; settings.Uplift = .012f; settings.Erodibility = 1.1f; settings.Diffusion = .16f; settings.Talus = 37;
        var materials = TerrainPresets.Materials(TerrainStyle.CanyonDesert);
        foreach (var layer in materials.Layers)
            layer.Color = layer.Name switch
            {
                "Red Rock" => new Vector4(0.27f, 0.2f, 0.16f, 1),     // scorched rock
                "Pale Rock" => new Vector4(0.46f, 0.4f, 0.31f, 1),
                "Dry Earth" => new Vector4(0.38f, 0.31f, 0.22f, 1),
                "Sand" => new Vector4(0.52f, 0.45f, 0.32f, 1),        // ash-grey sand
                _ => new Vector4(0.31f, 0.28f, 0.2f, 1),
            };
        _ground = new Entity { Name = "Wasteland Ground" };
        _land = new Terrain();
        _ground.Add(_land);
        scene.Attach(_ground, null);
        _land.ApplySimulation(TerrainSimulator.Run(settings), materials, applyLayers: true);
        _ground.Transform.Position = new Vector3(0, -40, 0);
        _land.ContinueBeyondEdges = true;
        _land.BeyondGeography = LandGeography.Mesas;
        (_land.BeyondRelief, _land.BeyondFeature, _land.BeyondDetail, _land.BeyondDistance) = (150, 1900, 3500, 60000);

        // Ground zero: a crater with a poisoned lake in it. A mesa or two, and a broken ridge to the north-west.
        var zero = _zero = new Vector2(560, -520);
        TerrainLandforms.Stamp(_land, Landform.Crater, [new Vector3(zero.X, 0, zero.Y)], 190, 34, 0.35f, 4);
        TerrainLandforms.Stamp(_land, Landform.Mesa, [new Vector3(760, 0, 330)], 150, 46, 0.7f, 9);
        TerrainLandforms.Stamp(_land, Landform.Mesa, [new Vector3(-740, 0, -520)], 120, 38, 0.8f, 2);
        TerrainLandforms.Stamp(_land, Landform.Ridge, [new Vector3(-920, 0, -180), new Vector3(-600, 0, -420), new Vector3(-240, 0, -700), new Vector3(80, 0, -900)], 130, 48, 0.8f, 5);
        _taken.Add((zero, 220));

        // ---------------------------------------------------------------- sites, found on the flattest ground near where they're wanted
        var town = FindSite(new Vector2(-480, 140), 200, 90);
        var stop = FindSite(new Vector2(20, 60), 220, 75);
        var ruins = FindSite(new Vector2(60, -360), 220, 130);
        var camp = FindSite(new Vector2(-250, 520), 220, 85);
        var works = FindSite(new Vector2(530, 430), 220, 120);
        Flatten(town, 52, 52); Flatten(stop, 60, 36); Flatten(ruins, 100, 85); Flatten(camp, 55, 55); Flatten(works, 85, 70);

        var design = TerrainDesign.Of(_editor);
        _editor.Selection.Select((object)_ground);

        // ---------------------------------------------------------------- water: a river off the ridge, murk in the crater
        design.SourceWidth = 3.5f; design.RiverDepth = 2.2f; design.Meander = 0.8f; design.Branching = 0.45f; design.Erosion = 0.35f; design.WaterAmount = 0.8f; design.FillHollows = false;
        // A river worth having: of many places a spring could rise, the one whose water travels furthest across the country.
        var spring = Vector2.Zero;
        var longest = 0f;
        for (var x = -640f; x <= 640; x += 160)
            for (var z = -640f; z <= 640; z += 160)
                if (!_taken.Any(t => Vector2.Distance(t.Centre, new Vector2(x, z)) < t.Radius + 60) &&
                    RiverSimulation.Trace(_land, new Vector3(x, 0, z), design.SourceWidth, 0, branching: 0) is { } course &&
                    !course.Points.Any(p => _taken.Any(t => Vector2.Distance(t.Centre, new Vector2(p.X, p.Z)) < t.Radius + 25)) && course.Length > longest)
                    (longest, spring) = (course.Length, new Vector2(x, z));
        var river = design.RunRiver(new Vector3(spring.X, 0, spring.Y));
        Console.WriteLine($"WASTE river: {design.Report}");
        foreach (var water in scene.All().Select(e => e.Get<River>()).OfType<River>().ToList())
        {
            water.ShallowColor = new Vector4(0.33f, 0.36f, 0.2f, 1);
            water.DeepColor = new Vector4(0.08f, 0.1f, 0.06f, 1);
            water.FoamColor = new Vector4(0.72f, 0.72f, 0.55f, 1);
            water.Clarity = 0.5f;
        }
        var floor = Height(zero);
        var pool = new Entity { Name = "Ground Zero Lake" };
        var lake = With(pool, new WaterBody { Box = new Vector3(330, 18, 330) });
        lake.ShallowColor = new Vector4(0.42f, 0.55f, 0.12f, 1);
        lake.DeepColor = new Vector4(0.07f, 0.16f, 0.02f, 1);
        lake.Murk = 1f; lake.MurkColor = new Vector4(0.3f, 0.5f, 0.03f, 1); lake.Reflection = 0.12f; lake.Opacity = 1; lake.Clarity = 0.3f; lake.FoamColor = new Vector4(0.6f, 0.72f, 0.2f, 1);
        scene.Attach(pool, null);
        pool.Transform.SetWorldPosition(new Vector3(zero.X, floor + 8 - lake.Box.Y / 2, zero.Y));
        lake.FitToBasin();

        // ---------------------------------------------------------------- Rustwater: a walled junk town
        JunkTown(town);
        RoadsideStop(stop);
        RuinedTown(ruins);
        QuarantineCamp(camp);
        Works(works);
        // ---------------------------------------------------------------- roads: a highway across, and spurs to each place
        design.RoadWidth = 9; design.MaxGradePercent = 9; design.Earthworks = 7; design.GradeRoads = true;
        design.JoinRoads = F("JOIN", 1) > 0;
        Route(design, new Vector2(-975, 260), town + new Vector2(0, 66), "Highway West");
        Route(design, town + new Vector2(0, 66), stop + new Vector2(0, 46), "Highway Middle");
        Route(design, stop + new Vector2(0, 46), new Vector2(970, 80), "Highway East");
        // The side roads start on the highway (as a click on it would), so they join it.
        design.RoadWidth = 6; design.MaxGradePercent = 12;
        Route(design, OnRoad(stop + new Vector2(-30, 46)), ruins + new Vector2(0, 92), "Road to the Ruins");
        Route(design, OnRoad(town + new Vector2(40, 66)), camp + new Vector2(0, -62), "Road to the Camp");
        Route(design, OnRoad(stop + new Vector2(40, 46)), works + new Vector2(0, -78), "Road to the Works");
        design.RoadWidth = 8; design.GradeRoads = false;
        design.AddRoad([design.OnGround(ruins + new Vector2(0, 92)), design.OnGround(ruins + new Vector2(1, 20)), design.OnGround(ruins + new Vector2(-1, -70))], "Mercy High Street");
        design.GradeRoads = true;
        design.RoadWidth = 6;
        Route(design, OnRoad(ruins + new Vector2(0, 92)), zero + new Vector2(-185, 40), "Track to Ground Zero");
        var rest = design.JoinRoads ? design.ConnectRoads() : default;
        Console.WriteLine($"WASTE connect: {rest}");
        _editor.Selection.Select((object)_ground);
        // Joining cuts roads into pieces: the highway is every one of them.
        var highway = scene.All().Where(e => e.Get<Road>() is not null && e.Name.StartsWith("Highway", StringComparison.Ordinal)).Select(e => (Entity?)e).ToList();
        _editor.Selection.Select((object)_ground);
        FinishRoads(scene, _land);

        Landmarks(zero, ruins);
        Wrecks(highway);
        Powerlines(highway);

        // ---------------------------------------------------------------- vegetation and debris
        Plants(design);
        Debris(new[] { (town, 80f), (stop, 70f), (ruins, 130f), (camp, 70f), (works, 110f) });

        // ---------------------------------------------------------------- sky, light, camera
        Sky(scene, stop);

        foreach (var terrain in scene.Active<Terrain>()) terrain.PrepareToSave();
        var file = Path.Combine(_project, "Assets", "Scenes", "Wasteland.scene");
        File.WriteAllText(file, SceneFile.Serialize(scene));
        Console.WriteLine($"WASTE wrote {file} ({new FileInfo(file).Length / 1024} KB), {scene.All().Count()} objects; town {town} stop {stop} ruins {ruins} camp {camp} works {works} zero {zero} spring {spring}");
    }

    Vector2 HighPoint(Vector2 near, float search)
    {
        var best = near;
        for (var dz = -search; dz <= search; dz += 30)
            for (var dx = -search; dx <= search; dx += 30)
                if (Height(near + new Vector2(dx, dz)) > Height(best)) best = near + new Vector2(dx, dz);
        return best;
    }

    /// <summary>The place on the roads there are nearest to a point.</summary>
    Vector2 OnRoad(Vector2 near)
    {
        var best = near;
        var found = float.MaxValue;
        foreach (var road in _editor.Scenes.Active.All().Select(e => e.Get<Road>()).OfType<Road>())
        {
            road.Rebuild();
            for (var d = 0f; d <= road.Length; d += 2)
            {
                var (point, _) = road.PointAt(d);
                var at = new Vector2(point.X, point.Z);
                if (Vector2.Distance(at, near) < found) (found, best) = (Vector2.Distance(at, near), at);
            }
        }
        return best;
    }

    Entity? Route(TerrainDesign design, Vector2 from, Vector2 to, string name)
    {
        var road = design.RouteRoad(design.OnGround(from), design.OnGround(to), name);
        Console.WriteLine($"WASTE {name}: {design.Report}");
        _editor.Selection.Select((object)_ground);
        return road;
    }

    void JunkTown(Vector2 c)
    {
        var group = Group("Rustwater", c);
        // A wall of junk and containers round it, open where the road comes in (to the south, +z).
        const float half = 44;
        for (var side = 0; side < 4; side++)
        {
            var (start, along, yaw) = side switch
            {
                0 => (new Vector2(-half, -half), new Vector2(1, 0), 90f),
                1 => (new Vector2(half, -half), new Vector2(0, 1), 0f),
                2 => (new Vector2(half, half), new Vector2(-1, 0), 90f),
                _ => (new Vector2(-half, half), new Vector2(0, -1), 0f),
            };
            for (var d = 3f; d < half * 2 - 2; d += 6.1f)
            {
                var at = c + start + along * d;
                if (side == 2 && MathF.Abs(at.X - c.X) < 9) continue;        // the gate
                if (_random.NextDouble() < 0.18)
                {
                    var box = Put("SM_Prop_Shipping_Container_01", at, yaw + 90 + Range(-6, 6), group);
                    if (_random.NextDouble() < 0.6) Put("SM_Prop_Shipping_Container_01", at, yaw + 90 + Range(-12, 12), group, lift: 2.6f);
                }
                else Put("SM_Prop_Wall_Junk_01", at, yaw + Range(-4, 4), group);
            }
        }
        for (var i = 0; i < 14; i++)
        {
            var angle = i * MathF.Tau / 14;
            var at = c + new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * Range(18, 33);
            Put($"SM_Bld_Junk_Shelter_0{1 + i % 6}", at, -angle * 180 / MathF.PI + 90 + Range(-20, 20), group);
            if (i % 2 == 0) Put("SM_Prop_Barrel_Old_01", at + new Vector2(Range(-3, 3), Range(-3, 3)), Range(0, 360), group);
        }
        Put("SM_Bld_House_02", c + new Vector2(-6, -12), 15, group);
        for (var i = 0; i < 16; i++)
        {
            var at = c + new Vector2(Range(-34, 34), Range(-34, 30));
            if (MathF.Abs(at.X - c.X) < 8 && at.Y > c.Y) continue;        // the way in
            if (i % 4 == 0) Put("SM_Prop_Shipping_Container_01", at, Range(0, 4) * 90 + Range(-9, 9), group);
            else Put($"SM_Bld_Junk_Shelter_0{1 + i % 6}", at, Range(0, 360), group);
        }
        for (var i = 0; i < 60; i++) Put(i % 3 == 0 ? "SM_Prop_Crate_01" : i % 3 == 1 ? "SM_Prop_Barrel_Old_01" : "SM_Env_Rubble_Pebbles_01", c + new Vector2(Range(-38, 38), Range(-38, 36)), Range(0, 360), group);
        Put("SM_Prop_FirePit_01", c + new Vector2(4, 6), 0, group, scale: 1.4f);
        Put("SM_Prop_FirePit_01", c + new Vector2(-16, 10), 40, group);
        for (var i = 0; i < 10; i++) Put(i % 3 == 0 ? "SM_Prop_Tire_Pile_01" : "SM_Prop_Barrel_01", c + new Vector2(Range(-30, 30), Range(-30, 30)), Range(0, 360), group);
        Put("SM_Prop_Sign_KeepOut_01", c + new Vector2(9, half + 0.5f), -90, group, scale: 2, lift: 1.5f);
        Put("SK_Veh_Ute_01", c + new Vector2(14, 20), 70, group);
        Put("SM_Prop_Billboard_Sign_01", c + new Vector2(-13, half + 1), -90, group, lift: 2);
    }

    void RoadsideStop(Vector2 c)
    {
        var group = Group("Last Chance Stop", c);
        Put("SM_Bld_Diner_01", c + new Vector2(-22, 14), 90, group);
        Put("SM_Bld_AutoRepair_01", c + new Vector2(8, -2), 90, group);
        Put("SM_Bld_Motel_01", c + new Vector2(36, 4), 90, group);
        Put("SM_Prop_Billboard_Sign_01", c + new Vector2(-52, 34), 70, group, scale: 2, lift: 3);
        for (var i = 0; i < 6; i++) Put(i % 2 == 0 ? "SK_Veh_Car_Medium_01" : "SK_Veh_Muscle_01", c + new Vector2(-36 + i * 14 + Range(-3, 3), 28 + Range(-4, 4)), 90 + Range(-35, 35), group);
        Put("SK_Veh_Camper_01", c + new Vector2(-40, -8), 10, group);
        for (var i = 0; i < 14; i++) Put(i % 3 == 0 ? "SM_Prop_Tire_Pile_01" : i % 3 == 1 ? "SM_Prop_Barrel_Old_01" : "SM_Prop_Crate_01", c + new Vector2(Range(-14, 24), Range(8, 20)), Range(0, 360), group);
        Put("SM_Prop_Sign_Diner_01", c + new Vector2(-30, 34), -90, group, scale: 2.5f, lift: 2);
    }

    void RuinedTown(Vector2 c)
    {
        var group = Group("Mercy Ruins", c);
        string[] west = ["SM_Bld_House_01", "SM_Bld_House_Burnt_01", "SM_Bld_House_03", "SM_Bld_Shop_Medium_01", "SM_Bld_House_02"];
        string[] east = ["SM_Bld_Shop_Small_01", "SM_Bld_Shop_Large_01", "SM_Bld_Commercial_Small_01", "SM_Bld_House_Burnt_01", "SM_Bld_Shop_Small_02"];
        for (var i = 0; i < 5; i++)
        {
            Put(west[i], c + new Vector2(-17 - Range(0, 3), -52 + i * 24 + Range(-2, 2)), 90 + Range(-5, 5), group, tilt: Range(-1.5f, 1.5f));
            Put(east[i], c + new Vector2(17 + Range(0, 3), -52 + i * 24 + Range(-2, 2)), -90 + Range(-5, 5), group, tilt: Range(-1.5f, 1.5f));
        }
        Put("SM_Bld_Church_01", c + new Vector2(-44, -34), 0, group);
        Put("SM_Bld_Market_Large_01", c + new Vector2(48, 18), 0, group);
        Put("SM_Bld_Apartment_01", c + new Vector2(-40, 30), 90, group, lift: -1.2f, roll: 4);
        for (var i = 0; i < 9; i++) Put(i % 2 == 0 ? "SM_Bld_Apartment_01" : "SM_Bld_Shop_Medium_01", c + new Vector2((i % 3 - 1) * 14 + (i % 3 == 1 ? 44 : 0), -66 + i * 15), Range(0, 4) * 90, group, lift: -Range(1.5f, 5), tilt: Range(-7, 7), roll: Range(-7, 7));
        Put("SM_Bld_Apartment_01", c + new Vector2(42, -50), -90, group);
        Put("SM_Bld_HighRise_Medium_01", c + new Vector2(4, -92), 0, group);
        for (var i = 0; i < 12; i++)
            Put((i % 4) switch { 0 => "SK_Veh_Car_Medium_01", 1 => "SK_Veh_Muscle_01", 2 => "SK_Veh_Ute_01", _ => "SM_Veh_Car_Damaged_01" }, c + new Vector2(Range(-8, 8), -70 + i * 13 + Range(-4, 4)), Range(0, 360), group, roll: i % 5 == 0 ? Range(-18, 18) : 0);
        Put("SK_Veh_Prison_Bus_01", c + new Vector2(6, 22), 24, group);
        for (var i = 0; i < 160; i++)
        {
            var at = c + new Vector2(Range(-50, 50), Range(-78, 78));
            if (MathF.Abs(at.X - c.X) < 6.5f) at.X = c.X + MathF.CopySign(Range(5.5f, 9), at.X - c.X);     // swept to the gutters: the street stays drivable
            Put(i % 3 == 0 ? "SM_Env_Rock_01" : i % 3 == 1 ? "SM_Env_Rubble_Pebbles_01" : "SM_Env_Rubble_Pebbles_02", at, Range(0, 360), group, scale: i % 3 == 0 ? Range(0.4f, 0.9f) : Range(1.2f, 2.4f));
        }
    }

    void QuarantineCamp(Vector2 c)
    {
        var group = Group("Quarantine Zone", c);
        for (var i = 0; i < 4; i++)
        {
            Put($"SM_Bld_Quarantine_Tent_0{1 + i % 3}", c + new Vector2(-21 + i * 14, -14), 0, group);
            Put($"SM_Bld_Military_Tent_0{1 + i % 3}", c + new Vector2(-21 + i * 14, 14), 180, group);
        }
        Put("SM_Bld_Quarantine_DomeTent_01", c + new Vector2(34, 0), 0, group);
        for (var d = -38f; d <= 38; d += 5)
        {
            if (MathF.Abs(d) > 7) Put("SM_Prop_Barricade_Concrete_01", c + new Vector2(d, -42), 90, group);
            Put("SM_Prop_Barricade_Concrete_01", c + new Vector2(d, 42), 90, group);
            Put("SM_Prop_Barricade_Concrete_01", c + new Vector2(-42, d), 0, group);
            Put("SM_Prop_Barricade_Concrete_01", c + new Vector2(42, d), 0, group);
        }
        for (var i = 0; i < 9; i++) Put("SM_Prop_TankTrap_01", c + new Vector2(-16 + i * 4, -50 + (i % 2) * 3), Range(0, 360), group);
        Put("SK_Veh_Army_Truck_01", c + new Vector2(-28, 30), 8, group);
        Put("SK_Veh_Army_Truck_01", c + new Vector2(-14, 31), -6, group);
        Put("SK_Veh_Ambulance_01", c + new Vector2(24, 30), 100, group);
        Put("SM_Prop_Sign_Quarantine_01", c + new Vector2(8, -42.5f), -90, group, scale: 3, lift: 1.4f);
        for (var i = 0; i < 12; i++) Put("SM_Prop_Barrel_01", c + new Vector2(Range(26, 38), Range(-34, -22)), Range(0, 360), group);
    }

    void Works(Vector2 c)
    {
        var group = Group("The Works", c);
        Put("SM_Bld_Cooling_Tower_01", c + new Vector2(48, 30), 0, group);
        Put("SM_Bld_Cooling_Tower_02", c + new Vector2(8, 46), 0, group);
        Put("SM_Bld_SmokeStack_01", c + new Vector2(-30, 40), 0, group);
        Put("SM_Bld_SmokeStack_01", c + new Vector2(-42, 36), 0, group, scale: 0.82f);
        Put("SM_Bld_Industrial_Large_01", c + new Vector2(-48, -14), 0, group);
        Put("SM_Bld_Industrial_Medium_01", c + new Vector2(-4, -10), 90, group);
        Put("SM_Bld_Industrial_Small_01", c + new Vector2(34, -30), 0, group);
        Put("SM_Bld_Crane_01", c + new Vector2(14, -44), 30, group);
        for (var i = 0; i < 18; i++) Put("SM_Prop_Shipping_Container_01", c + new Vector2(46 + (i % 3) * 7, -56 + (i / 3) * 5), (i % 3) * 3 + Range(-8, 8), group, lift: i % 5 == 0 ? 2.6f : 0);
        Put("SK_Veh_BigRig_01", c + new Vector2(-18, -48), -10, group);
        Put("SK_Veh_BigRig_Trailer_Tanker_Damaged_01", c + new Vector2(-28, -46), -10, group);
    }

    void Landmarks(Vector2 zero, Vector2 ruins)
    {
        var group = Group("Landmarks", Vector2.Zero);
        var peak = HighPoint(new Vector2(-300, -80), 220);
        Flatten(peak, 8, 8);
        for (var i = 0; i < 3; i++) Put("SM_Bld_RadioTower_01", peak, 0, group, scale: 1.6f, lift: i * 10.9f, label: "Radio Mast");
        // A power line striding across the country, some of it down.
        var from = new Vector2(-960, -60);
        var to = new Vector2(940, 700);
        var way = Vector2.Normalize(to - from);
        var yaw = MathF.Atan2(way.X, way.Y) * 180 / MathF.PI;
        for (var d = 40f; d < Vector2.Distance(from, to); d += 140)
        {
            var at = from + way * d;
            if (_taken.Any(t => Vector2.Distance(t.Centre, at) < t.Radius + 25)) continue;
            var fallen = _random.NextDouble() < 0.2;
            Put(fallen ? "SM_Bld_Pylon_Broken_01" : "SM_Bld_Pylon_01", at, yaw + (fallen ? Range(-40, 40) : 0), group, lift: fallen ? 0 : -1.2f);
        }
        // What the blast threw about.
        for (var i = 0; i < 26; i++)
        {
            var angle = Range(0, MathF.Tau);
            var at = zero + new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * Range(150, 260);
            if (i % 3 == 0) Put("SM_Prop_Barrel_Nuke_01", at, Range(0, 360), group, tilt: Range(-70, 70));
            else Put("SM_Env_Rock_03", at, Range(0, 360), group, scale: Range(0.4f, 1.1f), lift: -1);
        }
    }

    void Wrecks(IReadOnlyList<Entity?> roads)
    {
        var group = Group("Highway Wrecks", Vector2.Zero);
        string[] kinds = ["SK_Veh_Car_Medium_01", "SK_Veh_Muscle_01", "SK_Veh_Ute_01", "SM_Veh_Car_Damaged_01", "SK_Veh_Camper_01", "SK_Veh_Car_Medium_01"];
        var n = 0;
        foreach (var entity in roads)
        {
            if (entity?.Get<Road>() is not { } road) continue;
            Thread.Sleep(120);
            for (var d = 30f; d < road.Length - 30; d += Range(26, 80))
            {
                var (point, direction) = road.PointAt(d);
                var right = Vector3.Normalize(Vector3.Cross(direction, Vector3.UnitY));
                var at = point + right * Range(-5, 5);
                var kind = kinds[n++ % kinds.Length];
                if (n % 11 == 0) kind = "SK_Veh_Prison_Bus_01";
                var yaw = MathF.Atan2(direction.X, direction.Z) * 180 / MathF.PI + (kind.StartsWith("SK_", StringComparison.Ordinal) ? 90 : 0) + Range(-40, 40);
                var wreck = Put(kind, new Vector2(at.X, at.Z), yaw, group, label: "Wreck");
                // On the road's surface, which may stand over the ground (a bridge) or in a cutting.
                var bounds = Bounds(kind);
                wreck.Transform.SetWorldPosition(new Vector3(at.X, point.Y + road.Lift - (bounds.Center.Y - bounds.Size.Y / 2), at.Z));
            }
        }
    }

    // A bridge can raise just one of the roads meeting at a junction. Propagate
    // the minimum clearance along connected approaches before grading the land.
    static void MatchHeights(Scene scene, List<Road> roads)
    {
        static Vector2 Key(Vector3 p) => Vector2.Round(new Vector2(p.X, p.Z) * 100);
        var levels = new Dictionary<Vector2, float>();
        var links = new List<(Vector2 A, Vector2 B, float Rise)>();
        var junctions = scene.Active<RoadJunction>().ToList();
        var centres = junctions.Select(j => Key(j.Centre)).ToHashSet();
        foreach (var road in roads)
        {
            var path = road.Entity!.Get<Spline>()!;
            var start = Key(path.WorldPoint(0));
            var end = Key(path.WorldPoint(path.Points.Count - 1));
            for (int i = 0; i < path.Points.Count; i++)
            {
                var point = path.WorldPoint(i);
                var b = Key(point);
                levels[b] = Math.Max(point.Y, levels.GetValueOrDefault(b, float.MinValue));
                if (i == 0) continue;
                var a = Key(path.WorldPoint(i - 1));
                // Keep the mouth flat for the first 18 metres, including the deck.
                bool flat = (centres.Contains(start) && Vector2.Distance(b, start) <= 1810)
                         || (centres.Contains(end) && Vector2.Distance(a, end) <= 1810);
                // Short spans adjoining a long span can overshoot on the interpolated spline.
                float length = Vector2.Distance(a, b) / 100;
                links.Add((a, b, flat ? 0 : road.MaxGrade * length * Math.Min(1, length / 10)));
            }
        }
        for (int pass = 0; pass < levels.Count; pass++)
        {
            bool changed = false;
            foreach (var (a, b, rise) in links)
            {
                if (levels[a] < levels[b] - rise) { levels[a] = levels[b] - rise; changed = true; }
                if (levels[b] < levels[a] - rise) { levels[b] = levels[a] - rise; changed = true; }
            }
            if (!changed) break;
        }
        foreach (var road in roads)
        {
            var path = road.Entity!.Get<Spline>()!;
            for (int i = 0; i < path.Points.Count; i++)
            {
                var p = path.WorldPoint(i);
                path.SetWorldPoint(i, p with { Y = levels[Key(p)] });
            }
        }
        foreach (var j in junctions)
            if (levels.TryGetValue(Key(j.Centre), out var y))
                j.Entity!.Transform.SetWorldPosition(j.Centre with { Y = y });
    }

    // A 3.9 m terrain cell can still cut through the road between grid points.
    // Lower only the cells which intrude on the finished road or junction mesh.
    static void ClearSurface(Scene scene, Terrain terrain)
    {
        var origin = terrain.Entity!.Transform.WorldPosition();
        var ribbons = scene.Active<Road>().Cast<IRibbon>().Concat(scene.Active<RoadJunction>());
        var vertices = ribbons.SelectMany(r => r.Pieces().SelectMany(piece =>
            piece.Mesh.Positions.Select(p => Vector3.Transform(p, r.World) - origin))).ToArray();
        foreach (var p in vertices)
        {
            float cut = terrain.HeightAtLocal(p.X, p.Z) - p.Y + 0.045f;
            if (cut <= 0) continue;
            int x = (int)MathF.Floor((p.X / terrain.Size.X + .5f) * (terrain.Resolution - 1));
            int z = (int)MathF.Floor((p.Z / terrain.Size.Z + .5f) * (terrain.Resolution - 1));
            if (x < 0 || z < 0 || x + 1 >= terrain.Resolution || z + 1 >= terrain.Resolution) continue;
            for (int i = x; i <= x + 1; i++)
                for (int k = z; k <= z + 1; k++)
                    terrain.SetHeightAtGrid(i, k, Math.Max(0, terrain.HeightAtGrid(i, k) - cut));
        }
        terrain.Refresh();
    }

    internal static void FinishRoads(Scene scene, Terrain terrain)
    {
        var roads = scene.Active<Road>().OrderBy(r => r.Width).ToList();
        MatchHeights(scene, roads);
        foreach (var road in roads)
        {
            road.Lift = 0.105f;
            road.BridgeAbove = 12; // fill short dry gaps on the approaches, still span water
            bool track = road.Width < 7;
            road.Surface = track ? RoadSurface.Dirt : RoadSurface.Asphalt;
            road.JunctionPriority = track ? 0 : road.Width >= 9 ? 3 : 2;
            road.SurfaceFade = 14;
            road.Wear = 0.96f;
            road.Dryness = 1;
            road.Smoothness = track ? 0.04f : 0.12f;
            road.Lanes = track ? 1 : 2;
            road.Markings = road.StopLines = !track;
            road.CentreLine = track ? CentreLine.None : CentreLine.Dashed;
            road.Shoulder = track ? 0.65f : 1.15f;
            road.Tint = track ? new Vector4(0.86f, 0.85f, 0.86f, 1) : new Vector4(1.18f, 1.12f, 1.02f, 1);
            road.LineColor = new Vector4(0.53f, 0.48f, 0.38f, 1);
            road.CentreColor = new Vector4(0.68f, 0.47f, 0.16f, 1);
            road.PaintLayer = 0; // Dry Earth
            road.Rebuild();
        }

        foreach (var junction in scene.Active<RoadJunction>())
        {
            junction.ThroughTraffic = true;
            junction.PaintLayer = 0;
            junction.Rebuild();
            junction.Grade(terrain);
        }
        foreach (var road in roads) road.Grade(terrain);
        ClearSurface(scene, terrain);
    }

    void Powerlines(IReadOnlyList<Entity?> roads)
    {
        foreach (var entity in roads)
        {
            if (entity is null) continue;
            entity.Add(new RoadProps
            {
                Layers =
                [
                    new RoadPropLayer { Name = "Power Poles", Kind = RoadPropKind.Custom, Model = Use("SM_Prop_Powerpole_Single_01"), Side = RoadSide.Left, Offset = 2.4f, Spacing = 32, YawJitter = 6, Chance = 0.85f, Sink = 0.2f, Facing = PropFacing.WithRoad, Textures = new() { ["Texture"] = Atlas }, Properties = new() { ["Color"] = [1f, 1f, 1f, 1f] }, MaxScale = 1.25f, MinScale = 1.1f },
                    new RoadPropLayer { Name = "Broken Poles", Kind = RoadPropKind.Custom, Model = Use("SM_Prop_Powerpole_Single_Broken_01"), Side = RoadSide.Right, Offset = 3, Spacing = 96, Chance = 0.6f, YawJitter = 30, Sink = 0.2f, Textures = new() { ["Texture"] = Atlas }, Properties = new() { ["Color"] = [1f, 1f, 1f, 1f] } },
                ],
            });
        }
    }

    internal static void ClearScatter(Scene scene, ScatterData items)
    {
        var roads = scene.Active<Road>().ToArray();
        var junctions = scene.Active<RoadJunction>().ToArray();
        items.RemoveWhere(item => roads.Any(r => r.Covers(item.Position, 1.5f * item.Scale))
            || junctions.Any(j => j.Contains(item.Position)));
    }

    void Plants(TerrainDesign design)
    {
        ScatterBrush Plant(string name, string model, float weight, float spacing, float low, float high, float slope) => new()
        {
            Name = name, Model = Use(model), Grows = true, Weight = weight, Spacing = spacing, MinScale = low, MaxScale = high, MaxSlope = slope, Sink = 0.35f, Tilt = 5,
            Shader = "Lit", Textures = new() { ["Texture"] = Atlas }, Properties = new() { ["Color"] = name == "Scrub bush" ? [0.46f, 0.4f, 0.28f, 1f] : [0.72f, 0.62f, 0.5f, 1f], ["Smoothness"] = [0.1f] },
            Levels = [new() { Distance = 120, Detail = 0.6f }],
        };
        var layer = new Entity { Name = "Dead Woods" };
        var woods = With(layer, new PaintedInstances
        {
            Data = "Assets/Scatter/Wasteland Woods.scatter",
            Palette =
            [
                Plant("Dead trees", "SM_Env_Tree_Dead_01", 2, 7, 0.8f, 1.35f, 30),
                Plant("Snags", "SM_Env_Tree_Dead_02", 2, 5, 0.8f, 1.3f, 34),
                Plant("Dead saplings", "SM_Env_Tree_Dead_03", 1.5f, 3.5f, 0.7f, 1.2f, 36),
                Plant("Scrub bush", "SM_Env_Bushes_01", 1.2f, 5, 0.5f, 1.0f, 36),
            ],
        });
        _editor.Scenes.Active.Attach(layer, null);
        _editor.Selection.Select((object)layer);
        design.ForestYears = 22; design.ForestFounders = 28; design.Seed = 5;
        var count = design.GrowForest(_land);
        Console.WriteLine($"WASTE woods: {design.Report}");
        woods.Items.RemoveWhere(i => Vector2.Distance(new Vector2(i.Position.X, i.Position.Z), _zero) < 300);     // nothing grows near ground zero
        ClearScatter(_editor.Scenes.Active, woods.Items);
        woods.Save();
        var grass = new Entity { Name = "Dry Grass" };
        var blades = With(grass, new Grass { AvoidRoads = true, Area = new Vector2(1900, 1900), Distance = 80, Density = 1.3f, Blades = 5, Height = 0.4f, Clustering = 1f, MaxSlope = 30, PatchStrength = 0.85f });
        blades.Material.Properties["Color"] = [0.55f, 0.47f, 0.24f, 1f];
        blades.Material.Properties["TipColor"] = [0.74f, 0.63f, 0.34f, 1f];
        _editor.Scenes.Active.Attach(grass, null);
        grass.Transform.Position = Vector3.Zero;
        _editor.Selection.Select((object)_ground);
    }

    void Debris(IReadOnlyList<(Vector2 Centre, float Radius)> sites)
    {
        ScatterBrush Bit(string name, string model, float low, float high, float spacing, float sink = 0.25f) => new()
        {
            Name = name, Model = Use(model), MinScale = low, MaxScale = high, Spacing = spacing, MaxSlope = 55, Sink = sink, Tilt = 12, AlignToSlope = true,
            Shader = "Lit", Textures = new() { ["Texture"] = Atlas }, Properties = new() { ["Color"] = [0.92f, 0.86f, 0.76f, 1f], ["Smoothness"] = [0.1f] },
        };
        var entity = new Entity { Name = "Rocks and Rubble" };
        var rubble = With(entity, new PaintedInstances
        {
            Data = "Assets/Scatter/Wasteland Rubble.scatter",
            Palette = [Bit("Rocks", "SM_Env_Rock_01", 0.6f, 2.2f, 2), Bit("Boulders", "SM_Env_Rock_02", 0.6f, 1.8f, 7), Bit("Pebbles", "SM_Env_Rubble_Pebbles_01", 1, 2.5f, 1.5f, 0.05f), Bit("Tyres", "SM_Prop_Tire_Pile_01", 0.6f, 1, 3, 0.1f)],
        });
        _editor.Scenes.Active.Attach(entity, null);
        var roads = _editor.Scenes.Active.All().Select(e => e.Get<Road>()).OfType<Road>().ToList();
        var luck = new RandomStream(9);
        var items = new List<ScatterInstance>();
        bool Clear(Vector3 p) => !roads.Any(r => r.Contains(p, includeShoulder: true));
        void Drop(int brush, Vector2 at)
        {
            if (MathF.Abs(at.X) > 990 || MathF.Abs(at.Y) > 990) return;
            var p = new Vector3(at.X, Height(at), at.Y);
            if (Clear(p)) items.Add(rubble.Palette[brush].Place(brush, p, Vector3.UnitY, luck));
        }
        for (var i = 0; i < 2600; i++) Drop(0, new Vector2(Range(-990, 990), Range(-990, 990)));
        for (var i = 0; i < 700; i++) Drop(1, new Vector2(Range(-990, 990), Range(-990, 990)));
        foreach (var (centre, radius) in sites)
            for (var i = 0; i < 420; i++)
            {
                var angle = Range(0, MathF.Tau);
                var at = centre + new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * MathF.Sqrt((float)_random.NextDouble()) * radius * 1.3f;
                Drop(i % 12 == 0 ? 3 : 2, at);
            }
        rubble.Items.AddRange(items);
        ClearScatter(_editor.Scenes.Active, rubble.Items);
        rubble.Save();
        Console.WriteLine($"WASTE debris: {items.Count}");
    }

    void Sky(Scene scene, Vector2 stop)
    {
        var env = scene.Environment;
        env.Sky = SkyMode.Physical; env.SunFromTimeOfDay = false; env.Fog = FogMode.Atmosphere; env.Ambient = AmbientMode.Sky;
        env.Clouds = true; env.CloudCoverage = 0.42f; env.CloudBase = 1400; env.CloudThickness = 900;
        env.Haze = F("HAZE", 1.4f); env.AtmosphereFogScale = 9; env.GroundColor = new Vector4(0.5f, 0.38f, 0.24f, 1); env.AmbientIntensity = 0.75f;
        env.WindDirection = 70; env.WindSpeed = 6; env.WindStrength = 0.6f;

        var sun = new Entity { Name = "Sun" };
        sun.Add(new Light { Kind = LightType.Directional, Color = new Vector4(1f, 0.82f, 0.58f, 1), Intensity = F("SUNI", 3f), Shadows = ShadowMode.Soft, ShadowStrength = 0.9f, ShadowResolution = ShadowResolution.VeryHigh, ShadowDistance = 350, ShadowBias = 0.05f });
        scene.Attach(sun, null);
        sun.Transform.Rotation = new Vector3(-F("ELEV", 21), F("SUNYAW", 235), 0);

        var volume = new Entity { Name = "Global Volume" };
        volume.Add(new Volume
        {
            IsGlobal = true,
            Tonemapping = new TonemappingOverride { Active = true, Mode = Tonemapping.ACES },
            Bloom = new BloomOverride { Active = true, Intensity = 0.35f, Threshold = 1.6f, Scatter = 0.7f, Tint = new Vector4(1f, 0.9f, 0.75f, 1) },
            ColorAdjustments = new ColorAdjustmentsOverride { Active = true, Contrast = 12, Saturation = -18, ColorFilter = new Vector4(1f, 0.94f, 0.82f, 1) },
            Vignette = new VignetteOverride { Active = true, Intensity = 0.3f, Smoothness = 0.5f },
            AmbientOcclusion = new AmbientOcclusionOverride { Active = true, Intensity = 0.8f, Radius = 0.9f },
            VolumetricFog = new VolumetricFogOverride { Active = true, Density = 0.0012f, Anisotropy = 0.7f, Intensity = 1.1f, MaxDistance = 160, Distant = 0.07f, BaseHeight = 0, HeightFalloff = 0.015f, Ambient = 0.5f, Tint = new Vector4(1f, 0.86f, 0.62f, 1), LocalLights = true },
        });
        scene.Attach(volume, null);

        // Views to look from; only the first is switched on (the builder's CAM picks another, for pictures).
        var roads = scene.All().Select(e => e.Get<Road>()).OfType<Road>().ToList();
        var view = (int)F("CAM", 0);
        var sites = scene.Roots.GroupBy(e => e.Name).ToDictionary(g => g.Key, g => g.First().Transform.WorldPosition(), StringComparer.Ordinal);
        // A look at the longest bridge from beside it, and at the junction by the stop from above.
        var bridges = roads.SelectMany(r => r.BridgeSpans.Select(s => (Road: r, Span: s))).OrderByDescending(b => b.Span.Length).ToList();
        foreach (var (road, span) in bridges) Console.WriteLine($"WASTE bridge on {road.Entity!.Name}: {span.Length:0} m {(span.OverWater ? "over water" : "over a gap")} at {road.PointAt((span.From + span.To) / 2).Point}");
        var junctions = scene.All().Select(e => e.Get<RoadJunction>()).OfType<RoadJunction>().ToList();
        foreach (var junction in junctions) Console.WriteLine($"WASTE junction at {junction.Entity!.Transform.WorldPosition()}: {junction.Arms.Count} arms, built {junction.IsBuilt}");
        var (bridgeAt, bridgeSide) = (new Vector3(stop.X, 0, stop.Y), Vector3.UnitZ);
        if (bridges.Count > 0)
        {
            var (point, direction) = bridges[0].Road.PointAt((bridges[0].Span.From + bridges[0].Span.To) / 2);
            (bridgeAt, bridgeSide) = (point, Vector3.Normalize(Vector3.Cross(direction, Vector3.UnitY) + direction * 0.45f));
        }
        var cross = junctions.Select(j => j.Entity!.Transform.WorldPosition()).OrderBy(p => Vector2.Distance(new Vector2(p.X, p.Z), stop)).FirstOrDefault();
        (string Name, Vector3 At, Vector3 Target)[] views =
        [
            ("Main Camera", sites["Last Chance Stop"] + new Vector3(-120, 38, 95), sites["Last Chance Stop"] + new Vector3(30, 4, -30)),
            ("Camera Rustwater", sites["Rustwater"] + new Vector3(80, 45, 105), sites["Rustwater"]),
            ("Camera Ruins", sites["Mercy Ruins"] + new Vector3(50, 40, 150), sites["Mercy Ruins"] + new Vector3(0, 5, -20)),
            ("Camera Camp", sites["Quarantine Zone"] + new Vector3(75, 40, -90), sites["Quarantine Zone"]),
            ("Camera Works", sites["The Works"] + new Vector3(-130, 55, -150), sites["The Works"] + new Vector3(0, 15, 0)),
            ("Camera Ground Zero", new Vector3(_zero.X - 150, _land.HeightAt(new Vector3(_zero.X, 0, _zero.Y)) + 95, _zero.Y + 215), new Vector3(_zero.X, _land.HeightAt(new Vector3(_zero.X, 0, _zero.Y)), _zero.Y)),
            ("Camera Overview", new Vector3(-250, 620, 1250), new Vector3(30, -20, -80)),
            ("Camera Street", sites["Mercy Ruins"] + new Vector3(3, 3.2f, 62), sites["Mercy Ruins"] + new Vector3(-2, 4, -40)),
            ("Camera Bridge", bridgeAt + bridgeSide * 55 + new Vector3(0, 9, 0), bridgeAt + new Vector3(0, -3, 0)),
            ("Camera Junction", cross + new Vector3(22, 30, 34), cross),
        ];
        for (var i = 0; i < views.Length; i++)
        {
            var (name, at, target) = views[i];
            var above = _land.HeightAt(at with { Y = 0 }) + 3;
            if (at.Y < above) at.Y = above;
            var look = Vector3.Normalize(target - at);
            var camera = new Entity { Name = name };
            camera.Add(new Camera { FieldOfView = 60, NearClip = 0.4f, FarClip = 12000, Antialiasing = Antialiasing.FXAA, PhysicalLens = true, FocalLength = 26, SensorHeight = 24, AutoExposure = true, ExposureCompensation = F("COMP", 0.2f), Aperture = 8, Enabled = i == view });
            scene.Attach(camera, null);
            camera.Transform.Position = at;
            camera.Transform.Rotation = new Vector3(MathF.Asin(look.Y) * 180 / MathF.PI, MathF.Atan2(-look.X, -look.Z) * 180 / MathF.PI, 0);
        }
    }
}
