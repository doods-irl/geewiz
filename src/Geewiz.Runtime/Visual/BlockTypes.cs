using System.Reflection;
using Geewiz.Core;

namespace Geewiz;

/// <summary>
/// Makes a static method a block for visual scripts: its parameters are the inputs, what it returns (and any <c>out</c> parameters) the outputs. One that returns
/// something is a value, worked out whenever it is needed; one that returns nothing is done in its turn. On a script's own method, it needn't be static or public.
/// <code>[Block("Shop", "Price Of", Tip = "What an item costs")] public static float PriceOf(string item) => prices[item];</code>
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class BlockAttribute(string category = "", string title = "") : Attribute
{
    public string Category { get; } = category;
    public string Title { get; } = title;

    /// <summary>Returns something but also does something, so it has a place in the order (Spawn).</summary>
    public bool Does { get; init; }
    public string Tip { get; init; } = "";
}

/// <summary>What an input of a block starts as, for types that can't have a default in code: <c>[BlockDefault("0,1,0")] Vector3 way</c>.</summary>
[AttributeUsage(AttributeTargets.Parameter)]
public sealed class BlockDefaultAttribute(string value) : Attribute { public string Value { get; } = value; }

/// <summary>A text input of a block that names a file: <c>[BlockFile(".prefab")] string prefab</c>.</summary>
[AttributeUsage(AttributeTargets.Parameter)]
public sealed class BlockFileAttribute(string extension) : Attribute { public string Extension { get; } = extension; }

/// <summary>A parameter of this type in a <see cref="BlockAttribute"/> method isn't an input: it is the object running the graph.</summary>
public readonly record struct BlockContext(VisualScript Script)
{
    public Entity Self => Script.Entity!;
    public Scene Scene => Script.Entity!.Scene!;
}

public enum BlockKind { Event, Action, Value, Flow, Note }

/// <summary>An input or output of a block. <paramref name="Type"/> null is the order things happen in; anything else, a value.</summary>
public sealed record BlockPort(string Id, string Label, Type? Type, string Default = "")
{
    /// <summary>Text that names a file of this kind (".prefab"): the editor offers those there are.</summary>
    public string? File { get; init; }

    public bool IsFlow => Type is null;
}

public sealed class BlockPorts(IReadOnlyList<BlockPort> inputs, IReadOnlyList<BlockPort> outputs)
{
    public IReadOnlyList<BlockPort> Inputs { get; } = inputs;
    public IReadOnlyList<BlockPort> Outputs { get; } = outputs;
    public BlockPort? Input(string id) => Inputs.FirstOrDefault(p => p.Id == id);
    public BlockPort? Output(string id) => Outputs.FirstOrDefault(p => p.Id == id);
}

public enum BlockOptionKind { Text, LongText, Choice, Variable, YesNo }

/// <summary>A setting of a block that no wire can change.</summary>
public sealed record BlockOption(string Id, string Label, BlockOptionKind Kind, string Default = "", IReadOnlyList<string>? Choices = null, string Tip = "");

/// <summary>A kind of block: what it is called, its inputs and outputs, and what it does.</summary>
public sealed class BlockType
{
    public required string Id { get; init; }
    public required string Title { get; init; }

    /// <summary>Where it is in the add menu; "Components/Light" is a menu in a menu.</summary>
    public required string Category { get; init; }
    public string Tip { get; init; } = "";
    public BlockKind Kind { get; init; }
    public IReadOnlyList<BlockOption> Options { get; init; } = [];
    public required Func<VisualGraph, GraphBlock, BlockPorts> Shape { get; init; }

    /// <summary>Does it, entered at an input; gives the output to go on from, or -1 for the end of the line.</summary>
    internal Func<Flow, Step, int, int>? Run { get; init; }

    /// <summary>What it put on the stack is at the top again: the line it started has ended.</summary>
    internal Func<Flow, Step, Resume, int>? Again { get; init; }

    /// <summary>Works out the value of an output.</summary>
    internal Func<Flow, Step, int, object?>? Read { get; init; }

    public string Option(GraphBlock block, string id) => block.Set.TryGetValue(id, out var value) ? value : Options.FirstOrDefault(o => o.Id == id)?.Default ?? "";
}

/// <summary>Every kind of block there is: the ready-made ones, each component's fields and methods, and the project's own scripts and <see cref="BlockAttribute"/> methods.</summary>
public static class BlockTypes
{
    static readonly object Lock = new();
    static Dictionary<string, BlockType>? _byId;
    static List<BlockType> _all = [];

    /// <summary>Goes up when the project's scripts change, and the blocks made from them with it.</summary>
    public static int Version { get; private set; }

