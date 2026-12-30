using System.Numerics;
using System.Runtime.CompilerServices;
using Geewiz.Core;
using JoltPhysicsSharp;

namespace Geewiz;

/// <summary>
/// Runs a scene's physics with Jolt. Objects with colliders become static bodies; with a Rigidbody
/// too, dynamic (or kinematic) ones. Every frame the world catches up with the scene: new, removed and
/// changed objects are rebuilt, and objects a script moved are moved in the simulation. After stepping,
/// moving bodies write their positions back to their transforms, and contacts and trigger overlaps are
/// reported to scripts.
/// </summary>
public sealed partial class PhysicsWorld : IDisposable
{
    readonly Scene _scene;
    internal Scene Scene => _scene;
    readonly PhysicsSettings _settings;
    readonly uint[] _layerMasks;   // for each layer, the layers it collides with
    readonly PhysicsSystem _system;
    readonly BodyInterface _bodies;
    readonly ObjectLayerPairFilterTable _pairFilter;
    readonly BroadPhaseLayerInterfaceTable _broadPhase;
    readonly ObjectVsBroadPhaseLayerFilterTable _objectVsBroadPhase;
    float _accumulator;
    bool _disposed;

    /// <summary>What an object's physical setup is made of; when it changes, the object is rebuilt.</summary>
    internal sealed record Signature(string Kind, float Mass, bool FreezeRotation, Vector3 Scale, string Shapes);

    internal enum Mobility { None, Static, Kinematic, Dynamic }

    internal sealed class Item(Entity entity, int order)
    {
        public readonly Entity Entity = entity;
        /// <summary>When the object joined, so contacts are reported in the same order every run.</summary>
        public readonly int Order = order;
        public Signature? Signature;
        public Body? Body;
        /// <summary>For a terrain: the heightfield tiles that exist now, by chunk (a terrain has no single body).</summary>
        public Dictionary<(int X, int Z), TerrainTile>? Tiles;
        /// <summary>For a layer of painted things: those that have a body now, by body (see <see cref="StreamPainted"/>).</summary>
        public Dictionary<uint, PaintedThing>? Painted;
        public Mobility Mobility;
        /// <summary>Shapes made for this body; let go of when it goes.</summary>
        public readonly List<Shape> Shapes = [];
        public bool IsTrigger;
        public float Friction, Bounciness;
        /// <summary>The transform as this world last wrote or read it, to notice scripts moving the object.</summary>
        public Vector3 SeenPosition, SeenRotation;
        public Matrix4x4 SeenParent;   // (where what it is part of was)
        public Rigidbody? Rigidbody;
        public bool Kinematic;
        /// <summary>A Rigidbody with no colliders: moved by gravity and velocity only, touching nothing.</summary>
        public bool Ghost;
        public Vector3 GhostVelocity;
        /// <summary>What was last handed to the simulation, so it is set again only when it changes.</summary>
        public int Layer;
        public float AppliedDrag = float.NaN, AppliedAngularDrag = float.NaN, AppliedGravity = float.NaN;
        /// <summary>A kinematic body that was given a velocity to arrive somewhere, which must be stopped when it stops being moved.</summary>
        public bool Gliding;
        /// <summary>One of a ragdoll's parts, known to queries (rays, sweeps, overlaps) as that character, but not to contact events.</summary>
        public bool IsRagdoll;

        public bool Moves => Mobility is Mobility.Dynamic or Mobility.Kinematic;
        public bool HasBody => Body is not null;
    }

    readonly Dictionary<Entity, Item> _items = [];
    readonly Dictionary<uint, Item> _byBody = [];
    int _itemCounter;

    // Contacts the simulation reported during a step (from its worker threads), turned into hits and trigger events after it.
    readonly record struct ContactEvent(bool Added, Item A, Item B, Vector3 Point, Vector3 Normal, float Speed, bool Trigger, Vector3 MotionA = default, Vector3 MotionB = default);
    readonly List<ContactEvent> _events = [];
    readonly object _eventLock = new();
    // Touching pairs and how many contact points join them. A pair ends a few steps after the last point goes
    // (so a settling object's tiny hops don't count as new hits).
    readonly Dictionary<(Entity, Entity), int> _contactCounts = [];
    readonly Dictionary<(Entity, Entity), int> _ending = [];
    readonly Dictionary<(Entity, Entity), int> _overlapCounts = [];
    int _stepIndex;
    const int GraceSteps = 6;

    public PhysicsWorld(Scene scene, PhysicsSettings? settings = null)
    {
        JoltEngine.EnsureStarted();
        _scene = scene;
        _settings = (settings ?? Physics.Settings).Clone();
        Gravity = _settings.Gravity;
        // A scene standing on a planet may take that planet's pull instead of the project's.
        if (scene.Universe is { UseUniverse: true, PlanetGravity: true, Mode: UniverseAnchorMode.Surface } && UniverseSky.AnchorBody(scene).SurfaceGravity is > 0 and var pull)
            Gravity = new Vector3(0, -(float)pull, 0);
        _layerMasks = _settings.CollisionMasks();

        // Object layer = the object's layer × 2 + 1 when it can move; static things on the same layer sit apart, so they never test each other.
        _pairFilter = new ObjectLayerPairFilterTable(LayerSlots + 1);
        _broadPhase = new BroadPhaseLayerInterfaceTable(LayerSlots + 1, 2);
        for (var layer = 0; layer < Layers.Count; layer++)
        {
            _broadPhase.MapObjectToBroadPhaseLayer(new ObjectLayer((uint)(layer * 2)), new BroadPhaseLayer(0));
            _broadPhase.MapObjectToBroadPhaseLayer(new ObjectLayer((uint)(layer * 2 + 1)), new BroadPhaseLayer(1));
            for (var other = layer; other < Layers.Count; other++)
            {
                if ((_layerMasks[layer] & (1u << other)) == 0) continue;
                _pairFilter.EnableCollision(new ObjectLayer((uint)(layer * 2 + 1)), new ObjectLayer((uint)(other * 2 + 1)));
                _pairFilter.EnableCollision(new ObjectLayer((uint)(layer * 2)), new ObjectLayer((uint)(other * 2 + 1)));
                _pairFilter.EnableCollision(new ObjectLayer((uint)(layer * 2 + 1)), new ObjectLayer((uint)(other * 2)));
            }
        }
        _broadPhase.MapObjectToBroadPhaseLayer(new ObjectLayer(AnchorLayer), new BroadPhaseLayer(0));
        _objectVsBroadPhase = new ObjectVsBroadPhaseLayerFilterTable(_broadPhase, 2, _pairFilter, LayerSlots + 1);

        // The bindings keep some state shared between worlds, so worlds are made, stepped and let go of one at a time.
        lock (JoltEngine.Gate)
        {
            _system = new PhysicsSystem(new PhysicsSystemSettings
            {
                MaxBodies = 65536,
                MaxBodyPairs = 65536,
                MaxContactConstraints = 20480,
                NumBodyMutexes = 0,
                ObjectLayerPairFilter = _pairFilter,
                BroadPhaseLayerInterface = _broadPhase,
                ObjectVsBroadPhaseLayerFilter = _objectVsBroadPhase,
            });
            var tuning = _system.Settings;
            tuning.NumVelocitySteps = (uint)Math.Clamp(_settings.SolverIterations + 2, 2, 66);
            tuning.NumPositionSteps = 2;
            _system.Settings = tuning;
            _system.Gravity = Gravity;
            _bodies = _system.BodyInterface;
            _system.OnContactAdded += OnContactAdded;
            _system.OnContactRemoved += OnContactRemoved;
            _system.OnContactValidate += OnContactValidate;
        }
    }

