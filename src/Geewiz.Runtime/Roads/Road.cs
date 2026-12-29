using System.Numerics;
using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>What a road is made of: it sets how it looks (and, for the markings, whether it has any).</summary>
public enum RoadSurface { Asphalt, Dirt, Cobble, Concrete }

/// <summary>Where the road gets its height from: the ground under it (it is draped on the terrain, whatever the ground does), or the spline's own points (a level, engineered road: grade the terrain to it).</summary>
public enum RoadHeight { Ground, Spline }

/// <summary>How the line between the two halves of the road is painted.</summary>
public enum CentreLine { Dashed, Solid, Double, None }

/// <summary>Where a point is relative to a road: how far along it (<see cref="Distance"/>), how far to its right (<see cref="Lateral"/>, negative on the left), and the road there.</summary>
public readonly record struct RoadPosition(float Distance, float Lateral, float Width, Vector3 Point, Vector3 Direction, float Gradient)
{
    /// <summary>Whether the point is on the carriageway (the part you drive on, between its edge lines).</summary>
    public bool OnCarriageway => MathF.Abs(Lateral) <= Width / 2;
}

/// <summary>
/// A road: a ribbon that follows the <see cref="Spline"/> on the same object, with a carriageway, shoulders and a camber (a crown in the middle so rain runs off), banking on bends, and
/// lane markings, edge lines and wear drawn by the <b>Road</b> shader (asphalt, dirt track, cobbles and concrete). It is either draped on the terrain (<see cref="Height"/> = Ground) or
/// follows the spline's own height (Spline), and <see cref="Grade"/> cuts and fills the terrain to meet it (with banks that slope away), after <see cref="SmoothPath"/> has eased the
/// path to a gradient a vehicle can climb. The surface casts no shadows and is lit and shadowed like anything else. Edit the path's points in the Scene view like any spline.
/// </summary>
public sealed partial class Road : Component, IInstanceLayers, IRibbon
{
    // ---------------------------------------------------------------- shape

    /// <summary>The carriageway: the width, in metres, between the edge lines.</summary>
    public float Width { get; set; } = 6;

    /// <summary>The shoulder on each side, in metres, beyond the carriageway.</summary>
    public float Shoulder { get; set; } = 1;

    /// <summary>How many lanes the carriageway is marked in (1 has only the edge lines).</summary>
    public int Lanes { get; set; } = 2;

    /// <summary>How the line between the two halves is painted (when the lanes are an even number).</summary>
    public CentreLine CentreLine { get; set; } = CentreLine.Dashed;

    /// <summary>How much higher the middle of the carriageway is than its edges, in metres, so water runs off.</summary>
    public float Crown { get; set; } = 0.04f;

    /// <summary>How much the road leans into bends: 0 none, 1 usual. The tighter the bend the more it tips (up to <see cref="MaxBank"/>), with the inside lower.</summary>
    public float Banking { get; set; }

    /// <summary>The most a road is banked, in degrees.</summary>
    public float MaxBank { get; set; } = 8;

    /// <summary>How far above the ground, in metres, the road sits (so it never sinks into the terrain's triangles). Its outer fringe goes a little under the ground to hide its edge.</summary>
    public float Lift { get; set; } = 0.05f;

    /// <summary>Where the road's height comes from.</summary>
    public RoadHeight Height { get; set; } = RoadHeight.Ground;

    /// <summary>How far apart, in metres, the rows of the road are along it (smaller follows the ground more closely and costs more).</summary>
    public float Detail { get; set; } = 1;

    // ---------------------------------------------------------------- look

    public RoadSurface Surface { get; set; } = RoadSurface.Asphalt;

    /// <summary>Metres to blend into a connected road or junction. Zero keeps a sharp join.</summary>
    public float SurfaceFade { get; set; } = 7;
    /// <summary>Higher values give this road precedence when choosing the junction material.</summary>
    public int JunctionPriority { get; set; }

    /// <summary>Tints the surface (white leaves the preset's colour).</summary>
    public Vector4 Tint { get; set; } = Vector4.One;
    /// <summary>How much dry soil replaces grass and gravel and encroaches on the pavement.</summary>
    public float Dryness { get; set; }

    /// <summary>Paints the edge lines and lane lines, and the line between the two halves, on an asphalt or concrete road.</summary>
    public bool Markings { get; set; } = true;
    public Vector4 LineColor { get; set; } = new(0.94f, 0.94f, 0.9f, 1);
    public Vector4 CentreColor { get; set; } = new(0.9f, 0.7f, 0.13f, 1);

    /// <summary>Paints a stop line across the lane that enters a junction, where this road ends at one.</summary>
    public bool StopLines { get; set; } = true;

    /// <summary>How worn and dirty it is: 0 new, 1 old, patchy and faded.</summary>
    public float Wear { get; set; } = 0.35f;

    /// <summary>How tight the highlight is.</summary>
    public float Smoothness { get; set; } = 0.2f;

    // ---------------------------------------------------------------- the land

    /// <summary>How far beyond the shoulder, in metres, <see cref="Grade"/> may cut or fill to reach the natural ground.</summary>
    public float GradeMargin { get; set; } = 14;

    /// <summary>How steeply the banks of a cutting or an embankment slope away: metres of height for each metre out (0.6 is about 31 degrees).</summary>
    public float BankSlope { get; set; } = 0.6f;

    /// <summary>The steepest the road may climb for <see cref="SmoothPath"/>: 0.1 is a 10% grade (1 m up in 10).</summary>
    public float MaxGrade { get; set; } = 0.1f;

    /// <summary>The terrain paint layer laid under the road and its shoulders when it is graded (-1: leave the paint alone).</summary>
    public int PaintLayer { get; set; } = -1;

    // ---------------------------------------------------------------- the path, sampled

