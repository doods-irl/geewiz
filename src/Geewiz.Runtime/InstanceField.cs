using System.Numerics;

namespace Geewiz;

/// <summary>
/// Many copies of one mesh, sorted into cells for drawing: the machinery under <see cref="MeshInstances"/> and <see cref="PaintedInstances"/>. Give it the copies'
/// world matrices (<see cref="Build"/>) and the mesh with its levels of detail (<see cref="SetMesh"/>), then ask what a camera, or a shadow, needs
/// (<see cref="Visible"/>, <see cref="Near"/>). Copies are sorted into square cells (in x and z) so that a whole cell is accepted or skipped at once, and a visible
/// cell is one contiguous copy; each copy takes the level of detail of its own distance.
/// </summary>
public class InstanceField
{
    internal const float CellSize = 32;

    internal readonly struct Cell(int start, int count, Vector3 min, Vector3 max)
    {
        public readonly int Start = start, Count = count;
        public readonly Vector3 Min = min, Max = max;
    }

    Matrix4x4[] _sorted = [];
    Cell[] _cells = [];
    BoundingBox _bounds;        // of the mesh they were sorted for: every level's

    /// <summary>How many copies there are.</summary>
    public virtual int Count => _sorted.Length;

    /// <summary>Nothing to draw (a field that makes its copies as the camera moves says false until it has looked).</summary>
    public virtual bool IsEmpty => Count == 0;

    /// <summary>The cells the copies are sorted into.</summary>
    public int CellCount => _cells.Length;

    /// <summary>How many were drawn in the last <see cref="Visible"/> (those in view).</summary>
    public int DrawnLast { get; protected set; }

    /// <summary>How many triangles the last <see cref="Visible"/>'s copies came to (all levels).</summary>
    public long TrianglesLast { get; protected set; }

    /// <summary>How many copies each level drew last time (level 0 is the mesh itself).</summary>
    public int[] DrawnByLevel { get; protected set; } = [];

    /// <summary>Forgets everything.</summary>
    public void Clear() { (_sorted, _cells, _lods, _lodSignature) = ([], [], [], 0); (_visibleAhead, _nearAhead) = (null, null); }

    /// <summary>Sorts copies into cells, for a mesh of this size.</summary>
    public void Build(IReadOnlyList<Matrix4x4> copies, Mesh mesh) => Build(copies,mesh.Bounds);

    internal void Build(IReadOnlyList<Matrix4x4> copies, BoundingBox bounds)
    {
        _bounds = bounds;
        // The radius each copy needs, from the mesh's own size and the copy's scale.
        var halfDiagonal = (bounds.Size * 0.5f).Length();
        var centre = bounds.Center;
        var keyed = new (int X, int Z, Matrix4x4 World, Vector3 Min, Vector3 Max)[copies.Count];
        for (var i = 0; i < copies.Count; i++)
        {
            var m = copies[i];
            var scale = MathF.Sqrt(MathF.Max(new Vector3(m.M11, m.M12, m.M13).LengthSquared(),
                MathF.Max(new Vector3(m.M21, m.M22, m.M23).LengthSquared(), new Vector3(m.M31, m.M32, m.M33).LengthSquared())));
            var at = Vector3.Transform(centre, m);
            var reach = new Vector3(halfDiagonal * scale);
            keyed[i] = ((int)MathF.Floor(m.M41 / CellSize), (int)MathF.Floor(m.M43 / CellSize), m, at - reach, at + reach);
        }
        Array.Sort(keyed, (a, b) => a.X != b.X ? a.X.CompareTo(b.X) : a.Z.CompareTo(b.Z));

        var cells = new List<Cell>();
        var sorted = new Matrix4x4[keyed.Length];
        for (var start = 0; start < keyed.Length;)
        {
            var end = start;
            Vector3 min = new(float.MaxValue), max = new(float.MinValue);
            while (end < keyed.Length && keyed[end].X == keyed[start].X && keyed[end].Z == keyed[start].Z)
            {
                sorted[end] = keyed[end].World;
                min = Vector3.Min(min, keyed[end].Min);
                max = Vector3.Max(max, keyed[end].Max);
                end++;
            }
            cells.Add(new Cell(start, end - start, min, max));
            start = end;
        }
        (_sorted, _cells) = (sorted, [.. cells]);
        (_visibleAhead, _nearAhead) = (null, null);
    }

    // ---------------------------------------------------------------- levels of detail

