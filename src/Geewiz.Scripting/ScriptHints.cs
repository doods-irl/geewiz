using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Geewiz.Scripting;

/// <summary>
/// Plain help for the compile errors people hit most, added after the compiler's own message: the name that was probably meant (from what is in scope
/// at that spot, or the members of the type in front of the dot), and what to write for the usual number and semicolon mistakes.
/// </summary>
public static class ScriptHints
{
    /// <summary>The help for <paramref name="d"/>, or null.</summary>
    public static string? For(Diagnostic d, Compilation compilation)
    {
        try
        {
            return d.Id switch
            {
                "CS0103" => Guess(d, compilation, NameIn(d), (model, at) => model.LookupSymbols(at).Select(s => s.Name))
                            ?? "Check the spelling and capitals. Game scripts see the engine (Maths, Input, Time, Scene...) without a using.",
                "CS0246" => Guess(d, compilation, NameIn(d), (model, at) => model.LookupNamespacesAndTypes(at).Select(s => s.Name))
                            ?? "Check the spelling, or add the using for its namespace.",
                "CS1061" or "CS0117" => MemberGuess(d, compilation),
                "CS0664" => "Numbers with a point are doubles in C#: write 1.5f for a float.",
                "CS0029" or "CS0266" when d.GetMessage().Contains("'double' to 'float'", StringComparison.Ordinal)
                            => "Numbers with a point are doubles in C#: write 1.5f for a float, or cast with (float).",
                "CS0266" => "Add an explicit cast, for example (int)value, if losing the rest is intended.",
                "CS1002" => "A statement is missing its ; at the end (often on the line before this one).",
                "CS0120" => "This belongs to an object: call it on one (for example Entity.Get<Rigidbody>()), or make what you're calling static.",
                "CS0165" => "Give the variable a value where it's declared (or on every path before it's used).",
                "CS0161" => "Every way through the method has to end with a return of a value.",
                _ => null,
            };
        }
        catch (Exception) { return null; }  // help is a bonus: never let it hide the error
    }

    /// <summary>The quoted name in a message: "The name 'Foo' does not exist" → Foo.</summary>
    static string? NameIn(Diagnostic d)
    {
        var text = d.GetMessage();
        var start = text.IndexOf('\'');
        var end = start < 0 ? -1 : text.IndexOf('\'', start + 1);
        return end > start ? text[(start + 1)..end] : null;
    }

    static string? Guess(Diagnostic d, Compilation compilation, string? name, Func<SemanticModel, int, IEnumerable<string>> candidates)
    {
        if (name is null || d.Location.SourceTree is not { } tree) return null;
        var model = compilation.GetSemanticModel(tree);
        return Closest(name, candidates(model, d.Location.SourceSpan.Start)) is { } best ? $"Did you mean {best}?" : null;
    }

    /// <summary>'Thing' does not contain a definition for 'Nmae': the closest member of the type in front of the dot.</summary>
    static string? MemberGuess(Diagnostic d, Compilation compilation)
    {
        if (d.Location.SourceTree is not { } tree) return null;
        var node = tree.GetRoot().FindNode(d.Location.SourceSpan);
        var access = node as MemberAccessExpressionSyntax ?? node.FirstAncestorOrSelf<MemberAccessExpressionSyntax>();
        if (access is null) return null;
        var model = compilation.GetSemanticModel(tree);
        var type = model.GetTypeInfo(access.Expression).Type ?? model.GetSymbolInfo(access.Expression).Symbol as ITypeSymbol;
        if (type is null) return null;
        var members = new List<string>();
        for (var t = type; t is not null; t = t.BaseType)
            members.AddRange(t.GetMembers().Where(m => m.DeclaredAccessibility == Accessibility.Public && !m.IsImplicitlyDeclared && m is not IMethodSymbol { MethodKind: not MethodKind.Ordinary }).Select(m => m.Name));
        return Closest(access.Name.Identifier.Text, members) is { } best ? $"Did you mean {best}?" : null;
    }

    /// <summary>The candidate nearest <paramref name="name"/>: the same but for capitals, or within a couple of letters' edits (fewer for short names).</summary>
    public static string? Closest(string name, IEnumerable<string> candidates)
    {
        string? best = null;
        var bestDistance = int.MaxValue;
        var limit = name.Length <= 4 ? 1 : name.Length <= 8 ? 2 : 3;
        foreach (var candidate in candidates.Distinct(StringComparer.Ordinal))
        {
            if (candidate == name || candidate.Length == 0) continue;
            var distance = string.Equals(candidate, name, StringComparison.OrdinalIgnoreCase) ? 0 : Distance(name, candidate);
            if (distance <= limit && distance < bestDistance) (best, bestDistance) = (candidate, distance);
        }
        return best;
    }

    /// <summary>Edits (insert, delete, change, swap two neighbours) from one word to the other, case ignored.</summary>
    static int Distance(string a, string b)
    {
        a = a.ToLowerInvariant();
        b = b.ToLowerInvariant();
        var d = new int[a.Length + 1, b.Length + 1];
        for (var i = 0; i <= a.Length; i++) d[i, 0] = i;
        for (var j = 0; j <= b.Length; j++) d[0, j] = j;
        for (var i = 1; i <= a.Length; i++)
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + cost);
                if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1]) d[i, j] = Math.Min(d[i, j], d[i - 2, j - 2] + 1);
            }
        return d[a.Length, b.Length];
    }
}
