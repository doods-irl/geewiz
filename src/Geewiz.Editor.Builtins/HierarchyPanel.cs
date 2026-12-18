using Geewiz.Core;
using System.Numerics;

namespace Geewiz.Editor.Builtins;

/// <summary>GameObject, Edit and File menu commands for scenes, declared like any extension's.</summary>
public static class SceneCommands
{
    public sealed record Creator(string Category, string Label, Action<IEditorContext> Create);

    /// <summary>Creates an entity at the Scene view's pivot (undoable, selected afterwards).</summary>
    public static Entity Create(IEditorContext editor, string name, Action<Entity>? setup = null) =>
        editor.Scenes.CreateEntity(name, parent: null, entity =>
        {
            entity.Transform.Position = SceneViewPanel.Pivot;
            setup?.Invoke(entity);
        });

    /// <summary>A primitive with a collider to match (static scenery until it gets a Rigidbody).</summary>
    public static Entity CreatePrimitive(IEditorContext editor, PrimitiveShape shape) =>
        Create(editor, shape.ToString(), e =>
        {
            var renderer = e.Add(new MeshRenderer { Shape = shape });
            var collider = shape switch
            {
                PrimitiveShape.Sphere => Collider.Sphere(),
                PrimitiveShape.Capsule => Collider.Capsule(),
                PrimitiveShape.Cylinder => Collider.Cylinder(),
                _ => Collider.Box(),
            };
            collider.FitTo(((MeshRenderer)renderer).Mesh().Bounds);
            e.Add(collider);
        });

    public static Entity CreateCamera(IEditorContext editor) => Create(editor, "Camera", e => e.Add<Camera>());

    public static Entity CreateDirectionalLight(IEditorContext editor) =>
        Create(editor, "Directional Light", e =>
        {
            e.Transform.Rotation = new Vector3(-50, -30, 0);
            e.Add<Light>();
        });

    public static Entity CreatePointLight(IEditorContext editor) =>
        Create(editor, "Point Light", e =>
        {
            e.Transform.Position += new Vector3(0, 2, 0);
            e.Add(new Light { Kind = LightType.Point, Color = new Vector4(1f, 0.85f, 0.6f, 1f), Intensity = 8, Range = 8 }); // as bright a metre away: about 2 on the ground below
        });

    public static Entity CreateSpotLight(IEditorContext editor) =>
        Create(editor, "Spot Light", e =>
        {
            e.Transform.Position += new Vector3(0, 4, 0);
            e.Transform.Rotation = new Vector3(-90, 0, 0); // pointing down
            e.Add(new Light { Kind = LightType.Spot, Intensity = 48, Range = 12, SpotAngle = 50 }); // about 3 on the ground 4 m below
        });

    /// <summary>Everything the Hierarchy's Create menu offers.</summary>
    public static readonly Creator[] Creators =
    [
        new("Basics", "Empty", e => Create(e, "Entity")),
        new("Basics", "Camera", e => CreateCamera(e)),
        .. Enum.GetValues<PrimitiveShape>().Select(shape => new Creator("3D", shape.ToString(), e => CreatePrimitive(e, shape))),
        new("3D", "Character", e => CreateCharacter(e)),
        new("3D", "Terrain", e => CreateTerrain(e)),
        new("3D", "Nature Painter", e => CreateNaturePainter(e)),
        new("3D", "Tree", e => CreateTree(e)),
        new("3D", "Forest Painter", e => CreateForestPainter(e)),
        new("3D", "Grass", e => CreateGrass(e)),
        new("3D", "Lake", e => CreateWater(e, false)),
        new("3D", "Ocean", e => CreateWater(e, true)),
        new("3D", "River", e => CreateRiver(e)),
        new("3D", "Road", e => CreateRoad(e)),
        new("3D", "Road Junction", e => CreateJunction(e)),
        new("3D", "Roundabout", e => CreateRoundabout(e)),
        new("3D", "Floating Box", e => CreateFloater(e)),
        new("Lighting", "Directional Light", e => CreateDirectionalLight(e)),
        new("Lighting", "Point Light", e => CreatePointLight(e)),
        new("Lighting", "Spot Light", e => CreateSpotLight(e)),
        new("Lighting", "Area Light", e => CreateAreaLight(e)),
        new("Lighting", "Glowing Sphere", e => CreateMeshLight(e)),
        new("Lighting", "Reflection Probe", e => CreateReflectionProbe(e)),
        new("Lighting", "Light Probe Grid", e => CreateLightProbeGrid(e)),
        new("Lighting", "Fog Volume", e => CreateFogVolume(e)),
        new("3D", "Humanoid", e => CreateHumanoid(e)),
        new("3D", "Ragdoll Humanoid", e => CreateRagdollHumanoid(e)),
        new("Volumes", "Global Volume", e => CreateVolume(e, global: true)),
        new("Volumes", "Box Volume", e => CreateVolume(e, global: false)),
        new("Audio", "Audio Source", e => CreateAudioSource(e)),
        .. Enum.GetValues<ParticlePreset>().Select(p => new Creator("Effects", $"{p} Particles", e => CreateParticles(e, p))),
        new("UI", "Canvas", e => CreateCanvas(e)),
        new("UI", "Layout Group", e => CreateUI<UILayoutGroup>(e, "Layout Group", new Vector2(480, 320))),
        new("UI", "Panel", e => CreateUI<UIPanel>(e, "Panel", new Vector2(600, 400))),
        new("UI", "Text", e => CreateUI<UIText>(e, "Text", new Vector2(500, 80))),
        new("UI", "Button", e => CreateUI<UIButton>(e, "Button", new Vector2(320, 80))),
        new("UI", "Slider", e => CreateUI<UISlider>(e, "Slider", new Vector2(400, 24))),
        new("UI", "Toggle", e => CreateUI<UIToggle>(e, "Toggle", new Vector2(320, 48))),
        new("UI", "Settings Menus", e => SettingsMenuTemplate.Create(e)),
    ];

    [MenuItem("File/New Scene", Shortcut = "Cmd+N", Order = 20)]
    static void NewScene(IEditorContext editor) => editor.Scenes.New();

    [MenuItem("GameObject/Create Empty", Order = 0)]
    static void CreateEmpty(IEditorContext editor) => Create(editor, "Entity");

    [MenuItem("GameObject/3D Object/Cube", Order = 100)] static void Cube(IEditorContext e) => CreatePrimitive(e, PrimitiveShape.Cube);
    [MenuItem("GameObject/3D Object/Sphere", Order = 101)] static void Sphere(IEditorContext e) => CreatePrimitive(e, PrimitiveShape.Sphere);
    [MenuItem("GameObject/3D Object/Capsule", Order = 102)] static void Capsule(IEditorContext e) => CreatePrimitive(e, PrimitiveShape.Capsule);
    [MenuItem("GameObject/3D Object/Cylinder", Order = 103)] static void Cylinder(IEditorContext e) => CreatePrimitive(e, PrimitiveShape.Cylinder);
    [MenuItem("GameObject/3D Object/Plane", Order = 104)] static void Plane(IEditorContext e) => CreatePrimitive(e, PrimitiveShape.Plane);
    [MenuItem("GameObject/3D Object/Quad", Order = 105)] static void Quad(IEditorContext e) => CreatePrimitive(e, PrimitiveShape.Quad);

    [MenuItem("GameObject/Camera", Order = 200)]
    static void CameraObject(IEditorContext editor) => CreateCamera(editor);

    [MenuItem("GameObject/Light/Directional Light", Order = 201)]
    static void DirectionalLight(IEditorContext editor) => CreateDirectionalLight(editor);

