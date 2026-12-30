using System.Numerics;

namespace Geewiz.Editor;

/// <summary>One decal as a view draws it: from the world into its box (-0.5 to 0.5 each way), where its pictures are in the sheet (corner and size; size 0: none), and how it covers.</summary>
public readonly record struct DecalInstance(Matrix4x4 ToBox, Vector3 Center, Vector3 Extent, Vector4 Picture, Vector4 Normals, Vector4 Color, Vector4 Cover, Vector4 Surface);

/// <summary>The decals a view shows, bottom one first, and the sheet with their pictures.</summary>
public sealed record DecalView(DecalInstance[] Decals, Texture Sheet)
{
    /// <summary>The most a view takes: the nearest, when a scene has more.</summary>
    public const int Most = 512;

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Scene, DecalSheet> Sheets = new();

    /// <summary>The scene's decals as seen from <paramref name="camera"/>, or null if there are none to show.</summary>
    public static DecalView? From(Scene? scene, Vector3 camera)
    {
        if (scene is null) return null;
        List<(Decal Decal, DecalInstance Instance, float Distance, int Place)>? shown = null;
        DecalSheet? sheet = null;
        var place = 0;
        foreach (var decal in scene.Active<Decal>())
        {
            place++;
            if (!decal.Enabled) continue;
            var box = decal.Box();
            if (!Matrix4x4.Invert(box, out var toBox)) continue;
            var center = box.Translation;
            var extent = (Vector3.Abs(new(box.M11, box.M12, box.M13)) + Vector3.Abs(new(box.M21, box.M22, box.M23)) + Vector3.Abs(new(box.M31, box.M32, box.M33))) / 2;
            if (!float.IsFinite(center.X + center.Y + center.Z + extent.X + extent.Y + extent.Z)) continue;
            var distance = Vector3.Max(Vector3.Abs(camera - center) - extent, Vector3.Zero).Length();
            var fade = decal.DrawDistance > 0 ? Math.Clamp((decal.DrawDistance - distance) / (decal.DrawDistance * 0.2f), 0, 1) : 1;
            var opacity = Math.Clamp(decal.Opacity, 0, 1) * Math.Clamp(decal.Color.W, 0, 1) * decal.Fade * fade;
            if (opacity <= 0.002f) continue;
            var instance = new DecalInstance(toBox, center, extent, default, default,
                new Vector4(decal.Color.X, decal.Color.Y, decal.Color.Z, Math.Clamp(decal.ColorAmount, 0, 1)),
                new Vector4(opacity, Math.Clamp(decal.AngleFade, 0, 0.95f), MathF.Max(decal.NormalStrength, 0), MathF.Max(decal.Glow, 0)),
                new Vector4(Math.Clamp(decal.Smoothness, 0, 1), Math.Clamp(decal.Metallic, 0, 1), Math.Clamp(decal.ShineAmount, 0, 1), 0));
            (shown ??= []).Add((decal, instance, distance, place));
        }
        if (shown is null) return null;
        if (shown.Count > Most) shown = [.. shown.OrderBy(s => s.Distance).Take(Most)];
        shown.Sort((a, b) => a.Decal.Order != b.Decal.Order ? a.Decal.Order.CompareTo(b.Decal.Order) : a.Place.CompareTo(b.Place));

        lock (sheet = Sheets.GetValue(scene, _ => new()))
        {
            sheet.Begin();
            var pictures = new List<(Texture Picture, Texture? Normals)>(shown.Count);
            foreach (var (decal, _, _, _) in shown)
            {
                var (picture, normals) = string.IsNullOrEmpty(decal.Texture) || Textures.Load(decal.Texture) is not { } image ? DecalPictures.Of(decal.Picture) : (image, null);
                if (!string.IsNullOrEmpty(decal.NormalMap)) normals = Textures.Load(decal.NormalMap) ?? normals;
                pictures.Add((picture, decal.NormalStrength > 0 ? normals : null));
            }
            // All in first, as the sheet may grow and move them; then where each has ended up.
            foreach (var (picture, normals) in pictures)
            {
                sheet.Place(picture, false);
                if (normals is not null) sheet.Place(normals, true);
            }
            var decals = new List<DecalInstance>(shown.Count);
            for (var i = 0; i < shown.Count; i++)
            {
                var decal = shown[i].Decal;
                if (sheet.Place(pictures[i].Picture, false) is not { } at) continue;
                var bumps = pictures[i].Normals is { } n && sheet.Place(n, true) is { } b ? Part(b, decal) : default;
                decals.Add(shown[i].Instance with { Picture = Part(at, decal), Normals = bumps });
            }
            return decals.Count == 0 ? null : new DecalView([.. decals], sheet.Picture);
        }
    }

