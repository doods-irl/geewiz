using System.Numerics;

namespace Geewiz;

/// <summary>What the land carried on past a terrain's edges is like.</summary>
public enum LandGeography
{
    /// <summary>More of the terrain itself: patches of its own ground, turned and blended.</summary>
    LikeTheTerrain,
    /// <summary>Ranges of peaks running one way, with country between.</summary>
    Mountains,
    Hills,
    Plains,
    /// <summary>Flat-topped uplands in tiers over lower ground.</summary>
    Mesas,
    /// <summary>Land on one side, falling away to a sea floor on the other (add an ocean to fill it).</summary>
    Coast,
}

/// <summary>
/// The land carried on beyond a terrain's edges, for looking at (it has no collision and can't be sculpted). It joins exactly: at the edge it has the terrain's own heights and
/// carries its slope on (the ground just outside is the ground just inside, turned over). Further out it is the geography chosen: either patches of the terrain's inner ground,
/// each turned and flipped its own way and blended into its neighbours so nothing repeats in rows, or country of another kind at a larger scale. Past
/// <see cref="Terrain.BeyondDetail"/> it sinks quickly towards flat, with only <see cref="Terrain.BeyondFarRelief"/> of its relief left, and runs on like that to
/// <see cref="Terrain.BeyondDistance"/>, the horizon. Its paint goes with it. All of it is always drawn (views push their far plane out to hold it), so it is made to be cheap:
/// rings of tiles round the terrain, each ring three times the size of the one inside it, split finer only near the terrain and the camera.
/// </summary>
public sealed class TerrainBeyond(Terrain terrain)
{
    /// <summary>
    /// A square of the continuation. Ring 0 is the eight tiles the size of the footprint round the terrain; each ring after is eight tiles three times as wide round that.
    /// (<see cref="CopyX"/>, <see cref="CopyZ"/>) says which of the eight (never 0, 0, which is what the rings inside cover); the tile is halved <see cref="Level"/> times.
    /// </summary>
    public readonly record struct Node(int Ring, int CopyX, int CopyZ, int Level, int X, int Z)
    {
        internal int RidgeCells { get; init; }
    }

    const int MaxRings = 6;

    readonly Dictionary<Node, (Mesh Mesh, long Used)> _meshes = [];
    int _signature;
    long _selections;

    Vector2 Size => new(terrain.Size.X, terrain.Size.Z);

    /// <summary>How far out the join takes to turn from "the edge carried on" into land of its own, in metres (longer into other country than into more of the same).</summary>
    public float Blend
    {
        get
        {
            float span = (terrain.BeyondGeography == LandGeography.LikeTheTerrain ? .18f : .5f) * MathF.Min(terrain.Size.X,terrain.Size.Z);
            // Small authored sites can sit many metres above the regional surface.
            // Avoid forcing that elevation difference into a narrow wall around the site.
            return terrain.Landscape == null ? span : MathF.Max(220,span);
        }
    }

    // ---------------------------------------------------------------- the ground

    /// <summary>A patch of the terrain's inner ground standing at a point: where on the terrain it reads from, and its share.</summary>
    public readonly record struct Patch(Vector2 From, float Weight);

    /// <summary>The ground's height at a point in the terrain's own space (x and z from the middle of its footprint). Inside the footprint it is the terrain's own.</summary>
    public float HeightAt(float x, float z)
    {
        var distance = Outside(x, z);
        if (distance <= 0) return terrain.HeightAtLocal(x, z);

        // Close by: the edge's height, carried on with the slope it arrived with (the point as far inside as this is outside, upside down).
        var half = Size * 0.5f;
        var point = new Vector2(x, z);
        var edge = Vector2.Clamp(point, -half, half);
        var inside = Vector2.Clamp(edge * 2 - point, -half, half);
        var carried = 2 * terrain.HeightAtLocal(edge.X, edge.Y) - terrain.HeightAtLocal(inside.X, inside.Y);
        if (terrain.Landscape is { } land)
        {
            var p = land.Province;
            return Maths.Lerp(carried, land.Sampler.Height(x+p.East, z+p.North), Join(distance));
        }

        var datum = Datum;
        float own;
        if (terrain.Landscape == null && terrain.BeyondGeography == LandGeography.LikeTheTerrain)
        {
            Span<Patch> patches = stackalloc Patch[3];
            Patches(x, z, patches);
            own = 0;
            foreach (var patch in patches) own += terrain.HeightAtLocal(patch.From.X, patch.From.Y) * patch.Weight;
            // Slow rises and hollows of its own, so the horizon isn't one level.
            var rise = Noise.Perlin(x / (Size.X * 0.9f) + 3.7f, z / (Size.Y * 0.9f) + 11.2f) * terrain.Size.Y * 0.16f * Math.Clamp(terrain.BeyondVariation, 0, 1);
            own += rise * Maths.SmoothStep(0, Blend * 3, distance);
        }
        else own = Geography(x, z, datum);

        // Past the distance that deserves detail it sinks towards flat, fast.
        var fade = Falloff(distance);
        if (fade > 0) own = datum + (own - datum) * Maths.Lerp(1, Math.Clamp(terrain.BeyondFarRelief, 0, 1), fade);
        return Maths.Lerp(carried, own, Join(distance));
    }

