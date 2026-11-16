using System.Globalization;
using System.Text;

namespace Geewiz;

/// <summary>Something in an expression could not be worked out (comparing a number with text, say). The planner treats it as "no".</summary>
public sealed class HtnEvalException(string message) : Exception(message);

/// <summary>What an expression sees while it runs: the world's facts, and the arguments of the task it is inside.</summary>
public readonly record struct HtnScope(object[] Facts, object[] Args);

/// <summary>
/// An expression in a domain file: numbers, text in quotes, true and false, facts and a task's parameters by name, arithmetic
/// (<c>+ - * / %</c>), comparisons (<c>== != &lt; &lt;= &gt; &gt;=</c>), <c>and</c>, <c>or</c>, <c>not</c>, brackets, and the
/// functions <c>min</c>, <c>max</c>, <c>abs</c>. Values are true/false, numbers (all doubles) or text.
/// </summary>
public abstract class HtnExpr
{
    public abstract object Eval(in HtnScope scope);

    /// <summary>The text it was written as, for messages.</summary>
    public string Text { get; internal set; } = "";

    /// <summary>Evaluates a condition: it has to come out true or false.</summary>
    public bool Test(in HtnScope scope) =>
        Eval(scope) is bool b ? b : throw new HtnEvalException($"\"{Text}\" should be true or false");

    /// <summary>A value as it reads in a domain file and in messages: true/false, a number without trailing zeros, or text.</summary>
    public static string Show(object value) => value switch
    {
        bool b => b ? "true" : "false",
        double d => d.ToString("0.###", CultureInfo.InvariantCulture),
        _ => value.ToString() ?? "",
    };

    sealed class Literal(object value) : HtnExpr
    {
        public override object Eval(in HtnScope scope) => value;
    }

    sealed class Fact(int index) : HtnExpr
    {
        public override object Eval(in HtnScope scope) => scope.Facts[index];
    }

    sealed class Parameter(int index) : HtnExpr
    {
        public override object Eval(in HtnScope scope) => scope.Args[index];
    }

    sealed class Not(HtnExpr inner) : HtnExpr
    {
        public override object Eval(in HtnScope scope) => !inner.Test(scope);
    }

    sealed class Negate(HtnExpr inner) : HtnExpr
    {
        public override object Eval(in HtnScope scope) => inner.Eval(scope) is double d ? -d : throw new HtnEvalException($"\"{Text}\": only numbers can be negated");
    }

    sealed class Logic(bool isAnd, HtnExpr left, HtnExpr right) : HtnExpr
    {
        public override object Eval(in HtnScope scope) => isAnd ? left.Test(scope) && right.Test(scope) : left.Test(scope) || right.Test(scope);
    }

    sealed class Binary(string op, HtnExpr left, HtnExpr right) : HtnExpr
    {
        public override object Eval(in HtnScope scope)
        {
            var a = left.Eval(scope);
            var b = right.Eval(scope);
            switch (op)
            {
                case "==": return Same(a, b);
                case "!=": return !Same(a, b);
                case "+" when a is string || b is string: return Show(a) + Show(b);
            }
            if (a is double x && b is double y)
            {
                switch (op)
                {
                    case "+": return x + y;
                    case "-": return x - y;
                    case "*": return x * y;
                    case "/": if (y == 0) throw new HtnEvalException($"\"{Text}\" divides by zero"); return x / y;
                    case "%": if (y == 0) throw new HtnEvalException($"\"{Text}\" divides by zero"); return x % y;
                    case "<": return x < y;
                    case "<=": return x <= y;
                    case ">": return x > y;
                    case ">=": return x >= y;
                }
            }
            if (a is string && b is string && op is "<" or "<=" or ">" or ">=")
            {
                var order = string.CompareOrdinal((string)a, (string)b);
                return op switch { "<" => order < 0, "<=" => order <= 0, ">" => order > 0, _ => order >= 0 };
            }
            throw new HtnEvalException($"\"{Text}\": can't use {op} on {Describe(a)} and {Describe(b)}");
        }

        static bool Same(object a, object b) => a is double x && b is double y ? Math.Abs(x - y) < 1e-9 : a.Equals(b);

        static string Describe(object value) => value switch { bool => "a true/false", double => "a number", _ => "text" };
    }

