using System.Globalization;
using System.Text.RegularExpressions;

namespace Geewiz.Editor.Builtins;

// ---------------------------------------------------------------- the layout language
//
//   layout {
//       hide unlisted                          // only what's listed here is shown
//       group "Movement" {                     // a foldable section
//           speed slider 0..20 tooltip "m/s"   // field, with a slider and a tooltip
//           "Jump" jumpHeight                  // field with its own label
//           Rigidbody.mass                     // a field of another component on the object
//       }
//       row { health armour }                  // side by side
//       table2x3("Str" str, "Dex" dex, "Con" con, wis, int_, cha)   // 2 columns, 3 rows, filled row by row
//       tabs { tab "Stats" { ... } tab "Debug" { ... } }
//       label "Notes"   space   separator
//       button "Reset" -> Reset()              // calls a method of the script
//       statBlock(str, dex)                    // a template from a .layout file
//   }
//
//   // Stats.layout
//   template statBlock(a, b) { group "Stats" { row { a b } } }

/// <summary>One element of an Inspector layout. <see cref="Line"/> is the line in the source file.</summary>
public abstract record LayoutItem(int Line);

/// <summary>A field: <c>"Label" path slider 0..1 tooltip "text" readonly</c>. Path is <c>field</c> or <c>Component.member</c>.</summary>
public sealed record LayoutField(int Line, string Path, string? Label = null, float? Min = null, float? Max = null, string? Tooltip = null, bool ReadOnly = false) : LayoutItem(Line);

public sealed record LayoutGroup(int Line, string Title, IReadOnlyList<LayoutItem> Items) : LayoutItem(Line);

public sealed record LayoutRow(int Line, IReadOnlyList<LayoutItem> Items) : LayoutItem(Line);

public sealed record LayoutTabs(int Line, IReadOnlyList<(string Title, IReadOnlyList<LayoutItem> Items)> Tabs) : LayoutItem(Line);

/// <summary>A grid of <see cref="Columns"/> × <see cref="Rows"/>; null cells are empty.</summary>
public sealed record LayoutTable(int Line, int Columns, int Rows, IReadOnlyList<LayoutItem?> Cells) : LayoutItem(Line);

public sealed record LayoutLabel(int Line, string Text) : LayoutItem(Line);

public sealed record LayoutSpace(int Line) : LayoutItem(Line);

public sealed record LayoutSeparator(int Line) : LayoutItem(Line);

public sealed record LayoutButton(int Line, string Text, string Method) : LayoutItem(Line);

/// <summary><c>name(args)</c> before expansion: a built-in table or a template.</summary>
public sealed record LayoutCall(int Line, string Name, IReadOnlyList<LayoutItem?> Args) : LayoutItem(Line);

/// <summary>A problem found while expanding, shown where it happened.</summary>
public sealed record LayoutProblem(int Line, string Message) : LayoutItem(Line);

public sealed record LayoutTemplate(string Name, IReadOnlyList<string> Parameters, IReadOnlyList<LayoutItem> Body, string File, int Line);

/// <summary>A parsed layout. <see cref="Error"/> (with its line) means it couldn't be read, and the default display is used.</summary>
public sealed record InspectorLayout(string File, bool HideUnlisted, IReadOnlyList<LayoutItem> Items, IReadOnlyList<LayoutTemplate> Templates, string? Error = null, int ErrorLine = 0)
{
    public static InspectorLayout Failed(string file, string error, int line) => new(file, false, [], [], error, line);
}

public sealed class LayoutSyntaxException(string message, int line) : Exception(message)
{
    public int Line { get; } = line;
}

/// <summary>Reads layout text into <see cref="InspectorLayout"/>s.</summary>
public static partial class LayoutParser
{
    enum Kind { Word, String, Number, Symbol, End }

    readonly record struct Token(Kind Kind, string Text, int Line);

    [GeneratedRegex(@"^table(\d+)x(\d+)$")]
    private static partial Regex TableName();

    static readonly HashSet<string> Keywords = ["hide", "group", "row", "tabs", "tab", "space", "separator", "label", "button", "template", "slider", "tooltip", "readonly"];

