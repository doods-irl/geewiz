using System.Numerics;

namespace Geewiz.Editor;

/// <summary>
/// Clustered lighting: every point, spot, area and mesh light of a view packed into one buffer for the shaders, with a grid of light lists so a pixel only
/// looks at the lights that can reach it, however many the scene has.
/// <para>
/// The grid is in world space, centred on the camera, in <see cref="Levels"/> nested cascades of <see cref="Cells"/>³ cells (8 m cells out to 64 m from
/// the camera, then 32 m, then 128 m out to about a kilometre). A pixel uses the finest cascade it falls in. Each cell lists every light whose reach
/// touches it, so the lists are exact supersets: where the grid sits never changes the picture. A light that would fill more than
/// <see cref="BroadCells"/> cells of a cascade goes in that cascade's short "everywhere" list instead, so one huge light can't use up the lists.
/// Being in world space rather than screen space, one grid serves every view drawn from it (reflection probes, the water's mirror) and doesn't
/// depend on the projection or the temporal jitter.
/// </para>
/// <para>
/// The layout, in 16-byte entries (<c>uvec4</c>; floats stored as their bits): <br/>
/// [0] light count, cells per side, cascades, entries per light <br/>
/// [1..3] each cascade's corner (relative to the render origin) and cell size <br/>
/// [4] where the lights, the cell table and the index list start; how many entries of the buffer are used <br/>
/// [5] each cascade's everywhere list: count in the low 8 bits, start in the index list above them (x, y, z); where the decals start (w; 0: none, see <see cref="DecalClusters"/>) <br/>
/// then the lights, <see cref="LightEntries"/> each (see <see cref="Shaders"/>' GwLight functions), the cells (one uint each: start in the index list
/// above the low 8 bits, count in them; four to an entry), and the index list (light numbers, four to an entry).
/// </para>
/// </summary>
public static class LightClusters
{
    /// <summary>The most lights a view takes (the nearest, when a scene has more).</summary>
    public const int MaxLights = Lighting.MaxLocalLights;

    public const int Cells = 16, Levels = 3;
    public const float FinestCell = 8f, CascadeScale = 4f;

    /// <summary>A light that would fill more cells than this in a cascade is listed once for all of it.</summary>
    public const int BroadCells = 96;

    /// <summary>The most lights one cell lists (more would not fit its count's 8 bits; the nearest are kept first by the light order).</summary>
    public const int MaxPerCell = 255;

    /// <summary>16-byte entries per light: position and range, colour and shape, spot direction and flags, cone, three axes, extents, shadow, then the mesh light regions.</summary>
    public const int LightEntries = 9 + Shaders.MeshLightRegions * 2;

    public const int HeaderEntries = 6;
    public const int CellCount = Cells * Cells * Cells * Levels;
    public const int MaxIndices = 32768;

    /// <summary>The buffer's whole size in entries, the same for every view (the shaders' descriptor covers it all).</summary>
    public const int LightsEnd = HeaderEntries + MaxLights * LightEntries + CellCount / 4 + MaxIndices / 4;
    public const int Entries = LightsEnd + DecalClusters.Entries;
    public const int Bytes = Entries * 16;

    /// <summary>The cell size of cascade <paramref name="level"/>.</summary>
    public static float CellSize(int level) => FinestCell * MathF.Pow(CascadeScale, level);

