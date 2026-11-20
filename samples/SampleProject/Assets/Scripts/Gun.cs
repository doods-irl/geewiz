// Gun: fires its actions, in order, when you press Fire (the left mouse button or the gamepad's right trigger).
// Build it in the Inspector: use the + on the Actions list to add a piece (Recoil, Spawn Object, Say...), open an
// item to set its fields, and drag items (or use the arrows) to change the order. New pieces are classes that
// extend GunAction, in GunActions.cs.

public List<GunAction> actions = new();
public float cooldown = 0.25f;

float _ready;

void Update()
{
    if (Time.Elapsed >= _ready && Input.Pressed("Fire"))
    {
        _ready = Time.Elapsed + cooldown;
        Fire();
    }
}

public void Fire()
{
    foreach (var action in actions) action.Run(this);
}

// What the pieces can ask of the gun.
public Vector3 Aim => Forward;

public void Kick(float metres) => Position -= Forward * metres;

public Entity SpawnAt(string prefab, Vector3 offset) => Spawn(prefab, Vector3.Transform(offset, Entity!.Transform.WorldMatrix()));

public void Say(string text) => Log(text);