    /// <summary>The meshes the copies are drawn with (the first is the mesh itself), each with the distance from which it is used.</summary>
    (Mesh Mesh, float From)[] _lods = [];
    float[] _lodFromSquared = [];
    int _lodSignature;

    /// <summary>Sets the mesh the copies are drawn with and its coarser levels (re-made only when they change).</summary>
    public void SetMesh(Mesh mesh, IReadOnlyList<InstanceLod> levels)
    {
        var h = new HashCode();
        h.Add(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(mesh));
        foreach (var level in levels) { h.Add(level.Distance); h.Add(level.Detail); h.Add(level.Model); h.Add(level.ModelPart); }
        var signature = h.ToHashCode() | 1;
        if (signature == _lodSignature && _lods.Length > 0) return;
        _lodSignature = signature;

        var lods = new List<(Mesh, float)> { (mesh, 0) };
        foreach (var level in levels.Where(l => l.Distance > 0).OrderBy(l => l.Distance))
        {
            var coarser = !string.IsNullOrEmpty(level.Model) && Models.Load(level.Model) is { } model
                ? string.IsNullOrEmpty(level.ModelPart) ? model.Combined : model.Part(level.ModelPart)?.Mesh ?? model.Combined
                : MeshSimplifier.Reduce(mesh, level.Detail);
            if (ReferenceEquals(coarser, lods[^1].Item1) || coarser.TriangleCount >= lods[^1].Item1.TriangleCount) continue; // nothing coarser to be had: the last level carries on
            lods.Add((coarser, level.Distance));
        }
        _lods = [.. lods];
        (_visibleAhead, _nearAhead) = (null, null);
        _lodFromSquared = [.. lods.Select(l => l.Item2 * l.Item2)];
    }

    /// <summary>
    /// Sets the meshes by hand: level 0 first, each with the distance from which it is used (a tree grown at three levels of detail, say). The first mesh is the one
    /// <see cref="Build"/> sizes the copies' cells for.
    /// </summary>
    public void SetMeshes(IReadOnlyList<(Mesh Mesh, float From)> meshes)
    {
        var signature = meshes.Aggregate(17, (h, m) => h * 31 + System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(m.Mesh) + m.From.GetHashCode()) | 1;
        if (signature == _lodSignature && _lods.Length == meshes.Count) return;
        _lodSignature = signature;
        _lods = [.. meshes.OrderBy(m => m.From)];
        (_visibleAhead, _nearAhead) = (null, null);
        _lodFromSquared = [.. _lods.Select(l => l.From * l.From)];
    }

    /// <summary>The meshes the copies use at each distance (level 0 first).</summary>
    public IReadOnlyList<Mesh> LevelMeshes => [.. _lods.Select(l => l.Mesh)];

    /// <summary>
    /// How wide the band is in which the main pass draws two levels of detail at once, each keeping the pixels the other drops, as a share of the switch distance
    /// (0: a hard switch). Only for a shader that can discard (see <see cref="Shader.Dissolves"/>). Shadows always switch hard.
    /// </summary>
    public float Dissolve { get; set; }
    public bool FadeAtOrigin { get; set; }

    // Half the width of the band at the switch to a level: none next to a level that draws nothing, and never into the next band.
    float HalfBand(int level)
    {
        if (level <= 0 || level >= _lods.Length) return 0;
        if (ReferenceEquals(_lods[level].Mesh, TreeBillboard.Nothing) || ReferenceEquals(_lods[level - 1].Mesh, TreeBillboard.Nothing)) return 0;
        var from = _lods[level].From;
        var half = MathF.Min(from * Dissolve * 0.5f, (from - _lods[level - 1].From) * 0.5f);
        if (level + 1 < _lods.Length) half = MathF.Min(half, (_lods[level + 1].From - from) * 0.5f);
        return MathF.Max(half, 0);
    }

    // Into its own level and, where part of it reaches into a band, the neighbour's too (the shader tests each pixel's own distance).
    void AddDissolving(Buckets buckets, in Matrix4x4 world, Vector3 lodPoint, float reach, Vector3 origin)
    {
        var distance = Vector3.Distance(lodPoint, world.Translation);
        var level = LevelAt(distance * distance);
        var around = reach * new Vector3(world.M11, world.M12, world.M13).Length();
        buckets.Add(level, world, origin);
        float into = HalfBand(level + 1), from = HalfBand(level);
        if (into > 0 && distance + around > _lods[level + 1].From - into) buckets.Add(level + 1, world, origin);
        if (from > 0 && distance - around < _lods[level].From + from) buckets.Add(level - 1, world, origin);
    }

