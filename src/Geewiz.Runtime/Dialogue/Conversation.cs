using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Geewiz.Core;

namespace Geewiz;

/// <summary>A line to show: who says it (null for narration), the text (with rich text tags), its #tags, and where it was written.</summary>
public sealed record DialogueLine(string? Speaker, string Text, IReadOnlyList<string> Tags, string Node, int SourceLine)
{
    /// <summary>"Speaker: text", or just the text.</summary>
    public string FullText => Speaker is null ? Text : $"{Speaker}: {Text}";

    /// <summary>Whether it has the tag <paramref name="tag"/> (<c>#angry</c>), or a <c>#tag:value</c> of that name.</summary>
    public bool HasTag(string tag) => Tags.Any(t => t.Equals(tag, StringComparison.OrdinalIgnoreCase) || t.StartsWith(tag + ":", StringComparison.OrdinalIgnoreCase));

    /// <summary>The value of a <c>#name:value</c> tag (<c>#mood:happy</c> → "happy"), or null.</summary>
    public string? Tag(string name) => Tags.FirstOrDefault(t => t.StartsWith(name + ":", StringComparison.OrdinalIgnoreCase))?[(name.Length + 1)..];
}

/// <summary>A choice the player can make. An option whose <c>&lt;&lt;if&gt;&gt;</c> fails is still listed, with <see cref="IsAvailable"/> false (show it greyed out, or not at all).</summary>
public sealed record DialogueOption(int Index, string Text, IReadOnlyList<string> Tags, bool IsAvailable);

/// <summary>
/// Marks a script method as a dialogue command: <c>&lt;&lt;walk Angus OffLeft&gt;&gt;</c> in a dialogue calls <c>[DialogueCommand("walk")] void Walk(Entity who, string where)</c> on
/// a script in the scene. The words after the name become its parameters (text, numbers, true/false, an enum, or an object by name; quotes keep spaces
/// together). Return a <see cref="Routine"/> and the conversation waits until it finishes.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class DialogueCommandAttribute(string? name = null) : Attribute
{
    /// <summary>The command's name in dialogue; the method's name if not given.</summary>
    public string? Name { get; } = name;
}

/// <summary>
/// A dialogue's variables (<c>$gold</c>, <c>$metGregg</c>): numbers, true/false and text, shared by every conversation in a game (see <see cref="Dialogue.Variables"/>), and
/// which nodes have been visited. A variable with no value reads as 0. <see cref="ToJson"/> and <see cref="FromJson"/> keep them in a save.
/// </summary>
public sealed class DialogueVariables
{
    readonly Dictionary<string, object> _values = new(StringComparer.Ordinal);
    readonly Dictionary<string, int> _visits = new(StringComparer.Ordinal);

    static string Key(string name) => name.StartsWith('$') ? name : "$" + name;

    /// <summary>The value of <c>$name</c> (with or without the $): a double, a bool or a string; 0 if it has none.</summary>
    public object Get(string name) => _values.TryGetValue(Key(name), out var value) ? value : 0d;

    public bool Has(string name) => _values.ContainsKey(Key(name));
    public double GetNumber(string name) => DialogueExpression.Number(Get(name));
    public bool GetBool(string name) => DialogueExpression.IsTrue(Get(name));
    public string GetText(string name) => DialogueExpression.Format(Get(name));

    /// <summary>Sets <c>$name</c>: numbers of any kind are kept as doubles; anything else that isn't true/false or text becomes text.</summary>
    public void Set(string name, object? value) => _values[Key(name)] = value switch
    {
        null => "",
        bool or string or double => value,
        _ when value is IConvertible && value is not char && double.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture, out var n) => n,
        _ => value.ToString() ?? "",
    };

    public void Remove(string name) => _values.Remove(Key(name));
    public IReadOnlyDictionary<string, object> All => _values;

    /// <summary>How many times a node has been entered.</summary>
    public int Visits(string node) => _visits.GetValueOrDefault(node);
    internal void Visited(string node) => _visits[node] = Visits(node) + 1;

    public void Clear()
    {
        _values.Clear();
        _visits.Clear();
    }

    sealed record Saved(Dictionary<string, JsonElement> Values, Dictionary<string, int> Visits);

    /// <summary>The variables and visits as JSON, for a save game.</summary>
    public string ToJson() => JsonSerializer.Serialize(new { Values = _values, Visits = _visits });

    /// <summary>Puts back what <see cref="ToJson"/> wrote (replacing what's here).</summary>
    public void FromJson(string json)
    {
        var saved = JsonSerializer.Deserialize<Saved>(json) ?? throw new JsonException("empty");
        Clear();
        foreach (var (name, value) in saved.Values ?? [])
            _values[name] = value.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                JsonValueKind.Number => value.GetDouble(),
                _ => value.GetString() ?? "",
            };
        foreach (var (node, count) in saved.Visits ?? []) _visits[node] = count;
    }
}

