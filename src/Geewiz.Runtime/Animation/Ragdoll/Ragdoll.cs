using System.Numerics;
using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>What a <see cref="Ragdoll"/> is doing with its body.</summary>
public enum RagdollState
{
    /// <summary>On its feet, muscles holding the animated pose; pushes shove it a little and it settles.</summary>
    Standing,
    /// <summary>Knocked off balance: the pelvis is let go, a foot steps to catch the fall, the muscles weaken.</summary>
    Stumbling,
    /// <summary>Going over: the arms reach for the ground, the head is kept up, the legs go slack.</summary>
    Falling,
    /// <summary>Down and still, muscles almost off.</summary>
    Lying,
    /// <summary>Muscles coming back and lifting the body up, then back to standing.</summary>
    GettingUp,
}

/// <summary>
/// An active ragdoll, in the style of Euphoria: the animation (and the IKRig's foot placement) say how the character wants to stand, and a physical body made of capsules, boxes and joints tries to follow it
/// with muscles (torques at the joints, up to a strength). While it manages, it is the animation; a shove, a blast or a bump from a thrown crate makes it <b>stumble</b> (it lets the pelvis go and steps a foot out
/// to where it would catch itself), <b>fall</b> (the arms brace for the ground, the head stays up), lie there, and — if you let it — get back up. Needs an Animator on a humanoid model (names understood as for the IKRig),
/// and works while the game plays. Scripts can <see cref="Hit"/> it, <see cref="Collapse"/> it, <see cref="Stand"/> it and <see cref="Grab"/> things.
/// </summary>
public sealed class Ragdoll : Component
{
    // ---------------------------------------------------------------- body

    /// <summary>The character's weight in kilograms (shared out over the parts).</summary>
    public float Mass { get; set; } = 70;

    /// <summary>The ground the feet and body grip: higher is grippier.</summary>
    public float Friction { get; set; } = 0.9f;

    // ---------------------------------------------------------------- muscles

    /// <summary>How hard the muscles pull overall, 0 (limp) to 1 (full strength).</summary>
    public float Strength { get; set; } = 1;

    /// <summary>How quickly a joint is pulled to where the animation wants it, in cycles per second (higher is stiffer and snappier; much too high shakes).</summary>
    public float Stiffness { get; set; } = 4.5f;

    /// <summary>1 settles without overshoot; lower rings like a spring.</summary>
    public float Damping { get; set; } = 1f;

    /// <summary>Strength of each group of muscles on top of <see cref="Strength"/>.</summary>
    public float LegStrength { get; set; } = 1;

    public float SpineStrength { get; set; } = 1;

    public float ArmStrength { get; set; } = 1;

    public float HeadStrength { get; set; } = 1;

    /// <summary>
    /// How firmly the pelvis is held at the place the animation has it while standing, 0 to 1. Real balance needs the legs to keep working at it; this is the part of
    /// that the muscles cannot do alone while the character walks or stands in a crowd of others pushing.
    /// </summary>
    public float Hold { get; set; } = 1;

    // ---------------------------------------------------------------- reactions

    /// <summary>Whether a hit that is big enough makes it stumble and fall (off: it only shoves it about while it stays standing).</summary>
    public bool React { get; set; } = true;

    /// <summary>How far a push has to shift the character, in metres, before it counts as losing balance.</summary>
    public float StumbleDistance { get; set; } = 0.25f;

    /// <summary>The sudden speed a hit gives the whole body (m/s) that knocks it over at once instead of stumbling first.</summary>
    public float FallSpeed { get; set; } = 3.5f;

    /// <summary>While stumbling, a foot steps to where it would catch the fall.</summary>
    public bool StepToBalance { get; set; } = true;

    /// <summary>While falling, the arms reach for the ground.</summary>
    public bool Brace { get; set; } = true;

    /// <summary>After lying still it gets back up (off: stays down until <see cref="Stand"/>).</summary>
    public bool GetUp { get; set; } = true;

    /// <summary>Seconds lying still before getting up.</summary>
    public float GetUpDelay { get; set; } = 2.5f;

    /// <summary>Seconds it takes to get up: the body is brought up to the animation's pose (a get-up animation, if you have one, can play over it: call <see cref="Stand"/> when it ends).</summary>
    public float GetUpSeconds { get; set; } = 1.1f;

    // ---------------------------------------------------------------- read-outs

    /// <summary>What it is doing now.</summary>
    [JsonIgnore, Hide] public RagdollState State { get; private set; } = RagdollState.Standing;

    /// <summary>Whether the body is built and simulated (only while playing, with a model that has the bones).</summary>
    [JsonIgnore, Hide] public bool Active => _body is not null;

    /// <summary>How far the pelvis has been shoved from where the animation has it, in metres.</summary>
    [JsonIgnore, Hide] public float Displacement { get; private set; }

    /// <summary>How far the body's tipped from upright, in degrees.</summary>
    [JsonIgnore, Hide] public float Lean { get; private set; }

    /// <summary>How far past the feet the point it would fall to lies, in metres (negative: over the feet, steady).</summary>
    [JsonIgnore, Hide] public float Instability { get; private set; }

    /// <summary>How many feet are on the ground.</summary>
    [JsonIgnore, Hide] public int FeetOnGround => _footPlanted;

    /// <summary>The point a stepping foot is being sent to, while it steps.</summary>
    [JsonIgnore, Hide] public Vector3? StepTarget => _swingFoot >= 0 ? _stepTarget : null;

