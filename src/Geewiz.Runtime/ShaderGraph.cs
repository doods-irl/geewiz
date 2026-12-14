using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>The kind of value a shader graph's port carries. <see cref="Any"/> takes whatever it is given, and a node's <see cref="Any"/> outputs are the widest of its inputs.</summary>
public enum GraphValue { Any = 0, Float = 1, Vector2 = 2, Vector3 = 3, Vector4 = 4 }

public enum GraphSettingKind { Number, Color, Text, Choice }

/// <summary>A port of a kind of node: <see cref="Default"/> is the value it has when nothing is joined to it (numbers, comma-separated; a few names mean inputs: "UV").</summary>
public sealed record GraphPortType(string Id, string Label, GraphValue Type, string Default = "0");

/// <summary>A setting of a kind of node, edited beside the graph: a number, a colour (#rrggbbaa), a name, or one of <see cref="Choices"/>.</summary>
public sealed record GraphSetting(string Id, string Label, GraphSettingKind Kind, string Default, float Min = 0, float Max = 1, string[]? Choices = null);

/// <summary>
/// One kind of node: its ports, settings and the GLSL it stands for. <see cref="Emit"/> is given an expression for each input (already the input's type) and the node's
/// settings, and returns an expression for each output. <see cref="SurfaceOnly"/> nodes read things only a pixel has (textures, the view, the lights).
/// </summary>
public sealed class GraphNodeType
{
    public required string Id { get; init; }
    public required string Title { get; init; }
    public required string Category { get; init; }
    public string Description { get; init; } = "";
    public GraphPortType[] Inputs { get; init; } = [];
    public GraphPortType[] Outputs { get; init; } = [];
    public GraphSetting[] Settings { get; init; } = [];
    public bool SurfaceOnly { get; init; }
    public required Func<GraphEmit, string[]> Emit { get; init; }
}

/// <summary>What a node is given to make its GLSL from.</summary>
public sealed class GraphEmit
{
    public required string[] In { get; init; }
    public required GraphValue[] InTypes { get; init; }
    public required GraphValue Widest { get; init; }
    public required Dictionary<string, string> Settings { get; init; }
    public required Action<string> Declare { get; init; }   // a property line for the shader
    public string Setting(string id) => Settings.GetValueOrDefault(id, "");
}

/// <summary>One node in a graph: its kind, where it sits, its settings, and values typed into inputs nothing is joined to.</summary>
public sealed class ShaderGraphNode
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Type { get; set; } = "";
    public Vector2 Position { get; set; }
    public Dictionary<string, string> Settings { get; set; } = [];
}

/// <summary>A wire from one node's output to another's input.</summary>
public sealed record ShaderGraphLink(string From, string FromPort, string To, string ToPort);

/// <summary>
/// A shader made by joining nodes instead of writing GLSL: values (numbers, colours, textures, the time, where a pixel is) flow through maths into the Surface node, which
/// says what the surface looks like (lit physically, lit simply, or unlit) and may move its vertices. Saved as a <c>.shadergraph</c> file; the engine turns it into an ordinary
/// shader (<see cref="Compile"/>) wherever a shader is asked for, so a graph works on any MeshRenderer and in every pass a written shader does.
/// </summary>
public sealed class ShaderGraph
{
    public const string Extension = ".shadergraph";