    /// <summary>
    /// The buffer for <paramref name="lights"/> (positions in world space) seen from <paramref name="camera"/>, with every position made relative to
    /// <paramref name="origin"/> as the shaders take them. <paramref name="shadowSlot"/> says which local shadow map a light reads (−1: none) as the frame
    /// has them.
    /// </summary>
    public static uint[] Build(ReadOnlySpan<LocalLight> lights, Vector3 origin, Vector3 camera, Func<LocalLight, int>? shadowSlot = null, uint[]? into = null, DecalView? decals = null)
    {
        // Written into a buffer kept from frame to frame where the caller has one (a fresh 250 KB array each frame would land on the large object heap).
        var data = into is { Length: Entries * 4 } reuse ? reuse : new uint[Entries * 4];
        // (Only as far as this view writes: nothing reads the decals' part unless the header points there.)
        if (ReferenceEquals(data, into)) Array.Clear(data, 0, (decals is null ? LightsEnd : Entries) * 4);
        var count = Math.Min(lights.Length, MaxLights);
        var lightStart = HeaderEntries;
        var cellStart = lightStart + MaxLights * LightEntries;
        var indexStart = cellStart + CellCount / 4;

        void F(int entry, int lane, float value) => data[entry * 4 + lane] = BitConverter.SingleToUInt32Bits(value);
        void V(int entry, Vector3 v, float w) { F(entry, 0, v.X); F(entry, 1, v.Y); F(entry, 2, v.Z); F(entry, 3, w); }

        data[0] = (uint)count; data[1] = Cells; data[2] = Levels; data[3] = LightEntries;
        Span<Vector3> corners = stackalloc Vector3[Levels];
        for (var level = 0; level < Levels; level++)
        {
            // Snapped to the cascade's own cells, so a cell's lights don't change as the camera drifts within one.
            var size = CellSize(level);
            var centre = new Vector3(MathF.Floor(camera.X / size), MathF.Floor(camera.Y / size), MathF.Floor(camera.Z / size)) * size;
            corners[level] = centre - new Vector3(Cells / 2 * size) - origin;
            V(1 + level, corners[level], size);
        }
        data[16] = (uint)lightStart; data[17] = (uint)cellStart; data[18] = (uint)indexStart; data[19] = (uint)(decals is null ? LightsEnd : Entries);
        if (decals is not null)
        {
            data[23] = LightsEnd;
            DecalClusters.Write(data, LightsEnd, decals, origin, camera);
        }

        for (var i = 0; i < count; i++)
        {
            var l = lights[i];
            var at = lightStart + i * LightEntries;
            var flags = (l.TwoSided ? 1 : 0) + (l.Glowing ? 2 : 0);
            V(at, l.Position - origin, l.Range);
            V(at + 1, l.Color, l.EmitterRegions is null ? (float)l.Shape : 5f);
            V(at + 2, l.Direction, flags);
            V(at + 3, new Vector3(l.CosOuter, l.CosInner, l.PictureReach), l.PictureBlur);
            V(at + 4, l.AxisX, l.Picture.X);        // (where the picture it throws is, in the axes' and extents' fourth numbers)
            V(at + 5, l.AxisY, l.Picture.Y);
            V(at + 6, l.AxisZ, l.Picture.Z);
            V(at + 7, l.Extents, l.Picture.W);
            var slot = l.ShadowIndex >= 0 ? shadowSlot?.Invoke(l) ?? l.ShadowIndex : -1;
            F(at + 8, 0, slot); F(at + 8, 1, l.ShadowStrength); F(at + 8, 2, l.ShadowSoftness); F(at + 8, 3, l.ShadowBias);
            if (l.EmitterRegions is { } regions)
                for (var r = 0; r < regions.Length && r < Shaders.MeshLightRegions * 2; r++)
                {
                    F(at + 9 + r, 0, regions[r].X); F(at + 9 + r, 1, regions[r].Y); F(at + 9 + r, 2, regions[r].Z); F(at + 9 + r, 3, regions[r].W);
                }
        }

        // Each light's box of cells in each cascade (or that it is broad, or outside), worked out once; then the cells are counted, laid out and filled
        // in two passes over the boxes, with no list per cell (the lights in their given order in every list).
        var boxes = Scratch.Boxes;
        var counts = Scratch.Counts;
        Array.Clear(counts);
        Span<int> broadCount = stackalloc int[Levels];
        for (var level = 0; level < Levels; level++)
        {
            var size = CellSize(level);
            for (var i = 0; i < count; i++)
            {
                var l = lights[i];
                var reach = l.Range + l.Extents.Length();
                var low = ((l.Position - origin) - new Vector3(reach) - corners[level]) / size;
                var high = ((l.Position - origin) + new Vector3(reach) - corners[level]) / size;
                ref var box = ref boxes[level * MaxLights + i];
                if (high.X <= 0 || high.Y <= 0 || high.Z <= 0 || low.X >= Cells || low.Y >= Cells || low.Z >= Cells) { box = Box.None; continue; }
                low = Vector3.Max(low, Vector3.Zero);
                box = new Box((int)low.X, (int)low.Y, (int)low.Z, Math.Min((int)high.X, Cells - 1), Math.Min((int)high.Y, Cells - 1), Math.Min((int)high.Z, Cells - 1));
                if (box.Cells > BroadCells) { box = box with { Broad = true }; broadCount[level]++; continue; }
                for (var z = box.Z0; z <= box.Z1; z++)
                    for (var y = box.Y0; y <= box.Y1; y++)
                        for (var x = box.X0; x <= box.X1; x++)
                            counts[CellIndex(level, x, y, z)]++;
            }
        }

        // Where each list starts: the cascades' everywhere lists first, then every cell's.
        var next = 0;
        var starts = Scratch.Starts;
        Span<int> broadAt = stackalloc int[Levels];
        for (var level = 0; level < Levels; level++)
        {
            var listed = Math.Min(broadCount[level], MaxPerCell);
            data[20 + level] = Pack(next, listed, next + listed);
            broadAt[level] = next;
            next += listed;
        }
        for (var cell = 0; cell < CellCount; cell++)
        {
            if (counts[cell] == 0) continue;
            var listed = Math.Min(counts[cell], MaxPerCell);
            data[cellStart * 4 + cell] = Pack(next, listed, next + listed);
            starts[cell] = next;
            counts[cell] = 0;   // from here on, how many are written
            next += listed;
        }

        var indices = data.AsSpan(indexStart * 4, MaxIndices);
        for (var level = 0; level < Levels; level++)
        {
            var written = 0;
            for (var i = 0; i < count; i++)
            {
                var box = boxes[level * MaxLights + i];
                if (box.Outside) continue;
                if (box.Broad)
                {
                    if (written < MaxPerCell && broadAt[level] + written < MaxIndices) indices[broadAt[level] + written] = (uint)i;
                    written++;
                    continue;
                }
                for (var z = box.Z0; z <= box.Z1; z++)
                    for (var y = box.Y0; y <= box.Y1; y++)
                        for (var x = box.X0; x <= box.X1; x++)
                        {
                            var cell = CellIndex(level, x, y, z);
                            var k = counts[cell]++;
                            if (k < MaxPerCell && starts[cell] + k < MaxIndices) indices[starts[cell] + k] = (uint)i;
                        }
            }
        }
        return data;
    }

