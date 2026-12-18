using System.Numerics;
using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>Finds the ground under a point for a foot: from <c>from</c> looking down for <c>distance</c> metres (not counting <c>ignore</c>); the point it meets and which way the ground faces there.</summary>
public delegate bool GroundProbe(Vector3 from, float distance, Entity? ignore, out Vector3 point, out Vector3 normal);

/// <summary>
/// Procedural animation on top of the Animator's keyframes, like a game character's: after the animation has posed the skeleton, this bends it to fit the world. <b>Feet</b> stand on what is under
/// them (stairs, slopes, rocks): each foot looks for the ground, the pelvis drops to the lower one, the legs bend to reach and the feet tip to the slope; a foot the animation lifts is left to swing.
/// The <b>head</b> and spine turn to look at a target, sharing the turn along the chain. The <b>hands</b> reach for target objects (a ledge, a door handle, a weapon grip), the elbows bending the way
/// the animation had them. Everything blends in and out by weight and eases, so a hand reaches and lets go smoothly. Needs an Animator on the same object, on a rigged model whose bones can be
/// found by name (the usual humanoid names are understood).
/// </summary>
public sealed class IKRig : Component
{
    /// <summary>The whole rig's strength, 0 (off) to 1.</summary>
    public float Weight { get; set; } = 1;

    // ---------------------------------------------------------------- feet

    /// <summary>Feet stand on the ground under them.</summary>
    public bool GroundFeet { get; set; } = true;

    /// <summary>How high the ground may be above where the character stands, in metres, and how far below it may be: beyond these a foot ignores it (a ledge, a hole).</summary>
    public float StepUp { get; set; } = 0.45f;
    public float StepDown { get; set; } = 0.6f;

    /// <summary>How quickly the pelvis rises and falls to follow the ground (per second: higher is quicker).</summary>
    public float PelvisSpeed { get; set; } = 10;

    /// <summary>How far, in degrees, a foot may tip to lie on a slope.</summary>
    public float MaxFootTilt { get; set; } = 35;

    /// <summary>How far above the sole the ankle is, in metres; negative finds it from the model's bind pose.</summary>
    public float AnkleHeight { get; set; } = -1;

    // ---------------------------------------------------------------- looking

    /// <summary>The object to look at (empty: look ahead as the animation does).</summary>
    [JsonIgnore]
    public Entity? LookTarget
    {
        get => LookTargetId is { } id ? Entity?.Scene?.Find(id) : null;
        set => LookTargetId = value?.Id;
    }

