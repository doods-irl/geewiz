using System.IO.Compression;
using System.Runtime.InteropServices;

namespace Geewiz;

/// <summary>
/// A square grid of values kept as 128 × 128 tiles that come and go: tiles that were never written don't exist (reads give the default, so a flat map costs
/// nothing), tiles on disk load when first read and can be dropped again, and a <see cref="Fork"/> shares every tile with its parent until one of them writes
/// (copy on write), which is what makes undo snapshots of a huge map cheap. A tile saved to disk is never overwritten: a changed tile is written as a new
/// revision, so a snapshot that has not loaded a tile yet still finds the content it was taken with.
/// </summary>
internal sealed class TerrainGrid<T> where T : unmanaged
{
    public const int TileSize = 128;
    const int Shift = 7, Mask = TileSize - 1;

    public sealed class Tile(T[] data, bool owned)
    {
        public T[] Data = data;
        /// <summary>False while another grid shares the array: it is copied before the first write.</summary>
        public bool Owned = owned;
        public bool Dirty;
        public long Used;
    }

    readonly int _channels;
    readonly T[] _default;
    readonly string _name;
    readonly object _gate = new();
    static long _clock;

    Tile?[] _tiles;
    byte[] _state;      // 0: not looked for yet, 1: loaded, 2: nothing there (reads give the default)
    int[] _revision;    // the saved revision of each tile, 0 for none

    public int Size { get; }
    public int Across { get; }
    public string? Folder { get; private set; }

    /// <summary>Bytes of tiles held in memory.</summary>
    public long Resident { get; private set; }

    public TerrainGrid(string name, int size, int channels, T[] defaultTexel)
    {
        (_name, Size, _channels, _default) = (name, Math.Max(1, size), channels, defaultTexel);
        Across = (Size + TileSize - 1) / TileSize;
        _tiles = new Tile?[Across * Across];
        _state = new byte[_tiles.Length];
        _revision = new int[_tiles.Length];
    }

    int TileBytes => TileSize * TileSize * _channels * System.Runtime.CompilerServices.Unsafe.SizeOf<T>();

    // ---------------------------------------------------------------- reading and writing

    Tile? Find(int tx, int tz)
    {
        var i = tz * Across + tx;
        var state = Volatile.Read(ref _state[i]);
        if (state == 1)
        {
            // Marked as used at most once between two loads or trims: growing plants reads heights millions of times a second on every core, which must not all write to one number.
            var tile = _tiles[i]!;
            var now = Volatile.Read(ref _clock);
            if (tile.Used != now) tile.Used = now;
            return tile;
        }
        if (state == 2) return null;
        lock (_gate)
        {
            if (_state[i] == 1) return _tiles[i];
            if (_state[i] == 2) return null;
            Tile? loaded = null;
            if (_revision[i] > 0 && Folder is { } folder)
            {
                try { loaded = new Tile(ReadTile(FilePath(folder, i, _revision[i])), owned: true) { Used = Interlocked.Increment(ref _clock) }; }
                catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
                {
                    Core.Log.Warning($"A terrain tile ({_name} {i % Across},{i / Across}) couldn't be read ({e.Message}); it reads as flat.");
                }
            }
            _tiles[i] = loaded;
            if (loaded is not null) Resident += TileBytes;
            Volatile.Write(ref _state[i], loaded is null ? (byte)2 : (byte)1);
            return loaded;
        }
    }

    /// <summary>The value of one channel at (x, y), clamped to the grid.</summary>
    public T Get(int x, int y, int channel = 0)
    {
        x = Math.Clamp(x, 0, Size - 1);
        y = Math.Clamp(y, 0, Size - 1);
        var tile = Find(x >> Shift, y >> Shift);
        return tile is null ? _default[channel] : tile.Data[(((y & Mask) << Shift) + (x & Mask)) * _channels + channel];
    }

