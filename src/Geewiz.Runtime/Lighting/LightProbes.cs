using System.Numerics;
using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>
/// The light of a grid of places: for each, nine spherical-harmonic coefficients (see <see cref="SkyIrradiance"/>) of the light that reaches it from every direction, kept as <b>ratios</b>:
/// how much of the open sky's ambient the place gets from each way a surface can face (a function over the sphere, itself kept as nine coefficients). A place under a canopy has ratios below 1
/// (and tinted green), a place in the open has ratios near 1; multiplied by the sky's ambient as it is now, they give the place's light under today's sun and sky, so the probes follow the time of day. They live in a <c>.probes</c> file (a small binary format: a
/// header, then 27 floats a place) beside the scene.
/// </summary>
public sealed class ProbeData
{
    public const string Extension = ".probes";
    const int Magic = 0x504C5747; // "GWLP"
    const int Version = 6;   // 6: which places are near a mesh; 5: what each place's rays met, and the sun's bounce; 4: distances (what each place can see); 3: added light (lamps' bounce) beside the sky's share; 2 to 5 are still read
    const int FloatsPerProbe = SkyIrradiance.Count * 3;

    static int _revisions;

    public int Nx { get; }
    public int Ny { get; }
    public int Nz { get; }

    /// <summary>The distance between neighbouring places, in metres.</summary>
    public float Spacing { get; }

    /// <summary>Where the first place is, in the world.</summary>
    public Vector3 Min { get; }

    /// <summary>The ratios to the open sky's coefficients: place by place (x fastest, then y, then z), 27 floats each (nine colours).</summary>
    public float[] Coefficients { get; }

    /// <summary>A number for this data, different for every one made or loaded (so what was built from it knows to build again).</summary>
    public int Revision { get; } = Interlocked.Increment(ref _revisions);

    public ProbeData(int nx, int ny, int nz, float spacing, Vector3 min, float[]? coefficients = null)
    {
        (Nx, Ny, Nz, Spacing, Min) = (Math.Max(nx, 1), Math.Max(ny, 1), Math.Max(nz, 1), MathF.Max(spacing, 0.01f), min);
        Coefficients = coefficients is { } c && c.Length == Count * FloatsPerProbe ? c : new float[Count * FloatsPerProbe];
        Added = new float[Count * FloatsPerProbe];
    }

    /// <summary>
    /// Light added on top of the sky's share, as it was baked (not a ratio: it doesn't follow the sky): lamps and glowing meshes bounced off the walls, floors and ceilings round
    /// about, so a lamp-lit room's colour spills onto what is near it. Place by place like <see cref="Coefficients"/>, 27 floats each, folded.
    /// </summary>
    public float[] Added { get; private set; }

    /// <summary>Whether any place has added light (only then is it uploaded and summed).</summary>
    public bool HasAdded => Array.Exists(Added, v => v != 0);

    public void SetAdded(int index, ReadOnlySpan<Vector3> folded)
    {
        for (var i = 0; i < SkyIrradiance.Count; i++)
            (Added[index * FloatsPerProbe + i * 3], Added[index * FloatsPerProbe + i * 3 + 1], Added[index * FloatsPerProbe + i * 3 + 2]) = (folded[i].X, folded[i].Y, folded[i].Z);
    }

    /// <summary>The added light at a point, blended like <see cref="Sample"/>.</summary>
    public void SampleAdded(Vector3 world, Span<Vector3> folded) => Blend(Added, world, folded);

    public int Count => Nx * Ny * Nz;

    // ---------------------------------------------------------------- the sun's bounce, worked out again as the sun moves

    /// <summary>How many directions each place's rays are kept for (fewer than a bake looks in: the bounce off what is round about is smooth).</summary>
    public const int RelightRays = 48;

    /// <summary>The sun's bounce is kept as the first four coefficients (a smooth light with one direction to it), folded like the others.</summary>
    public const int SunCoefficients = 4;

    static Vector3[]? _relightDirections;

    /// <summary>The directions the kept rays go in, the same for every place.</summary>
    public static Vector3[] RelightDirections => _relightDirections ??= SkyIrradiance.EvenDirections(RelightRays);

    /// <summary>
    /// The way a place's kept ray <paramref name="ray"/> goes: <see cref="RelightDirections"/> turned by a rotation of the place's own (fixed, from its index), so that neighbouring places
    /// look in different directions and a hard-edged patch of sun isn't caught by all of them alike (which would show as streaks rather than noise the smoothing takes out).
    /// </summary>
    public static Vector3 RelightDirection(int place, int ray) => Vector3.Transform(RelightDirections[ray], RotationOf(place));

    static Quaternion RotationOf(int place)
    {
        // Three numbers from 0 to 1 out of the index (a hash), made into an evenly spread rotation.
        static float Unit(uint h) { h ^= h >> 16; h *= 0x7feb352d; h ^= h >> 15; h *= 0x846ca68b; h ^= h >> 16; return (h & 0xFFFFFF) / 16777216f; }
        var seed = (uint)place * 3u;
        float u1 = Unit(seed + 0x9e3779b9), u2 = Unit(seed + 0x3c6ef372), u3 = Unit(seed + 0xdaa66d2b);
        float a = MathF.Sqrt(1 - u1), b = MathF.Sqrt(u1);
        return new Quaternion(a * MathF.Sin(MathF.Tau * u2), a * MathF.Cos(MathF.Tau * u2), b * MathF.Sin(MathF.Tau * u3), b * MathF.Cos(MathF.Tau * u3));
    }

