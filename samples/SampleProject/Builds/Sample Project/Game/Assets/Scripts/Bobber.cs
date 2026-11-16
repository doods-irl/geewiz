// Bobber: floats up and down, and moves with the arrow keys / WASD.

float height = 0.25f;
float rate = 1.5f;
float moveSpeed = 3;
[Hide] Vector3 home;   // kept through hot reloads, not shown

void Start() => home = Position;

void Update()
{
    home += new Vector3(Input.Horizontal, 0, Input.Vertical) * moveSpeed * Time.Delta;
    Position = home + Up * MathF.Sin(Time.Elapsed * rate * MathF.Tau) * height;
}
