// The pieces a Gun is built from. Each one is its own class that extends GunAction, and the Gun's Actions
// list in the Inspector has a + that offers every one of them: add Recoil, Spawn Object... and drag them into
// the order you want. Write a new piece here (extend GunAction and override Run) and it appears in that menu.

public abstract class GunAction
{
    /// <summary>What this piece does when the gun fires.</summary>
    public abstract void Run(Gun gun);
}

/// <summary>Kicks the gun back, as if from the shot.</summary>
public class Recoil : GunAction
{
    public float kick = 0.15f;               // metres back

    public override void Run(Gun gun) => gun.Kick(kick);

    public override string ToString() => $"{kick} m";   // shown beside the name in the list
}

/// <summary>Puts an object in the scene (a muzzle flash, a bullet, a crate) at a spot relative to the gun, and sends it off forward.</summary>
public class SpawnObject : GunAction
{
    public string prefab = "Crate";           // the name of a prefab in the project
    public Vector3 offset = new(0, 0, -1);    // in the gun's own space: -Z is forward
    public float speed = 12;                  // metres a second along the gun's aim (0: just place it)

    public override void Run(Gun gun)
    {
        var spawned = gun.SpawnAt(prefab, offset);
        if (speed > 0 && spawned.Get<Rigidbody>() is { } body) body.Velocity = gun.Aim * speed;
    }

    public override string ToString() => $"{prefab} at {offset}";
}

/// <summary>Writes a line in the Console: handy while building a gun.</summary>
public class Say : GunAction
{
    public string text = "Bang!";

    public override void Run(Gun gun) => gun.Say(text);

    public override string ToString() => text;
}
