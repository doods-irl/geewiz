using System.Numerics;
using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>A stretch of a road carried on a bridge: from and to how far along it, and whether it is there to cross water (otherwise a gap too deep to fill).</summary>
public readonly record struct BridgeSpan(float From, float To, bool OverWater)
{
    public float Length => To - From;
    public bool Covers(float distance) => distance >= From && distance <= To;
}

/// <summary>
/// Bridges: where a road that keeps its own heights (<see cref="RoadHeight.Spline"/>) crosses water, or stands further above the ground than <see cref="Road.BridgeAbove"/>, it is carried on a
/// deck with parapets, piers and abutments in place of an embankment. <see cref="Road.Grade"/> leaves the ground under a bridge as it was, and physics has the deck to drive on.
/// </summary>
public sealed partial class Road
{
    /// <summary>Carry the road on a bridge over water and over gaps deeper than <see cref="BridgeAbove"/>, instead of floating or filling them. Only a road at its spline's heights.</summary>
    public bool Bridges { get; set; } = true;

    /// <summary>How far above the ground, in metres, the road may be filled up to before it is bridged instead.</summary>
    public float BridgeAbove { get; set; } = 6;

    /// <summary>About how far apart a bridge's piers stand, in metres.</summary>
    public float PierSpacing { get; set; } = 22;

    /// <summary>How deep a bridge's deck is, in metres.</summary>
    public float DeckDepth { get; set; } = 0.9f;

    /// <summary>How high a bridge's parapet walls are, in metres (0: none).</summary>
    public float ParapetHeight { get; set; } = 1;

    /// <summary>The bridge structure's colour.</summary>
    public Vector4 BridgeColor { get; set; } = new(0.46f, 0.44f, 0.41f, 1);

    [JsonIgnore, Hide] BridgeSpan[] _spans = [];
    [JsonIgnore, Hide] Mesh? _structure;
    [JsonIgnore, Hide] (Vector3[] Vertices, int[] Indices) _deck = ([], []);
    [JsonIgnore, Hide] RibbonField? _structureField;
    [JsonIgnore, Hide] BridgeRibbon? _structureRibbon;
    [JsonIgnore, Hide] readonly ShaderLayer _structureLook = new() { Shader = Shaders.Default };

    /// <summary>The stretches of the road that are on bridges.</summary>
    [JsonIgnore, Hide] public IReadOnlyList<BridgeSpan> BridgeSpans { get { Prepare(); return _spans; } }

    /// <summary>Whether the road is on a bridge a distance along it.</summary>
    public bool OnBridge(float distance) { Prepare(); return _spans.Any(s => s.Covers(distance)); }

    /// <summary>The bridges' solid parts in the world, as triangles: the decks' tops (counter-clockwise from above) and the structure under and beside them. Empty without a bridge.</summary>
    internal (Vector3[] Vertices, int[] Indices) DeckTriangles { get { Prepare(); return _deck; } }

    sealed class BridgeRibbon(Road road) : IRibbon
    {
        public int ChunkCount => road._structure is null ? 0 : 1;
        public (Mesh Mesh, Vector3 Min, Vector3 Max)[] Pieces() => road._structure is { } m ? [(m, m.Bounds.Min, m.Bounds.Max)] : [];
        public Matrix4x4 World => Matrix4x4.CreateTranslation(road._anchor);
    }

    InstanceLayer? StructureLayer()
    {
        if (_structure is null) return null;
        _structureRibbon ??= new BridgeRibbon(this);
        _structureField ??= new RibbonField(_structureRibbon);
        _structureLook.Properties = new() { ["Color"] = [BridgeColor.X, BridgeColor.Y, BridgeColor.Z, 1], ["Smoothness"] = [0.15f] };
        return new InstanceLayer(_structureLook, true, true, _structureField, 0);
    }

    // ---------------------------------------------------------------- where water and ground are