    Vector4 FadeOf(int level)
    {
        float from = HalfBand(level), into = HalfBand(level + 1);
        var fade = Vector4.Zero;
        if (from > 0) (fade.X, fade.Y) = (_lods[level].From - from, _lods[level].From + from);
        if (into > 0) (fade.Z, fade.W) = (_lods[level + 1].From - into, _lods[level + 1].From + into);
        return fade;
    }

    /// <summary>
    /// How much further away the copies are taken to be when their level of detail is chosen (1: as they are). Above 1 they go coarser sooner: for a view that shows them small or blurred,
    /// such as the water's mirror image. Set it before asking for the copies, and back after.
    /// </summary>
    public float LodScale { get; set; } = 1;

    /// <summary>
    /// For the sun's shadows: what its cascades can show, and which of them these copies are for. <see cref="Near"/> then leaves out the cells none of whose shadows can be seen.
    /// Null (as it is for a lamp): everything within the radius. Set it before asking, and back after.
    /// </summary>
    public (ShadowSight Sight, int Faces)? Sight { get; set; }

    /// <summary>For a camera: what hides things from it. <see cref="Visible"/> then leaves out the cells wholly behind that. Null: nothing does. Set it before asking, and back after.</summary>
    public OcclusionBuffer? Occlusion { get; set; }

    int LevelAt(float distanceSquared)
    {
        distanceSquared *= LodScale * LodScale;
        var level = 0;
        while (level + 1 < _lodFromSquared.Length && distanceSquared >= _lodFromSquared[level + 1]) level++;
        return level;
    }

    // One buffer of matrices per level, grown as needed and reused each frame.
    sealed class Buckets
    {
        public Matrix4x4[][] Arrays = [];
        public int[] Counts = [];
        public InstanceDraw[] Draws = [];

        public void Reset(int levels)
        {
            if (Arrays.Length < levels)
            {
                var old = Arrays.Length;
                Array.Resize(ref Arrays, levels);
                for (var i = old; i < levels; i++) Arrays[i] = [];
                Counts = new int[levels];
            }
            Array.Clear(Counts);
        }

        float[] _keys = [];

        /// <summary>Puts each level's copies in order, so that those in front hide the ones behind before they are shaded. Not where there are very many (they are small, and sorting them costs more).</summary>
        public void NearestFirst(Vector3 from)
        {
            for (var level = 0; level < Counts.Length; level++)
            {
                var count = Counts[level];
                if (count is < 2 or > 1500) continue;
                if (_keys.Length < count) _keys = new float[Math.Max(count, 2 * _keys.Length)];
                for (var i = 0; i < count; i++) _keys[i] = Vector3.DistanceSquared(Arrays[level][i].Translation, from);
                Array.Sort(_keys, Arrays[level], 0, count);
            }
        }

        void Room(int level, int extra)
        {
            if (Counts[level] + extra > Arrays[level].Length)
                Array.Resize(ref Arrays[level], Math.Max(Arrays[level].Length * 2, Counts[level] + extra));
        }

        public void AddRange(int level, Matrix4x4[] source, int start, int count, Vector3 origin)
        {
            Room(level, count);
            var into = Arrays[level];
            var at = Counts[level];
            Array.Copy(source, start, into, at, count);
            if (origin != Vector3.Zero)
                for (var i = at; i < at + count; i++)
                {
                    into[i].M41 -= origin.X;
                    into[i].M42 -= origin.Y;
                    into[i].M43 -= origin.Z;
                }
            Counts[level] += count;
        }

        public void Add(int level, in Matrix4x4 world, Vector3 origin)
        {
            Room(level, 1);
            var m = world;
            m.M41 -= origin.X;
            m.M42 -= origin.Y;
            m.M43 -= origin.Z;
            Arrays[level][Counts[level]++] = m;
        }
    }

    readonly Buckets _mainBuckets = new(), _shadowBuckets = new();

