using System.Numerics;
using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>What a character with <see cref="CharacterMovement"/> is doing.</summary>
public enum MoveState
{
    /// <summary>On its feet: standing, walking or running.</summary>
    Walking,
    /// <summary>In the air, going up or down.</summary>
    Falling,
    Crouching,
    Sliding,
    /// <summary>By its hands from a ledge.</summary>
    Hanging,
    /// <summary>Pulling itself up onto something.</summary>
    Climbing,
    /// <summary>Over something low, to the other side.</summary>
    Vaulting,
    OnLadder,
    /// <summary>At the surface of water.</summary>
    Swimming,
    /// <summary>Under water.</summary>
    Diving,
}

/// <summary>
/// Moves a character the way players expect of one: it walks, runs, jumps, crouches, slides, vaults low walls, catches ledges and pulls itself up, climbs
/// <see cref="Ladder"/>s, and swims and dives in any water. It needs a <see cref="CharacterController"/> beside it, and does the walking for it. The player's Move,
/// Jump, Sprint and Crouch actions steer it (<see cref="PlayerControlled"/>), or a script does with <see cref="Go"/>, <see cref="Jump"/> and <see cref="Crouch"/>.
/// Scripts on it can have <c>OnMoveState(MoveState state)</c>, called when it starts doing something else.
/// </summary>
public sealed partial class CharacterMovement : Component
{
    // ---------------------------------------------------------------- settings

    /// <summary>The player's actions steer it: Move, Jump, Sprint and Crouch, or WASD, Space, Shift and C in a project without them. Off: only scripts do.</summary>
    public bool PlayerControlled { get; set; } = true;

    /// <summary>Turns to face where it goes. Off for first person, where the camera turns it.</summary>
    public bool FaceTheWay { get; set; } = true;
    [ShowIf(nameof(FaceTheWay)), Range(60, 2000), Tooltip("Degrees a second")] public float TurnSpeed { get; set; } = 720;

    [Header("Walking"), Range(0, 20), Tooltip("Metres a second")] public float WalkSpeed { get; set; } = 3.5f;
    [Range(0, 30), Tooltip("Metres a second, with Sprint held")] public float RunSpeed { get; set; } = 6.5f;
    [Range(1, 200), Tooltip("How quickly it gets going and stops, in metres a second, each second")] public float Acceleration { get; set; } = 35;
    [Range(0, 1), Tooltip("How much of that it has in the air")] public float AirControl { get; set; } = .35f;

    [Header("Jumping"), Range(0, 10), Tooltip("Metres")] public float JumpHeight { get; set; } = 1.1f;
    [Tooltip("Letting go of Jump early makes a lower jump")] public bool ShortHops { get; set; } = true;
    [Range(0, .5f), Tooltip("A press this long before landing still jumps, in seconds")] public float EarlyJump { get; set; } = .15f;

    [Header("Crouching and sliding")] public bool CanCrouch { get; set; } = true;
    [ShowIf(nameof(CanCrouch)), Range(.3f, 3), Tooltip("How tall it is then, in metres")] public float CrouchHeight { get; set; } = 1.1f;
    [ShowIf(nameof(CanCrouch)), Range(0, 10)] public float CrouchSpeed { get; set; } = 1.8f;
    [ShowIf(nameof(CanCrouch)), Tooltip("Crouch while running to slide")] public bool CanSlide { get; set; } = true;
    [ShowIf(nameof(CanSlide)), Range(0, 30), Tooltip("Metres a second at the start of a slide")] public float SlideSpeed { get; set; } = 8;
    [ShowIf(nameof(CanSlide)), Range(.5f, 30), Tooltip("How quickly a slide slows on level ground, in metres a second, each second")] public float SlideDrag { get; set; } = 6;

