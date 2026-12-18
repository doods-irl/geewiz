using System.Globalization;
using System.Text;

namespace Geewiz;

/// <summary>
/// An expression in a dialogue: <c>$gold >= 5 and not $metGregg</c>, <c>"Hi " + $name</c>, <c>visited("Bridge")</c>. Values are numbers, true/false and text.
/// Operators: <c>+ - * / %</c>, <c>== != &lt; &lt;= &gt; &gt;=</c> (also <c>is</c>, <c>eq</c>, <c>neq</c>, <c>lt</c>, <c>lte</c>, <c>gt</c>, <c>gte</c>), <c>and or not</c>
/// (also <c>&amp;&amp; || !</c>), brackets, and function calls (see <see cref="Dialogue.AddFunction"/>).
/// </summary>
public abstract class DialogueExpression
{
    /// <summary>Works out its value with these variables (and, for <c>visited</c>, these visits).</summary>
    public abstract object Evaluate(DialogueVariables variables);

    /// <summary>Reads an expression; throws <see cref="FormatException"/> with what's wrong.</summary>
    public static DialogueExpression Parse(string text)
    {
        var parser = new Parser(Tokenize(text));
        var expression = parser.Expression(0);
        if (!parser.AtEnd) throw new FormatException($"unexpected \"{parser.Peek.Text}\"");
        return expression;
    }

    /// <summary>Whether a value counts as yes: true, a number other than 0, text that isn't empty.</summary>
    public static bool IsTrue(object? value) => value switch
    {
        bool b => b,
        double d => d != 0,
        string s => s.Length > 0,
        null => false,
        _ => true,
    };

    /// <summary>A value as it appears in a line: numbers without needless decimals ("3", "2.5"), true/false.</summary>
    public static string Format(object? value) => value switch
    {
        double d => d.ToString("0.#####", CultureInfo.InvariantCulture),
        bool b => b ? "true" : "false",
        null => "",
        _ => value.ToString() ?? "",
    };

    internal static double Number(object? value) => value switch
    {
        double d => d,
        bool b => b ? 1 : 0,
        string s => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? n : 0,
        _ => 0,
    };

    // ---------------------------------------------------------------- the pieces

    sealed class Constant(object value) : DialogueExpression
    {
        public override object Evaluate(DialogueVariables variables) => value;
    }

    sealed class Variable(string name) : DialogueExpression
    {
        public override object Evaluate(DialogueVariables variables) => variables.Get(name);
    }

    sealed class Unary(string op, DialogueExpression operand) : DialogueExpression
    {
        public override object Evaluate(DialogueVariables variables)
        {
            var value = operand.Evaluate(variables);
            return op == "-" ? -Number(value) : !IsTrue(value);
        }
    }

    sealed class Binary(string op, DialogueExpression left, DialogueExpression right) : DialogueExpression
    {
        public override object Evaluate(DialogueVariables variables)
        {
            var a = left.Evaluate(variables);
            if (op == "and") return IsTrue(a) && IsTrue(right.Evaluate(variables));
            if (op == "or") return IsTrue(a) || IsTrue(right.Evaluate(variables));
            var b = right.Evaluate(variables);
            switch (op)
            {
                case "+" when a is string || b is string: return Format(a) + Format(b);
                case "+": return Number(a) + Number(b);
                case "-": return Number(a) - Number(b);
                case "*": return Number(a) * Number(b);
                case "/": return Number(b) == 0 ? 0d : Number(a) / Number(b);
                case "%": return Number(b) == 0 ? 0d : Number(a) % Number(b);
                case "==": return Same(a, b);
                case "!=": return !Same(a, b);
            }
            var order = a is string sa && b is string sb ? string.CompareOrdinal(sa, sb) : Number(a).CompareTo(Number(b));
            return op switch { "<" => order < 0, "<=" => order <= 0, ">" => order > 0, _ => order >= 0 };
        }

        static bool Same(object a, object b) => (a, b) switch
        {
            (string x, string y) => x == y,
            (bool x, bool y) => x == y,
            (double x, double y) => x == y,
            (bool x, double y) => (x ? 1 : 0) == y,
            (double x, bool y) => x == (y ? 1 : 0),
            _ => false,
        };
    }

    sealed class Call(string name, List<DialogueExpression> arguments) : DialogueExpression
    {
        public override object Evaluate(DialogueVariables variables)
        {
            var values = arguments.Select(a => a.Evaluate(variables)).ToArray();
            return Dialogue.CallFunction(name, values, variables);
        }
    }

    // ---------------------------------------------------------------- reading

    readonly record struct Token(char Kind, string Text, object? Value = null);   // n number, s string, v variable, i identifier, o operator

    static readonly string[] Operators = ["==", "!=", "<=", ">=", "&&", "||", "+", "-", "*", "/", "%", "<", ">", "!", "(", ")", ",", "="];

