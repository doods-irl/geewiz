using System.Numerics;
using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>
/// A river: a ribbon of water that follows the <see cref="Spline"/> on the same object, downhill from its first point to its last. The water runs along the spline at
/// <see cref="Speed"/> (ripples and foam streaks travel with it, and a <see cref="Buoyant"/> body drifts downstream), it is deepest in the middle and fades clear at the
/// banks (the channel is a smooth bowl of <see cref="Depth"/>, so no terrain is needed to know the depth), and it whitens in rapids where the bed drops quickly. Shape the
/// land to it with <see cref="Carve"/> (a channel with banks cut into the terrain) and lay the path on the ground with <see cref="SettleOnTerrain"/>. The surface is see-through
/// and casts no shadows. Edit the path's points in the Scene view like any spline.
/// </summary>
public sealed partial class River : Component, IInstanceLayers, IWaterSurface, IRibbon
{
    // ---------------------------------------------------------------- shape

    /// <summary>How wide the river is, in metres, where <see cref="WidthProfile"/> is 1.</summary>
    public float Width { get; set; } = 6;

    /// <summary>Scales <see cref="Width"/> from the river's start (0) to its end (1): a spring that widens into a river, a narrow gorge.</summary>
    public Curve WidthProfile { get; set; } = Curve.Constant(1);

    /// <summary>How deep the water is in the middle, in metres (the channel is a smooth bowl, shallower towards the banks).</summary>
    public float Depth { get; set; } = 1.2f;

    /// <summary>Scales <see cref="Depth"/> from the river's start (0) to its end (1): deep pools, shallow riffles, a braided reach spread thin.</summary>
    public Curve DepthProfile { get; set; } = Curve.Constant(1);

    /// <summary>The depth scale this far along the path, in metres from the start.</summary>
    float DepthScale(float distance) => Math.Max(0, DepthProfile.Evaluate(_length > 0 ? Math.Clamp(distance / _length, 0, 1) : 0));

    /// <summary>How fast the water runs along the path, in metres a second (in the middle; it slows towards the banks).</summary>
    public float Speed { get; set; } = 2;

    Watershed? _basin;
    float _runoff, _silt, _phaseOffset;
    bool HasRunoff => _baked != null || _basin is { Enabled: true, Entity: { } owner } && owner.Scene == Entity?.Scene
        && (TraceFromSpring ? _spring != null : Entity?.Get<Spline>() is { Enabled: true, Points.Count: >= 2 })
        && owner.IsActiveInHierarchy() && owner.Get<Terrain>() is { Enabled: true } && owner.Get<Watershed>() == _basin;

    [JsonIgnore, Hide] public float RunoffDischarge => HasRunoff ? _runoff : 0;
    [JsonIgnore, Hide] public float SedimentFraction => HasRunoff ? _silt : 0;
    // Integrated parabolic depth and velocity profiles across the authored channel.
    float Section => Math.Max(0.01f, Width * Depth * (2f / 3 - 0.6f * 2 / 15));
    [JsonIgnore, Hide] public float Discharge => Speed * Section + RunoffDischarge;
    [JsonIgnore, Hide] public float CurrentSpeed => RunoffDischarge <= 0 ? Speed : Math.Min(Speed + 12, Discharge / Math.Max(.01f,
        Section * WettedWidth / Math.Max(.01f, Width) * WettedDepth / Math.Max(.01f, Depth)));
    float Mud => Math.Clamp(SedimentFraction * 140, 0, 0.85f);
    Vector4 Shallows => Vector4.Lerp(ShallowColor, new Vector4(0.49f, 0.34f, 0.19f, 1), Mud);
    Vector4 Deep => Vector4.Lerp(DeepColor, new Vector4(0.26f, 0.17f, 0.09f, 1), Mud);
    float Visibility => Clarity / (1 + Mud * 5);

    internal void ClearRunoff(Watershed basin)
    {
        if (_basin != basin) return;
        _basin = null;
        _spring = null;
        _phaseOffset = _stage = 0;
        Rebuild();
    }

    internal void SetRunoff(Watershed basin, float flow, float concentration)
    {
        // Preserve the distance travelled by ripples as discharge changes.
        float old = CurrentSpeed;
        _basin = basin;
        _runoff = flow;
        _silt = concentration;
        UpdateStage();
        _phaseOffset += Water.Clock * (old - CurrentSpeed);
    }

    /// <summary>How far apart, in metres, the rows of the surface are along the river (smaller shows finer ripples and costs more).</summary>
    public float Detail { get; set; } = 0.5f;

    // ---------------------------------------------------------------- look

    /// <summary>How high the ripples are, in metres, and how far apart (the length of the larger ones).</summary>
    public float Ripple { get; set; } = 0.05f;
    public float RippleLength { get; set; } = 2;

    /// <summary>The colour of thin water over a bright bed, and of the deepest part.</summary>
    public Vector4 ShallowColor { get; set; } = new(0.3f, 0.66f, 0.62f, 1);
    public Vector4 DeepColor { get; set; } = new(0.03f, 0.2f, 0.24f, 1);

    /// <summary>Foam at the banks and in rapids.</summary>
    public Vector4 FoamColor { get; set; } = new(0.95f, 0.97f, 1, 1);

    /// <summary>How deep you can see, in metres.</summary>
    public float Clarity { get; set; } = 1.5f;

    /// <summary>How solid the deepest part looks (1 hides the bed).</summary>
    public float Opacity { get; set; } = 0.92f;

    /// <summary>The depth, in metres, over which the water fades clear at the banks.</summary>
    public float ShoreFade { get; set; } = 0.12f;

    /// <summary>How much foam there is: along the banks, and in rapids. 0 is quiet water with none; about 0.6 suits a mountain stream.</summary>
    public float FoamAmount { get; set; } = 0;