    [MenuItem("GameObject/UI/Canvas", Order = 300)] static void UICanvas(IEditorContext e) => CreateCanvas(e);
    [MenuItem("GameObject/UI/Layout Group", Order = 309)] static void LayoutGroup(IEditorContext e) => CreateUI<UILayoutGroup>(e, "Layout Group", new Vector2(480, 320));
    [MenuItem("GameObject/UI/Panel", Order = 301)] static void UIPanel(IEditorContext e) => CreateUI<UIPanel>(e, "Panel", new Vector2(600, 400));
    [MenuItem("GameObject/UI/Text", Order = 302)] static void UIText(IEditorContext e) => CreateUI<UIText>(e, "Text", new Vector2(500, 80));
    [MenuItem("GameObject/UI/Button", Order = 303)] static void UIButton(IEditorContext e) => CreateUI<UIButton>(e, "Button", new Vector2(320, 80));
    [MenuItem("GameObject/UI/Slider", Order = 304)] static void UISlider(IEditorContext e) => CreateUI<UISlider>(e, "Slider", new Vector2(400, 24));
    [MenuItem("GameObject/UI/Toggle", Order = 305)] static void UIToggle(IEditorContext e) => CreateUI<UIToggle>(e, "Toggle", new Vector2(320, 48));
    [MenuItem("GameObject/UI/Settings Menus", Order = 306)] static void UISettingsMenus(IEditorContext e) => SettingsMenuTemplate.Create(e);

    /// <summary>A Canvas: the root of a game UI (its UI elements go on children).</summary>
    public static Entity CreateCanvas(IEditorContext editor) =>
        editor.Scenes.CreateEntity("Canvas", parent: null, e => e.Add(new Canvas()));

    /// <summary>
    /// A UI element, under the selected UI object (or the scene's canvas; one is made if there isn't any),
    /// centred, <paramref name="size"/> big. One undo step.
    /// </summary>
    public static Entity CreateUI<T>(IEditorContext editor, string name, Vector2 size) where T : UIElement, new()
    {
        using var group = editor.Undo.BeginGroup($"Create {name}");
        var scene = editor.Scenes.Active;
        var selected = editor.Selection.Active as Entity;
        Entity? parent = null;
        for (var e = selected; e is not null && parent is null; e = e.Parent)
            if (e.Get<Canvas>() is not null || e.Components.OfType<UIElement>().Any()) parent = selected;
        parent ??= scene.All().FirstOrDefault(e => e.Get<Canvas>() is not null) ?? CreateCanvas(editor);
        return editor.Scenes.CreateEntity(name, parent, e => e.Add(new T { Size = size }));
    }

    [MenuItem("GameObject/Light/Point Light", Order = 202)]
    static void PointLight(IEditorContext editor) => CreatePointLight(editor);

    [MenuItem("GameObject/Light/Spot Light", Order = 203)]
    static void SpotLight(IEditorContext editor) => CreateSpotLight(editor);

    [MenuItem("GameObject/Light/Area Light", Order = 204)]
    static void AreaLight(IEditorContext editor) => CreateAreaLight(editor);

    [MenuItem("GameObject/Light/Glowing Sphere (Mesh Light)", Order = 205)]
    static void MeshLight(IEditorContext editor) => CreateMeshLight(editor);

    [MenuItem("GameObject/Volume/Global Volume", Order = 230)]
    static void GlobalVolume(IEditorContext editor) => CreateVolume(editor, global: true);

    [MenuItem("GameObject/Volume/Box Volume", Order = 231)]
    static void BoxVolume(IEditorContext editor) => CreateVolume(editor, global: false);

    [MenuItem("GameObject/Light/Reflection Probe", Order = 206)]
    static void ReflectionProbeItem(IEditorContext editor) => CreateReflectionProbe(editor);

    [MenuItem("GameObject/3D Object/Humanoid (with IK)", Order = 112)]
    static void HumanoidItem(IEditorContext editor) => CreateHumanoid(editor);

    [MenuItem("GameObject/3D Object/Humanoid (Ragdoll)", Order = 113)]
    static void RagdollHumanoidItem(IEditorContext editor) => CreateRagdollHumanoid(editor);

    [MenuItem("GameObject/Light/Light Probe Grid", Order = 207)]
    static void LightProbeGridItem(IEditorContext editor) => CreateLightProbeGrid(editor);

    [MenuItem("GameObject/Light/Fog Volume", Order = 208)]
    static void FogVolumeItem(IEditorContext editor) => CreateFogVolume(editor);

    [MenuItem("GameObject/3D Object/Character", Order = 111)]
    static void CharacterItem(IEditorContext editor) => CreateCharacter(editor);

    /// <summary>A character: a capsule you can walk with a script, standing on its feet where the Scene view looks.</summary>
    public static Entity CreateCharacter(IEditorContext editor)
    {
        var character = Create(editor, "Character", e =>
        {
            e.Transform.Position += new Vector3(0, 0.95f, 0);
            e.Add(new CharacterController());
            e.Add(new Collider { Shape = ColliderShape.Capsule, Radius = 0.35f, Height = 1.8f });
            e.Add(new Rigidbody { IsKinematic = true });
        });
        editor.Scenes.CreateEntity("Body", character, body =>
        {
            body.Transform.Scale = new Vector3(0.7f, 0.9f, 0.7f); // the capsule primitive is 1 m wide and 2 m tall
            body.Add(new MeshRenderer { Shape = PrimitiveShape.Capsule });
        });
        return character;
    }

    [MenuItem("GameObject/3D Object/Spline", Order = 112)]
    static void SplineItem(IEditorContext editor) => CreateSpline(editor, tube: false);

    [MenuItem("GameObject/3D Object/Spline Tube", Order = 113)]
    static void SplineTubeItem(IEditorContext editor) => CreateSpline(editor, tube: true);

    /// <summary>A spline of three points, in front of the Scene view; with <paramref name="tube"/>, drawn as a tube. Edit Spline is on, so its points can be moved at once.</summary>
    public static Entity CreateSpline(IEditorContext editor, bool tube)
    {
        var entity = Create(editor, tube ? "Spline Tube" : "Spline", e =>
        {
            e.Add(new Spline());
            if (tube)
            {
                e.Add(new MeshRenderer());
                e.Add(new SplineMesh());
            }
        });
        SplineTools.Edit(entity.Get<Spline>());
        SplineTools.Active = true;
        return entity;
    }

    [MenuItem("GameObject/3D Object/Grid (Square)", Order = 114)]
    static void SquareGridItem(IEditorContext editor) => CreateGrid(editor, GridShape.Square);

    [MenuItem("GameObject/3D Object/Grid (Hex)", Order = 115)]
    static void HexGridItem(IEditorContext editor) => CreateGrid(editor, GridShape.Hex);

    /// <summary>
    /// An empty grid on the ground where the Scene view looks, with a green block and a stone block to paint with, and the Paint tool on.
    /// </summary>
    public static Entity CreateGrid(IEditorContext editor, GridShape shape)
    {
        var entity = Create(editor, shape == GridShape.Hex ? "Hex Grid" : "Grid", e =>
        {
            e.Add(new Grid
            {
                Shape = shape,
                Palette =
                [
                    new GridBrush { Name = "Grass", Color = new Vector4(0.45f, 0.72f, 0.38f, 1) },
                    new GridBrush { Name = "Stone", Color = new Vector4(0.6f, 0.6f, 0.64f, 1), Thickness = 0.3f },
                ],
            });
            e.Transform.Position = new Vector3(MathF.Round(e.Transform.Position.X), 0, MathF.Round(e.Transform.Position.Z));
        });
        GridTools.Tool = GridTool.Paint;
        GridTools.Brush = 0;
        GridTools.Rotation = 0;
        return entity;
    }

    [MenuItem("GameObject/3D Object/Nature Painter", Order = 111)]
    static void NaturePainterItem(IEditorContext editor) => CreateNaturePainter(editor);

