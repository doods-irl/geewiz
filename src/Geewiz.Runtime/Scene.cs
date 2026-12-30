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

    /// <summary>
    /// Called on a component that was made by copying <paramref name="source"/> through its saved form (Play mode, duplicating an object), after it has its saved values.
    /// A component with data that isn't in its saved form (a terrain's tiles on disk, with edits not saved yet) takes it from the source here.
    /// </summary>
    protected internal virtual void CopiedFrom(Component source) { }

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

    /// <summary>Shows the scene's <see cref="Decal"/>s. Off for things that move through them, such as a character walking over a stain.</summary>
    public bool ReceiveDecals { get; set; } = true;

    /// <summary>
    /// Draws coarser copies of the mesh when the object is far away (<see cref="Lods"/>), made automatically by simplifying it (or an authored model per level). Animated models use generated bind-pose levels.
    /// </summary>
    public bool LevelsOfDetail { get; set; }

    /// <summary>The levels, nearest first: from each one's distance (metres to the object's middle) on, its share of the triangles is drawn.</summary>
    public List<InstanceLod> Lods { get; set; } = [new() { Distance = 30, Detail = 0.5f }, new() { Distance = 80, Detail = 0.2f }, new() { Distance = 200, Detail = 0.07f }];

    /// <summary>With levels of detail: not drawn at all beyond this many metres (0: always drawn).</summary>
    public float CullDistance { get; set; }

    /// <summary>The level drawn last frame (0 the full mesh, -1 culled): it changes a little past each distance coming nearer, so standing at one doesn't flicker.</summary>
    [JsonIgnore, Hide] public int ShownLevel { get; private set; }

    /// <summary>
    /// The mesh to draw for a camera at <paramref name="camera"/>: the full one close up, a coarser level further off (the full one until that level has been made, which happens
    /// in the background), or null when it is beyond <see cref="CullDistance"/>.
    /// </summary>
    public Mesh? MeshFor(Vector3 camera)
    {
        var mesh = Mesh();
        if (mesh.IsSkinned) mesh.ShadowProxy=null;
        if (!LevelsOfDetail || Entity is not { } entity || Entity.Get<SplineMesh>() is { Enabled: true } || Entity.Get<Cloth>() is { Enabled: true } || Entity.Get<Rope>() is { Enabled: true } || Entity.Get<Ladder>() is { Enabled: true } || Entity.Get<Sprite>() is { Enabled: true } || Entity.Get<Tilemap>() is { Enabled: true } || Entity.Get<PlayingCard>() is { Enabled: true } || Entity.Get<CardPile>() is { Enabled: true }) { ShownLevel = 0; return mesh; }
        var world = DrawMatrix();
        var distance = Vector3.Distance(camera, Vector3.Transform(mesh.Bounds.Center, world));
        bool Past(float limit, int level) => distance >= limit * (ShownLevel >= level ? 0.92f : 1f);     // a little nearer to come back down a level
        if (CullDistance > 0 && Past(CullDistance, int.MaxValue)) { ShownLevel = -1; return null; }
        var chosen = 0;
        for (var i = 0; i < Lods.Count; i++) if (Past(MathF.Max(Lods[i].Distance, 0), i + 1)) chosen = i + 1;
        if (ShownLevel == -1 && CullDistance > 0 && distance >= CullDistance * 0.92f) return null;
        ShownLevel = chosen;
        if (entity.Get<Animator>() is { Enabled:true })
        {
            var posed=chosen==0 ? mesh : mesh.PosedLevel(Lods[chosen-1].Detail);
            var shadow=chosen<Lods.Count ? mesh.PosedLevel(Lods[chosen].Detail) : posed;
            posed.ShadowProxy=shadow.TriangleCount<posed.TriangleCount ? shadow : null;
            return posed;
        }
        if (chosen == 0) return mesh;
        var lod = Lods[chosen - 1];
        if (!string.IsNullOrEmpty(lod.Model) && Models.Load(lod.Model) is { } authored)
            return string.IsNullOrEmpty(lod.ModelPart) ? authored.Combined : authored.Part(lod.ModelPart)?.Mesh ?? authored.Combined;
        return MeshLevels.Get(mesh, lod.Detail) ?? mesh;
    }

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
        get
        {
            // Card faces are painted anew when they're needed: they aren't files a scene can name.
            var kept = Textures.Values.Any(t => t.StartsWith(CardFaces.Prefix, StringComparison.Ordinal))
                ? Textures.Where(t => !t.Value.StartsWith(CardFaces.Prefix, StringComparison.Ordinal)).ToDictionary() : Textures;
            return kept.Count == 0 ? null : kept;
        }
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
        if (Entity?.Get<Cloth>() is { Enabled: true } cloth) return cloth.Mesh; // cloth as it hangs now
        if (Entity?.Get<Rope>() is { Enabled: true } rope) return rope.Mesh;
        if (Entity?.Get<SplineMesh>() is { Enabled: true } tube) return tube.Mesh; // a spline's tube is drawn instead
        if (Entity?.Get<Ladder>() is { Enabled: true } ladder) return ladder.Mesh;
        if (Entity?.Get<PlayingCard>() is { Enabled: true } card) return card.Mesh;
        if (Entity?.Get<CardPile>() is { Enabled: true } pile) return pile.Mesh;
        if (Entity?.Get<Sprite>() is { Enabled: true } sprite) return sprite.MeshOn(this);
        if (Entity?.Get<Tilemap>() is { Enabled: true } tiles) return tiles.MeshOn(this);
        if (Entity?.Get<FarMesh>() is { Drawn: { } far }) return far; // a part of a streamed world, from far away
        if (Entity?.Get<BrokenPiece>() is { Drawn: { } piece }) return piece; // a piece of something broken
        if (Entity?.Get<GridMarks>() is { Drawn: { } marked }) return marked; // cells marked on a grid
        if (LevelBlock.MeshOf(Entity) is { } block) return block; // a block built in the Scene view, or one of its other surfaces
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