/// <summary>
/// A conversation running through a <see cref="DialogueFile"/>: it stops at each line until <see cref="Continue"/>, at each choice until <see cref="Choose"/>, and
/// while a command is busy (a <c>&lt;&lt;wait 2&gt;&lt;</c>, or a command's routine) until it's done, as <see cref="Tick"/> finds. Show what it says by reading
/// <see cref="Line"/> and <see cref="Options"/>, or through its events. The <see cref="DialogueBox"/> script does all of this with UI.
/// </summary>
public sealed class Conversation
{
    readonly DialogueFile _file;
    readonly Scene? _scene;
    readonly Stack<(IReadOnlyList<DialogueStatement> Body, int Index)> _stack = new();
    readonly Dictionary<string, Func<string[], Routine?>> _commands = new(StringComparer.OrdinalIgnoreCase);
    float _waiting;
    Routine? _busy;

    /// <param name="scene">Whose scripts' [DialogueCommand] methods the commands can call (null: none).</param>
    /// <param name="variables">Its variables; the game's shared ones (<see cref="Dialogue.Variables"/>) if null.</param>
    public Conversation(DialogueFile file, Scene? scene = null, DialogueVariables? variables = null)
    {
        _file = file;
        _scene = scene;
        Variables = variables ?? Dialogue.Variables;
    }

    public DialogueFile File => _file;
    public DialogueVariables Variables { get; }

    /// <summary>The node it's in.</summary>
    public string? Node { get; private set; }
    /// <summary>The line being shown, until <see cref="Continue"/>.</summary>
    public DialogueLine? Line { get; private set; }
    /// <summary>The choices on offer, until <see cref="Choose"/>.</summary>
    public IReadOnlyList<DialogueOption>? Options { get; private set; }
    /// <summary>Waiting for a <c>&lt;&lt;wait&gt;&gt;</c> or a command's routine.</summary>
    public bool IsBusy => _waiting > 0 || _busy is { IsRunning: true };
    public bool IsDone { get; private set; } = true;

    public event Action<string>? NodeStarted;
    public event Action<DialogueLine>? LineStarted;
    public event Action<IReadOnlyList<DialogueOption>>? OptionsShown;
    /// <summary>A command no handler took: (name, arguments). If nothing listens, it's logged once.</summary>
    public event Action<string, string[]>? UnhandledCommand;
    public event Action? Ended;

    /// <summary>A command for this conversation only (as <see cref="Dialogue.AddCommand(string, Action{string[]})"/>).</summary>
    public void AddCommand(string name, Action<string[]> action) => _commands[name] = args => { action(args); return null; };
    public void AddCommand(string name, Func<string[], Routine> action) => _commands[name] = args => action(args);

    /// <summary>Starts at <paramref name="node"/> (by default "Start", or else the file's first node).</summary>
    public void Start(string? node = null)
    {
        node ??= _file.Nodes.ContainsKey("Start") ? "Start" : _file.FirstNode;
        _stack.Clear();
        (Line, Options, _waiting, _busy, IsDone) = (null, null, 0, null, false);
        if (node is null || !_file.Nodes.ContainsKey(node))
        {
            Log.Warning($"{_file.Name}: there is no node \"{node}\" to start at.");
            End();
            return;
        }
        Enter(node);
        Run();
    }

    /// <summary>Moves on from the current line.</summary>
    public void Continue()
    {
        if (Line is null || IsDone) return;
        Line = null;
        Run();
    }

    /// <summary>Picks option <paramref name="index"/> (of <see cref="Options"/>). An unavailable option can't be picked.</summary>
    public void Choose(int index)
    {
        if (Options is not { } options || index < 0 || index >= options.Count || !options[index].IsAvailable) return;
        var statement = (DialogueOptionsStatement)_offered!;
        Options = null;
        _stack.Push((statement.Items[_offeredItems![index]].Body, 0));
        Run();
    }

    /// <summary>Lets time pass for a <c>&lt;&lt;wait&gt;&gt;</c> or a busy command (call it every frame; the DialogueBox does).</summary>
    public void Tick(float seconds)
    {
        if (IsDone) return;
        if (_waiting > 0)
        {
            _waiting -= seconds;
            if (_waiting <= 0) { _waiting = 0; Run(); }
            return;
        }
        if (_busy is { } busy && !busy.IsRunning)
        {
            _busy = null;
            Run();
        }
    }

    /// <summary>Ends it now (its <see cref="Ended"/> is raised).</summary>
    public void Stop()
    {
        if (!IsDone) End();
    }

    void Enter(string node)
    {
        Node = node;
        Variables.Visited(node);
        _stack.Clear();
        _stack.Push((_file.Nodes[node].Body, 0));
        NodeStarted?.Invoke(node);
    }