    /// <param name="firstLine">The file line where <paramref name="text"/> starts.</param>
    public static InspectorLayout Parse(string text, string file, int firstLine = 1)
    {
        try
        {
            var parser = new Parser(Tokenize(text, firstLine));
            var (hide, items, templates) = parser.Body(topLevel: true);
            return new InspectorLayout(file, hide, items, [.. templates.Select(t => t with { File = file })]);
        }
        catch (LayoutSyntaxException e)
        {
            return InspectorLayout.Failed(file, e.Message, e.Line);
        }
    }

    // ---------------------------------------------------------------- expansion

    /// <summary>
    /// Replaces table and template calls with what they stand for. Unknown names and wrong argument counts
    /// become <see cref="LayoutProblem"/>s in place, so the rest of the layout still shows.
    /// </summary>
    public static IReadOnlyList<LayoutItem> Expand(IReadOnlyList<LayoutItem> items, IReadOnlyDictionary<string, LayoutTemplate> templates) =>
        ExpandAll(items, templates, depth: 0);

    static List<LayoutItem> ExpandAll(IReadOnlyList<LayoutItem> items, IReadOnlyDictionary<string, LayoutTemplate> templates, int depth) =>
        [.. items.SelectMany(item => ExpandItem(item, templates, depth))];

    static IEnumerable<LayoutItem> ExpandItem(LayoutItem item, IReadOnlyDictionary<string, LayoutTemplate> templates, int depth)
    {
        switch (item)
        {
            case LayoutGroup g:
                return [g with { Items = ExpandAll(g.Items, templates, depth) }];
            case LayoutRow r:
                return [r with { Items = ExpandAll(r.Items, templates, depth) }];
            case LayoutTabs t:
                return [t with { Tabs = [.. t.Tabs.Select(tab => (tab.Title, (IReadOnlyList<LayoutItem>)ExpandAll(tab.Items, templates, depth)))] }];
            case LayoutTable table:
                return [table with { Cells = [.. table.Cells.Select(c => c is null ? null : Single(ExpandItem(c, templates, depth), c.Line))] }];
            case LayoutCall call:
                return ExpandCall(call, templates, depth);
            default:
                return [item];
        }
    }

    static LayoutItem Single(IEnumerable<LayoutItem> items, int line)
    {
        var list = items.ToList();
        return list.Count == 1 ? list[0] : new LayoutRow(line, list);
    }

    static IEnumerable<LayoutItem> ExpandCall(LayoutCall call, IReadOnlyDictionary<string, LayoutTemplate> templates, int depth)
    {
        if (depth > 16) return [new LayoutProblem(call.Line, $"{call.Name}(...): templates nest too deeply (does one use itself?).")];

        if (TableName().Match(call.Name) is { Success: true } match)
        {
            var columns = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
            var rows = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
            if (columns is < 1 or > 16 || rows is < 1 or > 64)
                return [new LayoutProblem(call.Line, $"{call.Name}: tables can be 1 to 16 columns and 1 to 64 rows.")];
            if (call.Args.Count > columns * rows)
                return [new LayoutProblem(call.Line, $"{call.Name} has room for {columns * rows} cells but was given {call.Args.Count}.")];
            var cells = call.Args.Select(a => a is null ? null : Single(ExpandItem(a, templates, depth + 1), a.Line)).ToList();
            return [new LayoutTable(call.Line, columns, rows, cells)];
        }

        if (!templates.TryGetValue(call.Name, out var template))
            return [new LayoutProblem(call.Line, $"No template called \"{call.Name}\". Templates go in .layout files: template {call.Name}(a, b) {{ ... }}")];
        if (call.Args.Count > template.Parameters.Count)
            return [new LayoutProblem(call.Line, $"{call.Name} takes {template.Parameters.Count} argument{(template.Parameters.Count == 1 ? "" : "s")} but was given {call.Args.Count}.")];

        var bindings = new Dictionary<string, LayoutItem?>(StringComparer.Ordinal);
        for (var i = 0; i < template.Parameters.Count; i++) bindings[template.Parameters[i]] = i < call.Args.Count ? call.Args[i] : null;
        var body = template.Body.Select(item => Substitute(item, bindings)).OfType<LayoutItem>().ToList();
        return ExpandAll(body, templates, depth + 1);
    }

