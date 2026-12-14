using System.Text.Json;

namespace Geewiz;

/// <summary>
/// The ground of a <see cref="Terrain"/>: a grid of 16-bit heights and up to 16 paint layers, stored as 128 × 128 tiles so a map can be far bigger than fits in
/// memory or in a scene file. Tiles nobody has written don't exist, tiles on disk load when first read and can be dropped under memory pressure
/// (<see cref="Trim"/>), and <see cref="Fork"/> makes a cheap copy that shares tiles until one side writes (undo snapshots, Play mode). A saved terrain is a folder:
/// <c>terrain.json</c> (the sizes and which revision of each tile is current) beside the tile files. Heights are <see cref="Resolution"/> points a side; the paint
/// grid has its own <see cref="PaintResolution"/>, and its layers are stored four to a group (red, green, blue, alpha), the way a shader reads them.
/// </summary>
public sealed class TerrainData
{
    public const int TileSize = TerrainGrid<ushort>.TileSize;
    public const int MaxResolution = 4097;
    public const int MaxPaintResolution = 8192;
    public const int MaxLayers = 16;
    public const string ManifestName = "terrain.json";

    TerrainGrid<ushort> _heights;
    TerrainGrid<byte>[] _paint;

    /// <summary>Height points along each side.</summary>
    public int Resolution => _heights.Size;

    /// <summary>Paint texels along each side.</summary>
    public int PaintResolution => _paint[0].Size;

    /// <summary>How many layers can be painted (1 to 16).</summary>
    public int LayerCount { get; private set; }

    /// <summary>Layers are stored in groups of four.</summary>
    public int PaintGroups => _paint.Length;

    /// <summary>Where it is saved, or null when it has never been.</summary>
    public string? Folder => _heights.Folder;

    /// <summary>Memory the loaded tiles may use before <see cref="Trim"/> drops the ones that are on disk.</summary>
    public long MaxResidentBytes { get; set; } = 256L * 1024 * 1024;

    TerrainData(TerrainGrid<ushort> heights, TerrainGrid<byte>[] paint, int layers) => (_heights, _paint, LayerCount) = (heights, paint, layers);

    static TerrainGrid<ushort> NewHeights(int resolution) => new("h", resolution, 1, [0]);

    static TerrainGrid<byte>[] NewPaint(int resolution, int layers) =>
        Enumerable.Range(0, (layers + 3) / 4).Select(g => new TerrainGrid<byte>($"p{g}", resolution, 4, g == 0 ? [255, 0, 0, 0] : [0, 0, 0, 0])).ToArray(); // all of the first layer

    /// <summary>A flat map painted with the first layer. Nothing is allocated until something is written.</summary>
    public static TerrainData Create(int resolution = 129, int paintResolution = 128, int layers = 4)
    {
        layers = Math.Clamp(layers, 1, MaxLayers);
        paintResolution = Math.Clamp(paintResolution, 1, MaxPaintResolution);
        return new TerrainData(NewHeights(Math.Clamp(resolution, 2, MaxResolution)), NewPaint(paintResolution, layers), layers);
    }

    // ---------------------------------------------------------------- heights

    /// <summary>The height at a grid point as a 16-bit value (0 is the base, 65535 the full height). Outside the grid reads as the nearest edge.</summary>
    public ushort GetHeight(int x, int z) => _heights.Get(x, z);

    public void SetHeight(int x, int z, ushort value) => _heights.Set(x, z, value);

    /// <summary>Copies a rectangle of heights out (past the edge reads as the nearest edge).</summary>
    public void ReadHeights(int x0, int z0, int width, int height, ushort[] destination) => _heights.Read(x0, z0, width, height, destination);

    /// <summary>Copies a rectangle of heights in (the part inside the grid).</summary>
    public void WriteHeights(int x0, int z0, int width, int height, ushort[] source) => _heights.Write(x0, z0, width, height, source);

    /// <summary>Every height, row by row.</summary>
    public ushort[] AllHeights() => _heights.ReadAll();

