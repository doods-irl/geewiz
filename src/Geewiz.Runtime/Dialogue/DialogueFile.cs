using System.Text.RegularExpressions;

namespace Geewiz;

/// <summary>A mistake in a dialogue file, with where it is.</summary>
public sealed record DialogueDiagnostic(string File, int Line, string Message)
{
    public override string ToString() => $"{File} line {Line}: {Message}";
}

/// <summary>One step of a dialogue node (a line, a choice, a command...). Made by <see cref="DialogueFile.Parse"/>.</summary>
public abstract record DialogueStatement(int Line);

/// <summary>A line someone says (or narration, with no speaker), optionally only <c>&lt;&lt;if ...&gt;&gt;</c>.</summary>
public sealed record DialogueLineStatement(int Line, string? Speaker, DialogueText Text, IReadOnlyList<string> Tags, DialogueExpression? Condition) : DialogueStatement(Line);

/// <summary>A <c>&lt;&lt;command arguments&gt;&gt;</c> for the game to carry out (or the built-in <c>wait</c>).</summary>
public sealed record DialogueCommandStatement(int Line, DialogueText Text) : DialogueStatement(Line);

/// <summary><c>&lt;&lt;set $name to value&gt;&gt;</c> (or <c>=</c>, <c>+=</c>, <c>-=</c>, <c>*=</c>, <c>/=</c>); <c>&lt;&lt;declare ...&gt;&gt;</c> only sets it if it has no value yet.</summary>
public sealed record DialogueSetStatement(int Line, string Variable, string Operator, DialogueExpression Value, bool Declare) : DialogueStatement(Line);

/// <summary><c>&lt;&lt;if&gt;&gt; ... &lt;&lt;elseif&gt;&gt; ... &lt;&lt;else&gt;&gt; ... &lt;&lt;endif&gt;&gt;</c>: the first branch whose condition holds (the else has none).</summary>
public sealed record DialogueIfStatement(int Line, IReadOnlyList<(DialogueExpression? Condition, IReadOnlyList<DialogueStatement> Body)> Branches) : DialogueStatement(Line);

/// <summary>A choice for the player: consecutive <c>-&gt; option</c> lines, each with the lines indented under it.</summary>
public sealed record DialogueOptionsStatement(int Line, IReadOnlyList<DialogueOptionItem> Items) : DialogueStatement(Line);

/// <summary>One <c>-&gt; option</c>: its text, tags, an optional <c>&lt;&lt;if ...&gt;&gt;</c>, and what follows when it's chosen.</summary>
public sealed record DialogueOptionItem(int Line, DialogueText Text, IReadOnlyList<string> Tags, DialogueExpression? Condition, IReadOnlyList<DialogueStatement> Body);

/// <summary><c>&lt;&lt;jump Node&gt;&gt;</c>: carry on in another node (the name can be a <c>{$variable}</c>).</summary>
public sealed record DialogueJumpStatement(int Line, DialogueText Target) : DialogueStatement(Line);

/// <summary><c>&lt;&lt;stop&gt;&gt;</c>: the conversation ends here.</summary>
public sealed record DialogueStopStatement(int Line) : DialogueStatement(Line);

/// <summary>A node: a titled part of a conversation, between its <c>---</c> and <c>===</c>.</summary>
public sealed record DialogueNode(string Title, int Line, IReadOnlyDictionary<string, string> Headers, IReadOnlyList<string> Tags, IReadOnlyList<DialogueStatement> Body);