/// <summary>How a camera's picture, drawn smaller than the screen (<see cref="Camera.PixelHeight"/>), is scaled up to it.</summary>
public enum CameraUpscale
{
    /// <summary>Blended: soft, like a lower resolution on a monitor.</summary>
    Smooth,
    /// <summary>Hard-edged square pixels, each the same whole number of screen pixels: a pixelated look.</summary>
    Sharp,
}

/// <summary>What the Game view shows: a perspective view along the entity's forward (−Z) direction.</summary>
public sealed class Camera : Component
{
    public float FieldOfView { get; set; } = 60f;
    public float NearClip { get; set; } = 0.1f;
    public float FarClip { get; set; } = 1000f;

    // ---------------------------------------------------------------- a real camera's lens

    /// <summary>
    /// Behave like a real camera: the view's width comes from the lens (<see cref="FocalLength"/> on a sensor of <see cref="SensorHeight"/>), the picture is exposed by the
    /// <see cref="Aperture"/>, <see cref="Shutter"/> and <see cref="Iso"/> (or metered, with <see cref="AutoExposure"/>), and with <see cref="DepthOfField"/> what is nearer or
    /// farther than the focus blurs by the lens's aperture. Off: the field of view is set by hand and the exposure is the Volume's.
    /// </summary>
    public bool PhysicalLens { get; set; }

    /// <summary>
    /// Draw the picture this many pixels tall (its width follows the screen's shape) and scale it up to the screen: fewer pixels to draw, and with
    /// <see cref="CameraUpscale.Sharp"/>, a pixelated look. 0: the screen's own resolution (times the project's Render Scale).
    /// </summary>
    public int PixelHeight { get; set; }

    /// <summary>How a picture drawn at <see cref="PixelHeight"/> is scaled up: blended smoothly, or as hard-edged square pixels.</summary>
    public CameraUpscale Upscale { get; set; } = CameraUpscale.Smooth;

    /// <summary>Full-screen shaders run on the finished picture, in order (a shader with a <c>screen { }</c> block: outlines, pixel styles, scanlines, tints...).</summary>
    public List<ShaderLayer> ScreenShaders { get; set; } = [];

    /// <summary>The lens, in millimetres (24 is wide, 35 a street photographer's, 50 normal, 85 a portrait, 200 telephoto), and the sensor's height (24 mm is a full-frame camera's).</summary>
    public float FocalLength { get; set; } = 35f;
    public float SensorHeight { get; set; } = 24f;

    /// <summary>A fisheye lens: it sees far more to the sides than an ordinary one of the same length, and straight lines curve round the middle. At 8 mm on a full-frame sensor the picture is a circle.</summary>
    public bool Fisheye { get; set; }

    /// <summary>
    /// 0..1: undoes what a short lens does to the picture. With a fisheye it straightens the bent lines (1: all of them, as an ordinary lens draws them, seeing less to the sides). With an
    /// ordinary short lens it eases the stretching towards the edges, so that things there keep their shape, at the price of lines bending a little.
    /// </summary>
    public float LensCompensation { get; set; }

    /// <summary>How the lens bends the picture (null: it doesn't).</summary>
    [JsonIgnore, Hide]
    public LensBend? Bend
    {
        get
        {
            var undo = Math.Clamp(LensCompensation, 0, 1);
            var straight = !PhysicalLens || Orthographic ? 1 : Fisheye ? undo : 1 - undo / 2;
            return straight > .999f ? null : new LensBend(MathF.Tan(float.DegreesToRadians(Math.Clamp(VerticalFieldOfView, 1f, 179f)) / 2), straight);
        }
    }

    /// <summary>The f-number: small lets in more light and blurs more of the picture (1.4 is wide open, 8 is landscapes, 16 is as sharp as it gets).</summary>
    public float Aperture { get; set; } = 8f;

    /// <summary>How long the shutter is open, as a share of a second written as the number under it (125 means 1/125 s).</summary>
    public float Shutter { get; set; } = 125f;

    /// <summary>The sensor's sensitivity: doubling it is a stop more light, and noisier.</summary>
    public float Iso { get; set; } = 100f;

    /// <summary>Let the camera meter the scene and choose the exposure (in the range <see cref="MinEv"/> to <see cref="MaxEv"/>) rather than using the settings above; the aperture still decides the blur.</summary>
    public bool AutoExposure { get; set; }

    /// <summary>Stops brighter (+) or darker (−) than the settings or the meter give.</summary>
    public float ExposureCompensation { get; set; }

