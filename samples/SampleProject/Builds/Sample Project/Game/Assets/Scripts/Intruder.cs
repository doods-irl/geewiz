// Intruder: strolls back and forth across the floor in front of the guard, so it keeps coming in and out of sight.

float speed = 0.45f;     // how quickly it paces
float reach = 8;         // how far to each side

void Update() => Position = new Vector3(MathF.Sin(Time.Elapsed * speed) * reach, 0.5f, 3);
