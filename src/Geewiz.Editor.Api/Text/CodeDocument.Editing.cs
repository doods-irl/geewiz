using System.Text.RegularExpressions;

namespace Geewiz.Editor.Text;

/// <summary>How <see cref="CodeDocument.FindMatches"/> compares text.</summary>
public readonly record struct FindOptions(bool MatchCase = false, bool WholeWord = false, bool Regex = false);

/// <summary>One match of a search: where it starts and ends (both on the same line).</summary>
public readonly record struct TextRange(TextPosition Start, TextPosition End);

/// <summary>Something the code editor's keys ask of the window the document is shown in (its tabs).</summary>
public enum CodeWindowRequest { None, NextTab, PreviousTab, CloseTab, ReopenTab }

// Line commands, bracket pairs, and find and replace (the parts of VS Code and Rider people reach for most).
public sealed partial class CodeDocument
{
    /// <summary>Searches stop after this many matches, so a one-letter query in a huge file stays quick.</summary>
    public const int MaxMatches = 10000;

    // ---------------------------------------------------------------- changed on disk while edited

    /// <summary>
    /// The file was changed by something else (git, another editor, a tool) while this document has unsaved edits. Saving would
    /// overwrite that change, so the editor asks: <see cref="TakeDiskVersion"/> or <see cref="KeepMine"/>.
    /// </summary>
    public bool ChangedOnDisk { get; private set; }

    /// <summary>The file's text on disk when <see cref="ChangedOnDisk"/> was noticed.</summary>
    public string? DiskText { get; private set; }

    void NoticeChangeUnderEdits()
    {
        var written = File.GetLastWriteTimeUtc(Path!);
        if (written == _diskWriteTime) return;
        string text;
        try { text = File.ReadAllText(Path!); }
        catch (IOException) { return; } // mid-write: next time
        _diskWriteTime = written;
        text = text.Replace("\r\n", "\n");
        if (text == _savedText) return; // touched, not changed
        ChangedOnDisk = true;
        DiskText = text;
    }

    /// <summary>Replaces the edits with the file as it is now on disk (one undo step, so the edits can be had back).</summary>
    public void TakeDiskVersion()
    {
        if (DiskText is not { } text) return;
        Checkpoint();
        var cursor = Cursor;
        var newline = _newline;
        SetText(text, resetHistory: false);
        _newline = newline;
        _savedText = Text;
        _dirtyVersion = -1;
        Cursor = Clamp(cursor);
        (ChangedOnDisk, DiskText) = (false, null);
    }

    /// <summary>Keeps the edits; the next save writes them over the file's new contents.</summary>
    public void KeepMine() => (ChangedOnDisk, DiskText) = (false, null);

    /// <summary>
    /// Set by the editor's keys for the window showing the document to act on (Ctrl+Tab, Ctrl+Shift+Tab, Cmd/Ctrl+W, Cmd/Ctrl+Shift+T):
    /// the editor has the keyboard, so the window can't see them itself. The window clears it.
    /// </summary>
    public CodeWindowRequest WindowRequest { get; set; }

    /// <summary>
    /// Selects the next error after the cursor (or the previous one before it), going round the end of the file: F8 and Shift+F8. False
    /// when there are none. <paramref name="errors"/> are where they are (any order).
    /// </summary>
    public bool SelectNextError(IReadOnlyList<LiveError> errors, bool forward = true)
    {
        if (errors.Count == 0) return false;
        var ordered = errors.OrderBy(e => e.Start).ToList();
        var from = HasSelection ? (forward ? Selection.Start : Selection.Start) : Cursor;
        var next = forward
            ? ordered.FirstOrDefault(e => e.Start > from) ?? ordered[0]
            : ordered.LastOrDefault(e => e.Start < from) ?? ordered[^1];
        var start = Clamp(next.Start);
        SetCursor(start);
        SetCursor(Clamp(start with { Column = start.Column + Math.Max(next.Length, 1) }), extendSelection: true);
        return true;
    }

