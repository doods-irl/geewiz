using Geewiz.Editor.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Geewiz.Scripting;

/// <summary>
/// The declarations of a C# file, from the parser alone (no compiling, so it's quick and works on code with errors): types, their
/// members, and a class-free game script's top-level fields and functions. Positions are in the text as written.
/// </summary>
public static class ScriptOutline
{
    public static IReadOnlyList<OutlineSymbol> Of(string text)
    {
        var root = CSharpSyntaxTree.ParseText(text, ScriptCompiler.ParseOptions).GetRoot();
        var found = new List<OutlineSymbol>();
        foreach (var node in root.DescendantNodes(n => n is CompilationUnitSyntax or BaseNamespaceDeclarationSyntax or TypeDeclarationSyntax or GlobalStatementSyntax))
            Add(node, found);
        return found;
    }

    static void Add(SyntaxNode node, List<OutlineSymbol> found)
    {
        var depth = node.Ancestors().Count(a => a is BaseTypeDeclarationSyntax);
        switch (node)
        {
            case BaseTypeDeclarationSyntax type:
                var keyword = type switch { RecordDeclarationSyntax r => r.ClassOrStructKeyword.IsKind(SyntaxKind.StructKeyword) ? "record struct" : "record", TypeDeclarationSyntax t => t.Keyword.ValueText, EnumDeclarationSyntax => "enum", _ => "" };
                Put(found, type.Identifier, $"{keyword} {type.Identifier.ValueText}", OutlineKind.Type, depth);
                if (type is EnumDeclarationSyntax e)
                    foreach (var member in e.Members) Put(found, member.Identifier, member.Identifier.ValueText, OutlineKind.EnumMember, depth + 1);
                break;
            case MethodDeclarationSyntax method:
                Put(found, method.Identifier, $"{method.ReturnType} {method.Identifier.ValueText}{method.ParameterList}", OutlineKind.Method, depth);
                break;
            case LocalFunctionStatementSyntax function when function.Parent is GlobalStatementSyntax:
                Put(found, function.Identifier, $"{function.ReturnType} {function.Identifier.ValueText}{function.ParameterList}", OutlineKind.Method, depth);
                break;
            case ConstructorDeclarationSyntax constructor:
                Put(found, constructor.Identifier, $"{constructor.Identifier.ValueText}{constructor.ParameterList}", OutlineKind.Constructor, depth);
                break;
            case PropertyDeclarationSyntax property:
                Put(found, property.Identifier, $"{property.Type} {property.Identifier.ValueText}", OutlineKind.Property, depth);
                break;
            case EventFieldDeclarationSyntax events:
                foreach (var v in events.Declaration.Variables) Put(found, v.Identifier, $"event {events.Declaration.Type} {v.Identifier.ValueText}", OutlineKind.Event, depth);
                break;
            case FieldDeclarationSyntax field:
                foreach (var v in field.Declaration.Variables) Put(found, v.Identifier, $"{field.Declaration.Type} {v.Identifier.ValueText}", OutlineKind.Field, depth);
                break;
            case LocalDeclarationStatementSyntax local when local.Parent is GlobalStatementSyntax:
                // A class-free game script's fields are written like this at the top of the file.
                foreach (var v in local.Declaration.Variables) Put(found, v.Identifier, $"{local.Declaration.Type} {v.Identifier.ValueText}", OutlineKind.Field, depth);
                break;
        }
    }

    static void Put(List<OutlineSymbol> found, SyntaxToken identifier, string detail, OutlineKind kind, int depth)
    {
        if (identifier.IsMissing || identifier.ValueText.Length == 0) return;
        var at = identifier.GetLocation().GetLineSpan().StartLinePosition;
        found.Add(new OutlineSymbol(identifier.ValueText, string.Join(' ', detail.Split((char[])[' ', '\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries)), kind, at.Line, at.Character, depth));
    }
}
