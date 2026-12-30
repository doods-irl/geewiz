using System.Numerics;

namespace Geewiz;

public sealed partial class CharacterMovement
{
    /// <summary>The edge of something it could get onto: where on it, how high, and which way its face looks (away from it, level).</summary>
    readonly record struct Ledge(Entity On, Vector3 Edge, Vector3 Out);

    /// <summary>
    /// The edge ahead whose top is between two heights above the feet. An upright probe as tall as that feels forward for a face, then one comes down just behind the
    /// face to find its top, and a last one finds exactly where the face is right under the edge.
    /// </summary>
    Ledge? Feel(CharacterController body, Vector3 feet, Vector3 into, float low, float high, float reach)
    {
        const float thin = .06f;
        if (high - low < .05f) return null;
        var tall = MathF.Max(high - low, .2f);
        var middle = feet + new Vector3(0, high - tall / 2, 0);
        if (body.Feel(middle, thin, tall, into, body.Radius + reach) is not { Overlapping: false } face) return null;
        if (face.Entity.Get<CharacterController>() is not null) return null;
        var normal = new Vector3(face.Normal.X, 0, face.Normal.Z);
        if (normal.Length() < .25f) return null;
        normal = Vector3.Normalize(normal);
        if (Vector3.Dot(normal, into) > -.5f) return null;                         // too much to one side

        var over = face.Point - normal * .1f;
        const float above = .12f;
        if (body.Feel(over with { Y = feet.Y + high + above }, .04f, .1f, -Vector3.UnitY, high - low + above + .1f) is not { Overlapping: false } top) return null;
        if (top.Normal.Y < body.WalkableNormal) return null;
        var height = top.Point.Y;
        if (height < feet.Y + low - .02f || height > feet.Y + high + .02f) return null;

        var edge = face.Point with { Y = height };
        var from = middle with { Y = height - .12f };
        if (body.Feel(from, .04f, .1f, into, body.Radius + reach + .1f) is { Overlapping: false } side && MathF.Abs(side.Normal.Y) < .5f
            && Unit(Flat(side.Normal)) is var flat && Vector3.Dot(flat, into) < -.5f)
            (normal, edge) = (flat, side.Point with { Y = height });
        return new(top.Entity, edge, normal);
    }

    float Lowest(CharacterController body) => body.StepHeight + .08f;

    /// <summary>The highest thing it gets onto from the ground without a jump first.</summary>
    float ClimbsFromGround => MathF.Min(HangHeight - .35f, 1.5f);

    // ---------------------------------------------------------------- from the ground

    /// <summary>A low wall in front: over it, or up onto it if it's too thick. Whether it did either.</summary>
    bool OverOrUp(CharacterController body, Vector3 into, bool asked)
    {
        var fast = VaultWhenRunning && _run;        // whatever its speed: a hitch may have run it into the wall first
        if (!asked && !fast) return false;
        var high = MathF.Max(CanVault ? VaultHeight : 0, CanClimb && asked ? ClimbsFromGround : 0);
        // A fast one starts sooner, so it isn't stopped by the wall first.
        var reach = MathF.Max(Reach, fast ? Flat(body.Velocity).Length() * .09f : 0);
        if (Feel(body, body.Feet, into, Lowest(body), high, reach) is not { } ledge) return false;
        if (CanVault && ledge.Edge.Y - body.Feet.Y <= VaultHeight && Vault(body, ledge)) return true;
        return asked && CanClimb && Up(body, ledge, .3f);
    }

    bool Vault(CharacterController body, Ledge ledge)
    {
        var over = -ledge.Out;
        for (var deep = .1f; deep <= VaultDepth + .001f; deep += .1f)
        {
            // The first place behind the edge where it goes down again.
            var at = ledge.Edge + over * (deep + .05f);
            if (body.Feel(at + new Vector3(0, .15f, 0), .04f, .1f, -Vector3.UnitY, .45f) is { } hit)
            {
                if (hit.Overlapping || hit.Point.Y > ledge.Edge.Y + .1f) return false;      // something stands on it
                continue;
            }
            var beyond = ledge.Edge + over * (deep + body.Radius + .1f) + new Vector3(0, .03f, 0);
            var on = ledge.Edge + over * (deep / 2) + new Vector3(0, .03f, 0);
            var low = MathF.Min(CrouchHeight, body.Height);
            if (!body.FitsAt(beyond, low) || !body.FitsAt(on, low)) return false;
            var before = ledge.Edge + ledge.Out * (body.Radius * .4f) + new Vector3(0, .03f, 0);
            var pace = Math.Clamp(Flat(body.Velocity).Length(), 3, 7);
            var length = Vector3.Distance(body.Feet, before) + Vector3.Distance(before, beyond);
            var going = MathF.Max(Vector3.Dot(_going, over), MathF.Min(WalkSpeed, RunSpeed));
            Take(body, MoveState.Vaulting, ledge.On, length / pace, MoveState.Falling, before, beyond);
            _going = over * going;                  // and lands running
            return true;
        }
        return false;
    }

