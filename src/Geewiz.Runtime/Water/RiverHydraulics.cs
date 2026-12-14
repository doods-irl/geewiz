using System.Numerics;

namespace Geewiz;

/// <summary>A stretch of a river as the water would run it: where, how wide and deep the water is there, how fast it goes, and how much passes (cubic metres a second).</summary>
public readonly record struct RiverReach(Vector3 At, float Width, float Depth, float Speed, float Flow);

/// <summary>
/// How wide, deep and fast a river runs along its course. At each place the ground is measured across the stream, and the water level is found at which that cross-section,
/// on that slope, carries the water coming down (Manning's equation). So a river is narrow, deep and quick where it drops through a gully, and spreads wide and slow where
/// the ground flattens out; it swells where tributaries feed it.
/// </summary>
public static class RiverHydraulics
{
    const float Roughness = 0.04f;           // a natural stream bed
    const float Step = 0.75f, Half = 45;      // the cross-section: how finely it is measured, and how far to each side

    /// <summary>
    /// The reaches of a stream along <paramref name="points"/> (world, downstream). <paramref name="flowStart"/> and <paramref name="flowEnd"/> are the cubic metres a second
    /// at its ends (growing evenly between in the square root, as catchments do); <paramref name="spacing"/> how far apart the reaches are.
    /// </summary>
    public static List<RiverReach> Solve(Terrain terrain, IReadOnlyList<Vector3> points, float flowStart, float flowEnd, float spacing = 4)
    {
        var result = new List<RiverReach>();
        if (points.Count < 2 || terrain.Entity is null) return result;
        var along = new float[points.Count];
        for (var i = 1; i < points.Count; i++) along[i] = along[i - 1] + Vector3.Distance(points[i - 1], points[i]);
        var length = along[^1];
        if (length < 0.5f) return result;
        var count = Math.Clamp((int)MathF.Ceiling(length / MathF.Max(spacing, 0.5f)) + 1, 2, 2000);

        var places = new Vector3[count];
        var segment = 0;
        for (var k = 0; k < count; k++)
        {
            var d = length * k / (count - 1);
            while (segment < points.Count - 2 && along[segment + 1] < d) segment++;
            var span = along[segment + 1] - along[segment];
            places[k] = Vector3.Lerp(points[segment], points[segment + 1], span > 1e-4f ? Math.Clamp((d - along[segment]) / span, 0, 1) : 0);
        }
        var between = length / (count - 1);

        Span<float> section = stackalloc float[(int)(Half * 2 / Step) + 1];
        for (var k = 0; k < count; k++)
        {
            var ahead = places[Math.Min(k + 3, count - 1)];
            var behind = places[Math.Max(k - 3, 0)];
            var way = new Vector2(ahead.X - behind.X, ahead.Z - behind.Z);
            var run = MathF.Max(way.Length(), 0.1f);
            way /= run;
            var slope = Math.Clamp((behind.Y - ahead.Y) / run, 0.001f, 0.6f);
            var across = new Vector2(-way.Y, way.X);
            var flow = MathF.Pow(Maths.Lerp(MathF.Sqrt(MathF.Max(flowStart, 0.01f)), MathF.Sqrt(MathF.Max(flowEnd, 0.01f)), k / (float)(count - 1)), 2);

            var middle = section.Length / 2;
            for (var s = 0; s < section.Length; s++)
            {
                var offset = (s - middle) * Step;
                section[s] = terrain.HeightAt(new Vector3(places[k].X + across.X * offset, 0, places[k].Z + across.Y * offset));
            }
            // The bed: the lowest ground near the course.
            var low = middle;
            for (var s = Math.Max(middle - 6, 0); s <= Math.Min(middle + 6, section.Length - 1); s++)
                if (section[s] < section[low]) low = s;

            // The water level that carries the flow: rise until it does.
            var (shallow, deep) = (0.02f, 8f);
            for (var round = 0; round < 24; round++)
            {
                var h = (shallow + deep) / 2;
                var (area, wetted, _, _) = Filled(section, low, section[low] + h);
                var carries = area <= 0 ? 0 : area * MathF.Pow(area / MathF.Max(wetted, 0.01f), 2f / 3) * MathF.Sqrt(slope) / Roughness;
                if (carries > flow) deep = h;
                else shallow = h;
            }
            var depth = (shallow + deep) / 2;
            var (wetArea, _, left, right) = Filled(section, low, section[low] + depth);
            var top = (right - left + 1) * Step;
            // A river keeps some shape of its own: on a table-flat floor it doesn't spread without end, nor in a slot pinch to nothing.
            var usual = 3.5f * MathF.Sqrt(flow) + 1;
            var width = Math.Clamp(top, usual * 0.45f, usual * 2.2f);
            var carried = MathF.Max(wetArea, 0.05f);
            result.Add(new RiverReach(places[k], width, Math.Clamp(carried / MathF.Max(width, 0.5f) * 1.5f, 0.15f, 6), flow / carried, flow));
        }

        // Eased along the stream, so it swells and narrows rather than jumping from section to section.
        for (var pass = 0; pass < 2; pass++)
        {
            var was = result.ToArray();
            for (var k = 1; k < result.Count - 1; k++)
                result[k] = was[k] with { Width = (was[k - 1].Width + was[k].Width * 2 + was[k + 1].Width) / 4, Depth = (was[k - 1].Depth + was[k].Depth * 2 + was[k + 1].Depth) / 4 };
        }
        return result;

        static (float Area, float Wetted, int Left, int Right) Filled(ReadOnlySpan<float> section, int low, float level)
        {
            int left = low, right = low;
            while (left > 0 && section[left - 1] < level) left--;
            while (right < section.Length - 1 && section[right + 1] < level) right++;
            var (area, wetted) = (0f, 0f);
            for (var s = left; s <= right; s++)
            {
                area += MathF.Max(level - section[s], 0) * Step;
                wetted += s == left ? Step : MathF.Sqrt(Step * Step + (section[s] - section[s - 1]) * (section[s] - section[s - 1]));
            }
            return (area, wetted, left, right);
        }
    }
}