    /// <summary>With auto exposure: the darkest and brightest scenes it adapts to (EV at ISO 100: a night street is about 4, an overcast day 12, full sun 15) and how fast.</summary>
    public float MinEv { get; set; } = 2f;
    public float MaxEv { get; set; } = 17f;
    public float AdaptSpeed { get; set; } = 2f;

    /// <summary>Blur what is nearer or farther than <see cref="FocusDistance"/> the way this lens does.</summary>
    public bool DepthOfField { get; set; }

    /// <summary>How far, in metres, the lens is focused.</summary>
    public float FocusDistance { get; set; } = 10f;

    /// <summary>
    /// How many blades close the aperture: 0 is a perfectly round hole; 5 to 9 make the polygon real lenses have. It shapes the out-of-focus highlights (bokeh) and
    /// the flare's ghosts, and sets the starburst's points (as many as the blades when even, twice as many when odd).
    /// </summary>
    public int ApertureBlades { get; set; }

    /// <summary>Turns the blades' polygon, in degrees.</summary>
    public float BladeRotation { get; set; }

    /// <summary>Blur what moves across the picture while the shutter is open: a slow shutter (30, so 1/30 s) smears, a fast one (1000) freezes.</summary>
    public bool MotionBlur { get; set; }

    /// <summary>0..1: how much the lens darkens the picture's corners. Real lenses darken more wide open (a small f-number) and the wider they see.</summary>
    public float Vignetting { get; set; }

    /// <summary>0..1: colour fringes towards the picture's edges, where the lens bends red and blue light by different amounts.</summary>
    public float ChromaticAberration { get; set; }

    // ---------------------------------------------------------------- on the lens (any camera)

    /// <summary>0..1: smudges and specks of dust on the front of the lens. Invisible in soft light; they glow when a bright light shines into the lens.</summary>
    public float LensDirt { get; set; }

    /// <summary>0..1: rain drops on the lens: they bend the picture behind them, run down, and catch bright light.</summary>
    public float LensRain { get; set; }

    /// <summary>0..1: frost creeping in from the edges of the lens: it frosts the picture and lights up in bright light.</summary>
    public float LensFrost { get; set; }

    /// <summary>How strongly dirt, drops and frost light up when bright light falls on the lens (1 is natural).</summary>
    public float OverlayGlow { get; set; } = 1f;

    /// <summary>Pictures of your own on the lens, the first nearest the scene.</summary>
    public List<CameraOverlay> LensOverlays { get; set; } = [];

    /// <summary>What is on the lens, as the renderer needs it (null when nothing is).</summary>
    [JsonIgnore, Hide]
    public LensOverlay? Overlay
    {
        get
        {
            CameraOverlay[] own = LensOverlays.Count == 0 ? [] : [.. LensOverlays.Where(o => o.Enabled && o.Opacity > 0 && !string.IsNullOrEmpty(o.Image)).Take(CameraOverlay.Most)];
            return LensDirt > 0 || LensRain > 0 || LensFrost > 0 || own.Length > 0
                ? new LensOverlay(Math.Clamp(LensDirt, 0, 1), Math.Clamp(LensRain, 0, 1), Math.Clamp(LensFrost, 0, 1), Math.Clamp(OverlayGlow, 0, 10)) { Own = own }
                : null;
        }
    }

    // ---------------------------------------------------------------- picture profile and grade (any camera)

    /// <summary>How the picture is written: the tone curve (Standard), or flat in a cinema camera's log for a LUT made for it to finish.</summary>
    public PictureProfile PictureProfile { get; set; }

    /// <summary>A 3D LUT (.cube) or a lookup strip image, by project path. With a log profile it turns the log picture into a finished one; with Standard it grades the finished picture.</summary>
    public string? Lut { get; set; }

    /// <summary>0..1: how much of the LUT is used.</summary>
    public float LutAmount { get; set; } = 1f;

    /// <summary>−100 cooler .. 100 warmer.</summary>
    public float GradeTemperature { get; set; }

    /// <summary>−100 green .. 100 magenta.</summary>
    public float GradeTint { get; set; }

    /// <summary>−1..1: spreads the stops away from middle grey (+) or draws them in (−).</summary>
    public float GradeContrast { get; set; }

    /// <summary>−1 grey .. 1 twice as vivid.</summary>
    public float GradeSaturation { get; set; }

    /// <summary>Stops: sinks (−) or lifts (+) what is darker than middle grey; all of it from four stops under.</summary>
    public float GradeShadows { get; set; }

    /// <summary>Stops: sinks (−) or lifts (+) what is brighter than middle grey; all of it from three stops over.</summary>
    public float GradeHighlights { get; set; }

    /// <summary>A colour laid over the shadows (white: none). Only its hue counts, not its brightness.</summary>
    public Vector4 ShadowTint { get; set; } = Vector4.One;

    /// <summary>A colour laid over the highlights (white: none). Only its hue counts, not its brightness.</summary>
    public Vector4 HighlightTint { get; set; } = Vector4.One;

    /// <summary>The picture profile, LUT and grade as the renderer needs them (null when they change nothing).</summary>
    [JsonIgnore, Hide]
    public CameraGrade? Grade => new CameraGrade
    {
        Profile = PictureProfile, Lut = Lut, LutAmount = Math.Clamp(LutAmount, 0, 1), Temperature = GradeTemperature, Tint = GradeTint,
        Contrast = Math.Clamp(GradeContrast, -1, 1), Saturation = Math.Clamp(GradeSaturation, -1, 1), Shadows = Math.Clamp(GradeShadows, -5, 5),
        Highlights = Math.Clamp(GradeHighlights, -5, 5), ShadowColor = ShadowTint, HighlightColor = HighlightTint,
    } is { IsNeutral: false } grade ? grade : null;

