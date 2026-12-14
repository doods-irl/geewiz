using System.Numerics;
using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>What the junction is: a crossing where the roads meet in a rounded patch, or a roundabout with a ring round a central island.</summary>
public enum RoadJunctionStyle { Junction, Roundabout }

/// <summary>
/// A junction: where three or more roads end at the same place. It finds the roads whose ends are within <see cref="Reach"/> of it (its arms), works out where their edges cross and rounds each
/// corner with a kerb of <see cref="Radius"/>, builds the surface that fills the middle (asphalt or whatever the arms are, with their shoulders carried round the corners and no lane lines), and
/// tells each arm road to stop where the junction begins (the road draws a stop line there). Roads need not end exactly at the junction's middle, but should run straight for a few metres into it.
/// Two roads meeting end to end need no junction, and a T is the through road cut in two (see <see cref="Road.Split"/>) plus the side road. The junction can grade the terrain under it like a road does.
/// </summary>
public sealed class RoadJunction : Component, IInstanceLayers, IRibbon
{
    /// <summary>A junction (roads meet in a rounded patch: three or more) or a roundabout (a ring round a kerbed island: two or more).</summary>
    public RoadJunctionStyle Style { get; set; }

    /// <summary>Leave the straight-through pair unmarked and stop only side approaches.</summary>
    public bool ThroughTraffic { get; set; }

    int _main, _opposite = -1;
    [JsonIgnore, Hide] public Road? MainRoad { get { Prepare(); return _arms.Count == 0 ? null : _arms[_main].Road; } }

    internal bool Stops(Road road, bool start)
    {
        if (!ThroughTraffic || Style == RoadJunctionStyle.Roundabout || _opposite < 0) return true;
        bool Matches(Arm a) => a.Road == road && a.AtStart == start;
        return !Matches(_arms[_main]) && !Matches(_arms[_opposite]);
    }

    // Prefer an artist's priority, then the widest road, then the best aligned pair.
    // Resolve ties independently of spline direction or angular sorting.
    static (int Main, int Opposite) ChooseMain(List<Arm> arms)
    {
        int main = 0, opposite = -1;
        (int, float, float, int, Guid) best = default;
        for (int i = 0; i < arms.Count; ++i)
        {
            var a = arms[i];
            float alignment = 0;
            int partner = -1;
            for (int j = 0; j < arms.Count; ++j)
            {
                float dot = -Vector3.Dot(a.Direction, arms[j].Direction);
                if (dot > alignment) (alignment, partner) = (dot, j);
            }
            var score = (a.Road.JunctionPriority, a.HalfWidth, alignment, -(int)a.Road.Surface, a.Road.Entity!.Id);
            if (i > 0 && score.CompareTo(best) <= 0) continue;
            (main, opposite, best) = (i, alignment >= .8660254f ? partner : -1, score);
        }
        return (main, opposite);
    }

    /// <summary>How near, in metres, the end of a road must be to this object to be one of its arms.</summary>
    public float Reach { get; set; } = 8;

    // ---- roundabouts

    /// <summary>A roundabout's central island: its radius in metres, to the kerb (the ring starts there).</summary>
    public float IslandRadius { get; set; } = 9;

    /// <summary>A roundabout's ring: how wide, in metres, the roadway round the island is.</summary>
    public float RingWidth { get; set; } = 7;

    /// <summary>How big the flare is, in metres, where each road meets the ring (the corner is rounded off like a junction's kerb).</summary>
    public float FlareRadius { get; set; } = 6;

    /// <summary>How high the island's kerb stands above the road, in metres.</summary>
    public float KerbHeight { get; set; } = 0.15f;

    /// <summary>The radius of the kerb round each corner, in metres (bigger lets turning vehicles sweep wider).</summary>
    public float Radius { get; set; } = 6;

    /// <summary>How far beyond the junction's edge, in metres, grading may cut or fill to reach the natural ground.</summary>
    public float GradeMargin { get; set; } = 14;

    /// <summary>How steeply the banks round a graded junction slope away: metres of height for each metre out.</summary>
    public float BankSlope { get; set; } = 0.6f;

    /// <summary>The terrain paint layer laid under the junction when it is graded (-1: leave the paint alone).</summary>
    public int PaintLayer { get; set; } = -1;

    // ---------------------------------------------------------------- arms

    /// <summary>One road end that meets the junction: the road, which end, where it is, the way the road runs from it (level), and how wide it is.</summary>
    public readonly record struct Arm(Road Road, bool AtStart, Vector3 Point, Vector3 Direction, float HalfWidth, float Shoulder, float Y)
    {
        /// <summary>To the right of the arm's direction (looking out from the junction).</summary>
        public Vector3 Right => new(-Direction.Z, 0, Direction.X);
    }

    [JsonIgnore, Hide] List<Arm> _arms = [];
    [JsonIgnore, Hide] Dictionary<(Road, bool), float> _trims = [];
    [JsonIgnore, Hide] Mesh? _mesh;
    [JsonIgnore, Hide] Vector3 _anchor;
    [JsonIgnore, Hide] Vector3[] _outline = [];
    [JsonIgnore, Hide] bool[] _mouthAfter = [];
    [JsonIgnore, Hide] float _surfaceY;
    [JsonIgnore, Hide] Vector3 _ringCentre;
    [JsonIgnore, Hide] float _rIn, _rOut;
    [JsonIgnore, Hide] int _signature, _layoutSignature;
    [JsonIgnore, Hide] long _checkedAt;
    readonly RibbonField _field;

    public RoadJunction() => _field = new RibbonField(this);