    static List<Token> Tokenize(string text)
    {
        var tokens = new List<Token>();
        int i = 0;
        while (i < text.Length)
        {
            var c = text[i];
            if (char.IsWhiteSpace(c)) { i++; continue; }
            if (char.IsDigit(c) || c == '.' && i + 1 < text.Length && char.IsDigit(text[i + 1]))
            {
                var start = i;
                while (i < text.Length && (char.IsDigit(text[i]) || text[i] == '.')) i++;
                tokens.Add(new Token('n', text[start..i], double.Parse(text[start..i], CultureInfo.InvariantCulture)));
                continue;
            }
            if (c == '"')
            {
                var s = new StringBuilder();
                i++;
                while (i < text.Length && text[i] != '"')
                {
                    if (text[i] == '\\' && i + 1 < text.Length) i++;
                    s.Append(text[i++]);
                }
                if (i >= text.Length) throw new FormatException("a text value isn't closed with \"");
                i++;
                tokens.Add(new Token('s', s.ToString(), s.ToString()));
                continue;
            }
            if (c == '$' || char.IsLetter(c) || c == '_')
            {
                var start = i++;
                while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] is '_' or '.')) i++;
                var word = text[start..i];
                if (c == '$')
                {
                    if (word.Length == 1) throw new FormatException("a $ without a variable name");
                    tokens.Add(new Token('v', word));
                }
                else tokens.Add(new Token('i', word));
                continue;
            }
            var op = Operators.FirstOrDefault(o => string.CompareOrdinal(text, i, o, 0, o.Length) == 0)
                     ?? throw new FormatException($"unexpected \"{c}\"");
            tokens.Add(new Token('o', op));
            i += op.Length;
        }
        return tokens;
    }

    sealed class Parser(List<Token> tokens)
    {
        int _at;
        public bool AtEnd => _at >= tokens.Count;
        public Token Peek => AtEnd ? new Token('e', "the end") : tokens[_at];

        static string? Infix(Token t) => t.Kind switch
        {
            'o' => t.Text switch { "&&" => "and", "||" => "or", "=" => "==", _ => t.Text },
            'i' => t.Text.ToLowerInvariant() switch
            {
                "and" => "and", "or" => "or", "is" or "eq" => "==", "neq" => "!=", "lt" => "<", "lte" => "<=", "gt" => ">", "gte" => ">=", _ => null,
            },
            _ => null,
        };

        static int Precedence(string op) => op switch
        {
            "or" => 1,
            "and" => 2,
            "==" or "!=" => 3,
            "<" or "<=" or ">" or ">=" => 4,
            "+" or "-" => 5,
            "*" or "/" or "%" => 6,
            _ => -1,
        };

        public DialogueExpression Expression(int least)
        {
            var left = Prefix();
            while (!AtEnd && Infix(Peek) is { } op && Precedence(op) > least)
            {
                _at++;
                left = new Binary(op, left, Expression(Precedence(op)));
            }
            return left;
        }

        DialogueExpression Prefix()
        {
            if (AtEnd) throw new FormatException("an expression ends too soon");
            var t = tokens[_at++];
            switch (t.Kind)
            {
                case 'n': return new Constant(t.Value!);
                case 's': return new Constant(t.Value!);
                case 'v': return new Variable(t.Text);
                case 'o' when t.Text == "-": return new Unary("-", Expression(6));
                case 'o' when t.Text == "!": return new Unary("not", Expression(6));
                case 'o' when t.Text == "(":
                    var inner = Expression(0);
                    Expect(")");
                    return inner;
                case 'i':
                    switch (t.Text.ToLowerInvariant())
                    {
                        case "true": return new Constant(true);
                        case "false": return new Constant(false);
                        case "not": return new Unary("not", Expression(2));
                    }
                    if (!AtEnd && Peek is { Kind: 'o', Text: "(" })
                    {
                        _at++;
                        var arguments = new List<DialogueExpression>();
                        if (!(Peek is { Kind: 'o', Text: ")" }))
                            while (true)
                            {
                                arguments.Add(Expression(0));
                                if (Peek is { Kind: 'o', Text: "," }) { _at++; continue; }
                                break;
                            }
                        Expect(")");
                        return new Call(t.Text, arguments);
                    }
                    throw new FormatException($"\"{t.Text}\" isn't a value (a variable starts with $; text goes in quotes)");
            }
            throw new FormatException($"unexpected \"{t.Text}\"");
        }

        void Expect(string text)
        {
            if (AtEnd || tokens[_at].Text != text) throw new FormatException($"expected \"{text}\" but found \"{Peek.Text}\"");
            _at++;
        }
    }
}

/// <summary>
/// Text with <c>{expressions}</c> in it, worked out when shown: <c>You have {$gold} coins.</c> A <c>\{</c> is a brace that stays.
/// </summary>
public sealed class DialogueText
{
    readonly List<object> _parts;   // strings and expressions

    DialogueText(List<object> parts) => _parts = parts;

    /// <summary>The text as written, for errors and tools.</summary>
    public string Source { get; private init; } = "";

    public bool IsPlain => _parts.All(p => p is string);

    public string Evaluate(DialogueVariables variables)
    {
        if (_parts.Count == 1 && _parts[0] is string only) return only;
        var s = new StringBuilder();
        foreach (var part in _parts) s.Append(part is DialogueExpression e ? DialogueExpression.Format(e.Evaluate(variables)) : (string)part);
        return s.ToString();
    }

    /// <summary>Reads the text's {expressions}; a bad one is reported through <paramref name="error"/> and kept as written.</summary>
    public static DialogueText Parse(string text, Action<string>? error = null)
    {
        var parts = new List<object>();
        var literal = new StringBuilder();
        for (int i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '\\' && i + 1 < text.Length && text[i + 1] is '{' or '}' or '#' or '\\' or '/')
            {
                literal.Append(text[++i]);
                continue;
            }
            if (c == '{' && text.IndexOf('}', i + 1) is var end and > 0)
            {
                var inside = text[(i + 1)..end];
                try
                {
                    var expression = DialogueExpression.Parse(inside);
                    if (literal.Length > 0) { parts.Add(literal.ToString()); literal.Clear(); }
                    parts.Add(expression);
                }
                catch (FormatException e)
                {
                    error?.Invoke($"{{{inside}}}: {e.Message}");
                    literal.Append(text, i, end - i + 1);
                }
                i = end;
                continue;
            }
            literal.Append(c);
        }
        if (literal.Length > 0 || parts.Count == 0) parts.Add(literal.ToString());
        return new DialogueText(parts) { Source = text };
    }
}
