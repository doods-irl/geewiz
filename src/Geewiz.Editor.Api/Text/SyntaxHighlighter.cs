namespace Geewiz.Editor.Text;

public enum CodeLanguage { PlainText, CSharp, Json, Xml, Markdown, Glsl, Yaml, Ini }

public static class CodeLanguages
{
    public static CodeLanguage FromPath(string path)
    {
        var name = System.IO.Path.GetFileName(path).ToLowerInvariant();
        if (name is ".gitignore" or ".gitattributes" or ".editorconfig") return CodeLanguage.Ini;
        return System.IO.Path.GetExtension(name) switch
        {
            ".cs" or ".csx" => CodeLanguage.CSharp,
            ".json" or ".scene" or ".jsonc" => CodeLanguage.Json,
            ".xml" or ".csproj" or ".props" or ".targets" or ".xaml" or ".svg" or ".plist" => CodeLanguage.Xml,
            ".md" or ".markdown" => CodeLanguage.Markdown,
            ".glsl" or ".vert" or ".frag" or ".shader" or ".hlsl" or ".compute" => CodeLanguage.Glsl,
            ".yaml" or ".yml" => CodeLanguage.Yaml,
            ".ini" or ".cfg" or ".toml" => CodeLanguage.Ini,
            _ => CodeLanguage.PlainText,
        };
    }

    public static string DisplayName(CodeLanguage language) => language switch
    {
        CodeLanguage.CSharp => "C#",
        CodeLanguage.Json => "JSON",
        CodeLanguage.Xml => "XML",
        CodeLanguage.Markdown => "Markdown",
        CodeLanguage.Glsl => "GLSL",
        CodeLanguage.Yaml => "YAML",
        CodeLanguage.Ini => "Properties",
        _ => "Plain Text",
    };

    /// <summary>The line-comment marker Cmd/Ctrl+/ toggles, if the language has one.</summary>
    public static string? LineComment(CodeLanguage language) => language switch
    {
        CodeLanguage.CSharp or CodeLanguage.Glsl or CodeLanguage.Json => "//",
        CodeLanguage.Yaml or CodeLanguage.Ini => "#",
        _ => null,
    };
}

/// <summary>What a piece of code is, for colouring. Named after VS Code's Dark+ theme scopes.</summary>
public enum TokenKind
{
    Text, Keyword, ControlKeyword, Type, Variable, Function, String, Escape, Number, Comment,
    Preprocessor, Punctuation, Property, Constant, Tag, AttributeName, Heading, Emphasis, Link,
}

public readonly record struct Token(int Start, int Length, TokenKind Kind);

/// <summary>
/// Lexes one line at a time. <see cref="LineState"/> carries what continues onto the next line
/// (an open block comment, verbatim or raw string, XML comment, or Markdown code fence).
/// </summary>
public static class SyntaxHighlighter
{
    public enum LineState { Normal, BlockComment, VerbatimString, RawString, XmlComment, CodeFence }

    /// <summary>Highlights a whole document: one token list per line.</summary>
    public static List<Token>[] Highlight(CodeLanguage language, IReadOnlyList<string> lines)
    {
        var result = new List<Token>[lines.Count];
        var state = LineState.Normal;
        for (var i = 0; i < lines.Count; i++) result[i] = Tokenize(language, lines[i], ref state);
        return result;
    }

    public static List<Token> Tokenize(CodeLanguage language, string line, ref LineState state) => language switch
    {
        CodeLanguage.CSharp => CFamily(line, ref state, CSharpSyntax),
        CodeLanguage.Glsl => CFamily(line, ref state, GlslSyntax),
        CodeLanguage.Json => Json(line, ref state),
        CodeLanguage.Xml => Xml(line, ref state),
        CodeLanguage.Markdown => Markdown(line, ref state),
        CodeLanguage.Yaml => Yaml(line),
        CodeLanguage.Ini => Ini(line),
        _ => line.Length > 0 ? [new Token(0, line.Length, TokenKind.Text)] : [],
    };

    // ---------------------------------------------------------------- C-family (C#, GLSL)

