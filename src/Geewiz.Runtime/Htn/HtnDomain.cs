using System.Globalization;

namespace Geewiz;

/// <summary>A mistake (or worry) in a domain file, with its line.</summary>
public readonly record struct HtnDiagnostic(int Line, string Message, bool IsError = true)
{
    public override string ToString() => $"line {Line}: {(IsError ? "error" : "warning")}: {Message}";
}

/// <summary>A fact the world is described with: a name, and what it is before anything says otherwise.</summary>
public sealed record HtnFact(string Name, object Default, int Line);

/// <summary>A fact that is read from a method on the object's scripts each time the planner looks (<c>sense enemyVisible = CanSeeEnemy</c>).</summary>
public sealed record HtnSense(int Fact, string Method, int Line);

/// <summary>Something to do, named in a domain: a <see cref="HtnCompound"/> task made of smaller ones, or a primitive <see cref="HtnAction"/>.</summary>
public abstract class HtnTask
{
    public string Name { get; init; } = "";

    /// <summary>Names the task's arguments are given inside it.</summary>
    public string[] Parameters { get; init; } = [];

    public int Line { get; init; }
}

/// <summary>A task call: a name and the expressions that give it its arguments.</summary>
public sealed class HtnCall
{
    public string TaskName { get; init; } = "";
    public HtnExpr[] Args { get; init; } = [];
    public HtnTask? Task { get; internal set; }
    public int Line { get; init; }
    public string Text { get; init; } = "";
}

/// <summary>One way to do a compound task: used when its condition holds, and then its subtasks happen in order.</summary>
public sealed class HtnMethod
{
    public string Label { get; init; } = "";
    public HtnExpr? When { get; init; }
    public List<HtnCall> Subtasks { get; } = [];
    public int Line { get; init; }
}

/// <summary>A task made of smaller tasks. Its methods are tried in the order written: the first that applies and works out wins.</summary>
public sealed class HtnCompound : HtnTask
{
    public List<HtnMethod> Methods { get; } = [];
}

/// <summary>A change an action makes to the facts (while planning, and when it has really happened).</summary>
public sealed record HtnEffect(int Fact, HtnExpr Value, string Text);

/// <summary>A task that is really done: it needs its condition to hold, changes facts, and runs an operator (a method on one of the object's scripts).</summary>
public sealed class HtnAction : HtnTask
{
    public HtnExpr? When { get; internal set; }
    public List<HtnEffect> Effects { get; } = [];

    /// <summary>The method (or built-in: Wait, Log) that does it, and what it is given.</summary>
    public string Operator { get; internal set; } = "";
    public HtnExpr[] OperatorArgs { get; internal set; } = [];
}

/// <summary>
/// A planning domain read from a <c>.htn</c> file: the facts about the world, and the tasks that say how a goal is reached.
/// Domains are plain text, so they're edited, diffed and merged like code.
/// </summary>
public sealed class HtnDomain
{
    public string Name { get; private set; } = "";

    /// <summary>The project path it was read from, or null.</summary>
    public string? Reference { get; internal set; }

    public List<HtnFact> Facts { get; } = [];
    public List<HtnSense> Senses { get; } = [];
    public Dictionary<string, HtnTask> Tasks { get; } = new(StringComparer.Ordinal);
    public List<HtnDiagnostic> Diagnostics { get; } = [];

    /// <summary>The task planning starts from, unless a Planner is given another.</summary>
    public string? Goal { get; private set; }

    public int GoalLine { get; private set; }

    public bool IsValid => !Diagnostics.Any(d => d.IsError);

    public IEnumerable<HtnCompound> Compounds => Tasks.Values.OfType<HtnCompound>();
    public IEnumerable<HtnAction> Actions => Tasks.Values.OfType<HtnAction>();

    public int FactIndex(string name) => Facts.FindIndex(f => f.Name == name);

    public HtnTask? Find(string name) => Tasks.GetValueOrDefault(name);

