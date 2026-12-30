using System.Numerics;
using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>Which part of a cloth stays where it is.</summary>
public enum ClothHold
{
    /// <summary>The whole top edge: a cape, a curtain, a banner.</summary>
    TopEdge,
    /// <summary>The two top corners: washing on a line.</summary>
    TopCorners,
    /// <summary>The left edge: a flag on its pole.</summary>
    LeftEdge,
    /// <summary>All four corners: an awning, a hammock.</summary>
    Corners,
    /// <summary>All round the edge: a tent's wall, a trampoline.</summary>
    AllRound,
    /// <summary>Only what <see cref="Cloth.HoldPoints"/> say. With none it falls.</summary>
    Points,
}

/// <summary>A ball inside which a cloth is held, in the object's own space.</summary>
public sealed class ClothHoldPoint
{
    public Vector3 Position { get; set; }
    public float Radius { get; set; } = 0.1f;
}

/// <summary>
/// Cloth: flags, capes, curtains, skirts, tablecloths. It hangs, folds, blows in the scene's wind and rests on colliders and the ground. It makes its own sheet (<see cref="Width"/> by <see cref="Height"/>, which can
/// be wrapped round and widened towards the bottom), or uses the model of the object's <see cref="MeshRenderer"/>, which draws it either way. To wear it, make it a child of a character with an <see cref="Animator"/>
/// and choose the <see cref="Bone"/> it hangs from. Moves while the game plays, and in the Scene view while selected.
/// </summary>
public sealed class Cloth : Component
{
    // ---------------------------------------------------------------- the cloth itself

    /// <summary>Use the MeshRenderer's model as the cloth, instead of a sheet.</summary>
    public bool UseModel { get; set; }

    /// <summary>The sheet's size, in metres. It hangs down from the object's own position, facing its back (+Z).</summary>
    public float Width { get; set; } = 1.5f;
    public float Height { get; set; } = 2;

    /// <summary>How wide the bottom is, compared with the top.</summary>
    public float BottomWidth { get; set; } = 1;

    /// <summary>How far round the sheet is wrapped, in degrees: 0 is flat, 90 goes over the shoulders, 360 is a skirt.</summary>
    public float Wrap { get; set; }

    /// <summary>The size of the sheet's squares, in metres: smaller makes finer folds and takes more time.</summary>
    public float Detail { get; set; } = 0.08f;

    /// <summary>How thick it is, in metres: how far it stays from what it touches.</summary>
    public float Thickness { get; set; } = 0.015f;

    // ---------------------------------------------------------------- what holds it

    public ClothHold Hold { get; set; } = ClothHold.TopEdge;

    /// <summary>More places that are held (from a script or the Inspector), in the object's own space.</summary>
    public List<ClothHoldPoint> HoldPoints { get; set; } = [];

    /// <summary>The bone of the character above this object that the held parts move with (empty: they move with the object).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Bone { get; set; }

    // ---------------------------------------------------------------- how it moves

    /// <summary>How heavy it is, in kilograms a square metre: 0.05 is silk, 0.25 cotton, 0.8 canvas or leather. The wind moves light cloth more.</summary>
    public float Weight { get; set; } = 0.25f;

    /// <summary>How much it resists being folded: 0 silk, 1 stiff canvas.</summary>
    public float Stiffness { get; set; } = 0.15f;

    /// <summary>How soon its movement dies away.</summary>
    public float Damping { get; set; } = 0.15f;

    public float Gravity { get; set; } = 1;

    /// <summary>How much of the scene's wind it feels.</summary>
    public float Wind { get; set; } = 1;

    /// <summary>How much it grips what it touches: 0 slides off, 1 stays.</summary>
    public float Friction { get; set; } = 0.4f;

    /// <summary>Stay outside the body of the character it is worn by.</summary>
    public bool TouchBody { get; set; } = true;

    /// <summary>Rest on the scene's box, sphere, capsule and cylinder colliders, and on terrain.</summary>
    public bool TouchScene { get; set; } = true;

    /// <summary>Farther from the camera than this, in metres, it stops moving (0: never).</summary>
    public float MoveDistance { get; set; } = 60;

    /// <summary>The most points a cloth may have (a model with more isn't simulated).</summary>
    public const int MostPoints = 6000;

    // ---------------------------------------------------------------- state

    struct Link { public int A, B; public float Length, Give; }