    /// <summary>One row of the road, in the world: its centre, its direction (level), how far along it is, and the bend (tan of the bank angle) at it.</summary>
    internal readonly record struct Row(Vector3 Centre, Vector3 Direction, float Distance, float Bank);

    [JsonIgnore, Hide] Row[] _rows = [];
    [JsonIgnore, Hide] Row[] _meshRows = [];
    [JsonIgnore, Hide] Vector3[] _fine = [];
    [JsonIgnore, Hide] float[] _fineAlong = [];
    [JsonIgnore, Hide] (float Start, float End) _trim;
    [JsonIgnore, Hide] int _revision;
    [JsonIgnore, Hide] Vector4 _box;                           // the box round the road in x and z (min x, min z, max x, max z), with the shoulders and a little more
    [JsonIgnore, Hide] Mesh[] _chunks = [];
    [JsonIgnore, Hide] Vector3 _anchor;
    [JsonIgnore, Hide] int _signature;
    // Consumers of PointAt must invalidate against the sampled path, not pending spline edits.
    internal int PreparedSignature { get { Prepare(); return _signature; } }
    [JsonIgnore, Hide] long _checkedAt;
    [JsonIgnore, Hide] float _length, _maxGradient;
    readonly RibbonField _field;

    public Road() => _field = new RibbonField(this);

    /// <summary>The cross-section's columns: fringe, outer shoulder, edge, half way, middle, half way, edge, outer shoulder, fringe.</summary>
    internal const int Columns = 9;
    const int MaxRows = 20_000;
    const int ChunkRows = 64;

    /// <summary>How far under the ground the fringe goes, in metres, and how much wider than the shoulder it is.</summary>
    internal const float FringeDepth = 0.1f, FringeWidth = 0.6f;

    IEnumerable<Terrain> Terrains() =>
        Entity?.Scene?.Active<Terrain>().Where(t => t.Enabled) ?? [];

    int Sign(Spline spline)
    {
        var h = new HashCode();
        h.Add(spline.Signature()); h.Add(Entity!.Transform.WorldMatrix());
        h.Add(Width); h.Add(Shoulder); h.Add(Crown); h.Add(Banking); h.Add(MaxBank); h.Add(Lift); h.Add(Height); h.Add(Detail);
        h.Add(RoadJunction.StateFor(this));                                              // a junction at one end trims the road
        h.Add(Bridges); h.Add(BridgeAbove); h.Add(PierSpacing); h.Add(DeckDepth); h.Add(ParapetHeight);
        if (Height == RoadHeight.Ground || Bridges)
            foreach (var terrain in Terrains()) { h.Add(terrain.Version); h.Add(terrain.Entity!.Transform.WorldMatrix()); }
        if (Height == RoadHeight.Spline && Bridges) h.Add(WaterState(Entity.Scene));
        return h.ToHashCode() | 1;
    }

    /// <summary>Builds the road if the spline, the settings or the ground it is on changed since last time (looked at ten times a second).</summary>
    void Prepare()
    {
        var now = Environment.TickCount64;
        if (_signature != 0 && now - _checkedAt < 100) return;
        _checkedAt = now;
        if (Entity?.Get<Spline>() is not { Enabled: true, Points.Count: >= 2 } spline) { _rows = []; _meshRows = []; _chunks = []; _spans = []; _structure = null; _deck = ([], []); _signature = 0; _length = _maxGradient = 0; _trim = default; return; }
        var signature = Sign(spline);
        if (signature == _signature) return;
        _signature = signature;
        Sample(spline);
        _spans = FindSpans(_rows, Height == RoadHeight.Spline);
        BuildMesh();
        BuildStructure();
        _revision++;
    }

    /// <summary>The path sampled finely (for placing rows by distance), then cut into rows an equal distance apart, in the world; and the stretch a junction leaves for the road cut the same way.</summary>
    void Sample(Spline spline)
    {
        var fine = Math.Max(64, spline.Spans * 48);
        _fine = new Vector3[fine + 1];
        _fineAlong = new float[fine + 1];
        for (var i = 0; i <= fine; i++)
        {
            _fine[i] = spline.Evaluate(i / (float)fine);
            _fineAlong[i] = i == 0 ? 0 : _fineAlong[i - 1] + Vector3.Distance(_fine[i - 1], _fine[i]);
        }
        _length = _fineAlong[fine];
        _rows = RowsBetween(0, _length);
        float gradient = 0;
        for (var i = 1; i < _rows.Length; i++)
            gradient = MathF.Max(gradient, MathF.Abs(_rows[i].Centre.Y - _rows[i - 1].Centre.Y) / MathF.Max(_rows[i].Distance - _rows[i - 1].Distance, 1e-4f));
        _maxGradient = gradient;
        var (lo, hi) = (new Vector2(float.MaxValue), new Vector2(float.MinValue));
        foreach (var row in _rows) { lo = Vector2.Min(lo, new Vector2(row.Centre.X, row.Centre.Z)); hi = Vector2.Max(hi, new Vector2(row.Centre.X, row.Centre.Z)); }
        var pad = MathF.Max(Width, 0.01f) / 2 + MathF.Max(Shoulder, 0) + FringeWidth + 1;
        _box = new Vector4(lo.X - pad, lo.Y - pad, hi.X + pad, hi.Y + pad);

        // Junctions at the ends take that much of the road away: the mesh is built only from where the junction's mouth is.
        _trim = RoadJunction.TrimsFor(this, out _first, out _last);
        _meshRows = _trim.Start > 0.01f || _trim.End > 0.01f
            ? (_length - _trim.Start - _trim.End > 0.5f ? RowsBetween(_trim.Start, _length - _trim.End) : [])
            : _rows;
        if (_meshRows.Length > 1 && _meshRows != _rows)
        {
            AlignMouth(_first, true, _trim.Start);
            AlignMouth(_last, false, _trim.End);
        }
    }

