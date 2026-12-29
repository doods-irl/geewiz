using System.Numerics;
using System.Text.Json.Serialization;
using Geewiz.Core;

namespace Geewiz;

/// <summary>One set of bones that swing: a bone and everything below it (a ponytail, a tail, an ear, a strap).</summary>
public sealed class SpringChain
{
    /// <summary>The bone it hangs from. This one turns with the animation and with the swing; the bones below it follow.</summary>
    public string Bone { get; set; } = "";

    /// <summary>How quickly it swings back to its shape, in swings a second: 1 is a heavy rope, 3 hair, 8 a stiff ear.</summary>
    public float Springiness { get; set; } = 2.5f;

    /// <summary>How soon a swing dies away: 0 keeps swinging, 1 goes back without swinging past.</summary>
    public float Damping { get; set; } = 0.35f;

    /// <summary>How strongly gravity pulls it (1: as it does everything).</summary>
    public float Gravity { get; set; } = 1;

    /// <summary>The model was made with it already hanging, so gravity only pulls once it is tipped over. Off: it droops from the shape it was made in.</summary>
    public bool KeepShape { get; set; } = true;

    /// <summary>How much the scene's wind moves it.</summary>
    public float Wind { get; set; } = 0.5f;

    /// <summary>The most each bone may turn from its shape, in degrees.</summary>
    public float MaxBend { get; set; } = 70;

    /// <summary>How thick it is, in metres, where it touches the body.</summary>
    public float Radius { get; set; } = 0.02f;
}

/// <summary>
/// Makes chosen bones swing by themselves: hair, tails, ears, straps, antennae. After the Animator has posed the skeleton, each bone is pulled back to where the animation has it by a spring, and dragged
/// by gravity, wind and the character's own movement; it stays outside the character's body. Needs an <see cref="Animator"/> on the same object (one with no clip is fine). Runs while the game plays.
/// </summary>
public sealed class SpringBones : Component
{
    public List<SpringChain> Chains { get; set; } = [];

    /// <summary>How much of the swing shows: 0 is the animation as it is.</summary>
    public float Weight { get; set; } = 1;

    /// <summary>Stay outside the character's own body (its shape comes from the bones' names, as a <see cref="Ragdoll"/>'s does).</summary>
    public bool TouchBody { get; set; } = true;

    /// <summary>Stay outside the scene's box, sphere, capsule and cylinder colliders near by.</summary>
    public bool TouchScene { get; set; }

    /// <summary>How much of the object's own movement the bones feel: 1 all of it, 0 none (a character inside a fast vehicle).</summary>
    public float Inertia { get; set; } = 1;

    /// <summary>Farther from the camera than this, in metres, the bones follow the animation (0: they always swing).</summary>
    public float SwingDistance { get; set; } = 60;

    /// <summary>A jump farther than this in one frame, in metres, carries the bones along instead of flinging them.</summary>
    public const float Teleport = 3;

    /// <summary>What usually swings, by the words in its bones' names.</summary>
    static readonly string[] Words = ["hair", "pony", "braid", "bang", "tail", "ear", "antenna", "tentacle", "strap", "ribbon", "scarf", "cape", "cloak", "skirt", "coat", "belt", "tassel", "feather", "whisker", "tongue", "chain", "dangl", "beard", "wattle"];

    /// <summary>The topmost bones of a rig whose names say they are hair, tails, ears, straps and the like.</summary>
    public static IReadOnlyList<string> Suggest(ModelRig rig)
    {
        var body = HumanoidBones.Find(rig);
        var bodyBones = HumanoidBones.Slots.Select(s => body[s]).Where(b => b >= 0).ToHashSet();
        bool Swings(int bone) => bone >= 0 && !bodyBones.Contains(bone) && Parts(rig.Names[bone]).Any(word => Words.Any(w => word.StartsWith(w, StringComparison.Ordinal) && (w != "ear" || word is "ear" or "ears")));
        return [.. Enumerable.Range(0, rig.Count).Where(b => Swings(b) && !Above(b).Any(Swings)).Select(b => rig.Names[b])];
        IEnumerable<int> Above(int bone) { for (var p = rig.Parent[bone]; p >= 0; p = rig.Parent[p]) yield return p; }
    }

