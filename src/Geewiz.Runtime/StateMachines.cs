namespace Geewiz;

public interface IState<in TContext>
{
    void Enter(TContext context) { }
    void Update(TContext context, float deltaTime) { }
    void Exit(TContext context) { }
}

/// <summary>A typed state machine with guarded transitions and a small stack for temporary states.</summary>
public sealed class StateMachine<TContext>(TContext context)
{
    readonly Dictionary<string, IState<TContext>> _states = new(StringComparer.Ordinal);
    readonly List<(string From, string To, Func<TContext, bool> Guard)> _transitions = [];
    readonly Stack<string> _stack = [];
    public string? CurrentName { get; private set; }
    public IState<TContext>? Current => CurrentName is null ? null : _states[CurrentName];

    public StateMachine<TContext> Add(string name, IState<TContext> state) { _states.Add(name, state); return this; }
    public StateMachine<TContext> Transition(string from, string to, Func<TContext, bool> when) { _transitions.Add((from, to, when)); return this; }
    public void Start(string name) { if (Current is not null) Current.Exit(context); CurrentName = Require(name); Current!.Enter(context); }
    public void Change(string name)
    {
        name = Require(name); if (name == CurrentName) return;
        Current?.Exit(context); CurrentName = name; Current!.Enter(context);
    }
    public void Push(string name) { if (CurrentName is not null) _stack.Push(CurrentName); Change(name); }
    public bool Pop() { if (_stack.Count == 0) return false; Change(_stack.Pop()); return true; }
    public void Update(float deltaTime)
    {
        if (CurrentName is null) return;
        var transition = _transitions.FirstOrDefault(t => (t.From == CurrentName || t.From == "*") && t.Guard(context));
        if (transition != default) Change(transition.To);
        Current?.Update(context, deltaTime);
    }
    string Require(string name) => _states.ContainsKey(name) ? name : throw new KeyNotFoundException($"There's no state called '{name}'.");
}