    // A junction is built from the endpoint tangent. On a curved or climbing
    // spline the row at the trim distance can miss that line by several metres.
    // Blend the rendered and graded approach onto the exact mouth.
    void AlignMouth(RoadJunction? junction, bool start, float trim)
    {
        if (junction == null || trim <= .01f || EndOf(start) is not { } end) return;
        var mouth = end.Point + end.Direction * trim;
        var level = junction.MainRoad;
        if (Height == RoadHeight.Spline && level?.Height == RoadHeight.Spline)
            mouth.Y = junction.SurfaceY + level.Lift - Lift;
        float run = Math.Min(Math.Max(Width * 1.5f, 5), (_length - _trim.Start - _trim.End) * .5f);
        for (int i = 0; i < _meshRows.Length; ++i)
        {
            int index = start ? i : _meshRows.Length - 1 - i;
            var row = _meshRows[index];
            float distance = MathF.Max(0, (start ? row.Distance : _length - row.Distance) - trim);
            if (distance >= run) break;
            float t = distance / run;
            float weight = 1 - t * t * (3 - 2 * t);
            var axis = start ? end.Direction : -end.Direction;
            var tangent = Vector3.Lerp(row.Direction, axis, weight);
            _meshRows[index] = row with
            {
                Centre = Vector3.Lerp(row.Centre, mouth + end.Direction * distance, weight),
                Direction = tangent.LengthSquared() > 1e-8f ? Vector3.Normalize(tangent) : axis
            };
        }
    }

    /// <summary>Rows an equal distance apart from distance <paramref name="from"/> to <paramref name="to"/> along the path (both rows exactly on the ends), with their directions and banks.</summary>
    Row[] RowsBetween(float from, float to)
    {
        var fine = _fine.Length - 1;
        var count = Math.Clamp((int)MathF.Ceiling((to - from) / MathF.Max(Detail, 0.1f)) + 1, 2, MaxRows);
        var centres = new Vector3[count];
        var distances = new float[count];
        var segment = 0;
        for (var i = 0; i < count; i++)
        {
            var d = from + (to - from) * i / (count - 1);
            while (segment < fine - 1 && _fineAlong[segment + 1] < d) segment++;
            var span = _fineAlong[segment + 1] - _fineAlong[segment];
            var u = span > 1e-6f ? Math.Clamp((d - _fineAlong[segment]) / span, 0, 1) : 0;
            centres[i] = Vector3.Lerp(_fine[segment], _fine[segment + 1], u);
            distances[i] = d;
        }
        var directions = new Vector3[count];
        var previous = -Vector3.UnitZ;
        for (var i = 0; i < count; i++)
        {
            var next = centres[Math.Min(i + 1, count - 1)] - centres[Math.Max(i - 1, 0)];
            next.Y = 0;
            directions[i] = previous = next.LengthSquared() > 1e-8f ? Vector3.Normalize(next) : previous;
        }
        // The bend at each row, and from it the bank: a tighter bend tips the road more, the inside lower. Averaged over a few rows so a wobble doesn't shake the road.
        var curvature = new float[count];
        for (var i = 1; i < count - 1; i++)
        {
            var span = distances[i + 1] - distances[i - 1];
            curvature[i] = span > 1e-4f ? Vector3.Cross(directions[i - 1], directions[i + 1]).Y / span : 0;
        }
        var maxBank = MathF.Tan(MathF.Max(MaxBank, 0) * MathF.PI / 180);
        var rows = new Row[count];
        for (var i = 0; i < count; i++)
        {
            float sum = 0; var n = 0;
            for (var k = Math.Max(0, i - 3); k <= Math.Min(count - 1, i + 3); k++) { sum += curvature[k]; n++; }
            var bank = Banking <= 0 ? 0 : Math.Clamp(sum / n * 400 * Banking * MathF.PI / 180, -maxBank, maxBank);
            rows[i] = new Row(centres[i], directions[i], distances[i], bank);
        }
        return rows;
    }

    /// <summary>The height, above the road's centre line, of the road's surface at a distance across it (positive to the right): the crown in the middle, and the bank.</summary>
    float SurfaceOffset(float across, float bank, float along)
    {
        var half = MathF.Max(Width, 0.01f) / 2;
        var crown = MathF.Abs(across) < half ? Crown * (1 - across * across / (half * half)) : 0;
        // Ease the crossfall to the flat junction mouth, including the grading pass.
        float run = MathF.Max(Width * .75f, 1);
        float f = 1;
        if (_trim.Start > 0) f = MathF.Min(f, (along - _trim.Start) / run);
        if (_trim.End > 0) f = MathF.Min(f, (_length - _trim.End - along) / run);
        f = Math.Clamp(f, 0, 1);
        return (crown + across * bank) * (f * f * (3 - 2 * f));
    }