    /// <summary>The water a road must clear: the lakes, seas and rivers of the scene.</summary>
    internal static Func<Vector3, float?> WaterLevels(Scene? scene)
    {
        if (scene is null) return _ => null;
        var rivers = scene.Active<River>().Where(r => r.Enabled).ToArray();
        var flowing = FlowingWater.In(scene).Waters;
        var waters = scene.Active<Water>().Where(w => w.Enabled).ToArray();
        var lakes = scene.Active<WaterBody>().Where(w => w.Enabled).ToArray();
        // A river is searched row by row, so only for points in one of the boxes round its pieces.
        var reaches = rivers.Select(r => (River: r, Boxes: PieceBoxes(r))).ToArray();
        return point =>
        {
            float? level = null;
            foreach (var (river, boxes) in reaches)
                if (boxes.Any(b => point.X >= b.Min.X && point.X <= b.Max.X && point.Z >= b.Min.Y && point.Z <= b.Max.Y) && river.Contains(point))
                    level = MathF.Max(level ?? float.MinValue, river.HeightAt(point));
            foreach (var water in flowing)
                if (water.Contains(point)) level = MathF.Max(level ?? float.MinValue, water.HeightAt(point));
            foreach (var water in waters.Concat(lakes).Distinct())
                if (water.Contains(point with { Y = water.Level - 0.05f })) level = MathF.Max(level ?? float.MinValue, water.Level);
            return level;
        };
    }

    /// <summary>The ground each piece of a river's surface covers (x and z), with a little to spare.</summary>
    static (Vector2 Min, Vector2 Max)[] PieceBoxes(IRibbon river)
    {
        var world = river.World;
        return [.. river.Pieces().Select(piece =>
        {
            var (min, max) = (new Vector2(float.MaxValue), new Vector2(float.MinValue));
            for (var i = 0; i < 8; i++)
            {
                var corner = Vector3.Transform(new Vector3((i & 1) == 0 ? piece.Min.X : piece.Max.X, (i & 2) == 0 ? piece.Min.Y : piece.Max.Y, (i & 4) == 0 ? piece.Min.Z : piece.Max.Z), world);
                (min, max) = (Vector2.Min(min, new Vector2(corner.X, corner.Z)), Vector2.Max(max, new Vector2(corner.X, corner.Z)));
            }
            return (min - Vector2.One, max + Vector2.One);
        })];
    }

    /// <summary>A number that changes when any water a road could cross moves.</summary>
    internal static int WaterState(Scene? scene)
    {
        var h = new HashCode();
        h.Add(FlowingWater.In(scene).Version);
        foreach (var river in scene?.Active<River>().Where(r => r.Enabled) ?? [])
            if (river.Entity?.Get<Spline>() is { } spline) { h.Add(spline.Signature()); h.Add(river.Entity.Transform.WorldMatrix()); h.Add(river.Width); }
        foreach (var water in (scene?.Active<Water>() ?? []).Cast<Water>().Concat(scene?.Active<WaterBody>() ?? []).Where(w => w.Enabled))
        { h.Add(water.Entity!.Transform.WorldMatrix()); h.Add(water.Level); }
        return h.ToHashCode();
    }

    static float? GroundUnder(Terrain[] terrains, float x, float z)
    {
        foreach (var terrain in terrains)
            if (terrain.TryGround(new Vector3(x, 0, z), out var height, out _, withNormal: false)) return height;
        return null;
    }

