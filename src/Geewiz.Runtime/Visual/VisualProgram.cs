using System.Reflection;

namespace Geewiz;

/// <summary>Something wrong with a graph, on one of its blocks or the whole. An error stops the block from running; the rest still does.</summary>
public sealed record GraphProblem(string? Block, string Message, bool IsError);

/// <summary>An input of a step: a wire's other end, or a value typed in.</summary>
sealed class StepInput
{
    public Step? From;
    public int Output;
    public object? Constant;

    /// <summary>Nothing typed into an object input: the object running the graph.</summary>
    public bool Self;

    /// <summary>An object of the scene by its name.</summary>
    public string? Named;
}

/// <summary>A block, ready to run.</summary>
sealed class Step(GraphBlock block, BlockType type, BlockPorts shape, int slot)
{
    public readonly GraphBlock Block = block;
    public readonly BlockType Type = type;
    public readonly BlockPorts Shape = shape;

    /// <summary>Where its outputs' values are among all the graph's.</summary>
    public readonly int Slot = slot;
    public readonly StepInput[] In = new StepInput[shape.Inputs.Count];
    public readonly (Step? To, int Input)[] Next = new (Step?, int)[shape.Outputs.Count];
    public int Index;
    public string Option(string id) => Type.Option(Block, id);

    /// <summary>Anything the block works out from its options once.</summary>
    public object? Ready;
}

/// <summary>A graph with its wires followed and its values read, for any number of objects to run.</summary>
public sealed class VisualProgram
{
    public VisualGraph Graph { get; private init; } = new();
    public string Name { get; private init; } = "";
    public List<GraphProblem> Problems { get; } = [];

    /// <summary>The <see cref="BlockTypes.Version"/> it was made with: blocks from scripts change when those do.</summary>
    public int Catalogue { get; private init; }
    internal Step[] Steps = [];
    internal int Slots;
    internal readonly Dictionary<string, List<Step>> Events = new(StringComparer.Ordinal);

