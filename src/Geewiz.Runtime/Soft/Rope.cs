using System.Numerics;
using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>
/// A rope, cable, chain of lights or hose from this object to another, drawn by a <see cref="MeshRenderer"/> beside it. It hangs and swings, lies on what is under it, blows in the wind and can be
/// cut. An end tied to something with a <see cref="Rigidbody"/> holds it: a lamp, a crate on a crane, a bridge's plank.
/// <code>rope.Get&lt;Rope&gt;().Cut(0.5f);</code>
/// </summary>
public sealed class Rope : Component
{
    /// <summary>What the other end is tied to. None: it hangs loose.</summary>
    [JsonIgnore]
    public Entity? End
    {
        get => EndId is { } id ? Entity?.Scene?.Find(id) : null;
        set => EndId = value?.Id;
    }

    [Hide, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public Guid? EndId { get; set; }

    /// <summary>Where on that object, in its own space.</summary>
    public Vector3 EndPlace { get; set; }

    /// <summary>The end at this object is tied. Off: it falls.</summary>
    public bool Tied { get; set; } = true;

    /// <summary>In metres; change it while the game runs to wind it in or let it out. 0: from one end to the other, and a little over, so it sags. One that is tied tighter than its ends are apart stretches.</summary>
    [Min(0)] public float Length { get; set; }

    [Range(0.002f, 0.5f)] public float Thickness { get; set; } = 0.03f;

    /// <summary>How far apart its moving points are, in metres. Smaller bends more finely and takes more time.</summary>
    [Range(0.03f, 1)] public float Detail { get; set; } = 0.15f;

    /// <summary>How much it resists bending: 0 a string, 1 a hose.</summary>
    [Range(0, 1)] public float Stiffness { get; set; } = 0.1f;
    [Range(0, 1)] public float Damping { get; set; } = 0.2f;
    [Range(0, 3)] public float Gravity { get; set; } = 1;
    /// <summary>How much of the scene's wind it feels.</summary>
    [Range(0, 3)] public float Wind { get; set; } = 0.5f;

    /// <summary>Lies on box, sphere, capsule and cylinder colliders and on terrain.</summary>
    public bool TouchScene { get; set; } = true;
    [Range(0, 1)] public float Friction { get; set; } = 0.5f;

    /// <summary>Holds on to what is tied to it, if that has a Rigidbody. Off: it only hangs between them.</summary>
    public bool Holds { get; set; } = true;

    /// <summary>Farther from the camera than this it stops moving, in metres (0: never).</summary>
    [Min(0)] public float MoveDistance { get; set; } = 80;

    const int MostPoints = 400, Around = 8;

    Vector3[] _at = [], _before = [], _drawn = [];
    readonly List<SoftShape> _shapes = [];
    (Vector3 Point, Vector3 Normal)[] _ground = [];
    Vector3 _origin, _from, _to, _fromBefore, _toBefore, _gravity;
    float _link, _time, _made, _lastStep = 1 / 240f;
    bool _live, _hangs, _grounded;
    int _signature;
    Mesh? _mesh;
    Joint? _joint;
    EnvironmentSettings? _environment;

    /// <summary>The rope as it hangs now, in the object's own space.</summary>
    [JsonIgnore, Hide]
    public Mesh Mesh
    {
        get
        {
            // While editing it is shown as it will hang; the game moves it on from there.
            if (!_live && Entity is not null && Signature() is var now && (_mesh is null || now != _signature))
            {
                Begin();
                Settle();
                Write();
                _signature = now;
            }
            return _mesh ??= new Mesh("Rope", new Vector3[3], new Vector3[3], [0, 1, 2]);
        }
    }

    /// <summary>How long it is, in metres.</summary>
    [JsonIgnore, Hide] public float TrueLength => _made > 0 ? _made : Length;

    /// <summary>The points along it, in the world.</summary>
    [JsonIgnore, Hide] public IEnumerable<Vector3> Points { get { _ = Mesh; return _at.Select(p => p + _origin); } }

    /// <summary>The place at a part of the way along it, 0 to 1, and which way it runs there.</summary>
    public (Vector3 Place, Vector3 Way)? At(float along)
    {
        _ = Mesh;
        if (_at.Length < 2) return null;
        var t = Math.Clamp(along, 0, 1) * (_at.Length - 1);
        var i = Math.Min((int)t, _at.Length - 2);
        return (Vector3.Lerp(_at[i], _at[i + 1], t - i) + _origin, Direction(_at[i + 1] - _at[i], default));
    }

    int Signature()
    {
        var hash = new HashCode();
        hash.Add(Entity!.Transform.WorldMatrix());
        hash.Add(End is { } end ? Vector3.Transform(EndPlace, end.Transform.WorldMatrix()) : Vector3.Zero);
        hash.Add((EndId, Tied, Length, Thickness, Detail));
        hash.Add((Gravity, Stiffness));
        return hash.ToHashCode();
    }

    Vector3 Start => Entity!.Transform.WorldPosition();
    Vector3? Finish => End is { Scene: not null } end ? Vector3.Transform(EndPlace, end.Transform.WorldMatrix()) : null;

    void Begin()
    {
        var start = Start;
        var finish = Finish ?? start - Vector3.UnitY * MathF.Max(Length > 0 ? Length : 2, .05f);
        _origin = start;
        if (_made <= 0 || !_live) _made = Length > 0 ? Length : MathF.Max(Vector3.Distance(start, finish) * 1.03f, .05f);
        var links = Math.Clamp((int)MathF.Ceiling(_made / Math.Clamp(Detail, .03f, 1)), 2, MostPoints);
        _link = _made / links;
        _at = new Vector3[links + 1];
        // A curve about as deep as its length allows, so that it has little left to fall.
        var straight = Vector3.Distance(start, finish);
        var deep = MathF.Sqrt(MathF.Max(_made * _made - straight * straight, 0) * 3 / 8);
        for (var i = 0; i <= links; i++)
        {
            var t = i / (float)links;
            _at[i] = Vector3.Lerp(start, finish, t) - _origin - Vector3.UnitY * (deep * 4 * t * (1 - t) * (Finish is null ? 0 : 1));
            if (!Tied || Finish is null) _at[i] += new Vector3(MathF.Sin(i * .9f), 0, MathF.Cos(i * .7f)) * (Thickness * .3f);     // (or one that falls straight down would stand on its end)
        }
        _before = [.. _at];
        _ground = new (Vector3, Vector3)[_at.Length];
        (_from, _to) = (_fromBefore, _toBefore) = (_at[0], _at[^1]);
        _hangs = true;
        _gravity = SoftShapes.GravityOf(Entity?.Scene);
        _environment = null;
        _shapes.Clear();
        _grounded = false;
    }

    // Hangs already when it is first seen. (One that nothing holds is left where it is, to fall when the game starts.)
    void Settle()
    {
        if (!Tied && End is null) return;
        if (Entity?.Scene is { } scene) Near(scene);
        for (var i = 0; i < 200; i++) SmallStep(1 / 120f, 1, settling: true);
        Array.Copy(_at, _before, _at.Length);
    }

    /// <summary>
    /// Cuts it at a place along it, 0 to 1. The far part becomes an object of its own, still tied to what the end was tied to; this part hangs loose. What it held falls. Returns the far part.
    /// </summary>
    public Entity? Cut(float along = .5f)
    {
        _ = Mesh;
        if (Entity is not { Scene: { } scene } entity || _at.Length < 3) return null;
        LetGo();
        var at = Math.Clamp((int)MathF.Round(along * (_at.Length - 1)), 1, _at.Length - 2);
        Entity? other = null;
        if (End is { } end)
        {
            // Made the other way round: it starts where it is tied.
            other = new Entity { Name = $"{entity.Name} (Cut)" };
            other.Transform.Position = EndPlace;
            if (entity.Get<MeshRenderer>() is { } look)
                other.Add(new MeshRenderer { Shader = look.Shader, CastShadows = look.CastShadows, Properties = look.Properties.ToDictionary(p => p.Key, p => (float[])p.Value.Clone()), Textures = new(look.Textures) });
            var rest = (Rope)other.Add(new Rope
            {
                Length = _link * (_at.Length - 1 - at), Thickness = Thickness, Detail = Detail, Stiffness = Stiffness, Damping = Damping, Gravity = Gravity, Wind = Wind,
                TouchScene = TouchScene, Friction = Friction, MoveDistance = MoveDistance,
            });
            scene.Attach(other, end);
            rest.Take(_at.Skip(at).Reverse().Select(p => p + _origin), _before.Skip(at).Reverse().Select(p => p + _origin), _link);
        }
        EndId = null;
        Take(_at.Take(at + 1).Select(p => p + _origin).ToList(), _before.Take(at + 1).Select(p => p + _origin).ToList(), _link);
        return other;
    }

    // These points as they are and as they move.
    void Take(IEnumerable<Vector3> at, IEnumerable<Vector3> before, float link)
    {
        var (points, last) = (at.ToArray(), before.ToArray());
        _origin = points[0];
        _at = [.. points.Select(p => p - _origin)];
        _before = [.. last.Select(p => p - _origin)];
        _ground = new (Vector3, Vector3)[_at.Length];
        (_link, _made) = (link, link * (_at.Length - 1));
        if (Length > 0) Length = _made;
        (_from, _to) = (_fromBefore, _toBefore) = (_at[0], _at[^1]);
        (_live, _hangs, _mesh) = (true, true, null);
        Write();
    }

    /// <summary>Unties the far end: it swings loose, and what it held falls.</summary>
    public void Untie()
    {
        LetGo();
        EndId = null;
    }

    void LetGo()
    {
        if (_joint is { Entity: { } holder } joint) holder.Remove(joint);
        _joint = null;
    }

    /// <summary>Pushes what is within a ball, in metres a second.</summary>
    public void Push(Vector3 middle, float radius, Vector3 velocity)
    {
        for (var i = 0; i < _at.Length; i++) if (Vector3.Distance(_at[i] + _origin, middle) < radius) _before[i] -= velocity * _lastStep;
    }

    static Rigidbody? BodyOf(Entity? on)
    {
        for (var at = on; at is not null; at = at.Parent) if (at.Get<Rigidbody>() is { Enabled: true } body) return body;
        return null;
    }

    // What hangs from it is held by the physics: a joint that keeps the two within its length.
    void Hold()
    {
        if (!Holds || !Tied || End is not { } end || _joint is not null) return;
        var (a, b) = (BodyOf(Entity), BodyOf(end));
        if (a == b || b is not { IsKinematic: false } && a is not { IsKinematic: false }) return;
        var (mine, other, at, there) = b is { IsKinematic: false } ? (b, a, Finish!.Value, Start) : (a!, b, Start, Finish!.Value);
        static Vector3 Local(Entity e, Vector3 p) => Matrix4x4.Invert(e.Transform.WorldMatrix(), out var into) ? Vector3.Transform(p, into) : p;
        _joint = (Joint)mine.Entity!.Add(new Joint
        {
            Kind = JointKind.Rope, Length = MathF.Max(_made, Vector3.Distance(at, there)), Anchor = Local(mine.Entity!, at), ConnectedBody = other?.Entity, AutoConnectedAnchor = false,
            ConnectedAnchor = other is null ? there : Local(other.Entity!, there), EnableCollision = true,
        });
    }

    internal static void UpdateAll(Scene scene, float seconds)
    {
        var all = scene.Active<Rope>().Where(r => r.Enabled).ToList();
        if (all.Count == 0) return;
        var eye = Camera.MainIn(scene)?.Entity?.Transform.WorldPosition();
        foreach (var rope in all.ToList()) if (!rope.Gather(scene, eye)) all.Remove(rope);
        if (all.Count == 1) all[0].Simulate(seconds);
        else Parallel.ForEach(all, r => r.Simulate(seconds));
        foreach (var rope in all) rope._mesh!.VerticesChanged();
    }

    // On the main thread: where its ends are, and what is near.
    bool Gather(Scene scene, Vector3? eye)
    {
        if (!_live)
        {
            Begin();
            Settle();
            _live = true;
            _mesh = null;
        }
        if (Length > 0 && MathF.Abs(Length - _made) > 1e-4f)
        {
            // Wound in or let out: a winch, a grappling hook.
            (_made, _link) = (Length, Length / (_at.Length - 1));
            if (_joint is not null) _joint.Length = Length;
        }
        if (_joint is { Broken: true }) { EndId = null; LetGo(); }      // (pulled apart)
        Hold();
        if (MoveDistance > 0 && eye is { } from && MathF.Min(Vector3.Distance(from, _at[0] + _origin), Vector3.Distance(from, _at[^1] + _origin)) > MoveDistance + _made) return false;
        if (Vector3.Distance(_at[0], default) > 64)
        {
            var by = -_at[0];
            _origin -= by;
            for (var i = 0; i < _at.Length; i++) { _at[i] += by; _before[i] += by; }
            (_from, _to) = (_from + by, _to + by);
        }
        (_fromBefore, _toBefore) = (_from, _to);
        _from = Start - _origin;
        if (Finish is { } finish) _to = finish - _origin;
        // Carried off somewhere else at once: it goes along.
        if (Tied && Vector3.Distance(_from, _fromBefore) > SpringBones.Teleport)
        {
            var by = _from - _fromBefore;
            for (var i = 0; i < _at.Length; i++) { _at[i] += by; _before[i] += by; }
            (_fromBefore, _toBefore) = (_from, _to);
        }
        Near(scene);
        _environment = scene.Environment;
        _gravity = SoftShapes.GravityOf(scene);
        _toLocal = Matrix4x4.CreateTranslation(_origin) * (Matrix4x4.Invert(Entity!.Transform.WorldMatrix(), out var back) ? back : Matrix4x4.Identity);
        if (_mesh is null) MakeMesh();
        return true;
    }

    // What it could touch from where it is now.
    void Near(Scene scene)
    {
        _shapes.Clear();
        _grounded = false;
        if (TouchScene)
        {
            var (min, max) = (_at[0], _at[0]);
            foreach (var p in _at) (min, max) = (Vector3.Min(min, p), Vector3.Max(max, p));
            var middle = (min + max) / 2 + _origin;
            SoftShapes.AddScene(_shapes, scene, middle, Vector3.Distance(min, max) / 2 + .3f, _origin, Entity.Parent ?? Entity, End);
            foreach (var land in scene.Active<Terrain>())
            {
                if (!land.Enabled || !float.IsFinite(land.HeightAt(middle)) || land.HeightAt(middle) < min.Y + _origin.Y - 2) continue;
                _grounded = true;
                for (var i = 0; i < _at.Length; i++) _ground[i] = (new Vector3(_at[i].X, land.HeightAt(_at[i] + _origin) - _origin.Y, _at[i].Z), land.NormalAt(_at[i] + _origin));
                break;
            }
        }
    }

    Matrix4x4 _toLocal = Matrix4x4.Identity;

    // Off the main thread: only its own numbers.
    void Simulate(float seconds)
    {
        if (seconds > 0)
        {
            seconds = MathF.Min(seconds, .05f);
            var steps = Math.Clamp((int)MathF.Ceiling(seconds * 240), 1, 12);
            for (var s = 1; s <= steps; s++) SmallStep(seconds / steps, (float)s / steps, settling: false);
        }
        WritePoints();
    }

    void SmallStep(float h, float t, bool settling)
    {
        _time += h;
        var tiedEnd = EndId is not null;
        var keep = MathF.Exp(-h * (settling ? 5 : .15f + Damping * 5));
        for (var i = 0; i < _at.Length; i++)
        {
            var velocity = (_at[i] - _before[i]) / _lastStep * keep + _gravity * (Gravity * h);
            if (Wind > 0 && _environment is not null) velocity += (SoftShapes.WindAt(_environment, _at[i] + _origin, _time) * Wind - velocity) * MathF.Min(1, h * .6f * Wind);
            var speed = velocity.Length();
            if (speed > 40) velocity *= 40 / speed;
            _before[i] = _at[i];
            _at[i] += velocity * h;
        }
        _lastStep = h;
        var bend = Math.Clamp(Stiffness, 0, 1);
        var last = _at.Length - 1;
        void Pin()
        {
            if (Tied) _at[0] = Vector3.Lerp(_fromBefore, _from, t);
            if (tiedEnd) _at[last] = Vector3.Lerp(_toBefore, _to, t);
        }
        Pin();
        for (var pass = 0; pass < 12; pass++)
        {
            // From one end and then from the other, so that neither is favoured.
            for (var k = 0; k < last; k++)
            {
                var i = pass % 2 == 0 ? k : last - 1 - k;
                Pull(i, i + 1, _link, 1, last, tiedEnd);
            }
            if (bend > 0) for (var i = 0; i + 2 <= last; i++) if (Vector3.Distance(_at[i], _at[i + 2]) < _link * 2) Pull(i, i + 2, _link * 2, bend * bend * .5f, last, tiedEnd);
        }
        // Never longer than it is, measured from where it is tied.
        if (Tied) for (var i = 1; i <= last - (tiedEnd ? 1 : 0); i++) Within(i, 0, i * _link);
        if (tiedEnd) for (var i = last - 1; i >= (Tied ? 1 : 0); i--) Within(i, last, (last - i) * _link);
        Touch(last, tiedEnd);
        for (var i = 0; i <= last; i++) if (!float.IsFinite(_at[i].X + _at[i].Y + _at[i].Z)) _at[i] = _before[i] = _from;
    }

    void Pull(int a, int b, float length, float strength, int last, bool tiedEnd)
    {
        var way = _at[b] - _at[a];
        var d = way.Length();
        if (d < 1e-9f) return;
        var (wa, wb) = (a == 0 && Tied ? 0f : 1f, b == last && tiedEnd ? 0f : 1f);
        if (wa + wb == 0) return;
        var fix = way * ((d - length) / d * strength / (wa + wb));
        _at[a] += fix * wa;
        _at[b] -= fix * wb;
    }

    void Within(int i, int tied, float length)
    {
        var way = _at[i] - _at[tied];
        var d = way.Length();
        if (d > length * 1.001f) _at[i] = _at[tied] + way * (length / d);
    }

    void Touch(int last, bool tiedEnd)
    {
        var apart = Thickness / 2;
        bool Held(int i) => i == 0 && Tied || i == last && tiedEnd;
        foreach (var shape in _shapes)
        {
            var (middle, radius) = shape.Around();
            for (var i = 0; i <= last; i++)
            {
                if (Held(i) || Vector3.DistanceSquared(_at[i], middle) > (radius + apart) * (radius + apart)) continue;
                var distance = shape.Distance(_at[i], out var normal);
                if (distance < apart) Out(i, normal, apart - distance);
            }
        }
        if (!_grounded) return;
        for (var i = 0; i <= last; i++)
            if (!Held(i) && Vector3.Dot(_at[i] - _ground[i].Point, _ground[i].Normal) is var over && over < apart) Out(i, _ground[i].Normal, apart - over);
    }

    void Out(int i, Vector3 normal, float by)
    {
        _at[i] += normal * by;
        var moved = _at[i] - _before[i];
        var slid = moved - normal * Vector3.Dot(moved, normal);
        var length = slid.Length();
        if (length > 1e-9f) slid -= slid * MathF.Min(1, Math.Clamp(Friction, 0, 1) * 1.5f * by / length);
        _before[i] = _at[i] - slid;
    }

    // ---------------------------------------------------------------- drawing it

    void Write()
    {
        _toLocal = Matrix4x4.CreateTranslation(_origin) * (Matrix4x4.Invert(Entity!.Transform.WorldMatrix(), out var back) ? back : Matrix4x4.Identity);
        MakeMesh();
        WritePoints();
        _mesh!.VerticesChanged();
    }

    // Rings along it, with one more at each end to close it.
    void MakeMesh()
    {
        var rings = _at.Length + 2;
        var uvs = new Vector2[rings * (Around + 1)];
        var triangles = new List<uint>();
        for (var r = 0; r < rings; r++)
            for (var k = 0; k <= Around; k++)
            {
                uvs[r * (Around + 1) + k] = new(k / (float)Around, Math.Clamp(r - 1, 0, _at.Length - 1) * _link / MathF.Max(Thickness * MathF.PI, 1e-4f));
                if (r == rings - 1 || k == Around) continue;
                var (a, b) = ((uint)(r * (Around + 1) + k), (uint)((r + 1) * (Around + 1) + k));
                triangles.AddRange([a, a + 1, b, b, a + 1, b + 1]);
            }
        _mesh = new Mesh("Rope", new Vector3[uvs.Length], new Vector3[uvs.Length], [.. triangles], uvs);
        WritePoints();
    }

    void WritePoints()
    {
        var (positions, normals) = _mesh!.Buffers;
        if (_drawn.Length != _at.Length) _drawn = new Vector3[_at.Length];
        for (var i = 0; i < _at.Length; i++) _drawn[i] = Vector3.Transform(_at[i], _toLocal);
        var scale = Entity is { } e ? e.Transform.WorldScale() : Vector3.One;
        var last = _at.Length - 1;
        var ahead = Direction(_at[1] - _at[0], -Vector3.UnitY);
        // A side that is carried along the rope without turning about it, so its pattern doesn't twist.
        var side = Vector3.Normalize(Vector3.Cross(ahead, MathF.Abs(ahead.Y) < .9f ? Vector3.UnitY : Vector3.UnitX));
        for (var i = 0; i <= last; i++)
        {
            var way = Direction(_at[Math.Min(i + 1, last)] - _at[Math.Max(i - 1, 0)], ahead);
            side = Direction(side - way * Vector3.Dot(side, way), side);
            var up = Vector3.Cross(way, side);
            ahead = way;
            for (var k = 0; k <= Around; k++)
            {
                var (sin, cos) = MathF.SinCos(k * MathF.Tau / Around);
                var outward = side * cos + up * sin;
                var v = (i + 1) * (Around + 1) + k;
                positions[v] = _drawn[i] + Vector3.TransformNormal(outward * (Thickness / 2), _toLocal);
                normals[v] = Direction(Vector3.TransformNormal(outward, _toLocal) * scale * scale, Vector3.UnitY);
                if (i == 0) (positions[k], normals[k]) = (_drawn[0], Direction(Vector3.TransformNormal(-way, _toLocal), Vector3.UnitY));
                if (i == last) (positions[v + Around + 1], normals[v + Around + 1]) = (_drawn[last], Direction(Vector3.TransformNormal(way, _toLocal), Vector3.UnitY));
            }
        }
    }

    static Vector3 Direction(Vector3 v, Vector3 otherwise) => v.LengthSquared() > 1e-14f ? Vector3.Normalize(v) : otherwise;
}

/// <summary>Sits at a place along a <see cref="Rope"/> and moves with it: a lamp on a string of lights, a flag on a line, a pulley's cage.</summary>
public sealed class OnRope : Component
{
    [JsonIgnore]
    public Entity? Rope
    {
        get => RopeId is { } id ? Entity?.Scene?.Find(id) : null;
        set => RopeId = value?.Id;
    }

    [Hide, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public Guid? RopeId { get; set; }

    /// <summary>0 at the rope's own object, 1 at its end.</summary>
    [Range(0, 1)] public float Along { get; set; } = 0.5f;

    /// <summary>How far under it, in metres.</summary>
    public float Below { get; set; }

    /// <summary>Turns to lie along the rope.</summary>
    public bool Turns { get; set; }

    internal static void UpdateAll(Scene scene)
    {
        foreach (var on in scene.Active<OnRope>().Where(o => o.Enabled).ToList()) on.Follow();
    }

    /// <summary>Puts it where it belongs now.</summary>
    public void Follow()
    {
        if (Entity is not { } entity || Rope?.Get<Rope>() is not { Enabled: true } rope || rope.At(Along) is not { } at) return;
        entity.Transform.SetWorldPosition(at.Place - Vector3.UnitY * Below);
        if (Turns && at.Way.LengthSquared() > 0) entity.Transform.Rotation = Quaternions.ToEuler(Quaternions.Look(at.Way));
    }
}