    /// <summary>Set to give the keyboard to this document's editor the next time it's drawn (opening a file at a line does); the view clears it.</summary>
    public bool FocusRequested { get; set; }

    const string Openers = "([{\"'";
    const string Closers = ")]}\"'";

    // ---------------------------------------------------------------- line commands

    /// <summary>Copies the current or selected lines below themselves (Ctrl+Shift+D, Shift+Alt+Down) or above (Shift+Alt+Up); the cursor moves with the copy below.</summary>
    public void DuplicateLines(bool down = true)
    {
        Checkpoint();
        var (first, last) = SelectedLineRange();
        var copy = _lines.GetRange(first, last - first + 1);
        _lines.InsertRange(last + 1, copy);
        if (down) ShiftCursor(copy.Count);
        Changed();
    }

    /// <summary>Moves the current or selected lines up (-1) or down (+1) past their neighbour (Alt+Up / Alt+Down).</summary>
    public bool MoveLines(int direction)
    {
        var (first, last) = SelectedLineRange();
        if (direction < 0 ? first == 0 : last == _lines.Count - 1) return false;
        Checkpoint();
        if (direction < 0)
        {
            var above = _lines[first - 1];
            _lines.RemoveAt(first - 1);
            _lines.Insert(last, above);
            ShiftCursor(-1);
        }
        else
        {
            var below = _lines[last + 1];
            _lines.RemoveAt(last + 1);
            _lines.Insert(first, below);
            ShiftCursor(1);
        }
        Changed();
        return true;
    }

    /// <summary>Deletes the current or selected lines whole (Ctrl+Shift+K).</summary>
    public void DeleteLines()
    {
        Checkpoint();
        var (first, last) = SelectedLineRange();
        var column = Cursor.Column;
        _lines.RemoveRange(first, last - first + 1);
        if (_lines.Count == 0) _lines.Add("");
        Anchor = null;
        Cursor = Clamp(new TextPosition(Math.Min(first, _lines.Count - 1), column));
        Changed();
    }

    /// <summary>Starts a new, indented line below (Ctrl+Enter) or above (Ctrl+Shift+Enter) without splitting this one.</summary>
    public void InsertLine(bool above = false)
    {
        Checkpoint();
        var line = _lines[Cursor.Line];
        var indent = Indentation(line);
        if (!above && line.TrimEnd().EndsWith('{')) indent += new string(' ', IndentSize);
        var at = above ? Cursor.Line : Cursor.Line + 1;
        _lines.Insert(at, indent);
        Anchor = null;
        Cursor = new TextPosition(at, indent.Length);
        Changed();
    }

    /// <summary>
    /// Selects the current line whole, with its line break (Ctrl+L); again extends the selection by the next line.
    /// </summary>
    public void SelectLine()
    {
        var (first, last) = HasSelection ? SelectedLineRange() : (Cursor.Line, Cursor.Line - 1);
        var start = HasSelection ? new TextPosition(first, 0) : new TextPosition(Cursor.Line, 0);
        var endLine = HasSelection ? last + 1 : Cursor.Line;
        var end = endLine + 1 < _lines.Count ? new TextPosition(endLine + 1, 0) : new TextPosition(_lines.Count - 1, _lines[^1].Length);
        Anchor = start;
        Cursor = end;
        ScrollToCursorRequested = true;
    }

    /// <summary>Indents the current or selected lines one level, wherever the cursor is in them (Ctrl+]).</summary>
    public void IndentLines()
    {
        Checkpoint();
        ForSelectedLines(i => _lines[i] = _lines[i].Length > 0 ? new string(' ', IndentSize) + _lines[i] : _lines[i], IndentSize);
        Changed();
    }

    /// <summary>The current line with its line break: what Copy and Cut take when nothing is selected (as in VS Code).</summary>
    public string CurrentLineText() => _lines[Cursor.Line] + "\n";

    /// <summary>Cut with nothing selected: removes the current line whole (one undo step).</summary>
    public void CutLine() => DeleteLines();

