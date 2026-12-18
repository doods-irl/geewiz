// NetPlayer: each player's character in the Multiplayer Demo. The machine that owns it moves it (the Move action),
// and its NetworkTransform (client authority) shows that movement on every other machine. The server picks its
// colour, and [Synced] makes every machine paint it the same. E rings the bell (see NetBell).

float speed = 4;
[Synced] Vector4 colour = new(1, 1, 1, 1);

void Start()
{
    if (IsServer) colour = Palette(Get<NetworkObject>()?.Owner ?? 0);
}

void Update()
{
    Get<MeshRenderer>()!.Color = colour;
    if (!IsOwner) return;
    var move = Input.Vector("Move");
    Position += new Vector3(move.X, 0, -move.Y) * speed * Time.Delta;
    if (Input.Pressed("Interact")) Find("Bell")?.Get<NetBell>()?.Ring();
}

static Vector4 Palette(int owner) => (owner % 4) switch
{
    0 => new(0.95f, 0.55f, 0.25f, 1),
    1 => new(0.3f, 0.6f, 0.95f, 1),
    2 => new(0.45f, 0.82f, 0.4f, 1),
    _ => new(0.85f, 0.4f, 0.75f, 1),
};
