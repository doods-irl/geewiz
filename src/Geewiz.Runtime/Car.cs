using System.Numerics;
using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>
/// A car's engine, gearbox, steering, brakes and handling, driving the <see cref="Tyre"/>s on the objects under it. Put it on the object with
/// the car's Rigidbody and body collider, with a Tyre on each wheel's object below it: it finds them, turns the steering into wheel angles (with
/// Ackermann geometry), splits the engine's torque between the driven wheels, shares out the brakes and ties each axle's springs together with an
/// anti-roll bar. Each tyre keeps its own grip and suspension, and says in its own settings how much it steers, drives and brakes.
/// Play it with the "Move" action (up and down for throttle and brake or reverse, left and right to steer) and the "Jump" action for the handbrake,
/// or turn <see cref="PlayerControlled"/> off and set <see cref="Throttle"/>, <see cref="Brake"/>, <see cref="Steer"/> and <see cref="Handbrake"/> from a script (an AI driver).
/// </summary>
public sealed class Car : Component
{
    // ---------------------------------------------------------------- the engine

    /// <summary>The most torque the engine gives, in newton-metres, at the best revs.</summary>
    public float EngineTorque { get; set; } = 450;

    /// <summary>Torque against revs, from idle (left) to the redline (right), as a fraction of <see cref="EngineTorque"/>.</summary>
    public Curve TorqueCurve { get; set; } = new([new(0, 0.55f), new(0.45f, 1f), new(0.8f, 0.9f), new(1, 0.55f)]);

    public float IdleRpm { get; set; } = 900;

    /// <summary>The revs where the engine cuts out and the gearbox changes up.</summary>
    public float RedlineRpm { get; set; } = 6500;

    /// <summary>The share of the engine's torque that gets to the wheels.</summary>
    public float Efficiency { get; set; } = 0.85f;

    /// <summary>How much the engine slows the car when the throttle is let go, as a fraction of its torque.</summary>
    public float EngineBraking { get; set; } = 0.15f;

    // ---------------------------------------------------------------- the gearbox

    /// <summary>How many times the engine turns for each turn of the shaft, in each forward gear.</summary>
    public List<float> Gears { get; set; } = [3.5f, 2.2f, 1.55f, 1.15f, 0.9f];

    public float ReverseRatio { get; set; } = 3.3f;

    /// <summary>The last step of gearing, on top of the gear.</summary>
    public float FinalDrive { get; set; } = 3.6f;

    /// <summary>Changes gear by itself, up near the redline and down at low revs. Off: call <see cref="ShiftUp"/> and <see cref="ShiftDown"/>.</summary>
    public bool Automatic { get; set; } = true;

    /// <summary>How long the power is cut while changing gear, in seconds.</summary>
    public float ShiftTime { get; set; } = 0.2f;

    /// <summary>Holds the power at a driven wheel to what its grip can pass to the ground (0: off, 1: strict). Keeps a hard launch straight and grippy; lower it for wheelspin and burnouts.</summary>
    public float TractionControl { get; set; } = 1f;

    // ---------------------------------------------------------------- steering

    /// <summary>The most the front wheels turn, in degrees, at a standstill.</summary>
    public float MaxSteerAngle { get; set; } = 32;

    /// <summary>How fast the wheels turn, in degrees a second.</summary>
    public float SteerRate { get; set; } = 220;

    /// <summary>How much of the steering is left at <see cref="SteerFadeSpeed"/> (0..1): turning the wheel less at speed keeps a car steady.</summary>
    public float HighSpeedSteer { get; set; } = 0.3f;

    /// <summary>The speed, in metres a second, where the steering has faded to <see cref="HighSpeedSteer"/>.</summary>
    public float SteerFadeSpeed { get; set; } = 35;

    /// <summary>0 turns the steered wheels alike; 1 turns the inner wheel more than the outer so they follow their own circles.</summary>
    public float Ackermann { get; set; } = 1;

    // ---------------------------------------------------------------- brakes and the rest

    /// <summary>All the brakes together, in newton-metres, shared out by each tyre's brake share.</summary>
    public float MaxBrakeTorque { get; set; } = 3500;

    /// <summary>The handbrake, in newton-metres, shared out by each tyre's handbrake share.</summary>
    public float HandbrakeTorque { get; set; } = 3000;

    /// <summary>The anti-roll bar's stiffness in newtons per metre of difference between the two wheels of an axle: less body roll in corners.</summary>
    public float AntiRoll { get; set; } = 6000;

