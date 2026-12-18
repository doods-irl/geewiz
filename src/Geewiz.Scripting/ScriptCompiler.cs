using System.Collections.Immutable;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;
using Microsoft.CodeAnalysis.Text;

namespace Geewiz.Scripting;

public enum ScriptSeverity { Error, Warning }

/// <param name="File">Absolute path, or null for problems not tied to a file.</param>
/// <param name="Line">1-based.</param>
/// <param name="Column">1-based.</param>
public sealed record ScriptDiagnostic(ScriptSeverity Severity, string Id, string Message, string? File, int Line, int Column)
{
    public override string ToString() =>
        File is null
            ? $"{Severity.ToString().ToLowerInvariant()} {Id}: {Message}"
            : $"{Path.GetFileName(File)}({Line},{Column}): {Severity.ToString().ToLowerInvariant()} {Id}: {Message}";
}

public enum ScriptKind
{
    /// <summary>Editor scripts (Assets/Editor): see the editor API; classes as normal C#.</summary>
    Editor,
    /// <summary>Game scripts: see only Geewiz.Runtime; files without a class become Script components.</summary>
    Game,
}

/// <summary>Image and Pdb are set only when Success is true. Layouts are game scripts' Inspector designs; DebugPoints are the statements the debugger can stop at (a debug build).</summary>
public sealed record CompileResult(
    bool Success, byte[]? Image, byte[]? Pdb, IReadOnlyList<ScriptDiagnostic> Diagnostics, TimeSpan Duration,
    IReadOnlyList<LayoutSource>? Layouts = null, IReadOnlyList<DebugPoint>? DebugPoints = null)
{
    public int ErrorCount => Diagnostics.Count(d => d.Severity == ScriptSeverity.Error);

    /// <summary>True when the build was loaded from the compile cache (the scripts hadn't changed), not compiled.</summary>
    public bool FromCache { get; init; }
}

/// <summary>
/// Compiles C# source files into an in-memory assembly with Roslyn. Scripts can use the .NET runtime
/// libraries plus the assemblies passed to the constructor (the editor API), and nothing else from the
/// editor process, so they depend on the same public surface as extension DLLs.
/// </summary>
/// <remarks>Thread-safe: compiles may run on background threads, concurrently.</remarks>
public sealed class ScriptCompiler
{
    /// <summary>The usings every editor script gets without writing them, like an SDK project's implicit usings.</summary>
    public static readonly string[] GlobalUsings =
    [
        "System", "System.Collections.Generic", "System.IO", "System.Linq", "System.Numerics",
        "System.Threading.Tasks", "Geewiz", "Geewiz.Core", "Geewiz.Editor",
    ];

    /// <summary>Game scripts' implicit usings: the runtime and the everyday .NET namespaces, nothing from the editor.</summary>
    public static readonly string[] GameGlobalUsings =
    [
        "System", "System.Collections.Generic", "System.Linq", "System.Numerics", "Geewiz",
    ];

    readonly ScriptKind _kind;

    /// <summary>
    /// Game scripts only: a call is added before each statement so the editor's debugger can stop there (see <see cref="ScriptInstrumenter"/>).
    /// Off for built games and for anything else that compiles scripts.
    /// </summary>
    public bool Debuggable { get; init; }

    /// <summary>Names of the assemblies handed in, so a using for a namespace is only added when its assembly is there.</summary>
    readonly HashSet<string?> _sees;

    internal static readonly CSharpParseOptions ParseOptions = new(
        LanguageVersion.Latest, DocumentationMode.None, preprocessorSymbols: ["DEBUG", "GEEWIZ_EDITOR"]);

    /// <summary>Like <see cref="ParseOptions"/>, but reading the comments too, so scripts' own documentation shows in the editor.</summary>
    internal static readonly CSharpParseOptions AnalysisParseOptions = ParseOptions.WithDocumentationMode(DocumentationMode.Parse);

    /// <summary>
    /// Game scripts: no nullable annotations to learn, and no "never assigned / never used" warnings for
    /// fields, since the Inspector and scene files set them.
    /// </summary>
    static CSharpCompilationOptions GameCompilationOptions => field ??= CompilationOptions // after CompilationOptions is set
        // Annotations: "Entity? target" is fine in a game script, without null warnings everywhere.
        .WithNullableContextOptions(NullableContextOptions.Annotations)
        .WithSpecificDiagnosticOptions(CompilationOptions.SpecificDiagnosticOptions
            .SetItem("CS0169", ReportDiagnostic.Suppress)
            .SetItem("CS0414", ReportDiagnostic.Suppress)
            .SetItem("CS0649", ReportDiagnostic.Suppress)
            .SetItem("CS4014", ReportDiagnostic.Suppress)); // slot.Run(...) inside a routine starts it without waiting, on purpose