    void BuildMesh()
    {
        var terrains = Height == RoadHeight.Ground ? Terrains().ToArray() : [];
        float? Ground(float x, float z)
        {
            foreach (var terrain in terrains)
                if (terrain.TryGround(new Vector3(x, 0, z), out var height, out _, withNormal: false)) return height;
            return null;
        }
        var half = MathF.Max(Width, 0.01f) / 2;
        float[] offsets = [-(half + Shoulder + FringeWidth), -(half + Shoulder), -half, -half / 2, 0, half / 2, half, half + Shoulder, half + Shoulder + FringeWidth];
        _anchor = Entity!.Transform.WorldPosition();
        var rows = _meshRows;
        var count = rows.Length;
        if (count < 2) { _chunks = []; return; }
        var positions = new Vector3[count * Columns];
        var uvs = new Vector2[count * Columns];
        for (var r = 0; r < count; r++)
        {
            var row = rows[r];
            var right = Vector3.Normalize(Vector3.Cross(row.Direction, Vector3.UnitY));
            for (var c = 0; c < Columns; c++)
            {
                var across = offsets[c];
                var world = row.Centre + right * across;
                var ground = Ground(world.X, world.Z);
                var y = (ground ?? row.Centre.Y) + Lift;
                if (Height == RoadHeight.Spline) y = row.Centre.Y + Lift;
                // Level across on a spline-height road; draped on the ground it follows it, and the crown and bank come on top either way.
                y += SurfaceOffset(Math.Clamp(across, -(half + Shoulder), half + Shoulder), row.Bank, row.Distance);
                if (c == 0 || c == Columns - 1) y -= FringeDepth;
                positions[r * Columns + c] = new Vector3(world.X, y, world.Z) - _anchor;
                uvs[r * Columns + c] = new Vector2(across, row.Distance);
            }
        }
        // Normals from the shape itself (which way the surface faces between neighbouring points).
        var normals = new Vector3[positions.Length];
        for (var r = 0; r < count; r++)
            for (var c = 0; c < Columns; c++)
            {
                var du = positions[r * Columns + Math.Min(c + 1, Columns - 1)] - positions[r * Columns + Math.Max(c - 1, 0)];
                var dv = positions[Math.Min(r + 1, count - 1) * Columns + c] - positions[Math.Max(r - 1, 0) * Columns + c];
                var n = Vector3.Cross(du, dv);
                normals[r * Columns + c] = n.LengthSquared() > 1e-10f ? Vector3.Normalize(n) : Vector3.UnitY;
            }

        var chunks = new List<Mesh>();
        for (var first = 0; first < count - 1; first += ChunkRows)
        {
            var last = Math.Min(first + ChunkRows, count - 1);
            var rowsHere = last - first + 1;
            var p = positions.AsSpan(first * Columns, rowsHere * Columns).ToArray();
            var n = normals.AsSpan(first * Columns, rowsHere * Columns).ToArray();
            var uv = uvs.AsSpan(first * Columns, rowsHere * Columns).ToArray();
            var indices = new uint[(rowsHere - 1) * (Columns - 1) * 6];
            var k = 0;
            for (var r = 0; r < rowsHere - 1; r++)
                for (var c = 0; c < Columns - 1; c++)
                {
                    uint a = (uint)(r * Columns + c), b = a + 1, d = a + Columns, e = d + 1;
                    indices[k++] = a; indices[k++] = b; indices[k++] = d;
                    indices[k++] = b; indices[k++] = e; indices[k++] = d;
                }
            chunks.Add(new Mesh($"Road {first}", p, n, indices, uv));
        }
        _chunks = [.. chunks];
    }

    // ---------------------------------------------------------------- what scripts and the Inspector read

    /// <summary>How long the road is, in metres, and the steepest gradient on it (rise over run: 0.1 is 10%).</summary>
    [JsonIgnore, Hide] public float Length { get { Prepare(); return _length; } }
    [JsonIgnore, Hide] public float MaxGradient { get { Prepare(); return _maxGradient; } }

    [JsonIgnore, Hide] public int RowCount { get { Prepare(); return _rows.Length; } }
    [JsonIgnore, Hide] public int ChunkCount { get { Prepare(); return _chunks.Length; } }
    [JsonIgnore, Hide] public int Triangles { get { Prepare(); return _chunks.Sum(c => c.TriangleCount); } }
    [JsonIgnore, Hide] public int DrawnChunks => _field.DrawnLast;

    /// <summary>Makes the road again at once.</summary>
    public void Rebuild() => _signature = 0;

    /// <summary>Counts how many times the road has been built: things made from it (props) know to follow when it changes.</summary>
    internal int Revision { get { Prepare(); return _revision; } }

    /// <summary>How much of each end a junction takes: the distance from the road's end to where its mesh begins (0 where there is no junction).</summary>
    internal (float Start, float End) Trims { get { Prepare(); return _trim; } }

    /// <summary>The full width the road is built to, in metres: carriageway and both shoulders.</summary>
    [JsonIgnore, Hide] public float TotalWidth => Width + Shoulder * 2;

    // ---------------------------------------------------------------- asking about the road

    /// <summary>Where a world point is relative to the road (the nearest place along it), or null when the road has no length or the point is past its ends.</summary>
    public RoadPosition? Locate(Vector3 world)
    {
        Prepare();
        if (_rows.Length < 2) return null;
        var best = float.MaxValue;
        var (row, along, bestU) = (0, 0f, 0f);
        for (var i = 0; i < _rows.Length - 1; i++)
        {
            var a = _rows[i].Centre; var b = _rows[i + 1].Centre;
            float abx = b.X - a.X, abz = b.Z - a.Z, apx = world.X - a.X, apz = world.Z - a.Z;
            var length2 = abx * abx + abz * abz;
            var u = length2 > 1e-10f ? (apx * abx + apz * abz) / length2 : 0;
            var clamped = Math.Clamp(u, 0, 1);
            float dx = apx - abx * clamped, dz = apz - abz * clamped;
            var d2 = dx * dx + dz * dz;
            if (d2 >= best) continue;
            (best, row, along, bestU) = (d2, i, clamped, u);
        }
        if (best == float.MaxValue || (row == 0 && bestU < 0) || (row == _rows.Length - 2 && bestU > 1)) return null;
        var (r0, r1) = (_rows[row], _rows[row + 1]);
        var centre = Vector3.Lerp(r0.Centre, r1.Centre, along);
        var direction = Vector3.Normalize(Vector3.Lerp(r0.Direction, r1.Direction, along));
        var right = Vector3.Normalize(Vector3.Cross(direction, Vector3.UnitY));
        var lateral = Vector3.Dot(new Vector3(world.X - centre.X, 0, world.Z - centre.Z), right);
        var rise = (r1.Centre.Y - r0.Centre.Y) / MathF.Max(r1.Distance - r0.Distance, 1e-4f);
        return new RoadPosition(r0.Distance + (r1.Distance - r0.Distance) * along, lateral, Width, centre, direction, rise);
    }

