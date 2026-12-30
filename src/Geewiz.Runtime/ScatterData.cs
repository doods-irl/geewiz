using System.Numerics;

namespace Geewiz;

/// <summary>One painted thing: which palette brush it is, where it stands (in the world), how it is turned, and how big.</summary>
public readonly record struct ScatterInstance(int Brush, Vector3 Position, Quaternion Rotation, float Scale)
{
    /// <summary>Only instances created by Grow Forest may be replaced on the next growth pass by default.</summary>
    public bool ForestGenerated { get; init; }
    public CrownForm Form { get; init; }
    public float CrownRadius { get; init; }

    /// <summary>Where it stands in the world, as a matrix for drawing.</summary>
    public Matrix4x4 World => Matrix4x4.CreateScale(Scale) * Matrix4x4.CreateFromQuaternion(Rotation) * Matrix4x4.CreateTranslation(Position);
}

/// <summary>
/// The things painted into a <see cref="PaintedInstances"/> layer, and the file they live in (<c>.scatter</c>): a small binary format (a header, then 36 bytes or 41 with baked crowns
/// a thing) so a hundred thousand rocks are a few megabytes, not a scene file full of numbers. Lookups by place use a grid that is kept as things are added and
/// rebuilt when some are removed.
/// </summary>
public sealed class ScatterData
{
    public const string Extension = ".scatter";
    const int Magic = 0x43535747; // "GWSC"
    const int Version = 2;

    int _canopyRevision = -1;
    bool _canopy;
    internal bool HasCanopy
    {
        get
        {
            if (_canopyRevision != Revision)
            {
                _canopy = _items.Any(t => t.CrownRadius > 0);
                _canopyRevision = Revision;
            }
            return _canopy;
        }
    }
    const float GridCell = 4;

    readonly List<ScatterInstance> _items = [];
    Dictionary<(int X, int Z), List<int>>? _grid;

    public IReadOnlyList<ScatterInstance> Items => _items;
    public int Count => _items.Count;

    /// <summary>Counts up each time things are added or removed, so what was built from them knows to build again.</summary>
    public int Revision { get; private set; }

    readonly Dictionary<int, int> _brushRevisions = [];

    /// <summary>Counts up each time things of this brush are added or removed (so only that brush's drawing is built again).</summary>
    public int BrushRevision(int brush) => _brushRevisions.GetValueOrDefault(brush);

    void Touch(int brush) => _brushRevisions[brush] = _brushRevisions.GetValueOrDefault(brush) + 1;

    /// <summary>How many things use each palette brush (index by brush), for the Inspector.</summary>
    public int[] CountsByBrush(int brushes)
    {
        var counts = new int[Math.Max(brushes, 1)];
        foreach (var item in _items) if (item.Brush >= 0 && item.Brush < counts.Length) counts[item.Brush]++;
        return counts;
    }

    public void Add(ScatterInstance item)
    {
        _items.Add(item);
        if (_grid is { } grid) Index(grid, _items.Count - 1, item.Position);
        Touch(item.Brush);
        Revision++;
    }

    public void AddRange(IEnumerable<ScatterInstance> items)
    {
        foreach (var item in items)
        {
            _items.Add(item);
            if (_grid is { } grid) Index(grid, _items.Count - 1, item.Position);
            Touch(item.Brush);
        }
        Revision++;
    }

    /// <summary>Moves things where <paramref name="place"/> gives a new position (it must only change the height: x and z index them). Returns how many moved.</summary>
    internal int Settle(Func<ScatterInstance, Vector3?> place)
    {
        var moved = 0;
        for (var i = 0; i < _items.Count; i++)
        {
            if (place(_items[i]) is not { } to) continue;
            _items[i] = _items[i] with { Position = to };
            Touch(_items[i].Brush);
            moved++;
        }
        if (moved > 0) Revision++;
        return moved;
    }

    /// <summary>Removes everything the test picks; returns what was removed (to undo it).</summary>
    public List<ScatterInstance> RemoveWhere(Func<ScatterInstance, bool> pick)
    {
        var removed = new List<ScatterInstance>();
        var kept = new List<ScatterInstance>(_items.Count);
        foreach (var item in _items) (pick(item) ? removed : kept).Add(item);
        if (removed.Count == 0) return removed;
        _items.Clear();
        _items.AddRange(kept);
        _grid = null; // indices moved: rebuilt when next asked
        foreach (var brush in removed.Select(r => r.Brush).Distinct()) Touch(brush);
        Revision++;
        return removed;
    }

    /// <summary>Removes the things within <paramref name="radius"/> (in the ground plane) of a point, optionally only those of one brush; returns them.</summary>
    public List<ScatterInstance> RemoveNear(Vector3 centre, float radius, int? brush = null)
    {
        var near = new HashSet<int>(Near(centre, radius).Where(i => (brush is null || _items[i].Brush == brush) && Flat(_items[i].Position, centre) <= radius));
        if (near.Count == 0) return [];
        var index = -1;
        return RemoveWhere(_ => near.Contains(++index));
    }