    /// <summary>
    /// What one of a place's rays met (only rays that met something are kept): which ray, how far it went (metres), the way the surface faces (folded flat, two 16-bit numbers), its colour
    /// and how much of the light along the ray gets through leaves on the way (8 bits each: red, green, blue, through).
    /// </summary>
    public readonly record struct RayHit(byte Ray, float Distance, uint Normal, uint Colour)
    {
        public static RayHit Of(int ray, float distance, Vector3 normal, Vector3 albedo, float through)
        {
            var p = OctahedralOf(normal);
            static uint Snorm(float v) => (uint)Math.Clamp((int)MathF.Round((v * 0.5f + 0.5f) * 65535), 0, 65535);
            static uint Byte(float v) => (uint)Math.Clamp((int)MathF.Round(v * 255), 0, 255);
            return new RayHit((byte)ray, distance, Snorm(p.X) | Snorm(p.Y) << 16,
                Byte(MathF.Sqrt(Math.Clamp(albedo.X, 0, 1))) | Byte(MathF.Sqrt(Math.Clamp(albedo.Y, 0, 1))) << 8 | Byte(MathF.Sqrt(Math.Clamp(albedo.Z, 0, 1))) << 16 | Byte(through) << 24);
        }

        public Vector3 SurfaceNormal => DirectionOf(new Vector2((Normal & 0xFFFF) / 65535f * 2 - 1, (Normal >> 16) / 65535f * 2 - 1));

        /// <summary>The surface's colour (linear: kept as its square root, for finer steps in the darks).</summary>
        public Vector3 Albedo
        {
            get
            {
                Vector3 c = new((Colour & 0xFF) / 255f, (Colour >> 8 & 0xFF) / 255f, (Colour >> 16 & 0xFF) / 255f);
                return c * c;
            }
        }

        public float Through => (Colour >> 24) / 255f;
    }

    /// <summary>Where each place's rays start in <see cref="Hits"/> (<c>Count + 1</c> entries: place i's are from HitStart[i] to HitStart[i + 1]). Null when they weren't kept.</summary>
    public int[]? HitStart { get; private set; }

    /// <summary>What the places' rays met, place after place. Null when they weren't kept (then the sun's bounce is baked in as it was, or left out).</summary>
    public RayHit[]? Hits { get; private set; }

    public void SetHits(int[] start, RayHit[] hits)
    {
        if (start.Length != Count + 1 || start[^1] != hits.Length) throw new ArgumentException("the starts don't match the hits");
        (HitStart, Hits) = (start, hits);
    }

    /// <summary>What the bake scaled its rays' light by (so that an open place gets the sky's ambient): the sun's bounce is worked out at the same scale.</summary>
    public float BounceScale { get; set; } = 1;

    /// <summary>
    /// The light the sun bounces off what is round about each place, for a white sun of strength 1 from <see cref="SunBounceDirection"/> (a shader multiplies it by the sun's colour as
    /// it is): <see cref="SunCoefficients"/> folded coefficients a place, 12 floats. Null when there is none.
    /// </summary>
    public float[]? SunBounce { get; private set; }

    /// <summary>The way to the sun the bounce was worked out for.</summary>
    public Vector3 SunBounceDirection { get; private set; }

    /// <summary>A number that changes whenever the sun's bounce does (so what was made from it is made again).</summary>
    public int SunRevision { get; private set; }

    public void SetSunBounce(float[] bounce, Vector3 towardsSun)
    {
        if (bounce.Length != Count * SunCoefficients * 3) throw new ArgumentException("one set of coefficients a place");
        (SunBounce, SunBounceDirection) = (bounce, towardsSun);
        SunRevision = Interlocked.Increment(ref _revisions);
    }

    /// <summary>The sun's bounce at a point, for a white sun of strength 1 (four folded coefficients), blended like <see cref="Sample"/>; zero when there is none.</summary>
    public void SampleSunBounce(Vector3 world, Span<Vector3> folded)
    {
        if (SunBounce is { } bounce) Blend(bounce, world, folded[..SunCoefficients]);
        else folded[..SunCoefficients].Clear();
    }

    // ---------------------------------------------------------------- one set of coefficients for the shaders

    /// <summary>
    /// Which places are inside or near a mesh (within a spacing of one), 1 a place. Only between places like these can something stand that one sees and another doesn't, so only there
    /// do the shaders weigh the places by what they can see (the ground needs none: a place under it takes the light of the place above). Null when it wasn't worked out (an older file):
    /// then every place is taken to be near one.
    /// </summary>
    public byte[]? NearMesh { get; set; }

    /// <summary>Whether place <paramref name="index"/> is near a mesh (see <see cref="NearMesh"/>).</summary>
    public bool IsNearMesh(int index) => NearMesh is not { } near || near.Length != Count || near[index] != 0;

    /// <summary>The texels a place takes in the combined texture: nine colours (27 floats) and whether it is near a mesh, four floats a texel.</summary>
    public const int CombinedTexels = 7;

    /// <summary>Relative lighting change that triggers recombination on either backend.</summary>
    public const float RelightThreshold = 0.01f;

    public static bool LightingChanged(Vector3[] a, Vector3[] b, Vector3 sunA, Vector3 sunB)
    {
        if (a.Length != b.Length || a.Length == 0) return true;
        var scale = MathF.Max(MathF.Max(a[0].X, MathF.Max(a[0].Y, a[0].Z)), 1e-3f);
        for (var i = 0; i < a.Length && i < b.Length; i++)
            if (MathF.Max(MathF.Abs(a[i].X - b[i].X), MathF.Max(MathF.Abs(a[i].Y - b[i].Y), MathF.Abs(a[i].Z - b[i].Z))) > RelightThreshold * scale) return true;
        var sunScale = MathF.Max(MathF.Max(sunA.X, MathF.Max(sunA.Y, sunA.Z)), 1e-2f);
        return MathF.Max(MathF.Abs(sunA.X - sunB.X), MathF.Max(MathF.Abs(sunA.Y - sunB.Y), MathF.Abs(sunA.Z - sunB.Z))) > RelightThreshold * sunScale;
    }

    internal const int CombineSamples = 96;
    static float[]? _combinePoly, _combineProject;

    // The folded basis (1, y, z, x, xy, yz, 3z² − 1, xz, x² − y²) at each of a set of even directions, and what projects a function's values there back onto folded coefficients:
    // the plain projection (a coefficient is the mean over the sphere of value × basis function, the function being its constant × the polynomial) then folded (times the constant again).
    static float[] Polynomials(Vector3 d) => [1, d.Y, d.Z, d.X, d.X * d.Y, d.Y * d.Z, 3 * d.Z * d.Z - 1, d.X * d.Z, d.X * d.X - d.Y * d.Y];

