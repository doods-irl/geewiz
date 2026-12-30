using System.Numerics;

namespace Geewiz;

/// <summary>How a <see cref="CameraRig"/> follows its target.</summary>
public enum CameraRigMode
{
    /// <summary>Behind and above the target, swung round with the mouse (right button) or the Look action, and kept out of walls.</summary>
    ThirdPerson,
    /// <summary>Round the target at a distance, turned only by the player: for looking at a thing from all sides.</summary>
    Orbit,
    /// <summary>At the target's eyes, looking where the player looks; it can turn the target to match.</summary>
    FirstPerson,
    /// <summary>Behind a vehicle: swings in behind as it steers, leads where it is going, and widens the view with speed.</summary>
    VehicleChase,
    /// <summary>On a Spline, at the point nearest the target, looking at it: a camera on a track beside a road or a corridor.</summary>
    Rail,
    /// <summary>Stays where it is placed and turns to watch the target: a security camera, a spectator.</summary>
    Fixed,
}

/// <summary>
/// A camera that follows something. Pick a <see cref="Mode"/> and a <see cref="Target"/>; it moves on springs (<see cref="Stiffness"/> and <see cref="Damping"/>), so it
/// lags a little behind fast moves and settles without wobbling, leads where the target is heading (<see cref="LookAhead"/>), and is kept out of walls by sweeping a ball
/// from the target to where it wants to be. It moves after scripts' LateUpdate. Put it on the object with the Camera.
/// </summary>
public sealed class CameraRig : Component
{
    public CameraRigMode Mode { get; set; } = CameraRigMode.ThirdPerson;

    /// <summary>What to follow.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public Entity? Target
    {
        get => _target ??= TargetId is { } id ? Entity?.Scene?.Find(id) : null;
        set => (_target, _targetId) = (value, value?.Id);
    }

    /// <summary>The <see cref="Target"/> as the scene file keeps it.</summary>
    [Hide]
    public Guid? TargetId
    {
        get => _targetId;
        set { if (value != _targetId) (_target, _targetId) = (null, value); }
    }

    Entity? _target;
    Guid? _targetId;

    /// <summary>Rail mode: the object with the <see cref="Spline"/> the camera runs along.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public Entity? Rail
    {
        get => _rail ??= RailId is { } id ? Entity?.Scene?.Find(id) : null;
        set => (_rail, _railId) = (value, value?.Id);
    }

    [Hide]
    public Guid? RailId
    {
        get => _railId;
        set { if (value != _railId) (_rail, _railId) = (null, value); }
    }

    Entity? _rail;
    Guid? _railId;

    /// <summary>How far above the target's origin the camera looks (and, first person, where the eyes are), in metres.</summary>
    public float Height { get; set; } = 1.5f;

    /// <summary>Third person, orbit and vehicle: how far back the camera sits when nothing is in the way, in metres.</summary>
    public float Distance { get; set; } = 6;

    /// <summary>Which way it looks from, in degrees about the vertical, and how far it looks down (negative: up).</summary>
    public float Yaw { get; set; }
    [Range(-85, 85)] public float Pitch { get; set; } = 15;

    /// <summary>Degrees turned for each pixel the mouse moves (0: the mouse does nothing), and whether the right button must be held (first person never needs it).</summary>
    public float MouseLook { get; set; } = 0.2f;
    public bool HoldRightButton { get; set; } = true;

    /// <summary>Degrees a second the Look input action turns at full tilt (a gamepad stick), if the project has one.</summary>
    public float StickLook { get; set; } = 150;

    /// <summary>
    /// How quickly the camera catches up, in swings a second (higher is tighter; 0 holds it exactly), and how much it is held back from overshooting (1 settles without
    /// any overshoot; less gives a little bounce).
    /// </summary>
    public float Stiffness { get; set; } = 3;
    [Range(0.1f, 2)] public float Damping { get; set; } = 1;

