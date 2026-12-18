using System.Collections.Immutable;
using Geewiz.Editor.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Geewiz.Scripting;

/// <summary>
/// Answers the code editor's questions about a group of scripts (what can be typed here, what the call's parameters are,
/// what this name is) from Roslyn's semantic model. Immutable: <see cref="WithText"/> gives a new one with a file's
/// current text swapped in, reusing everything else, so asking again after each keystroke stays cheap.
/// Positions are 0-based lines and columns of the file as written, even for game scripts without a class.
/// </summary>
/// <remarks>Thread-safe.</remarks>
public sealed class ScriptAnalysis
{
    internal sealed record Source(SyntaxTree Tree, GameScriptSource.Prepared? Prepared, string Original);

    readonly CSharpCompilation _compilation;
    readonly Dictionary<string, Source> _sources;
    readonly ScriptKind _kind;

    internal ScriptAnalysis(CSharpCompilation compilation, Dictionary<string, Source> sources, ScriptKind kind)
    {
        _compilation = compilation;
        _sources = sources;
        _kind = kind;
    }

    internal static (string Path, Source Source) Parse(ScriptKind kind, string path, string text)
    {
        path = Path.GetFullPath(path);
        GameScriptSource.Prepared? prepared = null;
        var code = text;
        if (kind == ScriptKind.Game)
        {
            prepared = GameScriptSource.Prepare(path, text);
            code = prepared.Code;
        }
        return (path, new Source(CSharpSyntaxTree.ParseText(SourceText.From(code), ScriptCompiler.AnalysisParseOptions, path), prepared, text));
    }

    internal static ScriptAnalysis Create(CSharpCompilation compilation, IReadOnlyList<(string Path, Source Source)> sources, ScriptKind kind) =>
        new(compilation.AddSyntaxTrees(sources.Select(s => s.Source.Tree)),
            sources.GroupBy(s => s.Path).ToDictionary(g => g.Key, g => g.First().Source, StringComparer.Ordinal), kind);

    /// <summary>Whether <paramref name="file"/> is one of the files this knows (by full path).</summary>
    public bool Contains(string file) => _sources.ContainsKey(Path.GetFullPath(file));

    /// <summary>This analysis, with <paramref name="file"/> read as <paramref name="text"/> (adding the file if it's new).</summary>
    public ScriptAnalysis WithText(string file, string text)
    {
        var (path, source) = Parse(_kind, file, text);
        var compilation = _sources.TryGetValue(path, out var old)
            ? _compilation.ReplaceSyntaxTree(old.Tree, source.Tree)
            : _compilation.AddSyntaxTrees(source.Tree);
        return new ScriptAnalysis(compilation, new Dictionary<string, Source>(_sources, StringComparer.Ordinal) { [path] = source }, _kind);
    }

    /// <summary>Makes the first real question quick: loads the framework's metadata and some documentation.</summary>
    public void Warm(string file)
    {
        if (!_sources.TryGetValue(Path.GetFullPath(file), out var source)) return;
        var model = _compilation.GetSemanticModel(source.Tree);
        model.LookupSymbols(0);
        foreach (var name in new[] { "System.Object", "System.String", "System.Collections.Generic.List`1", "Geewiz.Script" })
            _compilation.GetTypeByMetadataName(name)?.GetDocumentationCommentXml();
    }

    bool TryLocate(string file, int line, int column, out Source source, out int offset)
    {
        offset = 0;
        if (!_sources.TryGetValue(Path.GetFullPath(file), out source!)) return false;
        if (source.Prepared?.Locate is { } locate)
        {
            offset = locate(line, column);
            return true;
        }
        var text = source.Tree.GetText();
        if (line < 0 || line >= text.Lines.Count) return false;
        var lineSpan = text.Lines[line];
        offset = lineSpan.Start + Math.Clamp(column, 0, lineSpan.End - lineSpan.Start);
        return true;
    }

    // ---------------------------------------------------------------- completion

