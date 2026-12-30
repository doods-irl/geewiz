using System.Numerics;
using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>Where a <see cref="CharacterController"/> was stopped by something during a move.</summary>
[Flags]
public enum ControllerFlags
{
    None = 0,
    /// <summary>Walked into a wall or steep slope.</summary>
    Sides = 1,
    /// <summary>Bumped its head.</summary>
    Above = 2,
    /// <summary>Is on the ground.</summary>
    Below = 4,
}

/// <summary>
/// Walks a character through the world: an upright capsule that slides along walls instead of sticking to them, climbs stairs and
/// small ledges, walks up slopes (but not ones steeper than <see cref="SlopeLimit"/>), stays on the ground going downhill, and falls
/// and jumps. It isn't pushed around by physics; it moves where scripts tell it to, stopped by what's solid. Scripts call
/// <see cref="SimpleMove"/> each frame with the speed they want (gravity and jumping are handled), or <see cref="Move"/> for full control.
/// Physics objects it walks into are pushed along (<see cref="PushStrength"/>). Give the object a capsule Collider and a kinematic
/// Rigidbody too if physics objects should also bump into it.
/// </summary>
public sealed class CharacterController : Component
{
    /// <summary>The capsule's height, tip to tip, in metres.</summary>
    public float Height { get; set; } = 1.8f;

    public float Radius { get; set; } = 0.35f;

    /// <summary>The capsule's middle, relative to the object's position.</summary>
    public Vector3 Center { get; set; }

    /// <summary>The steepest ground it can walk up, in degrees. Steeper slopes are slid down, like walls.</summary>
    public float SlopeLimit { get; set; } = 45f;

    /// <summary>How tall a ledge or stair it can step up onto, in metres.</summary>
    public float StepHeight { get; set; } = 0.35f;

    /// <summary>A small gap kept between the capsule and what it touches, so it never gets stuck in surfaces.</summary>
    public float SkinWidth { get; set; } = 0.02f;

    /// <summary>Stay on the ground when walking downhill or down stairs, instead of dropping off each step (within <see cref="StepHeight"/>).</summary>
    public bool SnapToGround { get; set; } = true;

    /// <summary>
    /// "Coyote time": how long after walking off an edge <see cref="Jump"/> still works, in seconds. Players press jump slightly late all the time, and a grace of a tenth
    /// of a second makes the jump feel fair. 0 turns it off. It can't be used twice: once you have jumped you must land first.
    /// </summary>
    public float CoyoteTime { get; set; } = 0.1f;

    /// <summary>
    /// How hard it pushes physics objects it walks into, in newtons. They go no faster than it walks; heavier ones get going more slowly, and ones whose
    /// grip on the ground is stronger than this stay put (400 moves up to about 80 kg at ordinary friction). It only pushes sideways, never up, and never
    /// what it stands on. 0 turns it off.
    /// </summary>
    public float PushStrength { get; set; } = 400f;

    /// <summary>
    /// Goes along with what it stands on: lifts, moving platforms, turntables, and anything heavy that physics moves (<see cref="CarriedFrom"/> kilograms and up).
    /// Jumping off keeps the platform's speed.
    /// </summary>
    public bool RidePlatforms { get; set; } = true;

    /// <summary>Loose things lighter than this don't carry it, so it doesn't get swept along by a crate it stands on.</summary>
    internal const float CarriedFrom = 80;

    /// <summary>The fastest a push makes anything go, in metres per second, so one big <see cref="Move"/> doesn't fire things off.</summary>
    internal const float FastestPush = 10f;

    // ---------------------------------------------------------------- state

    /// <summary>On the ground (walkable) after the last move.</summary>
    [JsonIgnore, Hide] public bool IsGrounded { get; private set; }

    /// <summary>Which way the ground faces under it (straight up on flat ground).</summary>
    [JsonIgnore, Hide] public Vector3 GroundNormal { get; private set; } = Vector3.UnitY;

    /// <summary>What it's standing on.</summary>
    [JsonIgnore, Hide] public Entity? GroundEntity { get; private set; }

    /// <summary>What the last move bumped into.</summary>
    [JsonIgnore, Hide] public ControllerFlags Flags { get; private set; }