    const int LayerSlots = Layers.Count * 2;
    const uint AnchorLayer = LayerSlots;

    Vector3 _gravity;

    public Vector3 Gravity
    {
        get => _gravity;
        set
        {
            _gravity = value;
            if (_system is not null && !_disposed) _system.Gravity = value;
        }
    }

    public float StepSeconds => Slowness / Math.Clamp(_settings.StepsPerSecond, 10, 1000);

    /// <summary>In slow motion the steps get shorter by as much, down to a tenth, so things move as smoothly as at full speed instead of in jerks.</summary>
    internal float Slowness { get => _slowness; set => _slowness = Math.Clamp(value, 0.1f, 1); }
    float _slowness = 1;

    /// <summary>
    /// Advances by <paramref name="seconds"/> in fixed steps (at most <see cref="PhysicsSettings.MaxStepsPerFrame"/>);
    /// <paramref name="beforeStep"/> runs before each (scripts' FixedUpdate).
    /// </summary>
    public int Advance(float seconds, Action? beforeStep = null)
    {
        _accumulator = MathF.Min(_accumulator + seconds, StepSeconds * Math.Max(1, _settings.MaxStepsPerFrame));
        var steps = 0;
        while (_accumulator >= StepSeconds - 1e-6f)
        {
            _accumulator -= StepSeconds;
            beforeStep?.Invoke();
            Step(StepSeconds);
            steps++;
        }
        return steps;
    }

    /// <summary>One physics step: sync from the scene, simulate, write back, report contacts.</summary>
    public void Step(float dt)
    {
        using (Profiler.Scope("Physics: Sync Scene")) SyncFromScene(dt);
        using (Profiler.Scope("Physics: Terrain Tiles")) StreamTerrain();
        using (Profiler.Scope("Physics: Painted Things")) StreamPainted();
        using (Profiler.Scope("Physics: Joints")) SyncJoints();
        using (Profiler.Scope("Physics: Forces")) ApplyForcesAndGravity(dt);
        using (Profiler.Scope("Physics: Ragdolls")) DriveRagdolls(dt);
        lock (_eventLock) _events.Clear();
        PhysicsUpdateError problem;
        using (Profiler.Scope("Physics: Simulate")) lock (JoltEngine.Gate) problem = _system.Update(dt, 1, JoltEngine.Jobs);
        _gonePainted.Clear();
        if (problem != PhysicsUpdateError.None && _warnedUpdate.Add(problem)) Log.Warning($"Physics ran out of room ({problem}): too many bodies touching at once.");
        using (Profiler.Scope("Physics: Breaks")) CheckBreaks(dt);
        using (Profiler.Scope("Physics: Write Back")) WriteBack(dt);
        using (Profiler.Scope("Physics: Events")) ReportContacts();
        Profiler.Add("Physics Steps");
        Profiler.Counter("Physics Bodies", _byBody.Count);
    }

    readonly HashSet<PhysicsUpdateError> _warnedUpdate = [];

    // ---------------------------------------------------------------- scene → simulation

    void SyncFromScene(float dt)
    {
        var alive = new HashSet<Entity>();
        foreach (var entity in _scene.All())
        {
            var signature = SignatureOf(entity);
            if (signature is null) continue;
            alive.Add(entity);
            if (!_items.TryGetValue(entity, out var item)) _items[entity] = item = new Item(entity, _itemCounter++);
            if (item.Signature != signature) Rebuild(item, signature);
            else FollowTransform(item, dt);
        }
        foreach (var gone in _items.Keys.Where(e => !alive.Contains(e)).ToList())
        {
            Remove(_items[gone]);
            _items.Remove(gone);
        }
    }

    static Signature? SignatureOf(Entity entity)
    {
        // Most objects of a scene aren't solid: past them quickly.
        var solid = false;
        var components = entity.Components;
        for (var i = 0; i < components.Count && !solid; i++) solid = components[i] is Collider or Rigidbody or Tilemap or BrokenRemains or Road or Terrain;
        if (!solid) return null;
        if (!entity.IsActiveInHierarchy()) return null;
        if (entity.Get<BrokenRemains>() is { } remains)
            return remains.Pieces.Count == 0 ? null : new Signature(entity.Get<Rigidbody>() is null ? "static" : "dynamic", entity.Get<Rigidbody>()?.Mass ?? 0, false, Vector3.One, $"remains{remains.Revision}");
        var colliders = entity.Components.OfType<Collider>().Where(c => c.Enabled && (!c.UsesMesh || c.Geometry() is { Valid:true })).ToList();
        var body = entity.Get<Rigidbody>() is { Enabled: true } r ? r : null;
        if (colliders.Count == 0 && body is null)
        {
            // A tilemap's solid cells: rebuilt when one is painted or dug away.
            if (entity.Get<Tilemap>() is { Enabled: true, Solid: not TileSolid.No } tiles)
            {
                if (tiles.SolidBoxes().Count == 0) return null;
                Matrix4x4.Decompose(entity.Transform.WorldMatrix(), out var tileScale, out _, out _);
                return new Signature("tiles", 0, false, Vector3.Abs(tileScale), $"tiles{tiles.Revision}/{tiles.Friction}{entity.Transform.WorldPosition()}{entity.Transform.WorldRotation()}");
            }
            // A road's bridges are solid: rebuilt when the road is.
            if (entity.Get<Road>() is { Enabled: true } road && road.DeckTriangles.Indices.Length > 0)
                return new Signature("deck", 0, false, Vector3.One, $"deck{road.Revision}");
            // Terrain is solid ground: rebuilt when its shape changes.
            if (entity.Get<Terrain>() is not { Enabled: true, Collide: true } terrain) return null;
            Matrix4x4.Decompose(entity.Transform.WorldMatrix(), out var terrainScale, out var terrainRotation, out var terrainPosition);
            return new Signature("terrain", 0, false, new Vector3(MathF.Abs(terrainScale.X), MathF.Abs(terrainScale.Y), MathF.Abs(terrainScale.Z)),
                $"terrain{terrain.Size}{terrain.Resolution}{terrainPosition}{terrainRotation}");
        }

        var kind = body is null ? "static" : colliders.Count == 0 ? "ghost" : body.IsKinematic ? "kinematic" : "dynamic";
        var shapes = colliders.Count == 1 ? colliders[0].Described() : string.Join(";", colliders.Select(c => c.Described()));
        Matrix4x4.Decompose(entity.Transform.WorldMatrix(), out var scale, out _, out _);
        scale = new Vector3(MathF.Round(MathF.Abs(scale.X), 4), MathF.Round(MathF.Abs(scale.Y), 4), MathF.Round(MathF.Abs(scale.Z), 4));
        return new Signature(kind, body?.Mass ?? 0, body?.FreezeRotation ?? false, scale, body is { Flat: true } ? shapes + "|flat" : shapes);
    }

