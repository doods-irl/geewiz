using System.Numerics;
using Geewiz.Core;
using JoltPhysicsSharp;

namespace Geewiz;

/// <summary>Joints (Jolt constraints) and the extra queries: casts and overlaps.</summary>
public sealed partial class PhysicsWorld
{
    sealed class JointState(Joint joint)
    {
        public readonly Joint Joint = joint;
        public string Signature = "";
        public Constraint? Constraint;
        public Body? Anchor; // a fixed point in the world, for joints with nothing connected
        public (Entity, Entity)? NoCollide;
        public Entity?[] Ends = [];  // (a joint taken off its object no longer knows them)
    }

    readonly Dictionary<Joint, JointState> _joints = [];
    readonly HashSet<(Entity, Entity)> _noCollide = [];
    readonly HashSet<Joint> _warned = [];

    internal bool IsSleeping(Rigidbody rigidbody) => ItemOf(rigidbody) is { Mobility: Mobility.Dynamic, Body: { } body } && !body.IsActive;

    internal void Wake(Rigidbody rigidbody)
    {
        if (ItemOf(rigidbody)?.Body is not { } body) return;
        _bodies.ActivateBody(body.ID);
        _bodies.ResetSleepTimer(body.ID);
    }

    /// <summary>Makes the simulation's joints match the scene's: new ones are added, changed or rebuilt ones re-made, gone ones removed.</summary>
    void SyncJoints()
    {
        var seen = new HashSet<Joint>();
        foreach (var entity in _scene.All())
        {
            if (!entity.IsActiveInHierarchy()) continue;
            foreach (var joint in entity.Components.OfType<Joint>())
            {
                if (!joint.Enabled || joint.Broken) continue;
                if (!_items.TryGetValue(entity, out var a) || !a.Moves)
                {
                    if (_warned.Add(joint)) Log.Warning($"The {joint.Kind} joint on \"{entity.Name}\" needs a Rigidbody and a collider there.");
                    continue;
                }
                var connected = joint.ConnectedBody;
                if (connected == entity)
                {
                    if (_warned.Add(joint)) Log.Warning($"The joint on {entity.Name} cannot connect a body to itself.");
                    continue;
                }
                Item? b = null;
                if (connected is not null && (!_items.TryGetValue(connected, out b) || !b.HasBody))
                {
                    if (_warned.Add(joint)) Log.Warning($"The joint on \"{entity.Name}\" is connected to \"{connected.Name}\", which needs a collider (and a Rigidbody to move).");
                    continue;
                }
                seen.Add(joint);
                var signature = SignatureOf(joint, a, b);
                if (!_joints.TryGetValue(joint, out var state)) _joints[joint] = state = new JointState(joint);
                if (state.Signature == signature) continue;
                RemoveConstraints(state);
                Create(state, a, b);
                state.Signature = signature;
            }
        }
        foreach (var gone in _joints.Keys.Where(j => !seen.Contains(j)).ToList())
        {
            RemoveConstraints(_joints[gone]);
            _joints.Remove(gone);
        }
    }

    static string SignatureOf(Joint j, Item a, Item? b) => string.Join("|", j.Kind, a.Body?.ID.ID, b?.Body?.ID.ID, j.Anchor, j.AutoConnectedAnchor, j.ConnectedAnchor,
        j.Axis, j.UseLimits, j.LowerLimit, j.UpperLimit, j.Length, j.SpringFrequency, j.SpringDamping, j.UseMotor, j.MotorSpeed, j.MotorForce, j.EnableCollision);

