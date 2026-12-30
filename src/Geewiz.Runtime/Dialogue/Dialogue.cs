using System.Collections.Concurrent;
using Geewiz.Core;

namespace Geewiz;

/// <summary>
/// Dialogue files (<c>.dialogue</c>, see <see cref="DialogueFile"/>) and what conversations share: the game's variables, commands and functions.
/// <code>
/// var talk = Dialogue.Start("Assets/Dialogue/Town.dialogue", "Gregg");   // or let a DialogueBox run it
/// Dialogue.AddCommand("shake", args => Camera.Main?.Shake(...));
/// Dialogue.AddFunction("has_item", args => Inventory.Has((string)args[0]));
/// if (Dialogue.Variables.GetBool("metGregg")) ...
/// </code>
/// </summary>
public static class Dialogue
{
    public const string Extension = ".dialogue";

    /// <summary>The open project's folder, for resolving file paths. Set by the editor and the player.</summary>
    public static string? ProjectRoot { get; set; }

    public static bool IsDialogue(string path) => path.EndsWith(Extension, StringComparison.OrdinalIgnoreCase);

    sealed record Cached(DialogueFile File, DateTime WrittenUtc, long CheckedAt);
    static readonly Dictionary<string, Cached> Files = new(StringComparer.Ordinal);

    public static void Clear()
    {
        lock (Files) Files.Clear();
    }

    /// <summary>
    /// The dialogue file at a project path ("Assets/Dialogue/Town.dialogue"), read once and again when it changes; null if there's no such file. Its
    /// mistakes are logged when it's read.
    /// </summary>
    public static DialogueFile? Load(string? reference)
    {
        if (string.IsNullOrWhiteSpace(reference)) return null;
        var path = ProjectRoot is { } root && !Path.IsPathRooted(reference) ? Path.Combine(root, reference.Replace('/', Path.DirectorySeparatorChar)) : reference;
        var now = Environment.TickCount64;
        lock (Files)
        {
            if (Files.TryGetValue(reference, out var cached) && now - cached.CheckedAt < 500) return cached.File;
            if (!System.IO.File.Exists(path))
            {
                Files.Remove(reference);
                return null;
            }
            var written = System.IO.File.GetLastWriteTimeUtc(path);
            if (cached is not null && cached.WrittenUtc == written)
            {
                Files[reference] = cached with { CheckedAt = now };
                return cached.File;
            }
            DialogueFile file;
            try { file = DialogueFile.Parse(System.IO.File.ReadAllText(path), reference); }
            catch (IOException e)
            {
                Log.Error($"Couldn't read {reference}: {e.Message}");
                return cached?.File;
            }
            foreach (var problem in file.Diagnostics) Log.Warning(problem.ToString());
            Files[reference] = new Cached(file, written, now);
            return file;
        }
    }

    /// <summary>Reads dialogue from text (for dialogue made in code, or tests).</summary>
    public static DialogueFile Parse(string text, string name = "Dialogue") => DialogueFile.Parse(text, name);

    /// <summary>Starts a conversation from a file at <paramref name="node"/>, calling commands on the running scene's scripts. Null if the file isn't there.</summary>
    public static Conversation? Start(string file, string? node = null)
    {
        if (Load(file) is not { } dialogue)
        {
            Log.Warning($"There's no dialogue file {file}.");
            return null;
        }
        var conversation = new Conversation(dialogue, ScriptRunner.ActiveScene);
        conversation.Start(node);
        return conversation;
    }

    // ---------------------------------------------------------------- what conversations share

    static readonly DialogueVariables Outside = new();

    /// <summary>The game's dialogue variables: kept through scene changes, fresh each time Play starts. (Outside a game: one set for everything.)</summary>
    public static DialogueVariables Variables => GameSession.Current?.DialogueVariables ?? Outside;