    /// <summary>The facts as a new world starts: every fact at its default.</summary>
    public object[] NewState() => [.. Facts.Select(f => f.Default)];

    /// <summary>A starting point for a new domain file.</summary>
    public const string Template = """
        # An HTN planning domain.
        # Facts describe the world. Tasks say how a goal is reached, and actions are what really gets done:
        # each action runs a method of the same name on one of the object's scripts.
        domain NewDomain

        fact hungry = true

        goal LiveLife

        task LiveLife
          method Eat when hungry
            Eat
          method Idle
            Wait(1)

        action Eat
          when hungry
          effect hungry = false
        """;

    // ---------------------------------------------------------------- reading a file

    sealed record Line(int Number, int Indent, string Text);

    /// <summary>Reads a domain. Mistakes are collected in <see cref="Diagnostics"/>; the domain is only usable when there are none that are errors.</summary>
    public static HtnDomain Parse(string text, string name = "Domain", string? reference = null)
    {
        var domain = new HtnDomain { Name = name, Reference = reference };
        new Reader(domain, text).Run();
        return domain;
    }

    sealed class Reader(HtnDomain domain, string source)
    {
        List<Line> _lines = [];
        readonly Dictionary<string, List<Line>> _bodies = [];

        void Error(int line, string message) => domain.Diagnostics.Add(new HtnDiagnostic(line, message));
        void Warn(int line, string message) => domain.Diagnostics.Add(new HtnDiagnostic(line, message, false));

        public void Run()
        {
            _lines = Split(source);
            var factExpressions = new List<(string Name, string Text, int Line)>();

            // First pass: every name that can be mentioned before its own block (facts, tasks).
            var blocks = new List<(string Keyword, Line Head, List<Line> Body)>();
            foreach (var line in _lines)
            {
                if (line.Indent == 0 || blocks.Count == 0)
                {
                    var keyword = FirstWord(line.Text, out var rest);
                    blocks.Add((keyword, line with { Text = rest }, []));
                }
                else blocks[^1].Body.Add(line);
            }

            foreach (var (keyword, head, body) in blocks)
            {
                switch (keyword)
                {
                    case "domain":
                        if (head.Text.Trim() is { Length: > 0 } title) domain.Name = title;
                        break;
                    case "fact": DeclareFact(head); break;
                    case "goal":
                        if (domain.Goal is not null) Error(head.Number, "There's more than one goal");
                        domain.Goal = head.Text.Trim();
                        domain.GoalLine = head.Number;
                        if (domain.Goal.Length == 0) { Error(head.Number, "A goal needs a task name"); domain.Goal = null; }
                        break;
                    case "sense": break; // after the facts are all known
                    case "task": DeclareTask(head, compound: true); break;
                    case "action": DeclareTask(head, compound: false); break;
                    default: Error(head.Number, $"Unexpected \"{keyword}\" (a domain file has: domain, fact, sense, goal, task, action)"); break;
                }
            }

            foreach (var (keyword, head, _) in blocks)
                if (keyword == "sense") DeclareSense(head);

            foreach (var (keyword, head, body) in blocks)
            {
                if (keyword is not ("task" or "action")) continue;
                if (!TryHeader(head, out var name, out _) || domain.Tasks.GetValueOrDefault(name) is not { } task || task.Line != head.Number) continue;
                if (task is HtnCompound compound) ReadCompound(compound, body);
                else ReadAction((HtnAction)task, body);
            }

            // Wait(seconds) and Log(text) come with every domain, unless the file makes its own.
            foreach (var (name, parameter) in new[] { ("Wait", "seconds"), ("Log", "text") })
            {
                if (domain.Tasks.ContainsKey(name)) continue;
                var action = new HtnAction { Name = name, Parameters = [parameter], Line = 0, Operator = name };
                domain.Tasks[name] = action;
                ReadAction(action, []);
            }

            Resolve();
        }