    /// <summary>The last thing it walked into from the side (a wall), and which way that wall faces.</summary>
    [JsonIgnore, Hide] public Entity? WallEntity { get; private set; }
    [JsonIgnore, Hide] public Vector3 WallNormal { get; private set; }

    /// <summary>How fast it actually moved in the last move, metres per second (less than asked when something was in the way).</summary>
    [JsonIgnore, Hide] public Vector3 Velocity { get; private set; }

    /// <summary>Up or down speed from gravity and jumps, for <see cref="SimpleMove"/>.</summary>
    [JsonIgnore, Hide] public float VerticalSpeed { get; set; }

    /// <summary>How fast what it stands on is carrying it, in metres a second.</summary>
    [JsonIgnore, Hide] public Vector3 PlatformVelocity { get; private set; }

    Vector3 _thrown;
    Hold? _platform;
    long _carriedAt = -1;

    float _sinceGrounded = float.MaxValue / 2; // not "just left the ground" until it has been on it
    bool _jumpedSinceGrounded;

    /// <summary>The capsule's middle in the world.</summary>
    public Vector3 WorldCenter => (Entity?.Transform.WorldPosition() ?? Vector3.Zero) + Center;

    /// <summary>Where its feet are.</summary>
    public Vector3 Feet => WorldCenter - new Vector3(0, Height / 2, 0);

    float WalkableY => MathF.Cos(float.DegreesToRadians(Math.Clamp(SlopeLimit, 0, 89.9f)));

    float R => MathF.Max(Radius, 0.01f);
    float H => MathF.Max(Height, 2 * R + 0.01f);

    /// <summary>The layers this character is stopped by (the layer collision matrix, from its object's layer).</summary>
    int Stoppers => Physics.World?.CollidesWith(Entity?.Layer ?? 0) ?? Layers.All;

    PhysicsWorld.CapsuleHit? Cast(Vector3 from, Vector3 direction, float distance) =>
        Physics.World?.CapsuleCast(from, R, H, direction, distance, Entity, layerMask: Stoppers, skip: PassThrough);

    bool Overlaps(Vector3 at) => Physics.World is { } world && world.CapsuleOverlap(at, R, H, Entity, layerMask: Stoppers) is var met && (PassThrough is { } passes ? met.Any(e => !passes(e)) : met.Count > 0);

    /// <summary>Things its moves aren't stopped by: what moves it sees to those itself.</summary>
    internal Func<Entity, bool>? PassThrough;

    /// <summary>
    /// Which way the surface faces where the capsule touched it. A rounded capsule meeting a ledge's corner reports a tilted normal; the
    /// surface just beyond the corner is what counts for standing, so it's read with a thin probe there.
    /// </summary>
    Vector3 SurfaceNormal(PhysicsWorld.CapsuleHit hit)
    {
        var sideways = new Vector3(hit.Normal.X, 0, hit.Normal.Z);
        if (sideways.LengthSquared() < 1e-6f || hit.Normal.Y >= 0.99f) return hit.Normal;
        sideways = Vector3.Normalize(sideways);
        var from = hit.Point - sideways * 0.02f + Vector3.UnitY * 0.1f;
        return Physics.World?.CapsuleCast(from, 0.01f, 0.04f, -Vector3.UnitY, 0.25f, Entity, layerMask: Stoppers) is { Overlapping: false } surface ? surface.Normal : hit.Normal;
    }

    /// <summary>How far to go to stop a skin's width short of what a cast hit, so the capsule never ends up touching (and sticking to) surfaces.</summary>
    float Travel(PhysicsWorld.CapsuleHit hit) => MathF.Max(hit.Distance - SkinWidth, 0);

    // ---------------------------------------------------------------- moving

