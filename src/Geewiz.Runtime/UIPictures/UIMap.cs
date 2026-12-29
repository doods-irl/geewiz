using System.Numerics;
using System.Text.Json.Serialization;

namespace Geewiz;

public enum MarkerShape { Dot, Ring, Diamond, Square, Triangle, Star }

/// <summary>
/// Makes an object show on the UI's maps and compasses, and over the picture where it stands (see <see cref="UIMap"/>, <see cref="UICompass"/> and <see cref="UIMarkers"/>): a goal, a shop, an
/// enemy, a friend.
/// </summary>
public sealed class Marker : Component
{
    /// <summary>What it is called ("Blacksmith"): beside the marker on the picture.</summary>
    public string Label { get; set; } = "";

    /// <summary>An image of the project, or none for one of the shapes.</summary>
    public string? Icon { get; set; }
    public MarkerShape Shape { get; set; }
    public Vector4 Color { get; set; } = new(1, .8f, .25f, 1);

    /// <summary>In UI pixels.</summary>
    public float Size { get; set; } = 22;

    /// <summary>How far away it still shows, in metres (0: any distance).</summary>
    public float Range { get; set; }

    /// <summary>Metres above the object, for the marker on the picture.</summary>
    public float Height { get; set; } = 2;

    public bool OnMap { get; set; } = true;
    public bool OnCompass { get; set; } = true;
    public bool OnScreen { get; set; } = true;

    /// <summary>Stays at the edge of the map or the picture while it is outside, pointing the way.</summary>
    public bool StaysAtEdge { get; set; } = true;

    /// <summary>On a map, the icon turns the way the object faces.</summary>
    public bool Turns { get; set; }

    /// <summary>Shows only while the player is on this quest, and with a <see cref="Step"/> (from 1) only while on that step (0: any).</summary>
    public Quest? Quest { get; set; }
    [Min(0)] public int Step { get; set; }

    internal bool Wanted => Quest is not { } quest || (Step > 0 ? Quests.IsOpen(quest, Step - 1) : Quests.State(quest) == QuestState.Active);

    [JsonIgnore, Hide] internal Vector3 Position => Entity!.Transform.WorldMatrix().Translation;

    internal static IEnumerable<Marker> Near(Scene scene, Vector3 from) =>
        scene.Active<Marker>().Where(m => m.Enabled && m.Size > 0 && m.Wanted && (m.Range <= 0 || Vector3.DistanceSquared(m.Position, from) <= m.Range * m.Range));

    /// <summary>Draws it: its icon, or its shape with a dark edge so that it shows on anything.</summary>
    internal void Draw(IUIPainter painter, Vector2 at, float size, float degrees = 0, float alpha = 1)
    {
        var half = new Vector2(size / 2);
        if (!string.IsNullOrWhiteSpace(Icon) && Textures.Load(Icon) is { } icon)
        {
            var shape = new UIShape();
            var drawn = half * new Vector2(icon.Width, icon.Height) / Math.Max(icon.Width, icon.Height);
            shape.Quad(at - drawn, at + drawn, Vector2.Zero, Vector2.One, Color with { W = Color.W * alpha });
            shape.Turn(at, degrees);
            painter.Shape(new UISource(icon, null, null, default), shape.Triangles);
            return;
        }
        var edge = new Vector4(.03f, .03f, .05f, .75f * Color.W * alpha);
        var line = MathF.Max(size * .1f, 1);
        DrawShape(painter, Shape, at, size + line * 2, edge, degrees);
        DrawShape(painter, Shape, at, size, Color with { W = Color.W * alpha }, degrees);
    }

