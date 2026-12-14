using System.Numerics;
using JoltPhysicsSharp;

namespace Geewiz;

/// <summary>What a ragdoll's world-side body needs to know about one part, in the world's space and for the bind pose.</summary>
internal sealed class RagdollPartBuild
{
    public Vector3 Position;
    public Quaternion Rotation = Quaternion.Identity;
    public RagdollShape Shape;
    public Vector3 ShapeCenter;          // in the part's own space
    public Quaternion ShapeTurn = Quaternion.Identity;
    public float Radius, HalfCylinder;
    public Vector3 BoxHalf;
    public float Mass;
    public int Parent = -1;
    public RagdollJointKind Joint;
    public Vector3 TwistAxis, PlaneAxis, HingeAxis, HingeNormal; // world space, bind pose
    public float SwingLimit, LowerLimit, UpperLimit;
    public float Friction = 0.8f;
}

/// <summary>
/// The physical half of a <see cref="Ragdoll"/>: one body per part, held together by swing-twist and hinge constraints, parts that are next to each other not bumping.
/// The Ragdoll drives it (torques and forces each step) and reads it back; it lives in a <see cref="PhysicsWorld"/> and is taken away with it.
/// </summary>
internal sealed class RagdollBody : IDisposable
{
    readonly PhysicsWorld _world;
    readonly BodyInterface _bodies;
    readonly Body[] _body;
    readonly List<Shape> _shapes = [];
    readonly List<Constraint> _constraints = [];
    readonly GroupFilterTable _filter;
    bool _disposed;

    internal readonly Ragdoll Owner;
    internal readonly int[] Parent;
    internal readonly float[] MassOf;

    // How many contact points each part has with something else, and with something that does not move (the ground): filled from the simulation's threads.
    readonly int[] _contacts, _ground;
    readonly float[] _impact, _hit;
    readonly object _lock = new();

    public int Count => _body.Length;

    // Whether part k hangs below part i in the tree (is i or one of its descendants): worked out once.
    bool[,]? _below;

    /// <summary>Whether part <paramref name="k"/> is part <paramref name="i"/> or hangs from it.</summary>
    public bool Below(int k, int i)
    {
        if (_below is null)
        {
            var n = Count;
            var table = new bool[n, n];
            for (var a = 0; a < n; a++)
                for (var up = a; up >= 0; up = Parent[up]) table[a, up] = true;
            _below = table;
        }
        return _below[k, i];
    }
    public float TotalMass { get; }

