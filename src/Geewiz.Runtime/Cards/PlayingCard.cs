using System.Numerics;
using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>One card in a game: what kind it is, and what has changed on this one alone (cheaper this turn, stronger this fight).</summary>
public sealed class CardCopy(CardInfo info)
{
    public CardInfo Info { get; set; } = info;
    public int CostChange { get; set; }

    /// <summary>Values its text shows in place of its kind's own: <c>card.Values["Damage"] = "9"</c>.</summary>
    public Dictionary<string, string> Values { get; } = new(StringComparer.OrdinalIgnoreCase);
    public int Cost => Math.Max(0, Info.Cost + CostChange);
    public string Text => CardFaces.Fill(Info, Values);
}

public enum CardFlipStyle
{
    /// <summary>Sideways, like a page.</summary>
    Turn,
    /// <summary>End over end.</summary>
    Tumble,
    /// <summary>Sideways, rolling a little as it goes.</summary>
    Twirl,
    /// <summary>Thrown up, spinning end over end.</summary>
    Toss,
}

/// <summary>
/// A card with two sides, drawn by the Mesh Renderer beside it with the <b>Card</b> shader. It stands up facing +Z (turn it by -90 about X to lay it on a table).
/// Turning it over moves only its picture, so a hand, a tween or a script can move the object at the same time.
/// <code>
/// card.Flip();                    // over, whichever way up it is
/// card.FaceUp = true;             // over only if it's face down
/// card.ChangeTo(better);          // spins right round and comes back as another card
/// </code>
/// Scripts on it hear <c>OnFlipped()</c>.
/// </summary>
public sealed class PlayingCard : Component, IVisualPose
{
    /// <summary>What is written on it.</summary>
    public CardInfo? Info
    {
        get => _copy?.Info ?? _info;
        set { if (value == Info) return; _info = value; _copy = null; }
    }

    /// <summary>Its size, back and layout. Empty: the plain one.</summary>
    public CardDesign? Design { get; set; }

    /// <summary>Which side shows. Changing it while the game runs turns the card over.</summary>
    public bool FaceUp { get; set; } = true;

    [Header("Turning Over")] public CardFlipStyle FlipStyle { get; set; } = CardFlipStyle.Turn;
    [Range(.05f, 3)] public float FlipSeconds { get; set; } = .45f;

    /// <summary>How high it rises as it turns: 1 just clears the table it lies on.</summary>
    [Range(0, 5)] public float FlipLift { get; set; } = 1.1f;

    /// <summary>How far it swings past flat before it settles.</summary>
    [Range(0, 1)] public float FlipBounce { get; set; } = .25f;

    /// <summary>Whole turns added to each flip.</summary>
    [Range(0, 5)] public int ExtraSpins { get; set; }
    public bool OtherWay { get; set; }
    [SoundFile] public string FlipSound { get; set; } = "";

    /// <summary>Lights its rim, such as when it can be played.</summary>
    [Header("Look")] [ColorWheel(alpha: false)] public Vector4 GlowColor { get; set; } = new(.35f, .82f, 1, 1);
    [Range(0, 10)] public float Glow { get; set; }

    /// <summary>Takes its colour out.</summary>
    [Range(0, 1)] public float Grey { get; set; }

    /// <summary>Burnt away: 0 all there, 1 all gone.</summary>
    [Range(0, 1)] public float Burnt { get; set; }

    [JsonIgnore, Hide] public Action<PlayingCard>? Flipped { get; set; }

    /// <summary>This very card, with what has changed on it.</summary>
    [JsonIgnore, Hide]
    public CardCopy? Copy
    {
        get => _copy ??= _info is { } i ? new CardCopy(i) : null;
        set => _copy = value;
    }

    [JsonIgnore, Hide] public int Cost => _copy?.Cost ?? _info?.Cost ?? 0;
    [JsonIgnore, Hide] public bool IsFlipping => _flip >= 0;

    /// <summary>It is on its way somewhere.</summary>
    [JsonIgnore, Hide] public bool IsMoving => _goal is not null;

    /// <summary>The hand it is in.</summary>
    [JsonIgnore, Hide] public CardHand? Hand { get; internal set; }