    [Header("Ledges")] public bool CanVault { get; set; } = true;
    [ShowIf(nameof(CanVault)), Tooltip("Runs over low walls without pressing Jump")] public bool VaultWhenRunning { get; set; } = true;
    [ShowIf(nameof(CanVault)), Range(.3f, 3), Tooltip("The highest wall it goes over, in metres")] public float VaultHeight { get; set; } = 1.2f;
    [ShowIf(nameof(CanVault)), Range(.1f, 3), Tooltip("The thickest, in metres")] public float VaultDepth { get; set; } = .8f;
    [Tooltip("Catches ledges and pulls itself up")] public bool CanClimb { get; set; } = true;
    [ShowIf(nameof(CanClimb)), Range(.1f, 1.5f), Tooltip("How far in front of it a ledge can be")] public float Reach { get; set; } = .45f;
    [ShowIf(nameof(CanClimb)), Range(1, 4), Tooltip("From its feet to the ledge it hangs from, in metres")] public float HangHeight { get; set; } = 1.95f;
    [ShowIf(nameof(CanClimb)), Range(0, 5), Tooltip("Along a ledge, hanging")] public float ShimmySpeed { get; set; } = 1.1f;
    [Range(0, 10), Tooltip("Up and down ladders")] public float LadderSpeed { get; set; } = 1.9f;

    [Header("Swimming")] public bool CanSwim { get; set; } = true;
    [ShowIf(nameof(CanSwim)), Range(0, 10)] public float SwimSpeed { get; set; } = 2.2f;
    [ShowIf(nameof(CanSwim)), Range(.3f, 1), Tooltip("How much of it must be under before it swims; it wades until then")] public float SwimsAt { get; set; } = .75f;
    [ShowIf(nameof(CanSwim)), Range(-1, 2), Tooltip("How fast it drifts up under water when it does nothing. Below 0 it sinks")] public float Floats { get; set; } = .8f;
    [ShowIf(nameof(CanSwim)), Min(0), Tooltip("Seconds it can hold its breath. 0: for ever")] public float Breath { get; set; } = 25;
    [ShowIf(nameof(CanSwim)), Min(0), Tooltip("Health lost each second once it is out of breath, if it has Health")] public float Drowning { get; set; } = 15;

    /// <summary>A stand-in shape to squash while it crouches. Leave empty for a character with animations of its own.</summary>
    [Header("Looks"), JsonIgnore, Tooltip("A plain shape to squash when it crouches. Leave empty for an animated character")]
    public Entity? Body
    {
        get => _body ??= BodyId is { } id ? Entity?.Scene?.Find(id) : null;
        set => (_body, _bodyId) = (value, value?.Id);
    }

    [Hide]
    public Guid? BodyId
    {
        get => _bodyId;
        set { if (value != _bodyId) (_body, _bodyId) = (null, value); }
    }

    Entity? _body;
    Guid? _bodyId;

    // ---------------------------------------------------------------- what it's doing

    [JsonIgnore, Hide] public MoveState State { get; private set; }

    /// <summary>How long it has been doing it, in seconds.</summary>
    [JsonIgnore, Hide] public float StateTime { get; private set; }

    /// <summary>It started doing something else: what it did, and what it does now.</summary>
    public event Action<MoveState, MoveState>? Changed;

    /// <summary>How far through a climb or a vault it is, 0 to 1.</summary>
    [JsonIgnore, Hide] public float Progress => _path is { } path ? Math.Clamp(path.Gone / path.Seconds, 0, 1) : 0;

    /// <summary>How fast it goes over the ground, in metres a second.</summary>
    [JsonIgnore, Hide] public float Speed => _controller is { } c ? new Vector2(c.Velocity.X, c.Velocity.Z).Length() : 0;

    /// <summary>Whether it is low: crouching or sliding, or without the room to stand up.</summary>
    [JsonIgnore, Hide] public bool IsLow { get; private set; }

    /// <summary>How far its eyes have come down, in metres. A Camera Rig that follows it uses this.</summary>
    [JsonIgnore, Hide] public float EyeDrop { get; private set; }

    /// <summary>Seconds of breath it has left.</summary>
    [JsonIgnore, Hide] public float BreathLeft { get; private set; } = float.PositiveInfinity;

    /// <summary>The ladder it is on.</summary>
    [JsonIgnore, Hide] public Ladder? On { get; private set; }

    // ---------------------------------------------------------------- telling it what to do