    /// <summary>How far the join has turned from the edge carried on (0) into the land's own (1).</summary>
    float Join(float distance) => Maths.SmoothStep(0, MathF.Max(Blend, 1), distance);

    /// <summary>How far the detail has gone at a distance past the edges: 0 up to <see cref="Terrain.BeyondDetail"/>, 1 by twice that.</summary>
    public float Falloff(float distance)
    {
        var near = MathF.Max(terrain.BeyondDetail, 0);
        return Maths.SmoothStep(near, near * 2 + 1, distance);
    }

    /// <summary>How far outside the footprint a point is (0 inside).</summary>
    public float Outside(float x, float z) => Vector2.Max(new Vector2(MathF.Abs(x), MathF.Abs(z)) - Size * 0.5f, Vector2.Zero).Length();

    int _datumVersion = -1;
    float _datum;

    /// <summary>The level the far land settles to: the mean height of the terrain's edges.</summary>
    public float Datum
    {
        get
        {
            if (_datumVersion == terrain.HeightVersion) return _datum;
            var half = Size * 0.5f;
            var sum = 0f;
            const int Along = 64;
            for (var i = 0; i < Along; i++)
            {
                var t = (i + 0.5f) / Along * 2 - 1;
                sum += terrain.HeightAtLocal(t * half.X, -half.Y) + terrain.HeightAtLocal(t * half.X, half.Y) + terrain.HeightAtLocal(-half.X, t * half.Y) + terrain.HeightAtLocal(half.X, t * half.Y);
            }
            _datum = sum / (Along * 4);
            _datumVersion = terrain.HeightVersion;
            return _datum;
        }
    }

    static float Fbm(Vector2 p, int octaves)
    {
        var (sum, size) = (0f, 1f);
        for (var i = 0; i < octaves; i++)
        {
            sum += Noise.Perlin(p.X + i * 17.31f, p.Y - i * 9.77f) * size;
            p *= 2.03f;
            size *= 0.5f;
        }
        return sum;
    }

    /// <summary>Country of another kind: from noise, at the scale of <see cref="Terrain.BeyondFeature"/>, standing round the level of the terrain's edges.</summary>
    float Geography(float x, float z, float datum)
    {
        var feature = MathF.Max(terrain.BeyondFeature, 100);
        var relief = terrain.BeyondRelief > 0 ? terrain.BeyondRelief : terrain.Size.Y * 0.8f;
        var seed = terrain.BeyondSeed;
        var p = new Vector2(x, z) / feature + new Vector2(seed * 13.7f % 97, seed * 31.3f % 89);
        var bend = new Vector2(Noise.Perlin(p.X * 0.7f + 5.2f, p.Y * 0.7f), Noise.Perlin(p.X * 0.7f, p.Y * 0.7f - 8.1f)) * (0.9f * Math.Clamp(terrain.BeyondVariation, 0, 1));
        var q = p + bend;
        var (sin, cos) = MathF.SinCos(terrain.BeyondDirection * MathF.PI / 180);
        switch (terrain.BeyondGeography)
        {
            case LandGeography.Mountains:
            {
                var (ridge, size, at, sharp) = (0f, 0.55f, q, 1f);
                for (var i = 0; i < 5; i++)
                {
                    var n = 1 - MathF.Min(MathF.Abs(Noise.Perlin(at.X + i * 7.1f, at.Y - i * 3.3f)) * 1.7f, 1);
                    n *= n;
                    ridge += n * size * sharp;
                    sharp = Math.Clamp(n * 1.8f, 0.2f, 1);     // detail gathers on the crests
                    at *= 2.1f;
                    size *= 0.5f;
                }
                // Ranges: stretched along the heading, with lower country between them.
                var along = p.X * cos + p.Y * sin;
                var across = -p.X * sin + p.Y * cos;
                var range = Maths.SmoothStep(-0.2f, 0.2f, Noise.Perlin(along * 0.4f + 2.2f, across * 1.1f + 0.4f));
                return datum + relief * (2.2f * ridge * (0.4f + 0.6f * range) - 0.5f);
            }
            case LandGeography.Hills: return datum + relief * 0.6f * Fbm(q, 5);
            case LandGeography.Plains: return datum + relief * 0.07f * Fbm(q * 1.6f, 4);
            case LandGeography.Mesas:
            {
                var v = Fbm(q, 4);
                return datum + relief * (-0.35f + 0.75f * Maths.SmoothStep(0.02f, 0.08f, v) + 0.4f * Maths.SmoothStep(0.26f, 0.3f, v) + 0.05f * Fbm(q * 6, 3));
            }
            default:
            {
                // A coast across the heading, a feature's length out, wandering.
                var half = Size * 0.5f;
                var out_ = x * cos + z * sin - (MathF.Abs(half.X * cos) + MathF.Abs(half.Y * sin)) - feature * 0.6f + Fbm(p * 0.9f, 4) * feature * 0.8f;
                var land = datum + relief * 0.4f * Fbm(q, 5);
                return Maths.Lerp(land, datum - relief * 0.9f, Maths.SmoothStep(-feature * 0.25f, feature * 0.25f, out_));
            }
        }
    }

