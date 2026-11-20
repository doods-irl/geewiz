using System.Numerics;
using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>
/// One wheel: a spring and damper, a patch of rubber that grips, and a wheel that spins. Put it on its own object under a body with a
/// <see cref="Rigidbody"/> (the object's position is where the wheel sits at rest) and give the same object a MeshRenderer: the tyre
/// draws that mesh dropping and rising on its suspension, steering and spinning, without moving the object itself. It pushes the body
/// where it touches the ground, so tyres work on their own: set <see cref="DriveTorque"/>, <see cref="BrakeTorque"/> and
/// <see cref="SteerAngle"/> from a script for a trike, a hovercraft's skids or a rolling cart, or put a <see cref="Car"/> above them to do
/// the engine, gearbox and steering.
/// </summary>
public sealed class Tyre : Component, IVisualPose
{
    // ---------------------------------------------------------------- the wheel

    /// <summary>Metres from the middle of the wheel to the ground.</summary>
    public float Radius { get; set; } = 0.35f;

    /// <summary>How wide the tread is (for the Scene view's outline).</summary>
    public float Width { get; set; } = 0.25f;

    /// <summary>Kilograms. Decides how hard the wheel is to spin up or stop; a light wheel responds faster.</summary>
    public float WheelMass { get; set; } = 20;

    /// <summary>Turns the mesh so its axle points along the object's X axis (degrees). A cylinder stands up, so it needs (0, 0, 90).</summary>
    public Vector3 MeshRotation { get; set; }

    // ---------------------------------------------------------------- the suspension

    /// <summary>How far the wheel can move from fully dropped to fully squashed, in metres. At rest it sits half way.</summary>
    public float SuspensionTravel { get; set; } = 0.3f;

    /// <summary>Newtons of push per metre squashed. About a quarter of the car's weight in newtons over the sag you want: 35000 sags a 1200 kg car a few centimetres.</summary>
    public float SpringRate { get; set; } = 35000;

    /// <summary>Newton-seconds per metre of squash speed: stops the car bouncing. About half of the critical value (2 × √(spring × weight per wheel in kg)) is comfortable.</summary>
    public float Damper { get; set; } = 3500;

    // ---------------------------------------------------------------- the grip

    /// <summary>How well the rubber holds, as a friction coefficient, on ground whose collider Friction is 0.5. A slippery or sticky surface changes it.</summary>
    public float Grip { get; set; } = 1.1f;

    /// <summary>How much of the grip is left when sliding (0..1): lower is a sharper break-away.</summary>
    public float SlideGrip { get; set; } = 0.85f;

    /// <summary>How far the wheel can spin faster or slower than the ground moves under it before grip peaks (a fraction).</summary>
    public float PeakSlipRatio { get; set; } = 0.12f;

    /// <summary>How far sideways to its heading the wheel can slide before grip peaks, in degrees.</summary>
    public float PeakSlipAngle { get; set; } = 9;

    /// <summary>The share of the load that slows a rolling wheel.</summary>
    public float RollingResistance { get; set; } = 0.015f;

    /// <summary>Which layers count as ground.</summary>
    public int LayerMask { get; set; } = Layers.All;

    // ---------------------------------------------------------------- its part in a car

    /// <summary>How much a <see cref="Car"/>'s steering turns this wheel: 1 for a front wheel, 0 for a rear one, negative to steer the other way (four-wheel steering).</summary>
    public float SteerFactor { get; set; }

    /// <summary>This wheel's share of the engine's power, against the other driven wheels (0: not driven).</summary>
    public float DriveShare { get; set; }

    /// <summary>This wheel's share of the brakes.</summary>
    public float BrakeShare { get; set; } = 1;

    /// <summary>This wheel's share of the handbrake (rear wheels, usually).</summary>
    public float HandbrakeShare { get; set; }

    // ---------------------------------------------------------------- what drives it (set from a script, or by a Car)

    /// <summary>Which way the wheel is turned, in degrees: positive to the right.</summary>
    [JsonIgnore, Hide] public float SteerAngle { get; set; }

    /// <summary>Twist at the axle (newton-metres) that spins the wheel forward; negative for reverse. Stays what you set until you change it.</summary>
    [JsonIgnore, Hide] public float DriveTorque { get; set; }

    /// <summary>Braking torque (newton-metres, 0 or more): slows the wheel and holds it still.</summary>
    [JsonIgnore, Hide] public float BrakeTorque { get; set; }

    /// <summary>An extra push on the spring, from an anti-roll bar (newtons). A <see cref="Car"/> sets it.</summary>
    [JsonIgnore, Hide] public float AntiRollForce { get; set; }

    // ---------------------------------------------------------------- what it is doing (read from scripts)