    CardInfo? _info;
    CardCopy? _copy;
    bool? _side;                                    // the side that shows, once the game runs
    float _flip = -1, _wait;                        // seconds into the turn, or below 0
    int _halves = 1;
    CardInfo? _next;
    float _burnSpeed, _flash;
    Action? _burnt;
    Vector2 _lean, _leanSpeed;
    internal Vector2 LeanTo;                        // degrees the hand asks it to lean by
    (Vector3 Place, Quaternion Turn, Vector3 Size, float Quick, Action? Done)? _goal;
    float _goalWait;
    Vector3 _speed;

    CardDesign Drawn => Design ?? CardDesign.Standard;

    /// <summary>Becomes the better version of itself, for as long as it lasts (for good: <see cref="KeptDecks.Upgrade"/>). False: there is none.</summary>
    public bool Upgrade()
    {
        if (Info?.Upgraded is not { } better) return false;
        ChangeTo(better);
        return true;
    }

    // ---------------------------------------------------------------- turning over

    public void Flip(float delay = 0) { FaceUp = !FaceUp; _wait = MathF.Max(delay, 0); }

    /// <summary>Turns a side up, after a while. Nothing if it already is.</summary>
    public void Show(bool faceUp, float delay = 0) { if (FaceUp != faceUp) Flip(delay); }

    /// <summary>Spins right round and comes back as another card: an upgrade, a transformation.</summary>
    public void ChangeTo(CardInfo info, float delay = 0)
    {
        if (_side is null || !FaceUp) { Info = info; return; }
        if (_next is not null && _flip >= 0) { _next = info; return; }
        (_next, _wait) = (info, MathF.Max(delay, 0));
    }

    [JsonIgnore, Hide]
    public Matrix4x4? Pose
    {
        get
        {
            var up = _side ?? FaceUp;
            if (_flip < 0 && up && _lean.LengthSquared() < 1e-6f) return null;
            var t = _flip < 0 ? 0 : Math.Clamp(_flip / Seconds, 0, 1);
            var eased = t * t * (3 - 2 * t);
            if (FlipBounce > 0) eased += FlipBounce * .28f * MathF.Sin(MathF.PI * 2 * t) * -t * t;     // past flat, and back
            var whole = _halves + 2 * ExtraSpins + (FlipStyle == CardFlipStyle.Toss ? 2 : 0);
            var angle = (up ? 0 : MathF.PI) + (OtherWay ? -1 : 1) * MathF.PI * whole * eased;
            var over = FlipStyle is CardFlipStyle.Tumble or CardFlipStyle.Toss;
            var roll = FlipStyle == CardFlipStyle.Twirl ? .45f * MathF.Sin(MathF.PI * t) : 0;
            var turn = Matrix4x4.CreateRotationZ(roll) * (over ? Matrix4x4.CreateRotationX(angle) : Matrix4x4.CreateRotationY(angle));
            var clear = (over ? Drawn.Height : Drawn.Width * MathF.Cos(roll) + Drawn.Height * MathF.Sin(roll)) / 2 * MathF.Abs(Entity?.Transform.Scale.X ?? 1);
            var rise = FlipLift * clear * (FlipStyle == CardFlipStyle.Toss ? 2.5f : 1) * (whole == 1 ? MathF.Max(MathF.Abs(MathF.Sin(angle)), MathF.Sin(MathF.PI * t)) : MathF.Min(1, 3 * MathF.Sin(MathF.PI * t)));
            if (_flip < 0) rise = 0;
            return turn * Matrix4x4.CreateRotationX(_lean.Y * MathF.PI / 180) * Matrix4x4.CreateRotationY(_lean.X * MathF.PI / 180) * Matrix4x4.CreateTranslation(0, 0, rise);
        }
    }

    float Seconds => MathF.Max(FlipSeconds, .02f) * (_halves > 1 ? 1.6f : 1);

    // ---------------------------------------------------------------- moving, burning

    /// <summary>Goes to a place beside its parent and stays there. <paramref name="quick"/> is about how many seconds it takes.</summary>
    public void GoTo(Vector3 place, Quaternion turn, Vector3? size = null, float quick = .18f, float delay = 0, Action? then = null)
    {
        (_goal, _goalWait) = ((place, turn, size ?? Entity!.Transform.Scale, MathF.Max(quick, .001f), then), delay);
    }

