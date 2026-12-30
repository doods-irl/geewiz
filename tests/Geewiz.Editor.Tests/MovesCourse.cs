#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Geewiz;

/// <summary>
/// The Movement Demo: runs the course by itself, by telling Character Movement what to do, until a player takes over with WASD (T gives it back). Each place under
/// "Course" is named for how to get there.
/// </summary>
public class MovesCourse : Script
{
    [Tooltip("Begins the tour at this place, counted from 0")] public int beginAt;
    public int rounds;                      // how many times it got all the way round

    CharacterMovement _moves;
    CharacterController _body;
    Entity[] _places;
    MovesLift _lift;
    UIText _doing;
    Vector3 _start, _turn;
    int _next;
    float _leg;
    bool _aboard, _sprung;

    public int Next => _next;

    void Start()
    {
        _moves = Get<CharacterMovement>();
        _body = Get<CharacterController>();
        _places = Find("Course").Children.ToArray();
        _lift = Find("Lift").Get<MovesLift>();
        _doing = Find("Doing")?.Get<UIText>();
        (_start, _turn) = (Position, Rotation);
        _moves.PlayerControlled = false;
        if (beginAt <= 0) return;
        _next = Math.Min(beginAt, _places.Length - 1);
        Position = _places[_next - 1].Transform.WorldPosition() + new Vector3(0, .95f, 0);
    }

    void Update()
    {
        if (!_moves.PlayerControlled && (MathF.Abs(Input.Horizontal) + MathF.Abs(Input.Vertical) > .3f || Input.Pressed("Jump")))
        {
            _moves.Crouch(false);
            _moves.PlayerControlled = true;
        }
        if (Input.Pressed(Key.T)) Again();
        if (!_moves.PlayerControlled) Tour();
        if (_doing != null) _doing.Text = Texts.Humanize(_moves.State.ToString());
    }

    void Again()
    {
        (Position, Rotation, _next, _leg, _aboard, _sprung) = (_start, _turn, 0, 0, false, false);
        _moves.PlayerControlled = false;
        _moves.Crouch(false);
    }

    void Tour()
    {
        var place = _places[_next];
        var to = place.Transform.WorldPosition();
        var feet = _body.Feet;
        var how = place.Name.Split(' ')[0];
        _leg += Time.Delta;

        if (how == "Ride")
        {
            // Waits for the lift, gets on, and goes with it to the other side.
            var middle = _lift.Entity.Transform.Position;
            if (!_aboard && !_lift.AtStart) { _leg = .01f; return; }
            _aboard = true;
            var off = Flat(middle - feet);
            if (off.Length() > .25f) _moves.Go(Vector3.Normalize(off) * Math.Min(1, off.Length()));
            if (_lift.AtEnd) Done();
            return;
        }

        var way = Flat(to - feet);
        var far = way.Length();
        var go = far > .01f ? way / far : Vector3.Zero;
        _moves.Crouch(how is "Slide" or "Crouch" || how == "Dive" && feet.Y > to.Y + .2f);
        if (how == "Hang" && !_sprung && _body.IsGrounded) { _moves.Jump(); _sprung = true; }
        if (how == "Hang" && _moves.State == MoveState.Hanging && _moves.StateTime < 1.8f) go = new Vector3(1, 0, 0);   // along the ledge first
        if (how == "Dive") go = Vector3.Normalize(to - feet);
        _moves.Go(go, how is "Run" or "Slide");

        var there = far < .5f && (how is "Swim" or "Dive" || _body.IsGrounded && MathF.Abs(feet.Y - to.Y) < .5f);
        if (there) Done();
        else if (_leg > 14) { Position = to + new Vector3(0, 1, 0); Done(); Log($"The tour got stuck on its way to {place.Name}"); }
    }

    void Done()
    {
        (_leg, _aboard, _sprung) = (0, false, false);
        if (++_next < _places.Length) return;
        rounds++;
        Again();
    }

    static Vector3 Flat(Vector3 v) => new(v.X, 0, v.Z);
}

/// <summary>Goes to and fro between where it stands and a place beside that, resting at both ends. A Character Controller standing on it goes along.</summary>
public class MovesLift : Script
{
    public Vector3 by = new(0, 0, -6);
    public float seconds = 3, rest = 2;

    Vector3 _from;
    float _time;

    public bool AtStart => _time < rest;
    public bool AtEnd => _time >= rest + seconds && _time < rest * 2 + seconds;

    void Start() => _from = Position;

    void Update()
    {
        _time = (_time + Time.Delta) % (2 * (rest + seconds));
        var half = rest + seconds;
        var t = _time < half ? Math.Clamp((_time - rest) / seconds, 0, 1) : 1 - Math.Clamp((_time - half - rest) / seconds, 0, 1);
        Position = _from + by * (t * t * (3 - 2 * t));
    }
}