    /// <summary>How many fallen leaves drift on the water, thickest in the slack near the banks: 0 none, 1 many.</summary>
    public float FloatingLeaves { get; set; }

    /// <summary>How deep, in metres, the bank foam reaches (a wider band of it as the bank gets shallower).</summary>
    public float FoamBankWidth { get; set; } = 0.25f;

    /// <summary>How much whitewater the river makes where it drops steeply: 0 none, 1 usual, more for more. It is worked out from how steeply the path falls.</summary>
    public float RapidsAmount { get; set; } = 1;

    /// <summary>How strongly the sun's focused lines (caustics) show on the bed when the camera is under water (0 none).</summary>
    public float Caustics { get; set; } = 1;

    /// <summary>How much of the sky shows in the surface at a low angle, how strongly the sun glitters, and how tight the highlights are.</summary>
    public float Reflection { get; set; } = 1;

    /// <summary>How much the banks and the trees on them hide the sky from the water, where the screen can't show what it reflects: 0 for open country, 1 for a wooded valley. Matters less the wider the river is.</summary>
    public float Shelter { get; set; } = 0.75f;

    public float Glitter { get; set; } = 1;
    public float Smoothness { get; set; } = 0.85f;

    // ---------------------------------------------------------------- the path, sampled

    /// <summary>One row of the river: a place on its path (in the object's own space), which way it flows, how wide it is, and how far along it is.</summary>
    internal readonly record struct Row(Vector3 Centre, Vector3 Flow, float HalfWidth, float Distance);

    [JsonIgnore, Hide] Row[] _rows = [];
    [JsonIgnore, Hide] Mesh[] _chunks = [];
    [JsonIgnore, Hide] int _signature;
    [JsonIgnore, Hide] long _checkedAt;
    [JsonIgnore, Hide] float _length, _drop;
    readonly RibbonField _field;

    public River() => _field = new RibbonField(this);

    /// <summary>The rows are this many cells across.</summary>
    internal const int Cross = 13;

    /// <summary>The most rows one river gets (a very long one gets coarser rows instead of a stalled frame).</summary>
    const int MaxRows = 20_000;

    /// <summary>Rows in a piece that is culled and drawn on its own.</summary>
    const int ChunkRows = 64;

    int Sign(Spline spline)
    {
        var h = new HashCode();
        h.Add(spline.Signature()); h.Add(Width); h.Add(Detail);
        h.Add(TraceFromSpring); h.Add(FitToBanks); h.Add(Rise); h.Add(Depth); h.Add(FollowValley); h.Add(BankHeight); h.Add(FloodplainReach); h.Add(DeflectAroundRocks);
        h.Add(Entity!.Transform.WorldMatrix());
        if (Entity.Scene is { } scene)
        {
            var hasReceiver = false;
            foreach (var water in scene.Active<Water>())
            {
                if (!water.Enabled) continue;
                hasReceiver = true;
                h.Add(water.Entity!.Transform.WorldMatrix()); h.Add(water.Level); h.Add(water.Infinite); h.Add(water.Size);
                if (water is WaterBody lake) { h.Add(lake.Box); h.Add(lake.Spread); }
            }
            if (hasReceiver || FollowValley || Rise > BankHeight)
                foreach (var land in scene.Active<Terrain>())
                    if (land.Enabled) h.Add(land.HeightVersion);
            if (DeflectAroundRocks)
                foreach (var group in scene.Active<PaintedInstances>())
                    if (group.Enabled) h.Add(group.Items.Revision);
            foreach (var r in scene.Active<River>())
                if (r.Enabled && r.Width > Width)
                {
                    h.Add(r.Width); h.Add(r.Entity!.Transform.WorldMatrix()); h.Add(r.ChannelPath?.Signature());
                    if (r == _receiver) h.Add(r.Rise);
                }
        }
        foreach (var key in WidthProfile.Keys) h.Add(key);
        foreach (var key in DepthProfile.Keys) h.Add(key);
        return h.ToHashCode() | 1;
    }

    /// <summary>Samples the path and builds the surface, if the spline or the shape settings changed since last time (looked at ten times a second).</summary>
    readonly Lock _preparing = new();

    // Asked by everything that grows beside the water, which happens on several threads at once.
    void Prepare()
    {
        lock (_preparing) PrepareNow();
    }

    void PrepareNow()
    {
        if (_baked != null)
        {
            if (_signature == 0) LoadChannel(_baked);
            return;
        }
        var now = Environment.TickCount64;
        if (_signature != 0 && now - _checkedAt < 100) return;
        _checkedAt = now;
        if (ChannelPath is not { Enabled: true, Points.Count: >= 2 } spline) { _rows = []; _chunks = []; _signature = 0; _length = _drop = 0; return; }
        var signature = Sign(spline);
        if (signature == _signature) return;
        _signature = signature;
        Sample(spline);
        ShapeChannel();
        BuildChunks();
    }