    /// <summary>The roads that meet here, in the order they leave it (a quarter turn at a time).</summary>
    [JsonIgnore, Hide] public IReadOnlyList<Arm> Arms { get { Prepare(); return _arms; } }

    /// <summary>The outline of the junction's asphalt, in the world, going round it (the mouths where roads join are straight edges across the arms).</summary>
    [JsonIgnore, Hide] public IReadOnlyList<Vector3> Outline { get { Prepare(); return _outline; } }

    [JsonIgnore, Hide] public int Triangles { get { Prepare(); return _mesh?.TriangleCount ?? 0; } }
    [JsonIgnore, Hide] public bool WasDrawn => _field.DrawnLast > 0;

    /// <summary>Whether a junction is built (it needs three arms).</summary>
    [JsonIgnore, Hide] public bool IsBuilt { get { Prepare(); return _mesh is not null; } }

    /// <summary>The level the junction's surface sits at, in the world (the arms' mean height; a draped junction follows the ground instead).</summary>
    [JsonIgnore, Hide] public float SurfaceY { get { Prepare(); return _surfaceY; } }

    /// <summary>Builds the layout again at once.</summary>
    public void Rebuild() => _signature = 0;

    // ---------------------------------------------------------------- the scene's junctions

    static IEnumerable<RoadJunction> In(Scene? scene) =>
        scene?.Active<RoadJunction>().Where(j => j.Enabled) ?? [];

    /// <summary>How much of a road, from each end, the junctions there take: the distance from the road's end to the mouth of the junction (0: not at a junction).</summary>
    internal static (float Start, float End) TrimsFor(Road road, out RoadJunction? first, out RoadJunction? last)
    {
        first = last = null;
        float start = 0, end = 0;
        foreach (var junction in In(road.Entity?.Scene))
        {
            junction.Prepare();
            if (junction._trims.TryGetValue((road, true), out var a) && a > start) (start, first) = (a, junction);
            if (junction._trims.TryGetValue((road, false), out var b) && b > end) (end, last) = (b, junction);
        }
        return (start, end);
    }

    /// <summary>How far from its end the junction's mouth is for an arm, in metres (for tests and scripts that need to know where the road stops).</summary>
    public float MouthOfForTest(Arm arm) => MouthOf(arm.Road, arm.AtStart);

    /// <summary>How far from the end of a road (an arm of this junction) the junction's mouth is, in metres.</summary>
    internal float MouthOf(Road road, bool atStart) { Prepare(); return _trims.TryGetValue((road, atStart), out var m) ? m : 0; }

    /// <summary>A number that changes when a junction that road is an arm of changes shape.</summary>
    internal static int StateFor(Road road)
    {
        var h = new HashCode();
        foreach (var junction in In(road.Entity?.Scene))
        {
            junction.Prepare();
            if (junction._arms.Any(a => a.Road == road) && junction._trims.Count > 0) h.Add(junction._layoutSignature);
        }
        return h.ToHashCode();
    }

    /// <summary>The first enabled, built junction in the scene whose asphalt is under a point, or null.</summary>
    public static RoadJunction? At(Scene scene, Vector3 world) => In(scene).FirstOrDefault(j => j.Contains(world));

    /// <summary>Whether a point is on the junction's asphalt (the middle of it, between the mouths of its roads).</summary>
    public bool Contains(Vector3 world)
    {
        Prepare();
        return _outline.Length >= 3 && Inside(world.X, world.Z);
    }

    bool Inside(float x, float z)
    {
        var inside = false;
        for (int i = 0, j = _outline.Length - 1; i < _outline.Length; j = i++)
        {
            var (a, b) = (_outline[i], _outline[j]);
            if ((a.Z > z) != (b.Z > z) && x < (b.X - a.X) * (z - a.Z) / (b.Z - a.Z) + a.X) inside = !inside;
        }
        return inside;
    }

    // ---------------------------------------------------------------- finding the arms and laying them out

    /// <summary>Looks for roads and builds the junction if the roads, the settings or the ground changed since last time (looked at ten times a second).</summary>
    void Prepare()
    {
        var now = Environment.TickCount64;
        if (_signature != 0 && now - _checkedAt < 100) return;
        _checkedAt = now;
        var here = Entity?.Transform.WorldPosition() ?? Vector3.Zero;
        var arms = new List<Arm>();
        foreach (var entity in Entity?.Scene?.All() ?? [])
        {
            if (!entity.IsActiveInHierarchy()) continue;
            foreach (var road in entity.Components.OfType<Road>())
            {
                if (!road.Enabled || entity.Get<Spline>() is { Closed: true }) continue;
                foreach (var atStart in new[] { true, false })
                {
                    if (road.EndOf(atStart) is not var (point, direction)) continue;
                    if (new Vector2(point.X - here.X, point.Z - here.Z).Length() > Reach) continue;
                    arms.Add(new Arm(road, atStart, point, direction, MathF.Max(road.Width, 0.5f) / 2, MathF.Max(road.Shoulder, 0), point.Y));
                }
            }
        }
        // On stacked decks use the cluster nearest the junction. A junction
        // placed at ground level can still serve a single elevated crossing.
        if (arms.Count > 1)
        {
            var nearest = arms.MinBy(a => MathF.Abs(a.Y - here.Y));
            arms.RemoveAll(a => !RoadConnections.SameLevel(a.Point, nearest.Point));
        }
        arms.Sort((a, b) => MathF.Atan2(a.Direction.Z, a.Direction.X).CompareTo(MathF.Atan2(b.Direction.Z, b.Direction.X)));

        var h = new HashCode();
        h.Add(here); h.Add(Reach); h.Add(Radius); h.Add(Style); h.Add(IslandRadius); h.Add(RingWidth); h.Add(FlareRadius); h.Add(KerbHeight);
        foreach (var arm in arms) { h.Add(arm.Road.Entity!.Id); h.Add(arm.AtStart); h.Add(arm.Point); h.Add(arm.Direction); h.Add(arm.HalfWidth); h.Add(arm.Shoulder); h.Add(arm.Road.Height); h.Add(arm.Road.Lift); h.Add(arm.Road.Surface); h.Add(arm.Road.Wear); h.Add(arm.Road.Tint); h.Add(arm.Road.Dryness); }
        (_main, _opposite) = ChooseMain(arms);
        h.Add(_main);
        if (arms.Count > 0 && arms[_main].Road.Height == RoadHeight.Ground)
            foreach (var terrain in Terrains()) { h.Add(terrain.Version); h.Add(terrain.Entity!.Transform.WorldMatrix()); }
        var layout = h.ToHashCode() | 1;
        _arms = arms;
        if (layout == _signature) return;
        _signature = _layoutSignature = layout;
        Layout();
    }

