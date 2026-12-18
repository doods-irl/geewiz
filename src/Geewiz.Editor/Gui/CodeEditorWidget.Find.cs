using System.Numerics;
using Geewiz.Editor.Text;
using ImGuiNET;

namespace Geewiz.Editor.Host;

// The find / replace / go-to-line strip above the text, and the highlights it and the cursor ask for:
// every match of the search, every other copy of the selected word, and the partner of the bracket at the cursor.
sealed partial class CodeEditorWidget
{
    static readonly Vector4 MatchColor = new(0.92f, 0.62f, 0.25f, 0.30f);
    static readonly Vector4 OccurrenceColor = new(0.55f, 0.55f, 0.60f, 0.28f);
    static readonly Vector4 BracketColor = new(0.70f, 0.70f, 0.70f, 0.55f);
    static readonly Vector4 BarBackground = Rgb(0x252526);
    static readonly Vector4 ToggleOn = Rgb(0x2D6AA0);

    enum BarMode { Closed, Find, Replace, GoToLine, Symbols }

    const int SymbolRows = 12;
    string _symbolQuery = "";
    int _symbolIndex;
    IReadOnlyList<OutlineSymbol> _symbols = [];
    int _symbolsVersion = -1;
    List<OutlineSymbol> _shownSymbols = [];

    BarMode _bar;
    bool _focusBar, _focusText;
    string _query = "", _replacement = "", _goTo = "";
    FindOptions _options;
    string _barNote = "";

    // Matches of the search (or of the selected word), cached per document version.
    List<TextRange> _matches = [];
    (int Version, string Query, FindOptions Options) _matchKey = (-1, "", default);
    List<TextRange> _occurrences = [];
    (int Version, string Word) _occurrenceKey = (-1, "");
    ((TextPosition, TextPosition)? Pair, int Version, TextPosition Cursor) _bracket = (null, -1, default);

    /// <summary>Height of the strip (0 when it's closed).</summary>
    float BarHeight => _bar switch
    {
        BarMode.Closed => 0,
        BarMode.Replace => ImGui.GetFrameHeightWithSpacing() * 2 + 6,
        BarMode.Symbols => ImGui.GetFrameHeightWithSpacing() + Math.Max(1, Math.Min(SymbolRows, _shownSymbols.Count)) * ImGui.GetTextLineHeightWithSpacing() + 10,
        _ => ImGui.GetFrameHeightWithSpacing() + 6,
    };

    void OpenBar(CodeDocument document, BarMode mode)
    {
        if (mode is BarMode.Find or BarMode.Replace)
        {
            var seed = document.SearchSeed();
            if (seed.Length > 0) _query = seed;
        }
        if (mode == BarMode.GoToLine) _goTo = "";
        if (mode == BarMode.Symbols)
        {
            _symbolQuery = "";
            _symbolIndex = 0;
            if (_symbolsVersion != document.Version) (_symbols, _symbolsVersion) = (CodeOutline.Of(document.Language, document.Text), document.Version);
            _shownSymbols = [.. _symbols];
        }
        _bar = mode;
        _focusBar = true;
        _barNote = "";
    }

    void CloseBar()
    {
        _bar = BarMode.Closed;
        _focusText = true;
    }

    static readonly Vector4 WarningBackground = new(0.42f, 0.30f, 0.05f, 1);

    /// <summary>The file changed on disk under unsaved edits: say so, and offer each version. Returns the height it took.</summary>
    float DrawDiskWarning(string id, CodeDocument document, float width)
    {
        var height = ImGui.GetFrameHeightWithSpacing() + 6;
        ImGui.PushStyleColor(ImGuiCol.ChildBg, WarningBackground);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(6, 3));
        ImGui.BeginChild(id + "##disk", new Vector2(width, height), ImGuiChildFlags.None, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
        ImGui.AlignTextToFramePadding();
        if (ImGui.SmallButton("Use the file on disk")) document.TakeDiskVersion();
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Replace your edits with the file as it is now (Undo brings your edits back)");
        ImGui.SameLine();
        if (ImGui.SmallButton("Keep my edits")) document.KeepMine();
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Carry on with your version; saving writes it over the file");
        ImGui.SameLine();
        ImGui.TextUnformatted("Changed on disk while you were editing: saving would overwrite that.");
        ImGui.EndChild();
        ImGui.PopStyleVar();
        ImGui.PopStyleColor();
        return height + ImGui.GetStyle().ItemSpacing.Y;
    }