    int _signature;
    object? _source;
    Mesh? _mesh;
    int[] _pointOf = [];                          // the point each drawn vertex is at
    float[] _side = [];                           // which side of the sheet it is on (1 or -1)
    Vector3[] _rest = [];                         // each point in the object's own space, as made
    int[] _triangles = [];
    bool[] _held = [];
    float[] _room = [];                           // how near each piece of the body each point is by design
    int _bodyPieces;
    Link[] _links = [];
    (int Anchor, float Length)[] _tethers = [];
    Vector3[] _position = [], _before = [], _normal = [], _heldFrom = [], _heldTo = [], _push = [];
    (Vector3 Point, Vector3 Normal)[] _ground = [];
    readonly List<SoftShape> _shapes = [], _shapesBefore = [];
    Vector3 _origin, _at, _scale;
    float _time, _pointWeight = 1;
    bool _started, _grounded;
    string? _problem;

    /// <summary>What the Inspector says is wrong, or null.</summary>
    [JsonIgnore, Hide] public string? Problem { get { Prepare(); return _problem; } }

    /// <summary>How many points move.</summary>
    [JsonIgnore, Hide] public int PointCount { get { Prepare(); return _rest.Length; } }

    /// <summary>How many of them are held.</summary>
    [JsonIgnore, Hide] public int HeldCount { get { Prepare(); return _held.Count(h => h); } }

    /// <summary>The cloth as it hangs now, in the object's own space.</summary>
    [JsonIgnore, Hide] public Mesh Mesh { get { Prepare(); return _mesh!; } }

    /// <summary>Where the cloth is held now, in the world.</summary>
    [JsonIgnore, Hide]
    public IEnumerable<Vector3> HeldPoints
    {
        get
        {
            Prepare();
            var world = Entity?.Transform.WorldMatrix() ?? Matrix4x4.Identity;
            for (var i = 0; i < _rest.Length; i++) if (_held[i]) yield return _started ? _position[i] + _origin : Vector3.Transform(_rest[i], world);
        }
    }

    /// <summary>Puts the cloth back as it was made (after moving it somewhere else at once): it hangs again from there.</summary>
    public void Clear()
    {
        _started = false;
        if (_mesh is not null) WriteMesh(_rest);
    }

    /// <summary>Pushes the cloth within a ball, in metres a second (a blast, a hand going through it).</summary>
    public void Push(Vector3 center, float radius, Vector3 velocity)
    {
        for (var i = 0; i < _push.Length; i++)
            if (!_held[i] && Vector3.Distance(_position[i] + _origin, center) < radius) _push[i] += velocity;
    }

    // ---------------------------------------------------------------- making it

    /// <summary>A sheet's points, texture coordinates and triangles, hanging down from 0 and facing +Z.</summary>
    internal static (Vector3[] Points, Vector2[] UVs, uint[] Triangles) Sheet(float width, float height, float bottomWidth, float wrap, float detail)
    {
        (width, height) = (Math.Clamp(width, 0.02f, 100), Math.Clamp(height, 0.02f, 100));
        detail = MathF.Max(detail, MathF.Sqrt(width * MathF.Max(1, bottomWidth) * height / (MostPoints * 0.8f)));
        var columns = Math.Clamp((int)MathF.Round(width * (1 + MathF.Max(bottomWidth, 0)) / 2 / detail), 2, 400);
        var rows = Math.Clamp((int)MathF.Round(height / detail), 2, 400);
        wrap = float.DegreesToRadians(Math.Clamp(wrap, 0, 360));
        var points = new Vector3[(columns + 1) * (rows + 1)];
        var uvs = new Vector2[points.Length];
        for (var r = 0; r <= rows; r++)
            for (var c = 0; c <= columns; c++)
            {
                var (u, v) = ((float)c / columns, (float)r / rows);
                var across = width * float.Lerp(1, MathF.Max(bottomWidth, 0.01f), v);
                var radius = wrap > 0.01f ? across / wrap : 0;
                var top = wrap > 0.01f ? width / wrap : 0;
                var angle = (u - 0.5f) * wrap;
                points[r * (columns + 1) + c] = wrap > 0.01f
                    ? new Vector3(MathF.Sin(angle) * radius, -v * height, MathF.Cos(angle) * radius - top)
                    : new Vector3((u - 0.5f) * across, -v * height, 0);
                uvs[r * (columns + 1) + c] = new Vector2(u, v);
            }
        var triangles = new List<uint>();
        for (var r = 0; r < rows; r++)
            for (var c = 0; c < columns; c++)
            {
                uint a = (uint)(r * (columns + 1) + c), b = a + 1, d = a + (uint)columns + 1, e = d + 1;
                // (every other square is cut the other way, so it folds as easily to the left as to the right)
                if ((r + c) % 2 == 0) triangles.AddRange([a, d, b, b, d, e]);
                else triangles.AddRange([a, d, e, a, e, b]);
            }
        return (points, uvs, [.. triangles]);
    }