    IEnumerable<Terrain> Terrains() =>
        Entity?.Scene?.Active<Terrain>().Where(t => t.Enabled) ?? [];

    static float Cross2(Vector3 a, Vector3 b) => a.X * b.Z - a.Z * b.X;

    /// <summary>One rounded corner between two neighbouring arms.</summary>
    sealed record Corner(bool Valid, float ExtentA, float ExtentB, Vector3[] Points);

    void Layout()
    {
        _trims = [];
        _mesh = null;
        _outline = [];
        _mouthAfter = [];
        var n = _arms.Count;
        if (Style == RoadJunctionStyle.Roundabout) { if (n >= 2) LayoutRoundabout(); return; }
        if (n < 3) return;
        var radius = MathF.Max(Radius, 0.5f);

        // Each pair of neighbours (in order, so the second is to the right of the first) makes a corner: the first's right edge meets the second's left edge.
        var corners = new Corner[n];
        for (var i = 0; i < n; i++)
        {
            var (a, b) = (_arms[i], _arms[(i + 1) % n]);
            var gap = MathF.Atan2(b.Direction.Z, b.Direction.X) - MathF.Atan2(a.Direction.Z, a.Direction.X);
            if (gap <= 0) gap += MathF.Tau;
            var cross = Cross2(a.Direction, b.Direction);
            if (gap > MathF.PI - 0.09f || gap < 0.17f || MathF.Abs(cross) < 1e-3f) { corners[i] = new Corner(false, 0, 0, []); continue; }
            var edgeA = a.Point + a.Right * a.HalfWidth;
            var edgeB = b.Point - b.Right * b.HalfWidth;
            var w = edgeB - edgeA;
            var distA = Cross2(w, b.Direction) / cross;          // how far along each arm its edge meets the other's
            var distB = Cross2(w, a.Direction) / cross;
            var corner = edgeA + a.Direction * distA;
            var k = MathF.Min(radius / MathF.Tan(gap / 2), radius * 3);
            var ta = corner + a.Direction * k;
            var tb = corner + b.Direction * k;
            // The kerb is an arc round a centre in the wedge between the edges, tangent to both.
            var bisector = Vector3.Normalize(a.Direction + b.Direction);
            var effective = k * MathF.Tan(gap / 2);              // the radius that fits when the tangent length was capped
            var centre = corner + bisector * (effective / MathF.Sin(gap / 2));
            var (from, to) = (MathF.Atan2(ta.Z - centre.Z, ta.X - centre.X), MathF.Atan2(tb.Z - centre.Z, tb.X - centre.X));
            var sweep = to - from;
            while (sweep > MathF.PI) sweep -= MathF.Tau;
            while (sweep < -MathF.PI) sweep += MathF.Tau;
            const int steps = 8;
            var points = new Vector3[steps + 1];
            for (var s = 0; s <= steps; s++)
            {
                var angle = from + sweep * s / steps;
                points[s] = new Vector3(centre.X + effective * MathF.Cos(angle), 0, centre.Z + effective * MathF.Sin(angle));
            }
            corners[i] = new Corner(true, distA + k, distB + k, points);
        }

        // How far from its end each road has to stop: past where its corners start, and never less than a little.
        var mouths = new float[n];
        for (var i = 0; i < n; i++)
        {
            var minimum = MathF.Max(_arms[i].HalfWidth * 0.8f, 2f);
            mouths[i] = MathF.Max(minimum, MathF.Max(corners[i].Valid ? corners[i].ExtentA : 0, corners[(i + n - 1) % n].Valid ? corners[(i + n - 1) % n].ExtentB : 0));
            _trims[(_arms[i].Road, _arms[i].AtStart)] = mouths[i];
        }
        _surfaceY = _arms.Average(a => a.Y);

        // The outline: for each arm, across its mouth (left to right), back along its right edge to the corner, round it, out along the next arm's left edge.
        var outline = new List<Vector3>();
        var mouthAfter = new List<bool>();
        // A point that lands on the one before (an arc that ends exactly at a mouth) is not added twice.
        static float Flat(Vector3 a, Vector3 b) => (a.X - b.X) * (a.X - b.X) + (a.Z - b.Z) * (a.Z - b.Z);   // (the height of an outline point means nothing: only where it is on the ground)
        void Add(Vector3 p, bool mouthStart)
        {
            if (outline.Count > 0 && Flat(outline[^1], p) < 1e-6f) { mouthAfter[^1] |= mouthStart; return; }
            outline.Add(p); mouthAfter.Add(mouthStart);
        }
        for (var i = 0; i < n; i++)
        {
            var a = _arms[i];
            var mouthCentre = a.Point + a.Direction * mouths[i];
            Add(mouthCentre - a.Right * a.HalfWidth, true);
            Add(mouthCentre + a.Right * a.HalfWidth, false);
            if (!corners[i].Valid) continue;
            foreach (var p in corners[i].Points) Add(p, false);
        }
        if (outline.Count > 1 && Flat(outline[^1], outline[0]) < 1e-6f) { outline.RemoveAt(outline.Count - 1); mouthAfter.RemoveAt(mouthAfter.Count - 1); }
        _outline = [.. outline];
        _mouthAfter = [.. mouthAfter];
        BuildMesh();
    }