    /// <summary>Pulls itself up onto a ledge, crouching if that is all there's room for. False when there's no room.</summary>
    bool Up(CharacterController body, Ledge ledge, float seconds)
    {
        var top = ledge.Edge - ledge.Out * (body.Radius + .08f) + new Vector3(0, .03f, 0);
        var tall = IsLow ? _tall : body.Height;
        if (!body.FitsAt(top, tall))
        {
            if (!CanCrouch || !body.FitsAt(top, MathF.Max(CrouchHeight, 2 * body.Radius + .02f))) return false;
            Lower(body, true);
        }
        // Straight up first, then over: is the way up clear?
        var up = body.Feet with { Y = top.Y };
        var rise = top.Y - body.Feet.Y;
        if (rise > .02f && body.Feel(body.WorldCenter, body.Radius * .9f, body.Height, Vector3.UnitY, rise) is not null)
        {
            Lower(body, false);
            return false;
        }
        _going = default;
        Take(body, MoveState.Climbing, ledge.On, seconds + .22f * MathF.Max(rise, 0), MoveState.Walking, up, top);
        return true;
    }

    // ---------------------------------------------------------------- in the air

    /// <summary>Catches a ledge it jumps at or falls past, or goes straight up onto a lower one. Whether it did.</summary>
    bool Catch(CharacterController body, Vector3 into)
    {
        if (!CanClimb || body.VerticalSpeed > 1.5f || body.VerticalSpeed < -14) return false;
        if (Feel(body, body.Feet, into, Lowest(body), HangHeight + .2f, Reach) is not { } ledge) return false;
        var height = ledge.Edge.Y - body.Feet.Y;
        if (height < HangHeight - .35f) return Up(body, ledge, .25f);
        var hung = HangsAt(body, ledge);
        if (!body.FitsAt(hung, body.Height)) return Up(body, ledge, .35f);
        _grip = CharacterController.Hold.At(ledge.On, ledge.Edge);
        _out = ledge.Out;
        _going = default;
        _jump = 0;
        Become(MoveState.Hanging);
        Hang(body, 1f / 60);
        return true;
    }

    CharacterController.Hold _grip;
    Vector3 _out;

    Vector3 HangsAt(CharacterController body, Ledge ledge) => ledge.Edge + ledge.Out * (body.Radius + .04f) - new Vector3(0, HangHeight, 0);

    void Hang(CharacterController body, float dt)
    {
        if (!_grip.Stands) { Drop(); return; }
        var turned = _grip.Yaw;
        if (turned != 0) _out = Vector3.Transform(_out, Quaternion.CreateFromAxisAngle(Vector3.UnitY, turned * MathF.PI / 180));
        var edge = _grip.Now;
        Ledge? At(Vector3 place) => Feel(body, place + _out * (body.Radius + .1f) - new Vector3(0, HangHeight, 0), -_out, HangHeight - .3f, HangHeight + .3f, .35f);
        if (At(edge) is not { } ledge) { Drop(); return; }

        var up = PlayerControlled && _told is null ? _climb : -Vector3.Dot(_way, _out);
        if (_low || up < -.5f && _pressed == false && StateTime > .25f && _way.Length() > .5f) { Drop(); return; }
        if (_pressed && up < -.3f)
        {
            // Leaps off backwards.
            Drop();
            _jump = 0;
            _going = _out * WalkSpeed;
            body.Jump(MathF.Sqrt(2 * Gravity * JumpHeight * .6f), evenInTheAir: true);
            return;
        }
        if ((_pressed || up > .5f && StateTime > .3f) && Up(body, ledge, .35f)) return;

        // Along the ledge, as long as there is some under both hands.
        var along = Vector3.Cross(Vector3.UnitY, _out);
        var side = Vector3.Dot(_way, along);
        if (MathF.Abs(side) > .3f && ShimmySpeed > 0)
        {
            var step = along * (side * ShimmySpeed * dt);
            if (At(edge + step + along * (MathF.Sign(side) * body.Radius * .8f)) is { } hand && MathF.Abs(hand.Edge.Y - edge.Y) < .15f
                && At(edge + step) is { } next && body.FitsAt(HangsAt(body, next), body.Height)) ledge = next;
        }
        _grip = CharacterController.Hold.At(ledge.On, ledge.Edge);
        _out = ledge.Out;
        var hung = HangsAt(body, ledge);
        var feet = body.Feet;
        var by = hung - feet;
        var most = 6 * dt;                                      // swings to it, rather than being there at once
        if (by.Length() > most && StateTime < .3f) hung = feet + Vector3.Normalize(by) * most;
        body.Place(hung + new Vector3(0, body.Height / 2, 0));
        Face(-_out, dt);
    }

