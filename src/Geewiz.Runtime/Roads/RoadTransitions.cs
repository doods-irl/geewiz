using System.Numerics;
using System.Runtime.CompilerServices;

namespace Geewiz;

public sealed partial class Road
{
    RoadJunction? _first, _last;

    // One endpoint index per scene, refreshed at the same rate as road sampling.
    // Only pairs count. Three or more coincident ends need an actual junction.
    sealed class Ends
    {
        readonly Dictionary<Vector3, (Road First, Road? Second, bool Many)> _ends = [];
        readonly Dictionary<(Road, bool), Vector3> _keys = [];
        long _next;

        public Road? Other(Scene scene, Road road, bool start)
        {
            long now = Environment.TickCount64;
            if (now >= _next || !_keys.ContainsKey((road, start)))
            {
                _ends.Clear();
                _keys.Clear();
                foreach (var r in scene.Active<Road>())
                {
                    if (!r.Enabled || r.Entity?.Get<Spline>() is not { Enabled: true, Closed: false, Points.Count: >= 2 } path) continue;
                    Add(r, true, path.WorldPoint(0));
                    Add(r, false, path.WorldPoint(path.Points.Count - 1));
                }
                _next = now + 100;
            }
            if (!_keys.TryGetValue((road, start), out var key)) return null;
            var pair = _ends[key];
            if (pair.Many || pair.First == pair.Second) return null;
            return road == pair.First ? pair.Second : pair.First;
        }

        void Add(Road road, bool start, Vector3 point)
        {
            // Include elevation so stacked roads do not share their materials.
            var key = Vector3.Round(point * 100);
            _keys[(road, start)] = key;
            if (_ends.TryGetValue(key, out var pair)) _ends[key] = (pair.First, road, pair.Second != null);
            else _ends[key] = (road, null, false);
        }
    }

    static readonly ConditionalWeakTable<Scene, Ends> SceneEnds = new();

    Dictionary<string, float[]> ApproachProperties()
    {
        var properties = LayerProperties(false);
        if (SurfaceFade <= 0 || _length <= 0 || Entity?.Scene is not { } scene || Entity.Get<Spline>() is not { Closed: false }) return properties;
        var start = _trim.Start;
        var end = _length - _trim.End;
        var run = MathF.Min(SurfaceFade, (end - start) * .5f);
        if (run <= 0) return properties;
        Set(true, _first, start);
        Set(false, _last, end);
        return properties;

        void Set(bool first, RoadJunction? junction, float distance)
        {
            var target = junction?.MainRoad;
            bool fadePaint = false;
            if (target is null)
            {
                var other = SceneEnds.GetValue(scene, static _ => new Ends()).Other(scene, this, first);
                if (other is null || other.SurfaceFade <= 0) return;
                if (other.Surface == Surface && other.Tint == Tint && other.Dryness == Dryness && other.Wear == Wear && other.Smoothness == Smoothness) return;
                // Both halves sample the same material in world space at the seam.
                var rank = (JunctionPriority, Width, -(int)Surface, Entity.Id);
                target = rank.CompareTo((other.JunctionPriority, other.Width, -(int)other.Surface, other.Entity!.Id)) > 0 ? this : other;
                fadePaint = !other.Markings || other.Surface is RoadSurface.Dirt or RoadSurface.Cobble || Lanes != other.Lanes;
            }
            else if (target.Surface == Surface && target.Tint == Tint && target.Dryness == Dryness && target.Wear == Wear && target.Smoothness == Smoothness && Surface == RoadSurface.Asphalt) return;

            properties[first ? "StartBlend" : "EndBlend"] = [distance, run, (float)target.Surface, target.Wear];
            properties[first ? "StartFinish" : "EndFinish"] = [target.Tint.X, target.Tint.Y, target.Tint.Z, target.Smoothness];
            properties[first ? "StartDryness" : "EndDryness"] = [Math.Clamp(target.Dryness, 0, 1)];
            if (fadePaint) properties[first ? "StartPaint" : "EndPaint"] = [1];
        }
    }
}