    // ---------------------------------------------------------------- roundabouts

    /// <summary>Where a line (from <paramref name="origin"/> along <paramref name="direction"/>) leaves a circle round <paramref name="centre"/>: the distance along it of the far crossing (or of the nearest approach when it misses).</summary>
    static float LeavesCircle(Vector3 origin, Vector3 direction, Vector3 centre, float radius)
    {
        var (ox, oz) = (origin.X - centre.X, origin.Z - centre.Z);
        var b = direction.X * ox + direction.Z * oz;
        var c = ox * ox + oz * oz - radius * radius;
        var discriminant = b * b - c;
        return discriminant < 0 ? -b : -b + MathF.Sqrt(discriminant);
    }

    static float AngleAbout(Vector3 centre, Vector3 p) => MathF.Atan2(p.Z - centre.Z, p.X - centre.X);

    static Vector3 OnCircle(Vector3 centre, float radius, float angle) => new(centre.X + radius * MathF.Cos(angle), 0, centre.Z + radius * MathF.Sin(angle));

    static Vector3 Curve(Vector3 a, Vector3 control, Vector3 b, float t) => (1 - t) * (1 - t) * a + 2 * t * (1 - t) * control + t * t * b;

    /// <summary>
    /// A roundabout: each arm's two edges are followed in to where they meet the ring's outer circle; between neighbouring arms the circle runs on, and each arm meets it through a flare (a
    /// curve from a point on the arm's edge to a point on the circle, with the meeting point as its control). The road stops where its flare ends.
    /// </summary>
    void LayoutRoundabout()
    {
        var n = _arms.Count;
        var centre = Entity?.Transform.WorldPosition() ?? Vector3.Zero;
        var rIn = MathF.Max(IslandRadius, 1f);
        var rOut = rIn + MathF.Max(RingWidth, 1f);
        (_ringCentre, _rIn, _rOut) = (centre, rIn, rOut);

        // Where each arm's edges cross the outer circle.
        var (tLeft, tRight) = (new float[n], new float[n]);
        var (leftAt, rightAt) = (new Vector3[n], new Vector3[n]);
        for (var i = 0; i < n; i++)
        {
            var a = _arms[i];
            var (leftOrigin, rightOrigin) = (a.Point - a.Right * a.HalfWidth, a.Point + a.Right * a.HalfWidth);
            tLeft[i] = LeavesCircle(leftOrigin, a.Direction, centre, rOut);
            tRight[i] = LeavesCircle(rightOrigin, a.Direction, centre, rOut);
            leftAt[i] = leftOrigin + a.Direction * tLeft[i];
            rightAt[i] = rightOrigin + a.Direction * tRight[i];
        }

        // The circle between each arm's right edge and the next arm's left edge, and the flare each end of it gets.
        var (sweep, flare) = (new float[n], new float[n]);
        for (var i = 0; i < n; i++)
        {
            var j = (i + 1) % n;
            var angle = AngleAbout(centre, leftAt[j]) - AngleAbout(centre, rightAt[i]);
            while (angle <= 1e-4f) angle += MathF.Tau;
            sweep[i] = angle;
            flare[i] = MathF.Min(MathF.Max(FlareRadius, 0), 0.45f * angle * rOut);
        }
        var mouths = new float[n];
        for (var i = 0; i < n; i++)
        {
            var minimum = MathF.Max(_arms[i].HalfWidth * 0.8f, 2f);
            mouths[i] = MathF.Max(minimum, MathF.Max(tLeft[i] + flare[(i + n - 1) % n], tRight[i] + flare[i]) + 0.2f);
            _trims[(_arms[i].Road, _arms[i].AtStart)] = mouths[i];
        }
        _surfaceY = _arms.Average(a => a.Y);

        var outline = new List<Vector3>();
        var mouthAfter = new List<bool>();
        static float Flat(Vector3 a, Vector3 b) => (a.X - b.X) * (a.X - b.X) + (a.Z - b.Z) * (a.Z - b.Z);
        void Add(Vector3 p, bool mouthStart)
        {
            if (outline.Count > 0 && Flat(outline[^1], p) < 1e-6f) { mouthAfter[^1] |= mouthStart; return; }
            outline.Add(p); mouthAfter.Add(mouthStart);
        }
        const int curveSteps = 6;
        for (var i = 0; i < n; i++)
        {
            var (a, j) = (_arms[i], (i + 1) % n);
            var mouthCentre = a.Point + a.Direction * mouths[i];
            Add(mouthCentre - a.Right * a.HalfWidth, true);
            Add(mouthCentre + a.Right * a.HalfWidth, false);

            // Down this arm's right edge to its flare, round the flare to the circle, along the circle, and round the next arm's flare back out to its left edge.
            var k = flare[i];
            var startAngle = AngleAbout(centre, rightAt[i]);
            var (edgeOut, circleOut) = (rightAt[i] + a.Direction * k, OnCircle(centre, rOut, startAngle + k / rOut));
            for (var s = 0; s <= curveSteps; s++) Add(Curve(edgeOut, rightAt[i], circleOut, s / (float)curveSteps), false);
            var (b, endAngle) = (_arms[j], startAngle + sweep[i]);
            var (circleIn, edgeIn) = (OnCircle(centre, rOut, endAngle - k / rOut), leftAt[j] + b.Direction * k);
            var arcFrom = startAngle + k / rOut;
            var arcTo = endAngle - k / rOut;
            var arcSteps = Math.Max(1, (int)MathF.Ceiling((arcTo - arcFrom) * rOut / 1.5f));
            for (var s = 1; s < arcSteps; s++) Add(OnCircle(centre, rOut, arcFrom + (arcTo - arcFrom) * s / arcSteps), false);
            for (var s = 0; s <= curveSteps; s++) Add(Curve(circleIn, leftAt[j], edgeIn, s / (float)curveSteps), false);
        }
        if (outline.Count > 1 && Flat(outline[^1], outline[0]) < 1e-6f) { outline.RemoveAt(outline.Count - 1); mouthAfter.RemoveAt(mouthAfter.Count - 1); }
        _outline = [.. outline];
        _mouthAfter = [.. mouthAfter];
        BuildMesh();
    }

