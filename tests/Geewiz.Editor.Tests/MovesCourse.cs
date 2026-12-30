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

/// <summary>A figure of simple shapes, posed by what Character Movement says it is doing: what an animation set does for a proper character.</summary>
public class MovesFigure : Script
{
    // Degrees, forwards is up: the whole figure's lean, then thighs, knees, shoulders and elbows, left and right. Drop is how far the hips come down.
    struct Pose
    {
        public float Lean, ThighL, ThighR, KneeL, KneeR, ArmL, ArmR, ElbowL, ElbowR, Drop, Out;
        public static Pose Mix(Pose a, Pose b, float t)
        {
            float M(float x, float y) => x + (y - x) * t;
            return new Pose
            {
                Lean = M(a.Lean, b.Lean), ThighL = M(a.ThighL, b.ThighL), ThighR = M(a.ThighR, b.ThighR), KneeL = M(a.KneeL, b.KneeL), KneeR = M(a.KneeR, b.KneeR),
                ArmL = M(a.ArmL, b.ArmL), ArmR = M(a.ArmR, b.ArmR), ElbowL = M(a.ElbowL, b.ElbowL), ElbowR = M(a.ElbowR, b.ElbowR), Drop = M(a.Drop, b.Drop), Out = M(a.Out, b.Out),
            };
        }
    }

    CharacterMovement _moves;
    CharacterController _body;
    Entity _hips, _thighL, _thighR, _kneeL, _kneeR, _armL, _armR, _elbowL, _elbowR;
    Pose _pose;
    float _stride;

    void Start()
    {
        _moves = Entity.Parent.Get<CharacterMovement>();
        _body = Entity.Parent.Get<CharacterController>();
        Entity Part(string name) => Entity.SelfAndDescendants().First(e => e.Name == name);
        (_hips, _thighL, _thighR, _kneeL, _kneeR) = (Part("Hips"), Part("Thigh L"), Part("Thigh R"), Part("Knee L"), Part("Knee R"));
        (_armL, _armR, _elbowL, _elbowR) = (Part("Arm L"), Part("Arm R"), Part("Elbow L"), Part("Elbow R"));
    }