    /// <summary>For this frame: which way to go, at most 1 long (Y goes up and down ladders and in water), and whether to run. Call it every frame while it should move.</summary>
    public void Go(Vector3 way, bool run = false) => _told = (way.Length() > 1 ? Vector3.Normalize(way) : way, run);

    /// <summary>Jumps, or climbs, vaults or leaps off, whichever a player's press would do now.</summary>
    public void Jump() => (_jump, _pressed, _hop) = (MathF.Max(EarlyJump, .02f), true, false);

    /// <summary>Crouches until told otherwise. It stands up when there's room.</summary>
    public void Crouch(bool low = true) => _toldLow = low;

    /// <summary>Lets go of a ledge or a ladder.</summary>
    public void LetGo()
    {
        if (State is not (MoveState.Hanging or MoveState.OnLadder)) return;
        Drop();
    }

    (Vector3 Way, bool Run)? _told;
    bool _toldLow;

    // ---------------------------------------------------------------- each frame

    CharacterController? _controller;
    Animator? _animator;
    Vector3 _way, _going;           // where it is asked to go (at most 1 long); how fast it goes over the ground
    float _climb;                   // asked up (+) or down (−)
    bool _run, _low, _wasLow, _pressed, _held, _hop, _leapt;
    float _jump, _noHands, _air, _standing;
    Path? _path;

    sealed class Path
    {
        public required MoveState As, Then;
        public required CharacterController.Hold[] Points;
        public required float Seconds;
        public float Gone;
        public Ladder? Onto;
    }

    internal static void UpdateAll(Scene scene, float seconds)
    {
        if (seconds <= 0) return;
        var all = scene.Active<CharacterMovement>().Where(m => m.Enabled).ToList();
        if (all.Count == 0) return;
        // A slow frame is taken in short steps, and a very long one (something loading) is not made up for.
        Time.InSteps(1f / 30, .5f, dt => { foreach (var one in all) if (one.Entity?.Scene == scene && one.Enabled) one.Step(scene, dt); });
        foreach (var one in all) (one._told, one._pressed) = (null, false);
    }

    void Step(Scene scene, float dt)
    {
        if (Entity?.Get<CharacterController>() is not { Enabled: true } body || Physics.World is null) return;
        _controller = body;
        if (Entity.Get<Health>() is { Enabled: true, IsGone: true })
        {
            (_path, On, _going, _told, _pressed, _jump) = (null, null, default, null, false, 0);
            Become(MoveState.Falling);
            body.SimpleMove(default);
            return;
        }
        Ask(scene);
        StateTime += dt;
        _noHands -= dt;
        _jump -= dt;

        switch (State)
        {
            case var _ when _path is not null: Follow(body, dt); break;
            case MoveState.Hanging: Hang(body, dt); break;
            case MoveState.OnLadder: Climb(body, dt); break;
            case MoveState.Swimming or MoveState.Diving: Swim(scene, body, dt); break;
            default: Walk(scene, body, dt); break;
        }

        Breathe(scene, body, dt);
        Show(body, dt);
        (_pressed, _wasLow) = (false, _low);
    }