    /// <summary>
    /// A layer to paint rocks and shrubs onto the ground with (a pebble, a boulder and a shrub to start with, all brushes on), and the Paint tool on.
    /// </summary>
    public static Entity CreateNaturePainter(IEditorContext editor)
    {
        var entity = Create(editor, "Nature", e => e.Add(new PaintedInstances
        {
            Palette =
            [
                new ScatterBrush { Name = "Pebble", Weight = 4, MinScale = 0.12f, MaxScale = 0.35f, Spacing = 0.5f, Sink = 0.3f, Tilt = 15,
                    Properties = new() { ["Color"] = [0.58f, 0.55f, 0.5f, 1f] } },
                new ScatterBrush { Name = "Boulder", Weight = 1, MinScale = 0.8f, MaxScale = 1.9f, Spacing = 2.5f, Sink = 0.3f, Tilt = 8, AlignToSlope = true,
                    Properties = new() { ["Color"] = [0.46f, 0.44f, 0.42f, 1f] } },
                new ScatterBrush { Name = "Shrub", Weight = 2, MinScale = 0.7f, MaxScale = 1.4f, Spacing = 1.4f, MaxSlope = 30, Shader = "Foliage",
                    Properties = new() { ["Color"] = [0.34f, 0.55f, 0.27f, 1f], ["Height"] = [1f], ["Pivot"] = [-0.5f] } },
            ],
        }));
        NatureTools.Tool = NatureTool.Paint;
        NatureTools.WholePalette = true;
        return entity;
    }

    [MenuItem("GameObject/3D Object/Tree", Order = 112)]
    static void TreeItem(IEditorContext editor) => CreateTree(editor);

    /// <summary>One tree (an oak to start with: pick another in its Inspector) where the Scene view looks, standing on the ground.</summary>
    public static Entity CreateTree(IEditorContext editor, string preset = "Oak") =>
        Create(editor, preset, e =>
        {
            var tree = new Tree();
            tree.Use(preset);
            e.Add(tree);
            e.Transform.Position = new Vector3(e.Transform.Position.X, 0, e.Transform.Position.Z);
        });

    [MenuItem("GameObject/3D Object/Grass", Order = 114)]
    static void GrassItem(IEditorContext editor) => CreateGrass(editor);

    /// <summary>Grass where the Scene view looks (over the scene's terrain, if it has one: centred on it and as big as it).</summary>
    public static Entity CreateGrass(IEditorContext editor)
    {
        var terrain = editor.Scenes.Active.All().FirstOrDefault(e => e.IsActiveInHierarchy() && e.Get<Terrain>() is { Enabled: true });
        return Create(editor, "Grass", e =>
        {
            var grass = new Grass { FlowerDensity = 1.5f };   // (a new one has flowers: the component alone has none, so older scenes stay as they were)
            if (terrain?.Get<Terrain>() is { } land)
            {
                e.Transform.Position = terrain.Transform.WorldPosition();
                grass.Area = new Vector2(Math.Min(land.Size.X, 400), Math.Min(land.Size.Z, 400));
            }
            else e.Transform.Position = new Vector3(e.Transform.Position.X, 0, e.Transform.Position.Z);
            e.Add(grass);
        });
    }

    [MenuItem("GameObject/3D Object/Ground Cover", Order = 114)]
    static void GroundCoverItem(IEditorContext editor) => CreateGroundCover(editor);

    /// <summary>Ground cover (ferns and fallen leaves under trees) where the Scene view looks, over the scene's terrain if it has one (centred on it and as big as it).</summary>
    public static Entity CreateGroundCover(IEditorContext editor)
    {
        var terrain = editor.Scenes.Active.All().FirstOrDefault(e => e.IsActiveInHierarchy() && e.Get<Terrain>() is { Enabled: true });
        return Create(editor, "Ground Cover", e =>
        {
            var cover = new GroundCover();
            if (terrain?.Get<Terrain>() is { } land)
            {
                e.Transform.Position = terrain.Transform.WorldPosition();
                cover.Area = new Vector2(Math.Min(land.Size.X, 400), Math.Min(land.Size.Z, 400));
            }
            else e.Transform.Position = new Vector3(e.Transform.Position.X, 0, e.Transform.Position.Z);
            e.Add(cover);
        });
    }

    [MenuItem("GameObject/3D Object/Lake", Order = 115)]
    static void LakeItem(IEditorContext editor) => CreateWater(editor, false);

    [MenuItem("GameObject/3D Object/Ocean", Order = 116)]
    static void OceanItem(IEditorContext editor) => CreateWater(editor, true);

    /// <summary>A lake (a rectangle of water; over the scene's terrain it is centred on it, a little below the mean height so there are shores) or an ocean that follows the camera.</summary>
    public static Entity CreateWater(IEditorContext editor, bool ocean)
    {
        var terrain = editor.Scenes.Active.All().FirstOrDefault(e => e.IsActiveInHierarchy() && e.Get<Terrain>() is { Enabled: true });
        return Create(editor, ocean ? "Ocean" : "Lake", e =>
        {
            var water = new Water { Infinite = ocean };
            if (terrain?.Get<Terrain>() is { } land)
            {
                e.Transform.Position = terrain.Transform.WorldPosition() + new Vector3(0, land.Size.Y * 0.18f, 0);
                water.Size = new Vector2(land.Size.X, land.Size.Z);
                water.DepthArea = new Vector2(Math.Max(land.Size.X, land.Size.Z) * 1.1f, Math.Max(land.Size.X, land.Size.Z) * 1.1f);
            }
            else e.Transform.Position = new Vector3(e.Transform.Position.X, 0, e.Transform.Position.Z);
            e.Add(water);
        });
    }

    [MenuItem("GameObject/3D Object/Lake in Terrain", Order = 117)]
    static void LakeInTerrainItem(IEditorContext editor) => CreateWaterBody(editor);

    /// <summary>
    /// A lake held by a box, where the Scene view looks: the surface two metres above the ground there, and the box fitted to the basin it fills if the ground round it
    /// holds the water in (otherwise a box of the default size, which you size in the Inspector).
    /// </summary>
    public static Entity CreateWaterBody(IEditorContext editor)
    {
        var terrain = editor.Scenes.Active.All().FirstOrDefault(e => e.IsActiveInHierarchy() && e.Get<Terrain>() is { Enabled: true });
        var entity = Create(editor, "Lake", e =>
        {
            var body = new WaterBody();
            var at = e.Transform.WorldPosition();
            var ground = terrain?.Get<Terrain>() is { } land && land.TryGround(at, out var h, out _, withNormal: false) ? h : at.Y - 2;
            e.Transform.Position = new Vector3(at.X, ground + 2 - body.Box.Y / 2, at.Z);
            e.Add(body);
        });
        if (entity.Get<WaterBody>() is { } placed) placed.FitToBasin();
        return entity;
    }

    [MenuItem("GameObject/3D Object/City Skyline", Order = 118)]
    static void SkylineItem(IEditorContext editor) => CreateSkyline(editor);

    /// <summary>A city of towers where the Scene view looks, filling 600 × 600 m; over a terrain, on the ground there.</summary>
    public static Entity CreateSkyline(IEditorContext editor)
    {
        var terrain = editor.Scenes.Active.All().FirstOrDefault(e => e.IsActiveInHierarchy() && e.Get<Terrain>() is { Enabled: true });
        return Create(editor, "City", e =>
        {
            var at = e.Transform.WorldPosition();
            if (terrain?.Get<Terrain>() is { } land && land.TryGround(at, out var h, out _, withNormal: false)) e.Transform.Position = new Vector3(at.X, h, at.Z);
            e.Add(new Skyline());
        });
    }

    [MenuItem("GameObject/3D Object/River", Order = 116)]
    static void RiverItem(IEditorContext editor) => CreateRiver(editor);