    // "mixamorig:HairBack_01" → hair, back, 01
    static IEnumerable<string> Parts(string name) =>
        System.Text.RegularExpressions.Regex.Matches(name, "[A-Z]?[a-z]+|[A-Z]+(?![a-z])|[0-9]+").Select(m => m.Value.ToLowerInvariant());

    // ---------------------------------------------------------------- state

    /// <summary>A joint: a bone, or the made-up tip past a chain's last bone.</summary>
    struct Joint
    {
        public int Bone, Parent;              // the bone (-1: a tip), and the joint it hangs from (-1: the chain's first)
        public Vector3 Offset;                // from the parent joint, in the parent bone's own turn, in metres
        public Quaternion Local;              // its turn in its parent joint's
        public Vector3 Tip;                   // for a tip: where it is in the last bone's own turn, in model units
        public Vector3 Position, Before;      // relative to _origin
        public Quaternion Turn;
        public float[] Room;                  // how near each piece of the body it is by design
    }

    sealed class Running(SpringChain chain, Joint[] joints, int hangsFrom, Vector3 downInParent)
    {
        public readonly SpringChain Chain = chain;
        public readonly Joint[] Joints = joints;
        public readonly int HangsFrom = hangsFrom;
        public readonly Vector3 DownInParent = downInParent;
        public Vector3 RootNow, RootBefore;
        public Quaternion HolderNow = Quaternion.Identity, HolderBefore = Quaternion.Identity;
    }

    readonly List<Running> _running = [];
    readonly List<SoftShape> _shapes = [], _shapesBefore = [];
    readonly HashSet<string> _warned = [];
    ModelRig? _rig;
    string _names = "";
    Vector3 _origin, _at;
    bool _started;
    float _time;

    /// <summary>The chains as they are now, in the world: each joint and the one it hangs from (for the Scene view and scripts).</summary>
    [JsonIgnore, Hide]
    public IEnumerable<(Vector3 From, Vector3 To, float Radius)> Links =>
        _started ? _running.SelectMany(r => r.Joints.Where(j => j.Parent >= 0).Select(j => (r.Joints[j.Parent].Position + _origin, j.Position + _origin, r.Chain.Radius))) : [];

    /// <summary>Puts every bone back where the animation has it (after moving the character somewhere else at once).</summary>
    public void Clear() => _started = false;

    /// <summary>Called by the Animator after it has posed the skeleton. <paramref name="toWorld"/> takes model space to the world.</summary>
    internal void Apply(ModelPose pose, ModelRig rig, Matrix4x4 toWorld, float seconds, Vector3? eye = null)
    {
        var names = string.Join('\n', Chains.Select(c => c.Bone));
        if (!ReferenceEquals(rig, _rig) || names != _names) Rebuild(rig, names);
        var weight = Math.Clamp(Weight, 0, 1);
        var at = toWorld.Translation;
        if (_running.Count == 0 || weight <= 0 || SwingDistance > 0 && eye is { } from && Vector3.Distance(from, at) > SwingDistance) { _started = false; return; }

        var model = (Matrix4x4[])pose.World().Clone();
        var restart = !_started;
        if (restart) (_origin, _at) = (at, at);
        else if (Vector3.Distance(at, _origin) > 64) Shift(at - _origin);

        // The object's own movement: carried along with it when it jumps, and by whatever share isn't felt.
        var moved = at - _at;
        _at = at;
        if (!restart)
        {
            var carried = moved.Length() > Teleport ? moved : moved * (1 - Math.Clamp(Inertia, 0, 1));
            if (carried != Vector3.Zero) Carry(carried);
        }

        foreach (var chain in _running) Pose(chain, model, toWorld, restart);
        _shapesBefore.Clear();
        _shapesBefore.AddRange(_shapes);
        _shapes.Clear();
        var chained = _running.SelectMany(r => r.Joints.Select(j => j.Bone)).ToHashSet();
        if (TouchBody) SoftShapes.AddBody(_shapes, rig, model, toWorld, _origin, chained.Contains);
        var body = _shapes.Count;
        if (TouchScene && Entity?.Scene is { } scene) SoftShapes.AddScene(_shapes, scene, at + Vector3.TransformNormal(new Vector3(0, 1, 0), toWorld), Reach(), _origin, Entity);
        if (restart || _shapesBefore.Count < body) { _shapesBefore.Clear(); _shapesBefore.AddRange(_shapes); }

        if (seconds > 0)
        {
            seconds = MathF.Min(seconds, 0.1f);
            var steps = Math.Clamp((int)MathF.Ceiling(seconds * 120), 1, 12);
            var environment = Entity?.Scene?.Environment;
            for (var s = 1; s <= steps; s++)
            {
                _time += seconds / steps;
                foreach (var chain in _running) Step(chain, seconds / steps, (float)s / steps, body, environment);
            }
        }
        _started = true;
        foreach (var chain in _running) Write(chain, pose, weight);
    }

