using System.Numerics;

namespace Geewiz;

/// <summary>A shape of land that can be stamped onto a terrain in one go (see <see cref="TerrainLandforms"/>).</summary>
public enum Landform
{
    /// <summary>A peak with spurs and gullies.</summary>
    Mountain,
    /// <summary>A flat-topped table with steep sides.</summary>
    Mesa,
    /// <summary>A hollow with a raised rim.</summary>
    Crater,
    /// <summary>A crest along a drawn line.</summary>
    Ridge,
    /// <summary>A trough along a drawn line.</summary>
    Valley,
}

/// <summary>
/// Whole landforms, placed at a point or drawn along a line: the broad strokes of a landscape, which a brush makes slowly and badly. Their outlines are bent and their faces
/// roughened by noise (the same seed gives the same shape), and they join the ground that is there rather than replacing it.
/// </summary>
public static class TerrainLandforms
{
    /// <summary>
    /// Stamps a landform: at the first of <paramref name="path"/> (world space), or along all of it for a ridge or valley (a mesa follows the line too).
    /// <paramref name="width"/> is how far it reaches either side, <paramref name="height"/> how tall or deep, <paramref name="ruggedness"/> 0 smooth to 1 broken.
    /// Returns how many grid points changed. Undo by restoring <see cref="Terrain.Capture"/> taken before.
    /// </summary>
    public static int Stamp(Terrain terrain, Landform kind, IReadOnlyList<Vector3> path, float width, float height, float ruggedness = 0.5f, int seed = 1)
    {
        if (path.Count == 0 || width <= 0 || height <= 0 || terrain.Entity is null) return 0;
        if (!Matrix4x4.Invert(terrain.Entity.Transform.WorldMatrix(), out var inverse)) return 0;
        var line = path.Select(p => Vector3.Transform(p, inverse)).Select(p => new Vector2(p.X, p.Z)).ToList();
        if (kind is Landform.Mountain or Landform.Crater) line = [line[0]];
        ruggedness = Math.Clamp(ruggedness, 0, 1);

        var size = new Vector2(terrain.Size.X, terrain.Size.Z);
        var cell = terrain.CellSize;
        var n = terrain.Resolution;
        var reach = width * 1.6f;
        var low = line.Aggregate(Vector2.Min) - new Vector2(reach);
        var high = line.Aggregate(Vector2.Max) + new Vector2(reach);
        int x0 = Math.Max(0, (int)((low.X + size.X / 2) / cell.X)), x1 = Math.Min(n - 1, (int)MathF.Ceiling((high.X + size.X / 2) / cell.X));
        int z0 = Math.Max(0, (int)((low.Y + size.Y / 2) / cell.Y)), z1 = Math.Min(n - 1, (int)MathF.Ceiling((high.Y + size.Y / 2) / cell.Y));
        var ground = terrain.HeightAtLocal(line[0].X, line[0].Y);
        var shift = new Vector2(seed * 37.7f % 211, seed * 91.3f % 173);
        var changed = 0;

        for (var j = z0; j <= z1; j++)
            for (var i = x0; i <= x1; i++)
            {
                var point = new Vector2(i * cell.X - size.X / 2, j * cell.Y - size.Y / 2);
                var coarse = point / (width * 0.7f) + shift;
                var bent = point + new Vector2(Noise.Perlin(coarse.X, coarse.Y), Noise.Perlin(coarse.X + 19.1f, coarse.Y - 7.3f)) * (width * 0.55f * ruggedness);
                var t = Distance(bent, line) / width;
                var reachOut = kind == Landform.Crater ? 1.45f : 1f;
                if (t >= reachOut) continue;

                var fine = point / (width * 0.22f) + shift;
                // Ridged noise: sharp crests with soft hollows between, as water leaves a slope.
                var gullies = 1 - MathF.Abs(Noise.Perlin(fine.X, fine.Y)) * 2 + (1 - MathF.Abs(Noise.Perlin(fine.X * 2.3f + 5, fine.Y * 2.3f)) * 2) * 0.5f;
                var was = terrain.HeightAtGrid(i, j);
                float now;
                switch (kind)
                {
                    case Landform.Mountain or Landform.Ridge:
                    {
                        var profile = MathF.Pow(1 - Maths.SmoothStep(0, 1, t), 1.35f);
                        now = was + height * profile * (1 + (gullies - 0.9f) * 0.35f * ruggedness);
                        break;
                    }
                    case Landform.Valley:
                    {
                        var profile = 1 - Maths.SmoothStep(0.15f, 1, t);
                        now = was - height * profile * (1 + (gullies - 0.9f) * 0.15f * ruggedness);
                        break;
                    }
                    case Landform.Mesa:
                    {
                        var profile = 1 - Maths.SmoothStep(0.68f, 1, t);
                        var top = ground + height + Noise.Perlin(fine.X * 0.5f, fine.Y * 0.5f) * height * 0.08f * ruggedness;
                        now = Maths.Lerp(was, MathF.Max(was, top), profile);
                        break;
                    }
                    default:
                    {
                        var bowl = t < 0.8f ? -height * (1 - t * t / 0.64f) : 0;
                        var rim = height * 0.35f * MathF.Exp(-MathF.Pow((t - 0.92f) / 0.18f, 2)) * (1 - Maths.SmoothStep(1.2f, 1.45f, t));
                        now = was + bowl + rim * (1 + (gullies - 0.9f) * 0.3f * ruggedness);
                        break;
                    }
                }
                now = Math.Clamp(now, 0, terrain.Size.Y);
                if (MathF.Abs(now - was) < 0.001f) continue;
                terrain.SetHeightAtGrid(i, j, now);
                changed++;
            }
        if (changed > 0) terrain.Refresh();
        return changed;
    }