    static uint ObjectLayerOf(int layer, bool moves) => (uint)(Math.Clamp(layer, 0, Layers.Count - 1) * 2 + (moves ? 1 : 0));

    void Rebuild(Item item, Signature signature)
    {
        // Keep the motion of a body being rebuilt (e.g. its collider was resized mid-game).
        var (linear, angular) = item.Body is { } old && item.Mobility == Mobility.Dynamic ? (old.GetLinearVelocity(), old.GetAngularVelocity())
            : item.Ghost ? (item.GhostVelocity, Vector3.Zero) : (Vector3.Zero, Vector3.Zero);
        if (item.Signature is null && item.Entity.Get<Rigidbody>() is { } fresh)
            (linear, angular) = (fresh.Velocity, fresh.AngularVelocity); // velocity a script set before physics saw it

        Remove(item);
        item.Signature = signature;
        var entity = item.Entity;
        var colliders = entity.Components.OfType<Collider>().Where(c => c.Enabled && (!c.UsesMesh || c.Geometry() is { Valid:true })).ToList();
        item.Rigidbody = entity.Get<Rigidbody>() is { Enabled: true } r ? r : null;
        item.Kinematic = signature.Kind == "kinematic";
        item.Ghost = signature.Kind == "ghost";
        item.IsTrigger = colliders.Any(c => c.IsTrigger);
        item.Friction = colliders.Count == 0 ? 0.5f : colliders.Average(c => c.Friction);
        item.Bounciness = colliders.Count == 0 ? 0 : colliders.Max(c => c.Bounciness);
        item.SeenPosition = entity.Transform.Position;
        item.SeenRotation = entity.Transform.Rotation;
        item.SeenParent = entity.Parent?.Transform.WorldMatrix() ?? default;
        item.Layer = entity.Layer;
        if (item.Rigidbody is { } rb) rb.World = this;

        if (item.Ghost)
        {
            item.GhostVelocity = linear;
            return;
        }

        var scale = signature.Scale;
        var position = entity.Transform.WorldPosition();
        var rotation = entity.Transform.WorldRotation();
        var mass = MathF.Max(item.Rigidbody?.Mass ?? 1, 1e-3f);
        if (signature.Kind == "deck")
        {
            var (vertices, indices) = entity.Get<Road>()!.DeckTriangles;
            var triangles = new IndexedTriangle[indices.Length / 3];
            for (var i = 0; i < triangles.Length; i++) triangles[i] = new IndexedTriangle(indices[i * 3], indices[i * 3 + 1], indices[i * 3 + 2]);
            using var mesh = new MeshShapeSettings(vertices, triangles);
            var surface = mesh.Create();
            item.Shapes.Add(surface);
            item.Friction = 0.7f;
            item.Mobility = Mobility.Static;
            // The triangles are in the world already.
            using var made = new BodyCreationSettings(surface, Vector3.Zero, Quaternion.Identity, MotionType.Static, new ObjectLayer(ObjectLayerOf(entity.Layer, false))) { Friction = item.Friction };
            var solid = _bodies.CreateBody(made);
            _bodies.AddBody(solid.ID, Activation.DontActivate);
            item.Body = solid;
            _byBody[solid.ID.ID] = item;
            return;
        }
        if (signature.Kind == "tiles")
        {
            var map = entity.Get<Tilemap>()!;
            const float Deep = 1;                      // how far the tiles reach towards the camera and away from it, together
            using var together = new StaticCompoundShapeSettings();
            var boxes = map.SolidBoxes();
            Shape? only = null;
            foreach (var (min, max) in boxes)
            {
                var half = Vector2.Max((max - min) / 2 * new Vector2(scale.X, scale.Y), new(2e-3f));
                var block = new BoxShape(new Vector3(half, Deep / 2), MathF.Min(.01f, MathF.Min(half.X, half.Y) / 2));
                item.Shapes.Add(block);
                var middle = new Vector3((min + max) / 2 * new Vector2(scale.X, scale.Y), 0);
                if (boxes.Count == 1) item.Shapes.Add(only = new RotatedTranslatedShape(middle, Quaternion.Identity, block));
                else together.AddShape(middle, Quaternion.Identity, block, 0);
            }
            if (only is null) item.Shapes.Add(only = together.Create());
            item.Friction = map.Friction;
            item.Mobility = Mobility.Static;
            using var set = new BodyCreationSettings(only, position, rotation, MotionType.Static, new ObjectLayer(ObjectLayerOf(entity.Layer, false))) { Friction = item.Friction };
            var level = _bodies.CreateBody(set);
            _bodies.AddBody(level.ID, Activation.DontActivate);
            item.Body = level;
            _byBody[level.ID.ID] = item;
            return;
        }
        if (signature.Kind == "terrain")
        {
            // The ground is a heightfield per chunk, made as things come near (see StreamTerrain); none exist yet.
            item.Friction = 0.7f;
            item.Mobility = Mobility.Static;
            item.Tiles = [];
            return;
        }

        var broken = entity.Get<BrokenRemains>();
        if (broken is not null) (item.Friction, item.Bounciness) = (broken.Kind.Friction, broken.Kind.Bounciness);
        var shape = broken is not null ? BuildRemains(item, broken) : BuildShape(item, colliders, scale);

        // A trigger that never moves still has to find the static things it overlaps, which only a (kinematic) sensor does.
        var isStatic = signature.Kind == "static";
        var sensor = item.IsTrigger;
        var motion = isStatic && !sensor ? MotionType.Static : isStatic || item.Kinematic ? MotionType.Kinematic : MotionType.Dynamic;
        item.Mobility = motion switch { MotionType.Static => Mobility.Static, MotionType.Kinematic => Mobility.Kinematic, _ => Mobility.Dynamic };

        using var settings = new BodyCreationSettings(shape, position, rotation, motion, new ObjectLayer(ObjectLayerOf(entity.Layer, motion != MotionType.Static)))
        {
            Friction = item.Friction,
            Restitution = item.Bounciness,
            IsSensor = sensor,
            CollideKinematicVsNonDynamic = sensor,
            AllowSleeping = !sensor,
            LinearVelocity = motion == MotionType.Dynamic ? linear : Vector3.Zero,
            AngularVelocity = motion == MotionType.Dynamic && !signature.FreezeRotation ? angular : Vector3.Zero,
        };
        if (motion == MotionType.Dynamic)
        {
            settings.OverrideMassProperties = OverrideMassProperties.CalculateInertia;
            settings.MassPropertiesOverride = new MassProperties { Mass = mass };
            if (item.Rigidbody is { Flat: true }) settings.AllowedDOFs = AllowedDOFs.TranslationX | AllowedDOFs.TranslationY | (signature.FreezeRotation ? 0 : AllowedDOFs.RotationZ);
            else if (signature.FreezeRotation) settings.AllowedDOFs = AllowedDOFs.TranslationX | AllowedDOFs.TranslationY | AllowedDOFs.TranslationZ;
            settings.MaxLinearVelocity = 500;
        }

        var body = _bodies.CreateBody(settings);
        _bodies.AddBody(body.ID, motion == MotionType.Dynamic ? Activation.Activate : Activation.DontActivate);
        item.Body = body;
        _byBody[body.ID.ID] = item;
    }