    [Hide, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? LookTargetId { get; set; }

    /// <summary>How strongly to look at it, 0 to 1.</summary>
    public float LookWeight { get; set; } = 1;

    /// <summary>The most the head and spine turn from looking ahead, in degrees (beyond it they stop and the target is out of sight).</summary>
    public float LookRange { get; set; } = 80;

    /// <summary>How quickly the look follows a moving target (per second).</summary>
    public float LookSpeed { get; set; } = 8;

    /// <summary>A place to look at when there is no target object (from a script: <see cref="LookAt"/>). Not saved.</summary>
    [JsonIgnore, Hide] public Vector3? LookPoint { get; set; }

    // ---------------------------------------------------------------- hands

    /// <summary>The object each hand reaches for (empty: the hand stays as it was animated).</summary>
    [JsonIgnore]
    public Entity? LeftHandTarget
    {
        get => LeftHandTargetId is { } id ? Entity?.Scene?.Find(id) : null;
        set => LeftHandTargetId = value?.Id;
    }

    [Hide, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? LeftHandTargetId { get; set; }

    [JsonIgnore]
    public Entity? RightHandTarget
    {
        get => RightHandTargetId is { } id ? Entity?.Scene?.Find(id) : null;
        set => RightHandTargetId = value?.Id;
    }

    [Hide, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? RightHandTargetId { get; set; }

    /// <summary>How strongly each hand reaches, 0 to 1.</summary>
    public float LeftHandWeight { get; set; } = 1;
    public float RightHandWeight { get; set; } = 1;

    /// <summary>Turn the hand to the target's own turn (a grip on a handle), not just reach its place.</summary>
    public bool MatchHandRotation { get; set; }

    /// <summary>How quickly a hand reaches for a target and lets go of it (per second).</summary>
    public float HandSpeed { get; set; } = 8;

    // ---------------------------------------------------------------- from scripts

    /// <summary>Looks at a point of the world (until <see cref="StopLooking"/>); more convenient than an object for a script that knows where.</summary>
    public void LookAt(Vector3 point) => LookPoint = point;

    public void StopLooking() => LookPoint = null;

    /// <summary>How far above the model's origin its soles are, where the feet are measured from (a crowd's actors stand with their soles on the ground).</summary>
    internal float SoleHeight { get; set; }
    /// <summary>The ground this rig's feet find, before <see cref="Probe"/> (an <see cref="AnimatedCrowd"/>'s own terrain).</summary>
    internal GroundProbe? LocalProbe { get; set; }
    /// <summary>The ground a foot finds. Null uses the scene's terrains and, while playing, its colliders.</summary>
    public static GroundProbe? Probe { get; set; }

    // ---------------------------------------------------------------- what it did last (for the Inspector and gizmos)

    /// <summary>How far the pelvis was moved last frame, in metres (negative: down).</summary>
    [JsonIgnore, Hide] public float PelvisShift => _pelvis;

    /// <summary>How far the ground was from where each foot would have stood, in metres.</summary>
    [JsonIgnore, Hide] public float LeftFootOffset => _footOffset[0];
    [JsonIgnore, Hide] public float RightFootOffset => _footOffset[1];

    /// <summary>The ankle points last frame in the world, with whether each was planted on ground it found.</summary>
    [JsonIgnore, Hide] public (Vector3 Ankle, Vector3 Ground, bool Found)[] Feet { get; } = new (Vector3, Vector3, bool)[2];

    /// <summary>The bones that were found in the model (see <see cref="HumanoidBones"/>), once an Animator has run.</summary>
    [JsonIgnore, Hide] public HumanoidBones? Bones => _bones;

    // ---------------------------------------------------------------- state

    HumanoidBones? _bones;
    ModelRig? _rig;
    float _pelvis, _lookWeight;
    readonly float[] _footOffset = new float[2], _handWeight = new float[2];
    Vector3 _lookSmooth;
    bool _lookStarted, _footStarted;
    float _ankleBind = float.NaN;

    /// <summary>Called by the Animator after it has posed the skeleton and before the mesh is skinned. <paramref name="toWorld"/> takes model space to the world.</summary>
    internal void Apply(ModelPose pose, ModelRig rig, Matrix4x4 toWorld, float seconds)
    {
        if (!ReferenceEquals(rig, _rig))
        {
            _rig = rig;
            _bones = HumanoidBones.Find(rig);
            _ankleBind = float.NaN;
            (_pelvis, _lookStarted, _footStarted) = (0, false, false);
        }
        var weight = Math.Clamp(Weight, 0, 1);
        if (weight <= 1e-4f || _bones is not { } bones || !Matrix4x4.Invert(toWorld, out var toModel)) return;
        var up = Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitY, toModel));
        var scale = Vector3.TransformNormal(Vector3.UnitY, toWorld).Length();
        if (scale < 1e-5f) return;

        if (GroundFeet && bones.HasLegs) GroundPass(pose, rig, bones, toWorld, toModel, up, scale, weight, seconds);
        Look(pose, bones, toWorld, toModel, weight, seconds);
        Hands(pose, bones, toWorld, toModel, weight, seconds);
    }

    // ---------------------------------------------------------------- feet

    void GroundPass(ModelPose pose, ModelRig rig, HumanoidBones bones, Matrix4x4 toWorld, Matrix4x4 toModel, Vector3 up, float scale, float weight, float seconds)
    {
        var probe = LocalProbe ?? Probe ?? DefaultProbe;
        if (float.IsNaN(_ankleBind))
        {
            var bind = new ModelPose(rig).World();
            var lowest = Math.Min(bind[bones.LeftFoot].Translation.Y, bind[bones.RightFoot].Translation.Y);
            _ankleBind = AnkleHeight >= 0 ? AnkleHeight : lowest;                          // (the model stands with its soles at 0)
        }
        var world = pose.World();
        var legs = new[] { (bones.LeftUpperLeg, bones.LeftLowerLeg, bones.LeftFoot), (bones.RightUpperLeg, bones.RightLowerLeg, bones.RightFoot) };
        var animatedAnkle = new Vector3[2];
        var animatedKnee = new Vector3[2];
        var animatedHip = new Vector3[2];
        var footTurn = new Quaternion[2];
        var plant = new float[2];
        var normals = new Vector3[2];
        var targetOffset = new float[2];
        var baseWorld = Vector3.Transform(Vector3.UnitY*SoleHeight,toWorld);
        for (var i = 0; i < 2; i++)
        {
            var (hip, knee, ankle) = legs[i];
            animatedHip[i] = world[hip].Translation;
            animatedKnee[i] = world[knee].Translation;
            animatedAnkle[i] = world[ankle].Translation;
            footTurn[i] = pose.WorldRotationOf(ankle);
            var ankleWorld = Vector3.Transform(animatedAnkle[i], toWorld);
            var from = new Vector3(ankleWorld.X, baseWorld.Y + StepUp, ankleWorld.Z);
            var found = probe(from, StepUp + StepDown, Entity, out var point, out var normal);
            var offset = found ? Math.Clamp(point.Y - baseWorld.Y, -StepDown, StepUp) : 0;
            targetOffset[i] = offset / scale;
            normals[i] = Vector3.Normalize(Vector3.TransformNormal(found ? normal : Vector3.UnitY, toModel));
            var height = (animatedAnkle[i].Y - _ankleBind) * scale;                             // how far the animation has the foot off the floor
            plant[i] = 1 - Smooth(0.04f, 0.28f, height);
            Feet[i] = (ankleWorld, found ? point : ankleWorld, found);
        }
        // The ground eases from where it was (so a foot does not pop when the ground under it changes) and the pelvis follows the lower of the planted feet.
        var ease = _footStarted ? IkMaths.Ease(24, seconds) : 1;
        _footStarted = true;
        for (var i = 0; i < 2; i++) _footOffset[i] += (targetOffset[i] - _footOffset[i]) * ease;
        var wanted = MathF.Min(_footOffset[0] * plant[0], _footOffset[1] * plant[1]);
        _pelvis += (wanted - _pelvis) * IkMaths.Ease(PelvisSpeed, seconds);
        pose.TranslateWorld(bones.Hips, up * (_pelvis * weight));

        for (var i = 0; i < 2; i++)
        {
            var (hip, knee, ankle) = legs[i];
            // A foot must clear ground that is higher than the floor whether or not it is planted (a swinging foot over a stair), but is not dragged down into ground that is lower while it is in the air.
            var lift = _footOffset[i] > 0 ? _footOffset[i] : _footOffset[i] * plant[i];
            var target = animatedAnkle[i] + up * lift;
            var middle = (animatedHip[i] + animatedAnkle[i]) / 2;
            var bend = animatedKnee[i] - middle;
            if (bend.LengthSquared() < 1e-8f) bend = -Vector3.UnitZ;                          // a straight leg bends forwards
            pose.SolveTwoBone(hip, knee, ankle, target, Vector3.Normalize(bend), weight);
            // The foot keeps the turn the animation gave it, tipped to the ground (as far as it is planted).
            var tilt = IkMaths.Limit(IkMaths.FromTo(up, normals[i]), float.DegreesToRadians(MaxFootTilt));
            tilt = Quaternion.Slerp(Quaternion.Identity, tilt, plant[i]);
            var wantedTurn = Quaternion.Slerp(pose.WorldRotationOf(ankle), tilt * footTurn[i], weight);
            pose.RotateWorld(ankle, wantedTurn * Quaternion.Inverse(pose.WorldRotationOf(ankle)));
        }
    }

    static float Smooth(float from, float to, float x)
    {
        var t = Math.Clamp((x - from) / MathF.Max(to - from, 1e-6f), 0, 1);
        return t * t * (3 - 2 * t);
    }

    // ---------------------------------------------------------------- looking

    void Look(ModelPose pose, HumanoidBones bones, Matrix4x4 toWorld, Matrix4x4 toModel, float weight, float seconds)
    {
        var chain = bones.LookChain;
        if (chain.Length == 0 || bones.Head < 0) return;
        Vector3? wanted = LookTarget is { } target ? target.Transform.WorldPosition() : LookPoint;
        var goal = wanted is null ? 0 : Math.Clamp(LookWeight, 0, 1);
        _lookWeight += (goal - _lookWeight) * IkMaths.Ease(LookSpeed, seconds);
        if (wanted is { } point)
        {
            var model = Vector3.Transform(point, toModel);
            if (!_lookStarted) { _lookSmooth = model; _lookStarted = true; }
            else _lookSmooth = Vector3.Lerp(_lookSmooth, model, IkMaths.Ease(LookSpeed, seconds));
        }
        if (_lookWeight <= 1e-3f || !_lookStarted) return;
        // The way the head faces, in its own space: the model's front (-Z) as the head sat in the bind pose.
        var bind = new ModelPose(pose.Rig);
        var facing = Vector3.Transform(-Vector3.UnitZ, Quaternion.Inverse(bind.WorldRotationOf(bones.Head)));
        var shares = chain.Select((_, i) => (float)((i + 1) * (i + 1))).ToArray();
        pose.AimChain(chain, shares, facing, _lookSmooth, float.DegreesToRadians(LookRange), _lookWeight * weight);
    }

    // ---------------------------------------------------------------- hands

    void Hands(ModelPose pose, HumanoidBones bones, Matrix4x4 toWorld, Matrix4x4 toModel, float weight, float seconds)
    {
        if (!bones.HasArms) return;
        var arms = new[]
        {
            (bones.LeftUpperArm, bones.LeftLowerArm, bones.LeftHand, LeftHandTarget, LeftHandWeight, -1f),
            (bones.RightUpperArm, bones.RightLowerArm, bones.RightHand, RightHandTarget, RightHandWeight, 1f),
        };
        for (var i = 0; i < 2; i++)
        {
            var (shoulder, elbow, hand, target, handWeight, side) = arms[i];
            var goal = target is null ? 0 : Math.Clamp(handWeight, 0, 1);
            _handWeight[i] += (goal - _handWeight[i]) * IkMaths.Ease(HandSpeed, seconds);
            if (_handWeight[i] <= 1e-3f || target is null) continue;
            var world = pose.World();
            Vector3 root = world[shoulder].Translation, bend = world[elbow].Translation, wrist = world[hand].Translation;
            var pole = bend - (root + wrist) / 2;
            pole = pole.LengthSquared() < 1e-8f ? new Vector3(side, 0, 1) : Vector3.Normalize(pole);
            var place = Vector3.Transform(target.Transform.WorldPosition(), toModel);
            var original = pose.WorldRotationOf(hand);
            pose.SolveTwoBone(shoulder, elbow, hand, place, pole, _handWeight[i] * weight);
            if (MatchHandRotation)
            {
                var toModelTurn = Quaternion.Inverse(Quaternion.CreateFromRotationMatrix(StripScale(toWorld)));
                var turn = Quaternion.Slerp(pose.WorldRotationOf(hand), toModelTurn * target.Transform.WorldRotation(), _handWeight[i] * weight);
                pose.RotateWorld(hand, turn * Quaternion.Inverse(pose.WorldRotationOf(hand)));
            }
            else
            {
                var turn = Quaternion.Slerp(pose.WorldRotationOf(hand), original, 1);        // the hand keeps the turn the animation gave it
                pose.RotateWorld(hand, turn * Quaternion.Inverse(pose.WorldRotationOf(hand)));
            }
        }
    }

    static Matrix4x4 StripScale(Matrix4x4 m) => Matrix4x4.Decompose(m, out _, out var rotation, out _) ? Matrix4x4.CreateFromQuaternion(rotation) : Matrix4x4.Identity;

    // ---------------------------------------------------------------- the default ground

    /// <summary>The highest ground below a point among the scene's terrains and (while playing) colliders.</summary>
    bool DefaultProbe(Vector3 from, float distance, Entity? ignore, out Vector3 point, out Vector3 normal) => GroundBelow(Entity, from, distance, ignore, out point, out normal);

    /// <summary>The ground below a point for anything that needs it (a ragdoll finding the floor): the probe set by <see cref="Probe"/>, else the scene's terrain and colliders.</summary>
    internal static bool GroundBelow(Entity? entity, Vector3 from, float distance, Entity? ignore, out Vector3 point, out Vector3 normal)
    {
        if (Probe is { } custom) return custom(from, distance, ignore, out point, out normal);
        point = default;
        normal = Vector3.UnitY;
        var found = false;
        if (entity?.Scene is { } scene)
            foreach (var terrain in scene.Active<Terrain>())
            {
                if (!terrain.Enabled || !terrain.TryGround(from, out var height, out var slope)) continue;
                if (height > from.Y + 1e-3f || from.Y - height > distance) continue;
                if (found && height <= point.Y) continue;
                (point, normal, found) = (new Vector3(from.X, height, from.Z), slope, true);
            }
        if (Physics.Raycast(from, -Vector3.UnitY, out var hit, distance, false, ignore) && (!found || hit.Point.Y > point.Y))
            (point, normal, found) = (hit.Point, hit.Normal, true);
        return found;
    }
}