    InstanceDraw[] Finish(Buckets b, (Mesh Mesh, float From)[] lods, bool count)
    {
        int n = 0;
        for (int level = 0; level < lods.Length; level++)
            if (b.Counts[level] > 0 && !ReferenceEquals(lods[level].Mesh, TreeBillboard.Nothing)) n++;
        var draws = b.Draws.Length == n ? b.Draws : new InstanceDraw[n];
        int next = 0;
        for (var level = 0; level < lods.Length; level++)
            if (b.Counts[level] > 0 && !ReferenceEquals(lods[level].Mesh, TreeBillboard.Nothing)) draws[next++] = new InstanceDraw(lods[level].Mesh, b.Arrays[level], b.Counts[level], level, count && Dissolve > 0 ? FadeOf(level) : default);   // (a level that is "nothing" is not drawn)
        return draws;
    }

    // ---------------------------------------------------------------- gathered ahead

    // What the buffers already hold, when they were filled before being asked for: used once, and only for the very same question.
    readonly record struct Asked(Frustum Frustum, Vector3 From, float Radius, Vector3 Lod, Vector3 Origin, float LodScale, float Dissolve, bool FadeAtOrigin, (ShadowSight, int)? Sight = null, OcclusionBuffer? Occlusion = null);
    Asked? _visibleAhead, _nearAhead;

    /// <summary>True for a field that is grown as the camera comes near (grass, flowers, ground cover): give it to <see cref="GrowAhead"/> before drawing it.</summary>
    public virtual bool GrowsAhead => false;

    /// <summary>
    /// Grows what the coming draws of these fields need (each with its draw distance), on all the cores at once and within one budget of time for all of them: what is in view first, then
    /// the nearest. What there was no time for is grown on the frames to come. Fields that don't grow are left alone. Returns how many pieces were grown.
    /// </summary>
    public static int GrowAhead(IReadOnlyList<(InstanceField Field, float Distance)> fields, in Frustum frustum, Vector3 camera, Vector3 frustumOrigin = default) =>
        GrassField.GrowAhead([.. fields.Where(f => f.Field is GrassField).Select(f => ((GrassField)f.Field, f.Distance))], frustum, camera, frustumOrigin);

    /// <summary>Whether <see cref="GatherVisible"/> and <see cref="GatherNear"/> do anything: not for fields that make their copies in their own way.</summary>
    public virtual bool GathersAhead => GetType() == typeof(InstanceField) && _lods.Length > 0 && _sorted.Length > 0;

    /// <summary>Does the work of the next <see cref="Visible"/> with these arguments now. Different fields may do it at once on different threads; one field may not.</summary>
    public virtual void GatherVisible(in Frustum frustum, Vector3 camera, float drawDistance, Vector3 frustumOrigin = default)
    {
        if (!GathersAhead) return;
        Collect(_mainBuckets, true, frustum, frustumOrigin, camera, drawDistance, camera, Vector3.Zero);
        _mainBuckets.NearestFirst(camera);
        _visibleAhead = new(frustum, camera, drawDistance, camera, frustumOrigin, LodScale, Dissolve, FadeAtOrigin, null, Occlusion);
    }

    /// <summary>Does the work of the next <see cref="Near"/> with these arguments now, as <see cref="GatherVisible"/> does.</summary>
    public void GatherNear(Vector3 centre, float radius, Vector3 origin)
    {
        if (!GathersAhead) return;
        Collect(_shadowBuckets, false, default, Vector3.Zero, centre, radius, centre, origin);
        _nearAhead = new(default, centre, radius, centre, origin, LodScale, Dissolve, FadeAtOrigin, Sight);
    }

    // ---------------------------------------------------------------- what the renderer asks for

    /// <summary>
    /// What to draw from a camera: for each level of detail, the copies in cells inside the frustum and within <paramref name="drawDistance"/> (world matrices, in
    /// buffers that hold them until the next call). For the main pass. When the frustum is for positions relative to a render origin, say which in
    /// <paramref name="frustumOrigin"/>.
    /// </summary>
    public virtual ReadOnlySpan<InstanceDraw> Visible(in Frustum frustum, Vector3 camera, float drawDistance, Vector3 frustumOrigin = default)
    {
        if (_lods.Length == 0) return default;
        if (_visibleAhead != new Asked(frustum, camera, drawDistance, camera, frustumOrigin, LodScale, Dissolve, FadeAtOrigin, null, Occlusion))
        {
            Collect(_mainBuckets, true, frustum, frustumOrigin, camera, drawDistance, camera, Vector3.Zero);
            _mainBuckets.NearestFirst(camera);
        }
        _visibleAhead = null;
        _mainBuckets.Draws = Finish(_mainBuckets, _lods, true);
        DrawnLast = 0;
        TrianglesLast = 0;
        if (DrawnByLevel.Length != _lods.Length) DrawnByLevel = new int[_lods.Length];
        else Array.Clear(DrawnByLevel);
        foreach (var d in _mainBuckets.Draws)
        {
            DrawnLast += d.Count;
            TrianglesLast += (long)d.Count * d.Mesh.TriangleCount;
            DrawnByLevel[d.Level] = d.Count;
        }
        return _mainBuckets.Draws;
    }