    /// <summary>Whether a world point is on the carriageway (or, with <paramref name="includeShoulder"/>, anywhere on the road).</summary>
    public bool Contains(Vector3 world, bool includeShoulder = false)
    {
        Prepare();
        // Most roads are nowhere near most points: one box test saves searching the road's rows.
        if (_rows.Length < 2 || world.X < _box.X || world.X > _box.Z || world.Z < _box.Y || world.Z > _box.W) return false;
        return Locate(world) is { } p && MathF.Abs(p.Lateral) <= Width / 2 + (includeShoulder ? Shoulder : 0);
    }

    /// <summary>Whether a point is over the road or its shoulders, or within <paramref name="spare"/> metres of them (not counting what a junction takes of its ends).</summary>
    internal bool Covers(Vector3 world, float spare)
    {
        Prepare();
        var reach = Width / 2 + Shoulder + spare;
        if (_rows.Length < 2 || world.X < _box.X - spare || world.X > _box.Z + spare || world.Z < _box.Y - spare || world.Z > _box.W + spare) return false;
        return Locate(world) is { } p && MathF.Abs(p.Lateral) <= reach && p.Distance > _trim.Start && p.Distance < _length - _trim.End;
    }

    /// <summary>The point on the road's centre line a distance along it (clamped to the road), and which way it runs there.</summary>
    public (Vector3 Point, Vector3 Direction) PointAt(float distance)
    {
        Prepare();
        if (_rows.Length < 2) return (Entity?.Transform.WorldPosition() ?? Vector3.Zero, -Vector3.UnitZ);
        distance = Math.Clamp(distance, 0, _length);
        var lo = 0; var hi = _rows.Length - 1;
        while (hi - lo > 1) { var mid = (lo + hi) / 2; if (_rows[mid].Distance <= distance) lo = mid; else hi = mid; }
        var span = _rows[hi].Distance - _rows[lo].Distance;
        var u = span > 1e-6f ? (distance - _rows[lo].Distance) / span : 0;
        return (Vector3.Lerp(_rows[lo].Centre, _rows[hi].Centre, u), Vector3.Normalize(Vector3.Lerp(_rows[lo].Direction, _rows[hi].Direction, u)));
    }

    /// <summary>The first enabled road in the scene whose carriageway is under a point, or null.</summary>
    public static Road? At(Scene scene, Vector3 world, bool includeShoulder = false) =>
        scene.Active<Road>().FirstOrDefault(r => r.Enabled && r.Contains(world, includeShoulder));

    // ---------------------------------------------------------------- fitting it to the land

    /// <summary>Moves each point of the path onto the ground under it (plus <paramref name="offset"/>). Returns how many points moved.</summary>
    public int SettleOnTerrain(float offset = 0)
    {
        if (Entity?.Get<Spline>() is not { } spline) return 0;
        var terrains = Terrains().ToArray();
        var moved = 0;
        for (var i = 0; i < spline.Points.Count; i++)
        {
            var world = spline.WorldPoint(i);
            var ground = terrains.Where(t => t.Contains(world)).Select(t => (float?)t.HeightAt(world)).FirstOrDefault();
            if (ground is null) continue;
            var y = ground.Value + offset;
            if (MathF.Abs(y - world.Y) < 1e-4f) continue;
            spline.SetWorldPoint(i, new Vector3(world.X, y, world.Z));
            moved++;
        }
        Rebuild();
        return moved;
    }

    /// <summary>
    /// Eases the path's heights so no stretch climbs more than <see cref="MaxGrade"/>, and smooths out bumps: <paramref name="passes"/> rounds of averaging each point with its neighbours (the ends
    /// stay put), then each point is kept within the grade of its neighbours. Returns how many points moved. The road should then be <see cref="Grade"/>d to the new path.
    /// </summary>
    public int SmoothPath(int passes = 3)
    {
        if (Entity?.Get<Spline>() is not { } spline || spline.Points.Count < 3) return 0;
        var n = spline.Points.Count;
        var world = Enumerable.Range(0, n).Select(spline.WorldPoint).ToArray();
        var y = world.Select(p => p.Y).ToArray();
        for (var pass = 0; pass < passes; pass++)
        {
            var next = (float[])y.Clone();
            for (var i = 1; i < n - 1; i++) next[i] = y[i - 1] * 0.25f + y[i] * 0.5f + y[i + 1] * 0.25f;
            y = next;
        }
        float Run(int a, int b) => MathF.Max(MathF.Sqrt((world[a].X - world[b].X) * (world[a].X - world[b].X) + (world[a].Z - world[b].Z) * (world[a].Z - world[b].Z)), 1e-3f);
        // The ends stay where they are; each point in between is kept within the grade of its neighbours, from the start and then from the end, a few rounds so the two settle together.
        // (If the ends are too far apart in height for the grade over their distance, the stretches between them can't all meet it.)
        for (var round = 0; round < 6; round++)
        {
            for (var i = 1; i < n - 1; i++) y[i] = Math.Clamp(y[i], y[i - 1] - MaxGrade * Run(i, i - 1), y[i - 1] + MaxGrade * Run(i, i - 1));
            for (var i = n - 2; i >= 1; i--) y[i] = Math.Clamp(y[i], y[i + 1] - MaxGrade * Run(i, i + 1), y[i + 1] + MaxGrade * Run(i, i + 1));
        }
        var moved = 0;
        for (var i = 0; i < n; i++)
        {
            if (MathF.Abs(y[i] - world[i].Y) < 1e-4f) continue;
            spline.SetWorldPoint(i, new Vector3(world[i].X, y[i], world[i].Z));
            moved++;
        }
        Rebuild();
        return moved;
    }

