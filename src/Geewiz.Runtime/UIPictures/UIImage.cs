using System.Numerics;
using System.Text.Json.Serialization;

namespace Geewiz;

public enum UIImageFit
{
    /// <summary>Pulled to the element's shape.</summary>
    Stretch,
    /// <summary>As large as fits, keeping its shape.</summary>
    Fit,
    /// <summary>Fills the element keeping its shape: what sticks out is cut off.</summary>
    Cover,
    /// <summary>The corners stay as they are, the edges stretch one way and the middle both: frames, speech bubbles, buttons.</summary>
    Slices,
    /// <summary>Repeated.</summary>
    Tile,
}

public enum UIImageFill
{
    /// <summary>All of it shows.</summary>
    None,
    LeftToRight, RightToLeft, BottomToTop, TopToBottom,
    /// <summary>Round like a clock's hand, from the top: cooldowns and dials.</summary>
    Clockwise, Anticlockwise,
}

/// <summary>
/// A picture in the UI: an icon, a portrait, a frame, a bar that fills. It shows an image of the project, or live what one of the scene's cameras sees. With neither it is a plain shape in its
/// colour, which can fill as well.
/// </summary>
public sealed class UIImage : UIElement
{
    public UIImage() => Size = new(160, 160);

    /// <summary>The image's path in the project ("Assets/UI/Heart.png").</summary>
    public string? Picture { get; set; }

    /// <summary>Show what this camera sees instead: a mirror, a security screen, a character in a menu.</summary>
    [JsonIgnore]
    public Entity? View
    {
        get => ViewId is { } id ? Entity?.Scene?.Find(id) : null;
        set => ViewId = value?.Id;
    }

