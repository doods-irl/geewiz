using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>A point on a <see cref="Curve"/>. <see cref="Linear"/>: the stretch after this key is a straight line instead of a smooth one.</summary>
public readonly record struct CurveKey(float Time, float Value, bool Linear = false);

/// <summary>
/// A value that changes over a 0..1 range (usually "over a lifetime" or "over a distance"): a few keys joined by
/// smooth or straight segments. <c>curve.Evaluate(0.5f)</c> reads it; before the first key and after the last it holds
/// their values. Smooth segments never overshoot their keys, so a curve between 0 and 1 stays between 0 and 1.
/// Use it as a script field to get an editable curve in the Inspector: <c>Curve falloff = Curve.EaseInOut();</c>
/// </summary>
public sealed class Curve : IEquatable<Curve>
{
    /// <summary>Keys in order of time (kept sorted).</summary>
    public List<CurveKey> Keys { get; set; } = [];

    public Curve() { }

    public Curve(IEnumerable<CurveKey> keys) => Keys = [.. keys.OrderBy(k => k.Time)];

    // ---------------------------------------------------------------- ready-made shapes

    /// <summary>The same value everywhere.</summary>
    public static Curve Constant(float value = 1) => new([new(0, value), new(1, value)]);

    /// <summary>Straight from <paramref name="from"/> to <paramref name="to"/>.</summary>
    public static Curve Linear(float from = 0, float to = 1) => new([new(0, from, true), new(1, to, true)]);

    /// <summary>Slow at both ends, quick in the middle (0 to 1).</summary>
    public static Curve EaseInOut() => new([new(0, 0), new(1, 1)]);

    /// <summary>Up to <paramref name="peak"/> in the middle and back down.</summary>
    public static Curve Bell(float peak = 1) => new([new(0, 0), new(0.5f, peak), new(1, 0)]);

    /// <summary>Starts at <paramref name="from"/>, speeds towards <paramref name="to"/> late (quadratic).</summary>
    public static Curve EaseIn(float from = 0, float to = 1) => new([new(0, from), new(0.6f, from + (to - from) * 0.25f), new(1, to)]);

    public Curve Clone() => new(Keys);

    // ---------------------------------------------------------------- reading

    /// <summary>The curve's value at <paramref name="t"/> (clamped to the first and last key). An empty curve is 0.</summary>
    public float Evaluate(float t)
    {
        var keys = Keys;
        if (keys.Count == 0) return 0;
        if (keys.Count == 1 || t <= keys[0].Time) return keys[0].Value;
        if (t >= keys[^1].Time) return keys[^1].Value;

        var i = 0;
        while (i + 2 < keys.Count && t >= keys[i + 1].Time) i++;
        var (a, b) = (keys[i], keys[i + 1]);
        var span = b.Time - a.Time;
        if (span <= 1e-6f) return b.Value;
        var u = (t - a.Time) / span;
        if (a.Linear) return a.Value + (b.Value - a.Value) * u;

        // Monotone cubic Hermite: tangents from neighbouring slopes, limited so the curve never overshoots its keys.
        var slope = (b.Value - a.Value) / span;
        var m0 = Tangent(i) * span;
        var m1 = Tangent(i + 1) * span;
        if (MathF.Abs(slope) < 1e-9f) { m0 = 0; m1 = 0; }
        else
        {
            var (alpha, beta) = (m0 / (slope * span), m1 / (slope * span));
            var limit = alpha * alpha + beta * beta;
            if (limit > 9) { var k = 3 / MathF.Sqrt(limit); m0 *= k; m1 *= k; }
        }
        var (u2, u3) = (u * u, u * u * u);
        return (2 * u3 - 3 * u2 + 1) * a.Value + (u3 - 2 * u2 + u) * m0 + (-2 * u3 + 3 * u2) * b.Value + (u3 - u2) * m1;
    }

    /// <summary>The slope the smooth curve has at key <paramref name="index"/> (0 at a flat top or bottom, and at the ends).</summary>
    float Tangent(int index)
    {
        if (index <= 0 || index >= Keys.Count - 1) return 0;
        var (p, k, n) = (Keys[index - 1], Keys[index], Keys[index + 1]);
        var before = (k.Value - p.Value) / MathF.Max(k.Time - p.Time, 1e-6f);
        var after = (n.Value - k.Value) / MathF.Max(n.Time - k.Time, 1e-6f);
        if (before * after <= 0) return 0; // a peak or a dip stays flat
        return (before + after) / 2;
    }

    [JsonIgnore] public float MinValue => Keys.Count == 0 ? 0 : Keys.Min(k => k.Value);
    [JsonIgnore] public float MaxValue => Keys.Count == 0 ? 0 : Keys.Max(k => k.Value);

    // ---------------------------------------------------------------- editing

    /// <summary>Adds a key at <paramref name="time"/> (0..1) with the value the curve has there now, keeping its shape. Returns its index.</summary>
    public int AddKey(float time)
    {
        time = Math.Clamp(time, 0, 1);
        return AddKey(time, Evaluate(time));
    }

    public int AddKey(float time, float value)
    {
        time = Math.Clamp(time, 0, 1);
        var linear = Keys.Count > 0 && Keys.LastOrDefault(k => k.Time <= time).Linear;
        var index = Keys.FindIndex(k => k.Time > time);
        if (index < 0) index = Keys.Count;
        Keys.Insert(index, new CurveKey(time, value, linear));
        return index;
    }

    /// <summary>Moves a key, keeping it between its neighbours in time. Returns the new index (the same).</summary>
    public void MoveKey(int index, float time, float value)
    {
        var lo = index > 0 ? Keys[index - 1].Time + 0.001f : 0;
        var hi = index < Keys.Count - 1 ? Keys[index + 1].Time - 0.001f : 1;
        Keys[index] = Keys[index] with { Time = Math.Clamp(time, lo, MathF.Max(lo, hi)), Value = value };
    }

    /// <summary>Removes a key unless that would leave fewer than two.</summary>
    public bool RemoveKey(int index)
    {
        if (Keys.Count <= 2 || index < 0 || index >= Keys.Count) return false;
        Keys.RemoveAt(index);
        return true;
    }

    public void SetLinear(int index, bool linear) => Keys[index] = Keys[index] with { Linear = linear };

    // ---------------------------------------------------------------- equality (so an edit that changes nothing isn't an undo step)

    public bool Equals(Curve? other) => other is not null && Keys.SequenceEqual(other.Keys);
    public override bool Equals(object? obj) => Equals(obj as Curve);
    public override int GetHashCode() => Keys.Aggregate(17, (h, k) => HashCode.Combine(h, k));
}