    /// <summary>The three patches of the terrain's inner ground that share a point, when the land is more of the same (see <see cref="LandGeography.LikeTheTerrain"/>).</summary>
    public void Patches(float x, float z, Span<Patch> patches)
    {
        var half = Size * 0.5f;
        var point = new Vector2(x, z);

        // A lattice of triangles, bent by slow noise; each of its corners holds a patch of the inner ground.
        var across = MathF.Min(Size.X, Size.Y);
        var spacing = across * 0.36f;
        var bend = across * 0.09f * (0.4f + Math.Clamp(terrain.BeyondVariation, 0, 1));
        var (nx, nz) = (x / (spacing * 1.3f), z / (spacing * 1.3f));
        var q = point + new Vector2(Noise.Perlin(nx + 17.3f, nz - 4.1f), Noise.Perlin(nx - 8.7f, nz + 29.9f)) * (bend * 1.5f);

        const float Slant = 0.57735027f;
        var sx = (q.X - q.Y * Slant) / spacing;
        var sz = q.Y * 2 * Slant / spacing;
        var (i, j) = ((int)MathF.Floor(sx), (int)MathF.Floor(sz));
        var (fx, fz) = (sx - i, sz - j);
        Span<(int I, int J, float W)> corners = stackalloc (int, int, float)[3];
        if (fx + fz < 1) (corners[0], corners[1], corners[2]) = ((i, j, 1 - fx - fz), (i + 1, j, fx), (i, j + 1, fz));
        else (corners[0], corners[1], corners[2]) = ((i + 1, j + 1, fx + fz - 1), (i, j + 1, 1 - fx), (i + 1, j, 1 - fz));

        var total = 0f;
        for (var k = 0; k < 3; k++)
        {
            var (ci, cj, w) = corners[k];
            var corner = new Vector2((ci + cj * 0.5f) * spacing, cj * 0.8660254f * spacing);
            var random = new Random(HashCode(ci, cj));
            var (sin, cos) = MathF.SinCos(random.NextSingle() * MathF.Tau);
            var offset = q - corner;
            if (random.Next(2) == 1) offset.X = -offset.X;
            var turned = new Vector2(offset.X * cos - offset.Y * sin, offset.X * sin + offset.Y * cos);
            // The patch reaches a lattice spacing from its middle; the middle is kept far enough in that it never reads the borders (where a simulated terrain is least like itself).
            var room = Vector2.Max(half * 0.94f - new Vector2(spacing), Vector2.Zero);
            var middle = new Vector2(random.NextSingle() * 2 - 1, random.NextSingle() * 2 - 1) * room;
            w = MathF.Pow(w, 9);         // narrow hand-overs: averaged ground loses its terraces and cliffs, so most places are wholly one patch
            patches[k] = new Patch(Vector2.Clamp(middle + turned, -half, half), w);
            total += w;
        }
        for (var k = 0; k < 3; k++) patches[k] = patches[k] with { Weight = patches[k].Weight / total };

        static int HashCode(int a, int b) => unchecked((a * 73856093) ^ (b * 19349663) ^ 0x5f3759df);
    }

    /// <summary>The point of the footprint whose paint the carried-on edge takes: the ground just inside, turned over.</summary>
    Vector2 Turned(Vector2 point)
    {
        var half = Size * 0.5f;
        var edge = Vector2.Clamp(point, -half, half);
        return Vector2.Clamp(edge * 2 - point, -half, half);
    }

    // ---------------------------------------------------------------- its paint

    /// <summary>The land's paint maps, finest first: round the terrain, the middle distance, and out to the horizon.</summary>
    public enum PaintBand { Near, Mid, Far }

    sealed class Ring(string name)
    {
        public readonly string Name = name;
        public readonly List<(string Key, Texture Texture)> Maps = [];
        public int Signature;
        public long BuiltAt;
    }

    readonly Ring[] _rings = [new("near"), new("mid"), new("far")];