    /// <summary>
    /// Joins this object (the second body, so positive motor speeds move it) to the other end: another body, or a fixed point in the world.
    /// Everything is given in world space, where the two ends start out lined up.
    /// </summary>
    void Create(JointState state, Item a, Item? b)
    {
        var joint = state.Joint;
        state.Ends = [a.Entity, b?.Entity];
        var bodyA = a.Body!;
        var poseA = (Position: bodyA.Position, Orientation: bodyA.Rotation);
        Matrix4x4.Decompose(a.Entity.Transform.WorldMatrix(), out var scaleA, out _, out _);
        var anchorWorld = poseA.Position + Vector3.Transform(joint.Anchor * Vector3.Abs(scaleA), poseA.Orientation);
        var ropeLike = joint.Kind is JointKind.Spring or JointKind.Rope;

        // The other end: a body, or the world.
        Vector3 otherEndWorld;
        if (b?.Entity is { } other)
        {
            Matrix4x4.Decompose(other.Transform.WorldMatrix(), out var scaleB, out _, out _);
            var entityB = other.Transform.WorldPosition();
            var rotationB = other.Transform.WorldRotation();
            otherEndWorld = !joint.AutoConnectedAnchor ? entityB + Vector3.Transform(joint.ConnectedAnchor * Vector3.Abs(scaleB), rotationB)
                : ropeLike ? entityB : anchorWorld;
        }
        else otherEndWorld = !joint.AutoConnectedAnchor ? joint.ConnectedAnchor : anchorWorld;

        Body bodyB;
        if (b?.Body is { } found) bodyB = found;
        else
        {
            // Nothing there: a fixed body that touches nothing.
            using var anchorShape = new SphereShape(0.01f);
            using var anchorSettings = new BodyCreationSettings(anchorShape, otherEndWorld, Quaternion.Identity, MotionType.Static, new ObjectLayer(AnchorLayer));
            bodyB = _bodies.CreateBody(anchorSettings);
            _bodies.AddBody(bodyB.ID, Activation.DontActivate);
            state.Anchor = bodyB;
        }

        var axis = Vector3.Normalize(Vector3.Transform(joint.Axis.LengthSquared() > 1e-8f ? Vector3.Normalize(joint.Axis) : Vector3.UnitY, poseA.Orientation));
        var normal = Perpendicular(axis);

        TwoBodyConstraint? made = null;
        switch (joint.Kind)
        {
            case JointKind.Fixed:
            {
                var settings = new FixedConstraintSettings { Space = ConstraintSpace.WorldSpace, AutoDetectPoint = true, AxisX1 = Vector3.UnitX, AxisY1 = Vector3.UnitY, AxisX2 = Vector3.UnitX, AxisY2 = Vector3.UnitY };
                made = settings.CreateConstraint(bodyB, bodyA);
                break;
            }
            case JointKind.Ball:
            {
                var settings = new PointConstraintSettings { Space = ConstraintSpace.WorldSpace, Point1 = otherEndWorld, Point2 = anchorWorld };
                made = settings.CreateConstraint(bodyB, bodyA);
                break;
            }
            case JointKind.Hinge:
            {
                var settings = new HingeConstraintSettings
                {
                    Space = ConstraintSpace.WorldSpace, Point1 = otherEndWorld, Point2 = anchorWorld,
                    HingeAxis1 = axis, HingeAxis2 = axis, NormalAxis1 = normal, NormalAxis2 = normal,
                };
                if (joint.UseLimits)
                {
                    // Measured around the axis from where the joint started, which is zero (the range always holds the start).
                    settings.LimitsMin = -MathF.Min(MathF.PI, float.DegreesToRadians(MathF.Abs(MathF.Min(MathF.Min(joint.LowerLimit, joint.UpperLimit), 0))));
                    settings.LimitsMax = MathF.Min(MathF.PI, float.DegreesToRadians(MathF.Max(MathF.Max(joint.LowerLimit, joint.UpperLimit), 0)));
                }
                if (joint.UseMotor) settings.MotorSettings = TorqueLimited(joint.MotorForce);
                var hinge = (HingeConstraint)settings.CreateConstraint(bodyB, bodyA);
                if (joint.UseMotor)
                {
                    hinge.MotorState = MotorState.Velocity;
                    hinge.TargetAngularVelocity = float.DegreesToRadians(joint.MotorSpeed); // positive turns this object anticlockwise around its axis
                }
                made = hinge;
                break;
            }
            case JointKind.Slider:
            {
                var settings = new SliderConstraintSettings { Space = ConstraintSpace.WorldSpace, AutoDetectPoint = false, Point1 = otherEndWorld, Point2 = anchorWorld };
                settings.SetSliderAxis(in axis);
                if (joint.UseLimits)
                {
                    settings.LimitsMin = MathF.Min(MathF.Min(joint.LowerLimit, joint.UpperLimit), 0);
                    settings.LimitsMax = MathF.Max(MathF.Max(joint.LowerLimit, joint.UpperLimit), 0);
                }
                if (joint.UseMotor) settings.MotorSettings = ForceLimited(joint.MotorForce);
                var slider = (SliderConstraint)settings.CreateConstraint(bodyB, bodyA);
                if (joint.UseMotor)
                {
                    slider.MotorState = MotorState.Velocity;
                    slider.TargetVelocity = joint.MotorSpeed; // positive moves this object along the axis
                }
                made = slider;
                break;
            }
            case JointKind.Spring:
            {
                var length = joint.Length > 0 ? joint.Length : Vector3.Distance(anchorWorld, otherEndWorld);
                var settings = new DistanceConstraintSettings
                {
                    Space = ConstraintSpace.WorldSpace, Point1 = otherEndWorld, Point2 = anchorWorld,
                    MinDistance = length, MaxDistance = length,
                    LimitsSpringSettings = new SpringSettings(SpringMode.FrequencyAndDamping, MathF.Max(0.01f, joint.SpringFrequency), MathF.Max(0, joint.SpringDamping)),
                };
                made = settings.CreateConstraint(bodyB, bodyA);
                break;
            }
            case JointKind.Rope:
            {
                var length = joint.Length > 0 ? joint.Length : Vector3.Distance(anchorWorld, otherEndWorld);
                var settings = new DistanceConstraintSettings
                {
                    Space = ConstraintSpace.WorldSpace, Point1 = otherEndWorld, Point2 = anchorWorld,
                    MinDistance = 0, MaxDistance = MathF.Max(length, 1e-3f),
                };
                made = settings.CreateConstraint(bodyB, bodyA);
                break;
            }
        }

        if (made is not null)
        {
            _system.AddConstraint(made);
            state.Constraint = made;
        }
        _bodies.ActivateBody(bodyA.ID);
        if (!joint.EnableCollision && b?.Entity is { } pairWith)
        {
            state.NoCollide = Key(a.Entity, pairWith);
            _noCollide.Add(state.NoCollide.Value);
        }
    }

