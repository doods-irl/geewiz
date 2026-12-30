using System;
using System.Numerics;
using Geewiz;

/// <summary>The Waves Demo's player: walks, jumps and shoots at what is in the middle of the picture.</summary>
public class ArenaPlayer : Script
{
    [Tooltip("Metres per second")] public float speed = 5.5f;
    [PrefabFile] public string bullet = "";
    [Tooltip("Seconds between shots")] public float between = .16f;

    CharacterController _body;
    Entity _camera;
    Spawner _waves;
    UIText _text;
    float _turn, _tip = -8, _wait;
    int _beaten;

    void Start()
    {
        _body = Get<CharacterController>();
        _camera = Find("Main Camera");
        _waves = Find("Waves").Get<Spawner>();
        _text = Find("Wave Text").Get<UIText>();
        Health.WasGone += harm => { if (harm.Health.Side == "Creatures") _beaten++; };
    }

    void Update()
    {
        Cursor.Locked = true;
        var mouse = Input.MouseDelta != Vector2.Zero;
        var look = Input.Vector("Look") * (mouse ? .13f : 150 * Time.Delta);
        _turn -= look.X;
        _tip = Math.Clamp(_tip + look.Y * (mouse ? -1 : 1), -50, 35);
        var move = Input.Vector("Move");
        _body.SimpleMove(Vector3.Transform(new Vector3(move.X, 0, -move.Y), Quaternions.Euler(0, _turn, 0)) * speed);
        if (Input.Pressed("Jump")) _body.Jump(5.5f);
        Transform.Rotation = new(0, _turn, 0);

        _wait -= Time.Delta;
        if (Input.Down("Fire") && _wait <= 0 && Get<Health>().Current > 0) Shoot();

        _text.Text = _waves.IsOver ? $"All clear\n<size=24>{_beaten} beaten</size>"
            : _waves.Rest > 0 ? $"Wave {_waves.Wave} in {MathF.Ceiling(_waves.Rest):0}\n<size=24>{_beaten} beaten</size>"
            : $"Wave {_waves.Wave}\n<size=24>{_waves.Left} left   {_beaten} beaten</size>";
    }

    void Shoot()
    {
        _wait = between;
        var (eye, ahead) = (_camera.Transform.WorldPosition(), _camera.Transform.Forward());
        var aim = Physics.Raycast(eye + ahead * 3.5f, ahead, out var hit, 80, ignore: Entity) ? hit.Point : eye + ahead * 80;
        var from = Transform.WorldPosition() + Vector3.Transform(new Vector3(.35f, .45f, -.5f), Transform.WorldRotation());
        var shot = Prefabs.Instantiate(bullet);
        shot.Transform.Position = from;
        Entity.Scene.Attach(shot, null);
        shot.Get<Bullet>().Fire(Vector3.Normalize(aim - from), shooter: Entity);
        Audio.PlayOneShot("Steps/Metal 1", from, .5f, pitch: 1.7f);
    }

    void LateUpdate()
    {
        var turned = Quaternions.Euler(_tip, _turn, 0);
        _camera.Transform.Position = Transform.WorldPosition() + new Vector3(0, .9f, 0) + Vector3.Transform(new Vector3(.7f, 0, 3.2f), turned);
        _camera.Transform.Rotation = new(_tip, _turn, 0);
    }
}