    /// <summary>
    /// Beds a newly placed road into a terrain so the ground never comes up through it: its path is eased, it takes its own heights from then on, and the terrain is cut and
    /// filled to it. With <paramref name="subtle"/> only the ground right beside it is touched (short, steep sides) instead of the road's usual banks.
    /// </summary>
    public int Seat(Terrain terrain, bool subtle)
    {
        SettleOnTerrain();
        SpanGaps();
        SmoothPath(2);
        Height = RoadHeight.Spline;
        LiftOverWater();
        var (margin, slope) = (GradeMargin, BankSlope);
        if (subtle) (GradeMargin, BankSlope) = (MathF.Max(terrain.CellSize.X, terrain.CellSize.Y) * 3, MathF.Max(BankSlope, 1.2f));
        var changed = Grade(terrain);
        (GradeMargin, BankSlope) = (margin, slope);
        return changed;
    }

    /// <summary>
    /// Cuts and fills a terrain to meet the road, using the spline's own heights (set <see cref="Height"/> to Spline afterwards): under the carriageway and shoulders the ground is made level
    /// with the road's surface (a little under it), and out to <see cref="GradeMargin"/> beyond, a cutting or an embankment slopes away at <see cref="BankSlope"/> until it meets the natural ground.
    /// With <see cref="PaintLayer"/> set, that layer is painted under the road. Returns how many grid points changed.
    /// </summary>
    public int Grade(Terrain terrain)
    {
        // The road is read at its spline heights whatever the mode.
        var mode = Height;
        Height = RoadHeight.Spline;
        Rebuild();
        Prepare();
        Height = mode;
        if (_meshRows.Length < 2 || terrain.Entity is null) { Rebuild(); return 0; }
        var rows = _meshRows;
        // Where the road is carried on a bridge the ground is left as it was (only cut where it stands above the deck).
        var spans = FindSpans(_rows, true);
        var terrainWorld = terrain.Entity.Transform.WorldMatrix();
        if (!Matrix4x4.Invert(terrainWorld, out var terrainInverse)) { Rebuild(); return 0; }
        var half = MathF.Max(Width, 0.01f) / 2 + Shoulder;
        var reach = half + MathF.Max(GradeMargin, 0);
        var (min, max) = (new Vector3(float.MaxValue), new Vector3(float.MinValue));
        foreach (var row in rows) (min, max) = (Vector3.Min(min, row.Centre), Vector3.Max(max, row.Centre));
        var lo = Vector3.Transform(new Vector3(min.X - reach, min.Y, min.Z - reach), terrainInverse);
        var hi = Vector3.Transform(new Vector3(max.X + reach, max.Y, max.Z + reach), terrainInverse);
        var res = terrain.Resolution;
        int x0 = Math.Clamp((int)MathF.Floor((MathF.Min(lo.X, hi.X) / terrain.Size.X + 0.5f) * (res - 1)) - 1, 0, res - 1);
        int x1 = Math.Clamp((int)MathF.Ceiling((MathF.Max(lo.X, hi.X) / terrain.Size.X + 0.5f) * (res - 1)) + 1, 0, res - 1);
        int z0 = Math.Clamp((int)MathF.Floor((MathF.Min(lo.Z, hi.Z) / terrain.Size.Z + 0.5f) * (res - 1)) - 1, 0, res - 1);
        int z1 = Math.Clamp((int)MathF.Ceiling((MathF.Max(lo.Z, hi.Z) / terrain.Size.Z + 0.5f) * (res - 1)) + 1, 0, res - 1);

        // Past the shoulder, as far as a triangle of the ground can reach back under the road, no point may stand above the road's edge: otherwise the ground comes up through it.
        var apron = FringeWidth + MathF.Max(terrain.CellSize.X, terrain.CellSize.Y) * 1.45f;
        // A river the road crosses keeps its bed: filling it to the road's height would dam it. There the road stands over it as a deck.
        var rivers = Entity?.Scene?.Active<River>().Where(river => river.Enabled).ToArray() ?? [];
        var flowing = FlowingWater.In(Entity?.Scene).Waters;
        // The ground under another road is that road's: this one's banks (beyond its own surface) must not bury it or dig it out.
        var others = Entity?.Scene?.Active<Road>().Where(r => r != this && r.Enabled && r.Height == RoadHeight.Spline).ToArray() ?? [];
        var spare = MathF.Max(terrain.CellSize.X, terrain.CellSize.Y);
        var changed = 0;
        for (var gz = z0; gz <= z1; gz++)
            for (var gx = x0; gx <= x1; gx++)
            {
                var local = new Vector3((gx / (float)(res - 1) - 0.5f) * terrain.Size.X, 0, (gz / (float)(res - 1) - 0.5f) * terrain.Size.Z);
                var world = Vector3.Transform(local, terrainWorld);
                if (!Nearest(rows, world, out var row, out var along, out var lateral) || MathF.Abs(lateral) > reach) continue;
                var (r0, r1) = (rows[row], rows[row + 1]);
                var centreY = r0.Centre.Y + (r1.Centre.Y - r0.Centre.Y) * along;
                var bank = r0.Bank + (r1.Bank - r0.Bank) * along;
                var distanceAlong = r0.Distance + (r1.Distance - r0.Distance) * along;
                var distance = MathF.Abs(lateral);
                var current = terrain.HeightAt(new Vector3(world.X, 0, world.Z));
                float target;
                if (distance <= half) target = centreY + SurfaceOffset(lateral, bank, distanceAlong);
                else
                {
                    var beyond = distance - half;
                    var surface = centreY + SurfaceOffset(MathF.Sign(lateral) * half, bank, distanceAlong);
                    target = current > surface ? MathF.Min(current, surface + beyond * BankSlope) : MathF.Max(current, surface - beyond * BankSlope);
                    if (beyond <= apron) target = MathF.Min(target, surface);
                }
                if (MathF.Abs(target - current) < 1e-4f) continue;
                if (distance > half && others.Any(other => other.Covers(world, spare))) continue;
                if (target > current && (rivers.Any(river => river.Contains(new Vector3(world.X, current, world.Z))) || FlowingWater.Covers(flowing, world))) continue;
                if (spans.Length > 0 && target > current)
                {
                    var here = r0.Distance + (r1.Distance - r0.Distance) * along;
                    if (spans.Any(s => s.Covers(here))) continue;
                }
                var targetLocal = Vector3.Transform(new Vector3(world.X, target, world.Z), terrainInverse).Y;
                terrain.SetHeightAtGrid(gx, gz, MathF.Max(targetLocal, 0));
                changed++;
            }
        if (changed > 0) terrain.Refresh();

        if (PaintLayer >= 0 && PaintLayer < terrain.Data.LayerCount)
        {
            var radius = MathF.Max(half, 0.5f);
            var step = MathF.Max(radius * 0.5f, 1f);
            for (var d = 0f; d <= _length + step; d += step)
            {
                if (spans.Any(s => s.Covers(d))) continue;
                var (point, _) = PointAt(MathF.Min(d, _length));
                terrain.Brush(TerrainTool.Paint, point, radius, 1, 0.6f, 1, PaintLayer);
            }
        }
        Rebuild();
        return changed;
    }

