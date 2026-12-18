using System.Text;

namespace Geewiz.Editor.Text;

/// <summary>A position in a document: zero-based line and column (in characters, a tab counts as one).</summary>
public readonly record struct TextPosition(int Line, int Column) : IComparable<TextPosition>
{
    public int CompareTo(TextPosition other) => Line != other.Line ? Line.CompareTo(other.Line) : Column.CompareTo(other.Column);
    public static bool operator <(TextPosition a, TextPosition b) => a.CompareTo(b) < 0;
    public static bool operator >(TextPosition a, TextPosition b) => a.CompareTo(b) > 0;
    public static bool operator <=(TextPosition a, TextPosition b) => a.CompareTo(b) <= 0;
    public static bool operator >=(TextPosition a, TextPosition b) => a.CompareTo(b) >= 0;
}

public enum CursorMove { Left, Right, Up, Down, WordLeft, WordRight, LineStart, LineEnd, DocumentStart, DocumentEnd, PageUp, PageDown }

/// <summary>
/// An editable text file: lines, a cursor with an optional selection, its own undo history, and loading and
/// saving that keeps the file's line endings. Editing operations follow VS Code's defaults
/// (4-space indentation, auto-indent on Enter, Cmd/Ctrl+/ line comments).
/// </summary>
public sealed partial class CodeDocument
{
    public const int IndentSize = 4;
    const int MaxUndo = 500;

    /// <summary>
    /// A state to go back (or forward) to. The newest on a stack keeps its whole text; when another goes on top of it, it keeps only how it
    /// differs from that one (where, what it had there, how long the other's text there is), so 500 steps of a big file cost what was
    /// changed, not 500 copies of the file.
    /// </summary>
    sealed class Snapshot(string text, TextPosition cursor, TextPosition? anchor)
    {
        string? _full = text;
        int _start, _length;
        string _removed = "";
        public TextPosition Cursor { get; } = cursor;
        public TextPosition? Anchor { get; } = anchor;

        /// <summary>Its text, given the text of the state next to it on the stack (the one it was made smaller against).</summary>
        public string TextFrom(string next) => _full ?? string.Concat(next.AsSpan(0, _start), _removed, next.AsSpan(_start + _length));

        /// <summary>Keeps only how this differs from <paramref name="next"/>: the common start and end are dropped.</summary>
        public void Shrink(string next)
        {
            if (_full is not { } full) return;
            var most = Math.Min(full.Length, next.Length);
            var start = full.AsSpan(0, most).CommonPrefixLength(next.AsSpan(0, most));
            var end = 0;
            while (end < most - start && full[^(end + 1)] == next[^(end + 1)]) end++;
            (_start, _removed, _length, _full) = (start, full[start..^end], next.Length - start - end, null);
        }
    }

    /// <summary>Puts the current state on a stack (made smaller: the one under it keeps only its differences from it).</summary>
    void Push(List<Snapshot> stack)
    {
        var text = Text;
        if (stack.Count > 0) stack[^1].Shrink(text);
        stack.Add(new Snapshot(text, Cursor, Anchor));
    }

    /// <summary>Takes the top state off a stack (its text worked out from the current one).</summary>
    Snapshot Pop(List<Snapshot> stack, out string text)
    {
        var top = stack[^1];
        stack.RemoveAt(stack.Count - 1);
        text = top.TextFrom(Text);
        return top;
    }

    readonly List<string> _lines = [""];
    readonly List<Snapshot> _undo = [];
    readonly List<Snapshot> _redo = [];
    string _savedText = "";
    string _newline = "\n";
    bool _mergeTyping;
    DateTime _lastTyping;
    DateTime _diskWriteTime;

    public CodeDocument(string text = "", string? path = null)
    {
        Path = path;
        Language = path is null ? CodeLanguage.PlainText : CodeLanguages.FromPath(path);
        SetText(text, resetHistory: true);
        _savedText = Text;
        _dirtyVersion = -1;
    }