    internal static void DrawShape(IUIPainter painter, MarkerShape shape, Vector2 at, float size, Vector4 color, float degrees = 0)
    {
        var r = size / 2;
        Vector2 Round(float turns, float reach) => at + new Vector2(MathF.Sin(turns * MathF.Tau), -MathF.Cos(turns * MathF.Tau)) * reach;
        void Fill(ReadOnlySpan<Vector2> points)
        {
            var made = UIShape.Convex(points, color);
            made.Turn(at, degrees);
            painter.Shape(default, made.Triangles);
        }
        switch (shape)
        {
            case MarkerShape.Diamond: Fill([Round(0, r), Round(.25f, r), Round(.5f, r), Round(.75f, r)]); break;
            case MarkerShape.Square: Fill(UIShape.Rounded(at - new Vector2(r * .85f), at + new Vector2(r * .85f), r * .2f)); break;
            case MarkerShape.Triangle: Fill([Round(0, r), Round(.36f, r), Round(.64f, r)]); break;
            // Five kites from the middle, without seams between them.
            case MarkerShape.Star:
            {
                var made = new UIShape();
                for (var i = 0; i < 5; i++)
                    made.Triangles.AddRange(UIShape.Convex([at, Round(i / 5f - .1f, r * .45f), Round(i / 5f, r), Round(i / 5f + .1f, r * .45f)], color, .6f).Triangles);
                made.Turn(at, degrees);
                painter.Shape(default, made.Triangles);
                break;
            }
            case MarkerShape.Ring: painter.RectOutline(at - new Vector2(r * .85f), at + new Vector2(r * .85f), color, r * .85f, MathF.Max(1.5f, size * .16f)); break;
            default: Fill(UIShape.Rounded(at - new Vector2(r * .8f), at + new Vector2(r * .8f), r)); break;
        }
    }
}

public enum MapBackground
{
    /// <summary>A picture of the scene from above, taken by itself and taken again as the player moves on.</summary>
    FromAbove,
    /// <summary>An image of your own.</summary>
    Picture,
    None,
}

public enum MapLook
{
    /// <summary>The colours of things without light or shadow: clear, like a drawn map.</summary>
    Colours,
    /// <summary>As the scene is lit.</summary>
    Lit,
}

/// <summary>A map of what is around the player, seen from above, with every <see cref="Marker"/> on it: a small one in a corner, or a large one in a menu.</summary>
public sealed class UIMap : UIElement
{
    public UIMap() => Size = new(280, 280);

    /// <summary>Whose surroundings: the object in the middle. Empty: the camera.</summary>
    [JsonIgnore]
    public Entity? Target
    {
        get => TargetId is { } id ? Entity?.Scene?.Find(id) : null;
        set => TargetId = value?.Id;
    }