    /// <summary>
    /// Pastes a whole line (copied or cut with nothing selected) above the current line instead of into the middle of it, as VS Code
    /// does, leaving the cursor where it was in its line.
    /// </summary>
    public void PasteLine(string line)
    {
        Checkpoint();
        var text = line.EndsWith('\n') ? line[..^1] : line;
        var pieces = text.Replace("\r\n", "\n").Split('\n');
        _lines.InsertRange(Cursor.Line, pieces);
        Anchor = null;
        Cursor = Cursor with { Line = Cursor.Line + pieces.Length };
        Changed();
    }

    void ShiftCursor(int lines)
    {
        Cursor = Clamp(Cursor with { Line = Cursor.Line + lines });
        if (Anchor is { } a) Anchor = Clamp(a with { Line = a.Line + lines });
    }

    // ---------------------------------------------------------------- bracket pairs

    /// <summary>
    /// Types one character the way a code editor does: an opening bracket or quote also types its partner (when
    /// what follows is space or a closer), or wraps the selection; typing a closer that is already next to the
    /// cursor steps over it. Other characters, and documents that aren't code, go through <see cref="Type"/>.
    /// </summary>
    public void TypeCharacter(char c)
    {
        if (MultiEdit(c.ToString())) return;
        if (Language is CodeLanguage.PlainText or CodeLanguage.Markdown) { Type(c.ToString()); return; }
        var line = _lines[Cursor.Line];
        var next = Cursor.Column < line.Length ? line[Cursor.Column] : '\0';
        var opener = Openers.IndexOf(c);
        var closer = Closers.IndexOf(c);

        // Step over a closer that's already there (typed by the pair).
        if (closer >= 0 && !HasSelection && next == c)
        {
            SetCursor(Cursor with { Column = Cursor.Column + 1 });
            return;
        }
        if (opener < 0) { Type(c.ToString()); return; }

        var close = Closers[opener];
        if (HasSelection && Selection.Start.Line == Selection.End.Line)
        {
            // Wrap the selection, keeping it selected.
            var (start, end) = Selection;
            Checkpoint();
            var text = _lines[start.Line];
            _lines[start.Line] = text[..start.Column] + c + text[start.Column..end.Column] + close + text[end.Column..];
            Anchor = start with { Column = start.Column + 1 };
            Cursor = end with { Column = end.Column + 1 };
            Changed();
            return;
        }

        var quote = c is '"' or '\'';
        var pairs = !HasSelection
            && (next == '\0' || char.IsWhiteSpace(next) || Closers.Contains(next) && next is not ('"' or '\'') || next is ';' or ',')
            // Not after a letter for quotes (an apostrophe in a comment, or a verbatim/interpolated prefix is fine: $" and @").
            && (!quote || !InWordBefore(line, Cursor.Column) || Cursor.Column > 0 && line[Cursor.Column - 1] is '$' or '@')
            && (!quote || !InsideString(line, Cursor.Column));
        if (!pairs) { Type(c.ToString()); return; }

        Checkpoint(typing: true);
        InsertRaw(c.ToString() + close);
        Cursor = Cursor with { Column = Cursor.Column - 1 };
        Changed();
    }

    static bool InWordBefore(string line, int column) => column > 0 && IsWordChar(line[column - 1]);

    /// <summary>Whether <paramref name="column"/> is inside a "..." or '...' literal on this line (escapes respected).</summary>
    static bool InsideString(string line, int column)
    {
        char open = '\0';
        for (var i = 0; i < column && i < line.Length; i++)
        {
            var ch = line[i];
            if (open == '\0')
            {
                if (ch == '/' && i + 1 < line.Length && line[i + 1] == '/') return false;
                if (ch is '"' or '\'') open = ch;
            }
            else if (ch == '\\') i++;
            else if (ch == open) open = '\0';
        }
        return open != '\0';
    }

