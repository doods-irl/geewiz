using Geewiz.Editor.Text;
using Geewiz.Scripting;

namespace Geewiz.Editor.Host.Scripting;

/// <summary>
/// The code editor's suggestions for the project's C# scripts: each file is understood in the context of the group
/// (unit) of scripts it compiles with, so a game script sees the other game scripts and an editor script the editor API.
/// Reads the other files from disk; the file being edited comes from the editor as it is right now.
/// </summary>
sealed class ScriptCodeIntelligence(ScriptHost host) : ICodeIntelligence
{
    sealed record Entry(ScriptAnalysis Analysis, DateTime? Compiled, int Files);

    readonly object _gate = new();
    readonly Dictionary<ScriptUnit, Entry> _groups = [];
    (string Path, string Text, ScriptAnalysis Analysis)? _last;
    string? _root;
    string? _warmedRoot;

    public bool Handles(string path)
    {
        if (host.ProjectRoot is not { } root || !path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) || host.FindUnit(path) is null) return false;
        if (_warmedRoot != root)
        {
            _warmedRoot = root;
            // The first answer loads the whole framework's metadata (a second or two): get that out of the way while the file is being read.
            _ = Task.Run(() => Warm(path));
        }
        return true;
    }

    void Warm(string path)
    {
        try
        {
            if (File.Exists(path) && AnalysisFor(path, File.ReadAllText(path)) is { } analysis) analysis.Warm(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    ScriptAnalysis? AnalysisFor(string path, string text)
    {
        lock (_gate)
        {
            path = Path.GetFullPath(path);
            if (_root != host.ProjectRoot)
            {
                _groups.Clear();
                _last = null;
                _root = host.ProjectRoot;
            }
            if (host.FindUnit(path) is not { } unit) return null;

            var files = unit.Files;
            if (!_groups.TryGetValue(unit, out var entry) || entry.Compiled != unit.LastCompiled || entry.Files != files.Count)
            {
                _last = null;
                _groups[unit] = entry = new Entry(host.CompilerFor(unit.Kind).Analyze(files), unit.LastCompiled, files.Count);
            }
            if (_last is { } last && last.Path == path && last.Text == text) return last.Analysis;

            var analysis = entry.Analysis.WithText(path, text);
            _last = (path, text, analysis);
            return analysis;
        }
    }

    public DateTime? LastCompilation(string path) => host.FindUnit(path)?.LastCompiled;

    public IReadOnlyList<LiveError> Errors(string path, string text) =>
        AnalysisFor(path, text)?.Errors(path) ?? [];

    public RenamePlan Rename(string path, string text, TextPosition position, string name) =>
        AnalysisFor(path, text)?.Rename(path, position, name) ?? new("File outside the project scripts.", []);

    public CodeLocation? Definition(string path, string text, TextPosition position) =>
        AnalysisFor(path, text)?.Definition(path, position.Line, position.Column);

    public CompletionList? Complete(string path, string text, TextPosition position) =>
        AnalysisFor(path, text)?.Complete(path, position.Line, position.Column);

    public SignatureHelp? Signature(string path, string text, TextPosition position) =>
        AnalysisFor(path, text)?.Signature(path, position.Line, position.Column);

    public QuickInfo? Hover(string path, string text, TextPosition position) =>
        AnalysisFor(path, text)?.Hover(path, position.Line, position.Column);
}