    public string Name { get; set; } = "New Shader";
    public string Description { get; set; } = "";
    public List<ShaderGraphNode> Nodes { get; set; } = [];
    public List<ShaderGraphLink> Links { get; set; } = [];

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase, Converters = { new Vector2Json() } };

    public string ToJson() => JsonSerializer.Serialize(this, Json) + "\n";

    public static ShaderGraph Parse(string json) => JsonSerializer.Deserialize<ShaderGraph>(json, Json) ?? new ShaderGraph();

    public ShaderGraph Clone() => Parse(ToJson());

    sealed class Vector2Json : JsonConverter<Vector2>
    {
        public override Vector2 Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            var v = JsonSerializer.Deserialize<float[]>(ref reader) ?? [0, 0];
            return new Vector2(v.ElementAtOrDefault(0), v.ElementAtOrDefault(1));
        }
        public override void Write(Utf8JsonWriter writer, Vector2 value, JsonSerializerOptions options) => JsonSerializer.Serialize(writer, new[] { MathF.Round(value.X), MathF.Round(value.Y) });
    }

    /// <summary>A graph to start from: a colour property into a lit Surface.</summary>
    public static ShaderGraph Starter(string name = "New Shader")
    {
        var graph = new ShaderGraph { Name = name };
        var color = new ShaderGraphNode { Id = "color", Type = "ColorProperty", Position = new(-320, 0), Settings = { ["name"] = "Color", ["value"] = "#d1d1d6ff" } };
        var output = new ShaderGraphNode { Id = "surface", Type = "Surface", Position = new(80, 0) };
        graph.Nodes.AddRange([color, output]);
        graph.Links.Add(new ShaderGraphLink("color", "rgb", "surface", "color"));
        return graph;
    }

    public ShaderGraphNode? Node(string id) => Nodes.FirstOrDefault(n => n.Id == id);

    public ShaderGraphLink? LinkInto(string node, string port) => Links.FirstOrDefault(l => l.To == node && l.ToPort == port);

    // ---------------------------------------------------------------- turning it into a shader

    /// <summary>A problem with the graph: which node (null: the graph as a whole) and what.</summary>
    public sealed record Problem(string? Node, string Message);

    /// <summary>The graph as .shader text, and what is wrong with it (the text is still made, with the faulty parts left out, so the rest can be seen).</summary>
    public (string Text, List<Problem> Problems) Compile()
    {
        var problems = new List<Problem>();
        var properties = new List<string>();
        var declared = new HashSet<string>();
        void Declare(string line)
        {
            var name = line.Split(' ', StringSplitOptions.RemoveEmptyEntries).ElementAtOrDefault(1) ?? "";
            if (declared.Add(name)) properties.Add(line);
        }

        var outputs = Nodes.Where(n => n.Type == "Surface").ToList();
        if (outputs.Count == 0) problems.Add(new Problem(null, "There's no Surface node: add one to say what the surface looks like."));
        if (outputs.Count > 1) problems.Add(new Problem(outputs[1].Id, "Only one Surface node is used."));
        var output = outputs.FirstOrDefault();
        var settings = output is null ? new Dictionary<string, string>() : SettingsOf(output);

        // The pixel's part, then the vertices' (each its own GLSL: a value needed by both is worked out in both).
        var surface = new Builder(this, problems, Declare, vertex: false);
        var body = new StringBuilder();
        if (output is not null)
        {
            string In(string port, GraphValue type) => surface.Input(output, Types.Find("Surface")!.Inputs.First(p => p.Id == port), type);
            // A normal map bends the normal first, so everything after (lighting, Fresnel) sees the bumps.
            if (LinkInto(output.Id, "normal") is not null)
            {
                var normal = In("normal", GraphValue.Vector4);
                surface.Line($"ApplyNormalMap({normal}, {Number(settings, "normalStrength", "1")});");
            }
            var color = In("color", GraphValue.Vector3);
            var alpha = In("alpha", GraphValue.Float);
            var emission = In("emission", GraphValue.Vector3);
            var clip = Number(settings, "alphaClip", "0");
            if (float.Parse(clip, CultureInfo.InvariantCulture) > 0) surface.Line($"if ({alpha} < {clip}) discard;");
            var lighting = settings.GetValueOrDefault("lighting", "PBR");
            var result = lighting switch
            {
                "Unlit" => $"vec4({color} + {emission}, {alpha})",
                "Simple" => $"vec4(Lit({color}) + SunSpecular({In("smoothness", GraphValue.Float)}) * 0.5 + {emission}, {alpha})",
                _ => $"vec4(PBR({color}, {In("metallic", GraphValue.Float)}, {In("smoothness", GraphValue.Float)}, ToLinear({emission})), {alpha})",
            };
            body.Append(surface.Code);
            body.Append("return ").Append(result).Append(';');
        }
        else body.Append("return vec4(1.0, 0.0, 1.0, 1.0);");

        var vertex = new StringBuilder();
        if (output is not null && LinkInto(output.Id, "offset") is not null)
        {
            var builder = new Builder(this, problems, Declare, vertex: true);
            var offset = builder.Input(output, Types.Find("Surface")!.Inputs.First(p => p.Id == "offset"), GraphValue.Vector3);
            vertex.Append(builder.Code).Append($"Position += {offset};");
        }

        var text = new StringBuilder();
        text.AppendLine($"shader \"{Escape(Name)}\"");
        if (Description.Length > 0) text.AppendLine($"description \"{Escape(Description)}\"");
        if (properties.Count > 0)
        {
            text.AppendLine("properties {");
            foreach (var p in properties) text.AppendLine("    " + p);
            text.AppendLine("}");
        }
        var blend = settings.GetValueOrDefault("blend", "Opaque").ToLowerInvariant();
        var cull = settings.GetValueOrDefault("cull", "Back").ToLowerInvariant();
        if (blend != "opaque" || cull != "back") text.AppendLine($"options {{ blend {blend}  cull {cull} }}");
        text.AppendLine("surface {");
        foreach (var line in body.ToString().Split('\n')) text.AppendLine("    " + line);
        text.AppendLine("}");
        if (vertex.Length > 0)
        {
            text.AppendLine("vertex {");
            foreach (var line in vertex.ToString().Split('\n')) text.AppendLine("    " + line);
            text.AppendLine("}");
        }
        return (text.ToString(), problems);
    }

    static string Escape(string s) => s.Replace("\"", "'");

    /// <summary>A node's settings with every one it doesn't have at its default.</summary>
    public static Dictionary<string, string> SettingsOf(ShaderGraphNode node)
    {
        var result = new Dictionary<string, string>(node.Settings);
        if (Types.Find(node.Type) is { } type)
            foreach (var s in type.Settings) result.TryAdd(s.Id, s.Default);
        return result;
    }

    static string Number(Dictionary<string, string> settings, string id, string fallback) =>
        float.TryParse(settings.GetValueOrDefault(id, fallback), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? Glsl(v) : fallback;

    public static string Glsl(float v) => v.ToString("0.0#####", CultureInfo.InvariantCulture);

    /// <summary>Works one graph out into GLSL: each node once, its outputs into variables, in an order where everything is worked out before it is used.</summary>
    sealed class Builder(ShaderGraph graph, List<Problem> problems, Action<string> declare, bool vertex)
    {
        readonly StringBuilder _code = new();
        readonly Dictionary<string, (string[] Values, GraphValue[] Types)> _done = [];
        readonly HashSet<string> _working = [];
        public string Code => _code.ToString();

        public void Line(string line) => _code.AppendLine(line);

        /// <summary>The expression for a node's input, as <paramref name="want"/>: what is joined to it, else the value typed into it, else its default.</summary>
        public string Input(ShaderGraphNode node, GraphPortType port, GraphValue want)
        {
            if (graph.LinkInto(node.Id, port.Id) is { } link && graph.Node(link.From) is { } from && Output(from, link.FromPort) is { } value)
                return Convert(value.Expression, value.Type, want == GraphValue.Any ? value.Type : want);
            var typed = node.Settings.GetValueOrDefault("in." + port.Id, port.Default);
            var (expression, type) = Literal(typed);
            return Convert(expression, type, want == GraphValue.Any ? type : want);
        }

        (string Expression, GraphValue Type)? Output(ShaderGraphNode node, string port)
        {
            if (!_done.TryGetValue(node.Id, out var done))
            {
                if (!_working.Add(node.Id)) { problems.Add(new Problem(node.Id, "This node's output comes back round into its own input.")); return null; }
                done = Work(node);
                _working.Remove(node.Id);
                _done[node.Id] = done;
            }
            var type = Types.Find(node.Type);
            var index = type is null ? -1 : Array.FindIndex(type.Outputs, o => o.Id == port);
            return index < 0 || index >= done.Values.Length ? null : (done.Values[index], done.Types[index]);
        }

        (string[] Values, GraphValue[] Types) Work(ShaderGraphNode node)
        {
            if (Types.Find(node.Type) is not { } type)
            {
                problems.Add(new Problem(node.Id, $"There's no kind of node called \"{node.Type}\"."));
                return ([], []);
            }
            if (vertex && type.SurfaceOnly)
            {
                problems.Add(new Problem(node.Id, $"{type.Title} only works for the surface's colour, not for moving vertices."));
                return ([.. type.Outputs.Select(o => Zero(Concrete(o.Type, GraphValue.Float)))], [.. type.Outputs.Select(o => Concrete(o.Type, GraphValue.Float))]);
            }
            // The widest of what is joined to its Any inputs decides their type (and its Any outputs').
            var widest = GraphValue.Float;
            foreach (var p in type.Inputs.Where(p => p.Type == GraphValue.Any))
                if (graph.LinkInto(node.Id, p.Id) is { } link && graph.Node(link.From) is { } from && Output(from, link.FromPort) is { } v && v.Type > widest) widest = v.Type;
            var inTypes = type.Inputs.Select(p => Concrete(p.Type, widest)).ToArray();
            var inputs = type.Inputs.Select((p, i) => Input(node, p, inTypes[i])).ToArray();
            var emit = new GraphEmit { In = inputs, InTypes = inTypes, Widest = widest, Settings = SettingsOf(node), Declare = declare };
            string[] values;
            try { values = type.Emit(emit); }
            catch (GraphException e) { problems.Add(new Problem(node.Id, e.Message)); values = [.. type.Outputs.Select(o => Zero(Concrete(o.Type, widest)))]; }
            var types = type.Outputs.Select(o => Concrete(o.Type, widest)).ToArray();
            // Each output into a variable, so it is worked out once however many nodes use it.
            for (var i = 0; i < values.Length; i++)
            {
                var name = $"n_{Safe(node.Id)}_{type.Outputs[i].Id}";
                _code.AppendLine($"{GlslType(types[i])} {name} = {values[i]};");
                values[i] = name;
            }
            return (values, types);
        }

        static string Safe(string id) => new([.. id.Select(c => char.IsLetterOrDigit(c) ? c : '_')]);
    }

    static GraphValue Concrete(GraphValue type, GraphValue widest) => type == GraphValue.Any ? widest : type;

    public static string GlslType(GraphValue t) => t switch { GraphValue.Vector2 => "vec2", GraphValue.Vector3 => "vec3", GraphValue.Vector4 => "vec4", _ => "float" };

    static string Zero(GraphValue t) => t == GraphValue.Float ? "0.0" : $"{GlslType(t)}(0.0)";

    /// <summary>A value of one type as another: a number spreads to every part, a longer vector is cut short, a shorter one is filled out (0, and 1 for the fourth).</summary>
    public static string Convert(string e, GraphValue from, GraphValue to)
    {
        if (from == to || to == GraphValue.Any) return e;
        if (from == GraphValue.Float) return $"{GlslType(to)}({e})";
        if (to == GraphValue.Float) return $"({e}).x";
        if (to < from) return $"({e}).{"xyzw"[..(int)to]}";
        return (from, to) switch
        {
            (GraphValue.Vector2, GraphValue.Vector3) => $"vec3({e}, 0.0)",
            (GraphValue.Vector2, GraphValue.Vector4) => $"vec4({e}, 0.0, 1.0)",
            _ => $"vec4({e}, 1.0)",
        };
    }

    /// <summary>A value typed into an input: one to four numbers, or the name of something every pixel has.</summary>
    static (string, GraphValue) Literal(string text)
    {
        switch (text)
        {
            case "UV": return ("UV", GraphValue.Vector2);
            case "Normal": return ("Normal", GraphValue.Vector3);
            case "WorldPosition": return ("WorldPosition", GraphValue.Vector3);
        }
        var parts = text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p => float.TryParse(p, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0).ToArray();
        if (parts.Length <= 1) return (Glsl(parts.FirstOrDefault()), GraphValue.Float);
        var type = (GraphValue)Math.Min(parts.Length, 4);
        return ($"{GlslType(type)}({string.Join(", ", parts.Take(4).Select(Glsl))})", type);
    }

    /// <summary>A node's settings can't be made into a shader (an empty name, say).</summary>
    public sealed class GraphException(string message) : Exception(message);

    // ---------------------------------------------------------------- the kinds of node

    public static class Types
    {
        static GraphPortType In(string id, string label, GraphValue type = GraphValue.Any, string value = "0") => new(id, label, type, value);
        static GraphPortType Out(string id, string label, GraphValue type = GraphValue.Any) => new(id, label, type);

        static string Name(GraphEmit e)
        {
            var name = e.Setting("name").Trim();
            if (name.Length == 0 || !(char.IsLetter(name[0]) || name[0] == '_') || !name.All(c => char.IsLetterOrDigit(c) || c == '_'))
                throw new GraphException($"\"{name}\" can't be a property's name: use letters, digits and _, starting with a letter.");
            return name;
        }

        static string Hex(string value) => value.StartsWith('#') ? value : "#" + value;

        static GraphNodeType Math1(string id, string title, string f, string description = "") => new()
        {
            Id = id, Title = title, Category = "Maths", Description = description, Inputs = [In("a", "In")], Outputs = [Out("out", "Out")],
            Emit = e => [string.Format(CultureInfo.InvariantCulture, f, e.In[0])],
        };

        static GraphNodeType Math2(string id, string title, string f, string a = "0", string b = "0", string description = "") => new()
        {
            Id = id, Title = title, Category = "Maths", Description = description, Inputs = [In("a", "A", value: a), In("b", "B", value: b)], Outputs = [Out("out", "Out")],
            Emit = e => [string.Format(CultureInfo.InvariantCulture, f, e.In[0], e.In[1])],
        };

        public static readonly GraphNodeType[] All =
        [
            new()
            {
                Id = "Surface", Title = "Surface", Category = "Output",
                Description = "What the surface looks like: its colour, how metallic and smooth it is, the light it gives off, how see-through it is, and how far its vertices move.",
                Inputs =
                [
                    In("color", "Base Color", GraphValue.Vector3, "0.8,0.8,0.8"), In("metallic", "Metallic", GraphValue.Float, "0"), In("smoothness", "Smoothness", GraphValue.Float, "0.5"),
                    In("emission", "Emission", GraphValue.Vector3, "0,0,0"), In("alpha", "Alpha", GraphValue.Float, "1"), In("normal", "Normal Map", GraphValue.Vector4, "0.5,0.5,1,1"),
                    In("offset", "Vertex Offset", GraphValue.Vector3, "0,0,0"),
                ],
                Settings =
                [
                    new("lighting", "Lighting", GraphSettingKind.Choice, "PBR", Choices: ["PBR", "Simple", "Unlit"]),
                    new("blend", "Blend", GraphSettingKind.Choice, "Opaque", Choices: ["Opaque", "Transparent", "Additive", "Multiply"]),
                    new("cull", "Faces", GraphSettingKind.Choice, "Back", Choices: ["Back", "Off"]),
                    new("alphaClip", "Alpha Clip", GraphSettingKind.Number, "0", 0, 1),
                    new("normalStrength", "Normal Strength", GraphSettingKind.Number, "1", 0, 3),
                ],
                Emit = _ => [],
            },

            // Properties: settings that show in the Inspector of every MeshRenderer using the shader.
            new()
            {
                Id = "FloatProperty", Title = "Number Property", Category = "Properties", Description = "A number set in the Inspector.",
                Outputs = [Out("out", "Value", GraphValue.Float)],
                Settings = [new("name", "Name", GraphSettingKind.Text, "Amount"), new("value", "Default", GraphSettingKind.Number, "0.5", -1000, 1000),
                    new("min", "Min", GraphSettingKind.Number, "0", -1000, 1000), new("max", "Max", GraphSettingKind.Number, "1", -1000, 1000)],
                Emit = e =>
                {
                    var name = Name(e);
                    e.Declare($"float {name} = {e.Setting("value")}  range {e.Setting("min")}..{e.Setting("max")}");
                    return [name];
                },
            },
            new()
            {
                Id = "ColorProperty", Title = "Color Property", Category = "Properties", Description = "A colour set in the Inspector.",
                Outputs = [Out("rgb", "RGB", GraphValue.Vector3), Out("a", "Alpha", GraphValue.Float), Out("rgba", "RGBA", GraphValue.Vector4)],
                Settings = [new("name", "Name", GraphSettingKind.Text, "Color"), new("value", "Default", GraphSettingKind.Color, "#ffffffff")],
                Emit = e =>
                {
                    var name = Name(e);
                    e.Declare($"color {name} = {Hex(e.Setting("value"))}");
                    return [$"{name}.rgb", $"{name}.a", name];
                },
            },
            new()
            {
                Id = "TextureProperty", Title = "Texture", Category = "Properties", SurfaceOnly = true,
                Description = "An image set in the Inspector, read at UV (with the material's tiling and offset).",
                Inputs = [In("uv", "UV", GraphValue.Vector2, "UV")],
                Outputs = [Out("rgba", "RGBA", GraphValue.Vector4), Out("rgb", "RGB", GraphValue.Vector3), Out("r", "R", GraphValue.Float), Out("g", "G", GraphValue.Float),
                    Out("b", "B", GraphValue.Float), Out("a", "A", GraphValue.Float)],
                Settings = [new("name", "Name", GraphSettingKind.Text, "Texture"), new("fallback", "Without an image", GraphSettingKind.Choice, "white", Choices: ["white", "black", "#8080ff"])],
                Emit = e =>
                {
                    var name = Name(e);
                    e.Declare($"texture {name} = {e.Setting("fallback")}");
                    var s = $"Sample_{name}({e.In[0]})";
                    return [s, $"{s}.rgb", $"{s}.r", $"{s}.g", $"{s}.b", $"{s}.a"];
                },
            },

            // Constants and what every pixel knows.
            new() { Id = "Number", Title = "Number", Category = "Inputs", Outputs = [Out("out", "Value", GraphValue.Float)], Settings = [new("value", "Value", GraphSettingKind.Number, "1", -100, 100)],
                Emit = e => [Number(e.Settings, "value", "0")] },
            new()
            {
                Id = "Color", Title = "Color", Category = "Inputs", Outputs = [Out("rgb", "RGB", GraphValue.Vector3), Out("a", "Alpha", GraphValue.Float)],
                Settings = [new("value", "Color", GraphSettingKind.Color, "#ff8040ff")],
                Emit = e => { var c = ParseColor(e.Setting("value")); return [$"vec3({Glsl(c.X)}, {Glsl(c.Y)}, {Glsl(c.Z)})", Glsl(c.W)]; },
            },
            new() { Id = "UV", Title = "UV", Category = "Inputs", Description = "Where on the mesh's texture the pixel is.", Outputs = [Out("out", "UV", GraphValue.Vector2)], Emit = _ => ["UV"] },
            new()
            {
                Id = "Time", Title = "Time", Category = "Inputs", Description = "Seconds since the game started, and its sine and cosine.",
                Outputs = [Out("t", "Time", GraphValue.Float), Out("sin", "Sine", GraphValue.Float), Out("cos", "Cosine", GraphValue.Float)],
                Emit = _ => ["Time", "sin(Time)", "cos(Time)"],
            },
            new() { Id = "WorldPosition", Title = "World Position", Category = "Inputs", Outputs = [Out("out", "Position", GraphValue.Vector3)], Emit = _ => ["WorldPosition"] },
            new() { Id = "LocalPosition", Title = "Object Position", Category = "Inputs", Description = "Where the pixel is in the mesh's own space.", Outputs = [Out("out", "Position", GraphValue.Vector3)], Emit = _ => ["LocalPosition"] },
            new() { Id = "Normal", Title = "Normal", Category = "Inputs", Description = "The way the surface faces, in the world.", Outputs = [Out("out", "Normal", GraphValue.Vector3)], Emit = _ => ["Normal"] },
            new() { Id = "ViewDirection", Title = "View Direction", Category = "Inputs", SurfaceOnly = true, Description = "From the surface towards the camera.", Outputs = [Out("out", "Direction", GraphValue.Vector3)], Emit = _ => ["ViewDirection"] },
            new()
            {
                Id = "Light", Title = "Main Light", Category = "Inputs", SurfaceOnly = true,
                Outputs = [Out("dir", "Direction", GraphValue.Vector3), Out("color", "Color", GraphValue.Vector3), Out("shadow", "Shadow", GraphValue.Float)],
                Emit = _ => ["LightDirection", "LightColor", "Shadow"],
            },
            new() { Id = "Phase", Title = "Object Random", Category = "Inputs", Description = "A number from 0 to 1 that differs from one object (or copy) to the next.", Outputs = [Out("out", "Value", GraphValue.Float)], Emit = _ => ["Phase"] },

            // Maths.
            Math2("Add", "Add", "({0} + {1})"),
            Math2("Subtract", "Subtract", "({0} - {1})"),
            Math2("Multiply", "Multiply", "({0} * {1})", "1", "1"),
            Math2("Divide", "Divide", "({0} / max({1}, 1e-6))", "1", "1"),
            Math2("Power", "Power", "pow(max({0}, 0.0), {1})", "1", "2"),
            Math2("Min", "Minimum", "min({0}, {1})"),
            Math2("Max", "Maximum", "max({0}, {1})"),
            Math2("Step", "Step", "step({0}, {1})", "0.5", "0", "1 where B is at least A, else 0."),
            Math1("OneMinus", "One Minus", "(1.0 - {0})"),
            Math1("Saturate", "Saturate", "clamp({0}, 0.0, 1.0)", "Keeps it between 0 and 1."),
            Math1("Abs", "Absolute", "abs({0})"),
            Math1("Negate", "Negate", "(-{0})"),
            Math1("Fract", "Fraction", "fract({0})", "What is after the point: 2.3 becomes 0.3, so a rising value saws."),
            Math1("Floor", "Floor", "floor({0})"),
            Math1("Sine", "Sine", "sin({0})"),
            Math1("Cosine", "Cosine", "cos({0})"),
            Math1("Sqrt", "Square Root", "sqrt(max({0}, 0.0))"),
            Math1("Normalize", "Normalize", "normalize({0})"),
            new()
            {
                Id = "Lerp", Title = "Lerp", Category = "Maths", Description = "Blends from A to B by T (0: A, 1: B).",
                Inputs = [In("a", "A"), In("b", "B", value: "1"), In("t", "T", GraphValue.Float, "0.5")], Outputs = [Out("out", "Out")],
                Emit = e => [$"mix({e.In[0]}, {e.In[1]}, {e.In[2]})"],
            },
            new()
            {
                Id = "Clamp", Title = "Clamp", Category = "Maths", Inputs = [In("a", "In"), In("min", "Min", GraphValue.Float, "0"), In("max", "Max", GraphValue.Float, "1")],
                Outputs = [Out("out", "Out")], Emit = e => [$"clamp({e.In[0]}, {e.In[1]}, {e.In[2]})"],
            },
            new()
            {
                Id = "Smoothstep", Title = "Smoothstep", Category = "Maths", Description = "0 below Edge 1, 1 above Edge 2, easing between.",
                Inputs = [In("e0", "Edge 1", GraphValue.Float, "0"), In("e1", "Edge 2", GraphValue.Float, "1"), In("x", "In")],
                Outputs = [Out("out", "Out")], Emit = e => [$"smoothstep({e.In[0]}, {e.In[1]}, {e.In[2]})"],
            },
            new()
            {
                Id = "Remap", Title = "Remap", Category = "Maths", Description = "Moves a value from one range to another.",
                Inputs = [In("x", "In"), In("a", "From Min", GraphValue.Float, "0"), In("b", "From Max", GraphValue.Float, "1"), In("c", "To Min", GraphValue.Float, "0"), In("d", "To Max", GraphValue.Float, "1")],
                Outputs = [Out("out", "Out")],
                Emit = e => [$"({e.In[3]} + ({e.In[0]} - {e.In[1]}) * ({e.In[4]} - {e.In[3]}) / max({e.In[2]} - {e.In[1]}, 1e-6))"],
            },
            new()
            {
                Id = "Posterize", Title = "Posterize", Category = "Maths", Description = "Rounds to a number of steps: smooth shading becomes bands.",
                Inputs = [In("x", "In"), In("steps", "Steps", GraphValue.Float, "4")], Outputs = [Out("out", "Out")],
                Emit = e => [$"(floor({e.In[0]} * {e.In[1]}) / max({e.In[1]}, 1.0))"],
            },
            new() { Id = "Dot", Title = "Dot Product", Category = "Vectors", Inputs = [In("a", "A", GraphValue.Vector3, "0,1,0"), In("b", "B", GraphValue.Vector3, "0,1,0")], Outputs = [Out("out", "Out", GraphValue.Float)], Emit = e => [$"dot({e.In[0]}, {e.In[1]})"] },
            new() { Id = "Cross", Title = "Cross Product", Category = "Vectors", Inputs = [In("a", "A", GraphValue.Vector3, "1,0,0"), In("b", "B", GraphValue.Vector3, "0,1,0")], Outputs = [Out("out", "Out", GraphValue.Vector3)], Emit = e => [$"cross({e.In[0]}, {e.In[1]})"] },
            new() { Id = "Length", Title = "Length", Category = "Vectors", Inputs = [In("a", "In")], Outputs = [Out("out", "Out", GraphValue.Float)], Emit = e => [$"length({e.In[0]})"] },
            new() { Id = "Distance", Title = "Distance", Category = "Vectors", Inputs = [In("a", "A"), In("b", "B")], Outputs = [Out("out", "Out", GraphValue.Float)], Emit = e => [$"distance({e.In[0]}, {e.In[1]})"] },
            new()
            {
                Id = "Split", Title = "Split", Category = "Vectors", Description = "A vector's parts.", Inputs = [In("v", "In", GraphValue.Vector4)],
                Outputs = [Out("x", "X / R", GraphValue.Float), Out("y", "Y / G", GraphValue.Float), Out("z", "Z / B", GraphValue.Float), Out("w", "W / A", GraphValue.Float)],
                Emit = e => [$"{e.In[0]}.x", $"{e.In[0]}.y", $"{e.In[0]}.z", $"{e.In[0]}.w"],
            },
            new()
            {
                Id = "Combine", Title = "Combine", Category = "Vectors", Description = "A vector from parts.",
                Inputs = [In("x", "X / R", GraphValue.Float), In("y", "Y / G", GraphValue.Float), In("z", "Z / B", GraphValue.Float), In("w", "W / A", GraphValue.Float, "1")],
                Outputs = [Out("v4", "XYZW", GraphValue.Vector4), Out("v3", "XYZ", GraphValue.Vector3), Out("v2", "XY", GraphValue.Vector2)],
                Emit = e => [$"vec4({e.In[0]}, {e.In[1]}, {e.In[2]}, {e.In[3]})", $"vec3({e.In[0]}, {e.In[1]}, {e.In[2]})", $"vec2({e.In[0]}, {e.In[1]})"],
            },

            // Patterns and UVs.
            new()
            {
                Id = "TilingOffset", Title = "Tiling And Offset", Category = "UV", Inputs = [In("uv", "UV", GraphValue.Vector2, "UV"), In("tiling", "Tiling", GraphValue.Vector2, "1,1"), In("offset", "Offset", GraphValue.Vector2, "0,0")],
                Outputs = [Out("out", "UV", GraphValue.Vector2)], Emit = e => [$"({e.In[0]} * {e.In[1]} + {e.In[2]})"],
            },
            new()
            {
                Id = "Panner", Title = "Panner", Category = "UV", Description = "Slides UVs over time: flowing water, scrolling lava.",
                Inputs = [In("uv", "UV", GraphValue.Vector2, "UV"), In("speed", "Speed", GraphValue.Vector2, "0.1,0")], Outputs = [Out("out", "UV", GraphValue.Vector2)],
                Emit = e => [$"({e.In[0]} + {e.In[1]} * Time)"],
            },
            new()
            {
                Id = "Noise", Title = "Noise", Category = "Patterns", Description = "Smooth random clouds from 0 to 1. Octaves add finer detail.",
                Inputs = [In("uv", "UV", GraphValue.Vector2, "UV"), In("scale", "Scale", GraphValue.Float, "8")], Outputs = [Out("out", "Value", GraphValue.Float)],
                Settings = [new("octaves", "Octaves", GraphSettingKind.Number, "1", 1, 5)],
                Emit = e =>
                {
                    var octaves = Math.Clamp((int)MathF.Round(float.Parse(e.Setting("octaves"), CultureInfo.InvariantCulture)), 1, 5);
                    if (octaves == 1) return [$"Noise2({e.In[0]} * {e.In[1]})"];
                    var terms = Enumerable.Range(0, octaves).Select(o => $"Noise2({e.In[0]} * {e.In[1]} * {Glsl(MathF.Pow(2, o))} + vec2({Glsl(o * 17.3f)})) * {Glsl(MathF.Pow(0.5f, o))}");
                    return [$"(({string.Join(" + ", terms)}) / {Glsl(2 - MathF.Pow(0.5f, octaves - 1))})"];
                },
            },
            new()
            {
                Id = "Checker", Title = "Checkerboard", Category = "Patterns", Inputs = [In("uv", "UV", GraphValue.Vector2, "UV"), In("scale", "Squares", GraphValue.Float, "8")],
                Outputs = [Out("out", "Value", GraphValue.Float)], Emit = e => [$"mod(floor({e.In[0]}.x * {e.In[1]}) + floor({e.In[0]}.y * {e.In[1]}), 2.0)"],
            },
            new()
            {
                Id = "Fresnel", Title = "Fresnel", Category = "Lighting", SurfaceOnly = true, Description = "1 at the edges seen side-on, 0 facing the camera: rim glows and shields.",
                Inputs = [In("power", "Power", GraphValue.Float, "3")], Outputs = [Out("out", "Value", GraphValue.Float)], Emit = e => [$"Fresnel({e.In[0]})"],
            },
            new()
            {
                Id = "Lit", Title = "Lit Color", Category = "Lighting", SurfaceOnly = true, Description = "A colour lit by every light and shadow (for custom looks with the Surface set to Unlit).",
                Inputs = [In("c", "Albedo", GraphValue.Vector3, "0.8,0.8,0.8")], Outputs = [Out("out", "Color", GraphValue.Vector3)], Emit = e => [$"Lit({e.In[0]})"],
            },
            new()
            {
                Id = "Wind", Title = "Wind Sway", Category = "Vertex", Description = "How far the scene's wind pushes this vertex (for Vertex Offset): Bend 0 is rooted, 1 sways most.",
                Inputs = [In("bend", "Bend", GraphValue.Float, "1")], Outputs = [Out("out", "Offset", GraphValue.Vector3)],
                Emit = e => ["Wind(WorldPosition, " + e.In[0] + ")"],
            },
        ];

        public static GraphNodeType? Find(string id) => All.FirstOrDefault(t => t.Id == id);

        static string Number(Dictionary<string, string> settings, string id, string fallback) => ShaderGraph.Number(settings, id, fallback);
    }

    /// <summary>#rrggbb or #rrggbbaa as 0..1 numbers (sRGB, as the colours in shaders are).</summary>
    public static Vector4 ParseColor(string text)
    {
        var hex = text.TrimStart('#');
        static float Byte(string h, int at) => at + 2 <= h.Length && int.TryParse(h.AsSpan(at, 2), NumberStyles.HexNumber, null, out var b) ? b / 255f : 1;
        return new Vector4(Byte(hex, 0), Byte(hex, 2), Byte(hex, 4), hex.Length >= 8 ? Byte(hex, 6) : 1);
    }
}