    /// <summary>Backspace between an empty pair like "(|)" removes both halves.</summary>
    bool DeleteEmptyPair()
    {
        var line = _lines[Cursor.Line];
        var col = Cursor.Column;
        if (HasSelection || col == 0 || col >= line.Length) return false;
        var opener = Openers.IndexOf(line[col - 1]);
        if (opener < 0 || line[col] != Closers[opener]) return false;
        Checkpoint();
        _lines[Cursor.Line] = line.Remove(col - 1, 2);
        Cursor = Cursor with { Column = col - 1 };
        Changed();
        return true;
    }

    /// <summary>
    /// The bracket that pairs with the one just before or at <paramref name="position"/> (before wins, as in VS Code),
    /// and that bracket's own position; null when there is no bracket there or it has no partner. Brackets inside
    /// strings and // comments are ignored.
    /// </summary>
    public (TextPosition Bracket, TextPosition Partner)? MatchingBracket(TextPosition position)
    {
        position = Clamp(position);
        var line = _lines[position.Line];
        foreach (var column in new[] { position.Column - 1, position.Column })
        {
            if (column < 0 || column >= line.Length || InCommentOrString(line, column)) continue;
            var ch = line[column];
            int open = "([{".IndexOf(ch), close = ")]}".IndexOf(ch);
            if (open < 0 && close < 0) continue;
            var at = new TextPosition(position.Line, column);
            var partner = open >= 0 ? Scan(at, ch, ")]}"[open], 1) : Scan(at, ch, "([{"[close], -1);
            return partner is { } p ? (at, p) : null;
        }
        return null;
    }

    TextPosition? Scan(TextPosition from, char self, char partner, int step)
    {
        var depth = 0;
        var budget = 200_000; // characters; a runaway search on a huge file gives up
        for (var l = from.Line; l >= 0 && l < _lines.Count; l += step)
        {
            var text = _lines[l];
            var c = l == from.Line ? from.Column : step > 0 ? 0 : text.Length - 1;
            for (; c >= 0 && c < text.Length; c += step)
            {
                if (--budget < 0) return null;
                var ch = text[c];
                if (ch != self && ch != partner) continue;
                if (InCommentOrString(text, c)) continue;
                if (ch == self) depth++;
                else if (--depth == 0) return new TextPosition(l, c);
            }
        }
        return null;
    }

    static bool InCommentOrString(string line, int column)
    {
        char open = '\0';
        for (var i = 0; i < column && i < line.Length; i++)
        {
            var ch = line[i];
            if (open == '\0')
            {
                if (ch == '/' && i + 1 < line.Length && line[i + 1] == '/') return true;
                if (ch is '"' or '\'') open = ch;
            }
            else if (ch == '\\') i++;
            else if (ch == open) open = '\0';
        }
        return open != '\0';
    }

    // ---------------------------------------------------------------- find and replace

    /// <summary>
    /// Every match of <paramref name="query"/> in the document, in order (at most <see cref="MaxMatches"/>).
    /// Matches never span lines. An invalid regular expression finds nothing.
    /// </summary>
    public List<TextRange> FindMatches(string query, FindOptions options = default)
    {
        var found = new List<TextRange>();
        if (string.IsNullOrEmpty(query) || Pattern(query, options) is not { } pattern) return found;
        for (var l = 0; l < _lines.Count && found.Count < MaxMatches; l++)
        {
            var line = _lines[l];
            if (line.Length == 0 && !options.Regex) continue;
            for (var m = pattern.Match(line); m.Success && found.Count < MaxMatches; m = m.NextMatch())
            {
                if (m.Length == 0) { if (m.Index >= line.Length) break; continue; }
                found.Add(new TextRange(new TextPosition(l, m.Index), new TextPosition(l, m.Index + m.Length)));
            }
        }
        return found;
    }

    static readonly Dictionary<(string, FindOptions), Regex?> Patterns = [];