    /// <summary>Touching the ground.</summary>
    [JsonIgnore, Hide] public bool IsGrounded { get; private set; }

    /// <summary>How far the spring is squashed, in metres (0: fully dropped).</summary>
    [JsonIgnore, Hide] public float Compression { get; private set; }

    /// <summary>How hard the wheel presses on the ground, in newtons.</summary>
    [JsonIgnore, Hide] public float Load { get; private set; }

    /// <summary>How much faster the tyre's surface moves than the ground under it, as a fraction (negative: braking; large: wheelspin or a lock-up).</summary>
    [JsonIgnore, Hide] public float SlipRatio { get; private set; }

    /// <summary>How far sideways the wheel slides, in radians.</summary>
    [JsonIgnore, Hide] public float SlipAngle { get; private set; }

    /// <summary>Past the peak of grip: the tyre is skidding or spinning (for skid marks, smoke and screeching).</summary>
    [JsonIgnore, Hide] public bool IsSkidding { get; private set; }

    /// <summary>How fast the wheel spins, in turns per minute (negative when rolling backwards).</summary>
    [JsonIgnore, Hide] public float Rpm => _spin * 60 / MathF.Tau;

    /// <summary>Where the tyre touches the ground, in the world, and which way the ground faces there.</summary>
    [JsonIgnore, Hide] public Vector3 ContactPoint { get; private set; }

    [JsonIgnore, Hide] public Vector3 ContactNormal { get; private set; } = Vector3.UnitY;

    /// <summary>What it is standing on, or null.</summary>
    [JsonIgnore, Hide] public Entity? Ground { get; private set; }

    /// <summary>The most twist at the axle (newton-metres) the tyre can pass to the ground right now before it spins: grip × load × radius.</summary>
    [JsonIgnore, Hide] public float TractionLimit { get; private set; }

    /// <summary>The push along and across the wheel, in newtons.</summary>
    [JsonIgnore, Hide] public Vector2 Force { get; private set; }

    /// <summary>The body this tyre pushes: the nearest Rigidbody on this object or above it.</summary>
    [JsonIgnore, Hide] public Rigidbody? Body => BodyOf(Entity);

    /// <summary>The middle of the wheel in the world, as drawn.</summary>
    [JsonIgnore, Hide]
    public Vector3 WheelCentre
    {
        get
        {
            if (Entity is not { } entity) return Vector3.Zero;
            var world = entity.Transform.WorldMatrix();
            return world.Translation - Up(world) * (_drop - RestDrop);
        }
    }

    // ---------------------------------------------------------------- the live state

    float _spin;          // radians per second
    float _spinAngle;     // how far round it has turned, for drawing
    float _drop;          // how far below the top of the spring the wheel's middle is
    bool _started, _warnedBody;
    float _steerNow;

    /// <summary>How far below the top of the spring the wheel hangs at rest: half the travel.</summary>
    float RestDrop => SuspensionTravel * 0.5f;

    static Vector3 Up(Matrix4x4 world)
    {
        var up = Vector3.TransformNormal(Vector3.UnitY, world);
        return up.LengthSquared() > 1e-10f ? Vector3.Normalize(up) : Vector3.UnitY;
    }

    /// <summary>The nearest Rigidbody on an object or above it: the body a tyre or a car works on.</summary>
    public static Rigidbody? BodyOf(Entity? entity)
    {
        for (var current = entity; current is not null; current = current.Parent)
            if (current.Get<Rigidbody>() is { } body) return body;
        return null;
    }

    static bool IsUnder(Entity? entity, Entity? ancestor)
    {
        for (var current = entity; current is not null; current = current.Parent)
            if (current == ancestor) return true;
        return false;
    }

    // ---------------------------------------------------------------- how it looks

    /// <inheritdoc/>
    public Matrix4x4? Pose
    {
        get
        {
            var rest = MeshRotation == Vector3.Zero ? Matrix4x4.Identity
                : Matrix4x4.CreateFromQuaternion(Quaternion.CreateFromYawPitchRoll(float.DegreesToRadians(MeshRotation.Y), float.DegreesToRadians(MeshRotation.X), float.DegreesToRadians(MeshRotation.Z)));
            var spin = Matrix4x4.CreateRotationX(_spinAngle);
            var steer = Matrix4x4.CreateRotationY(-float.DegreesToRadians(_steerNow));
            var drop = Matrix4x4.CreateTranslation(0, -(_drop - RestDrop), 0);
            return rest * spin * steer * drop;
        }
    }

    // ---------------------------------------------------------------- the simulation