    float Reach() => 0.5f + _running.Max(r => r.Joints.Max(j => Vector3.Distance(j.Position + _origin, _at)));

    void Shift(Vector3 by)
    {
        _origin += by;
        Carry(-by);
    }

    // Everything as it was last frame, moved along: the joints, where the chains hang and the body beside them.
    void Carry(Vector3 by)
    {
        for (var i = 0; i < _shapes.Count; i++) _shapes[i] = _shapes[i] with { A = _shapes[i].A + by, B = _shapes[i].B + by };
        foreach (var chain in _running) chain.RootNow += by;
        foreach (var chain in _running)
            for (var i = 0; i < chain.Joints.Length; i++) { chain.Joints[i].Position += by; chain.Joints[i].Before += by; }
    }

    void Rebuild(ModelRig rig, string names)
    {
        (_rig, _names, _started) = (rig, names, false);
        _running.Clear();
        var bind = (Matrix4x4[])new ModelPose(rig).World().Clone();
        var children = Enumerable.Range(0, rig.Count).ToLookup(b => rig.Parent[b]);
        var used = new HashSet<int>();
        foreach (var chain in Chains)
        {
            if (string.IsNullOrEmpty(chain.Bone)) continue;
            var root = rig.IndexOf(chain.Bone);
            if (root < 0)
            {
                if (_warned.Add(chain.Bone)) Log.Warning($"The spring bones on \"{Entity?.Name}\" can't find a bone called {chain.Bone}.");
                continue;
            }
            var joints = new List<Joint>();
            void Add(int bone, int parent)
            {
                if (!used.Add(bone)) return;
                var index = joints.Count;
                joints.Add(new Joint { Bone = bone, Parent = parent, Room = [] });
                var any = false;
                foreach (var child in children[bone])
                {
                    any = true;
                    Add(child, index);
                }
                if (any) return;
                // The last bone turns too: it is given a tip, as long as the bone before it and in line with that.
                var before = rig.Parent[bone] >= 0 ? bind[rig.Parent[bone]].Translation : bind[bone].Translation - Vector3.UnitY * 0.1f;
                var along = bind[bone].Translation - before;
                if (along.LengthSquared() < 1e-10f) along = Vector3.UnitY * -0.1f;
                joints.Add(new Joint { Bone = -1, Parent = index, Tip = Vector3.Transform(along, Quaternion.Conjugate(SoftShapes.RotationOf(bind[bone]))), Local = Quaternion.Identity, Room = [] });
            }
            Add(root, -1);
            if (joints.Count < 2) continue;
            var holder = rig.Parent[root];
            var down = Vector3.Transform(-Vector3.UnitY, holder >= 0 ? Quaternion.Conjugate(SoftShapes.RotationOf(bind[holder])) : Quaternion.Identity);
            var running = new Running(chain, [.. joints], holder, down);
            // How near the body each joint is as the model was made: hair starts inside the head, and stays allowed to.
            var body = new List<SoftShape>();
            var chained = joints.Select(j => j.Bone).ToHashSet();
            SoftShapes.AddBody(body, rig, bind, Matrix4x4.Identity, Vector3.Zero, chained.Contains);
            for (var i = 0; i < running.Joints.Length; i++)
            {
                ref var j = ref running.Joints[i];
                var p = j.Bone >= 0 ? bind[j.Bone].Translation : bind[running.Joints[j.Parent].Bone].Translation + Vector3.Transform(j.Tip, SoftShapes.RotationOf(bind[running.Joints[j.Parent].Bone]));
                j.Room = [.. body.Select(s => s.Distance(p, out _))];
            }
            _running.Add(running);
        }
        // (Pieces of the body are left out by any chain that has them, so the lists line up.)
        var all = _running.SelectMany(r => r.Joints.Select(j => j.Bone)).ToHashSet();
        if (SoftShapes.BodyOf(rig) is { } parts && _running.Count > 1)
            foreach (var r in _running)
            {
                var own = r.Joints.Select(j => j.Bone).ToHashSet();
                var kept = parts.Parts.Where(p => !own.Contains(p.Bone)).Select((p, i) => (p, i)).Where(x => !all.Contains(x.p.Bone)).Select(x => x.i).ToArray();
                for (var i = 0; i < r.Joints.Length; i++) r.Joints[i].Room = [.. kept.Select(k => r.Joints[i].Room[k])];
            }
    }