    static readonly CSharpCompilationOptions CompilationOptions = new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
        .WithNullableContextOptions(NullableContextOptions.Enable)
        .WithOptimizationLevel(OptimizationLevel.Debug)
        .WithConcurrentBuild(true)
        // Binding redirects between runtime assembly versions; irrelevant when loading in-process.
        .WithSpecificDiagnosticOptions(new Dictionary<string, ReportDiagnostic>
        {
            ["CS1701"] = ReportDiagnostic.Suppress,
            ["CS1702"] = ReportDiagnostic.Suppress,
        });

    static readonly EmitOptions EmitOptions = new(debugInformationFormat: DebugInformationFormat.PortablePdb);

    readonly Lazy<ImmutableArray<MetadataReference>> _references;
    readonly string[] _apiPaths;
    readonly Lazy<ImmutableArray<MetadataReference>> _analysisReferences;

    /// <param name="apiAssemblyPaths">Engine assemblies scripts may use, e.g. Geewiz.Runtime.dll (and Geewiz.Editor.Api.dll for editor scripts).</param>
    public ScriptCompiler(IEnumerable<string> apiAssemblyPaths, ScriptKind kind = ScriptKind.Editor)
    {
        _kind = kind;
        var apiPaths = _apiPaths = apiAssemblyPaths.ToArray();
        _sees = apiPaths.Select(Path.GetFileNameWithoutExtension).ToHashSet(StringComparer.OrdinalIgnoreCase);
        _references = new Lazy<ImmutableArray<MetadataReference>>(() => BuildReferences(apiPaths));
        _analysisReferences = new Lazy<ImmutableArray<MetadataReference>>(() => BuildAnalysisReferences(apiPaths));
    }