    static readonly ConcurrentDictionary<string, Func<string[], Routine?>> CommandTable = new(StringComparer.OrdinalIgnoreCase);
    static readonly ConcurrentDictionary<string, Func<object[], object?>> FunctionTable = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A command every conversation can use: <c>&lt;&lt;name word word&gt;&gt;</c> calls <paramref name="action"/> with the words (registering a name again replaces it).</summary>
    public static void AddCommand(string name, Action<string[]> action) => CommandTable[name] = args => { action(args); return null; };

    /// <summary>A command that takes time: the conversation waits until the routine it returns has finished.</summary>
    public static void AddCommand(string name, Func<string[], Routine> action) => CommandTable[name] = args => action(args);

    public static void RemoveCommand(string name) => CommandTable.TryRemove(name, out _);

    internal static Func<string[], Routine?>? FindCommand(string name) => CommandTable.TryGetValue(name, out var c) ? c : null;

    /// <summary>
    /// A function for dialogue expressions: <c>&lt;&lt;if has_item("key")&gt;&gt;</c>. Its arguments arrive as doubles, bools and strings; return one of those
    /// (other numbers are turned into doubles). Built in: <c>visited(node)</c>, <c>visited_count(node)</c>, <c>random()</c>, <c>random_range(a, b)</c>,
    /// <c>dice(sides)</c>, <c>round</c>, <c>floor</c>, <c>ceil</c>, <c>min</c>, <c>max</c>, <c>abs</c>.
    /// </summary>
    public static void AddFunction(string name, Func<object[], object?> function) => FunctionTable[name] = function;

    internal static object CallFunction(string name, object[] args, DialogueVariables variables)
    {
        double N(int i) => i < args.Length ? DialogueExpression.Number(args[i]) : 0;
        string S(int i) => i < args.Length ? DialogueExpression.Format(args[i]) : "";
        switch (name.ToLowerInvariant())
        {
            case "visited": return variables.Visits(S(0)) > 0;
            case "visited_count": return (double)variables.Visits(S(0));
            case "random": return Random.Shared.NextDouble();
            case "random_range": return (double)Random.Shared.Next((int)Math.Min(N(0), N(1)), (int)Math.Max(N(0), N(1)) + 1);
            case "dice": return (double)Random.Shared.Next(1, Math.Max(1, (int)N(0)) + 1);
            case "round": return Math.Round(N(0), MidpointRounding.AwayFromZero);
            case "floor": return Math.Floor(N(0));
            case "ceil": return Math.Ceiling(N(0));
            case "abs": return Math.Abs(N(0));
            case "min": return Math.Min(N(0), N(1));
            case "max": return Math.Max(N(0), N(1));
            case "quest_active": return Quests.State(S(0)) == QuestState.Active;
            case "quest_done": return Quests.State(S(0)) == QuestState.Done;
            case "quest_failed": return Quests.State(S(0)) == QuestState.Failed;
            case "quest_ready": return Quests.Find(S(0)) is { } ready && Quests.CanStart(ready);
            // How many of a step (from 1) are done; whether it is what the player is on.
            case "quest_count": return Quests.Find(S(0)) is { } counted ? (double)Quests.Count(counted, (int)N(1) - 1) : 0d;
            case "quest_step": return Quests.Find(S(0)) is { } on && Quests.IsOpen(on, (int)N(1) - 1);
        }
        if (!FunctionTable.TryGetValue(name, out var function))
        {
            WarnOnce($"A dialogue calls {name}(), which isn't a function (add it with Dialogue.AddFunction).");
            return false;
        }
        var result = function(args);
        return result switch
        {
            null => false,
            bool or string or double => result,
            IConvertible c when result is not char => DialogueExpression.Number(Convert.ToString(c, System.Globalization.CultureInfo.InvariantCulture)),
            _ => result.ToString() ?? "",
        };
    }

    static readonly ConcurrentDictionary<string, byte> Warned = new();

    internal static void WarnOnce(string message)
    {
        if (Warned.TryAdd(message, 0)) Log.Warning(message);
    }
}