        // ------------------------------------------------------------ lines

        /// <summary>Lines with comments and blanks gone; each knows its number and how far it is indented.</summary>
        static List<Line> Split(string text)
        {
            var lines = new List<Line>();
            var number = 0;
            foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
            {
                number++;
                var cut = raw;
                var quoted = false;
                for (var i = 0; i < raw.Length; i++)
                {
                    if (raw[i] == '"') quoted = !quoted;
                    else if (!quoted && (raw[i] == '#' || (raw[i] == '/' && i + 1 < raw.Length && raw[i + 1] == '/'))) { cut = raw[..i]; break; }
                }
                if (string.IsNullOrWhiteSpace(cut)) continue;
                var indent = 0;
                foreach (var c in cut)
                {
                    if (c == ' ') indent++;
                    else if (c == '\t') indent += 4;
                    else break;
                }
                lines.Add(new Line(number, indent, cut.Trim()));
            }
            return lines;
        }

        static string FirstWord(string text, out string rest)
        {
            var end = 0;
            while (end < text.Length && !char.IsWhiteSpace(text[end]) && text[end] != '(') end++;
            rest = text[end..].Trim();
            return text[..end];
        }

        // ------------------------------------------------------------ declarations

        static bool IsName(string name) => name.Length > 0 && (char.IsLetter(name[0]) || name[0] == '_') && name.All(c => char.IsLetterOrDigit(c) || c == '_');

        void DeclareFact(Line head)
        {
            var equals = head.Text.IndexOf('=');
            var name = (equals < 0 ? head.Text : head.Text[..equals]).Trim();
            if (!IsName(name)) { Error(head.Number, $"\"{name}\" isn't a name for a fact"); return; }
            if (domain.FactIndex(name) >= 0) { Error(head.Number, $"There's already a fact called {name}"); return; }
            object value = false;
            if (equals >= 0)
            {
                try
                {
                    value = HtnExpr.Parse(head.Text[(equals + 1)..], _ => null).Eval(new HtnScope([], []));
                }
                catch (HtnExpr.ParseException e) { Error(head.Number, $"{name}'s starting value: {e.Message}"); }
                catch (HtnEvalException e) { Error(head.Number, e.Message); }
            }
            domain.Facts.Add(new HtnFact(name, value, head.Number));
        }

        void DeclareSense(Line head)
        {
            var equals = head.Text.IndexOf('=');
            if (equals < 0) { Error(head.Number, "A sense reads \"sense fact = Method\""); return; }
            var fact = head.Text[..equals].Trim();
            var method = head.Text[(equals + 1)..].Trim();
            var index = domain.FactIndex(fact);
            if (index < 0) { Error(head.Number, $"Unknown fact \"{fact}\""); return; }
            if (!IsName(method)) { Error(head.Number, $"\"{method}\" isn't a method name"); return; }
            domain.Senses.Add(new HtnSense(index, method, head.Number));
        }

        bool TryHeader(Line head, out string name, out string[] parameters)
        {
            parameters = [];
            var open = head.Text.IndexOf('(');
            name = (open < 0 ? head.Text : head.Text[..open]).Trim();
            if (!IsName(name)) { Error(head.Number, $"\"{name}\" isn't a name for a task"); return false; }
            if (open < 0) return true;
            var close = head.Text.LastIndexOf(')');
            if (close < open || head.Text[(close + 1)..].Trim().Length > 0) { Error(head.Number, $"Expected \"{name}(parameter, ...)\""); return false; }
            parameters = [.. head.Text[(open + 1)..close].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];
            foreach (var p in parameters)
                if (!IsName(p)) { Error(head.Number, $"\"{p}\" isn't a name for a parameter"); return false; }
            if (parameters.Distinct().Count() != parameters.Length) { Error(head.Number, "Two parameters have the same name"); return false; }
            return true;
        }

