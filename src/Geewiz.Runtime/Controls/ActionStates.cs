namespace Geewiz;

/// <summary>How long each action has been held and when it was last pressed, for one player: what tapping, holding, double taps and toggles are told apart by.</summary>
sealed class ActionStates
{
    public sealed class State
    {
        /// <summary>Held now and last frame (as the controls are), and switched on now and last frame (for a toggle).</summary>
        public bool Down, WasDown, On, WasOn, Used = true, Second;
        public double Pressed = double.NegativeInfinity, First = double.NegativeInfinity;
        public float For, WasFor;
    }

    readonly Dictionary<string, State> _states = new(StringComparer.OrdinalIgnoreCase);

    public State Of(string action) => _states.TryGetValue(action, out var state) ? state : _states[action] = new State();

    public void Step(string action, bool down, double now, float seconds, float doubleTap)
    {
        var state = Of(action);
        (state.WasDown, state.WasOn, state.WasFor) = (state.Down, state.On, state.For);
        state.Down = down;
        state.For = down && state.WasDown ? state.For + seconds : 0;
        state.Second = false;
        if (!down || state.WasDown) return;
        state.Second = now - state.First <= doubleTap;
        state.First = state.Second ? double.NegativeInfinity : now;     // (a third quick press isn't another double tap)
        state.Pressed = now;
        state.On = !state.On;
        state.Used = false;
    }
}