    // ---------------------------------------------------------------- ladders

    bool OntoLadder(Scene scene, CharacterController body, Vector3 into, bool grounded)
    {
        foreach (var ladder in scene.Active<Ladder>())
        {
            if (!ladder.Enabled || !ladder.CanClimb || LadderSpeed <= 0) continue;
            var (up, off) = (ladder.Up, Unit(Flat(ladder.Out)));
            if (up.Y < .5f || off == default) continue;                                 // lying down
            var from = body.Feet - ladder.Foot;
            var (along, side, away) = (Vector3.Dot(from, up), Vector3.Dot(from, ladder.Side), Vector3.Dot(from, off));
            if (MathF.Abs(side) > ladder.Breadth / 2 + .15f) continue;
            var towards = Vector3.Dot(into, off);
            if (towards < -.5f && along > -.4f && along < ladder.Length - .5f && away > 0 && away < body.Radius + .4f)
            {
                On = ladder;
                (_going, _jump) = (default, 0);
                Lower(body, false);
                Become(MoveState.OnLadder);
                return true;
            }
            // From the floor at its top: turns round and gets on.
            if (grounded && towards > .5f && MathF.Abs(along - ladder.Length) < .45f && away > -(body.Radius + .45f) && away < .1f)
            {
                _going = default;
                var on = ladder.Foot + up * MathF.Max(ladder.Length - .7f, .1f) + off * (body.Radius + .15f);
                Take(body, MoveState.Climbing, ladder.Entity!, .7f, MoveState.OnLadder, on with { Y = body.Feet.Y + .02f }, on);
                _path!.Onto = ladder;
                return true;
            }
        }
        return false;
    }

    void Climb(CharacterController body, float dt)
    {
        if (On is not { Enabled: true, CanClimb: true, Entity: { Scene: not null } thing } ladder || !thing.IsActiveInHierarchy()) { Drop(); return; }
        var (up, off) = (ladder.Up, Unit(Flat(ladder.Out)));
        if (_low) { Drop(); return; }
        if (_pressed)
        {
            // Off, the way it is asked to go, or straight back.
            var way = Unit(Flat(_way) is var asked && Vector3.Dot(asked, off) > .3f ? asked : off);
            Drop();
            _jump = 0;
            _going = way * WalkSpeed;
            body.Jump(MathF.Sqrt(2 * Gravity * JumpHeight * .5f), evenInTheAir: true);
            return;
        }
        var along = Vector3.Dot(body.Feet - ladder.Foot, up);
        var wants = Math.Clamp(_climb, -1, 1) * LadderSpeed * (_run ? 1.6f : 1);
        if (wants > 0 && along >= ladder.Length - .75f)
        {
            // Onto the floor at the top, if there is one with room.
            var top = ladder.Foot + up * ladder.Length - off * (body.Radius + .25f);
            if (body.Feel(top + new Vector3(0, .5f, 0), .05f, .12f, -Vector3.UnitY, .9f) is { Overlapping: false } floor && floor.Normal.Y >= body.WalkableNormal
                && top with { Y = floor.Point.Y + .03f } is var place && body.FitsAt(place, body.Height))
            {
                On = null;
                _noHands = .3f;
                Take(body, MoveState.Climbing, floor.Entity, .55f, MoveState.Walking, body.Feet with { Y = place.Y }, place);
                return;
            }
            wants = 0;
        }
        var to = ladder.Foot + up * Math.Clamp(along + wants * dt, -.3f, ladder.Length) + off * (body.Radius + .15f);
        var by = to - body.Feet;
        var across = Flat(by) - Flat(up * (wants * dt));
        var most = 4 * dt;
        if (across.Length() > most) by -= across - Vector3.Normalize(across) * most;    // eases to its middle
        body.Move(by);
        body.VerticalSpeed = 0;
        Face(-off, dt);
        if (wants < 0 && (body.IsGrounded || along < -.25f)) { (On, _noHands, _air) = (null, .4f, 0); Become(MoveState.Walking); }
    }
}