    /// <summary>
    /// Reads <paramref name="files"/> (the way <see cref="Compile"/> would) for the code editor's questions: completion, signatures, hover.
    /// Nothing is emitted, and errors in the code are expected. Unreadable files are skipped.
    /// </summary>
    public ScriptAnalysis Analyze(IEnumerable<string> files, CancellationToken cancellation = default)
    {
        var sources = new List<(string Path, ScriptAnalysis.Source Source)>();
        foreach (var file in files)
        {
            if (_kind == ScriptKind.Game && file.EndsWith(GameScriptSource.LayoutExtension, StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                sources.Add(ScriptAnalysis.Parse(_kind, file, ReadShared(file)));
            }
            catch (IOException)
            {
                // Gone or locked: the rest still analyses.
            }
        }
        var usings = CSharpSyntaxTree.ParseText(GlobalUsingsSource(), AnalysisParseOptions, "<global usings>", Encoding.UTF8, cancellation);
        var compilation = CSharpCompilation.Create("Analysis", [usings], _analysisReferences.Value, _kind == ScriptKind.Game ? GameCompilationOptions : CompilationOptions);
        return ScriptAnalysis.Create(compilation, sources, _kind);
    }

    /// <summary>
    /// Compiles <paramref name="files"/>, or with <paramref name="cacheFolder"/>, loads the build kept there if nothing that goes into it
    /// has changed (and keeps a successful new one). Unreadable files are reported as errors, not thrown.
    /// </summary>
    public CompileResult Compile(string assemblyName, IReadOnlyList<string> files, CancellationToken cancellation = default, string? cacheFolder = null)
    {
        if (cacheFolder is null) return Compile(assemblyName, files, cancellation);
        var stopwatch = Stopwatch.StartNew();
        var key = CompileCache.Key(assemblyName, _kind, Debuggable, GlobalUsingsSource(), files, _apiPaths);
        if (key is not null && CompileCache.Load(cacheFolder, assemblyName, key) is { } cached) return cached with { Duration = stopwatch.Elapsed };
        var result = Compile(assemblyName, files, cancellation);
        if (key is not null) CompileCache.Save(cacheFolder, assemblyName, key, result);
        return result;
    }

    /// <summary>Compiles <paramref name="files"/>. Unreadable files are reported as errors, not thrown.</summary>
    public CompileResult Compile(string assemblyName, IReadOnlyList<string> files, CancellationToken cancellation)
    {
        var stopwatch = Stopwatch.StartNew();
        var diagnostics = new List<ScriptDiagnostic>();

        var trees = new List<SyntaxTree> { CSharpSyntaxTree.ParseText(GlobalUsingsSource(), ParseOptions, "<global usings>", Encoding.UTF8, cancellation) };
        var layouts = new List<LayoutSource>();
        var classFreeNames = new Dictionary<string, string>(StringComparer.Ordinal); // script name → its file
        foreach (var file in files)
        {
            try
            {
                if (_kind == ScriptKind.Game && file.EndsWith(GameScriptSource.LayoutExtension, StringComparison.OrdinalIgnoreCase))
                {
                    layouts.Add(new LayoutSource(null, file, ReadShared(file), 1)); // templates: not C#
                    continue;
                }
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                var text = SourceText.From(stream, Encoding.UTF8, canBeEmbedded: true);
                if (_kind == ScriptKind.Game)
                {
                    var prepared = GameScriptSource.Prepare(file, text.ToString());
                    if (prepared.ClassFree)
                    {
                        // Class-free scripts are named after their files, so two with one name would merge into a mess of errors.
                        var name = Path.GetFileNameWithoutExtension(file);
                        if (classFreeNames.TryGetValue(name, out var other))
                        {
                            diagnostics.Add(new ScriptDiagnostic(ScriptSeverity.Error, "GW0004",
                                $"Another script is also called {name} ({other}). Scripts are named after their files, so rename one.", file, 1, 1));
                            continue;
                        }
                        classFreeNames[name] = file;
                    }
                    if (prepared.Layout is { } layout) layouts.Add(layout);
                    if (prepared.Error is { } error) diagnostics.Add(new ScriptDiagnostic(ScriptSeverity.Error, "GW0003", error, file, 1, 1));
                    text = SourceText.From(prepared.Code, Encoding.UTF8);
                }
                trees.Add(CSharpSyntaxTree.ParseText(text, ParseOptions, file, cancellation));
            }
            catch (IOException e)
            {
                diagnostics.Add(new ScriptDiagnostic(ScriptSeverity.Error, "GW0001", $"Couldn't read the file: {e.Message}", file, 1, 1));
            }
        }

        var compilation = CSharpCompilation.Create(assemblyName, trees, _references.Value, _kind == ScriptKind.Game ? GameCompilationOptions : CompilationOptions);

        var debugPoints = new List<DebugPoint>();
        if (Debuggable && _kind == ScriptKind.Game && diagnostics.All(d => d.Severity != ScriptSeverity.Error))
        {
            // The debug build is tried first; if the compiler finds something wrong with it (its call placed badly) or the scripts have
            // real errors, the plain build is compiled instead, which reports the errors as they are.
            try
            {
                var debug = ScriptInstrumenter.Apply(compilation, ["<global usings>"], debugPoints);
                using var debugImage = new MemoryStream();
                using var debugPdb = new MemoryStream();
                var debugEmit = debug.Emit(debugImage, debugPdb, options: EmitOptions, cancellationToken: cancellation);
                if (debugEmit.Success)
                {
                    diagnostics.AddRange(debugEmit.Diagnostics
                        .Where(d => d.Severity == DiagnosticSeverity.Warning && d.Id != "CS0162") // the calls make code after a return "unreachable"
                        .Select(d => Convert(d)).OrderBy(d => d.File, StringComparer.Ordinal).ThenBy(d => d.Line));
                    return new CompileResult(true, debugImage.ToArray(), debugPdb.ToArray(), diagnostics, stopwatch.Elapsed, layouts, debugPoints);
                }
            }
            catch (Exception e) when (e is InvalidOperationException or ArgumentException or NullReferenceException)
            {
                Core.Log.Warning($"Script debugging is unavailable: couldn't prepare the scripts ({e.Message}).");
            }
            debugPoints.Clear();
        }

        using var image = new MemoryStream();
        using var pdb = new MemoryStream();
        var emit = compilation.Emit(image, pdb, options: EmitOptions, cancellationToken: cancellation);

        diagnostics.AddRange(emit.Diagnostics
            .Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning)
            .Select(d => Convert(d, compilation))
            .OrderBy(d => d.Severity)
            .ThenBy(d => d.File, StringComparer.Ordinal)
            .ThenBy(d => d.Line));

        var success = emit.Success && diagnostics.All(d => d.Severity != ScriptSeverity.Error);
        return new CompileResult(success, success ? image.ToArray() : null, success ? pdb.ToArray() : null, diagnostics, stopwatch.Elapsed, layouts);
    }