    /// <summary>
    /// Rebuilds a band round the terrain's border, <paramref name="width"/> metres wide, from the land just inside it, carried outwards at the slope it arrives with: for land
    /// made with a moat or rim round its edge (which shows as a square once the land carries on past it). The paint is carried out the same way. Returns how many points changed.
    /// </summary>
    public static int MendEdges(Terrain terrain, float width)
    {
        var n = terrain.Resolution;
        var cell = terrain.CellSize;
        int mx = Math.Clamp((int)MathF.Round(width / cell.X), 0, (n - 1) / 3), mz = Math.Clamp((int)MathF.Round(width / cell.Y), 0, (n - 1) / 3);
        if (mx == 0 && mz == 0) return 0;
        var changed = 0;
        var data = terrain.Data;
        var paint = data.PaintResolution;
        int px = (int)MathF.Round(mx / (float)(n - 1) * paint), pz = (int)MathF.Round(mz / (float)(n - 1) * paint);
        // Heights: each point of the band is the point as far inside the band's inner line, turned upside down about the height on that line.
        for (var j = 0; j < n; j++)
            for (var i = 0; i < n; i++)
            {
                int bi = Math.Clamp(i, mx, n - 1 - mx), bj = Math.Clamp(j, mz, n - 1 - mz);
                if (bi == i && bj == j) continue;
                var was = terrain.HeightAtGrid(i, j);
                var line = terrain.HeightAtGrid(bi, bj);
                var inside = terrain.HeightAtGrid(Math.Clamp(2 * bi - i, mx, n - 1 - mx), Math.Clamp(2 * bj - j, mz, n - 1 - mz));
                var outward = MathF.Sqrt((bi - i) * (bi - i) / (float)Math.Max(mx * mx, 1) + (bj - j) * (bj - j) / (float)Math.Max(mz * mz, 1));
                // The slope carried on, easing towards level further out so a steep one doesn't run away.
                var now = Math.Clamp(line + (line - inside) * (1 - 0.5f * Math.Min(outward, 1)), 0, terrain.Size.Y);
                if (MathF.Abs(now - was) < 0.001f) continue;
                terrain.SetHeightAtGrid(i, j, now);
                changed++;
            }
        Span<byte> weights = stackalloc byte[Terrain.MaxLayers];
        for (var j = 0; j < paint; j++)
            for (var i = 0; i < paint; i++)
            {
                int bi = Math.Clamp(i, px, paint - 1 - px), bj = Math.Clamp(j, pz, paint - 1 - pz);
                if (bi == i && bj == j) continue;
                var layers = weights[..data.LayerCount];
                data.GetWeights(Math.Clamp(2 * bi - i, px, paint - 1 - px), Math.Clamp(2 * bj - j, pz, paint - 1 - pz), layers);
                data.SetWeights(i, j, layers);
            }
        if (changed > 0) terrain.Refresh();
        return changed;
    }

    /// <summary>A pad to level: a rectangle (its middle, world; half its size; its yaw in degrees) and the height (world) its ground is to stand at.</summary>
    public readonly record struct Pad(Vector3 Centre, Vector2 Half, float Height, float Yaw);

    /// <summary>
    /// Levels a pad for something to stand on: the ground within a rectangle (centred at <paramref name="centre"/>, <paramref name="half"/> metres either way, turned
    /// <paramref name="yaw"/> degrees) is brought to <paramref name="height"/> (world), eased back to the land around over <paramref name="blend"/> metres. Returns how many
    /// grid points changed.
    /// </summary>
    public static int Level(Terrain terrain, Vector3 centre, Vector2 half, float height, float blend = 8, float yaw = 0) => Level(terrain, [new Pad(centre, half, height, yaw)], blend);