    /// <summary>Draws the strip (if open) and returns the height it took.</summary>
    float DrawBar(string id, CodeDocument document, float width)
    {
        if (_bar == BarMode.Closed) return 0;
        var height = BarHeight;
        ImGui.PushStyleColor(ImGuiCol.ChildBg, BarBackground);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(6, 3));
        ImGui.BeginChild(id + "##bar", new Vector2(width, height), ImGuiChildFlags.None, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
        ImGui.PushID(id);
        var escape = ImGui.IsWindowFocused(ImGuiFocusedFlags.ChildWindows) && ImGui.IsKeyPressed(ImGuiKey.Escape, false);

        if (_bar == BarMode.GoToLine) DrawGoTo(document);
        else if (_bar == BarMode.Symbols) DrawSymbols(document);
        else DrawFind(document);

        ImGui.PopID();
        ImGui.EndChild();
        ImGui.PopStyleVar();
        ImGui.PopStyleColor();
        if (escape) CloseBar();
        return height;
    }

    void DrawGoTo(CodeDocument document)
    {
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted($"Go to line (1–{document.LineCount}), or line:column");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(140);
        if (_focusBar) { ImGui.SetKeyboardFocusHere(); _focusBar = false; }
        var enter = ImGui.InputText("##goto", ref _goTo, 32, ImGuiInputTextFlags.EnterReturnsTrue | ImGuiInputTextFlags.AutoSelectAll);
        if (ParseGoTo(_goTo) is { } target)
        {
            // Preview: scroll there while typing, commit on Enter.
            if (enter)
            {
                document.GoTo(target.Line, target.Column);
                CloseBar();
            }
        }
        else if (enter && _goTo.Length > 0) _barNote = "Type a line number";
        if (_barNote.Length > 0) { ImGui.SameLine(); ImGui.TextDisabled(_barNote); }
    }

    /// <summary>Go to Symbol: the file's declarations, narrowed as you type (initials work: "gc" finds GetComponent); Enter or a click goes there.</summary>
    void DrawSymbols(CodeDocument document)
    {
        ImGui.SetNextItemWidth(-1);
        if (_focusBar) { ImGui.SetKeyboardFocusHere(); _focusBar = false; }
        var enter = ImGui.InputTextWithHint("##symbol", _symbols.Count == 0 ? "No declarations in this file" : "Go to a class, method, property or field", ref _symbolQuery, 128, ImGuiInputTextFlags.EnterReturnsTrue);
        if (ImGui.IsItemEdited())
        {
            var query = _symbolQuery.Trim();
            _shownSymbols = query.Length == 0 ? [.. _symbols]
                : [.. _symbols.Select(s => (Symbol: s, Score: Commands.CommandSearch.Score(s.Name, query))).Where(x => x.Score > 0)
                    .OrderByDescending(x => x.Score).ThenBy(x => x.Symbol.Line).Select(x => x.Symbol)];
            _symbolIndex = 0;
        }
        if (_shownSymbols.Count > 0)
        {
            if (ImGui.IsKeyPressed(ImGuiKey.DownArrow)) _symbolIndex = Math.Min(_shownSymbols.Count - 1, _symbolIndex + 1);
            if (ImGui.IsKeyPressed(ImGuiKey.UpArrow)) _symbolIndex = Math.Max(0, _symbolIndex - 1);
        }
        var go = enter && _shownSymbols.Count > 0 ? _shownSymbols[_symbolIndex] : (OutlineSymbol?)null;

        var rows = Math.Max(1, Math.Min(SymbolRows, _shownSymbols.Count));
        ImGui.BeginChild("##symbols", new Vector2(0, rows * ImGui.GetTextLineHeightWithSpacing() + 4));
        if (_shownSymbols.Count == 0) ImGui.TextDisabled(_symbols.Count == 0 ? "Nothing declared here (or it isn't C#)." : "No match.");
        for (var i = 0; i < _shownSymbols.Count; i++)
        {
            var symbol = _shownSymbols[i];
            var letter = symbol.Kind switch { OutlineKind.Type => "C", OutlineKind.Method => "m", OutlineKind.Constructor => "m", OutlineKind.Property => "p", OutlineKind.Event => "v", OutlineKind.EnumMember => "e", _ => "f" };
            if (ImGui.Selectable($"{new string(' ', symbol.Depth * 2)}{letter}  {symbol.Detail}##s{i}", i == _symbolIndex)) go = symbol;
            if (i == _symbolIndex && (ImGui.IsKeyPressed(ImGuiKey.DownArrow) || ImGui.IsKeyPressed(ImGuiKey.UpArrow))) ImGui.SetScrollHereY();
            ImGui.SameLine(ImGui.GetContentRegionMax().X - ImGui.CalcTextSize($"{symbol.Line + 1}").X - 4);
            ImGui.TextDisabled($"{symbol.Line + 1}");
        }
        ImGui.EndChild();

        if (go is { } target)
        {
            var start = new TextPosition(target.Line, target.Column);
            document.SetCursor(start);
            document.SetCursor(start with { Column = start.Column + target.Name.Length }, extendSelection: true);
            CloseBar();
        }
    }