    int Signature(object? source)
    {
        var hash = new HashCode();
        hash.Add(UseModel); hash.Add(Width); hash.Add(Height); hash.Add(BottomWidth); hash.Add(Wrap); hash.Add(Detail); hash.Add(Hold); hash.Add(Bone);
        hash.Add(source is null ? 0 : System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(source));
        foreach (var p in HoldPoints) { hash.Add(p.Position); hash.Add(p.Radius); }
        return hash.ToHashCode();
    }

    Mesh? SourceMesh()
    {
        if (!UseModel || Entity?.Get<MeshRenderer>() is not { } renderer) return null;
        if (string.IsNullOrEmpty(renderer.Model) || Models.Load(renderer.Model) is not { } model) return Primitives.Get(renderer.Shape);
        return string.IsNullOrEmpty(renderer.ModelPart) ? model.Combined : model.Part(renderer.ModelPart)?.Mesh ?? model.Combined;
    }

    void Prepare()
    {
        var source = SourceMesh();
        var signature = Signature(source);
        if (_mesh is not null && signature == _signature && ReferenceEquals(source, _source)) return;
        (_signature, _source, _started, _problem) = (signature, source, false, null);

        Vector3[] points; Vector2[]? uvs; uint[] triangles;
        if (source is null) (points, uvs, triangles) = Sheet(Width, Height, BottomWidth, Wrap, Detail);
        else (points, uvs, triangles) = ([.. source.Positions], source.UVs is null ? null : [.. source.UVs], [.. source.Indices]);

        // Vertices at the same place are one point (a model has several along its texture's seams, and a skirt meets itself).
        var size = BoundingBox.FromPoints(points).Size.Length();
        var grain = MathF.Max(size * 1e-5f, 1e-6f);
        var found = new Dictionary<(long, long, long), int>();
        var rest = new List<Vector3>();
        var pointOf = new int[points.Length];
        for (var i = 0; i < points.Length; i++)
        {
            var key = ((long)MathF.Round(points[i].X / grain), (long)MathF.Round(points[i].Y / grain), (long)MathF.Round(points[i].Z / grain));
            if (!found.TryGetValue(key, out var p)) { found[key] = p = rest.Count; rest.Add(points[i]); }
            pointOf[i] = p;
        }
        if (rest.Count > MostPoints)
        {
            _problem = $"This model has {rest.Count:N0} points: cloth can have {MostPoints:N0}. Use a simpler model, or a sheet.";
            (rest, pointOf, triangles, points, uvs) = ([Vector3.Zero], [0], [0, 0, 0], [Vector3.Zero], null);
        }

        // Drawn from both sides: the back is a copy, facing the other way.
        var n = points.Length;
        _pointOf = [.. pointOf, .. pointOf];
        _side = [.. Enumerable.Repeat(1f, n), .. Enumerable.Repeat(-1f, n)];
        var both = new uint[triangles.Length * 2];
        for (var i = 0; i < triangles.Length; i += 3)
        {
            (both[i], both[i + 1], both[i + 2]) = (triangles[i], triangles[i + 1], triangles[i + 2]);
            (both[triangles.Length + i], both[triangles.Length + i + 1], both[triangles.Length + i + 2]) = (triangles[i] + (uint)n, triangles[i + 2] + (uint)n, triangles[i + 1] + (uint)n);
        }
        _rest = [.. rest];
        _triangles = [.. triangles.Select(i => pointOf[i])];
        _held = FindHeld(out var edges);
        (_position, _before, _normal, _heldFrom, _heldTo, _push) = (new Vector3[_rest.Length], new Vector3[_rest.Length], new Vector3[_rest.Length], new Vector3[_rest.Length], new Vector3[_rest.Length], new Vector3[_rest.Length]);
        _ground = new (Vector3, Vector3)[_rest.Length];
        _edges = edges;
        _mesh = new Mesh("Cloth", new Vector3[_pointOf.Length], new Vector3[_pointOf.Length], both, uvs is null ? null : [.. uvs, .. uvs]);
        WriteMesh(_rest);
    }

    Dictionary<(int, int), (int First, int Second, int Count)> _edges = [];