    [Hide, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public Guid? TargetId { get; set; }

    /// <summary>Metres from the middle to the nearest edge. Change it from a script to zoom.</summary>
    [Range(1, 5000)] public float Range { get; set; } = 40;

    /// <summary>The way the player looks is up; otherwise north (−Z) is.</summary>
    public bool TurnsWithView { get; set; } = true;

    public MapBackground Background { get; set; }
    public MapLook Look { get; set; }

    /// <summary>From how far above the target the picture is taken: low, inside buildings, so that ceilings aren't in the way.</summary>
    [Range(1, 1000)] public float FromHeight { get; set; } = 200;

    /// <summary>Takes the picture again this often, in seconds, for a scene that changes (0: only when the player moves on).</summary>
    public float Refresh { get; set; }

    /// <summary>Your own image, and the part of the world it covers: its left (X), top (Z), right (X) and bottom (Z) edges, in metres.</summary>
    public string? Picture { get; set; }
    public Vector4 Covers { get; set; } = new(-100, -100, 100, 100);

    /// <summary>The picture is multiplied by this.</summary>
    public Vector4 Color { get; set; } = Vector4.One;

    /// <summary>Where there is no picture.</summary>
    public Vector4 EmptyColor { get; set; } = new(.08f, .1f, .13f, .9f);

    /// <summary>Half the size or more: a round map.</summary>
    public float CornerRadius { get; set; } = 140;
    public Vector4 BorderColor { get; set; } = new(1, 1, 1, .8f);
    public float BorderWidth { get; set; } = 3;

    /// <summary>The player's own arrow (0: none).</summary>
    public float ArrowSize { get; set; } = 26;
    public Vector4 ArrowColor { get; set; } = new(.3f, .75f, 1, 1);

    /// <summary>The letter for north at the edge (empty: none).</summary>
    public string North { get; set; } = "N";

    // ---------------------------------------------------------------- the picture from above

    /// <summary>A square of the world: its middle (X and Z), half its side, and the height it is seen from.</summary>
    public readonly record struct Area(Vector2 Middle, float Half, float Top);

    [JsonIgnore, Hide] internal Area? Taken { get; private set; }
    double _takenAt;
    int _times;

    /// <summary>For the program that draws the game: the part of the world to take a picture of now, or null while the last one will do.</summary>
    public Area? PictureDue(double now)
    {
        if (Background != MapBackground.FromAbove || Middle() is not { } middle) return null;
        var reach = Reach;
        if (Taken is { } last)
        {
            var moved = Vector2.Abs(middle.At - last.Middle);
            var covers = MathF.Max(moved.X, moved.Y) + reach <= last.Half && last.Half < reach * 3.5f && MathF.Abs(middle.Height + FromHeight - last.Top) < MathF.Max(FromHeight * .5f, 1);
            // The first ones may be of a scene still loading its models and shaders.
            var again = _times switch { 1 => .3, 2 => 1, 3 => 3, 4 => 8, _ => Refresh > 0 ? Refresh : double.PositiveInfinity };
            if (covers && now - _takenAt < again && now >= _takenAt) return null;
            if (!covers) return new Area(middle.At, reach * 1.7f, middle.Height + FromHeight);
        }
        return new Area(middle.At, reach * 1.7f, middle.Height + FromHeight);
    }

    /// <summary>For the program that draws the game: that picture is there.</summary>
    public void PictureTaken(Area area, double now) => (Taken, _takenAt, _times) = (area, now, _times + 1);

    // The world from the middle to the furthest corner, whichever way it is turned.
    float Reach => MathF.Max(Range, .1f) * MathF.Max(Size.Length() / MathF.Max(MathF.Min(Size.X, Size.Y), 1), ScreenSize.Length() / MathF.Max(MathF.Min(ScreenSize.X, ScreenSize.Y), 1));

    (Vector2 At, float Height, float Bearing)? Middle()
    {
        if (Entity?.Scene is not { } scene || (Target ?? Camera.MainIn(scene)?.Entity) is not { } of) return null;
        var world = of.Transform.WorldMatrix();
        return (new(world.M41, world.M43), world.M42, BearingOf(world));
    }

    /// <summary>Which way a matrix faces: radians clockwise from north (−Z).</summary>
    internal static float BearingOf(in Matrix4x4 world)
    {
        var ahead = Vector3.TransformNormal(-Vector3.UnitZ, world);
        // Looking straight down (or up), the top of the view (or its bottom) is ahead.
        if (new Vector2(ahead.X, ahead.Z).Length() < .02f * ahead.Length()) ahead = Vector3.TransformNormal(Vector3.UnitY, world) * -MathF.Sign(ahead.Y);
        return MathF.Atan2(ahead.X, -ahead.Z);
    }

    // ---------------------------------------------------------------- where things are on it

    /// <summary>Where a place in the world is on the map, in screen pixels (it may be outside the map).</summary>
    public Vector2? WorldToMap(Vector3 world) => Frame() is { } f ? f.Place(new(world.X, world.Z)) : null;

    /// <summary>The place in the world (X and Z) under a point on the screen, for setting a waypoint with a click on the map.</summary>
    public Vector2? MapToWorld(Vector2 screen) => Frame() is { } f ? f.World(screen) : null;

    readonly record struct Placing(Vector2 Centre, Vector2 At, float Bearing, float PixelsPerMetre, float Facing, float Height)
    {
        Vector2 Right => new(MathF.Cos(Bearing), MathF.Sin(Bearing));
        Vector2 Down => new(-MathF.Sin(Bearing), MathF.Cos(Bearing));
        public Vector2 Place(Vector2 world) => Centre + new Vector2(Vector2.Dot(world - At, Right), Vector2.Dot(world - At, Down)) * PixelsPerMetre;
        public Vector2 World(Vector2 screen) => At + (Right * (screen.X - Centre.X) + Down * (screen.Y - Centre.Y)) / PixelsPerMetre;
    }

    Placing? Frame() => Middle() is { } m
        ? new(ScreenPosition + ScreenSize / 2, m.At, TurnsWithView ? m.Bearing : 0, MathF.Max(MathF.Min(ScreenSize.X, ScreenSize.Y) / 2, 1) / MathF.Max(Range, .1f), m.Bearing, m.Height) : null;

    internal void Draw(IUIPainter painter, float scale, Vector2 min, Vector2 max)
    {
        var radius = Math.Clamp(CornerRadius * scale, 0, MathF.Min(max.X - min.X, max.Y - min.Y) / 2);
        painter.Rect(min, max, EmptyColor, radius);
        if (Frame() is not { } frame) return;
        var outline = UIShape.Rounded(min, max, radius);

        var (texture, covers) = (default(Texture), default((Vector2 From, Vector2 To)?));
        if (Background == MapBackground.Picture && !string.IsNullOrWhiteSpace(Picture) && Textures.Load(Picture) is { } own) (texture, covers) = (own, (new(Covers.X, Covers.Y), new(Covers.Z, Covers.W)));
        else if (Background == MapBackground.FromAbove && Taken is { } taken) covers = (taken.Middle - new Vector2(taken.Half), taken.Middle + new Vector2(taken.Half));
        if (covers is { } c && c.From.X != c.To.X && c.From.Y != c.To.Y)
        {
            var shape = new UIShape();
            UIVertex At(float u, float v) => new(frame.Place(c.From + (c.To - c.From) * new Vector2(u, v)), new(u, v), Color);
            var (a, b, d, e) = (At(0, 0), At(1, 0), At(1, 1), At(0, 1));
            shape.Triangles.AddRange([a, b, d, a, d, e]);
            shape.Cut(outline);
            painter.Shape(texture is not null ? new UISource(texture, null, null, default) : new UISource(null, null, this, default), shape.Triangles);
        }
        else if (Background == MapBackground.FromAbove) painter.Shape(new UISource(null, null, this, default), []); // asks for the first one

        var round = radius >= MathF.Min(max.X - min.X, max.Y - min.Y) / 2 - .5f;
        Vector2 Inside(Vector2 at, float edge, out bool outside)
        {
            var half = Vector2.Max((max - min) / 2 - new Vector2(edge), Vector2.One);
            var from = at - frame.Centre;
            outside = round ? from.Length() > MathF.Min(half.X, half.Y) : MathF.Abs(from.X) > half.X || MathF.Abs(from.Y) > half.Y;
            if (!outside) return at;
            return frame.Centre + (round ? Vector2.Normalize(from) * MathF.Min(half.X, half.Y) : from * MathF.Min(half.X / MathF.Max(MathF.Abs(from.X), 1e-3f), half.Y / MathF.Max(MathF.Abs(from.Y), 1e-3f)));
        }

        foreach (var marker in Marker.Near(Entity!.Scene!, new(frame.At.X, frame.Height, frame.At.Y)))
        {
            if (!marker.OnMap || marker.Entity == Target && Target is not null) continue;
            var size = marker.Size * scale;
            var at = Inside(frame.Place(new(marker.Position.X, marker.Position.Z)), size * .6f, out var outside);
            if (outside && !marker.StaysAtEdge) continue;
            var turn = marker.Turns ? (BearingOf(marker.Entity!.Transform.WorldMatrix()) - frame.Bearing) * 180 / MathF.PI : 0;
            marker.Draw(painter, at, outside ? size * .8f : size, turn, outside ? .85f : 1);
        }

        if (ArrowSize > 0)
        {
            var size = ArrowSize * scale;
            var turn = (frame.Facing - frame.Bearing) * 180 / MathF.PI;
            Arrow(painter, frame.Centre, size + 4 * scale, new(.03f, .03f, .05f, .8f * ArrowColor.W), turn);
            Arrow(painter, frame.Centre, size, ArrowColor, turn);
        }
        if (BorderWidth > 0) painter.RectOutline(min, max, BorderColor, radius, BorderWidth * scale);
        if (North.Length > 0)
        {
            var size = 20 * scale;
            var at = Inside(frame.Centre + new Vector2(-MathF.Sin(frame.Bearing), -MathF.Cos(frame.Bearing)) * 1e5f, 0, out _);
            painter.Rect(at - new Vector2(size * .72f), at + new Vector2(size * .72f), new(.06f, .07f, .09f, 1), size);
            var width = painter.Measure(North, size);
            painter.Text(at - width / 2, North, size, Vector4.One, new TextLook { Bold = true, Font = CanvasFont });
        }
    }

    // A notched arrow head: two halves without inward corners.
    static void Arrow(IUIPainter painter, Vector2 at, float size, Vector4 color, float degrees)
    {
        var r = size / 2;
        var shape = new UIShape();
        foreach (var side in (ReadOnlySpan<int>)[-1, 1])
            shape.Triangles.AddRange(UIShape.Convex([at + new Vector2(0, -r), at + new Vector2(side * r * .75f, r), at + new Vector2(0, r * .55f)], color, .7f).Triangles);
        shape.Turn(at, degrees);
        painter.Shape(default, shape.Triangles);
    }
}

/// <summary>A strip that shows which way the player looks, with every <see cref="Marker"/> where it is around them.</summary>
public sealed class UICompass : UIElement
{
    public UICompass() => (Size, Anchor, Offset) = (new(760, 56), UIAnchor.Top, new(0, 24));