    /// <summary>Where the road needs bridging, from the rows of the path as it is and the ground and water under it.</summary>
    BridgeSpan[] FindSpans(Row[] rows, bool spline)
    {
        if (!Bridges || !spline || rows.Length < 2) return [];
        var terrains = Terrains().ToArray();
        if (terrains.Length == 0) return [];
        var water = WaterLevels(Entity?.Scene);
        var half = MathF.Max(Width, 0.01f) / 2;
        var n = rows.Length;
        var gap = new float[n];
        var wet = new bool[n];
        var over = new bool[n];
        for (var i = 0; i < n; i++)
        {
            var row = rows[i];
            var right = Vector3.Normalize(Vector3.Cross(row.Direction, Vector3.UnitY));
            gap[i] = float.MaxValue;
            foreach (var across in (float[])[0, -half, half])
            {
                var p = row.Centre + right * across;
                if (GroundUnder(terrains, p.X, p.Z) is not { } ground) { gap[i] = MathF.Min(gap[i], 0); continue; }
                gap[i] = MathF.Min(gap[i], row.Centre.Y - ground);
                // Water that actually covers the ground there, under (or hardly above) the road.
                if (water(p) is { } level && level > ground + 0.05f && row.Centre.Y > level - 0.5f) wet[i] = true;
            }
            if (gap[i] == float.MaxValue) gap[i] = 0;
            over[i] = wet[i] || gap[i] > MathF.Max(BridgeAbove, 1);
        }

        var spans = new List<(int From, int To, bool Water)>();
        for (var i = 0; i < n; i++)
        {
            if (!over[i]) continue;
            var j = i;
            var watery = false;
            while (j < n && over[j]) watery |= wet[j++];
            var (from, to) = (i, j - 1);
            i = j;
            // A bridge reaches past the water's edge to where the bank has come up under it.
            if (watery)
            {
                var reach = rows[from].Distance;
                while (from > 0 && gap[from] > 1.5f && reach - rows[from - 1].Distance < 14) from--;
                reach = rows[to].Distance;
                while (to < n - 1 && gap[to] > 1.5f && rows[to + 1].Distance - reach < 14) to++;
            }
            if (from > 0) from--;
            if (to < n - 1) to++;
            if (spans.Count > 0 && rows[from].Distance - rows[spans[^1].To].Distance < MathF.Max(PierSpacing / 2, 6))
                spans[^1] = (spans[^1].From, Math.Max(to, spans[^1].To), spans[^1].Water || watery);
            else spans.Add((from, to, watery));
        }
        return [.. spans.Select(s => new BridgeSpan(rows[s.From].Distance, rows[s.To].Distance, s.Water))
            .Where(s => s.OverWater || s.Length >= 6)];
    }

    // ---------------------------------------------------------------- going over, not down and up

    /// <summary>
    /// Lifts points of the path that dip into a narrow gap (a gorge, a gully) onto the line between the sides of it, so the road goes over on a bridge and not down and up again. Points further than
    /// <paramref name="reach"/> metres apart are never joined. Returns how many points moved.
    /// </summary>
    public int SpanGaps(float reach = 160)
    {
        if (!Bridges || Entity?.Get<Spline>() is not { Points.Count: >= 3, Closed: false } spline) return 0;
        var n = spline.Points.Count;
        var world = Enumerable.Range(0, n).Select(spline.WorldPoint).ToArray();
        var along = new float[n];
        for (var i = 1; i < n; i++) along[i] = along[i - 1] + Vector2.Distance(new Vector2(world[i - 1].X, world[i - 1].Z), new Vector2(world[i].X, world[i].Z));
        var moved = 0;
        var raised = world.Select(p => p.Y).ToArray();
        var deep = MathF.Max(BridgeAbove, 1);
        for (var j = 0; j < n; j++)
            for (var k = j + 2; k < n && along[k] - along[j] <= reach; k++)
            {
                if (MathF.Abs(world[k].Y - world[j].Y) > MaxGrade * (along[k] - along[j])) continue;
                // A gap: every point between lies well below the line from one side to the other.
                var below = true;
                for (var i = j + 1; i < k && below; i++)
                    below = float.Lerp(world[j].Y, world[k].Y, (along[i] - along[j]) / MathF.Max(along[k] - along[j], 1e-3f)) - world[i].Y > deep;
                if (!below) continue;
                for (var i = j + 1; i < k; i++) raised[i] = MathF.Max(raised[i], float.Lerp(world[j].Y, world[k].Y, (along[i] - along[j]) / MathF.Max(along[k] - along[j], 1e-3f)));
            }
        for (var i = 0; i < n; i++)
        {
            if (raised[i] - world[i].Y < 1e-3f) continue;
            spline.SetWorldPoint(i, world[i] with { Y = raised[i] });
            moved++;
        }
        if (moved > 0) Rebuild();
        return moved;
    }