    sealed class Call(string name, HtnExpr[] args) : HtnExpr
    {
        public override object Eval(in HtnScope scope)
        {
            var numbers = new double[args.Length];
            for (var i = 0; i < args.Length; i++)
                numbers[i] = args[i].Eval(scope) is double d ? d : throw new HtnEvalException($"\"{Text}\": {name} takes numbers");
            return name switch
            {
                "min" => numbers.Min(),
                "max" => numbers.Max(),
                _ => Math.Abs(numbers[0]),
            };
        }
    }

    // ---------------------------------------------------------------- parsing

    /// <summary>What a name in an expression stands for. Null: nothing by that name.</summary>
    public delegate (bool IsParameter, int Index)? NameResolver(string name);

    /// <summary>A mistake in an expression, with where in the text it is.</summary>
    public sealed class ParseException(string message, int column) : Exception(message)
    {
        public int Column { get; } = column;
    }

    enum Kind { Number, Text, Name, Symbol, End }

    readonly record struct Token(Kind Kind, string Text, int Column, double Number = 0);

    /// <summary>Parses all of <paramref name="text"/> as one expression.</summary>
    public static HtnExpr Parse(string text, NameResolver names)
    {
        var parser = new Parser(Tokenize(text), names, text);
        var expression = parser.ParseOr();
        parser.ExpectEnd();
        expression.Text = text.Trim();
        return expression;
    }

    /// <summary>Parses <c>(a, b, c)</c> from the start of <paramref name="text"/>, returning the arguments; <paramref name="used"/> is how much of the text it took.</summary>
    public static List<HtnExpr> ParseArguments(string text, NameResolver names, out int used)
    {
        var tokens = Tokenize(text);
        var parser = new Parser(tokens, names, text);
        var list = parser.ParseArgumentList();
        used = parser.Position;
        return list;
    }