    bool[] FindHeld(out Dictionary<(int, int), (int First, int Second, int Count)> edges)
    {
        // Every edge, with the corners across it.
        edges = [];
        for (var t = 0; t < _triangles.Length; t += 3)
            for (var k = 0; k < 3; k++)
            {
                var (a, b, across) = (_triangles[t + k], _triangles[t + (k + 1) % 3], _triangles[t + (k + 2) % 3]);
                if (a == b) continue;
                var key = (Math.Min(a, b), Math.Max(a, b));
                edges[key] = edges.TryGetValue(key, out var e) ? (e.First, e.Count == 1 ? across : e.Second, e.Count + 1) : (across, -1, 1);
            }
        var held = new bool[_rest.Length];
        var bounds = BoundingBox.FromPoints(_rest);
        var size = bounds.Size;
        void Nearest(Func<Vector3, float> score) => held[Enumerable.Range(0, _rest.Length).MinBy(i => score(_rest[i]))] = true;
        void Edge(Func<Vector3, float> from) { for (var i = 0; i < held.Length; i++) held[i] |= from(_rest[i]) <= 0.02f; }
        // (A sheet lying flat has no top: its corners are found across its two long directions.)
        switch (Hold)
        {
            case ClothHold.TopEdge: Edge(p => (bounds.Max.Y - p.Y) / MathF.Max(size.Y, 1e-6f)); break;
            case ClothHold.LeftEdge: Edge(p => (p.X - bounds.Min.X) / MathF.Max(size.X, 1e-6f)); break;
            case ClothHold.TopCorners:
                Nearest(p => bounds.Max.Y - p.Y + (p.X - bounds.Min.X));
                Nearest(p => bounds.Max.Y - p.Y + (bounds.Max.X - p.X));
                break;
            case ClothHold.Corners:
            {
                var flat = size.Y < size.Z;
                foreach (var x in new[] { -1, 1 })
                    foreach (var o in new[] { -1, 1 }) Nearest(p => -x * p.X - o * (flat ? p.Z : p.Y));
                break;
            }
            case ClothHold.AllRound:
                foreach (var ((a, b), e) in edges) if (e.Count == 1) held[a] = held[b] = true;
                break;
        }
        foreach (var point in HoldPoints)
            for (var i = 0; i < held.Length; i++) held[i] |= Vector3.Distance(_rest[i], point.Position) <= point.Radius;
        return held;
    }

    // The lengths between points as made, at the object's size in the world: along the edges, and across each fold.
    void BuildLinks(Vector3 scale)
    {
        var links = new List<Link>(_edges.Count * 2);
        float Length(int a, int b) => Vector3.Distance(_rest[a] * scale, _rest[b] * scale);
        var bend = Math.Clamp(Stiffness, 0, 1);
        foreach (var ((a, b), e) in _edges)
        {
            if (!(_held[a] && _held[b])) links.Add(new Link { A = a, B = b, Length = Length(a, b) });
            if (e.Count == 2 && e.First != e.Second && !(_held[e.First] && _held[e.Second])) links.Add(new Link { A = e.First, B = e.Second, Length = Length(e.First, e.Second), Give = 1 });
        }
        // How far each point is from the nearest held one along the cloth: it can never be farther from it than that, which keeps a long cloth from stretching.
        var near = links.Where(l => l.Give == 0).SelectMany(l => new[] { (l.A, l.B, l.Length), (l.B, l.A, l.Length) }).ToLookup(l => l.Item1, l => (To: l.Item2, l.Length));
        _tethers = [.. Enumerable.Repeat((-1, float.MaxValue), _rest.Length)];
        var queue = new PriorityQueue<int, float>();
        for (var i = 0; i < _held.Length; i++) if (_held[i]) { _tethers[i] = (i, 0); queue.Enqueue(i, 0); }
        while (queue.TryDequeue(out var i, out var far))
        {
            if (far > _tethers[i].Length) continue;
            foreach (var (to, length) in near[i])
                if (far + length < _tethers[to].Length) { _tethers[to] = (_tethers[i].Anchor, far + length); queue.Enqueue(to, far + length); }
        }
        // Solved from the held parts outwards, so each step's correction runs the whole way down.
        _links = [.. links.OrderBy(l => MathF.Min(_tethers[l.A].Length, _tethers[l.B].Length))];
        var area = 0f;
        for (var t = 0; t < _triangles.Length; t += 3)
            area += Vector3.Cross((_rest[_triangles[t + 1]] - _rest[_triangles[t]]) * scale, (_rest[_triangles[t + 2]] - _rest[_triangles[t]]) * scale).Length() / 2;
        _pointWeight = MathF.Max(area * Math.Clamp(Weight, 0.01f, 20) / Math.Max(_rest.Length, 1), 1e-7f);
        _bend = bend;
        _weightUsed = Weight;
    }