    internal static (float[] Poly, float[] Project) CombineTables()
    {
        if (_combinePoly is { } cachedPoly && _combineProject is { } cachedProject) return (cachedPoly, cachedProject);
        const int n = SkyIrradiance.Count;
        // The basis constants: the basis over the polynomial at any direction where the polynomial isn't 0.
        var constants = new float[n];
        Span<float> y = stackalloc float[n];
        var any = Vector3.Normalize(new Vector3(0.3f, 0.5f, 0.8f));
        SkyIrradiance.Basis(any, y);
        var q = Polynomials(any);
        for (var i = 0; i < n; i++) constants[i] = y[i] / q[i];
        var directions = SkyIrradiance.EvenDirections(CombineSamples);
        var poly = new float[CombineSamples * n];
        var project = new float[CombineSamples * n];
        for (var s = 0; s < CombineSamples; s++)
        {
            var p = Polynomials(directions[s]);
            for (var i = 0; i < n; i++)
            {
                poly[s * n + i] = p[i];
                project[s * n + i] = p[i] * constants[i] * constants[i] * 4 * MathF.PI / CombineSamples;
            }
        }
        (_combinePoly, _combineProject) = (poly, project);
        return (poly, project);
    }

    /// <summary>
    /// Every place's light as one set of nine folded coefficients, for the sky (<paramref name="sky"/>, folded, as <see cref="Lighting.ProbeSkySh"/>) and sun (<paramref name="sunColor"/>) as
    /// they are: what <see cref="AmbientAt(Vector3, Vector3, ReadOnlySpan{Vector3}, Vector3)"/> works out direction by direction (the share times the sky, plus the lamps' bounce, plus the sun's),
    /// sampled over the sphere and projected back. Laid out for a 3D texture as <see cref="ForTexture"/> lays out its coefficients: <see cref="CombinedTexels"/> four-float texels a place,
    /// one after another, <c>Nz</c> + 1 slices each; the last float of a place is 1 when it is near a mesh (<see cref="NearMesh"/>).
    /// </summary>
    public float[] Combine(ReadOnlySpan<Vector3> sky, Vector3 sunColor, int threads = 1)
    {
        const int n = SkyIrradiance.Count;
        var (poly, project) = CombineTables();
        var skyK = sky.Length >= n ? sky[..n].ToArray() : new Vector3[n];
        // The sky's light in each sample direction (the same for every place).
        var skyAt = new Vector3[CombineSamples];
        for (var s = 0; s < CombineSamples; s++)
        {
            var v = Vector3.Zero;
            for (var i = 0; i < n; i++) v += skyK[i] * poly[s * n + i];
            skyAt[s] = Vector3.Max(v, Vector3.Zero);
        }
        var perPlace = new float[Count * 28];
        var (share, added, sun) = (Coefficients, Added, SunBounce);
        Parallel.For(0, Count, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, threads) }, index =>
        {
            Span<Vector3> k = stackalloc Vector3[n];
            for (var s = 0; s < CombineSamples; s++)
            {
                Vector3 a = Vector3.Zero, b = Vector3.Zero, c = Vector3.Zero;
                for (var i = 0; i < n; i++)
                {
                    var at = index * FloatsPerProbe + i * 3;
                    var p = poly[s * n + i];
                    a += new Vector3(share[at], share[at + 1], share[at + 2]) * p;
                    b += new Vector3(added[at], added[at + 1], added[at + 2]) * p;
                }
                if (sun is not null)
                    for (var i = 0; i < SunCoefficients; i++)
                    {
                        var at = (index * SunCoefficients + i) * 3;
                        c += new Vector3(sun[at], sun[at + 1], sun[at + 2]) * poly[s * n + i];
                    }
                var value = Vector3.Max(a, Vector3.Zero) * skyAt[s] + Vector3.Max(b, Vector3.Zero) + Vector3.Max(c, Vector3.Zero) * sunColor;
                for (var i = 0; i < n; i++) k[i] += value * project[s * n + i];
            }
            var to = index * 28;
            for (var i = 0; i < n; i++) (perPlace[to + i * 3], perPlace[to + i * 3 + 1], perPlace[to + i * 3 + 2]) = (k[i].X, k[i].Y, k[i].Z);
            perPlace[to + 27] = IsNearMesh(index) ? 1 : 0;
        });
        // Into texels: texel t of a place holds its floats 4t to 4t + 3; each texel index is a slab of Nz + 1 slices (the extra repeats the last, so blending never mixes two).
        var slices = Nz + 1;
        var texels = new float[Nx * Ny * slices * CombinedTexels * 4];
        for (var t = 0; t < CombinedTexels; t++)
            for (var z = 0; z < slices; z++)
                for (var y = 0; y < Ny; y++)
                    for (var x = 0; x < Nx; x++)
                    {
                        var from = IndexOf(x, y, Math.Min(z, Nz - 1)) * 28 + t * 4;
                        var to = (((t * slices + z) * Ny + y) * Nx + x) * 4;
                        (texels[to], texels[to + 1], texels[to + 2], texels[to + 3]) = (perPlace[from], perPlace[from + 1], perPlace[from + 2], perPlace[from + 3]);
                    }
        return texels;
    }

    /// <summary>The combined coefficients of place <paramref name="index"/> from a texture <see cref="Combine"/> made (nine folded colours), for checking it.</summary>
    public void CombinedOf(float[] texels, int index, Span<Vector3> folded)
    {
        int x = index % Nx, y = index / Nx % Ny, z = index / (Nx * Ny), slices = Nz + 1;
        Span<float> f = stackalloc float[28];
        for (var t = 0; t < CombinedTexels; t++)
            for (var c = 0; c < 4; c++) f[t * 4 + c] = texels[(((t * slices + z) * Ny + y) * Nx + x) * 4 + c];
        for (var i = 0; i < SkyIrradiance.Count; i++) folded[i] = new Vector3(f[i * 3], f[i * 3 + 1], f[i * 3 + 2]);
    }

    /// <summary>The texture the shaders read (see <see cref="Combine"/>), as last worked out for the sky and sun of the moment, and a number that changes with it. Null until it is first made.</summary>
    public float[]? Combined { get; private set; }

    public int CombinedRevision { get; private set; }

    /// <summary>What the combined texture was made for: the sky's coefficients and the sun's colour (so it is made again when they change enough).</summary>
    public (Vector3[] Sky, Vector3 Sun)? CombinedFor { get; private set; }

    public void SetCombined(float[] texels, ReadOnlySpan<Vector3> sky, Vector3 sunColor)
    {
        (Combined, CombinedFor) = (texels, (sky.ToArray(), sunColor));
        CombinedRevision = Interlocked.Increment(ref _revisions);
    }

    /// <summary>The sun's bounce laid out for a 3D texture as <see cref="ForTexture"/> lays out the others: four coefficients one after another, <c>Nz</c> + 1 slices each.</summary>
    public float[]? SunBounceTexture()
    {
        if (SunBounce is not { } bounce) return null;
        var slices = Nz + 1;
        var texels = new float[Nx * Ny * slices * SunCoefficients * 4];
        for (var c = 0; c < SunCoefficients; c++)
            for (var z = 0; z < slices; z++)
                for (var y = 0; y < Ny; y++)
                    for (var x = 0; x < Nx; x++)
                    {
                        var from = IndexOf(x, y, Math.Min(z, Nz - 1)) * SunCoefficients * 3 + c * 3;
                        var to = (((c * slices + z) * Ny + y) * Nx + x) * 4;
                        (texels[to], texels[to + 1], texels[to + 2], texels[to + 3]) = (bounce[from], bounce[from + 1], bounce[from + 2], 1);
                    }
        return texels;
    }

    /// <summary>The first four folded coefficients at a normal (the sun's bounce), never below zero.</summary>
    public static Vector3 EvaluateSun(ReadOnlySpan<Vector3> k, Vector3 n) => Vector3.Max(k[0] + k[1] * n.Y + k[2] * n.Z + k[3] * n.X, Vector3.Zero);

    // ---------------------------------------------------------------- what each place can see

    /// <summary>The distances are kept over the sphere as a small square map a place (octahedral: the sphere folded flat), this many texels a side.</summary>
    public const int DistanceTexels = 6;

    /// <summary>A place's map with a texel of border all round (copied from the far side of the fold, so the hardware's blending wraps over the sphere's seams), as uploaded.</summary>
    public const int DistanceTile = DistanceTexels + 2;

    /// <summary>The farthest a distance is kept, in spacings: no surface a place lights is farther than this from it.</summary>
    public const float DistanceReach = 3;

    /// <summary>
    /// How far each place can see in each direction, so that a place behind a wall is not blended into the light of the room in front of it: for each place, <see cref="DistanceTexels"/>²
    /// texels over the sphere (x fastest), two floats each, the mean distance to the first surface and the mean of its square, in spacings (at most <see cref="DistanceReach"/>). Null when it was
    /// not baked (an older file): then the places blend by position alone.
    /// </summary>
    public float[]? Distances { get => _distances; set { _distances = value; _tiles = null; } }

    float[]? _distances;

    /// <summary>Folds a direction onto the square from -1 to 1 (the upper half of the sphere in the middle diamond, the lower half in the corners).</summary>
    public static Vector2 OctahedralOf(Vector3 v)
    {
        var l = MathF.Abs(v.X) + MathF.Abs(v.Y) + MathF.Abs(v.Z);
        if (l < 1e-12f) return Vector2.Zero;
        var p = new Vector2(v.X, v.Y) / l;
        if (v.Z < 0) p = new Vector2((1 - MathF.Abs(p.Y)) * (p.X >= 0 ? 1 : -1), (1 - MathF.Abs(p.X)) * (p.Y >= 0 ? 1 : -1));
        return p;
    }

    /// <summary>The direction a point of the folded square stands for (see <see cref="OctahedralOf"/>).</summary>
    public static Vector3 DirectionOf(Vector2 p)
    {
        var v = new Vector3(p.X, p.Y, 1 - MathF.Abs(p.X) - MathF.Abs(p.Y));
        if (v.Z < 0) (v.X, v.Y) = ((1 - MathF.Abs(p.Y)) * (p.X >= 0 ? 1 : -1), (1 - MathF.Abs(p.X)) * (p.Y >= 0 ? 1 : -1));
        return Vector3.Normalize(v);
    }

    /// <summary>The map's texel (column, row) a bordered tile's texel copies: itself inside, the folded neighbour on the border.</summary>
    static (int Column, int Row) BorderSource(int column, int row)
    {
        const int n = DistanceTexels;
        int c = column - 1, r = row - 1;
        bool left = c < 0, right = c >= n, top = r < 0, bottom = r >= n;
        if ((left || right) && (top || bottom)) return (left ? n - 1 : 0, top ? n - 1 : 0);   // a corner: the opposite corner
        if (top || bottom) return (n - 1 - c, top ? 0 : n - 1);                                // a row above or below: the edge row, mirrored
        if (left || right) return (left ? 0 : n - 1, n - 1 - r);                               // a column beside: the edge column, mirrored
        return (c, r);
    }

    float[]? _tiles;

    /// <summary>The distances as bordered tiles laid side by side in a 3D texture: <c>Nx</c> × <see cref="DistanceTile"/> across, <c>Ny</c> × <see cref="DistanceTile"/> up, <c>Nz</c> deep, two floats a texel. Null when none were baked.</summary>
    public float[]? DistanceTexture()
    {
        if (Distances is not { } source || source.Length != Count * DistanceTexels * DistanceTexels * 2) return null;
        if (_tiles is not null) return _tiles;
        const int b = DistanceTile, n = DistanceTexels;
        int width = Nx * b, height = Ny * b;
        var texels = new float[width * height * Nz * 2];
        for (var z = 0; z < Nz; z++)
            for (var y = 0; y < Ny; y++)
                for (var x = 0; x < Nx; x++)
                {
                    var probe = IndexOf(x, y, z) * n * n * 2;
                    for (var row = 0; row < b; row++)
                        for (var column = 0; column < b; column++)
                        {
                            var (c, r) = BorderSource(column, row);
                            var to = ((z * height + y * b + row) * width + x * b + column) * 2;
                            texels[to] = source[probe + (r * n + c) * 2];
                            texels[to + 1] = source[probe + (r * n + c) * 2 + 1];
                        }
                }
        return _tiles = texels;
    }

    /// <summary>The mean distance (and mean square) place <paramref name="index"/> sees towards <paramref name="direction"/>, in spacings, blended between texels as the GPU blends them.</summary>
    public Vector2 DistanceToward(int index, Vector3 direction)
    {
        if (DistanceTexture() is not { } tiles) return new Vector2(DistanceReach, DistanceReach * DistanceReach);
        const int b = DistanceTile;
        int x = index % Nx, y = index / Nx % Ny, z = index / (Nx * Ny);
        var p = OctahedralOf(direction);
        // In the tile's texels (centres at whole numbers plus a half): the map starts a texel in.
        float u = 1 + (p.X * 0.5f + 0.5f) * DistanceTexels - 0.5f, v = 1 + (p.Y * 0.5f + 0.5f) * DistanceTexels - 0.5f;
        int u0 = Math.Clamp((int)MathF.Floor(u), 0, b - 2), v0 = Math.Clamp((int)MathF.Floor(v), 0, b - 2);
        float fu = Math.Clamp(u - u0, 0, 1), fv = Math.Clamp(v - v0, 0, 1);
        int width = Nx * b, height = Ny * b;
        Vector2 At(int column, int row)
        {
            var i = ((z * height + y * b + row) * width + x * b + column) * 2;
            return new Vector2(tiles[i], tiles[i + 1]);
        }
        return Vector2.Lerp(Vector2.Lerp(At(u0, v0), At(u0 + 1, v0), fu), Vector2.Lerp(At(u0, v0 + 1), At(u0 + 1, v0 + 1), fu), fv);
    }

    /// <summary>
    /// How much place <paramref name="index"/> can see the point <paramref name="world"/> (0 to 1): 1 when the point is nearer than the surfaces the place sees that way, falling off as it goes
    /// behind them, by how spread those distances are (the chance the point is in view, at most, from their mean and variance), so a wall between them hides it.
    /// </summary>
    public float VisibilityOf(int index, Vector3 world)
    {
        if (Distances is null) return 1;
        int x = index % Nx, y = index / Nx % Ny, z = index / (Nx * Ny);
        var offset = world - PositionOf(x, y, z);
        var r = offset.Length() / Spacing;
        if (r < 1e-4f) return 1;
        var m = DistanceToward(index, offset);
        return Chebyshev(m, r);
    }

    /// <summary>The visibility a place's distances (mean, mean square) give a point <paramref name="r"/> spacings away, as the shader works it out.</summary>
    public static float Chebyshev(Vector2 moments, float r)
    {
        if (r <= moments.X) return 1;
        var variance = MathF.Abs(moments.Y - moments.X * moments.X) + 1e-4f;
        var t = r - moments.X;
        var c = variance / (variance + t * t);
        return c * c * c;
    }

    /// <summary>A blend weight's visibility part, as the shader uses it: small ones squeezed smaller (a place that barely sees the point gives almost nothing), never quite 0 (a point no place sees still blends by position).</summary>
    public static float Squeeze(float visibility)
    {
        var v = Math.Clamp(visibility, 0, 1);
        if (v < 0.2f) v *= v * v / 0.04f;
        return MathF.Max(v, 1e-4f);
    }

    /// <summary>The far corner: the position of the last place.</summary>
    public Vector3 Max => Min + new Vector3(Nx - 1, Ny - 1, Nz - 1) * Spacing;

    public int IndexOf(int x, int y, int z) => (z * Ny + y) * Nx + x;

    /// <summary>Where place (x, y, z) is, in the world.</summary>
    public Vector3 PositionOf(int x, int y, int z) => Min + new Vector3(x, y, z) * Spacing;

    public void Set(int index, ReadOnlySpan<Vector3> folded)
    {
        for (var i = 0; i < SkyIrradiance.Count; i++)
            (Coefficients[index * FloatsPerProbe + i * 3], Coefficients[index * FloatsPerProbe + i * 3 + 1], Coefficients[index * FloatsPerProbe + i * 3 + 2]) = (folded[i].X, folded[i].Y, folded[i].Z);
    }

    public void Get(int index, Span<Vector3> folded) => Get(Coefficients, index, folded);

    // A place's coefficients from an array that holds folded.Length of them a place (nine for the sky's share and the added light, four for the sun's bounce).
    static void Get(float[] source, int index, Span<Vector3> folded)
    {
        var stride = folded.Length * 3;
        for (var i = 0; i < folded.Length; i++)
            folded[i] = new Vector3(source[index * stride + i * 3], source[index * stride + i * 3 + 1], source[index * stride + i * 3 + 2]);
    }

    /// <summary>The coefficients at a point of the world: the eight nearest places blended by distance (a point outside the grid takes the nearest edge's).</summary>
    public void Sample(Vector3 world, Span<Vector3> folded) => Blend(Coefficients, world, folded);

    void Blend(float[] source, Vector3 world, Span<Vector3> folded)
    {
        var g = Vector3.Clamp((world - Min) / Spacing, Vector3.Zero, new Vector3(Nx - 1, Ny - 1, Nz - 1));
        int x0 = (int)MathF.Floor(g.X), y0 = (int)MathF.Floor(g.Y), z0 = (int)MathF.Floor(g.Z);
        int x1 = Math.Min(x0 + 1, Nx - 1), y1 = Math.Min(y0 + 1, Ny - 1), z1 = Math.Min(z0 + 1, Nz - 1);
        float fx = g.X - x0, fy = g.Y - y0, fz = g.Z - z0;
        if (Distances is not null)
        {
            // Each corner by how near it is times how well it can see the point, and the blend read at the centre of those weights (as the shaders do: one blend by position, moved
            // towards the places that see the point, so a place behind a wall gives little).
            var centre = Vector3.Zero;
            var total = 0f;
            for (var c = 0; c < 8; c++)
            {
                int x = (c & 1) == 0 ? x0 : x1, y = (c & 2) == 0 ? y0 : y1, z = (c & 4) == 0 ? z0 : z1;
                var near = ((c & 1) == 0 ? 1 - fx : fx) * ((c & 2) == 0 ? 1 - fy : fy) * ((c & 4) == 0 ? 1 - fz : fz);
                if (near <= 0) continue;
                var w = near * Squeeze(VisibilityOf(IndexOf(x, y, z), world));
                centre += new Vector3(x, y, z) * w;
                total += w;
            }
            if (total > 0)
            {
                g = centre / total;
                (fx, fy, fz) = (g.X - x0, g.Y - y0, g.Z - z0);
            }
        }
        for (var i = 0; i < folded.Length; i++) folded[i] = Vector3.Zero;
        Span<Vector3> corner = stackalloc Vector3[folded.Length];
        for (var c = 0; c < 8; c++)
        {
            int x = (c & 1) == 0 ? x0 : x1, y = (c & 2) == 0 ? y0 : y1, z = (c & 4) == 0 ? z0 : z1;
            var w = ((c & 1) == 0 ? 1 - fx : fx) * ((c & 2) == 0 ? 1 - fy : fy) * ((c & 4) == 0 ? 1 - fz : fz);
            if (w <= 0) continue;
            Get(source, IndexOf(x, y, z), corner);
            for (var i = 0; i < folded.Length; i++) folded[i] += corner[i] * w;
        }
    }

    /// <summary>How much of the grid a point is in: 1 well inside, fading to 0 over <paramref name="fade"/> metres at its edge (so the light blends into the sky's, not jumps).</summary>
    public float WeightAt(Vector3 world, float fade)
    {
        // Each way the fade is at most half the grid's width that way (a grid one layer thick has no edge above and below).
        var extent = Max - Min;
        var weight = 1f;
        for (var axis = 0; axis < 3; axis++)
        {
            float lo = axis == 0 ? world.X - Min.X : axis == 1 ? world.Y - Min.Y : world.Z - Min.Z;
            float hi = (axis == 0 ? extent.X : axis == 1 ? extent.Y : extent.Z) - lo;
            var width = axis == 0 ? extent.X : axis == 1 ? extent.Y : extent.Z;
            if (width <= 1e-4f) { if (MathF.Abs(lo) > Spacing) return 0; continue; }        // one layer: inside it, a spacing's thickness either way
            var inside = MathF.Min(lo, hi);
            if (inside <= 0) return 0;
            var axisFade = MathF.Min(fade, width * 0.5f);
            weight = MathF.Min(weight, axisFade <= 1e-4f ? 1 : Math.Clamp(inside / axisFade, 0, 1));
        }
        return weight;
    }

    /// <summary>
    /// What is stored for a place: how much of the open sky's ambient it gets, for each way a surface can face, as nine coefficients (a smooth function over the sphere, 1 in the open, below 1
    /// where the scenery blocks the sky, tinted where it colours it). <paramref name="light"/> is the place's own coefficients and <paramref name="open"/> those of the open sky it was baked under
    /// (both folded, see <see cref="SkyIrradiance.ForShader"/>); the result is folded too, and <see cref="AmbientAt(Vector3, Vector3, ReadOnlySpan{Vector3})"/> multiplies it by the sky's ambient as it is now.
    /// Where the open sky gives hardly any light from some direction the ratio is steadied and kept within bounds.
    /// </summary>
    public static void RatioOf(ReadOnlySpan<Vector3> light, ReadOnlySpan<Vector3> open, Span<Vector3> ratio)
    {
        const int samples = 128;
        var directions = SkyIrradiance.EvenDirections(samples);
        var values = new Vector3[samples];
        var mean = 0f;
        var skyAt = new Vector3[samples];
        for (var s = 0; s < samples; s++) { skyAt[s] = SkyIrradiance.EvaluateFolded(open, directions[s]); mean += (skyAt[s].X + skyAt[s].Y + skyAt[s].Z) / 3 / samples; }
        var steady = 0.03f * mean + 1e-5f;
        for (var s = 0; s < samples; s++)
        {
            var a = SkyIrradiance.EvaluateFolded(light, directions[s]);
            var o = skyAt[s];
            values[s] = new Vector3(Math.Clamp(a.X / MathF.Max(o.X, steady), 0, 4), Math.Clamp(a.Y / MathF.Max(o.Y, steady), 0, 4), Math.Clamp(a.Z / MathF.Max(o.Z, steady), 0, 4));
        }
        // The plain projection of that function (it is not light, so no cosine lobe).
        Span<float> y = stackalloc float[SkyIrradiance.Count];
        var plain = new Vector3[SkyIrradiance.Count];
        for (var s = 0; s < samples; s++)
        {
            SkyIrradiance.Basis(directions[s], y);
            for (var i = 0; i < SkyIrradiance.Count; i++) plain[i] += values[s] * (y[i] * 4 * MathF.PI / samples);
        }
        var folded = SkyIrradiance.ForShader(plain);
        for (var i = 0; i < SkyIrradiance.Count; i++) ratio[i] = folded[i];
    }

    /// <summary>The ambient light at a point for a surface facing <paramref name="normal"/>, under the sky <paramref name="sky"/> (folded coefficients, see <see cref="Lighting.ProbeSkySh"/>): the places' share of the sky, times the sky's own light from that way.</summary>
    public Vector3 AmbientAt(Vector3 world, Vector3 normal, ReadOnlySpan<Vector3> sky) => AmbientAt(world, normal, sky, Vector3.Zero);

    /// <summary>As <see cref="AmbientAt(Vector3, Vector3, ReadOnlySpan{Vector3})"/>, plus the sun's bounce for a sun of colour <paramref name="sunColor"/> (when it was worked out).</summary>
    public Vector3 AmbientAt(Vector3 world, Vector3 normal, ReadOnlySpan<Vector3> sky, Vector3 sunColor)
    {
        Span<Vector3> k = stackalloc Vector3[SkyIrradiance.Count];
        var n = Vector3.Normalize(normal);
        world += n * (0.5f * Spacing);      // half a spacing in front of the surface, as the shaders read it (a thin wall doesn't take in its other side's light)
        Sample(world, k);
        Span<Vector3> added = stackalloc Vector3[SkyIrradiance.Count];
        SampleAdded(world, added);
        var light = SkyIrradiance.EvaluateFolded(k, n) * SkyIrradiance.EvaluateFolded(sky, n) + Vector3.Max(SkyIrradiance.EvaluateFolded(added, n), Vector3.Zero);
        if (SunBounce is not null)
        {
            Span<Vector3> sun = stackalloc Vector3[SunCoefficients];
            SampleSunBounce(world, sun);
            light += EvaluateSun(sun, n) * sunColor;
        }
        return light;
    }

    /// <summary>
    /// The data laid out for a 3D texture a shader samples with the hardware's blending: <c>Nx</c> by <c>Ny</c> by (<c>Nz</c> + 1) slices for each of the nine coefficients one after another
    /// (the extra slice repeats the last so that blending never mixes two coefficients), four floats a texel (red, green, blue, 1). The values are the ratios.
    /// </summary>
    /// <summary>The coefficients in the texture: the sky's share's nine, then the added light's nine.</summary>
    public const int TextureCoefficients = 2 * SkyIrradiance.Count;

    public float[] ForTexture(out int slices)
    {
        slices = Nz + 1;
        var texels = new float[Nx * Ny * slices * TextureCoefficients * 4];
        for (var c = 0; c < TextureCoefficients; c++)
        {
            var source = c < SkyIrradiance.Count ? Coefficients : Added;
            var k = c % SkyIrradiance.Count;
            for (var z = 0; z < slices; z++)
                for (var y = 0; y < Ny; y++)
                    for (var x = 0; x < Nx; x++)
                    {
                        var from = IndexOf(x, y, Math.Min(z, Nz - 1)) * FloatsPerProbe + k * 3;
                        var to = (((c * slices + z) * Ny + y) * Nx + x) * 4;
                        (texels[to], texels[to + 1], texels[to + 2], texels[to + 3]) = (source[from], source[from + 1], source[from + 2], 1);
                    }
        }
        return texels;
    }

    // ---------------------------------------------------------------- the file

    public byte[] ToBytes()
    {
        using var stream = new MemoryStream();
        using (var w = new BinaryWriter(stream))
        {
            w.Write(Magic); w.Write(Version); w.Write(Nx); w.Write(Ny); w.Write(Nz); w.Write(Spacing); w.Write(Min.X); w.Write(Min.Y); w.Write(Min.Z);
            foreach (var f in Coefficients) w.Write(f);
            foreach (var f in Added) w.Write(f);
            w.Write(Distances is { } d && d.Length == Count * DistanceTexels * DistanceTexels * 2 ? DistanceTexels : 0);
            if (Distances is { } distances && distances.Length == Count * DistanceTexels * DistanceTexels * 2) foreach (var f in distances) w.Write(f);
            // What the rays met (none: a count of 0), and the sun's bounce as it was last worked out.
            w.Write(BounceScale);
            if (HitStart is { } start && Hits is { } hits)
            {
                w.Write(hits.Length);
                foreach (var s in start) w.Write(s);
                foreach (var h in hits) { w.Write(h.Ray); w.Write(h.Distance); w.Write(h.Normal); w.Write(h.Colour); }
            }
            else w.Write(0);
            w.Write(SunBounce is null ? 0 : 1);
            if (SunBounce is { } bounce)
            {
                w.Write(SunBounceDirection.X); w.Write(SunBounceDirection.Y); w.Write(SunBounceDirection.Z);
                foreach (var f in bounce) w.Write(f);
            }
            // Which places are near a mesh (none written: every place is taken to be).
            w.Write(NearMesh is { } near && near.Length == Count ? 1 : 0);
            if (NearMesh is { } nearMesh && nearMesh.Length == Count) w.Write(nearMesh);
        }
        return stream.ToArray();
    }

    public static ProbeData? FromBytes(byte[] bytes, out string? problem)
    {
        problem = null;
        try
        {
            using var r = new BinaryReader(new MemoryStream(bytes));
            if (r.ReadInt32() != Magic) { problem = "not a light probe file"; return null; }
            var version = r.ReadInt32();
            if (version is not (2 or 3 or 4 or 5 or Version)) { problem = "made by another version"; return null; }
            int nx = r.ReadInt32(), ny = r.ReadInt32(), nz = r.ReadInt32();
            float spacing = r.ReadSingle();
            var min = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            if (nx < 1 || ny < 1 || nz < 1 || (long)nx * ny * nz > 4_000_000) { problem = "a size no grid has"; return null; }
            var data = new ProbeData(nx, ny, nz, spacing, min);
            for (var i = 0; i < data.Coefficients.Length; i++) data.Coefficients[i] = r.ReadSingle();
            if (version >= 3) for (var i = 0; i < data.Added.Length; i++) data.Added[i] = r.ReadSingle();
            if (version >= 4 && r.ReadInt32() is var texels && texels > 0)
            {
                if (texels != DistanceTexels) { problem = "distances kept at another size"; return null; }
                var distances = new float[data.Count * texels * texels * 2];
                for (var i = 0; i < distances.Length; i++) distances[i] = r.ReadSingle();
                data.Distances = distances;
            }
            if (version >= 5)
            {
                data.BounceScale = r.ReadSingle();
                var count = r.ReadInt32();
                if (count < 0 || count > data.Count * RelightRays) { problem = "a number of rays no grid has"; return null; }
                if (count > 0)
                {
                    var start = new int[data.Count + 1];
                    for (var i = 0; i < start.Length; i++) start[i] = r.ReadInt32();
                    var hits = new RayHit[count];
                    for (var i = 0; i < count; i++) hits[i] = new RayHit(r.ReadByte(), r.ReadSingle(), r.ReadUInt32(), r.ReadUInt32());
                    data.SetHits(start, hits);
                }
                if (r.ReadInt32() == 1)
                {
                    var towards = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                    var bounce = new float[data.Count * SunCoefficients * 3];
                    for (var i = 0; i < bounce.Length; i++) bounce[i] = r.ReadSingle();
                    data.SetSunBounce(bounce, towards);
                }
            }
            if (version >= 6 && r.ReadInt32() == 1) data.NearMesh = r.ReadBytes(data.Count) is { } near && near.Length == data.Count ? near : throw new EndOfStreamException();
            return data;
        }
        catch (Exception e) when (e is EndOfStreamException or IOException or ArgumentException)
        {
            problem = "the file ends too soon";
            return null;
        }
    }

    public void Save(string path)
    {
        if (Path.GetDirectoryName(path) is { Length: > 0 } dir) Directory.CreateDirectory(dir);
        File.WriteAllBytes(path, ToBytes());
    }

    public static ProbeData? Load(string path, out string? problem)
    {
        problem = null;
        if (!File.Exists(path)) { problem = "there is no such file"; return null; }
        return FromBytes(File.ReadAllBytes(path), out problem);
    }
}