    /// <summary>Which paint maps a square takes.</summary>
    public static PaintBand BandOf(Node node) => node.Ring == 0 ? PaintBand.Near : node.Ring <= 2 ? PaintBand.Mid : PaintBand.Far;

    static int PaintSize(PaintBand band) => band == PaintBand.Near ? 768 : 512;

    (Vector2 Low, Vector2 Extent) PaintArea(PaintBand band)
    {
        var half = band switch
        {
            PaintBand.Near => Size * 1.5f,
            PaintBand.Mid => TileSize(Size, 3) * 0.5f,
            _ => Vector2.Min(TileSize(Size, Math.Max(Rings, 1)) * 0.5f, Size * 0.5f + new Vector2(Reach * 1.5f)),
        };
        return (-half, half * 2);
    }

    /// <summary>How a mesh's texture coordinates (the terrain's own, carried on past 0 and 1) find a place in a paint map: scale, then offset.</summary>
    public Vector4 PaintTiling(PaintBand band)
    {
        var (low, extent) = PaintArea(band);
        var scale = Size / extent;
        var offset = (-Size * 0.5f - low) / extent;
        return new Vector4(scale.X, scale.Y, offset.X, offset.Y);
    }

    /// <summary>The land's own paint map for a group of four layers, as a texture key.</summary>
    public string PaintTexture(int group, PaintBand band)
    {
        var ring = _rings[(int)band];
        var signature = System.HashCode.Combine(terrain.Version, Signature) | 1;
        if (ring.Maps.Count == 0 || signature != ring.Signature && Environment.TickCount64 - ring.BuiltAt > 300) // (painting changes it every frame: caught up a few times a second)
        {
            BuildPaint(ring, band);
            (ring.Signature, ring.BuiltAt) = (signature, Environment.TickCount64);
        }
        return ring.Maps[Math.Clamp(group, 0, ring.Maps.Count - 1)].Key;
    }

    // The terrain's paint, read at up to this many points a side, and what it is painted with by height and slope.
    const int SourceSize = 512, Heights = 24, Slopes = 6;

    sealed record Source(int Version, int Size, byte[][] Groups, float[] ByShape, float Low, float High);

    Source? _source;

    Source Paint
    {
        get
        {
            if (_source is { } have && have.Version == terrain.Version) return have;
            var data = terrain.Data;
            var groups = (data.LayerCount + 3) / 4;
            var size = Math.Min(data.PaintResolution, SourceSize);
            var from = Enumerable.Range(0, groups).Select(g => data.PaintResolution <= SourceSize ? data.AllPaint(g) : data.ReadPaintScaled(g, size)).ToArray();

            // What the terrain wears at each height and steepness: country of another kind is dressed the same way.
            const int Samples = 160;
            var half = Size * 0.5f;
            var step = Size / Samples;
            var heights = new float[Samples * Samples];
            for (var j = 0; j < Samples; j++)
                for (var i = 0; i < Samples; i++) heights[j * Samples + i] = terrain.HeightAtLocal(-half.X + (i + 0.5f) * step.X, -half.Y + (j + 0.5f) * step.Y);
            var (low, high) = (heights.Min(), heights.Max());
            var table = new float[Heights * Slopes * groups * 4];
            var counts = new float[Heights * Slopes];
            Span<float> one = stackalloc float[groups * 4];
            for (var j = 0; j < Samples; j++)
                for (var i = 0; i < Samples; i++)
                {
                    var h = heights[j * Samples + i];
                    var sx = (heights[j * Samples + Math.Min(i + 1, Samples - 1)] - h) / step.X;
                    var sz = (heights[Math.Min(j + 1, Samples - 1) * Samples + i] - h) / step.Y;
                    var bin = Bin(h, MathF.Sqrt(sx * sx + sz * sz), low, high);
                    one.Clear();
                    Read(from, size, new Vector2(-half.X + (i + 0.5f) * step.X, -half.Y + (j + 0.5f) * step.Y), 1, one);
                    for (var c = 0; c < one.Length; c++) table[bin * one.Length + c] += one[c];
                    counts[bin]++;
                }
            var filled = Enumerable.Range(0, counts.Length).Where(b => counts[b] > 0).ToArray();
            for (var b = 0; b < counts.Length; b++)
            {
                // A height and steepness the terrain hasn't got takes the nearest it has.
                var like = counts[b] > 0 ? b : filled.MinBy(f => Math.Abs(f / Slopes - b / Slopes) + 2 * Math.Abs(f % Slopes - b % Slopes));
                for (var c = 0; c < groups * 4; c++) table[b * groups * 4 + c] = counts[b] > 0 ? table[b * groups * 4 + c] / counts[b] : 0;
                if (counts[b] == 0) for (var c = 0; c < groups * 4; c++) table[b * groups * 4 + c] = table[like * groups * 4 + c] / (like < b ? 1 : counts[like]);
            }
            return _source = new Source(terrain.Version, size, from, table, low, high);
        }
    }