    /// <summary>What the player, or a script, wants this frame.</summary>
    void Ask(Scene scene)
    {
        (_way, _climb, _run, _low) = (default, 0, false, _toldLow);
        if (PlayerControlled)
        {
            var move = new Vector2(Input.Horizontal, Input.Vertical);
            if (move.Length() > 1) move = Vector2.Normalize(move);
            var (right, ahead) = (Vector3.UnitX, -Vector3.UnitZ);
            if (Camera.MainIn(scene)?.Entity is { } eyes)
            {
                var seen = eyes.Transform.WorldMatrix();
                var look = Vector3.TransformNormal(-Vector3.UnitZ, seen);
                var flat = new Vector3(look.X, 0, look.Z);
                if (flat.LengthSquared() < 1e-4f) flat = Vector3.TransformNormal(Vector3.UnitY, seen) with { Y = 0 };   // (looking straight down)
                if (flat.LengthSquared() > 1e-8f) ahead = Vector3.Normalize(flat);
                right = Vector3.Normalize(Vector3.Cross(ahead, Vector3.UnitY));
                // Under water it goes where the camera looks.
                if (State == MoveState.Diving && look.LengthSquared() > 1e-8f) ahead = Vector3.Normalize(look);
            }
            _way = right * move.X + ahead * move.Y;
            _climb = move.Y;
            _run = Input.HasAction("Sprint") ? Input.Down("Sprint") : Input.Down(Key.Shift);
            _low |= Input.HasAction("Crouch") ? Input.Down("Crouch") : Input.Down(Key.C);
            var held = Input.HasAction("Jump") ? Input.Down("Jump") : Input.Down(Key.Space);
            if (held && !_held) { Jump(); _hop = true; }
            _held = held;
        }
        if (_told is { } told)
        {
            (_way, _run) = told;
            _climb = MathF.Abs(told.Way.Y) > .01f ? told.Way.Y : On is { } ladder ? -Vector3.Dot(told.Way, ladder.Out) : told.Way.Length();
        }
        if (!CanCrouch && State is not (MoveState.Swimming or MoveState.Diving or MoveState.Hanging or MoveState.OnLadder)) _low = false;
    }

    void Become(MoveState state)
    {
        if (state == State) return;
        var was = State;
        (State, StateTime) = (state, 0);
        Changed?.Invoke(was, state);
        if (Entity is { } entity) ScriptRunner.Send(entity, "OnMoveState", state);
    }

    static Vector3 Flat(Vector3 v) => v with { Y = 0 };
    static Vector3 Unit(Vector3 v) => v.LengthSquared() > 1e-10f ? Vector3.Normalize(v) : default;

    Vector3 Facing => Entity is { } e && Unit(Flat(Vector3.TransformNormal(-Vector3.UnitZ, e.Transform.WorldMatrix()))) is var f && f != default ? f : -Vector3.UnitZ;

    void Face(Vector3 way, float dt, bool anyway = false)
    {
        if (!FaceTheWay && !anyway || Entity is not { } entity || Flat(way).LengthSquared() < 1e-6f) return;
        var wanted = MathF.Atan2(-way.X, -way.Z) * 180 / MathF.PI;
        var facing = Facing;
        var turn = Maths.DeltaAngle(MathF.Atan2(-facing.X, -facing.Z) * 180 / MathF.PI, wanted);
        entity.Transform.Rotation += new Vector3(0, Math.Clamp(turn, -TurnSpeed * dt, TurnSpeed * dt), 0);
    }

    static float Gravity => MathF.Max(-Physics.Gravity.Y, .1f);

    // ---------------------------------------------------------------- on its feet, and in the air