    void End()
    {
        _stack.Clear();
        (Line, Options, _waiting, _busy) = (null, null, 0, null);
        IsDone = true;
        Ended?.Invoke();
    }

    DialogueStatement? _offered;
    List<int>? _offeredItems;

    /// <summary>Carries on until there's something to show or wait for, or the end.</summary>
    void Run()
    {
        for (var steps = 0; !IsDone && Line is null && Options is null && !IsBusy; steps++)
        {
            if (steps > 100_000)
            {
                Log.Error($"{_file.Name}: node \"{Node}\" runs on without stopping (a jump loop with no line or choice in it?). Ending the conversation.");
                End();
                return;
            }
            if (_stack.Count == 0) { End(); return; }
            var (body, index) = _stack.Pop();
            if (index >= body.Count) continue;
            _stack.Push((body, index + 1));
            Execute(body[index]);
        }
    }

    void Execute(DialogueStatement statement)
    {
        switch (statement)
        {
            case DialogueLineStatement line:
                if (line.Condition is { } when && !DialogueExpression.IsTrue(when.Evaluate(Variables))) return;
                Line = new DialogueLine(line.Speaker, line.Text.Evaluate(Variables), line.Tags, Node!, line.Line);
                LineStarted?.Invoke(Line);
                return;
            case DialogueOptionsStatement options:
            {
                var shown = new List<DialogueOption>();
                var items = new List<int>();
                for (int i = 0; i < options.Items.Count; i++)
                {
                    var item = options.Items[i];
                    var available = item.Condition is null || DialogueExpression.IsTrue(item.Condition.Evaluate(Variables));
                    items.Add(i);
                    shown.Add(new DialogueOption(shown.Count, item.Text.Evaluate(Variables), item.Tags, available));
                }
                if (!shown.Any(o => o.IsAvailable)) return;   // nothing to choose: carry on past the options
                (_offered, _offeredItems, Options) = (options, items, shown);
                OptionsShown?.Invoke(shown);
                return;
            }
            case DialogueSetStatement set:
            {
                if (set.Declare && Variables.Has(set.Variable)) return;
                var value = set.Value.Evaluate(Variables);
                if (set.Operator != "=")
                {
                    var current = Variables.Get(set.Variable);
                    var a = DialogueExpression.Number(current);
                    var b = DialogueExpression.Number(value);
                    value = set.Operator switch
                    {
                        "+=" when current is string || value is string => DialogueExpression.Format(current) + DialogueExpression.Format(value),
                        "+=" => a + b,
                        "-=" => a - b,
                        "*=" => a * b,
                        _ => b == 0 ? 0d : a / b,
                    };
                }
                Variables.Set(set.Variable, value);
                return;
            }
            case DialogueIfStatement branches:
                foreach (var (condition, body) in branches.Branches)
                    if (condition is null || DialogueExpression.IsTrue(condition.Evaluate(Variables)))
                    {
                        _stack.Push((body, 0));
                        return;
                    }
                return;
            case DialogueJumpStatement jump:
            {
                var target = jump.Target.Evaluate(Variables).Trim();
                if (!_file.Nodes.ContainsKey(target))
                {
                    Log.Error($"{_file.Name} line {jump.Line}: no node \"{target}\" to jump to. Ending the conversation.");
                    End();
                    return;
                }
                Enter(target);
                return;
            }
            case DialogueStopStatement:
                End();
                return;
            case DialogueCommandStatement command:
                RunCommand(command);
                return;
        }
    }