    static int Bin(float height, float slope, float low, float high)
    {
        var h = Math.Clamp((int)((height - low) / MathF.Max(high - low, 0.01f) * Heights), 0, Heights - 1);
        var s = Math.Clamp((int)(MathF.Atan(slope) / (MathF.PI / 2.4f) * Slopes), 0, Slopes - 1);
        return h * Slopes + s;
    }

    /// <summary>The terrain's paint at a point of its footprint, between its four nearest, added in by a share.</summary>
    void Read(byte[][] groups, int size, Vector2 at, float share, Span<float> into)
    {
        if (share <= 0) return;
        var u = Math.Clamp((at.X / Size.X + 0.5f) * size - 0.5f, 0, size - 1);
        var v = Math.Clamp((at.Y / Size.Y + 0.5f) * size - 0.5f, 0, size - 1);
        var (x0, y0) = ((int)u, (int)v);
        var (x1, y1) = (Math.Min(x0 + 1, size - 1), Math.Min(y0 + 1, size - 1));
        var (tx, ty) = (u - x0, v - y0);
        for (var g = 0; g < groups.Length; g++)
            for (var c = 0; c < 4; c++)
            {
                var top = groups[g][(y0 * size + x0) * 4 + c] * (1 - tx) + groups[g][(y0 * size + x1) * 4 + c] * tx;
                var bottom = groups[g][(y1 * size + x0) * 4 + c] * (1 - tx) + groups[g][(y1 * size + x1) * 4 + c] * tx;
                into[g * 4 + c] += (top * (1 - ty) + bottom * ty) * share;
            }
    }

    /// <summary>How many layer weights <see cref="Weights"/> writes (four to a group).</summary>
    public int WeightCount => (terrain.Data.LayerCount + 3) / 4 * 4;

    /// <summary>
    /// The layer weights (0 to 255) at a point of the land, adding up to about 255: the terrain's own inside it; past the edges, paint carried on from the border and then either
    /// the same patches the heights come from, or what the terrain wears at that height and <paramref name="slope"/> (rise over run).
    /// </summary>
    public void Weights(float x, float z, float height, float slope, Span<float> into)
    {
        var source = Paint;
        into[..WeightCount].Clear();
        var point = new Vector2(x, z);
        var distance = Outside(x, z);
        if (distance <= 0)
        {
            Read(source.Groups, source.Size, point, 1, into);
            return;
        }
        var half = Size * 0.5f;
        var join = Join(distance);
        Read(source.Groups, source.Size, Vector2.Clamp(Vector2.Clamp(point, -half, half) * 2 - point, -half, half), 1 - join, into);
        if (join <= 0) return;
        if (terrain.Landscape == null && terrain.BeyondGeography == LandGeography.LikeTheTerrain)
        {
            Span<Patch> patches = stackalloc Patch[3];
            Patches(x, z, patches);
            foreach (var patch in patches) Read(source.Groups, source.Size, patch.From, join * patch.Weight, into);
            return;
        }
        // Sample between the centres of the learned height and slope bins. Nearest-bin
        // lookup paints horizontal stripes when a small site's elevation range is narrow.
        float h = Math.Clamp((height-source.Low)/MathF.Max(source.High-source.Low,.01f)*Heights-.5f,0,Heights-1);
        float s = Math.Clamp(MathF.Atan(slope)/(MathF.PI/2.4f)*Slopes-.5f,0,Slopes-1);
        int i = Math.Min((int)h,Heights-2), j = Math.Min((int)s,Slopes-2);
        int count = WeightCount, lo = (i*Slopes+j)*count, hi = lo+Slopes*count;
        var table = source.ByShape;
        for (int c=0;c<count;c++)
        {
            float a = Maths.Lerp(table[lo+c],table[lo+count+c],s-j);
            float b = Maths.Lerp(table[hi+c],table[hi+count+c],s-j);
            into[c] += Maths.Lerp(a,b,h-i)*join;
        }
    }

