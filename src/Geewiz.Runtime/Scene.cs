using System.Numerics;
using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>
/// Position, rotation and scale relative to the parent entity (or the world, at the root).
/// Rotation is Euler angles in degrees, applied Z, then X, then Y (roll, pitch, yaw), as in Unity.
/// </summary>
public sealed class Transform
{
    public Vector3 Position { get; set; }
    public Vector3 Rotation { get; set; }
    public Vector3 Scale { get; set; } = Vector3.One;

    internal Entity? Owner { get; set; }

    public Quaternion RotationQuaternion() => Quaternion.CreateFromYawPitchRoll(
        float.DegreesToRadians(Rotation.Y), float.DegreesToRadians(Rotation.X), float.DegreesToRadians(Rotation.Z));

    /// <summary>Scale, then rotate, then translate (System.Numerics row-vector order).</summary>
    public Matrix4x4 LocalMatrix() =>
        Matrix4x4.CreateScale(Scale) * Matrix4x4.CreateFromQuaternion(RotationQuaternion()) * Matrix4x4.CreateTranslation(Position);

    public Matrix4x4 WorldMatrix() => Owner?.Parent is { } parent ? LocalMatrix() * parent.Transform.WorldMatrix() : LocalMatrix();

    public Vector3 WorldPosition() => WorldMatrix().Translation;

    /// <summary>The direction the entity faces in the world: its local −Z (cameras look and lights shine this way).</summary>
    public Vector3 Forward() => Vector3.Normalize(Vector3.TransformNormal(-Vector3.UnitZ, WorldMatrix()));

    /// <summary>Rotation relative to the world (parents' rotations included).</summary>
    public Quaternion WorldRotation() =>
        Owner?.Parent is { } parent ? parent.Transform.WorldRotation() * RotationQuaternion() : RotationQuaternion();

    /// <summary>World-space scale, including every parent.</summary>
    public Vector3 WorldScale()
    {
        var world = WorldMatrix();
        return Matrix4x4.Decompose(world, out var scale, out _, out _) ? scale : Vector3.One;
    }

    /// <summary>Local right (+X), up (+Y), and forward (−Z), expressed in world space.</summary>
    public Vector3 Right() => Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitX, WorldMatrix()));
    public Vector3 Up() => Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitY, WorldMatrix()));

    /// <summary>Moves a local point through this transform into world space (scale, rotation, translation and parents).</summary>
    public Vector3 TransformPoint(Vector3 local) => Vector3.Transform(local, WorldMatrix());

    /// <summary>Moves a world point into this transform's local space.</summary>
    public Vector3 InverseTransformPoint(Vector3 world) =>
        Matrix4x4.Invert(WorldMatrix(), out var inverse) ? Vector3.Transform(world, inverse) : world;

    /// <summary>Turns a local direction into world space. Scale is ignored, so the result keeps its length.</summary>
    public Vector3 TransformDirection(Vector3 local) => Vector3.Transform(local, WorldRotation());

    /// <summary>Turns a world direction into local space. Scale is ignored, so the result keeps its length.</summary>
    public Vector3 InverseTransformDirection(Vector3 world) => Vector3.Transform(world, Quaternion.Inverse(WorldRotation()));

    /// <summary>Turns a local vector into world space, including scale but not translation.</summary>
    public Vector3 TransformVector(Vector3 local) => Vector3.TransformNormal(local, WorldMatrix());

    /// <summary>Turns a world vector into local space, including inverse scale but not translation.</summary>
    public Vector3 InverseTransformVector(Vector3 world) =>
        Matrix4x4.Invert(WorldMatrix(), out var inverse) ? Vector3.TransformNormal(world, inverse) : world;

    /// <summary>Moves the entity so its world position is <paramref name="world"/>, whatever its parents.</summary>
    public void SetWorldPosition(Vector3 world)
    {
        if (Owner?.Parent is not { } parent) { Position = world; return; }
        Position = Matrix4x4.Invert(parent.Transform.WorldMatrix(), out var inverse) ? Vector3.Transform(world, inverse) : world;
    }

    /// <summary>Turns the entity so its world rotation is <paramref name="world"/>, whatever its parents.</summary>
    public void SetWorldRotation(Quaternion world)
    {
        var local = Owner?.Parent is { } parent ? Quaternion.Inverse(parent.Transform.WorldRotation()) * world : world;
        Rotation = ToEulerDegrees(local);
    }

    /// <summary>
    /// Euler angles (degrees; X pitch, Y yaw, Z roll) for a rotation, matching <see cref="RotationQuaternion"/>'s
    /// order, so <c>Rotation = ToEulerDegrees(q)</c> reproduces q. At ±90° pitch, roll is folded into yaw.
    /// </summary>
    public static Vector3 ToEulerDegrees(Quaternion q)
    {
        // From the row-vector matrix Rz·Rx·Ry: M32 = −sin(pitch), M31/M33 give yaw, M12/M22 give roll.
        var m = Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(q));
        var pitch = MathF.Asin(Math.Clamp(-m.M32, -1f, 1f));
        float yaw, roll;
        if (MathF.Abs(m.M32) < 0.9999f)
        {
            yaw = MathF.Atan2(m.M31, m.M33);
            roll = MathF.Atan2(m.M12, m.M22);
        }
        else
        {
            yaw = MathF.Atan2(-m.M13, m.M11);
            roll = 0;
        }
        return new Vector3(Clean(pitch), Clean(yaw), Clean(roll));

        static float Clean(float radians)
        {
            var degrees = MathF.Round(float.RadiansToDegrees(radians), 4); // no 1e-6 noise in files and fields
            return degrees == 0 ? 0 : degrees; // and no "-0"
        }
    }
}