    internal RagdollBody(PhysicsWorld world, Ragdoll owner, IReadOnlyList<RagdollPartBuild> parts, int layer, uint group)
    {
        _world = world;
        _bodies = world.Bodies;
        Owner = owner;
        var n = parts.Count;
        _body = new Body[n];
        Parent = [.. parts.Select(p => p.Parent)];
        MassOf = [.. parts.Select(p => p.Mass)];
        TotalMass = MassOf.Sum();
        _contacts = new int[n];
        _ground = new int[n];
        _impact = new float[n];
        _hit = new float[n];

        // Parts that are one or two joints apart are kept from colliding (a thigh and the other thigh, an arm and the chest it hangs on).
        _filter = new GroupFilterTable((uint)n);
        for (var i = 0; i < n; i++)
            for (var j = i + 1; j < n; j++)
                if (TreeDistance(i, j) <= 2) _filter.DisableCollision(new CollisionSubGroupID((uint)i), new CollisionSubGroupID((uint)j));

        // Bodies first, lying in the bind pose; the constraints are made from where they stand then.
        for (var i = 0; i < n; i++)
        {
            var p = parts[i];
            var shape = MakeShape(p);
            using var settings = new BodyCreationSettings(shape, p.Position, p.Rotation, MotionType.Dynamic, new ObjectLayer((uint)(Math.Clamp(layer, 0, Layers.Count - 1) * 2 + 1)))
            {
                Friction = p.Friction,
                Restitution = 0,
                LinearDamping = 0.02f,
                AngularDamping = 0.15f,
                MaxLinearVelocity = 60,
                MaxAngularVelocity = 40,
                AllowSleeping = false,
                OverrideMassProperties = OverrideMassProperties.CalculateInertia,
                MassPropertiesOverride = new MassProperties { Mass = MathF.Max(p.Mass, 0.05f) },
                CollisionGroup = new CollisionGroup(_filter, new CollisionGroupID(group), new CollisionSubGroupID((uint)i)),
                NumVelocityStepsOverride = 0,
            };
            var body = _bodies.CreateBody(settings);
            _bodies.AddBody(body.ID, Activation.Activate);
            _body[i] = body;
            world.RegisterRagdollBody(body.ID.ID, this, i, body, owner.Entity);
        }

        for (var i = 0; i < n; i++)
        {
            var p = parts[i];
            if (p.Parent < 0 || p.Joint == RagdollJointKind.None) continue;
            var parent = _body[p.Parent];
            var child = _body[i];
            TwoBodyConstraint made;
            if (p.Joint == RagdollJointKind.Hinge)
            {
                var settings = new HingeConstraintSettings
                {
                    Space = ConstraintSpace.WorldSpace, Point1 = p.Position, Point2 = p.Position,
                    HingeAxis1 = p.HingeAxis, HingeAxis2 = p.HingeAxis, NormalAxis1 = p.HingeNormal, NormalAxis2 = p.HingeNormal,
                    LimitsMin = p.LowerLimit, LimitsMax = p.UpperLimit,
                };
                made = settings.CreateConstraint(parent, child);
            }
            else
            {
                var settings = new SwingTwistConstraintSettings
                {
                    Space = ConstraintSpace.WorldSpace, Position1 = p.Position, Position2 = p.Position,
                    TwistAxis1 = p.TwistAxis, TwistAxis2 = p.TwistAxis, PlaneAxis1 = p.PlaneAxis, PlaneAxis2 = p.PlaneAxis,
                    SwingType = SwingType.Cone,
                    NormalHalfConeAngle = p.SwingLimit, PlaneHalfConeAngle = p.SwingLimit,
                    TwistMinAngle = p.LowerLimit, TwistMaxAngle = p.UpperLimit,
                };
                made = settings.CreateConstraint(parent, child);
            }
            world.System.AddConstraint(made);
            _constraints.Add(made);
        }
    }

    int TreeDistance(int a, int b)
    {
        var up = new Dictionary<int, int>();
        for (int i = a, d = 0; i >= 0; i = Parent[i], d++) up[i] = d;
        for (int i = b, d = 0; i >= 0; i = Parent[i], d++) if (up.TryGetValue(i, out var da)) return da + d;
        return int.MaxValue;
    }

    Shape MakeShape(RagdollPartBuild p)
    {
        Shape inner;
        switch (p.Shape)
        {
            case RagdollShape.Box:
                inner = new BoxShape(Vector3.Max(p.BoxHalf, new Vector3(0.01f)), MathF.Min(0.01f, MathF.Min(p.BoxHalf.X, MathF.Min(p.BoxHalf.Y, p.BoxHalf.Z)) * 0.5f));
                break;
            case RagdollShape.Sphere:
                inner = new SphereShape(MathF.Max(p.Radius, 0.01f));
                break;
            default:
                inner = new CapsuleShape(MathF.Max(p.HalfCylinder, 0.004f), MathF.Max(p.Radius, 0.01f));
                break;
        }
        _shapes.Add(inner);
        var center = p.ShapeCenter;
        var turn = p.ShapeTurn;
        var placed = new RotatedTranslatedShape(center, turn, inner);
        _shapes.Add(placed);
        return placed;
    }

    // ---------------------------------------------------------------- reading and pushing

    public Vector3 Position(int part) => _body[part].Position;
    public Quaternion Rotation(int part) => _body[part].Rotation;
    public Vector3 CenterOfMass(int part) => _body[part].CenterOfMassPosition;
    public Vector3 Velocity(int part) => _body[part].GetLinearVelocity();
    public Vector3 AngularVelocity(int part) => _body[part].GetAngularVelocity();

    /// <summary>World-space inverse inertia of a part (rotation of its tensor into the world).</summary>
    public Matrix4x4 InverseInertia(int part) => _body[part].GetInverseInertia();

    public void AddAngularImpulse(int part, Vector3 impulse) => _body[part].AddAngularImpulse(impulse);
    public void AddImpulse(int part, Vector3 impulse) => _body[part].AddImpulse(impulse);
    public void AddImpulseAt(int part, Vector3 impulse, Vector3 point) => _body[part].AddImpulseAtPosition(impulse, point);
    public void AddForce(int part, Vector3 force) => _body[part].AddForce(force);