    void BuildPaint(Ring ring, PaintBand band)
    {
        var side = PaintSize(band);
        var count = WeightCount;
        _ = Paint;                  // made once, before the rows that read it
        _ = Datum;
        var to = Enumerable.Range(0, count / 4).Select(_ => new byte[side * side * 4]).ToArray();
        var (low, extent) = PaintArea(band);
        var cell = extent / side;
        var shaped = terrain.Landscape != null || terrain.BeyondGeography != LandGeography.LikeTheTerrain;
        var heights = new float[shaped ? side * side : 0];
        if (shaped) Parallel.For(0, side, row => { for (var column = 0; column < side; column++) heights[row * side + column] = HeightAt(low.X + (column + 0.5f) * cell.X, low.Y + (row + 0.5f) * cell.Y); });
        Parallel.For(0, side, row =>
        {
            Span<float> mixed = stackalloc float[count];
            for (var column = 0; column < side; column++)
            {
                var point = low + new Vector2((column + 0.5f) * cell.X, (row + 0.5f) * cell.Y);
                var (height, slope) = (0f, 0f);
                if (shaped)
                {
                    height = heights[row * side + column];
                    var sx = (heights[row * side + Math.Min(column + 1, side - 1)] - height) / cell.X;
                    var sz = (heights[Math.Min(row + 1, side - 1) * side + column] - height) / cell.Y;
                    slope = MathF.Sqrt(sx * sx + sz * sz);
                }
                Weights(point.X, point.Y, height, slope, mixed);
                for (var c = 0; c < count; c++) to[c / 4][(row * side + column) * 4 + c % 4] = (byte)Math.Clamp(mixed[c] + 0.5f, 0, 255);
            }
        });
        for (var g = 0; g < to.Length; g++)
        {
            if (g >= ring.Maps.Count)
            {
                var key = $"terrain:beyond-{ring.Name}:{Guid.NewGuid():N}";
                var texture = new Texture("terrain beyond paint", side, side, to[g]);
                Textures.AddEmbedded(key, texture);
                ring.Maps.Add((key, texture));
            }
            else
            {
                Buffer.BlockCopy(to[g], 0, ring.Maps[g].Texture.Pixels, 0, to[g].Length);
                ring.Maps[g].Texture.Touch();
            }
        }
    }

    // ---------------------------------------------------------------- the squares

    /// <summary>How far past the edges the land goes, as set.</summary>
    internal float Reach
    {
        get
        {
            var province = terrain.Landscape?.Province;
            var reach = Math.Clamp(terrain.BeyondDistance, 0, province?.Span * .5f ?? 150000);
            if (province is not { Island: true } || terrain.Landscape?.Recipe?.SeaLevel is not > 0) return reach;
            // Beyond the last possible headland the sampler is pure seabed. Drawing it out to the
            // mountain horizon wastes rings and can expose a rim of sand behind the ocean surface.
            float edge = province.IslandExtent;
            var corner = new Vector2(Math.Abs(province.East)+edge, Math.Abs(province.North)+edge);
            float coast = Vector2.Max(corner-Size*.5f,Vector2.Zero).Length();
            return Math.Min(reach, coast+Blend);
        }
    }

    /// <summary>Changes whenever any setting that shapes the land past the edges does.</summary>
    public int Signature => System.HashCode.Combine(System.HashCode.Combine(terrain.Size, terrain.BeyondDistance, terrain.BeyondVariation, terrain.BeyondGeography, terrain.Landscape?.Province),
        System.HashCode.Combine(terrain.BeyondRelief, terrain.BeyondFeature, terrain.BeyondDirection, terrain.BeyondDetail, terrain.BeyondFarRelief, terrain.BeyondSeed));

    /// <summary>How many rings of tiles it takes to get there.</summary>
    int Rings => Reach <= 0 ? 0 : Math.Clamp((int)MathF.Ceiling(MathF.Log(1 + 2 * Reach / MathF.Max(MathF.Min(Size.X, Size.Y), 1), 3) - 0.01f), 1, MaxRings);

    /// <summary>How far from the middle of the terrain, along x or z, anything of it may be (what a view's far plane has to reach).</summary>
    public float Extent => MathF.Max(Size.X, Size.Y) * 0.5f + MathF.Min(Reach * 1.5f, MathF.Max(Size.X, Size.Y) * 0.5f * (MathF.Pow(3, Rings) - 1));

    static Vector2 TileSize(Vector2 size, int ring) => size * MathF.Pow(3, ring);

    /// <summary>A node's box in the terrain's own space.</summary>
    public (Vector3 Min, Vector3 Max) Bounds(Node node)
    {
        var tile = TileSize(Size, node.Ring);
        var step = tile / (1 << node.Level);
        var low = new Vector2(node.CopyX * tile.X - tile.X / 2 + node.X * step.X, node.CopyZ * tile.Y - tile.Y / 2 + node.Z * step.Y);
        return (new Vector3(low.X, -terrain.Size.Y * 0.3f, low.Y), new Vector3(low.X + step.X, Math.Max(terrain.Size.Y * 1.4f, (terrain.Landscape?.Province.Relief ?? 0) * 3), low.Y + step.Y));
    }