    /// <summary>
    /// A river with a winding path of its own to edit. Over the scene's terrain the path crosses it from one side to the other and is laid on the ground (never running uphill);
    /// otherwise it starts where the Scene view looks and runs level.
    /// </summary>
    public static Entity CreateRiver(IEditorContext editor)
    {
        var terrain = editor.Scenes.Active.All().FirstOrDefault(e => e.IsActiveInHierarchy() && e.Get<Terrain>() is { Enabled: true });
        var entity = Create(editor, "River", e =>
        {
            var spline = new Spline { Points = [] };
            var river = new River();
            var (length, sway) = (80f, 8f);
            if (terrain?.Get<Terrain>() is { } land)
            {
                e.Transform.Position = terrain.Transform.WorldPosition();
                length = land.Size.Z * 0.9f;
                sway = land.Size.X * 0.12f;
            }
            else e.Transform.Position = new Vector3(e.Transform.Position.X, 0, e.Transform.Position.Z);
            for (var i = 0; i <= 6; i++)
            {
                var t = i / 6f;
                spline.Points.Add(new Vector3(MathF.Sin(t * 5.2f) * sway, 0, length / 2 - t * length));
            }
            e.Add(spline);
            e.Add(river);
        });
        // The path is laid on the ground once the object is in the scene (it needs the scene to find the terrain).
        if (terrain is not null) entity.Get<River>()!.SettleOnTerrain(0);
        return entity;
    }

    [MenuItem("GameObject/3D Object/Road", Order = 118)]
    static void RoadItem(IEditorContext editor) => CreateRoad(editor);

    /// <summary>
    /// A road with a winding path of its own to edit. Over the scene's terrain the path crosses it from one side to the other, laid on the ground and draped on it; otherwise it starts
    /// where the Scene view looks and runs level.
    /// </summary>
    public static Entity CreateRoad(IEditorContext editor)
    {
        var terrain = editor.Scenes.Active.All().FirstOrDefault(e => e.IsActiveInHierarchy() && e.Get<Terrain>() is { Enabled: true });
        var entity = Create(editor, "Road", e =>
        {
            var spline = new Spline { Points = [] };
            var road = new Road();
            var (length, sway) = (80f, 6f);
            if (terrain?.Get<Terrain>() is { } land)
            {
                e.Transform.Position = terrain.Transform.WorldPosition();
                length = land.Size.X * 0.9f;
                sway = land.Size.Z * 0.1f;
            }
            else e.Transform.Position = new Vector3(e.Transform.Position.X, 0, e.Transform.Position.Z);
            for (var i = 0; i <= 8; i++)
            {
                var t = i / 8f;
                spline.Points.Add(new Vector3(-length / 2 + t * length, 0, MathF.Sin(t * 6.3f) * sway));
            }
            e.Add(spline);
            e.Add(road);
        });
        // Bedded into the ground, so it doesn't come up through the road.
        if (terrain?.Get<Terrain>() is { } ground) TerrainInspector.Change(editor, ground, "Bed Road", () => entity.Get<Road>()!.Seat(ground, subtle: true));
        return entity;
    }

    [MenuItem("GameObject/3D Object/Road Junction", Order = 119)]
    static void JunctionItem(IEditorContext editor) => CreateJunction(editor);

    /// <summary>A junction where the Scene view looks: end three or more roads near it (or press Snap Roads in its Inspector) and it builds itself.</summary>
    public static Entity CreateJunction(IEditorContext editor) => Create(editor, "Junction", e =>
    {
        e.Add(new RoadJunction());
        e.Transform.Position = new Vector3(e.Transform.Position.X, 0, e.Transform.Position.Z);
    });

    [MenuItem("GameObject/3D Object/Roundabout", Order = 119)]
    static void RoundaboutItem(IEditorContext editor) => CreateRoundabout(editor);

    /// <summary>A roundabout where the Scene view looks: end two or more roads at its middle (or press Snap Roads in its Inspector) and it builds itself, with a ring round a kerbed island.</summary>
    public static Entity CreateRoundabout(IEditorContext editor) => Create(editor, "Roundabout", e =>
    {
        e.Add(new RoadJunction { Style = RoadJunctionStyle.Roundabout, Reach = 14 });
        e.Transform.Position = new Vector3(e.Transform.Position.X, 0, e.Transform.Position.Z);
    });

    [MenuItem("GameObject/3D Object/Floating Box", Order = 117)]
    static void FloaterItem(IEditorContext editor) => CreateFloater(editor);

    /// <summary>A box with a Rigidbody and Buoyant that floats on the water it is over (a boat to try the waves with).</summary>
    public static Entity CreateFloater(IEditorContext editor)
    {
        using var group = editor.Undo.BeginGroup("Create Floating Box");
        var size = new Vector3(2.4f, 0.6f, 1.2f);
        var box = Create(editor, "Floating Box", e =>
        {
            e.Add(new Rigidbody { Mass = 400 });
            e.Add(new Collider { Shape = ColliderShape.Box, Size = size });
            e.Add(new Buoyant());
        });
        editor.Scenes.CreateEntity("Body", box, body =>
        {
            body.Transform.Scale = size;
            body.Add(new MeshRenderer { Shape = PrimitiveShape.Cube, Color = new Vector4(0.8f, 0.55f, 0.25f, 1) });
        });
        return box;
    }

    [MenuItem("GameObject/3D Object/Forest Painter", Order = 113)]
    static void ForestPainterItem(IEditorContext editor) => CreateForestPainter(editor);

    /// <summary>A layer to paint forests with (pine, oak, birch and bush as tree brushes, four different trees of each) and the Paint tool on with the whole palette.</summary>
    public static Entity CreateForestPainter(IEditorContext editor)
    {
        ScatterBrush Brush(string name, string tree, float spacing, float low, float high, float slope) =>
            new() { Name = name, Tree = tree, TreeVariants = 4, Weight = name == "Bush" ? 2 : 1, Spacing = spacing, MinScale = low, MaxScale = high, MaxSlope = slope, Sink = 0.1f, Tilt = 2 };
        var entity = Create(editor, "Forest", e => e.Add(new PaintedInstances
        {
            Palette = [Brush("Pine", "Pine", 4.5f, 0.8f, 1.3f, 35), Brush("Oak", "Oak", 6, 0.8f, 1.2f, 30), Brush("Birch", "Birch", 3.5f, 0.8f, 1.3f, 35), Brush("Bush", "Bush", 1.6f, 0.7f, 1.4f, 40)],
        }));
        NatureTools.Tool = NatureTool.Paint;
        NatureTools.WholePalette = true;
        return entity;
    }

    [MenuItem("GameObject/Vehicle/Car", Order = 120)]
    static void CarItem(IEditorContext editor) => CreateCar(editor);

    [MenuItem("GameObject/Vehicle/Tyre", Order = 121)]
    static void TyreItem(IEditorContext editor) => CreateTyre(editor);

    [MenuItem("GameObject/Vehicle/Bullet", Order = 122)]
    static void BulletItem(IEditorContext editor) => CreateBullet(editor);

    /// <summary>A tyre: one object holding the Tyre and a cylinder drawn on its side as the wheel, with room for it to turn under a Car.</summary>
    public static Entity CreateTyre(IEditorContext editor, Entity? parent = null, string name = "Tyre", Vector3? at = null, float steer = 0, float drive = 0, float handbrake = 0) =>
        editor.Scenes.CreateEntity(name, parent, e =>
        {
            if (at is { } position) e.Transform.Position = position;
            var tyre = new Tyre { SteerFactor = steer, DriveShare = drive, HandbrakeShare = handbrake, MeshRotation = new Vector3(0, 0, 90) };
            e.Add(tyre);
            e.Add(new MeshRenderer { Shape = PrimitiveShape.Cylinder, Color = new Vector4(0.12f, 0.12f, 0.13f, 1) });
            e.Transform.Scale = new Vector3(tyre.Radius * 2, tyre.Width / 2, tyre.Radius * 2); // a cylinder is 1 across and 2 along its axis
        });