    public CompletionList? Complete(string file, int line, int column)
    {
        if (!TryLocate(file, line, column, out var source, out var offset)) return null;
        var tree = source.Tree;
        var text = tree.GetText();
        var root = tree.GetRoot();

        var start = offset;
        while (start > 0 && IsIdentifierChar(text[start - 1])) start--;
        var typed = offset - start;
        var startPosition = new TextPosition(line, column - typed);

        if (InsideComment(root, offset) || InsideLiteral(root, text, offset)) return null;
        if (typed > 0 && char.IsDigit(text[start])) return null; // a number, not a name

        var before = start - 1;
        while (before >= 0 && char.IsWhiteSpace(text[before])) before--;
        var previous = before >= 0 ? text[before] : '\0';

        var model = _compilation.GetSemanticModel(tree);
        var items = new List<CompletionItem>();

        if (previous == '.' && !(before > 0 && text[before - 1] == '.'))
        {
            var dot = root.FindToken(before);
            if (!dot.IsKind(SyntaxKind.DotToken)) return null;
            if (!AddMembers(model, dot, start, items)) return null;
        }
        else
        {
            var token = before >= 0 ? root.FindToken(before) : default;
            if (InUsing(token)) AddSymbols(model.LookupNamespacesAndTypes(start).Where(s => s is INamespaceSymbol).Concat(IsStaticUsing(token) ? model.LookupNamespacesAndTypes(start) : []), items);
            else if (token.IsKind(SyntaxKind.NewKeyword) && token.Parent is not MemberDeclarationSyntax)
                AddSymbols(model.LookupNamespacesAndTypes(start).Where(Creatable), items);
            else if (InAttributeList(token)) AddAttributes(model, start, items);
            else if (ObjectInitializerType(model, token) is { } created) AddSymbols(WritableMembers(model, created, start), items, browsable: true);
            else
            {
                AddSymbols(model.LookupSymbols(start), items);
                if (token.Parent is ArgumentListSyntax args && args.Parent is InvocationExpressionSyntax invocation &&
                    (token.IsKind(SyntaxKind.OpenParenToken) || token.IsKind(SyntaxKind.CommaToken)))
                {
                    var used = args.Arguments.Where(a => a.NameColon != null).Select(a => a.NameColon!.Name.Identifier.ValueText).ToHashSet();
                    var positional = args.Arguments.Count(a => a.Span.End < start && a.NameColon == null && !a.IsMissing);
                    var methods = model.GetMemberGroup(invocation.Expression).OfType<IMethodSymbol>();
                    foreach (var p in methods.SelectMany(m => m.Parameters.Skip(positional)).DistinctBy(p => p.Name))
                    {
                        if (used.Contains(p.Name) || string.IsNullOrEmpty(p.Name)) continue;
                        var name = SyntaxFacts.GetKeywordKind(p.Name) == SyntaxKind.None ? p.Name : "@" + p.Name;
                        items.Add(new CompletionItem(p.Name + ":", CompletionKind.Variable, p.ToDisplayString(), name + ": ", Group: 0));
                    }
                }
                items.AddRange(Keywords.Select(k => new CompletionItem(k, CompletionKind.Keyword, Group: 4)));
            }
        }

        return new CompletionList(startPosition, items);
    }

    /// <summary>Everything after a dot. False when it isn't something that has members.</summary>
    bool AddMembers(SemanticModel model, SyntaxToken dot, int position, List<CompletionItem> items)
    {
        var conditional = dot.Parent is MemberBindingExpressionSyntax;
        SyntaxNode? expression = dot.Parent switch
        {
            MemberAccessExpressionSyntax access => access.Expression,
            QualifiedNameSyntax qualified => qualified.Left,
            MemberBindingExpressionSyntax binding => binding.Ancestors().OfType<ConditionalAccessExpressionSyntax>().FirstOrDefault()?.Expression,
            _ => null,
        };
        if (expression is null) return false;

        var info = model.GetSymbolInfo(expression);
        var symbol = info.Symbol ?? info.CandidateSymbols.FirstOrDefault();
        switch (symbol)
        {
            case INamespaceSymbol ns:
                var inUsing = expression.Ancestors().OfType<UsingDirectiveSyntax>().FirstOrDefault();
                var inside = model.LookupNamespacesAndTypes(position, ns);
                // "using System." wants namespaces; "using static System." wants types.
                AddSymbols(inUsing is null ? inside : inside.Where(s => s is INamespaceSymbol || inUsing.StaticKeyword.IsKind(SyntaxKind.StaticKeyword)), items);
                return true;
            case ITypeSymbol type when expression is not ThisExpressionSyntax:
                AddSymbols(model.LookupStaticMembers(position, type), items, browsable: true);
                return true;
        }

        var valueType = model.GetTypeInfo(expression).Type;
        if (valueType is null or { TypeKind: TypeKind.Error }) return false;
        if (conditional && valueType is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable)
            valueType = nullable.TypeArguments[0];

        var members = model.LookupSymbols(position, valueType, includeReducedExtensionMethods: true).Where(s => !s.IsStatic && s is not ITypeSymbol);
        // "Color Color": a property named like its own type also gives access to the type's static members.
        if (expression is IdentifierNameSyntax name && name.Identifier.ValueText == valueType.Name)
            members = members.Concat(model.LookupStaticMembers(position, valueType));
        AddSymbols(members, items, browsable: true);
        return true;
    }