/// <summary>
/// A dialogue file (<c>.dialogue</c>), written like a screenplay in Yarn Spinner's style:
/// <code>
/// title: Start
/// ---
/// Gregg: They got pancakes now! #mood:happy
/// &lt;&lt;walk Angus OffLeft&gt;&gt;
/// &lt;&lt;wait 1&gt;&gt;
/// Angus: fine.
/// &lt;&lt;set $metGregg to true&gt;&gt;
/// -&gt; Ask about pancakes
///     Gregg: So many pancakes.
/// -&gt; Leave &lt;&lt;if $metGregg&gt;&gt;
///     &lt;&lt;jump Goodbye&gt;&gt;
/// ===
/// </code>
/// Lines are <c>Speaker: text</c> (or just text), with rich text tags (<c>&lt;shake&gt;AWOO&lt;/shake&gt;</c>), <c>{$variable}</c>s and trailing <c>#tags</c>. Options are
/// <c>-&gt;</c> lines with their consequences indented under them. Anything else in <c>&lt;&lt; &gt;&gt;</c> is a command for the game. <c>//</c> starts a comment line.
/// </summary>
public sealed class DialogueFile
{
    public string Name { get; }
    public IReadOnlyDictionary<string, DialogueNode> Nodes => _nodes;
    /// <summary>The first node in the file (where a conversation starts when no node is named and there's no "Start").</summary>
    public string? FirstNode { get; private set; }
    public IReadOnlyList<DialogueDiagnostic> Diagnostics => _diagnostics;

    readonly Dictionary<string, DialogueNode> _nodes = new(StringComparer.Ordinal);
    readonly List<DialogueDiagnostic> _diagnostics = [];

    DialogueFile(string name) => Name = name;

    // ---------------------------------------------------------------- reading

    readonly record struct SourceLine(int Number, int Indent, string Text);

    /// <summary>Reads a dialogue file's text. Mistakes are collected in <see cref="Diagnostics"/>; the rest still works.</summary>
    public static DialogueFile Parse(string text, string name = "Dialogue")
    {
        var file = new DialogueFile(name);
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        int i = 0;
        while (i < lines.Length)
        {
            // Headers ("title: Start", "tags: intro") up to ---.
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var start = i + 1;
            while (i < lines.Length && lines[i].Trim() != "---")
            {
                var header = lines[i].Trim();
                if (header.Length > 0 && !header.StartsWith("//", StringComparison.Ordinal))
                {
                    var colon = header.IndexOf(':');
                    if (colon > 0) headers[header[..colon].Trim()] = header[(colon + 1)..].Trim();
                    else file.Error(i + 1, $"\"{header}\" isn't a header (headers are \"name: value\", then --- starts the node)");
                }
                i++;
            }
            if (i >= lines.Length)
            {
                if (headers.Count > 0) file.Error(start, "a node's headers aren't followed by ---");
                break;
            }
            i++;   // ---
            var body = new List<SourceLine>();
            var closed = false;
            for (; i < lines.Length; i++)
            {
                if (lines[i].Trim() == "===") { closed = true; i++; break; }
                var raw = lines[i].Replace("\t", "    ");
                var trimmed = raw.TrimStart();
                if (trimmed.Length == 0 || trimmed.StartsWith("//", StringComparison.Ordinal)) continue;
                body.Add(new SourceLine(i + 1, raw.Length - trimmed.Length, trimmed.TrimEnd()));
            }
            if (!headers.TryGetValue("title", out var title) || title.Length == 0)
            {
                file.Error(start, "a node has no title (add \"title: Name\" above its ---)");
                continue;
            }
            if (!closed) file.Error(start, $"node \"{title}\" isn't closed with ===");
            if (title.Any(char.IsWhiteSpace)) file.Error(start, $"node title \"{title}\" has spaces (jump names are one word)");
            var reader = new BodyReader(file, body);
            var statements = reader.Block(0, false);
            if (file._nodes.ContainsKey(title)) file.Error(start, $"node \"{title}\" is defined twice; the second wins");
            var tags = headers.TryGetValue("tags", out var tagText) ? tagText.Split(' ', StringSplitOptions.RemoveEmptyEntries) : [];
            file._nodes[title] = new DialogueNode(title, start, headers, tags, statements);
            file.FirstNode ??= title;
        }
        // Jumps to nodes that aren't there (fixed names only; {$computed} ones are checked when they run).
        foreach (var node in file._nodes.Values)
            foreach (var jump in Walk(node.Body).OfType<DialogueJumpStatement>())
                if (jump.Target.IsPlain && !file._nodes.ContainsKey(jump.Target.Source.Trim()))
                    file.Error(jump.Line, $"jump to \"{jump.Target.Source.Trim()}\", which isn't a node in this file");
        return file;
    }