    /// <summary>The path cut into rows an equal distance apart.</summary>
    void Sample(Spline spline)
    {
        // A fine polyline of the path first (so rows can be placed by distance along it), then rows at equal steps.
        var fine = Math.Max(64, spline.Spans * 48);
        var points = new Vector3[fine + 1];
        var along = new float[fine + 1];
        for (var i = 0; i <= fine; i++)
        {
            points[i] = spline.EvaluateLocal(i / (float)fine);
            if (TraceFromSpring && i > 0) points[i].Y = Math.Min(points[i].Y, points[i-1].Y);
            along[i] = i == 0 ? 0 : along[i - 1] + Vector3.Distance(points[i - 1], points[i]);
        }
        _length = along[fine];
        _drop = points[0].Y - points[fine].Y;
        var count = Math.Clamp((int)MathF.Ceiling(_length / MathF.Max(Detail, 0.05f)) + 1, 2, MaxRows);
        var rows = new Row[count];
        var segment = 0;
        for (var i = 0; i < count; i++)
        {
            var d = _length * i / (count - 1);
            while (segment < fine - 1 && along[segment + 1] < d) segment++;
            var span = along[segment + 1] - along[segment];
            var u = span > 1e-6f ? Math.Clamp((d - along[segment]) / span, 0, 1) : 0;
            rows[i] = new Row(Vector3.Lerp(points[segment], points[segment + 1], u) + Vector3.UnitY * Rise, Vector3.Zero, MathF.Max(WettedWidth * WidthProfile.Evaluate(i / (float)(count - 1)), 0.01f) / 2, d);
        }
        SetDirections(rows);
        _rows = rows;
    }

    static void SetDirections(Row[] rows)
    {
        int count = rows.Length;
        // Which way it flows at each row: along the path, level (a river's surface is level across and its ripples run along the ground).
        var previous = -Vector3.UnitZ;
        for (var i = 0; i < count; i++)
        {
            var next = rows[Math.Min(i + 1, count - 1)].Centre - rows[Math.Max(i - 1, 0)].Centre;
            next.Y = 0;
            var flow = next.LengthSquared() > 1e-8f ? Vector3.Normalize(next) : previous;
            previous = flow;
            rows[i] = rows[i] with { Flow = flow };
        }
    }

    // Sample still-water footprints only when constructing the mesh. A sea plane can
    // extend under the whole island, so its footprint alone is not a wet shoreline.
    float[]? JoinStillWater(Matrix4x4 world)
    {
        if (Entity?.Scene is not { } scene || !Matrix4x4.Invert(world, out var inverse)) return null;
        var waters = scene.Active<Water>().Where(w => w.Enabled).OrderByDescending(w => w.Level).ToArray();
        if (waters.Length == 0) return null;
        var cover = new float[_rows.Length];
        var reach = Math.Max(Detail * 2, Math.Min(Width, 12));
        var run = 0f;
        for (int i = 0; i < _rows.Length; i++)
        {
            var row = _rows[i];
            var p = Vector3.Transform(row.Centre, world);
            foreach (var water in waters)
            {
                float delta = water.Level - p.Y;
                if (delta < -.35f || !water.Contains(p)) continue;
                if (_ground != null && _ground.Contains(p) && _ground.HeightAt(p) >= water.Level) continue;
                float match = Maths.SmoothStep(-.35f, 0, delta);
                p.Y += delta * match;
                _rows[i] = row with { Centre = Vector3.Transform(p, inverse) };
                cover[i] = match;
                break;
            }
            if (cover[i] == 0) run = 0;
            else if (i == 0) run = reach;
            else run += row.Distance - _rows[i-1].Distance;
            cover[i] *= Maths.SmoothStep(0, reach, run);
        }
        // A lake may also have an outlet. Restore the ribbon as it emerges.
        run = reach;
        for (int i = _rows.Length - 1; i >= 0; i--)
        {
            if (cover[i] == 0) run = 0;
            else if (i + 1 < _rows.Length) run += _rows[i+1].Distance - _rows[i].Distance;
            cover[i] *= Maths.SmoothStep(0, reach, run);
        }
        _drop = _rows[0].Centre.Y - _rows[^1].Centre.Y;
        return cover;
    }

    void BuildChunks()
    {
        var world = Entity!.Transform.WorldMatrix();
        var coverage = JoinStillWater(world);
        _sheet = null;
        if (FitToBanks && _ground != null && _rows.Length > 1) { BuildSheet(world, coverage); return; }
        var chunks = new List<Mesh>();
        for (var first = 0; first < _rows.Length - 1; first += ChunkRows)
        {
            var last = Math.Min(first + ChunkRows, _rows.Length - 1);
            var rowsHere = last - first + 1;
            var positions = new Vector3[rowsHere * Cross];
            var normals = new Vector3[positions.Length];
            var uvs = new Vector2[positions.Length];
            var channel = new Vector4[positions.Length];
            for (var r = 0; r < rowsHere; r++)
            {
                var row = _rows[first + r];
                var right = Vector3.Normalize(Vector3.Cross(row.Flow, Vector3.UnitY));
                for (var c = 0; c < Cross; c++)
                {
                    var a = c / (float)(Cross - 1) * 2 - 1;
                    var i = r * Cross + c;
                    float side = a * (a < 0 ? _left[first+r] : _right[first+r]);
                    var p = positions[i] = row.Centre + right * side;
                    var velocity = Deflect(p, row.Flow, out float foam, out float offset);
                    normals[i] = velocity.LengthSquared() > 1e-6f ? Vector3.Normalize(velocity) : row.Flow;
                    float fade = JoinReceiver(ref positions[i], row.Distance, world);
                    if (coverage != null) fade *= 1 - coverage[first + r];
                    channel[i] = new(side + offset, foam, SectionDepth(Vector3.Transform(p, world), Math.Abs(side), row.HalfWidth, row.Distance), fade);
                    uvs[i] = new Vector2((a + 1) / 2, row.Distance);
                }
            }
            var indices = new uint[(rowsHere - 1) * (Cross - 1) * 6];
            var k = 0;
            for (var r = 0; r < rowsHere - 1; r++)
                for (var c = 0; c < Cross - 1; c++)
                {
                    uint a = (uint)(r * Cross + c), b = a + 1, d = a + Cross, e = d + 1;
                    // Fully submerged quads must also disappear from depth and reflection passes.
                    if (coverage != null && coverage[first + r] >= 1 && coverage[first + r + 1] >= 1) continue;
                    indices[k++] = a; indices[k++] = b; indices[k++] = d;
                    indices[k++] = b; indices[k++] = e; indices[k++] = d;
                }
            if (k == 0) continue;
            if (k != indices.Length) Array.Resize(ref indices, k);
            chunks.Add(new Mesh($"River {first}", positions, normals, indices, uvs, dynamics: channel));
        }
        _chunks = [.. chunks];
    }