    static bool Creatable(ISymbol symbol) => symbol switch
    {
        INamespaceSymbol => true,
        INamedTypeSymbol { TypeKind: TypeKind.Class or TypeKind.Struct, IsAbstract: false, IsStatic: false } => true,
        INamedTypeSymbol { TypeKind: TypeKind.Delegate } => true,
        _ => false,
    };

    static bool InUsing(SyntaxToken token) =>
        token.Kind() is SyntaxKind.UsingKeyword or SyntaxKind.StaticKeyword or SyntaxKind.DotToken && token.Parent?.AncestorsAndSelf().OfType<UsingDirectiveSyntax>().Any() == true;

    static bool IsStaticUsing(SyntaxToken token) =>
        token.Parent?.AncestorsAndSelf().OfType<UsingDirectiveSyntax>().FirstOrDefault()?.StaticKeyword.IsKind(SyntaxKind.StaticKeyword) == true;

    static bool InAttributeList(SyntaxToken token) =>
        token.Kind() is SyntaxKind.OpenBracketToken or SyntaxKind.CommaToken && token.Parent is AttributeListSyntax;

    void AddAttributes(SemanticModel model, int position, List<CompletionItem> items)
    {
        var attribute = _compilation.GetTypeByMetadataName("System.Attribute");
        foreach (var symbol in model.LookupNamespacesAndTypes(position))
        {
            if (symbol is not INamedTypeSymbol { IsAbstract: false } type || !Inherits(type, attribute)) continue;
            var label = type.Name.EndsWith("Attribute", StringComparison.Ordinal) ? type.Name[..^"Attribute".Length] : type.Name;
            items.Add(new CompletionItem(label, CompletionKind.Class, type.ContainingNamespace?.ToDisplayString(), Group: 2, Docs: () => XmlDocs.Summary(type)));
        }
    }

    static bool Inherits(INamedTypeSymbol type, INamedTypeSymbol? baseType)
    {
        for (var t = type.BaseType; t is not null; t = t.BaseType)
            if (SymbolEqualityComparer.Default.Equals(t, baseType)) return true;
        return false;
    }

    /// <summary>When the caret is at the start of a member in <c>new Thing { | }</c>, the type being built.</summary>
    static ITypeSymbol? ObjectInitializerType(SemanticModel model, SyntaxToken token)
    {
        if (token.Kind() is not (SyntaxKind.OpenBraceToken or SyntaxKind.CommaToken) || token.Parent is not InitializerExpressionSyntax initializer) return null;
        if (initializer.Parent is not (BaseObjectCreationExpressionSyntax or WithExpressionSyntax)) return null;
        var type = model.GetTypeInfo(initializer.Parent).Type;
        if (type is null or { TypeKind: TypeKind.Error }) return null;
        // A list's braces hold values, not member names.
        return type.AllInterfaces.Any(i => i.SpecialType == SpecialType.System_Collections_IEnumerable) ? null : type;
    }

    static IEnumerable<ISymbol> WritableMembers(SemanticModel model, ITypeSymbol type, int position) =>
        model.LookupSymbols(position, type).Where(s => !s.IsStatic && s switch
        {
            IFieldSymbol field => !field.IsReadOnly && !field.IsConst,
            IPropertySymbol property => property.SetMethod is not null && !property.IsIndexer,
            _ => false,
        });

    static void AddSymbols(IEnumerable<ISymbol> symbols, List<CompletionItem> items, bool browsable = false)
    {
        var seen = new Dictionary<(string Name, CompletionKind Kind), int>();
        foreach (var symbol in symbols)
        {
            if (!Wanted(symbol, browsable)) continue;
            var kind = KindOf(symbol);
            if (seen.TryGetValue((symbol.Name, kind), out var index))
            {
                if (symbol is IMethodSymbol) items[index] = items[index] with { Overloads = items[index].Overloads + 1 };
                continue;
            }
            seen[(symbol.Name, kind)] = items.Count;
            items.Add(new CompletionItem(symbol.Name, kind, Detail(symbol), Group: GroupOf(symbol, kind), Docs: () => XmlDocs.Summary(symbol)));
        }
    }