    static Regex? Pattern(string query, FindOptions options)
    {
        lock (Patterns)
        {
            if (Patterns.TryGetValue((query, options), out var cached)) return cached;
            if (Patterns.Count > 64) Patterns.Clear();
            var source = options.Regex ? query : Regex.Escape(query);
            if (options.WholeWord) source = $@"(?<![\w]){source}(?![\w])";
            Regex? pattern;
            try
            {
                pattern = new Regex(source, (options.MatchCase ? RegexOptions.None : RegexOptions.IgnoreCase) | RegexOptions.CultureInvariant,
                    TimeSpan.FromMilliseconds(200));
            }
            catch (ArgumentException) { pattern = null; }
            Patterns[(query, options)] = pattern;
            return pattern;
        }
    }

    /// <summary>Whether <paramref name="query"/> is a usable pattern (always true unless it is a broken regular expression).</summary>
    public static bool IsValidQuery(string query, FindOptions options) => !options.Regex || Pattern(query, options) is not null;

    /// <summary>
    /// Selects the next match after the cursor (or the previous one before the selection), wrapping around the
    /// document. Returns false when nothing matches.
    /// </summary>
    public bool SelectNextMatch(string query, FindOptions options = default, bool forward = true)
    {
        var matches = FindMatches(query, options);
        if (matches.Count == 0) return false;
        var (start, end) = Selection;
        var match = forward
            ? matches.FirstOrDefault(m => m.Start >= end && !(m.Start == start && m.End == end && HasSelection), matches[0])
            : matches.LastOrDefault(m => m.End <= start && !(m.Start == start && m.End == end), matches[^1]);
        if (forward && HasSelection && match.Start == start && match.End == end) match = matches[(matches.IndexOf(match) + 1) % matches.Count];
        SetCursor(match.Start);
        SetCursor(match.End, extendSelection: true);
        return true;
    }

    /// <summary>
    /// Replaces the selected match (if the selection is one) and selects the next. Returns false when nothing matches.
    /// For regular expressions, $1 and friends in <paramref name="replacement"/> name groups.
    /// </summary>
    public bool ReplaceNext(string query, string replacement, FindOptions options = default)
    {
        var (start, end) = Selection;
        if (HasSelection && start.Line == end.Line && FindMatches(query, options).Contains(new TextRange(start, end)))
        {
            var text = Expand(GetText(start, end), query, replacement, options);
            Checkpoint();
            var line = _lines[start.Line];
            _lines[start.Line] = line[..start.Column] + text + line[end.Column..];
            Anchor = null;
            Cursor = start with { Column = start.Column + text.Length };
            Changed();
        }
        return SelectNextMatch(query, options);
    }

    /// <summary>Replaces every match as one undo step. Returns how many it replaced.</summary>
    public int ReplaceAll(string query, string replacement, FindOptions options = default)
    {
        var matches = FindMatches(query, options);
        if (matches.Count == 0) return 0;
        Checkpoint();
        // Right to left within each line, so earlier columns stay valid.
        for (var i = matches.Count - 1; i >= 0; i--)
        {
            var (s, e) = (matches[i].Start, matches[i].End);
            var line = _lines[s.Line];
            _lines[s.Line] = line[..s.Column] + Expand(line[s.Column..e.Column], query, replacement, options) + line[e.Column..];
        }
        Anchor = null;
        Cursor = Clamp(Cursor);
        Changed();
        return matches.Count;
    }

    static string Expand(string matched, string query, string replacement, FindOptions options)
    {
        if (!options.Regex || Pattern(query, options) is not { } pattern) return replacement;
        return pattern.Match(matched) is { Success: true } m ? m.Result(replacement) : replacement;
    }

    /// <summary>The word at the cursor, or the selection if it's on one line: what Ctrl+F starts searching for.</summary>
    public string SearchSeed()
    {
        if (HasSelection) return Selection.Start.Line == Selection.End.Line ? SelectedText : "";
        var line = _lines[Cursor.Line];
        int start = Cursor.Column, end = Cursor.Column;
        while (start > 0 && IsWordChar(line[start - 1])) start--;
        while (end < line.Length && IsWordChar(line[end])) end++;
        return line[start..end];
    }
}