    static bool Nearest(Row[] rows, Vector3 world, out int row, out float along, out float lateral)
    {
        (row, along, lateral) = (0, 0, 0);
        var best = float.MaxValue;
        var bestU = 0f;
        for (var i = 0; i < rows.Length - 1; i++)
        {
            var a = rows[i].Centre; var b = rows[i + 1].Centre;
            float abx = b.X - a.X, abz = b.Z - a.Z, apx = world.X - a.X, apz = world.Z - a.Z;
            var length2 = abx * abx + abz * abz;
            var u = length2 > 1e-10f ? (apx * abx + apz * abz) / length2 : 0;
            var clamped = Math.Clamp(u, 0, 1);
            float dx = apx - abx * clamped, dz = apz - abz * clamped;
            var d2 = dx * dx + dz * dz;
            if (d2 >= best) continue;
            (best, row, along, bestU) = (d2, i, clamped, u);
        }
        if (best == float.MaxValue || (row == 0 && bestU < 0) || (row == rows.Length - 2 && bestU > 1)) return false;
        var direction = Vector3.Normalize(Vector3.Lerp(rows[row].Direction, rows[row + 1].Direction, along));
        var right = Vector3.Normalize(Vector3.Cross(direction, Vector3.UnitY));
        var centre = Vector3.Lerp(rows[row].Centre, rows[row + 1].Centre, along);
        lateral = Vector3.Dot(new Vector3(world.X - centre.X, 0, world.Z - centre.Z), right);
        return true;
    }

    // ---------------------------------------------------------------- the ends, for junctions

    [JsonIgnore, Hide] int _endsSignature;
    [JsonIgnore, Hide] (Vector3 Point, Vector3 Direction, float Y) _startEnd, _finishEnd;

    /// <summary>
    /// One end of the road as the path itself has it (not its mesh, which a junction trims): where it is, which way the road runs from it (level, a unit vector, into the road) and how high it is.
    /// Null when the road has no path.
    /// </summary>
    internal (Vector3 Point, Vector3 Direction)? EndOf(bool atStart)
    {
        if (Entity?.Get<Spline>() is not { Enabled: true, Points.Count: >= 2 } spline) return null;
        var signature = HashCode.Combine(spline.Signature(), Entity.Transform.WorldMatrix());
        if (signature != _endsSignature)
        {
            _endsSignature = signature;
            // The way the road leaves its end is the way to the next control point that is not on top of it (that is exactly the tangent of the curve at its end; sampling the curve a
            // little way along would be wrong if two control points sat on each other, which makes it overshoot backwards).
            (Vector3, Vector3, float) End(bool start)
            {
                var count = spline.Points.Count;
                var p = spline.WorldPoint(start ? 0 : count - 1);
                var d = Vector3.Zero;
                for (var i = 1; i < count; i++)
                {
                    var next = spline.WorldPoint(start ? i : count - 1 - i);
                    d = new Vector3(next.X - p.X, 0, next.Z - p.Z);
                    if (d.Length() >= 0.5f) break;
                }
                return (p, d.LengthSquared() > 1e-8f ? Vector3.Normalize(d) : -Vector3.UnitZ, p.Y);
            }
            _startEnd = End(true);
            _finishEnd = End(false);
        }
        var e = atStart ? _startEnd : _finishEnd;
        return (e.Point, e.Direction);
    }

    // ---------------------------------------------------------------- cutting a road in two