    // ---------------------------------------------------------------- lifting it clear of water

    /// <summary>
    /// Raises the path where it crosses water so a bridge clears it by <paramref name="clearance"/> metres, ramping up and down no more steeply than <see cref="MaxGrade"/>. The path is never lowered.
    /// Returns whether it changed.
    /// </summary>
    public bool LiftOverWater(float clearance = 2.5f)
    {
        if (!Bridges || Entity?.Get<Spline>() is not { Points.Count: >= 2, Closed: false } spline) return false;
        var water = WaterLevels(Entity.Scene);
        Rebuild();
        Prepare();
        if (_rows.Length < 2) return false;
        var half = MathF.Max(Width, 0.01f) / 2;
        // How high each row has to be to clear the water under it.
        var required = new float[_rows.Length];
        var any = false;
        for (var i = 0; i < _rows.Length; i++)
        {
            required[i] = float.MinValue;
            var right = Vector3.Normalize(Vector3.Cross(_rows[i].Direction, Vector3.UnitY));
            foreach (var across in (float[])[0, -half, half])
                if (water(_rows[i].Centre + right * across) is { } level) required[i] = MathF.Max(required[i], level + clearance + DeckDepth);
            any |= required[i] > _rows[i].Centre.Y + 0.05f;
        }
        if (!any) return false;

        // The lowest profile above both the road as it was and what the water asks, within the grade.
        var grade = MathF.Max(MaxGrade, 0.01f);
        var lift = (float[])required.Clone();
        for (var i = 1; i < lift.Length; i++) lift[i] = MathF.Max(lift[i], lift[i - 1] - grade * (_rows[i].Distance - _rows[i - 1].Distance));
        for (var i = lift.Length - 2; i >= 0; i--) lift[i] = MathF.Max(lift[i], lift[i + 1] - grade * (_rows[i + 1].Distance - _rows[i].Distance));
        float Wanted(float distance)
        {
            var i = 0;
            while (i < _rows.Length - 2 && _rows[i + 1].Distance < distance) i++;
            var u = Math.Clamp((distance - _rows[i].Distance) / MathF.Max(_rows[i + 1].Distance - _rows[i].Distance, 1e-4f), 0, 1);
            return float.Lerp(MathF.Max(_rows[i].Centre.Y, lift[i]), MathF.Max(_rows[i + 1].Centre.Y, lift[i + 1]), u);
        }

        // The old control points at their new heights, with long stretches between them filled in, evenly enough that the curve keeps to the profile.
        var old = Enumerable.Range(0, spline.Points.Count).Select(spline.WorldPoint).ToArray();
        var at = new float[old.Length];
        var (walk, segment) = (0f, 0);
        for (var i = 1; i < old.Length - 1; i++)
        {
            // The distance of a control point is that of the nearest row after the last one's (the path passes through them in order).
            var best = float.MaxValue;
            for (var r = segment; r < _rows.Length; r++)
            {
                var d = Vector2.DistanceSquared(new Vector2(_rows[r].Centre.X, _rows[r].Centre.Z), new Vector2(old[i].X, old[i].Z));
                if (d < best) (best, walk, segment) = (d, _rows[r].Distance, r);
                else if (d > best + 400) break;
            }
            at[i] = walk;
        }
        at[^1] = _length;
        const float apart = 12;
        var points = new List<Vector3>();
        for (var i = 0; i < old.Length; i++)
        {
            if (i > 0 && at[i] - at[i - 1] > apart * 1.3f)
            {
                var steps = (int)MathF.Ceiling((at[i] - at[i - 1]) / apart);
                for (var k = 1; k < steps; k++)
                {
                    var distance = float.Lerp(at[i - 1], at[i], k / (float)steps);
                    var (on, _) = PointAt(distance);
                    points.Add(on with { Y = Wanted(distance) });
                }
            }
            points.Add(old[i] with { Y = MathF.Max(old[i].Y, Wanted(at[i])) });
        }
        if (!Matrix4x4.Invert(Entity.Transform.WorldMatrix(), out var inverse)) return false;
        spline.Points = [.. points.Select(p => Vector3.Transform(p, inverse))];
        Rebuild();
        return true;
    }