    /// <summary>The body's shape: one collider, or all of them together, each placed where it sits on the object.</summary>
    Shape BuildShape(Item item, List<Collider> colliders, Vector3 scale)
    {
        Shape Placed(Collider collider)
        {
            var shape = Primitive(collider, scale);
            item.Shapes.Add(shape);
            var offset = collider.Center * scale;
            if (offset == Vector3.Zero && collider.Orientation == Quaternion.Identity) return shape;
            var wrapped = new RotatedTranslatedShape(offset, collider.Orientation, shape);
            item.Shapes.Add(wrapped);
            return wrapped;
        }

        if (colliders.Count == 1) return Placed(colliders[0]);
        using var compound = new StaticCompoundShapeSettings();
        foreach (var collider in colliders)
        {
            var shape = Primitive(collider, scale);
            item.Shapes.Add(shape);
            var offset = collider.Center * scale;
            var orientation = collider.Orientation;
            compound.AddShape(offset, orientation, shape, 0);
        }
        var made = compound.Create();
        item.Shapes.Add(made);
        return made;
    }

    readonly Dictionary<CollisionGeometry, Shape> _pieceHulls = [];

    /// <summary>What is left of something broken: the hulls of the pieces that still hold, each made once however often the rest changes.</summary>
    Shape BuildRemains(Item item, BrokenRemains remains)
    {
        using var compound = new StaticCompoundShapeSettings();
        foreach (var piece in remains.Pieces)
        {
            var hull = piece.Cut.Hull;
            if (!hull.Valid) continue;
            if (!_pieceHulls.TryGetValue(hull, out var shape)) _pieceHulls[hull] = shape = hull.Create(Vector3.One);
            compound.AddShape(piece.Cut.Centre, Quaternion.Identity, shape, 0);
        }
        var made = compound.Create();
        item.Shapes.Add(made);
        return made;
    }

    static Shape Primitive(Collider c, Vector3 scale)
    {
        const float Min = 2e-3f;
        var (along, across) = AxisScales(c, scale);
        switch (c.Shape)
        {
            case ColliderShape.Mesh:
            case ColliderShape.ConvexHull:
                return c.Geometry()!.Create(scale);
            case ColliderShape.Box:
            {
                var half = new Vector3(MathF.Max(Min, c.Size.X * scale.X) / 2, MathF.Max(Min, c.Size.Y * scale.Y) / 2, MathF.Max(Min, c.Size.Z * scale.Z) / 2);
                return new BoxShape(half, MathF.Min(0.05f, MathF.Min(half.X, MathF.Min(half.Y, half.Z))));
            }
            case ColliderShape.Sphere:
                return new SphereShape(MathF.Max(Min, c.Radius * MaxOf(scale)));
            case ColliderShape.Capsule:
            {
                var radius = MathF.Max(Min, c.Radius * across);
                return new CapsuleShape(MathF.Max(Min, (c.Height * along - 2 * radius) / 2), radius);
            }
            default:
            {
                var radius = MathF.Max(Min, c.Radius * across);
                var half = MathF.Max(Min, c.Height * along / 2);
                using var settings = new CylinderShapeSettings(half, radius, MathF.Min(0.05f, MathF.Min(half, radius)));
                return settings.Create();
            }
        }
    }

    static float MaxOf(Vector3 v) => MathF.Max(v.X, MathF.Max(v.Y, v.Z));

    /// <summary>For capsules and cylinders: the object's scale along the shape's axis, and the larger across it.</summary>
    static (float Along, float Across) AxisScales(Collider c, Vector3 scale) => c.Direction switch
    {
        Axis.X => (scale.X, MathF.Max(scale.Y, scale.Z)),
        Axis.Z => (scale.Z, MathF.Max(scale.X, scale.Y)),
        _ => (scale.Y, MathF.Max(scale.X, scale.Z)),
    };

    void Remove(Item item)
    {
        ClearTiles(item);
        if (item.Body is { } body)
        {
            var id = body.ID;
            DetachJoints(item); // a constraint can't outlive the bodies it holds
            if (item.Mobility == Mobility.Dynamic) item.Rigidbody?.Remember(body.GetLinearVelocity(), body.GetAngularVelocity());
            _byBody.Remove(id.ID);
            _bodies.RemoveBody(id);
            _bodies.DestroyBody(id);
        }
        foreach (var shape in item.Shapes) shape.Dispose();
        item.Shapes.Clear();
        if (item.Ghost) item.Rigidbody?.Remember(item.GhostVelocity, Vector3.Zero);
        if (item.Rigidbody is { } rb && ReferenceEquals(rb.World, this)) rb.World = null;
        item.Body = null;
        item.Mobility = Mobility.None;
        item.Gliding = false;
        item.Signature = null;
        item.AppliedDrag = item.AppliedAngularDrag = item.AppliedGravity = float.NaN;
    }