    void RunCommand(DialogueCommandStatement command)
    {
        var words = Split(command.Text.Evaluate(Variables));
        if (words.Count == 0) return;
        var (name, args) = (words[0], words.Skip(1).ToArray());
        if (name.Equals("wait", StringComparison.OrdinalIgnoreCase))
        {
            if (args.Length == 1 && float.TryParse(args[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds)) _waiting = MathF.Max(0, seconds);
            else Log.Warning($"{_file.Name} line {command.Line}: <<wait>> takes a number of seconds.");
            return;
        }
        Routine? routine;
        try
        {
            if (_commands.TryGetValue(name, out var own)) routine = own(args);
            else if (Dialogue.FindCommand(name) is { } global) routine = global(args);
            else if (FindScriptCommand(name) is { } found) routine = CallScript(found.Script, found.Method, args, command.Line);
            else if (name.ToLowerInvariant() is "start_quest" or "finish_quest" or "fail_quest" or "tell_quests" && args.Length > 0)
            {
                switch (name.ToLowerInvariant())
                {
                    case "start_quest": Quests.Start(args[0]); break;
                    case "finish_quest": Quests.Finish(args[0]); break;
                    case "fail_quest": Quests.Fail(args[0]); break;
                    default: Quests.Tell(args[0], args.Length > 1 && int.TryParse(args[1], out var amount) ? amount : 1); break;
                }
                return;
            }
            else
            {
                if (UnhandledCommand is { } listener) listener(name, args);
                else Dialogue.WarnOnce($"{_file.Name} line {command.Line}: nothing handles <<{name}>> (add a [DialogueCommand(\"{name}\")] method to a script, or Dialogue.AddCommand).");
                return;
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Log.Error($"{_file.Name} line {command.Line}: <<{name}>> failed: {(e is TargetInvocationException { InnerException: { } inner } ? inner.Message : e.Message)}");
            return;
        }
        if (routine is { } started)
        {
            started.State?.Begin();
            if (started.IsRunning) _busy = started;
        }
    }

    /// <summary>A command's words: split at spaces, with "quoted text" kept together.</summary>
    internal static List<string> Split(string text)
    {
        var words = new List<string>();
        var word = new StringBuilder();
        bool quoted = false, any = false;
        foreach (var c in text)
        {
            if (c == '"') { quoted = !quoted; any = true; continue; }
            if (char.IsWhiteSpace(c) && !quoted)
            {
                if (word.Length > 0 || any) words.Add(word.ToString());
                word.Clear();
                any = false;
                continue;
            }
            word.Append(c);
        }
        if (word.Length > 0 || any) words.Add(word.ToString());
        return words;
    }

    // ---------------------------------------------------------------- [DialogueCommand] methods on the scene's scripts

    static readonly ConcurrentDictionary<Type, IReadOnlyDictionary<string, MethodInfo>> CommandsOf = new();

    static IReadOnlyDictionary<string, MethodInfo> Commands(Type type) => CommandsOf.GetOrAdd(type, static t =>
    {
        var found = new Dictionary<string, MethodInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var method in t.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
            if (method.GetCustomAttribute<DialogueCommandAttribute>() is { } attribute)
                found.TryAdd(attribute.Name ?? method.Name, method);
        return found;
    });

    (Script Script, MethodInfo Method)? FindScriptCommand(string name)
    {
        if (_scene is null) return null;
        foreach (var script in _scene.Active<Script>())
            if (script.Enabled && Commands(script.GetType()).TryGetValue(name, out var method))
                return (script, method);
        return null;
    }

    Routine? CallScript(Script script, MethodInfo method, string[] args, int line)
    {
        var parameters = method.GetParameters();
        var values = new object?[parameters.Length];
        for (int i = 0; i < parameters.Length; i++)
        {
            var p = parameters[i];
            if (p.IsDefined(typeof(ParamArrayAttribute)) && p.ParameterType == typeof(string[])) { values[i] = args.Skip(i).ToArray(); break; }
            if (i >= args.Length)
            {
                if (!p.HasDefaultValue) throw new ArgumentException($"it needs a {p.Name} ({parameters.Length} words after the name)");
                values[i] = p.DefaultValue;
                continue;
            }
            values[i] = Convert(args[i], p.ParameterType, p.Name);
        }
        var previous = ScriptRunner.CurrentScript;
        ScriptRunner.CurrentScript = script;   // routines it starts belong to it
        try
        {
            var result = method.Invoke(method.IsStatic ? null : script, values);
            if (result is Routine routine) { routine.State?.Begin(); return routine; }
            return null;
        }
        finally { ScriptRunner.CurrentScript = previous; }
    }

    object? Convert(string word, Type type, string? name)
    {
        var target = Nullable.GetUnderlyingType(type) ?? type;
        if (target == typeof(string)) return word;
        if (target == typeof(Entity))
            return _scene?.All().FirstOrDefault(e => e.Name.Equals(word, StringComparison.OrdinalIgnoreCase))
                   ?? throw new ArgumentException($"there's no object called \"{word}\" for {name}");
        if (target.IsEnum)
            return Enum.TryParse(target, word, true, out var e) ? e : throw new ArgumentException($"\"{word}\" isn't one of {string.Join(", ", Enum.GetNames(target))} for {name}");
        if (target == typeof(bool))
            return bool.TryParse(word, out var b) ? b : throw new ArgumentException($"\"{word}\" isn't true or false, for {name}");
        if (target == typeof(int) || target == typeof(float) || target == typeof(double))
            return double.TryParse(word, NumberStyles.Float, CultureInfo.InvariantCulture, out var n)
                ? System.Convert.ChangeType(target == typeof(int) ? Math.Round(n) : n, target, CultureInfo.InvariantCulture)
                : throw new ArgumentException($"\"{word}\" isn't a number, for {name}");
        throw new ArgumentException($"{name} is a {type.Name}, which a dialogue command can't pass (use text, a number, true/false, an enum or an object)");
    }
}