    /// <summary>Where the body would come down if it stopped now, and its middle: for the Scene view (null until built).</summary>
    [JsonIgnore, Hide] public (Vector3 Centre, Vector3 Capture)? Balance => _body is null ? null : (_com, new Vector3(_capture.X, GroundY(_com), _capture.Z));

    /// <summary>The bones that were found, once the Animator has run.</summary>
    [JsonIgnore, Hide] public RagdollDefinition? Definition => _def;

    /// <summary>Where the parts are in the world (centre, for the Scene view) and how big, for drawing: shape, position, rotation, size.</summary>
    [JsonIgnore, Hide] public IEnumerable<(RagdollPart Part, Vector3 Position, Quaternion Rotation)> Pieces
    {
        get
        {
            if (_body is null || _def is null) yield break;
            for (var i = 0; i < _def.Parts.Count; i++) yield return (_def.Parts[i], _body.Position(i), _body.Rotation(i));
        }
    }

    /// <summary>The scale of what it does with its muscles right now, per group (a falling character's legs go slack): for the Inspector.</summary>
    [JsonIgnore, Hide] public float Effort => _effort[(int)RagdollGroup.Legs];

    // ---------------------------------------------------------------- what scripts can do

    /// <summary>Hits the character at a point (world space) with an impulse (kg·m/s): the nearest part takes some of it and the whole body the rest. One that would speed the whole body by <see cref="FallSpeed"/> or more knocks it over.</summary>
    public void Hit(Vector3 point, Vector3 impulse)
    {
        if (_body is null || _def is null) return;
        var nearest = 0;
        var best = float.MaxValue;
        for (var i = 0; i < _body.Count; i++)
        {
            var d = Vector3.DistanceSquared(_body.CenterOfMass(i), point);
            if (d < best) (best, nearest) = (d, i);
        }
        // A third lands on the part that was hit (it jolts and spins), the rest goes through the whole body: a hit shoves the character as well as that bit of it.
        _body.AddImpulseAt(nearest, impulse * 0.3f, point);
        for (var i = 0; i < _body.Count; i++) _body.AddImpulse(i, impulse * 0.7f * (_body.MassOf[i] / _body.TotalMass));
        _body.Wake();
        var dv = impulse.Length() / MathF.Max(Mass, 1);
        _lastHitSpeed = MathF.Max(_lastHitSpeed, dv);
        if (!React) return;
        if (dv >= FallSpeed) Enter(RagdollState.Falling);
        else if (dv >= FallSpeed * 0.5f && State == RagdollState.Standing) Enter(RagdollState.Stumbling);
    }

    /// <summary>Everything goes limp and it falls over (shot, tripped, knocked out).</summary>
    public void Collapse()
    {
        if (_body is null) { _pendingCollapse = true; return; }
        Enter(RagdollState.Falling);
    }

    /// <summary>Gets up now (the muscles come back and lift it).</summary>
    public void Stand()
    {
        if (_body is null) { _pendingCollapse = false; return; }
        if (State is RagdollState.Lying or RagdollState.Falling or RagdollState.Stumbling) Enter(RagdollState.GettingUp);
    }

    /// <summary>Takes hold of something with a hand: a world point (a ledge) or the object that is there. Returns a handle: dispose it to let go.</summary>
    public IDisposable? Grab(bool leftHand, Vector3 point, Entity? holding = null)
    {
        if (_body is null || _def is null) return null;
        var part = _def.Parts.FindIndex(p => p.Name == (leftHand ? "Left Hand" : "Right Hand"));
        if (part < 0) return null;
        return _body.Hold(part, point, holding is null ? null : Physics.World?.BodyOf(holding));
    }

    /// <summary>Where the hand of the character is in the world (null if the body is not built).</summary>
    public Vector3? HandPosition(bool leftHand)
    {
        if (_body is null || _def is null) return null;
        var part = _def.Parts.FindIndex(p => p.Name == (leftHand ? "Left Hand" : "Right Hand"));
        return part < 0 ? null : _body.Position(part);
    }

    // ---------------------------------------------------------------- state

    PhysicsWorld? _world;
    RagdollBody? _body;
    ModelRig? _rig;
    RagdollDefinition? _def;
    HumanoidBones? _bones;
    ModelPose? _work;
    Quaternion[] _rel = [];
    Quaternion[] _animWorld = [];
    Vector3[] _animPos = [];
    Vector3 _animHips, _targetHips, _targetHipsVelocity;
    Quaternion _targetRoot = Quaternion.Identity;
    readonly float[] _effort = [1, 1, 1, 1];
    float _weight, _holdNow = 1, _holdXZ = 1, _lift = 0.8f, _stateTime, _stillTime, _stableTime, _lastHitSpeed, _legLength = 0.9f, _standHeight = 1f, _braceNow;
    bool _rebuild, _pendingCollapse, _targetsReady, _haveLastHips;
    Vector3 _lastHips;
    Vector3 _stepTarget;
    int _swingFoot = -1;

    internal bool Built => _body is not null;

    void Enter(RagdollState state)
    {
        if (state == State) return;
        State = state;
        _stateTime = 0;
        _stillTime = 0;
        _stableTime = 0;
        if (Entity is { } entity) ScriptRunner.Send(entity, "OnRagdollState", state);
    }

    /// <summary>True when the object has gone or is switched off: the body is taken out of the world.</summary>
    internal bool Orphaned => Entity is not { } e || e.Scene is null || !e.IsActiveInHierarchy();

    /// <summary>Takes the body out of the physics world (the component was switched off, the object went, or play stopped).</summary>
    internal void Release() => Teardown();