    /// <summary>Goes to a place in the world.</summary>
    public void GoToWorld(Vector3 place, Quaternion turn, float quick = .18f, Action? then = null)
    {
        if (Entity is not { } e) return;
        if (e.Parent is { } p) (place, turn) = (p.Transform.InverseTransformPoint(place), Quaternion.Normalize(Quaternion.Inverse(p.Transform.WorldRotation()) * turn));
        GoTo(place, turn, null, quick, 0, then);
    }

    public void Stop() => (_goal, _speed) = (null, default);

    /// <summary>Burns it away, then removes it.</summary>
    public void Burn(float seconds = .8f, Action? then = null) => (_burnSpeed, _burnt) = (1 / MathF.Max(seconds, .01f), then);

    /// <summary>Turns it white for a moment.</summary>
    public void Flash(float strength = 1) => _flash = strength;

    internal void Tick(float dt)
    {
        _side ??= FaceUp;
        if (dt > 0)
        {
            if (_flip < 0 && (_side != FaceUp || _next is not null))
            {
                if ((_wait -= dt) < 0)
                {
                    (_flip, _halves) = (0, _side != FaceUp ? 1 : 2);
                    if (FlipSound.Length > 0) Audio.PlayOneShot(FlipSound, Entity?.Transform.WorldPosition());
                }
            }
            else if (_flip >= 0)
            {
                _flip += dt;
                if (_next is { } next && (_halves == 1 || _flip > Seconds / 2)) (Info, _next) = (next, null);
                if (_flip >= Seconds)
                {
                    (_flip, _wait) = (-1, 0);
                    if (_halves == 1) _side = !_side;
                    if (Entity is { } e)
                    {
                        try { Flipped?.Invoke(this); } catch (Exception x) { Core.Log.Error($"A script's card handler threw: {x}"); }
                        ScriptRunner.Send(e, "OnFlipped");
                    }
                }
            }
            // The lean follows like a weight on a spring; in small steps, so a slow frame doesn't throw it about.
            for (var left = MathF.Min(dt, .1f); left > 0; left -= .01f)
            {
                var h = MathF.Min(left, .01f);
                _leanSpeed += ((LeanTo - _lean) * 220 - _leanSpeed * 20) * h;
                _lean += _leanSpeed * h;
            }
            _flash = MathF.Max(0, _flash - dt * 3);
            if (_burnSpeed > 0 && (Burnt = MathF.Min(1, Burnt + _burnSpeed * dt)) >= 1)
            {
                (_burnSpeed, var then, _burnt) = (0, _burnt, null);
                then?.Invoke();
                if (Entity is { } e) ScriptRunner.QueueDestroy(e);
            }
            Move(dt);
        }
        Dress();
    }

    void Move(float dt)
    {
        if (_goal is not { } goal || Entity is not { } entity || (_goalWait -= dt) > 0) return;
        var t = entity.Transform;
        // Critically damped: quick, never past the place, the same at any frame rate.
        var w = 4.2f / goal.Quick;
        var (off, fade) = (t.Position - goal.Place, MathF.Exp(-w * dt));
        var carry = _speed + w * off;
        t.Position = goal.Place + (off + carry * dt) * fade;
        _speed = (_speed - w * carry * dt) * fade;
        var now = t.RotationQuaternion();
        var turned = Quaternions.Slerp(now, goal.Turn, 1 - MathF.Exp(-w * .55f * dt));
        t.Rotation = Transform.ToEulerDegrees(turned);
        t.Scale = Vector3.Lerp(t.Scale, goal.Size, 1 - MathF.Exp(-w * .55f * dt));
        var near = .002f * MathF.Max(.05f, MathF.Abs(goal.Size.X));
        if ((t.Position - goal.Place).Length() > near || Quaternions.Angle(turned, goal.Turn) > .3f || (t.Scale - goal.Size).Length() > near) return;
        (t.Position, t.Rotation, t.Scale) = (goal.Place, Transform.ToEulerDegrees(goal.Turn), goal.Size);
        (_goal, _speed) = (null, default);
        goal.Done?.Invoke();
    }

    // ---------------------------------------------------------------- drawing