    /// <summary>Objects moved by scripts or the Inspector follow in the simulation; kinematic ones glide there so they push others.</summary>
    void FollowTransform(Item item, float dt)
    {
        var transform = item.Entity.Transform;
        var moved = transform.Position != item.SeenPosition || transform.Rotation != item.SeenRotation;
        // Carried along by what it is part of. (What the simulation moves goes its own way.)
        if (item.Mobility != Mobility.Dynamic && item.Entity.Parent is { } parent && parent.Transform.WorldMatrix() is var carried && carried != item.SeenParent) (item.SeenParent, moved) = (carried, true);
        if (item.Body is not { } body)
        {
            if (moved) (item.SeenPosition, item.SeenRotation) = (transform.Position, transform.Rotation);
            return;
        }
        // A bridge's body is already in the world: when its road moves it is made again, not moved.
        if (item.Signature?.Kind == "deck") return;
        if (item.Entity.Layer != item.Layer)
        {
            item.Layer = item.Entity.Layer;
            _bodies.SetObjectLayer(body.ID, new ObjectLayer(ObjectLayerOf(item.Layer, item.Mobility != Mobility.Static)));
        }
        if (!moved && !item.Gliding) return;

        var rotation = transform.WorldRotation();
        var target = transform.WorldPosition();
        item.SeenPosition = transform.Position;
        item.SeenRotation = transform.Rotation;
        var id = body.ID;

        switch (item.Mobility)
        {
            case Mobility.Static:
                _bodies.SetPositionAndRotation(id, target, rotation, Activation.DontActivate);
                break;
            case Mobility.Kinematic:
                // Arrives at the target this step, so contacts push dynamic bodies along.
                if (moved)
                {
                    _bodies.MoveKinematic(id, target, rotation, dt);
                    item.Gliding = true;
                }
                else
                {
                    _bodies.SetLinearAndAngularVelocity(id, Vector3.Zero, Vector3.Zero);
                    item.Gliding = false;
                }
                break;
            default:
                _bodies.SetPositionAndRotation(id, target, rotation, Activation.Activate);
                break;
        }
    }

    void ApplyForcesAndGravity(float dt)
    {
        foreach (var item in _items.Values)
        {
            if (item.Rigidbody is not { } rb || item.Kinematic) continue;
            var (force, torque) = rb.TakeForces();
            if (item.Ghost)
            {
                var keep = MathF.Pow(1 - Math.Clamp(rb.Drag, 0, 1), dt);
                item.GhostVelocity = (item.GhostVelocity + (rb.UseGravity ? Gravity * dt : Vector3.Zero) + force / MathF.Max(rb.Mass, 1e-4f) * dt) * keep;
                continue;
            }
            if (item.Body is not { } body || item.Mobility != Mobility.Dynamic) continue;

            // Gravity is the simulation's; drag becomes damping (velocity ×(1 − drag) every second).
            var id = body.ID;
            var gravity = rb.UseGravity ? 1f : 0f;
            if (gravity != item.AppliedGravity) { _bodies.SetGravityFactor(id, gravity); item.AppliedGravity = gravity; }
            if (rb.Drag != item.AppliedDrag || rb.AngularDrag != item.AppliedAngularDrag)
            {
                var motion = body.MotionProperties;
                motion.LinearDamping = Damping(rb.Drag);
                motion.AngularDamping = Damping(rb.AngularDrag);
                item.AppliedDrag = rb.Drag;
                item.AppliedAngularDrag = rb.AngularDrag;
            }
            if (force != Vector3.Zero) _bodies.AddForce(id, force);
            if (torque != Vector3.Zero && !rb.FreezeRotation) _bodies.AddTorque(id, torque);
        }
    }

    /// <summary>The damping that leaves (1 − drag) of the speed after a second.</summary>
    static float Damping(float drag) => -MathF.Log(1 - Math.Clamp(drag, 0, 0.999999f));

    // ---------------------------------------------------------------- simulation → scene

    void WriteBack(float dt)
    {
        foreach (var item in _items.Values)
        {
            var transform = item.Entity.Transform;
            if (item.Ghost)
            {
                transform.SetWorldPosition(transform.WorldPosition() + item.GhostVelocity * dt);
            }
            else if (item.Body is { } body && item.Mobility == Mobility.Dynamic)
            {
                if (!body.IsActive) continue;
                var rotation = body.Rotation;
                transform.SetWorldRotation(rotation);
                transform.SetWorldPosition(body.Position);
            }
            else continue;
            item.SeenPosition = transform.Position;
            item.SeenRotation = transform.Rotation;
        }
    }

    internal (Vector3 Linear, Vector3 Angular) GetVelocity(Rigidbody rigidbody)
    {
        var item = ItemOf(rigidbody);
        if (item?.Body is { } body && item.Mobility == Mobility.Dynamic) return (body.GetLinearVelocity(), body.GetAngularVelocity());
        if (item is { Ghost: true }) return (item.GhostVelocity, Vector3.Zero);
        return (Vector3.Zero, Vector3.Zero);
    }

    /// <summary>Where a body's weight is balanced, in the world (a body's shape decides it), or null if it isn't simulated.</summary>
    internal Vector3? CenterOfMass(Rigidbody rigidbody)
    {
        var item = ItemOf(rigidbody);
        return item?.Body is { } body && item.Mobility == Mobility.Dynamic ? body.CenterOfMassPosition : null;
    }

    internal void SetVelocity(Rigidbody rigidbody, Vector3? linear, Vector3? angular)
    {
        var item = ItemOf(rigidbody);
        if (item?.Body is { } body && item.Mobility == Mobility.Dynamic)
        {
            if (linear is { } l) _bodies.SetLinearVelocity(body.ID, l);
            if (angular is { } a && !rigidbody.FreezeRotation) _bodies.SetAngularVelocity(body.ID, a);
            _bodies.ActivateBody(body.ID);
        }
        else if (item is { Ghost: true } && linear is { } l) item.GhostVelocity = l;
    }

    Item? ItemOf(Rigidbody rigidbody) => rigidbody.Entity is { } e && _items.TryGetValue(e, out var item) ? item : null;

    // ---------------------------------------------------------------- contacts

    /// <summary>The layers an object on <paramref name="layer"/> collides with, as a query mask (a character sweeps only against these).</summary>
    internal int CollidesWith(int layer) => (int)_layerMasks[Math.Clamp(layer, 0, Layers.Count - 1)];

    internal Item? Lookup(BodyID id) => _byBody.GetValueOrDefault(id.ID);