    /// <summary>A place on a thing, that goes where the thing goes: as physics has it, which is what sweeps are stopped by.</summary>
    internal readonly record struct Hold(Entity On, Vector3 Local, Vector3 Was, Quaternion Turned)
    {
        public static Hold At(Entity on, Vector3 point)
        {
            var (position, rotation) = Physics.World?.PoseOf(on) ?? (Vector3.Zero, Quaternion.Identity);
            return new(on, Vector3.Transform(point - position, Quaternion.Conjugate(rotation)), point, rotation);
        }

        /// <summary>Whether the thing is still there.</summary>
        public bool Stands => On.Scene is not null && On.IsActiveInHierarchy();

        public Vector3 Now => Physics.World?.PoseOf(On) is var (position, rotation) ? position + Vector3.Transform(Local, rotation) : Was;

        /// <summary>How far it has turned about the vertical since, in degrees.</summary>
        public float Yaw
        {
            get
            {
                if (Physics.World?.PoseOf(On) is not var (_, rotation) || rotation == Turned) return 0;
                var by = rotation * Quaternion.Conjugate(Turned);
                return 2 * MathF.Atan2(by.Y, by.W) * 180 / MathF.PI is var turn && turn > 180 ? turn - 360 : turn < -180 ? turn + 360 : turn;
            }
        }
    }

    /// <summary>Goes where what it stands on has gone since it last moved.</summary>
    void Ride(float dt)
    {
        if (_platform is not { } held || !held.Stands || Entity is not { } entity)
        {
            (_platform, PlatformVelocity) = (null, default);
            return;
        }
        var by = held.Now - held.Was;
        var turn = held.Yaw;
        if (by.LengthSquared() < 1e-12f && MathF.Abs(turn) < 1e-4f)
        {
            if (_carriedAt != Time.Frame) PlatformVelocity = default;
            return;
        }
        var center = WorldCenter;
        _platform = Hold.At(held.On, held.Now);
        if (by.Length() > 5) { PlatformVelocity = default; return; }    // it was put somewhere else, not moved there
        (PlatformVelocity, _carriedAt) = (by / dt, Time.Frame);
        var to = center + by;
        if (Overlaps(to)) to = Depenetrate(to) ?? center + new Vector3(0, by.Y, 0);
        if (Overlaps(to)) return;                                       // carried against something: it stays, and the platform slides on
        entity.Transform.SetWorldPosition(entity.Transform.WorldPosition() + (to - center));
        if (MathF.Abs(turn) > 1e-4f) entity.Transform.Rotation += new Vector3(0, turn, 0);
    }

    /// <summary>Remembers what it stands on now, to go along with it.</summary>
    void Board()
    {
        _platform = RidePlatforms && IsGrounded && GroundEntity is { } ground && (ground.Get<Rigidbody>() is not { Enabled: true, IsKinematic: false } body || body.Mass >= CarriedFrom)
            ? Hold.At(ground, WorldCenter) : null;
    }

    /// <summary>Puts its middle at a place, off the ground, for moves that go where they are told (up a ledge, along a ladder).</summary>
    internal void Place(Vector3 center)
    {
        if (Entity is not { } entity) return;
        var by = center - WorldCenter;
        entity.Transform.SetWorldPosition(entity.Transform.WorldPosition() + by);
        (IsGrounded, GroundEntity, GroundNormal, Flags, _platform) = (false, null, Vector3.UnitY, ControllerFlags.None, null);
        (VerticalSpeed, _thrown, _sinceGrounded, _jumpedSinceGrounded) = (0, default, float.MaxValue / 2, true);
        Velocity = by / (Time.Delta > 0 ? Time.Delta : 1f / 60);
    }

    /// <summary>Whether there's room for it at a place, as tall as it is or as tall as asked, standing where its feet would be.</summary>
    internal bool FitsAt(Vector3 feet, float height) =>
        Physics.World is not { } world || world.CapsuleOverlap(feet + new Vector3(0, height / 2, 0), R, MathF.Max(height, 2 * R + .01f), Entity, layerMask: Stoppers).Count == 0;

    /// <summary>A thin upright probe, for feeling where a ledge is.</summary>
    internal PhysicsWorld.CapsuleHit? Feel(Vector3 center, float radius, float height, Vector3 way, float distance) =>
        Physics.World?.CapsuleCast(center, radius, height, way, distance, Entity, layerMask: Stoppers);

    internal float WalkableNormal => WalkableY;