    static string ReadShared(string file)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    string GlobalUsingsSource() =>
        string.Concat((_kind == ScriptKind.Game ? GameGlobalUsings : _sees.Contains("Geewiz.Editor.Builtins") ? [.. GlobalUsings, "Geewiz.Editor.Builtins"] : GlobalUsings).Select(u => $"global using {u};\n"));

    static ScriptDiagnostic Convert(Diagnostic d, Compilation? compilation = null)
    {
        var span = d.Location.GetMappedLineSpan();
        var hasFile = d.Location.IsInSource && span.Path is { Length: > 0 } path && path != "<global usings>";
        // The compiler's words, then plain help for the common mistakes (ScriptHints).
        var hint = compilation is not null && d.Severity == DiagnosticSeverity.Error ? ScriptHints.For(d, compilation) : null;
        return new ScriptDiagnostic(
            d.Severity == DiagnosticSeverity.Error ? ScriptSeverity.Error : ScriptSeverity.Warning,
            d.Id,
            hint is null ? d.GetMessage() : $"{d.GetMessage()} {hint}",
            hasFile ? span.Path : null,
            span.StartLinePosition.Line + 1,
            span.StartLinePosition.Character + 1);
    }

    /// <summary>
    /// What the code editor looks things up in: the framework's reference assemblies when the SDK has them (their XML comments
    /// sit next to them, which the runtime's own assemblies don't have), else the runtime's; plus the engine's, with their comments.
    /// </summary>
    static ImmutableArray<MetadataReference> BuildAnalysisReferences(string[] apiPaths)
    {
        var framework = FindReferencePack() is { } pack
            ? Directory.EnumerateFiles(pack, "*.dll")
            : BuildReferences([]).OfType<PortableExecutableReference>().Select(r => r.FilePath!);
        return [.. framework.Concat(apiPaths).Distinct().Select(p =>
        {
            var xml = Path.ChangeExtension(p, ".xml");
            return (MetadataReference)MetadataReference.CreateFromFile(p, documentation: File.Exists(xml) ? new XmlDocFile(xml) : null);
        })];
    }

    /// <summary>The newest "ref/net*" folder of the SDK's Microsoft.NETCore.App.Ref pack for this runtime, or null without an SDK.</summary>
    static string? FindReferencePack()
    {
        // .../dotnet/shared/Microsoft.NETCore.App/10.0.0/ → .../dotnet/packs/Microsoft.NETCore.App.Ref/
        var runtime = new DirectoryInfo(RuntimeEnvironment.GetRuntimeDirectory().TrimEnd(Path.DirectorySeparatorChar));
        var root = runtime.Parent?.Parent?.Parent;
        var packs = root is null ? null : Path.Combine(root.FullName, "packs", "Microsoft.NETCore.App.Ref");
        if (packs is null || !Directory.Exists(packs)) return null;
        return Directory.EnumerateDirectories(packs)
            .Where(v => System.Version.TryParse(Path.GetFileName(v).Split('-')[0], out var version) && version.Major == Environment.Version.Major)
            .OrderByDescending(v => System.Version.Parse(Path.GetFileName(v).Split('-')[0]))
            .SelectMany(v => Directory.Exists(Path.Combine(v, "ref")) ? Directory.EnumerateDirectories(Path.Combine(v, "ref")) : [])
            .FirstOrDefault(d => File.Exists(Path.Combine(d, "System.Runtime.dll")));
    }

    /// <summary>
    /// The shared .NET framework (the assemblies next to System.Private.CoreLib) plus the editor API.
    /// App-local assemblies (Roslyn, ImGui, Silk.NET, the editor host) are deliberately left out.
    /// </summary>
    static ImmutableArray<MetadataReference> BuildReferences(string[] apiPaths)
    {
        var frameworkDir = Path.GetFullPath(RuntimeEnvironment.GetRuntimeDirectory());
        var trusted = ((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);

        var framework = trusted.Where(p =>
            p.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(Path.GetFullPath(Path.GetDirectoryName(p)!) + Path.DirectorySeparatorChar, frameworkDir, StringComparison.Ordinal));

        return [.. framework.Concat(apiPaths).Distinct().Select(p => (MetadataReference)MetadataReference.CreateFromFile(p))];
    }
}
