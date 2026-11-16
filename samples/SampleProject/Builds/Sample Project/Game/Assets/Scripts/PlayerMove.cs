// PlayerMove: walks the Character Controller on this object. WASD moves relative to the camera, Shift runs,
// Space jumps, and the character turns to face where it's going.

float walkSpeed = 4.5f;      // metres per second
float runSpeed = 8;
float jumpSpeed = 6;
float turnSpeed = 600;       // degrees per second

CharacterController body;

void Start() => body = Get<CharacterController>();

void Update()
{
    // Which way is "forward": where the camera looks, flattened.
    var yaw = Find("Main Camera") is { } camera ? Maths.Radians(camera.Transform.Rotation.Y) : 0;
    var forward = new Vector3(-MathF.Sin(yaw), 0, -MathF.Cos(yaw));
    var right = new Vector3(MathF.Cos(yaw), 0, -MathF.Sin(yaw));

    var move = right * Input.Horizontal + forward * Input.Vertical;
    if (move.LengthSquared() > 1) move = Vector3.Normalize(move);
    var speed = Input.Down(Key.Shift) ? runSpeed : walkSpeed;

    if (move.LengthSquared() > 0.01f)
    {
        var wanted = MathF.Atan2(-move.X, -move.Z) * 180 / MathF.PI;
        var turn = Maths.DeltaAngle(Rotation.Y, wanted);
        Rotation = new Vector3(0, Rotation.Y + Math.Clamp(turn, -turnSpeed * Time.Delta, turnSpeed * Time.Delta), 0);
    }

    body.SimpleMove(move * speed);                       // sideways speed; gravity is added for you
    if (Input.Pressed(Key.Space)) body.Jump(jumpSpeed);  // only from the ground
}