    T[] Writable(int tx, int tz)
    {
        var tile = Find(tx, tz);
        lock (_gate)
        {
            var i = tz * Across + tx;
            if (tile is null)
            {
                var data = new T[TileSize * TileSize * _channels];
                if (_default.Any(d => !EqualityComparer<T>.Default.Equals(d, default)))
                    for (var k = 0; k < data.Length; k++) data[k] = _default[k % _channels];
                tile = new Tile(data, owned: true) { Used = Interlocked.Increment(ref _clock) };
                _tiles[i] = tile;
                Resident += TileBytes;
                Volatile.Write(ref _state[i], (byte)1);
            }
            else if (!tile.Owned)
            {
                tile.Data = (T[])tile.Data.Clone();
                tile.Owned = true;
            }
            tile.Dirty = true;
            return tile.Data;
        }
    }

    /// <summary>Sets one channel at (x, y). Outside the grid is ignored.</summary>
    public void Set(int x, int y, T value, int channel = 0)
    {
        if (x < 0 || y < 0 || x >= Size || y >= Size) return;
        Writable(x >> Shift, y >> Shift)[(((y & Mask) << Shift) + (x & Mask)) * _channels + channel] = value;
    }

    /// <summary>All channels at (x, y) (clamped).</summary>
    public void GetTexel(int x, int y, Span<T> destination)
    {
        x = Math.Clamp(x, 0, Size - 1);
        y = Math.Clamp(y, 0, Size - 1);
        var tile = Find(x >> Shift, y >> Shift);
        for (var c = 0; c < _channels && c < destination.Length; c++)
            destination[c] = tile is null ? _default[c] : tile.Data[(((y & Mask) << Shift) + (x & Mask)) * _channels + c];
    }

    public void SetTexel(int x, int y, ReadOnlySpan<T> values)
    {
        if (x < 0 || y < 0 || x >= Size || y >= Size) return;
        var data = Writable(x >> Shift, y >> Shift);
        var at = (((y & Mask) << Shift) + (x & Mask)) * _channels;
        for (var c = 0; c < _channels && c < values.Length; c++) data[at + c] = values[c];
    }

    /// <summary>Copies a rectangle out, row by row, all channels (the rectangle may reach past the edge: those read as the nearest edge value).</summary>
    public void Read(int x0, int y0, int width, int height, T[] destination)
    {
        for (var y = 0; y < height; y++)
        {
            var yy = Math.Clamp(y0 + y, 0, Size - 1);
            Tile? tile = null;
            var tileX = -1;
            for (var x = 0; x < width; x++)
            {
                var xx = Math.Clamp(x0 + x, 0, Size - 1);
                if ((xx >> Shift) != tileX) { tileX = xx >> Shift; tile = Find(tileX, yy >> Shift); }
                var at = (y * width + x) * _channels;
                var from = (((yy & Mask) << Shift) + (xx & Mask)) * _channels;
                for (var c = 0; c < _channels; c++) destination[at + c] = tile is null ? _default[c] : tile.Data[from + c];
            }
        }
    }

    /// <summary>Copies a rectangle in (the part inside the grid).</summary>
    public void Write(int x0, int y0, int width, int height, T[] source)
    {
        for (var ty = Math.Max(0, y0) >> Shift; ty <= Math.Min(Size - 1, y0 + height - 1) >> Shift; ty++)
            for (var tx = Math.Max(0, x0) >> Shift; tx <= Math.Min(Size - 1, x0 + width - 1) >> Shift; tx++)
            {
                var data = Writable(tx, ty);
                int xa = Math.Max(x0, tx << Shift), xb = Math.Min(Math.Min(x0 + width, Size), (tx + 1) << Shift);
                int ya = Math.Max(y0, ty << Shift), yb = Math.Min(Math.Min(y0 + height, Size), (ty + 1) << Shift);
                for (var y = ya; y < yb; y++)
                    Array.Copy(source, ((y - y0) * width + (xa - x0)) * _channels, data, (((y & Mask) << Shift) + (xa & Mask)) * _channels, (xb - xa) * _channels);
            }
    }