    /// <summary>Lets the simulation skip a pair: objects that are told to ignore each other, and the ends of a joint that doesn't let them collide.</summary>
    ValidateResult OnContactValidate(PhysicsSystem system, in Body a, in Body b, RVector3 baseOffset, in CollideShapeResult result)
    {
        // A ragdoll does not bump the object it is the body of (a capsule it came with).
        if (_ragdollBodies.Count > 0 && (_ragdollBodies.ContainsKey(a.ID.ID) || _ragdollBodies.ContainsKey(b.ID.ID))
            && Lookup(a.ID) is { } one && Lookup(b.ID) is { } other && ReferenceEquals(one.Entity, other.Entity))
            return ValidateResult.RejectAllContactsForThisBodyPair;
        if (_noCollide.Count == 0 && _ignored.Count == 0) return ValidateResult.AcceptAllContactsForThisBodyPair;
        if (Lookup(a.ID) is not { } first || Lookup(b.ID) is not { } second) return ValidateResult.AcceptAllContactsForThisBodyPair;
        var pair = Key(first.Entity, second.Entity);
        return _noCollide.Contains(pair) || _ignored.Contains(pair) ? ValidateResult.RejectAllContactsForThisBodyPair : ValidateResult.AcceptAllContactsForThisBodyPair;
    }

    /// <summary>A contact point appeared (called from the simulation's threads).</summary>
    void OnContactAdded(PhysicsSystem system, in Body a, in Body b, in ContactManifold manifold, ref ContactSettings settings)
    {
        var normal = manifold.WorldSpaceNormal; // from the first body towards the second
        var point = manifold.PointCount > 0 ? manifold.GetWorldSpaceContactPointOn1(0) : (a.Position + b.Position) / 2;
        if (_ragdollBodies.Count > 0) RagdollContactAdded(a, b, normal, point);
        if (Lookup(a.ID) is not { } first || Lookup(b.ID) is not { } second || first.IsRagdoll || second.IsRagdoll) return;
        var speed = MathF.Max(0, Vector3.Dot(a.GetPointVelocity(point) - b.GetPointVelocity(point), normal));
        var trigger = first.IsTrigger || second.IsTrigger;
        if (trigger && (first.Painted ?? second.Painted) is not null) return; // painted things come and go with what is near, which a trigger must not notice
        lock (_eventLock) _events.Add(new ContactEvent(true, first, second, point, normal, speed, trigger, a.IsStatic ? default : a.GetLinearVelocity(), b.IsStatic ? default : b.GetLinearVelocity()));
    }

    /// <summary>A contact point went away (called from the simulation's threads).</summary>
    void OnContactRemoved(PhysicsSystem system, ref SubShapeIDPair pair)
    {
        if (_ragdollBodies.Count > 0) RagdollContactRemoved(pair.Body1ID, pair.Body2ID);
        if ((Lookup(pair.Body1ID) ?? _gonePainted.GetValueOrDefault(pair.Body1ID.ID)) is not { } first || (Lookup(pair.Body2ID) ?? _gonePainted.GetValueOrDefault(pair.Body2ID.ID)) is not { } second
            || first.IsRagdoll || second.IsRagdoll) return;
        if ((first.IsTrigger || second.IsTrigger) && (first.Painted ?? second.Painted) is not null) return;
        lock (_eventLock) _events.Add(new ContactEvent(false, first, second, default, default, 0, first.IsTrigger || second.IsTrigger));
    }

    void ReportContacts()
    {
        _stepIndex++;
        List<ContactEvent> events;
        lock (_eventLock)
        {
            events = [.. _events];
            _events.Clear();
        }
        // The simulation's threads report in any order; sorted, scripts hear about contacts the same way every run.
        events.Sort(static (x, y) =>
        {
            var c = Math.Min(x.A.Order, x.B.Order).CompareTo(Math.Min(y.A.Order, y.B.Order));
            if (c != 0) return c;
            c = Math.Max(x.A.Order, x.B.Order).CompareTo(Math.Max(y.A.Order, y.B.Order));
            return c != 0 ? c : y.Added.CompareTo(x.Added); // new points before lost ones
        });

        // Trees that something heavy ran into. (Every contact, not only the first between two objects: all of a painted forest is one object.)
        if (events.Count > 0 && _scene.Active<FellableTrees>().Any())
            foreach (var e in events)
            {
                if (!e.Added || e.Trigger || e.Speed <= 0.5f) continue;
                FellableTrees.Rammed(e.A.Entity, e.B.Entity, e.Point, e.Speed, e.MotionB);
                FellableTrees.Rammed(e.B.Entity, e.A.Entity, e.Point, e.Speed, e.MotionA);
            }

        // And things that break. (Also every contact: what is left of a wall is one object, hit in many places.)
        if (events.Count > 0 && BreakState.Of(_scene).Any)
            foreach (var e in events)
            {
                if (!e.Added || e.Trigger || e.Speed <= 1) continue;
                Breaking.Rammed(e.A.Entity, e.B.Entity, e.Point, -e.Normal, e.Speed, e.MotionA, e.MotionB);
                Breaking.Rammed(e.B.Entity, e.A.Entity, e.Point, e.Normal, e.Speed, e.MotionB, e.MotionA);
            }

        var hits = new List<(Entity Self, Collision Hit)>();
        var entered = new List<(Entity, Entity)>();
        var exited = new List<(Entity, Entity)>();
        foreach (var e in events)
        {
            var (ea, eb) = (e.A.Entity, e.B.Entity);
            var key = Key(ea, eb);
            if (e.Trigger)
            {
                var count = _overlapCounts.GetValueOrDefault(key);
                if (e.Added)
                {
                    _overlapCounts[key] = count + 1;
                    if (count == 0 && !_restingIn.Remove(key)) entered.Add(key);
                }
                else if (count > 0)
                {
                    if (count == 1)
                    {
                        _overlapCounts.Remove(key);
                        if (IsRestingIn(e.A, e.B)) _restingIn[key] = (e.A, e.B, _stepIndex);
                        else exited.Add(key);
                    }
                    else _overlapCounts[key] = count - 1;
                }
                continue;
            }

            var points = _contactCounts.GetValueOrDefault(key);
            if (e.Added)
            {
                _contactCounts[key] = points + 1;
                if (points > 0) continue;
                if (_ending.Remove(key)) continue; // came back within a moment: still the same touch
                // A new contact: tell both sides. The normal each hears points away from the other.
                hits.Add((ea, new Collision(eb, e.Point, -e.Normal, e.Speed)));
                hits.Add((eb, new Collision(ea, e.Point, e.Normal, e.Speed)));
            }
            else if (points > 0)
            {
                if (points == 1)
                {
                    _contactCounts.Remove(key);
                    _ending[key] = _stepIndex;
                }
                else _contactCounts[key] = points - 1;
            }
        }

        // A touch that has been over for a few steps is over; so is one with an object that's gone.
        var ended = _ending.Where(p => _stepIndex - p.Value > GraceSteps || !Known(p.Key.Item1) || !Known(p.Key.Item2))
            .Select(p => p.Key).ToList();
        foreach (var key in ended) _ending.Remove(key);
        foreach (var key in _contactCounts.Keys.Where(k => !Known(k.Item1) || !Known(k.Item2)).ToList())
        {
            _contactCounts.Remove(key);
            ended.Add(key);
        }
        foreach (var key in _overlapCounts.Keys.Where(k => !Known(k.Item1) || !Known(k.Item2)).ToList())
        {
            _overlapCounts.Remove(key);
            exited.Add(key);
        }

        foreach (var (key, (a, b, since)) in _restingIn.ToList())
        {
            if (Known(key.Item1) && Known(key.Item2))
            {
                if (IsRestingIn(a, b)) { _restingIn[key] = (a, b, _stepIndex); continue; }
                if (_stepIndex - since <= 2) continue; // just woken: the simulation says next step whether it is still inside
            }
            _restingIn.Remove(key);
            exited.Add(key);
        }

        CharactersInTriggers(entered, exited);

        foreach (var (self, hit) in hits) ScriptRunner.Send(self, "OnHit", hit);
        foreach (var (a, b) in ended) { ScriptRunner.Send(a, "OnHitEnd", b); ScriptRunner.Send(b, "OnHitEnd", a); }
        foreach (var (a, b) in entered) { ScriptRunner.Send(a, "OnTriggerEnter", b); ScriptRunner.Send(b, "OnTriggerEnter", a); }
        foreach (var (a, b) in exited) { ScriptRunner.Send(a, "OnTriggerExit", b); ScriptRunner.Send(b, "OnTriggerExit", a); }
    }