    /// <summary>"42" or "42:7" or "42,7" → a 1-based line and column.</summary>
    internal static (int Line, int Column)? ParseGoTo(string text)
    {
        var parts = text.Trim().Split(':', ',');
        if (parts.Length is 0 or > 2 || !int.TryParse(parts[0], out var line) || line < 1) return null;
        var column = 1;
        if (parts.Length == 2 && parts[1].Trim().Length > 0 && (!int.TryParse(parts[1], out column) || column < 1)) return null;
        return (line, column);
    }

    void DrawFind(CodeDocument document)
    {
        var matches = Matches(document, _query, _options);
        var valid = CodeDocument.IsValidQuery(_query, _options);

        ImGui.SetNextItemWidth(MathF.Min(320, ImGui.GetContentRegionAvail().X * 0.45f));
        if (_focusBar) { ImGui.SetKeyboardFocusHere(); _focusBar = false; }
        if (!valid) ImGui.PushStyleColor(ImGuiCol.FrameBg, new Vector4(0.45f, 0.12f, 0.12f, 1));
        var enter = ImGui.InputTextWithHint("##find", "Find", ref _query, 512, ImGuiInputTextFlags.EnterReturnsTrue);
        if (!valid) ImGui.PopStyleColor();
        var findFocused = ImGui.IsItemActive();
        if (enter)
        {
            Step(document, forward: !ImGui.GetIO().KeyShift);
            ImGui.SetKeyboardFocusHere(-1); // keep typing in the field
        }

        ImGui.SameLine();
        Toggle("Aa", "Match case", ref _options, o => o.MatchCase, (o, v) => o with { MatchCase = v });
        ImGui.SameLine();
        Toggle("W", "Whole word", ref _options, o => o.WholeWord, (o, v) => o with { WholeWord = v });
        ImGui.SameLine();
        Toggle(".*", "Regular expression", ref _options, o => o.Regex, (o, v) => o with { Regex = v });

        ImGui.SameLine();
        var current = CurrentMatch(document, matches);
        var count = !valid ? "Bad pattern"
            : _query.Length == 0 ? ""
            : matches.Count == 0 ? "No results"
            : $"{(current >= 0 ? current + 1 : "?")} of {matches.Count}{(matches.Count >= CodeDocument.MaxMatches ? "+" : "")}";
        ImGui.AlignTextToFramePadding();
        ImGui.TextDisabled(count.PadRight(12));
        ImGui.SameLine();
        if (ImGui.ArrowButton("##prev", ImGuiDir.Up)) Step(document, forward: false);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Previous match (Shift+Enter, Shift+F3)");
        ImGui.SameLine();
        if (ImGui.ArrowButton("##next", ImGuiDir.Down)) Step(document, forward: true);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Next match (Enter, F3)");
        ImGui.SameLine();
        if (ImGui.SmallButton(_bar == BarMode.Replace ? "Hide replace" : "Replace…"))
            _bar = _bar == BarMode.Replace ? BarMode.Find : BarMode.Replace;
        ImGui.SameLine();
        if (ImGui.SmallButton("×")) CloseBar();

        if (_bar == BarMode.Replace)
        {
            ImGui.SetNextItemWidth(MathF.Min(320, ImGui.GetContentRegionAvail().X * 0.45f));
            var replace = ImGui.InputTextWithHint("##replace", _options.Regex ? "Replace ($1 for groups)" : "Replace", ref _replacement, 512, ImGuiInputTextFlags.EnterReturnsTrue);
            ImGui.SameLine();
            if (ImGui.Button("Replace") || replace)
            {
                document.ReplaceNext(_query, _replacement, _options);
                if (replace) ImGui.SetKeyboardFocusHere(-1);
            }
            ImGui.SameLine();
            if (ImGui.Button("Replace all"))
            {
                var n = document.ReplaceAll(_query, _replacement, _options);
                _barNote = n == 0 ? "Nothing to replace" : $"Replaced {n}";
            }
            if (_barNote.Length > 0) { ImGui.SameLine(); ImGui.TextDisabled(_barNote); }
        }

        // Typing a new query jumps to the first match at or after the cursor, like VS Code.
        if (findFocused && _queryTyped != _query)
        {
            _queryTyped = _query;
            if (matches.Count > 0)
            {
                var from = document.Selection.Start;
                var first = matches.FirstOrDefault(m => m.Start >= from, matches[0]);
                document.SetCursor(first.Start);
                document.SetCursor(first.End, extendSelection: true);
            }
        }
    }

