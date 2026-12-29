using System.Numerics;
using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>Which way a line or trail's flat side faces.</summary>
public enum RibbonFacing
{
    /// <summary>Always towards the camera: lasers, streaks, ropes seen from afar.</summary>
    Camera,
    /// <summary>Along the object's own up, like a strip laid on the ground: paths, skid marks, range markers.</summary>
    Up,
}

/// <summary>How a line or trail's picture lies along it.</summary>
public enum RibbonPicture
{
    /// <summary>Once, from one end to the other.</summary>
    Stretch,
    /// <summary>Over and over, once every <see cref="RibbonRenderer.TileLength"/> metres: dashes, arrows, chains.</summary>
    Tile,
}

/// <summary>A point along a line or trail: where, and which way its flat side faces if it doesn't face the camera.</summary>
public readonly record struct RibbonPoint(Vector3 Position, Vector3 Up);

/// <summary>
/// One straight piece, as the graphics card takes it (64 bytes, the size of a <see cref="ParticleInstance"/>, whose pipeline draws it): each end's place, how far its edge is to the side, how far along
/// the picture it is, and its colour packed into the bits of a float (<see cref="Pack"/>). Pieces that meet share their ends exactly, so there are no gaps.
/// </summary>
[System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
public readonly record struct RibbonPiece(Vector3 From, float FromAlong, Vector3 FromSide, float FromColor, Vector3 To, float ToAlong, Vector3 ToSide, float ToColor)
{
    /// <summary>
    /// A colour in a float's bits: red, green and blue in 8 bits each, opacity from 0 to 126 in the top 8. (Not to 255: with those bits all set the float would not be a number,
    /// and a graphics card may change one.)
    /// </summary>
    public static float Pack(Vector4 c)
    {
        static uint Byte(float v, float most) => (uint)(Math.Clamp(float.IsNaN(v) ? 0 : v, 0, 1) * most + 0.5f);
        return BitConverter.UInt32BitsToSingle(Byte(c.X, 255) | Byte(c.Y, 255) << 8 | Byte(c.Z, 255) << 16 | Byte(c.W, 126) << 24);
    }

    public static Vector4 Unpack(float packed)
    {
        var bits = BitConverter.SingleToUInt32Bits(packed);
        return new((bits & 255) / 255f, (bits >> 8 & 255) / 255f, (bits >> 16 & 255) / 255f, (bits >> 24) / 126f);
    }
}

/// <summary>A line or trail for one view: its pieces, and how to draw them.</summary>
public sealed record RibbonBatch(RibbonPiece[] Pieces, ParticleBlend Blend, string? Texture, float Softness, float Intensity);

/// <summary>What <see cref="LineRenderer"/> and <see cref="TrailRenderer"/> share: a flat ribbon through some points, with a width, colours and a picture along it.</summary>
public abstract class RibbonRenderer : Component
{
    /// <summary>How wide it is, in metres.</summary>
    public float Width { get; set; } = 0.1f;

    /// <summary>The width along it, times <see cref="Width"/>. Unset: the same all along (a trail thins to nothing at its tail).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Curve? WidthAlong { get; set; }

    public Vector4 Color { get; set; } = Vector4.One;

    /// <summary>Colours along it, times <see cref="Color"/>; alpha is the opacity. Unset: the same all along (a trail fades out towards its tail).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Gradient? ColorAlong { get; set; }

    /// <summary>An image along it (its left end at the start), or none for a plain strip.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Texture { get; set; }

    public RibbonPicture Picture { get; set; } = RibbonPicture.Stretch;

    /// <summary>How many metres one copy of the image takes, when it repeats.</summary>
    public float TileLength { get; set; } = 1;

    /// <summary>How fast the image runs along it, in images a second (energy beams, conveyor arrows).</summary>
    public float ScrollSpeed { get; set; }

    /// <summary>How much of its width fades out towards the edges: 0 a crisp edge, 1 fading from the middle.</summary>
    public float Softness { get; set; }

    public ParticleBlend Blend { get; set; } = ParticleBlend.Alpha;

    /// <summary>Brightness (above 1 glows with Bloom).</summary>
    public float Intensity { get; set; } = 1;

    /// <summary>Darkens with the scene's light, as smoke does; off, it keeps its colours at night.</summary>
    public bool Lit { get; set; }

    public RibbonFacing Facing { get; set; } = RibbonFacing.Camera;

    /// <summary>The curve and gradient it uses, whether set or the usual ones.</summary>
    public abstract Curve EffectiveWidthAlong();
    public abstract Gradient EffectiveColorAlong();

    /// <summary>The points to draw it through, in the world, from its start to its end. <paramref name="closed"/>: the end joins the start.</summary>
    protected abstract IReadOnlyList<RibbonPoint> PointsNow(out bool closed);

    /// <summary>Its pieces as seen from <paramref name="camera"/>, or null when there is nothing to draw.</summary>
    public RibbonBatch? Gather(Vector3 camera, Vector3 tint, float clock = 0)
    {
        if (!(Width > 0) || Color.W <= 0 || PointsNow(out var closed) is not { Count: > 1 } points) return null;

        // Points on top of one another have no direction between them: they are left out.
        var kept = new List<RibbonPoint>(points.Count + 1);
        foreach (var p in points)
            if (float.IsFinite(p.Position.X + p.Position.Y + p.Position.Z) && (kept.Count == 0 || Vector3.DistanceSquared(kept[^1].Position, p.Position) > 1e-8f)) kept.Add(p);
        if (closed && kept.Count > 2 && Vector3.DistanceSquared(kept[^1].Position, kept[0].Position) > 1e-8f) kept.Add(kept[0]);
        else if (closed && kept.Count <= 3) closed = false;
        var n = kept.Count;
        if (n < 2) return null;

        var along = new float[n];
        for (var i = 1; i < n; i++) along[i] = along[i - 1] + Vector3.Distance(kept[i - 1].Position, kept[i].Position);
        var length = along[^1];
        Vector3 Direction(int i) => Vector3.Normalize(kept[i + 1].Position - kept[i].Position);
        Vector3 Side(int i, Vector3 along)
        {
            var out_ = Facing == RibbonFacing.Up ? kept[i].Up : camera - kept[i].Position;
            var side = Vector3.Cross(along, out_);
            if (side.LengthSquared() < 1e-10f) side = Vector3.Cross(along, MathF.Abs(along.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX);
            return Vector3.Normalize(side);
        }

        var widths = EffectiveWidthAlong();
        var colours = EffectiveColorAlong();
        var scroll = ScrollSpeed == 0 ? 0 : clock * ScrollSpeed % 1;
        var tile = MathF.Max(TileLength, 1e-3f);
        (float Along, float Color, float Half) At(int i)
        {
            var t = along[i] / length;
            var c = colours.Evaluate(t) * Color;
            var u = (Picture == RibbonPicture.Tile ? along[i] / tile : t) - scroll;
            return (u, RibbonPiece.Pack(new(c.X * tint.X, c.Y * tint.Y, c.Z * tint.Z, c.W)), MathF.Max(widths.Evaluate(t), 0) * Width / 2);
        }

        // At a bend both pieces take the side halfway between theirs, made longer to keep the width. Where it doubles back that would reach far out: each piece ends square instead.
        var pieces = new RibbonPiece[n - 1];
        (Vector3 Before, Vector3 After) Sides(int i)
        {
            var before = i > 0 ? Direction(i - 1) : closed ? Direction(n - 2) : Direction(0);
            var after = i < n - 1 ? Direction(i) : closed ? Direction(0) : before;
            var (a, b) = (Side(i, before), Side(i, after));
            var middle = a + b;
            if (middle.LengthSquared() < 1.0f) return (a, b);   // (more than 120 degrees)
            middle = Vector3.Normalize(middle);
            middle /= MathF.Max(Vector3.Dot(middle, a), 0.5f);
            return (middle, middle);
        }
        var from = At(0);
        var fromSide = Sides(0).After;
        for (var i = 0; i < n - 1; i++)
        {
            var to = At(i + 1);
            var (before, after) = Sides(i + 1);
            pieces[i] = new RibbonPiece(kept[i].Position, from.Along, fromSide * from.Half, from.Color, kept[i + 1].Position, to.Along, before * to.Half, to.Color);
            (from, fromSide) = (to, after);
        }
        return new RibbonBatch(pieces, Blend, string.IsNullOrEmpty(Texture) ? null : Texture, Math.Clamp(Softness, 0, 1), MathF.Max(Intensity, 0));
    }
}

/// <summary>
/// A line through points, drawn as a flat ribbon: a rope, a beam, a path on a map, a lightning bolt. Its points are its own (<see cref="Points"/>), or the curve of a <see cref="Spline"/>
/// on the same object, or it runs from this object to another (<see cref="End"/>), sagging like a cable if you like.
/// <code>
/// var line = Get&lt;LineRenderer&gt;();
/// line.LocalSpace = false;
/// line.SetPoints(gun.Position, hit.Point);
/// </code>
/// </summary>
public sealed class LineRenderer : RibbonRenderer
{
    public List<Vector3> Points { get; set; } = [Vector3.Zero, new(0, 0, -2)];

    /// <summary>The points move with the object. Off: they are places in the world.</summary>
    public bool LocalSpace { get; set; } = true;

    /// <summary>The last point joins the first.</summary>
    public bool Loop { get; set; }

    /// <summary>A smooth curve through the points instead of straight pieces.</summary>
    public bool Smooth { get; set; }

    /// <summary>Set: the line runs from this object to that one, and <see cref="Points"/> isn't used.</summary>
    [JsonIgnore]
    public Entity? End
    {
        get => EndId is { } id ? Entity?.Scene?.Find(id) : null;
        set => EndId = value?.Id;
    }

    /// <summary>The saved form of <see cref="End"/>.</summary>
    [Hide, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? EndId { get; set; }

    /// <summary>How far the middle hangs below a straight line between the two objects, in metres.</summary>
    public float Sag { get; set; }

    /// <summary>Replaces the points.</summary>
    public void SetPoints(params ReadOnlySpan<Vector3> points)
    {
        Points.Clear();
        foreach (var p in points) Points.Add(p);
    }

    public override Curve EffectiveWidthAlong() => WidthAlong ?? Same;
    public override Gradient EffectiveColorAlong() => ColorAlong ?? White;
    static readonly Curve Same = Curve.Constant();
    static readonly Gradient White = Gradient.Solid(Vector4.One);

    /// <summary>How many pieces a curve has between two points.</summary>
    const int Steps = 12;

    protected override IReadOnlyList<RibbonPoint> PointsNow(out bool closed)
    {
        closed = false;
        if (Entity is not { } entity) return [];
        var world = entity.Transform.WorldMatrix();
        var up = entity.Transform.Up();
        if (EndId is not null)
        {
            if (End is not { } end) return [];
            var (a, b) = (world.Translation, end.Transform.WorldPosition());
            var steps = Sag == 0 ? 1 : 24;
            return [.. Enumerable.Range(0, steps + 1).Select(i => (float)i / steps).Select(t => new RibbonPoint(Vector3.Lerp(a, b, t) - Vector3.UnitY * (Sag * 4 * t * (1 - t)), up))];
        }
        if (entity.Get<Spline>() is { Enabled: true, Spans: > 0 } spline)
        {
            closed = spline.Closed;
            var count = spline.Spans * Steps;
            return [.. Enumerable.Range(0, count + 1).Select(i => new RibbonPoint(spline.Evaluate((float)i / count), up))];
        }
        closed = Loop && Points.Count > 2;
        IEnumerable<Vector3> own = Smooth && Points.Count > 2 ? Curved() : Points;
        return [.. own.Select(p => new RibbonPoint(LocalSpace ? Vector3.Transform(p, world) : p, LocalSpace ? up : Vector3.UnitY))];
    }

    IEnumerable<Vector3> Curved()
    {
        var spline = new Spline { Points = Points, Closed = Loop };
        var count = spline.Spans * Steps;
        for (var i = 0; i <= count; i++) yield return spline.EvaluateLocal((float)i / count);
    }
}

/// <summary>
/// Leaves a ribbon behind the object as it moves, fading away: a sword's swing, a bullet's streak, a car's skid marks (<see cref="RibbonRenderer.Facing"/> Up, just above the ground).
/// It grows while the game plays. Scripts switch it on and off with <see cref="Emitting"/> and wipe it with <see cref="Clear"/> after a teleport.
/// </summary>
public sealed class TrailRenderer : RibbonRenderer
{
    /// <summary>How long a piece of it stays, in seconds.</summary>
    public float Time { get; set; } = 0.6f;

    /// <summary>A new point is left each time the object has moved this far, in metres.</summary>
    public float MinDistance { get; set; } = 0.1f;

    /// <summary>Leaves more trail. Off, what is there fades away, and turning it on again starts a separate stretch.</summary>
    public bool Emitting { get; set; } = true;

    /// <summary>Remove the object once <see cref="Emitting"/> is off and the last of the trail is gone.</summary>
    public bool DestroyWhenFinished { get; set; }

    /// <summary>The most points it keeps; past that its tail goes early.</summary>
    public const int MostPoints = 2048;

    struct Mark { public Vector3 Position, Up; public float Age, Along; }
    readonly List<Mark> _marks = [];     // oldest first; the last is where the object is while it emits
    readonly List<Mark[]> _left = [];    // stretches from before it was last switched off
    bool _open;

    /// <summary>How many points it has now.</summary>
    [JsonIgnore, Hide] public int PointCount => _marks.Count + _left.Sum(l => l.Length);

    /// <summary>Wipes the trail: call it after moving the object somewhere else at once, or it draws a line there.</summary>
    public void Clear()
    {
        _marks.Clear();
        _left.Clear();
        _open = false;
    }

    // The start of the ribbon is the object's end, so a trail's curve and gradient read from the object back to the tail.
    public override Curve EffectiveWidthAlong() => WidthAlong ?? Thinning;
    public override Gradient EffectiveColorAlong() => ColorAlong ?? Fading;
    static readonly Curve Thinning = Curve.Linear(1, 0);
    static readonly Gradient Fading = Gradient.FadeOut(Vector4.One);

    /// <summary>One frame: ages the trail, drops what is too old, and follows the object.</summary>
    public void Step(float seconds)
    {
        if (Entity is not { } entity) return;
        var life = MathF.Max(Time, 0.01f);
        Aged(_marks, seconds, life);
        for (var i = _left.Count - 1; i >= 0; i--)
        {
            var rest = _left[i].ToList();
            Aged(rest, seconds, life);
            if (rest.Count < 2) _left.RemoveAt(i);
            else _left[i] = [.. rest];
        }
        if (!Emitting)
        {
            if (_open && _marks.Count > 1) _left.Add([.. _marks]);
            if (_open) _marks.Clear();
            _open = false;
            return;
        }
        var now = new Mark { Position = entity.Transform.WorldPosition(), Up = entity.Transform.Up() };
        if (!_open || _marks.Count < 2)
        {
            // (Stood still long enough for all of it to go: it carries on from where the picture had got to.)
            now.Along = _marks.Count > 0 ? _marks[^1].Along : 0;
            _marks.Clear();
            _marks.Add(now);
            _marks.Add(now);
            _open = true;
            return;
        }
        // The last point rides on the object; far enough from the one before, it is left there and another takes over.
        var last = _marks[^2];
        now.Along = last.Along + Vector3.Distance(last.Position, now.Position);
        _marks[^1] = now;
        if (Vector3.Distance(last.Position, now.Position) >= MathF.Max(MinDistance, 0.005f)) _marks.Add(now);
        if (_marks.Count > MostPoints) _marks.RemoveRange(0, _marks.Count - MostPoints);
    }

    static void Aged(List<Mark> marks, float seconds, float life)
    {
        var span = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(marks);
        for (var i = 0; i < span.Length; i++) span[i].Age += seconds;
        var gone = 0;
        while (gone + 1 < marks.Count && marks[gone + 1].Age >= life) gone++;
        if (gone > 0) marks.RemoveRange(0, gone);
        // The tail's end slides along its last piece, so the trail shortens smoothly instead of a piece at a time.
        if (marks.Count > 1 && marks[0].Age > life)
        {
            var (a, b) = (marks[0], marks[1]);
            var t = Math.Clamp((a.Age - life) / MathF.Max(a.Age - b.Age, 1e-5f), 0, 1);
            a.Position = Vector3.Lerp(a.Position, b.Position, t);
            a.Along += (b.Along - a.Along) * t;
            a.Age = life;
            marks[0] = a;
        }
    }

    IReadOnlyList<Mark> _drawing = [];

    protected override IReadOnlyList<RibbonPoint> PointsNow(out bool closed)
    {
        closed = false;
        var points = new RibbonPoint[_drawing.Count];
        for (var i = 0; i < points.Length; i++) points[i] = new(_drawing[^(i + 1)].Position, _drawing[^(i + 1)].Up);
        return points;
    }

    /// <summary>Every stretch of the trail as seen from <paramref name="camera"/>.</summary>
    public IEnumerable<RibbonBatch> GatherAll(Vector3 camera, Vector3 tint, float clock = 0)
    {
        foreach (var stretch in _left.Cast<IReadOnlyList<Mark>>().Append(_marks))
        {
            if (stretch.Count < 2) continue;
            _drawing = stretch;
            if (Gather(camera, tint, clock) is not { } batch) continue;
            // A repeating picture is fixed to where the trail was laid, not to the moving end.
            if (Picture == RibbonPicture.Tile)
            {
                var shift = stretch[^1].Along / MathF.Max(TileLength, 1e-3f);
                for (var i = 0; i < batch.Pieces.Length; i++)
                    batch.Pieces[i] = batch.Pieces[i] with { FromAlong = batch.Pieces[i].FromAlong - shift, ToAlong = batch.Pieces[i].ToAlong - shift };
            }
            yield return batch;
        }
    }

    internal static void UpdateAll(Scene scene, float seconds)
    {
        foreach (var trail in scene.Active<TrailRenderer>().Where(t => t.Enabled).ToList())
        {
            trail.Step(seconds);
            if (trail is { DestroyWhenFinished: true, Emitting: false, PointCount: 0, Entity: { } entity }) ScriptRunner.QueueDestroy(entity);
        }
    }
}