    /// <summary>How much of the way round shows at once, in degrees.</summary>
    [Range(30, 360)] public float Shows { get; set; } = 180;

    /// <summary>What stands for north, east, south and west, with commas between.</summary>
    public string Letters { get; set; } = "N,E,S,W";
    public float FontSize { get; set; } = 26;
    public Vector4 Color { get; set; } = Vector4.One;
    public Vector4 BackgroundColor { get; set; } = new(0, 0, 0, .35f);
    public float CornerRadius { get; set; } = 10;

    /// <summary>The bearing in figures under the middle.</summary>
    public bool ShowDegrees { get; set; }

    /// <summary>How far round something is from the way the camera looks: degrees, −180..180, to the right positive.</summary>
    internal static float Round(float degrees) => degrees - 360 * MathF.Floor((degrees + 180) / 360);

    internal void Draw(IUIPainter painter, float scale, Vector2 min, Vector2 max)
    {
        if (BackgroundColor.W > 0) painter.Rect(min, max, BackgroundColor, CornerRadius * scale);
        if (Entity?.Scene is not { } scene || Camera.MainIn(scene)?.Entity is not { } eye) return;
        var world = eye.Transform.WorldMatrix();
        var facing = UIMap.BearingOf(world) * 180 / MathF.PI;
        var (middle, shows) = ((min + max) / 2, Math.Clamp(Shows, 10, 360));
        var (each, height) = ((max.X - min.X) / shows, max.Y - min.Y);
        float Fade(float off) => Math.Clamp((1 - MathF.Abs(off) / (shows / 2)) * 5, 0, 1);
        var letters = Letters.Split(',');
        var look = new TextLook { Bold = true, Font = CanvasFont };
        for (var degrees = 0; degrees < 360; degrees += 15)
        {
            var off = Round(degrees - facing);
            if (MathF.Abs(off) > shows / 2) continue;
            var (x, ink) = (middle.X + off * each, Color with { W = Color.W * Fade(off) });
            if (degrees % 90 == 0 && degrees / 90 < letters.Length && letters[degrees / 90].Trim() is { Length: > 0 } letter)
            {
                var size = painter.Measure(letter, FontSize * scale, look);
                painter.Text(new(x - size.X / 2, middle.Y - size.Y / 2), letter, FontSize * scale, ink, look);
                continue;
            }
            var tall = height * (degrees % 45 == 0 ? .2f : .1f);
            painter.Rect(new(x - scale, middle.Y - tall), new(x + scale, middle.Y + tall), ink with { W = ink.W * .7f }, 0);
        }
        // Nearest last, over the rest.
        foreach (var marker in Marker.Near(scene, world.Translation).Where(m => m.OnCompass).OrderByDescending(m => Vector3.DistanceSquared(m.Position, world.Translation)))
        {
            var way = marker.Position - world.Translation;
            if (new Vector2(way.X, way.Z).Length() < .01f) continue;
            var off = Round(MathF.Atan2(way.X, -way.Z) * 180 / MathF.PI - facing);
            var outside = MathF.Abs(off) > shows / 2;
            if (outside && !marker.StaysAtEdge) continue;
            var size = MathF.Min(marker.Size * scale, height * .8f);
            var x = Math.Clamp(middle.X + off * each, min.X + size / 2, max.X - size / 2);
            marker.Draw(painter, new(x, middle.Y), outside ? size * .75f : size, 0, outside ? .6f : 1);
        }
        painter.Triangle(new(middle.X - 7 * scale, min.Y), new(middle.X + 7 * scale, min.Y), new(middle.X, min.Y + 9 * scale), Color);
        if (ShowDegrees)
        {
            var text = $"{(int)MathF.Round(facing + 360) % 360}°";
            var size = painter.Measure(text, FontSize * .7f * scale, look);
            painter.Text(new(middle.X - size.X / 2, max.Y + 4 * scale), text, FontSize * .7f * scale, Color, look);
        }
    }
}

/// <summary>Shows every <see cref="Marker"/> over the picture where it stands, with its name and how far it is, and points the way to those out of sight. Usually stretched over the screen.</summary>
public sealed class UIMarkers : UIElement
{
    public UIMarkers() => Anchor = UIAnchor.Stretch;

