using System.Numerics;

namespace Geewiz.Editor.Builtins;

public enum TileTool { Off, Paint, Erase, Box, Fill, Pick }

/// <summary>Painting the selected <see cref="Tilemap"/> in the Scene view: tiles chosen in the Inspector go where the mouse is dragged. Each stroke is one undo.</summary>
public static class TilemapTools
{
    /// <summary>A rectangle of tiles to paint with, from the bottom left, a row at a time.</summary>
    public sealed record Stamp(int Width, int Height, int[] Tiles)
    {
        public static readonly Stamp First = new(1, 1, [0]);
        public int At(int x, int y) => Tiles[Mod(y, Height) * Width + Mod(x, Width)];
        static int Mod(int v, int n) => (v % n + n) % n;
    }

    [ThreadStatic] static TileTool _tool;
    [ThreadStatic] static Stamp? _stamp;
    [ThreadStatic] static bool _wasDown;
    [ThreadStatic] static Tilemap? _on;
    [ThreadStatic] static List<string>? _before;
    [ThreadStatic] static (int X, int Y) _anchor, _last;

    public static TileTool Tool { get => _tool; set => _tool = value; }

    /// <summary>What is painted with, unless <see cref="AutoTile"/> says otherwise.</summary>
    public static Stamp Brush { get => _stamp ?? Stamp.First; set { _stamp = value; AutoTile = -1; } }

    /// <summary>Tiles or an auto tile have been chosen since the editor started.</summary>
    public static bool HasChosen => _stamp is not null || AutoTile >= 0;

    /// <summary>The sheet's auto tile that is painted with, or -1.</summary>
    [ThreadStatic] static int _autoPlusOne;
    public static int AutoTile { get => _autoPlusOne - 1; set => _autoPlusOne = value + 1; }

    /// <summary><see cref="Tilemap.FlippedX"/> and the like, added to what is painted.</summary>
    [ThreadStatic] static int _flips;
    public static int Flips { get => _flips; set => _flips = value; }

    public static (int X, int Y)? Hovered { get; private set; }

    static readonly Vector4 PaintTint = new(.45f, .95f, .5f, 1), EraseTint = new(1, .4f, .35f, 1), BoxTint = new(.5f, .75f, 1, 1), PickTint = new(1, .85f, .3f, 1);

    /// <summary>Every frame. True while it has the mouse.</summary>
    public static bool Update(Gui gui, IEditorContext editor, IEnumerable<Entity> selected, ViewportInput input, Vector2 size, Matrix4x4 viewProjection)
    {
        var map = selected.Select(e => e.Get<Tilemap>()).FirstOrDefault(m => m is { Enabled: true });
        if (map != _on || map is null || _tool == TileTool.Off || editor.PlayMode.State != PlayState.Editing)
        {
            Finish(editor);
            _on = map;
            if (map is null || _tool == TileTool.Off || editor.PlayMode.State != PlayState.Editing) { Hovered = null; _wasDown = input.LeftDown; return false; }
        }
        var cell = input.Hovered || _before is not null ? CellUnder(map, SceneRenderer.ScreenRay(input.MousePosition, size, viewProjection)) : null;
        Hovered = cell;
        var pressed = input.LeftDown && !_wasDown && input.Hovered && !input.Modifiers.HasFlag(KeyModifiers.Shift);
        _wasDown = input.LeftDown;

        if (pressed && cell is { } start)
        {
            if (_tool == TileTool.Pick) { Pick(map, start); return true; }
            (_before, _anchor, _last) = (map.Rows, start, start);
            if (_tool == TileTool.Fill) { Flood(map, start); Finish(editor); return true; }
            if (_tool != TileTool.Box) Dab(map, start);
        }
        var used = _before is not null;
        if (_before is not null && input.LeftDown && cell is { } over)
        {
            if (_tool != TileTool.Box) foreach (var between in Line(_last, over).Skip(1)) Dab(map, between);
            _last = over;
        }
        if (_before is not null && !input.LeftDown)
        {
            if (_tool == TileTool.Box) Box(map, _anchor, _last);
            Finish(editor);
        }
        if (cell is { } at) Draw(gui, map, at, size, viewProjection);
        return used;
    }

    static (int X, int Y)? CellUnder(Tilemap map, Ray ray)
    {
        if (map.Entity is not { } entity) return null;
        var world = entity.Transform.WorldMatrix();
        var face = Vector3.TransformNormal(Vector3.UnitZ, world);
        var against = Vector3.Dot(ray.Direction, face);
        if (MathF.Abs(against) < 1e-6f) return null;
        var t = Vector3.Dot(world.Translation - ray.Origin, face) / against;
        return t > 0 ? map.CellAt(ray.At(t)) : null;
    }

    /// <summary>What a cell gets when it is painted, as part of a stroke that began at <paramref name="from"/>.</summary>
    static void Put(Tilemap map, (int X, int Y) cell, (int X, int Y) from)
    {
        if (AutoTile >= 0) { map.SetAuto(cell.X, cell.Y, AutoTile); return; }
        var tile = Brush.At(cell.X - from.X, cell.Y - from.Y);
        if (tile >= 0) map.Set(cell.X, cell.Y, tile + Flips);
    }