    /// <summary>How quickly it turns to follow (swings a second; 0: at once).</summary>
    public float TurnStiffness { get; set; } = 6;

    /// <summary>Leads the target by where it will be this many seconds ahead, so you see where it is going (0: none).</summary>
    public float LookAhead { get; set; } = 0.25f;

    /// <summary>Third person and vehicle: swings back in behind the target after this many seconds without the player turning it (0: never).</summary>
    public float Recentre { get; set; } = 3;

    /// <summary>First person: turn the target with the view, so the body faces where you look.</summary>
    public bool TurnTarget { get; set; } = true;

    /// <summary>Vehicle: how many degrees wider the view gets at <see cref="TopSpeed"/> (metres a second).</summary>
    public float SpeedWidening { get; set; } = 12;
    public float TopSpeed { get; set; } = 30;

    /// <summary>The size of the ball swept for walls, in metres, which layers get in the way, and how quickly it eases back out (it always comes in at once).</summary>
    public float Radius { get; set; } = 0.3f;
    public int CollisionLayers { get; set; } = Layers.All;
    public float Recovery { get; set; } = 4;

    // ---------------------------------------------------------------- state

    /// <summary>A position that follows another on a spring: it lags and settles, with as little or as much overshoot as the damping allows.</summary>
    public struct Spring
    {
        public Vector3 Value, Velocity;

        public void Step(Vector3 target, float frequency, float damping, float dt)
        {
            if (frequency <= 0) { (Value, Velocity) = (target, Vector3.Zero); return; }
            var w = MathF.Tau * frequency;
            // In small steps: a stiff spring stepped coarsely would fly apart.
            var steps = Math.Max(1, (int)MathF.Ceiling(dt * w / 0.5f));
            var h = dt / steps;
            for (var i = 0; i < steps; i++)
            {
                Velocity += (w * w * (target - Value) - 2 * damping * w * Velocity) * h;
                Value += Velocity * h;
            }
        }
    }

    Spring _pivot, _place;
    float _yaw, _pitch, _arm = -1, _idle, _lead = 1;
    Vector3 _lastTarget, _velocity;
    Entity? _following;
    bool _placed;

    /// <summary>Jumps straight to where it should be at the next frame, with no easing (after a cut or a teleport).</summary>
    public void Snap() => _following = null;

    /// <summary>The target's speed as the rig sees it (metres a second, smoothed).</summary>
    [System.Text.Json.Serialization.JsonIgnore, Hide] public Vector3 TargetVelocity => _velocity;

    internal static void UpdateAll(Scene scene, PhysicsWorld? physics, float dt)
    {
        foreach (var rig in scene.Active<CameraRig>().Where(c => c.Enabled).ToList()) rig.Step(physics, dt);
    }

    /// <summary>The player turning the view this frame, in degrees (yaw, pitch).</summary>
    Vector2 Turning(float dt)
    {
        var turn = Vector2.Zero;
        if (MouseLook != 0 && (!HoldRightButton || Mode == CameraRigMode.FirstPerson || Input.MouseDown(1)))
            turn += new Vector2(-Input.MouseDelta.X, Input.MouseDelta.Y) * MouseLook;
        if (StickLook != 0 && Input.HasAction("Look"))
        {
            var stick = Input.Vector("Look");
            turn += new Vector2(-stick.X, -stick.Y) * StickLook * dt;
        }
        return turn;
    }