    /// <summary>What went to sleep inside a trigger: the simulation stops reporting those as touching, but they haven't left.</summary>
    readonly Dictionary<(Entity, Entity), (Item A, Item B, long Since)> _restingIn = [];

    bool IsRestingIn(Item a, Item b)
    {
        if (a.Body is not { } first || b.Body is not { } second) return false;
        bool Asleep(Item item, Body body) => !item.IsTrigger && item.Mobility != Mobility.Static && !_bodies.IsActive(body.ID);
        if (!Asleep(a, first) && !Asleep(b, second)) return false;
        var (x, y) = (first.WorldSpaceBounds, second.WorldSpaceBounds);
        return x.Min.X <= y.Max.X && y.Min.X <= x.Max.X && x.Min.Y <= y.Max.Y && y.Min.Y <= x.Max.Y && x.Min.Z <= y.Max.Z && y.Min.Z <= x.Max.Z;
    }

    static (Entity, Entity) Key(Entity a, Entity b) => RuntimeHelpers.GetHashCode(a) <= RuntimeHelpers.GetHashCode(b) ? (a, b) : (b, a);

    // ---------------------------------------------------------------- queries

    /// <summary>Jolt's results as the engine's: what was hit, when the object is one this world knows, and isn't left out.</summary>
    bool Wanted(BodyID id, bool hitTriggers, Entity? ignore, int layerMask, out Item item)
    {
        item = null!;
        if (Lookup(id) is not { } found) return false;
        if ((!hitTriggers && found.IsTrigger) || ReferenceEquals(found.Entity, ignore) || !Layers.Contains(layerMask, found.Entity.Layer)) return false;
        item = found;
        return true;
    }

    static readonly RayCastSettings RaySettings = new()
    {
        BackFaceModeTriangles = BackFaceMode.CollideWithBackFaces,
        BackFaceModeConvex = BackFaceMode.IgnoreBackFaces,
        TreatConvexAsSolid = true,
    };

    List<(Item Item, float T, Vector3 Normal)> RayHits(Vector3 origin, Vector3 direction, float maxDistance, bool hitTriggers, Entity? ignore, int layerMask)
    {
        EnsureTerrainAlong(origin, origin + direction * maxDistance, 0.5f);
        EnsurePaintedAlong(origin, direction, maxDistance, 0);
        var found = new List<RayCastResult>();
        var ray = new JoltPhysicsSharp.Ray(origin, direction * maxDistance);
        _system.NarrowPhaseQuery.CastRay(ray, RaySettings, CollisionCollectorType.AllHit, found);
        var hits = new List<(Item, float, Vector3)>();
        foreach (var result in found)
        {
            if (!Wanted(result.BodyID, hitTriggers, ignore, layerMask, out var item)) continue;
            var t = result.Fraction * maxDistance;
            var normal = (item.Body ?? item.Painted?[result.BodyID.ID].Body ?? item.Tiles![TileOf(item, result.BodyID)].Body).GetWorldSpaceSurfaceNormal(new SubShapeID(result.subShapeID2), origin + direction * t);
            hits.Add((item, t, normal.LengthSquared() > 0 ? Vector3.Normalize(normal) : -direction));
        }
        return hits;
    }

    public bool Raycast(Vector3 origin, Vector3 direction, float maxDistance, bool hitTriggers, out RayHit hit, Entity? ignore = null, int layerMask = Layers.All)
    {
        hit = default;
        if (direction.LengthSquared() < 1e-12f) return false;
        direction = Vector3.Normalize(direction);
        var hits = RayHits(origin, direction, maxDistance, hitTriggers, ignore, layerMask);
        if (hits.Count == 0) return false;
        var nearest = hits.MinBy(h => h.T);
        hit = new RayHit(nearest.Item.Entity, origin + direction * nearest.T, nearest.Normal, nearest.T);
        return true;
    }

    public void Dispose()
    {
        if (_disposed) return;
        foreach (var item in _items.Values)
        {
            if (item.Body is { } body && item.Mobility == Mobility.Dynamic) item.Rigidbody?.Remember(body.GetLinearVelocity(), body.GetAngularVelocity());
            if (item.Rigidbody is { } rb && ReferenceEquals(rb.World, this)) rb.World = null;
        }
        DisposePainted();
        DisposeRagdolls();
        DisposeJoints();
        _disposed = true;
        lock (JoltEngine.Gate)
        {
            _system.OnContactAdded -= OnContactAdded;
            _system.OnContactRemoved -= OnContactRemoved;
            _system.OnContactValidate -= OnContactValidate;
            foreach (var item in _items.Values)
            {
                ClearTiles(item);
                if (item.Body is { } body)
                {
                    _bodies.RemoveBody(body.ID);
                    _bodies.DestroyBody(body.ID);
                }
                foreach (var shape in item.Shapes) shape.Dispose();
                item.Body = null;
            }
            _items.Clear();
            _byBody.Clear();
            _system.Dispose();
            _objectVsBroadPhase.Dispose();
            _broadPhase.Dispose();
            _pairFilter.Dispose();
        }
    }
}

/// <summary>Starts Jolt once for the whole process and shares the threads that run every world's steps.</summary>
static class JoltEngine
{
    static readonly object Lock = new();
    static JobSystemThreadPool? _jobs;

    /// <summary>Held while a world is made, stepped or let go of: the bindings share some bookkeeping between worlds that isn't safe to touch from two at once.</summary>
    public static readonly object Gate = new();

