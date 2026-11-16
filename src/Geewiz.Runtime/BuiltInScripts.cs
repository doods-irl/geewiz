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