    internal void Step(PhysicsWorld? physics, float dt)
    {
        if (Entity is null || dt <= 0) return;
        var target = Target is { } t && t.Scene == Entity.Scene ? t : null;
        if (target is null && Mode != CameraRigMode.Fixed) return;

        var world = target?.Transform.WorldMatrix() ?? Matrix4x4.Identity;
        var cut = _following != target || !_placed || target is not null && Vector3.Distance(world.Translation, _lastTarget) > 8;
        if (target is not null)
        {
            var moved = cut ? Vector3.Zero : (world.Translation - _lastTarget) / dt;
            _velocity = cut ? Vector3.Zero : Vector3.Lerp(_velocity, moved, 1 - MathF.Exp(-8 * dt));
            _lastTarget = world.Translation;
        }
        _following = target;

        var turn = Turning(dt);
        if (turn != Vector2.Zero) _idle = 0;
        else _idle += dt;
        Yaw += turn.X;
        Pitch = Math.Clamp(Pitch + turn.Y, -85, 85);

        // The eyes come down with somebody who crouches, slides or goes flat.
        var eyes = Vector3.UnitY * (Height - (target?.Get<CharacterMovement>()?.EyeDrop ?? 0));
        var focus = world.Translation + eyes + _velocity * (MathF.Max(LookAhead, 0) * _lead);
        if (cut) { _pivot = new Spring { Value = focus }; _yaw = Yaw; _pitch = Pitch; _arm = -1; _lead = 1; }
        _pivot.Step(focus, Mode == CameraRigMode.FirstPerson ? 0 : Stiffness, Damping, dt);

        // The heading of the target, for following behind it.
        var forward = Vector3.TransformNormal(-Vector3.UnitZ, world);
        var heading = forward.X * forward.X + forward.Z * forward.Z > 1e-6f ? MathF.Atan2(-forward.X, -forward.Z) * 180 / MathF.PI : 0;
        var speed = new Vector2(_velocity.X, _velocity.Z).Length();

        Vector3 position;
        float wantYaw = Yaw, wantPitch = Pitch;
        switch (Mode)
        {
            case CameraRigMode.FirstPerson:
            {
                position = world.Translation + eyes;
                if (TurnTarget && target is not null && turn.X != 0)
                    target.Transform.Rotation = new Vector3(target.Transform.Rotation.X, target.Transform.Rotation.Y + turn.X, target.Transform.Rotation.Z);
                (_yaw, _pitch) = (Yaw, Pitch);                 // the eyes don't lag
                Place(position, _yaw, _pitch);
                _placed = true;
                return;
            }
            case CameraRigMode.Rail:
            {
                var spline = Rail?.Get<Spline>();
                position = spline is null ? Entity.Transform.WorldPosition() : spline.Evaluate(spline.Closest(_pivot.Value));
                if (cut) _place = new Spring { Value = position };
                _place.Step(position, Stiffness, Damping, dt);
                LookAt(_place.Value, _pivot.Value, dt, cut);
                _placed = true;
                return;
            }
            case CameraRigMode.Fixed:
            {
                var from = Entity.Transform.WorldPosition();
                if (target is not null) LookAt(from, _pivot.Value, dt, cut);
                _placed = true;
                return;
            }
            case CameraRigMode.VehicleChase:
            case CameraRigMode.ThirdPerson:
            {
                // Swing back in behind (the vehicle's way always; a person's after the player stops turning the view).
                var behind = Mode == CameraRigMode.VehicleChase ? speed > 1 || _idle > MathF.Max(Recentre, 0.01f) : Recentre > 0 && _idle > Recentre && speed > 0.5f;
                if (behind)
                {
                    var delta = DeltaAngle(Yaw, heading);
                    Yaw += delta * (1 - MathF.Exp(-1.5f * dt));
                    wantYaw = Yaw;
                }
                break;
            }
        }

        // The arm out from the pivot, shortened where something is in the way.
        if (cut) (_yaw, _pitch) = (wantYaw, wantPitch);
        var k = TurnStiffness <= 0 ? 1 : 1 - MathF.Exp(-TurnStiffness * dt);
        _yaw += DeltaAngle(_yaw, wantYaw) * k;
        _pitch += (wantPitch - _pitch) * k;
        var (yr, pr) = (_yaw * MathF.PI / 180, Math.Clamp(_pitch, -85, 85) * MathF.PI / 180);
        var back = new Vector3(MathF.Sin(yr) * MathF.Cos(pr), MathF.Sin(pr), MathF.Cos(yr) * MathF.Cos(pr));
        var clear = MathF.Max(Distance, 0);
        var pivot = _pivot.Value;
        if (physics is not null && clear > 0 && target is not null)
        {
            bool Own(Entity e) => IsPartOf(e, target) || IsPartOf(e, Entity);
            RayHit? Sweep(Vector3 from, Vector3 way, float far) =>
                physics.SphereCastPast(from, Radius, way, far, CollisionLayers, Own) is { } hit
                    ? hit.Distance > 0 ? hit : physics.SphereCastPast(from, 0.02f, way, far, CollisionLayers, Own) : null;
            // Where it looks may be ahead of the target, but not inside the wall the target is walking into.
            var eye = world.Translation + eyes;
            var ahead = pivot - eye;
            if (ahead.Length() is > .01f and var lead && Sweep(eye, ahead / lead, lead) is { } wall) pivot = eye + ahead / lead * MathF.Max(wall.Distance - .02f, 0);
            if (Sweep(pivot, back, clear) is { } found) clear = found.Distance;
        }
        // In a tight place it stops looking ahead, or what is behind the target could come between the two.
        _lead += ((clear < Distance * .98f ? 0 : 1) - _lead) * (1 - MathF.Exp(-(clear < Distance * .98f ? 10 : 2) * dt));
        _arm = _arm < 0 || clear < _arm ? clear : _arm + (clear - _arm) * (1 - MathF.Exp(-MathF.Max(Recovery, 0) * dt));
        position = pivot + back * _arm;
        Place(position, _yaw, _pitch);

        if (Entity.Get<Camera>() is { } camera)
            camera.FieldOfViewOffset = Mode == CameraRigMode.VehicleChase ? SpeedWidening * Math.Clamp(speed / MathF.Max(TopSpeed, 0.1f), 0, 1) : 0;
        _placed = true;
    }