    // Near its mouth a tributary takes the level of the river it joins, and fades out over it. Returns how much of it is left.
    float JoinReceiver(ref Vector3 position, float distance, Matrix4x4 world)
    {
        if (_receiver is not { } main || _length - distance >= main.WettedWidth * 2) return 1;
        var at = Vector3.Transform(position, world);
        int radius = (int)MathF.Ceiling(main.WettedWidth * 3 / Math.Max(.05f, main.Detail)) + 2;
        if (!main.LocatePrepared(at, out int segment, out float u, out float lateral, out float bank, Math.Max(0, _joinRow - radius), _joinRow + radius)) return 1;
        float blend = 1 - Maths.SmoothStep(-.25f, Math.Max(1, bank * .5f), lateral - bank);
        var centre = Vector3.Lerp(main._rows[segment].Centre, main._rows[segment+1].Centre, u);
        float level = Vector3.Transform(centre, main.Entity!.Transform.WorldMatrix()).Y;
        position.Y += (level - at.Y) * blend;
        return Maths.SmoothStep(-Math.Max(1, bank * .45f), 0, lateral - bank);
    }

    // Where the sheet is wet, by grid point in the object's own space, for plants to keep out of it.
    sealed record Sheet(float Cell, HashSet<(int X, int Z)> Wet, Dictionary<(int X, int Z), float> Depths, Matrix4x4 Inverse)
    {
        /// <summary>How high the surface was drawn at each grid point, in the object's own space.</summary>
        public Dictionary<(int X, int Z), float> Tops { get; } = [];

        /// <summary>The drawn surface at a point of the object's space: how high it is there and how deep the water. Null where none is drawn.</summary>
        public (float Top, float Depth)? At(Vector3 p)
        {
            float x = p.X / Cell, z = p.Z / Cell;
            int x0 = (int)MathF.Floor(x), z0 = (int)MathF.Floor(z);
            float u = x - x0, v = z - z0;
            if (!Tops.TryGetValue((x0, z0), out var a) || !Tops.TryGetValue((x0 + 1, z0), out var b) || !Tops.TryGetValue((x0, z0 + 1), out var c) || !Tops.TryGetValue((x0 + 1, z0 + 1), out var d)) return null;
            float Mix(float a, float b, float c, float d) => u + v <= 1 ? a + (b - a) * u + (c - a) * v : d + (c - d) * (1 - u) + (b - d) * (1 - v);      // (on the triangle it is drawn with)
            return (Mix(a, b, c, d), Mix(Depths[(x0, z0)], Depths[(x0 + 1, z0)], Depths[(x0, z0 + 1)], Depths[(x0 + 1, z0 + 1)]));
        }
    }
    [JsonIgnore, Hide] Sheet? _sheet;

    /// <summary>The scene's rivers that are fitted to their banks, ready to be asked <see cref="Wading"/>, and a number that changes when one of them does.</summary>
    internal static (River[] Rivers, int Version) Sheets(Scene? scene)
    {
        if (scene is null) return ([], 0);
        var rivers = scene.Active<River>().Where(r => r.Enabled && r.FitToBanks).ToArray();
        var hash = new HashCode();
        foreach (var river in rivers) { river.Prepare(); hash.Add(river._signature); }
        return (rivers, rivers.Length == 0 ? 0 : hash.ToHashCode());
    }

    /// <summary>How deep the water stands over the ground at a point, in metres; 0 where it is dry. Quick: read from the surface's own grid.</summary>
    internal float Wading(Vector3 world)
    {
        if (_sheet is not { } sheet) return 0;
        var p = Vector3.Transform(world, sheet.Inverse);
        var key = ((int)MathF.Round(p.X / sheet.Cell), (int)MathF.Round(p.Z / sheet.Cell));
        return sheet.Wet.Contains(key) ? sheet.Depths[key] : 0;
    }

    internal static bool UnderWater(River[] rivers, Vector3 world)
    {
        foreach (var river in rivers) if (river.Wading(world) > .04f) return true;
        return false;
    }

