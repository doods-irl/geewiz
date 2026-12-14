namespace Geewiz;

/// <summary>Choosing how much detail to spend on something, without flickering between levels.</summary>
public static class LevelOfDetail
{
    /// <summary>
    /// Which level to use at <paramref name="distance"/>: level 0 is the most detailed and <paramref name="thresholds"/> are the distances where each next level starts.
    /// <paramref name="current"/> is last frame's level; the switch needs <paramref name="hysteresis"/> (a share of the threshold) of extra travel in either direction, so an object right
    /// at a boundary doesn't change every frame.
    /// </summary>
    public static int Select(float distance, int current, IReadOnlyList<float> thresholds, float hysteresis = .1f)
    {
        var level = Math.Clamp(current, 0, thresholds.Count);
        while (level < thresholds.Count && distance > thresholds[level] * (1 + hysteresis)) level++;
        while (level > 0 && distance < thresholds[level - 1] * (1 - hysteresis)) level--;
        return level;
    }

    /// <summary>How much of the view's height something of <paramref name="radius"/> fills at <paramref name="distance"/> (0..1 and more): a distance-independent measure of how much detail it deserves.</summary>
    public static float ScreenCoverage(float radius, float distance, float fieldOfViewDegrees)
    {
        var half = MathF.Tan(float.DegreesToRadians(Math.Clamp(fieldOfViewDegrees, 1, 179)) * .5f);
        return radius / MathF.Max(distance * half, 1e-4f);
    }

    /// <summary>A 0..1 fade for a cross-fade between levels: 0 well inside, 1 at the far end, spread over <paramref name="fadeDistance"/> before <paramref name="end"/>.</summary>
    public static float Fade(float distance, float end, float fadeDistance) => Maths.InverseLerp(end - fadeDistance, end, distance);
}