    /// <summary>
    /// Walks at <paramref name="velocity"/> (metres per second, sideways only: its Y is ignored) for this frame, with gravity pulling
    /// it down and <see cref="Jump"/>s lifting it. Call it every frame from Update. Returns whether it's on the ground.
    /// </summary>
    public bool SimpleMove(Vector3 velocity)
    {
        var dt = Time.Delta > 0 ? Time.Delta : 1f / 60;
        // On the ground, a little downward push keeps it pressed to slopes; in the air gravity speeds it up.
        if (IsGrounded && VerticalSpeed <= 0) VerticalSpeed = -2f;
        else VerticalSpeed += Physics.Gravity.Y * dt;
        var flags = Move(new Vector3(velocity.X + _thrown.X, VerticalSpeed, velocity.Z + _thrown.Z) * dt);
        _thrown *= MathF.Exp(-dt * (IsGrounded ? 9 : 1.5f));
        if (_thrown.LengthSquared() < .01f) _thrown = default;
        if (flags.HasFlag(ControllerFlags.Below) && VerticalSpeed < 0) VerticalSpeed = 0;
        if (flags.HasFlag(ControllerFlags.Above) && VerticalSpeed > 0) VerticalSpeed = 0;
        return IsGrounded;
    }

    /// <summary>Throws it, by a blow or a blast: in metres a second, on top of what <see cref="SimpleMove"/> is asked for, dying away as it slides along the ground.</summary>
    public void Throw(Vector3 velocity)
    {
        _thrown = new(velocity.X, 0, velocity.Z);
        if (velocity.Y <= 0) return;
        (VerticalSpeed, IsGrounded, _jumpedSinceGrounded) = (velocity.Y, false, true);
    }

    internal void Halt() => (VerticalSpeed, _thrown, _platform) = (0, default, null);

    /// <summary>Launches it upwards at <paramref name="speed"/> metres per second, if it's on the ground (or <paramref name="evenInTheAir"/>). Returns whether it jumped.</summary>
    public bool Jump(float speed, bool evenInTheAir = false)
    {
        var grace = !_jumpedSinceGrounded && CoyoteTime > 0 && _sinceGrounded <= CoyoteTime && VerticalSpeed <= 0;
        if (!IsGrounded && !grace && !evenInTheAir) return false;
        VerticalSpeed = speed + MathF.Max(PlatformVelocity.Y, 0);
        _thrown += PlatformVelocity with { Y = 0 };
        PlatformVelocity = default;
        IsGrounded = false;
        _jumpedSinceGrounded = true;
        return true;
    }

    /// <summary>
    /// Moves by <paramref name="motion"/> (metres) now: sideways first (sliding along walls, stepping up onto ledges), then up or down.
    /// Returns where it was stopped. No gravity is added; see <see cref="SimpleMove"/>.
    /// </summary>
    public ControllerFlags Move(Vector3 motion)
    {
        if (Entity is not { } entity) return ControllerFlags.None;
        var dt = Time.Delta > 0 ? Time.Delta : 1f / 60;
        Ride(dt);
        var start = WorldCenter;
        var center = start;
        // Stepping up is for walking: a moment after leaving the ground still counts (the capsule is lifted off it while riding over a ledge).
        var wasGrounded = IsGrounded || _sinceGrounded < 0.15f;
        var flags = ControllerFlags.None;
        WallEntity = null;

        if (Physics.World is null)
        {
            // No physics (outside Play mode): nothing to bump into.
            entity.Transform.SetWorldPosition(entity.Transform.WorldPosition() + motion);
            return ControllerFlags.None;
        }

        var horizontal = new Vector3(motion.X, 0, motion.Z);
        if (horizontal.LengthSquared() > 1e-10f) center = MoveSideways(center, horizontal, wasGrounded, ref flags, horizontal / dt);

        if (motion.Y > 1e-6f) center = MoveUp(center, motion.Y, ref flags);
        else center = MoveDown(center, -motion.Y, wasGrounded && SnapToGround, ref flags);

        // Where it ended up: on the ground, or not.
        IsGrounded = false;
        GroundEntity = null;
        if (motion.Y <= 1e-6f && Cast(center, -Vector3.UnitY, SkinWidth * 3) is { Overlapping: false } ground && SurfaceNormal(ground) is var surface && surface.Y >= WalkableY)
        {
            IsGrounded = true;
            GroundNormal = surface;
            GroundEntity = ground.Entity;
            flags |= ControllerFlags.Below;
        }
        else GroundNormal = Vector3.UnitY;

        entity.Transform.SetWorldPosition(entity.Transform.WorldPosition() + (center - start));
        _sinceGrounded = IsGrounded ? 0 : _sinceGrounded + dt;
        if (IsGrounded) _jumpedSinceGrounded = false;
        Velocity = (center - start) / dt;
        Flags = flags;
        Board();
        return flags;
    }

