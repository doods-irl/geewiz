using System.Numerics;
using Geewiz.Core;
using Geewiz.Editor.Text;
using ImGuiNET;

namespace Geewiz.Editor.Host;

/// <summary>
/// The code editor behind <see cref="Gui.CodeEditor"/>, drawn with ImGui's draw list in VS Code's Dark+ colours.
/// One instance per editor on screen (keyed by ImGui id), holding highlighting caches and mouse state.
/// </summary>
sealed partial class CodeEditorWidget(Func<string> getClipboard, Action<string> setClipboard)
{
    // VS Code Dark+.
    static readonly Vector4 Background = Rgb(0x1E1E1E);
    static readonly Vector4 LineNumber = Rgb(0x858585);
    static readonly Vector4 ActiveLineNumber = Rgb(0xC6C6C6);
    static readonly Vector4 CurrentLineBorder = Rgb(0x282828);
    static readonly Vector4 SelectionColor = Rgb(0x264F78);
    static readonly Vector4 InactiveSelection = Rgb(0x3A3D41);
    static readonly Vector4 CaretColor = Rgb(0xAEAFAD);
    static readonly Vector4 IndentGuide = Rgb(0x404040);

    static readonly Dictionary<TokenKind, Vector4> TokenColors = new()
    {
        [TokenKind.Text] = Rgb(0xD4D4D4),
        [TokenKind.Keyword] = Rgb(0x569CD6),
        [TokenKind.ControlKeyword] = Rgb(0xC586C0),
        [TokenKind.Type] = Rgb(0x4EC9B0),
        [TokenKind.Variable] = Rgb(0x9CDCFE),
        [TokenKind.Function] = Rgb(0xDCDCAA),
        [TokenKind.String] = Rgb(0xCE9178),
        [TokenKind.Escape] = Rgb(0xD7BA7D),
        [TokenKind.Number] = Rgb(0xB5CEA8),
        [TokenKind.Comment] = Rgb(0x6A9955),
        [TokenKind.Preprocessor] = Rgb(0xC586C0),
        [TokenKind.Punctuation] = Rgb(0xD4D4D4),
        [TokenKind.Property] = Rgb(0x9CDCFE),
        [TokenKind.Constant] = Rgb(0x569CD6),
        [TokenKind.Tag] = Rgb(0x569CD6),
        [TokenKind.AttributeName] = Rgb(0x9CDCFE),
        [TokenKind.Heading] = Rgb(0x569CD6),
        [TokenKind.Emphasis] = Rgb(0x569CD6),
        [TokenKind.Link] = Rgb(0x3794FF),
    };

    static Vector4 Rgb(uint hex) => new(((hex >> 16) & 0xFF) / 255f, ((hex >> 8) & 0xFF) / 255f, (hex & 0xFF) / 255f, 1f);

    const float GutterPadding = 18f;
    const int TabWidth = CodeDocument.IndentSize;

    CodeDocument? _document;

    /// <summary>The last whole line copied or cut with nothing selected: pasting exactly that goes above the current line. Shared by every editor.</summary>
    static string? _copiedLine;
    int _highlightedVersion = -1;
    List<Token>[] _tokens = [];
    int[] _indentLevels = [];
    int _widestLine;
    bool _dragging;
    double _lastActivity;

    readonly bool _mac = OperatingSystem.IsMacOS();

    /// <summary>Suggestions, signature help and hover tips for the document being edited.</summary>
    readonly CodeAssist _assist = new(() => CodeIntelligence.Provider);