    /// <summary>How far in from the edges markers out of sight stay.</summary>
    public float EdgeGap { get; set; } = 60;
    public float FontSize { get; set; } = 20;
    public Vector4 TextColor { get; set; } = Vector4.One;
    public bool ShowNames { get; set; } = true;
    public bool ShowDistance { get; set; } = true;

    /// <summary>Closer than this, in metres, a marker fades away: the player is there.</summary>
    public float FadesWithin { get; set; } = 2;

    internal static string Far(float metres) => metres < 1000 ? $"{MathF.Round(metres):0} m" : $"{metres / 1000:0.0} km";

    /// <summary>Where a place shows inside a rectangle, and whether it had to be brought in from outside it (or from behind the camera).</summary>
    internal static (Vector2 At, bool Outside) Place(Vector3 world, in Matrix4x4 viewProjection, Vector2 min, Vector2 size, float gap)
    {
        var clip = Vector4.Transform(new Vector4(world, 1), viewProjection);
        var from = new Vector2(clip.X, -clip.Y) / MathF.Max(MathF.Abs(clip.W), 1e-4f) * size / 2;
        // Behind: the projection has it on the wrong side, and it always belongs at the edge.
        var behind = clip.W <= 1e-4f;
        var half = Vector2.Max(size / 2 - new Vector2(gap), Vector2.One);
        if (!behind && MathF.Abs(from.X) <= size.X / 2 && MathF.Abs(from.Y) <= size.Y / 2) return (min + size / 2 + from, false);
        if (from.Length() < 1e-3f) from = new(0, 1);
        return (min + size / 2 + from * MathF.Min(half.X / MathF.Max(MathF.Abs(from.X), 1e-3f), half.Y / MathF.Max(MathF.Abs(from.Y), 1e-3f)), true);
    }