    /// <summary>The lens as the renderer needs it (null for an ordinary camera).</summary>
    [JsonIgnore, Hide]
    public LensSettings? Lens => PhysicalLens && !Orthographic
        ? new LensSettings(Aperture, 1f / MathF.Max(Shutter, 1e-3f), Iso, FocalLength, SensorHeight, AutoExposure, MinEv, MaxEv, AdaptSpeed, ExposureCompensation, DepthOfField, FocusDistance)
        {
            Blades = ApertureBlades >= 3 ? Math.Min(ApertureBlades, 16) : 0, BladeRotation = BladeRotation, MotionBlur = MotionBlur,
            Vignetting = Math.Clamp(Vignetting, 0, 1), ChromaticAberration = Math.Clamp(ChromaticAberration, 0, 1),
        }
        : null;

    /// <summary>How tall the view is, in degrees: the lens's when this is a physical camera, otherwise <see cref="FieldOfView"/>.</summary>
    [JsonIgnore, Hide] public float VerticalFieldOfView => BaseFieldOfView + CameraBlend.FieldOfViewFor(this);

    /// <summary>The view's height in degrees before any blend from another camera.</summary>
    internal float BaseFieldOfView => (PhysicalLens ? PhysicalCamera.FieldOfView(FocalLength, SensorHeight) : FieldOfView) + FieldOfViewOffset;

    /// <summary>Degrees added to the view while the game runs (a camera rig widening it with speed). Not saved.</summary>
    [JsonIgnore, Hide] public float FieldOfViewOffset { get; set; }

    /// <summary>No perspective: things are the same size however far away they are, for flat games, maps and games seen at an angle from above.</summary>
    public bool Orthographic { get; set; }

    /// <summary>With no perspective: metres from the middle of the picture to its top.</summary>
    public float OrthographicSize { get; set; } = 5;

    /// <summary>How far behind the camera's place the picture is taken from (see <see cref="FlatLens"/>).</summary>
    float Behind => Orthographic ? FlatLens.Behind(OrthographicSize) : 0;

    /// <summary>Which camera shows: the enabled one with the highest priority (the first of equals). Raise one's priority, or enable it, to cut or blend to it.</summary>
    public int Priority { get; set; }

    /// <summary>It is never the game's own view: it is there for the UI's pictures that show what it sees (<see cref="UIImage.View"/>).</summary>
    public bool OnlyInPictures { get; set; }

    /// <summary>Seconds the view takes to blend from the camera that was showing when this one takes over (0: a cut).</summary>
    public float BlendIn { get; set; }

    /// <summary>
    /// A <see cref="Zone"/>'s object: this camera takes part only while the player (tagged Player, or with a Character Controller; anyone, in a zone that finds one tag) is in it. Give it a higher
    /// <see cref="Priority"/> than the usual camera and it takes over there, and glides back over the same <see cref="BlendIn"/> when they leave.
    /// </summary>
    [JsonIgnore]
    public Entity? Area
    {
        get => AreaId is { } id ? Entity?.Scene?.Find(id) : null;
        set => AreaId = value?.Id;
    }