    static MotorSettings TorqueLimited(float limit)
    {
        var motor = new MotorSettings(2f, 1f);
        motor.SetTorqueLimit(MathF.Max(0, limit));
        return motor;
    }

    static MotorSettings ForceLimited(float limit)
    {
        var motor = new MotorSettings(2f, 1f);
        motor.SetForceLimit(MathF.Max(0, limit));
        return motor;
    }

    /// <summary>Any direction at right angles to <paramref name="axis"/>.</summary>
    static Vector3 Perpendicular(Vector3 axis)
    {
        var helper = MathF.Abs(axis.X) < 0.9f ? Vector3.UnitX : Vector3.UnitY;
        return Vector3.Normalize(Vector3.Cross(axis, helper));
    }

    void RemoveConstraints(JointState state)
    {
        // Wake what it held: a body kept still by a joint may have gone to sleep, and would hang in the air.
        foreach (var end in state.Ends)
            if (end is not null && _items.TryGetValue(end, out var item) && item.Body is { } body && item.Mobility == Mobility.Dynamic)
            {
                _bodies.ActivateBody(body.ID);
                _bodies.ResetSleepTimer(body.ID); // or it's put straight back to sleep
            }
        if (state.Constraint is { } constraint)
        {
            _system.RemoveConstraint(constraint);
            constraint.Dispose();
            state.Constraint = null;
        }
        if (state.Anchor is { } anchor)
        {
            _bodies.RemoveBody(anchor.ID);
            _bodies.DestroyBody(anchor.ID);
            state.Anchor = null;
        }
        if (state.NoCollide is { } pair && !_joints.Values.Any(j => j != state && j.NoCollide == pair)) _noCollide.Remove(pair);
        state.NoCollide = null;
        state.Signature = "";
    }

    /// <summary>
    /// Takes apart the joints on either end of an object that is about to leave the simulation: a constraint can't outlive its bodies.
    /// A joint that's still wanted is made again the next time joints are synced.
    /// </summary>
    void DetachJoints(Item item)
    {
        foreach (var state in _joints.Values.ToList())
            if (state.Constraint is not null && (ReferenceEquals(state.Joint.Entity, item.Entity) || ReferenceEquals(state.Joint.ConnectedBody, item.Entity)))
                RemoveConstraints(state);
    }

    void DisposeJoints()
    {
        foreach (var state in _joints.Values.ToList()) RemoveConstraints(state);
        _joints.Clear();
    }