    /// <summary>
    /// The surface of a river fitted to its banks: a level sheet that spreads out from the middle of the river until it meets the ground, so its edge is the ground's own outline. A ribbon
    /// can't do that: it is cut off square wherever a bend, a pool or an inlet is wider than its rows, and folds over itself on the inside of tight bends.
    /// </summary>
    void BuildSheet(Matrix4x4 world, float[]? coverage)
    {
        var ground = _ground!;
        float widest = 0, area = 0;
        static float Reach(float half) => half + Math.Max(3, half * .75f);
        for (int i = 0; i < _rows.Length; i++)
        {
            widest = Math.Max(widest, _rows[i].HalfWidth);
            if (i > 0) area += (_rows[i].Distance - _rows[i-1].Distance) * 2 * Reach(_rows[i].HalfWidth);
        }
        // Half a metre for a creek, over a metre for a wide river, and coarser when it would come to a silly number of cells.
        float cell = Math.Max(Math.Clamp(widest / 9, .5f, 1.4f), MathF.Sqrt(area / 300_000));

        // The nearest place on the path to every grid point in reach of it.
        var near = new Dictionary<(int X, int Z), (float Distance2, int Row, float Along)>();
        for (int i = 0; i < _rows.Length - 1; i++)
        {
            Vector3 a = _rows[i].Centre, b = _rows[i+1].Centre;
            float reach = Reach(Math.Max(_rows[i].HalfWidth, _rows[i+1].HalfWidth)), dx = b.X - a.X, dz = b.Z - a.Z, length2 = dx * dx + dz * dz;
            int x0 = (int)MathF.Floor((Math.Min(a.X, b.X) - reach) / cell), x1 = (int)MathF.Ceiling((Math.Max(a.X, b.X) + reach) / cell);
            int z0 = (int)MathF.Floor((Math.Min(a.Z, b.Z) - reach) / cell), z1 = (int)MathF.Ceiling((Math.Max(a.Z, b.Z) + reach) / cell);
            for (int z = z0; z <= z1; z++)
                for (int x = x0; x <= x1; x++)
                {
                    float px = x * cell - a.X, pz = z * cell - a.Z;
                    float along = length2 > 1e-10f ? (px * dx + pz * dz) / length2 : 0;
                    if ((i == 0 && along < 0) || (i == _rows.Length - 2 && along > 1)) continue;      // no river before its spring or past its mouth
                    along = Math.Clamp(along, 0, 1);
                    float ox = px - dx * along, oz = pz - dz * along, d2 = ox * ox + oz * oz;
                    if (d2 > reach * reach || (near.TryGetValue((x, z), out var was) && was.Distance2 <= d2)) continue;
                    near[(x, z)] = (d2, i, along);
                }
        }

        // The water: every point below the river's level there that can be reached from the middle through others that are.
        float Level(int row, float along) => float.Lerp(_rows[row].Centre.Y, _rows[row+1].Centre.Y, along);
        var depths = new Dictionary<(int X, int Z), float>(near.Count);
        var drops = new Dictionary<(int X, int Z), float>();
        foreach (var (key, at) in near)
        {
            var p = Vector3.Transform(new Vector3(key.X * cell, Level(at.Row, at.Along), key.Z * cell), world);
            float depth = ground.Contains(p) ? p.Y - ground.HeightAt(p) : 0;
            // Where the ground falls away beside a steep stream the water runs down it: it doesn't stand level in the air. Past the river's own width there is none.
            float distance = float.Lerp(_rows[at.Row].Distance, _rows[at.Row+1].Distance, at.Along), most = WettedDepth * DepthScale(distance) * 1.4f + .25f;
            if (depth > most)
            {
                drops[key] = depth - most;
                depth = MathF.Sqrt(at.Distance2) < float.Lerp(_rows[at.Row].HalfWidth, _rows[at.Row+1].HalfWidth, at.Along) ? most : 0;
            }
            depths[key] = depth;
        }
        var wet = new HashSet<(int X, int Z)>();
        var open = new Queue<(int X, int Z)>();
        foreach (var (key, at) in near)
            if (at.Distance2 < cell * cell && depths[key] > 0 && wet.Add(key)) open.Enqueue(key);
        while (open.TryDequeue(out var here))
            foreach (var next in new[] { (here.X - 1, here.Z), (here.X + 1, here.Z), (here.X, here.Z - 1), (here.X, here.Z + 1) })
                if (depths.TryGetValue(next, out var depth) && depth > 0 && wet.Add(next)) open.Enqueue(next);

        _sheet = Matrix4x4.Invert(world, out var inverse) ? new Sheet(cell, wet, depths, inverse) : null;

        // Cells with any water, grouped into pieces along the river that are culled on their own. Corners in the bank go below ground, where the terrain hides them.
        var pieces = new SortedDictionary<int, List<(int X, int Z)>>();
        foreach (var (key, at) in near)
        {
            (int X, int Z) right = (key.X + 1, key.Z), down = (key.X, key.Z + 1), far = (key.X + 1, key.Z + 1);
            if (!near.ContainsKey(right) || !near.ContainsKey(down) || !near.ContainsKey(far)) continue;
            if (!wet.Contains(key) && !wet.Contains(right) && !wet.Contains(down) && !wet.Contains(far)) continue;
            if (coverage != null && coverage[at.Row] >= 1 && coverage[at.Row + 1] >= 1) continue;
            var piece = at.Row / ChunkRows;
            if (!pieces.TryGetValue(piece, out var cells)) pieces[piece] = cells = [];
            cells.Add(key);
        }
        var chunks = new List<Mesh>();
        foreach (var (piece, cells) in pieces)
        {
            var index = new Dictionary<(int X, int Z), uint>();
            List<Vector3> positions = [], normals = [];
            List<Vector2> uvs = [];
            List<Vector4> channel = [];
            uint Corner((int X, int Z) key)
            {
                if (index.TryGetValue(key, out var known)) return known;
                var (d2, k, along) = near[key];
                Row from = _rows[k], to = _rows[k+1];
                float distance = float.Lerp(from.Distance, to.Distance, along), half = float.Lerp(from.HalfWidth, to.HalfWidth, along), lateral = MathF.Sqrt(d2);
                var p = new Vector3(key.X * cell, Level(k, along) - drops.GetValueOrDefault(key) - (depths[key] <= 0 && drops.ContainsKey(key) ? .3f : 0), key.Z * cell);
                var flow = Vector3.Normalize(Vector3.Lerp(from.Flow, to.Flow, along));
                int sign = Vector3.Dot(p - Vector3.Lerp(from.Centre, to.Centre, along), Across(from)) < 0 ? -1 : 1;
                var edges = sign < 0 ? _left : _right;
                float bank = Math.Max(.5f, float.Lerp(edges[k], edges[k+1], along));
                var velocity = Deflect(p, flow, out float foam, out float offset);
                var placed = p;
                float fade = JoinReceiver(ref placed, distance, world);
                if (coverage != null) fade *= 1 - float.Lerp(coverage[k], coverage[k+1], along);
                float reach = Reach(half);
                fade *= 1 - Maths.SmoothStep(reach * .85f, reach - cell, lateral);        // low ground beyond the river's reach: thin out instead of stopping dead
                index[key] = known = (uint)positions.Count;
                positions.Add(placed);
                if (_sheet is { } made) made.Tops[key] = placed.Y;
                normals.Add(velocity.LengthSquared() > 1e-6f ? Vector3.Normalize(velocity) : flow);
                uvs.Add(new Vector2((Math.Clamp(sign * lateral / bank, -.95f, .95f) + 1) / 2, distance));
                channel.Add(new Vector4(sign * lateral + offset, foam, depths[key], fade));      // (depth below zero inside the bank, so that it passes zero just where the ground does)
                return known;
            }
            var indices = new List<uint>(cells.Count * 6);
            foreach (var key in cells)
            {
                uint a = Corner(key), b = Corner((key.X + 1, key.Z)), c = Corner((key.X, key.Z + 1)), d = Corner((key.X + 1, key.Z + 1));
                indices.AddRange([a, c, b, b, c, d]);
            }
            chunks.Add(new Mesh($"River sheet {piece}", [.. positions], [.. normals], [.. indices], [.. uvs], dynamics: [.. channel]));
        }
        _chunks = [.. chunks];
    }