    static List<Token> Tokenize(string text)
    {
        var tokens = new List<Token>();
        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];
            if (char.IsWhiteSpace(c)) { i++; continue; }
            var start = i;
            if (char.IsDigit(c) || (c == '.' && i + 1 < text.Length && char.IsDigit(text[i + 1])))
            {
                while (i < text.Length && (char.IsDigit(text[i]) || text[i] == '.')) i++;
                var word = text[start..i];
                if (!double.TryParse(word, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)) throw new ParseException($"\"{word}\" isn't a number", start);
                tokens.Add(new Token(Kind.Number, word, start, number));
            }
            else if (c == '"')
            {
                var value = new StringBuilder();
                i++;
                while (i < text.Length && text[i] != '"')
                {
                    if (text[i] == '\\' && i + 1 < text.Length) i++;
                    value.Append(text[i++]);
                }
                if (i >= text.Length) throw new ParseException("The text in quotes never ends", start);
                i++;
                tokens.Add(new Token(Kind.Text, value.ToString(), start));
            }
            else if (char.IsLetter(c) || c == '_')
            {
                while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] == '_')) i++;
                tokens.Add(new Token(Kind.Name, text[start..i], start));
            }
            else
            {
                var two = i + 1 < text.Length ? text.Substring(i, 2) : "";
                if (two is "==" or "!=" or "<=" or ">=" or "&&" or "||") { tokens.Add(new Token(Kind.Symbol, two, start)); i += 2; }
                else if ("+-*/%<>()!,".Contains(c)) { tokens.Add(new Token(Kind.Symbol, c.ToString(), start)); i++; }
                else throw new ParseException($"Unexpected \"{c}\"", start);
            }
        }
        tokens.Add(new Token(Kind.End, "", text.Length));
        return tokens;
    }

    sealed class Parser(List<Token> tokens, NameResolver names, string source)
    {
        int _at;

        public int Position => tokens[_at].Column;

        Token Peek => tokens[_at];

        bool IsSymbol(string s) => Peek is { Kind: Kind.Symbol } t && t.Text == s;
        bool IsWord(string s) => Peek is { Kind: Kind.Name } t && t.Text == s;

        public void ExpectEnd()
        {
            if (Peek.Kind != Kind.End) throw new ParseException($"Didn't expect \"{Peek.Text}\" here", Peek.Column);
        }

        T Mark<T>(T expression, int from) where T : HtnExpr
        {
            expression.Text = source[from..Math.Min(source.Length, tokens[_at].Column)].Trim();
            return expression;
        }

        public HtnExpr ParseOr()
        {
            var from = Peek.Column;
            var left = ParseAnd();
            while (IsWord("or") || IsSymbol("||"))
            {
                _at++;
                left = Mark(new Logic(false, left, ParseAnd()), from);
            }
            return left;
        }

        HtnExpr ParseAnd()
        {
            var from = Peek.Column;
            var left = ParseNot();
            while (IsWord("and") || IsSymbol("&&"))
            {
                _at++;
                left = Mark(new Logic(true, left, ParseNot()), from);
            }
            return left;
        }

        HtnExpr ParseNot()
        {
            var from = Peek.Column;
            if (IsWord("not") || IsSymbol("!"))
            {
                _at++;
                return Mark(new Not(ParseNot()), from);
            }
            return ParseCompare();
        }

        HtnExpr ParseCompare()
        {
            var from = Peek.Column;
            var left = ParseSum();
            while (Peek is { Kind: Kind.Symbol } t && t.Text is "==" or "!=" or "<" or "<=" or ">" or ">=")
            {
                _at++;
                left = Mark(new Binary(t.Text, left, ParseSum()), from);
            }
            return left;
        }

        HtnExpr ParseSum()
        {
            var from = Peek.Column;
            var left = ParseProduct();
            while (Peek is { Kind: Kind.Symbol } t && t.Text is "+" or "-")
            {
                _at++;
                left = Mark(new Binary(t.Text, left, ParseProduct()), from);
            }
            return left;
        }

        HtnExpr ParseProduct()
        {
            var from = Peek.Column;
            var left = ParseUnary();
            while (Peek is { Kind: Kind.Symbol } t && t.Text is "*" or "/" or "%")
            {
                _at++;
                left = Mark(new Binary(t.Text, left, ParseUnary()), from);
            }
            return left;
        }

        HtnExpr ParseUnary()
        {
            var from = Peek.Column;
            if (IsSymbol("-"))
            {
                _at++;
                return Mark(new Negate(ParseUnary()), from);
            }
            return ParsePrimary();
        }

        public List<HtnExpr> ParseArgumentList()
        {
            var list = new List<HtnExpr>();
            if (!IsSymbol("(")) throw new ParseException("Expected \"(\"", Peek.Column);
            _at++;
            if (IsSymbol(")")) { _at++; return list; }
            while (true)
            {
                list.Add(ParseOr());
                if (IsSymbol(",")) { _at++; continue; }
                if (IsSymbol(")")) { _at++; return list; }
                throw new ParseException("Expected \",\" or \")\"", Peek.Column);
            }
        }

        HtnExpr ParsePrimary()
        {
            var token = Peek;
            var from = token.Column;
            switch (token.Kind)
            {
                case Kind.Number:
                    _at++;
                    return Mark(new Literal(token.Number), from);
                case Kind.Text:
                    _at++;
                    return Mark(new Literal(token.Text), from);
                case Kind.Name when token.Text is "true" or "false":
                    _at++;
                    return Mark(new Literal(token.Text == "true"), from);
                case Kind.Name when token.Text is "min" or "max" or "abs" && tokens[_at + 1] is { Kind: Kind.Symbol, Text: "(" }:
                {
                    _at++;
                    var args = ParseArgumentList();
                    if (token.Text == "abs" ? args.Count != 1 : args.Count < 2) throw new ParseException($"{token.Text} takes {(token.Text == "abs" ? "one number" : "two or more numbers")}", from);
                    return Mark(new Call(token.Text, [.. args]), from);
                }
                case Kind.Name:
                {
                    _at++;
                    if (names(token.Text) is not { } found) throw new ParseException($"Unknown name \"{token.Text}\" (facts are declared with: fact {token.Text} = ...)", from);
                    return Mark<HtnExpr>(found.IsParameter ? new Parameter(found.Index) : new Fact(found.Index), from);
                }
                case Kind.Symbol when token.Text == "(":
                {
                    _at++;
                    var inner = ParseOr();
                    if (!IsSymbol(")")) throw new ParseException("Expected \")\"", Peek.Column);
                    _at++;
                    return inner;
                }
                case Kind.End:
                    throw new ParseException("The expression ends too soon", token.Column);
                default:
                    throw new ParseException($"Didn't expect \"{token.Text}\" here", from);
            }
        }
    }
}