    /// <summary>Replaces the whole grid's content from a full row-by-row array of Size × Size texels. Tiles that equal the default are left out.</summary>
    public void SetAll(T[] values)
    {
        lock (_gate)
        {
            Array.Clear(_tiles);
            Array.Clear(_state);
            Resident = 0;
        }
        for (var ty = 0; ty < Across; ty++)
            for (var tx = 0; tx < Across; tx++)
            {
                int xa = tx << Shift, xb = Math.Min(Size, xa + TileSize), ya = ty << Shift, yb = Math.Min(Size, ya + TileSize);
                var data = new T[TileSize * TileSize * _channels];
                var differs = false;
                // Texels past the edge of a partial tile repeat the default so the tile is complete.
                for (var k = 0; k < data.Length; k++) data[k] = _default[k % _channels];
                for (var y = ya; y < yb; y++)
                    for (var x = xa; x < xb; x++)
                        for (var c = 0; c < _channels; c++)
                        {
                            var value = values[(y * Size + x) * _channels + c];
                            data[(((y & Mask) << Shift) + (x & Mask)) * _channels + c] = value;
                            if (!EqualityComparer<T>.Default.Equals(value, _default[c])) differs = true;
                        }
                var i = ty * Across + tx;
                if (!differs) { _state[i] = 2; continue; }
                _tiles[i] = new Tile(data, owned: true) { Dirty = true, Used = Interlocked.Increment(ref _clock) };
                _state[i] = 1;
                Resident += TileBytes;
            }
        Array.Clear(_revision); // the old files no longer describe this grid
    }

    /// <summary>The whole grid as one row-by-row array.</summary>
    public T[] ReadAll()
    {
        var all = new T[Size * Size * _channels];
        Read(0, 0, Size, Size, all);
        return all;
    }

    // ---------------------------------------------------------------- sharing and memory

    /// <summary>A grid with the same content that shares every tile until either writes it.</summary>
    public TerrainGrid<T> Fork()
    {
        var fork = new TerrainGrid<T>(_name, Size, _channels, _default) { Folder = Folder };
        lock (_gate)
        {
            for (var i = 0; i < _tiles.Length; i++)
            {
                fork._state[i] = _state[i];
                fork._revision[i] = _revision[i];
                if (_tiles[i] is not { } tile) continue;
                tile.Owned = false;
                fork._tiles[i] = new Tile(tile.Data, owned: false) { Dirty = tile.Dirty, Used = tile.Used };
                fork.Resident += TileBytes;
            }
        }
        return fork;
    }

    public int LoadedTiles => _state.Count(s => s == 1);

    public bool IsDirty => _tiles.Any(t => t is { Dirty: true });

    /// <summary>Drops tiles that are safe on disk (and the least recently used first) until memory is under <paramref name="maxBytes"/>.</summary>
    public int Trim(long maxBytes)
    {
        var dropped = 0;
        lock (_gate)
        {
            Interlocked.Increment(ref _clock);              // what is read from now on counts as used later than what was read before
            if (Resident <= maxBytes) return 0;
            foreach (var i in Enumerable.Range(0, _tiles.Length).Where(i => _tiles[i] is { Dirty: false } && _revision[i] > 0).OrderBy(i => _tiles[i]!.Used))
            {
                _tiles[i] = null;
                _state[i] = 0;
                Resident -= TileBytes;
                dropped++;
                if (Resident <= maxBytes) break;
            }
        }
        return dropped;
    }

    /// <summary>Loads the tiles under a rectangle (call from a background job so the first read on the main thread is instant).</summary>
    public void Prefetch(int x0, int y0, int x1, int y1)
    {
        for (var ty = Math.Max(0, y0) >> Shift; ty <= Math.Min(Size - 1, y1) >> Shift; ty++)
            for (var tx = Math.Max(0, x0) >> Shift; tx <= Math.Min(Size - 1, x1) >> Shift; tx++)
                Find(tx, ty);
    }

