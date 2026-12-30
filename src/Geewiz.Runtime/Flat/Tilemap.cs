using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>What a <see cref="Tilemap"/>'s tiles are to things that move.</summary>
public enum TileSolid
{
    /// <summary>Only a picture.</summary>
    No,
    Yes,
    /// <summary>Platforms: a <see cref="PlatformerMovement"/> jumps up through them and lands on top. To anything else they are solid all round.</summary>
    OneWay,
}

/// <summary>
/// A level made of tiles from a <see cref="SpriteSheet"/>, painted in the Scene view and drawn by the Mesh Renderer beside it. The cell (0, 0) has its bottom left corner at the
/// object's position; cells go on in every direction as far as they are painted.
/// <code>
/// map.Set(3, 0, tile: 12);
/// map.SetAuto(4, 0, 0);                       // the sheet's first auto tile: it joins up with its neighbours
/// if (map.IsSolid(map.CellAt(hand))) map.Clear(map.CellAt(hand));    // dig
/// </code>
/// </summary>
public sealed class Tilemap : Component, IDrawOrder
{
    /// <summary>No tile.</summary>
    public const int None = -1;
    /// <summary>Added to a tile's number: it is mirrored left to right, top to bottom, or lies on its side.</summary>
    public const int FlippedX = 1 << 20, FlippedY = 1 << 21, Turned = 1 << 22;
    const int Auto = 1 << 24, Picture = (1 << 20) - 1;

    public SpriteSheet? Sheet { get; set { if (field != value) { field = value; Changed(); } } }
    public Vector4 Color { get; set; } = Vector4.One;

    /// <summary>Higher is drawn over lower.</summary>
    public int Order { get; set; }

    public TileSolid Solid { get; set { if (field != value) { field = value; Changed(); } } } = TileSolid.Yes;
    [HideIf(nameof(Solid), TileSolid.No), Range(0, 1)] public float Friction { get; set; } = .5f;

    /// <summary>A tile that is the first picture of one of the sheet's animations plays it: water, torches.</summary>
    public bool Animated { get; set; } = true;

    /// <summary>Lights and shadows of the scene fall on it.</summary>
    public bool Lit { get; set; }

    readonly Dictionary<(int X, int Y), int> _cells = [];

    /// <summary>Goes up with every change.</summary>
    [JsonIgnore, Hide] public int Revision { get; private set; }
    void Changed() { Revision++; _mesh = null; _boxes = null; _extent = null; }

    // ---------------------------------------------------------------- tiles

    [JsonIgnore, Hide] public int Count => _cells.Count;

    /// <summary>Every painted cell and what is kept in it.</summary>
    [JsonIgnore, Hide] public IReadOnlyDictionary<(int X, int Y), int> Cells => _cells;

    /// <summary>The picture shown in a cell, or <see cref="None"/>.</summary>
    [JsonIgnore, Hide] public int this[int x, int y] => _cells.TryGetValue((x, y), out var value) ? Resolve(x, y, value) & Picture : None;

    /// <summary>Paints a cell: a picture's number, with <see cref="FlippedX"/> and the like added if wanted. <see cref="None"/> clears it.</summary>
    public void Set(int x, int y, int tile) => Put(x, y, tile);
    public void Set((int X, int Y) cell, int tile) => Put(cell.X, cell.Y, tile);

    /// <summary>Paints a cell with one of the sheet's <see cref="SpriteSheet.AutoTiles"/>: it and its neighbours show whichever tile joins them up.</summary>
    public void SetAuto(int x, int y, int auto) => Put(x, y, auto < 0 ? None : Auto + auto);

    public void Clear(int x, int y) => Put(x, y, None);
    public void Clear((int X, int Y) cell) => Put(cell.X, cell.Y, None);
    public void ClearAll() { if (_cells.Count > 0) { _cells.Clear(); Changed(); } }

    /// <summary>What is kept in a cell as it is, to put back with <see cref="Put"/>.</summary>
    public int Raw(int x, int y) => _cells.GetValueOrDefault((x, y), None);

    public void Put(int x, int y, int raw)
    {
        if (raw < 0 ? _cells.Remove((x, y)) : !(_cells.TryGetValue((x, y), out var had) && had == raw))
        {
            if (raw >= 0) _cells[(x, y)] = raw;
            Changed();
        }
    }