        void DeclareTask(Line head, bool compound)
        {
            if (!TryHeader(head, out var name, out var parameters)) return;
            if (domain.Tasks.ContainsKey(name)) { Error(head.Number, $"There's already a task called {name}"); return; }
            domain.Tasks[name] = compound
                ? new HtnCompound { Name = name, Parameters = parameters, Line = head.Number }
                : new HtnAction { Name = name, Parameters = parameters, Line = head.Number, Operator = name, OperatorArgs = [] };
        }

        // ------------------------------------------------------------ bodies

        HtnExpr.NameResolver Names(string[] parameters) => name =>
        {
            var p = Array.IndexOf(parameters, name);
            if (p >= 0) return (true, p);
            var f = domain.FactIndex(name);
            return f >= 0 ? (false, f) : null;
        };

        HtnExpr? Expression(string text, int line, string[] parameters, string what)
        {
            try { return HtnExpr.Parse(text, Names(parameters)); }
            catch (HtnExpr.ParseException e) { Error(line, $"{what}: {e.Message}"); return null; }
        }

        HtnCall? ReadCall(string text, int line, string[] parameters)
        {
            var name = FirstWord(text, out var rest);
            if (!IsName(name)) { Error(line, $"\"{text}\" isn't a task (write a task's name, then its arguments in brackets)"); return null; }
            var args = new List<HtnExpr>();
            if (rest.Length > 0)
            {
                try
                {
                    args = HtnExpr.ParseArguments(rest, Names(parameters), out var used);
                    if (rest[Math.Min(used, rest.Length)..].Trim().Length > 0) { Error(line, $"Didn't expect \"{rest[used..].Trim()}\" after {name}'s arguments"); return null; }
                }
                catch (HtnExpr.ParseException e) { Error(line, $"{name}: {e.Message}"); return null; }
            }
            return new HtnCall { TaskName = name, Args = [.. args], Line = line, Text = text };
        }

        void ReadCompound(HtnCompound task, List<Line> body)
        {
            HtnMethod? current = null;
            foreach (var line in body)
            {
                var word = FirstWord(line.Text, out var rest);
                if (word == "method")
                {
                    var label = FirstWord(rest, out var afterLabel);
                    if (label == "when") { label = ""; afterLabel = rest; }
                    HtnExpr? when = null;
                    if (afterLabel.Length > 0)
                    {
                        if (FirstWord(afterLabel, out var condition) != "when") { Error(line.Number, "A method is \"method Label when condition\""); continue; }
                        when = Expression(condition, line.Number, task.Parameters, "The method's condition");
                        if (when is null) continue;
                    }
                    current = new HtnMethod { Label = label.Length > 0 ? label : $"#{task.Methods.Count + 1}", When = when, Line = line.Number };
                    task.Methods.Add(current);
                    continue;
                }
                if (current is null) { Error(line.Number, "Subtasks go inside a method (start one with \"method\")"); continue; }
                if (ReadCall(line.Text, line.Number, task.Parameters) is { } call) current.Subtasks.Add(call);
            }
        }

        void ReadAction(HtnAction action, List<Line> body)
        {
            HtnExpr? when = null;
            var runSeen = false;
            foreach (var line in body)
            {
                var word = FirstWord(line.Text, out var rest);
                switch (word)
                {
                    case "when":
                        if (when is not null) { Error(line.Number, "An action has one \"when\" (join conditions with and)"); break; }
                        when = Expression(rest, line.Number, action.Parameters, "The action's condition");
                        break;
                    case "effect":
                        ReadEffect(action, rest, line);
                        break;
                    case "run":
                        if (runSeen) { Error(line.Number, "An action has one \"run\""); break; }
                        runSeen = true;
                        if (ReadCall(rest, line.Number, action.Parameters) is { } call)
                        {
                            action.Operator = call.TaskName;
                            action.OperatorArgs = call.Args;
                        }
                        break;
                    default:
                        Error(line.Number, $"Unexpected \"{word}\" in an action (it has: when, effect, run)");
                        break;
                }
            }
            action.When = when;
            if (!runSeen) action.OperatorArgs = [.. action.Parameters.Select((p, i) => Expression(p, action.Line, action.Parameters, "")!)];
        }