    [Hide, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public Guid? AreaId { get; set; }

    bool TakesPart => AreaId is null || Area?.Get<Zone>() is { } zone && zone.Inside.Any(e => zone.OnlyTagged.Trim().Length > 0 || e.HasTag("Player") || e.Get<CharacterController>() is not null);

    /// <summary>Sky: the scene's sky fills the background. Color: <see cref="Background"/> does.</summary>
    public CameraClear Clear { get; set; } = CameraClear.Sky;

    public Vector4 Background { get; set; } = new(0.19f, 0.30f, 0.47f, 1f);

    /// <summary>Camera shake: add trauma from a script (<see cref="AddShake"/>) and the view shudders and settles by itself.</summary>
    [JsonIgnore, Hide] public CameraShake Shake { get; } = new();

    /// <summary>Shakes the view: 0.2 is a bump, 0.6 a hard hit, 1 an explosion. Fades on its own.</summary>
    public void AddShake(float trauma) => Shake.Add(trauma);

    long _shakeFrame = -1;

    /// <summary>The camera's world matrix with any shake on it (steady once the trauma has faded).</summary>
    Matrix4x4 ShakenWorld()
    {
        var world = CameraBlend.WorldFor(this, Entity?.Transform.WorldMatrix() ?? Matrix4x4.Identity);
        if (Shake.Trauma <= 0) return world;
        if (_shakeFrame != Time.Frame) { _shakeFrame = Time.Frame; Shake.Tick(Time.UnscaledDelta); } // once per frame, however often the view is asked for
        if (Shake.Trauma <= 0 || !Matrix4x4.Decompose(world, out var scale, out var rotation, out var translation)) return world;
        var turn = Shake.Rotation * (MathF.PI / 180);
        rotation *= Quaternion.CreateFromYawPitchRoll(turn.Y, turn.X, turn.Z);
        translation += Vector3.Transform(Shake.Offset, rotation);
        return Matrix4x4.CreateScale(scale) * Matrix4x4.CreateFromQuaternion(rotation) * Matrix4x4.CreateTranslation(translation);
    }

    public Matrix4x4 View()
    {
        var world = ShakenWorld();
        // Ignore scale: scaling a camera shouldn't stretch what it sees.
        if (Matrix4x4.Decompose(world, out _, out var rotation, out var translation))
            world = Matrix4x4.CreateFromQuaternion(rotation) * Matrix4x4.CreateTranslation(translation + Vector3.Transform(new(0, 0, Behind), rotation));
        return Matrix4x4.Invert(world, out var view) ? view : Matrix4x4.Identity;
    }

    /// <summary>
    /// The view as seen from the camera's own position (the eye is the origin of the view) and where that eye is in the world. Adding the
    /// two back together gives <see cref="View"/>, but this stays exact however far the camera is from the world's centre, where a
    /// view matrix that carries the camera's position loses precision (a float holds about 7 digits).
    /// </summary>
    public (Matrix4x4 View, Vector3 Eye) EyeView()
    {
        var world = ShakenWorld();
        if (!Matrix4x4.Decompose(world, out _, out var rotation, out var translation)) return (Matrix4x4.Identity, world.Translation);
        Matrix4x4.Invert(Matrix4x4.CreateFromQuaternion(rotation), out var view);
        return (view, translation + Vector3.Transform(new(0, 0, Behind), rotation));
    }

    /// <summary>Smooths jagged edges in this camera's picture.</summary>
    public Antialiasing Antialiasing { get; set; } = Antialiasing.None;

    /// <summary>The straight picture the scene is drawn as. For a lens that bends the picture (<see cref="Bend"/>) it is wider than what is shown.</summary>
    public Matrix4x4 Projection(float aspect)
    {
        if (Orthographic) return FlatLens.Projection(OrthographicSize, aspect, NearClip, FarClip);
        if (Bend is { } bend)
        {
            var near = MathF.Max(NearClip, 0.001f);
            var wide = bend.Extents(MathF.Max(aspect, 0.01f)) * 2 * near;
            return Matrix4x4.CreatePerspective(wide.X, wide.Y, near, MathF.Max(FarClip, near + 0.01f));
        }
        return Matrix4x4.CreatePerspectiveFieldOfView(float.DegreesToRadians(Math.Clamp(VerticalFieldOfView, 1f, 179f)), MathF.Max(aspect, 0.01f),
            MathF.Max(NearClip, 0.001f), MathF.Max(FarClip, NearClip + 0.01f));
    }

    /// <summary>The first active camera in the running game (or the given scene).</summary>
    public static Camera? Main => MainIn(ScriptRunner.ActiveScene);

    public static Camera? MainIn(Scene? scene)
    {
        Camera? best = null;
        if (scene is null) return null;
        Camera? waiting = null;     // shown only when there is no other
        foreach (var camera in scene.Active<Camera>())
            if (!camera.Enabled || camera.OnlyInPictures) continue;
            else if (!camera.TakesPart) waiting ??= camera;
            else if (best is null || camera.Priority > best.Priority) best = camera;
        return best ?? waiting;
    }

    Matrix4x4 ViewProjection() => View() * Projection(Screen.Width / (float)Screen.Height);

    /// <summary>The ray from the camera through a screen point (pixels from the top-left, like <see cref="Input.MousePosition"/>).</summary>
    public Ray ScreenPointToRay(Vector2 screenPoint) =>
        ViewportPointToRay(new Vector2(screenPoint.X / Screen.Width, screenPoint.Y / Screen.Height));

    /// <summary>The ray through a point given as 0..1 across and down the screen.</summary>
    public Ray ViewportPointToRay(Vector2 viewport)
    {
        var ndc = new Vector2(viewport.X * 2 - 1, 1 - viewport.Y * 2);
        if (Orthographic)
        {
            // (Worked out rather than undone from the matrices, which lose too much so far back.)
            Matrix4x4.Decompose(ShakenWorld(), out _, out var turn, out var place);
            var seen = Projection(Screen.Width / (float)Screen.Height);
            var way = new Vector3(ndc.X / seen.M11, ndc.Y / seen.M22, -1);
            var start = way * (Behind + MathF.Max(NearClip, .001f)) + new Vector3(0, 0, Behind);
            return new Ray(place + Vector3.Transform(start, turn), Vector3.Normalize(Vector3.Transform(way, turn)));
        }
        Matrix4x4.Invert(ViewProjection(), out var inverse);
        if (Bend is { } bend) ndc = bend.Source(ndc, Screen.Width / (float)Screen.Height);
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
        var depth = Vector3.Transform(world, View()).Z * -1 - Behind;
        if (MathF.Abs(clip.W) < 1e-6f) return new Vector3(float.NaN, float.NaN, depth);
        var ndc = Bend is { } bend ? bend.Shown(Vector3.Transform(world, View()), Screen.Width / (float)Screen.Height) : new Vector2(clip.X, clip.Y) / clip.W;
        return new Vector3((ndc.X + 1) / 2 * Screen.Width, (1 - ndc.Y) / 2 * Screen.Height, depth);
    }
}

public enum LightType { Directional, Point, Spot, Area, Mesh, Laser }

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
/// <item>Laser: a thin beam along forward to the first thing within <see cref="Range"/>, where it draws a dot. The beam itself hardly shows but in fog. See <see cref="Laser"/>.</item>
/// </list>
/// Bigger lights give softer shadows.
/// </summary>
[ComponentFamily("Light", ComponentTier.Standard, Summary = "Every kind of light, with the full set of shadow and sky settings.")]
public sealed class Light : Component, ILightSource
{
    /// <summary>Directional, point or spot. (Not "Type": scene files use "type" to say which component it is.)</summary>
    public LightType Kind { get; set; } = LightType.Directional;

