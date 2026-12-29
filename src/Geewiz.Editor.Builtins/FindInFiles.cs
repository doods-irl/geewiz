using System.Diagnostics;
using Geewiz.Core;
using Geewiz.Editor.Text;

namespace Geewiz.Editor.Builtins;

/// <summary>
/// Searching every text file of a project at once: what the Find in Files panel runs (on a worker thread).
/// Files open in the editor are searched as they are on screen, unsaved edits included.
/// </summary>
public static class ProjectSearch
{
    /// <summary>One match: the file, its 1-based line and column, the match's length, and the line it's on (trimmed).</summary>
    public sealed record Hit(string File, int Line, int Column, int Length, string Preview, int PreviewStart);

    public sealed record FileHits(string File, IReadOnlyList<Hit> Hits);

    public sealed record Result(IReadOnlyList<FileHits> Files, int Total, int FilesSearched, bool Truncated, TimeSpan Took)
    {
        public static readonly Result Empty = new([], 0, 0, false, TimeSpan.Zero);
    }

    /// <summary>Searching stops after this many matches.</summary>
    public const int MaxHits = 5000;

    /// <summary>Files bigger than this are skipped (they're not something you'd edit by hand).</summary>
    public const long MaxFileBytes = 4 << 20;

    /// <summary>File types searched when the "files to include" box is empty.</summary>
    public static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".cs", ".layout", ".json", ".scene", ".prefab", ".asset", ".mat", ".material", ".shader", ".glsl", ".vert", ".frag", ".comp",
        ".txt", ".md", ".xml", ".csproj", ".yaml", ".yml", ".ini", ".cfg", ".csv", ".dialogue", ".universe", ".shadergraph", ".graph", ".anim", ".controller",
        ".timeline", ".input", ".loc", ".html", ".css", ".js", ".lua",
    };

    static readonly string[] SkippedFolders = ["Library", "bin", "obj", "Builds", "Temp", ".git", ".vs", ".idea", "node_modules"];

    /// <summary>
    /// The files to search under <paramref name="root"/>: text files (by extension, or matching
    /// <paramref name="include"/>: comma-separated patterns like "*.cs, Assets/Scripts/*"), outside build and
    /// version-control folders, without .meta files, in path order.
    /// </summary>
    public static List<string> Files(string root, string include = "")
    {
        var patterns = include.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var found = new List<string>();
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            var folder = pending.Pop();
            try
            {
                foreach (var sub in Directory.EnumerateDirectories(folder))
                {
                    var name = Path.GetFileName(sub);
                    if (name.StartsWith('.') || SkippedFolders.Contains(name, StringComparer.OrdinalIgnoreCase)) continue;
                    pending.Push(sub);
                }
                foreach (var file in Directory.EnumerateFiles(folder))
                {
                    if (AssetDatabase.IsMeta(file)) continue;
                    var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
                    if (patterns.Length == 0 ? TextExtensions.Contains(Path.GetExtension(file)) : patterns.Any(p => Glob(relative, p)))
                        found.Add(file);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        found.Sort(StringComparer.OrdinalIgnoreCase);
        return found;
    }

    /// <summary>
    /// Whether a project-relative path matches a pattern: "*" is any run of characters except "/", "**" any run
    /// at all, "?" one character. A pattern without "/" is matched against the file name alone ("*.cs").
    /// </summary>
    public static bool Glob(string relativePath, string pattern)
    {
        var subject = pattern.Contains('/') ? relativePath : relativePath[(relativePath.LastIndexOf('/') + 1)..];
        return Match(subject.AsSpan(), pattern.AsSpan());

        static bool Match(ReadOnlySpan<char> s, ReadOnlySpan<char> p)
        {
            while (p.Length > 0)
            {
                if (p[0] == '*')
                {
                    var any = p.Length > 1 && p[1] == '*';
                    var rest = p[(any ? 2 : 1)..];
                    if (any && rest.Length > 0 && rest[0] == '/') rest = rest[1..]; // "**/" also matches no folder
                    for (var i = 0; i <= s.Length; i++)
                    {
                        if (Match(s[i..], rest)) return true;
                        if (i < s.Length && !any && s[i] == '/') return false;
                    }
                    return false;
                }
                if (s.Length == 0) return false;
                if (p[0] != '?' && char.ToLowerInvariant(p[0]) != char.ToLowerInvariant(s[0])) return false;
                if (p[0] == '?' && s[0] == '/') return false;
                s = s[1..];
                p = p[1..];
            }
            return s.Length == 0;
        }
    }

    /// <summary>
    /// Searches <paramref name="files"/> for <paramref name="query"/>. <paramref name="openText"/> gives the
    /// text of files open with unsaved edits (by full path), which is searched instead of what's on disk.
    /// </summary>
    public static Result Run(string root, IReadOnlyList<string> files, string query, FindOptions options,
        IReadOnlyDictionary<string, string>? openText = null, CancellationToken cancel = default)
    {
        if (query.Length == 0 || !CodeDocument.IsValidQuery(query, options)) return Result.Empty;
        var clock = Stopwatch.StartNew();
        var results = new List<FileHits>();
        var total = 0;
        var searched = 0;
        foreach (var file in files)
        {
            if (cancel.IsCancellationRequested || total >= MaxHits) break;
            string text;
            if (openText is not null && openText.TryGetValue(file, out var open)) text = open;
            else
            {
                try
                {
                    var info = new FileInfo(file);
                    if (!info.Exists || info.Length > MaxFileBytes) continue;
                    text = File.ReadAllText(file);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
                if (text.Contains('\0')) continue; // binary
            }
            searched++;
            // A quick test before splitting into lines: most files don't contain a plain query at all.
            if (!options.Regex && !text.Contains(query, options.MatchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase)) continue;
            var document = new CodeDocument(text);
            var matches = document.FindMatches(query, options);
            if (matches.Count == 0) continue;
            var hits = new List<Hit>(Math.Min(matches.Count, MaxHits - total));
            foreach (var m in matches)
            {
                if (total >= MaxHits) break;
                var line = document.Lines[m.Start.Line];
                var (preview, start) = Preview(line, m.Start.Column);
                hits.Add(new Hit(file, m.Start.Line + 1, m.Start.Column + 1, m.End.Column - m.Start.Column, preview, start));
                total++;
            }
            results.Add(new FileHits(file, hits));
        }
        return new Result(results, total, searched, total >= MaxHits, clock.Elapsed);
    }

    /// <summary>The line with its indentation removed and long lines cut down around the match; and where the match starts in it.</summary>
    static (string Text, int Start) Preview(string line, int column)
    {
        var indent = line.Length - line.TrimStart().Length;
        var from = Math.Min(indent, column);
        if (column - from > 60) from = column - 40;
        var text = line[from..];
        var start = column - from;
        if (text.Length > 160) text = text[..160] + "…";
        if (from > indent) { text = "…" + text; start++; }
        return (text, start);
    }

    /// <summary>
    /// Replaces every match in <paramref name="files"/> in the files' open documents (opening those that aren't),
    /// one undo step per file, without saving. Returns the documents it changed and how many replacements it made.
    /// </summary>
    public static (List<CodeDocument> Changed, int Count) ReplaceAll(IEnumerable<string> files, string query, string replacement, FindOptions options)
    {
        var changed = new List<CodeDocument>();
        var count = 0;
        foreach (var file in files)
        {
            if (CodeDocuments.Get(file) is not { } document) continue;
            var n = document.ReplaceAll(query, replacement, options);
            if (n == 0) continue;
            count += n;
            changed.Add(document);
        }
        return (changed, count);
    }
}

/// <summary>
/// Find in Files (Cmd/Ctrl+Shift+F): every match of a search across the project's text files, grouped by file.
/// Click a line to open it in the Code window with the match selected. Replace all changes the open documents
/// without saving, so you can look before you Save All.
/// </summary>
[Panel("Find in Files", Id = "geewiz.findInFiles", Zone = DockZone.Floating, Menu = "Edit/Find in Files", MenuOrder = 60, Shortcut = "Cmd+Shift+F", Width = 680, Height = 520)]
public sealed class FindInFilesPanel : EditorPanel
{
    [Persist] string _query = "";
    [Persist] string _include = "";
    [Persist] string _replacement = "";
    [Persist] bool _matchCase, _wholeWord, _regex, _showReplace;

    string _searchedFor = "\u0001";
    long _due;
    CancellationTokenSource? _cancel;
    Task<ProjectSearch.Result>? _running;
    ProjectSearch.Result _result = ProjectSearch.Result.Empty;
    string _note = "";
    List<CodeDocument> _replaced = [];
    readonly HashSet<string> _collapsed = new(StringComparer.Ordinal);

    FindOptions Options => new(_matchCase, _wholeWord, _regex);
    string Key => $"{_query}\u0002{_include}\u0002{_matchCase}{_wholeWord}{_regex}";

    protected override void OnOpen() => Focus = true;

    bool Focus { get; set; }

    protected override void OnGui(Gui gui)
    {
        if (Editor.Project.Root is not { } root)
        {
            gui.Text("Open a project to search it.", TextTone.Muted);
            return;
        }

        if (Focus) { gui.FocusNext(); Focus = false; }
        var options = Options;
        var invalid = !CodeDocument.IsValidQuery(_query, options);
        gui.NextItemWidth(MathF.Max(120, gui.AvailableWidth - 300));
        gui.SearchField("##find", ref _query, "Search the project", 512);
        gui.SameLine();
        ToggleButton(gui, "Aa", "Match case", ref _matchCase);
        gui.SameLine();
        ToggleButton(gui, "W", "Whole word", ref _wholeWord);
        gui.SameLine();
        ToggleButton(gui, ".*", "Regular expression", ref _regex);
        gui.SameLine();
        ToggleButton(gui, "Replace", "Show the replace field", ref _showReplace);

        if (_showReplace)
        {
            gui.NextItemWidth(MathF.Max(120, gui.AvailableWidth - 150));
            gui.SearchField("##replace", ref _replacement, _regex ? "Replace ($1 for groups)" : "Replace", 512);
            gui.SameLine();
            using (gui.Disabled(_result.Total == 0 || _running is not null))
                if (gui.Button("Replace all")) ReplaceAll();
            gui.Tooltip("Replace every match below in the files' documents, without saving; each file can be undone in the Code window");
        }
        gui.NextItemWidth(MathF.Max(120, gui.AvailableWidth - 150));
        gui.SearchField("##include", ref _include, "Files to include, e.g. *.cs, Assets/Scripts/**", 256);
        gui.Tooltip("Comma-separated patterns: * is any part of a name, ** any folders, ? one character. Empty searches every text file.");

        // Search as you type, a moment after the last key.
        if (Key != _searchedFor)
        {
            if (_due == 0) _due = Environment.TickCount64 + 220;
            if (Environment.TickCount64 >= _due) Start(root);
        }
        Collect();

        if (_replaced.Count > 0)
        {
            var unsaved = _replaced.Where(d => d.IsDirty).ToList();
            if (unsaved.Count > 0)
            {
                gui.Text($"{_note} {unsaved.Count} file{(unsaved.Count == 1 ? " has" : "s have")} unsaved changes.", TextTone.Warning);
                gui.SameLine();
                if (gui.Button("Save all")) { foreach (var d in unsaved) CodeDocuments.Save(d); _replaced.Clear(); Rerun(); }
            }
            else _replaced.Clear();
        }

        if (invalid) gui.Text("That isn't a valid regular expression.", TextTone.Error);
        else if (_query.Length == 0) gui.Text("Type to search every script, layout, scene and text file in the project.", TextTone.Muted);
        else if ((_running is not null || Key != _searchedFor) && _result.Total == 0) gui.Text("Searching…", TextTone.Muted);
        else
        {
            var summary = _result.Total == 0 ? $"No results in {_result.FilesSearched} files."
                : $"{_result.Total}{(_result.Truncated ? "+" : "")} result{(_result.Total == 1 ? "" : "s")} in {_result.Files.Count} file{(_result.Files.Count == 1 ? "" : "s")}";
            gui.Text(summary + (_running is not null ? "  (searching…)" : $"  ·  {_result.Took.TotalMilliseconds:0} ms"), TextTone.Muted);
            if (_result.Files.Count > 1)
            {
                gui.SameLine();
                if (gui.Button(_collapsed.Count > 0 ? "Expand all" : "Collapse all"))
                {
                    if (_collapsed.Count > 0) _collapsed.Clear();
                    else foreach (var f in _result.Files) _collapsed.Add(f.File);
                }
            }
        }
        if (_note.Length > 0 && _replaced.Count == 0) gui.Text(_note, TextTone.Muted);

        using var scroll = gui.ScrollArea("##results");
        foreach (var file in _result.Files)
            DrawFile(gui, root, file);
    }

    static void ToggleButton(Gui gui, string label, string tip, ref bool on)
    {
        gui.Toggle(label, ref on);
        gui.Tooltip(tip);
    }

    void DrawFile(Gui gui, string root, ProjectSearch.FileHits file)
    {
        var relative = Path.GetRelativePath(root, file.File).Replace('\\', '/');
        var open = !_collapsed.Contains(file.File);
        gui.SetNextOpen(open);
        var nowOpen = gui.TreeNode($"{relative}  ({file.Hits.Count})##{file.File}", defaultOpen: true);
        if (nowOpen != open) { if (nowOpen) _collapsed.Remove(file.File); else _collapsed.Add(file.File); }
        if (!nowOpen) return;
        var n = 0;
        // One row per line; a line with several matches says how many, and opens at the first.
        for (var i = 0; i < file.Hits.Count;)
        {
            var hit = file.Hits[i];
            var same = 1;
            while (i + same < file.Hits.Count && file.Hits[i + same].Line == hit.Line) same++;
            i += same;
            using var id = gui.Id(n++);
            if (gui.Selectable($"{hit.Line,5}:  {hit.Preview}{(same > 1 ? $"   ×{same}" : "")}", false)) Reveal(hit);
            if (gui.ItemHovered) gui.Tooltip($"{relative}:{hit.Line}:{hit.Column}");
        }
        gui.TreePop();
    }

    void Reveal(ProjectSearch.Hit hit)
    {
        CodePanel.Open(Editor, hit.File, hit.Line, hit.Column);
        if (CodeDocuments.Get(hit.File) is { } document)
        {
            var start = new TextPosition(hit.Line - 1, hit.Column - 1);
            document.SetCursor(start);
            document.SetCursor(start with { Column = start.Column + hit.Length }, extendSelection: true);
        }
    }

    void Start(string root)
    {
        _due = 0;
        _searchedFor = Key;
        _cancel?.Cancel();
        if (_query.Length == 0 || !CodeDocument.IsValidQuery(_query, Options))
        {
            _running = null;
            _result = ProjectSearch.Result.Empty;
            return;
        }
        var cancel = _cancel = new CancellationTokenSource();
        // Unsaved edits are read here, on the editor's thread; the files themselves on a worker.
        var open = CodeDocuments.All.Where(d => d.IsDirty && d.Path is not null).ToDictionary(d => Path.GetFullPath(d.Path!), d => d.Text);
        var (query, include, options) = (_query, _include, Options);
        _running = Task.Run(() => ProjectSearch.Run(root, ProjectSearch.Files(root, include), query, options, open, cancel.Token), cancel.Token);
    }

    void Collect()
    {
        if (_running is not { IsCompleted: true } done) return;
        _running = null;
        if (done.IsCompletedSuccessfully) _result = done.Result;
        else if (done.IsFaulted) Log.Warning($"Find in Files: {done.Exception?.GetBaseException().Message}");
    }

    void Rerun() => _searchedFor = "\u0001";

    void ReplaceAll()
    {
        var files = _result.Files.Select(f => f.File).ToList();
        var (changed, count) = ProjectSearch.ReplaceAll(files, _query, _replacement, Options);
        _replaced = changed;
        _note = $"Replaced {count} in {changed.Count} file{(changed.Count == 1 ? "" : "s")}.";
        Log.Info($"Find in Files: {_note}");
        Rerun();
    }
}