    float _bend, _weightUsed;

    // ---------------------------------------------------------------- moving it

    /// <summary>The character it is worn by: the nearest object above with an Animator, when a bone is chosen.</summary>
    [JsonIgnore, Hide]
    public Animator? Wearer
    {
        get
        {
            for (var e = Entity?.Parent; e is not null; e = e.Parent) if (e.Get<Animator>() is { Enabled: true } animator) return animator;
            return null;
        }
    }

    /// <summary>
    /// Makes this a cape for a character: sizes it, puts its object (a child of the character) at the back of the shoulders and hangs it from the chest. False when the character's body can't be found from its bones' names.
    /// </summary>
    public bool FitAsCape(Entity character)
    {
        if (Entity is not { } entity || character.Get<MeshRenderer>() is not { Model.Length: > 0 } renderer || Models.Load(renderer.Model) is not { } model) return false;
        var rig = ModelRig.Of(model);
        var bones = HumanoidBones.Find(rig);
        if (SoftShapes.BodyOf(rig) is not { } body || bones.LeftUpperArm < 0 || bones.RightUpperArm < 0) return false;
        var pose = new ModelPose(rig);
        Vector3 left = pose.PositionOf(bones.LeftUpperArm), right = pose.PositionOf(bones.RightUpperArm);
        var top = bones.Neck >= 0 ? pose.PositionOf(bones.Neck) : (left + right) / 2;
        var size = body.Size;
        (Hold, UseModel, Bone) = (ClothHold.TopEdge, false, rig.Names[bones.Chest >= 0 ? bones.Chest : bones.Spine >= 0 ? bones.Spine : bones.Hips]);
        (Width, BottomWidth, Wrap, Detail) = (Vector3.Distance(left, right) * 1.15f, 1.9f, 70, MathF.Max(0.05f * size, 0.01f));
        Height = MathF.Max(Vector3.Dot(top, body.Up) * 0.82f, 0.2f * size);
        (Thickness, Weight, Wind) = (0.02f * size, 0.45f, 0.6f);
        // Its back (+Z) is the character's.
        var x = Vector3.Normalize(Vector3.Cross(body.Up, -body.Forward));
        var turn = Quaternion.CreateFromRotationMatrix(new Matrix4x4(x.X, x.Y, x.Z, 0, body.Up.X, body.Up.Y, body.Up.Z, 0, -body.Forward.X, -body.Forward.Y, -body.Forward.Z, 0, 0, 0, 0, 1));
        var world = character.Transform.WorldMatrix();
        entity.Transform.SetWorldPosition(Vector3.Transform(top - body.Up * 0.03f * size - body.Forward * 0.165f * size, world));
        entity.Transform.SetWorldRotation(Quaternion.Normalize(SoftShapes.RotationOf(world) * turn));
        return true;
    }

    /// <summary>Every cloth in the scene takes a step, after everything it hangs from has moved.</summary>
    internal static void UpdateAll(Scene scene, float seconds)
    {
        List<Cloth>? all = null;
        foreach (var entity in scene.All())
            if (entity.Get<Cloth>() is { Enabled: true } cloth && entity.IsActiveInHierarchy()) (all ??= []).Add(cloth);
        if (all is null) return;
        Step(all, Camera.MainIn(scene)?.Entity?.Transform.WorldPosition(), seconds);
    }

    /// <summary>Moves these cloths on: what they hang from and touch is read first, then they are worked out side by side.</summary>
    public static void Step(IReadOnlyList<Cloth> cloths, Vector3? eye, float seconds)
    {
        var moving = cloths.Where(c => c.Gather(eye)).ToList();
        if (moving.Count == 1) moving[0].Simulate(seconds);
        else Parallel.ForEach(moving, c => c.Simulate(seconds));
        foreach (var c in moving) c._mesh!.VerticesChanged();
    }

    bool _fresh;