    public static VisualProgram Compile(VisualGraph graph, string reference = "")
    {
        var program = new VisualProgram { Graph = graph, Name = Path.GetFileNameWithoutExtension(reference), Catalogue = BlockTypes.Version };
        var steps = new Dictionary<string, Step>();
        void Problem(GraphBlock? block, string message, bool error = true) => program.Problems.Add(new(block?.Id, message, error));
        foreach (var block in graph.Blocks)
        {
            if (BlockTypes.Find(block.Type) is not { } type) { Problem(block, Missing(block.Type)); continue; }
            var step = new Step(block, type, type.Shape(graph, block), program.Slots) { Index = steps.Count };
            if (!steps.TryAdd(block.Id, step)) { Problem(block, "Two blocks have the same id."); continue; }
            program.Slots += step.Shape.Outputs.Count;
            foreach (var option in type.Options.Where(o => o.Kind == BlockOptionKind.Variable))
                if (type.Option(block, option.Id) is var name && graph.Variable(name) is null) Problem(block, name.Length == 0 ? "Choose a variable." : $"There's no variable called \"{name}\".");
        }
        program.Steps = [.. steps.Values];
        foreach (var step in program.Steps)
            for (var i = 0; i < step.In.Length; i++)
            {
                var port = step.Shape.Inputs[i];
                var input = step.In[i] = new StepInput();
                if (port.IsFlow) continue;
                var text = step.Block.Set.TryGetValue(port.Id, out var typed) ? typed : port.Default;
                if (port.Type == typeof(Entity)) { if (text.Trim().Length == 0) input.Self = true; else input.Named = text.Trim(); }
                else if (typeof(Component).IsAssignableFrom(port.Type)) input.Self = true;
                else
                    try { input.Constant = BlockValues.Parse(text, port.Type!); }
                    catch (BlockException e) { if (graph.Into(step.Block.Id, port.Id) is null) Problem(step.Block, $"{port.Label}: {e.Message}"); }
            }
        foreach (var wire in graph.Wires)
        {
            if (!steps.TryGetValue(wire.From, out var from) || !steps.TryGetValue(wire.To, out var to)) continue;    // its block is missing, which is said already
            var output = IndexOf(from.Shape.Outputs, wire.Out);
            var input = IndexOf(to.Shape.Inputs, wire.In);
            if (output < 0 || input < 0) { Problem(output < 0 ? from.Block : to.Block, $"A wire went to \"{(output < 0 ? wire.Out : wire.In)}\", which this block no longer has."); continue; }
            var (source, target) = (from.Shape.Outputs[output], to.Shape.Inputs[input]);
            if (BlockValues.WhyNot(source.Type, target.Type) is { } why) { Problem(to.Block, $"{target.Label}: {why}"); continue; }
            if (source.IsFlow) from.Next[output] = (to, input);
            else (to.In[input].From, to.In[input].Output) = (from, output);
        }

        // Values that need themselves can never be worked out: cut the ring where it closes.
        var state = new Dictionary<Step, int>();
        void Visit(Step step)
        {
            state[step] = 1;
            foreach (var input in step.In)
            {
                if (input.From is not { Type.Read: not null } from) continue;
                if (state.GetValueOrDefault(from) == 1) { input.From = null; Problem(step.Block, "This value needs itself: its wires go round in a ring."); }
                else if (!state.ContainsKey(from)) Visit(from);
            }
            state[step] = 2;
        }
        foreach (var step in program.Steps) if (!state.ContainsKey(step)) Visit(step);

        var reached = new HashSet<Step>();
        var follow = new Stack<Step>();
        foreach (var step in program.Steps.Where(s => s.Type.Kind == BlockKind.Event))
        {
            if (!program.Events.TryGetValue(step.Type.Id, out var list)) program.Events[step.Type.Id] = list = [];
            list.Add(step);
            follow.Push(step);
        }
        while (follow.TryPop(out var at)) if (reached.Add(at)) foreach (var (to, _) in at.Next) if (to is not null) follow.Push(to);
        foreach (var step in program.Steps)
            if (step.Type.Kind is BlockKind.Action or BlockKind.Flow && !reached.Contains(step)) Problem(step.Block, "Nothing leads here, so it never happens. Join its left side to an event.", error: false);
        return program;
    }

    static string Missing(string type)
    {
        var colon = type.IndexOf(':');
        var dot = type.IndexOf('.');
        return colon > 0 && dot > colon ? $"There's no {type[(dot + 1)..].Split('(')[0]} on {type[(colon + 1)..dot]} (was the script changed, or does it have mistakes?)." : $"There's no block called \"{type}\".";
    }

    static int IndexOf(IReadOnlyList<BlockPort> ports, string id)
    {
        for (var i = 0; i < ports.Count; i++) if (ports[i].Id == id) return i;
        return -1;
    }
}

/// <summary>A place to come back to when a line of blocks ends: a loop, or a sequence with more to do.</summary>
sealed class Resume(Step step, int count = 0, object? state = null)
{
    public readonly Step Step = step;
    public int Count = count;
    public object? State = state;
}

/// <summary>One object's run of a program: the values its blocks last gave, and when each last ran (which the editor shows).</summary>
sealed class ProgramRun(VisualProgram program)
{
    public readonly VisualProgram Program = program;
    public readonly object?[] Last = new object?[program.Slots];
    public readonly float[] Ran = [.. Enumerable.Repeat(-1f, program.Steps.Length)];
    public readonly string?[] Errors = new string?[program.Steps.Length];
}

/// <summary>One go at following the wires, from an event to the end of the line, stopping on the way where a block waits.</summary>
sealed class Flow(VisualScript owner, ProgramRun run)
{
    const int MostSteps = 100_000;
    static readonly object Unset = new();

    public readonly VisualScript Owner = owner;
    public readonly ProgramRun Run = run;
    Dictionary<int, object?>? _values;     // what this go's blocks gave: two goes at once don't mix theirs up
    readonly List<Resume> _frames = [];
    Step? _at;
    int _input;
    Func<bool>? _until;
    int _depth;