/// <summary>
/// Behaviour and data attached to an entity. Each component type appears at most once per entity.
/// Saved by <see cref="ComponentConverter"/>: built-in components by type name, scripts by script name and fields.
/// </summary>
[JsonConverter(typeof(ComponentConverter))]
public abstract class Component
{
    [JsonIgnore] public Entity? Entity { get; internal set; }

    /// <summary>
    /// Off: kept on the object with its settings, but not doing anything (not drawn, not lighting, scripts
    /// not updated). The checkbox on its Inspector header.
    /// </summary>
    [JsonIgnore] public bool Enabled { get; set; } = true;

    /// <summary>Saved only when off, so scene files stay short.</summary>
    [JsonInclude, JsonPropertyName("enabled"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal bool? SavedEnabled
    {
        get => Enabled ? null : false;
        set => Enabled = value ?? true;
    }
}

/// <summary>A shader and its settings: a MeshRenderer's base shader, or one of its layers.</summary>
/// <summary>
/// A component that moves where its object's mesh is drawn without moving the object: a wheel dropping and spinning on its mount.
/// <see cref="Pose"/> is in the object's own unscaled frame (null: no pose).
/// </summary>
public interface IVisualPose
{
    bool Enabled { get; }
    Matrix4x4? Pose { get; }
}

public interface IShaderSettings
{
    /// <summary>A built-in shader's name ("Lit") or a project .shader file's path ("Assets/Shaders/Glow.shader").</summary>
    string Shader { get; set; }

    /// <summary>
    /// Settings that differ from the shader's defaults, by property name: 1 number for floats and toggles,
    /// 4 for colours and vectors. Values for properties the shader doesn't have are kept, so switching
    /// shaders and back loses nothing.
    /// </summary>
    Dictionary<string, float[]> Properties { get; set; }

    /// <summary>Images for texture settings, by property name: project paths (e.g. "Assets/Textures/Bricks.png").</summary>
    Dictionary<string, string> Textures { get; set; }
}

public static class ShaderSettings
{
    /// <summary>A stored setting, or null when it's at the shader's default.</summary>
    public static Vector4? Get(this IShaderSettings settings, string name) => settings.Properties.TryGetValue(name, out var v) && v.Length > 0
        ? new Vector4(v[0], v.Length > 1 ? v[1] : 0, v.Length > 2 ? v[2] : 0, v.Length > 3 ? v[3] : 0)
        : null;

    /// <summary>The value the shader will use: the stored setting, else the shader's default.</summary>
    public static Vector4 Value(this IShaderSettings settings, ShaderProperty property) => settings.Get(property.Name) ?? property.Default;

    public static void Set(this IShaderSettings settings, string name, Vector4 value, ShaderPropertyKind kind = ShaderPropertyKind.Color) =>
        settings.Properties[name] = kind is ShaderPropertyKind.Float or ShaderPropertyKind.Toggle ? [value.X] : [value.X, value.Y, value.Z, value.W];

    public static void Reset(this IShaderSettings settings, string name) => settings.Properties.Remove(name);
}

/// <summary>
/// An extra shader drawn over a MeshRenderer's base shader, blended by its own blend mode: an additive
/// glow adds light, a transparent one shows the base through it, a multiply one darkens it.
/// </summary>
public sealed class ShaderLayer : IShaderSettings
{
    public string Shader { get; set; } = Shaders.Default;
    public Dictionary<string, float[]> Properties { get; set; } = [];

    /// <inheritdoc/>
    [JsonIgnore]
    public Dictionary<string, string> Textures { get; set; } = [];

    /// <summary>Saved only when there are textures, so plain settings stay short in scene files.</summary>
    [JsonInclude, JsonPropertyName("textures"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    Dictionary<string, string>? SavedTextures
    {
        get => Textures.Count == 0 ? null : Textures;
        set => Textures = value ?? [];
    }

    /// <summary>Off: kept with its settings, but not drawn. The checkbox on its Inspector header.</summary>
    [JsonIgnore] public bool Enabled { get; set; } = true;

    [JsonInclude, JsonPropertyName("enabled"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal bool? SavedEnabled
    {
        get => Enabled ? null : false;
        set => Enabled = value ?? true;
    }
}

/// <summary>
/// Draws a mesh with a shader, plus any layers on top: a primitive <see cref="Shape"/>, or a 3D model file
/// (<see cref="Model"/>, e.g. an FBX in Assets). Settings are stored here, per object.
/// </summary>
public sealed class MeshRenderer : Component, IShaderSettings
{
    public PrimitiveShape Shape { get; set; } = PrimitiveShape.Cube;

    /// <summary>A model file in the project (FBX, OBJ, glTF, GLB), drawn instead of <see cref="Shape"/>. Empty: the shape.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Model { get; set; }

    /// <summary>One part of <see cref="Model"/> by name (a wheel, say). Empty: the whole model.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ModelPart { get; set; }

    /// <summary>Blocks the main light, casting a shadow on other things.</summary>
    public bool CastShadows { get; set; } = true;

    /// <summary>Shows shadows cast onto it.</summary>
    public bool ReceiveShadows { get; set; } = true;

    /// <inheritdoc/>
    public string Shader { get; set; } = Shaders.Default;

    /// <inheritdoc/>
    public Dictionary<string, float[]> Properties { get; set; } = [];

    /// <inheritdoc/>
    [JsonIgnore]
    public Dictionary<string, string> Textures { get; set; } = [];

    /// <summary>Saved only when there are textures, so plain settings stay short in scene files.</summary>
    [JsonInclude, JsonPropertyName("textures"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    Dictionary<string, string>? SavedTextures
    {
        get => Textures.Count == 0 ? null : Textures;
        set => Textures = value ?? [];
    }

    /// <summary>Shaders drawn over the base one, bottom first.</summary>
    [JsonIgnore]
    public List<ShaderLayer> Layers { get; set; } = [];

    /// <summary>Saved only when there are layers, so plain renderers stay short in scene files.</summary>
    [JsonInclude, JsonPropertyName("layers"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    List<ShaderLayer>? SavedLayers
    {
        get => Layers.Count == 0 ? null : Layers;
        set => Layers = value ?? [];
    }

    /// <summary>The "Color" setting (RGBA, 0..1), which most shaders have.</summary>
    [JsonIgnore]
    public Vector4 Color
    {
        get => this.Get("Color") ?? Shaders.Find(Shader)?.Find("Color")?.Default ?? new Vector4(0.82f, 0.82f, 0.84f, 1f);
        set => this.Set("Color", value);
    }

    /// <summary>Scenes from before shaders stored the colour here.</summary>
    [JsonInclude, JsonPropertyName("color"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    Vector4? LegacyColor
    {
        get => null;
        set { if (value is { } c && !Properties.ContainsKey("Color")) Color = c; }
    }

    /// <summary>
    /// Where the mesh is drawn in the world: the object's own transform, moved by the pose a component on the same object gives it (a wheel
    /// that drops and spins on its mount, say) without moving the object itself.
    /// </summary>
    public Matrix4x4 DrawMatrix()
    {
        if (Entity is not { } entity) return Matrix4x4.Identity;
        var world = entity.Transform.WorldMatrix();
        foreach (var component in entity.Components)
        {
            if (component is not IVisualPose { Enabled: true } source || source.Pose is not { } pose) continue;
            // Scaled by the object's own size first, then posed in its unscaled frame, then placed as usual.
            var t = entity.Transform;
            var placed = Matrix4x4.CreateFromQuaternion(t.RotationQuaternion()) * Matrix4x4.CreateTranslation(t.Position);
            if (entity.Parent is { } parent) placed *= parent.Transform.WorldMatrix();
            return Matrix4x4.CreateScale(t.Scale) * pose * placed;
        }
        return world;
    }

    /// <summary>What's drawn: the model (or its part) if there is one and it can be read, else the primitive shape.</summary>
    public Mesh Mesh()
    {
        if (Entity?.Get<SplineMesh>() is { Enabled: true } tube) return tube.Mesh; // a spline's tube is drawn instead
        if (string.IsNullOrEmpty(Model) || Models.Load(Model) is not { } model) return Primitives.Get(Shape);
        if (string.IsNullOrEmpty(ModelPart))
            return Entity?.Get<Animator>() is { Enabled: true } animator && animator.MeshFor(model) is { } posed ? posed : model.Combined; // posed, when animated
        return model.Part(ModelPart)?.Mesh ?? model.Combined;
    }

    /// <summary>
    /// The whole stack, bottom first: the base shader then the layers, as copies. Setting it makes the first
    /// entry the base (always drawn) and the rest layers.
    /// </summary>
    [JsonIgnore, Hide]
    public IReadOnlyList<ShaderLayer> ShaderStack
    {
        get => [new ShaderLayer { Shader = Shader, Properties = new(Properties), Textures = new(Textures) }, .. Layers.Select(Copy)];
        set
        {
            if (value.Count == 0) return; // there's always a base shader
            Shader = value[0].Shader;
            Properties = new(value[0].Properties);
            Textures = new(value[0].Textures);
            Layers = [.. value.Skip(1).Select(Copy)];
        }
    }

    /// <summary>Moves an entry of the stack (0 is the base) to another position; whatever ends up first becomes the base.</summary>
    public void MoveShader(int from, int to)
    {
        var stack = ShaderStack.ToList();
        if (from < 0 || from >= stack.Count || to < 0 || to >= stack.Count || from == to) return;
        var entry = stack[from];
        stack.RemoveAt(from);
        stack.Insert(to, entry);
        ShaderStack = stack;
    }

    static ShaderLayer Copy(ShaderLayer layer) => new() { Shader = layer.Shader, Properties = new(layer.Properties), Textures = new(layer.Textures), Enabled = layer.Enabled };
}

/// <summary>What the Game view shows: a perspective view along the entity's forward (−Z) direction.</summary>
public sealed class Camera : Component
{
    public float FieldOfView { get; set; } = 60f;
    public float NearClip { get; set; } = 0.1f;
    public float FarClip { get; set; } = 1000f;

    /// <summary>Sky: the scene's sky fills the background. Color: <see cref="Background"/> does.</summary>
    public CameraClear Clear { get; set; } = CameraClear.Sky;

    public Vector4 Background { get; set; } = new(0.19f, 0.30f, 0.47f, 1f);

    public Matrix4x4 View()
    {
        var world = Entity?.Transform.WorldMatrix() ?? Matrix4x4.Identity;
        // Ignore scale: scaling a camera shouldn't stretch what it sees.
        if (Matrix4x4.Decompose(world, out _, out var rotation, out var translation))
            world = Matrix4x4.CreateFromQuaternion(rotation) * Matrix4x4.CreateTranslation(translation);
        return Matrix4x4.Invert(world, out var view) ? view : Matrix4x4.Identity;
    }

    /// <summary>
    /// The view as seen from the camera's own position (the eye is the origin of the view) and where that eye is in the world. Adding the
    /// two back together gives <see cref="View"/>, but this stays exact however far the camera is from the world's centre, where a
    /// view matrix that carries the camera's position loses precision (a float holds about 7 digits).
    /// </summary>
    public (Matrix4x4 View, Vector3 Eye) EyeView()
    {
        var world = Entity?.Transform.WorldMatrix() ?? Matrix4x4.Identity;
        if (!Matrix4x4.Decompose(world, out _, out var rotation, out var translation)) return (Matrix4x4.Identity, world.Translation);
        Matrix4x4.Invert(Matrix4x4.CreateFromQuaternion(rotation), out var view);
        return (view, translation);
    }

    /// <summary>Smooths jagged edges in this camera's picture.</summary>
    public Antialiasing Antialiasing { get; set; } = Antialiasing.None;

    public Matrix4x4 Projection(float aspect) =>
        Matrix4x4.CreatePerspectiveFieldOfView(float.DegreesToRadians(Math.Clamp(FieldOfView, 1f, 179f)), MathF.Max(aspect, 0.01f),
            MathF.Max(NearClip, 0.001f), MathF.Max(FarClip, NearClip + 0.01f));

    /// <summary>The first active camera in the running game (or the given scene).</summary>
    public static Camera? Main => MainIn(ScriptRunner.ActiveScene);

    public static Camera? MainIn(Scene? scene) =>
        scene?.All().Where(e => e.IsActiveInHierarchy()).SelectMany(e => e.Components.OfType<Camera>()).FirstOrDefault(c => c.Enabled);

    Matrix4x4 ViewProjection() => View() * Projection(Screen.Width / (float)Screen.Height);

    /// <summary>The ray from the camera through a screen point (pixels from the top-left, like <see cref="Input.MousePosition"/>).</summary>
    public Ray ScreenPointToRay(Vector2 screenPoint) =>
        ViewportPointToRay(new Vector2(screenPoint.X / Screen.Width, screenPoint.Y / Screen.Height));

    /// <summary>The ray through a point given as 0..1 across and down the screen.</summary>
    public Ray ViewportPointToRay(Vector2 viewport)
    {
        Matrix4x4.Invert(ViewProjection(), out var inverse);
        var ndc = new Vector2(viewport.X * 2 - 1, 1 - viewport.Y * 2);
        var near = Vector4.Transform(new Vector4(ndc, 0, 1), inverse);
        var far = Vector4.Transform(new Vector4(ndc, 1, 1), inverse);
        var origin = new Vector3(near.X, near.Y, near.Z) / near.W;
        return new Ray(origin, Vector3.Normalize(new Vector3(far.X, far.Y, far.Z) / far.W - origin));
    }

    /// <summary>The world point <paramref name="distance"/> metres along the ray through a screen point.</summary>
    public Vector3 ScreenToWorldPoint(Vector2 screenPoint, float distance) => ScreenPointToRay(screenPoint).At(distance);

    /// <summary>Where a world point shows on screen (pixels from the top-left) and how far in front of the camera it is (negative: behind).</summary>
    public Vector3 WorldToScreenPoint(Vector3 world)
    {
        var clip = Vector4.Transform(new Vector4(world, 1), ViewProjection());
        var depth = Vector3.Transform(world, View()).Z * -1;
        if (MathF.Abs(clip.W) < 1e-6f) return new Vector3(float.NaN, float.NaN, depth);
        var ndc = new Vector2(clip.X, clip.Y) / clip.W;
        return new Vector3((ndc.X + 1) / 2 * Screen.Width, (1 - ndc.Y) / 2 * Screen.Height, depth);
    }
}

public enum LightType { Directional, Point, Spot, Area, Mesh }

public enum ShadowMode { None, Hard, Soft }

/// <summary>Shadow map sizes, in pixels: bigger is sharper and slower.</summary>
public enum ShadowResolution { Low = 512, Medium = 1024, High = 2048, VeryHigh = 4096 }

/// <summary>
/// A light.
/// <list type="bullet">
/// <item>Directional: shines along the entity's forward (−Z) everywhere, like the sun; the first active one is the main light.</item>
/// <item>Point: shines all around from the entity's position, fading out by <see cref="Range"/>.</item>
/// <item>Spot: a cone along forward, <see cref="SpotAngle"/> wide.</item>
/// <item>Area: a glowing rectangle, <see cref="AreaSize"/> big, facing forward: windows, light panels, screens.</item>
/// <item>Mesh: glows from the shape of the object's MeshRenderer (sphere, box, capsule, plane): lamps, neon, lava.</item>
/// </list>
/// Bigger lights give softer shadows.
/// </summary>
public sealed class Light : Component
{
    /// <summary>Directional, point or spot. (Not "Type": scene files use "type" to say which component it is.)</summary>
    public LightType Kind { get; set; } = LightType.Directional;

    /// <summary>RGBA, 0..1 (alpha is ignored).</summary>
    public Vector4 Color { get; set; } = new(1f, 0.96f, 0.9f, 1f);
    public float Intensity { get; set; } = 1f;

    /// <summary>Point and spot lights: how far the light reaches, in metres.</summary>
    public float Range { get; set; } = 10f;

    /// <summary>Spot lights: the cone's full angle, in degrees.</summary>
    public float SpotAngle { get; set; } = 45f;

    /// <summary>Point and spot lights: the size of the bulb, in metres. Bigger softens their shadows.</summary>
    public float Radius { get; set; } = 0.1f;

    /// <summary>Area lights: width and height in metres (scaled with the object).</summary>
    public Vector2 AreaSize { get; set; } = new(2f, 1f);

    /// <summary>Cast shadows, with hard or soft edges. (Point, spot, area and mesh lights: up to 4 at once.)</summary>
    public ShadowMode Shadows { get; set; } = ShadowMode.Soft;

    /// <summary>How dark shadows are: 0 invisible, 1 black (well, only lit by ambient light).</summary>
    public float ShadowStrength { get; set; } = 0.85f;

    public ShadowResolution ShadowResolution { get; set; } = ShadowResolution.High;

    /// <summary>Shadows are drawn up to this far from the camera (shorter is sharper).</summary>
    public float ShadowDistance { get; set; } = 40f;

    /// <summary>Raise if surfaces shadow themselves in stripes ("acne"); lower if shadows float off their objects.</summary>
    public float ShadowBias { get; set; } = 0.05f;

    /// <summary>
    /// Point, spot, area and mesh lights with Soft shadows: how much to blur their shadow edges, as a multiple of the
    /// light's size (1: as large as the light; 0: crisp; 3: very soft). Bigger lights always blur more.
    /// </summary>
    public float ShadowBlur { get; set; } = 1f;

    // ---------------------------------------------------------------- in the sky (directional lights)

    /// <summary>Directional lights: draw a disc where the light comes from (the sun, a moon).</summary>
    public bool ShowInSky { get; set; } = true;

    /// <summary>How big the disc is, in degrees across (the real sun and moon: about 0.53).</summary>
    public float AngularDiameter { get; set; } = 1.5f;

    /// <summary>The disc's colour, on top of the light's own colour.</summary>
    public Vector4 SurfaceTint { get; set; } = new(1, 1, 1, 1);

    /// <summary>How bright the disc is (1: as bright as the light).</summary>
    public float SurfaceBrightness { get; set; } = 1f;

    /// <summary>How much darker the disc's edge is than its middle (0 flat, 1 dark edge), as on the real sun.</summary>
    public float LimbDarkening { get; set; } = 0.6f;

    /// <summary>The glow around the disc: how far it reaches, in degrees.</summary>
    public float FlareSize { get; set; } = 8f;

    /// <summary>How quickly the glow fades from the disc: higher is a tighter glow.</summary>
    public float FlareFalloff { get; set; } = 4f;

    /// <summary>The glow's colour, on top of the light's colour.</summary>
    public Vector4 FlareTint { get; set; } = new(1, 1, 1, 1);

    /// <summary>How bright the glow is (0: none).</summary>
    public float FlareStrength { get; set; } = 0.3f;
}

/// <summary>A thing in a scene: a name, a transform, components, and child entities.</summary>
public sealed class Entity
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public string Name { get; set; } = "Entity";
    public bool Active { get; set; } = true;

    /// <summary>Which of the 32 layers this object is on (0 is "Default"). Layers decide what collides with what and what a raycast sees: see <see cref="Layers"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int Layer { get => _layer; set => _layer = Math.Clamp(value, 0, Layers.Count - 1); }
    int _layer;

    public Transform Transform { get; init; } = new();
    public List<Component> Components { get; init; } = [];
    public List<Entity> Children { get; init; } = [];

    /// <summary>In a prefab instance: the id of the prefab entity this one comes from.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull), Hide]
    public Guid? PrefabId { get; set; }

    [JsonIgnore] public Entity? Parent { get; internal set; }
    [JsonIgnore] public Scene? Scene { get; internal set; }

    public Entity() => Transform.Owner = this;

    /// <summary>Active, and every ancestor active too.</summary>
    public bool IsActiveInHierarchy() => Active && (Parent?.IsActiveInHierarchy() ?? true);

    public T? Get<T>() where T : Component => Components.OfType<T>().FirstOrDefault();

    public T Add<T>() where T : Component, new() => (T)Add(new T());

    public Component Add(Component component)
    {
        if (Components.Any(c => c.GetType() == component.GetType()))
            throw new InvalidOperationException($"{Name} already has a {component.GetType().Name}.");
        component.Entity = this;
        Components.Add(component);
        return component;
    }

    public bool Remove(Component component)
    {
        if (!Components.Remove(component)) return false;
        component.Entity = null;
        return true;
    }

    /// <summary>This entity and all its descendants, depth first.</summary>
    public IEnumerable<Entity> SelfAndDescendants()
    {
        yield return this;
        foreach (var child in Children)
            foreach (var descendant in child.SelfAndDescendants())
                yield return descendant;
    }

    public override string ToString() => Name;
}

/// <summary>A tree of entities, saved as one .scene file.</summary>
public sealed class Scene
{
    public const int CurrentFormat = 1;

    public int Format { get; init; } = CurrentFormat;
    public string Name { get; set; } = "Untitled";

    /// <summary>What the scene is for: gameplay, a menu, or a loading screen shown while another scene loads.</summary>
    public SceneKind Kind { get; set; } = SceneKind.World;

    /// <summary>Loading scenes: what to load and how long to show.</summary>
    public LoadingSettings Loading { get; set; } = new();

    /// <summary>The sky, ambient light and fog.</summary>
    public EnvironmentSettings Environment { get; set; } = new();

    /// <summary>The scene's astronomical parent, position and time. Environment is the local look below this layer.</summary>
    public UniverseAnchorSettings Universe { get; set; } = new();

    public List<Entity> Roots { get; init; } = [];

    /// <summary>Every entity, depth first in hierarchy order.</summary>
    public IEnumerable<Entity> All() => Roots.SelectMany(r => r.SelfAndDescendants());

    public Entity? Find(Guid id) => All().FirstOrDefault(e => e.Id == id);

    public Entity Create(string name, Entity? parent = null)
    {
        var entity = new Entity { Name = name };
        Attach(entity, parent);
        return entity;
    }

    /// <summary>Puts <paramref name="entity"/> (and its children) into the scene, under <paramref name="parent"/> or at the root.</summary>
    public void Attach(Entity entity, Entity? parent, int index = -1)
    {
        if (entity.Scene is not null) throw new InvalidOperationException($"{entity.Name} is already in a scene.");
        if (parent is not null && parent.Scene != this) throw new InvalidOperationException($"{parent.Name} isn't in this scene.");

        var siblings = parent?.Children ?? Roots;
        siblings.Insert(index < 0 || index > siblings.Count ? siblings.Count : index, entity);
        entity.Parent = parent;
        Link(entity, parent);
    }

    /// <summary>Removes an entity (and its children); returns where it was, so it can be put back.</summary>
    public (Entity? Parent, int Index) Detach(Entity entity)
    {
        if (entity.Scene != this) throw new InvalidOperationException($"{entity.Name} isn't in this scene.");
        var parent = entity.Parent;
        var siblings = parent?.Children ?? Roots;
        var index = siblings.IndexOf(entity);
        siblings.RemoveAt(index);
        foreach (var e in entity.SelfAndDescendants()) e.Scene = null;
        entity.Parent = null;
        return (parent, index);
    }

    /// <summary>Restores the back-references (parent, scene, component owner) that aren't saved in files.</summary>
    public void Relink()
    {
        foreach (var root in Roots) Link(root, null);
    }

    void Link(Entity entity, Entity? parent)
    {
        entity.Parent = parent;
        entity.Scene = this;
        entity.Transform.Owner = entity;
        foreach (var component in entity.Components) component.Entity = entity;
        foreach (var child in entity.Children) Link(child, entity);
    }

    /// <summary>A new scene with a camera looking at the origin and a sun-like light.</summary>
    public static Scene CreateDefault(string name = "Untitled")
    {
        var scene = new Scene { Name = name };
        var camera = scene.Create("Main Camera");
        camera.Transform.Position = new Vector3(0, 1.5f, 6);
        camera.Transform.Rotation = new Vector3(-12, 0, 0);
        camera.Add<Camera>();

        var light = scene.Create("Directional Light");
        light.Transform.Position = new Vector3(0, 3, 0);
        light.Transform.Rotation = new Vector3(-50, -30, 0);
        light.Add<Light>();
        return scene;
    }
}