    /// <summary>Replaces the heights with a new grid of any size (row by row); the paint is left alone.</summary>
    public void SetAllHeights(int resolution, ushort[] values)
    {
        resolution = Math.Clamp(resolution, 2, MaxResolution);
        if (values.Length != resolution * resolution) throw new ArgumentException("The heights don't match the resolution.", nameof(values));
        var folder = _heights.Folder;
        _heights = NewHeights(resolution);
        _heights.SetAll(values);
        if (folder is not null) _heights.Attach(folder, new Dictionary<string, int>());
    }

    /// <summary>Makes the heights a new flat map of any size, without allocating anything (the paint is left alone).</summary>
    public void ResetHeights(int resolution)
    {
        var folder = _heights.Folder;
        _heights = NewHeights(Math.Clamp(resolution, 2, MaxResolution));
        if (folder is not null) _heights.Attach(folder, new Dictionary<string, int>());
    }

    /// <summary>True when no height has ever been written or loaded: the map is flat and costs nothing.</summary>
    public bool HeightsAreFlat => _heights.LoadedTiles == 0 && _heights.Folder is null;

    /// <summary>Every height to one value.</summary>
    public void FillHeights(ushort value)
    {
        var all = new ushort[Resolution * Resolution];
        if (value != 0) Array.Fill(all, value);
        _heights.SetAll(all);
    }

    // ---------------------------------------------------------------- paint

    /// <summary>One layer's weight (0..255) at a paint texel (clamped).</summary>
    public byte GetWeight(int layer, int x, int y) => _paint[layer / 4].Get(x, y, layer % 4);

    /// <summary>Every layer's weight at a texel, <see cref="LayerCount"/> of them.</summary>
    public void GetWeights(int x, int y, Span<byte> weights)
    {
        Span<byte> texel = stackalloc byte[4];
        for (var g = 0; g < _paint.Length; g++)
        {
            _paint[g].GetTexel(x, y, texel);
            for (var c = 0; c < 4 && g * 4 + c < weights.Length; c++) weights[g * 4 + c] = texel[c];
        }
    }

    /// <summary>Sets every layer's weight at a texel (as many as are given).</summary>
    public void SetWeights(int x, int y, ReadOnlySpan<byte> weights)
    {
        Span<byte> texel = stackalloc byte[4];
        for (var g = 0; g < _paint.Length; g++)
        {
            if (g * 4 >= weights.Length) break;
            _paint[g].GetTexel(x, y, texel);
            for (var c = 0; c < 4 && g * 4 + c < weights.Length; c++) texel[c] = weights[g * 4 + c];
            _paint[g].SetTexel(x, y, texel);
        }
    }

    /// <summary>A rectangle of one group's layers as RGBA bytes.</summary>
    public void ReadPaint(int group, int x0, int y0, int width, int height, byte[] rgba) => _paint[group].Read(x0, y0, width, height, rgba);

    public void WritePaint(int group, int x0, int y0, int width, int height, byte[] rgba) => _paint[group].Write(x0, y0, width, height, rgba);

    /// <summary>One group's whole paint map as RGBA bytes, row by row.</summary>
    public byte[] AllPaint(int group) => _paint[group].ReadAll();

    /// <summary>Replaces one group's paint with a new map of any size (the other groups are resampled to match so all stay one size).</summary>
    public void SetAllPaint(int group, int resolution, byte[] rgba)
    {
        resolution = Math.Clamp(resolution, 1, MaxPaintResolution);
        if (rgba.Length != resolution * resolution * 4) throw new ArgumentException("The paint doesn't match the resolution.", nameof(rgba));
        if (resolution != PaintResolution) ResizePaint(resolution);
        _paint[group].SetAll(rgba);
    }