    // ---------------------------------------------------------------- the structure

    void BuildStructure()
    {
        _structure = null;
        _deck = ([], []);
        if (_spans.Length == 0) return;
        var terrains = Terrains().ToArray();
        var half = MathF.Max(Width, 0.01f) / 2;
        var edge = half + MathF.Max(Shoulder, 0);
        var outer = edge + FringeWidth + 0.05f;
        var depth = MathF.Max(DeckDepth, 0.3f);
        var b = new MeshBuilder();
        var deck = new List<Vector3>();
        var deckIndices = new List<int>();
        var others = Entity?.Scene?.Active<Road>().Where(r => r != this && r.Enabled).ToArray() ?? [];

        foreach (var span in _spans)
        {
            // The rows of the span, its ends exactly where it starts and stops, clipped to what a junction leaves.
            var (from, to) = (MathF.Max(span.From, _trim.Start), MathF.Min(span.To, _length - _trim.End));
            if (to - from < 1) continue;
            var rows = RowsBetween(from, to);
            var count = rows.Length;
            Vector3 At(int r, float across, float up)
            {
                var row = rows[r];
                var right = Vector3.Normalize(Vector3.Cross(row.Direction, Vector3.UnitY));
                var y = row.Centre.Y + Lift + SurfaceOffset(Math.Clamp(across, -edge, edge), row.Bank, row.Distance) + up;
                var p = row.Centre + right * across;
                return new Vector3(p.X, y, p.Z) - _anchor;
            }

            // A strip along the span between two lines of the cross-section; the face looks to the right of going along it from a to b (see each use).
            void Strip((float Across, float Up) a, (float Across, float Up) c)
            {
                for (var r = 0; r < count - 1; r++)
                    b.AddFlatQuad(At(r, a.Across, a.Up), At(r, c.Across, c.Up), At(r + 1, c.Across, c.Up), At(r + 1, a.Across, a.Up));
            }

            var top = -0.12f;   // the deck's upper face is just under the road's surface
            Strip((-outer, -depth), (-outer, top));                         // left fascia
            Strip((outer, top), (outer, -depth));                           // right fascia
            Strip((outer, -depth), (-outer, -depth));                       // underside
            Strip((-outer, top), (-edge - 0.3f, top));                      // the ledges under the road's edge
            Strip((edge + 0.3f, top), (outer, top));
            if (ParapetHeight > 0.05f)
                foreach (var side in (int[])[-1, 1])
                {
                    var (inner, far) = (side * (edge + 0.12f), side * (edge + 0.45f));
                    var (low, high) = side > 0 ? (inner, far) : (far, inner);
                    Strip((low, top), (low, ParapetHeight));               // the face on its left
                    Strip((low, ParapetHeight), (high, ParapetHeight));    // the coping
                    Strip((high, ParapetHeight), (high, top));             // the face on its right
                    // Its ends.
                    foreach (var (r, forward) in ((int, bool)[])[(0, false), (count - 1, true)])
                    {
                        var (p, q, s, t) = (At(r, low, top), At(r, high, top), At(r, high, ParapetHeight), At(r, low, ParapetHeight));
                        if (forward) b.AddFlatQuad(q, p, t, s); else b.AddFlatQuad(p, q, s, t);
                    }
                }
            // The ends of the deck.
            b.AddFlatQuad(At(0, -outer, -depth), At(0, outer, -depth), At(0, outer, top), At(0, -outer, top));
            b.AddFlatQuad(At(count - 1, outer, -depth), At(count - 1, -outer, -depth), At(count - 1, -outer, top), At(count - 1, outer, top));

            // Abutments where it leaves the land, and piers between them down to the ground (or the bed).
            void Support(float distance, float along, float across, bool cap)
            {
                var (point, direction) = PointAt(distance);
                var forward = Vector3.Normalize(direction with { Y = 0 });
                var right = Vector3.Normalize(Vector3.Cross(forward, Vector3.UnitY));
                var ground = float.MaxValue;
                foreach (var side in (float[])[-1, 0, 1])
                    if (GroundUnder(terrains, point.X + right.X * across / 2 * side, point.Z + right.Z * across / 2 * side) is { } g) ground = MathF.Min(ground, g);
                var under = point.Y + Lift - depth;
                if (ground == float.MaxValue || under - ground < 0.3f) return;
                Block(b, point - _anchor, forward, right, along, across, ground - 1.2f - _anchor.Y, under - (cap ? 0.5f : 0) - _anchor.Y);
                if (cap) Block(b, point - _anchor, forward, right, along * 1.5f, outer * 1.9f, under - 0.5f - _anchor.Y, under + 0.02f - _anchor.Y);
            }
            Support(MathF.Min(from + 0.9f, to), 1.8f, outer * 2 + 0.3f, cap: false);
            Support(MathF.Max(to - 0.9f, from), 1.8f, outer * 2 + 0.3f, cap: false);
            var bays = Math.Max((int)MathF.Round((to - from) / MathF.Max(PierSpacing, 6)), 1);
            for (var k = 1; k < bays; k++)
            {
                var d = from + (to - from) * k / bays;
                var (point, _) = PointAt(d);
                if (others.Any(r => r.Contains(point, includeShoulder: true))) continue;   // not in another road
                Support(d, 1.3f, MathF.Max(outer * 0.9f, 2), cap: true);
            }

            // What physics drives on: the surface across the carriageway and shoulders, a little past each end, and the parapets.
            void Solid(float acrossA, float upA, float acrossB, float upB)
            {
                for (var r = 0; r < count - 1; r++)
                {
                    var first = deck.Count;
                    deck.AddRange([At(r, acrossA, upA) + _anchor, At(r, acrossB, upB) + _anchor, At(r + 1, acrossB, upB) + _anchor, At(r + 1, acrossA, upA) + _anchor]);
                    deckIndices.AddRange([first, first + 1, first + 2, first, first + 2, first + 3]);
                }
            }
            var solid = edge + 0.12f;
            Solid(-solid, 0, 0, 0);
            Solid(0, 0, solid, 0);
            if (ParapetHeight > 0.05f)
            {
                Solid(-solid, ParapetHeight, -solid, 0);       // facing into the road
                Solid(solid, 0, solid, ParapetHeight);
            }
        }
        if (b.TriangleCount == 0) return;
        _structure = b.ToMesh("Bridge");
        _deck = ([.. deck], [.. deckIndices]);
    }

    /// <summary>A box squared to the road: <paramref name="along"/> by <paramref name="across"/> metres round <paramref name="centre"/>'s x and z, from one height to another.</summary>
    static void Block(MeshBuilder b, Vector3 centre, Vector3 forward, Vector3 right, float along, float across, float bottom, float top)
    {
        if (top - bottom < 0.05f) return;
        Vector3 P(float r, float f, float y) => new Vector3(centre.X, y, centre.Z) + right * (r * across / 2) + forward * (f * along / 2);
        b.AddFlatQuad(P(1, 1, bottom), P(-1, 1, bottom), P(-1, 1, top), P(1, 1, top));        // ahead
        b.AddFlatQuad(P(-1, -1, bottom), P(1, -1, bottom), P(1, -1, top), P(-1, -1, top));    // behind
        b.AddFlatQuad(P(1, -1, bottom), P(1, 1, bottom), P(1, 1, top), P(1, -1, top));        // right
        b.AddFlatQuad(P(-1, 1, bottom), P(-1, -1, bottom), P(-1, -1, top), P(-1, 1, top));    // left
        b.AddFlatQuad(P(-1, -1, top), P(1, -1, top), P(1, 1, top), P(-1, 1, top));            // top
    }
}