    /// <summary>One fixed physics step: find the ground, push the body, spin the wheel.</summary>
    internal void Step(float dt)
    {
        if (Entity is not { } entity || dt <= 0) return;
        if (!_started) { _drop = RestDrop; _started = true; }
        _steerNow = SteerAngle;

        var body = Body;
        if (body is null)
        {
            if (!_warnedBody) { Core.Log.Warning($"The tyre on \"{entity.Name}\" has no Rigidbody on it or above it to push, so it does nothing."); _warnedBody = true; }
            Idle(dt);
            return;
        }

        var world = entity.Transform.WorldMatrix();
        var up = Up(world);
        var mount = world.Translation + up * RestDrop; // the top of the spring
        var rayLength = SuspensionTravel + Radius;

        if (!FindGround(body, mount, -up, rayLength, out var hit))
        {
            Idle(dt);
            return;
        }

        var normal = Vector3.Dot(hit.Normal, up) > 0.05f ? hit.Normal : up;
        var groundBody = BodyOf(hit.Entity) is { } other && other != body ? other : null;
        var contact = hit.Point;

        // ---- the spring
        var squash = SuspensionTravel - (hit.Distance - Radius);
        _drop = Math.Clamp(hit.Distance - Radius, 0, SuspensionTravel);
        var groundVelocity = groundBody?.GetPointVelocity(contact) ?? Vector3.Zero;
        var squashSpeed = -Vector3.Dot(body.GetPointVelocity(mount) - groundVelocity, up);
        var spring = SpringRate * MathF.Max(squash, 0) + Damper * squashSpeed + AntiRollForce;
        if (squash > SuspensionTravel) spring += SpringRate * 10 * (squash - SuspensionTravel); // the bump stop
        var load = MathF.Max(0, spring);
        body.AddForceAtPosition(up * load, mount);
        if (groundBody is { IsKinematic: false }) groundBody.AddForceAtPosition(-up * load, contact);

        // ---- which way the wheel points on the ground, and how the ground slides past it
        var forward = Vector3.TransformNormal(-Vector3.UnitZ, world);
        forward -= normal * Vector3.Dot(forward, normal);
        if (forward.LengthSquared() < 1e-8f) { Idle(dt); return; }
        forward = Vector3.Normalize(Vector3.Transform(Vector3.Normalize(forward), Quaternion.CreateFromAxisAngle(normal, -float.DegreesToRadians(SteerAngle))));
        var right = Vector3.Normalize(Vector3.Cross(forward, normal));

        var velocity = body.GetPointVelocity(contact) - groundVelocity;
        float along = Vector3.Dot(velocity, forward), across = Vector3.Dot(velocity, right);

        var gravity = MathF.Max(Physics.Gravity.Length(), 1);
        var surface = Math.Clamp((hit.Entity.Get<Collider>()?.Friction ?? 0.5f) / 0.5f, 0.1f, 3f);
        var ctx = new Contact(along, across, load, Grip * surface * load, MathF.Max(load / gravity, 1), dt);

        // ---- the wheel: spun by the engine, braked, and turned by the ground, solved together so even a light wheel is steady
        var inertia = MathF.Max(0.5f * WheelMass * Radius * Radius, 1e-3f);
        _spin = SolveSpin(_spin, ctx, inertia);

        var (fx, fy) = Forces(_spin, ctx);
        var rolling = MathF.Min(RollingResistance * load, ctx.Mass * MathF.Abs(along) / dt);
        fx -= MathF.Sign(along) * rolling;
        body.AddForceAtPosition(forward * fx + right * fy, contact);
        if (groundBody is { IsKinematic: false }) groundBody.AddForceAtPosition(-(forward * fx + right * fy), contact);
        _spinAngle = (_spinAngle + _spin * dt) % MathF.Tau;

        var denominator = MathF.Max(MathF.Abs(along), LowSpeed);
        (IsGrounded, Compression, Load, Ground, ContactPoint, ContactNormal) = (true, Math.Clamp(squash, 0, SuspensionTravel), load, hit.Entity, contact, normal);
        SlipRatio = (_spin * Radius - along) / denominator;
        SlipAngle = MathF.Atan(across / denominator);
        Force = new Vector2(fx, fy);
        TractionLimit = ctx.MaxForce * Radius;
        IsSkidding = Combined(SlipRatio, MathF.Tan(SlipAngle)) > 1.15f;
    }

    /// <summary>
    /// The wheel's speed at the end of the step, where the engine's twist, the brake and the ground's push balance against its inertia. The ground's push
    /// changes very quickly with the wheel's speed, so this is found by bisection (it can't overshoot) rather than by stepping forwards.
    /// </summary>
    float SolveSpin(float start, Contact c, float inertia)
    {
        var brake = MathF.Max(0, BrakeTorque);
        // In one step the wheel can't change faster than the strongest twists could make it.
        var span = (MathF.Abs(DriveTorque) + Radius * c.MaxForce + brake) * c.Dt / inertia + 1e-3f;
        float lo = start - span, hi = start + span;
        for (var i = 0; i < 30; i++)
        {
            var mid = (lo + hi) / 2;
            var balance = inertia * (mid - start) / c.Dt + Radius * Forces(mid, c).Along - DriveTorque + (mid == 0 ? 0 : brake * MathF.Sign(mid));
            if (balance > 0) hi = mid; else lo = mid;
        }
        var result = (lo + hi) / 2;
        return brake > 0 && MathF.Abs(result) < span * 1e-5f ? 0 : result;
    }

