using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>
/// Makes an object move under physics: gravity, collisions and forces. Give it colliders for its shape;
/// without any it still falls, but passes through things. Objects with colliders and no Rigidbody are
/// static scenery that others bump into.
/// </summary>
public sealed class Rigidbody : Component
{
    /// <summary>Kilograms. Heavier objects push lighter ones around.</summary>
    public float Mass { get; set; } = 1f;

    public bool UseGravity { get; set; } = true;

    /// <summary>Kinematic: moved only by its transform (scripts, animation), but still pushes other bodies.</summary>
    public bool IsKinematic { get; set; }

    /// <summary>Slows movement, like air resistance: the fraction of speed lost per second (0..1).</summary>
    public float Drag { get; set; }

    /// <summary>Slows spinning: the fraction of angular speed lost per second (0..1).</summary>
    public float AngularDrag { get; set; } = 0.05f;

    /// <summary>Never tips over or spins (characters, for example).</summary>
    public bool FreezeRotation { get; set; }

    /// <summary>For flat games: it moves only sideways, up and down, and turns only as a wheel does seen from the front, never towards the camera.</summary>
    public bool Flat { get; set; }

    // Live state while playing (owned by the physics world); kept here between worlds.
    Vector3 _velocity, _angularVelocity, _force, _torque;
    internal PhysicsWorld? World;

    /// <summary>Metres per second.</summary>
    [JsonIgnore, Hide]
    public Vector3 Velocity
    {
        get => World?.GetVelocity(this).Linear ?? _velocity;
        set { if (World is null) _velocity = value; else World.SetVelocity(this, value, null); }
    }

    /// <summary>Radians per second around each axis.</summary>
    [JsonIgnore, Hide]
    public Vector3 AngularVelocity
    {
        get => World?.GetVelocity(this).Angular ?? _angularVelocity;
        set { if (World is null) _angularVelocity = value; else World.SetVelocity(this, null, value); }
    }

    /// <summary>Pushes steadily (newtons) during the next physics step. Call every frame for a continuous push.</summary>
    public void AddForce(Vector3 force) => _force += force;

    /// <summary>Twists steadily during the next physics step.</summary>
    public void AddTorque(Vector3 torque) => _torque += torque;

    /// <summary>An instant kick (a jump, a hit): changes velocity by impulse ÷ mass at once.</summary>
    public void AddImpulse(Vector3 impulse) => Velocity += impulse / MathF.Max(Mass, 1e-4f);

    /// <summary>Resting bodies fall asleep (and cost nothing) until something touches or pushes them.</summary>
    [JsonIgnore, Hide]
    public bool IsSleeping => World?.IsSleeping(this) ?? false;

    /// <summary>Wakes a sleeping body (pushes and forces do this anyway).</summary>
    public void WakeUp() => World?.Wake(this);

    /// <summary>Changes velocity directly, ignoring mass.</summary>
    public void AddVelocity(Vector3 change) => Velocity += change;

    /// <summary>Where the body's weight is balanced, in the world: its shape decides, so a car with a low box is not at its object's origin.</summary>
    [JsonIgnore, Hide]
    public Vector3 CenterOfMassWorld => World?.CenterOfMass(this) ?? Entity?.Transform.WorldPosition() ?? Vector3.Zero;

    /// <summary>How fast a point on the body is moving, in the world: its speed plus the sweep of its spin (a wheel's rim moves faster than the car's middle).</summary>
    public Vector3 GetPointVelocity(Vector3 point) => Velocity + Vector3.Cross(AngularVelocity, point - CenterOfMassWorld);

    /// <summary>Pushes steadily at a point in the world (not the middle), so it turns as well: a push on a door's edge.</summary>
    public void AddForceAtPosition(Vector3 force, Vector3 point)
    {
        AddForce(force);
        if (Entity is not null) AddTorque(Vector3.Cross(point - CenterOfMassWorld, force));
    }