    /// <summary>Puts call arguments in place of a template's parameters. A missing argument leaves nothing (an empty cell in tables).</summary>
    static LayoutItem? Substitute(LayoutItem item, IReadOnlyDictionary<string, LayoutItem?> bindings) => item switch
    {
        LayoutField f when bindings.TryGetValue(f.Path, out var arg) => arg switch
        {
            null => null,
            LayoutField a => a with
            {
                Label = a.Label ?? f.Label,
                Min = a.Min ?? f.Min,
                Max = a.Max ?? f.Max,
                Tooltip = a.Tooltip ?? f.Tooltip,
                ReadOnly = a.ReadOnly || f.ReadOnly,
            },
            _ => arg,
        },
        LayoutGroup g => g with { Items = [.. g.Items.Select(i => Substitute(i, bindings)).OfType<LayoutItem>()] },
        LayoutRow r => r with { Items = [.. r.Items.Select(i => Substitute(i, bindings)).OfType<LayoutItem>()] },
        LayoutTabs t => t with { Tabs = [.. t.Tabs.Select(tab => (tab.Title, (IReadOnlyList<LayoutItem>)[.. tab.Items.Select(i => Substitute(i, bindings)).OfType<LayoutItem>()]))] },
        LayoutTable t => t with { Cells = [.. t.Cells.Select(c => c is null ? null : Substitute(c, bindings))] },
        LayoutCall c => c with { Args = [.. c.Args.Select(a => a is null ? null : Substitute(a, bindings))] },
        _ => item,
    };

    // ---------------------------------------------------------------- tokens