    /// <summary>Whether this is a roundabout that is built (two or more roads end at it).</summary>
    [JsonIgnore, Hide] public bool IsRoundabout { get { Prepare(); return Style == RoadJunctionStyle.Roundabout && _mesh is not null; } }

    /// <summary>The middle of a roundabout, in the world.</summary>
    [JsonIgnore, Hide] public Vector3 Centre { get { Prepare(); return Style == RoadJunctionStyle.Roundabout ? _ringCentre : Entity?.Transform.WorldPosition() ?? Vector3.Zero; } }

    /// <summary>A roundabout's island radius, and the radius of the middle of its ring (where a car's lane is).</summary>
    [JsonIgnore, Hide] public float IslandRadiusNow { get { Prepare(); return _rIn; } }
    [JsonIgnore, Hide] public float RingRadius { get { Prepare(); return (_rIn + _rOut) / 2; } }

    /// <summary>
    /// A point on a roundabout's ring at an angle (radians; 0 towards +X, and increasing towards +Z), <paramref name="laneOffset"/> metres outward from the middle of the ring. Traffic goes round
    /// counter-clockwise seen from above (the angle gets smaller), keeping to the right.
    /// </summary>
    public Vector3 RingPoint(float angle, float laneOffset = 0)
    {
        Prepare();
        var radius = Math.Clamp((_rIn + _rOut) / 2 + laneOffset, _rIn + 0.3f, _rOut - 0.1f);
        var p = OnCircle(_ringCentre, radius, angle);
        p.Y = _surfaceY;
        return p;
    }

    /// <summary>
    /// The way a vehicle goes through the junction from one arm to another, as waypoints: from the mouth of the road it arrives on, through the middle (a curve, or round a roundabout's ring
    /// counter-clockwise from the first road's entry to the second's exit), to the mouth of the road it leaves by. <paramref name="laneOffset"/> metres to the right of the way of travel.
    /// Null when either road is not an arm of this junction or it is not built.
    /// </summary>
    public IReadOnlyList<Vector3>? Connection(Road from, bool fromAtStart, Road to, bool toAtStart, float step = 3, float laneOffset = 0)
    {
        Prepare();
        var a = _arms.FirstOrDefault(x => x.Road == from && x.AtStart == fromAtStart);
        var b = _arms.FirstOrDefault(x => x.Road == to && x.AtStart == toAtStart);
        if (a.Road is null || b.Road is null || _mesh is null || !_trims.TryGetValue((from, fromAtStart), out var ma) || !_trims.TryGetValue((to, toAtStart), out var mb)) return null;
        step = MathF.Max(step, 0.5f);
        // Coming in along the arm the right of the way of travel is the arm's left; going out it is the arm's right.
        var start = a.Point + a.Direction * ma - a.Right * laneOffset;
        var end = b.Point + b.Direction * mb + b.Right * laneOffset;
        var points = new List<Vector3> { start };
        if (Style == RoadJunctionStyle.Roundabout)
        {
            var radius = Math.Clamp((_rIn + _rOut) / 2 + laneOffset, _rIn + 0.3f, _rOut - 0.1f);
            Vector3 Entry(Arm arm) => arm.Point + arm.Direction * LeavesCircle(arm.Point, arm.Direction, _ringCentre, radius);
            var (angleA, angleB) = (AngleAbout(_ringCentre, Entry(a)), AngleAbout(_ringCentre, Entry(b)));
            var sweep = angleA - angleB;                                   // counter-clockwise from above: the angle falls
            while (sweep <= 1e-3f) sweep += MathF.Tau;
            var count = Math.Max(1, (int)MathF.Ceiling(sweep * radius / step));
            var ring = new List<Vector3>();
            for (var i = 0; i <= count; i++) { var p = OnCircle(_ringCentre, radius, angleA - sweep * i / count); p.Y = _surfaceY; ring.Add(p); }
            // From the mouth to the ring and from the ring to the other mouth are straight runs, with waypoints along them.
            void Run(Vector3 from, Vector3 to)
            {
                var pieces = Math.Max(1, (int)MathF.Ceiling(Vector3.Distance(from, to) / step));
                for (var i = 1; i < pieces; i++) points.Add(Vector3.Lerp(from, to, i / (float)pieces));
            }
            Run(start, ring[0]);
            points.AddRange(ring);
            Run(ring[^1], end);
        }
        else
        {
            // A curve from one mouth to the other, its control where the two lane lines (the first run on, the second run back) cross; straight if they don't.
            var (u, v) = (-a.Direction, -b.Direction);
            var cross = u.X * v.Z - u.Z * v.X;
            var control = (start + end) / 2;
            if (MathF.Abs(cross) > 1e-3f)
            {
                var w = end - start;
                var along = (w.X * v.Z - w.Z * v.X) / cross;
                if (along > 0 && along < Vector3.Distance(start, end) * 3) control = start + u * along;
            }
            var count = Math.Max(2, (int)MathF.Ceiling((Vector3.Distance(start, control) + Vector3.Distance(control, end)) / step));
            for (var i = 1; i < count; i++) points.Add(Curve(start, control, end, i / (float)count));
        }
        points.Add(end);
        return points;
    }

