using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Geewiz.Scripting;

/// <summary>A script's <c>layout { ... }</c> block, lifted out before compiling.</summary>
/// <param name="ScriptName">The script it designs; null for a .layout file of shared templates.</param>
/// <param name="Line">1-based line where <paramref name="Text"/> starts, for error messages.</param>
public sealed record LayoutSource(string? ScriptName, string File, string Text, int Line);

/// <summary>
/// Turns a game script file into compilable C#:
/// <list type="bullet">
/// <item>A <c>layout { }</c> block (the Inspector design) is cut out and returned separately; its lines are
/// blanked rather than removed, so line numbers stay right.</item>
/// <item>A file with only fields and methods (no class) is wrapped in
/// <c>public sealed partial class FileName : Geewiz.Script</c>, with <c>#line</c> directives so compile errors
/// point at the original lines.</item>
/// <item>Files that declare their own classes compile unchanged.</item>
/// </list>
/// </summary>
public static class GameScriptSource
{
    /// <summary>Files of shared Inspector layout templates.</summary>
    public const string LayoutExtension = ".layout";

    /// <param name="ClassFree">The file had no class of its own and was wrapped in one named after the file.</param>
    /// <param name="Locate">For wrapped files: where a position of the original file (0-based line and column) is in <paramref name="Code"/>.</param>
    /// <param name="BodyStart">For wrapped files: the offset in <paramref name="Code"/> where the original file's text begins (what comes before is the wrapper).</param>
    public sealed record Prepared(string Code, LayoutSource? Layout, string? Error, bool ClassFree = false, Func<int, int, int>? Locate = null, int BodyStart = 0);

    public static Prepared Prepare(string path, string text)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        var (code, layout) = ExtractLayout(text, name, path);

        var tree = CSharpSyntaxTree.ParseText(code, path: path);
        var root = (CompilationUnitSyntax)tree.GetRoot();
        var classFree = root.Members.Any(m => m is GlobalStatementSyntax or FieldDeclarationSyntax or MethodDeclarationSyntax
            or PropertyDeclarationSyntax or IncompleteMemberSyntax);
        if (!classFree) return new Prepared(code, layout, null);

        if (!SyntaxFacts.IsValidIdentifier(name))
            return new Prepared(code, layout, $"\"{name}\" isn't a valid C# name; rename the file (letters, digits and _ only, not starting with a digit).");

        // Keep using directives outside the class; blank them in the body so lines still match.
        var lines = code.Split('\n');
        var usings = new StringBuilder();
        var hoisted = new Dictionary<int, (int Offset, int Column)>(); // original line of a using → where it went and which column it started at
        foreach (var directive in root.Usings)
        {
            var span = directive.GetLocation().GetLineSpan();
            hoisted[span.StartLinePosition.Line] = (usings.Length, span.StartLinePosition.Character);
            usings.AppendLine(directive.ToString().Trim());
            for (var line = span.StartLinePosition.Line; line <= span.EndLinePosition.Line; line++) lines[line] = "";
        }

        var wrapped = new StringBuilder()
            .Append(usings)
            .AppendLine($"public sealed partial class {name} : global::Geewiz.Script")
            .AppendLine("{")
            .AppendLine($"#line 1 \"{path.Replace("\\", "\\\\")}\"");
        var bodyStart = wrapped.Length;
        var lineStarts = new int[lines.Length];
        for (int i = 0, at = bodyStart; i < lines.Length; i++) { lineStarts[i] = at; at += lines[i].Length + 1; }
        wrapped
            .AppendLine(string.Join('\n', lines))
            .AppendLine("#line default")
            .AppendLine("}");

        int Locate(int line, int column)
        {
            line = Math.Clamp(line, 0, lines.Length - 1);
            if (hoisted.TryGetValue(line, out var moved)) return moved.Offset + Math.Max(0, column - moved.Column);
            return lineStarts[line] + Math.Clamp(column, 0, lines[line].Length);
        }
        return new Prepared(wrapped.ToString(), layout, null, ClassFree: true, Locate, bodyStart);
    }

    /// <summary>Finds a top-level <c>layout { ... }</c> (a line starting with "layout"), cuts it out keeping newlines.</summary>
    static (string Code, LayoutSource? Layout) ExtractLayout(string text, string name, string path)
    {
        var start = FindLayoutKeyword(text);
        if (start < 0) return (text, null);

        var open = text.IndexOf('{', start);
        if (open < 0) return (text, null);
        var depth = 0;
        var end = -1;
        var inString = false;
        for (var i = open; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '"' && (i == 0 || text[i - 1] != '\\')) inString = !inString;
            if (inString) continue;
            if (c == '/' && i + 1 < text.Length && text[i + 1] == '/')
            {
                while (i < text.Length && text[i] != '\n') i++;
                continue;
            }
            if (c == '{') depth++;
            else if (c == '}' && --depth == 0) { end = i; break; }
        }
        if (end < 0) return (text, null); // unbalanced: let the compiler report it

        var line = text[..start].Count(c => c == '\n') + 1;
        var block = text[(open + 1)..end];
        var blanked = new StringBuilder(text.Length);
        blanked.Append(text, 0, start);
        for (var i = start; i <= end; i++) blanked.Append(text[i] == '\n' ? '\n' : ' ');
        blanked.Append(text, end + 1, text.Length - end - 1);
        return (blanked.ToString(), new LayoutSource(name, path, block, line));
    }

    static int FindLayoutKeyword(string text)
    {
        var index = 0;
        foreach (var rawLine in text.Split('\n'))
        {
            var trimmed = rawLine.TrimStart();
            // "layout" then only whitespace before "{" (so a field called layout isn't mistaken for one).
            if (trimmed.StartsWith("layout", StringComparison.Ordinal))
            {
                var start = index + (rawLine.Length - trimmed.Length);
                var after = start + 6;
                while (after < text.Length && char.IsWhiteSpace(text[after])) after++;
                if (after < text.Length && text[after] == '{') return start;
            }
            index += rawLine.Length + 1;
        }
        return -1;
    }
}