    float _lookYaw, _lookPitch;

    /// <summary>Turns the camera at <paramref name="from"/> towards a point, on its turning spring.</summary>
    void LookAt(Vector3 from, Vector3 point, float dt, bool cut)
    {
        var d = point - from;
        if (d.LengthSquared() < 1e-8f) return;
        var yaw = MathF.Atan2(-d.X, -d.Z) * 180 / MathF.PI;
        var pitch = -MathF.Atan2(d.Y, new Vector2(d.X, d.Z).Length()) * 180 / MathF.PI;
        if (cut) (_lookYaw, _lookPitch) = (yaw, pitch);
        var k = TurnStiffness <= 0 ? 1 : 1 - MathF.Exp(-TurnStiffness * dt);
        _lookYaw += DeltaAngle(_lookYaw, yaw) * k;
        _lookPitch += (pitch - _lookPitch) * k;
        // Pitch here is "looking down" positive, as for the others; the place's rotation is about the camera's own axes.
        PlaceLooking(from, _lookYaw, -_lookPitch);
    }

    /// <summary>Puts the camera at a world point looking along yaw and pitch (pitch: looking down is positive), whatever it hangs from.</summary>
    void Place(Vector3 position, float yaw, float pitch) => PlaceLooking(position, yaw, -pitch);

    void PlaceLooking(Vector3 position, float yaw, float upPitch)
    {
        var local = position;
        if (Entity!.Parent is { } parent && Matrix4x4.Invert(parent.Transform.WorldMatrix(), out var inverse)) local = Vector3.Transform(position, inverse);
        Entity.Transform.Position = local;
        Entity.Transform.Rotation = new Vector3(upPitch, yaw, 0);
    }

    static float DeltaAngle(float from, float to) => ((to - from) % 360 + 540) % 360 - 180;

    static bool IsPartOf(Entity entity, Entity of)
    {
        for (var e = entity; e is not null; e = e.Parent)
            if (e == of) return true;
        return false;
    }
}