    public void SetVelocity(int part, Vector3 linear, Vector3 angular)
    {
        _body[part].SetLinearVelocity(linear);
        _body[part].SetAngularVelocity(angular);
    }

    public void Place(int part, Vector3 position, Quaternion rotation) => _bodies.SetPositionAndRotation(_body[part].ID, position, rotation, Activation.Activate);

    public void SetGravity(float factor)
    {
        foreach (var b in _body) _bodies.SetGravityFactor(b.ID, factor);
    }

    public void Wake()
    {
        foreach (var b in _body) _bodies.ActivateBody(b.ID);
    }

    /// <summary>Whether a part is touching anything / the ground right now.</summary>
    public bool Touching(int part) { lock (_lock) return _contacts[part] > 0; }
    public bool OnGround(int part) { lock (_lock) return _ground[part] > 0; }

    /// <summary>The hardest hit (speed along the contact, m/s) a part took since this was last asked, then forgotten.</summary>
    public float TakeImpact(int part)
    {
        lock (_lock)
        {
            var v = _impact[part];
            _impact[part] = 0;
            return v;
        }
    }

    /// <summary>The hardest knock from something that moves (a thrown crate, not the ground) since this was last asked.</summary>
    public float TakeHit(int part)
    {
        lock (_lock)
        {
            var v = _hit[part];
            _hit[part] = 0;
            return v;
        }
    }

    // What each part touches, by the other body's id: with whether that is ground (does not move). A removed contact only says which two bodies it was.
    readonly Dictionary<(int Part, uint Other), (int Count, bool Ground)> _touching = [];

    internal void ContactAdded(int part, uint other, bool otherMoves, float speed)
    {
        lock (_lock)
        {
            _contacts[part]++;
            var key = (part, other);
            var now = _touching.GetValueOrDefault(key);
            _touching[key] = (now.Count + 1, !otherMoves);
            if (!otherMoves) _ground[part]++;
            if (speed > _impact[part]) _impact[part] = speed;
            if (otherMoves && speed > _hit[part]) _hit[part] = speed;
        }
    }

    internal void ContactRemoved(int part, uint other)
    {
        lock (_lock)
        {
            var key = (part, other);
            if (!_touching.TryGetValue(key, out var now)) return;
            if (_contacts[part] > 0) _contacts[part]--;
            if (now.Ground && _ground[part] > 0) _ground[part]--;
            if (now.Count <= 1) _touching.Remove(key);
            else _touching[key] = (now.Count - 1, now.Ground);
        }
    }

    /// <summary>Joins a part to a place in the world or another body (a hand holding on to something): returns a handle that lets go when disposed.</summary>
    public IDisposable? Hold(int part, Vector3 worldPoint, uint? otherBody)
    {
        if (_disposed) return null;
        var mine = _body[part];
        Body? other = null;
        Body? anchor = null;
        if (otherBody is { } id && world_Find(id) is { } found) other = found;
        else
        {
            using var shape = new SphereShape(0.01f);
            using var s = new BodyCreationSettings(shape, worldPoint, Quaternion.Identity, MotionType.Static, new ObjectLayer(PhysicsWorld.AnchorLayerId));
            anchor = _bodies.CreateBody(s);
            _bodies.AddBody(anchor.ID, Activation.DontActivate);
            other = anchor;
        }
        // The hand's own middle is joined to the point (so it is drawn to it if it is not there yet).
        var settings = new PointConstraintSettings { Space = ConstraintSpace.WorldSpace, Point1 = worldPoint, Point2 = mine.CenterOfMassPosition };
        var made = settings.CreateConstraint(other, mine);
        _world.System.AddConstraint(made);
        return new Grip(this, made, anchor);

        Body? world_Find(uint bodyId) => _world.FindBody(bodyId);
    }