    /// <summary>Air resistance: newtons per (metre a second) squared.</summary>
    public float AirDrag { get; set; } = 0.4f;

    /// <summary>Downforce: newtons pressing down per (metre a second) squared.</summary>
    public float Downforce { get; set; } = 0.5f;

    // ---------------------------------------------------------------- controls

    /// <summary>The car is played with the Move and Jump actions. Off: a script (or AI) sets the controls below.</summary>
    public bool PlayerControlled { get; set; } = true;

    /// <summary>The vector action for driving: up and down are throttle and brake or reverse, left and right steer.</summary>
    public string MoveAction { get; set; } = "Move";

    /// <summary>The button action for the handbrake.</summary>
    public string HandbrakeAction { get; set; } = "Jump";

    /// <summary>−1..1: how hard the throttle is pushed; negative is reverse.</summary>
    [JsonIgnore, Hide] public float Throttle { get; set; }

    /// <summary>0..1: the brake pedal.</summary>
    [JsonIgnore, Hide] public float Brake { get; set; }

    /// <summary>−1..1: the steering wheel, positive to the right.</summary>
    [JsonIgnore, Hide] public float Steer { get; set; }

    /// <summary>0..1: the handbrake.</summary>
    [JsonIgnore, Hide] public float Handbrake { get; set; }

    // ---------------------------------------------------------------- what it is doing

    /// <summary>How fast the car moves along the way it faces, in metres a second (negative backwards).</summary>
    [JsonIgnore, Hide] public float Speed { get; private set; }

    [JsonIgnore, Hide] public float SpeedKmh => Speed * 3.6f;

    /// <summary>The engine's revs.</summary>
    [JsonIgnore, Hide] public float Rpm { get; private set; }

    /// <summary>The gear: −1 reverse, 1 and up forwards.</summary>
    [JsonIgnore, Hide] public int Gear { get; private set; } = 1;

    /// <summary>How many wheels are on the ground.</summary>
    [JsonIgnore, Hide] public int WheelsOnGround { get; private set; }

    /// <summary>The tyres under this car, found each step.</summary>
    [JsonIgnore, Hide] public IReadOnlyList<Tyre> Tyres => FindTyres();

    float _steerNow, _shiftTimer, _sinceShift = 10;

    /// <summary>Changes up a gear (when <see cref="Automatic"/> is off).</summary>
    public void ShiftUp() { if (Gear > 0 && Gear < Gears.Count) { Gear++; _shiftTimer = ShiftTime; } else if (Gear < 0) { Gear = 1; _shiftTimer = ShiftTime; } }

    /// <summary>Changes down a gear; below first is reverse.</summary>
    public void ShiftDown() { if (Gear > 1) { Gear--; _shiftTimer = ShiftTime; } else if (Gear == 1) { Gear = -1; _shiftTimer = ShiftTime; } }

    List<Tyre> FindTyres()
    {
        var result = new List<Tyre>();
        if (Entity is null) return result;
        void Visit(Entity entity)
        {
            foreach (var child in entity.Children)
            {
                if (child.Get<Car>() is not null) continue; // another car's wheels
                if (child.Get<Tyre>() is { Enabled: true } tyre && child.Active) result.Add(tyre);
                Visit(child);
            }
        }
        if (Entity.Get<Tyre>() is { Enabled: true } own) result.Add(own);
        Visit(Entity);
        return result;
    }

    // ---------------------------------------------------------------- the step

    /// <summary>One fixed physics step: read the controls, then set what every tyre is asked to do.</summary>
    internal void Step(float dt)
    {
        if (Entity is not { } entity || dt <= 0) return;
        var body = Tyre.BodyOf(entity);
        var tyres = FindTyres();
        if (body is null || tyres.Count == 0) return;

        var world = entity.Transform.WorldMatrix();
        var forward = Vector3.Normalize(Vector3.TransformNormal(-Vector3.UnitZ, world));
        var velocity = body.Velocity;
        Speed = Vector3.Dot(velocity, forward);

        if (PlayerControlled) ReadPlayer();
        WheelsOnGround = tyres.Count(t => t.IsGrounded);

        Steering(tyres, world, dt);
        Drivetrain(tyres, dt);
        Brakes(tyres);
        AntiRolls(tyres, world);
        Aero(body, velocity);
    }

