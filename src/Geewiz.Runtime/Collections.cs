namespace Geewiz;

/// <summary>A bounded reusable object pool.</summary>
public sealed class ObjectPool<T>(Func<T> create, Action<T>? reset = null, int maximum = 1024) where T : class
{
    readonly Stack<T> _free = [];
    readonly HashSet<T> _leased = new(ReferenceEqualityComparer.Instance);
    public int Available => _free.Count;
    public int Leased => _leased.Count;
    public T Get() { var value = _free.TryPop(out var found) ? found : create(); _leased.Add(value); return value; }
    public bool Return(T value)
    {
        if (!_leased.Remove(value)) return false;
        reset?.Invoke(value); if (_free.Count < maximum) _free.Push(value); return true;
    }
    public void Clear() { _free.Clear(); _leased.Clear(); }
}

/// <summary>A fixed-capacity first-in/first-out history; adding when full discards the oldest value.</summary>
public sealed class RingBuffer<T> : IReadOnlyList<T>
{
    readonly T[] _items; int _start;
    public RingBuffer(int capacity) => _items = new T[Math.Max(1, capacity)];
    public int Capacity => _items.Length;
    public int Count { get; private set; }
    public T this[int index] => index < 0 || index >= Count ? throw new ArgumentOutOfRangeException(nameof(index)) : _items[(_start + index) % Capacity];
    public void Add(T value)
    {
        if (Count < Capacity) _items[(_start + Count++) % Capacity] = value;
        else { _items[_start] = value; _start = (_start + 1) % Capacity; }
    }
    public void Clear() { Array.Clear(_items); _start = Count = 0; }
    public IEnumerator<T> GetEnumerator() { for (var i = 0; i < Count; i++) yield return this[i]; }
    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
}
