// Spinner: turns its object. Space toggles spinning while playing.
// No class needed. Fields show in the Inspector and are saved with the scene.

float speed = 90;      // degrees per second
bool spin = true;

void Start()
{
    Log($"{Name} is ready.");
}

void Update()
{
    if (Input.Pressed(Key.Space)) spin = !spin;
    if (spin) Turn(0, speed * Time.Delta, 0);
}
