#nullable disable
using System;
using System.Collections.Generic;
using System.Numerics;
using Geewiz;

/// <summary>The Controls Demo: walk, look, jump and throw with the project's input actions, and change every one of them in the menu Pause opens.</summary>
public class ControlsRoom : Script
{
    [Tooltip("Metres per second")] public float speed = 5;
    [Tooltip("Metres per second, upwards")] public float jump = 5.5f;
    [Tooltip("Degrees for each step of the mouse")] public float mouseTurn = 0.15f;
    [Tooltip("Degrees a second with a stick")] public float stickTurn = 150;

    CharacterController _body;
    Entity _camera, _game, _lamp;
    float _turn, _tip = -12, _shown;
    int _colour;
    readonly Queue<Entity> _balls = new();

    static readonly Vector4[] Colours = { new(0.95f, 0.55f, 0.15f, 1), new(0.2f, 0.65f, 0.95f, 1), new(0.45f, 0.85f, 0.35f, 1), new(0.9f, 0.3f, 0.6f, 1) };

    void Start()
    {
        _body = Get<CharacterController>();
        _camera = Find("Main Camera");
        _game = Find("Game");
        _lamp = Find("Lamp");
        Paint();
    }

    void Paint()
    {
        _lamp.Get<MeshRenderer>().Color = Colours[_colour];
        Gamepad.SetLight(Colours[_colour]);     // a PlayStation gamepad glows the same colour
    }

    void Update()
    {
        var playing = _game.Active;     // the controls menu hides the game's own screen
        Cursor.Visible = !playing;
        Cursor.Locked = playing;
        var walk = Vector3.Zero;
        // (Not in the first moment after the menu closes: that press was for the menu.)
        _shown = playing ? _shown + Time.Delta : 0;
        if (_shown > 0.1f)
        {
            var look = Input.Vector("Look");
            var by = Input.MouseDelta != Vector2.Zero ? mouseTurn : stickTurn * Time.Delta;
            _turn -= look.X * by;
            _tip = Math.Clamp(_tip + look.Y * by * (Input.MouseDelta != Vector2.Zero ? -1 : 1), -50, 25);

            var move = Input.Vector("Move");
            walk = Vector3.Transform(new Vector3(move.X, 0, -move.Y), Quaternion.CreateFromAxisAngle(Vector3.UnitY, _turn * MathF.PI / 180)) * speed;

            // Pressed up to a tenth of a second before landing still jumps.
            if (_body.IsGrounded && Input.PressedWithin("Jump", 0.1f) && _body.Jump(jump)) Gamepad.Rumble(0.2f, 0, 0.08f);
            if (Input.Pressed("Fire")) Throw();
            if (Input.Pressed("Interact")) { _colour = (_colour + 1) % Colours.Length; Paint(); }
            if (Input.Pressed("Pause")) UIMenu.Show(Entity.Scene, "Controls");
        }
        _body.SimpleMove(walk);
    }

    void LateUpdate()
    {
        var turned = Quaternion.CreateFromYawPitchRoll(_turn * MathF.PI / 180, _tip * MathF.PI / 180, 0);
        var head = Entity.Transform.WorldPosition() + new Vector3(0, 1.1f, 0);
        _camera.Transform.Position = head + Vector3.Transform(new Vector3(0, 0, 5.5f), turned);
        _camera.Transform.Rotation = new(_tip, _turn, 0);
    }

    void Throw()
    {
        var way = Vector3.Transform(-Vector3.UnitZ, Quaternion.CreateFromYawPitchRoll(_turn * MathF.PI / 180, 0.12f, 0));
        var ball = Entity.Scene.Create("Ball");
        ball.Transform.Position = Entity.Transform.WorldPosition() + way * 0.9f + new Vector3(0, 0.5f, 0);
        ball.Transform.Scale = new(0.35f);
        ball.Add(new MeshRenderer { Shape = PrimitiveShape.Sphere, Shader = "PBR", Color = Colours[_colour] });
        ball.Add(Collider.Sphere());
        ball.Add(new Rigidbody { Mass = 6, Velocity = way * 16 });
        _balls.Enqueue(ball);
        if (_balls.Count > 12) Destroy(_balls.Dequeue());
        Gamepad.Rumble(0.6f, 0.4f, 0.15f);
    }
}
