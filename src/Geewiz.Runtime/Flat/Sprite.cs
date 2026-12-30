using System.Numerics;
using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>How a <see cref="Sprite"/>'s picture fills its size.</summary>
public enum SpriteFill
{
    /// <summary>As big as the picture is.</summary>
    Whole,
    /// <summary>Stretched to a size.</summary>
    Stretched,
    /// <summary>Repeated over a size.</summary>
    Tiled,
    /// <summary>Its corners stay as they are while its edges and middle stretch: panels, platforms, speech bubbles.</summary>
    Sliced,
}

/// <summary>Something flat that says what is drawn over what: higher <see cref="Order"/> over lower; the same, whichever is nearer the camera; then whichever stands lower.</summary>
public interface IDrawOrder { int Order { get; } }

/// <summary>
/// A flat picture in the world, or one that plays, facing +Z and drawn by the Mesh Renderer beside it. Give it an image, or a <see cref="SpriteSheet"/> and which of its pictures to
/// show or which of its animations to play.
/// <code>
/// sprite.Play("Run");             // nothing happens if it is running already
/// sprite.Play("Hit", then: "Idle");
/// sprite.FlipX = speed &lt; 0;
/// </code>
/// Scripts beside it hear <c>OnSpriteFinished(string animation)</c> when one that doesn't loop ends, and <c>OnSpriteEvent(string name)</c>.
/// </summary>
public sealed class Sprite : Component, IDrawOrder
{
    /// <summary>An image by itself. With a sheet, the sheet's is used.</summary>
    [HideIf(nameof(Sheet)), PictureFile] public string? Image { get; set; }
    public SpriteSheet? Sheet { get; set; }

    /// <summary>Which of the sheet's pictures, from 0 at the top left.</summary>
    [ShowIf(nameof(Sheet)), Min(0)] public int Frame { get; set; }

    /// <summary>The sheet's animation it plays from the start. Empty: none.</summary>
    [ShowIf(nameof(Sheet))] public string Animation { get; set; } = "";
    [ShowIf(nameof(Sheet)), Range(0, 5)] public float Speed { get; set; } = 1;

    public Vector4 Color { get; set; } = Vector4.One;
    public bool FlipX { get; set; }
    public bool FlipY { get; set; }

    /// <summary>Higher is drawn over lower.</summary>
    public int Order { get; set; }

    public SpriteFill Fill { get; set; }

    /// <summary>In metres.</summary>
    [HideIf(nameof(Fill), SpriteFill.Whole)] public Vector2 Size { get; set; } = Vector2.One;

    /// <summary>How many pixels at each side belong to the edge: left, bottom, right, top.</summary>
    [ShowIf(nameof(Fill), SpriteFill.Sliced)] public Vector4 Edges { get; set; } = new(4, 4, 4, 4);

    /// <summary>Without a sheet: how many pixels are a metre, which point is at the object's position, and whether pixels keep their hard edges.</summary>
    [HideIf(nameof(Sheet)), Min(.01f)] public float PixelsPerMetre { get; set; } = 100;
    [HideIf(nameof(Sheet))] public Vector2 Pivot { get; set; } = new(.5f, .5f);
    [HideIf(nameof(Sheet))] public bool SharpPixels { get; set; }

    /// <summary>Lights and shadows of the scene fall on it. Off: it looks as it was painted.</summary>
    public bool Lit { get; set; }

    /// <summary>Fades it into a colour (its strength is the colour's alpha): white for a hit, red for danger.</summary>
    [JsonIgnore, Hide] public Vector4 Flash { get; set; }

    // ---------------------------------------------------------------- playing

    /// <summary>What is playing now.</summary>
    [JsonIgnore, Hide] public string? Playing { get; private set; }

    /// <summary>One that doesn't loop has come to its end.</summary>
    [JsonIgnore, Hide] public bool IsFinished { get; private set; }

    /// <summary>The animation its movement last asked for: another that doesn't loop was asked for by a script.</summary>
    internal string? Mover;

    string? _then;
    float _time;
    int _step = -1;
    bool _started;

    /// <summary>Plays one of the sheet's animations. One that is playing already goes on, unless <paramref name="again"/>. False when the sheet has none of that name.</summary>
    /// <param name="then">What plays when it ends.</param>
    public bool Play(string animation, string? then = null, bool again = false)
    {
        if (Sheet?.Animation(animation) is not { } found) return false;
        _started = true;
        _then = then;
        if (!again && !IsFinished && found.Name.Equals(Playing, StringComparison.OrdinalIgnoreCase)) return true;
        (Playing, _time, _step, IsFinished) = (found.Name, 0, -1, false);
        Show(found, 0);
        return true;
    }

    /// <summary>Stays at the frame it is on.</summary>
    public void Stop() => (Playing, _then, _started) = (null, null, true);