    void ReadPlayer()
    {
        var move = Input.HasAction(MoveAction) ? Input.Vector(MoveAction) : new Vector2(Input.Horizontal, Input.Vertical);
        Steer = Math.Clamp(move.X, -1, 1);
        Handbrake = Input.HasAction(HandbrakeAction) && Input.Down(HandbrakeAction) ? 1 : 0;
        var intent = Math.Clamp(move.Y, -1, 1);
        // Pushing against the way it is rolling brakes; once nearly stopped, the same push drives the other way.
        if (intent > 0) (Throttle, Brake) = Speed < -1.5f ? (0f, intent) : (intent, 0f);
        else if (intent < 0) (Throttle, Brake) = Speed > 1.5f ? (0f, -intent) : (intent, 0f);
        else (Throttle, Brake) = (0f, 0f);
    }

    void Steering(List<Tyre> tyres, Matrix4x4 bodyWorld, float dt)
    {
        var fade = Math.Clamp(MathF.Abs(Speed) / MathF.Max(SteerFadeSpeed, 1e-3f), 0, 1);
        var target = Math.Clamp(Steer, -1, 1) * MaxSteerAngle * (1 + (HighSpeedSteer - 1) * fade);
        _steerNow = MoveToward(_steerNow, target, SteerRate * dt);

        // Geometry from where the wheels are: how far apart the steered and fixed axles are, and how far each wheel is from the middle.
        Matrix4x4.Invert(bodyWorld, out var toBody);
        var steered = tyres.Where(t => t.SteerFactor > 0.01f).ToList();
        var fixedWheels = tyres.Where(t => MathF.Abs(t.SteerFactor) <= 0.01f).ToList();
        float? wheelbase = null;
        if (steered.Count > 0 && fixedWheels.Count > 0)
        {
            float Z(Tyre t) => Vector3.Transform(t.Entity!.Transform.WorldPosition(), toBody).Z;
            wheelbase = MathF.Abs(steered.Average(Z) - fixedWheels.Average(Z));
        }

        foreach (var tyre in tyres)
        {
            var angle = _steerNow * tyre.SteerFactor;
            if (wheelbase is > 0.1f && tyre.SteerFactor > 0.01f && MathF.Abs(angle) > 0.05f && Ackermann > 0)
            {
                var sideways = Vector3.Transform(tyre.Entity!.Transform.WorldPosition(), toBody).X; // right is positive
                var tan = MathF.Tan(float.DegreesToRadians(angle));
                var radius = wheelbase.Value / tan;                                                  // to the circle's middle, positive for a right turn
                var own = MathF.Atan(wheelbase.Value / (radius - sideways));
                angle += (float.RadiansToDegrees(own) - angle) * Math.Clamp(Ackermann, 0, 1);
            }
            tyre.SteerAngle = angle;
        }
    }