    internal static void Refresh() 
    {
        lock (Lock) { (_byId, _all) = (null, []); Version++; }      // (nothing here may keep the old classes alive)
        VisualGraphs.Clear();
    }

    public static IReadOnlyList<BlockType> All { get { lock (Lock) { Build(); return _all; } } }

    public static BlockType? Find(string id)
    {
        lock (Lock) { Build(); return _byId!.GetValueOrDefault(id); }
    }

    /// <summary>A block's inputs and outputs as it is set now, or null for a kind there is none of.</summary>
    public static BlockPorts? Shape(VisualGraph graph, GraphBlock block) => Find(block.Type)?.Shape(graph, block);

    static void Build()
    {
        if (_byId is not null) return;
        var all = new List<BlockType>();
        var special = FlowBlocks.All().ToList();
        all.AddRange(special.Where(b => b.Kind != BlockKind.Note));
        foreach (var method in typeof(Blocks).GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.DeclaredOnly).OrderBy(m => m.MetadataToken))
            if (method.GetCustomAttribute<BlockAttribute>() is { } about) all.Add(FromMethod(method, method.Name, about.Title, about.Category, about, null));
        all.AddRange(special.Where(b => b.Kind == BlockKind.Note));
        foreach (var type in ScriptTypes.UserTypes)
            foreach (var method in type.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                if (method.GetCustomAttribute<BlockAttribute>() is { } about && Usable(method))
                    all.Add(FromMethod(method, $"my:{type.Name}.{method.Name}", about.Title, "My Blocks" + (about.Category.Length > 0 ? "/" + about.Category : ""), about, null));
        foreach (var type in ComponentConverter.BuiltInTypes.Concat(ScriptTypes.All).Distinct().Where(t => t != typeof(VisualScript)).OrderBy(t => t.Name, StringComparer.Ordinal)) all.AddRange(Of(type));
        _byId = new(StringComparer.Ordinal);
        foreach (var type in all) _byId.TryAdd(type.Id, type);
        _all = [.. _byId.Values];
    }

    static bool Usable(MethodInfo m) => !m.IsGenericMethod && m.GetParameters() is var ps && ps.Length <= 8
        && ps.All(p => p.ParameterType == typeof(BlockContext) || (p.ParameterType.IsByRef ? p.IsOut && BlockValues.Supports(p.ParameterType.GetElementType()!) : BlockValues.Supports(p.ParameterType)))
        && (m.ReturnType == typeof(void) || m.ReturnType == typeof(Routine) || BlockValues.Supports(m.ReturnType));