    void Show(SpriteAnimation animation, int step)
    {
        if (step == _step || animation.Frames.Count == 0) return;
        // (With a slow frame a step can be passed over: its event still happens.)
        var passed = _step < 0 || step < _step ? step == animation.EventFrame || _step >= 0 && (animation.EventFrame > _step || animation.EventFrame <= step) : animation.EventFrame > _step && animation.EventFrame <= step;
        (_step, Frame) = (step, animation.Frames[step]);
        if (animation.HasEvent && passed && Entity is not null) ScriptRunner.Send(Entity, "OnSpriteEvent", animation.Event);
    }

    internal static void UpdateAll(Scene scene, float seconds)
    {
        List<Sprite>? sprites = null;
        foreach (var sprite in scene.Active<Sprite>()) if (sprite is { Enabled: true, Sheet: not null }) (sprites ??= []).Add(sprite);
        if (sprites is not null) foreach (var sprite in sprites) sprite.Tick(seconds);
    }

    void Tick(float seconds)
    {
        if (!_started) { _started = true; if (Animation.Length > 0) Play(Animation); }
        if (Playing is null || Sheet!.Animation(Playing) is not { Frames.Count: > 0 } playing || IsFinished) return;
        _time += seconds * MathF.Max(Speed, 0);
        if (playing.Loops) _time %= playing.Seconds;
        Show(playing, playing.StepAt(_time));
        if (playing.Loops || _time < playing.Seconds) return;
        IsFinished = true;
        var (ended, then) = (playing.Name, _then);
        if (Entity is not null) ScriptRunner.Send(Entity, "OnSpriteFinished", ended);
        if (then is not null && IsFinished && Playing == ended) Play(then);
    }

    // ---------------------------------------------------------------- how it is drawn

    /// <summary>The picture's own size in metres.</summary>
    [JsonIgnore, Hide]
    public Vector2 PictureSize => Sheet is { } sheet ? sheet.CellSize
        : Image is { Length: > 0 } image && Textures.Load(image) is { } picture ? new Vector2(picture.Width, picture.Height) / MathF.Max(PixelsPerMetre, .01f) : Vector2.One;

    /// <summary>Its size as drawn, before the object's own scale.</summary>
    [JsonIgnore, Hide] public Vector2 DrawnSize => Fill == SpriteFill.Whole ? PictureSize : Vector2.Max(Size, new(.001f));

    readonly record struct Shape(Texture? Picture, Vector2 From, Vector2 To, Vector2 Cell, Vector2 Size, Vector2 Pivot, bool FlipX, bool FlipY, SpriteFill Fill, Vector4 Edges, float PixelsPerMetre)
    {
        public Mesh Build()
        {
            var flat = new FlatMesh();
            // Along each axis: where each piece starts and ends, and which part of the picture it shows.
            var across = Pieces(Size.X, Cell.X, From.X, To.X, Edges.X, Edges.Z);
            var up = Pieces(Size.Y, Cell.Y, From.Y, To.Y, Edges.Y, Edges.W);
            var corner = -Pivot * Size;
            foreach (var x in across)
                foreach (var y in up)
                {
                    // Mirrored, it turns over about its pivot.
                    var (x0, x1) = FlipX ? (2 * Pivot.X * Size.X - x.End, 2 * Pivot.X * Size.X - x.Start) : (x.Start, x.End);
                    var (y0, y1) = FlipY ? (2 * Pivot.Y * Size.Y - y.End, 2 * Pivot.Y * Size.Y - y.Start) : (y.Start, y.End);
                    flat.Add(corner + new Vector2(x0, y0), corner + new Vector2(x1, y1), FlipX ? new(x.To, FlipY ? y.To : y.From) : new(x.From, FlipY ? y.To : y.From),
                        FlipX ? new(x.From, FlipY ? y.From : y.To) : new(x.To, FlipY ? y.From : y.To));
                }
            return flat.ToMesh("Sprite");
        }

        List<(float Start, float End, float From, float To)> Pieces(float size, float cell, float from, float to, float low, float high)
        {
            if (Fill == SpriteFill.Tiled && cell > 0)
            {
                var pieces = new List<(float, float, float, float)>();
                for (var at = 0f; at < size - 1e-4f && pieces.Count < 200; at += cell)
                    pieces.Add((at, MathF.Min(at + cell, size), from, from + (to - from) * MathF.Min(1, (size - at) / cell)));
                return pieces;
            }
            if (Fill != SpriteFill.Sliced) return [(0, size, from, to)];
            var pixel = 1 / MathF.Max(PixelsPerMetre, .01f);
            var (a, b) = (MathF.Max(low, 0) * pixel, MathF.Max(high, 0) * pixel);
            var fit = a + b > size ? size / (a + b) : 1;                // (smaller than its edges: they shrink)
            var (inFrom, inTo) = (from + (to - from) * MathF.Min(a / cell, 1), to - (to - from) * MathF.Min(b / cell, 1));
            return [(0, a * fit, from, inFrom), (a * fit, size - b * fit, inFrom, inTo), (size - b * fit, size, inTo, to)];
        }
    }