    // ---------------------------------------------------------------- the surface

    void BuildMesh()
    {
        // The outline cut into pieces no longer than a metre and a half (the ground between is followed closely enough), with each piece keeping whether it is a mouth.
        const float MaxSpan = 1.5f;
        var points = new List<Vector3>();
        var mouths = new List<bool>();
        for (var i = 0; i < _outline.Length; i++)
        {
            var (a, b) = (_outline[i], _outline[(i + 1) % _outline.Length]);
            var pieces = Math.Max(1, (int)MathF.Ceiling(Vector3.Distance(a, b) / MaxSpan));
            for (var k = 0; k < pieces; k++) { points.Add(Vector3.Lerp(a, b, k / (float)pieces)); mouths.Add(_mouthAfter[i]); }
        }
        var outline = points.ToArray();
        var mouthAfter = mouths.ToArray();
        var m = outline.Length;
        var arm0 = _arms[_main];
        var terrains = arm0.Road.Height == RoadHeight.Ground ? Terrains().ToArray() : [];
        float Height(float x, float z)
        {
            foreach (var terrain in terrains)
                if (terrain.TryGround(new Vector3(x, 0, z), out var height, out _, withNormal: false)) return height + arm0.Road.Lift;
            return _surfaceY + arm0.Road.Lift;
        }
        _anchor = Entity!.Transform.WorldPosition();
        var halfWidth = arm0.HalfWidth;
        var shoulder = arm0.Shoulder;

        var centre = Vector3.Zero;
        foreach (var p in outline) centre += p;
        centre /= m;
        var round = Style == RoadJunctionStyle.Roundabout;
        if (round) centre = _ringCentre;

        var positions = new List<Vector3>();
        var uvs = new List<Vector2>();
        int Add(float x, float z, float yOffset, float u)
        {
            positions.Add(new Vector3(x, Height(x, z) + yOffset, z) - _anchor);
            uvs.Add(new Vector2(u, 0));
            return positions.Count - 1;
        }
        var indices = new List<uint>();
        void Triangle(int a, int b, int c)
        {
            var (pa, pb, pc) = (positions[a], positions[b], positions[c]);
            var up = Vector3.Cross(pb - pa, pc - pa).Y >= 0;
            indices.Add((uint)a); indices.Add((uint)(up ? b : c)); indices.Add((uint)(up ? c : b));
        }
        // A triangle wound to face a given way (for the kerb's upright face, which has no "up").
        void Facing(int a, int b, int c, Vector3 want)
        {
            var (pa, pb, pc) = (positions[a], positions[b], positions[c]);
            var forward = Vector3.Dot(Vector3.Cross(pb - pa, pc - pa), want) >= 0;
            indices.Add((uint)a); indices.Add((uint)(forward ? b : c)); indices.Add((uint)(forward ? c : b));
        }
        int[] boundary;
        if (!round)
        {
            // The middle: a point, then rings out to the outline.
            var middle = Add(centre.X, centre.Z, 0, 0);
            var radiusMax = outline.Max(p => Vector3.Distance(p, centre));
            var ringCount = Math.Clamp((int)MathF.Ceiling(radiusMax / 2f), 3, 12);
            var fractions = Enumerable.Range(1, ringCount).Select(i => i / (float)ringCount).ToArray();
            var rings = new int[fractions.Length][];
            for (var r = 0; r < fractions.Length; r++)
            {
                rings[r] = new int[m];
                for (var k = 0; k < m; k++)
                {
                    var p = centre + (outline[k] - centre) * fractions[r];
                    rings[r][k] = Add(p.X, p.Z, 0, r == fractions.Length - 1 ? halfWidth - 0.03f : 0);
                }
            }
            for (var k = 0; k < m; k++) Triangle(middle, rings[0][k], rings[0][(k + 1) % m]);
            for (var r = 0; r < fractions.Length - 1; r++)
                for (var k = 0; k < m; k++)
                {
                    int k1 = (k + 1) % m;
                    Triangle(rings[r][k], rings[r + 1][k], rings[r + 1][k1]);
                    Triangle(rings[r][k], rings[r + 1][k1], rings[r][k1]);
                }
            boundary = rings[^1];
        }
        else
        {
            // A roundabout: strips of road from the island's kerb out to the outline, then the kerb itself and the island inside it.
            var rIn = _rIn;
            var dirs = outline.Select(p => { var d = new Vector3(p.X - centre.X, 0, p.Z - centre.Z); return d.LengthSquared() > 1e-8f ? Vector3.Normalize(d) : Vector3.UnitX; }).ToArray();
            var reach = outline.Select((p, k) => MathF.Max(MathF.Sqrt((p.X - centre.X) * (p.X - centre.X) + (p.Z - centre.Z) * (p.Z - centre.Z)), rIn + 0.1f)).ToArray();
            var steps = Math.Clamp((int)MathF.Ceiling((reach.Max() - rIn) / 2f), 2, 14);
            var strips = new int[steps + 1][];
            for (var j = 0; j <= steps; j++)
            {
                strips[j] = new int[m];
                for (var k = 0; k < m; k++)
                {
                    var radius = rIn + (reach[k] - rIn) * j / steps;
                    var p = centre + dirs[k] * radius;
                    strips[j][k] = Add(p.X, p.Z, 0, j == steps ? halfWidth - 0.03f : 0);
                }
            }
            for (var j = 0; j < steps; j++)
                for (var k = 0; k < m; k++)
                {
                    int k1 = (k + 1) % m;
                    Triangle(strips[j][k], strips[j + 1][k], strips[j + 1][k1]);
                    Triangle(strips[j][k], strips[j + 1][k1], strips[j][k1]);
                }
            boundary = strips[steps];

            // The kerb: an upright face (own vertices, so its edge is sharp), a flat top, then the island in the verge's colour.
            var kerbHeight = MathF.Max(KerbHeight, 0);
            var kerbTop = MathF.Max(rIn - 0.3f, 0.2f);
            var kerbU = halfWidth + MathF.Max(shoulder, 0.4f) * 0.5f;
            var islandU = halfWidth + shoulder + 0.7f;
            var (face0, face1, top0, top1) = (new int[m], new int[m], new int[m], new int[m]);
            for (var k = 0; k < m; k++)
            {
                var edge = centre + dirs[k] * rIn;
                var inner = centre + dirs[k] * kerbTop;
                face0[k] = Add(edge.X, edge.Z, 0, kerbU);
                face1[k] = Add(edge.X, edge.Z, kerbHeight, kerbU);
                top0[k] = Add(edge.X, edge.Z, kerbHeight, kerbU);
                top1[k] = Add(inner.X, inner.Z, kerbHeight, kerbU);
            }
            for (var k = 0; k < m; k++)
            {
                int k1 = (k + 1) % m;
                var outward = dirs[k] + dirs[k1];
                Facing(face0[k], face1[k], face1[k1], outward); Facing(face0[k], face1[k1], face0[k1], outward);
                Triangle(top0[k], top1[k], top1[k1]); Triangle(top0[k], top1[k1], top0[k1]);
            }
            var islandRings = Math.Clamp((int)MathF.Ceiling(kerbTop / 2f), 1, 8);
            var previous = top1;
            for (var i = 1; i < islandRings; i++)
            {
                var ring = new int[m];
                for (var k = 0; k < m; k++)
                {
                    var p = centre + dirs[k] * (kerbTop * (1 - i / (float)islandRings));
                    ring[k] = Add(p.X, p.Z, kerbHeight, islandU);
                }
                for (var k = 0; k < m; k++)
                {
                    int k1 = (k + 1) % m;
                    Triangle(previous[k], ring[k], ring[k1]); Triangle(previous[k], ring[k1], previous[k1]);
                }
                previous = ring;
            }
            var middle = Add(centre.X, centre.Z, kerbHeight, islandU);
            for (var k = 0; k < m; k++) Triangle(middle, previous[k], previous[(k + 1) % m]);
        }

        // The shoulder and fringe round the outline, but not across the mouths (the roads' own shoulders carry on from the ends of those).
        if (shoulder > 0.01f)
        {
            var normals = new Vector3[m];
            for (var k = 0; k < m; k++)
            {
                var sum = Vector3.Zero;
                foreach (var (from, to) in new[] { ((k + m - 1) % m, k), (k, (k + 1) % m) })
                {
                    if (mouthAfter[from]) continue;
                    var edge = outline[to] - outline[from];
                    edge.Y = 0;
                    if (edge.LengthSquared() < 1e-8f) continue;
                    var normal = Vector3.Normalize(new Vector3(-edge.Z, 0, edge.X));
                    if (Vector3.Dot(normal, outline[k] - centre) < 0) normal = -normal;
                    sum += normal;
                }
                normals[k] = sum.LengthSquared() > 1e-8f ? Vector3.Normalize(sum) : Vector3.Normalize(outline[k] - centre);
            }
            var first = new int[m];
            var second = new int[m];
            for (var k = 0; k < m; k++)
            {
                var p1 = outline[k] + normals[k] * shoulder;
                var p2 = outline[k] + normals[k] * (shoulder + Road.FringeWidth);
                first[k] = Add(p1.X, p1.Z, 0, halfWidth + shoulder);
                second[k] = Add(p2.X, p2.Z, -Road.FringeDepth, halfWidth + shoulder + Road.FringeWidth);
            }
            for (var k = 0; k < m; k++)
            {
                if (mouthAfter[k]) continue;
                int k1 = (k + 1) % m;
                Triangle(boundary[k], first[k], first[k1]);
                Triangle(boundary[k], first[k1], boundary[k1]);
                Triangle(first[k], second[k], second[k1]);
                Triangle(first[k], second[k1], first[k1]);
            }
        }

        // Normals from the triangles.
        var normalsOut = new Vector3[positions.Count];
        for (var t = 0; t < indices.Count; t += 3)
        {
            var (a, b, c) = ((int)indices[t], (int)indices[t + 1], (int)indices[t + 2]);
            var face = Vector3.Cross(positions[b] - positions[a], positions[c] - positions[a]);
            normalsOut[a] += face; normalsOut[b] += face; normalsOut[c] += face;
        }
        for (var i = 0; i < normalsOut.Length; i++) normalsOut[i] = normalsOut[i].LengthSquared() > 1e-10f ? Vector3.Normalize(normalsOut[i]) : Vector3.UnitY;
        _mesh = new Mesh(round ? "Road roundabout" : "Road junction", [.. positions], normalsOut, [.. indices], [.. uvs]);
    }