    [JsonIgnore, Hide]
    public Mesh Mesh
    {
        get
        {
            if (_side is null) Dress();        // in the editor nothing ticks it
            return CardMeshes.Get(Drawn, 1, 0);
        }
    }

    internal void Dress()
    {
        if (Entity?.Get<MeshRenderer>() is not { Shader: "Card" } r) return;
        var info = Info ?? Blank;
        Dress(r, Drawn, info, Cost, _copy?.Text ?? CardFaces.Fill(info));
        Number(r, "Glow", GlowColor.X, GlowColor.Y, GlowColor.Z, 1);
        Number(r, "GlowStrength", Glow);
        Number(r, "Grey", Grey);
        Number(r, "Flash", _flash);
        Number(r, "Amount", Burnt);
    }

    static readonly CardInfo Blank = new() { Title = "", Cost = 0, Color = new(.4f, .4f, .45f, 1) };

    internal static void Dress(MeshRenderer r, CardDesign design, CardInfo? info, int cost, string text)
    {
        if (info is not null)
        {
            Picture(r, "Front", CardFaces.Front(info, design, cost, text));
            Picture(r, "Picture", CardFaces.Picture(info));
            Number(r, "Foil", design.FoilOf(info.Rarity));
        }
        Picture(r, "Back", CardFaces.Back(design));
        var w = CardFaces.Window(design);
        Number(r, "Window", w.X, w.Y, w.Z, w.W);
        Number(r, "PictureDepth", design.PictureDepth);
        Number(r, "Aspect", design.Height / MathF.Max(design.Width, .001f));
        Number(r, "Smoothness", design.Smoothness);
        Number(r, "EdgeColor", design.EdgeColor.X, design.EdgeColor.Y, design.EdgeColor.Z, 1);
    }

    static void Picture(MeshRenderer r, string name, string image) { if (!r.Textures.TryGetValue(name, out var was) || was != image) r.Textures[name] = image; }

    static void Number(MeshRenderer r, string name, params ReadOnlySpan<float> to)
    {
        if (r.Properties.TryGetValue(name, out var was) && to.SequenceEqual(was)) return;
        r.Properties[name] = to.ToArray();
    }

    /// <summary>Makes a card in the scene: the prefab's object, or a plain one.</summary>
    internal static PlayingCard Create(Scene scene, Entity? parent, CardCopy copy, CardDesign? design, string prefab)
    {
        var entity = prefab.Length > 0 ? Prefabs.Instantiate(prefab) : null;
        entity ??= new Entity();
        entity.Name = copy.Info.Title;
        if (entity.Get<MeshRenderer>() is null) entity.Add(new MeshRenderer { Shader = "Card" });
        var card = entity.Get<PlayingCard>() ?? (PlayingCard)entity.Add(new PlayingCard());
        card.Copy = copy;
        if (design is not null) card.Design = design;
        scene.Attach(entity, parent);
        return card;
    }

    /// <summary>Puts it under another object, where it is in the world.</summary>
    internal void MoveUnder(Entity? parent)
    {
        if (Entity is not { Scene: { } scene } e || e.Parent == parent) return;
        var (at, turn, size) = (e.Transform.WorldPosition(), e.Transform.WorldRotation(), e.Transform.WorldScale());
        scene.Detach(e);
        scene.Attach(e, parent);
        e.Transform.SetWorldPosition(at);
        e.Transform.SetWorldRotation(turn);
        var outer = parent?.Transform.WorldScale() ?? Vector3.One;
        e.Transform.Scale = size / Vector3.Max(Vector3.Abs(outer), new(1e-4f));
        Stop();
    }

    /// <summary>How far along a ray its flat shape is, or null.</summary>
    internal float? HitBy(Ray ray)
    {
        if (Entity is not { } e || Burnt > .5f) return null;
        return HitBy(ray, e.Transform.WorldMatrix(), new(Drawn.Width / 2, Drawn.Height / 2));
    }

    internal static float? HitBy(Ray ray, Matrix4x4 world, Vector2 half)
    {
        if (!Matrix4x4.Invert(world, out var back)) return null;
        Vector3 from = Vector3.Transform(ray.Origin, back), way = Vector3.TransformNormal(ray.Direction, back);
        if (MathF.Abs(way.Z) < 1e-7f) return null;
        var t = -from.Z / way.Z;
        var at = from + way * t;
        return t > 0 && MathF.Abs(at.X) <= half.X && MathF.Abs(at.Y) <= half.Y ? t : null;
    }

