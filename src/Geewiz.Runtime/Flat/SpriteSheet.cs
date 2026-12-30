using System.Numerics;
using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>Frames of a sheet shown one after another: "Run", "Jump", "Coin".</summary>
public sealed class SpriteAnimation
{
    public string Name { get; set; } = "New Animation";

    /// <summary>Which pictures of the sheet, in order. One can be there more than once.</summary>
    public List<int> Frames { get; set; } = [];
    [Range(.1f, 60)] public float FramesPerSecond { get; set; } = 10;
    public bool Loops { get; set; } = true;

    /// <summary>When this frame (counted from 0) comes up, scripts beside the sprite hear <c>OnSpriteEvent(string name)</c>. Below 0: never.</summary>
    [Min(-1)] public int EventFrame { get; set; } = -1;
    [ShowIf(nameof(HasEvent))] public string Event { get; set; } = "";
    [JsonIgnore, Hide] public bool HasEvent => EventFrame >= 0;

    [JsonIgnore, Hide] public float Seconds => Frames.Count / MathF.Max(FramesPerSecond, .01f);

    /// <summary>The place in <see cref="Frames"/> shown after so many seconds.</summary>
    public int StepAt(float seconds)
    {
        if (Frames.Count == 0) return 0;
        var step = (int)MathF.Floor(MathF.Max(seconds, 0) * MathF.Max(FramesPerSecond, .01f) + 1e-4f);
        return Loops ? step % Frames.Count : Math.Min(step, Frames.Count - 1);
    }
}

/// <summary>
/// Sixteen tiles that join up by themselves: which one shows depends on which neighbours are of the same kind. The tile's place in the list is the sum of 1 for one above, 2 for one to
/// the right, 4 for one below and 8 for one to the left, so 0 stands alone and 15 is in the middle.
/// </summary>
public sealed class AutoTile
{
    public string Name { get; set; } = "Ground";
    public List<int> Tiles { get; set; } = [];

    public int TileFor(int neighbours) => Tiles.Count == 0 ? -1 : Tiles[Math.Clamp(neighbours, 0, Tiles.Count - 1)];
}

/// <summary>
/// One image cut into equal pictures, counted from 0 at the top left, a row at a time: the frames of a character, or the tiles of a level. A <see cref="Sprite"/> shows one or plays
/// its animations; a <see cref="Tilemap"/> is painted with them. It is a file in the project (Project panel > New Data Asset > Sprite Sheet).
/// </summary>
public class SpriteSheet : DataAsset
{
    [PictureFile] public string? Image;

    /// <summary>The size of one picture, in pixels.</summary>
    [Min(1)] public int CellWidth = 16, CellHeight = 16;

    /// <summary>Pixels between the image's edge and the first picture, and between pictures.</summary>
    [Min(0)] public int Margin, Spacing;

    /// <summary>How many pixels are a metre in the game.</summary>
    [Min(.01f)] public float PixelsPerMetre = 16;

    /// <summary>Which point of a picture is at the object's position: (0.5, 0.5) its middle, (0.5, 0) the middle of its bottom edge.</summary>
    public Vector2 Pivot = new(.5f, .5f);

    /// <summary>Pixels keep their hard edges however big they are drawn. Off: they are blended, for painted pictures.</summary>
    public bool SharpPixels = true;

    public List<SpriteAnimation> Animations = [];
    public List<AutoTile> AutoTiles = [];

    /// <summary>Tiles nothing collides with, on a tilemap that is solid: grass blades, a painted sign.</summary>
    public List<int> OpenTiles = [];

    [JsonIgnore, Hide] public Texture? Picture => string.IsNullOrEmpty(Image) ? null : Textures.Load(Image);

    [JsonIgnore, Hide] public int Columns => Picture is { } p ? Count(p.Width, CellWidth) : 1;
    [JsonIgnore, Hide] public int Rows => Picture is { } p ? Count(p.Height, CellHeight) : 1;
    [JsonIgnore, Hide] public int Frames => Columns * Rows;

    int Count(int pixels, int cell) => Math.Max(1, (pixels - 2 * Margin + Spacing) / Math.Max(cell + Spacing, 1));

    /// <summary>A picture's size in the game, in metres.</summary>
    [JsonIgnore, Hide] public Vector2 CellSize => new Vector2(CellWidth, CellHeight) / MathF.Max(PixelsPerMetre, .01f);

    /// <summary>Where a picture is on the image, in pixels from its top left.</summary>
    public (Vector2 Min, Vector2 Max) PixelsOf(int frame)
    {
        var columns = Columns;
        frame = Math.Max(frame, 0);
        var min = new Vector2(Margin + frame % columns * (CellWidth + Spacing), Margin + frame / columns * (CellHeight + Spacing));
        return (min, min + new Vector2(CellWidth, CellHeight));
    }

    /// <summary>The same as texture coordinates of its bottom left and top right corners (V goes down), a sliver inside it so that it is clear which picture they are in.</summary>
    public (Vector2 Min, Vector2 Max) CoordinatesOf(int frame)
    {
        if (Picture is not { } picture) return (new(0, 1), new(1, 0));
        var (min, max) = PixelsOf(frame);
        const float inset = .02f;
        var size = new Vector2(picture.Width, picture.Height);
        (min, max) = ((min + new Vector2(inset)) / size, (max - new Vector2(inset)) / size);
        return (new(min.X, max.Y), new(max.X, min.Y));
    }

    public SpriteAnimation? Animation(string? name) => string.IsNullOrEmpty(name) ? null : Animations.Find(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>What is wrong with it, in words.</summary>
    public IEnumerable<string> Problems()
    {
        if (string.IsNullOrEmpty(Image)) { yield return "The sheet has no image."; yield break; }
        if (Picture is not { } picture) { yield return $"The sheet's image is missing or can't be read: {Image}."; yield break; }
        if (CellWidth > picture.Width || CellHeight > picture.Height) yield return $"The pictures are bigger than the image, which is {picture.Width} × {picture.Height} pixels.";
        foreach (var animation in Animations)
            if (animation.Frames.Count == 0) yield return $"The animation {animation.Name} has no frames.";
            else if (animation.Frames.Any(f => f < 0 || f >= Frames)) yield return $"The animation {animation.Name} has frames the image doesn't.";
        foreach (var auto in AutoTiles) if (auto.Tiles.Count != 16) yield return $"The auto tile {auto.Name} has {auto.Tiles.Count} tiles; it needs 16.";
    }
}