    /// <summary>The auto tile a cell was painted with, or -1.</summary>
    public int AutoAt(int x, int y) => _cells.TryGetValue((x, y), out var raw) && raw >= Auto ? raw - Auto : -1;

    int Resolve(int x, int y, int raw)
    {
        if (raw < Auto) return raw;
        var auto = Sheet?.AutoTiles.ElementAtOrDefault(raw - Auto);
        if (auto is null) return 0;
        bool Same(int dx, int dy) => _cells.TryGetValue((x + dx, y + dy), out var other) && other == raw;
        return Math.Max(0, auto.TileFor((Same(0, 1) ? 1 : 0) + (Same(1, 0) ? 2 : 0) + (Same(0, -1) ? 4 : 0) + (Same(-1, 0) ? 8 : 0)));
    }

    /// <summary>The cells as a scene keeps them: a line for each row, "y x: 3 3 3*5 12", with a bar where there is a gap.</summary>
    [Hide]
    public List<string> Rows
    {
        get
        {
            var rows = new List<string>();
            foreach (var row in _cells.GroupBy(c => c.Key.Y).OrderByDescending(r => r.Key))
            {
                var line = new StringBuilder();
                var cells = row.OrderBy(c => c.Key.X).ToList();
                line.Append(CultureInfo.InvariantCulture, $"{row.Key} {cells[0].Key.X}:");
                for (var i = 0; i < cells.Count;)
                {
                    if (i > 0 && cells[i].Key.X != cells[i - 1].Key.X + 1) line.Append(CultureInfo.InvariantCulture, $" |{cells[i].Key.X}");
                    var n = 1;
                    while (i + n < cells.Count && cells[i + n].Key.X == cells[i].Key.X + n && cells[i + n].Value == cells[i].Value) n++;
                    line.Append(CultureInfo.InvariantCulture, $" {cells[i].Value}");
                    if (n > 1) line.Append(CultureInfo.InvariantCulture, $"*{n}");
                    i += n;
                }
                rows.Add(line.ToString());
            }
            return rows;
        }
        set
        {
            _cells.Clear();
            foreach (var line in value ?? [])
            {
                var colon = line.IndexOf(':');
                var head = colon < 0 ? [] : line[..colon].Split(' ');
                if (head.Length != 2 || !int.TryParse(head[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var y) || !int.TryParse(head[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var x)) continue;
                foreach (var word in line[(colon + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries))
                {
                    if (word[0] == '|') { if (int.TryParse(word.AsSpan(1), NumberStyles.Integer, CultureInfo.InvariantCulture, out var to)) x = to; continue; }
                    var star = word.IndexOf('*');
                    if (!int.TryParse(star < 0 ? word : word[..star], NumberStyles.Integer, CultureInfo.InvariantCulture, out var tile)) continue;
                    var n = star > 0 && int.TryParse(word.AsSpan(star + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out var many) ? Math.Clamp(many, 1, 100_000) : 1;
                    for (var i = 0; i < n; i++, x++) if (tile >= 0) _cells[(x, y)] = tile;
                }
            }
            Changed();
        }
    }

    // ---------------------------------------------------------------- places

    /// <summary>The size of a cell in metres, before the object's own scale.</summary>
    [JsonIgnore, Hide] public Vector2 CellSize => Sheet?.CellSize ?? Vector2.One;

    Matrix4x4 World => Entity?.Transform.WorldMatrix() ?? Matrix4x4.Identity;

    public (int X, int Y) CellAt(Vector3 world)
    {
        var local = Matrix4x4.Invert(World, out var inverse) ? Vector3.Transform(world, inverse) : world;
        var size = CellSize;
        return ((int)MathF.Floor(local.X / size.X), (int)MathF.Floor(local.Y / size.Y));
    }

    /// <summary>The middle of a cell in the world.</summary>
    public Vector3 WorldOf(int x, int y) => Vector3.Transform(new Vector3((x + .5f) * CellSize.X, (y + .5f) * CellSize.Y, 0), World);
    public Vector3 WorldOf((int X, int Y) cell) => WorldOf(cell.X, cell.Y);

    /// <summary>Whether things bump into a cell (or land on it).</summary>
    public bool IsSolid(int x, int y) => Solid != TileSolid.No && this[x, y] is >= 0 and var tile && Sheet?.OpenTiles.Contains(tile) != true;
    public bool IsSolid((int X, int Y) cell) => IsSolid(cell.X, cell.Y);

    (int X0, int Y0, int X1, int Y1)? _extent;

    /// <summary>The painted cells' corner nearest the bottom left, and the one just past the top right.</summary>
    [JsonIgnore, Hide]
    public (int X0, int Y0, int X1, int Y1) Extent
    {
        get
        {
            if (_extent is { } known) return known;
            if (_cells.Count == 0) return (0, 0, 0, 0);
            var (x0, y0, x1, y1) = (int.MaxValue, int.MaxValue, int.MinValue, int.MinValue);
            foreach (var cell in _cells.Keys) (x0, y0, x1, y1) = (Math.Min(x0, cell.X), Math.Min(y0, cell.Y), Math.Max(x1, cell.X + 1), Math.Max(y1, cell.Y + 1));
            _extent = (x0, y0, x1, y1);
            return (x0, y0, x1, y1);
        }
    }

    /// <summary>The painted part in the world, seen from the front.</summary>
    public (Vector2 Min, Vector2 Max) WorldArea()
    {
        var e = Extent;
        var (a, b) = (Vector3.Transform(new Vector3(e.X0 * CellSize.X, e.Y0 * CellSize.Y, 0), World), Vector3.Transform(new Vector3(e.X1 * CellSize.X, e.Y1 * CellSize.Y, 0), World));
        return (new(MathF.Min(a.X, b.X), MathF.Min(a.Y, b.Y)), new(MathF.Max(a.X, b.X), MathF.Max(a.Y, b.Y)));
    }

    // ---------------------------------------------------------------- drawing

    Mesh? _mesh;
    long _shownStep;
    Texture? _drawnWith;
    int _sheetLook;

    internal Mesh MeshOn(MeshRenderer renderer)
    {
        var sheet = Sheet;
        FlatLook.Set(renderer, sheet?.Image, sheet, Color, sheet?.SharpPixels ?? false, Lit, default);
        var moving = Animated && sheet is not null ? sheet.Animations.Where(a => a.Frames.Count > 1 && a.Loops).ToList() : [];
        // Which frame each of the sheet's animations is at: the mesh is made again when one of them moves on and there is a tile that shows it.
        var step = 17L;
        foreach (var animation in moving) step = step * 1009 + animation.StepAt(Time.Elapsed);
        var look = sheet is null ? 0 : HashCode.Combine(sheet.CellWidth, sheet.CellHeight, sheet.Margin, sheet.Spacing, sheet.PixelsPerMetre, sheet.AutoTiles.Sum(a => HashCode.Combine(a.Tiles.Count, a.Tiles.Sum(t => t * 31))));
        if (_mesh is not null && (step == _shownStep || !_moves) && ReferenceEquals(sheet?.Picture, _drawnWith) && look == _sheetLook) return _mesh;
        if (look != _sheetLook) { _boxes = null; Revision++; }
        (_shownStep, _drawnWith, _sheetLook, _moves) = (step, sheet?.Picture, look, false);

        var size = CellSize;
        var flat = new FlatMesh();
        var known = new Dictionary<int, (Vector2, Vector2)>();
        foreach (var ((x, y), raw) in _cells)
        {
            var value = Resolve(x, y, raw);
            var tile = value & Picture;
            foreach (var animation in moving)
                if (animation.Frames[0] == tile) { tile = animation.Frames[animation.StepAt(Time.Elapsed)]; _moves = true; break; }
            if (!known.TryGetValue(tile, out var place)) known[tile] = place = sheet?.CoordinatesOf(tile) ?? (new(0, 1), new(1, 0));
            var (from, to) = place;
            if ((value & FlippedX) != 0) (from.X, to.X) = (to.X, from.X);
            if ((value & FlippedY) != 0) (from.Y, to.Y) = (to.Y, from.Y);
            flat.Add(new Vector2(x, y) * size, new Vector2(x + 1, y + 1) * size, from, to, (value & Turned) != 0);
        }
        return _mesh = flat.ToMesh("Tilemap");
    }
    bool _moves;

    // ---------------------------------------------------------------- what it is to physics

    List<(Vector2 Min, Vector2 Max)>? _boxes;

    /// <summary>The solid cells as few boxes as a quick look finds, in the object's own metres: rows of them first, then equal rows on top of each other.</summary>
    public IReadOnlyList<(Vector2 Min, Vector2 Max)> SolidBoxes()
    {
        if (_boxes is { } known) return known;
        var size = CellSize;
        var boxes = new List<(Vector2, Vector2)>();
        var open = new Dictionary<(int From, int To), int>();           // rows still growing upwards: where they are, and the height they began at
        void Close((int From, int To) run, int bottom, int top) => boxes.Add((new Vector2(run.From, bottom) * size, new Vector2(run.To, top) * size));
        if (Solid != TileSolid.No && _cells.Count > 0)
        {
            var rows = _cells.Keys.Where(c => IsSolid(c.X, c.Y)).GroupBy(c => c.Y).ToDictionary(r => r.Key, r => r.Select(c => c.X).Order().ToList());
            var e = Extent;
            for (var y = e.Y0; y <= e.Y1; y++)
            {
                var runs = new HashSet<(int, int)>();
                if (rows.TryGetValue(y, out var xs))
                    for (var i = 0; i < xs.Count;)
                    {
                        var n = 1;
                        while (i + n < xs.Count && xs[i + n] == xs[i] + n) n++;
                        runs.Add((xs[i], xs[i] + n));
                        i += n;
                    }
                foreach (var (run, bottom) in open.Where(o => !runs.Contains(o.Key)).ToList()) { Close(run, bottom, y); open.Remove(run); }
                foreach (var run in runs) open.TryAdd(run, y);
            }
        }
        return _boxes = boxes;
    }

    /// <summary>The top of the highest one-way tile a pair of feet would come down on, going from one height to another (all in the world), or null.</summary>
    internal float? TopBetween(float x, float halfWidth, float from, float to)
    {
        if (Solid != TileSolid.OneWay || _cells.Count == 0) return null;
        var world = World;
        var (scale, origin) = (new Vector2(world.M11, world.M22) * CellSize, new Vector2(world.M41, world.M42));
        if (scale.X <= 0 || scale.Y <= 0) return null;                  // (turned round: it is no platform then)
        var (x0, x1) = ((int)MathF.Floor((x - halfWidth - origin.X) / scale.X), (int)MathF.Floor((x + halfWidth - origin.X) / scale.X));
        for (var y = (int)MathF.Floor((from - origin.Y) / scale.Y + 1e-3f) ; origin.Y + y * scale.Y >= to - 1e-4f; y--)
            for (var at = x0; at <= x1; at++)
                if (IsSolid(at, y - 1) && !IsSolid(at, y)) return origin.Y + y * scale.Y;
        return null;
    }
}

/// <summary>
/// Makes the solid thing it is on a platform that a <see cref="PlatformerMovement"/> jumps up through, lands on, rides along with, and drops off by holding down and jumping. Put it on
/// anything with a box collider: a plank, a lift, a cloud.
/// </summary>
public sealed class OneWayPlatform : Component
{
    /// <summary>Its top and how far it reaches to each side, from its box colliders.</summary>
    internal (float Left, float Right, float Top)? Span()
    {
        if (Entity is not { } entity) return null;
        var world = entity.Transform.WorldMatrix();
        (float Left, float Right, float Top)? span = null;
        foreach (var component in entity.Components)
        {
            if (component is not Collider { Enabled: true, IsTrigger: false } collider) continue;
            var half = collider.Shape == ColliderShape.Box ? collider.Size / 2 : new Vector3(collider.Radius, collider.Shape == ColliderShape.Sphere ? collider.Radius : collider.Height / 2, 0);
            var centre = Vector3.Transform(collider.Center, world);
            var across = MathF.Abs(world.M11) * half.X + MathF.Abs(world.M21) * half.Y;
            var top = centre.Y + MathF.Abs(world.M12) * half.X + MathF.Abs(world.M22) * half.Y;
            span = span is { } had ? (MathF.Min(had.Left, centre.X - across), MathF.Max(had.Right, centre.X + across), MathF.Max(had.Top, top)) : (centre.X - across, centre.X + across, top);
        }
        return span;
    }
}