    // On the main thread: where the held points are now, and what is near.
    bool Gather(Vector3? eye)
    {
        Prepare();
        if (Entity is not { Scene: { } scene } entity || _rest.Length < 3) return false;
        var world = entity.Transform.WorldMatrix();
        var at = world.Translation;
        if (MoveDistance > 0 && eye is { } from && Vector3.Distance(from, at) > MoveDistance) { _started = false; return false; }
        if (!Matrix4x4.Invert(world, out _)) return false;
        var scale = entity.Transform.WorldScale();
        _fresh = !_started;
        if (_fresh || Vector3.Distance(scale, _scale) > 1e-3f * scale.Length() || _bend != Math.Clamp(Stiffness, 0, 1) || _weightUsed != Weight)
        {
            _scale = scale;
            BuildLinks(scale);
        }
        if (_fresh) (_origin, _at) = (at, at);
        else if (Vector3.Distance(at, _origin) > 64) MoveOrigin(at);

        // The held points go with the object, or with the bone they hang from.
        var hang = world;
        var wearer = Wearer;
        ModelRig? rig = null;
        Matrix4x4[]? pose = null;
        var body = wearer?.Entity!.Transform.WorldMatrix() ?? Matrix4x4.Identity;
        if (wearer?.Model is { } model)
        {
            rig = ModelRig.Of(model);
            pose = (Matrix4x4[])(wearer.Pose ?? new ModelPose(rig)).World().Clone();
        }
        if (pose is not null && !string.IsNullOrEmpty(Bone) && rig!.IndexOf(Bone) is >= 0 and var bone)
        {
            var bind = new ModelPose(rig).World()[bone];
            if (Matrix4x4.Invert(body, out var unbody) && Matrix4x4.Invert(bind, out var unbind)) hang = world * unbody * unbind * pose[bone] * body;
        }
        for (var i = 0; i < _rest.Length; i++)
        {
            if (!_held[i] && !_fresh) continue;
            var p = Vector3.Transform(_rest[i], hang) - _origin;
            _heldFrom[i] = _fresh ? p : _heldTo[i];
            _heldTo[i] = p;
            if (_fresh) { _position[i] = _before[i] = p; _push[i] = Vector3.Zero; }
        }

        // A jump carries it along instead of dragging it behind.
        var moved = at - _at;
        _at = at;
        if (!_fresh && moved.Length() > SpringBones.Teleport)
            for (var i = 0; i < _position.Length; i++) { _position[i] += moved; _before[i] += moved; _heldFrom[i] = _heldTo[i]; }

        _shapesBefore.Clear();
        _shapesBefore.AddRange(_shapes);
        _shapes.Clear();
        if (TouchBody && pose is not null) SoftShapes.AddBody(_shapes, rig!, pose, body, _origin);
        _bodyPieces = _shapes.Count;
        var (min, max) = (_position[0], _position[0]);
        foreach (var p in _position) (min, max) = (Vector3.Min(min, p), Vector3.Max(max, p));
        var middle = (min + max) / 2 + _origin;
        var reach = Vector3.Distance(min, max) / 2 + 0.6f;
        if (TouchScene) SoftShapes.AddScene(_shapes, scene, middle, reach, _origin, wearer?.Entity ?? Entity);
        if (_fresh || _shapesBefore.Count < _bodyPieces) { _shapesBefore.Clear(); _shapesBefore.AddRange(_shapes); }
        if (_fresh)
        {
            // Where it is made to lie close to the body (a collar), it may stay as close.
            _room = new float[_rest.Length * _bodyPieces];
            for (var i = 0; i < _rest.Length; i++)
                for (var k = 0; k < _bodyPieces; k++) _room[i * _bodyPieces + k] = _shapes[k].Distance(_position[i], out _);
        }

        _grounded = false;
        if (TouchScene)
            foreach (var land in scene.Active<Terrain>())
            {
                if (!land.Enabled || !float.IsFinite(land.HeightAt(middle)) || land.HeightAt(middle) < min.Y + _origin.Y - 2) continue;
                _grounded = true;
                for (var i = 0; i < _position.Length; i++)
                {
                    var p = _position[i] + _origin;
                    _ground[i] = (new Vector3(p.X, land.HeightAt(p), p.Z) - _origin, land.NormalAt(p));
                }
                break;
            }
        _started = true;
        _environment = scene.Environment;
        _gravity = SoftShapes.GravityOf(Entity?.Scene);
        _toLocal = Matrix4x4.CreateTranslation(_origin) * (Matrix4x4.Invert(world, out var back) ? back : Matrix4x4.Identity);
        return true;
    }

    EnvironmentSettings? _environment;
    Matrix4x4 _toLocal;