    /// <summary>An instant kick at a point in the world: a hit on a crate's corner sends it spinning.</summary>
    public void AddImpulseAtPosition(Vector3 impulse, Vector3 point)
    {
        if (World is { } world) world.AddImpulseAt(this, impulse, point);
        else AddImpulse(impulse);
    }

    /// <summary>
    /// A blast at <paramref name="center"/>: an instant push away from it, strongest close by and fading to nothing at
    /// <paramref name="radius"/>. <paramref name="upwards"/> adds some lift, as explosions in games usually do.
    /// </summary>
    public void AddExplosionForce(float force, Vector3 center, float radius, float upwards = 0)
    {
        if (Entity is not { } entity || radius <= 0) return;
        var offset = entity.Transform.WorldPosition() - center;
        var distance = offset.Length();
        if (distance > radius) return;
        var direction = distance > 1e-4f ? offset / distance : Vector3.UnitY;
        direction = Vector3.Normalize(direction + Vector3.UnitY * upwards);
        AddImpulse(direction * force * (1 - distance / radius));
    }

    /// <summary>Kinematic bodies: glide to a position this step (pushing what's in the way). Others jump there.</summary>
    public void MovePosition(Vector3 position)
    {
        if (Entity is { } entity) entity.Transform.SetWorldPosition(position);
    }

    /// <summary>Kinematic bodies: turn to a rotation this step (pushing what's in the way). Others snap to it.</summary>
    public void MoveRotation(Quaternion rotation)
    {
        if (Entity is { } entity) entity.Transform.SetWorldRotation(rotation);
    }

    internal (Vector3 Force, Vector3 Torque) TakeForces()
    {
        var forces = (_force, _torque);
        _force = _torque = Vector3.Zero;
        return forces;
    }

    internal void Remember(Vector3 linear, Vector3 angular)
    {
        _velocity = linear;
        _angularVelocity = angular;
    }
}

/// <summary>The shape of a <see cref="Collider"/>.</summary>
public enum ColliderShape { Box, Sphere, Capsule, Cylinder, Mesh, ConvexHull }

/// <summary>Which of the object's own axes a capsule or cylinder stands along.</summary>
public enum Axis { X, Y, Z }

/// <summary>
/// A collision shape: a box, sphere, capsule or cylinder, picked with <see cref="Shape"/>, or a mesh's own surface
/// (<see cref="ColliderShape.Mesh"/>: exact triangles, for scenery and kinematic bodies) or the hull wrapped round it
/// (<see cref="ColliderShape.ConvexHull"/>: a simplified solid that also works on moving rigidbodies). An object's colliders
/// together make its physical shape. Without a Rigidbody it's static scenery that others bump into.
/// </summary>
public sealed class Collider : Component
{
    public ColliderShape Shape { get; set; } = ColliderShape.Box;

    /// <summary>Offset from the object's position, in its local space.</summary>
    public Vector3 Center { get; set; }

    /// <summary>Box: width, height and depth.</summary>
    public Vector3 Size { get; set; } = Vector3.One;

    /// <summary>Sphere, capsule and cylinder: how far the round part reaches from the middle.</summary>
    public float Radius { get; set; } = 0.5f;

    /// <summary>Capsule and cylinder: end to end (a capsule's includes its rounded ends).</summary>
    public float Height { get; set; } = 2f;

    /// <summary>Capsule and cylinder: the axis they stand along.</summary>
    public Axis Direction { get; set; } = Axis.Y;

    /// <summary>
    /// Mesh and convex hull: a model file in the project to take the shape from (with <see cref="ModelPart"/>). Empty: the mesh the object's
    /// MeshRenderer draws.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Model { get; set; }

    /// <summary>Mesh and convex hull: one part of <see cref="Model"/> by name. Empty: the whole model.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ModelPart { get; set; }

    /// <summary>Convex hull: the most corners the hull keeps. Fewer is faster and rounder; more follows the mesh closer.</summary>
    public int HullVertexLimit { get; set; } = 32;

    /// <summary>Mesh and convex hull: a mesh made in code to take the shape from, used before <see cref="Model"/> and the MeshRenderer. Not saved.</summary>
    [JsonIgnore, Hide]
    public Mesh? CustomMesh { get; set; }