    /// <summary>Paints everything with the first layer again, at a new size if given.</summary>
    public void ClearPaint(int? resolution = null)
    {
        var folder = _paint[0].Folder;
        _paint = NewPaint(Math.Clamp(resolution ?? PaintResolution, 1, MaxPaintResolution), LayerCount);
        if (folder is not null) foreach (var group in _paint) group.Attach(folder, new Dictionary<string, int>());
    }

    /// <summary>One group's paint resampled (nearest texel) to a square of <paramref name="size"/>, as RGBA bytes: a picture of the whole map for the renderer.</summary>
    public byte[] ReadPaintScaled(int group, int size)
    {
        var picture = new byte[size * size * 4];
        var span = new byte[4];
        var n = PaintResolution;
        for (var y = 0; y < size; y++)
            for (var x = 0; x < size; x++)
            {
                _paint[group].GetTexel((int)((long)x * n / size), (int)((long)y * n / size), span);
                Buffer.BlockCopy(span, 0, picture, (y * size + x) * 4, 4);
            }
        return picture;
    }

    /// <summary>Changes the paint grid's size, keeping what is painted (nearest texel).</summary>
    public void ResizePaint(int resolution)
    {
        resolution = Math.Clamp(resolution, 1, MaxPaintResolution);
        if (resolution == PaintResolution) return;
        var old = PaintResolution;
        var grown = NewPaint(resolution, LayerCount);
        for (var g = 0; g < _paint.Length; g++)
        {
            var source = _paint[g].ReadAll();
            var target = new byte[resolution * resolution * 4];
            for (var y = 0; y < resolution; y++)
                for (var x = 0; x < resolution; x++)
                    Array.Copy(source, ((int)((long)y * old / resolution) * old + (int)((long)x * old / resolution)) * 4, target, (y * resolution + x) * 4, 4);
            grown[g].SetAll(target);
        }
        _paint = grown;
    }

    /// <summary>Changes how many layers there are (1 to 16), keeping the paint of the ones that stay; new layers start empty.</summary>
    public void SetLayerCount(int layers)
    {
        layers = Math.Clamp(layers, 1, MaxLayers);
        if (layers == LayerCount) return;
        var groups = (layers + 3) / 4;
        var grown = NewPaint(PaintResolution, layers);
        for (var g = 0; g < Math.Min(groups, _paint.Length); g++) grown[g] = _paint[g];
        // Layers dropped from the last kept group stop contributing.
        if (layers < LayerCount && layers % 4 != 0)
        {
            var group = layers / 4;
            var texels = grown[group].ReadAll();
            for (var i = 0; i < texels.Length; i++)
                if (i % 4 >= layers % 4) texels[i] = 0;
            grown[group].SetAll(texels);
        }
        _paint = grown;
        LayerCount = layers;
    }

    // ---------------------------------------------------------------- sharing and memory

    /// <summary>A copy that shares every tile until one side writes it. Cheap however big the map is.</summary>
    public TerrainData Fork() =>
        new(_heights.Fork(), _paint.Select(g => g.Fork()).ToArray(), LayerCount) { MaxResidentBytes = MaxResidentBytes };

    /// <summary>Tiles in memory (heights and paint).</summary>
    public int LoadedTiles => _heights.LoadedTiles + _paint.Sum(g => g.LoadedTiles);

    public long ResidentBytes => _heights.Resident + _paint.Sum(g => g.Resident);

    /// <summary>True when something has been written since the last save.</summary>
    public bool IsDirty => _heights.IsDirty || _paint.Any(g => g.IsDirty);

    /// <summary>Drops loaded tiles that are saved on disk, least recently used first, until memory is under <see cref="MaxResidentBytes"/>. Returns how many.</summary>
    public int Trim() => TrimTo(MaxResidentBytes);

    public int TrimTo(long bytes)
    {
        var dropped = 0;
        // Each grid gives up what it can, the biggest holder first, until the total is under the limit.
        var holders = new List<(long Held, Func<long, int> Drop)> { (_heights.Resident, _heights.Trim) };
        foreach (var group in _paint) holders.Add((group.Resident, group.Trim));
        foreach (var holder in holders.OrderByDescending(h => h.Held))
        {
            var over = ResidentBytes - bytes;
            if (over <= 0) break;
            dropped += holder.Drop(Math.Max(0, holder.Held - over));
        }
        return dropped;
    }