/// <summary>
/// A grid of light probes: places through a box of the scene where the light from every direction (the sky, what blocks it, the colour of what is round about) has been worked out, so that
/// surfaces inside the box take their ambient light from the places near them instead of from the sky alone. Under a canopy the ambient is dimmer and greener, in a gap it is open sky, by a cliff
/// it is warmed by the stone. Bake it from the Inspector (or <see cref="ProbeBaker.Bake"/>): the result goes in a <c>.probes</c> file and stays as it was baked, so bake again when the sun, the sky or the
/// scenery changes. Only the first enabled grid in the scene is used. It lights by position, per pixel, so trees, grass and terrain in the box all take part. The bake also keeps how far each
/// place sees each way, so a place behind a wall, under the ground or inside a solid is left out of the blend (the light of a room doesn't come through its wall); a file baked before that blends
/// by position alone until it is baked again.
/// </summary>
public sealed class LightProbeGrid : Component
{
    public const int MaximumProbes = 400_000;

    /// <summary>The box the places fill, centred on the object (in world axes: it doesn't turn with the object).</summary>
    public Vector3 Size { get; set; } = new(100, 32, 100);

    /// <summary>The distance between places, in metres (closer places follow the scenery more finely and cost more to bake and to hold).</summary>
    public float Spacing { get; set; } = 4;