    /// <summary>
    /// The copies within <paramref name="radius"/> of a point (the sun's shadow reaches that far from the camera; a light's range), by level of detail (chosen by
    /// the distance from <paramref name="lodPoint"/>, the camera), with positions relative to <paramref name="origin"/> as the shadow passes want them. For the
    /// shadow pass: buffers that hold them until the next call.
    /// </summary>
    public virtual ReadOnlySpan<InstanceDraw> Near(Vector3 centre, float radius, Vector3 origin, Vector3? lodPoint = null)
    {
        if (_lods.Length == 0) return default;
        if (_nearAhead != new Asked(default, centre, radius, lodPoint ?? centre, origin, LodScale, Dissolve, FadeAtOrigin, Sight))
            Collect(_shadowBuckets, false, default, Vector3.Zero, centre, radius, lodPoint ?? centre, origin);
        _nearAhead = null;
        _shadowBuckets.Draws = Finish(_shadowBuckets, _lods, false);
        return _shadowBuckets.Draws;
    }

    /// <summary>Like <see cref="Near"/> but in new arrays (for the caller to keep).</summary>
    public virtual InstanceDraw[] NearCopy(Vector3 centre, float radius, Vector3 origin, Vector3? lodPoint = null)
    {
        if (_lods.Length == 0) return [];
        var buckets = new Buckets();
        Collect(buckets, false, default, Vector3.Zero, centre, radius, lodPoint ?? centre, origin);
        var lods = _lods;
        var draws = new List<InstanceDraw>();
        for (var level = 0; level < lods.Length; level++)
            if (buckets.Counts[level] > 0 && !ReferenceEquals(lods[level].Mesh, TreeBillboard.Nothing)) draws.Add(new InstanceDraw(lods[level].Mesh, buckets.Arrays[level], buckets.Counts[level], level));
        return [.. draws];
    }

