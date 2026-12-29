using System;
using System.Numerics;
using Geewiz;

/// <summary>The Waves Demo's creatures: they hop after the player, and burn away when they are beaten.</summary>
public class ArenaCreature : Script
{
    [Tooltip("Metres per second")] public float speed = 3;
    [Tooltip("How high it hops, in metres a second")] public float hop = 3;

    CharacterController _body;
    MeshRenderer _look;
    Entity _player;
    float _gone, _wait = Random.Shared.NextSingle();
    bool _beaten;

    void Start()
    {
        _body = Get<CharacterController>();
        _look = Get<MeshRenderer>();
        _player = Find("Player");
        Transform.ScaleTo(Transform.Scale, .4f).From(Vector3.One * .01f);
    }

    void Update()
    {
        if (_beaten)
        {
            _gone += Time.Delta;
            _look.Properties["Amount"] = [Math.Clamp(_gone / 1.1f, 0, 1)];
            _body.SimpleMove(Vector3.Zero);
            return;
        }
        if (_player == null) return;
        var way = _player.Transform.WorldPosition() - Transform.WorldPosition();
        way.Y = 0;
        if (way.Length() < .1f) return;
        way = Vector3.Normalize(way);
        Transform.Rotation = new(0, MathF.Atan2(-way.X, -way.Z) * 180 / MathF.PI, 0);
        _wait -= Time.Delta;
        if (_body.IsGrounded && _wait <= 0) { _body.Jump(hop); _wait = .55f + Random.Shared.NextSingle() * .3f; }
        _body.SimpleMove(way * (_body.IsGrounded ? speed * .3f : speed));
    }

    void OnGone(Harm harm)
    {
        _beaten = true;
        foreach (var part in Entity.Children.ToArray()) Destroy(part);
        if (harm.By is not null) _body.Throw(harm.Way * 3);
    }
}