    /// <summary>How many directions each place looks in when baked.</summary>
    public int Rays { get; set; } = 96;

    /// <summary>
    /// 0 to 1: how much of the sun's own light, bounced off the surfaces the rays meet (sunlit ground, sunlit leaves), goes into the probes. 0 (the default) bakes only the sky's light (blocked and
    /// tinted by the scenery), which scales with the sky, so the probes follow the sun through the day. Above 0 the warmth of sunlit bounce is baked in for the sun as it was, and does not move.
    /// </summary>
    public float SunBounce { get; set; }

    /// <summary>
    /// The sun's bounce follows the sun (on by default): the bake keeps what each place's rays met, and while the scene runs the light the sun throws off sunlit ground, walls and rocks
    /// onto what is round about is worked out again whenever the sun has moved, in the background. <see cref="SunBounce"/> is not baked in then (it would count twice).
    /// </summary>
    public bool LiveSunBounce { get; set; } = true;

    /// <summary>
    /// How many times light bounces (1 to 4): once is the sky's light off what is round about; more carries it further, through a doorway and round a room, and lets bright
    /// surfaces light each other. Each bounce adds a pass to the bake.
    /// </summary>
    public int Bounces { get; set; } = 2;

    /// <summary>
    /// Bake the light of lamps and glowing meshes bounced off the surfaces round about (a lamp-lit wall lighting the floor, a red wall tinting what is near it). Their own light
    /// stays live; this is only what it bounces, as it was when baked.
    /// </summary>
    public bool LampBounce { get; set; } = true;

