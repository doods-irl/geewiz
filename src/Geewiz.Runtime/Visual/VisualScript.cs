using System.ComponentModel;
using System.Reflection;
using System.Text.Json;
using Geewiz.Core;

namespace Geewiz;

/// <summary>A graph's variable as one object starts with it.</summary>
[Serializable]
public sealed class VariableSetting
{
    public string name = "";
    public string value = "";
    public Entity? thing;
}

/// <summary>A variable kept in saved games.</summary>
[Serializable]
public sealed class GraphMemory
{
    public string name = "";
    public string value = "";
}

/// <summary>
/// Runs a graph of blocks (a <c>.graph</c> file) on this object, instead of a script. Scripts can talk to it:
/// <code>
/// Get&lt;VisualScript&gt;().Trigger("Open");             // its On Message "Open"
/// Get&lt;VisualScript&gt;().Set("speed", 5);
/// var speed = Get&lt;VisualScript&gt;().Get("speed", 0f);
/// </code>
/// </summary>
[Description("Runs a graph of blocks on this object: behaviour made by joining blocks instead of writing code.")]
public sealed class VisualScript : Script
{
    /// <summary>The graph file, e.g. "Assets/Graphs/Door.graph".</summary>
    [Hide] public string graph = "";

    /// <summary>Variables this object starts with its own value of.</summary>
    [Hide] public List<VariableSetting> settings = [];

    /// <summary>The variables marked Saved, as they are now.</summary>
    [Hide, Saved] public List<GraphMemory> memory = [];

    readonly Dictionary<string, object?> _values = new(StringComparer.Ordinal);
    readonly Dictionary<string, object?> _state = new(StringComparer.Ordinal);
    readonly Dictionary<string, Entity> _named = new(StringComparer.Ordinal);
    readonly List<Flow> _waiting = [];
    readonly HashSet<string> _said = [];
    List<GraphMemory>? _known;
    ProgramRun? _run;
    long _lookAgain;
    int _version;
    string? _file;
    Flow? _spare;      // one that has ended, to use again
    [ThreadStatic] static int _nested;

    /// <summary>The graph as it runs now, or null when there is none.</summary>
    public VisualProgram? Program => _run?.Program;

    // ---------------------------------------------------------------- what scripts can do

    /// <summary>Sets off every On Message block of this name.</summary>
    public void Trigger(string message, object? value = null, Entity? from = null) => Fire("event.message", step => string.Equals(step.Option("message"), message, StringComparison.OrdinalIgnoreCase), value, from);

    /// <summary>A variable's value now, or <paramref name="otherwise"/> when there's no such variable (or it holds something else).</summary>
    public T Get<T>(string variable, T otherwise)
    {
        Ready();
        try { return _values.TryGetValue(variable, out var value) && BlockValues.To(value, typeof(T)) is T found ? found : otherwise; }
        catch (BlockException) { return otherwise; }
    }

    /// <summary>Changes a variable. False when the graph has none of that name.</summary>
    public bool Set(string variable, object? value)
    {
        if (Ready()?.Program.Graph.Variable(variable) is not { } known) return false;
        _values[variable] = BlockValues.To(value, known.Type);
        if (known.Saved) Remember(known);
        return true;
    }

    internal object? Value(string variable)
    {
        if (!_values.TryGetValue(variable, out var value)) throw new BlockException($"{Entity?.Name} has no variable called \"{variable}\".");
        return value is Entity { Scene: null } ? null : value;       // destroyed since
    }

    /// <summary>What a block keeps from one time to the next.</summary>
    internal T? State<T>(Step step) => _state.TryGetValue(step.Block.Id, out var kept) && kept is T value ? value : default;
    internal void State(Step step, object? value) => _state[step.Block.Id] = value;

    internal Entity? Named(string name)
    {
        if (_named.TryGetValue(name, out var known) && known.Scene is not null && known.Name == name) return known;
        if (Find(name) is not { } found) return null;
        return _named[name] = found;
    }

    /// <summary>Forgets everything that is waiting.</summary>
    internal void StopWaiting() => _waiting.Clear();

    // ---------------------------------------------------------------- what the editor shows

    /// <summary>Seconds since a block last ran in the game (null: not yet).</summary>
    public float? SinceRan(string block) => _run is { } run && IndexOf(block) is >= 0 and var i && run.Ran[i] >= 0 ? Time.UnscaledElapsed - run.Ran[i] : null;