    static bool Wanted(ISymbol symbol, bool browsable)
    {
        if (symbol.Name.Length == 0 || symbol.Name.Contains('<') || symbol.Name.Contains('.') || symbol.Name[0] == '$') return false;
        switch (symbol)
        {
            case IMethodSymbol method:
                if (method.MethodKind is not (MethodKind.Ordinary or MethodKind.ReducedExtension or MethodKind.LocalFunction)) return false;
                break;
            case IAssemblySymbol or IModuleSymbol or ILabelSymbol or IDiscardSymbol or IPreprocessingSymbol: return false;
            case IParameterSymbol { IsThis: true }: return false;
        }
        if (symbol.IsImplicitlyDeclared && symbol is not INamespaceSymbol) return false;
        if (browsable && symbol.GetAttributes().Any(a => a.AttributeClass?.Name == "EditorBrowsableAttribute" && a.ConstructorArguments is [{ Value: 1 }])) return false;
        return true;
    }

    static CompletionKind KindOf(ISymbol symbol) => symbol switch
    {
        INamedTypeSymbol type => type.TypeKind switch
        {
            TypeKind.Struct => CompletionKind.Struct,
            TypeKind.Interface => CompletionKind.Interface,
            TypeKind.Enum => CompletionKind.Enum,
            TypeKind.Delegate => CompletionKind.Delegate,
            _ => CompletionKind.Class,
        },
        IMethodSymbol => CompletionKind.Method,
        IPropertySymbol => CompletionKind.Property,
        IFieldSymbol { ContainingType.TypeKind: TypeKind.Enum } => CompletionKind.EnumMember,
        IFieldSymbol { IsConst: true } => CompletionKind.Constant,
        IFieldSymbol => CompletionKind.Field,
        IEventSymbol => CompletionKind.Event,
        INamespaceSymbol => CompletionKind.Namespace,
        ITypeParameterSymbol => CompletionKind.TypeParameter,
        IAliasSymbol alias => KindOf(alias.Target),
        _ => CompletionKind.Variable,
    };

    static int GroupOf(ISymbol symbol, CompletionKind kind) => symbol switch
    {
        ILocalSymbol or IParameterSymbol or IRangeVariableSymbol => 0,
        INamespaceSymbol => 3,
        ITypeSymbol => 2,
        _ => kind == CompletionKind.Keyword ? 4 : 1,
    };

    static string? Detail(ISymbol symbol) => symbol switch
    {
        INamespaceSymbol => null,
        ITypeSymbol type => type.ContainingType?.ToDisplayString(Format.Short) ?? type.ContainingNamespace?.ToDisplayString(),
        ILocalSymbol local => $"{local.Type.ToDisplayString(Format.Short)} {local.Name}",
        IParameterSymbol parameter => parameter.ToDisplayString(Format.Parameter),
        _ => symbol.ToDisplayString(Format.Member),
    };

    static bool IsIdentifierChar(char c) => char.IsLetterOrDigit(c) || c == '_';

    static readonly string[] Keywords =
    [
        "abstract", "as", "async", "await", "base", "bool", "break", "byte", "case", "catch", "char", "checked", "class", "const", "continue",
        "decimal", "default", "delegate", "do", "double", "else", "enum", "event", "false", "finally", "float", "for", "foreach",
        "if", "in", "int", "interface", "internal", "is", "lock", "long", "nameof", "namespace", "new", "null", "object", "out", "override",
        "partial", "private", "protected", "public", "readonly", "record", "ref", "return", "sbyte", "sealed", "short", "static", "string",
        "struct", "switch", "this", "throw", "true", "try", "typeof", "uint", "ulong", "unchecked", "ushort", "using", "var", "virtual",
        "void", "while", "yield",
    ];

    // ---------------------------------------------------------------- places where nothing is suggested

    static bool InsideComment(SyntaxNode root, int offset)
    {
        if (offset == 0) return false;
        var trivia = root.FindTrivia(offset - 1);
        switch (trivia.Kind())
        {
            case SyntaxKind.SingleLineCommentTrivia:
            case SyntaxKind.SingleLineDocumentationCommentTrivia:
                return offset > trivia.SpanStart && offset <= trivia.Span.End;
            case SyntaxKind.MultiLineCommentTrivia:
            case SyntaxKind.MultiLineDocumentationCommentTrivia:
                return offset > trivia.SpanStart && (offset < trivia.Span.End || !trivia.ToString().EndsWith("*/", StringComparison.Ordinal));
            case SyntaxKind.DisabledTextTrivia:
                return true;
        }
        return trivia.IsDirective && offset <= trivia.Span.End;
    }