    /// <summary>Opens a file. Throws if it can't be read.</summary>
    public static CodeDocument Load(string path)
    {
        var document = new CodeDocument(File.ReadAllText(path), path);
        document._diskWriteTime = File.GetLastWriteTimeUtc(path);
        return document;
    }

    public string? Path { get; private set; }
    public CodeLanguage Language { get; set; }
    public IReadOnlyList<string> Lines => _lines;
    public int LineCount => _lines.Count;

    /// <summary>Changes on every edit (renderers use it to know when to re-highlight).</summary>
    public int Version { get; private set; }
    public IReadOnlyList<LiveError> Errors { get; set; } = [];
    public CodeFolds Folds { get; } = new();
    public bool RenameRequested { get; set; }
    public bool DefinitionRequested { get; set; }

    public TextPosition Cursor { get; private set; }

    /// <summary>The other end of the selection, or null when nothing is selected.</summary>
    public TextPosition? Anchor { get; private set; }

    /// <summary>Set when the cursor moved and the view should scroll to show it; the view clears it.</summary>
    public bool ScrollToCursorRequested { get; set; }

    /// <summary>The whole text, lines joined with "\n". Built once per <see cref="Version"/>, so reading it every frame is cheap.</summary>
    public string Text
    {
        get
        {
            if (_textVersion != Version || _text is null)
            {
                _text = string.Join("\n", _lines);
                _textVersion = Version;
            }
            return _text;
        }
    }

    /// <summary>Whether the text differs from what was last loaded or saved (undoing back to it counts as clean).</summary>
    public bool IsDirty
    {
        get
        {
            if (_dirtyVersion != Version)
            {
                _dirty = Text != _savedText;
                _dirtyVersion = Version;
            }
            return _dirty;
        }
    }

    string? _text;
    int _textVersion = -1, _dirtyVersion = -1;
    bool _dirty;
    public bool HasSelection => Anchor is { } a && a != Cursor;
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    /// <summary>"LF" or "CRLF": what the file uses, and what Save writes.</summary>
    public string LineEndings => _newline == "\r\n" ? "CRLF" : "LF";

    public (TextPosition Start, TextPosition End) Selection
    {
        get
        {
            var anchor = Anchor ?? Cursor;
            return anchor < Cursor ? (anchor, Cursor) : (Cursor, anchor);
        }
    }

    public string SelectedText => HasSelection ? GetText(Selection.Start, Selection.End) : "";

    // ---------------------------------------------------------------- files