    /// <summary>0 to 1: how much the probes replace the sky's ambient inside the box (0 none).</summary>
    public float Strength { get; set; } = 1;

    /// <summary>The project path of the file the baked light is kept in (<c>Assets/Lighting/Forest.probes</c>). Empty: kept only in memory (it is lost when the scene is closed).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Data { get; set; }

    ProbeData? _baked;
    bool _loadTried;

    /// <summary>The baked light: read from the file on first use, or null when there is none (or it is for another grid size).</summary>
    [JsonIgnore, Hide]
    public ProbeData? Baked
    {
        get
        {
            if (_baked is null && !_loadTried && !string.IsNullOrEmpty(Data) && FullPath(Data) is { } path)
            {
                _loadTried = true;
                _baked = ProbeData.Load(path, out var problem);
                if (problem is not null) Core.Log.Warning($"{Entity?.Name ?? "Light Probe Grid"}: {Data}: {problem}");
            }
            return _baked;
        }
    }

    /// <summary>Uses data made elsewhere (a test, or a script).</summary>
    public void SetBaked(ProbeData? data) { _baked = data; _loadTried = true; }

    static string? FullPath(string path) => Textures.ProjectRoot is { } root && !Path.IsPathRooted(path) ? Path.Combine(root, path) : path;

    /// <summary>The box, in the world.</summary>
    [JsonIgnore, Hide]
    public BoundingBox Bounds
    {
        get
        {
            var centre = Entity?.Transform.WorldPosition() ?? Vector3.Zero;
            var half = Vector3.Abs(Size) / 2;
            return new BoundingBox(centre - half, centre + half);
        }
    }