    /// <summary>Triggers don't block anything; they report when things enter and leave (OnTriggerEnter, OnTriggerExit).</summary>
    public bool IsTrigger { get; set; }

    /// <summary>0 is ice, 1 is rubber. Two surfaces use the average of theirs.</summary>
    public float Friction { get; set; } = 0.5f;

    /// <summary>0 doesn't bounce, 1 bounces back almost as high. Two surfaces use the larger of theirs.</summary>
    public float Bounciness { get; set; }

    public static Collider Box(Vector3? size = null) => new() { Shape = ColliderShape.Box, Size = size ?? Vector3.One };
    public static Collider Sphere(float radius = 0.5f) => new() { Shape = ColliderShape.Sphere, Radius = radius };
    public static Collider Capsule(float radius = 0.5f, float height = 2f, Axis direction = Axis.Y) =>
        new() { Shape = ColliderShape.Capsule, Radius = radius, Height = height, Direction = direction };
    public static Collider Cylinder(float radius = 0.5f, float height = 2f, Axis direction = Axis.Y) =>
        new() { Shape = ColliderShape.Cylinder, Radius = radius, Height = height, Direction = direction };
    /// <summary>The exact triangles of <paramref name="mesh"/>, or of the object's MeshRenderer when null. Static and kinematic objects only.</summary>
    public static Collider MeshShape(Mesh? mesh = null) => new() { Shape = ColliderShape.Mesh, CustomMesh = mesh };
    /// <summary>A hull wrapped round <paramref name="mesh"/> (or the object's MeshRenderer's) with at most <paramref name="vertexLimit"/> corners.</summary>
    public static Collider ConvexHull(Mesh? mesh = null, int vertexLimit = 32) => new() { Shape = ColliderShape.ConvexHull, CustomMesh = mesh, HullVertexLimit = vertexLimit };

    (ColliderShape, Vector3, float, float, Axis, Vector3, bool, float, float, object?) _describedAs;
    string? _described;

    /// <summary>All that a body is made from, as text that is made again only when something of it changed: physics asks for it on every step.</summary>
    internal string Described()
    {
        object? mesh = UsesMesh ? Geometry() : null;
        var now = (Shape, Size, Radius, Height, Direction, Center, IsTrigger, Friction, Bounciness, mesh);
        if (_described is not null && ReferenceEquals(now.mesh, _describedAs.Item10) && now.Equals(_describedAs)) return _described;
        _describedAs = now;
        return _described = $"{Shape}{Size}{Radius},{Height},{Direction}{Center}{IsTrigger}{Friction}{Bounciness}/{(mesh is null ? 0 : System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(mesh))}";
    }

    /// <summary>Whether the shape comes from a mesh (<see cref="ColliderShape.Mesh"/> or <see cref="ColliderShape.ConvexHull"/>).</summary>
    [JsonIgnore, Hide]
    public bool UsesMesh => Shape is ColliderShape.Mesh or ColliderShape.ConvexHull;

    /// <summary>
    /// The mesh a Mesh or Convex Hull collider takes its shape from: <see cref="CustomMesh"/>, else <see cref="Model"/>, else what the object's
    /// MeshRenderer draws (in its rest pose, when animated). Null when there is none.
    /// </summary>
    public Mesh? SourceMesh()
    {
        if (CustomMesh is { } custom) return custom;
        if (!string.IsNullOrEmpty(Model))
            return Models.Load(Model) is { } model ? string.IsNullOrEmpty(ModelPart) ? model.Combined : model.Part(ModelPart)?.Mesh : null;
        if (Entity?.Get<LevelBlock>() is { Enabled: true } block) return block.Whole;     // all of it, however many surfaces it is painted with
        if (Entity?.Get<MeshRenderer>() is not { } renderer) return null;
        // An animated model's posed mesh changes every frame: the collider keeps the model as it was made.
        if (Entity.Get<Animator>() is { Enabled: true } && !string.IsNullOrEmpty(renderer.Model) && string.IsNullOrEmpty(renderer.ModelPart) && Models.Load(renderer.Model) is { } animated)
            return animated.Combined;
        return renderer.Mesh();
    }

