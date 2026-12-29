using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Geewiz.Core;

namespace Geewiz;

/// <summary>What a graph's variable holds.</summary>
public enum VariableKind { Number, YesNo, Text, Vector, Color, Object }

/// <summary>A value a <see cref="VisualGraph"/> remembers, each object that runs the graph with its own.</summary>
public sealed class GraphVariable
{
    public string Name { get; set; } = "value";

    /// <summary>What objects and saved games know it by when it has been renamed (empty: its name).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public string? Id { get; set; }
    [JsonIgnore] public string Key => Id ?? Name;

    public VariableKind Kind { get; set; }

    /// <summary>What it starts as, as text ("5", "yes", "0,1,0"); an object can't be named here, only on the object that runs the graph.</summary>
    public string Value { get; set; } = "";

    /// <summary>Each object can start with its own value, set in its Inspector.</summary>
    public bool Shown { get; set; } = true;

    /// <summary>Kept in saved games.</summary>
    public bool Saved { get; set; }

    [JsonIgnore] public Type Type => TypeOf(Kind);

    public static Type TypeOf(VariableKind kind) => kind switch
    {
        VariableKind.YesNo => typeof(bool),
        VariableKind.Text => typeof(string),
        VariableKind.Vector => typeof(Vector3),
        VariableKind.Color => typeof(Vector4),
        VariableKind.Object => typeof(Entity),
        _ => typeof(float),
    };
}

/// <summary>A block in a <see cref="VisualGraph"/>: which kind, where it is drawn, and the settings and values typed into it.</summary>
public sealed class GraphBlock
{
    public string Id { get; set; } = NewId();
    public string Type { get; set; } = "";
    public float X { get; set; }
    public float Y { get; set; }

    /// <summary>Options by name, and the values of inputs with no wire, as text.</summary>
    public SortedDictionary<string, string> Set { get; set; } = new(StringComparer.Ordinal);

    [JsonIgnore] public Vector2 At { get => new(X, Y); set => (X, Y) = (value.X, value.Y); }

    internal static string NewId() => Guid.NewGuid().ToString("N")[..8];
}

/// <summary>A wire from a block's output to another's input: the order things happen in, or a value.</summary>
public sealed record GraphWire(string From, string Out, string To, string In);

/// <summary>
/// A script made of blocks joined by wires instead of written: a <c>.graph</c> file, run by a <see cref="VisualScript"/> on any number of objects.
/// White wires are the order things happen in, starting from an event such as On Start; coloured ones carry values.
/// </summary>
public sealed class VisualGraph
{
    public const string Extension = ".graph";

    public string Description { get; set; } = "";
    public List<GraphVariable> Variables { get; set; } = [];
    public List<GraphBlock> Blocks { get; set; } = [];
    public List<GraphWire> Wires { get; set; } = [];

    public GraphBlock? Block(string id) => Blocks.FirstOrDefault(b => b.Id == id);
    public GraphVariable? Variable(string name) => Variables.FirstOrDefault(v => v.Name == name);
    public GraphWire? Into(string block, string input) => Wires.FirstOrDefault(w => w.To == block && w.In == input);

    public string ToJson() => JsonSerializer.Serialize(this, SceneFile.Options) + "\n";
    public static VisualGraph Parse(string json) => JsonSerializer.Deserialize<VisualGraph>(json, SceneFile.Options) ?? throw new JsonException("The file is empty.");
    public VisualGraph Clone() => Parse(ToJson());

    /// <summary>Adds a block (for making graphs from code and in tests).</summary>
    public GraphBlock Add(string type, float x = 0, float y = 0, params (string Name, string Value)[] set)
    {
        var block = new GraphBlock { Type = type, X = x, Y = y };
        foreach (var (name, value) in set) block.Set[name] = value;
        Blocks.Add(block);
        return block;
    }

    /// <summary>Joins an output to an input, by their ids. The wires that can't stay (one value into an input, one way on from an output) go.</summary>
    public void Join(GraphBlock from, string output, GraphBlock to, string input)
    {
        if (BlockTypes.Shape(this, to)?.Input(input) is { IsFlow: false }) Wires.RemoveAll(w => w.To == to.Id && w.In == input);
        if (BlockTypes.Shape(this, from)?.Output(output) is { IsFlow: true }) Wires.RemoveAll(w => w.From == from.Id && w.Out == output);
        Wires.Add(new(from.Id, output, to.Id, input));
    }

    /// <summary>A new graph: something that already does something, to change.</summary>
    public static VisualGraph Starter()
    {
        var graph = new VisualGraph();
        graph.Variables.Add(new() { Name = "speed", Value = "90" });
        var frame = graph.Add("event.frame", 0, 0);
        var turn = graph.Add("Turn", 520, 0);
        var speed = graph.Add("variable.get", 0, 160, ("variable", "speed"));
        var each = graph.Add("PerSecond", 260, 140);
        var vector = graph.Add("MakeVector", 260, 260);
        graph.Join(frame, "then", turn, "do");
        graph.Join(speed, "value", each, "amount");
        graph.Join(each, "result", vector, "y");
        graph.Join(vector, "result", turn, "degrees");
        return graph;
    }
}

/// <summary>Finds graph files in the open project, reading them again when they change.</summary>
public static class VisualGraphs
{
    sealed record Cached(VisualProgram Program, DateTime Written, long Looked);
    static readonly Dictionary<string, Cached> Files = new(StringComparer.Ordinal);

    public static bool IsGraph(string path) => path.EndsWith(VisualGraph.Extension, StringComparison.OrdinalIgnoreCase);

    /// <summary>Goes up when a file may have changed, so what runs one needn't ask every time.</summary>
    internal static int Version { get; private set; }

    public static void Clear() { lock (Files) { Files.Clear(); Version++; } }

    /// <summary>A file was just written: the next look reads it.</summary>
    public static void Changed(string reference) { lock (Files) { Files.Remove(reference); Version++; } }

    /// <summary>The graph at a project path ("Assets/Graphs/Door.graph"), ready to run, or null when there is no such file. One that can't be read is an empty one with a problem.</summary>
    public static VisualProgram? Find(string? reference)
    {
        if (string.IsNullOrEmpty(reference) || Prefabs.ProjectRoot is not { } root || !IsGraph(reference)) return null;
        var path = Path.Combine(root, reference.Replace('/', Path.DirectorySeparatorChar));
        var now = Environment.TickCount64;
        lock (Files)
        {
            var known = Files.GetValueOrDefault(reference);
            if (known is not null && known.Program.Catalogue == BlockTypes.Version && now - known.Looked < 500) return known.Program;
            if (!File.Exists(path)) { Files.Remove(reference); return null; }
            var written = File.GetLastWriteTimeUtc(path);
            if (known is not null && known.Written == written && known.Program.Catalogue == BlockTypes.Version) { Files[reference] = known with { Looked = now }; return known.Program; }
            VisualProgram program;
            try { program = VisualProgram.Compile(VisualGraph.Parse(File.ReadAllText(path)), reference); }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
            {
                program = VisualProgram.Compile(new(), reference);
                program.Problems.Add(new(null, $"The file can't be read: {e.Message}", true));
            }
            Files[reference] = new(program, written, now);
            return program;
        }
    }
}