    /// <summary>How many places along each axis the box needs at this spacing (never more than <see cref="MaximumProbes"/> in all: the spacing grows to fit).</summary>
    public (int X, int Y, int Z) Counts(out float spacing)
    {
        spacing = MathF.Max(Spacing, 0.25f);
        var size = Vector3.Abs(Size);
        while (true)
        {
            var counts = (X: (int)MathF.Floor(size.X / spacing) + 1, Y: (int)MathF.Floor(size.Y / spacing) + 1, Z: (int)MathF.Floor(size.Z / spacing) + 1);
            if ((long)counts.X * counts.Y * counts.Z <= MaximumProbes && counts.Z <= 220) return counts;
            spacing *= 1.1f;
        }
    }

    /// <summary>Writes the baked light to <see cref="Data"/> (when it names a file and the project folder is known). False when there is nothing to write or nowhere to write it.</summary>
    public bool Save()
    {
        if (_baked is null || string.IsNullOrEmpty(Data) || FullPath(Data) is not { } path) return false;
        try { _baked.Save(path); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Core.Log.Warning($"{Data} couldn't be saved: {e.Message}");
            return false;
        }
    }

    /// <summary>How far in from its edge the baked light is at full strength: it fades out over this to the sky's ambient.</summary>
    [JsonIgnore, Hide] public float Fade => Baked is { } b ? b.Spacing * 1.5f : 0;

    /// <summary>How much of the probes' light a point gets: 1 well inside the box, fading to 0 at its edge, times <see cref="Strength"/>; 0 when nothing is baked.</summary>
    public float WeightAt(Vector3 world) => Baked is { } data ? data.WeightAt(world, Fade) * Math.Clamp(Strength, 0, 1) : 0;

    /// <summary>The first enabled grid of a scene with baked light, or null.</summary>
    public static LightProbeGrid? In(Scene scene)
    {
        foreach (var grid in scene.Active<LightProbeGrid>()) if (grid.Enabled && grid.Baked is not null) return grid;
        return null;
    }
}