    void Drivetrain(List<Tyre> tyres, float dt)
    {
        var driven = tyres.Where(t => t.DriveShare > 0).ToList();
        foreach (var tyre in tyres) tyre.DriveTorque = 0;
        if (driven.Count == 0) { Rpm = IdleRpm; return; }

        // Which gear: reverse when asked for it nearly stopped, and the automatic box follows the revs.
        if (Throttle < -0.05f && Speed < 2) Gear = -1;
        else if (Throttle > 0.05f && Gear < 0 && Speed > -2) Gear = 1;
        var ratio = Gear < 0 ? ReverseRatio : Gears.Count > 0 ? Gears[Math.Clamp(Gear, 1, Gears.Count) - 1] : 1;

        var wheelRpm = driven.Average(t => MathF.Abs(t.Rpm));
        var total = ratio * FinalDrive;
        Rpm = Math.Clamp(wheelRpm * total, IdleRpm, RedlineRpm * 1.05f);
        _shiftTimer = MathF.Max(0, _shiftTimer - dt);
        _sinceShift += dt;
        if (Automatic && _shiftTimer <= 0 && _sinceShift > 0.5f && Gear > 0)
        {
            // Decided by how fast the road is going, not the spinning wheels, so a burst of wheelspin doesn't change gear.
            var roadRpm = MathF.Abs(Speed) / MathF.Max(driven[0].Radius, 0.05f) * 60 / MathF.Tau * total;
            if (roadRpm > RedlineRpm * 0.88f && Gear < Gears.Count && Throttle > 0.1f) { Gear++; _shiftTimer = ShiftTime; _sinceShift = 0; }
            else if (roadRpm < RedlineRpm * 0.4f && Gear > 1 && roadRpm * Gears[Gear - 2] / Gears[Gear - 1] < RedlineRpm * 0.8f) { Gear--; _shiftTimer = ShiftTime; _sinceShift = 0; }
        }

        // The torque for the revs it would pull at (a stopped car on the throttle slips the clutch, so it pulls as if it were revving).
        var throttle = MathF.Abs(Throttle);
        var pull = MathF.Max(Rpm, IdleRpm + throttle * 2200);
        var fraction = Math.Clamp((pull - IdleRpm) / MathF.Max(RedlineRpm - IdleRpm, 1), 0, 1);
        var torque = EngineTorque * TorqueCurve.Evaluate(fraction) * throttle;
        if (Rpm >= RedlineRpm) torque = 0; // the limiter
        var braking = (1 - throttle) * EngineBraking * EngineTorque * Math.Clamp(Rpm / RedlineRpm, 0, 1) * -MathF.Sign(Speed);
        var sign = Gear < 0 ? -1 : 1;
        var shaft = _shiftTimer > 0 ? 0 : (torque * sign + braking) * total * Efficiency;

        // Shared between the driven wheels that are on the ground (all of them if none are).
        var grounded = driven.Where(t => t.IsGrounded).ToList();
        var takers = grounded.Count > 0 ? grounded : driven;
        var weight = takers.Sum(t => t.DriveShare);
        foreach (var tyre in takers)
        {
            var share = shaft * tyre.DriveShare / weight;
            if (TractionControl > 0 && tyre.IsGrounded && tyre.TractionLimit > 0)
            {
                // Never ask more of a tyre than it can pass to the ground: the rest would only make it spin. Less control lets more through.
                var allowed = tyre.TractionLimit * (0.9f + (1 - Math.Clamp(TractionControl, 0, 1)) * 2);
                share = Math.Clamp(share, -allowed, allowed);
            }
            tyre.DriveTorque = share;
        }
    }

    void Brakes(List<Tyre> tyres)
    {
        float brakeWeight = tyres.Sum(t => MathF.Max(0, t.BrakeShare)), handWeight = tyres.Sum(t => MathF.Max(0, t.HandbrakeShare));
        foreach (var tyre in tyres)
        {
            var torque = brakeWeight > 0 ? MaxBrakeTorque * Math.Clamp(Brake, 0, 1) * MathF.Max(0, tyre.BrakeShare) / brakeWeight : 0;
            if (handWeight > 0) torque += HandbrakeTorque * Math.Clamp(Handbrake, 0, 1) * MathF.Max(0, tyre.HandbrakeShare) / handWeight;
            tyre.BrakeTorque = torque;
        }
    }

    /// <summary>The anti-roll bar: for each axle's pair of wheels, the more squashed one is pushed back and the other let down.</summary>
    void AntiRolls(List<Tyre> tyres, Matrix4x4 bodyWorld)
    {
        foreach (var tyre in tyres) tyre.AntiRollForce = 0;
        if (AntiRoll <= 0) return;
        Matrix4x4.Invert(bodyWorld, out var toBody);
        var places = tyres.Select(t => (Tyre: t, Local: Vector3.Transform(t.Entity!.Transform.WorldPosition(), toBody))).ToList();
        foreach (var axle in places.GroupBy(p => MathF.Round(p.Local.Z / 0.25f)))
        {
            var pair = axle.OrderBy(p => p.Local.X).ToList();
            if (pair.Count != 2 || MathF.Abs(pair[0].Local.X - pair[1].Local.X) < 0.2f) continue;
            var difference = pair[0].Tyre.Compression - pair[1].Tyre.Compression; // left minus right
            pair[0].Tyre.AntiRollForce = AntiRoll * difference;
            pair[1].Tyre.AntiRollForce = -AntiRoll * difference;
        }
    }

    void Aero(Rigidbody body, Vector3 velocity)
    {
        var speed = velocity.Length();
        if (speed < 0.5f) return;
        var centre = body.CenterOfMassWorld;
        body.AddForceAtPosition(-velocity * speed * AirDrag, centre);
        if (Downforce > 0 && Entity is { } entity)
            body.AddForceAtPosition(-Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitY, entity.Transform.WorldMatrix())) * (speed * speed * Downforce), centre);
    }

    static float MoveToward(float value, float target, float step) => MathF.Abs(target - value) <= step ? target : value + MathF.Sign(target - value) * step;
}
