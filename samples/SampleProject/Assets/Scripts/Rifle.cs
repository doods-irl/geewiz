// Rifle: a gun whose steps are a list of unrelated classes (see RifleParts.cs), in the order they happen when it fires.
// Press E (the Interact action) while playing. In the Inspector, the + on the Custom list offers exactly the classes named
// in [Accepts]; add them, open them to set their fields, and drag them into the order you want.

[Accepts(typeof(Kick), typeof(MuzzleFlash), typeof(EjectCase))]
public List<object> custom = new();

public string fireAction = "Interact";
public float cooldown = 0.2f;

Vector3 _rest;
Vector3 _kick;
float _ready;
readonly List<(Entity Thing, float Until)> _expiring = new();

void Start() => _rest = Rotation;

void Update()
{
    // The kick eases back to where the rifle started.
    _kick = Vector3.Lerp(_kick, Vector3.Zero, Math.Min(1, 12 * Time.Delta));
    Rotation = _rest + _kick;

    // Flashes and cases go away after a moment.
    for (var i = _expiring.Count - 1; i >= 0; i--)
        if (Time.Elapsed >= _expiring[i].Until)
        {
            Destroy(_expiring[i].Thing);
            _expiring.RemoveAt(i);
        }

    if (Time.Elapsed >= _ready && Input.Pressed(fireAction))
    {
        _ready = Time.Elapsed + cooldown;
        Fire();
    }
}

public void Fire()
{
    foreach (var step in custom)
        switch (step)
        {
            case Kick kick: _kick += new Vector3(Pick(kick.pitch), Pick(kick.yaw), Pick(kick.spin)); break;
            case MuzzleFlash flash: Flash(flash); break;
            case EjectCase eject: Eject(eject); break;
        }
}

void Flash(MuzzleFlash flash)
{
    var light = Spawn("Muzzle Flash", Vector3.Transform(flash.offset, Entity!.Transform.WorldMatrix()));
    light.Add(new Light { Kind = LightType.Point, Color = flash.color, Intensity = flash.intensity, Range = 6 });
    _expiring.Add((light, Time.Elapsed + flash.seconds));
}

void Eject(EjectCase eject)
{
    for (var i = 0; i < eject.count; i++)
    {
        var shell = Spawn("Case", Vector3.Transform(eject.offset, Entity!.Transform.WorldMatrix()));
        shell.Transform.Scale = new Vector3(0.04f, 0.04f, 0.1f);
        shell.Add(new MeshRenderer { Shape = PrimitiveShape.Cube, Color = new Vector4(0.85f, 0.7f, 0.25f, 1) });
        shell.Add(Collider.Box());
        shell.Add(new Rigidbody { Mass = 0.02f, Velocity = (Right + Up * 0.8f) * eject.speed + Vector3.Transform(new Vector3(0, 0, -0.5f), Entity.Transform.WorldRotation()) * Pick(new Vector2(-1, 1)) });
        _expiring.Add((shell, Time.Elapsed + 3));
    }
}

static float Pick(Vector2 range) => range.X + Random.Shared.NextSingle() * (range.Y - range.X);