    /// <summary>How long the river is, in metres, and how far its first point is above its last (the fall that makes it flow).</summary>
    [JsonIgnore, Hide] public float Length { get { Prepare(); return _length; } }
    [JsonIgnore, Hide] public float Drop { get { Prepare(); return _drop; } }

    /// <summary>How many rows the surface has, and the pieces it is drawn in (for tests and the Inspector).</summary>
    [JsonIgnore, Hide] public int RowCount { get { Prepare(); return _rows.Length; } }
    [JsonIgnore, Hide] public int ChunkCount { get { Prepare(); return _chunks.Length; } }
    [JsonIgnore, Hide] public int Triangles { get { Prepare(); return _chunks.Sum(c => c.TriangleCount); } }
    [JsonIgnore, Hide] public int DrawnChunks => _field.DrawnLast;

    /// <summary>Makes the surface again at once.</summary>
    public void Rebuild() => _signature = 0;

    // ---------------------------------------------------------------- asking about the water

    /// <summary>Where a world point is relative to the river: the row it is nearest (a place between two rows), how far from the middle (in metres, in the object's space), and that place's half width.</summary>
    bool Locate(Vector3 world, out int row, out float along, out float lateral, out float halfWidth)
    {
        Prepare();
        return LocatePrepared(world, out row, out along, out lateral, out halfWidth);
    }

    bool LocatePrepared(Vector3 world, out int row, out float along, out float lateral, out float halfWidth,
        int first = 0, int last = int.MaxValue)
    {
        (row, along, lateral, halfWidth) = (0, 0, 0, 0);
        if (_rows.Length < 2 || Entity is null || !Matrix4x4.Invert(Entity.Transform.WorldMatrix(), out var inverse)) return false;
        var p = Vector3.Transform(world, inverse);
        var best = float.MaxValue;
        var bestU = 0f;
        for (var i = first; i < Math.Min(last, _rows.Length - 1); i++)
        {
            var a = _rows[i].Centre; var b = _rows[i + 1].Centre;
            float abx = b.X - a.X, abz = b.Z - a.Z, apx = p.X - a.X, apz = p.Z - a.Z;
            var length2 = abx * abx + abz * abz;
            var u = length2 > 1e-10f ? (apx * abx + apz * abz) / length2 : 0;
            var clamped = Math.Clamp(u, 0, 1);
            float dx = apx - abx * clamped, dz = apz - abz * clamped;
            var d2 = dx * dx + dz * dz;
            if (d2 >= best) continue;
            (best, bestU, row, along) = (d2, u, i, clamped);
        }
        // Past the ends of the river there is none: the nearest place must not be before the first row or after the last.
        if (best == float.MaxValue || (row == 0 && bestU < 0) || (row == _rows.Length - 2 && bestU > 1)) return false;
        lateral = MathF.Sqrt(best);
        var edges = Vector3.Dot(p - _rows[row].Centre, Across(_rows[row])) < 0 ? _left : _right;
        halfWidth = float.Lerp(edges[row], edges[row + 1], along);
        return true;
    }

    /// <inheritdoc/>
    public bool Contains(Vector3 world)
    {
        if (Patch is { } patch && patch.Interior(world)) return patch.Contains(world);
        Prepare();
        if (_sheet is { } sheet) return sheet.At(Vector3.Transform(world, sheet.Inverse)) is { Depth: > 0 };
        return Locate(world, out _, out _, out var lateral, out var half) && lateral <= half;
    }

    /// <summary>The height of the surface (world Y) at a point: the water as it is drawn there or, beside the river, its level at the nearest place on its path.</summary>
    public float HeightAt(Vector3 world)
    {
        if (Patch is { } patch && patch.Interior(world)) return patch.HeightAt(world);
        Prepare();
        // (Where the ground falls away beside a steep river the water runs down it, well below the level in its middle.)
        if (_sheet is { } sheet && Entity is { } self && Vector3.Transform(world, sheet.Inverse) is var p && sheet.At(p) is { } drawn)
            return Vector3.Transform(p with { Y = drawn.Top }, self.Transform.WorldMatrix()).Y;
        if (!Locate(world, out var row, out var along, out _, out _) || Entity is null) return world.Y;
        var centre = Vector3.Lerp(_rows[row].Centre, _rows[row + 1].Centre, along);
        return Vector3.Transform(centre, Entity.Transform.WorldMatrix()).Y;
    }