    void Walk(Scene scene, CharacterController body, float dt)
    {
        var grounded = body.IsGrounded;
        if (CanSwim && body.VerticalSpeed <= .1f && Under(scene, body) is { } depth && depth > SwimsAt * Tall(body))
        {
            StartSwimming(body);
            Swim(scene, body, dt);
            return;
        }

        var way = Flat(_way);
        var speed = Flat(_going).Length();

        // Low, sliding or standing.
        if (State == MoveState.Sliding)
        {
            var downhill = grounded ? Flat(body.GroundNormal) * Gravity * body.GroundNormal.Y : default;
            _going += downhill * dt;
            speed = _going.Length();
            var steered = Unit(Unit(_going) + way * (1.6f * dt));                      // a little steering
            _going = steered * MathF.Max(0, speed - (grounded ? SlideDrag : .5f) * dt);
            if (_going.Length() < CrouchSpeed + .2f || !_low && StateTime > .25f) Become(MoveState.Crouching);
        }
        else if (grounded && _low && !_wasLow && CanSlide && speed > (WalkSpeed + RunSpeed) / 2)
        {
            Lower(body, true);
            _going = Unit(_going) * MathF.Max(speed, SlideSpeed);
            Become(MoveState.Sliding);
        }
        if (State != MoveState.Sliding)
        {
            if (_low && grounded) Lower(body, true);
            else if (!_low) Lower(body, false);
            var wanted = way * (IsLow && grounded ? CrouchSpeed : _run ? RunSpeed : WalkSpeed);
            var quick = Acceleration * (grounded ? 1 : way == default ? AirControl * .3f : AirControl);
            _going = Toward(_going, wanted, quick * dt);
        }
        Face(State == MoveState.Sliding ? _going : way, dt);

        // Over, up or onto what's ahead.
        if (_noHands <= 0 && way.Length() > .3f && !_low)
        {
            var into = Vector3.Normalize(way);
            if (grounded ? OverOrUp(body, into, _jump > 0) : Catch(body, into)) return;
            if (OntoLadder(scene, body, into, grounded)) return;
        }

        if (_jump > 0 && (State != MoveState.Sliding || CanStand(body)) && (!IsLow || Lower(body, false)) && body.Jump(MathF.Sqrt(2 * Gravity * JumpHeight)))
        {
            (_jump, _leapt) = (0, _hop);
            grounded = false;
            Become(MoveState.Falling);
        }
        if (_leapt && ShortHops && PlayerControlled && !_held && body.VerticalSpeed > 0) (body.VerticalSpeed, _leapt) = (body.VerticalSpeed * .5f, false);
        if (body.VerticalSpeed <= 0) _leapt = false;

        body.SimpleMove(_going);

        // Walls take the speed that went into them.
        if (body.Flags.HasFlag(ControllerFlags.Sides) && Unit(Flat(body.WallNormal)) is var wall && Vector3.Dot(_going, wall) is < 0 and var lost) _going -= wall * lost;

        _air = body.IsGrounded ? 0 : _air + dt;
        if (body.IsGrounded) { if (State != MoveState.Sliding) Become(IsLow ? MoveState.Crouching : MoveState.Walking); }
        else if (_air > .12f || body.VerticalSpeed > 0) Become(MoveState.Falling);
    }

    static Vector3 Toward(Vector3 from, Vector3 to, float by) => Vector3.Distance(from, to) is var far && far <= by ? to : from + (to - from) / far * by;

    // ---------------------------------------------------------------- low and tall

    float _tall, _colliderTall;
    Vector3 _centre, _colliderCentre;

    /// <summary>How tall it is on its feet.</summary>
    float Tall(CharacterController body) => IsLow ? _tall : body.Height;

    bool CanStand(CharacterController body) => !IsLow || body.FitsAt(body.Feet + new Vector3(0, .01f, 0), _tall);

    /// <summary>Goes low, or stands up if there's room. Its feet stay where they are. Whether it is as asked.</summary>
    bool Lower(CharacterController body, bool low)
    {
        if (low == IsLow) return true;
        var own = Entity?.Get<Collider>() is { Shape: ColliderShape.Capsule } c ? c : null;
        if (low)
        {
            (_tall, _centre) = (body.Height, body.Center);
            var by = _tall - Math.Clamp(CrouchHeight, 2 * body.Radius + .02f, _tall);
            (body.Height, body.Center) = (_tall - by, _centre - new Vector3(0, by / 2, 0));
            if (own is not null)
            {
                (_colliderTall, _colliderCentre) = (own.Height, own.Center);
                (own.Height, own.Center) = (MathF.Max(own.Height - by, 2 * own.Radius + .02f), own.Center - new Vector3(0, by / 2, 0));
            }
            IsLow = true;
            return true;
        }
        if (!CanStand(body)) return false;
        (body.Height, body.Center) = (_tall, _centre);
        if (own is not null && _colliderTall > 0) (own.Height, own.Center) = (_colliderTall, _colliderCentre);
        (IsLow, _colliderTall) = (false, 0);
        return true;
    }

    // ---------------------------------------------------------------- along a way of its own

    /// <summary>Goes through places (where its feet are), each kept to what it holds on to, so it can climb onto a thing that moves.</summary>
    void Take(CharacterController body, MoveState state, Entity on, float seconds, MoveState then, params ReadOnlySpan<Vector3> feet)
    {
        var points = new CharacterController.Hold[feet.Length + 1];
        points[0] = CharacterController.Hold.At(on, body.Feet);
        for (var i = 0; i < feet.Length; i++) points[i + 1] = CharacterController.Hold.At(on, feet[i]);
        _path = new Path { As = state, Then = then, Points = points, Seconds = MathF.Max(seconds, .05f) };
        _jump = 0;
        Become(state);
    }