        void ReadEffect(HtnAction action, string text, Line line)
        {
            string[] operators = ["+=", "-=", "*=", "/=", "="];
            foreach (var op in operators)
            {
                var at = text.IndexOf(op, StringComparison.Ordinal);
                if (at <= 0) continue;
                var name = text[..at].Trim();
                if (!IsName(name)) continue;
                var fact = domain.FactIndex(name);
                if (fact < 0) { Error(line.Number, $"Unknown fact \"{name}\" (an action changes facts; declare it with: fact {name} = ...)"); return; }
                if (action.Parameters.Contains(name)) { Error(line.Number, $"\"{name}\" is a parameter, which can't be changed"); return; }
                var value = text[(at + op.Length)..].Trim();
                var full = op == "=" ? value : $"{name} {op[0]} ({value})";
                if (Expression(full, line.Number, action.Parameters, $"The effect on {name}") is { } expression)
                    action.Effects.Add(new HtnEffect(fact, expression, $"{name} {op} {value}"));
                return;
            }
            Error(line.Number, "An effect is \"effect fact = value\" (or +=, -=, *=, /=)");
        }

        // ------------------------------------------------------------ checking the whole

        void Resolve()
        {
            foreach (var compound in domain.Compounds)
            {
                if (compound.Methods.Count == 0) Error(compound.Line, $"{compound.Name} has no methods, so it can't be done");
                foreach (var method in compound.Methods)
                    foreach (var call in method.Subtasks) Link(call);
            }
            foreach (var action in domain.Actions)
                if (action.OperatorArgs.Any(a => a is null)) action.OperatorArgs = [];

            if (domain.Goal is { } goal)
            {
                if (domain.Find(goal) is not { } task) Error(domain.GoalLine, $"The goal \"{goal}\" isn't a task in this file");
                else if (task.Parameters.Length > 0) Error(domain.GoalLine, $"The goal \"{goal}\" takes arguments; a goal can't");
            }
            else Warn(1, "No goal: add \"goal TaskName\" (or give the Planner a goal)");
        }

        void Link(HtnCall call)
        {
            if (domain.Find(call.TaskName) is not { } task)
            {
                Error(call.Line, $"Unknown task \"{call.TaskName}\"");
                return;
            }
            call.Task = task;
            if (call.Args.Length != task.Parameters.Length)
                Error(call.Line, $"{task.Name} takes {task.Parameters.Length} argument{(task.Parameters.Length == 1 ? "" : "s")}, but is given {call.Args.Length}");
        }
    }

    // ---------------------------------------------------------------- showing it

    /// <summary>The structure as short text lines (for the Inspector and logs): each task and the methods that do it.</summary>
    public IEnumerable<string> Outline()
    {
        foreach (var task in Tasks.Values.Where(t => t.Line > 0).OrderBy(t => t.Line))
        {
            var signature = task.Parameters.Length == 0 ? task.Name : $"{task.Name}({string.Join(", ", task.Parameters)})";
            if (task is HtnCompound compound)
            {
                yield return $"task {signature}";
                foreach (var method in compound.Methods)
                    yield return $"  {method.Label}{(method.When is null ? "" : "  when " + method.When.Text)}: {string.Join(" → ", method.Subtasks.Select(c => c.Text))}";
            }
            else if (task is HtnAction action)
            {
                yield return $"action {signature}{(action.When is null ? "" : "  when " + action.When.Text)}{(action.Effects.Count == 0 ? "" : "  → " + string.Join(", ", action.Effects.Select(e => e.Text)))}";
            }
        }
    }

    internal static string Number(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
}