    /// <summary>
    /// A rear-wheel-drive car at the origin of what the Scene view looks at: a body with a Rigidbody, a box collider and a Car, and four tyres at its
    /// corners (the front two steer, the back two drive and take the handbrake). One undo step.
    /// </summary>
    public static Entity CreateCar(IEditorContext editor)
    {
        using var group = editor.Undo.BeginGroup("Create Car");
        var car = Create(editor, "Car", e =>
        {
            e.Transform.Position += new Vector3(0, 0.75f, 0);
            e.Add(new Rigidbody { Mass = 1200 });
            e.Add(new Collider { Shape = ColliderShape.Box, Size = new Vector3(1.8f, 0.5f, 4.2f), Center = new Vector3(0, 0.1f, 0) });
            e.Add(new Car());
        });
        editor.Scenes.CreateEntity("Body", car, body =>
        {
            body.Transform.Position = new Vector3(0, 0.1f, 0);
            body.Transform.Scale = new Vector3(1.8f, 0.5f, 4.2f);
            body.Add(new MeshRenderer { Shape = PrimitiveShape.Cube, Color = new Vector4(0.75f, 0.2f, 0.18f, 1) });
        });
        CreateTyre(editor, car, "Front Left", new Vector3(-0.85f, -0.3f, -1.3f), steer: 1);
        CreateTyre(editor, car, "Front Right", new Vector3(0.85f, -0.3f, -1.3f), steer: 1);
        CreateTyre(editor, car, "Rear Left", new Vector3(-0.85f, -0.3f, 1.3f), drive: 1, handbrake: 1);
        CreateTyre(editor, car, "Rear Right", new Vector3(0.85f, -0.3f, 1.3f), drive: 1, handbrake: 1);
        editor.Selection.Select(car);
        return car;
    }

    /// <summary>A small round bullet with a Bullet on it (an impact prefab and your own mesh go on afterwards).</summary>
    public static Entity CreateBullet(IEditorContext editor) =>
        Create(editor, "Bullet", e =>
        {
            e.Transform.Scale = new Vector3(0.08f);
            e.Add(new MeshRenderer { Shape = PrimitiveShape.Sphere, Color = new Vector4(1f, 0.85f, 0.3f, 1) });
            e.Add(new Bullet { Radius = 0.04f });
        });

    [MenuItem("GameObject/3D Object/Terrain", Order = 110)]
    static void TerrainItem(IEditorContext editor) => CreateTerrain(editor);

    /// <summary>A terrain of gentle hills, centred where the Scene view looks, with its lowest ground at the grid's level.</summary>
    public static Entity CreateTerrain(IEditorContext editor) =>
        Create(editor, "Terrain", e =>
        {
            var terrain = new Terrain();
            terrain.Generate(1, 3, 5, 0.35f, 0.1f);
            e.Add(terrain);
            e.Transform.Position = new Vector3(e.Transform.Position.X, 0, e.Transform.Position.Z);
        });

    [MenuItem("GameObject/Effects/Fire", Order = 250)] static void FireItem(IEditorContext e) => CreateParticles(e, ParticlePreset.Fire);
    [MenuItem("GameObject/Effects/Smoke", Order = 251)] static void SmokeItem(IEditorContext e) => CreateParticles(e, ParticlePreset.Smoke);
    [MenuItem("GameObject/Effects/Sparks", Order = 252)] static void SparksItem(IEditorContext e) => CreateParticles(e, ParticlePreset.Sparks);
    [MenuItem("GameObject/Effects/Explosion", Order = 253)] static void ExplosionItem(IEditorContext e) => CreateParticles(e, ParticlePreset.Explosion);
    [MenuItem("GameObject/Effects/Rain", Order = 254)] static void RainItem(IEditorContext e) => CreateParticles(e, ParticlePreset.Rain);
    [MenuItem("GameObject/Effects/Snow", Order = 255)] static void SnowItem(IEditorContext e) => CreateParticles(e, ParticlePreset.Snow);
    [MenuItem("GameObject/Effects/Magic", Order = 256)] static void MagicItem(IEditorContext e) => CreateParticles(e, ParticlePreset.Magic);
    [MenuItem("GameObject/Effects/Fountain", Order = 257)] static void FountainItem(IEditorContext e) => CreateParticles(e, ParticlePreset.Fountain);

    /// <summary>A particle system set up as a preset, a little above the ground (rain and snow high up, over the scene).</summary>
    public static Entity CreateParticles(IEditorContext editor, ParticlePreset preset) =>
        Create(editor, $"{preset} Particles", e =>
        {
            var system = new ParticleSystem();
            system.ApplyPreset(preset);
            if (PresetLibrary.Find(editor, typeof(ParticleSystem), preset.ToString()) is { IsBuiltIn: false } own) system = (ParticleSystem)own.Preset.Instantiate(system); // the project's Fire.preset replaces the editor's
            e.Transform.Position += new Vector3(0, preset is ParticlePreset.Rain or ParticlePreset.Snow ? 8f : 0.5f, 0);
            e.Add(system);
        });

    [MenuItem("GameObject/Audio/Audio Source", Order = 240)]
    static void AudioSourceItem(IEditorContext editor) => CreateAudioSource(editor);

    /// <summary>An empty Audio Source (drop a sound on its Clip slot).</summary>
    public static Entity CreateAudioSource(IEditorContext editor) => Create(editor, "Audio Source", e => e.Add(new AudioSource { PlayOnAwake = false }));

    /// <summary>A reflection probe a little above the ground, with a room-sized box.</summary>
    public static Entity CreateReflectionProbe(IEditorContext editor) =>
        Create(editor, "Reflection Probe", e =>
        {
            e.Transform.Position += new Vector3(0, 1.5f, 0);
            e.Add(new ReflectionProbe());
        });

    /// <summary>The built-in person (a 1.8 m figure with a walk cycle) with an Animator and an IKRig: stand it on stairs or slopes in Play mode and its feet follow the ground.</summary>
    public static Entity CreateHumanoid(IEditorContext editor) =>
        Create(editor, "Humanoid", e =>
        {
            e.Add(new MeshRenderer { Model = HumanoidModel.Path });
            e.Add(new Animator { Clip = "Walk", PlayOnAwake = true });
            e.Add(new IKRig());
        });

    /// <summary>The built-in person with an IKRig and a Ragdoll: in Play mode it follows its animation with a physical body that can be shoved, knocked down and left lying (hit it from a script with Ragdoll.Hit).</summary>
    public static Entity CreateRagdollHumanoid(IEditorContext editor) =>
        Create(editor, "Ragdoll Humanoid", e =>
        {
            e.Add(new MeshRenderer { Model = HumanoidModel.Path });
            e.Add(new Animator { Clip = "Walk", PlayOnAwake = true });
            e.Add(new IKRig());
            e.Add(new Ragdoll());
        });

    /// <summary>A light probe grid over the area round where the Scene view looks, with a box 100 m across and 32 m tall to bake once the scenery is in.</summary>
    public static Entity CreateLightProbeGrid(IEditorContext editor) =>
        Create(editor, "Light Probe Grid", e =>
        {
            e.Transform.Position += new Vector3(0, 12, 0);
            e.Add(new LightProbeGrid());
        });

    /// <summary>A box of fog 10 m across and 4 m tall where the Scene view looks (lit like the scene's volumetric fog: seen through post-processing).</summary>
    public static Entity CreateFogVolume(IEditorContext editor) =>
        Create(editor, "Fog Volume", e =>
        {
            e.Transform.Position += new Vector3(0, 2, 0);
            e.Add(new FogVolume());
        });

    /// <summary>A post-processing volume with the usual starting look: filmic tonemapping and a little bloom.</summary>
    public static Entity CreateVolume(IEditorContext editor, bool global) =>
        Create(editor, global ? "Global Volume" : "Box Volume", e =>
        {
            var volume = new Volume { IsGlobal = global, Priority = global ? 0 : 1 };
            volume.Tonemapping.Active = true;
            volume.Bloom.Active = true;
            e.Add(volume);
        });

    public static Entity CreateAreaLight(IEditorContext editor) =>
        Create(editor, "Area Light", e =>
        {
            e.Transform.Position += new Vector3(0, 3, 0);
            e.Transform.Rotation = new Vector3(-90, 0, 0); // facing down
            e.Add(new Light { Kind = LightType.Area, Intensity = 2.5f, Range = 10, AreaSize = new Vector2(2, 1) });
        });