    static bool InsideLiteral(SyntaxNode root, SourceText text, int offset)
    {
        if (offset == 0) return false;
        var token = root.FindToken(offset - 1);
        switch (token.Kind())
        {
            case SyntaxKind.StringLiteralToken or SyntaxKind.CharacterLiteralToken or SyntaxKind.InterpolatedStringTextToken
                or SyntaxKind.SingleLineRawStringLiteralToken or SyntaxKind.MultiLineRawStringLiteralToken or SyntaxKind.Utf8StringLiteralToken:
                var closed = !token.IsKind(SyntaxKind.InterpolatedStringTextToken) && token.Span.Length >= 2 && text[token.Span.End - 1] is '"' or '\'';
                return offset > token.SpanStart && (offset < token.Span.End || !closed);
            case SyntaxKind.NumericLiteralToken:
                return offset > token.SpanStart && offset <= token.Span.End;
        }
        return false;
    }

    // ---------------------------------------------------------------- signature help

    public SignatureHelp? Signature(string file, int line, int column)
    {
        if (!TryLocate(file, line, column, out var source, out var offset)) return null;
        var root = source.Tree.GetRoot();
        var model = _compilation.GetSemanticModel(source.Tree);

        ArgumentListSyntax? list = null;
        for (var node = root.FindToken(Math.Max(0, offset - 1)).Parent; node is not null; node = node.Parent)
        {
            if (node is ArgumentListSyntax { Parent: InvocationExpressionSyntax or BaseObjectCreationExpressionSyntax } candidate
                && offset >= candidate.OpenParenToken.Span.End
                && (candidate.CloseParenToken.IsMissing || offset <= candidate.CloseParenToken.SpanStart))
            {
                list = candidate;
                break;
            }
        }
        if (list is null) return null;

        var methods = new List<IMethodSymbol>();
        IMethodSymbol? best = null;
        switch (list.Parent)
        {
            case InvocationExpressionSyntax invocation:
            {
                var info = model.GetSymbolInfo(invocation);
                best = info.Symbol as IMethodSymbol;
                methods.AddRange(model.GetMemberGroup(invocation.Expression).OfType<IMethodSymbol>());
                if (methods.Count == 0)
                {
                    methods.AddRange(info.CandidateSymbols.OfType<IMethodSymbol>());
                    if (best is not null) methods.Add(best);
                    else if (model.GetTypeInfo(invocation.Expression).Type is INamedTypeSymbol { DelegateInvokeMethod: { } invoke }) methods.Add(invoke);
                }
                break;
            }
            case BaseObjectCreationExpressionSyntax creation:
            {
                var info = model.GetSymbolInfo(creation);
                best = info.Symbol as IMethodSymbol;
                var typeInfo = model.GetTypeInfo(creation);
                if ((typeInfo.Type ?? typeInfo.ConvertedType) is INamedTypeSymbol { TypeKind: not TypeKind.Error } created)
                    methods.AddRange(created.InstanceConstructors.Where(c => !c.IsImplicitlyDeclared || c.Parameters.Length > 0 || created.TypeKind == TypeKind.Struct));
                break;
            }
        }
        methods = [.. methods.Where(m => model.IsAccessible(offset, m)).OrderBy(m => m.Parameters.Length).ThenBy(m => m.ToDisplayString(Format.Member), StringComparer.Ordinal)];
        if (methods.Count == 0) return null;

        var args = list.Arguments;
        var active = args.GetSeparators().Count(s => s.Span.End <= offset);

        var selected = best is null ? -1 : methods.FindIndex(m => SymbolEqualityComparer.Default.Equals(m.OriginalDefinition, best.OriginalDefinition) || SymbolEqualityComparer.Default.Equals(m, best));
        if (selected < 0)
        {
            // Nothing resolved yet (the call is unfinished): the first overload whose parameters take what's been typed so far.
            var typed = args.Take(active).Select(a => model.GetTypeInfo(a.Expression).Type).ToList();
            bool Fits(IMethodSymbol m) => ParameterIndex(m, args, active) >= 0 && typed.Select((t, i) =>
                t is null or { TypeKind: TypeKind.Error } || i >= m.Parameters.Length
                || _compilation.ClassifyConversion(t, m.Parameters[i].Type).IsImplicit).All(ok => ok);
            selected = Math.Max(0, methods.FindIndex(Fits));
            if (selected == 0 && !Fits(methods[0])) selected = Math.Max(0, methods.FindIndex(m => ParameterIndex(m, args, active) >= 0));
        }

        var signatures = methods.Select(m => Describe(m)).ToList();
        return new SignatureHelp(signatures, selected, ParameterIndex(methods[selected], args, active));
    }

