using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Geewiz.Scripting;

/// <summary>
/// Adds a call before each statement of a game script so the editor's debugger can stop there:
/// <c>if (global::Geewiz.DebugHook.On(7)) global::Geewiz.DebugHook.Hit(7, this, new object?[] { "speed", speed });</c>
/// The call sits on the same line as the statement it precedes, so line numbers (and the <c>#line</c> mapping of scripts without a class)
/// stay exactly as written. Only variables that already have a value at that point are passed along.
/// </summary>
sealed class ScriptInstrumenter(SemanticModel model, SyntaxTree tree, List<DebugPoint> points) : CSharpSyntaxRewriter
{
    /// <summary>
    /// Instruments every tree of <paramref name="compilation"/> except those named in <paramref name="skip"/>; fills <paramref name="points"/>.
    /// Files are instrumented at the same time on several threads, each numbering its hooks from 0; then each file's numbers are moved
    /// up past the files before it, so the ids run 0, 1, 2... across the whole build, as the debugger expects.
    /// </summary>
    public static CSharpCompilation Apply(CSharpCompilation compilation, ICollection<string> skip, List<DebugPoint> points)
    {
        var trees = compilation.SyntaxTrees.Where(t => !skip.Contains(t.FilePath)).ToArray();
        var done = new (CSharpSyntaxNode Root, List<DebugPoint> Points)[trees.Length];
        try
        {
            Parallel.For(0, trees.Length, i =>
            {
                var own = new List<DebugPoint>();
                var rewriter = new ScriptInstrumenter(compilation.GetSemanticModel(trees[i]), trees[i], own);
                done[i] = ((CSharpSyntaxNode)rewriter.Visit(trees[i].GetRoot())!, own);
            });
        }
        catch (AggregateException e) when (e.InnerExceptions.Count > 0)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.InnerExceptions[0]).Throw(); // as if it had happened here
        }

        for (var i = 0; i < trees.Length; i++)
        {
            var (root, own) = done[i];
            var offset = points.Count;
            if (offset > 0) root = (CSharpSyntaxNode)new Renumber(offset).Visit(root)!;
            foreach (var point in own) points.Add(point with { Id = point.Id + offset });
            var tree = trees[i];
            compilation = compilation.ReplaceSyntaxTree(tree, CSharpSyntaxTree.Create(root, (CSharpParseOptions)tree.Options, tree.FilePath, tree.Encoding));
        }
        return compilation;
    }

    /// <summary>Adds <paramref name="offset"/> to the number in every <c>DebugHook.On(n)</c> and <c>DebugHook.Hit(n, ...)</c> of a file.</summary>
    sealed class Renumber(int offset) : CSharpSyntaxRewriter
    {
        public override SyntaxNode? VisitInvocationExpression(InvocationExpressionSyntax node)
        {
            var visited = (InvocationExpressionSyntax)base.VisitInvocationExpression(node)!;
            if (visited.Expression is not MemberAccessExpressionSyntax { Name.Identifier.ValueText: "On" or "Hit", Expression: var target }
                || target.ToString() != "global::Geewiz.DebugHook"
                || visited.ArgumentList.Arguments.FirstOrDefault()?.Expression is not LiteralExpressionSyntax { Token.Value: int id } literal)
                return visited;
            var moved = SyntaxFactory.LiteralExpression(SyntaxKind.NumericLiteralExpression, SyntaxFactory.Literal(id + offset)).WithTriviaFrom(literal);
            return visited.ReplaceNode(literal, moved);
        }
    }

    // ---------------------------------------------------------------- where hooks go

    public override SyntaxNode? VisitBlock(BlockSyntax node) => node.WithStatements(Hooked(node.Statements));

    public override SyntaxNode? VisitSwitchSection(SwitchSectionSyntax node) => node.WithStatements(Hooked(node.Statements));

    /// <summary>The statements, each preceded by a hook if it wants one. Hooks are made outside in and top to bottom, so on a line the first statement has the lowest number.</summary>
    SyntaxList<StatementSyntax> Hooked(SyntaxList<StatementSyntax> original)
    {
        var result = new List<StatementSyntax>(original.Count * 2);
        foreach (var statement in original)
        {
            var hook = Wanted(statement) ? Hook(statement) : null;
            var visited = (StatementSyntax)Visit(statement)!;
            if (hook is null)
            {
                result.Add(visited);
                continue;
            }
            // Comments and #if lines in front of the statement stay in front of the hook.
            result.Add(hook.WithLeadingTrivia(visited.GetLeadingTrivia()));
            result.Add(visited.WithLeadingTrivia(SyntaxTriviaList.Empty));
        }
        return SyntaxFactory.List(result);
    }

    /// <summary>A statement that is the body of an if, loop, using... without braces gets braces to hold its hook.</summary>
    public override SyntaxNode? Visit(SyntaxNode? node)
    {
        if (node is StatementSyntax statement and not BlockSyntax && Embedded(statement) && Wanted(statement) && Hook(statement) is { } hook)
        {
            var inner = (StatementSyntax)base.Visit(node)!;
            return SyntaxFactory.Block(hook, inner.WithoutTrivia())
                .WithLeadingTrivia(inner.GetLeadingTrivia())
                .WithTrailingTrivia(inner.GetTrailingTrivia());
        }
        return base.Visit(node);
    }

    /// <summary><c>void Update() => Foo();</c> becomes a block, so there's a statement to put a hook in front of.</summary>
    public override SyntaxNode? VisitMethodDeclaration(MethodDeclarationSyntax node)
    {
        if (node.Body is not null || node.ExpressionBody is not { } arrow) return base.VisitMethodDeclaration(node);

        var visited = (MethodDeclarationSyntax)base.VisitMethodDeclaration(node)!;
        arrow = visited.ExpressionBody!;
        var noResult = node.ReturnType is PredefinedTypeSyntax { Keyword.RawKind: (int)SyntaxKind.VoidKeyword }
            || (node.Modifiers.Any(SyntaxKind.AsyncKeyword) && node.ReturnType is IdentifierNameSyntax { Identifier.ValueText: "Task" or "ValueTask" });
        StatementSyntax body = noResult
            ? SyntaxFactory.ExpressionStatement(arrow.Expression.WithoutTrivia())
            : SyntaxFactory.ReturnStatement(SyntaxFactory.Token(SyntaxKind.ReturnKeyword).WithTrailingTrivia(SyntaxFactory.Space), arrow.Expression.WithoutTrivia(), SyntaxFactory.Token(SyntaxKind.SemicolonToken));

        var statements = new List<StatementSyntax>();
        if (Hook(node.ExpressionBody!.Expression, node) is { } hook) statements.Add(hook);
        statements.Add(body);
        // The line breaks that came after the expression and the semicolon stay after the closing brace.
        var after = arrow.Expression.GetTrailingTrivia().AddRange(visited.SemicolonToken.LeadingTrivia).AddRange(visited.SemicolonToken.TrailingTrivia);
        return visited
            .WithExpressionBody(null)
            .WithSemicolonToken(default)
            .WithBody(SyntaxFactory.Block(statements).WithLeadingTrivia(arrow.ArrowToken.LeadingTrivia).WithTrailingTrivia(after));
    }

    static bool Wanted(StatementSyntax statement) => statement switch
    {
        BlockSyntax or EmptyStatementSyntax or LocalFunctionStatementSyntax or LabeledStatementSyntax => false,
        LocalDeclarationStatementSyntax declaration => !declaration.IsConst,
        _ => true,
    };

    /// <summary>Whether <paramref name="statement"/> is what an if, else, loop, using, lock or fixed runs, rather than a statement in a block.</summary>
    static bool Embedded(StatementSyntax statement) => statement.Parent switch
    {
        IfStatementSyntax parent => parent.Statement == statement,
        ElseClauseSyntax parent => parent.Statement == statement,
        WhileStatementSyntax parent => parent.Statement == statement,
        DoStatementSyntax parent => parent.Statement == statement,
        ForStatementSyntax parent => parent.Statement == statement,
        CommonForEachStatementSyntax parent => parent.Statement == statement,
        UsingStatementSyntax parent => parent.Statement == statement,
        LockStatementSyntax parent => parent.Statement == statement,
        FixedStatementSyntax parent => parent.Statement == statement,
        _ => false,
    };

    // ---------------------------------------------------------------- the hook

    StatementSyntax? Hook(StatementSyntax statement) => Hook(statement, statement);

    /// <summary>The hook for the statement (or expression) <paramref name="at"/>, as seen from <paramref name="scope"/>.</summary>
    StatementSyntax? Hook(SyntaxNode at, SyntaxNode scope)
    {
        if (InStaticFunction(at)) return null; // it can't see the variables around it
        var span = tree.GetMappedLineSpan(at.Span);
        if (span.Path is not { Length: > 0 } path || !span.IsValid) return null;
        var line = span.StartLinePosition.Line + 1;

        var member = at.FirstAncestorOrSelf<MemberDeclarationSyntax>();
        var owner = at.Ancestors().OfType<TypeDeclarationSyntax>().FirstOrDefault();
        var memberName = member switch
        {
            MethodDeclarationSyntax m => m.Identifier.ValueText,
            ConstructorDeclarationSyntax => ".ctor",
            PropertyDeclarationSyntax p => p.Identifier.ValueText,
            BasePropertyDeclarationSyntax => "property",
            _ => "member",
        };
        var id = points.Count;
        points.Add(new DebugPoint(id, path, line, owner is null ? memberName : $"{owner.Identifier.ValueText}.{memberName}"));

        var text = new StringBuilder();
        text.Append("if (global::Geewiz.DebugHook.On(").Append(id).Append(")) global::Geewiz.DebugHook.Hit(").Append(id).Append(", ");
        text.Append(HasThis(at, member) ? "this" : "null").Append(", new object?[] { ");
        var first = true;
        foreach (var name in Visible(at, scope))
        {
            if (!first) text.Append(", ");
            first = false;
            var identifier = SyntaxFacts.GetKeywordKind(name) != SyntaxKind.None || SyntaxFacts.GetContextualKeywordKind(name) != SyntaxKind.None ? "@" + name : name;
            text.Append('"').Append(name).Append("\", ").Append(identifier);
        }
        text.Append(" });");
        return SyntaxFactory.ParseStatement(text.ToString());
    }

    static bool InStaticFunction(SyntaxNode at) => at.Ancestors().Any(a =>
        a is LocalFunctionStatementSyntax local && local.Modifiers.Any(SyntaxKind.StaticKeyword)
        || a is AnonymousFunctionExpressionSyntax lambda && lambda.Modifiers.Any(SyntaxKind.StaticKeyword));

    /// <summary>Whether <c>this</c> can be written at <paramref name="at"/>: in an instance member, outside any static lambda or local function.</summary>
    static bool HasThis(SyntaxNode at, MemberDeclarationSyntax? member)
    {
        if (member is null or TypeDeclarationSyntax or EnumDeclarationSyntax or DelegateDeclarationSyntax) return false;
        if (member is FieldDeclarationSyntax or EventFieldDeclarationSyntax) return false; // a lambda in a field's initializer has no this
        if (member.Modifiers.Any(SyntaxKind.StaticKeyword)) return false;
        foreach (var ancestor in at.Ancestors().TakeWhile(a => a != member))
        {
            if (ancestor is LocalFunctionStatementSyntax local && local.Modifiers.Any(SyntaxKind.StaticKeyword)) return false;
            if (ancestor is AnonymousFunctionExpressionSyntax lambda && lambda.Modifiers.Any(SyntaxKind.StaticKeyword)) return false;
        }
        return true;
    }

    /// <summary>The locals and parameters in scope at <paramref name="at"/> that have a value there and can be handed over as objects.</summary>
    IEnumerable<string> Visible(SyntaxNode at, SyntaxNode scope)
    {
        var names = new List<string>();
        ISet<ISymbol>? assigned = null;
        if (scope is StatementSyntax statement)
        {
            try
            {
                var flow = model.AnalyzeDataFlow(statement);
                if (flow is { Succeeded: true }) assigned = new HashSet<ISymbol>(flow.DefinitelyAssignedOnEntry, SymbolEqualityComparer.Default);
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException) { /* odd place: parameters only */ }
        }

        // Locals: those the flow analysis says have a value here (and consts), still in scope at this point. Asking by name keeps this
        // quick: looking up everything visible would list every type and namespace too, for every statement.
        var locals = new List<ILocalSymbol>();
        if (assigned is not null)
        {
            foreach (var symbol in assigned)
                if (symbol is ILocalSymbol local) locals.Add(local);
            foreach (var constant in ConstantsBefore(at)) locals.Add(constant);
        }
        foreach (var local in locals.Distinct<ILocalSymbol>(SymbolEqualityComparer.Default).OrderBy(l => l.Locations.FirstOrDefault()?.SourceSpan.Start ?? 0))
        {
            if (local.IsRef || !Handable(local.Type) || local.Name.StartsWith('<') || local.Name == "_") continue;
            if (!local.Locations.Any(l => l.IsInSource && l.SourceSpan.End <= at.SpanStart)) continue;
            if (!InScope(local, at)) continue;
            names.Add(local.Name);
        }

        // Parameters of the functions around this point, innermost first (a lambda's, its method's).
        foreach (var function in at.Ancestors())
        {
            if (function is TypeDeclarationSyntax) break;
            var symbol = function switch
            {
                AnonymousFunctionExpressionSyntax lambda => model.GetSymbolInfo(lambda).Symbol as IMethodSymbol,
                LocalFunctionStatementSyntax or BaseMethodDeclarationSyntax or AccessorDeclarationSyntax => model.GetDeclaredSymbol(function) as IMethodSymbol,
                _ => null,
            };
            if (symbol is null) continue;
            foreach (var parameter in symbol.Parameters)
                if (parameter is { RefKind: RefKind.None, IsThis: false } && Handable(parameter.Type) && parameter.Name.Length > 0 && InScope(parameter, at))
                    names.Add(parameter.Name);
        }
        return names.Distinct();
    }

    /// <summary>Whether <paramref name="symbol"/> is what its name means at <paramref name="at"/> (not out of scope, nor hidden by another of the same name).</summary>
    bool InScope(ISymbol symbol, SyntaxNode at)
    {
        foreach (var found in model.LookupSymbols(at.SpanStart, name: symbol.Name))
            if (SymbolEqualityComparer.Default.Equals(found, symbol)) return true;
        return false;
    }

    /// <summary>Local consts declared before <paramref name="at"/> in the blocks around it (flow analysis doesn't list them: they're not variables).</summary>
    IEnumerable<ILocalSymbol> ConstantsBefore(SyntaxNode at)
    {
        foreach (var block in at.Ancestors().OfType<BlockSyntax>())
            foreach (var statement in block.Statements)
            {
                if (statement.SpanStart >= at.SpanStart) break;
                if (statement is LocalDeclarationStatementSyntax { IsConst: true } declaration)
                    foreach (var variable in declaration.Declaration.Variables)
                        if (model.GetDeclaredSymbol(variable) is ILocalSymbol constant) yield return constant;
            }
    }

    static bool Handable(ITypeSymbol type) =>
        type.TypeKind is not (TypeKind.Pointer or TypeKind.FunctionPointer or TypeKind.Error) && !type.IsRefLikeType && type.SpecialType != SpecialType.System_TypedReference;
}