    void Teardown()
    {
        _body?.Dispose();
        _body = null;
        _world = null;
        _targetsReady = false;
        _haveLastHips = false;
        State = RagdollState.Standing;
    }

    // ---------------------------------------------------------------- the Animator's call

    /// <summary>Called by the Animator after animation and IK: reads the body back into the pose (blended), moves the object with the body when it isn't standing, and sets this frame's muscle targets.</summary>
    internal void Apply(ModelPose pose, ModelRig rig, Matrix4x4 toWorld, float seconds)
    {
        var world = Physics.World;
        if (world is null || !Enabled)
        {
            if (_body is not null) Teardown();
            return;
        }
        if (!ReferenceEquals(world, _world))
        {
            _body = null; // the old world took its bodies with it
            _world = world;
            _targetsReady = false;
        }
        if (_rig != rig || _def is null)
        {
            _rig = rig;
            _bones = HumanoidBones.Find(rig);
            _def = RagdollDefinition.CanBuild(_bones) ? RagdollDefinition.Build(rig, _bones) : null;
            _work = new ModelPose(rig);
            if (_def is not null) _legLength = Math.Max(_def.Size * 0.86f, 0.3f);
        }
        if (_def is null || _work is null) return;
        if (!Matrix4x4.Invert(toWorld, out var toModel)) return;
        var scale = Vector3.TransformNormal(Vector3.UnitY, toWorld).Length();
        var rot0 = Matrix4x4.Decompose(toWorld, out _, out var q, out _) ? Quaternion.Normalize(q) : Quaternion.Identity;
        seconds = Math.Clamp(seconds, 1e-4f, 0.1f);

        if (_rebuild && _body is not null) { _body.Dispose(); _body = null; }
        _rebuild = false;
        if (_body is null)
        {
                Create(world, pose, toWorld, rot0, scale);
                if (_pendingCollapse) { _pendingCollapse = false; Enter(RagdollState.Falling); }
        }
        var body = _body!;

        // The animation's wish, in the world, before the body changes anything.
        SnapshotTargets(pose, toWorld, rot0, seconds);
        Sense(world, seconds, scale);
        Behave(pose, rig, toWorld, rot0, seconds, scale);

        // The body's, written over the animation; the object follows the body when it has stopped being the animation's.
        var follow = State is RagdollState.Falling or RagdollState.Lying or RagdollState.GettingUp;
        if (follow) FollowObject(rot0, scale);
        var newToWorld = follow && Entity is { } e ? e.Transform.WorldMatrix() : toWorld;
        if (follow && Matrix4x4.Invert(newToWorld, out var newToModel)) WritePose(pose, rig, newToWorld, newToModel);
        else WritePose(pose, rig, toWorld, toModel);
    }

    // ---------------------------------------------------------------- building

    void Create(PhysicsWorld world, ModelPose pose, Matrix4x4 toWorld, Quaternion rot0, float scale)
    {
        var def = _def!;
        var total = def.Parts.Sum(p => p.MassShare);
        var builds = new List<RagdollPartBuild>();
        foreach (var part in def.Parts)
        {
            Vector3 Axis(Vector3 a) => Vector3.Transform(a, rot0);
            builds.Add(new RagdollPartBuild
            {
                Position = Vector3.Transform(part.BindPosition, toWorld),
                Rotation = Quaternion.Normalize(rot0 * part.BindRotation),
                Shape = part.Shape,
                ShapeCenter = part.ShapeCenter * scale,
                ShapeTurn = part.ShapeTurn,
                Radius = part.Radius * scale,
                HalfCylinder = part.HalfCylinder * scale,
                BoxHalf = part.BoxHalf * scale,
                Mass = Mass * part.MassShare / total,
                Parent = part.Parent,
                Joint = part.Joint,
                TwistAxis = Axis(part.TwistAxis), PlaneAxis = Axis(part.PlaneAxis), HingeAxis = Axis(part.HingeAxis), HingeNormal = Axis(part.HingeNormal),
                SwingLimit = part.SwingLimit, LowerLimit = part.LowerLimit, UpperLimit = part.UpperLimit,
                Friction = Friction,
            });
        }
        _body = world.CreateRagdoll(this, builds, Entity?.Layer ?? 0);
        // Then to where the character stands now.
        var worlds = pose.World();
        for (var i = 0; i < def.Parts.Count; i++)
        {
            var bone = def.Parts[i].Bone;
            _body.Place(i, Vector3.Transform(worlds[bone].Translation, toWorld), Quaternion.Normalize(rot0 * pose.WorldRotationOf(bone)));
        }
        _holdNow = 0.2f;
        _holdXZ = 0.2f;
        _weight = 0;
        _lift = 0.2f;
        Array.Fill(_effort, 1f);
        State = RagdollState.Standing;
        _stateTime = _stillTime = _stableTime = 0;
        _haveLastHips = false;
        var hipsHeight = worlds[def.Parts[def.Hips].Bone].Translation.Y;
        _standHeight = Math.Max(hipsHeight * scale, 0.3f);
    }

    // ---------------------------------------------------------------- what the animation wants