    /// <summary>
    /// The path's control points (in the object's own space) of the two roads that cutting at <paramref name="distance"/> along it would make: the first from the start to the cut, the second from
    /// the cut to the end, both with a control point on the cut. Null when the cut is at (or too near) an end.
    /// </summary>
    public (List<Vector3> First, List<Vector3> Second)? SplitPoints(float distance)
    {
        if (Entity?.Get<Spline>() is not { Points.Count: >= 2 } spline || Closed(spline)) return null;
        var length = spline.Length();
        if (distance < 1 || distance > length - 1) return null;
        var t = distance / length;
        // Find t that is a distance along (the spline's parameter is not proportional to distance).
        float lo = 0, hi = 1;
        for (var i = 0; i < 24; i++)
        {
            var mid = (lo + hi) / 2;
            var d = DistanceTo(spline, mid);
            if (d < distance) lo = mid; else hi = mid;
        }
        t = (lo + hi) / 2;
        var points = spline.Points.ToList();
        // At (or very near) a control point the cut uses it; elsewhere a control point is added on the curve.
        var cut = spline.EvaluateLocal(t);
        var nearest = Enumerable.Range(1, Math.Max(points.Count - 2, 0)).Select(i => (Index: i, Distance: Vector3.Distance(points[i], cut))).OrderBy(c => c.Distance).FirstOrDefault();
        int index;
        if (nearest.Index > 0 && nearest.Distance < 1f) index = nearest.Index;
        else index = new Spline { Points = points, Closed = false }.InsertAt(t);
        return (points.Take(index + 1).ToList(), points.Skip(index).ToList());
    }

    static bool Closed(Spline s) => s.Closed;

    static float DistanceTo(Spline spline, float t)
    {
        const int steps = 96;
        var (length, before) = (0f, spline.Evaluate(0));
        var n = Math.Max(2, (int)(steps * t) + 2);
        for (var i = 1; i <= n; i++) { var p = spline.Evaluate(t * i / n); length += Vector3.Distance(before, p); before = p; }
        return length;
    }

    /// <summary>
    /// Cuts the road in two at <paramref name="distance"/> along it: this one keeps the first part, and a new object next to it (named "<c>name</c> 2", with the same settings) takes the rest.
    /// Returns the new road, or null when the cut is at an end. The curve changes a little near the cut (a control point is added there).
    /// </summary>
    public Road? Split(float distance)
    {
        if (SplitPoints(distance) is not var (first, second) || Entity?.Get<Spline>() is not { } spline || Entity.Scene is not { } scene) return null;
        var entity = new Entity { Name = Entity.Name + " 2" };
        entity.Transform.Position = Entity.Transform.Position;
        entity.Transform.Rotation = Entity.Transform.Rotation;
        entity.Transform.Scale = Entity.Transform.Scale;
        entity.Add(new Spline { Points = second });
        var road = new Road();
        CopySettingsTo(road);
        entity.Add(road);
        scene.Attach(entity, Entity.Parent);
        spline.Points = first;
        Rebuild();
        return road;
    }

    /// <summary>Copies every setting (not the path) to another road.</summary>
    public void CopySettingsTo(Road other)
    {
        (other.Width, other.Shoulder, other.Lanes, other.CentreLine, other.Crown, other.Banking, other.MaxBank, other.Lift, other.Height, other.Detail) =
            (Width, Shoulder, Lanes, CentreLine, Crown, Banking, MaxBank, Lift, Height, Detail);
        (other.SurfaceFade, other.JunctionPriority) = (SurfaceFade, JunctionPriority);
        other.Dryness = Dryness;
        (other.Surface, other.Tint, other.Markings, other.LineColor, other.CentreColor, other.StopLines, other.Wear, other.Smoothness) =
            (Surface, Tint, Markings, LineColor, CentreColor, StopLines, Wear, Smoothness);
        (other.GradeMargin, other.BankSlope, other.MaxGrade, other.PaintLayer) = (GradeMargin, BankSlope, MaxGrade, PaintLayer);
        (other.Bridges, other.BridgeAbove, other.PierSpacing, other.DeckDepth, other.ParapetHeight, other.BridgeColor) = (Bridges, BridgeAbove, PierSpacing, DeckDepth, ParapetHeight, BridgeColor);
    }

    // ---------------------------------------------------------------- drawing

    /// <inheritdoc/>
    public IReadOnlyList<InstanceLayer> InstanceLayers()
    {
        Prepare();
        var surface = new InstanceLayer(new ShaderLayer { Shader = "Road", Properties = ApproachProperties() }, false, true, _field, 0);
        return StructureLayer() is { } structure ? [surface, structure] : [surface];
    }

    /// <summary>The Road shader's settings for this road (or, for a junction between roads like it, with the markings off and the junction look on).</summary>
    internal Dictionary<string, float[]> LayerProperties(bool junction) => new()
    {
        ["Surface"] = [(float)Surface], ["Width"] = [MathF.Max(Width, 0.01f)], ["Shoulder"] = [MathF.Max(Shoulder, 0)], ["Lanes"] = [Math.Max(Lanes, 1)],
        ["CentreStyle"] = [(float)CentreLine], ["Markings"] = [Markings && !junction ? 1f : 0f], ["Wear"] = [Wear], ["Smoothness"] = [Smoothness],
        ["Junction"] = [junction ? 1f : 0f],
        ["StopStart"] = [!junction && StopLines && _trim.Start > 0.01f && _first?.Stops(this, true) != false ? _trim.Start + 0.9f : -1f], ["StopEnd"] = [!junction && StopLines && _trim.End > 0.01f && _last?.Stops(this, false) != false ? _length - _trim.End - 0.9f : -1f],
        ["Dryness"] = [Math.Clamp(Dryness, 0, 1)],
        ["Tint"] = [Tint.X, Tint.Y, Tint.Z, Tint.W], ["LineColor"] = [LineColor.X, LineColor.Y, LineColor.Z, LineColor.W], ["CentreColor"] = [CentreColor.X, CentreColor.Y, CentreColor.Z, CentreColor.W],
    };

    (Mesh Mesh, Vector3 Min, Vector3 Max)[] IRibbon.Pieces()
    {
        Prepare();
        return [.. _chunks.Select(m => (m, m.Bounds.Min - new Vector3(0.1f), m.Bounds.Max + new Vector3(0.1f)))];
    }

    /// <summary>The mesh is built in the world, relative to where the object is: it is drawn from there.</summary>
    Matrix4x4 IRibbon.World => Matrix4x4.CreateTranslation(_anchor);
}