    // ---------------------------------------------------------------- fitting it to the land

    /// <summary>Moves the end of each arm road onto this object's place (keeping its height), so the roads meet exactly. Returns how many ends moved.</summary>
    public int SnapRoads()
    {
        Prepare();
        var here = Entity?.Transform.WorldPosition() ?? Vector3.Zero;
        var moved = 0;
        foreach (var arm in _arms)
        {
            if (arm.Road.Entity?.Get<Spline>() is not { } spline) continue;
            var index = arm.AtStart ? 0 : spline.Points.Count - 1;
            var world = spline.WorldPoint(index);
            if (new Vector2(world.X - here.X, world.Z - here.Z).Length() < 0.01f) continue;
            spline.SetWorldPoint(index, new Vector3(here.X, world.Y, here.Z));
            moved++;
        }
        if (moved > 0) Rebuild();
        return moved;
    }

    /// <summary>
    /// Cuts and fills a terrain to meet the junction: under its asphalt and shoulders the ground is made level at the junction's height, and out to <see cref="GradeMargin"/> beyond a cutting or an embankment
    /// slopes away at <see cref="BankSlope"/>. Grade the roads first (their ends are graded by the roads up to the mouths). With <see cref="PaintLayer"/> the layer is painted under it. Returns how many grid points changed.
    /// </summary>
    public int Grade(Terrain terrain)
    {
        Prepare();
        if (_mesh is null || terrain.Entity is null) return 0;
        var terrainWorld = terrain.Entity.Transform.WorldMatrix();
        if (!Matrix4x4.Invert(terrainWorld, out var terrainInverse)) return 0;
        var shoulder = _arms[_main].Shoulder;
        var reach = shoulder + MathF.Max(GradeMargin, 0);
        var (min, max) = (new Vector3(float.MaxValue), new Vector3(float.MinValue));
        foreach (var p in _outline) (min, max) = (Vector3.Min(min, p), Vector3.Max(max, p));
        var lo = Vector3.Transform(new Vector3(min.X - reach, min.Y, min.Z - reach), terrainInverse);
        var hi = Vector3.Transform(new Vector3(max.X + reach, max.Y, max.Z + reach), terrainInverse);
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
                var distance = Inside(world.X, world.Z) ? 0 : DistanceToOutline(world.X, world.Z);
                if (distance > reach) continue;
                var current = terrain.HeightAt(new Vector3(world.X, 0, world.Z));
                float target;
                if (distance <= shoulder) target = _surfaceY;
                else
                {
                    var beyond = distance - shoulder;
                    target = current > _surfaceY ? MathF.Min(current, _surfaceY + beyond * BankSlope) : MathF.Max(current, _surfaceY - beyond * BankSlope);
                }
                if (MathF.Abs(target - current) < 1e-4f) continue;
                terrain.SetHeightAtGrid(gx, gz, MathF.Max(Vector3.Transform(new Vector3(world.X, target, world.Z), terrainInverse).Y, 0));
                changed++;
            }
        if (changed > 0) terrain.Refresh();
        if (PaintLayer >= 0 && PaintLayer < terrain.Data.LayerCount)
        {
            var centre = Vector3.Zero;
            foreach (var p in _outline) centre += p;
            centre /= _outline.Length;
            var radius = _outline.Max(p => Vector3.Distance(new Vector3(p.X, 0, p.Z), new Vector3(centre.X, 0, centre.Z))) + shoulder;
            terrain.Brush(TerrainTool.Paint, centre, radius, 1, 0.6f, 1, PaintLayer);
        }
        return changed;
    }

    /// <summary>The distance from a point to the edge of the junction's asphalt, not counting the mouths (the roads carry on from those).</summary>
    float DistanceToOutline(float x, float z)
    {
        var best = float.MaxValue;
        for (var i = 0; i < _outline.Length; i++)
        {
            if (_mouthAfter[i]) continue;
            var (a, b) = (_outline[i], _outline[(i + 1) % _outline.Length]);
            float abx = b.X - a.X, abz = b.Z - a.Z, apx = x - a.X, apz = z - a.Z;
            var length2 = abx * abx + abz * abz;
            var u = length2 > 1e-10f ? Math.Clamp((apx * abx + apz * abz) / length2, 0, 1) : 0;
            float dx = apx - abx * u, dz = apz - abz * u;
            best = MathF.Min(best, MathF.Sqrt(dx * dx + dz * dz));
        }
        return best;
    }

    // ---------------------------------------------------------------- drawing

    /// <inheritdoc/>
    public IReadOnlyList<InstanceLayer> InstanceLayers()
    {
        Prepare();
        if (_mesh is null || _arms.Count == 0) return [new InstanceLayer(new ShaderLayer { Shader = "Road" }, false, true, _field, 0)];
        return [new InstanceLayer(new ShaderLayer { Shader = "Road", Properties = _arms[_main].Road.LayerProperties(true) }, false, true, _field, 0)];
    }

    int IRibbon.ChunkCount { get { Prepare(); return _mesh is null ? 0 : 1; } }

    (Mesh Mesh, Vector3 Min, Vector3 Max)[] IRibbon.Pieces()
    {
        Prepare();
        return _mesh is null ? [] : [(_mesh, _mesh.Bounds.Min - new Vector3(0.1f), _mesh.Bounds.Max + new Vector3(0.1f))];
    }

    Matrix4x4 IRibbon.World => Matrix4x4.CreateTranslation(_anchor);
}