    public static JobSystem Jobs
    {
        get
        {
            EnsureStarted();
            return _jobs!;
        }
    }

    public static void EnsureStarted()
    {
        if (_jobs is not null) return;
        lock (Lock)
        {
            if (_jobs is not null) return;
            if (!Foundation.Init(false)) throw new InvalidOperationException("Jolt Physics could not start.");
            // Room for several worlds stepping at once (tests run in parallel; a server may run a few games): each step holds some jobs and barriers.
            var config = new JobSystemThreadPoolConfig { maxJobs = 16384, maxBarriers = 256, numThreads = Math.Max(1, Environment.ProcessorCount - 1) };
            _jobs = new JobSystemThreadPool(in config);
        }
    }
}

/// <summary>Physics for scripts: raycasts and gravity. Works while the game is playing.</summary>
public static partial class Physics
{
    /// <summary>The project's settings (from ProjectSettings/Physics.json); each Play starts with a copy.</summary>
    public static PhysicsSettings Settings { get; set; } = new();

    /// <summary>The running game's physics, or null when not playing. Per thread, like the rest of the game loop.</summary>
    public static PhysicsWorld? World { get => _world; internal set => _world = value; }

    [ThreadStatic] static PhysicsWorld? _world;

    /// <summary>This game's gravity (changing it doesn't change the project's settings).</summary>
    public static Vector3 Gravity
    {
        get => World?.Gravity ?? Settings.Gravity;
        set { if (World is { } world) world.Gravity = value; }
    }

    /// <summary>
    /// The first collider along a ray. Triggers are skipped unless <paramref name="hitTriggers"/>; pass
    /// <paramref name="ignore"/> to see past an object (e.g. the one casting from its own centre).
    /// </summary>
    public static bool Raycast(Vector3 origin, Vector3 direction, out RayHit hit, float maxDistance = 1000f, bool hitTriggers = false, Entity? ignore = null, int layerMask = Layers.All)
    {
        hit = default;
        return World is { } world && world.Raycast(origin, direction, maxDistance, hitTriggers, out hit, ignore, layerMask);
    }

    /// <summary>The first collider along a ray (e.g. <c>Camera.Main.ScreenPointToRay(Input.MousePosition)</c>).</summary>
    public static bool Raycast(Ray ray, out RayHit hit, float maxDistance = 1000f, bool hitTriggers = false, Entity? ignore = null, int layerMask = Layers.All) =>
        Raycast(ray.Origin, ray.Direction, out hit, maxDistance, hitTriggers, ignore, layerMask);

    /// <summary>The collider under the mouse, seen from the main camera (false when the mouse isn't over the game).</summary>
    public static bool MouseRaycast(out RayHit hit, float maxDistance = 1000f, bool hitTriggers = false, int layerMask = Layers.All)
    {
        hit = default;
        return Input.MouseOverGame && Camera.Main is { } camera && Raycast(camera.ScreenPointToRay(Input.MousePosition), out hit, maxDistance, hitTriggers, layerMask: layerMask);
    }

    /// <summary>Everything a ray passes through, nearest first (one hit per object).</summary>
    public static RayHit[] RaycastAll(Vector3 origin, Vector3 direction, float maxDistance = 1000f, bool hitTriggers = false, int layerMask = Layers.All) =>
        World is { } world ? [.. world.RaycastAll(origin, direction, maxDistance, hitTriggers, layerMask)] : [];

    /// <summary>
    /// Like a raycast with thickness: the first thing a ball of <paramref name="radius"/> bumps into, moving from
    /// <paramref name="origin"/> along <paramref name="direction"/> (ground checks, wide bullets, camera collision).
    /// </summary>
    public static bool SphereCast(Vector3 origin, float radius, Vector3 direction, out RayHit hit, float maxDistance = 1000f, bool hitTriggers = false, Entity? ignore = null, int layerMask = Layers.All)
    {
        hit = default;
        return World is { } world && world.SphereCast(origin, radius, direction, maxDistance, hitTriggers, out hit, ignore, layerMask);
    }

    /// <summary>Every object with a collider touching a ball (an explosion's reach, what's near the player).</summary>
    public static Entity[] OverlapSphere(Vector3 center, float radius, bool hitTriggers = false, int layerMask = Layers.All) =>
        World is { } world ? [.. world.Overlap(center, radius, null, Quaternion.Identity, hitTriggers, layerMask)] : [];

    /// <summary>Every object with a collider touching a box (<paramref name="halfExtents"/>: half its size), optionally turned.</summary>
    public static Entity[] OverlapBox(Vector3 center, Vector3 halfExtents, Quaternion? rotation = null, bool hitTriggers = false, int layerMask = Layers.All) =>
        World is { } world ? [.. world.Overlap(center, 0, halfExtents, rotation ?? Quaternion.Identity, hitTriggers, layerMask)] : [];

    /// <summary>
    /// The velocity to throw something from <paramref name="from"/> so it lands on <paramref name="to"/>, rising to
    /// <paramref name="arcHeight"/> metres above the higher of the two (under this world's gravity).
    /// </summary>
    public static Vector3 LaunchVelocity(Vector3 from, Vector3 to, float arcHeight = 2f)
    {
        var g = MathF.Max(-Gravity.Y, 1e-3f);
        var apex = MathF.Max(from.Y, to.Y) + MathF.Max(arcHeight, 0.01f);
        var up = MathF.Sqrt(2 * g * (apex - from.Y));
        var time = up / g + MathF.Sqrt(2 * (apex - to.Y) / g); // rising, then falling
        var across = new Vector3(to.X - from.X, 0, to.Z - from.Z) / time;
        return across + Vector3.UnitY * up;
    }

    /// <summary>Points along the arc of something thrown at <paramref name="velocity"/> (for aiming lines), ignoring what's in the way.</summary>
    public static Vector3[] Trajectory(Vector3 start, Vector3 velocity, float seconds = 2f, int points = 30)
    {
        var path = new Vector3[Math.Max(points, 2)];
        for (var i = 0; i < path.Length; i++)
        {
            var t = seconds * i / (path.Length - 1);
            path[i] = start + velocity * t + 0.5f * Gravity * t * t;
        }
        return path;
    }

    /// <summary>Stops (or, with false, restarts) two objects colliding with each other: a player and their own bullets, say.</summary>
    public static void IgnoreCollision(Entity a, Entity b, bool ignore = true) => World?.IgnoreCollision(a, b, ignore);

    /// <summary>The object a ray hits first, or null.</summary>
    public static Entity? Raycast(Vector3 origin, Vector3 direction, float maxDistance = 1000f, int layerMask = Layers.All) =>
        Raycast(origin, direction, out var hit, maxDistance, layerMask: layerMask) ? hit.Entity : null;
}
