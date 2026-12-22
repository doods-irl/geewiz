using System.Numerics;
using System.Text.Json.Serialization;

namespace Geewiz;

public sealed partial class River
{
    public bool TraceFromSpring { get; set; }
    Spline? _spring;
    Spline? ChannelPath => TraceFromSpring ? (HasRunoff ? _spring : null) : Entity?.Get<Spline>();

    // Follow spill receivers to the outlet. The temporary curve is just for
    // interpolation. No spline is added to the scene or written to disk.
    internal int TraceOutlet(Hydrology grid, float[] spill, Terrain land)
    {
        var world = Entity!.Transform.WorldMatrix();
        var at = Vector3.Transform(world.Translation, grid.Inverse);
        if (Math.Abs(at.X) > grid.Half.X || Math.Abs(at.Z) > grid.Half.Y ||
            !Matrix4x4.Invert(world, out var inverse)) return -1;
        int cell = grid.Nearest(at.X, at.Z);
        if (grid.Receiver[cell] < 0) return -1;
        List<Vector3> points = [];
        var local = grid.World * inverse;
        while (true)
        {
            var xz = points.Count == 0 ? new Vector2(at.X, at.Z) : grid.At(cell);
            points.Add(Vector3.Transform(new(xz.X, spill[cell] + Math.Clamp(Depth * .35f, .05f, .6f), xz.Y), local));
            if (grid.Receiver[cell] < 0) break;
            cell = grid.Receiver[cell];
        }
        // Soften the eight grid directions without cutting through high ground.
        // Preserve both endpoints and the downstream spill levels.
        for (int pass = 0; pass < 4; pass++)
        {
            var original = points.ToArray();
            for (int i = 1; i < points.Count - 1; i++)
            {
                var average = (original[i-1] + 2 * original[i] + original[i+1]) * .25f;
                average.Y = original[i].Y;
                var atWorld = Vector3.Transform(average, world);
                if (land.HeightAt(atWorld) < atWorld.Y - .02f) points[i] = average;
            }
        }
        _spring = new Spline { Points = points };
        Rebuild();
        return cell;
    }

    public bool FollowValley { get; set; }

    /// <summary>
    /// End the water where the ground rises above it, on each side separately, within the width the profile allows. The ribbon then
    /// follows the channel the terrain actually has (wide over a flat bed, narrow in a cleft, one-sided at a point bar) and ground
    /// never shows through its edges.
    /// </summary>
    public bool FitToBanks { get; set; }
    public float FloodplainReach { get; set; } = 12;
    public float BankHeight { get; set; } = 0.35f;
    public bool DeflectAroundRocks { get; set; } = true;

    // A rating curve partitions extra discharge into width, depth and speed.
    // Discrete stages avoid rebuilding the ribbon for tiny gauge fluctuations.
    [JsonIgnore, Hide] public float Rise => HasRunoff ? _stage : 0;
    [JsonIgnore, Hide] public float WettedWidth => Width * (1 + 0.35f * Rise / Math.Max(0.1f, Depth));
    [JsonIgnore, Hide] public float WettedDepth => Depth + Rise;
    float _stage;
    float[] _left = [], _right = [];
    Terrain? _ground;
    readonly record struct Stone(Vector3 Centre, float Radius);
    readonly List<Stone> _stones = [];
    River? _receiver;
    int _joinRow;

    void UpdateStage()
    {
        float ratio = RunoffDischarge / (Section * Math.Max(0.4f, Speed));
        float rise = Math.Min(3, Math.Max(0.1f, Depth) * (MathF.Pow(1 + ratio, 0.42f) - 1));
        if (Math.Abs(rise - _stage) < 0.035f && rise > 0) return;
        float stage = MathF.Round(rise * 20) / 20;
        if (stage == _stage) return;
        _stage = stage;
        Rebuild();
    }

    static Vector3 Across(Row row) => new(-row.Flow.Z, 0, row.Flow.X);

    // The authored spline constrains the corridor. Sample the low side of
    // each section and smooth the offsets over a channel width before use.
    void FollowBed(Row[] rows, Matrix4x4 world)
    {
        if (!FollowValley || _ground == null) return;
        var shifts = new Vector3[rows.Length];
        for (int i = 1; i < rows.Length - 1; i++)
        {
            var row = rows[i];
            var step = Across(row) * (row.HalfWidth / 5);
            float best = float.PositiveInfinity;
            for (int k = -4; k <= 4; k++)
            {
                var p = Vector3.Transform(row.Centre + k * step, world);
                if (!_ground.Contains(p)) continue;
                float score = _ground.HeightAt(p) + k * k * 0.025f * Math.Max(0.2f, Depth);
                if (score >= best) continue;
                best = score;
                shifts[i] = k * step;
            }
        }
        for (int i = 1; i < rows.Length - 1; i++)
        {
            int range = Math.Clamp((int)(rows[i].HalfWidth / Math.Max(Detail, .05f)), 2, 48);
            Vector3 offset = default;
            for (int k = -range; k <= range; k++)
                if (i+k >= 0 && i+k < rows.Length) offset += shifts[i+k] * (range + 1 - Math.Abs(k));
            float fade = Math.Min(1, Math.Min(i, rows.Length - 1 - i) / (float)range);
            rows[i] = rows[i] with { Centre = rows[i].Centre + offset * (fade / ((range+1)*(range+1))) };
        }
        SetDirections(rows);
    }

