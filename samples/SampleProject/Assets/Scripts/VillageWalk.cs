using System;
using System.Numerics;
using Geewiz;

/// <summary>The Village Map Demo: walk and look with the project's input actions; the screen shows a dash that recharges, and the map zooms with the wheel.</summary>
public class VillageWalk : Script
{
    [Tooltip("Metres per second")] public float speed = 6;
    [Tooltip("Seconds until the next dash")] public float recharge = 3;

    CharacterController _body;
    Entity _camera;
    UIImage _dash;
    UIMap _map;
    float _turn, _tip = -14, _ready = 1, _dashing;

    // What people say when you come near, each once in a while.
    float _farmerQuiet, _guardQuiet;

    void Greet(string who, float near, ref float quiet, string says)
    {
        quiet -= Time.Delta;
        if (quiet > 0 || Find(who) is not { } person || Vector3.Distance(person.Transform.Position, Transform.Position) > near) return;
        quiet = 25;
        Subtitles.Say(says, who, from: person);
    }

    void Start()
    {
        _body = Get<CharacterController>();
        _camera = Find("Main Camera");
        _dash = Find("Dash Ready").Get<UIImage>();
        _map = Find("Map").Get<UIMap>();
    }

    void Update()
    {
        Greet("Farmer", 7, ref _farmerQuiet, DayAndNight.IsDark ? "Off home with you, it's late." : "They won't bite today. The fish, I mean.");
        Greet("Guard", 8, ref _guardQuiet, "Not one step closer. I mean it.");
        Cursor.Locked = true;
        var look = Input.Vector("Look") * (Input.MouseDelta != Vector2.Zero ? 0.15f : 150 * Time.Delta);
        _turn -= look.X;
        _tip = Math.Clamp(_tip + look.Y * (Input.MouseDelta != Vector2.Zero ? -1 : 1), -50, 4);

        var move = Input.Vector("Move");
        var walk = Vector3.Transform(new Vector3(move.X, 0, -move.Y), Quaternion.CreateFromAxisAngle(Vector3.UnitY, _turn * MathF.PI / 180));
        if (walk != Vector3.Zero) Transform.Rotation = new(0, MathF.Atan2(-walk.X, -walk.Z) * 180 / MathF.PI, 0);
        if (Input.Pressed("Jump") && _ready >= 1 && walk != Vector3.Zero) (_ready, _dashing) = (0, 0.25f);
        _dashing -= Time.Delta;
        _ready = Math.Min(1, _ready + Time.Delta / recharge);
        _body.SimpleMove(walk * speed * (_dashing > 0 ? 3 : 1));

        _dash.Amount = _ready;
        _dash.Color = _ready >= 1 ? new(1, 0.8f, 0.3f, 1) : new(0.6f, 0.6f, 0.65f, 0.9f);
        if (Input.Scroll != 0) _map.Range = Math.Clamp(_map.Range * MathF.Pow(0.85f, Input.Scroll), 10, 120);
    }

    void LateUpdate()
    {
        var turned = Quaternion.CreateFromYawPitchRoll(_turn * MathF.PI / 180, _tip * MathF.PI / 180, 0);
        _camera.Transform.Position = Entity.Transform.WorldPosition() + new Vector3(0, 1.1f, 0) + Vector3.Transform(new Vector3(0, 0, 5.5f), turned);
        _camera.Transform.Rotation = new(_tip, _turn, 0);
    }
}
