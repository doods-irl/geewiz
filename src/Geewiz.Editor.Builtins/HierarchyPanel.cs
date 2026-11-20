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
            e.Add(new Light { Kind = LightType.Point, Color = new Vector4(1f, 0.85f, 0.6f, 1f), Intensity = 2, Range = 8 });
        });

    public static Entity CreateSpotLight(IEditorContext editor) =>
        Create(editor, "Spot Light", e =>
        {
            e.Transform.Position += new Vector3(0, 4, 0);
            e.Transform.Rotation = new Vector3(-90, 0, 0); // pointing down
            e.Add(new Light { Kind = LightType.Spot, Intensity = 3, Range = 12, SpotAngle = 50 });
        });

    /// <summary>Everything the Hierarchy's Create menu offers.</summary>
    public static readonly Creator[] Creators =
    [
        new("Basics", "Empty", e => Create(e, "Entity")),
        new("Basics", "Camera", e => CreateCamera(e)),
        .. Enum.GetValues<PrimitiveShape>().Select(shape => new Creator("3D", shape.ToString(), e => CreatePrimitive(e, shape))),
        new("3D", "Character", e => CreateCharacter(e)),
        new("3D", "Terrain", e => CreateTerrain(e)),
        new("Lighting", "Directional Light", e => CreateDirectionalLight(e)),
        new("Lighting", "Point Light", e => CreatePointLight(e)),
        new("Lighting", "Spot Light", e => CreateSpotLight(e)),
        new("Lighting", "Area Light", e => CreateAreaLight(e)),
        new("Lighting", "Glowing Sphere", e => CreateMeshLight(e)),
        new("Lighting", "Reflection Probe", e => CreateReflectionProbe(e)),
        new("Volumes", "Global Volume", e => CreateVolume(e, global: true)),
        new("Volumes", "Box Volume", e => CreateVolume(e, global: false)),
        new("Audio", "Audio Source", e => CreateAudioSource(e)),
        .. Enum.GetValues<ParticlePreset>().Select(p => new Creator("Effects", $"{p} Particles", e => CreateParticles(e, p))),
        new("UI", "Canvas", e => CreateCanvas(e)),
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

    /// <summary>A sphere that glows: an Unlit warm shader to look lit, and a mesh light that lights its surroundings.</summary>
    public static Entity CreateMeshLight(IEditorContext editor) =>
        Create(editor, "Glowing Sphere", e =>
        {
            e.Transform.Position += new Vector3(0, 1, 0);
            e.Transform.Scale = new Vector3(0.5f);
            var renderer = new MeshRenderer { Shape = PrimitiveShape.Sphere, Shader = "Unlit", CastShadows = false };
            renderer.Color = new Vector4(1f, 0.8f, 0.5f, 1f);
            e.Add(renderer);
            e.Add(new Light { Kind = LightType.Mesh, Color = new Vector4(1f, 0.8f, 0.5f, 1f), Intensity = 2, Range = 8 });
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

        using (gui.ScrollArea("##entities"))
        {
            if (scene.Roots.Count == 0) gui.Text("The scene is empty. Use Create... above or the GameObject menu, or drag a prefab here.", TextTone.Muted);
            foreach (var root in scene.Roots.ToList()) DrawEntity(gui, root);
        }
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
        if (gui.MenuItem("Create Empty Child")) Editor.Scenes.CreateEntity("Entity", entity);
        if (gui.MenuItem("Duplicate", shortcut: "Cmd+D")) Editor.Scenes.Duplicate(selected);
        if (gui.MenuItem("Delete", shortcut: "Cmd+Backspace")) Editor.Scenes.Delete(selected);
        if (gui.MenuItem("Unparent", enabled: selected.Any(e => e.Parent is not null))) Editor.Scenes.SetParent(selected, parent: null);
        if (gui.MenuItem("Frame", shortcut: "F")) Frame(entity);
        gui.EndContextMenu();
    }

    void DrawEntity(Gui gui, Entity entity)
    {
        using var id = gui.Id(entity.Id.ToString());
        var label = entity.IsActiveInHierarchy() ? entity.Name : $"{entity.Name} (inactive)";
        // Prefab instances are blue, like in Unity.
        var tone = entity.PrefabId is not null || entity.Get<PrefabInstance>() is not null ? TextTone.Accent : TextTone.Normal;
        var open = gui.TreeNode(label, defaultOpen: true, selected: Editor.Selection.Contains(entity), leaf: entity.Children.Count == 0, tone);
        gui.DragSource(PrefabCommands.EntityDragKind, entity.Id.ToString(), entity.Name);
        if (gui.DropTarget(PrefabCommands.EntityDragKind, out var placement) is { } dragged) DropOnRow(dragged, entity, placement);
        if (PrefabCommands.DroppedPrefab(gui) is { } prefab) PrefabCommands.Place(Editor, prefab, parent: entity);
        RowMenu(gui, entity);
        if (EntityInspector.DroppedComponent(gui) is { } component && EntityInspector.AddByName(Editor, entity, component))
            Editor.Selection.Select(entity); // show what was added

        if (gui.ItemDoubleClicked) Frame(entity);
        else if (gui.ItemClicked)
        {
            if (gui.Modifiers.HasFlag(KeyModifiers.Primary)) Editor.Selection.Toggle(entity);
            else Editor.Selection.Select(entity);
        }
        DrawActiveToggle(gui, entity);

        if (!open) return;
        foreach (var child in entity.Children.ToList()) DrawEntity(gui, child);
        gui.TreePop();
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