    /// <summary>Not touching anything: the wheel hangs, and spins freely under what drives and brakes it.</summary>
    void Idle(float dt)
    {
        _drop = Math.Min(SuspensionTravel, _drop + dt * 3); // drops back to full extension
        var inertia = MathF.Max(0.5f * WheelMass * Radius * Radius, 1e-3f);
        var free = _spin + DriveTorque * dt / inertia;
        var brake = MathF.Max(0, BrakeTorque) * dt / inertia;
        _spin = MathF.Abs(free) <= brake ? 0 : free - MathF.Sign(free) * brake;
        _spinAngle = (_spinAngle + _spin * dt) % MathF.Tau;
        (IsGrounded, Compression, Load, Ground, SlipRatio, SlipAngle, IsSkidding, Force, TractionLimit) = (false, 0, 0, null, 0, 0, false, Vector2.Zero, 0);
    }

    bool FindGround(Rigidbody body, Vector3 origin, Vector3 direction, float length, out RayHit hit)
    {
        hit = default;
        var best = float.MaxValue;
        foreach (var candidate in Physics.RaycastAll(origin, direction, length, false, LayerMask))
        {
            if (IsUnder(candidate.Entity, body.Entity) || candidate.Distance >= best) continue; // its own body isn't ground
            (hit, best) = (candidate, candidate.Distance);
        }
        return best < float.MaxValue;
    }

    // ---------------------------------------------------------------- the rubber

    /// <summary>What the ground is doing under the tyre this step.</summary>
    readonly record struct Contact(float Along, float Across, float Load, float MaxForce, float Mass, float Dt);

    /// <summary>Below this speed (m/s) slip is measured against it, so a standing car doesn't divide by nothing.</summary>
    const float LowSpeed = 2f;

    /// <summary>
    /// The push the ground gives the tyre along and across it, for a wheel spinning at <paramref name="spin"/>: grip rises with slip to a peak and
    /// falls to the sliding level, shared between the two directions (a tyre can't give all its grip to both). A push can never reverse the car's
    /// motion within a step, so nothing jitters when it comes to rest.
    /// </summary>
    (float Along, float Across) Forces(float spin, Contact c)
    {
        var denominator = MathF.Max(MathF.Abs(c.Along), LowSpeed);
        var ratio = (spin * Radius - c.Along) / denominator;
        var tangent = c.Across / denominator;
        var slipX = ratio / MathF.Max(PeakSlipRatio, 1e-3f);
        var slipY = tangent / MathF.Tan(float.DegreesToRadians(MathF.Max(PeakSlipAngle, 0.5f)));
        var magnitude = MathF.Sqrt(slipX * slipX + slipY * slipY);
        if (magnitude < 1e-6f) return (0, 0);
        var share = Curve(magnitude) * c.MaxForce;
        float along = share * slipX / magnitude, across = -share * slipY / magnitude;

        // Only what opposes the motion is held back, so it stops at rest rather than overshooting; pushing forward is free.
        var limitAlong = c.Mass * MathF.Abs(c.Along) / c.Dt;
        var limitAcross = c.Mass * MathF.Abs(c.Across) / c.Dt;
        if (MathF.Sign(along) != MathF.Sign(c.Along) && c.Along != 0) along = MathF.Sign(along) * MathF.Min(MathF.Abs(along), limitAlong);
        if (MathF.Abs(across) > limitAcross) across = MathF.Sign(across) * limitAcross;
        return (along, across);
    }

    float Combined(float ratio, float tangent)
    {
        var x = ratio / MathF.Max(PeakSlipRatio, 1e-3f);
        var y = tangent / MathF.Tan(float.DegreesToRadians(MathF.Max(PeakSlipAngle, 0.5f)));
        return MathF.Sqrt(x * x + y * y);
    }

    /// <summary>Grip against slip, as a fraction of the most the tyre can give: 0 with none, 1 at the peak, falling to the sliding level.</summary>
    float Curve(float slip)
    {
        var sliding = Math.Clamp(SlideGrip, 0, 1);
        return slip <= 1 ? 1 - (1 - slip) * (1 - slip) : sliding + (1 - sliding) * MathF.Exp(-(slip - 1) * 1.5f);
    }
}