    public void Clear()
    {
        if (_items.Count == 0) return;
        foreach (var brush in _items.Select(i => i.Brush).Distinct()) Touch(brush);
        _items.Clear();
        _grid = null;
        Revision++;
    }

    static float Flat(Vector3 a, Vector3 b) => MathF.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Z - b.Z) * (a.Z - b.Z));

    // ---------------------------------------------------------------- finding things by place

    static void Index(Dictionary<(int X, int Z), List<int>> grid, int i, Vector3 p)
    {
        var key = ((int)MathF.Floor(p.X / GridCell), (int)MathF.Floor(p.Z / GridCell));
        if (!grid.TryGetValue(key, out var list)) grid[key] = list = [];
        list.Add(i);
    }

    /// <summary>The indices of things in the grid cells that touch a circle (a superset: test distances yourself).</summary>
    public IEnumerable<int> Near(Vector3 centre, float radius)
    {
        if (Volatile.Read(ref _grid) is null)
            lock (_items)                                   // (several chunks of grass may ask at once)
                if (_grid is null)
                {
                    var grid = new Dictionary<(int X, int Z), List<int>>();
                    for (var i = 0; i < _items.Count; i++) Index(grid, i, _items[i].Position);
                    Volatile.Write(ref _grid, grid);
                }
        var (x0, z0) = ((int)MathF.Floor((centre.X - radius) / GridCell), (int)MathF.Floor((centre.Z - radius) / GridCell));
        var (x1, z1) = ((int)MathF.Floor((centre.X + radius) / GridCell), (int)MathF.Floor((centre.Z + radius) / GridCell));
        for (var x = x0; x <= x1; x++)
            for (var z = z0; z <= z1; z++)
                if (_grid.TryGetValue((x, z), out var list))
                    foreach (var i in list) yield return i;
    }

    // ---------------------------------------------------------------- the file

    public byte[] ToBytes()
    {
        using var stream = new MemoryStream(16 + _items.Count * 36);
        using var writer = new BinaryWriter(stream);
        writer.Write(Magic);
        var version = HasCanopy || _items.Any(t => t.ForestGenerated) ? Version : 1;
        writer.Write(version);
        writer.Write(_items.Count);
        foreach (var item in _items)
        {
            writer.Write(item.Brush);
            writer.Write(item.Position.X); writer.Write(item.Position.Y); writer.Write(item.Position.Z);
            writer.Write(item.Rotation.X); writer.Write(item.Rotation.Y); writer.Write(item.Rotation.Z); writer.Write(item.Rotation.W);
            writer.Write(item.Scale);
            if (version == 2) { writer.Write((byte)((int)item.Form | (item.ForestGenerated ? 0x80 : 0))); writer.Write(item.CrownRadius); }
        }
        writer.Flush();
        return stream.ToArray();
    }

    /// <summary>Reads a file's bytes; an unreadable or foreign file gives an empty set (and <paramref name="problem"/> says why).</summary>
    public static ScatterData FromBytes(byte[] bytes, out string? problem)
    {
        problem = null;
        var data = new ScatterData();
        try
        {
            using var reader = new BinaryReader(new MemoryStream(bytes));
            if (reader.ReadInt32() != Magic) { problem = "Not a scatter file."; return data; }
            var version = reader.ReadInt32();
            if (version > Version) { problem = "This scatter file is from a newer Geewiz."; return data; }
            var count = reader.ReadInt32();
            if (count < 0 || count > (bytes.Length - 12) / (version == 2 ? 41 : 36)) { problem = "The scatter file is cut short."; return data; }
            data._items.EnsureCapacity(count);
            data.Revision = 1;
            for (var i = 0; i < count; i++)
            {
                var brush = reader.ReadInt32();
                var position = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                var rotation = new Quaternion(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                var item = new ScatterInstance(brush, position, rotation, reader.ReadSingle());
                if (version == 2)
                {
                    var flags = reader.ReadByte();
                    item = item with { ForestGenerated = (flags & 0x80) != 0, Form = (CrownForm)(flags & 0x7f), CrownRadius = reader.ReadSingle() };
                    if (item.Form > CrownForm.Interior || !(item.CrownRadius is >= 0 and <= 12))
                    {
                        problem = "Invalid canopy data.";
                        return new ScatterData();
                    }
                }
                data._items.Add(item);
            }
        }
        catch (Exception e) when (e is EndOfStreamException or IOException)
        {
            problem = "The scatter file is cut short.";
            data._items.Clear();
        }
        return data;
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temp = path + ".tmp";
        File.WriteAllBytes(temp, ToBytes());
        File.Move(temp, path, overwrite: true); // a crash while saving leaves the old file
    }

    public static ScatterData Load(string path, out string? problem)
    {
        problem = null;
        if (!File.Exists(path)) return new ScatterData();
        try { return FromBytes(File.ReadAllBytes(path), out problem); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            problem = e.Message;
            return new ScatterData();
        }
    }
}
