// Player: rolls with the Move action (WASD, arrow keys or a gamepad stick) and jumps with Jump
// (Space or the gamepad's A button) when on the ground. Actions are set up in Edit > Project Settings > Input.

float moveForce = 14;      // newtons
float jumpSpeed = 6;       // metres per second
Rigidbody body;

void Start() => body = Get<Rigidbody>();

// Forces go in FixedUpdate: it runs once per physics step.
void FixedUpdate()
{
    var move = Input.Vector("Move");
    body.AddForce(new Vector3(move.X, 0, -move.Y) * moveForce);
}

void Update()
{
    var onGround = Physics.Raycast(WorldPosition, Down, out _, 0.6f, ignore: Entity);
    if (onGround && Input.Pressed("Jump")) body.AddVelocity(Up * jumpSpeed);
}

int bonks;

void OnHit(Collision hit)
{
    if (hit.Speed < 4) return;
    bonks++;
    Log($"Bonk! Hit {hit.Other.Name} at {hit.Speed:F1} m/s");
    if (Find("Bonks")?.Get<UIText>() is { } counter) counter.Text = $"Bonks: {bonks}";   // the HUD's counter
}