    void SnapshotTargets(ModelPose pose, Matrix4x4 toWorld, Quaternion rot0, float seconds)
    {
        var def = _def!;
        var work = _work!;
        Array.Copy(pose.Position, work.Position, pose.Position.Length);
        Array.Copy(pose.Rotation, work.Rotation, pose.Rotation.Length);
        Array.Copy(pose.Scale, work.Scale, pose.Scale.Length);
        var n = def.Parts.Count;
        if (_animWorld.Length != n) { _animWorld = new Quaternion[n]; _rel = new Quaternion[n]; }
        if (_animPos.Length != n) _animPos = new Vector3[n];
        var worlds = pose.World();
        for (var i = 0; i < n; i++)
        {
            _animWorld[i] = Quaternion.Normalize(rot0 * pose.WorldRotationOf(def.Parts[i].Bone));
            _animPos[i] = Vector3.Transform(worlds[def.Parts[i].Bone].Translation, toWorld);
        }
        _animHips = Vector3.Transform(pose.World()[def.Parts[def.Hips].Bone].Translation, toWorld);
        if (_haveLastHips) _targetHipsVelocity = (_animHips - _lastHips) / seconds;
        else _targetHipsVelocity = Vector3.Zero;
        _lastHips = _animHips;
        _haveLastHips = true;
        _targetHips = _animHips;
    }

    /// <summary>Works out how it is doing: where the weight is over the feet, how far it has been shoved.</summary>
    void Sense(PhysicsWorld world, float seconds, float scale)
    {
        var body = _body!;
        var def = _def!;
        var root = def.Hips;
        // The centre of mass and how fast it moves.
        Vector3 com = Vector3.Zero, vel = Vector3.Zero;
        foreach (var i in Enumerable.Range(0, body.Count))
        {
            com += body.CenterOfMass(i) * body.MassOf[i];
            vel += body.Velocity(i) * body.MassOf[i];
        }
        com /= body.TotalMass;
        vel /= body.TotalMass;
        _com = com;
        _comVelocity = vel;
        var pelvis = body.Position(root);
        Displacement = Vector3.Distance(new Vector3(pelvis.X, 0, pelvis.Z), new Vector3(_animHips.X, 0, _animHips.Z));

        var headPart = def.Parts.FindIndex(p => p.Name == "Head");
        var top = headPart >= 0 ? body.Position(headPart) : body.Position(root) + Vector3.UnitY * _standHeight;
        var axis = top - pelvis;
        Lean = axis.LengthSquared() > 1e-6f ? float.RadiansToDegrees(MathF.Acos(Math.Clamp(Vector3.Dot(Vector3.Normalize(axis), Vector3.UnitY), -1f, 1f))) : 0;

        // The weight over the feet: where the body would come down if it stopped now (the capture point) against the line between the feet.
        var feet = FootParts();
        var planted = feet.Where(f => body.OnGround(f)).Select(f => body.Position(f)).ToList();
        var g = MathF.Abs(world.Gravity.Y) > 1e-3f ? MathF.Abs(world.Gravity.Y) : 9.81f;
        var height = MathF.Max(com.Y - GroundY(com), 0.2f);
        _capture = new Vector3(com.X + vel.X * MathF.Sqrt(height / g), 0, com.Z + vel.Z * MathF.Sqrt(height / g));
        if (planted.Count == 0) Instability = 1;
        else
        {
            var a = new Vector3(planted[0].X, 0, planted[0].Z);
            var b = planted.Count > 1 ? new Vector3(planted[1].X, 0, planted[1].Z) : a;
            Instability = DistanceToSegment(_capture, a, b) - 0.12f * def.Size * scale;
        }
        _stateTime += seconds;
        _footPlanted = planted.Count;
    }

    Vector3 _com, _comVelocity, _capture;
    int _footPlanted;

    float GroundY(Vector3 at)
    {
        var from = new Vector3(at.X, at.Y + 0.5f, at.Z);
        return IKRig.GroundBelow(Entity, from, 20f, Entity, out var point, out _) ? point.Y : at.Y - _standHeight;
    }

    int[] FootParts()
    {
        var def = _def!;
        var list = new List<int>();
        for (var i = 0; i < def.Parts.Count; i++) if (def.Parts[i].Name.EndsWith("Foot")) list.Add(i);
        return [.. list];
    }

    static float DistanceToSegment(Vector3 p, Vector3 a, Vector3 b)
    {
        var ab = b - a;
        var t = ab.LengthSquared() > 1e-8f ? Math.Clamp(Vector3.Dot(p - a, ab) / ab.LengthSquared(), 0f, 1f) : 0;
        return Vector3.Distance(p, a + ab * t);
    }

    // ---------------------------------------------------------------- the reactions

