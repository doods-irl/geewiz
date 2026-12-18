// Walker: WASD to walk, Q and E to turn. Put it on the camera (with an Audio Listener) to hear sounds from where it stands.
// Press Space to blip, and X to thump from in front of you.

float walkSpeed = 4;
float eyeHeight = 0; // Set above zero to walk on terrain at this height in metres.
float turnSpeed = 90;     // degrees per second

void Update()
{
    Turn(0, (Input.Down(Key.Q) ? 1 : 0) * turnSpeed * Time.Delta - (Input.Down(Key.E) ? 1 : 0) * turnSpeed * Time.Delta, 0);
    var flat = Vector3.Normalize(new Vector3(Forward.X, 0, Forward.Z));
    var step = (flat * Input.Vertical + Vector3.Cross(flat, Up) * Input.Horizontal) * walkSpeed * Time.Delta;
    if (eyeHeight > 0)
    {
        var next = WorldPosition + step;
        if (Terrain.GroundHeight(next) is float height)
            WorldPosition = new Vector3(next.X, height + eyeHeight, next.Z);
    }
    else Move(step);

    if (Input.Pressed(Key.Space)) Audio.PlayOneShot("Assets/Sounds/Beep.wav");                           // evenly in your ears
    if (Input.Pressed(Key.X)) Audio.PlayOneShot("Assets/Sounds/Thump.wav", WorldPosition + flat * 3);   // from 3 metres ahead
    if (Input.Pressed(Key.M)) Audio.SetBusVolume("Music", Audio.GetBusVolume("Music") > 0 ? 0 : 0.7f);  // M mutes the music
}