    /// <summary>
    /// The squares to draw from a camera position (in the terrain's space): all the land out to <see cref="Terrain.BeyondDistance"/> from the footprint that passes
    /// <paramref name="visible"/>, in finer squares near the camera. Land far from the terrain stays coarse however near the camera gets to it.
    /// </summary>
    public void Select(Vector3 camera, List<Node> nodes, Func<Vector3, Vector3, bool>? visible = null)
    {
        _selections++;
        if (_meshes.Count > 1200) foreach (var old in _meshes.Where(m => m.Value.Used < _selections - 64).Select(m => m.Key).ToList()) _meshes.Remove(old);
        Collect(camera, nodes, visible);
    }

    // Squares out of view, built ahead on a worker one at a time, so that turning the camera finds them ready
    // instead of building them all in that frame (Hillside: up to 80 ms of squares on a quarter turn).
    Task<Mesh>? _ahead;
    Node _aheadNode;
    int _aheadSignature;
    readonly List<Node> _around = [];

    /// <summary>
    /// Builds ahead, on a worker thread, the squares <see cref="Select"/> would pick around <paramref name="camera"/> in every direction that aren't built
    /// yet: the nearest first, one at a time. Each is kept when done, unless the ground or settings changed meanwhile. Call once a frame after drawing.
    /// Returns whether a square is being built.
    /// </summary>
    public bool PrepareAround(Vector3 camera)
    {
        CheckSignature();
        AcceptPrepared();
        if (_ahead is not null) return true;
        _around.Clear();
        Collect(camera, _around, null);
        Node? nearest = null;
        var best = float.MaxValue;
        foreach (var node in _around)
        {
            if (_meshes.ContainsKey(node)) continue;
            var (min, max) = Bounds(node);
            var d = Vector3.DistanceSquared(Vector3.Clamp(camera, min, max), camera);
            if (d < best) (best, nearest) = (d, node);
        }
        if (nearest is not { } next) return false;
        (_aheadNode, _aheadSignature) = (next, _signature);
        _ahead = Task.Run(() => Build(next));
        return true;
    }

    internal bool IsBuilt(Node node) { CheckSignature(); return _meshes.ContainsKey(node); }

    void CheckSignature()
    {
        var signature = System.HashCode.Combine(terrain.HeightVersion, Signature) | 1;
        if (signature == _signature) return;
        _signature = signature;
        _meshes.Clear();
    }

    void Collect(Vector3 camera, List<Node> nodes, Func<Vector3, Vector3, bool>? visible)
    {
        var size = Size;
        var reach = Reach;
        if (reach <= 0) return;
        var finest = MathF.Max(size.X, size.Y) / 16;

        void Visit(Node node)
        {
            var (min, max) = Bounds(node);
            var fromCore = Vector2.Max(Vector2.Max(new Vector2(min.X, min.Z) - size * 0.5f, -size * 0.5f - new Vector2(max.X, max.Z)), Vector2.Zero).Length();
            if (fromCore > reach) return;
            if (visible is not null && !visible(min, max)) return;
            var d = new Vector3(MathF.Max(MathF.Max(min.X - camera.X, camera.X - max.X), 0), MathF.Max(MathF.Max(min.Y - camera.Y, camera.Y - max.Y), 0), MathF.Max(MathF.Max(min.Z - camera.Z, camera.Z - max.Z), 0)).Length();
            var width = MathF.Max(max.X - min.X, max.Z - min.Z);
            // Past the distance that deserves detail, squares stay a good share of their distance from the terrain, however near the camera is.
            var coarsest = fromCore * Maths.Lerp(0.15f, 0.6f, Falloff(fromCore));
            if (width > finest * 1.01f && width > coarsest && MathF.Max(d, fromCore * 0.9f) < 1.1f * width)
            {
                for (var j = 0; j < 2; j++)
                    for (var i = 0; i < 2; i++) Visit(node with { Level = node.Level + 1, X = node.X * 2 + i, Z = node.Z * 2 + j });
                return;
            }
            // Resolve incised slopes independently of the size of the editable window.
            // Keep the tile count fixed and cap the extra vertices on the far horizon.
            if (terrain.Landscape?.Province is { Island:false, RidgeIncision:>0 } && width>320)
                node=node with { RidgeCells=width<=960 ? 32 : width<=2000 ? 64 : 96 };   // a far square is as wide as it is far: 96 cells keep ridges to about 40 m at 4 km
            nodes.Add(node);
        }

        for (var ring = 0; ring < Rings; ring++)
            for (var cz = -1; cz <= 1; cz++)
                for (var cx = -1; cx <= 1; cx++)
                    if (cx != 0 || cz != 0) Visit(new Node(ring, cx, cz, 0, 0, 0));
    }

    // A worker can finish between the previous draw's PrepareAround and this
    // lookup. Publish before a cache miss causes a second synchronous build.
    void AcceptPrepared()
    {
        if (_ahead is { IsCompleted: true } done)
        {
            if (done.IsCompletedSuccessfully && _aheadSignature == _signature && !_meshes.ContainsKey(_aheadNode)) _meshes[_aheadNode] = (done.Result, _selections);
            else _ = done.Exception;   // (changed while it was built: dropped)
            _ahead = null;
        }
    }