    /// <summary>
    /// Pushes a physics object it walked into at <paramref name="walk"/> metres per second. The capsule stops a skin's width short of things, so its
    /// kinematic body never touches them and physics can't do this by itself.
    /// </summary>
    void Push(Entity other, Vector3 normal, Vector3 walk)
    {
        if (PushStrength <= 0 || other == GroundEntity || other.Get<Rigidbody>() is not { Enabled: true, IsKinematic: false } body) return;
        var into = new Vector3(-normal.X, 0, -normal.Z);
        if (into.LengthSquared() < 1e-6f) return;
        into = Vector3.Normalize(into);
        var dt = Time.Delta > 0 ? Time.Delta : 1f / 60;
        var missing = MathF.Min(Vector3.Dot(walk, into), FastestPush) - Vector3.Dot(body.Velocity, into);
        if (missing > 0) body.AddVelocity(into * MathF.Min(missing, PushStrength * dt / MathF.Max(body.Mass, 1e-4f)));
    }

    /// <summary>
    /// Slides along what's in the way. Steps up onto low ledges when walking on the ground. Physics objects in the way are pushed when it is
    /// walking, at <paramref name="walk"/> metres per second.
    /// </summary>
    Vector3 MoveSideways(Vector3 center, Vector3 move, bool wasGrounded, ref ControllerFlags flags, Vector3 walk = default)
    {
        var remaining = move;
        Vector3? previous = null;
        for (var i = 0; i < 5 && remaining.LengthSquared() > 1e-10f; i++)
        {
            var length = remaining.Length();
            var direction = remaining / length;
            var hit = Cast(center, direction, length);
            if (hit is null)
            {
                center += remaining;
                break;
            }
            if (hit.Value.Overlapping)
            {
                var freed = Depenetrate(center);
                if (freed is null) break; // wedged: stay put
                center = freed.Value;
                continue;
            }

            var found = hit.Value;
            center += direction * Travel(found);
            remaining = direction * MathF.Max(length - Travel(found), 0); // the skin's gap isn't distance walked
            var normal = found.Normal;
            var walkable = normal.Y >= WalkableY;

            // The rounded bottom of the capsule meeting the top corner of a low ledge: lift up onto it and carry on.
            var feetY = center.Y - H / 2;
            if (!walkable && wasGrounded && StepHeight > 0 && normal.Y > 0.03f && found.Point.Y - feetY <= StepHeight + 0.01f && SurfaceNormal(found).Y >= WalkableY)
            {
                var rise = Math.Clamp(found.Point.Y - feetY + SkinWidth, SkinWidth, StepHeight);
                var room = Cast(center, Vector3.UnitY, rise);
                if (room is null || Travel(room.Value) >= rise - 1e-4f)
                {
                    center += Vector3.UnitY * rise;
                    continue; // the same motion again, from up on the ledge
                }
            }

            if (!walkable)
            {
                if (wasGrounded && StepHeight > 0 && normal.Y > -0.3f && TryStep(ref center, remaining, direction, ref flags)) return center;
                flags |= ControllerFlags.Sides;
                (WallEntity, WallNormal) = (found.Entity, normal);
                Push(found.Entity, normal, walk);
            }

            if (walkable)
            {
                // A ramp: carry on along it.
                remaining -= normal * Vector3.Dot(remaining, normal);
                previous = null;
            }
            else
            {
                var wall = new Vector3(normal.X, 0, normal.Z);
                wall = wall.LengthSquared() > 1e-8f ? Vector3.Normalize(wall) : normal;
                if (previous is { } other && Vector3.Dot(wall, other) < 0.99f)
                {
                    // Two walls meeting (a corner): slide along the crease between them, not back and forth.
                    var crease = Vector3.Cross(other, wall);
                    crease.Y = 0;
                    remaining = crease.LengthSquared() > 1e-8f ? Vector3.Normalize(crease) * Vector3.Dot(remaining, Vector3.Normalize(crease)) : Vector3.Zero;
                }
                else if (Vector3.Dot(remaining, wall) < 0) remaining -= wall * Vector3.Dot(remaining, wall);
                previous = wall;
            }
        }
        return center;
    }