    CodeFolds _folds = new();
    public void Draw(string id, CodeDocument document, Vector2 size, Action? onSave)
    {
        if (!ReferenceEquals(document, _document))
        {
            _document = document;
            _folds = document.Folds;
            _highlightedVersion = -1;
            _highlight = new HighlightCache();
            _pieces = [];
            _assist.Reset();
        }
        if (_highlightedVersion != document.Version) Rehighlight(document);
        ReadDebugState(document);

        var available = ImGui.GetContentRegionAvail();
        if (size.X <= 0) size.X = available.X;
        if (size.Y <= 0) size.Y = available.Y;

        EditorFonts.PushMono(EditorFonts.CodeSize);
        var charWidth = ImGui.CalcTextSize("M").X;
        var lineHeight = MathF.Round(ImGui.GetTextLineHeight() * 1.45f);
        var gutterWidth = (Digits(document.LineCount) + 3) * charWidth + GutterPadding * 2;

        if (document.ChangedOnDisk) size.Y -= DrawDiskWarning(id, document, size.X);
        var barHeight = DrawBar(id, document, size.X);
        if (barHeight > 0) size.Y = MathF.Max(lineHeight * 2, size.Y - barHeight - ImGui.GetStyle().ItemSpacing.Y);
        if (document.FocusRequested) { _focusText = true; document.FocusRequested = false; }
        if (_focusText) { ImGui.SetNextWindowFocus(); _focusText = false; }

        ImGui.PushStyleColor(ImGuiCol.ChildBg, Background);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        // While Ctrl is held the wheel zooms instead of scrolling.
        var zooming = ImGui.GetIO().KeyCtrl;
        ImGui.BeginChild(id, size, ImGuiChildFlags.None,
            ImGuiWindowFlags.HorizontalScrollbar | ImGuiWindowFlags.NoNavInputs | ImGuiWindowFlags.NoMove | (zooming ? ImGuiWindowFlags.NoScrollWithMouse : 0));
        if (zooming && ImGui.IsWindowHovered() && ImGui.GetIO().MouseWheel is var wheel and not 0) EditorFonts.StepCodeSize(wheel > 0 ? 1 : -1);

        var focused = ImGui.IsWindowFocused();
        var origin = ImGui.GetWindowPos();
        var scroll = new Vector2(ImGui.GetScrollX(), ImGui.GetScrollY());
        var viewSize = ImGui.GetWindowSize();
        var textLeft = origin.X + gutterWidth - scroll.X;

        // Scrollable extent: every line, plus room to scroll the last one up a bit.
        ImGui.Dummy(new Vector2(gutterWidth + (_widestLine + 4) * charWidth, _folds.Count * lineHeight + viewSize.Y * 0.4f));

        if (focused) HandleKeyboard(document, onSave, (int)(viewSize.Y / lineHeight));
        else
        {
            _assist.HideSuggestions();
            _assist.Receive(document);
        }
        HandleMouse(document, origin, scroll, gutterWidth, charWidth, lineHeight, viewSize);
        if (_highlightedVersion != document.Version) Rehighlight(document);
        _folds.Reveal(document.Cursor.Line);
        if (document.ScrollToCursorRequested) ScrollToCursor(document, scroll, viewSize, gutterWidth, charWidth, lineHeight);

        DrawContent(document, origin, scroll, viewSize, textLeft, gutterWidth, charWidth, lineHeight, focused);
        DrawAssist(document, origin, scroll, viewSize, textLeft, charWidth, lineHeight);

        ImGui.EndChild();
        ImGui.PopStyleVar();
        ImGui.PopStyleColor();
        EditorFonts.PopMono();
    }

    static int Digits(int n) => Math.Max(2, n.ToString().Length);