    /// <summary>A sphere that glows: a mesh light, drawn glowing as bright as the light it gives.</summary>
    public static Entity CreateMeshLight(IEditorContext editor) =>
        Create(editor, "Glowing Sphere", e =>
        {
            e.Transform.Position += new Vector3(0, 1, 0);
            e.Transform.Scale = new Vector3(0.5f);
            var renderer = new MeshRenderer { Shape = PrimitiveShape.Sphere, Shader = "Unlit", CastShadows = false };
            renderer.Color = new Vector4(1f, 0.8f, 0.5f, 1f);
            e.Add(renderer);
            e.Add(new Light { Kind = LightType.Mesh, Color = new Vector4(1f, 0.8f, 0.5f, 1f), Intensity = 20, Range = 8 }); // how bright its surface is: a small bulb glows hard
        });

    [MenuItem("Edit/Duplicate", Shortcut = "Cmd+D", Order = 50, Validate = nameof(HasSelection))]
    static void Duplicate(IEditorContext editor) => editor.Scenes.Duplicate(editor.Selection.Objects.OfType<Entity>());

    [MenuItem("Edit/Select All", Shortcut = "Cmd+A", Order = 49)]
    static void SelectAll(IEditorContext editor) => editor.Selection.Select(editor.Scenes.Active.All().Cast<object>());

    [MenuItem("Edit/Delete", Shortcut = "Cmd+Backspace", Order = 51, Validate = nameof(HasSelection))]
    static void Delete(IEditorContext editor) => editor.Scenes.Delete(editor.Selection.Objects.OfType<Entity>());

    [MenuItem("Edit/Frame Selected", Shortcut = "F", Order = 52, Validate = nameof(HasSelection))]
    static void FrameSelected(IEditorContext editor)
    {
        foreach (var view in editor.Panels.OpenPanels.OfType<SceneViewPanel>()) view.FrameSelected();
    }

    [MenuItem("Edit/Drop to Ground", Shortcut = "Cmd+G", Order = 53, Validate = nameof(HasSelection))]
    static void DropToGroundItem(IEditorContext editor) => DropToGround(editor, editor.Selection.Objects.OfType<Entity>().ToList(), level: false);

    [MenuItem("Edit/Level Ground Under", Order = 54, Validate = nameof(HasSelection))]
    static void LevelUnderItem(IEditorContext editor) => DropToGround(editor, editor.Selection.Objects.OfType<Entity>().ToList(), level: true);

    /// <summary>
    /// Stands things on the terrain under them: each is moved so the bottom of its mesh rests on the ground, wherever its pivot is. With <paramref name="level"/> the ground
    /// under each is first made flat to its footprint (a pad for a building), at the height it had under the middle. One undo step.
    /// </summary>
    public static int DropToGround(IEditorContext editor, IReadOnlyList<Entity> entities, bool level)
    {
        var terrains = editor.Scenes.Active.All().Select(e => e.Get<Terrain>()).OfType<Terrain>().Where(t => t.Enabled).ToList();
        var moved = new List<(Entity Entity, Vector3 Before, Vector3 After)>();
        var states = new Dictionary<Terrain, TerrainState>();
        foreach (var entity in entities)
        {
            if (entity.Get<Terrain>() is not null) continue;
            var bounds = entity.Get<MeshRenderer>() is null ? new BoundingBox(entity.Transform.WorldPosition(), entity.Transform.WorldPosition()) : SceneRenderer.WorldBounds(entity);
            var middle = bounds.Center;
            if (terrains.FirstOrDefault(t => t.Contains(middle with { Y = 0 })) is not { } terrain) continue;
            var ground = terrain.HeightAt(middle with { Y = 0 });
            if (level)
            {
                if (!states.ContainsKey(terrain)) states[terrain] = terrain.Capture();
                TerrainLandforms.Level(terrain, middle, new Vector2(bounds.Size.X, bounds.Size.Z) / 2 + Vector2.One, ground, blend: 6);
            }
            var before = entity.Transform.WorldPosition();
            var after = before + new Vector3(0, ground - (bounds.Center.Y - bounds.Size.Y / 2), 0);
            entity.Transform.SetWorldPosition(after);
            moved.Add((entity, before, after));
        }
        if (moved.Count == 0) return 0;
        var now = states.Keys.ToDictionary(t => t, t => t.Capture());
        editor.Undo.Record(new UndoableAction(level ? "Level Ground Under" : "Drop to Ground",
            () => { foreach (var (t, s) in now) t.Restore(s); foreach (var m in moved) m.Entity.Transform.SetWorldPosition(m.After); editor.Scenes.MarkDirty(); },
            () => { foreach (var (t, s) in states) t.Restore(s); foreach (var m in moved) m.Entity.Transform.SetWorldPosition(m.Before); editor.Scenes.MarkDirty(); }));
        editor.Scenes.MarkDirty();
        return moved.Count;
    }

    [MenuItem("Edit/Transform Tool/Move", Shortcut = "W", Order = 60)]
    static void MoveTool(IEditorContext editor) => SetTool(editor, TransformTool.Move);

    [MenuItem("Edit/Transform Tool/Rotate", Shortcut = "E", Order = 61)]
    static void RotateTool(IEditorContext editor) => SetTool(editor, TransformTool.Rotate);

    [MenuItem("Edit/Transform Tool/Scale", Shortcut = "R", Order = 62)]
    static void ScaleTool(IEditorContext editor) => SetTool(editor, TransformTool.Scale);

    [MenuItem("Edit/Transform Tool/Toggle Global or Local Axes", Shortcut = "X", Order = 70)]
    static void ToggleSpace(IEditorContext editor)
    {
        foreach (var view in editor.Panels.OpenPanels.OfType<SceneViewPanel>())
            view.Space = view.Space == TransformSpace.Global ? TransformSpace.Local : TransformSpace.Global;
    }

    static void SetTool(IEditorContext editor, TransformTool tool)
    {
        foreach (var view in editor.Panels.OpenPanels.OfType<SceneViewPanel>()) view.Tool = tool;
    }

    static bool HasSelection(IEditorContext editor) => editor.Selection.Objects.OfType<Entity>().Any();
}

/// <summary>The scene's entities as a tree. Click to select, Cmd/Ctrl-click to add to the selection, double-click to frame.</summary>
[Panel("Hierarchy", Id = "geewiz.hierarchy", Zone = DockZone.Left, OpenByDefault = true, MenuOrder = 9)]
public sealed class HierarchyPanel : EditorPanel
{
    static readonly FlyoutItem[] CreateItems = [.. SceneCommands.Creators.Select(o => new FlyoutItem(o.Category, o.Label))];

    protected override void OnGui(Gui gui)
    {
        var scenes = Editor.Scenes;
        var scene = scenes.Active;

        var choice = -1;
        gui.NextItemWidth(120);
        if (gui.FlyoutDropdown("##create", "Create…", ref choice, CreateItems) && choice >= 0) SceneCommands.Creators[choice].Create(Editor);
        gui.SameLine();
        var role = $"{ScenePresentation.Symbol(scene.Kind)} {ScenePresentation.Label(scene.Kind)}";
        gui.Text($"{role}  ·  {scene.Name}{(scenes.HasUnsavedChanges ? " •" : "")}", scenes.HasUnsavedChanges ? TextTone.Warning : ScenePresentation.Tone(scene.Kind));
        gui.Tooltip("Window > Scene Settings: the scene's kind, and loading screen options");
        gui.Tooltip(scenes.Path is { } path ? $"{path}{(scenes.HasUnsavedChanges ? " (not saved: Cmd+S)" : "")}" : "Not saved yet (Cmd+S saves it in Assets/Scenes)");

        gui.NextItemWidth(-1);
        gui.SearchField("##search", ref _search, "Search  (t:Light finds a component)", 128);
        gui.Tooltip("Shows every object whose name has these words in it, wherever it is, with where it sits. \"t:\" finds objects with a component: \"t:Light\", \"t:Rigidbody\". Escape clears it.");
        if (_search.Length > 0 && gui.KeyPressed("Escape")) _search = "";
        NoticeSelection();
        if (_renaming is not null && Editor.Selection.Active != _renaming) _renaming = null; // picked something else: the rename is dropped

        using (gui.ScrollArea("##entities"))
        {
            if (scene.Roots.Count == 0) gui.Text("The scene is empty. Use Create... above or the GameObject menu, or drag a prefab here.", TextTone.Muted);
            _gap = 0;
            if (_search.Trim().Length > 0) DrawMatches(gui, scene);
            else DrawRows(gui, scene.Roots);
            if (gui.IsDragging(PrefabCommands.EntityDragKind)) gui.ScrollAtDragEdge();
            if (_gap > 0) gui.Gap(_gap);
        }
        (_rows, _) = ([.. _drawing], 0);          // the rows as they were just shown: what a Shift-click stretches across
        _drawing.Clear();
        if (IsFocused) Navigate(gui);
        // Dropped on empty space: a prefab is placed at the top level; an object moves to the top level.
        if (PrefabCommands.DroppedPrefab(gui) is { } prefab) PrefabCommands.Place(Editor, prefab, position: SceneViewPanel.Pivot);
        if (PrefabCommands.DroppedEntity(gui, Editor) is { } entity) Editor.Scenes.SetParent(Dragging(entity), parent: null);
    }