    /// <summary>Which of the method's parameters the caret's argument fills (by name when written as <c>name: value</c>); -1 past the end.</summary>
    static int ParameterIndex(IMethodSymbol method, SeparatedSyntaxList<ArgumentSyntax> args, int active)
    {
        if (active < args.Count && args[active].NameColon is { } named)
            return method.Parameters.ToList().FindIndex(p => p.Name == named.Name.Identifier.ValueText);
        if (active < method.Parameters.Length) return active;
        return method.Parameters is [.., { IsParams: true }] ? method.Parameters.Length - 1 : -1;
    }

    static SignatureInfo Describe(IMethodSymbol method)
    {
        var isConstructor = method.MethodKind == MethodKind.Constructor;
        var name = isConstructor ? method.ContainingType.Name : method.Name;
        if (method.TypeParameters.Length > 0) name += "<" + string.Join(", ", method.TypeParameters.Select(t => t.Name)) + ">";
        var prefix = isConstructor ? name + "(" : $"{method.ReturnType.ToDisplayString(Format.Short)} {name}(";
        var parameters = method.Parameters.Select(p => new SignatureParameter(p.ToDisplayString(Format.Parameter), XmlDocs.Parameter(method, p.Name), p.Name)).ToList();
        return new SignatureInfo(prefix, parameters, ")", XmlDocs.Summary(method));
    }

    public IReadOnlyList<LiveError> Errors(string file)
    {
        if (!_sources.TryGetValue(Path.GetFullPath(file), out var source)) return [];
        var result = new List<LiveError>();
        var original = SourceText.From(source.Original);
        foreach (var d in _compilation.GetSemanticModel(source.Tree).GetDiagnostics())
        {
            if (d.Severity != DiagnosticSeverity.Error || d.Location.SourceTree != source.Tree) continue;
            var span = d.Location.GetMappedLineSpan();
            var p = span.StartLinePosition;
            int line = Math.Clamp(p.Line, 0, original.Lines.Count - 1);
            int column = Math.Clamp(p.Character, 0, original.Lines[line].Span.Length);
            result.Add(new(new(line, column), Math.Max(1, d.Location.SourceSpan.Length), $"{d.Id} · {d.GetMessage()}"));
        }
        return result.OrderBy(x => x.Start).ToArray();
    }

    public RenamePlan Rename(string file, TextPosition position, string name)
    {
        static RenamePlan Stop(string message) => new(message, []);
        if (!SyntaxFacts.IsValidIdentifier(name) || SyntaxFacts.GetKeywordKind(name) != SyntaxKind.None || name.StartsWith('@'))
            return Stop("Enter a valid non-keyword C# identifier.");
        if (!TryLocate(file, position.Line, position.Column, out var source, out var offset)) return Stop("Unknown script.");
        var root = source.Tree.GetRoot();
        var token = root.FindToken(offset);
        if (!token.IsKind(SyntaxKind.IdentifierToken) && offset > 0) token = root.FindToken(offset - 1);
        if (!token.IsKind(SyntaxKind.IdentifierToken) || token.Parent == null) return Stop("Place the caret on a symbol.");
        ISymbol? Resolve(SemanticModel model, SyntaxNode node)
        {
            var s = model.GetDeclaredSymbol(node) ?? model.GetSymbolInfo(node).Symbol;
            if (s is IMethodSymbol { ReducedFrom: { } method }) s = method;
            return s?.OriginalDefinition;
        }
        var symbol = Resolve(_compilation.GetSemanticModel(source.Tree), token.Parent);
        if (symbol == null || symbol.Name != token.ValueText || symbol.IsImplicitlyDeclared ||
            !symbol.Locations.Any(l => l.IsInSource) || symbol.IsVirtual || symbol.IsOverride || symbol.IsAbstract ||
            symbol is not (ILocalSymbol or IParameterSymbol or IFieldSymbol { DeclaredAccessibility: Accessibility.Private }
                or IMethodSymbol { MethodKind: MethodKind.Ordinary or MethodKind.LocalFunction }))
            return Stop("Choose a local, parameter, private field or ordinary non-virtual script method.");
        if (symbol.Name == name) return Stop("Choose a different name.");
        if (_compilation.GetDiagnostics().Any(d => d.Severity == DiagnosticSeverity.Error))
            return Stop("Fix compiler errors before renaming.");
        var changes = new List<SourceEdit>();
        var updated = this;
        foreach (var (path, item) in _sources)
        {
            var model = _compilation.GetSemanticModel(item.Tree);
            var original = SourceText.From(item.Original);
            var edits = new List<TextChange>();
            foreach (var t in item.Tree.GetRoot().DescendantTokens())
            {
                if (t.Parent == null || !t.IsKind(SyntaxKind.IdentifierToken)) continue;
                if (t.ValueText != symbol.Name || !SymbolEqualityComparer.Default.Equals(symbol, Resolve(model,t.Parent))) continue;
                if (model.LookupSymbols(t.SpanStart, name: name).Any()) return Stop($"'{name}' is already in scope.");
                var p = t.GetLocation().GetMappedLineSpan().StartLinePosition;
                if (p.Line >= original.Lines.Count) return Stop("Cannot rename generated code.");
                var span = new TextSpan(original.Lines[p.Line].Start + p.Character, t.Span.Length);
                if (span.End > original.Length || original.ToString(span) != t.Text) return Stop("Cannot map a generated reference.");
                edits.Add(new TextChange(span, name));
            }
            if (edits.Count == 0) continue;
            // Avoid silent captures such as a local hiding another member reference.
            if (item.Tree.GetRoot().DescendantTokens().Any(t => t.IsKind(SyntaxKind.IdentifierToken) && t.ValueText == name))
                return Stop($"'{name}' already occurs in {Path.GetFileName(path)}. Choose an unused name.");
            var after = original.WithChanges(edits).ToString();
            changes.Add(new(path, item.Original, after, edits.Count));
            updated = updated.WithText(path, after);
        }
        if (changes.Count == 0) return Stop("No editable references found.");
        if (updated._compilation.GetDiagnostics().FirstOrDefault(d => d.Severity == DiagnosticSeverity.Error) is { } error)
            return Stop(error.GetMessage());
        return new($"{symbol.Name} → {name} · {changes.Sum(c => c.Count)} occurrences", changes);
    }