    /// <summary>
    /// Up onto a ledge: lift by the step height, move on over it, and settle onto the surface found there, if it's walkable ground
    /// and there's room. The surface is read by thin probes under the capsule's middle and leading edge, so the capsule's rounded
    /// bottom catching the ledge's corner doesn't count as a slope.
    /// </summary>
    bool TryStep(ref Vector3 center, Vector3 remaining, Vector3 direction, ref ControllerFlags flags)
    {
        var lift = Cast(center, Vector3.UnitY, StepHeight);
        var up = lift is { } ceiling ? Travel(ceiling) : StepHeight;
        if (up < SkinWidth) return false;
        var raised = center + Vector3.UnitY * up;

        var length = MathF.Max(remaining.Length(), R + SkinWidth * 2); // far enough that the middle of the capsule ends up over the ledge
        var across = Cast(raised, direction, length);
        var forward = across is { } wall ? Travel(wall) : length;
        if (forward < 0.02f) return false; // still blocked up there: it's a wall, not a step
        var over = raised + direction * forward;

        // The highest walkable surface under the middle and the front of the capsule, within the step's reach.
        var feet = over.Y - H / 2;
        var best = float.NegativeInfinity;
        foreach (var probeAt in new[] { over })
        {
            var from = new Vector3(probeAt.X, feet + 0.05f, probeAt.Z);
            if (Physics.World?.CapsuleCast(from, 0.02f, 0.06f, -Vector3.UnitY, up + 0.1f, Entity, layerMask: Stoppers) is { Overlapping: false } surface && surface.Normal.Y >= WalkableY)
                best = MathF.Max(best, from.Y - surface.Distance - 0.03f);
        }
        if (float.IsNegativeInfinity(best)) return false;

        var landed = new Vector3(over.X, best + SkinWidth + H / 2, over.Z);
        if (landed.Y > raised.Y + 1e-3f || landed.Y < center.Y - 0.05f || Overlaps(landed)) return false;
        center = landed;
        flags |= ControllerFlags.Below;
        return true;
    }

    Vector3 MoveUp(Vector3 center, float distance, ref ControllerFlags flags)
    {
        if (Cast(center, Vector3.UnitY, distance) is { } ceiling)
        {
            flags |= ControllerFlags.Above;
            return center + Vector3.UnitY * (ceiling.Overlapping ? 0 : Travel(ceiling));
        }
        return center + Vector3.UnitY * distance;
    }

    /// <summary>Down by <paramref name="distance"/>; with <paramref name="snap"/>, also on down to ground a step below (walking downhill or down stairs).</summary>
    Vector3 MoveDown(Vector3 center, float distance, bool snap, ref ControllerFlags flags)
    {
        var reach = distance + (snap ? StepHeight : 0);
        if (reach <= 1e-6f) return center;
        if (Cast(center, -Vector3.UnitY, reach) is not { } hit)
            return center - Vector3.UnitY * distance; // nothing below: fall (the snap range found nothing to snap to)
        if (hit.Overlapping) return center;

        center -= Vector3.UnitY * Travel(hit);
        if (SurfaceNormal(hit).Y >= WalkableY)
        {
            flags |= ControllerFlags.Below;
            return center;
        }

        // Too steep to stand on: slide down it for the rest of the fall.
        var left = distance - Travel(hit);
        if (left > 1e-5f)
        {
            var down = -Vector3.UnitY * left;
            var along = down - hit.Normal * Vector3.Dot(down, hit.Normal);
            var dummy = ControllerFlags.None;
            center = MoveSideways(center, along, wasGrounded: false, ref dummy);
            flags |= dummy & ControllerFlags.Sides;
        }
        return center;
    }

    /// <summary>Starting inside something (a wall moved onto it): lifts out if there's room above, else gives up.</summary>
    Vector3? Depenetrate(Vector3 center)
    {
        for (var lift = 0.03f; lift <= 0.4f; lift += 0.03f)
            if (!Overlaps(center + Vector3.UnitY * lift)) return center + Vector3.UnitY * lift;
        return null;
    }
}