    sealed class Grip(RagdollBody owner, Constraint constraint, Body? anchor) : IDisposable
    {
        bool _done;
        public void Dispose()
        {
            if (_done) return;
            _done = true;
            if (owner._disposed) return; // the whole world's gone; the constraint went with it
            owner._world.System.RemoveConstraint(constraint);
            constraint.Dispose();
            if (anchor is not null)
            {
                owner._bodies.RemoveBody(anchor.ID);
                owner._bodies.DestroyBody(anchor.ID);
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _world.UnregisterRagdoll(this);
        foreach (var c in _constraints)
        {
            _world.System.RemoveConstraint(c);
            c.Dispose();
        }
        _constraints.Clear();
        foreach (var b in _body)
        {
            _world.UnregisterRagdollBody(b.ID.ID);
            _bodies.RemoveBody(b.ID);
            _bodies.DestroyBody(b.ID);
        }
        foreach (var s in _shapes) s.Dispose();
        _shapes.Clear();
        _filter.Dispose();
    }
}

public sealed partial class PhysicsWorld
{
    internal const uint AnchorLayerId = AnchorLayer;

    readonly List<RagdollBody> _ragdolls = [];
    readonly Dictionary<uint, (RagdollBody Body, int Part)> _ragdollBodies = [];
    uint _ragdollGroup;

    internal BodyInterface Bodies => _bodies;
    internal PhysicsSystem System => _system;

    internal Body? FindBody(uint id)
    {
        return _byBody.TryGetValue(id, out var item) ? item.Body : null;
    }

    internal void RegisterRagdollBody(uint id, RagdollBody body, int part, Body jolt, Entity? entity)
    {
        _ragdollBodies[id] = (body, part);
        // Queries (a ray, a sweep, an overlap) find the part as the character it belongs to.
        if (entity is not null)
            _byBody[id] = new Item(entity, _itemCounter++) { Body = jolt, Mobility = Mobility.Dynamic, IsRagdoll = true, Layer = entity.Layer };
    }

    internal void UnregisterRagdollBody(uint id)
    {
        _ragdollBodies.Remove(id);
        if (_byBody.TryGetValue(id, out var item) && item.IsRagdoll) _byBody.Remove(id);
    }
    internal void UnregisterRagdoll(RagdollBody body) => _ragdolls.Remove(body);

    /// <summary>Makes a ragdoll's bodies and joints. They live here until disposed or the world is.</summary>
    internal RagdollBody CreateRagdoll(Ragdoll owner, IReadOnlyList<RagdollPartBuild> parts, int layer)
    {
        RagdollBody made;
        lock (JoltEngine.Gate) made = new RagdollBody(this, owner, parts, layer, ++_ragdollGroup);
        _ragdolls.Add(made);
        return made;
    }

    /// <summary>Before each step: every ragdoll applies its muscles.</summary>
    void DriveRagdolls(float dt)
    {
        foreach (var ragdoll in _ragdolls.ToArray())
        {
            if (ragdoll.Owner.Orphaned) { ragdoll.Owner.Release(); continue; }
            ragdoll.Owner.Drive(ragdoll, dt);
        }
    }

    /// <summary>The physics body of an object in the world, if it has one (for a hand to hold on to).</summary>
    internal uint? BodyOf(Entity entity) => _items.TryGetValue(entity, out var item) && item.Body is { } b ? b.ID.ID : null;

    void DisposeRagdolls()
    {
        foreach (var ragdoll in _ragdolls.ToArray()) ragdoll.Dispose();
        _ragdolls.Clear();
        _ragdollBodies.Clear();
    }

    /// <summary>A contact point appeared involving a ragdoll's body (from the simulation's threads): what it touches and how hard.</summary>
    void RagdollContactAdded(in Body a, in Body b, Vector3 normal, Vector3 point)
    {
        var speed = MathF.Max(0, Vector3.Dot(a.GetPointVelocity(point) - b.GetPointVelocity(point), normal));
        if (_ragdollBodies.TryGetValue(a.ID.ID, out var first)) first.Body.ContactAdded(first.Part, b.ID.ID, b.MotionType != MotionType.Static, speed);
        if (_ragdollBodies.TryGetValue(b.ID.ID, out var second)) second.Body.ContactAdded(second.Part, a.ID.ID, a.MotionType != MotionType.Static, speed);
    }

    void RagdollContactRemoved(BodyID a, BodyID b)
    {
        if (_ragdollBodies.TryGetValue(a.ID, out var first)) first.Body.ContactRemoved(first.Part, b.ID);
        if (_ragdollBodies.TryGetValue(b.ID, out var second)) second.Body.ContactRemoved(second.Part, a.ID);
    }
}