    /// <summary>The impulse a constraint pushed with during the last step: what holds the two ends together.</summary>
    static float ImpulseOf(Constraint constraint) => constraint switch
    {
        FixedConstraint c => c.TotalLambdaPosition.Length(),
        PointConstraint c => c.TotalLambdaPosition.Length(),
        HingeConstraint c => c.TotalLambdaPosition.Length(),
        SliderConstraint c => c.TotalLambdaPosition.Length(),
        DistanceConstraint c => MathF.Abs(c.TotalLambdaPosition),
        _ => 0,
    };

    /// <summary>After a step: how hard each joint pulled; ones pulled past their Break Force come apart and tell scripts.</summary>
    void CheckBreaks(float dt)
    {
        foreach (var state in _joints.Values.ToList())
        {
            var joint = state.Joint;
            joint.CurrentForce = state.Constraint is { } constraint ? ImpulseOf(constraint) / dt : 0;
            if (joint.BreakForce <= 0 || joint.CurrentForce <= joint.BreakForce) continue;
            RemoveConstraints(state);
            _joints.Remove(joint);
            joint.Broken = true;
            if (joint.Entity is { } entity)
            {
                ScriptRunner.Send(entity, "OnJointBreak", joint);
                if (joint.ConnectedBody is { } other) ScriptRunner.Send(other, "OnJointBreak", joint);
            }
        }
    }

    // ---------------------------------------------------------------- more queries

    /// <summary>Everything along a ray, nearest first.</summary>
    public List<RayHit> RaycastAll(Vector3 origin, Vector3 direction, float maxDistance, bool hitTriggers, int layerMask = Layers.All)
    {
        if (direction.LengthSquared() < 1e-12f) return [];
        direction = Vector3.Normalize(direction);
        // One hit per object (a compound can report several children).
        return [.. RayHits(origin, direction, maxDistance, hitTriggers, null, layerMask).GroupBy(h => h.Item).Select(g => g.MinBy(h => h.T)).OrderBy(h => h.T)
            .Select(h => new RayHit(h.Item.Entity, origin + direction * h.T, h.Normal, h.T))];
    }

    /// <summary>The first thing a ball of <paramref name="radius"/> hits, moving from <paramref name="origin"/> along <paramref name="direction"/>.</summary>
    public bool SphereCast(Vector3 origin, float radius, Vector3 direction, float maxDistance, bool hitTriggers, out RayHit hit, Entity? ignore = null, int layerMask = Layers.All)
    {
        hit = default;
        if (direction.LengthSquared() < 1e-12f) return false;
        direction = Vector3.Normalize(direction);
        using var shape = new SphereShape(MathF.Max(radius, 1e-3f));
        if (Sweep(shape, origin, Quaternion.Identity, direction, maxDistance, hitTriggers, ignore, layerMask) is not { } found) return false;
        hit = new RayHit(found.Item.Entity, found.Point, found.Overlapping ? -direction : found.Normal, found.Distance);
        return true;
    }

    /// <summary>A sphere cast that sees past whatever <paramref name="skip"/> says to (a camera looking past the thing it follows and all that hangs from it).</summary>
    internal RayHit? SphereCastPast(Vector3 origin, float radius, Vector3 direction, float maxDistance, int layerMask, Func<Entity, bool> skip)
    {
        direction = Vector3.Normalize(direction);
        using var shape = new SphereShape(MathF.Max(radius, 1e-3f));
        if (Sweep(shape, origin, Quaternion.Identity, direction, maxDistance, false, null, layerMask, skip) is not { } found) return null;
        return new RayHit(found.Item.Entity, found.Point, found.Overlapping ? -direction : found.Normal, found.Distance);
    }

    /// <summary>Every object touching a ball (or, with <paramref name="box"/>, a box of that half-size turned by <paramref name="rotation"/>).</summary>
    public List<Entity> Overlap(Vector3 center, float radius, Vector3? box, Quaternion rotation, bool hitTriggers, int layerMask = Layers.All)
    {
        if (box is { } half)
        {
            const float Min = 1e-3f;
            var size = new Vector3(MathF.Max(half.X, Min), MathF.Max(half.Y, Min), MathF.Max(half.Z, Min));
            using var shape = new BoxShape(size, MathF.Min(0.01f, MathF.Min(size.X, MathF.Min(size.Y, size.Z))));
            return Touching(shape, center, rotation, null, hitTriggers, layerMask);
        }
        using var ball = new SphereShape(MathF.Max(radius, 1e-3f));
        return Touching(ball, center, rotation, null, hitTriggers, layerMask);
    }