    /// <summary>What a drag of <paramref name="entity"/> moves: the whole selection if it's part of it, else just it.</summary>
    IReadOnlyList<Entity> Dragging(Entity entity) =>
        Editor.Selection.Contains(entity) ? [.. Editor.Selection.Objects.OfType<Entity>()] : [entity];

    /// <summary>An object dropped on a row: on its top edge goes before it, bottom edge after it, middle inside it.</summary>
    void DropOnRow(string draggedId, Entity row, DropPlacement placement)
    {
        if (!Guid.TryParse(draggedId, out var id) || Editor.Scenes.Active.Find(id) is not { } dragged || dragged == row) return;
        var moving = Dragging(dragged);
        var siblings = row.Parent?.Children ?? Editor.Scenes.Active.Roots;
        var moved = placement switch
        {
            DropPlacement.Before => Editor.Scenes.SetParent(moving, row.Parent, insertBefore: row),
            DropPlacement.After => Editor.Scenes.SetParent(moving, row.Parent, insertBefore: siblings.SkipWhile(s => s != row).Skip(1).FirstOrDefault(s => !moving.Contains(s))),
            _ => Editor.Scenes.SetParent(moving, row),
        };
        if (!moved && placement == DropPlacement.Inside && moving.Any(m => IsInside(row, m))) Log.Warning($"Can't put {dragged.Name} inside itself.");
    }

    static bool IsInside(Entity entity, Entity ancestor)
    {
        for (var e = entity; e is not null; e = e.Parent)
            if (e == ancestor) return true;
        return false;
    }

    /// <summary>Right-click on a row: make a child, duplicate, delete, unparent.</summary>
    void RowMenu(Gui gui, Entity entity)
    {
        if (!gui.ContextMenu("##rowMenu")) return;
        if (!Editor.Selection.Contains(entity)) Editor.Selection.Select(entity);
        var selected = Editor.Selection.Objects.OfType<Entity>().ToList();
        if (gui.MenuItem("Rename", shortcut: "F2")) StartRename(entity);
        if (gui.MenuItem("Create Empty Child")) Editor.Scenes.CreateEntity("Entity", entity);
        if (gui.MenuItem("Duplicate", shortcut: "Cmd+D")) Editor.Scenes.Duplicate(selected);
        if (gui.MenuItem("Delete", shortcut: "Cmd+Backspace")) Editor.Scenes.Delete(selected);
        if (gui.MenuItem("Unparent", enabled: selected.Any(e => e.Parent is not null))) Editor.Scenes.SetParent(selected, parent: null);
        if (gui.MenuItem("Frame", shortcut: "F")) Frame(entity);
        gui.EndContextMenu();
    }

    /// <summary>
    /// One row and, if it's open, its children. Rows off screen are only counted, not drawn: runs of them become
    /// one gap of the same height, so a scene of thousands of objects costs what the rows on screen cost.
    /// </summary>
    void DrawEntity(Gui gui, Entity entity)
    {
        var leaf = entity.Children.Count == 0;
        var open = !leaf && !_closed.Contains(entity.Id);
        _drawing.Add(entity);
        if (entity == _reveal)
        {
            // Selected somewhere else (the Scene view, a search): bring its row into view.
            if (_rowHeight > 0 && !gui.IsVisible(_gap, _rowHeight)) gui.ScrollTo(gui.CursorY + _gap);
            _reveal = null;
        }
        if (_rowHeight > 0 && !gui.IsVisible(_gap, _rowHeight))
        {
            _gap += _rowHeight;
            if (!open) return;
            using (gui.Indent()) DrawRows(gui, entity.Children);
            return;
        }
        if (_gap > 0) { gui.Gap(_gap); _gap = 0; }

        var top = gui.CursorY;
        using (gui.Id(entity.Id.ToString()))
        {
            var label = entity.IsActiveInHierarchy() ? entity.Name : $"{entity.Name} (inactive)";
            // Prefab instances are blue, like in Unity.
            var tone = entity.PrefabId is not null || entity.Get<PrefabInstance>() is not null ? TextTone.Accent : TextTone.Normal;
            if (!leaf) gui.SetNextOpen(open);
            var renaming = entity == _renaming;
            var nowOpen = gui.TreeNode(renaming ? "##renaming" : label, defaultOpen: true, selected: Editor.Selection.Contains(entity), leaf: leaf, tone);
            if (renaming) DrawRename(gui, entity);
            if (!leaf && nowOpen != open) { if (nowOpen) _closed.Remove(entity.Id); else _closed.Add(entity.Id); }
            open = nowOpen;
            gui.DragSource(PrefabCommands.EntityDragKind, entity.Id.ToString(), entity.Name);
            if (gui.DropTarget(PrefabCommands.EntityDragKind, out var placement) is { } dragged) DropOnRow(dragged, entity, placement);
            if (PrefabCommands.DroppedPrefab(gui) is { } prefab) PrefabCommands.Place(Editor, prefab, parent: entity);
            RowMenu(gui, entity);
            if (EntityInspector.DroppedComponent(gui) is { } component && EntityInspector.AddByName(Editor, entity, component))
                Editor.Selection.Select(entity); // show what was added

            if (gui.ItemDoubleClicked) Frame(entity);
            else if (gui.ItemClicked) Click(entity, gui.Modifiers);
            DrawActiveToggle(gui, entity);
            if (gui.CursorY - top is > 0 and var height) _rowHeight = height;

            if (!open) return;
            DrawRows(gui, entity.Children);
            gui.TreePop();
        }
    }

    /// <summary>
    /// The rows of a list of objects, by index rather than over a copy (no allocation), stopping at the count it
    /// started with: a row's menu or a drop can add or remove objects mid-draw, and they show properly next frame.
    /// </summary>
    void DrawRows(Gui gui, List<Entity> list)
    {
        var count = list.Count;
        for (var i = 0; i < count && i < list.Count; i++) DrawEntity(gui, list[i]);
    }