    float Bank(Row row, int sign, Matrix4x4 world)
    {
        float half = row.HalfWidth;
        if (_ground == null || Rise <= BankHeight || FloodplainReach <= 0) return half;
        // Only connected low ground is flooded. Stop at the first levee.
        float reach = Math.Min(FloodplainReach, (Rise - BankHeight) * 16);
        float step = Math.Max(0.25f, reach / 32);
        for (float d = step; d <= reach; d += step)
        {
            var p = Vector3.Transform(row.Centre + Across(row) * ((row.HalfWidth + d) * sign), world);
            if (!_ground.Contains(p) || _ground.HeightAt(p) >= p.Y) break;
            half = row.HalfWidth + d;
        }
        return half;
    }

    // Where the water surface meets the ground on one side of a row, searching out from the centre no further than the limit.
    // A row whose centre is dry has no water.
    float Fit(Row row, int sign, Matrix4x4 world, float limit)
    {
        if (!FitToBanks || _ground == null) return limit;
        var centre = Vector3.Transform(row.Centre, world);
        if (!_ground.Contains(centre)) return limit;
        float level = centre.Y;
        var ground = _ground;
        float below(float d) => level - ground.HeightAt(Vector3.Transform(row.Centre + Across(row) * (d * sign), world));
        float last = below(0);
        if (last <= 0) return 0;
        float step = Math.Clamp(limit / 24, .1f, .5f), at = 0;
        while (at < limit)
        {
            float next = Math.Min(limit, at + step), here = below(next);
            if (here <= 0) return at + (next - at) * last / Math.Max(1e-4f, last - here);
            (at, last) = (next, here);
        }
        return limit;
    }

    void ShapeChannel()
    {
        var world = Entity!.Transform.WorldMatrix();
        var scene = Entity.Scene;
        _ground = scene?.Active<Terrain>().FirstOrDefault(t => t.Enabled && t.Contains(Vector3.Transform(_rows[0].Centre, world)));
        FollowBed(_rows, world);
        // Estimate the cross section from a chord spanning the bend. A
        // one-row tangent swings too abruptly at closely spaced spline keys.
        for (int i = 1; i < _rows.Length - 1; i++)
        {
            int reach = Math.Clamp((int)MathF.Ceiling(_rows[i].HalfWidth / Math.Max(.05f, Detail)), 1, 64);
            int span = Math.Min(reach, Math.Min(i, _rows.Length - 1 - i));
            var chord = _rows[i+span].Centre - _rows[i-span].Centre;
            chord.Y = 0;
            if (chord.LengthSquared() > .0001f && Vector3.Dot(chord, _rows[i].Flow) > 0)
                _rows[i] = _rows[i] with { Flow = Vector3.Normalize(chord) };
        }
        _left = new float[_rows.Length];
        _right = new float[_rows.Length];
        for (int i = 0; i < _rows.Length; i++)
        {
            var row = _rows[i];
            _left[i] = Fit(row, -1, world, Bank(row, -1, world));
            _right[i] = Fit(row, 1, world, Bank(row, 1, world));
            if (i == 0) continue;
            // At a bend the inner bank cannot extend through the intersection
            // of neighbouring cross sections. Limit only the turning side.
            var prev = _rows[i-1];
            var delta = row.Centre - prev.Centre;
            float turn = Vector3.Dot(Across(prev), row.Flow);
            if (Math.Abs(turn) < 1e-5f) continue;
            var edge = turn > 0 ? _right : _left;
            float limit = .93f * Math.Max(0, Math.Min(Vector3.Dot(delta, prev.Flow), Vector3.Dot(delta, row.Flow))) / Math.Abs(turn);
            edge[i] = Math.Min(edge[i], limit);
            edge[i-1] = Math.Min(edge[i-1], limit);
        }
        foreach (var edge in new[] { _left, _right })
        {
            for (int i = 1; i < edge.Length; i++)
                edge[i] = Math.Min(edge[i], edge[i-1] + (_rows[i].Distance - _rows[i-1].Distance) * .65f);
            for (int i = edge.Length - 2; i >= 0; i--)
                edge[i] = Math.Min(edge[i], edge[i+1] + (_rows[i+1].Distance - _rows[i].Distance) * .65f);
        }
        _stones.Clear();
        _receiver = null;
        if (scene == null || !Matrix4x4.Invert(world, out var inverse)) return;
        if (DeflectAroundRocks) GatherStones(scene, world, inverse);
        var mouth = Vector3.Transform(_rows[^1].Centre, world);
        // Strict width order prevents circular preparation at tributary joins.
        foreach (var r in scene.Active<River>())
            if (r.Enabled && r.Width > Width && r.Contains(mouth) &&
                Math.Abs(r.HeightAt(mouth) - mouth.Y) < 2 && (_receiver == null || r.Width > _receiver.Width))
            {
                _receiver = r;
                r.Locate(mouth, out _joinRow, out _, out _, out _);
            }
    }