    /// <summary>Every statement of a body, branches and option bodies included.</summary>
    public static IEnumerable<DialogueStatement> Walk(IReadOnlyList<DialogueStatement> body)
    {
        foreach (var s in body)
        {
            yield return s;
            var inner = s switch
            {
                DialogueIfStatement i => i.Branches.SelectMany(b => Walk(b.Body)),
                DialogueOptionsStatement o => o.Items.SelectMany(item => Walk(item.Body)),
                _ => [],
            };
            foreach (var x in inner) yield return x;
        }
    }

    void Error(int line, string message) => _diagnostics.Add(new DialogueDiagnostic(Name, line, message));

    sealed class BodyReader(DialogueFile file, List<SourceLine> lines)
    {
        int _i;

        static readonly Regex Command = new(@"^<<\s*(.*?)\s*>>$", RegexOptions.Compiled);
        static readonly Regex TrailingTag = new(@"(?:^|\s)(#[^\s#]+)\s*$", RegexOptions.Compiled);
        static readonly Regex TrailingIf = new(@"<<\s*if\s+(.+?)\s*>>\s*$", RegexOptions.Compiled);
        static readonly Regex Speaker = new(@"^([\p{L}\p{N}_][\p{L}\p{N}_ .'\-]{0,47}):\s+(.*)$", RegexOptions.Compiled);

        /// <summary>Statements from here while lines are indented at least <paramref name="indent"/>, up to an else/elseif/endif if <paramref name="inIf"/>.</summary>
        public List<DialogueStatement> Block(int indent, bool inIf)
        {
            var body = new List<DialogueStatement>();
            while (_i < lines.Count)
            {
                var line = lines[_i];
                if (line.Indent < indent) break;
                var command = Command.Match(line.Text);
                if (command.Success)
                {
                    var inner = command.Groups[1].Value;
                    var keyword = FirstWord(inner).ToLowerInvariant();
                    if (keyword is "else" or "elseif" or "endif")
                    {
                        if (inIf) break;
                        file.Error(line.Number, $"<<{keyword}>> without an <<if>> above it");
                        _i++;
                        continue;
                    }
                    _i++;
                    if (Statement(line, keyword, inner, indent) is { } s) body.Add(s);
                    continue;
                }
                if (line.Text.StartsWith("->", StringComparison.Ordinal))
                {
                    body.Add(Options(line.Indent));
                    continue;
                }
                _i++;
                body.Add(Line(line));
            }
            return body;
        }

        static string FirstWord(string text)
        {
            var space = text.IndexOfAny([' ', '\t']);
            return space < 0 ? text : text[..space];
        }

        DialogueStatement? Statement(SourceLine line, string keyword, string inner, int indent)
        {
            var rest = inner[keyword.Length..].Trim();
            switch (keyword)
            {
                case "if": return If(line, rest, indent);
                case "set":
                case "declare":
                    var set = Regex.Match(rest, @"^(\$[\p{L}\p{N}_.]+)\s*(to|=|\+=|-=|\*=|/=)\s*(.+)$");
                    if (!set.Success) { file.Error(line.Number, $"<<{keyword}>> needs \"$name to value\""); return null; }
                    if (Expression(line, set.Groups[3].Value) is not { } value) return null;
                    return new DialogueSetStatement(line.Number, set.Groups[1].Value, set.Groups[2].Value == "to" ? "=" : set.Groups[2].Value, value, keyword == "declare");
                case "jump":
                    if (rest.Length == 0) { file.Error(line.Number, "<<jump>> needs a node's title"); return null; }
                    return new DialogueJumpStatement(line.Number, Text(line, rest));
                case "stop":
                    return new DialogueStopStatement(line.Number);
                case "":
                    file.Error(line.Number, "an empty <<>>");
                    return null;
                default:
                    return new DialogueCommandStatement(line.Number, Text(line, inner));
            }
        }