    /// <summary>The nearest place along the edge that isn't on top of another marker waiting there, or null when that is too far off to mean anything.</summary>
    internal static Vector2? Room(List<Vector2> taken, Vector2 at, Vector2 min, Vector2 size, float gap, float apart)
    {
        // Down the sides, along the top and bottom.
        var side = at.X <= min.X + gap + 1 || at.X >= min.X + size.X - gap - 1;
        var along = side ? Vector2.UnitY : Vector2.UnitX;
        for (var n = 0; n <= 8; n++)
        {
            var to = at + along * (apart * .5f * ((n + 1) / 2) * (n % 2 == 0 ? -1 : 1));
            if (to.X < min.X + gap - 1 || to.X > min.X + size.X - gap + 1 || to.Y < min.Y + gap - 1 || to.Y > min.Y + size.Y - gap + 1) continue;
            if (taken.All(t => Vector2.Distance(t, to) >= apart * .99f)) return to;
        }
        return null;
    }

    internal void Draw(IUIPainter painter, float scale, Vector2 min, Vector2 max)
    {
        if (Entity?.Scene is not { } scene || Camera.MainIn(scene) is not { } camera) return;
        var size = max - min;
        if (size.X < 1 || size.Y < 1) return;
        var eye = camera.Entity!.Transform.WorldMatrix().Translation;
        var viewProjection = camera.View() * camera.Projection(size.X / size.Y);
        var look = new TextLook { Font = CanvasFont, Outline = 2 * scale, OutlineColor = new(0, 0, 0, .6f) };
        // Nearest first for the places at the edge, and drawn last, over the rest.
        var placed = new List<(Marker Marker, float Far, Vector2 At, Vector2 To, bool Outside)>();
        var waiting = new List<Vector2>();
        foreach (var (marker, far) in Marker.Near(scene, eye).Where(m => m.OnScreen).Select(m => (m, Vector3.Distance(m.Position + new Vector3(0, m.Height, 0), eye))).OrderBy(m => m.Item2))
        {
            var (to, outside) = Place(marker.Position + new Vector3(0, marker.Height, 0), viewProjection, min, size, EdgeGap * scale);
            if (outside && !marker.StaysAtEdge) continue;
            var at = to;
            if (outside && Room(waiting, to, min, size, EdgeGap * scale, (marker.Size * 1.3f + (ShowDistance ? FontSize * 1.3f : 0)) * scale) is { } free) waiting.Add(at = free);
            else if (outside) continue;
            placed.Add((marker, far, at, to, outside));
        }
        for (var i = placed.Count - 1; i >= 0; i--)
        {
            var (marker, far, at, to, outside) = placed[i];
            var alpha = FadesWithin <= 0 ? 1 : Math.Clamp((far - FadesWithin) / MathF.Max(FadesWithin * .5f, .01f), 0, 1);
            if (alpha <= 0) continue;
            var drawn = marker.Size * scale * 1.3f;
            marker.Draw(painter, at, drawn, 0, alpha);
            if (outside)
            {
                var way = Vector2.Normalize(to - (min + size / 2));
                Marker.DrawShape(painter, MarkerShape.Triangle, at + way * drawn * .95f, drawn * .5f, marker.Color with { W = marker.Color.W * alpha }, MathF.Atan2(way.X, -way.Y) * 180 / MathF.PI);
            }
            var y = at.Y + drawn * .7f;
            void Line(string text, float share, float strength)
            {
                var tall = FontSize * scale * share;
                var wide = painter.Measure(text, tall, look);
                painter.Text(new(Math.Clamp(at.X - wide.X / 2, min.X + 4 * scale, MathF.Max(min.X + 4 * scale, max.X - wide.X - 4 * scale)), y), text, tall, TextColor with { W = TextColor.W * strength * alpha }, look);
                y += tall * 1.15f;
            }
            if (ShowNames && marker.Label.Length > 0 && !outside) Line(marker.Label, 1, 1);
            if (ShowDistance) Line(Far(far), .85f, .85f);
        }
    }
}
