using System.Numerics;

namespace Geewiz.Editor.Builtins;

/// <summary>The Inspector for a <see cref="StreamedWorld"/>: its settings and a map of its cells, which shows what is in the game while it plays.</summary>
public static class StreamedWorldInspector
{
    static readonly Vector4 There = new(.35f, .8f, .45f, 1), Coming = new(.95f, .75f, .25f, 1), Away = new(.3f, .42f, .62f, 1), Eye = new(1, 1, 1, 1);

    [ComponentInspector(typeof(StreamedWorld))]
    public static void Draw(Gui gui, IEditorContext editor, StreamedWorld world, MemberEditor members)
    {
        void Field(string name) => members.Draw(gui, editor, world, ReflectionInspector.Members(typeof(StreamedWorld)).First(m => m.Name == name));
        Field(nameof(StreamedWorld.CellSize));
        Field(nameof(StreamedWorld.Distance));
        Field(nameof(StreamedWorld.LookAhead));
        Field(nameof(StreamedWorld.ObjectsPerFrame));
        Field(nameof(StreamedWorld.KeepChanges));
        Field(nameof(StreamedWorld.FarView));
        if (world.FarView) { Field(nameof(StreamedWorld.FarDetail)); Field(nameof(StreamedWorld.FarSmallest)); }

        var cells = CellsOf(world);
        if (cells.Count == 0) { gui.Text("Put the world's objects under this one: they are cut into cells when the game starts.", TextTone.Muted); return; }
        gui.Text(world.IsCut ? $"{world.CellsLoaded} of {cells.Count} cells are in the game" : $"{cells.Sum(c => c.Objects)} objects in {cells.Count} cells, up to {cells.Max(c => c.Objects)} in one", TextTone.Muted);
        Map(gui, world, cells);
    }

    readonly record struct Square(Vector2 Min, Vector2 Max, int Objects, StreamedCellState? State);

    static StreamedWorld? _of;
    static long _at;
    static List<Square> _squares = [];

    /// <summary>The cells as they are, or as they would be: worked out again twice a second at most, since that goes through every object.</summary>
    static List<Square> CellsOf(StreamedWorld world)
    {
        if (world.IsCut) return [.. world.CellStates().Select(c => new Square(new(c.Box.Min.X, c.Box.Min.Z), new(c.Box.Max.X, c.Box.Max.Z), c.Objects, c.State))];
        if (_of == world && Environment.TickCount64 - _at < 500) return _squares;
        (_of, _at) = (world, Environment.TickCount64);
        return _squares = [.. world.Plans().Select(p => { var (corner, width) = world.SquareOf(p); return new Square(corner, corner + new Vector2(width), p.Objects, null); })];
    }

    static void Map(Gui gui, StreamedWorld world, List<Square> cells)
    {
        var (min, max) = (new Vector2(float.MaxValue), new Vector2(float.MinValue));
        foreach (var cell in cells) (min, max) = (Vector2.Min(min, cell.Min), Vector2.Max(max, cell.Max));
        var eyes = world.Entity?.Scene is { } scene ? scene.Active<Camera>().Where(c => c is { Enabled: true, OnlyInPictures: false }).Select(c => c.Entity!.Transform.WorldPosition()).ToList() : [];
        var size = gui.Canvas("##streamed-map", 180);
        var scale = MathF.Min((size.X - 8) / MathF.Max(max.X - min.X, 1), (size.Y - 8) / MathF.Max(max.Y - min.Y, 1));
        var origin = (size - (max - min) * scale) / 2;
        Vector2 At(Vector2 place) => origin + (place - min) * scale;
        var most = MathF.Max(cells.Max(c => c.Objects), 1);
        foreach (var cell in cells.OrderByDescending(c => c.Max.X - c.Min.X))
        {
            var colour = cell.State switch { StreamedCellState.Here => There, StreamedCellState.Away or null => Away, _ => Coming };
            gui.OverlayRect(At(cell.Min) + new Vector2(.5f), At(cell.Max) - new Vector2(.5f), colour with { W = cell.State is null ? .25f + .7f * cell.Objects / most : .75f });
        }
        foreach (var eye in eyes)
        {
            var at = At(new(eye.X, eye.Z));
            if (at.X < 0 || at.Y < 0 || at.X > size.X || at.Y > size.Y) continue;
            gui.OverlayRect(at - new Vector2(3), at + new Vector2(3), Eye, 3);
        }
        gui.Tooltip("The world from above, north up. Brighter: more objects. While playing, green cells are in the game, yellow ones on their way, and the white dot is the camera");
    }

    /// <summary>In the Scene view: the cells on the ground, and how near the camera has to come to the middle of the view's own.</summary>
    internal static void AddLines(Entity entity, Action<Vector3, Vector3, Vector4> line)
    {
        if (entity.Get<StreamedWorld>() is not { } world) return;
        var y = entity.Transform.WorldPosition().Y + .05f;
        foreach (var cell in CellsOf(world))
        {
            var colour = (cell.State is StreamedCellState.Here ? There : Away) with { W = .8f };
            Vector3 a = new(cell.Min.X, y, cell.Min.Y), b = new(cell.Max.X, y, cell.Min.Y), c = new(cell.Max.X, y, cell.Max.Y), d = new(cell.Min.X, y, cell.Max.Y);
            line(a, b, colour); line(b, c, colour); line(c, d, colour); line(d, a, colour);
        }
        foreach (var camera in entity.Scene?.Active<Camera>().Where(c => c is { Enabled: true, OnlyInPictures: false }) ?? [])
        {
            var at = camera.Entity!.Transform.WorldPosition() with { Y = y };
            Vector3 Point(int i) { var (sin, cos) = MathF.SinCos(i * MathF.Tau / 64); return at + new Vector3(cos, 0, sin) * world.Distance; }
            for (var i = 0; i < 64; i++) line(Point(i), Point(i + 1), There with { W = .6f });
        }
    }

    [MenuItem("GameObject/Streamed World", Order = 235)]
    static void Create(IEditorContext editor) => CreateWorld(editor);

    /// <summary>A streamed world round the objects that are selected, or an empty one.</summary>
    public static Entity CreateWorld(IEditorContext editor)
    {
        var chosen = editor.Selection.Objects.OfType<Entity>().Where(e => e.Scene == editor.Scenes.Active).ToList();
        var tops = chosen.Where(e => !chosen.Any(other => other != e && other.SelfAndDescendants().Contains(e))).ToList();
        using var _ = editor.Undo.BeginGroup("Create Streamed World");
        var world = editor.Scenes.CreateEntity("Streamed World", null, e => e.Add(new StreamedWorld()));
        if (tops.Count > 0) editor.Scenes.SetParent(tops, world);
        editor.Selection.Select(world);
        return world;
    }
}
