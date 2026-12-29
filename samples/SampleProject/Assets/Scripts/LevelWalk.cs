using System;
using System.Linq;
using System.Numerics;
using Geewiz;

/// <summary>The Level Building Demo: walks through the level by itself. WASD takes over (drag with the mouse to look, Space jumps), and T goes back to the tour.</summary>
public class LevelWalk : Script
{
    [Range(0.5f, 10), Tooltip("Metres per second")] public float speed = 2.6f;

    Vector3[] _way = [];
    Vector3 _start;
    int _next;
    bool _tour = true;
    float _yaw, _pitch, _stuck;
    CharacterController _body;
    Entity _eyes;

    void Start()
    {
        _body = Get<CharacterController>();
        _eyes = Find("Main Camera");
        _way = Find("Tour").Children.Select(c => c.Transform.WorldPosition()).ToArray();
        _start = Position;
        Look(_way[0] - Position, 1);
    }

    void Update()
    {
        var wish = new Vector2(Input.Horizontal, Input.Vertical);
        if (wish.LengthSquared() > 0.01f || Input.Pressed(Key.Space)) _tour = false;
        if (Input.Pressed(Key.T)) { Position = _start; _next = 0; _tour = true; }

        var move = Vector3.Zero;
        if (_tour)
        {
            var to = _way[_next] - _body.Feet;
            to.Y = 0;
            if (to.Length() < 0.2f)
            {
                _next = (_next + 1) % _way.Length;
                if (_next == 0) Position = _start;
            }
            else
            {
                // Slower round corners, and looking where it goes.
                Look(to, 1 - MathF.Exp(-4 * Time.Delta));
                move = Vector3.Normalize(to);
            }
        }
        else
        {
            if (Input.MouseDown(0) || Input.MouseDown(1))
            {
                _yaw -= Input.MouseDelta.X * 0.2f;
                _pitch = Math.Clamp(_pitch - Input.MouseDelta.Y * 0.2f, -85, 85);
            }
            var (sin, cos) = MathF.SinCos(_yaw * MathF.PI / 180);
            move = new Vector3(cos, 0, -sin) * wish.X + new Vector3(-sin, 0, -cos) * wish.Y;
            if (move.Length() > 1) move = Vector3.Normalize(move);
            if (Input.Pressed(Key.Space)) _body.Jump(4.5f);
        }
        _body.SimpleMove(move * speed);
        _eyes.Transform.Position = _body.Feet + new Vector3(0, 1.6f, 0);
        _eyes.Transform.Rotation = new Vector3(_pitch, _yaw, 0);
    }

    void Look(Vector3 way, float how)
    {
        var wanted = MathF.Atan2(-way.X, -way.Z) * 180 / MathF.PI;
        _yaw += Maths.DeltaAngle(_yaw, wanted) * how;
        _pitch += (-4 - _pitch) * how;
    }
}