    void MoveOrigin(Vector3 to)
    {
        var by = _origin - to;
        _origin = to;
        for (var i = 0; i < _position.Length; i++) { _position[i] += by; _before[i] += by; _heldTo[i] += by; }
        for (var i = 0; i < _shapes.Count; i++) _shapes[i] = _shapes[i] with { A = _shapes[i].A + by, B = _shapes[i].B + by };
    }

    // Off the main thread: touches nothing but this cloth's own numbers.
    void Simulate(float seconds)
    {
        // Hangs already when it is first seen, instead of dropping into place.
        if (_fresh) for (var i = 0; i < 90; i++) SmallStep(1 / 90f, 1, settling: true);
        if (seconds > 0)
        {
            seconds = MathF.Min(seconds, 0.05f);
            var steps = Math.Clamp((int)MathF.Ceiling(seconds * 300), 1, 15);
            for (var s = 1; s <= steps; s++) SmallStep(seconds / steps, (float)s / steps, settling: false);
        }
        for (var i = 0; i < _position.Length; i++) _normal[i] = Vector3.Transform(_position[i], _toLocal);   // (borrowed: the points in the object's own space)
        Array.Copy(_normal, _heldFrom, _normal.Length);
        WritePoints(_heldFrom);
    }

    void SmallStep(float h, float t, bool settling)
    {
        _time += h;
        var gravity = _gravity * Gravity;
        var keep = MathF.Exp(-h * (settling ? 4 : 0.2f + Math.Max(Damping, 0) * 6));
        Forces(h, settling);
        for (var i = 0; i < _position.Length; i++)
        {
            if (_held[i])
            {
                _before[i] = _position[i];
                _position[i] = Vector3.Lerp(_heldFrom[i], _heldTo[i], t);
                continue;
            }
            var velocity = (_position[i] - _before[i]) / _lastStep * keep + (gravity + _force[i]) * h + _push[i];
            _push[i] = Vector3.Zero;
            var speed = velocity.Length();
            if (speed > 40) velocity *= 40 / speed;
            _before[i] = _position[i];
            _position[i] += velocity * h;
        }
        _lastStep = h;

        // Many small steps with one pass each follow a cloth more closely than a few big steps with many passes. The fold links give: the softer the cloth, the more.
        var softness = _pointWeight / (MathF.Pow(10, float.Lerp(-1, 3, _bend)) * h * h);   // (from 0.1 to 1,000 newtons a metre)
        foreach (var link in _links)
        {
            ref var a = ref _position[link.A];
            ref var b = ref _position[link.B];
            var (wa, wb) = (_held[link.A] ? 0f : 1f, _held[link.B] ? 0f : 1f);
            var way = b - a;
            var d = way.Length();
            if (d < 1e-9f) continue;
            if (link.Give > 0 && d >= link.Length) continue;            // (a fold link only pushes: the edges do the pulling)
            var fix = way * ((d - link.Length) / d / (wa + wb + link.Give * softness));
            a += fix * wa;
            b -= fix * wb;
        }
        for (var i = 0; i < _tethers.Length; i++)
        {
            if (_held[i] || _tethers[i].Anchor < 0) continue;
            var anchor = _position[_tethers[i].Anchor];
            var way = _position[i] - anchor;
            var d = way.Length();
            if (d > _tethers[i].Length) _position[i] = anchor + way * (_tethers[i].Length / d);
        }
        Touch(t);
        for (var i = 0; i < _position.Length; i++)
            if (!float.IsFinite(_position[i].X + _position[i].Y + _position[i].Z)) _position[i] = _before[i] = _tethers[i].Anchor >= 0 ? _heldTo[_tethers[i].Anchor] : Vector3.Zero;
    }

    float _lastStep = 1 / 300f;
    Vector3[] _force = [];
    bool[] _near = [];
    Vector3 _gravity;

    // The air against each triangle: hard when it faces the wind, hardly at all edge on, which is what makes a flag wave.
    void Forces(float h, bool settling)
    {
        if (_force.Length != _position.Length) _force = new Vector3[_position.Length];
        Array.Clear(_force);
        if (Wind <= 0 || _environment is null) return;
        var most = 0.4f / h;
        for (var t = 0; t < _triangles.Length; t += 3)
        {
            var (a, b, c) = (_triangles[t], _triangles[t + 1], _triangles[t + 2]);
            var middle = (_position[a] + _position[b] + _position[c]) / 3;
            var velocity = (_position[a] + _position[b] + _position[c] - _before[a] - _before[b] - _before[c]) / (3 * _lastStep);
            var air = SoftShapes.WindAt(_environment, middle + _origin, _time) * (Wind * (settling ? 0.5f : 1)) - velocity;
            var cross = Vector3.Cross(_position[b] - _position[a], _position[c] - _position[a]);
            var twice = cross.Length();
            if (twice < 1e-12f) continue;
            var normal = cross / twice;
            var facing = Vector3.Dot(air, normal);
            var press = normal * (facing * MathF.Abs(facing)) + (air - normal * facing) * (air.Length() * 0.05f);
            var push = press * (0.6f * twice / 2 / 3 / _pointWeight);
            var size = push.Length();
            var limit = most * MathF.Max(air.Length(), 0.01f);
            if (size > limit) push *= limit / size;
            _force[a] += push; _force[b] += push; _force[c] += push;
        }
    }