    /// <summary>Whether it is on a way it was given: a climb, a vault, a jump over a link.</summary>
    internal bool OnItsWay => _path is not null;

    /// <summary>Takes it over a link of the navigation mesh, along places for its feet.</summary>
    internal void TakeWay(MoveState state, Entity on, float seconds, Vector3[] feet)
    {
        if (Entity?.Get<CharacterController>() is not { } body) return;
        On = null;
        Take(body, state, on, seconds, MoveState.Walking, feet);
    }

    void Follow(CharacterController body, float dt)
    {
        var path = _path!;
        if (!path.Points[0].Stands) { Drop(); return; }
        path.Gone += dt;
        var t = Math.Clamp(path.Gone / path.Seconds, 0, 1);
        if (path.As == MoveState.Climbing) t = t * t * (3 - 2 * t);
        Span<Vector3> at = stackalloc Vector3[path.Points.Length];
        var length = 0f;
        for (var i = 0; i < at.Length; i++)
        {
            at[i] = path.Points[i].Now;
            if (i > 0) length += Vector3.Distance(at[i - 1], at[i]);
        }
        var left = t * length;
        var feet = at[^1];
        for (var i = 1; i < at.Length; i++)
        {
            var part = Vector3.Distance(at[i - 1], at[i]);
            if (left <= part && part > 1e-6f) { feet = Vector3.Lerp(at[i - 1], at[i], left / part); break; }
            left -= part;
        }
        body.Place(feet + new Vector3(0, body.Height / 2, 0));
        Face(at[^1] - at[0], dt, anyway: path.Onto is null && FaceTheWay);
        if (path.Gone < path.Seconds) return;
        _path = null;
        if (path.Onto is { } ladder) On = ladder;
        else body.Move(new Vector3(0, -.03f, 0));       // finds the ground it was put on
        if (path.As == MoveState.Vaulting) body.VerticalSpeed = -2;       // comes down on the far side rather than sailing off
        Become(path.Then == MoveState.Walking && IsLow ? MoveState.Crouching : path.Then);
    }

    void Drop(float for_ = .35f)
    {
        (_path, On, _noHands, _air) = (null, null, for_, 1);
        _going = default;
        Become(MoveState.Falling);
    }

    // ---------------------------------------------------------------- what is seen of it

    bool _looked;
    Vector3? _bodyScale;
    Vector3 _bodyPlace;

    void Show(CharacterController body, float dt)
    {
        var low = IsLow ? _tall - body.Height : 0;
        EyeDrop += (low - EyeDrop) * (1 - MathF.Exp(-14 * dt));
        if (MathF.Abs(low - EyeDrop) < .002f) EyeDrop = low;
        // (A body with moves of its own crouches by them. Others are squashed.)
        if (Body is { } shape && !(shape.Get<Animator>() is { Enabled: true } own && AnimatorControllers.Find(own.Controller)?.ParamIndex("Crouching") >= 0))
        {
            var t = shape.Transform;
            if (_bodyScale is null) (_bodyScale, _bodyPlace) = (t.Scale, t.Position);
            var tall = MathF.Max(IsLow ? _tall : body.Height, .1f);
            var centre = IsLow ? _centre : body.Center;
            var by = (tall - EyeDrop) / tall;
            t.Scale = _bodyScale.Value with { Y = _bodyScale.Value.Y * by };
            t.Position = _bodyPlace with { Y = centre.Y + (_bodyPlace.Y - centre.Y) * by - EyeDrop / 2 };
        }
        if (!_looked) (_looked, _animator) = (true, Entity!.SelfAndDescendants().Select(e => e.Get<Animator>()).FirstOrDefault(a => a is not null));
        MoveTelling.Tell(_animator, State, Speed, body.Velocity.Y,
            State is MoveState.OnLadder ? body.Velocity.Y : State is MoveState.Hanging ? Vector3.Dot(body.Velocity, Vector3.Cross(Facing, Vector3.UnitY)) : 0);
    }
}
