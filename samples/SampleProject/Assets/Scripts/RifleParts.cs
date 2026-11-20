// The pieces a Rifle can be built from. Unlike the Gun's pieces (GunActions.cs) these share no base class: they are plain
// classes that only hold settings. The Rifle's list names the ones it accepts with [Accepts], so its + offers exactly these,
// and the Rifle itself decides what each one does when it fires. Add a class here and list it in Rifle.cs to offer it too.

public class Kick
{
    // Each is a range in degrees: every shot picks a number from it (x is the lowest, y the highest).
    public Vector2 pitch = new(2, 4);            // muzzle up
    public Vector2 yaw = new(-1, 1);             // left and right
    public Vector2 spin = new(-0.5f, 0.5f);      // roll
}

public class MuzzleFlash
{
    public Vector3 offset = new(0, 0, -0.8f);    // in the rifle's own space: -Z is forward
    public Vector4 color = new(1f, 0.75f, 0.35f, 1f);
    public float intensity = 6;
    public float seconds = 0.06f;                // how long the light stays
}

public class EjectCase
{
    public Vector3 offset = new(0.1f, 0, -0.2f);
    public int count = 1;
    public float speed = 2.5f;                   // metres a second, out to the right
}