    void Touch(float t)
    {
        var grip = Math.Clamp(Friction, 0, 1);
        var apart = MathF.Max(Thickness, 0.001f);
        if (_near.Length != _position.Length) _near = new bool[_position.Length];
        for (var k = 0; k < _shapes.Count; k++)
        {
            var shape = k < _bodyPieces && k < _shapesBefore.Count ? SoftShape.Between(_shapesBefore[k], _shapes[k], t) : _shapes[k];
            var (middle, radius) = shape.Around();
            var any = false;
            for (var i = 0; i < _position.Length; i++)
            {
                if (_held[i] || Vector3.DistanceSquared(_position[i], middle) > (radius + apart) * (radius + apart)) { _near[i] = false; continue; }
                var room = k < _bodyPieces ? MathF.Min(apart, _room[i * _bodyPieces + k]) : apart;
                var distance = shape.Distance(_position[i], out var normal);
                any |= _near[i] = distance < room * 1.5f;
                if (distance < room) Out(i, normal, room - distance, grip);
            }
            if (!any) continue;
            // Between two points as well, or a table's edge would show through.
            foreach (var link in _links)
            {
                if (link.Give > 0 || !_near[link.A] && !_near[link.B]) continue;
                var room = k < _bodyPieces ? MathF.Min(apart, MathF.Min(_room[link.A * _bodyPieces + k], _room[link.B * _bodyPieces + k])) : apart;
                var distance = shape.Distance((_position[link.A] + _position[link.B]) / 2, out var normal);
                if (distance >= room) continue;
                if (!_held[link.A]) Out(link.A, normal, room - distance, grip);
                if (!_held[link.B]) Out(link.B, normal, room - distance, grip);
            }
        }
        if (!_grounded) return;
        for (var i = 0; i < _position.Length; i++)
        {
            if (_held[i]) continue;
            var distance = Vector3.Dot(_position[i] - _ground[i].Point, _ground[i].Normal);
            if (distance < apart) Out(i, _ground[i].Normal, apart - distance, grip);
        }
    }

    void Out(int i, Vector3 normal, float by, float grip)
    {
        _position[i] += normal * by;
        // It slides along the surface less the harder it is pressed on, and doesn't bounce.
        var moved = _position[i] - _before[i];
        var slid = moved - normal * Vector3.Dot(moved, normal);
        var length = slid.Length();
        if (length > 1e-9f)
        {
            var caught = slid * MathF.Min(1, grip * 1.5f * by / length);
            _position[i] -= caught;
            slid -= caught;
        }
        _before[i] = _position[i] - slid;
    }

    // ---------------------------------------------------------------- drawing it

    void WriteMesh(Vector3[] points)
    {
        WritePoints(points);
        _mesh!.VerticesChanged();
    }

    void WritePoints(Vector3[] points)
    {
        Array.Clear(_normal);
        for (var t = 0; t < _triangles.Length; t += 3)
        {
            var (a, b, c) = (_triangles[t], _triangles[t + 1], _triangles[t + 2]);
            var cross = Vector3.Cross(points[b] - points[a], points[c] - points[a]);
            _normal[a] += cross; _normal[b] += cross; _normal[c] += cross;
        }
        for (var i = 0; i < _normal.Length; i++) _normal[i] = _normal[i].LengthSquared() > 1e-20f ? Vector3.Normalize(_normal[i]) : Vector3.UnitZ;
        var (positions, normals) = _mesh!.Buffers;
        var half = Math.Clamp(Thickness, 0.001f, 0.05f) * 0.2f;
        for (var v = 0; v < _pointOf.Length; v++)
        {
            var p = _pointOf[v];
            normals[v] = _normal[p] * _side[v];
            positions[v] = points[p] + normals[v] * half;
        }
    }
}