    /// <summary>RGBA, 0..1 (alpha is ignored).</summary>
    public Vector4 Color { get; set; } = new(1f, 0.96f, 0.9f, 1f);

    /// <summary>
    /// How bright. Point and spot lights: how bright they are a metre away (a quarter of that two metres away, and so on). Mesh lights: how bright their surface is.
    /// </summary>
    public float Intensity { get; set; } = 1f;

    /// <summary>Point and spot lights: how far the light reaches, in metres.</summary>
    public float Range { get; set; } = 10f;

    /// <summary>Spot lights: the cone's full angle, in degrees.</summary>
    public float SpotAngle { get; set; } = 45f;

    /// <summary>Point and spot lights: the size of the bulb, in metres. Bigger softens their shadows.</summary>
    public float Radius { get; set; } = 0.1f;

    /// <summary>
    /// Spot and point lights: a picture their light throws on what it falls on, as if a cut-out stood in front of it: a window's panes, leaves, a badge ("light cookie", "gobo"). A spot light's fills its cone;
    /// a point light's goes all the way round it, like a paper lantern's. Turn the object to turn it.
    /// </summary>
    public LightPicture Picture { get; set; }

    /// <summary>With <see cref="Picture"/> on Custom: an image in the project. Its colours tint the light; where it is black or see-through no light comes.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PictureFile { get; set; }

    /// <summary>How soft the picture is: 0 sharp, 1 out of focus.</summary>
    public float PictureBlur { get; set; }

    /// <summary>Area lights: width and height in metres (scaled with the object).</summary>
    public Vector2 AreaSize { get; set; } = new(2f, 1f);

    /// <summary>
    /// Mesh lights: draw the object's mesh glowing in the light's colour, as bright as its <see cref="Intensity"/> (its own shader is set aside), so what you see matches
    /// what it lights. A mesh light's intensity is how bright its surface is: it lights things by how big it looks from them.
    /// </summary>
    public bool GlowingMesh { get; set; } = true;

    /// <summary>Cast shadows, with hard or soft edges. (Point, spot, area and mesh lights: up to 4 at once.)</summary>
    public ShadowMode Shadows { get; set; } = ShadowMode.Soft;

    /// <summary>How much of this light its shadows keep out: 1 all of it, as in the world (what is in the shade is lit by the sky and what bounces); less lets it leak through what blocks it.</summary>
    public float ShadowStrength { get; set; } = 1f;

    public ShadowResolution ShadowResolution { get; set; } = ShadowResolution.High;

    /// <summary>How far from the camera shadows are at their finest (shorter is sharper near by). They go on past it, coarser in steps, as far as there is anything to cast them.</summary>
    public float ShadowDistance { get; set; } = 120f;

    /// <summary>Raise if surfaces shadow themselves in stripes ("acne"); lower if shadows float off their objects.</summary>
    public float ShadowBias { get; set; } = 0.05f;

    /// <summary>
    /// Point, spot, area and mesh lights with Soft shadows: how much to blur their shadow edges, as a multiple of the
    /// light's size (1: as large as the light; 0: crisp; 3: very soft). Bigger lights always blur more.
    /// </summary>
    public float ShadowBlur { get; set; } = 1f;

    // ---------------------------------------------------------------- lasers

    /// <summary>Lasers: what the dot looks like.</summary>
    public LaserDot DotShape { get; set; } = LaserDot.Round;

    /// <summary>Lasers: the picture drawn as the dot, by project path, when <see cref="DotShape"/> is Picture. Its colours tint the laser's; what is transparent stays dark.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DotPicture { get; set; }

    /// <summary>Lasers: how wide the dot is at the laser, in metres (a pointer's: a few millimetres). It grows with distance by <see cref="Divergence"/>.</summary>
    public float DotSize { get; set; } = 0.02f;

    /// <summary>Lasers: how bright the dot is, on top of <see cref="Intensity"/>.</summary>
    public float DotBrightness { get; set; } = 12f;

    /// <summary>Lasers: how thick the lines of a ring, cross, crosshair, line, star or grid are, as a share of the dot.</summary>
    public float DotThickness { get; set; } = 0.12f;

    /// <summary>Lasers: how soft the dot's edge is (0: sharp; 1: fades from its middle).</summary>
    public float DotSoftness { get; set; } = 0.35f;

    /// <summary>Lasers: how white-hot the dot's middle is (0: the laser's colour all over).</summary>
    public float DotCore { get; set; } = 0.5f;

    /// <summary>Lasers: the glow on the surface around the dot (0: none).</summary>
    public float DotGlow { get; set; } = 0.15f;