    /// <summary>A pose as Jolt's matrices want it: the other way round from System.Numerics (translation down the last column).</summary>
    static Matrix4x4 JoltPose(Vector3 position, Quaternion rotation) =>
        Matrix4x4.Transpose(Matrix4x4.CreateFromQuaternion(rotation) with { Translation = position });

    /// <summary>What a sweep found: the object, how far the shape got, and where and how it touched.</summary>
    internal readonly record struct SweepHit(Item Item, float Distance, Vector3 Normal, Vector3 Point, bool Overlapping);

    /// <summary>Moves <paramref name="shape"/> from a pose along <paramref name="direction"/> (unit length) and reports the first thing it touches.</summary>
    internal SweepHit? Sweep(Shape shape, Vector3 position, Quaternion rotation, Vector3 direction, float maxDistance, bool hitTriggers, Entity? ignore, int layerMask, Func<Entity, bool>? skip = null)
    {
        if (maxDistance <= 0) return null;
        EnsureTerrainAlong(position, position + direction * maxDistance, 3f);
        EnsurePaintedAlong(position, direction, maxDistance, ReachOf(shape));
        var found = new List<ShapeCastResult>();
        var settings = new ShapeCastSettings
        {
            BackFaceModeTriangles = BackFaceMode.CollideWithBackFaces,
            BackFaceModeConvex = BackFaceMode.CollideWithBackFaces,
            ReturnDeepestPoint = true,
            ActiveEdgeMovementDirection = direction,
        };
        var transform = JoltPose(position, rotation);
        var offset = direction * maxDistance;
        _system.NarrowPhaseQuery.CastShape(shape, transform, offset, settings, Vector3.Zero, CollisionCollectorType.AllHit, found);

        SweepHit? nearest = null;
        foreach (var result in found)
        {
            if (!Wanted(result.BodyID2, hitTriggers, ignore, layerMask, out var item) || skip?.Invoke(item.Entity) == true) continue;
            var distance = result.Fraction * maxDistance;
            if (nearest is { } best && distance >= best.Distance) continue;
            var axis = result.PenetrationAxis;
            var overlapping = result.Fraction <= 0 && result.PenetrationDepth > 1e-4f;
            var normal = axis.LengthSquared() > 1e-12f ? -Vector3.Normalize(axis) : -direction;
            nearest = new SweepHit(item, distance, normal, result.ContactPointOn2, overlapping);
        }
        return nearest;
    }

    /// <summary>Every object a shape sitting at a pose is touching, other than <paramref name="ignore"/>.</summary>
    internal List<Entity> Touching(Shape shape, Vector3 position, Quaternion rotation, Entity? ignore, bool hitTriggers, int layerMask)
    {
        EnsureTerrainAlong(position, position, 3f);
        EnsurePaintedAlong(position, Vector3.Zero, 0, ReachOf(shape));
        var found = new List<CollideShapeResult>();
        var settings = new CollideShapeSettings { BackFaceMode = BackFaceMode.CollideWithBackFaces };
        var transform = JoltPose(position, rotation);
        _system.NarrowPhaseQuery.CollideShape(shape, Vector3.One, transform, settings, Vector3.Zero, CollisionCollectorType.AllHit, found);
        var entities = new List<Entity>();
        foreach (var result in found)
            if (Wanted(result.BodyID2, hitTriggers, ignore, layerMask, out var item) && !entities.Contains(item.Entity)) entities.Add(item.Entity);
        return entities;
    }

    readonly HashSet<(Entity, Entity)> _ignored = [];

    internal void IgnoreCollision(Entity a, Entity b, bool ignore)
    {
        if (ignore) _ignored.Add(Key(a, b));
        else _ignored.Remove(Key(a, b));
        // Contacts already made stay in the simulation's cache; shaking the pair loose lets the change take hold.
        foreach (var entity in new[] { a, b })
            if (_items.TryGetValue(entity, out var item) && item.Body is { } body && item.Mobility != Mobility.Static) _bodies.InvalidateContactCache(body.ID);
    }

    /// <summary>Pushes a body at a point (not its centre), so it also spins: a hit on the corner of a crate.</summary>
    internal void AddImpulseAt(Rigidbody rigidbody, Vector3 impulse, Vector3 point)
    {
        if (ItemOf(rigidbody) is not { Mobility: Mobility.Dynamic, Body: { } body }) return;
        _bodies.AddImpulse(body.ID, impulse, point);
        _bodies.ActivateBody(body.ID);
    }
}