    /// <summary>How the water looks from inside, from its colours and clarity.</summary>
    [JsonIgnore, Hide] public WaterLook Look => WaterLook.From(Shallows, Deep, Visibility, Caustics);

    /// <summary>Which way the surface faces at a point (straight up: the ripples are too small to push a body).</summary>
    public Vector3 NormalAt(Vector3 world) => Vector3.UnitY;

    /// <summary>The water's velocity at a point: along the path, fastest in the middle and slowing towards the banks. Zero when the point isn't over the river.</summary>
    public Vector3 FlowAt(Vector3 world)
    {
        if (Patch is { } patch && patch.Interior(world)) return patch.FlowAt(world);
        if (!Locate(world, out var row, out var along, out var lateral, out var half) || lateral > half || Entity is null) return Vector3.Zero;
        var flow = Vector3.Normalize(Vector3.Lerp(_rows[row].Flow, _rows[row + 1].Flow, along));
        var across = half > 0 ? lateral / half : 1;
        if (_stones.Count != 0 && Matrix4x4.Invert(Entity.Transform.WorldMatrix(), out var inv))
            flow = Deflect(Vector3.Transform(world, inv), flow, out _, out _);
        return Vector3.TransformNormal(flow, Entity.Transform.WorldMatrix()) * (CurrentSpeed * (1 - 0.6f * across * across));
    }

    /// <summary>How deep the water is at a point over the river (the bowl of the channel); 0 beside it.</summary>
    public float DepthAt(Vector3 world)
    {
        if (Patch is { } patch && patch.Interior(world)) return patch.DepthAt(world);
        if (!Locate(world, out int row, out float u, out var lateral, out var half) || lateral > half) return 0;
        var centre = Vector3.Lerp(_rows[row].Centre, _rows[row+1].Centre, u);
        float width = float.Lerp(_rows[row].HalfWidth, _rows[row+1].HalfWidth, u);
        var at = world with { Y = Vector3.Transform(centre, Entity!.Transform.WorldMatrix()).Y };
        return SectionDepth(at, lateral, width, float.Lerp(_rows[row].Distance, _rows[row+1].Distance, u));
    }

    float SectionDepth(Vector3 at, float lateral, float width, float distance)
    {
        // Fitted to its banks, the water is as deep as the ground under it says, so it thins to nothing exactly where the two meet.
        if (FitToBanks && _ground != null && _ground.Contains(at)) return Math.Max(0, at.Y - _ground.HeightAt(at));
        float across = Math.Min(1, lateral / Math.Max(.001f, width));
        float depth = WettedDepth * DepthScale(distance) * (1 - across * across);
        if (Rise > BankHeight && _ground != null && _ground.Contains(at))
            depth = Math.Max(depth, Math.Min(Rise, at.Y - _ground.HeightAt(at)));
        return depth;
    }

    /// <summary>The first enabled river in the scene that is over a point, or null.</summary>
    public static River? At(Scene scene, Vector3 world) =>
        scene.Active<River>().FirstOrDefault(r => r.Enabled && r.Contains(world));

    // ---------------------------------------------------------------- fitting it to the land

    /// <summary>
    /// Puts the path on the ground: each control point is moved to the terrain's height under it (plus <paramref name="offset"/>), and with <paramref name="downhill"/> no point is
    /// higher than the one before it, so the river never has to run uphill. Returns how many points moved.
    /// </summary>
    public int SettleOnTerrain(float offset = 0, bool downhill = true)
    {
        if (Entity?.Get<Spline>() is not { } spline || Entity.Scene is not { } scene) return 0;
        var terrains = scene.Active<Terrain>().Where(t => t.Enabled).ToArray();
        if (terrains.Length == 0) return 0;
        var moved = 0;
        var level = float.PositiveInfinity;
        for (var i = 0; i < spline.Points.Count; i++)
        {
            var world = spline.WorldPoint(i);
            var ground = terrains.Where(t => t.Contains(world)).Select(t => (float?)t.HeightAt(world)).FirstOrDefault();
            if (ground is null) continue;
            var y = ground.Value + offset;
            if (downhill) { y = MathF.Min(y, level); level = y; }
            if (MathF.Abs(y - world.Y) < 1e-4f) continue;
            spline.SetWorldPoint(i, new Vector3(world.X, y, world.Z));
            moved++;
        }
        Rebuild();
        return moved;
    }

