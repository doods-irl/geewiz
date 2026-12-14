namespace Geewiz;

public enum ModifierKind
{
    /// <summary>Added to the base value (+5 damage).</summary>
    Add,
    /// <summary>Percentages that add together before applying (+10% and +20% make +30%).</summary>
    PercentAdd,
    /// <summary>Multiplies the result, each on its own (×1.5 then ×2 is ×3).</summary>
    Multiply,
}

/// <summary>One change to a <see cref="Stat"/>: a buff, a debuff, an item's bonus.</summary>
public sealed class StatModifier(ModifierKind kind, float value, object? source = null, float duration = 0)
{
    public ModifierKind Kind { get; } = kind;
    public float Value { get; } = value;

    /// <summary>Who or what applied it (an item, a spell), so everything from one source can be removed at once.</summary>
    public object? Source { get; } = source;

    /// <summary>Whether it runs out by itself.</summary>
    public bool IsTimed { get; } = duration > 0;

    /// <summary>Seconds left (meaningful only when <see cref="IsTimed"/>).</summary>
    public float Remaining { get; internal set; } = duration;
}

/// <summary>
/// A number that changes by layers of modifiers: health, speed, damage, anything an item or spell can buff. Value = (base + Σ adds) × (1 + Σ percents) × Π multipliers,
/// clamped. The order never depends on which modifier was applied first, and removing a modifier puts things back exactly as they were.
/// </summary>
public sealed class Stat(float baseValue = 0, float min = float.NegativeInfinity, float max = float.PositiveInfinity)
{
    readonly List<StatModifier> _modifiers = [];
    float _base = baseValue;
    float _value = Math.Clamp(baseValue, min, max);

    /// <summary>Raised with the new value whenever it changes.</summary>
    public event Action<float>? Changed;

    public float Base { get => _base; set { _base = value; Refresh(); } }
    public float Value => _value;
    public IReadOnlyList<StatModifier> Modifiers => _modifiers;

    /// <summary>Applies a modifier; keep the result to remove it later. <paramref name="duration"/> 0 means until removed.</summary>
    public StatModifier Add(ModifierKind kind, float value, object? source = null, float duration = 0)
    {
        var modifier = new StatModifier(kind, value, source, duration);
        _modifiers.Add(modifier);
        Refresh();
        return modifier;
    }

    public bool Remove(StatModifier modifier)
    {
        var removed = _modifiers.Remove(modifier);
        if (removed) Refresh();
        return removed;
    }

    /// <summary>Removes everything that came from <paramref name="source"/> (unequipping an item). Returns how many.</summary>
    public int RemoveFrom(object source)
    {
        var removed = _modifiers.RemoveAll(m => ReferenceEquals(m.Source, source) || Equals(m.Source, source));
        if (removed > 0) Refresh();
        return removed;
    }

    /// <summary>Counts down timed modifiers and removes the ones that run out.</summary>
    public void Tick(float deltaTime)
    {
        foreach (var modifier in _modifiers)
            if (modifier.IsTimed) modifier.Remaining -= deltaTime;
        if (_modifiers.RemoveAll(m => m.IsTimed && m.Remaining <= 0) > 0) Refresh();
    }

    void Refresh()
    {
        float add = 0, percent = 0, multiply = 1;
        foreach (var m in _modifiers)
        {
            switch (m.Kind)
            {
                case ModifierKind.Add: add += m.Value; break;
                case ModifierKind.PercentAdd: percent += m.Value; break;
                default: multiply *= m.Value; break;
            }
        }
        var value = Math.Clamp((_base + add) * (1 + percent) * multiply, min, max);
        if (value == _value) return;
        _value = value;
        Changed?.Invoke(value);
    }
}