    /// <summary>A light's cells in one cascade: inclusive bounds, or outside it, or so many it goes in the cascade's everywhere list.</summary>
    readonly record struct Box(int X0, int Y0, int Z0, int X1, int Y1, int Z1)
    {
        public bool Outside { get; init; }
        public bool Broad { get; init; }
        public int Cells => (X1 - X0 + 1) * (Y1 - Y0 + 1) * (Z1 - Z0 + 1);
        public static Box None => new(0, 0, 0, -1, -1, -1) { Outside = true };
    }

    /// <summary>Working space kept per thread, so building the grid allocates nothing.</summary>
    static class Scratch
    {
        [ThreadStatic] static Box[]? _boxes;
        [ThreadStatic] static int[]? _counts, _starts;
        public static Box[] Boxes => _boxes ??= new Box[MaxLights * Levels];
        public static int[] Counts => _counts ??= new int[CellCount];
        public static int[] Starts => _starts ??= new int[CellCount];
    }

    /// <summary>A list's start and length in one uint; an empty list if the index list ran out of room for it.</summary>
    static uint Pack(int start, int count, int end) => end > MaxIndices ? 0u : (uint)(start << 8 | count);

    public static int CellIndex(int level, int x, int y, int z) => ((level * Cells + z) * Cells + y) * Cells + x;

    /// <summary>The lights the shaders would consider at <paramref name="point"/> (relative to the render origin), read back from a built buffer, as the shaders read it.</summary>
    public static IReadOnlyList<int> LightsAt(uint[] data, Vector3 point)
    {
        float F(int entry, int lane) => BitConverter.UInt32BitsToSingle(data[entry * 4 + lane]);
        var cellStart = (int)data[17];
        var indexStart = (int)data[18];
        for (var level = 0; level < Levels; level++)
        {
            var corner = new Vector3(F(1 + level, 0), F(1 + level, 1), F(1 + level, 2));
            var cell = (point - corner) / F(1 + level, 3);
            if (cell.X < 0 || cell.Y < 0 || cell.Z < 0 || cell.X >= Cells || cell.Y >= Cells || cell.Z >= Cells) continue;
            var found = new List<int>();
            foreach (var packed in new[] { data[20 + level], data[cellStart * 4 + CellIndex(level, (int)cell.X, (int)cell.Y, (int)cell.Z)] })
                for (var k = 0; k < (int)(packed & 255); k++) found.Add((int)data[indexStart * 4 + (int)(packed >> 8) + k]);
            return found;
        }
        return [];
    }
}