    [Hide, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public Guid? ViewId { get; set; }

    /// <summary>How often a camera's picture is drawn, in times a second (0: every frame). Each camera is another view of the scene to draw: a security screen is happy with 10.</summary>
    [Range(0, 120)] public float ViewsPerSecond { get; set; } = 30;

    /// <summary>The picture is multiplied by this: white leaves it as it is, and its last part is how see-through it is.</summary>
    public Vector4 Color { get; set; } = Vector4.One;

    public UIImageFit Fit { get; set; } = UIImageFit.Fit;

    /// <summary>Slices: how far in the cuts are from the image's left, top, right and bottom, in its own pixels.</summary>
    public Vector4 Border { get; set; } = new(16, 16, 16, 16);

    /// <summary>Slices and Tile: how large the image's pixels are drawn.</summary>
    public float PixelScale { get; set; } = 1;

    public float CornerRadius { get; set; }

    /// <summary>Degrees, clockwise.</summary>
    public float Turn { get; set; }

    /// <summary>Show only a share of it, from one side or round like a clock.</summary>
    public UIImageFill Fill { get; set; }

    /// <summary>0..1: how much shows.</summary>
    [Range(0, 1)] public float Amount { get; set; } = 1;

    /// <summary>An image with several pictures in it, side by side in equal cells.</summary>
    public int Columns { get; set; } = 1;
    public int Rows { get; set; } = 1;

    /// <summary>Which cell, counted along the rows from 0.</summary>
    public int Frame { get; set; }

    /// <summary>Goes through the cells by itself, this many a second (0: stays on <see cref="Frame"/>).</summary>
    public float FramesPerSecond { get; set; }

    /// <summary>The cell that shows after a time.</summary>
    internal int FrameAt(double seconds)
    {
        var cells = Math.Max(1, Columns) * Math.Max(1, Rows);
        var frame = (Frame + (FramesPerSecond > 0 ? (long)(seconds * FramesPerSecond) : 0)) % cells;
        return (int)(frame < 0 ? frame + cells : frame);
    }

    internal void Draw(IUIPainter painter, float scale, Vector2 min, Vector2 max)
    {
        if (Color.W <= 0) return;
        if (View?.Get<Camera>() is { } camera)
        {
            // The camera draws in the element's shape, so there is nothing to fit.
            painter.Shape(new UISource(null, camera, null, max - min) { PerSecond = ViewsPerSecond }, Build(min, max, scale, null, UIImageFit.Stretch).Triangles);
            return;
        }
        var texture = string.IsNullOrWhiteSpace(Picture) ? null : Textures.Load(Picture);
        if (texture is null && !string.IsNullOrWhiteSpace(Picture)) return;
        painter.Shape(texture is null ? default : new UISource(texture, null, null, default), Build(min, max, scale, texture is null ? null : new(texture.Width, texture.Height), Fit).Triangles);
    }

    /// <summary>The triangles it is drawn with, for an image of <paramref name="pixels"/> (null: no image).</summary>
    internal UIShape Build(Vector2 min, Vector2 max, float scale, Vector2? pixels, UIImageFit fit)
    {
        var shape = new UIShape();
        var (from, to) = (min, max);
        if (pixels is not { } whole) shape.Quad(min, max, Vector2.Zero, Vector2.One, Color);
        else
        {
            var cells = new Vector2(Math.Max(1, Columns), Math.Max(1, Rows));
            var size = whole / cells;
            var frame = FrameAt(RichText.Now);
            var corner = new Vector2(frame % (int)cells.X, frame / (int)cells.X) * size;
            // Half a pixel in, so a cell's edge doesn't pick up its neighbour.
            var inset = cells == Vector2.One ? Vector2.Zero : new Vector2(.5f);
            Vector2 Uv(Vector2 at) => Vector2.Clamp(corner + at, corner + inset, corner + size - inset) / whole;
            var room = max - min;
            switch (fit)
            {
                case UIImageFit.Fit:
                {
                    var drawn = size * MathF.Min(room.X / size.X, room.Y / size.Y);
                    (from, to) = (min + (room - drawn) / 2, min + (room + drawn) / 2);
                    shape.Quad(from, to, Uv(Vector2.Zero), Uv(size), Color);
                    break;
                }
                case UIImageFit.Cover:
                {
                    var seen = room / MathF.Max(room.X / size.X, room.Y / size.Y);
                    shape.Quad(min, max, Uv((size - seen) / 2), Uv((size + seen) / 2), Color);
                    break;
                }
                case UIImageFit.Slices:
                {
                    var each = MathF.Max(PixelScale, .01f) * scale;
                    var border = Vector4.Max(Border, Vector4.Zero);
                    // An element smaller than its corners: they shrink rather than overlap.
                    var shrink = MathF.Min(1, MathF.Min(room.X / MathF.Max((border.X + border.Z) * each, 1e-3f), room.Y / MathF.Max((border.Y + border.W) * each, 1e-3f)));
                    each *= shrink;
                    ReadOnlySpan<float> x = [min.X, min.X + border.X * each, max.X - border.Z * each, max.X], y = [min.Y, min.Y + border.Y * each, max.Y - border.W * each, max.Y];
                    ReadOnlySpan<float> u = [0, border.X, size.X - border.Z, size.X], v = [0, border.Y, size.Y - border.W, size.Y];
                    for (var j = 0; j < 3; j++)
                        for (var i = 0; i < 3; i++) shape.Quad(new(x[i], y[j]), new(x[i + 1], y[j + 1]), Uv(new(u[i], v[j])), Uv(new(u[i + 1], v[j + 1])), Color);
                    break;
                }
                case UIImageFit.Tile:
                {
                    var tile = size * MathF.Max(PixelScale, .01f) * scale;
                    while (room.X / tile.X * (room.Y / tile.Y) > 2500) tile *= 2; // a tiny tile over a whole screen would be nothing but triangles
                    for (var y = min.Y; y < max.Y - .01f; y += tile.Y)
                        for (var x = min.X; x < max.X - .01f; x += tile.X)
                        {
                            var end = Vector2.Min(new Vector2(x, y) + tile, max);
                            shape.Quad(new(x, y), end, Uv(Vector2.Zero), Uv((end - new Vector2(x, y)) / tile * size), Color);
                        }
                    break;
                }
                default: shape.Quad(min, max, Uv(Vector2.Zero), Uv(size), Color); break;
            }
        }
        var amount = Math.Clamp(Amount, 0, 1);
        var extent = to - from;
        if (CornerRadius > 0) shape.Cut(UIShape.Rounded(from, to, CornerRadius * scale));
        switch (Fill)
        {
            case UIImageFill.LeftToRight: Band(from, new(from.X + extent.X * amount, to.Y)); break;
            case UIImageFill.RightToLeft: Band(new(to.X - extent.X * amount, from.Y), to); break;
            case UIImageFill.BottomToTop: Band(new(from.X, to.Y - extent.Y * amount), to); break;
            case UIImageFill.TopToBottom: Band(from, new(to.X, from.Y + extent.Y * amount)); break;
            case UIImageFill.Clockwise or UIImageFill.Anticlockwise: shape.CutToClock((from + to) / 2, extent.Length(), amount, Fill == UIImageFill.Anticlockwise); break;
        }
        shape.Turn((min + max) / 2, Turn);
        return shape;

        void Band(Vector2 a, Vector2 b)
        {
            if (amount >= 1) return;
            // (a little over the other three sides, where a round corner's soft edge is)
            var over = new Vector2(1);
            var (low, high) = (a - over, b + over);
            if (Fill == UIImageFill.LeftToRight) high.X = b.X; else if (Fill == UIImageFill.RightToLeft) low.X = a.X;
            else if (Fill == UIImageFill.BottomToTop) low.Y = a.Y; else high.Y = b.Y;
            if (amount <= 0) shape.Triangles.Clear();
            else shape.Cut([low, new(high.X, low.Y), high, new(low.X, high.Y)], 0);
        }
    }
}

/// <summary>What a shape of UI is filled with: an image, what a camera sees, or a map's picture from above. None of them: plain colour.</summary>
/// <param name="Size">For a camera: how large it is shown, in game pixels.</param>
public readonly record struct UISource(Texture? Texture, Camera? Camera, UIMap? Map, Vector2 Size)
{
    /// <summary>For a camera: how often it is drawn (0: every frame).</summary>
    public float PerSecond { get; init; }
}