    void Behave(ModelPose pose, ModelRig rig, Matrix4x4 toWorld, Quaternion rot0, float seconds, float scale)
    {
        var body = _body!;
        var def = _def!;
        var feet = FootParts();

        // Knocks from things that move (a thrown crate) count as shoves.
        var hit = 0f;
        for (var i = 0; i < body.Count; i++) hit = MathF.Max(hit, body.TakeHit(i));
        if (hit > 2.5f) _lastHitSpeed = MathF.Max(_lastHitSpeed, hit * 0.25f);

        // Is it steady?
        var speedOff = (_comVelocity - _targetHipsVelocity).Length();
        var steady = Instability < 0 && Lean < 18 && Displacement < StumbleDistance * 0.5f && speedOff < 0.6f;
        var shaken = Displacement > StumbleDistance || (_footPlanted > 0 && Instability > 0.3f * def.Size) || Lean > 30 || _lastHitSpeed > FallSpeed * 0.5f;

        switch (State)
        {
            case RagdollState.Standing:
                if (React && shaken) Enter(RagdollState.Stumbling);
                break;
            case RagdollState.Stumbling:
                _stableTime = steady ? _stableTime + seconds : 0;
                if (_stableTime > 0.5f) { Enter(RagdollState.Standing); break; }
                var comHeight = _com.Y - GroundY(_com);
                if (Lean > 55 || comHeight < _standHeight * 0.55f || _stateTime > 3.5f || _footPlanted == 0 && _stateTime > 0.8f) Enter(RagdollState.Falling);
                break;
            case RagdollState.Falling:
            {
                var down = false;
                for (var i = 0; i < body.Count; i++)
                    if (def.Parts[i].Name is "Pelvis" or "Chest" or "Spine" or "Head" && body.OnGround(i)) down = true;
                var slow = _comVelocity.Length() < 0.7f;
                _stillTime = down && slow ? _stillTime + seconds : 0;
                if (_stillTime > 0.5f || _stateTime > 6f) Enter(RagdollState.Lying);
                break;
            }
            case RagdollState.Lying:
                if (GetUp && _stateTime >= GetUpDelay) Enter(RagdollState.GettingUp);
                break;
            case RagdollState.GettingUp:
                if (_stateTime >= GetUpSeconds) { Enter(RagdollState.Standing); _rebuild = true; }
                break;
        }
        _lastHitSpeed *= MathF.Exp(-3 * seconds);

        // Getting up is the character being brought up to the animation's pose (there is no get-up animation to follow): every part eases to where the animation has it.
        if (State == RagdollState.GettingUp)
        {
            var t = Math.Clamp(_stateTime / GetUpSeconds, 0f, 1f);
            var fraction = t * t * (3 - 2 * t);
            var move = 1 - MathF.Exp(-(2.5f + 28f * fraction) * seconds);
            for (var i = 0; i < body.Count; i++)
            {
                body.Place(i, Vector3.Lerp(body.Position(i), _animPos[i], move), Quaternion.Slerp(body.Rotation(i), _animWorld[i], move));
                body.SetVelocity(i, Vector3.Zero, Vector3.Zero);
            }
        }

        // How the muscles and the pelvis hold are set for the state (they ease, so a stumble does not flip a switch).
        var (legs, spine, arms, head, holdTarget) = State switch
        {
            RagdollState.Standing => (1f, 1f, 1f, 1f, 1f),
            RagdollState.Stumbling => (1f, 1f, 0.6f, 0.9f, 1f),
            RagdollState.Falling => (0.12f, 0.15f, Brace ? 0.5f : 0.1f, 0.5f, 0f),
            RagdollState.Lying => (0.03f, 0.04f, 0.03f, 0.05f, 0f),
            _ => (1f, 1f, 1f, 1f, 1f),
        };
        var ease = 1 - MathF.Exp(-7 * seconds);
        _effort[(int)RagdollGroup.Legs] += (legs - _effort[(int)RagdollGroup.Legs]) * ease;
        _effort[(int)RagdollGroup.Spine] += (spine - _effort[(int)RagdollGroup.Spine]) * ease;
        _effort[(int)RagdollGroup.Arms] += (arms - _effort[(int)RagdollGroup.Arms]) * ease;
        _effort[(int)RagdollGroup.Head] += (head - _effort[(int)RagdollGroup.Head]) * ease;
        _holdNow += (holdTarget * Hold - _holdNow) * ease;
        var xzTarget = State switch { RagdollState.Standing => 1f, RagdollState.Stumbling => 0.7f, _ => 0f };
        _holdXZ += (xzTarget * Hold - _holdXZ) * ease;
        // While the animation is in charge the body is weightless (it has nothing to hold up, so any animation, a walk included, can be followed); weight comes back as it loses its balance.
        var weightTarget = State switch { RagdollState.Standing => 0f, RagdollState.GettingUp => 0f, RagdollState.Stumbling => 0.6f, _ => 1f };
        weightTarget = MathF.Max(weightTarget, 1 - Math.Clamp(Strength * 3, 0, 1));              // limp muscles hold nothing up
        var weightEase = 1 - MathF.Exp(-(weightTarget > _weight ? 6f : 4f) * seconds);
        _weight += (weightTarget - _weight) * weightEase;
        body.SetGravity(_weight * Math.Clamp(Hold, 0, 1) + (1 - Math.Clamp(Hold, 0, 1)));
        var liftTarget = State switch { RagdollState.Standing => 1f, RagdollState.Stumbling => 0.65f, _ => 0f };
        _lift += (liftTarget * Hold - _lift) * ease;

        // The target pose is what the muscles are told: re-rooted at where the pelvis is, so legs reach from where it is, not from where the animation had it.
        var work = _work!;
        var bones = _bones!;
        if (State != RagdollState.Standing)
        {
            ReRoot(work, rot0, toWorld);
            if (State == RagdollState.Stumbling && StepToBalance && feet.Length == 2) StepFoot(work, bones, toWorld, scale);
            else _swingFoot = -1;
            if ((State == RagdollState.Falling) && Brace && bones.HasArms) BraceArms(work, bones, toWorld, scale);
            _braceNow = State == RagdollState.Falling ? 1 : 0;
        }
        else _swingFoot = -1;

        for (var i = 0; i < def.Parts.Count; i++)
        {
            var part = def.Parts[i];
            var parent = part.Parent;
            _rel[i] = parent < 0 ? Quaternion.Identity : Quaternion.Normalize(Quaternion.Inverse(work.WorldRotationOf(def.Parts[parent].Bone)) * work.WorldRotationOf(part.Bone));
        }
        _targetRoot = Quaternion.Normalize(rot0 * work.WorldRotationOf(def.Parts[def.Hips].Bone));
        _targetsReady = true;
    }