    /// <summary>
    /// The arrow keys, while the Hierarchy has the keyboard: Up and Down move the selection a row (held, they keep going); Right unfolds
    /// the selected object, or goes to its first child if it's open; Left folds it, or goes to its parent.
    /// </summary>
    void Navigate(Gui gui)
    {
        if (_renaming is not null) return;
        if (gui.Modifiers.HasFlag(KeyModifiers.Primary))
        {
            if (gui.KeyPressed("C")) { Editor.Scenes.CopyObjects(Editor.Selection.Objects.OfType<Entity>()); return; }
            if (gui.KeyPressed("V")) { Editor.Scenes.PasteObjects(); return; }
        }
        if (Editor.Selection.Active is not Entity active) return;
        void Step(Entity target)
        {
            if (!gui.Modifiers.HasFlag(KeyModifiers.Shift)) { Pick(target); return; }
            if (_anchor == null || !_rows.Contains(_anchor) || !Editor.Selection.Contains(_anchor)) _anchor = active;
            Click(target,KeyModifiers.Shift);
            _reveal = target;
        }
        if (gui.KeyPressed("F2")) { StartRename(active); return; }
        var row = _rows.IndexOf(active);
        if (row < 0) return;
        if (gui.KeyRepeated("DownArrow") && row + 1 < _rows.Count) Step(_rows[row + 1]);
        else if (gui.KeyRepeated("UpArrow") && row > 0) Step(_rows[row - 1]);
        else if (_search.Trim().Length > 0) return; // the rest is about the tree
        else if (gui.KeyRepeated("RightArrow") && active.Children.Count > 0)
        {
            if (!_closed.Remove(active.Id)) Pick(active.Children[0]);
        }
        else if (gui.KeyRepeated("LeftArrow"))
        {
            if (active.Children.Count > 0 && _closed.Add(active.Id)) { }
            else if (active.Parent is { } parent) Pick(parent);
        }
    }

    Entity? _renaming;
    string _newName = "";
    bool _focusRename;

    /// <summary>Renaming in the row itself (F2, or Rename in the row's menu): Enter or clicking away keeps the name, Escape doesn't.</summary>
    void StartRename(Entity entity)
    {
        (_renaming, _newName, _focusRename) = (entity, entity.Name, true);
        _reveal = entity;
    }

    void DrawRename(Gui gui, Entity entity)
    {
        gui.SameLine();
        if (_focusRename) { gui.FocusNext(); _focusRename = false; }
        gui.NextItemWidth(MathF.Max(80, gui.AvailableWidth - 34));
        gui.TextField("##newName", ref _newName, 128);
        var done = gui.ItemDeactivatedAfterEdit || gui.KeyPressed("Enter");
        if (gui.KeyPressed("Escape")) { _renaming = null; return; }
        if (!done) return;
        _renaming = null;
        var name = _newName.Trim();
        if (name.Length == 0 || name == entity.Name) return;
        var before = entity.Name;
        Editor.Undo.Execute("Rename", () => { entity.Name = name; Editor.Scenes.MarkDirty(); }, () => { entity.Name = before; Editor.Scenes.MarkDirty(); });
    }

    void Pick(Entity entity)
    {
        _clicked = entity;
        _anchor = entity;
        Editor.Selection.Select(entity);
        _reveal = entity; // keep it on screen
    }

    string _search = "";
    Entity? _reveal, _lastActive, _clicked;

    /// <summary>
    /// When the selection changes to an object picked anywhere but here (the Scene view, a search result, a script), unfold the rows
    /// above it and scroll to it, so the Hierarchy always shows what's selected.
    /// </summary>
    void NoticeSelection()
    {
        var active = Editor.Selection.Active as Entity;
        if (active == _lastActive) return;
        _lastActive = active;
        if (active is null || active == _clicked) return;
        for (var parent = active.Parent; parent is not null; parent = parent.Parent) _closed.Remove(parent.Id);
        _reveal = active;
    }

    /// <summary>Search results: every object matching all the words, as a flat list with where each one sits.</summary>
    void DrawMatches(Gui gui, Scene scene)
    {
        var words = _search.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var found = 0;
        foreach (var entity in scene.All())
        {
            if (!Matches(entity, words)) continue;
            found++;
            _drawing.Add(entity);
            if (_rowHeight > 0 && !gui.IsVisible(_gap, _rowHeight)) { _gap += _rowHeight; continue; }
            if (_gap > 0) { gui.Gap(_gap); _gap = 0; }
            using var id = gui.Id(entity.Id.ToString());
            var top = gui.CursorY;
            var path = entity.Parent is null ? "" : $"   ·  {PathOf(entity.Parent)}";
            var tone = entity.IsActiveInHierarchy() ? TextTone.Normal : TextTone.Muted;
            gui.TreeNode($"{entity.Name}{path}", selected: Editor.Selection.Contains(entity), leaf: true, tone: tone);
            if (gui.ItemDoubleClicked) Frame(entity);
            else if (gui.ItemClicked) Click(entity, gui.Modifiers);
            RowMenu(gui, entity);
            gui.TreePop();
            if (gui.CursorY - top is > 0 and var height) _rowHeight = height;
        }
        if (found == 0) gui.Text($"Nothing called \"{_search.Trim()}\".", TextTone.Muted);
    }

    /// <summary>Whether every word is in the object's name, or for "t:Word", in the name of one of its components.</summary>
    public static bool Matches(Entity entity, string[] words)
    {
        foreach (var word in words)
        {
            if (word.StartsWith("t:", StringComparison.OrdinalIgnoreCase) && word.Length > 2)
            {
                var type = word[2..];
                if (!entity.Components.Any(c => c.GetType().Name.Contains(type, StringComparison.OrdinalIgnoreCase))) return false;
            }
            else if (!entity.Name.Contains(word, StringComparison.OrdinalIgnoreCase)) return false;
        }
        return true;
    }

    static string PathOf(Entity entity)
    {
        var names = new List<string>();
        for (var e = entity; e is not null && names.Count < 6; e = e.Parent) names.Add(e.Name);
        names.Reverse();
        return string.Join(" › ", names);
    }

    /// <summary>Objects whose rows are folded (everything starts open).</summary>
    readonly HashSet<Guid> _closed = [];
    float _rowHeight, _gap;

    readonly List<Entity> _drawing = [];
    List<Entity> _rows = [];
    Entity? _anchor;

    /// <summary>
    /// A click on a row: alone it selects; Cmd/Ctrl adds or takes away; Shift selects every row from the last one clicked to this one (with Cmd/Ctrl too, adding them to
    /// what is selected).
    /// </summary>
    void Click(Entity entity, KeyModifiers modifiers)
    {
        var from = _anchor is not null ? _rows.IndexOf(_anchor) : -1;
        var to = _rows.IndexOf(entity);
        if (modifiers.HasFlag(KeyModifiers.Shift) && from >= 0 && to >= 0)
        {
            var between = _rows.GetRange(Math.Min(from, to), Math.Abs(to - from) + 1);
            if (to < from) between.Reverse();                  // the one clicked ends up the active one
            else if (between[^1] != entity) between.Reverse();
            var kept = modifiers.HasFlag(KeyModifiers.Primary) ? Editor.Selection.Objects.Where(o => o is not Entity e || !between.Contains(e)) : [];
            Editor.Selection.Select(kept.Concat(between.Cast<object>()).ToList());
            return;                                              // the anchor stays, so another Shift-click re-stretches from it
        }
        _clicked = entity; // picked here: it's already in view
        if (modifiers.HasFlag(KeyModifiers.Primary)) Editor.Selection.Toggle(entity);
        else Editor.Selection.Select(entity);
        _anchor = entity;
    }

    /// <summary>
    /// The tickbox at the end of a row turns the object on and off (with its children), undoably. Ticking a
    /// selected object sets every selected one.
    /// </summary>
    void DrawActiveToggle(Gui gui, Entity entity)
    {
        var active = entity.Active;
        var changed = gui.RowToggle("##active", ref active);
        gui.Tooltip(entity.Active ? "On: untick to hide it (and its children)" : "Off: tick to show it");
        if (!changed) return;
        var targets = Editor.Selection.Contains(entity) ? Editor.Selection.Objects.OfType<Entity>().ToList() : [entity];
        var before = targets.Select(t => t.Active).ToList();
        var value = active;
        Editor.Undo.Execute(value ? "Turn On" : "Turn Off",
            () => { foreach (var t in targets) t.Active = value; Editor.Scenes.MarkDirty(); },
            () => { for (var i = 0; i < targets.Count; i++) targets[i].Active = before[i]; Editor.Scenes.MarkDirty(); });
    }

    void Frame(Entity entity)
    {
        Editor.Selection.Select(entity);
        foreach (var view in Editor.Panels.OpenPanels.OfType<SceneViewPanel>()) view.FrameSelected();
    }
}