    // ---------------------------------------------------------------- hover

    public CodeLocation? Definition(string file, int line, int column)
    {
        if (!TryLocate(file, line, column, out var source, out var offset)) return null;
        var root = source.Tree.GetRoot();
        var token = root.FindToken(offset);
        if (!token.IsKind(SyntaxKind.IdentifierToken) && offset > 0 && root.FindToken(offset - 1) is { } prior && prior.Span.End == offset)
            token = prior;
        if (!token.IsKind(SyntaxKind.IdentifierToken) || token.Parent == null) return null;
        var model = _compilation.GetSemanticModel(source.Tree);
        var binding = model.GetSymbolInfo(token.Parent);
        // An incomplete call may still identify exactly one project declaration.
        var symbol = binding.Symbol ?? model.GetDeclaredSymbol(token.Parent)
            ?? (binding.CandidateSymbols.Length == 1 ? binding.CandidateSymbols[0] : null);
        if (symbol is IMethodSymbol { IsImplicitlyDeclared: true, MethodKind: MethodKind.Constructor } ctor) symbol = ctor.ContainingType;
        if (symbol?.OriginalDefinition.Locations.FirstOrDefault(l => l.IsInSource) is not { SourceTree: { } tree } location ||
            !_sources.TryGetValue(tree.FilePath, out var target)) return null;
        if (target.Prepared is { ClassFree: true } wrapped && location.SourceSpan.Start < wrapped.BodyStart)
            return new CodeLocation(tree.FilePath, new TextPosition(0, 0));
        var point = tree.GetMappedLineSpan(location.SourceSpan).StartLinePosition;
        return new CodeLocation(tree.FilePath, new TextPosition(point.Line, point.Character));
    }