    /// <summary>What an output last gave, as text; null when it hasn't yet.</summary>
    public string? LastOf(string block, string output)
    {
        if (_run is not { } run || IndexOf(block) is not (>= 0 and var i) || run.Ran[i] < 0) return null;
        var step = run.Program.Steps[i];
        for (var o = 0; o < step.Shape.Outputs.Count; o++) if (step.Shape.Outputs[o] is { IsFlow: false } port && port.Id == output) return BlockValues.Show(run.Last[step.Slot + o]);
        return null;
    }

    /// <summary>What went wrong in a block the last time it did, or null.</summary>
    public string? ErrorOf(string block) => _run is { } run && IndexOf(block) is >= 0 and var i ? run.Errors[i] : null;

    int IndexOf(string block) => Array.FindIndex(_run!.Program.Steps, s => s.Block.Id == block);

    // ---------------------------------------------------------------- running

    /// <summary>The graph, with this object's variables; a changed file is taken up where it was, with the values it had.</summary>
    ProgramRun? Ready()
    {
        var now = Environment.TickCount64;
        if (_run is not null && now < _lookAgain && _version == VisualGraphs.Version && ReferenceEquals(_file, graph) && ReferenceEquals(_known, memory)) return _run;
        var program = VisualGraphs.Find(graph);
        (_lookAgain, _version, _file) = (now + 500, VisualGraphs.Version, graph);
        if (program is null)
        {
            if (graph.Length > 0 && _said.Add("missing")) Core.Log.Error($"{Entity?.Name}: there's no graph {graph}.");
            return _run = null;
        }
        if (_run?.Program != program)
        {
            _run = new(program);
            foreach (var problem in program.Problems.Where(p => p.IsError))
                if (_said.Add(problem.Block + problem.Message)) Core.Log.Error($"{program.Name}{TitleOf(program, problem.Block)}: {problem.Message}");
            foreach (var variable in program.Graph.Variables)
            {
                if (_values.TryGetValue(variable.Name, out var had) && (had is null || had.GetType() == variable.Type)) continue;
                var own = variable.Shown ? settings.FirstOrDefault(s => s.name == variable.Key) : null;
                _values[variable.Name] = variable.Kind == VariableKind.Object ? own?.thing : Start(variable, own?.value ?? variable.Value);
            }
            foreach (var gone in _values.Keys.Where(k => program.Graph.Variable(k) is null).ToList()) _values.Remove(gone);
        }
        if (!ReferenceEquals(_known, memory))
        {
            // The first time, or a saved game put its own here.
            _known = memory ??= [];
            foreach (var kept in memory)
                if (program.Graph.Variables.FirstOrDefault(v => v.Saved && v.Key == kept.name) is { } variable)
                    _values[variable.Name] = variable.Kind == VariableKind.Object ? Guid.TryParse(kept.value, out var id) ? Entity?.Scene?.Find(id) : null : Start(variable, kept.value);
            foreach (var variable in program.Graph.Variables.Where(v => v.Saved)) Remember(variable);
        }
        return _run;
    }

    static object? Start(GraphVariable variable, string text)
    {
        try { return BlockValues.Parse(text, variable.Type); }
        catch (BlockException) { return BlockValues.To(null, variable.Type); }
    }

    void Remember(GraphVariable variable)
    {
        if (memory.FirstOrDefault(m => m.name == variable.Key) is not { } kept) memory.Add(kept = new() { name = variable.Key });
        kept.value = _values[variable.Name] switch { Entity e => e.Id.ToString(), var value => BlockValues.Write(value) };
    }

    static string TitleOf(VisualProgram program, string? block) => block is not null && program.Graph.Block(block) is { } at && BlockTypes.Find(at.Type) is { } type ? $", {type.Title}" : "";