    /// <summary>
    /// Starts loading the tiles under a rectangle of height points (and the paint under it) on a background job, so reading there soon doesn't wait for the disk.
    /// </summary>
    public Job<bool> Prefetch(int x0, int z0, int x1, int z1) => Jobs.Run(_ =>
    {
        _heights.Prefetch(x0, z0, x1, z1);
        var scale = PaintResolution / (double)Resolution;
        foreach (var group in _paint) group.Prefetch((int)(x0 * scale), (int)(z0 * scale), (int)(x1 * scale) + 1, (int)(z1 * scale) + 1);
    });

    // ---------------------------------------------------------------- files

    sealed class Manifest
    {
        public int Format { get; set; } = 1;
        public int TileSize { get; set; } = TerrainData.TileSize;
        public int Resolution { get; set; }
        public int PaintResolution { get; set; }
        public int Layers { get; set; }
        public Dictionary<string, int> Heights { get; set; } = [];
        public List<Dictionary<string, int>> Paint { get; set; } = [];
    }

    static readonly JsonSerializerOptions ManifestOptions = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    /// <summary>Whether a folder holds a saved terrain.</summary>
    public static bool Exists(string folder) => File.Exists(Path.Combine(folder, ManifestName));

    /// <summary>Opens a saved terrain. Only the small manifest is read: tiles load when first used.</summary>
    public static TerrainData Open(string folder)
    {
        folder = Path.GetFullPath(folder);
        var manifest = JsonSerializer.Deserialize<Manifest>(File.ReadAllText(Path.Combine(folder, ManifestName)), ManifestOptions)
            ?? throw new InvalidDataException("The terrain manifest is empty.");
        if (manifest.Format != 1 || manifest.TileSize != TileSize) throw new InvalidDataException($"Terrain format {manifest.Format} with {manifest.TileSize}-point tiles isn't understood.");
        if (manifest.Resolution is < 2 or > MaxResolution || manifest.PaintResolution is < 1 or > MaxPaintResolution || manifest.Layers is < 1 or > MaxLayers)
            throw new InvalidDataException("The terrain manifest has sizes out of range.");
        var data = Create(manifest.Resolution, manifest.PaintResolution, manifest.Layers);
        data._heights.Attach(folder, manifest.Heights);
        for (var g = 0; g < data._paint.Length && g < manifest.Paint.Count; g++) data._paint[g].Attach(folder, manifest.Paint[g]);
        for (var g = manifest.Paint.Count; g < data._paint.Length; g++) data._paint[g].Attach(folder, new Dictionary<string, int>());
        return data;
    }

    /// <summary>
    /// Writes the terrain to a folder: tiles that changed as new revisions (all of them when the folder is new) and then the manifest, last, so a
    /// crash leaves the old terrain intact. Old revisions stay until <see cref="DeleteOldRevisions"/>.
    /// </summary>
    public void Save(string folder)
    {
        folder = Path.GetFullPath(folder);
        var heights = _heights.Save(folder);
        var paint = _paint.Select(g => g.Save(folder)).ToList();
        var manifest = new Manifest { Resolution = Resolution, PaintResolution = PaintResolution, Layers = LayerCount, Heights = heights, Paint = paint };
        var path = Path.Combine(folder, ManifestName);
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(manifest, ManifestOptions) + "\n");
        File.Move(path + ".tmp", path, overwrite: true);
    }

    /// <summary>Deletes tile files that the saved terrain no longer uses. Do this when nothing (such as an undo snapshot) still needs the old ones. Returns how many.</summary>
    public int DeleteOldRevisions() => _heights.DeleteOldRevisions() + _paint.Sum(g => g.DeleteOldRevisions());
}