    void Rehighlight(CodeDocument document)
    {
        // Only the lines from the first changed one are highlighted again (see HighlightCache); the rest keep their tokens and pieces.
        var oldPieces = _pieces;
        _tokens = _highlight.Update(document.Language, document.Lines);
        _folds.Update(document.Lines,_tokens);
        var (first, kept) = _highlight.Changed;
        _pieces = new (int, TokenKind, string)[_tokens.Length][];
        if (oldPieces.Length > 0)
        {
            Array.Copy(oldPieces, _pieces, Math.Min(first, Math.Min(oldPieces.Length, _pieces.Length)));
            if (kept > 0 && kept <= oldPieces.Length) Array.Copy(oldPieces, oldPieces.Length - kept, _pieces, _pieces.Length - kept, kept);
        }
        _highlightedVersion = document.Version;

        // Widest line, and indent guides (empty lines borrow the smaller indentation of their neighbours), without allocating per line.
        var lines = document.Lines;
        _widestLine = 0;
        if (_indentLevels.Length != lines.Count) _indentLevels = new int[lines.Count];
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            _widestLine = Math.Max(_widestLine, line.Contains('\t') ? VisualColumn(line, line.Length) : line.Length);
            var indent = 0;
            while (indent < line.Length && line[indent] is ' ' or '\t') indent++;
            _indentLevels[i] = indent == line.Length ? -1 : VisualColumn(line, indent) / TabWidth;
        }
        // Two passes: the indentation of the last non-blank line above, then of the next one below.
        var above = new int[lines.Count];
        for (int i = 0, last = 0; i < lines.Count; i++)
        {
            if (_indentLevels[i] >= 0) last = _indentLevels[i];
            above[i] = last;
        }
        for (int i = lines.Count - 1, next = 0; i >= 0; i--)
        {
            if (_indentLevels[i] >= 0) { next = _indentLevels[i]; continue; }
            _indentLevels[i] = -1 - Math.Min(above[i], next); // negative marks "borrowed"
        }
    }

    HighlightCache _highlight = new();

    /// <summary>
    /// A line's coloured pieces, tabs expanded, with their screen columns: cut once per edit and only for lines that
    /// get drawn, so scrolling and idle frames don't allocate.
    /// </summary>
    (int Column, TokenKind Kind, string Piece)[] Pieces(int line, string text)
    {
        if (_pieces.Length != _tokens.Length) _pieces = new (int, TokenKind, string)[_tokens.Length][];
        if (_pieces[line] is { } cached) return cached;
        var list = new List<(int, TokenKind, string)>(_tokens[line].Count);
        foreach (var token in _tokens[line])
        {
            if (token.Length <= 0 || token.Start >= text.Length) continue;
            var piece = text.Substring(token.Start, Math.Min(token.Length, text.Length - token.Start));
            if (piece.Contains('\t')) piece = piece.Replace("\t", new string(' ', TabWidth));
            if (piece.Trim().Length == 0) continue; // spaces draw nothing
            list.Add((VisualColumn(text, token.Start), token.Kind, piece));
        }
        return _pieces[line] = [.. list];
    }

    (int Column, TokenKind Kind, string Piece)[]?[] _pieces = [];

    /// <summary>Screen column of a character index, expanding tabs.</summary>
    static int VisualColumn(string line, int column)
    {
        var visual = 0;
        for (var i = 0; i < column && i < line.Length; i++) visual += line[i] == '\t' ? TabWidth - visual % TabWidth : 1;
        return visual;
    }

    static int ColumnFromVisual(string line, float visual)
    {
        var current = 0;
        for (var i = 0; i < line.Length; i++)
        {
            var width = line[i] == '\t' ? TabWidth - current % TabWidth : 1;
            if (visual < current + width / 2f) return i;
            current += width;
        }
        return line.Length;
    }

    // ---------------------------------------------------------------- drawing

    void DrawContent(CodeDocument document, Vector2 origin, Vector2 scroll, Vector2 viewSize, float textLeft,
        float gutterWidth, float charWidth, float lineHeight, bool focused)
    {
        var draw = ImGui.GetWindowDrawList();
        var lines = document.Lines;
        var firstRow = Math.Max(0, (int)(scroll.Y / lineHeight));
        var first = _folds.Line(firstRow);
        var last = _folds.Line(firstRow + (int)(viewSize.Y / lineHeight) + 1);
        var (selectionStart, selectionEnd) = document.Selection;
        var hasSelection = document.HasSelection;
        var textTop = (ImGui.GetTextLineHeight() is var h ? (lineHeight - h) / 2 : 0);

        // Text area, clipped so it never draws over the gutter.
        draw.PushClipRect(origin with { X = origin.X + gutterWidth }, origin + viewSize, true);
        DrawHighlights(draw, document, first, last, origin, scroll, textLeft, charWidth, lineHeight);
        for (int visible = firstRow; visible < _folds.Count && _folds.Line(visible) <= last; visible++)
        {
            int line = _folds.Line(visible);
            var y = origin.Y + _folds.Row(line) * lineHeight - scroll.Y;
            var text = lines[line];

            if (line + 1 == _stopLine)
                draw.AddRectFilled(new Vector2(origin.X + gutterWidth, y), new Vector2(origin.X + viewSize.X, y + lineHeight), ImGui.GetColorU32(StoppedLine));

            if (line == document.Cursor.Line && !hasSelection)
                draw.AddRect(new Vector2(origin.X + gutterWidth, y), new Vector2(origin.X + viewSize.X, y + lineHeight), ImGui.GetColorU32(CurrentLineBorder), 0, ImDrawFlags.None, 2f);

            if (hasSelection && line >= selectionStart.Line && line <= selectionEnd.Line)
            {
                var from = line == selectionStart.Line ? VisualColumn(text, selectionStart.Column) : 0;
                var to = line == selectionEnd.Line ? VisualColumn(text, selectionEnd.Column) : VisualColumn(text, text.Length) + 1; // +1 shows the newline
                draw.AddRectFilled(new Vector2(textLeft + from * charWidth, y), new Vector2(textLeft + to * charWidth, y + lineHeight),
                    ImGui.GetColorU32(focused ? SelectionColor : InactiveSelection));
            }

            var guides = Math.Abs(_indentLevels[line] < 0 ? _indentLevels[line] + 1 : _indentLevels[line]);
            for (var level = 1; level < guides + (_indentLevels[line] < 0 ? 1 : 0); level++)
            {
                var x = textLeft + level * TabWidth * charWidth;
                draw.AddLine(new Vector2(x, y), new Vector2(x, y + lineHeight), ImGui.GetColorU32(IndentGuide));
            }

            foreach (var (column, kind, piece) in Pieces(line, text))
                draw.AddText(new Vector2(textLeft + column * charWidth, y + textTop), ImGui.GetColorU32(TokenColors[kind]), piece);
        }

        foreach (var range in document.ExtraCursors)
        {
            int line = range.End.Line;
            if (line<first || line>last || _folds.Row(line)<0) continue;
            float y = origin.Y + _folds.Row(line) * lineHeight - scroll.Y;
            float x = textLeft + VisualColumn(lines[line],range.End.Column) * charWidth;
            if (range.Start.Line == line && range.Start != range.End)
            {
                float left = textLeft + VisualColumn(lines[line],range.Start.Column) * charWidth;
                draw.AddRectFilled(new(left,y),new(x,y+lineHeight),ImGui.GetColorU32(new Vector4(.24f,.58f,.95f,.38f)));
            }
            draw.AddRectFilled(new(x,y+1),new(x+2,y+lineHeight-1),ImGui.GetColorU32(CaretColor));
        }
        foreach (var error in document.Errors)
        {
            int row = error.Start.Line;
            if (row < first || row > last || _folds.Row(row)<0) continue;
            var text = lines[row];
            int column = Math.Min(text.Length, error.Start.Column);
            float x = textLeft + VisualColumn(text, column) * charWidth;
            float end = textLeft + VisualColumn(text, Math.Min(text.Length, column + error.Length)) * charWidth;
            float y = origin.Y + (_folds.Row(row) + 1) * lineHeight - scroll.Y - 2;
            end = MathF.Max(x + charWidth, end);
            var red = ImGui.GetColorU32(new Vector4(1, .32f, .32f, 1));
            for (float p = Math.Max(x, origin.X); p < Math.Min(end, origin.X + viewSize.X); p += 6)
            {
                draw.AddLine(new(p,y), new(p+3,y-2), red);
                draw.AddLine(new(p+3,y-2), new(p+6,y), red);
            }
            if (ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(new(x,y-lineHeight+2),new(end,y+2)))
                ImGui.SetTooltip(error.Message);
        }

        // Caret: solid while typing, blinking when idle (VS Code's rhythm).
        var now = ImGui.GetTime();
        if (focused && (now - _lastActivity < 0.5 || (now % 1.1) < 0.6))
        {
            var cursor = document.Cursor;
            var x = textLeft + VisualColumn(lines[cursor.Line], cursor.Column) * charWidth;
            var y = origin.Y + _folds.Row(cursor.Line) * lineHeight - scroll.Y;
            draw.AddRectFilled(new Vector2(x, y + 1), new Vector2(x + 2, y + lineHeight - 1), ImGui.GetColorU32(CaretColor));
        }
        draw.PopClipRect();

        // Gutter: line numbers, fixed while scrolling sideways.
        draw.PushClipRect(origin, new Vector2(origin.X + gutterWidth, origin.Y + viewSize.Y), true);
        draw.AddRectFilled(origin, new Vector2(origin.X + gutterWidth, origin.Y + viewSize.Y), ImGui.GetColorU32(Background));
        for (int visible = firstRow; visible < _folds.Count && _folds.Line(visible) <= last; visible++)
        {
            int line = _folds.Line(visible);
            var label = (line + 1).ToString();
            var y = origin.Y + _folds.Row(line) * lineHeight - scroll.Y + textTop;
            var x = origin.X + gutterWidth - GutterPadding - (label.Length+2) * charWidth;
            if (_folds.CanFold(line))
                draw.AddText(new Vector2(origin.X+gutterWidth-2*charWidth,y),ImGui.GetColorU32(ActiveLineNumber),_folds.Closed(line)?"+":"-");
            draw.AddText(new Vector2(x, y), ImGui.GetColorU32(line == document.Cursor.Line ? ActiveLineNumber : LineNumber), label);
            DrawBreakpointMark(draw, line + 1, new Vector2(origin.X + GutterPadding / 2f + 1f, origin.Y + _folds.Row(line) * lineHeight - scroll.Y + lineHeight / 2f));
        }
        draw.PopClipRect();
    }

    // ---------------------------------------------------------------- breakpoints

    static readonly Vector4 BreakpointColor = Rgb(0xE51400);
    static readonly Vector4 StoppedLine = new(1f, 0.85f, 0.2f, 0.16f);

    /// <summary>Line numbers (1-based) with a breakpoint in the document being drawn, and the line the game is stopped on (0: none).</summary>
    Dictionary<int, Breakpoint> _breakpoints = [];
    int _stopLine;
    int _hoverLine; // the line whose breakpoint area the mouse is over (1-based), for the faint preview dot

    /// <summary>Whether this document can have breakpoints: a C# file of the open project.</summary>
    static bool CanBreak(CodeDocument document) =>
        document.Path is { } path && document.Language == CodeLanguage.CSharp && !Breakpoints.Relative(path).StartsWith("..", StringComparison.Ordinal)
        && !System.IO.Path.IsPathRooted(Breakpoints.Relative(path));

    void ReadDebugState(CodeDocument document)
    {
        _breakpoints = CanBreak(document) ? Breakpoints.In(document.Path!).ToDictionary(b => b.Line) : [];
        _stopLine = ScriptDebugger.Stop is { } stop && document.Path is { } path
            && string.Equals(System.IO.Path.GetFullPath(path), stop.Point.File, StringComparison.OrdinalIgnoreCase) ? stop.Point.Line : 0;
    }

    void DrawBreakpointMark(ImDrawListPtr draw, int line, Vector2 center)
    {
        if (line == _stopLine)
        {
            // The line the game is stopped at: an arrow.
            draw.AddTriangleFilled(center + new Vector2(-4, -5), center + new Vector2(-4, 5), center + new Vector2(5, 0), ImGui.GetColorU32(Rgb(0xFFCC00)));
            return;
        }
        if (_breakpoints.TryGetValue(line, out var breakpoint))
        {
            var bound = ScriptDebugger.Points.Count == 0 || ScriptDebugger.IsBound(breakpoint.File, line);
            if (breakpoint.Enabled && bound) draw.AddCircleFilled(center, 5f, ImGui.GetColorU32(BreakpointColor));
            else draw.AddCircle(center, 4.5f, ImGui.GetColorU32(breakpoint.Enabled ? BreakpointColor : LineNumber), 0, 1.5f); // switched off, or no code there
        }
        else if (line == _hoverLine)
            draw.AddCircleFilled(center, 5f, ImGui.GetColorU32(BreakpointColor with { W = 0.3f }));
    }

    void ScrollToCursor(CodeDocument document, Vector2 scroll, Vector2 viewSize, float gutterWidth, float charWidth, float lineHeight)
    {
        document.ScrollToCursorRequested = false;
        var cursor = document.Cursor;
        var top = _folds.Row(cursor.Line) * lineHeight;
        var margin = lineHeight * 2;
        if (top - margin < scroll.Y) ImGui.SetScrollY(MathF.Max(0, top - margin));
        else if (top + lineHeight + margin > scroll.Y + viewSize.Y - 14) ImGui.SetScrollY(top + lineHeight + margin - viewSize.Y + 14);

        var x = VisualColumn(document.Lines[cursor.Line], cursor.Column) * charWidth;
        var width = viewSize.X - gutterWidth - 20;
        if (x < scroll.X) ImGui.SetScrollX(MathF.Max(0, x - charWidth * 4));
        else if (x > scroll.X + width) ImGui.SetScrollX(x - width + charWidth * 4);
    }

    // ---------------------------------------------------------------- mouse

    void HandleMouse(CodeDocument document, Vector2 origin, Vector2 scroll, float gutterWidth, float charWidth, float lineHeight, Vector2 viewSize)
    {
        var mouse = ImGui.GetMousePos();
        var contentMax = origin + ImGui.GetWindowContentRegionMax(); // excludes scrollbars
        var inside = mouse.X >= origin.X && mouse.Y >= origin.Y && mouse.X < contentMax.X && mouse.Y < contentMax.Y;
        var hovered = ImGui.IsWindowHovered() && inside;

        if (hovered && mouse.X > origin.X + gutterWidth) ImGui.SetMouseCursor(ImGuiMouseCursor.TextInput);
        _hoverLine = hovered && mouse.X < origin.X + GutterPadding && CanBreak(document)
            ? _folds.Line((int)((mouse.Y - origin.Y + scroll.Y) / lineHeight)) + 1 : 0;

        TextPosition HitTest()
        {
            var line = _folds.Line((int)((mouse.Y - origin.Y + scroll.Y) / lineHeight));
            var visual = (mouse.X - origin.X - gutterWidth + scroll.X) / charWidth;
            return new TextPosition(line, ColumnFromVisual(document.Lines[line], visual));
        }

        TrackHover(document, mouse, hovered, origin, scroll, gutterWidth, charWidth, lineHeight);

        if (hovered && ImGui.IsMouseClicked(ImGuiMouseButton.Left) && ClickList(document, mouse)) return;
        if (hovered && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
        {
            var io = ImGui.GetIO();
            var position = HitTest();
            _lastActivity = ImGui.GetTime();
            if (mouse.X >= origin.X + gutterWidth - 2.5f*charWidth && mouse.X < origin.X + gutterWidth && _folds.CanFold(position.Line))
            {
                _folds.Toggle(position.Line);
                if (_folds.Row(document.Cursor.Line)<0) document.SetCursor(new(position.Line,0));
                _dragging = false;
                return;
            }
            if (io.KeyAlt && mouse.X >= origin.X + gutterWidth)
            {
                document.AddCursor(position);
                _dragging = false;
                _assist.HideSuggestions();
                return;
            }
            if (mouse.X < origin.X + GutterPadding && CanBreak(document))
            {
                // The strip at the left of the line numbers: a breakpoint.
                Breakpoints.Toggle(document.Path!, position.Line + 1);
                ReadDebugState(document);
            }
            else if (mouse.X < origin.X + gutterWidth)
            {
                // Clicking a line number selects the whole line.
                document.SetCursor(new TextPosition(position.Line, 0));
                document.SetCursor(new TextPosition(position.Line + 1, 0), extendSelection: true);
                if (position.Line == document.LineCount - 1) document.Move(CursorMove.LineEnd, extendSelection: true);
            }
            else if (ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left)) document.SelectWord(position);
            else document.SetCursor(position, extendSelection: io.KeyShift);
            _dragging = !ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left);
        }
        else if (_dragging && ImGui.IsMouseDown(ImGuiMouseButton.Left))
        {
            var position = HitTest();
            if (position != document.Cursor) document.SetCursor(position, extendSelection: true);
        }
        else if (!ImGui.IsMouseDown(ImGuiMouseButton.Left))
        {
            _dragging = false;
        }
    }

    // ---------------------------------------------------------------- keyboard

    void HandleKeyboard(CodeDocument document, Action? onSave, int pageLines)
    {
        var io = ImGui.GetIO();
        // Tell ImGui (and the editor's global shortcuts) that keys belong to this text editor.
        io.WantTextInput = true;
        io.WantCaptureKeyboard = true;

        var primary = _mac ? io.KeySuper : io.KeyCtrl;
        var shift = io.KeyShift;
        var wordModifier = _mac ? io.KeyAlt : io.KeyCtrl;
        var before = document.Version;
        var cursorBefore = (document.Cursor, document.Anchor);

        bool Pressed(ImGuiKey key) => ImGui.IsKeyPressed(key, repeat: true);

        if (primary && shift && (Pressed(ImGuiKey.LeftBracket) || Pressed(ImGuiKey.RightBracket)))
        {
            int line = _folds.FoldAt(document.Cursor.Line,Pressed(ImGuiKey.LeftBracket));
            if (_folds.Row(document.Cursor.Line)<0) document.SetCursor(new(line,0));
            _assist.HideSuggestions();
            return;
        }
        if (primary && io.KeyAlt && (Pressed(ImGuiKey.DownArrow) || Pressed(ImGuiKey.UpArrow)))
        {
            document.AddVerticalCursor(Pressed(ImGuiKey.DownArrow) ? 1 : -1);
            _assist.HideSuggestions();
            return;
        }
        if (primary && !shift && Pressed(ImGuiKey.D))
        {
            document.AddNextOccurrence();
            _assist.HideSuggestions();
            return;
        }
        if (!shift && !primary && Pressed(ImGuiKey.Tab) && document.ExpandSnippet())
        {
            _assist.HideSuggestions();
            return;
        }
        // An open suggestion list takes the keys that move through it and accept from it.
        var listKey = _assist.Completion is null ? null : (AssistKey?)(
            Pressed(ImGuiKey.UpArrow) ? AssistKey.Up : Pressed(ImGuiKey.DownArrow) ? AssistKey.Down
            : Pressed(ImGuiKey.PageUp) ? AssistKey.PageUp : Pressed(ImGuiKey.PageDown) ? AssistKey.PageDown
            : Pressed(ImGuiKey.Enter) || Pressed(ImGuiKey.KeypadEnter) ? AssistKey.Enter
            : Pressed(ImGuiKey.Tab) && !shift ? AssistKey.Tab : null);
        var escape = Pressed(ImGuiKey.Escape);
        var handledByList = listKey is { } key && !primary && _assist.HandleKey(document, key)
            || escape && _assist.HandleKey(document, AssistKey.Escape);
        document.RenameRequested = ImGui.IsKeyPressed(ImGuiKey.F2, false);
        document.DefinitionRequested = ImGui.IsKeyPressed(ImGuiKey.F12, false);
        var invoke = io.KeyCtrl && Pressed(ImGuiKey.Space);
        char? typedChar = null;

        if (handledByList || invoke) { }
        else if (HandleEditingKeys(document, primary, shift, io.KeyAlt)) { }
        else if (primary && Pressed(ImGuiKey.Z)) { if (shift) document.Redo(); else document.Undo(); }
        else if (primary && Pressed(ImGuiKey.Y)) document.Redo();
        else if (primary && Pressed(ImGuiKey.A)) document.SelectAll();
        // With nothing selected, copy and cut take the whole line, and pasting it puts it above the current line (as in VS Code).
        else if (primary && Pressed(ImGuiKey.C)) { if (document.HasSelection) setClipboard(document.SelectedText); else setClipboard(_copiedLine = document.CurrentLineText()); }
        else if (primary && Pressed(ImGuiKey.X))
        {
            if (document.HasSelection) { setClipboard(document.SelectedText); document.Backspace(); }
            else { setClipboard(_copiedLine = document.CurrentLineText()); document.CutLine(); }
        }
        else if (primary && Pressed(ImGuiKey.V))
        {
            var text = getClipboard();
            if (text.Length > 0 && !document.HasSelection && text == _copiedLine) document.PasteLine(text);
            else if (text.Length > 0) document.Paste(text);
        }
        else if (primary && Pressed(ImGuiKey.L)) document.SelectLine();
        else if (primary && Pressed(ImGuiKey.RightBracket) && !shift) document.IndentLines();
        else if (primary && Pressed(ImGuiKey.LeftBracket) && !shift) document.Outdent();
        else if (primary && Pressed(ImGuiKey.S)) onSave?.Invoke();
        else if (primary && Pressed(ImGuiKey.Slash)) document.ToggleLineComment();
        else if (Pressed(ImGuiKey.LeftArrow)) document.Move(primary && _mac ? CursorMove.LineStart : wordModifier ? CursorMove.WordLeft : CursorMove.Left, shift);
        else if (Pressed(ImGuiKey.RightArrow)) document.Move(primary && _mac ? CursorMove.LineEnd : wordModifier ? CursorMove.WordRight : CursorMove.Right, shift);
        else if (!primary && (Pressed(ImGuiKey.UpArrow) || Pressed(ImGuiKey.DownArrow)) && _folds.Count != document.LineCount)
        {
            int row = _folds.Row(document.Cursor.Line) + (Pressed(ImGuiKey.UpArrow) ? -1 : 1);
            document.SetCursor(new(_folds.Line(row),document.Cursor.Column),shift);
        }
        else if (Pressed(ImGuiKey.UpArrow)) document.Move(primary ? CursorMove.DocumentStart : CursorMove.Up, shift);
        else if (Pressed(ImGuiKey.DownArrow)) document.Move(primary ? CursorMove.DocumentEnd : CursorMove.Down, shift);
        else if (Pressed(ImGuiKey.Home)) document.Move(primary ? CursorMove.DocumentStart : CursorMove.LineStart, shift);
        else if (Pressed(ImGuiKey.End)) document.Move(primary ? CursorMove.DocumentEnd : CursorMove.LineEnd, shift);
        else if (Pressed(ImGuiKey.PageUp)) document.Move(CursorMove.PageUp, shift, pageLines);
        else if (Pressed(ImGuiKey.PageDown)) document.Move(CursorMove.PageDown, shift, pageLines);
        else if (Pressed(ImGuiKey.Backspace)) document.Backspace(word: wordModifier);
        else if (Pressed(ImGuiKey.Delete)) document.Delete(word: wordModifier);
        else if (Pressed(ImGuiKey.Enter) || Pressed(ImGuiKey.KeypadEnter)) document.NewLine();
        else if (Pressed(ImGuiKey.Tab)) { if (shift) document.Outdent(); else document.Indent(); }
        else if (Pressed(ImGuiKey.Escape)) document.SetCursor(document.Cursor);

        // Typed characters (not while Cmd/Ctrl is held: those are shortcuts).
        if (!primary)
        {
            var queue = io.InputQueueCharacters;
            for (var i = 0; i < queue.Size; i++)
            {
                var c = (char)queue[i];
                if (c >= ' ' && c != 127) { document.TypeCharacter(c); typedChar = c; }
            }
        }
        if (document.ExtraCursors.Count == 0) _assist.Update(document, typedChar, invoke);
        else _assist.HideSuggestions();

        if (document.Version != before || (document.Cursor, document.Anchor) != cursorBefore) _lastActivity = ImGui.GetTime();
    }
}