    /// <summary>Starts every block of an event that <paramref name="which"/> picks, giving its outputs these values.</summary>
    void Fire(string name, Func<Step, bool>? which = null, params object?[] values)
    {
        if (Ready() is not { } run || !run.Program.Events.TryGetValue(name, out var steps)) return;
        if (_nested > 50)
        {
            if (_said.Add("nested")) Core.Log.Error($"{run.Program.Name} on {Entity?.Name}: messages set each other off in a ring, so they were stopped.");
            return;
        }
        _nested++;
        try
        {
            foreach (var step in steps)
            {
                try { if (which?.Invoke(step) == false) continue; }
                catch (Exception e) when (e is not DebugAbortException) { Failed(run, step, e); continue; }
                run.Ran[step.Index] = Time.UnscaledElapsed;
                var flow = _spare?.Run == run ? _spare : new Flow(this, run);
                _spare = null;
                for (var i = 0; i < values.Length && i + 1 < step.Shape.Outputs.Count; i++) flow.Give(step, i + 1, values[i]);
                flow.Begin(step);
                if (Advance(flow)) _waiting.Add(flow);
                else { flow.Reset(); _spare = flow; }
            }
        }
        finally { _nested--; }
    }

    bool Advance(Flow flow)
    {
        try { return flow.Advance(); }
        catch (Exception e) when (e is not DebugAbortException && (e as TargetInvocationException)?.InnerException is not DebugAbortException) { Failed(flow.Run, flow.Current, e); return false; }
    }

    void Failed(ProgramRun run, Step? step, Exception error)
    {
        error = (error as TargetInvocationException)?.InnerException ?? error;
        var message = error is BlockException ? error.Message : $"{error.GetType().Name}: {error.Message}";
        if (step is not null) run.Errors[step.Index] = message;
        if (_said.Add(step?.Block.Id + message)) Core.Log.Error($"{run.Program.Name} on {Entity?.Name}{(step is null ? "" : $", {step.Type.Title}")}: {message}");
    }

    void Start() => Fire("event.start");

    void Update()
    {
        if (Ready() is not { } run) return;
        var events = run.Program.Events;
        // What was waiting goes on first, in the order it began to wait.
        if (_waiting.Count > 0) foreach (var flow in _waiting.ToList())
        {
            bool ready;
            try { ready = flow.IsReady(); }
            catch (Exception e) when (e is not DebugAbortException) { Failed(flow.Run, flow.Current, e); _waiting.Remove(flow); continue; }
            if (!ready || !_waiting.Remove(flow)) continue;     // (another one stopped it)
            if (Advance(flow)) _waiting.Add(flow);
        }
        Fire("event.frame");
        if (events.Count == 1 && events.ContainsKey("event.frame")) return;
        if (events.ContainsKey("event.key")) Fire("event.key", step => (Key)(step.Ready ??= Enum.TryParse<Key>(step.Option("key"), out var key) ? key : Key.Space) is var k && step.Option("when") switch { "Held" => Input.Down(k), "Let go" => Input.Released(k), _ => Input.Pressed(k) });
        if (events.ContainsKey("event.action")) Fire("event.action", step => step.Option("action") is var action && Input.HasAction(action) && step.Option("when") switch { "Held" => Input.Down(action), "Let go" => Input.Released(action), "Tapped" => Input.Tapped(action), "Held for half a second" => Input.LongPressed(action), "Pressed twice" => Input.DoubleTapped(action), _ => Input.Pressed(action) });
        if (events.ContainsKey("event.every")) Fire("event.every", step =>
        {
            var since = State<float>(step) + Time.Delta;
            var every = MathF.Max(new Flow(this, _run!).Get<float>(step, 0), 0);
            var due = since >= every;
            State(step, due ? every > 0 ? since % every : 0 : since);
            return due;
        });
        if (events.ContainsKey("event.when")) Fire("event.when", step =>
        {
            var now = new Flow(this, _run!).Get<bool>(step, 0);
            var before = State<bool>(step);
            State(step, now);
            return now && !before;
        });
        if (events.ContainsKey("event.button") && Get<UIButton>() is { Clicked: true }) Fire("event.button");
    }

    void LateUpdate() => Fire("event.late");
    void FixedUpdate() => Fire("event.fixed");
    void OnDestroy() => Fire("event.destroy");
    void OnTriggerEnter(Entity other) => Fire("event.enter", null, other);
    void OnTriggerExit(Entity other) => Fire("event.leave", null, other);
    void OnHit(Collision hit) => Fire("event.hit", null, hit.Other, hit.Point, hit.Speed);
    void OnBroken(BreakHit hit) => Fire("event.broken", null, hit.Point);
    void OnMouseClick() => Fire("event.click");
    void OnMouseEnter() => Fire("event.over");
    void OnMouseExit() => Fire("event.off");
    void OnSaving() => Fire("event.saving");
    void OnLoaded() => Fire("event.loaded");
}