    /// <summary>A Mesh collider on a body that physics moves (a dynamic Rigidbody), which can't use exact triangles: it collides as its convex hull instead.</summary>
    [JsonIgnore, Hide]
    public bool MeshOnDynamicBody => Shape == ColliderShape.Mesh && Entity?.Get<Rigidbody>() is { Enabled: true, IsKinematic: false };

    public bool HasCollisionGeometry() => !UsesMesh || Geometry() is { Valid:true };

    /// <summary>Local preview segments for triangle meshes and reduced hulls.</summary>
    public IEnumerable<(Vector3 A, Vector3 B)> PreviewSegments()
    {
        if (Geometry() is not { Valid:true } geometry) yield break;
        foreach (var t in geometry.Triangles.Take(10000))
        {
            var a=geometry.Points[t.I1];
            var b=geometry.Points[t.I2];
            var c=geometry.Points[t.I3];
            yield return (a,b);
            yield return (b,c);
            yield return (c,a);
        }
    }

    CollisionGeometry? _geometry;
    /// <summary>A hull worked out already for the mesh it takes its shape from.</summary>
    internal void Ready(CollisionGeometry geometry) => _geometry = geometry;
    internal CollisionGeometry? Geometry()
    {
        if (!UsesMesh || SourceMesh() is not { } mesh) return _geometry=null;
        int limit=Shape==ColliderShape.ConvexHull || MeshOnDynamicBody ? Math.Clamp(HullVertexLimit,4,256) : 0;
        if (_geometry==null || !_geometry.Matches(mesh,limit)) _geometry=new CollisionGeometry(mesh,limit);
        return _geometry;
    }

    /// <summary>The rotation that turns a shape standing along Y to stand along <see cref="Direction"/>.</summary>
    public Quaternion Orientation => Shape is ColliderShape.Capsule or ColliderShape.Cylinder
        ? Direction switch
        {
            Axis.X => Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -MathF.PI / 2),
            Axis.Z => Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2),
            _ => Quaternion.Identity,
        }
        : Quaternion.Identity;

    /// <summary>Sizes the collider to wrap a mesh's bounds (done when one is added to an object with a MeshRenderer).</summary>
    public void FitTo(BoundingBox bounds)
    {
        // A mesh's own shape lines up with it already.
        if (UsesMesh) { Center = Vector3.Zero; return; }
        var size = bounds.Max - bounds.Min;
        var center = (bounds.Min + bounds.Max) / 2;
        switch (Shape)
        {
            case ColliderShape.Box:
                // Flat meshes (planes, quads) get a slab under their surface, so fast objects don't slip through.
                const float Slab = 0.1f;
                if (size.Y < 1e-3f) { size.Y = Slab; center.Y -= Slab / 2; }
                else if (size.Z < 1e-3f) { size.Z = Slab; center.Z -= Slab / 2; }
                Size = size;
                break;
            case ColliderShape.Sphere:
                Radius = MathF.Max(size.X, MathF.Max(size.Y, size.Z)) / 2;
                break;
            default:
                // Along the longest side.
                Direction = size.X > size.Y && size.X >= size.Z ? Axis.X : size.Z > size.Y && size.Z > size.X ? Axis.Z : Axis.Y;
                var (along, across1, across2) = Direction switch { Axis.X => (size.X, size.Y, size.Z), Axis.Z => (size.Z, size.X, size.Y), _ => (size.Y, size.X, size.Z) };
                Radius = MathF.Max(across1, across2) / 2;
                Height = Shape == ColliderShape.Capsule ? MathF.Max(along, Radius * 2) : along;
                break;
        }
        Center = center;
    }
}

/// <summary>A contact reported to scripts' <c>OnHit(Collision hit)</c>.</summary>
/// <param name="Other">The object hit.</param>
/// <param name="Point">Where they touch, in the world.</param>
/// <param name="Normal">Points from the other object towards this one.</param>
/// <param name="Speed">How fast they came together (metres per second).</param>
public readonly record struct Collision(Entity Other, Vector3 Point, Vector3 Normal, float Speed);