    internal Task<Mesh>? PendingTile => _ahead;

    /// <summary>A square's ground as a mesh, made again only when the terrain or the settings changed.</summary>
    public Mesh NodeMesh(Node node)
    {
        CheckSignature();
        if (_ahead!=null) AcceptPrepared();
        if (_meshes.TryGetValue(node, out var cached))
        {
            _meshes[node] = (cached.Mesh, _selections);
            return cached.Mesh;
        }
        using var timing=Profiler.Scope("Terrain: build horizon tile");
        var mesh = Build(node);
        _meshes[node] = (mesh, _selections);
        return mesh;
    }

    /// <summary>Grid cells along a square's side: the outer rings, only ever seen from far off, get a quarter of the triangles.</summary>
    public static int CellsIn(Node node) => Math.Max(node.RidgeCells, node.Ring == 0 ? 32 : node.Ring <= 2 ? 16 : 8);

    Mesh Build(Node node)
    {
        var cells = CellsIn(node);
        var n = cells + 1;
        var (min, max) = Bounds(node);
        var step = new Vector2((max.X - min.X) / cells, (max.Z - min.Z) / cells);
        var size = Size;
        var core = terrain.CellSize;
        var half = size * 0.5f;

        // Heights over the square and one point past each side (the normals read their neighbours).
        var wide = n + 2;
        var heights = new float[wide * wide];
        Parallel.For(0, wide, j =>
        {
            for (var i = 0; i < wide; i++) heights[j * wide + i] = HeightAt(min.X + (i - 1) * step.X, min.Z + (j - 1) * step.Y);
        });

        var positions = new List<Vector3>(n * n + 4 * n);
        var normals = new List<Vector3>(n * n + 4 * n);
        var uvs = new List<Vector2>(n * n + 4 * n);
        for (var j = 0; j < n; j++)
            for (var i = 0; i < n; i++)
            {
                var (x, z) = (min.X + i * step.X, min.Z + j * step.Y);
                var at = (j + 1) * wide + i + 1;
                positions.Add(new Vector3(x, heights[at], z));
                float sx, sz;
                if (Outside(x, z) < MathF.Max(core.X, core.Y) * 1.5f)
                {
                    // At the join: read the slope over the terrain's own spacing, so the light matches across it.
                    sx = (HeightAt(x + core.X, z) - HeightAt(x - core.X, z)) / (2 * core.X);
                    sz = (HeightAt(x, z + core.Y) - HeightAt(x, z - core.Y)) / (2 * core.Y);
                }
                else
                {
                    sx = (heights[at + 1] - heights[at - 1]) / (2 * step.X);
                    sz = (heights[at + wide] - heights[at - wide]) / (2 * step.Y);
                }
                normals.Add(Vector3.Normalize(new Vector3(-sx, 1, -sz)));
                uvs.Add(new Vector2(x, z) / size + new Vector2(0.5f));   // the terrain's own, carried on: layer pictures tile on, and the paint maps are found from them
            }

        var indices = new List<uint>(cells * cells * 6 + cells * 24);
        for (var j = 0; j < cells; j++)
            for (var i = 0; i < cells; i++)
            {
                uint v00 = (uint)(j * n + i), v10 = v00 + 1, v01 = (uint)((j + 1) * n + i), v11 = v01 + 1;
                indices.AddRange([v00, v01, v11, v00, v11, v10]);
            }

        // Skirts hang from the edges so squares at different detail (and the terrain beside them) leave no cracks.
        var skirt = MathF.Max(step.X, step.Y) * 1.5f + 2;
        uint Drop(uint v)
        {
            positions.Add(positions[(int)v] - new Vector3(0, skirt, 0));
            normals.Add(normals[(int)v]);
            uvs.Add(uvs[(int)v]);
            return (uint)(positions.Count - 1);
        }
        void Edge(uint a, uint b, bool flip)
        {
            uint a2 = Drop(a), b2 = Drop(b);
            if (!flip) indices.AddRange([a, b, b2, a, b2, a2]);
            else indices.AddRange([b, a, a2, b, a2, b2]);
        }
        for (var i = 0; i < cells; i++)
        {
            Edge((uint)i, (uint)(i + 1), flip: false);
            Edge((uint)(cells * n + i), (uint)(cells * n + i + 1), flip: true);
            Edge((uint)(i * n), (uint)((i + 1) * n), flip: true);
            Edge((uint)(i * n + cells), (uint)((i + 1) * n + cells), flip: false);
        }
        return new Mesh($"Beyond {node.Ring}:{node.CopyX},{node.CopyZ} L{node.Level}", [.. positions], [.. normals], [.. indices], [.. uvs]);
    }
}