    public bool Waiting => _until is not null;
    public Step? Current { get; private set; }

    public void Begin(Step step) => Go(step, 0);

    /// <summary>As new, for another go.</summary>
    public void Reset()
    {
        _values?.Clear();
        _frames.Clear();
        (_at, _input, _until, _breakTo, _depth) = (null, 0, null, null, 0);
    }
    void Go(Step step, int output) => (_at, _input) = output >= 0 && output < step.Next.Length ? step.Next[output] : (null, 0);

    public void Push(Resume frame) => _frames.Add(frame);

    /// <summary>Leaves the innermost loop, and goes on from where it goes when it is done.</summary>
    public void Break()
    {
        while (_frames.Count > 0)
        {
            var frame = _frames[^1];
            _frames.RemoveAt(_frames.Count - 1);
            if (!frame.Step.Type.Id.StartsWith("flow.loop", StringComparison.Ordinal)) continue;
            _breakTo = frame.Step;
            return;
        }
        throw new BlockException("There's no loop here to stop.");
    }
    Step? _breakTo;

    /// <summary>Stops here until this is true, looked at once a frame.</summary>
    public void WaitUntil(Func<bool> done) => _until = done;
    public void Wait(float seconds) { var end = Time.Elapsed + seconds; _until = () => Time.Elapsed >= end; }
    public bool IsReady() => _until is null || _until();

    /// <summary>Follows the wires until the end or a wait. True when there is more to do later.</summary>
    public bool Advance()
    {
        _until = null;
        for (var count = 0; ; count++)
        {
            int output;
            if (_at is { } step)
            {
                Current = step;
                Run.Ran[step.Index] = Time.UnscaledElapsed;
                if (count > MostSteps) throw new BlockException($"This went round {MostSteps:N0} times in one frame without a Wait, so it was stopped.");
                output = step.Type.Run!(this, step, _input);
            }
            else if (_frames.Count > 0)
            {
                var frame = _frames[^1];
                _frames.RemoveAt(_frames.Count - 1);
                Current = step = frame.Step;
                output = step.Type.Again!(this, step, frame);
            }
            else return false;
            if (_breakTo is { } loop) { _breakTo = null; (step, output) = (loop, 1); }
            Go(step, output);
            if (_until is not null) return true;
        }
    }

    public void Give(Step step, int output, object? value) => Run.Last[step.Slot + output] = (_values ??= [])[step.Slot + output] = value;

    public T Get<T>(Step step, int input) => (T)BlockValues.To(Get(step, input), typeof(T))!;

    /// <summary>An input's value, as the type the input takes or as <paramref name="type"/>.</summary>
    public object? Get(Step step, int input, Type? type = null)
    {
        type ??= step.Shape.Inputs[input].Type!;
        var from = step.In[input];
        object? value;
        if (from.From is { } source)
        {
            var slot = source.Slot + from.Output;
            if (source.Type.Read is { } read)
            {
                if (++_depth > 500) throw new BlockException("Too many values depend on each other here.");
                try { value = read(this, source, from.Output); }
                finally { _depth--; }
                Run.Last[slot] = value;
                Run.Ran[source.Index] = Time.UnscaledElapsed;
            }
            else if (_values is null || !_values.TryGetValue(slot, out value)) value = Run.Last[slot];
        }
        else if (from.Self) value = Owner.Entity;
        else if (from.Named is { } name) value = Owner.Named(name) ?? throw new BlockException($"There's no object called \"{name}\" in the scene.");
        else return type == step.Shape.Inputs[input].Type ? from.Constant : BlockValues.To(from.Constant, type);
        if (value is null && typeof(Component).IsAssignableFrom(type)) throw new BlockException($"There is no object to use the {type.Name} of.");
        return BlockValues.To(value, type);
    }

    /// <summary>An object input that has to be there.</summary>
    public Entity Thing(Step step, int input) => Get(step, input) as Entity ?? throw new BlockException($"{step.Shape.Inputs[input].Label}: there's no object.");
}