/// <summary>A ray's hit from <see cref="Physics.Raycast(Vector3, Vector3, out RayHit, float, bool)"/>.</summary>
public readonly record struct RayHit(Entity Entity, Vector3 Point, Vector3 Normal, float Distance);

/// <summary>A project's physics settings, saved in ProjectSettings/Physics.json.</summary>
public sealed class PhysicsSettings
{
    public const string File = "ProjectSettings/Physics.json";

    /// <summary>Metres per second squared.</summary>
    public Vector3 Gravity { get; set; } = new(0, -9.81f, 0);

    /// <summary>Physics steps per second. Higher is more accurate and slower.</summary>
    public int StepsPerSecond { get; set; } = 60;

    /// <summary>How many steps one frame may run to catch up after a slow frame (more avoids slow motion, but can snowball).</summary>
    public int MaxStepsPerFrame { get; set; } = 4;

    /// <summary>Solver passes per step. Higher makes stacks steadier.</summary>
    public int SolverIterations { get; set; } = 8;

    /// <summary>The names of layers 1 to 31, saved as <c>{ "1": "Player", "2": "Enemy" }</c>. Layer 0 is always "Default".</summary>
    [Hide] public SortedDictionary<int, string> LayerNames { get; set; } = [];

    /// <summary>The pairs of layers that pass through each other, saved as <c>[[1, 2]]</c> (a pair may name one layer twice: its objects ignore each other). Every other pair collides.</summary>
    [Hide] public List<int[]> NoCollision { get; set; } = [];

    /// <summary>Whether objects on these two layers collide (and report touches and trigger overlaps).</summary>
    public bool Collides(int a, int b)
    {
        (a, b) = (Math.Min(a, b), Math.Max(a, b));
        return !NoCollision.Any(p => p is [var x, var y] && Math.Min(x, y) == a && Math.Max(x, y) == b);
    }

    /// <summary>Makes two layers collide or pass through each other.</summary>
    public void SetCollides(int a, int b, bool collides)
    {
        (a, b) = (Math.Clamp(Math.Min(a, b), 0, Layers.Count - 1), Math.Clamp(Math.Max(a, b), 0, Layers.Count - 1));
        NoCollision.RemoveAll(p => p is [var x, var y] && Math.Min(x, y) == a && Math.Max(x, y) == b);
        if (!collides) NoCollision.Add([a, b]);
        NoCollision.Sort((p, q) => p[0] != q[0] ? p[0].CompareTo(q[0]) : p[1].CompareTo(q[1])); // a stable file, so it merges and diffs
    }

    /// <summary>For each layer, the layers it collides with, one bit each.</summary>
    public uint[] CollisionMasks()
    {
        var masks = new uint[Layers.Count];
        for (var a = 0; a < Layers.Count; a++)
            for (var b = 0; b < Layers.Count; b++)
                if (Collides(a, b)) masks[a] |= 1u << b;
        return masks;
    }

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, IncludeFields = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static PhysicsSettings Load(string? projectRoot)
    {
        if (projectRoot is null) return new PhysicsSettings();
        var path = Path.Combine(projectRoot, File);
        try
        {
            return System.IO.File.Exists(path) ? JsonSerializer.Deserialize<PhysicsSettings>(System.IO.File.ReadAllText(path), Json) ?? new() : new();
        }
        catch (Exception e) when (e is JsonException or IOException)
        {
            Core.Log.Warning($"Couldn't read {File} ({e.Message}); using the default physics settings.");
            return new PhysicsSettings();
        }
    }

    public void Save(string projectRoot)
    {
        var path = Path.Combine(projectRoot, File);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        System.IO.File.WriteAllText(path, ToJson());
    }

    public string ToJson() => JsonSerializer.Serialize(this, Json) + "\n";

    public PhysicsSettings Clone() => JsonSerializer.Deserialize<PhysicsSettings>(ToJson(), Json)!;
}
