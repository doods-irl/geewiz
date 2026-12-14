#nullable disable
#pragma warning disable CS0649 // fields set by the Inspector and scene files
using System.ComponentModel;
using System.Numerics;

namespace Geewiz;

// Ready-made scripts every project has (Project panel > Built in > Scripts). They're ordinary game scripts:
// add them from Add Component, or drag them onto an object. A project script with the same name wins.

[Description("Turns the object steadily, in degrees per second around each axis.")]
public sealed class Spin : Script
{
    Vector3 degreesPerSecond = new(0, 90, 0);

    void Update() => Turn(degreesPerSecond.X * Time.Delta, degreesPerSecond.Y * Time.Delta, degreesPerSecond.Z * Time.Delta);
}

[Description("Floats the object up and down around where it started.")]
public sealed class Bob : Script
{
    float height = 0.25f;
    float cyclesPerSecond = 0.5f;
    [Hide] Vector3 start;

    void Start() => start = Position;

    void Update() => Position = start + Up * MathF.Sin(Time.Elapsed * cyclesPerSecond * MathF.Tau) * height;
}

[Description("Follows another object smoothly, keeping an offset from it. Good for cameras.")]
public sealed class Follow : Script
{
    Entity target;
    Vector3 offset = new(0, 3, 6);
    float smoothing = 5;   // higher catches up faster

    void LateUpdate()
    {
        if (target is null) return;
        var goal = target.Transform.WorldPosition() + offset;
        Transform.SetWorldPosition(Vector3.Lerp(WorldPosition, goal, 1 - MathF.Exp(-smoothing * Time.Delta)));
    }
}

[Description("Keeps the object facing another object (its forward, −Z, points at it).")]
public sealed class LookAt : Script
{
    Entity target;

    void LateUpdate()
    {
        if (target is null) return;
        var direction = target.Transform.WorldPosition() - WorldPosition;
        if (direction.LengthSquared() < 1e-8f) return;
        direction = Vector3.Normalize(direction);
        var pitch = MathF.Asin(Math.Clamp(direction.Y, -1f, 1f));
        var yaw = MathF.Atan2(-direction.X, -direction.Z);
        Transform.SetWorldRotation(Quaternion.CreateFromYawPitchRoll(yaw, pitch, 0));
    }
}

[Description("Moves the object with WASD or the arrow keys, along the ground. With a Rigidbody it pushes it instead.")]
public sealed class MoveWithKeys : Script
{
    float speed = 5;   // metres per second

    void Update()
    {
        var input = new Vector3(Input.Horizontal, 0, -Input.Vertical);
        if (input.LengthSquared() > 1) input = Vector3.Normalize(input);
        if (Get<Rigidbody>() is { IsKinematic: false } body)
            body.Velocity = new Vector3(input.X * speed, body.Velocity.Y, input.Z * speed);
        else
            Move(input * speed * Time.Delta);
    }
}

[Description("Walks the object back and forth along its own forward direction (with a CharacterController it walks on the ground, up stairs and slopes; without, it just moves), turning round at each end. For showing off animation and inverse kinematics.")]
public sealed class PaceAlong : Script
{
    float speed = 1.3f;      // metres per second
    float distance = 6;      // how far one way
    float travelled;

    void Update()
    {
        if (Get<Ragdoll>() is { Active: true, State: not RagdollState.Standing and not RagdollState.Stumbling }) return;   // knocked down: it stays where it fell
        travelled += speed * Time.Delta;
        if (travelled >= distance) { travelled = 0; Entity.Transform.Rotation += new Vector3(0, 180, 0); }
        var forward = Entity.Transform.Forward();
        var motion = new Vector3(forward.X, 0, forward.Z) * speed;
        if (Get<CharacterController>() is { } body) body.SimpleMove(motion);
        else Move(motion * Time.Delta);
    }
}

[Description("Hits ragdoll characters: click one to shove it along the camera's view (Force is how hard), press K to knock down the one under the mouse. Set Interval to also hit a random one every so many seconds by itself (a good demo).")]
public sealed class Shover : Script
{
    float force = 320;       // kg·m/s: about 4.5 m/s on a 70 kg body
    float interval = 0;      // seconds between hits by itself (0: only when clicked)
    [Hide] float timer;
    [Hide] readonly Random random = new(11);

    void Update()
    {
        if (Camera.Main is { } camera && (Input.MousePressed(0) || Input.Pressed(Key.K))
            && Physics.Raycast(camera.ScreenPointToRay(Input.MousePosition), out var hit) && hit.Entity.Get<Ragdoll>() is { } target)
        {
            if (Input.Pressed(Key.K)) target.Collapse();
            else target.Hit(hit.Point, Vector3.Normalize(camera.Entity!.Transform.Forward()) * force);
        }
        if (interval <= 0) return;
        timer += Time.Delta;
        if (timer < interval) return;
        timer = 0;
        var all = Entity.Scene!.Active<Ragdoll>().Where(r => r.Enabled && r.Active).ToList();
        if (all.Count == 0) return;
        var victim = all[random.Next(all.Count)];
        var angle = random.NextSingle() * MathF.Tau;
        var push = new Vector3(MathF.Cos(angle), 0.1f, MathF.Sin(angle)) * force * (0.3f + random.NextSingle() * 1.1f);
        victim.Hit(victim.Entity!.Transform.WorldPosition() + Vector3.UnitY * 1.2f, push);
    }
}

[Description("Destroys the object after a number of seconds (bullets, effects).")]
public sealed class Lifetime : Script
{
    float seconds = 3;
    [Hide] float age;

    void Update()
    {
        age += Time.Delta;
        if (age >= seconds) Destroy();
    }
}