    /// <summary>Lasers: the grain real laser light has on a rough surface, which shimmers as you move (0: none).</summary>
    public float DotSpeckle { get; set; } = 0.35f;

    /// <summary>Lasers: how far the dot is turned about the beam, in degrees.</summary>
    public float DotAngle { get; set; }

    /// <summary>Lasers: how fast the dot turns, in degrees a second.</summary>
    public float DotSpin { get; set; }

    /// <summary>Lasers: how much light the dot throws on what is around it (0: none).</summary>
    public float DotSpill { get; set; } = 0.1f;

    /// <summary>Lasers: how wide the beam is at the laser, in metres.</summary>
    public float BeamWidth { get; set; } = 0.006f;

    /// <summary>Lasers: how fast the beam and the dot widen, in milliradians: millimetres wider for each metre (a pointer: about 1).</summary>
    public float Divergence { get; set; } = 1f;

    /// <summary>Lasers: how much of the beam shows in clean air (0: none, as in the world).</summary>
    public float BeamInClearAir { get; set; } = 0.004f;

    /// <summary>Lasers: how brightly fog, mist, smoke in a <see cref="FogVolume"/> and murky water show the beam. The thicker they are, the more shows.</summary>
    public float BeamInFog { get; set; } = 1f;

    /// <summary>Lasers: specks of dust that glint as they drift through the beam (0: none).</summary>
    public float BeamDust { get; set; } = 0.15f;

    /// <summary>Lasers: flashes a second (0: steady).</summary>
    public float PulseRate { get; set; }

    /// <summary>Lasers: the share of each flash it is on for.</summary>
    public float PulseOn { get; set; } = 0.5f;

    /// <summary>Lasers: how many mirrors turn the beam on its way (0: it stops at the first). A mirror is a material with Metallic and Smoothness of at least 0.9.</summary>
    public int MirrorBounces { get; set; } = 2;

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

    // ---------------------------------------------------------------- in the camera's lens (any kind)

    /// <summary>
    /// How bright a flare the camera's lens makes of this light (0: none). Its brightness is measured from the frame each time: a sun behind a hill, a building or a
    /// thick cloud makes no flare, and one half hidden makes half a flare.
    /// </summary>
    public float LensFlare { get; set; }

    /// <summary>Ghosts: soft shapes of the aperture strung along a line through the middle of the picture, reflections between the lens's glass surfaces.</summary>
    public float FlareGhosts { get; set; } = 1f;

    /// <summary>A faint rainbow ring around the light.</summary>
    public float FlareHalo { get; set; } = 0.5f;

    /// <summary>The spiky star around the light, from the aperture's blades (more of it when the aperture is closed down).</summary>
    public float FlareStarburst { get; set; } = 1f;

    /// <summary>Veiling glare: light scattered inside the lens, washing out the whole picture's contrast, most of all near the light.</summary>
    public float FlareVeilingGlare { get; set; } = 0.5f;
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

    /// <summary>
    /// Words that say what this object is, as many as it needs: <c>enemy</c>, <c>door.locked</c>, <c>burning</c>. Case doesn't matter. Scripts ask with <see cref="HasTag"/> and
    /// <see cref="Scene.WithTag"/>, and change them while playing with <c>Tags.Add</c> and <c>Tags.Remove</c>; a <see cref="Zone"/> can take only objects with a tag.
    /// </summary>
    [JsonIgnore, Hide] public TagSet Tags => _tags ??= new();
    TagSet? _tags;

    /// <summary>The tags as they are in the scene's file (none: left out), in alphabetical order so the file only changes when they do.</summary>
    [JsonPropertyName("tags"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull), Hide]
    public string[]? SavedTags
    {
        get => _tags is { Count: > 0 } ? [.. _tags.Select(t => t.Value).Order(StringComparer.Ordinal)] : null;
        set
        {
            _tags?.Clear();
            foreach (var tag in value ?? []) if (!string.IsNullOrWhiteSpace(tag)) Tags.Add(tag);
        }
    }

    /// <summary>How its row looks in the Hierarchy: a colour, a heading. Null: like any other. Games never look at it.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull), Hide]
    public RowLook? Row { get; set; }

    /// <summary>Whether this object has the tag (upper and lower case are the same). Doesn't look at its parents.</summary>
    public bool HasTag(string tag) => _tags is { Count: > 0 } && !string.IsNullOrWhiteSpace(tag) && _tags.Has(tag);

    public Transform Transform { get; init; } = new();
    public List<Component> Components { get; init; } = [];
    public List<Entity> Children { get; init; } = [];

    /// <summary>In a prefab instance: the id of the prefab entity this one comes from.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull), Hide]
    public Guid? PrefabId { get; set; }

    [JsonIgnore] public Entity? Parent { get; internal set; }
    [JsonIgnore] public Scene? Scene { get; internal set; }

    /// <summary>The top of something a <see cref="StreamedWorld"/> brings and takes away: the cell it belongs to.</summary>
    internal StreamedCell? Cell;

    public Entity() => Transform.Owner = this;

    /// <summary>Active, and every ancestor active too.</summary>
    public bool IsActiveInHierarchy() => Active && (Parent?.IsActiveInHierarchy() ?? true);

    public T? Get<T>() where T : Component
    {
        var components = Components;
        for (var i = 0; i < components.Count; i++)
            if (components[i] is T found) return found;
        return null;
    }