    // Where the animation has the chain this frame: how each joint sits on the one before it, and where the first hangs.
    void Pose(Running chain, Matrix4x4[] model, Matrix4x4 toWorld, bool restart)
    {
        var joints = chain.Joints;
        var holder = chain.HangsFrom >= 0 ? SoftShapes.RotationOf(model[chain.HangsFrom] * toWorld) : SoftShapes.RotationOf(toWorld);
        var size = Vector3.TransformNormal(Vector3.UnitY, toWorld).Length();
        for (var i = 0; i < joints.Length; i++)
        {
            ref var j = ref joints[i];
            if (j.Bone >= 0)
            {
                var world = model[j.Bone] * toWorld;
                var turn = SoftShapes.RotationOf(world);
                var (aboveTurn, above) = j.Parent >= 0 ? (Bone(j.Parent).Turn, Bone(j.Parent).At) : (holder, world.Translation);
                j.Local = Quaternion.Normalize(Quaternion.Conjugate(aboveTurn) * turn);
                j.Offset = Vector3.Transform(world.Translation - above, Quaternion.Conjugate(aboveTurn));
                if (j.Parent < 0)
                {
                    chain.RootBefore = restart ? world.Translation - _origin : chain.RootNow;
                    chain.RootNow = world.Translation - _origin;
                }
                if (restart) (j.Position, j.Before, j.Turn) = (world.Translation - _origin, world.Translation - _origin, turn);
            }
            else
            {
                j.Offset = j.Tip * size;
                if (restart)
                {
                    var last = joints[j.Parent];
                    j.Position = j.Before = last.Position + Vector3.Transform(j.Offset, last.Turn);
                    j.Turn = last.Turn;
                }
            }
        }
        chain.HolderBefore = restart ? holder : chain.HolderNow;
        chain.HolderNow = holder;

        (Quaternion Turn, Vector3 At) Bone(int joint)
        {
            var world = model[chain.Joints[joint].Bone] * toWorld;
            return (SoftShapes.RotationOf(world), world.Translation);
        }
    }