    void Collect(Buckets buckets, bool useFrustum, in Frustum frustum, Vector3 frustumOrigin, Vector3 selectPoint, float radius, Vector3 lodPoint, Vector3 origin)
    {
        buckets.Reset(_lods.Length);
        var limit = radius > 0 ? radius * radius : float.MaxValue;
        bool fade = useFrustum && Dissolve > 0 && _lods.Length > 1;
        float reach = fade && !FadeAtOrigin ? _lods[0].Mesh.Bounds.Size.Length() * .5f : 0;
        float margin = fade ? reach * 3 + _lods[^1].From * Dissolve * .5f : 0;
        bool endsEmpty = ReferenceEquals(_lods[^1].Mesh, TreeBillboard.Nothing);
        // A cell at the edge of the view holds trees outside it too: worth asking of each when a copy is more than a few triangles.
        var (middle, half) = (_bounds.Center, _bounds.Size.Length() * .5f);
        foreach (var cell in _cells)
        {
            if (useFrustum && !frustum.Intersects(cell.Min - frustumOrigin, cell.Max - frustumOrigin)) continue;
            if (useFrustum && Occlusion is { } hidden && hidden.Hides(cell.Min - frustumOrigin, cell.Max - frustumOrigin)) continue;
            if (radius > 0 && Vector3.DistanceSquared(Vector3.Clamp(selectPoint, cell.Min, cell.Max), selectPoint) > limit) continue;
            if (!useFrustum && Sight is { } sun && !sun.Sight.Reaches((cell.Min + cell.Max) * .5f - origin, (cell.Max - cell.Min).Length() * .5f, sun.Faces)) continue;

            var ask = useFrustum && !FadeAtOrigin && _lods[0].Mesh.TriangleCount > 60 && !frustum.Holds(cell.Min - frustumOrigin, cell.Max - frustumOrigin);
            bool Shows(in Matrix4x4 m, in Frustum f) => f.Intersects(Vector3.Transform(middle, m) - frustumOrigin, half * MathF.Sqrt(MathF.Max(
                new Vector3(m.M11, m.M12, m.M13).LengthSquared(), MathF.Max(new Vector3(m.M21, m.M22, m.M23).LengthSquared(), new Vector3(m.M31, m.M32, m.M33).LengthSquared()))));

            if (_lods.Length == 1 && ask)
            {
                for (var i = cell.Start; i < cell.Start + cell.Count; i++) if (Shows(_sorted[i], frustum)) buckets.Add(0, _sorted[i], origin);
                continue;
            }
            if (_lods.Length == 1) { buckets.AddRange(0, _sorted, cell.Start, cell.Count, origin); continue; }
            // A character's authored pivot can lie outside its animated bounds.
            // Cull by those bounds, but match the shader's pivot distance exactly.
            if (FadeAtOrigin && useFrustum)
            {
                for (int i=cell.Start;i<cell.Start+cell.Count;i++)
                {
                    var world=_sorted[i];
                    if (fade) AddDissolving(buckets,world,lodPoint,0,origin);
                    else buckets.Add(LevelAt(Vector3.DistanceSquared(lodPoint,world.Translation)),world,origin);
                }
                continue;
            }
            // Which levels the cell reaches: from its nearest point to its furthest. One level: the whole cell goes in at once.
            var nearest = Vector3.DistanceSquared(Vector3.Clamp(lodPoint, cell.Min, cell.Max), lodPoint);
            // Past the billboard hand-over the trunk and leaf fields have no
            // geometry. The empty level has no dissolve band, even for shadows.
            if (endsEmpty && nearest * (LodScale * LodScale) >= _lodFromSquared[^1]) continue;
            var far = new Vector3(MathF.Max(MathF.Abs(lodPoint.X - cell.Min.X), MathF.Abs(lodPoint.X - cell.Max.X)),
                MathF.Max(MathF.Abs(lodPoint.Y - cell.Min.Y), MathF.Abs(lodPoint.Y - cell.Max.Y)),
                MathF.Max(MathF.Abs(lodPoint.Z - cell.Min.Z), MathF.Abs(lodPoint.Z - cell.Max.Z))).LengthSquared();
            var (first, last) = (LevelAt(nearest), LevelAt(far));
            if (first == last && ReferenceEquals(_lods[first].Mesh, TreeBillboard.Nothing)) continue;
            if (fade)
            {
                var inner = MathF.Max(MathF.Sqrt(nearest) - margin, 0);
                var outer = MathF.Sqrt(far) + margin;
                if (LevelAt(inner * inner) != LevelAt(outer * outer))
                {
                    for (var i = cell.Start; i < cell.Start + cell.Count; i++) if (!ask || Shows(_sorted[i], frustum)) AddDissolving(buckets, _sorted[i], lodPoint, reach, origin);
                    continue;
                }
            }
            if (first == last && !ask) { buckets.AddRange(first, _sorted, cell.Start, cell.Count, origin); continue; }
            for (var i = cell.Start; i < cell.Start + cell.Count; i++)
            {
                var m = _sorted[i];
                if (ask && !Shows(m, frustum)) continue;
                buckets.Add(LevelAt(Vector3.DistanceSquared(lodPoint, m.Translation)), m, origin);
            }
        }
    }
}

/// <summary>One drawing job from something that makes many copies: what they are made of, whether they cast and receive shadows, and the copies.</summary>
/// <param name="Sun">How it casts the sun's shadow. By distance: whatever level is drawn there, one coarser. A grown tree instead is the whole tree in the near cascades and, further off, its far card
/// turned to the sun, made from the same whole tree: so its shadow keeps its shape however far it is seen from.</param>
public sealed record InstanceLayer(IShaderSettings Settings, bool CastShadows, bool ReceiveShadows, InstanceField Field, float DrawDistance, float ShadowDistance = 0, SunShadow Sun = SunShadow.ByDistance);

/// <summary>See <see cref="InstanceLayer"/>.</summary>
public enum SunShadow { ByDistance, NearCascades, FarCascades }

/// <summary>A component whose copies are drawn instanced: the scene renderer asks each for its layers every frame (see <see cref="MeshInstances"/> for one that isn't).</summary>
public interface IInstanceLayers
{
    bool Enabled { get; }

    /// <summary>The layers to draw (made again only when something changed since last time).</summary>
    IReadOnlyList<InstanceLayer> InstanceLayers();
}