    public T Add<T>() where T : Component, new() => (T)Add(new T());

    public Component Add(Component component)
    {
        if (component.Entity is not null)
            throw new InvalidOperationException("Remove the component from its current owner before adding it.");
        if (component is not (Collider or Joint or MissingScript) && Components.Any(c => c.GetType() == component.GetType()))
            throw new InvalidOperationException($"{Name} already has a {component.GetType().Name}.");
        component.Entity = this;
        Components.Add(component);
        return component;
    }

    /// <summary>Puts <paramref name="replacement"/> where <paramref name="old"/> is in the component list (same order), taking the old one off. Script fields that held the old one hold the new one, if it fits. False when the old one isn't on this object.</summary>
    public bool Replace(Component old, Component replacement)
    {
        var index = Components.IndexOf(old);
        if (index < 0) return false;
        old.Entity = null;
        replacement.Entity = this;
        Components[index] = replacement;
        if (Scene is { } scene) ComponentReferences.Redirect(scene, old, replacement);
        return true;
    }

    public bool Remove(Component component)
    {
        if (!Components.Remove(component)) return false;
        component.Entity = null;
        if (Scene is { } scene && scene == ScriptRunner.ActiveScene) ComponentReferences.Forget(scene, c => c == component); // in the game, scripts read null from now on
        return true;
    }

    /// <summary>This entity and all its descendants, depth first (parents before their children, children in order).</summary>
    public IEnumerable<Entity> SelfAndDescendants()
    {
        // Walked with a stack of positions instead of nested iterators, so a deep hierarchy costs one step per entity, not one per level.
        var stack = new List<(Entity Parent, int Next)>();
        yield return this;
        var (current, next) = (this, 0);
        while (true)
        {
            if (next < current.Children.Count)
            {
                var child = current.Children[next];
                stack.Add((current, next + 1));
                (current, next) = (child, 0);
                yield return child;
            }
            else
            {
                if (stack.Count == 0) yield break;
                (current, next) = stack[^1];
                stack.RemoveAt(stack.Count - 1);
            }
        }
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

    /// <summary>
    /// Which editor tabs this scene's author turned on or off, by tab id; a tab not listed follows its own rule (a content tab shows when the scene has the content). Null when
    /// nothing was changed. The game takes no notice of it.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, bool>? EditorTabs { get; set; }

    public List<Entity> Roots { get; init; } = [];

    /// <summary>Every entity, depth first in hierarchy order.</summary>
    public IEnumerable<Entity> All()
    {
        // One stack for the whole scene (not a new one for each root).
        var stack = new List<(List<Entity> Siblings, int Next)>();
        var (siblings, next) = (Roots, 0);
        while (true)
        {
            if (next < siblings.Count)
            {
                var entity = siblings[next++];
                yield return entity;
                if (entity.Children.Count > 0)
                {
                    stack.Add((siblings, next));
                    (siblings, next) = (entity.Children, 0);
                }
            }
            else
            {
                if (stack.Count == 0) yield break;
                (siblings, next) = stack[^1];
                stack.RemoveAt(stack.Count - 1);
            }
        }
    }

    /// <summary>Every active object with the tag, in hierarchy order.</summary>
    public IEnumerable<Entity> WithTag(string tag) => All().Where(e => e.HasTag(tag) && e.IsActiveInHierarchy());

    /// <summary>
    /// The components of type <typeparamref name="T"/> (a class or an interface) on every entity that is active in the hierarchy, in hierarchy order: the fast way to ask "which lights, terrains, roads or
    /// water are there". Inactive entities are skipped with all their children, so each entity is visited once (no walk up the parents for each), and no list is built.
    /// </summary>
    public IEnumerable<T> Active<T>() where T : class
    {
        var stack = new List<(List<Entity> Siblings, int Next)>();
        var (siblings, next) = (Roots, 0);
        while (true)
        {
            if (next < siblings.Count)
            {
                var entity = siblings[next++];
                if (!entity.Active) continue;
                var components = entity.Components;
                for (var i = 0; i < components.Count; i++)
                    if (components[i] is T found) yield return found;
                if (entity.Children.Count > 0)
                {
                    stack.Add((siblings, next));
                    (siblings, next) = (entity.Children, 0);
                }
            }
            else
            {
                if (stack.Count == 0) yield break;
                (siblings, next) = stack[^1];
                stack.RemoveAt(stack.Count - 1);
            }
        }
    }

    public Entity? Find(Guid id) => Finder is { } find ? find(id) : All().FirstOrDefault(e => e.Id == id);

    /// <summary>A quicker way to find objects, while many are being looked for.</summary>
    [JsonIgnore] internal Func<Guid, Entity?>? Finder;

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

    /// <summary>What a new scene in the editor starts as: <see cref="CreateDefault"/> in natural light (see <see cref="NaturalLook"/>), its edges smoothed over time.</summary>
    public static Scene CreateNatural(string name = "Untitled")
    {
        var scene = CreateDefault(name);
        NaturalLook.Sky(scene.Environment);
        NaturalLook.Sun(scene.Active<Light>().Single());
        scene.Active<Camera>().Single().Antialiasing = Antialiasing.TAA;
        scene.Create(NaturalLook.VolumeName).Add(NaturalLook.Effects());
        return scene;
    }
}
