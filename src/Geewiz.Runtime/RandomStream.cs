using System.Numerics;

namespace Geewiz;

/// <summary>A small deterministic random stream. The same seed and calls always produce the same results on every platform.</summary>
public sealed class RandomStream(ulong seed)
{
    ulong _state = seed + 0x9E3779B97F4A7C15UL;
    public ulong State { get => _state; set => _state = value == 0 ? 0x9E3779B97F4A7C15UL : value; }

    ulong Next64()
    {
        var z = (_state += 0x9E3779B97F4A7C15UL);
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }

    public int Int(int exclusiveMax) => exclusiveMax <= 0 ? 0 : (int)(Next64() % (uint)exclusiveMax);
    public int Int(int minInclusive, int maxExclusive) => maxExclusive <= minInclusive ? minInclusive : minInclusive + Int(maxExclusive - minInclusive);
    public float Value() => (Next64() >> 40) * (1f / (1u << 24));
    public float Range(float min, float max) => min + (max - min) * Value();
    public bool Chance(float probability) => Value() < Math.Clamp(probability, 0, 1);
    public int Sign() => (Next64() & 1) == 0 ? -1 : 1;
    public Vector2 InsideCircle()
    {
        var angle = Range(0, MathF.Tau); var radius = MathF.Sqrt(Value());
        return new(MathF.Cos(angle) * radius, MathF.Sin(angle) * radius);
    }
    public Vector3 OnSphere()
    {
        var z = Range(-1, 1); var angle = Range(0, MathF.Tau); var radius = MathF.Sqrt(1 - z * z);
        return new(radius * MathF.Cos(angle), z, radius * MathF.Sin(angle));
    }
    public Vector3 InsideSphere() => OnSphere() * MathF.Cbrt(Value());
    public Vector3 InsideBox(Vector3 halfExtents) => new(Range(-halfExtents.X, halfExtents.X), Range(-halfExtents.Y, halfExtents.Y), Range(-halfExtents.Z, halfExtents.Z));
    public T Pick<T>(IReadOnlyList<T> values) => values.Count == 0 ? throw new InvalidOperationException("Can't pick from an empty list.") : values[Int(values.Count)];
    public void Shuffle<T>(IList<T> values)
    {
        for (var i = values.Count - 1; i > 0; i--) { var j = Int(i + 1); (values[i], values[j]) = (values[j], values[i]); }
    }
    public T Weighted<T>(IEnumerable<(T Item, float Weight)> values)
    {
        var choices = values.Where(v => v.Weight > 0).ToList();
        var total = choices.Sum(v => v.Weight);
        if (total <= 0) throw new InvalidOperationException("Weighted choice needs at least one positive weight.");
        var roll = Range(0, total);
        foreach (var choice in choices) if ((roll -= choice.Weight) <= 0) return choice.Item;
        return choices[^1].Item;
    }
}
