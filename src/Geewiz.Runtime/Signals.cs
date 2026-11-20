namespace Geewiz;

public sealed class Subscription(Action unsubscribe) : IDisposable
{
    Action? _unsubscribe = unsubscribe;
    public void Dispose() => Interlocked.Exchange(ref _unsubscribe, null)?.Invoke();
}

/// <summary>A typed event whose subscription is disposable, including one-shot listeners.</summary>
public sealed class Signal<T>
{
    readonly List<Action<T>> _listeners = [];
    public int ListenerCount => _listeners.Count;
    public Subscription Listen(Action<T> listener)
    {
        _listeners.Add(listener); return new Subscription(() => _listeners.Remove(listener));
    }
    public Subscription Once(Action<T> listener)
    {
        Subscription? subscription = null;
        subscription = Listen(value => { subscription!.Dispose(); listener(value); });
        return subscription;
    }
    public void Emit(T value) { foreach (var listener in _listeners.ToArray()) listener(value); }
    public void Clear() => _listeners.Clear();
}

public sealed class Signal
{
    readonly Signal<bool> _inner = new();
    public int ListenerCount => _inner.ListenerCount;
    public Subscription Listen(Action listener) => _inner.Listen(_ => listener());
    public Subscription Once(Action listener) => _inner.Once(_ => listener());
    public void Emit() => _inner.Emit(true);
    public void Clear() => _inner.Clear();
}

/// <summary>Own subscriptions here and dispose them together when their object or screen goes away.</summary>
public sealed class Subscriptions : IDisposable
{
    readonly List<IDisposable> _items = [];
    public T Own<T>(T subscription) where T : IDisposable { _items.Add(subscription); return subscription; }
    public void Dispose() { foreach (var item in _items) item.Dispose(); _items.Clear(); }
}

/// <summary>A value that emits its old and new values only when it actually changes.</summary>
public sealed class ObservableValue<T>(T value, IEqualityComparer<T>? comparer = null)
{
    T _value = value; readonly IEqualityComparer<T> _comparer = comparer ?? EqualityComparer<T>.Default;
    public Signal<(T Before, T After)> Changed { get; } = new();
    public T Value { get => _value; set { if (_comparer.Equals(_value, value)) return; var before = _value; _value = value; Changed.Emit((before, value)); } }
    public static implicit operator T(ObservableValue<T> value) => value.Value;
}