    // ---------------------------------------------------------------- files

    string FilePath(string folder, int index, int revision) => Path.Combine(folder, $"{_name}_{index % Across}_{index / Across}.{revision:x}.bin");

    T[] ReadTile(string path)
    {
        var data = new T[TileSize * TileSize * _channels];
        using var file = File.OpenRead(path);
        using var inflate = new DeflateStream(file, CompressionMode.Decompress);
        try { inflate.ReadExactly(MemoryMarshal.AsBytes(data.AsSpan())); }
        catch (EndOfStreamException) { throw new InvalidDataException("the tile file is short"); }
        return data;
    }

    static void WriteTile(string path, T[] data)
    {
        var temp = path + ".tmp";
        using (var file = File.Create(temp))
        using (var deflate = new DeflateStream(file, CompressionLevel.Fastest))
            deflate.Write(MemoryMarshal.AsBytes(data.AsSpan()));
        File.Move(temp, path, overwrite: true);
    }

    /// <summary>Opens the tiles of a saved grid: just remembers which revision of each tile to load when it is first read.</summary>
    public void Attach(string folder, IReadOnlyDictionary<string, int> revisions)
    {
        Folder = folder;
        lock (_gate)
            foreach (var (key, revision) in revisions)
            {
                var parts = key.Split(',');
                if (parts.Length != 2 || !int.TryParse(parts[0], out var tx) || !int.TryParse(parts[1], out var tz) || tx < 0 || tz < 0 || tx >= Across || tz >= Across) continue;
                _revision[tz * Across + tx] = revision;
            }
    }

    /// <summary>
    /// Writes what changed (or everything, to a new folder) and returns the revision of each tile that has one, by "x,z". A tile is written under a
    /// new revision number, never over its old file, so grids forked earlier still read what they were taken with.
    /// </summary>
    public Dictionary<string, int> Save(string folder)
    {
        folder = Path.GetFullPath(folder);
        Directory.CreateDirectory(folder);
        var sameFolder = Folder is not null && string.Equals(Path.GetFullPath(Folder), folder, StringComparison.Ordinal);
        var saved = new Dictionary<string, int>();
        lock (_gate)
        {
            for (var i = 0; i < _tiles.Length; i++)
            {
                var tile = _tiles[i];
                if (tile is not null && (tile.Dirty || !sameFolder))
                {
                    var revision = Random.Shared.Next(1, int.MaxValue);
                    WriteTile(FilePath(folder, i, revision), tile.Data);
                    _revision[i] = revision;
                    tile.Dirty = false;
                }
                else if (tile is null && _revision[i] > 0 && !sameFolder && Folder is { } from)
                {
                    // Not in memory: copy the file it lives in.
                    if (File.Exists(FilePath(from, i, _revision[i]))) File.Copy(FilePath(from, i, _revision[i]), FilePath(folder, i, _revision[i]), overwrite: true);
                    else _revision[i] = 0;
                }
                else if (tile is null && _state[i] == 2 && _revision[i] > 0 && !sameFolder) _revision[i] = 0;
                if (_revision[i] > 0) saved[$"{i % Across},{i / Across}"] = _revision[i];
            }
            Folder = folder;
        }
        return saved;
    }

    /// <summary>Deletes tile files that no current revision refers to (old revisions left by earlier saves).</summary>
    public int DeleteOldRevisions()
    {
        if (Folder is not { } folder || !Directory.Exists(folder)) return 0;
        var keep = new HashSet<string>();
        lock (_gate)
            for (var i = 0; i < _revision.Length; i++)
                if (_revision[i] > 0) keep.Add(Path.GetFileName(FilePath(folder, i, _revision[i])));
        var deleted = 0;
        foreach (var file in Directory.EnumerateFiles(folder, $"{_name}_*.bin"))
            if (!keep.Contains(Path.GetFileName(file))) { File.Delete(file); deleted++; }
        return deleted;
    }
}