        DialogueStatement If(SourceLine line, string condition, int indent)
        {
            var branches = new List<(DialogueExpression?, IReadOnlyList<DialogueStatement>)>();
            var test = Expression(line, condition) ?? Falsehood;
            while (true)
            {
                var body = Block(indent, true);
                branches.Add((test, body));
                if (_i >= lines.Count)
                {
                    file.Error(line.Number, "<<if>> without an <<endif>>");
                    break;
                }
                var at = lines[_i];
                var inner = Command.Match(at.Text).Groups[1].Value;
                var keyword = FirstWord(inner).ToLowerInvariant();
                _i++;
                if (keyword == "endif") break;
                if (keyword == "elseif") { test = Expression(at, inner[keyword.Length..].Trim()) ?? Falsehood; continue; }
                // else: one last branch, then the endif.
                branches.Add((null, Block(indent, true)));
                if (_i < lines.Count && FirstWord(Command.Match(lines[_i].Text).Groups[1].Value).Equals("endif", StringComparison.OrdinalIgnoreCase)) _i++;
                else file.Error(at.Number, "<<else>> without an <<endif>> after it");
                break;
            }
            return new DialogueIfStatement(line.Number, branches);
        }

        static readonly DialogueExpression Falsehood = DialogueExpression.Parse("false");

        DialogueStatement Options(int indent)
        {
            var items = new List<DialogueOptionItem>();
            var first = lines[_i].Number;
            while (_i < lines.Count && lines[_i].Indent == indent && lines[_i].Text.StartsWith("->", StringComparison.Ordinal))
            {
                var line = lines[_i++];
                var text = line.Text[2..].Trim();
                var tags = Tags(ref text);
                DialogueExpression? condition = null;
                if (TrailingIf.Match(text) is { Success: true } when)
                {
                    condition = Expression(line, when.Groups[1].Value);
                    text = text[..when.Index].TrimEnd();
                }
                tags.AddRange(Tags(ref text));
                if (text.Length == 0) file.Error(line.Number, "an option with no text");
                var body = Block(indent + 1, false);
                items.Add(new DialogueOptionItem(line.Number, Text(line, text), tags, condition, body));
            }
            return new DialogueOptionsStatement(first, items);
        }

        DialogueStatement Line(SourceLine line)
        {
            var text = line.Text;
            var tags = Tags(ref text);
            DialogueExpression? condition = null;
            if (TrailingIf.Match(text) is { Success: true } when)
            {
                condition = Expression(line, when.Groups[1].Value);
                text = text[..when.Index].TrimEnd();
                tags.AddRange(Tags(ref text));
            }
            string? speaker = null;
            if (Speaker.Match(text) is { Success: true } said)
            {
                speaker = said.Groups[1].Value.Trim();
                text = said.Groups[2].Value;
            }
            return new DialogueLineStatement(line.Number, speaker, Text(line, text), tags, condition);
        }

        /// <summary>Takes the #tags off the end of <paramref name="text"/> (in the order written).</summary>
        static List<string> Tags(ref string text)
        {
            var tags = new List<string>();
            while (TrailingTag.Match(text) is { Success: true } tag && !(tag.Groups[1].Index > 0 && text[tag.Groups[1].Index - 1] == '\\'))
            {
                tags.Insert(0, tag.Groups[1].Value[1..]);
                text = text[..tag.Groups[1].Index].TrimEnd();
            }
            return tags;
        }

        DialogueText Text(SourceLine line, string text) => DialogueText.Parse(text, error => file.Error(line.Number, error));

        DialogueExpression? Expression(SourceLine line, string text)
        {
            try { return DialogueExpression.Parse(text); }
            catch (FormatException e)
            {
                file.Error(line.Number, $"\"{text}\": {e.Message}");
                return null;
            }
        }
    }
}