    public QuickInfo? Hover(string file, int line, int column)
    {
        if (!TryLocate(file, line, column, out var source, out var offset)) return null;
        var root = source.Tree.GetRoot();
        var token = root.FindToken(offset);
        // At the very end of a word the caret belongs to the token before.
        if (!token.IsKind(SyntaxKind.IdentifierToken) && offset > 0 && root.FindToken(offset - 1) is { } previous && previous.IsKind(SyntaxKind.IdentifierToken) && previous.Span.End == offset)
            token = previous;
        if (!token.IsKind(SyntaxKind.IdentifierToken) || token.Parent is null) return null;
        if (source.Prepared is { ClassFree: true } wrapped && token.SpanStart < wrapped.BodyStart) return null; // the hoisted using lines

        var model = _compilation.GetSemanticModel(source.Tree);
        var info = model.GetSymbolInfo(token.Parent);
        var symbol = info.Symbol ?? info.CandidateSymbols.FirstOrDefault() ?? model.GetDeclaredSymbol(token.Parent);
        if (symbol is null) return null;
        // On "new Thing(", the name is the type; show the type.
        var shown = symbol is IMethodSymbol { MethodKind: MethodKind.Constructor } constructor ? constructor.ContainingType : symbol;

        var span = source.Tree.GetMappedLineSpan(token.Span);
        var from = new TextPosition(span.StartLinePosition.Line, span.StartLinePosition.Character);
        var to = new TextPosition(span.EndLinePosition.Line, span.EndLinePosition.Character);
        return new QuickInfo(DescribeSymbol(shown), XmlDocs.Summary(shown), from, to);
    }

    static string DescribeSymbol(ISymbol symbol) => symbol switch
    {
        ILocalSymbol { IsConst: true } local => $"(local constant) {local.Type.ToDisplayString(Format.Short)} {local.Name}",
        ILocalSymbol local => $"(local variable) {local.Type.ToDisplayString(Format.Short)} {local.Name}",
        IParameterSymbol parameter => $"(parameter) {parameter.ToDisplayString(Format.Parameter)}",
        IRangeVariableSymbol range => $"(range variable) {range.Name}",
        ITypeParameterSymbol parameter => $"(type parameter) {parameter.Name}",
        IFieldSymbol { ContainingType.TypeKind: TypeKind.Enum } member => $"{member.ContainingType.Name}.{member.Name} = {member.ConstantValue}",
        IFieldSymbol { IsConst: true } constant => $"(constant) {constant.Type.ToDisplayString(Format.Short)} {constant.ContainingType.Name}.{constant.Name} = {constant.ConstantValue ?? "null"}",
        IFieldSymbol field => $"(field) {field.Type.ToDisplayString(Format.Short)} {field.ContainingType.Name}.{field.Name}",
        INamespaceSymbol ns => $"namespace {ns.ToDisplayString()}",
        _ => symbol.ToDisplayString(Format.Full),
    };

    static class Format
    {
        const SymbolDisplayParameterOptions ParameterParts = SymbolDisplayParameterOptions.IncludeType | SymbolDisplayParameterOptions.IncludeName
            | SymbolDisplayParameterOptions.IncludeParamsRefOut | SymbolDisplayParameterOptions.IncludeDefaultValue;

        const SymbolDisplayMiscellaneousOptions Misc = SymbolDisplayMiscellaneousOptions.UseSpecialTypes | SymbolDisplayMiscellaneousOptions.EscapeKeywordIdentifiers
            | SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier;

        public static readonly SymbolDisplayFormat Short = new(
            typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameOnly,
            genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
            miscellaneousOptions: Misc);

        public static readonly SymbolDisplayFormat Parameter = new(
            typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameOnly,
            genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
            parameterOptions: ParameterParts,
            miscellaneousOptions: Misc);

        /// <summary>"void Move(Vector3 delta)", "float Speed { get; set; }": no owner, since the list is already about one.</summary>
        public static readonly SymbolDisplayFormat Member = new(
            typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameOnly,
            genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
            memberOptions: SymbolDisplayMemberOptions.IncludeType | SymbolDisplayMemberOptions.IncludeParameters | SymbolDisplayMemberOptions.IncludeRef,
            parameterOptions: ParameterParts,
            propertyStyle: SymbolDisplayPropertyStyle.ShowReadWriteDescriptor,
            miscellaneousOptions: Misc);

        /// <summary>"void Entity.Move(Vector3 delta)", "class Entity".</summary>
        public static readonly SymbolDisplayFormat Full = new(
            typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypes,
            genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters | SymbolDisplayGenericsOptions.IncludeVariance,
            memberOptions: SymbolDisplayMemberOptions.IncludeType | SymbolDisplayMemberOptions.IncludeParameters | SymbolDisplayMemberOptions.IncludeRef
                | SymbolDisplayMemberOptions.IncludeContainingType | SymbolDisplayMemberOptions.IncludeModifiers,
            kindOptions: SymbolDisplayKindOptions.IncludeTypeKeyword | SymbolDisplayKindOptions.IncludeMemberKeyword,
            parameterOptions: ParameterParts,
            propertyStyle: SymbolDisplayPropertyStyle.ShowReadWriteDescriptor,
            miscellaneousOptions: Misc);
    }
}