    /// <summary>The way a pelvis with this world rotation faces, as an angle about the vertical.</summary>
    float Heading(Quaternion pelvisWorld, Quaternion rot0)
    {
        var def = _def!;
        var forward = Vector3.Transform(def.Forward, Quaternion.Inverse(def.Parts[def.Hips].BindRotation));        // in the pelvis's own space
        var facing = Vector3.Transform(forward, pelvisWorld);
        return MathF.Atan2(-facing.X, -facing.Z);
    }

    /// <summary>Puts the work pose's pelvis where the physical one is (its tilt too, so the legs hang from it the right way).</summary>
    void ReRoot(ModelPose work, Quaternion rot0, Matrix4x4 toWorld)
    {
        var def = _def!;
        var body = _body!;
        var rootBone = def.Parts[def.Hips].Bone;
        if (!Matrix4x4.Invert(toWorld, out var toModel)) return;
        var rig = work.Rig;
        // Upright and facing the way the pelvis faces now (not tilted the way it has been knocked: the muscles are meant to bring it back).
        var animatedWorld = Quaternion.Normalize(rot0 * work.WorldRotationOf(rootBone));
        var turn = Heading(body.Rotation(def.Hips), rot0) - Heading(animatedWorld, rot0);
        var rotation = Quaternion.Normalize(Quaternion.Inverse(rot0) * Quaternion.CreateFromAxisAngle(Vector3.UnitY, turn) * animatedWorld);
        var parent = rig.Parent[rootBone];
        var parentRot = parent >= 0 ? work.WorldRotationOf(parent) : Quaternion.Identity;
        work.Rotation[rootBone] = Quaternion.Normalize(Quaternion.Inverse(parentRot) * rotation);
        work.TranslateWorld(rootBone, Vector3.Transform(body.Position(def.Hips), toModel) - work.World()[rootBone].Translation);
    }

    /// <summary>The foot nearest to where the weight is going steps out to where it would stand to catch it.</summary>
    void StepFoot(ModelPose work, HumanoidBones bones, Matrix4x4 toWorld, float scale)
    {
        if (!Matrix4x4.Invert(toWorld, out var toModel)) return;
        var body = _body!;
        var def = _def!;
        if (Instability < -0.02f) { _swingFoot = -1; return; }
        var feet = FootParts();
        // The foot nearer to the capture point swings (keep the choice until the step lands).
        if (_swingFoot < 0)
        {
            var best = float.MaxValue;
            foreach (var f in feet)
            {
                var p = body.Position(f);
                var d = Vector3.DistanceSquared(new Vector3(p.X, 0, p.Z), _capture);
                if (d < best) (best, _swingFoot) = (d, f);
            }
        }
        var left = def.Parts[_swingFoot].Name.StartsWith("Left");
        var (ul, ll, ft) = left ? (bones.LeftUpperLeg, bones.LeftLowerLeg, bones.LeftFoot) : (bones.RightUpperLeg, bones.RightLowerLeg, bones.RightFoot);
        var hipWorld = Vector3.Transform(work.World()[ul].Translation, toWorld);
        var reach = _legLength * scale * 0.4f;
        var wanted = new Vector3(_capture.X, 0, _capture.Z);
        var flat = new Vector3(hipWorld.X, 0, hipWorld.Z);
        var offset = wanted - flat;
        if (offset.Length() > reach) offset = Vector3.Normalize(offset) * reach;
        var ground = GroundY(hipWorld) + 0.07f * def.Size * scale;
        _stepTarget = new Vector3(flat.X + offset.X, ground, flat.Z + offset.Z);
        var knee = work.World()[ll].Translation;
        var pole = knee - work.World()[ul].Translation;
        work.SolveTwoBone(ul, ll, ft, Vector3.Transform(_stepTarget, toModel), pole + _def!.Forward * 0.05f, 1f);
    }