    /// <summary>Writes the file (atomically) with its original line endings. Returns false if it failed.</summary>
    public bool Save(out string? error)
    {
        error = null;
        if (Path is null)
        {
            error = "The document has no file.";
            return false;
        }
        try
        {
            var temp = Path + ".tmp";
            File.WriteAllText(temp, string.Join(_newline, _lines), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(temp, Path, overwrite: true);
            _savedText = Text;
            _dirtyVersion = -1;
            _diskWriteTime = File.GetLastWriteTimeUtc(Path);
            KeepMine(); // saved over whatever changed on disk
            Version++;
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            error = e.Message;
            return false;
        }
    }

    /// <summary>
    /// If the file changed on disk and this document has no unsaved edits, reloads it (keeping the cursor
    /// where it can). Returns true when it reloaded.
    /// </summary>
    public bool ReloadIfChangedOnDisk()
    {
        if (Path is null || !File.Exists(Path)) return false;
        if (IsDirty)
        {
            NoticeChangeUnderEdits();
            return false;
        }
        var written = File.GetLastWriteTimeUtc(Path);
        if (written == _diskWriteTime) return false;
        _diskWriteTime = written;

        string text;
        try { text = File.ReadAllText(Path); }
        catch (IOException) { return false; } // mid-write; try again later

        if (text.Replace("\r\n", "\n") == Text) return false;
        var cursor = Cursor;
        SetText(text, resetHistory: true);
        _savedText = Text;
        _dirtyVersion = -1;
        Cursor = Clamp(cursor);
        return true;
    }

    /// <summary>Discards unsaved edits by re-reading the file (this can itself be undone).</summary>
    public bool Revert()
    {
        if (Path is null || !File.Exists(Path)) return false;
        string text;
        try { text = File.ReadAllText(Path); }
        catch (IOException) { return false; }
        Checkpoint();
        var cursor = Cursor;
        SetText(text, resetHistory: false);
        _savedText = Text;
        _dirtyVersion = -1;
        _diskWriteTime = File.GetLastWriteTimeUtc(Path);
        Cursor = Clamp(cursor);
        return true;
    }

    void SetText(string text, bool resetHistory)
    {
        _extra.Clear();
        _newline = text.Contains("\r\n") ? "\r\n" : "\n";
        _lines.Clear();
        _lines.AddRange(text.Replace("\r\n", "\n").Split('\n'));
        Cursor = Clamp(Cursor);
        Anchor = null;
        if (resetHistory)
        {
            _undo.Clear();
            _redo.Clear();
        }
        Version++;
    }

    // ---------------------------------------------------------------- reading

    public string GetText(TextPosition start, TextPosition end)
    {
        if (start.Line == end.Line) return _lines[start.Line][start.Column..end.Column];
        var builder = new StringBuilder(_lines[start.Line][start.Column..]);
        for (var line = start.Line + 1; line < end.Line; line++) builder.Append('\n').Append(_lines[line]);
        return builder.Append('\n').Append(_lines[end.Line][..end.Column]).ToString();
    }

    public TextPosition Clamp(TextPosition p)
    {
        var line = Math.Clamp(p.Line, 0, _lines.Count - 1);
        return new TextPosition(line, Math.Clamp(p.Column, 0, _lines[line].Length));
    }

    static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';

    // ---------------------------------------------------------------- cursor

    public void SetCursor(TextPosition position, bool extendSelection = false)
    {
        _extra.Clear();
        if (extendSelection) Anchor ??= Cursor;
        else Anchor = null;
        Cursor = Clamp(position);
        ScrollToCursorRequested = true;
        _mergeTyping = false;
    }

    public void SelectAll()
    {
        _extra.Clear();
        Anchor = new TextPosition(0, 0);
        Cursor = new TextPosition(_lines.Count - 1, _lines[^1].Length);
    }

    /// <summary>Selects the word (or run of other non-space characters) at <paramref name="position"/>.</summary>
    public void SelectWord(TextPosition position)
    {
        _extra.Clear();
        position = Clamp(position);
        var line = _lines[position.Line];
        if (line.Length == 0) { SetCursor(position); return; }
        var at = Math.Min(position.Column, line.Length - 1);
        Func<char, bool> same = IsWordChar(line[at]) ? IsWordChar : char.IsWhiteSpace(line[at]) ? char.IsWhiteSpace : c => !IsWordChar(c) && !char.IsWhiteSpace(c);
        int start = at, end = at;
        while (start > 0 && same(line[start - 1])) start--;
        while (end < line.Length && same(line[end])) end++;
        Anchor = new TextPosition(position.Line, start);
        Cursor = new TextPosition(position.Line, end);
    }

    public void Move(CursorMove move, bool extendSelection, int pageLines = 20)
    {
        // Without shift, Left/Right just collapse an existing selection to that side (like VS Code).
        if (!extendSelection && HasSelection && move is CursorMove.Left or CursorMove.Right)
        {
            SetCursor(move == CursorMove.Left ? Selection.Start : Selection.End);
            return;
        }

        var c = Cursor;
        var line = _lines[c.Line];
        var target = move switch
        {
            CursorMove.Left => c.Column > 0 ? c with { Column = c.Column - 1 } : c.Line > 0 ? new TextPosition(c.Line - 1, _lines[c.Line - 1].Length) : c,
            CursorMove.Right => c.Column < line.Length ? c with { Column = c.Column + 1 } : c.Line < _lines.Count - 1 ? new TextPosition(c.Line + 1, 0) : c,
            CursorMove.Up => c.Line > 0 ? new TextPosition(c.Line - 1, c.Column) : new TextPosition(0, 0),
            CursorMove.Down => c.Line < _lines.Count - 1 ? new TextPosition(c.Line + 1, c.Column) : c with { Column = line.Length },
            CursorMove.WordLeft => WordLeft(c),
            CursorMove.WordRight => WordRight(c),
            // Home goes to the first non-space character, or to column 0 if already there.
            CursorMove.LineStart => c with { Column = c.Column == Indentation(line).Length ? 0 : Indentation(line).Length },
            CursorMove.LineEnd => c with { Column = line.Length },
            CursorMove.DocumentStart => new TextPosition(0, 0),
            CursorMove.DocumentEnd => new TextPosition(_lines.Count - 1, _lines[^1].Length),
            CursorMove.PageUp => new TextPosition(Math.Max(0, c.Line - pageLines), c.Column),
            CursorMove.PageDown => new TextPosition(Math.Min(_lines.Count - 1, c.Line + pageLines), c.Column),
            _ => c,
        };
        SetCursor(target, extendSelection);
    }

    TextPosition WordLeft(TextPosition c)
    {
        if (c.Column == 0) return c.Line > 0 ? new TextPosition(c.Line - 1, _lines[c.Line - 1].Length) : c;
        var line = _lines[c.Line];
        var i = c.Column;
        while (i > 0 && char.IsWhiteSpace(line[i - 1])) i--;
        // A word, or a run of punctuation, counts as one step (like VS Code).
        var word = i > 0 && IsWordChar(line[i - 1]);
        while (i > 0 && !char.IsWhiteSpace(line[i - 1]) && IsWordChar(line[i - 1]) == word) i--;
        return c with { Column = i };
    }

    TextPosition WordRight(TextPosition c)
    {
        var line = _lines[c.Line];
        if (c.Column == line.Length) return c.Line < _lines.Count - 1 ? new TextPosition(c.Line + 1, 0) : c;
        var i = c.Column;
        while (i < line.Length && char.IsWhiteSpace(line[i])) i++;
        var word = i < line.Length && IsWordChar(line[i]);
        while (i < line.Length && !char.IsWhiteSpace(line[i]) && IsWordChar(line[i]) == word) i++;
        return c with { Column = i };
    }

    // ---------------------------------------------------------------- editing

    void Checkpoint(bool typing = false)
    {
        // Consecutive typing within a moment merges into one undo step, like VS Code.
        var now = DateTime.UtcNow;
        if (typing && _mergeTyping && now - _lastTyping < TimeSpan.FromSeconds(1.5) && _undo.Count > 0)
        {
            _lastTyping = now;
            return;
        }
        Push(_undo);
        if (_undo.Count > MaxUndo) _undo.RemoveAt(0);
        _redo.Clear();
        _mergeTyping = typing;
        _lastTyping = now;
    }

    void Changed()
    {
        _extra.Clear();
        Version++;
        ScrollToCursorRequested = true;
    }

    /// <summary>Removes the selection's text (if any) and returns where the cursor ends up.</summary>
    TextPosition DeleteSelectionRaw()
    {
        if (!HasSelection)
        {
            Anchor = null;
            return Cursor;
        }
        var (start, end) = Selection;
        _lines[start.Line] = _lines[start.Line][..start.Column] + _lines[end.Line][end.Column..];
        _lines.RemoveRange(start.Line + 1, end.Line - start.Line);
        Anchor = null;
        Cursor = start;
        return start;
    }

    void InsertRaw(string text)
    {
        var at = DeleteSelectionRaw();
        var pieces = text.Replace("\r\n", "\n").Split('\n');
        var line = _lines[at.Line];
        var before = line[..at.Column];
        var after = line[at.Column..];
        if (pieces.Length == 1)
        {
            _lines[at.Line] = before + pieces[0] + after;
            Cursor = at with { Column = at.Column + pieces[0].Length };
            return;
        }
        _lines[at.Line] = before + pieces[0];
        for (var i = 1; i < pieces.Length - 1; i++) _lines.Insert(at.Line + i, pieces[i]);
        _lines.Insert(at.Line + pieces.Length - 1, pieces[^1] + after);
        Cursor = new TextPosition(at.Line + pieces.Length - 1, pieces[^1].Length);
    }

    /// <summary>Inserts text at the cursor, replacing the selection. Typing a '}' on a blank line out-dents it.</summary>
    public void Type(string text)
    {
        if (MultiEdit(text)) return;
        if (text.Length == 0) return;
        Checkpoint(typing: text.Length == 1 && !HasSelection);
        if (text == "}" && !HasSelection && _lines[Cursor.Line].Trim().Length == 0 && Cursor.Column == _lines[Cursor.Line].Length && Cursor.Column >= IndentSize)
        {
            _lines[Cursor.Line] = _lines[Cursor.Line][..^IndentSize];
            Cursor = Cursor with { Column = Cursor.Column - IndentSize };
        }
        InsertRaw(text);
        Changed();
    }

    /// <summary>Pastes text (one undo step).</summary>
    public void Paste(string text)
    {
        if (MultiEdit(text)) return;
        Checkpoint();
        InsertRaw(text);
        Changed();
    }

    /// <summary>Enter: new line keeping the current indentation, one level deeper after an opening brace.</summary>
    public void NewLine()
    {
        if (MultiEdit("\n")) return;
        Checkpoint();
        var line = _lines[Cursor.Line];
        var indent = Indentation(line);
        var beforeCursor = line[..Math.Min(Cursor.Column, line.Length)].TrimEnd();
        var afterCursor = line[Math.Min(Cursor.Column, line.Length)..].TrimStart();
        var opens = beforeCursor.EndsWith('{') || beforeCursor.EndsWith('[') || beforeCursor.EndsWith('(');
        if (opens && !HasSelection && (afterCursor.StartsWith('}') || afterCursor.StartsWith(']') || afterCursor.StartsWith(')')))
        {
            // Between a pair of brackets: put the closing one on its own line below.
            InsertRaw("\n" + indent + new string(' ', IndentSize) + "\n" + indent);
            Cursor = new TextPosition(Cursor.Line - 1, indent.Length + IndentSize);
        }
        else
        {
            InsertRaw("\n" + indent + (opens ? new string(' ', IndentSize) : ""));
        }
        Changed();
    }

    public void Backspace(bool word = false)
    {
        if (MultiEdit("",-1)) return;
        if (!word && DeleteEmptyPair()) return;
        if (!HasSelection)
        {
            if (Cursor == new TextPosition(0, 0)) return;
            var line = _lines[Cursor.Line];
            Anchor = Cursor;
            // In leading spaces, delete back to the previous indentation stop.
            if (!word && Cursor.Column > 0 && line[..Cursor.Column].All(c => c == ' '))
                Cursor = Cursor with { Column = (Cursor.Column - 1) / IndentSize * IndentSize };
            else
                Cursor = word ? WordLeft(Cursor) : Cursor.Column > 0 ? Cursor with { Column = Cursor.Column - 1 } : new TextPosition(Cursor.Line - 1, _lines[Cursor.Line - 1].Length);
        }
        Checkpoint();
        DeleteSelectionRaw();
        Changed();
    }

    public void Delete(bool word = false)
    {
        if (MultiEdit("",1)) return;
        if (!HasSelection)
        {
            var end = word ? WordRight(Cursor) : Cursor.Column < _lines[Cursor.Line].Length ? Cursor with { Column = Cursor.Column + 1 }
                : Cursor.Line < _lines.Count - 1 ? new TextPosition(Cursor.Line + 1, 0) : Cursor;
            if (end == Cursor) return;
            Anchor = end;
        }
        Checkpoint();
        DeleteSelectionRaw();
        Changed();
    }

    /// <summary>Tab: indents the selected lines, or inserts spaces up to the next tab stop.</summary>
    public void Indent()
    {
        Checkpoint();
        if (HasSelection && Selection.Start.Line != Selection.End.Line)
        {
            ForSelectedLines(i => _lines[i] = _lines[i].Length > 0 ? new string(' ', IndentSize) + _lines[i] : _lines[i], IndentSize);
        }
        else
        {
            var spaces = IndentSize - Cursor.Column % IndentSize;
            InsertRaw(new string(' ', spaces));
        }
        Changed();
    }

    /// <summary>Shift+Tab: removes one level of indentation from the current or selected lines.</summary>
    public void Outdent()
    {
        Checkpoint();
        ForSelectedLines(i =>
        {
            var remove = Math.Min(IndentSize, Indentation(_lines[i]).Length);
            _lines[i] = _lines[i][remove..];
        }, -IndentSize);
        Changed();
    }

    /// <summary>Cmd/Ctrl+/: comments the current or selected lines out, or back in if they all are.</summary>
    public void ToggleLineComment()
    {
        if (CodeLanguages.LineComment(Language) is not { } marker) return;
        Checkpoint();
        var (first, last) = SelectedLineRange();
        var lines = Enumerable.Range(first, last - first + 1).Where(i => _lines[i].Trim().Length > 0).ToList();
        if (lines.Count == 0) return;

        var allCommented = lines.All(i => _lines[i].TrimStart().StartsWith(marker, StringComparison.Ordinal));
        var column = lines.Min(i => Indentation(_lines[i]).Length);
        foreach (var i in lines)
        {
            var line = _lines[i];
            if (allCommented)
            {
                var at = line.IndexOf(marker, StringComparison.Ordinal);
                var length = marker.Length + (line.Length > at + marker.Length && line[at + marker.Length] == ' ' ? 1 : 0);
                _lines[i] = line.Remove(at, length);
            }
            else
            {
                _lines[i] = line.Insert(column, marker + " ");
            }
        }
        Cursor = Clamp(Cursor);
        if (Anchor is { } a) Anchor = Clamp(a);
        Changed();
    }

    (int First, int Last) SelectedLineRange()
    {
        if (!HasSelection) return (Cursor.Line, Cursor.Line);
        var (start, end) = Selection;
        // A selection ending at column 0 doesn't include that line (like VS Code).
        return (start.Line, end.Column == 0 && end.Line > start.Line ? end.Line - 1 : end.Line);
    }

    void ForSelectedLines(Action<int> change, int columnShift)
    {
        var (first, last) = SelectedLineRange();
        for (var i = first; i <= last; i++) change(i);
        Cursor = Clamp(Cursor with { Column = Math.Max(0, Cursor.Column + columnShift) });
        if (Anchor is { } a) Anchor = Clamp(a with { Column = Math.Max(0, a.Column + columnShift) });
    }

    public static string Indentation(string line) => line[..(line.Length - line.TrimStart(' ', '\t').Length)];

    // ---------------------------------------------------------------- undo

    public void Undo()
    {
        if (_undo.Count == 0) return;
        var back = Pop(_undo, out var text);
        Push(_redo);
        Restore(back, text);
    }

    public void Redo()
    {
        if (_redo.Count == 0) return;
        var forward = Pop(_redo, out var text);
        Push(_undo);
        Restore(forward, text);
    }

    void Restore(Snapshot snapshot, string text)
    {
        var newline = _newline;
        SetText(text, resetHistory: false);
        _newline = newline;
        Cursor = Clamp(snapshot.Cursor);
        Anchor = snapshot.Anchor is { } a ? Clamp(a) : null;
        _mergeTyping = false;
        ScrollToCursorRequested = true;
    }

    /// <summary>Puts the cursor at a (1-based, as in compiler messages) line and column, and scrolls there.</summary>
    public void GoTo(int line, int column = 1) => SetCursor(new TextPosition(line - 1, column - 1));
}