    /// <summary>The brush once, with its bottom left at a cell; it stays in step with where the stroke began.</summary>
    static void Dab(Tilemap map, (int X, int Y) at)
    {
        if (_tool == TileTool.Erase) { map.Clear(at); return; }
        var (w, h) = AutoTile >= 0 ? (1, 1) : (Brush.Width, Brush.Height);
        for (var y = 0; y < h; y++) for (var x = 0; x < w; x++) Put(map, (at.X + x, at.Y + y), _anchor);
    }

    public static void Box(Tilemap map, (int X, int Y) a, (int X, int Y) b)
    {
        var from = (X: Math.Min(a.X, b.X), Y: Math.Min(a.Y, b.Y));
        for (var y = from.Y; y <= Math.Max(a.Y, b.Y); y++) for (var x = from.X; x <= Math.Max(a.X, b.X); x++) Put(map, (x, y), from);
    }

    /// <summary>Fills cells that are the same as one and touch it, no further out than what is painted.</summary>
    public static void Flood(Tilemap map, (int X, int Y) start)
    {
        var was = map.Raw(start.X, start.Y);
        var e = map.Extent;
        bool Inside((int X, int Y) c) => c.X >= e.X0 && c.X < e.X1 && c.Y >= e.Y0 && c.Y < e.Y1;
        if (!Inside(start)) return;
        var found = new HashSet<(int X, int Y)> { start };
        var next = new Queue<(int X, int Y)>(found);
        while (next.TryDequeue(out var c))
            foreach (var n in new[] { (c.X + 1, c.Y), (c.X - 1, c.Y), (c.X, c.Y + 1), (c.X, c.Y - 1) })
                if (Inside(n) && map.Raw(n.Item1, n.Item2) == was && found.Add(n)) next.Enqueue(n);
        foreach (var c in found) Put(map, c, start);
    }

    static void Pick(Tilemap map, (int X, int Y) cell)
    {
        if (map.AutoAt(cell.X, cell.Y) is >= 0 and var auto) AutoTile = auto;
        else if (map.Raw(cell.X, cell.Y) is >= 0 and var raw) (Brush, Flips) = (new(1, 1, [map[cell.X, cell.Y]]), raw - map[cell.X, cell.Y]);
        else return;
        _tool = TileTool.Paint;
    }

    static IEnumerable<(int X, int Y)> Line((int X, int Y) a, (int X, int Y) b)
    {
        var steps = Math.Max(Math.Abs(b.X - a.X), Math.Abs(b.Y - a.Y));
        for (var i = 0; i <= steps; i++) yield return steps == 0 ? a : (a.X + (int)MathF.Round((b.X - a.X) * (float)i / steps), a.Y + (int)MathF.Round((b.Y - a.Y) * (float)i / steps));
    }

    static void Finish(IEditorContext editor)
    {
        if (_before is not { } before || _on is not { } map) { _before = null; return; }
        _before = null;
        Record(editor, map, before, _tool == TileTool.Erase ? "Erase Tiles" : "Paint Tiles");
    }

    /// <summary>Makes what has been done to a map since <paramref name="before"/> one step to undo.</summary>
    public static void Record(IEditorContext editor, Tilemap map, List<string> before, string name)
    {
        var after = map.Rows;
        if (after.SequenceEqual(before)) return;
        editor.Undo.Record(new UndoableAction(name, () => map.Rows = after, () => map.Rows = before));
        editor.Undo.BreakMerge();
        editor.Scenes.MarkDirty();
    }

    static void Draw(Gui gui, Tilemap map, (int X, int Y) cell, Vector2 size, Matrix4x4 viewProjection)
    {
        var (from, to) = (cell, cell);
        if (_tool == TileTool.Box && _before is not null) (from, to) = ((Math.Min(_anchor.X, cell.X), Math.Min(_anchor.Y, cell.Y)), (Math.Max(_anchor.X, cell.X), Math.Max(_anchor.Y, cell.Y)));
        else if (_tool == TileTool.Paint && AutoTile < 0) to = (cell.X + Brush.Width - 1, cell.Y + Brush.Height - 1);
        var tint = _tool switch { TileTool.Erase => EraseTint, TileTool.Box or TileTool.Fill => BoxTint, TileTool.Pick => PickTint, _ => PaintTint };
        var world = map.Entity!.Transform.WorldMatrix();
        var points = new Vector2[4];
        (int X, int Y)[] corners = [from, (to.X + 1, from.Y), (to.X + 1, to.Y + 1), (from.X, to.Y + 1)];
        for (var i = 0; i < 4; i++)
            if (!GizmoMath.TryProject(Vector3.Transform(new Vector3(corners[i].X * map.CellSize.X, corners[i].Y * map.CellSize.Y, 0), world), viewProjection, size, out points[i])) return;
        gui.OverlayPolygon(points, tint with { W = .22f });
        gui.OverlayPolyline(points, tint, closed: true, thickness: 2);
    }
}