    /// <summary>The arms reach for the ground ahead of the fall.</summary>
    void BraceArms(ModelPose work, HumanoidBones bones, Matrix4x4 toWorld, float scale)
    {
        if (!Matrix4x4.Invert(toWorld, out var toModel)) return;
        var def = _def!;
        var body = _body!;
        var direction = new Vector3(_comVelocity.X, 0, _comVelocity.Z);
        var pelvis = body.Position(def.Hips);
        if (direction.Length() < 0.4f)
        {
            // Not moving much yet: it is going the way the body leans.
            var head = def.Parts.FindIndex(p => p.Name == "Head");
            if (head >= 0) direction = new Vector3(body.Position(head).X - pelvis.X, 0, body.Position(head).Z - pelvis.Z);
        }
        if (direction.LengthSquared() < 1e-6f) return;
        direction = Vector3.Normalize(direction);
        var ground = GroundY(pelvis);
        foreach (var left in new[] { true, false })
        {
            var (ua, la, hd) = left ? (bones.LeftUpperArm, bones.LeftLowerArm, bones.LeftHand) : (bones.RightUpperArm, bones.RightLowerArm, bones.RightHand);
            var sideways = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, direction)) * (left ? -1 : 1) * -0.18f * def.Size * scale;
            var target = new Vector3(pelvis.X, ground + 0.08f * def.Size * scale, pelvis.Z) + direction * 0.6f * def.Size * scale + sideways;
            var elbow = work.World()[la].Translation - work.World()[ua].Translation;
            work.SolveTwoBone(ua, la, hd, Vector3.Transform(target, toModel), elbow, 1f);
        }
    }

    // ---------------------------------------------------------------- the muscles (called by the physics world before each step)

    /// <summary>
    /// A joint is pulled to its wanted angle like a spring (a critically damped one by default), by turning everything below it one way and everything else the other,
    /// each side as one stiff body, so the pull is as strong as what it moves is heavy and the parts of a limb never fight each other. Gravity on what hangs below is held up
    /// by the same muscle. The pelvis is held (by <see cref="Hold"/>) with a force on the whole body and a turn of the whole body.
    /// </summary>
    internal void Drive(RagdollBody body, float dt)
    {
        if (!ReferenceEquals(body, _body) || !_targetsReady || _def is not { } def) return;
        var n = body.Count;
        var sizeScale = Mass / 70f * def.Size * def.Size;
        var omega0 = 2 * MathF.PI * Math.Clamp(Stiffness, 0.5f, 12f);
        var zeta = Math.Clamp(Damping, 0.2f, 2f);
        var gravity = _world?.Gravity ?? new Vector3(0, -9.81f, 0);

        // Where everything is now.
        var centre = new Vector3[n];
        var mass = body.MassOf;
        var own = new float[n]; // each part's own inertia, as one number
        for (var k = 0; k < n; k++)
        {
            centre[k] = body.CenterOfMass(k);
            var inverse = body.InverseInertia(k);
            var average = (inverse.M11 + inverse.M22 + inverse.M33) / 3;
            own[k] = average > 1e-8f ? 1 / average : mass[k] * 0.01f;
        }
        var velocity = new Vector3[n];
        var spin = new Vector3[n];
        // A foot standing on the ground is left to the ground: it lies as flat as the floor makes it, whatever angle the animation has at the ankle (the shin it hangs from is not where the animation had it).
        var planted = new bool[n];
        if (State is RagdollState.Standing or RagdollState.Stumbling or RagdollState.GettingUp)
            for (var k = 0; k < n; k++) planted[k] = def.Parts[k].Name.EndsWith("Foot") && body.OnGround(k);

        for (var i = 1; i < n; i++)
        {
            var part = def.Parts[i];
            var p = part.Parent;
            if (p < 0) continue;
            float group = part.Group switch { RagdollGroup.Legs => LegStrength, RagdollGroup.Arms => ArmStrength, RagdollGroup.Head => HeadStrength, _ => SpineStrength };
            var s = Math.Clamp(Strength * group * _effort[(int)part.Group], 0, 1.5f);
            if (_braceNow > 0.5f && part.Group == RagdollGroup.Arms && Brace) s = Math.Max(s, 0.5f * Strength * ArmStrength);
            if (s < 1e-3f || planted[i]) continue;

            var joint = body.Position(i);
            // How heavy the two sides are to turn about the joint: what hangs below it, and all the rest.
            float below = 0, rest = 0;
            var about = Vector3.Zero;
            const bool anchored = false;
            for (var k = 0; k < n; k++)
            {
                var weight = mass[k] * Vector3.DistanceSquared(centre[k], joint) + own[k];
                if (body.Below(k, i)) { below += weight; about += (centre[k] - joint) * mass[k]; }
                else if (anchored && OtherLeg(body, planted, k, i)) { }
                else rest += weight;
            }
            if (below < 1e-6f || rest < 1e-6f) continue;
            var together = anchored ? rest : below * rest / (below + rest);
            var belowShare = anchored ? 0.04f : rest / (below + rest);

            var qp = body.Rotation(p);
            var qc = body.Rotation(i);
            var desired = Quaternion.Normalize(qp * _rel[i]);
            var error = Quaternion.Normalize(desired * Quaternion.Inverse(qc));
            if (error.W < 0) error = new Quaternion(-error.X, -error.Y, -error.Z, -error.W);
            var vec = new Vector3(error.X, error.Y, error.Z);
            var sin = vec.Length();
            var angle = 2 * MathF.Atan2(sin, error.W);
            var rotation = sin > 1e-6f ? vec / sin * angle : Vector3.Zero;
            var relative = body.AngularVelocity(i) - body.AngularVelocity(p);
            var w = omega0 * MathF.Sqrt(s);
            var alpha = rotation * (w * w) - relative * (2 * zeta * w + w * w * dt);
            // The torque that would give that, the muscle's limit on it, and what holds the weight below up.
            var torque = alpha * together - (anchored ? Vector3.Zero : Vector3.Cross(about, gravity * _weight) * Math.Clamp(s, 0, 1));
            var limit = part.MaxTorque * sizeScale * Math.Clamp(s, 0, 1.2f);
            var magnitude = torque.Length();
            if (magnitude > limit && magnitude > 1e-6f) torque *= limit / magnitude;
            var turn = torque / together * dt;                       // how much faster the two sides turn about each other
            var (belowTurn, restTurn) = (turn * belowShare, -turn * (1 - belowShare));
            for (var k = 0; k < n; k++)
            {
                if (anchored && !body.Below(k, i) && OtherLeg(body, planted, k, i)) continue;
                var d = body.Below(k, i) ? belowTurn : restTurn;
                spin[k] += d;
                velocity[k] += Vector3.Cross(d, centre[k] - joint);
            }
        }

        // The pelvis harness: the part of standing the muscles do not manage alone.
        var h = _holdNow * Math.Clamp(Strength * 3, 0, 1);
        if (h > 1e-3f)
        {
            var root = def.Hips;
            var position = body.Position(root);
            var toGo = _targetHips - position;
            var wh = 2 * MathF.PI * 3f * MathF.Sqrt(h);
            var accel = toGo * (wh * wh) - (body.Velocity(root) - _targetHipsVelocity) * (2 * wh);
            var g = MathF.Abs(gravity.Y);
            var horizontal = new Vector3(accel.X, 0, accel.Z);
            var horizontalLimit = g * 1.2f * _holdXZ;
            if (horizontal.Length() > horizontalLimit) horizontal = Vector3.Normalize(horizontal) * horizontalLimit;
            var vertical = Math.Clamp(accel.Y, -g * h, g * _lift);
            var push = (horizontal + new Vector3(0, vertical, 0)) * dt;
            for (var k = 0; k < n; k++) velocity[k] += push;

            // Kept upright (and turned the way the animation faces) by turning the whole body about its middle.
            var qr = body.Rotation(root);
            var rootError = Quaternion.Normalize(_targetRoot * Quaternion.Inverse(qr));
            if (rootError.W < 0) rootError = new Quaternion(-rootError.X, -rootError.Y, -rootError.Z, -rootError.W);
            var rv = new Vector3(rootError.X, rootError.Y, rootError.Z);
            var rs = rv.Length();
            var ra = rs > 1e-6f ? rv / rs * (2 * MathF.Atan2(rs, rootError.W)) : Vector3.Zero;
            var wr = 2 * MathF.PI * 2.2f * MathF.Sqrt(h);
            var whole = body.AngularVelocity(root);
            var turn = (ra * (wr * wr) - whole * (2 * wr + wr * wr * dt)) * dt;
            var limitTurn = 6f * h * dt;                              // rad/s² the body can be turned at: it is the harness, not a rocket
            if (turn.Length() > limitTurn * 12) turn = Vector3.Normalize(turn) * limitTurn * 12;
            var com = Vector3.Zero;
            for (var k = 0; k < n; k++) com += centre[k] * mass[k];
            com /= body.TotalMass;
            for (var k = 0; k < n; k++)
            {
                spin[k] += turn;
                velocity[k] += Vector3.Cross(turn, centre[k] - com);
            }
        }

        for (var k = 0; k < n; k++)
        {
            if (spin[k] == Vector3.Zero && velocity[k] == Vector3.Zero) continue;
            body.SetVelocity(k, body.Velocity(k) + velocity[k], body.AngularVelocity(k) + spin[k]);
        }
    }

    /// <summary>Whether part k is in the other leg: it leads down to a planted foot and is not on the way from the pelvis to part i.</summary>
    static bool OtherLeg(RagdollBody body, bool[] planted, int k, int i)
    {
        if (body.Below(i, k)) return false;                 // k is above i
        for (var j = 0; j < planted.Length; j++) if (planted[j] && j != i && body.Below(j, k)) return true;
        return false;
    }

    // ---------------------------------------------------------------- back to the pose

    /// <summary>The object stands where the body does (when the animation is not in charge): its place and heading follow the pelvis.</summary>
    void FollowObject(Quaternion rot0, float scale)
    {
        if (Entity is not { } entity || _def is not { } def || _body is not { } body) return;
        var transform = entity.Transform;
        var pelvis = body.Position(def.Hips);
        var move = new Vector3(pelvis.X - _targetHips.X, 0, pelvis.Z - _targetHips.Z);
        // Down to the floor it lies on, so the next stand-up starts from the right height.
        var floor = GroundY(pelvis);
        var current = transform.WorldPosition();
        var y = IKRig.GroundBelow(entity, new Vector3(pelvis.X, pelvis.Y + 0.5f, pelvis.Z), 30f, entity, out var point, out _) ? point.Y : current.Y;
        _ = floor;
        var delta = new Vector3(move.X, y - current.Y, move.Z);
        transform.SetWorldPosition(current + delta);
        _targetHips += new Vector3(move.X, 0, move.Z);
        _targetHips.Y += delta.Y;

        // Heading: the way the pelvis faces, flat.
        var bindForward = Vector3.Transform(def.Forward, rot0);
        var spun = Quaternion.Normalize(body.Rotation(def.Hips) * Quaternion.Inverse(Quaternion.Normalize(rot0 * def.Parts[def.Hips].BindRotation)));
        var facing = Vector3.Transform(bindForward, spun);
        Vector3 flatNow = new(bindForward.X, 0, bindForward.Z), flatThen = new(facing.X, 0, facing.Z);
        if (flatNow.Length() > 0.5f && flatThen.Length() > 0.5f)
        {
            flatNow = Vector3.Normalize(flatNow);
            flatThen = Vector3.Normalize(flatThen);
            var yaw = MathF.Atan2(Vector3.Cross(flatNow, flatThen).Y, Vector3.Dot(flatNow, flatThen));
            if (MathF.Abs(yaw) > 1e-4f) transform.SetWorldRotation(Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw) * transform.WorldRotation()));
        }
    }

    void WritePose(ModelPose pose, ModelRig rig, Matrix4x4 toWorld, Matrix4x4 toModel)
    {
        var def = _def!;
        var body = _body!;
        var rot = Matrix4x4.Decompose(toWorld, out _, out var q, out _) ? Quaternion.Normalize(q) : Quaternion.Identity;
        var back = Quaternion.Inverse(rot);
        for (var i = 0; i < def.Parts.Count; i++)
        {
            var bone = def.Parts[i].Bone;
            var parent = rig.Parent[bone];
            var parentRot = parent >= 0 ? pose.WorldRotationOf(parent) : Quaternion.Identity;
            var worldRot = Quaternion.Normalize(back * body.Rotation(i));
            pose.Rotation[bone] = Quaternion.Normalize(Quaternion.Inverse(parentRot) * worldRot);
            if (def.Parts[i].Parent < 0)
                pose.TranslateWorld(bone, Vector3.Transform(body.Position(i), toModel) - pose.World()[bone].Translation);
        }
    }
}