    void GatherStones(Scene scene, Matrix4x4 world, Matrix4x4 inverse)
    {
        void Add(Mesh mesh, Matrix4x4 transform, int first = 0, int last = int.MaxValue)
        {
            var bounds = mesh.Bounds;
            var p = Vector3.Transform(bounds.Center, transform);
            if (!LocatePrepared(p, out int row, out float u, out float side, out float half, first, last)) return;
            var size = bounds.Max - bounds.Min;
            float radius = .46f * Math.Max(size.X * new Vector3(transform.M11, transform.M12, transform.M13).Length(), size.Z * new Vector3(transform.M31, transform.M32, transform.M33).Length());
            var local = Vector3.Transform(p, inverse);
            float y = float.Lerp(_rows[row].Centre.Y, _rows[row+1].Centre.Y, u);
            float height = size.Y * new Vector3(transform.M21, transform.M22, transform.M23).Length();
            if (radius < .18f || side > half + radius || Math.Abs(y-local.Y) > height * .55f) return;
            _stones.Add(new Stone(local, radius));
        }
        foreach (var group in scene.Active<PaintedInstances>())
        {
            if (!group.Enabled) continue;
            var data = group.Items;
            var seen = new HashSet<int>();
            var meshes = new Dictionary<int, Mesh>();
            for (int i = 0; i < _rows.Length; i += 16)
            {
                float range = _rows[Math.Min(i+16, _rows.Length-1)].Distance - _rows[i].Distance + WettedWidth * .5f + 8;
                foreach (int k in data.Near(Vector3.Transform(_rows[i].Centre, world), range))
                {
                    if (!seen.Add(k)) continue;
                    var item = data.Items[k];
                    if ((uint)item.Brush >= group.Palette.Count) continue;
                    var brush = group.Palette[item.Brush];
                    if (brush.Grows || brush.Tree != null) continue;
                    if (!meshes.TryGetValue(item.Brush, out var mesh)) meshes[item.Brush] = mesh = brush.Mesh();
                    int pad = Math.Clamp((int)MathF.Ceiling(range / Math.Max(.05f, Detail)), 16, _rows.Length + 16);
                    Add(mesh, item.World, Math.Max(0, i-pad), i+16+pad);
                }
            }
        }
        foreach (var mesh in scene.Active<MeshRenderer>())
            if (mesh.Enabled && mesh.Entity!.Get<Collider>() is { Enabled: true } && mesh.Entity.Get<Rigidbody>() == null)
                Add(mesh.Mesh(), mesh.Entity.Transform.WorldMatrix());
    }

    // A rounded obstacle diverts the approaching current, with slower,
    // turbulent water in a tapered wake downstream.
    Vector3 Deflect(Vector3 p, Vector3 flow, out float foam, out float offset)
    {
        foam = offset = 0;
        Vector3 right = new(-flow.Z, 0, flow.X);
        float drift = 0, speed = 1;
        foreach (var rock in _stones)
        {
            var d = p - rock.Centre;
            if (Math.Abs(d.X) > 7 * rock.Radius || Math.Abs(d.Z) > 7 * rock.Radius) continue;
            float x = Vector3.Dot(d, right) / rock.Radius, z = Vector3.Dot(d, flow) / rock.Radius;
            float r2 = x*x + z*z;
            float bow = Math.Clamp(1 - r2 / 10, 0, 1);
            float wake = Math.Clamp(1 - Math.Abs(x) / (1 + .16f * Math.Max(z, 0)), 0, 1) * Math.Clamp(1 - z/6, 0, 1) * Math.Clamp(z, 0, 1);
            drift += Math.Clamp(-x*z, -1, 1) * bow;
            speed *= Math.Clamp((r2 - .65f) * 2, 0, 1) * (1 - wake * .75f);
            offset -= Math.Clamp(x, -1, 1) * rock.Radius * bow;
            foam = Math.Max(foam, Math.Max(bow * bow * Math.Clamp(1 - z*.38f, .3f, 1), wake));
        }
        return Vector3.Normalize(flow + right * drift) * speed;
    }
}
