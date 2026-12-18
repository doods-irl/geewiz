using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Formatting;

namespace Geewiz.Scripting;

/// <summary>Format valid script syntax in memory. Keep game layout blocks and incomplete edits intact.</summary>
public static class ScriptFormatter
{
    static readonly Lazy<AdhocWorkspace> Workspace = new(() => new AdhocWorkspace());

    public static string Format(string source)
    {
        var prepared = GameScriptSource.Prepare("Script.cs",source);
        if (prepared.Layout != null || prepared.Error != null) return source;
        var options = CSharpParseOptions.Default.WithKind(prepared.ClassFree ? SourceCodeKind.Script : SourceCodeKind.Regular);
        var root = CSharpSyntaxTree.ParseText(source,options).GetRoot();
        if (root.ContainsDiagnostics) return source;
        var formatted = Formatter.Format(root,Workspace.Value).ToFullString().Replace("\r\n","\n");
        // Preserve the token stream, including interpolated strings and raw literal contents.
        return root.DescendantTokens().Select(t=>t.Text).SequenceEqual(
            CSharpSyntaxTree.ParseText(formatted,options).GetRoot().DescendantTokens().Select(t=>t.Text))
            ? formatted : source;
    }
}