    void LateUpdate()
    {
        var speed = _moves.Speed;
        var climb = _body.Velocity.Y;
        _stride += Time.Delta * (_moves.State switch
        {
            MoveState.OnLadder => climb * 5.2f,
            MoveState.Hanging => speed * 5,
            MoveState.Swimming or MoveState.Diving => 3 + speed * 1.6f,
            MoveState.Crouching => speed * 4,
            _ => 2.2f * MathF.Sqrt(speed) + speed * .85f,
        });
        var (s, c) = MathF.SinCos(_stride);
        var run = Math.Clamp(speed / 6.5f, 0, 1);
        var how = Math.Min(1, speed / 1.5f);
        var p = _moves.Progress;
        var pose = _moves.State switch
        {
            MoveState.Falling => new Pose { Lean = -6, ThighL = 38, ThighR = -8, KneeL = -60, KneeR = -35, ArmL = 35, ArmR = 70, ElbowL = 35, ElbowR = 30, Out = 28 },
            MoveState.Crouching => new Pose
            {
                Lean = -18, Drop = .42f, ThighL = 78 + 22 * s * how, ThighR = 78 - 22 * s * how, KneeL = -122 + 14 * c * how, KneeR = -122 - 14 * c * how,
                ArmL = 40 - 20 * s * how, ArmR = 40 + 20 * s * how, ElbowL = 60, ElbowR = 60, Out = 6,
            },
            MoveState.Sliding => new Pose { Lean = 48, Drop = .62f, ThighL = 40, ThighR = 72, KneeL = -8, KneeR = -70, ArmL = -55, ArmR = 45, ElbowL = 15, ElbowR = 40, Out = 22 },
            MoveState.Hanging => new Pose
            {
                ThighL = 14 + 10 * s * how, ThighR = 14 - 10 * s * how, KneeL = -28, KneeR = -28, ArmL = 172, ArmR = 172, ElbowL = 6, ElbowR = 6, Out = 6 + 8 * MathF.Abs(s) * how,
            },
            MoveState.Climbing => new Pose { Lean = -22 * p, ThighL = 20 + 75 * MathF.Sin(p * MathF.PI), ThighR = 8, KneeL = -30 - 70 * MathF.Sin(p * MathF.PI), KneeR = -20, ArmL = 165 - 140 * p, ArmR = 165 - 140 * p, ElbowL = 40 * p, ElbowR = 40 * p, Out = 6 },
            MoveState.Vaulting => new Pose { Lean = -30, Drop = -.05f, ThighL = 85, ThighR = 60, KneeL = -80, KneeR = -95, ArmL = 70 - 90 * p, ArmR = 95 - 40 * p, ElbowL = 5, ElbowR = 30, Out = 12 },
            MoveState.OnLadder => new Pose { ThighL = 45 + 28 * s, ThighR = 45 - 28 * s, KneeL = -75 - 25 * s, KneeR = -75 + 25 * s, ArmL = 118 - 30 * s, ArmR = 118 + 30 * s, ElbowL = 45 + 15 * s, ElbowR = 45 - 15 * s },
            MoveState.Swimming => new Pose
            {
                Lean = -18 - 52 * how, Drop = -.1f * how, ThighL = 4 + 20 * MathF.Sin(_stride * 2), ThighR = 4 - 20 * MathF.Sin(_stride * 2), KneeL = -14, KneeR = -14,
                ArmL = 95 + 80 * s, ArmR = 95 - 80 * s, ElbowL = 25, ElbowR = 25, Out = 16,
            },
            MoveState.Diving => new Pose
            {
                Lean = -80, ThighL = 4 + 22 * MathF.Sin(_stride * 2), ThighR = 4 - 22 * MathF.Sin(_stride * 2), KneeL = -12, KneeR = -12, ArmL = 95 + 75 * s, ArmR = 95 + 75 * s, ElbowL = 14, ElbowR = 14, Out = 25 - 20 * s,
            },
            _ => new Pose
            {
                Lean = -3 - 9 * run, Drop = .03f * run,
                ThighL = (22 + 28 * run) * s * how + 6 * run, ThighR = -(22 + 28 * run) * s * how + 6 * run,
                KneeL = -6 - (22 + 62 * run) * MathF.Max(0, c) * how, KneeR = -6 - (22 + 62 * run) * MathF.Max(0, -c) * how,
                ArmL = -(20 + 28 * run) * s * how, ArmR = (20 + 28 * run) * s * how, ElbowL = 12 + 65 * run, ElbowR = 12 + 65 * run, Out = 6,
            },
        };
        _pose = Pose.Mix(_pose, pose, 1 - MathF.Exp(-15 * Time.Delta));

        _hips.Transform.Position = new Vector3(0, -.02f - _pose.Drop, 0);
        _hips.Transform.Rotation = new Vector3(_pose.Lean, 0, 0);
        // The legs hang from the hips, but swing about upright ones, so a lean doesn't take the feet along (except lying flat in water, or sliding).
        var upright = _moves.State is MoveState.Swimming or MoveState.Diving or MoveState.Sliding ? 0 : -_pose.Lean;
        _thighL.Transform.Rotation = new Vector3(_pose.ThighL + upright, 0, 0);
        _thighR.Transform.Rotation = new Vector3(_pose.ThighR + upright, 0, 0);
        _kneeL.Transform.Rotation = new Vector3(_pose.KneeL, 0, 0);
        _kneeR.Transform.Rotation = new Vector3(_pose.KneeR, 0, 0);
        _armL.Transform.Rotation = new Vector3(_pose.ArmL, 0, -_pose.Out);
        _armR.Transform.Rotation = new Vector3(_pose.ArmR, 0, _pose.Out);
        _elbowL.Transform.Rotation = new Vector3(_pose.ElbowL, 0, 0);
        _elbowR.Transform.Rotation = new Vector3(_pose.ElbowR, 0, 0);
    }
}