    [JsonIgnore, Hide] public Vector2 Size => new(Drawn.Width, Drawn.Height);
}

/// <summary>The shapes of cards and of stacks of them, shared by all that look alike.</summary>
static class CardMeshes
{
    static readonly Dictionary<(float, float, float, float, int, float), Mesh> Known = [];

    /// <summary>One card in the middle of its thickness, or <paramref name="count"/> of them standing on z = 0, each turned a little (<paramref name="mess"/> degrees at most).</summary>
    public static Mesh Get(CardDesign design, int count, float mess)
    {
        var key = (design.Width, design.Height, design.Corner, design.Thickness, count, mess);
        lock (Known)
        {
            if (Known.TryGetValue(key, out var mesh)) return mesh;
            if (Known.Count > 600) Known.Clear();
            var build = new MeshBuilder();
            float w = MathF.Max(design.Width, .001f), h = MathF.Max(design.Height, .001f), thick = MathF.Max(design.Thickness, .0002f), corner = Math.Clamp(design.Corner, 0, MathF.Min(w, h) * .499f);
            if (count == 1 && mess == 0) Slab(-thick / 2, thick / 2, 0, default);
            else if (mess <= 0) Slab(0, thick * count, 0, default);
            else
            {
                var pieces = Math.Min(count, 60);
                for (var i = 0; i < pieces; i++)
                {
                    var random = new Random(i * 7919 + 13);
                    Slab(thick * count * i / pieces, thick * count * (i + 1) / pieces, (random.NextSingle() * 2 - 1) * mess * MathF.PI / 180, new Vector2(random.NextSingle() - .5f, random.NextSingle() - .5f) * mess * .004f * w);
                }
            }
            return Known[key] = build.ToMesh(count == 1 ? "Card" : "Cards");

            void Slab(float low, float high, float turn, Vector2 shift)
            {
                var (sin, cos) = MathF.SinCos(turn);
                Vector3 Put(Vector2 p, float z) => new(p.X * cos - p.Y * sin + shift.X, p.X * sin + p.Y * cos + shift.Y, z);
                var rim = new List<(Vector2 At, Vector2 Out)>();
                for (var q = 0; q < 4; q++)
                {
                    var centre = new Vector2((q is 0 or 3 ? 1 : -1) * (w / 2 - corner), (q < 2 ? 1 : -1) * (h / 2 - corner));
                    for (var k = 0; k <= 6; k++)
                    {
                        var (s, c) = MathF.SinCos((q + k / 6f) * MathF.PI / 2);
                        rim.Add((centre + new Vector2(c, s) * corner, new(c, s)));
                    }
                }
                foreach (var front in (ReadOnlySpan<bool>)[true, false])
                {
                    var (z, normal) = (front ? high : low, front ? Vector3.UnitZ : -Vector3.UnitZ);
                    var middle = build.AddVertex(Put(default, z), normal, new(front ? .5f : 2.5f, .5f));
                    var first = build.VertexCount;
                    foreach (var (at, _) in rim) build.AddVertex(Put(at, z), normal, new(front ? at.X / w + .5f : 2.5f - at.X / w, .5f - at.Y / h));
                    for (var i = 0; i < rim.Count; i++)
                    {
                        int a = first + i, b = first + (i + 1) % rim.Count;
                        if (front) build.AddTriangle(middle, a, b); else build.AddTriangle(middle, b, a);
                    }
                }
                var edge = build.VertexCount;
                for (var i = 0; i < rim.Count; i++)
                {
                    var way = new Vector3(rim[i].Out.X * cos - rim[i].Out.Y * sin, rim[i].Out.X * sin + rim[i].Out.Y * cos, 0);
                    build.AddVertex(Put(rim[i].At, low), way, new(4.5f, .1f));
                    build.AddVertex(Put(rim[i].At, high), way, new(4.5f, .9f));
                }
                for (var i = 0; i < rim.Count; i++)
                {
                    int a = edge + i * 2, b = edge + (i + 1) % rim.Count * 2;
                    build.AddQuad(a, b, b + 1, a + 1);
                }
            }
        }
    }
}