    /// <summary>
    /// Cuts the river's channel into a terrain: where the ground is within the river it is lowered to the bowl of the bed (so the water is <see cref="Depth"/> deep in the middle and meets
    /// the ground at the banks), and out to <paramref name="bankWidth"/> beyond the edge it is blended up or down onto a bank that rises half a metre for every metre away, so there is no
    /// cliff or floating edge. Returns how many grid points changed. Undo by restoring <see cref="Terrain.Capture"/> taken before.
    /// </summary>
    public int Carve(Terrain terrain, float bankWidth = 4, float bankSlope = 0.5f)
    {
        Prepare();
        if (_rows.Length < 2 || Entity is null || terrain.Entity is null || !Matrix4x4.Invert(Entity.Transform.WorldMatrix(), out var riverInverse)) return 0;
        var riverWorld = Entity.Transform.WorldMatrix();
        var terrainWorld = terrain.Entity.Transform.WorldMatrix();
        if (!Matrix4x4.Invert(terrainWorld, out var terrainInverse)) return 0;
        bankWidth = MathF.Max(bankWidth, 0.01f);

        // Which grid points the river can touch: the box of its rows, widened by its widest half width and the banks, in the terrain's grid.
        var (min, max) = (new Vector3(float.MaxValue), new Vector3(float.MinValue));
        var widest = _rows.Max(r => r.HalfWidth);
        foreach (var row in _rows)
        {
            var w = Vector3.Transform(row.Centre, riverWorld);
            (min, max) = (Vector3.Min(min, w), Vector3.Max(max, w));
        }
        var reach = widest + bankWidth;
        var lo = Vector3.Transform(new Vector3(min.X - reach, min.Y, min.Z - reach), terrainInverse);
        var hi = Vector3.Transform(new Vector3(max.X + reach, max.Y, max.Z + reach), terrainInverse);
        var cell = terrain.CellSize;
        var res = terrain.Resolution;
        int x0 = Math.Clamp((int)MathF.Floor((MathF.Min(lo.X, hi.X) / terrain.Size.X + 0.5f) * (res - 1)) - 1, 0, res - 1);
        int x1 = Math.Clamp((int)MathF.Ceiling((MathF.Max(lo.X, hi.X) / terrain.Size.X + 0.5f) * (res - 1)) + 1, 0, res - 1);
        int z0 = Math.Clamp((int)MathF.Floor((MathF.Min(lo.Z, hi.Z) / terrain.Size.Z + 0.5f) * (res - 1)) - 1, 0, res - 1);
        int z1 = Math.Clamp((int)MathF.Ceiling((MathF.Max(lo.Z, hi.Z) / terrain.Size.Z + 0.5f) * (res - 1)) + 1, 0, res - 1);

        var changed = 0;
        for (var gz = z0; gz <= z1; gz++)
            for (var gx = x0; gx <= x1; gx++)
            {
                var local = new Vector3((gx / (float)(res - 1) - 0.5f) * terrain.Size.X, 0, (gz / (float)(res - 1) - 0.5f) * terrain.Size.Z);
                var world = Vector3.Transform(local, terrainWorld);
                if (!Locate(world, out var row, out var along, out var lateral, out var half) || lateral > half + bankWidth) continue;
                var centreY = Vector3.Transform(Vector3.Lerp(_rows[row].Centre, _rows[row + 1].Centre, along), riverWorld).Y;
                float target, weight;
                if (lateral <= half)
                {
                    var across = lateral / half;
                    target = centreY - Depth * DepthScale(float.Lerp(_rows[row].Distance, _rows[row + 1].Distance, along)) * (1 - across * across);
                    weight = 1;
                }
                else
                {
                    var beyond = lateral - half;
                    target = centreY + beyond * bankSlope;
                    var t = beyond / bankWidth;
                    weight = 1 - t * t * (3 - 2 * t);
                }
                var current = terrain.HeightAtGrid(gx, gz);
                var targetLocal = Vector3.Transform(new Vector3(world.X, target, world.Z), terrainInverse).Y;
                var next = current + (targetLocal - current) * weight;
                if (MathF.Abs(next - current) < 1e-4f) continue;
                terrain.SetHeightAtGrid(gx, gz, MathF.Max(next, 0));
                changed++;
            }
        if (changed > 0) terrain.Refresh();
        _ = cell;
        return changed;
    }

    // ---------------------------------------------------------------- drawing

    /// <inheritdoc/>
    public IReadOnlyList<InstanceLayer> InstanceLayers()
    {
        Prepare();
        return [new InstanceLayer(new ShaderLayer { Shader = "River", Properties = Material(false) }, false, true, _field, 0)];
    }

    internal Dictionary<string, float[]> Material(bool grid)
    {
        var slope = _length > 1 ? Math.Max(_drop, 0) / _length : 0;
        var rapids = Math.Clamp((slope - 0.01f) / 0.08f, 0, 1) * RapidsAmount;
        var shallow = Shallows;
        var deep = Deep;
        float flow = CurrentSpeed;
        var p = new Dictionary<string, float[]>
        {
            ["Clock"] = [Water.Clock + (HasRunoff && flow > 0.001f ? _phaseOffset / flow : 0)], ["Flow"] = [flow], ["Width"] = [MathF.Max(WettedWidth, 0.01f)], ["MaxDepth"] = [MathF.Max(WettedDepth * Math.Max(1, DepthProfile.MaxValue), 0.01f)],
            ["Ripple"] = [Ripple], ["RippleScale"] = [MathF.Max(RippleLength, 0.1f)], ["Rapids"] = [rapids],
            ["ShallowColor"] = [shallow.X, shallow.Y, shallow.Z, shallow.W], ["DeepColor"] = [deep.X, deep.Y, deep.Z, deep.W],
            ["FoamColor"] = [FoamColor.X, FoamColor.Y, FoamColor.Z, FoamColor.W],
            ["Clarity"] = [Visibility], ["Opacity"] = [Opacity], ["ShoreFade"] = [ShoreFade], ["FoamAmount"] = [FoamAmount], ["FoamShoreWidth"] = [FoamBankWidth],
            ["Reflection"] = [Reflection], ["Glitter"] = [Glitter], ["Smoothness"] = [Smoothness], ["Leaves"] = [FloatingLeaves], ["Shelter"] = [Shelter],
        };
        if (Patch is { } patch) p["LocalRect"] = patch.Rect;
        if (grid) p["LocalGrid"] = [Patch?.ShowDeposits == true ? 2 : 1];
        return p;
    }

    /// <summary>The surface pieces and where each is (in the object's own space), for the field to cull and draw.</summary>
    (Mesh Mesh, Vector3 Min, Vector3 Max)[] IRibbon.Pieces()
    {
        Prepare();
        var pad = Ripple * 2 + 0.2f;
        return [.. _chunks.Select(m => (m, m.Bounds.Min - new Vector3(pad), m.Bounds.Max + new Vector3(pad)))];
    }

    Matrix4x4 IRibbon.World => Entity?.Transform.WorldMatrix() ?? Matrix4x4.Identity;
}