    /// <summary>
    /// Levels several pads at once, so neighbours don't spoil one another: ground under a pad stands at that pad's height; between and around them it eases from one to the
    /// next and out to the land. <paramref name="ceiling"/> gives, for a world point, the highest the ground may be there (or null). Returns how many grid points changed.
    /// </summary>
    public static int Level(Terrain terrain, IReadOnlyList<Pad> pads, float blend = 8, Func<Vector3, float?>? ceiling = null)
    {
        if (pads.Count == 0 || terrain.Entity is null || !Matrix4x4.Invert(terrain.Entity.Transform.WorldMatrix(), out var inverse)) return 0;
        var n = terrain.Resolution;
        var cell = terrain.CellSize;
        var size = new Vector2(terrain.Size.X, terrain.Size.Z);
        var margin = MathF.Max(cell.X, cell.Y);          // a grid point past the edge too, so the whole pad is flat between points
        blend = MathF.Max(blend, 0.01f);
        var weights = new Dictionary<int, (float Sum, float Weighted, float Most)>();
        var flat = new Dictionary<int, float>();
        foreach (var pad in pads)
        {
            var middle = Vector3.Transform(pad.Centre with { Y = pad.Height }, inverse);
            var level = Math.Clamp(middle.Y, 0, terrain.Size.Y);
            var (sin, cos) = MathF.SinCos(pad.Yaw * MathF.PI / 180);
            var reach = pad.Half.Length() + blend + margin * 2;
            int x0 = Math.Max(0, (int)((middle.X - reach + size.X / 2) / cell.X)), x1 = Math.Min(n - 1, (int)MathF.Ceiling((middle.X + reach + size.X / 2) / cell.X));
            int z0 = Math.Max(0, (int)((middle.Z - reach + size.Y / 2) / cell.Y)), z1 = Math.Min(n - 1, (int)MathF.Ceiling((middle.Z + reach + size.Y / 2) / cell.Y));
            for (var j = z0; j <= z1; j++)
                for (var i = x0; i <= x1; i++)
                {
                    var offset = new Vector2(i * cell.X - size.X / 2 - middle.X, j * cell.Y - size.Y / 2 - middle.Z);
                    var turned = new Vector2(offset.X * cos - offset.Y * sin, offset.X * sin + offset.Y * cos);
                    var past = Vector2.Max(Vector2.Abs(turned) - pad.Half, Vector2.Zero).Length();
                    var key = j * n + i;
                    if (past <= 0) { flat[key] = level; continue; }
                    var outside = Vector2.Max(Vector2.Abs(turned) - pad.Half - new Vector2(margin), Vector2.Zero).Length();
                    if (outside >= blend) continue;
                    var w = 1 - Maths.SmoothStep(0, blend, outside);
                    var (sum, weighted, most) = weights.GetValueOrDefault(key);
                    weights[key] = (sum + w * w, weighted + w * w * level, MathF.Max(most, w));
                }
        }
        var changed = 0;
        foreach (var key in weights.Keys.Union(flat.Keys))
        {
            int i = key % n, j = key / n;
            var was = terrain.HeightAtGrid(i, j);
            float now;
            if (flat.TryGetValue(key, out var under)) now = under;
            else
            {
                var (sum, weighted, most) = weights[key];
                now = Maths.Lerp(was, weighted / sum, most);
            }
            // Where something stands over the ground (a road), it is not raised through it.
            if (ceiling is not null && ceiling(Vector3.Transform(new Vector3(i * cell.X - size.X / 2, now, j * cell.Y - size.Y / 2), terrain.Entity.Transform.WorldMatrix())) is { } roof)
                now = MathF.Min(now, MathF.Max(roof - terrain.Entity.Transform.WorldPosition().Y, 0));
            if (MathF.Abs(now - was) < 0.001f) continue;
            terrain.SetHeightAtGrid(i, j, now);
            changed++;
        }
        if (changed > 0) terrain.Refresh();
        return changed;
    }

    /// <summary>How far a point is from a line through some points (from the point itself, with only one).</summary>
    public static float Distance(Vector2 point, IReadOnlyList<Vector2> line)
    {
        var nearest = Vector2.Distance(point, line[0]);
        for (var i = 1; i < line.Count; i++)
        {
            var (a, b) = (line[i - 1], line[i]);
            var along = b - a;
            var length = along.LengthSquared();
            var t = length > 1e-8f ? Math.Clamp(Vector2.Dot(point - a, along) / length, 0, 1) : 0;
            nearest = MathF.Min(nearest, Vector2.Distance(point, a + along * t));
        }
        return nearest;
    }
}