    /// <summary>A component's fields to get and set, and its methods to call.</summary>
    static IEnumerable<BlockType> Of(Type type)
    {
        var script = typeof(Script).IsAssignableFrom(type);
        var category = (ScriptTypes.UserTypes.Contains(type) ? "My Scripts/" : "Components/") + type.Name;
        var on = new BlockPort("on", "On", typeof(Entity));
        var members = new List<(string Name, Type Type, Func<object, object?>? Get, Action<object, object?>? Set)>();
        foreach (var p in type.GetProperties(BindingFlags.Instance | BindingFlags.Public))
            if (p.DeclaringType != typeof(Script) && p.Name is not nameof(Component.Entity) && p.GetIndexParameters().Length == 0 && BlockValues.Supports(p.PropertyType))
                members.Add((p.Name, p.PropertyType, p.GetMethod is { IsPublic: true } ? p.GetValue : null, p.SetMethod is { IsPublic: true } && !IsInit(p) ? p.SetValue : null));
        if (script)
            foreach (var f in ScriptTypes.Fields(type))
                if (BlockValues.Supports(f.FieldType)) members.Add((f.Name, f.FieldType, f.GetValue, f.SetValue));
        foreach (var (name, valueType, get, set) in members.DistinctBy(m => m.Name))
        {
            var label = Pretty(name);
            if (get is not null)
            {
                var shape = new BlockPorts([on], [new("value", label, valueType)]);
                yield return new() { Id = $"get:{type.Name}.{name}", Title = $"{Pretty(type.Name)}: {label}", Category = category, Kind = BlockKind.Value, Shape = (_, _) => shape, Read = (flow, step, _) => get(flow.Get(step, 0, type)!) };
            }
            if (set is not null)
            {
                var shape = new BlockPorts([new("do", "", null), on, new("value", label, valueType)], [new("then", "", null)]);
                yield return new()
                {
                    Id = $"set:{type.Name}.{name}", Title = $"Set {label}", Category = category, Kind = BlockKind.Action, Tip = $"Changes the {label} of a {Pretty(type.Name)}", Shape = (_, _) => shape,
                    Run = (flow, step, _) => { set(flow.Get(step, 1, type)!, flow.Get(step, 2)); return 0; },
                };
            }
        }
        foreach (var method in type.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
        {
            var about = method.GetCustomAttribute<BlockAttribute>();
            if (method.IsSpecialName || method.DeclaringType is not { } by || by == typeof(object) || by == typeof(Script) || by == typeof(Component) || !(method.IsPublic || about is not null) || !Usable(method)) continue;
            if (method.GetBaseDefinition().DeclaringType == typeof(object)) continue;
            var id = $"call:{type.Name}.{method.Name}({string.Join(",", method.GetParameters().Select(p => p.ParameterType.Name))})";
            yield return FromMethod(method, id, about?.Title ?? "", category, about ?? new BlockAttribute { Does = true }, type);
        }
    }

    static bool IsInit(PropertyInfo p) => p.SetMethod!.ReturnParameter.GetRequiredCustomModifiers().Contains(typeof(System.Runtime.CompilerServices.IsExternalInit));

    static BlockType FromMethod(MethodInfo method, string id, string title, string category, BlockAttribute about, Type? component)
    {
        var parameters = method.GetParameters();
        var routine = method.ReturnType == typeof(Routine);
        var does = about.Does || method.ReturnType == typeof(void) || routine;
        var inputs = new List<BlockPort>();
        var outputs = new List<BlockPort>();
        if (does) { inputs.Add(new("do", "", null)); outputs.Add(new("then", "", null)); }
        if (component is not null) inputs.Add(new("on", "On", typeof(Entity)));
        var returns = method.ReturnType != typeof(void) && !routine;
        if (returns) outputs.Add(new("result", "", method.ReturnType));
        var from = new int[parameters.Length];     // each parameter's input, or -1 the context, -2 an out
        for (var i = 0; i < parameters.Length; i++)
        {
            var p = parameters[i];
            var name = p.Name is null or "do" or "then" or "on" or "result" && component is not null ? $"{p.Name}_" : p.Name;      // (those are the block's own)
            if (p.ParameterType == typeof(BlockContext)) { from[i] = -1; continue; }
            if (p.IsOut && p.ParameterType.IsByRef) { from[i] = -2; outputs.Add(new(name, Pretty(name), p.ParameterType.GetElementType()!)); continue; }
            from[i] = inputs.Count;
            var start = p.GetCustomAttribute<BlockDefaultAttribute>()?.Value ?? (p.HasDefaultValue && p.DefaultValue is { } d ? BlockValues.Write(p.ParameterType.IsEnum ? Enum.ToObject(p.ParameterType, d) : d) : "");
            inputs.Add(new(name, Pretty(name), p.ParameterType, start) { File = p.GetCustomAttribute<BlockFileAttribute>()?.Extension });
        }
        var shape = new BlockPorts(inputs, outputs);
        var invoker = MethodInvoker.Create(method);

        // Runs it; gives everything it made in the order of the outputs (without the order one).
        object?[] Invoke(Flow flow, Step step)
        {
            var target = component is null ? null : flow.Get(step, does ? 1 : 0, component);
            var args = new object?[parameters.Length];
            for (var i = 0; i < args.Length; i++)
                args[i] = from[i] switch { -1 => new BlockContext(flow.Owner), -2 => null, var input => flow.Get(step, input) };
            var result = invoker.Invoke(target, args.AsSpan());
            var made = new object?[outputs.Count - (does ? 1 : 0)];
            var n = 0;
            if (returns) made[n++] = result;
            for (var i = 0; i < args.Length; i++) if (from[i] == -2) made[n++] = args[i];
            if (result is Routine started)
            {
                started.State?.Begin();
                if (started.IsRunning) flow.WaitUntil(() => !started.IsRunning);
            }
            return made;
        }
        return new()
        {
            Id = id, Title = title.Length > 0 ? title : Pretty(method.Name), Category = category, Tip = about.Tip, Kind = does ? BlockKind.Action : BlockKind.Value, Shape = (_, _) => shape,
            Run = !does ? null : (flow, step, _) =>
            {
                var made = Invoke(flow, step);
                for (var i = 0; i < made.Length; i++) flow.Give(step, i + 1, made[i]);
                return 0;
            },
            Read = does ? null : (flow, step, output) => Invoke(flow, step)[output],
        };
    }

    /// <summary>"spawnPoint" → "Spawn Point".</summary>
    public static string Pretty(string name)
    {
        var text = new System.Text.StringBuilder();
        name = name.TrimStart('_');
        for (var i = 0; i < name.Length; i++)
        {
            var c = name[i];
            if (i > 0 && char.IsUpper(c) && (!char.IsUpper(name[i - 1]) || (i + 1 < name.Length && char.IsLower(name[i + 1])))) text.Append(' ');
            text.Append(i == 0 ? char.ToUpperInvariant(c) : c);
        }
        return text.ToString();
    }
}