    /// <summary>The one picture of a sheet of them that the decal shows.</summary>
    static Vector4 Part(Vector4 at, Decal decal)
    {
        var (across, down) = (Math.Max(decal.Columns, 1), Math.Max(decal.Rows, 1));
        if (across * down == 1) return at;
        var frame = (decal.Frame % (across * down) + across * down) % (across * down);
        return new(at.X + frame % across * at.Z / across, at.Y + frame / across * at.W / down, at.Z / across, at.W / down);
    }
}

/// <summary>
/// The decals of a view, in the same buffer as its lights (<see cref="LightClusters"/>) and found the same way: a grid of lists round the camera, here with cells of 2 m close by (marks are small and
/// lie thick), then 8, 32 and 128 m. In 16-byte entries from where the lights' header points: <br/>
/// [0] decals, cells per side, cascades, entries per decal <br/>
/// [1] where the decals, the cell table and the index list start, and the sheet's width in pixels (a float) <br/>
/// [2..5] each cascade's corner (relative to the render origin) and cell size <br/>
/// [6] each cascade's list of decals too big for cells, packed as the cells are <br/>
/// then the decals, the cells and the index list. Lists are in drawing order, bottom decal first.
/// </summary>
public static class DecalClusters
{
    public const int Cells = 16, Levels = 4, HeaderEntries = 7, DecalEntries = 8, MaxIndices = 16384, MaxPerCell = 255, BroadCells = 96;
    public const int CellCount = Cells * Cells * Cells * Levels;
    public const int Entries = HeaderEntries + DecalView.Most * DecalEntries + CellCount / 4 + MaxIndices / 4;

    public static float CellSize(int level) => 2f * MathF.Pow(4, level);