    Shape _shape;
    Mesh? _mesh;

    /// <summary>Its mesh now, having told the renderer what to paint it with.</summary>
    internal Mesh MeshOn(MeshRenderer renderer)
    {
        var picture = Sheet is { } s ? s.Picture : Image is { Length: > 0 } image ? Textures.Load(image) : null;
        var (from, to) = Sheet?.CoordinatesOf(Frame) ?? (new(0, 1), new(1, 0));
        FlatLook.Set(renderer, Sheet?.Image ?? Image, Sheet, Color, Sheet?.SharpPixels ?? SharpPixels, Lit, Flash);
        var shape = new Shape(picture, from, to, PictureSize, DrawnSize, Sheet?.Pivot ?? Pivot, FlipX, FlipY, Fill, Fill == SpriteFill.Sliced ? Edges : default, Sheet?.PixelsPerMetre ?? PixelsPerMetre);
        if (_mesh is not null && shape == _shape) return _mesh;
        _shape = shape;
        return _mesh = FlatMeshes.Of(shape, static s => ((Shape)s).Build());
    }

    /// <summary>Meshes of sprites that look the same, kept so that an animation makes each of its frames once and a hundred coins share one.</summary>
    static class FlatMeshes
    {
        static readonly Dictionary<object, Mesh> Made = [];
        public static Mesh Of(object shape, Func<object, Mesh> build)
        {
            lock (Made)
            {
                if (Made.TryGetValue(shape, out var mesh)) return mesh;
                if (Made.Count > 4000) Made.Clear();
                return Made[shape] = build(shape);
            }
        }
    }
}

/// <summary>Rectangles of a picture put together as one mesh, facing +Z.</summary>
internal sealed class FlatMesh
{
    readonly List<Vector3> _at = [];
    readonly List<Vector2> _uv = [];
    readonly List<uint> _corners = [];

    /// <param name="turned">The picture lies on its side: its left edge is along the bottom.</param>
    public void Add(Vector2 min, Vector2 max, Vector2 from, Vector2 to, bool turned = false)
    {
        if (max.X - min.X < 1e-6f || max.Y - min.Y < 1e-6f) return;
        var first = (uint)_at.Count;
        _at.AddRange([new(min.X, min.Y, 0), new(max.X, min.Y, 0), new(max.X, max.Y, 0), new(min.X, max.Y, 0)]);
        _uv.AddRange(turned ? [from, new(from.X, to.Y), to, new(to.X, from.Y)] : [from, new(to.X, from.Y), to, new(from.X, to.Y)]);
        _corners.AddRange([first, first + 1, first + 2, first, first + 2, first + 3]);
    }

    public bool IsEmpty => _at.Count == 0;

    public Mesh ToMesh(string name)
    {
        if (IsEmpty) Add(new(-.0005f), new(.0005f), default, default);          // (a mesh has to have something in it)
        var normals = new Vector3[_at.Count];
        Array.Fill(normals, Vector3.UnitZ);
        return new(name, [.. _at], normals, [.. _corners], [.. _uv]);
    }
}

/// <summary>Sets a renderer up to paint something flat, touching only what changed.</summary>
internal static class FlatLook
{
    public const string Shader = "Sprite";

    public static void Set(MeshRenderer renderer, string? image, SpriteSheet? sheet, Vector4 color, bool sharp, bool lit, Vector4 flash)
    {
        if (renderer.Shader != Shader) return;          // someone chose a shader of their own: that one says how it looks
        if (string.IsNullOrEmpty(image)) renderer.Textures.Remove("Texture");
        else if (!renderer.Textures.TryGetValue("Texture", out var had) || had != image) renderer.Textures["Texture"] = image;
        Put("Color", color);
        Put("Flash", flash);
        One("SharpPixels", sharp ? 1 : 0);
        One("Lighting", lit ? 1 : 0);
        One("CellWidth", sheet?.CellWidth ?? 0);
        One("CellHeight", sheet?.CellHeight ?? 0);
        One("Margin", sheet?.Margin ?? 0);
        One("Spacing", sheet?.Spacing ?? 0);

        void Put(string name, Vector4 value)
        {
            if (!renderer.Properties.TryGetValue(name, out var had) || had.Length != 4) renderer.Properties[name] = [value.X, value.Y, value.Z, value.W];
            else if (had[0] != value.X || had[1] != value.Y || had[2] != value.Z || had[3] != value.W) renderer.Properties[name] = [value.X, value.Y, value.Z, value.W];
        }
        void One(string name, float value)
        {
            if (!renderer.Properties.TryGetValue(name, out var had) || had.Length != 1 || had[0] != value) renderer.Properties[name] = [value];
        }
    }
}
