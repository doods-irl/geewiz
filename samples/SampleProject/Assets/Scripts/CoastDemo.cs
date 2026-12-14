// The Coast Demo's traversal: drives the boat round the bay while the weather takes its own course (see the Weather component).
// Every so often the camera cuts under the water for a few seconds and back.
float angle, seconds;
bool under;

void FixedUpdate()
{
    seconds += 1f / 60;
    var body = Entity.Get<Rigidbody>();
    var centre = new Vector3(4, 0, 66);
    var at = Entity.Transform.Position - centre;
    // Steer along a circle of 22 m, pulled back onto it when off.
    angle = MathF.Atan2(at.Z, at.X);
    var along = new Vector3(-MathF.Sin(angle), 0, MathF.Cos(angle));
    var out_ = new Vector3(MathF.Cos(angle), 0, MathF.Sin(angle));
    var v = along * 5 + out_ * (22 - new Vector2(at.X, at.Z).Length()) * 0.5f;
    body.Velocity = new Vector3(v.X, body.Velocity.Y, v.Z);
    // A hull stays upright; only its heading follows the way it goes.
    body.AngularVelocity = Vector3.Zero;
    Entity.Transform.Rotation = new Vector3(0, MathF.Atan2(-v.X, -v.Z) * 180 / MathF.PI, 0);

    var dive = seconds % 120 > 112;
    if (dive != under && Find("Camera")?.Get<ChaseCamera>() is { } chase)
    {
        under = dive;
        chase.Height = dive ? -1.8f : 2.5f;
        chase.Pitch = dive ? 0 : 14;
        chase.Distance = dive ? 9 : 17;
        chase.Snap(); // a cut, not a glide
    }
}