    sealed record CSyntax(HashSet<string> Keywords, HashSet<string> Control, HashSet<string> Types, bool CSharpStrings);

    static readonly CSyntax CSharpSyntax = new(
        [.. """
            abstract as base bool byte char checked class const decimal delegate double enum event explicit extern false
            fixed float implicit in int interface internal is lock long namespace new null object operator out override
            params private protected public readonly ref sbyte sealed short sizeof stackalloc static string struct this
            true typeof uint ulong unchecked unsafe ushort using virtual void volatile var dynamic record init required
            get set value nameof global partial async file scoped with and or not nint nuint unmanaged notnull managed
            """.Split((char[])[' ', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries)],
        [.. "if else switch case default for foreach while do break continue return throw try catch finally goto yield await when".Split(' ')],
        [],
        CSharpStrings: true);

    static readonly CSyntax GlslSyntax = new(
        [.. """
            const uniform in out inout layout attribute varying struct precision highp mediump lowp flat smooth centroid
            invariant true false void bool int uint float double sampler2D sampler3D samplerCube sampler2DArray image2D
            buffer shared coherent readonly writeonly location binding set std140 std430 cbuffer register
            """.Split((char[])[' ', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries)],
        [.. "if else switch case default for while do break continue return discard".Split(' ')],
        [.. """
            vec2 vec3 vec4 ivec2 ivec3 ivec4 uvec2 uvec3 uvec4 bvec2 bvec3 bvec4 dvec2 dvec3 dvec4 mat2 mat3 mat4
            mat2x2 mat3x3 mat4x4 float2 float3 float4 float4x4 half half2 half3 half4
            """.Split((char[])[' ', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries)],
        CSharpStrings: false);

    static List<Token> CFamily(string line, ref LineState state, CSyntax syntax)
    {
        var tokens = new List<Token>();
        var i = 0;

        // Carry-over from the previous line.
        if (state == LineState.BlockComment)
        {
            var end = line.IndexOf("*/", StringComparison.Ordinal);
            i = end < 0 ? line.Length : end + 2;
            tokens.Add(new Token(0, i, TokenKind.Comment));
            if (end >= 0) state = LineState.Normal;
        }
        else if (state is LineState.VerbatimString or LineState.RawString)
        {
            i = ScanStringContinuation(line, 0, ref state, tokens);
        }

        // Preprocessor directives take the whole line.
        if (state == LineState.Normal && i == 0 && line.TrimStart().StartsWith('#'))
        {
            tokens.Add(new Token(0, line.Length, TokenKind.Preprocessor));
            return tokens;
        }

        var previousSignificant = '\0';
        string? previousWord = null;
        while (i < line.Length)
        {
            var c = line[i];
            if (char.IsWhiteSpace(c)) { i++; continue; }

            if (c == '/' && Peek(line, i + 1) == '/')
            {
                tokens.Add(new Token(i, line.Length - i, TokenKind.Comment));
                break;
            }
            if (c == '/' && Peek(line, i + 1) == '*')
            {
                var end = line.IndexOf("*/", i + 2, StringComparison.Ordinal);
                var length = end < 0 ? line.Length - i : end + 2 - i;
                tokens.Add(new Token(i, length, TokenKind.Comment));
                if (end < 0) state = LineState.BlockComment;
                i += length;
                continue;
            }

            if (syntax.CSharpStrings && IsStringStart(line, i, out var prefix, out var kind))
            {
                i = ScanCSharpString(line, i, prefix, kind, ref state, tokens);
                previousSignificant = '"';
                continue;
            }
            if (c == '"')
            {
                i = ScanQuoted(line, i, '"', tokens);
                continue;
            }
            if (c == '\'' && syntax.CSharpStrings)
            {
                i = ScanQuoted(line, i, '\'', tokens);
                continue;
            }

            if (char.IsDigit(c) || (c == '.' && char.IsDigit(Peek(line, i + 1))))
            {
                var start = i;
                if (c == '0' && Peek(line, i + 1) is 'x' or 'X' or 'b' or 'B') i += 2;
                while (i < line.Length && (char.IsLetterOrDigit(line[i]) || line[i] is '_' or '.' && char.IsDigit(Peek(line, i + 1)))) i++;
                tokens.Add(new Token(start, i - start, TokenKind.Number));
                previousSignificant = '0';
                continue;
            }

            if (char.IsLetter(c) || c == '_' || c == '@')
            {
                var start = i;
                i++;
                while (i < line.Length && (char.IsLetterOrDigit(line[i]) || line[i] == '_')) i++;
                var word = line[start..i].TrimStart('@');
                tokens.Add(new Token(start, i - start, ClassifyWord(word, line, i, syntax, previousSignificant, previousWord)));
                previousWord = word;
                previousSignificant = 'a';
                continue;
            }

            tokens.Add(new Token(i, 1, TokenKind.Punctuation));
            previousSignificant = c;
            previousWord = null;
            i++;
        }
        return tokens;
    }

    static TokenKind ClassifyWord(string word, string line, int end, CSyntax syntax, char previous, string? previousWord)
    {
        if (syntax.Control.Contains(word)) return TokenKind.ControlKeyword;
        if (syntax.Types.Contains(word)) return TokenKind.Type;
        if (syntax.Keywords.Contains(word)) return TokenKind.Keyword;

        var next = NextSignificant(line, end);
        // Declarations: "class Foo", "new Foo(", attributes "[Foo(" and type positions.
        if (previousWord is "class" or "struct" or "record" or "interface" or "enum" or "new" or "namespace" or "using" or "is" or "as" or "typeof")
            return TokenKind.Type;
        if (previous is '[' or ':' && char.IsUpper(word[0])) return TokenKind.Type; // attributes, base types
        if (next == '(') return TokenKind.Function;
        if (previous == '.') return TokenKind.Variable;  // member access
        if (char.IsUpper(word[0]) && next is '<' or '.' or ' ' or '?' or '[' or ')' or '>' or ',' or '{' or '\0' && !IsAllCaps(word)) return TokenKind.Type;
        return TokenKind.Variable;
    }

    static bool IsAllCaps(string word) => word.Length > 1 && word.All(c => !char.IsLetter(c) || char.IsUpper(c));

    static char NextSignificant(string line, int from)
    {
        while (from < line.Length && line[from] == ' ') from++;
        if (from >= line.Length) return '\0';
        // "Foo bar" (a type followed by a name) reports ' ' so it can be coloured as a type.
        return from > 0 && line[from - 1] == ' ' && (char.IsLetter(line[from]) || line[from] == '_') ? ' ' : line[from];
    }

    enum CsString { Regular, Verbatim, Interpolated, InterpolatedVerbatim, Raw }

    static bool IsStringStart(string line, int i, out int prefix, out CsString kind)
    {
        prefix = 0;
        kind = CsString.Regular;
        var rest = line.AsSpan(i);
        if (rest.StartsWith("$\"\"\"") || rest.StartsWith("$$\"\"\"")) { prefix = rest.IndexOf('"'); kind = CsString.Raw; return true; }
        if (rest.StartsWith("\"\"\"")) { kind = CsString.Raw; return true; }
        if (rest.StartsWith("$@\"") || rest.StartsWith("@$\"")) { prefix = 2; kind = CsString.InterpolatedVerbatim; return true; }
        if (rest.StartsWith("@\"")) { prefix = 1; kind = CsString.Verbatim; return true; }
        if (rest.StartsWith("$\"")) { prefix = 1; kind = CsString.Interpolated; return true; }
        return false;
    }

    static int ScanCSharpString(string line, int start, int prefix, CsString kind, ref LineState state, List<Token> tokens)
    {
        if (kind == CsString.Raw)
        {
            var close = line.IndexOf("\"\"\"", start + prefix + 3, StringComparison.Ordinal);
            var end = close < 0 ? line.Length : close + 3;
            tokens.Add(new Token(start, end - start, TokenKind.String));
            if (close < 0) state = LineState.RawString;
            return end;
        }

        var verbatim = kind is CsString.Verbatim or CsString.InterpolatedVerbatim;
        var interpolated = kind is CsString.Interpolated or CsString.InterpolatedVerbatim;
        var i = start + prefix + 1;
        var segmentStart = start;
        while (i < line.Length)
        {
            var c = line[i];
            if (!verbatim && c == '\\')
            {
                tokens.Add(new Token(segmentStart, i - segmentStart, TokenKind.String));
                tokens.Add(new Token(i, Math.Min(2, line.Length - i), TokenKind.Escape));
                i += 2;
                segmentStart = i;
                continue;
            }
            if (c == '"')
            {
                if (verbatim && Peek(line, i + 1) == '"') { i += 2; continue; }
                tokens.Add(new Token(segmentStart, i + 1 - segmentStart, TokenKind.String));
                return i + 1;
            }
            if (interpolated && c == '{' && Peek(line, i + 1) != '{')
            {
                // An interpolation hole: colour the expression as code.
                tokens.Add(new Token(segmentStart, i - segmentStart, TokenKind.String));
                var depth = 0;
                var holeStart = i;
                for (; i < line.Length; i++)
                {
                    if (line[i] == '{') depth++;
                    else if (line[i] == '}' && --depth == 0) break;
                }
                tokens.Add(new Token(holeStart, 1, TokenKind.Punctuation));
                if (i - holeStart - 1 > 0) tokens.Add(new Token(holeStart + 1, Math.Min(i, line.Length) - holeStart - 1, TokenKind.Variable));
                if (i < line.Length) tokens.Add(new Token(i, 1, TokenKind.Punctuation));
                i++;
                segmentStart = i;
                continue;
            }
            if (interpolated && c == '{') { i += 2; continue; }
            i++;
        }

        tokens.Add(new Token(segmentStart, line.Length - segmentStart, TokenKind.String));
        if (verbatim) state = LineState.VerbatimString;
        return line.Length;
    }

    static int ScanStringContinuation(string line, int start, ref LineState state, List<Token> tokens)
    {
        if (state == LineState.RawString)
        {
            var close = line.IndexOf("\"\"\"", start, StringComparison.Ordinal);
            var end = close < 0 ? line.Length : close + 3;
            tokens.Add(new Token(start, end - start, TokenKind.String));
            if (close >= 0) state = LineState.Normal;
            return end;
        }

        for (var i = start; i < line.Length; i++)
        {
            if (line[i] != '"') continue;
            if (Peek(line, i + 1) == '"') { i++; continue; }
            tokens.Add(new Token(start, i + 1 - start, TokenKind.String));
            state = LineState.Normal;
            return i + 1;
        }
        tokens.Add(new Token(start, line.Length - start, TokenKind.String));
        return line.Length;
    }

    static int ScanQuoted(string line, int start, char quote, List<Token> tokens)
    {
        var i = start + 1;
        var segmentStart = start;
        while (i < line.Length && line[i] != quote)
        {
            if (line[i] == '\\')
            {
                tokens.Add(new Token(segmentStart, i - segmentStart, TokenKind.String));
                tokens.Add(new Token(i, Math.Min(2, line.Length - i), TokenKind.Escape));
                i += 2;
                segmentStart = i;
                continue;
            }
            i++;
        }
        var end = Math.Min(i + 1, line.Length);
        tokens.Add(new Token(segmentStart, end - segmentStart, TokenKind.String));
        return end;
    }

    static char Peek(string s, int i) => i < s.Length ? s[i] : '\0';

    // ---------------------------------------------------------------- JSON

    static List<Token> Json(string line, ref LineState state)
    {
        var tokens = new List<Token>();
        var i = 0;
        while (i < line.Length)
        {
            var c = line[i];
            if (char.IsWhiteSpace(c)) { i++; continue; }
            if (c == '/' && Peek(line, i + 1) == '/') { tokens.Add(new Token(i, line.Length - i, TokenKind.Comment)); break; }
            if (c == '"')
            {
                var end = i + 1;
                while (end < line.Length && line[end] != '"') end += line[end] == '\\' ? 2 : 1;
                end = Math.Min(end + 1, line.Length);
                var isKey = line.AsSpan(end).TrimStart().StartsWith(":");
                tokens.Add(new Token(i, end - i, isKey ? TokenKind.Property : TokenKind.String));
                i = end;
                continue;
            }
            if (char.IsDigit(c) || c == '-')
            {
                var start = i++;
                while (i < line.Length && (char.IsDigit(line[i]) || line[i] is '.' or 'e' or 'E' or '+' or '-')) i++;
                tokens.Add(new Token(start, i - start, TokenKind.Number));
                continue;
            }
            if (char.IsLetter(c))
            {
                var start = i;
                while (i < line.Length && char.IsLetter(line[i])) i++;
                tokens.Add(new Token(start, i - start, TokenKind.Constant)); // true, false, null
                continue;
            }
            tokens.Add(new Token(i++, 1, TokenKind.Punctuation));
        }
        return tokens;
    }

    // ---------------------------------------------------------------- XML

    static List<Token> Xml(string line, ref LineState state)
    {
        var tokens = new List<Token>();
        var i = 0;
        if (state == LineState.XmlComment)
        {
            var end = line.IndexOf("-->", StringComparison.Ordinal);
            i = end < 0 ? line.Length : end + 3;
            tokens.Add(new Token(0, i, TokenKind.Comment));
            if (end >= 0) state = LineState.Normal;
        }

        while (i < line.Length)
        {
            if (line.AsSpan(i).StartsWith("<!--"))
            {
                var end = line.IndexOf("-->", i + 4, StringComparison.Ordinal);
                var length = end < 0 ? line.Length - i : end + 3 - i;
                tokens.Add(new Token(i, length, TokenKind.Comment));
                if (end < 0) state = LineState.XmlComment;
                i += length;
                continue;
            }
            if (line[i] == '<')
            {
                var close = line.IndexOf('>', i);
                var tagEnd = close < 0 ? line.Length : close + 1;
                var processing = Peek(line, i + 1) == '?';
                var j = i + 1;
                tokens.Add(new Token(i, 1, TokenKind.Punctuation));
                if (j < tagEnd && line[j] is '/' or '?') tokens.Add(new Token(j++, 1, TokenKind.Punctuation));
                var nameStart = j;
                while (j < tagEnd && (char.IsLetterOrDigit(line[j]) || line[j] is ':' or '-' or '_' or '.')) j++;
                tokens.Add(new Token(nameStart, j - nameStart, processing ? TokenKind.Preprocessor : TokenKind.Tag));
                while (j < tagEnd)
                {
                    var c = line[j];
                    if (c is '"' or '\'')
                    {
                        var endQuote = line.IndexOf(c, j + 1);
                        var stop = endQuote < 0 ? tagEnd : endQuote + 1;
                        tokens.Add(new Token(j, stop - j, TokenKind.String));
                        j = stop;
                    }
                    else if (char.IsLetter(c))
                    {
                        var start = j;
                        while (j < tagEnd && (char.IsLetterOrDigit(line[j]) || line[j] is ':' or '-' or '_')) j++;
                        tokens.Add(new Token(start, j - start, TokenKind.AttributeName));
                    }
                    else
                    {
                        if (!char.IsWhiteSpace(c)) tokens.Add(new Token(j, 1, TokenKind.Punctuation));
                        j++;
                    }
                }
                i = tagEnd;
                continue;
            }
            var textEnd = line.IndexOf('<', i);
            if (textEnd < 0) textEnd = line.Length;
            tokens.Add(new Token(i, textEnd - i, TokenKind.Text));
            i = textEnd;
        }
        return tokens;
    }

    // ---------------------------------------------------------------- Markdown

    static List<Token> Markdown(string line, ref LineState state)
    {
        var trimmed = line.TrimStart();
        if (trimmed.StartsWith("```") || trimmed.StartsWith("~~~"))
        {
            state = state == LineState.CodeFence ? LineState.Normal : LineState.CodeFence;
            return [new Token(0, line.Length, TokenKind.Punctuation)];
        }
        if (state == LineState.CodeFence) return line.Length > 0 ? [new Token(0, line.Length, TokenKind.String)] : [];
        if (trimmed.StartsWith('#')) return [new Token(0, line.Length, TokenKind.Heading)];
        if (trimmed.StartsWith('>')) return [new Token(0, line.Length, TokenKind.Comment)];

        var tokens = new List<Token>();
        var i = 0;
        var indent = line.Length - trimmed.Length;
        if (trimmed.Length > 1 && (trimmed[0] is '-' or '*' or '+') && trimmed[1] == ' ')
        {
            tokens.Add(new Token(indent, 1, TokenKind.Keyword));
            i = indent + 1;
        }

        var textStart = i;
        while (i < line.Length)
        {
            var c = line[i];
            int end;
            TokenKind kind;
            if (c == '`' && (end = line.IndexOf('`', i + 1)) > 0) kind = TokenKind.String;
            else if (c == '*' && Peek(line, i + 1) == '*' && (end = line.IndexOf("**", i + 2, StringComparison.Ordinal)) > 0) { end++; kind = TokenKind.Emphasis; }
            else if (c == '[' && (end = line.IndexOf(')', i)) > 0 && line.IndexOf("](", i, StringComparison.Ordinal) is var mid && mid > 0 && mid < end) kind = TokenKind.Link;
            else { i++; continue; }

            if (i > textStart) tokens.Add(new Token(textStart, i - textStart, TokenKind.Text));
            tokens.Add(new Token(i, end + 1 - i, kind));
            i = end + 1;
            textStart = i;
        }
        if (textStart < line.Length) tokens.Add(new Token(textStart, line.Length - textStart, TokenKind.Text));
        return tokens;
    }

    // ---------------------------------------------------------------- YAML and INI-style

    static List<Token> Yaml(string line)
    {
        var tokens = new List<Token>();
        var hash = CommentStart(line, '#');
        var content = hash < 0 ? line : line[..hash];
        var colon = content.IndexOf(": ", StringComparison.Ordinal) is var c and >= 0 ? c : content.EndsWith(':') ? content.Length - 1 : -1;
        if (colon >= 0)
        {
            var keyStart = content.Length - content.TrimStart(' ', '-').Length;
            tokens.Add(new Token(keyStart, colon - keyStart, TokenKind.Property));
            tokens.Add(new Token(colon, 1, TokenKind.Punctuation));
            var value = content[(colon + 1)..].Trim();
            if (value.Length > 0)
            {
                var valueStart = content.IndexOf(value, colon + 1, StringComparison.Ordinal);
                tokens.Add(new Token(valueStart, value.Length, ValueKind(value)));
            }
        }
        else if (content.Trim().Length > 0)
        {
            tokens.Add(new Token(0, content.Length, TokenKind.String));
        }
        if (hash >= 0) tokens.Add(new Token(hash, line.Length - hash, TokenKind.Comment));
        return tokens;
    }

    static List<Token> Ini(string line)
    {
        var trimmed = line.TrimStart();
        if (trimmed.StartsWith('#') || trimmed.StartsWith(';')) return [new Token(0, line.Length, TokenKind.Comment)];
        if (trimmed.StartsWith('[')) return [new Token(0, line.Length, TokenKind.Tag)];
        var equals = line.IndexOf('=');
        if (equals < 0) return line.Length > 0 ? [new Token(0, line.Length, TokenKind.Text)] : [];
        return
        [
            new Token(0, equals, TokenKind.Property),
            new Token(equals, 1, TokenKind.Punctuation),
            new Token(equals + 1, line.Length - equals - 1, ValueKind(line[(equals + 1)..].Trim())),
        ];
    }

    static TokenKind ValueKind(string value) =>
        value is "true" or "false" or "null" or "yes" or "no" or "~" ? TokenKind.Constant
        : double.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _) ? TokenKind.Number
        : TokenKind.String;

    static int CommentStart(string line, char marker)
    {
        var inQuote = '\0';
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (inQuote != '\0') { if (c == inQuote) inQuote = '\0'; continue; }
            if (c is '"' or '\'') inQuote = c;
            else if (c == marker && (i == 0 || line[i - 1] == ' ')) return i;
        }
        return -1;
    }
}