    string _queryTyped = "";

    static void Toggle(string label, string tip, ref FindOptions options, Func<FindOptions, bool> get, Func<FindOptions, bool, FindOptions> set)
    {
        var on = get(options);
        if (on) ImGui.PushStyleColor(ImGuiCol.Button, ToggleOn);
        if (ImGui.SmallButton(label)) options = set(options, !on);
        if (on) ImGui.PopStyleColor();
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(tip);
    }

    void Step(CodeDocument document, bool forward)
    {
        if (_query.Length == 0) return;
        if (!document.SelectNextMatch(_query, _options, forward)) _barNote = "No results";
    }

    List<TextRange> Matches(CodeDocument document, string query, FindOptions options)
    {
        if (_matchKey != (document.Version, query, options))
        {
            _matches = document.FindMatches(query, options);
            _matchKey = (document.Version, query, options);
        }
        return _matches;
    }

    static int CurrentMatch(CodeDocument document, List<TextRange> matches)
    {
        if (!document.HasSelection) return -1;
        var (start, end) = document.Selection;
        // Binary search: matches are in document order.
        int lo = 0, hi = matches.Count - 1;
        while (lo <= hi)
        {
            var mid = (lo + hi) / 2;
            var c = matches[mid].Start.CompareTo(start);
            if (c == 0) return matches[mid].End == end ? mid : -1;
            if (c < 0) lo = mid + 1; else hi = mid - 1;
        }
        return -1;
    }

    /// <summary>Other copies of the selected word (whole word, same case), when the selection is one word.</summary>
    List<TextRange> Occurrences(CodeDocument document)
    {
        var word = "";
        if (document.HasSelection && document.Selection.Start.Line == document.Selection.End.Line)
        {
            var selected = document.SelectedText;
            if (selected.Length is > 0 and < 100 && selected.All(c => char.IsLetterOrDigit(c) || c == '_')) word = selected;
        }
        if (word.Length == 0) return [];
        if (_occurrenceKey != (document.Version, word))
        {
            _occurrences = document.FindMatches(word, new FindOptions(MatchCase: true, WholeWord: true));
            _occurrenceKey = (document.Version, word);
        }
        return _occurrences;
    }

    (TextPosition, TextPosition)? BracketPair(CodeDocument document)
    {
        if (_bracket.Version != document.Version || _bracket.Cursor != document.Cursor)
            _bracket = (document.HasSelection ? null : document.MatchingBracket(document.Cursor), document.Version, document.Cursor);
        return _bracket.Pair;
    }

    /// <summary>Fills the match, occurrence and bracket highlights for the visible lines (drawn under the text).</summary>
    void DrawHighlights(ImDrawListPtr draw, CodeDocument document, int first, int last, Vector2 origin, Vector2 scroll, float textLeft, float charWidth, float lineHeight)
    {
        var lines = document.Lines;
        void Fill(TextRange range, Vector4 color, bool outline = false)
        {
            if (range.Start.Line < first || range.Start.Line > last || _folds.Row(range.Start.Line)<0) return;
            var text = lines[range.Start.Line];
            var y = origin.Y + _folds.Row(range.Start.Line) * lineHeight - scroll.Y;
            var x0 = textLeft + VisualColumn(text, range.Start.Column) * charWidth;
            var x1 = textLeft + VisualColumn(text, range.End.Column) * charWidth;
            if (outline) draw.AddRect(new Vector2(x0, y + 1), new Vector2(x1, y + lineHeight - 1), ImGui.GetColorU32(color), 2f, ImDrawFlags.None, 1.2f);
            else draw.AddRectFilled(new Vector2(x0, y + 1), new Vector2(x1, y + lineHeight - 1), ImGui.GetColorU32(color), 2f);
        }

        var ranges = _bar is BarMode.Find or BarMode.Replace && _query.Length > 0 ? Matches(document, _query, _options) : Occurrences(document);
        var color = _bar is BarMode.Find or BarMode.Replace ? MatchColor : OccurrenceColor;
        // Only the visible part of the (sorted) list.
        var start = LowerBound(ranges, first);
        for (var i = start; i < ranges.Count && ranges[i].Start.Line <= last; i++) Fill(ranges[i], color);

        if (BracketPair(document) is var (a, b))
        {
            Fill(new TextRange(a, a with { Column = a.Column + 1 }), BracketColor, outline: true);
            Fill(new TextRange(b, b with { Column = b.Column + 1 }), BracketColor, outline: true);
        }
    }

