using System.Text;

namespace Geewiz;

public sealed record ConsoleResult(bool Success, string Text);

[AttributeUsage(AttributeTargets.Method)]
public sealed class ConsoleCommandAttribute(string name) : Attribute
{
    public string Name { get; } = name;
    public string Help { get; set; } = "";
}

/// <summary>A command line for a running game. Scripts register commands such as god or spawn Orc.</summary>
public static class RuntimeConsole
{
    static readonly Dictionary<string, (string Help, Func<IReadOnlyList<string>, string?> Run, Type? Owner)> Commands = new(StringComparer.OrdinalIgnoreCase);
    static readonly List<string> Lines = [];
    static readonly List<string> Previous = [];

    public static IReadOnlyList<string> Output => Lines;
    public static IReadOnlyList<string> History => Previous;
    public static IReadOnlyCollection<string> Names => Commands.Keys.Order(StringComparer.OrdinalIgnoreCase).ToList();

    static RuntimeConsole() => Reset();

    public static void Register(string name, Action<IReadOnlyList<string>> action, string help = "") =>
        Register(name, args => { action(args); return null; }, help);

    public static void Register(string name, Func<IReadOnlyList<string>, string?> action, string help = "")
    {
        if (string.IsNullOrWhiteSpace(name) || name.Any(char.IsWhiteSpace)) throw new ArgumentException("A command name is one word.", nameof(name));
        Commands[name] = (help, action, ScriptRunner.CurrentScript?.GetType());
    }

    public static bool Unregister(string name) => Commands.Remove(name);

    public static ConsoleResult Execute(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return new(true, "");
        Previous.Add(line);
        Lines.Add($"> {line}");
        IReadOnlyList<string> words;
        try { words = Parse(line); }
        catch (FormatException e) { Lines.Add(e.Message); return new(false, e.Message); }
        if (words.Count == 0) return new(true, "");
        if (!Commands.TryGetValue(words[0], out var command))
        {
            var message = $"Unknown command '{words[0]}'. Type help for a list.";
            Lines.Add(message); return new(false, message);
        }
        try
        {
            var text = command.Run(words.Skip(1).ToList()) ?? "";
            if (text.Length > 0) Lines.Add(text);
            return new(true, text);
        }
        catch (Exception e) { var text = $"{words[0]} failed: {e.Message}"; Lines.Add(text); return new(false, text); }
    }

    public static IReadOnlyList<string> Parse(string line)
    {
        var result = new List<string>(); var word = new StringBuilder(); char quote = '\0';
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (quote != '\0') { if (c == quote) quote = '\0'; else if (c == '\\' && i + 1 < line.Length) word.Append(line[++i]); else word.Append(c); }
            else if (c is '\'' or '"') quote = c;
            else if (char.IsWhiteSpace(c)) { if (word.Length > 0) { result.Add(word.ToString()); word.Clear(); } }
            else word.Append(c);
        }
        if (quote != '\0') throw new FormatException("Unclosed quote.");
        if (word.Length > 0) result.Add(word.ToString());
        return result;
    }

    public static void Clear() => Lines.Clear();

    internal static void RegisterAttributed(IEnumerable<Type> types)
    {
        var projectTypes = types.ToHashSet();
        foreach (var name in Commands.Where(x => x.Value.Owner is { } owner && !projectTypes.Contains(owner)).Select(x => x.Key).ToList()) Commands.Remove(name);
        foreach (var type in projectTypes)
            foreach (var method in type.GetMethods(System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic))
                if (method.GetCustomAttributes(typeof(ConsoleCommandAttribute), false).FirstOrDefault() is ConsoleCommandAttribute command)
                {
                    var parameters = method.GetParameters();
                    if (parameters.Length > 1 || parameters.Length == 1 && !parameters[0].ParameterType.IsAssignableFrom(typeof(List<string>)))
                    {
                        Core.Log.Warning($"[ConsoleCommand] {type.Name}.{method.Name} must take no parameters or one IReadOnlyList<string>.");
                        continue;
                    }
                    Commands[command.Name] = (command.Help, args => method.Invoke(null, parameters.Length == 0 ? null : [args.ToList()])?.ToString(), type);
                }
    }

    internal static void Reset()
    {
        Commands.Clear(); Lines.Clear(); Previous.Clear();
        Register("clear", _ => { Clear(); return null; }, "clear — clear the console");
        Register("help", args =>
        {
            if (args.Count > 0 && Commands.TryGetValue(args[0], out var one)) return one.Help.Length > 0 ? one.Help : args[0];
            return string.Join("\n", Commands.OrderBy(x => x.Key).Select(x => x.Value.Help.Length > 0 ? x.Value.Help : x.Key));
        }, "help [command] — list commands or explain one");
        Register("echo", args => string.Join(" ", args), "echo <text> — print text");
    }
}