    static List<Token> Tokenize(string text, int firstLine)
    {
        var tokens = new List<Token>();
        var line = firstLine;
        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];
            if (c == '\n') { line++; i++; continue; }
            if (char.IsWhiteSpace(c) || c == ',' || c == ';') { i++; continue; } // commas and semicolons are optional separators
            if (c == '/' && i + 1 < text.Length && text[i + 1] == '/')
            {
                while (i < text.Length && text[i] != '\n') i++;
                continue;
            }
            if (c == '"')
            {
                var start = line;
                var value = new System.Text.StringBuilder();
                i++;
                while (true)
                {
                    if (i >= text.Length || text[i] == '\n') throw new LayoutSyntaxException("This text is missing its closing \".", start);
                    if (text[i] == '"') { i++; break; }
                    if (text[i] == '\\' && i + 1 < text.Length) { value.Append(text[i + 1] == 'n' ? '\n' : text[i + 1]); i += 2; continue; }
                    value.Append(text[i++]);
                }
                tokens.Add(new Token(Kind.String, value.ToString(), start));
                continue;
            }
            if (char.IsDigit(c) || (c is '-' or '.' && i + 1 < text.Length && char.IsDigit(text[i + 1]) && !(c == '.' && i > 0 && text[i - 1] == '.')))
            {
                var start = i++;
                while (i < text.Length && (char.IsDigit(text[i]) || (text[i] == '.' && i + 1 < text.Length && char.IsDigit(text[i + 1])))) i++;
                tokens.Add(new Token(Kind.Number, text[start..i], line));
                continue;
            }
            if (char.IsLetter(c) || c == '_')
            {
                var start = i;
                while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] == '_' ||
                       (text[i] == '.' && i + 1 < text.Length && (char.IsLetter(text[i + 1]) || text[i + 1] == '_')))) i++;
                tokens.Add(new Token(Kind.Word, text[start..i], line));
                continue;
            }
            if (c == '.' && i + 1 < text.Length && text[i + 1] == '.') { tokens.Add(new Token(Kind.Symbol, "..", line)); i += 2; continue; }
            if (c == '-' && i + 1 < text.Length && text[i + 1] == '>') { tokens.Add(new Token(Kind.Symbol, "->", line)); i += 2; continue; }
            if (c is '{' or '}' or '(' or ')') { tokens.Add(new Token(Kind.Symbol, c.ToString(), line)); i++; continue; }
            throw new LayoutSyntaxException($"Unexpected \"{c}\".", line);
        }
        tokens.Add(new Token(Kind.End, "", line));
        return tokens;
    }

    // ---------------------------------------------------------------- grammar

    sealed class Parser(List<Token> tokens)
    {
        int _at;

        Token Peek(int ahead = 0) => tokens[Math.Min(_at + ahead, tokens.Count - 1)];
        Token Next() => tokens[Math.Min(_at++, tokens.Count - 1)];
        bool IsSymbol(string s, int ahead = 0) => Peek(ahead) is { Kind: Kind.Symbol } t && t.Text == s;
        bool IsWord(string s, int ahead = 0) => Peek(ahead) is { Kind: Kind.Word } t && t.Text == s;

        Token Expect(Kind kind, string what)
        {
            var token = Peek();
            if (token.Kind != kind) throw new LayoutSyntaxException($"Expected {what} but found {Describe(token)}.", token.Line);
            return Next();
        }

        void ExpectSymbol(string symbol)
        {
            var token = Peek();
            if (!IsSymbol(symbol)) throw new LayoutSyntaxException($"Expected \"{symbol}\" but found {Describe(token)}.", token.Line);
            Next();
        }

        static string Describe(Token t) => t.Kind switch
        {
            Kind.End => "the end",
            Kind.String => $"\"{t.Text}\" (text)",
            _ => $"\"{t.Text}\"",
        };

        public (bool Hide, List<LayoutItem> Items, List<LayoutTemplate> Templates) Body(bool topLevel)
        {
            var hide = false;
            var items = new List<LayoutItem>();
            var templates = new List<LayoutTemplate>();
            while (Peek().Kind != Kind.End && !IsSymbol("}"))
            {
                if (IsWord("hide"))
                {
                    var token = Next();
                    if (!IsWord("unlisted")) throw new LayoutSyntaxException("Did you mean \"hide unlisted\"?", token.Line);
                    Next();
                    hide = true;
                }
                else if (IsWord("template"))
                {
                    if (!topLevel) throw new LayoutSyntaxException("Templates are defined at the top level, not inside groups.", Peek().Line);
                    templates.Add(Template());
                }
                else
                {
                    items.Add(Item());
                }
            }
            if (topLevel && IsSymbol("}")) throw new LayoutSyntaxException("There's an extra \"}\".", Peek().Line);
            return (hide, items, templates);
        }

        List<LayoutItem> Block()
        {
            ExpectSymbol("{");
            var start = _at;
            var (hide, items, _) = Body(topLevel: false);
            if (hide) throw new LayoutSyntaxException("\"hide unlisted\" goes at the top of the layout.", tokens[start].Line);
            if (Peek().Kind == Kind.End) throw new LayoutSyntaxException("A \"{\" is missing its closing \"}\".", Peek().Line);
            ExpectSymbol("}");
            return items;
        }

        LayoutTemplate Template()
        {
            var keyword = Next();
            var name = Expect(Kind.Word, "the template's name").Text;
            if (Keywords.Contains(name) || name.Contains('.')) throw new LayoutSyntaxException($"\"{name}\" can't be a template name.", keyword.Line);
            ExpectSymbol("(");
            var parameters = new List<string>();
            while (!IsSymbol(")"))
            {
                var p = Expect(Kind.Word, "a parameter name or \")\"");
                if (p.Text.Contains('.') || Keywords.Contains(p.Text)) throw new LayoutSyntaxException($"\"{p.Text}\" can't be a parameter name.", p.Line);
                parameters.Add(p.Text);
            }
            Next();
            var body = Block();
            return new LayoutTemplate(name, parameters, body, "", keyword.Line);
        }

        LayoutItem Item()
        {
            var token = Peek();
            if (token.Kind == Kind.String)
            {
                var label = Next().Text;
                if (Peek().Kind != Kind.Word || Keywords.Contains(Peek().Text) || IsSymbol("(", 1))
                    throw new LayoutSyntaxException($"\"{label}\" should be followed by the field it labels (for text on its own, use label \"{label}\").", token.Line);
                return Field(label);
            }
            if (token.Kind != Kind.Word) throw new LayoutSyntaxException($"Expected a field, group, row, table... but found {Describe(token)}.", token.Line);

            switch (token.Text)
            {
                case "group":
                    Next();
                    return new LayoutGroup(token.Line, Expect(Kind.String, "the group's title in quotes").Text, Block());
                case "row":
                    Next();
                    return new LayoutRow(token.Line, Block());
                case "tabs":
                {
                    Next();
                    ExpectSymbol("{");
                    var tabs = new List<(string, IReadOnlyList<LayoutItem>)>();
                    while (!IsSymbol("}"))
                    {
                        if (!IsWord("tab")) throw new LayoutSyntaxException($"Inside tabs {{ }}, expected tab \"Title\" {{ ... }} but found {Describe(Peek())}.", Peek().Line);
                        Next();
                        tabs.Add((Expect(Kind.String, "the tab's title in quotes").Text, Block()));
                    }
                    Next();
                    if (tabs.Count == 0) throw new LayoutSyntaxException("tabs { } needs at least one tab.", token.Line);
                    return new LayoutTabs(token.Line, tabs);
                }
                case "space":
                    Next();
                    return new LayoutSpace(token.Line);
                case "separator":
                    Next();
                    return new LayoutSeparator(token.Line);
                case "label":
                    Next();
                    return new LayoutLabel(token.Line, Expect(Kind.String, "the label's text in quotes").Text);
                case "button":
                {
                    Next();
                    var text = Expect(Kind.String, "the button's text in quotes").Text;
                    ExpectSymbol("->");
                    var method = Expect(Kind.Word, "the method to call").Text;
                    ExpectSymbol("(");
                    ExpectSymbol(")");
                    return new LayoutButton(token.Line, text, method);
                }
                case "tab":
                    throw new LayoutSyntaxException("tab goes inside tabs { }.", token.Line);
                case "slider" or "tooltip" or "readonly":
                    throw new LayoutSyntaxException($"{token.Text} goes after a field, e.g. speed {token.Text}{(token.Text == "slider" ? " 0..10" : token.Text == "tooltip" ? " \"...\"" : "")}.", token.Line);
            }

            if (IsSymbol("(", 1)) return Call();
            return Field(null);
        }

        LayoutCall Call()
        {
            var name = Next();
            Next(); // (
            var args = new List<LayoutItem?>();
            while (!IsSymbol(")"))
            {
                if (Peek().Kind == Kind.End) throw new LayoutSyntaxException($"{name.Text}( is missing its closing \")\".", name.Line);
                if (IsWord("_") || IsWord("empty")) { Next(); args.Add(null); continue; } // an empty cell
                args.Add(Item());
            }
            Next();
            return new LayoutCall(name.Line, name.Text, args);
        }

        LayoutField Field(string? label)
        {
            var path = Next();
            var field = new LayoutField(path.Line, path.Text, label);
            while (true)
            {
                if (IsWord("slider"))
                {
                    var at = Next();
                    var min = Number("the slider's lowest value");
                    if (!IsSymbol("..")) throw new LayoutSyntaxException("Write the slider's range as min..max, e.g. slider 0..10.", at.Line);
                    Next();
                    var max = Number("the slider's highest value");
                    if (max <= min) throw new LayoutSyntaxException($"The slider's range {min}..{max} is empty.", at.Line);
                    field = field with { Min = min, Max = max };
                }
                else if (IsWord("tooltip"))
                {
                    Next();
                    field = field with { Tooltip = Expect(Kind.String, "the tooltip's text in quotes").Text };
                }
                else if (IsWord("readonly"))
                {
                    Next();
                    field = field with { ReadOnly = true };
                }
                else return field;
            }
        }

        float Number(string what) =>
            float.Parse(Expect(Kind.Number, what).Text, NumberStyles.Float, CultureInfo.InvariantCulture);
    }
}