    /// <summary>Writes the decals into <paramref name="data"/> (cleared) from entry <paramref name="start"/> on.</summary>
    public static void Write(uint[] data, int start, DecalView view, Vector3 origin, Vector3 camera)
    {
        var decals = view.Decals;
        var count = Math.Min(decals.Length, DecalView.Most);
        var decalStart = start + HeaderEntries;
        var cellStart = decalStart + DecalView.Most * DecalEntries;
        var indexStart = cellStart + CellCount / 4;
        void F(int entry, int lane, float value) => data[entry * 4 + lane] = BitConverter.SingleToUInt32Bits(value);
        void V(int entry, Vector4 v) { F(entry, 0, v.X); F(entry, 1, v.Y); F(entry, 2, v.Z); F(entry, 3, v.W); }

        (data[start * 4], data[start * 4 + 1], data[start * 4 + 2], data[start * 4 + 3]) = ((uint)count, Cells, Levels, DecalEntries);
        (data[start * 4 + 4], data[start * 4 + 5], data[start * 4 + 6]) = ((uint)decalStart, (uint)cellStart, (uint)indexStart);
        F(start + 1, 3, view.Sheet.Width);
        for (var i = 0; i < count; i++)
        {
            var d = decals[i];
            var at = decalStart + i * DecalEntries;
            // Rows of world-to-box, with the render origin taken in: box = (dot(row, point) + w).
            var m = Matrix4x4.CreateTranslation(origin) * d.ToBox;
            V(at, new(m.M11, m.M21, m.M31, m.M41));
            V(at + 1, new(m.M12, m.M22, m.M32, m.M42));
            V(at + 2, new(m.M13, m.M23, m.M33, m.M43));
            V(at + 3, d.Picture);
            V(at + 4, d.Normals);
            V(at + 5, d.Color);
            V(at + 6, d.Cover);
            V(at + 7, d.Surface);
        }

        // Counted, laid out, then filled, in order, so every list comes out in drawing order.
        var counts = new int[CellCount];
        var starts = new int[CellCount];
        var next = 0;
        for (var level = 0; level < Levels; level++)
        {
            var size = CellSize(level);
            var corner = new Vector3(MathF.Floor(camera.X / size), MathF.Floor(camera.Y / size), MathF.Floor(camera.Z / size)) * size - new Vector3(Cells / 2 * size) - origin;
            V(start + 2 + level, new(corner, size));

            (int X0, int Y0, int Z0, int X1, int Y1, int Z1)? BoxOf(in DecalInstance d)
            {
                var low = (d.Center - origin - d.Extent - corner) / size;
                var high = (d.Center - origin + d.Extent - corner) / size;
                if (high.X <= 0 || high.Y <= 0 || high.Z <= 0 || low.X >= Cells || low.Y >= Cells || low.Z >= Cells) return null;
                low = Vector3.Max(low, Vector3.Zero);
                high = Vector3.Min(high, new Vector3(Cells - 1));
                return ((int)low.X, (int)low.Y, (int)low.Z, (int)high.X, (int)high.Y, (int)high.Z);
            }
            static bool Broad((int X0, int Y0, int Z0, int X1, int Y1, int Z1) b) => (b.X1 - b.X0 + 1) * (b.Y1 - b.Y0 + 1) * (b.Z1 - b.Z0 + 1) > BroadCells;

            var broad = 0;
            for (var i = 0; i < count; i++)
            {
                if (BoxOf(decals[i]) is not { } b) continue;
                if (Broad(b)) { broad++; continue; }
                for (var z = b.Z0; z <= b.Z1; z++) for (var y = b.Y0; y <= b.Y1; y++) for (var x = b.X0; x <= b.X1; x++) counts[LightClusters.CellIndex(level, x, y, z)]++;
            }
            uint Room(int wanted, out int from)
            {
                from = next;
                var take = Math.Min(Math.Min(wanted, MaxPerCell), MaxIndices - next);
                next += take;
                return (uint)(from << 8 | take);
            }
            var packed = Room(broad, out var broadAt);
            data[(start + 6) * 4 + level] = packed;
            var most = (int)(packed & 255);
            for (int cell = level * Cells * Cells * Cells, end = cell + Cells * Cells * Cells; cell < end; cell++)
                if (counts[cell] > 0) { data[cellStart * 4 + cell] = Room(counts[cell], out starts[cell]); counts[cell] = 0; }
            var written = 0;
            for (var i = 0; i < count; i++)
            {
                if (BoxOf(decals[i]) is not { } b) continue;
                if (Broad(b)) { if (written < most) data[indexStart * 4 + broadAt + written++] = (uint)i; continue; }
                for (var z = b.Z0; z <= b.Z1; z++)
                    for (var y = b.Y0; y <= b.Y1; y++)
                        for (var x = b.X0; x <= b.X1; x++)
                        {
                            var cell = LightClusters.CellIndex(level, x, y, z);
                            if (counts[cell] < (int)(data[cellStart * 4 + cell] & 255)) data[indexStart * 4 + starts[cell] + counts[cell]++] = (uint)i;
                        }
            }
        }
    }

    /// <summary>The decals the shaders would consider at <paramref name="point"/> (relative to the render origin), read back as they read them.</summary>
    public static List<int> At(uint[] data, Vector3 point)
    {
        var start = (int)data[23];
        if (start == 0) return [];
        float F(int entry, int lane) => BitConverter.UInt32BitsToSingle(data[entry * 4 + lane]);
        for (var level = 0; level < Levels; level++)
        {
            var cell = (point - new Vector3(F(start + 2 + level, 0), F(start + 2 + level, 1), F(start + 2 + level, 2))) / F(start + 2 + level, 3);
            if (cell.X < 0 || cell.Y < 0 || cell.Z < 0 || cell.X >= Cells || cell.Y >= Cells || cell.Z >= Cells) continue;
            var found = new List<int>();
            foreach (var packed in new[] { data[(start + 6) * 4 + level], data[data[start * 4 + 5] * 4 + LightClusters.CellIndex(level, (int)cell.X, (int)cell.Y, (int)cell.Z)] })
                for (var k = 0; k < (int)(packed & 255); k++) found.Add((int)data[data[start * 4 + 6] * 4 + (packed >> 8) + k]);
            return [.. found.Order()];
        }
        return [];
    }
}
