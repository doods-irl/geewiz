// FollowCamera: sits behind the object named "Player" and looks at it. Q and E swing it round.

string targetName = "Player";
float distance = 7;
float height = 2.5f;
float lookHeight = 1.1f;     // aim a little above the feet
float orbitSpeed = 100;      // degrees per second
float smoothing = 10;

float yaw;
Vector3 smoothed;
bool started;

void LateUpdate()
{
    var target = Find(targetName);
    if (target is null) return;

    if (Input.Down(Key.Q)) yaw += orbitSpeed * Time.Delta;
    if (Input.Down(Key.E)) yaw -= orbitSpeed * Time.Delta;

    var focus = target.Transform.WorldPosition() + Vector3.UnitY * lookHeight;
    smoothed = started ? Vector3.Lerp(smoothed, focus, 1 - MathF.Exp(-smoothing * Time.Delta)) : focus;
    started = true;

    var behind = Vector3.Transform(new Vector3(0, height - lookHeight, distance), Maths.Euler(0, yaw, 0));
    Position = smoothed + behind;

    var look = smoothed - Position;
    Rotation = new Vector3(MathF.Asin(look.Y / look.Length()) * 180 / MathF.PI, MathF.Atan2(-look.X, -look.Z) * 180 / MathF.PI, 0);
}