    static int LowerBound(List<TextRange> ranges, int line)
    {
        int lo = 0, hi = ranges.Count;
        while (lo < hi)
        {
            var mid = (lo + hi) / 2;
            if (ranges[mid].Start.Line < line) lo = mid + 1; else hi = mid;
        }
        return lo;
    }

    /// <summary>Find, replace, go-to-line, and the line commands. True when it used the key.</summary>
    bool HandleEditingKeys(CodeDocument document, bool primary, bool shift, bool alt)
    {
        bool Pressed(ImGuiKey key) => ImGui.IsKeyPressed(key, repeat: true);
        if (primary && (_mac ? alt && Pressed(ImGuiKey.F) : Pressed(ImGuiKey.H))) { OpenBar(document, BarMode.Replace); return true; }
        if (primary && !shift && Pressed(ImGuiKey.F)) { OpenBar(document, BarMode.Find); return true; }
        if (primary && Pressed(ImGuiKey.G)) { OpenBar(document, BarMode.GoToLine); return true; }
        // The window's tabs (VS Code's keys; Ctrl+Tab is Ctrl on a Mac too).
        if (ImGui.GetIO().KeyCtrl && Pressed(ImGuiKey.Tab)) { document.WindowRequest = shift ? CodeWindowRequest.PreviousTab : CodeWindowRequest.NextTab; return true; }
        if (primary && !shift && Pressed(ImGuiKey.W)) { document.WindowRequest = CodeWindowRequest.CloseTab; return true; }
        if (primary && shift && Pressed(ImGuiKey.T)) { document.WindowRequest = CodeWindowRequest.ReopenTab; return true; }
        if (Pressed(ImGuiKey.F8)) { document.SelectNextError(document.Errors, forward: !shift); return true; }
        if (primary && shift && Pressed(ImGuiKey.O)) { OpenBar(document, BarMode.Symbols); return true; }
        if (primary && (Pressed(ImGuiKey.Equal) || Pressed(ImGuiKey.KeypadAdd))) { EditorFonts.StepCodeSize(1); return true; }
        if (primary && (Pressed(ImGuiKey.Minus) || Pressed(ImGuiKey.KeypadSubtract))) { EditorFonts.StepCodeSize(-1); return true; }
        if (primary && (Pressed(ImGuiKey._0) || Pressed(ImGuiKey.Keypad0))) { EditorFonts.CodeSize = EditorFonts.MonoSize; return true; }
        if (Pressed(ImGuiKey.F3))
        {
            if (primary || _query.Length == 0) { var seed = document.SearchSeed(); if (seed.Length > 0) _query = seed; }
            Step(document, forward: !shift);
            return true;
        }
        if (primary && shift && Pressed(ImGuiKey.D)) { document.DuplicateLines(); return true; }
        if (shift && alt && Pressed(ImGuiKey.DownArrow)) { document.DuplicateLines(down: true); return true; }
        if (shift && alt && Pressed(ImGuiKey.UpArrow)) { document.DuplicateLines(down: false); return true; }
        if (alt && !shift && !primary && Pressed(ImGuiKey.UpArrow)) { document.MoveLines(-1); return true; }
        if (alt && !shift && !primary && Pressed(ImGuiKey.DownArrow)) { document.MoveLines(1); return true; }
        if (primary && shift && Pressed(ImGuiKey.K)) { document.DeleteLines(); return true; }
        if (primary && (Pressed(ImGuiKey.Enter) || Pressed(ImGuiKey.KeypadEnter))) { document.InsertLine(above: shift); return true; }
        if (primary && shift && Pressed(ImGuiKey.Backslash) || primary && Pressed(ImGuiKey.RightBracket) && shift)
        {
            if (document.MatchingBracket(document.Cursor) is var (_, partner)) document.SetCursor(partner);
            return true;
        }
        if (Pressed(ImGuiKey.Escape) && _bar != BarMode.Closed) { CloseBar(); return true; }
        return false;
    }
}