    void Step(Running running, float h, float t, int body, EnvironmentSettings? environment)
    {
        var chain = running.Chain;
        var joints = running.Joints;
        var holder = Quaternion.Slerp(running.HolderBefore, running.HolderNow, t);
        var w = MathF.Tau * Math.Clamp(chain.Springiness, 0, 30);
        var drag = 2 * Math.Max(chain.Damping, 0) * MathF.Max(w, 1.5f);
        var gravity = SoftShapes.GravityOf(Entity?.Scene);
        if (chain.KeepShape) gravity -= Vector3.Transform(running.DownInParent, holder) * gravity.Length();
        gravity *= chain.Gravity;
        var most = float.DegreesToRadians(Math.Clamp(chain.MaxBend, 0, 180));

        // From the first joint down: a joint's children move to where the spring, gravity and the wind take them, then the joint turns to point at them.
        for (var i = 0; i < joints.Length; i++)
        {
            ref var bone = ref joints[i];
            if (bone.Parent < 0) bone.Before = bone.Position = Vector3.Lerp(running.RootBefore, running.RootNow, t);
            var rested = Quaternion.Normalize((bone.Parent < 0 ? holder : joints[bone.Parent].Turn) * bone.Local);
            Vector3 meant = default, came = default;
            for (var c = i + 1; c < joints.Length; c++)
            {
                ref var j = ref joints[c];
                if (j.Parent != i) continue;
                var rest = Vector3.Transform(j.Offset, rested);
                var length = rest.Length();
                var target = bone.Position + rest;

                // The spring is solved with the drag and the wind for the end of the step, which cannot blow up however stiff it is.
                var velocity = (j.Position - j.Before) / h;
                var wind = environment is not null && chain.Wind > 0 ? SoftShapes.WindAt(environment, j.Position + _origin, _time) * chain.Wind : Vector3.Zero;
                velocity = (velocity + (w * w * (target - j.Position) + gravity + drag * wind * 0.35f) * h) / (1 + h * drag + h * h * w * w);
                j.Before = j.Position;
                var p = j.Position + velocity * h;
                Hold(ref p, bone.Position, rest, length, most);

                var touched = false;
                for (var k = 0; k < _shapes.Count; k++)
                {
                    var shape = k < _shapesBefore.Count && k < body ? SoftShape.Between(_shapesBefore[k], _shapes[k], t) : _shapes[k];
                    var room = k < body && k < j.Room.Length ? MathF.Min(chain.Radius, j.Room[k]) : chain.Radius;
                    var distance = shape.Distance(p, out var normal);
                    if (distance >= room) continue;
                    p += normal * (room - distance);
                    touched = true;
                }
                if (touched) Hold(ref p, bone.Position, rest, length, MathF.PI);
                if (!float.IsFinite(p.X + p.Y + p.Z)) p = j.Before = target;
                j.Position = p;
                meant += rest;
                came += p - bone.Position;
            }
            bone.Turn = meant.LengthSquared() > 1e-12f && came.LengthSquared() > 1e-12f
                ? Quaternion.Normalize(IkMaths.FromTo(Vector3.Normalize(meant), Vector3.Normalize(came)) * rested) : rested;
        }
    }

    // Keeps a joint at its bone's length from the one before it, and within the most it may bend.
    static void Hold(ref Vector3 p, Vector3 above, Vector3 rest, float length, float most)
    {
        var way = p - above;
        var d = way.Length();
        if (d < 1e-7f || length < 1e-7f) { p = above + rest; return; }
        way /= d;
        if (most < MathF.PI)
        {
            var turn = IkMaths.FromTo(rest / length, way);
            if (IkMaths.AngleOf(turn) > most) way = Vector3.Transform(rest / length, IkMaths.Limit(turn, most));
        }
        p = above + way * length;
    }

    static void Write(Running running, ModelPose pose, float weight)
    {
        var joints = running.Joints;
        foreach (var j in joints)
        {
            if (j.Bone < 0) continue;
            var above = j.Parent >= 0 ? joints[j.Parent].Turn : running.HolderNow;
            pose.Rotation[j.Bone] = Quaternion.Normalize(Quaternion.Slerp(pose.Rotation[j.Bone], Quaternion.Conjugate(above) * j.Turn, weight));
        }
    }
}
