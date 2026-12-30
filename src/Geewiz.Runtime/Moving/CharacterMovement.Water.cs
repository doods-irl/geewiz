using System.Numerics;

namespace Geewiz;

public sealed partial class CharacterMovement
{
    const float Afloat = .82f;      // how much of it is under when it floats

    Vector3 _swims;
    IWaterSurface? _water;

    /// <summary>How deep its feet are under the water there, or null where there is none.</summary>
    float? Under(Scene scene, CharacterController body)
    {
        var at = body.WorldCenter;
        _water = WaterSurface.At(scene, at);
        return _water?.HeightAt(at) - body.Feet.Y;
    }

    void StartSwimming(CharacterController body)
    {
        Lower(body, false);
        _swims = new Vector3(_going.X, Math.Clamp(body.VerticalSpeed, -12, 0), _going.Z);
        _jump = 0;
        Become(MoveState.Swimming);
    }

    void Swim(Scene scene, CharacterController body, float dt)
    {
        var tall = Tall(body);
        if (!CanSwim || Under(scene, body) is not { } depth || depth < .1f * tall) { Ashore(body); return; }
        if (body.IsGrounded && depth < (SwimsAt - .1f) * tall) { Ashore(body); return; }

        var diving = State == MoveState.Diving;
        var rest = Afloat * tall;
        var over = depth - rest;                                        // how far below where it floats
        var speed = SwimSpeed * (_run ? 1.5f : 1);
        var wanted = _way * speed;
        if (!diving) wanted.Y = 0;
        var up = (_held && PlayerControlled || _pressed ? 1 : 0) - (_low ? 1 : 0);
        if (up != 0) wanted.Y = up * speed;
        else if (diving && MathF.Abs(_way.Y) < .05f) wanted.Y = Floats;

        // At the top it bobs to where it floats, unless it is going down.
        var surface = over < .25f && up >= 0 && wanted.Y >= 0;
        if (surface) wanted.Y = Math.Clamp(over * 5, -2, 2);
        _swims += (wanted - _swims) * (1 - MathF.Exp(-(surface ? 6 : 3.2f) * dt));
        if (_swims.Y > 0 && _swims.Y * dt > over) _swims.Y = over / dt * .5f;       // it doesn't fly out

        var way = Flat(_way);
        if (over < .3f && _noHands <= 0)
        {
            // Out, onto a bank or a jetty.
            if (way.Length() > .3f && CanClimb && Feel(body, body.Feet, Vector3.Normalize(way), .4f * tall, HangHeight + .1f, Reach) is { } bank && Up(body, bank, .4f)) return;
            if (way.Length() > .3f && OntoLadder(scene, body, Vector3.Normalize(way), false)) return;
            if (_pressed)
            {
                Ashore(body);
                _going = way * speed;
                body.Jump(MathF.Sqrt(2 * Gravity * .45f), evenInTheAir: true);
                _jump = 0;
                return;
            }
        }

        var flow = _water!.FlowAt(body.WorldCenter);
        body.Move((_swims + flow) * dt);
        body.VerticalSpeed = 0;
        if (body.Flags.HasFlag(ControllerFlags.Sides) && Unit(Flat(body.WallNormal)) is var wall && Vector3.Dot(_swims, wall) is < 0 and var lost) _swims -= wall * lost;
        Face(way, dt);
        depth = Under(scene, body) ?? depth;
        Become(depth > tall + (diving ? .02f : .12f) ? MoveState.Diving : MoveState.Swimming);
    }

    /// <summary>Out of the water, on its feet or in the air.</summary>
    void Ashore(CharacterController body)
    {
        _going = Flat(_swims);
        _air = body.IsGrounded ? 0 : 1;
        Become(body.IsGrounded ? MoveState.Walking : MoveState.Falling);
    }

    void Breathe(Scene scene, CharacterController body, float dt)
    {
        if (Breath <= 0) { BreathLeft = float.PositiveInfinity; return; }
        if (float.IsInfinity(BreathLeft)) BreathLeft = Breath;
        var mouth = body.Feet + new Vector3(0, body.Height * .9f, 0);
        if (!Underwater.Is(scene, mouth)) { BreathLeft = MathF.Min(Breath, BreathLeft + Breath * dt / 3); return; }
        BreathLeft = MathF.Max(0, BreathLeft - dt);
        if (BreathLeft <= 0 && Drowning > 0 && Entity?.Get<Health>() is { Enabled: true } health) _drowned += Drowning * dt;
        else _drowned = 0;
        // Half a second's worth at a time, so it is felt as blows and not as a trickle.
        if (_drowned >= Drowning * .5f && _drowned > 0) { Entity!.Get<Health>()!.Hurt(_drowned); _drowned = 0; }
    }

    float _drowned;
}
